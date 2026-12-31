// MiniGeckou Server v6 - Aroma plugin, memory server for MIYABI (Mambo) on TCP port 7333.
//
// Text protocol: one command per line, one or more answer lines.
// A connection can send many commands (it stays open), or one command and close (old Mambo).
// Numbers are hex without 0x unless said otherwise.
//
// Same as v4 (old Mambo keeps working):
//   PING                                   -> OK MINIGECKOU 5
//   READ32 A                               -> OK XXXXXXXX
//   WRITE32 A V                            -> OK WROTE V READBACK R     (code addresses are written safely, see WRITECODE)
//   SEARCH32 START END VALUE [MAX]         -> OK SEARCH32 ... / ADDR lines / [LIMIT] / END MATCHES n READS n
//   DUMP START LENGTH                      -> OK DUMP ... / DATA <hex> lines / END BYTES n
// New in v5:
//   HELP                                   -> list of commands
//   VERSION                                -> OK MINIGECKOU 5 v0.5.0
//   READ16 A / READ8 A                     -> OK XXXX / OK XX
//   WRITE16 A V / WRITE8 A V               -> OK WROTE V READBACK R
//   WRITECODE A V                          -> writes a 32-bit word into game code with kernel access (no crash)
//   WRITEHEX A HEXBYTES                    -> writes many bytes (code-safe) -> OK WROTE n BYTES
//   READMANY A1 A2 ...                     -> OK V1 V2 ... (-------- for an unreadable address), up to 1024
//   POINTER BASE [OFF1 OFF2 ...]           -> addr=BASE; for each OFF: addr = read32(addr) + OFF
//                                             -> OK ADDR VALUE   (or ERR BAD_POINTER STEP n AT A)
//   SEARCHRANGE START END MIN MAX TYPE [MAX_RESULTS]
//                                          TYPE = U32 S32 F32 U16 U8. MIN/MAX: hex for U/S types, normal numbers for F32
//                                          -> OK SEARCHRANGE ... / "ADDR VALUE" lines / [LIMIT] / END MATCHES n
//   DUMPBIN START LENGTH                   -> OK DUMPBIN START S LENGTH L, then exactly L raw bytes
//   MEMMAP                                 -> OK MEMMAP / "START END" lines (readable ranges) / END MEMMAP n
//   MODULES                                -> OK MODULES n / "name TEXT a size DATA a size READ a size" / END MODULES n
//   SYMBOL A                               -> OK SYMBOL A name   (Wii U system function names)
//   TITLE                                  -> OK TITLE 000500001010ED00
//   TITLEINFO                              -> OK TITLEINFO 000500001010ED00 PRODUCT=WUP-P-xxxx NAME=Game Name  (v6.1)
//   FREEZE A V [8|16|32]                   -> the Wii U keeps writing V to A (about 200 times per second)
//   UNFREEZE A / UNFREEZEALL / FREEZELIST
//   QUIT                                   -> closes the connection
// New in v6 (MIYABI v18):
//   PING                                   -> OK MINIGECKOU 6
//   BUTTONS                                -> OK XXXXXXXX  (GamePad buttons held now, VPAD bits)
//   FREEZE A V [8|16|32] [BTN=hex] [MODE=HOLD|TOGGLE] [ADDF]
//                                          BTN = only while these buttons are held (HOLD) or press to switch (TOGGLE)
//                                          ADDF = V is a float "per second" that is ADDED while active (flying)
//   COPY ID SRC DST COUNT [OX OY OZ] [BTN=hex] [MODE=..]
//                                          copies COUNT (1-3) words SRC->DST about 200x per second.
//                                          With OX OY OZ the words are floats and the offsets are added.
//                                          SRC/DST: "A" or a pointer path "A>58>-1C" (read A, +58, read, -1C)
//   UNCOPY ID / COPYCLEAR / COPYLIST
//   BPSET A [R|W|RW] [NOREARM]             -> data breakpoint (DABR) on A
//   BPHITS                                 -> OK BPHITS n TOTAL t ARMED a BP A /
//                                             "HIT ins LR lr DAR d COUNT c r0 r1 ... r31" lines / END BPHITS
//   BPRESET (clear the hit list) / BPCLEAR (breakpoint off)
// New in v7 (MIYABI v19):
//   PING                                   -> OK MINIGECKOU 7
//   v0.7.1: links Aroma's kernel functions the proper way (libkernel.ld), installs the breakpoint
//           syscalls only at the first BPSET (v0.7.0 = black screen at boot).
//   Breakpoints really work now: on a normal (retail) Wii U the kernel's "set data breakpoint" call
//   (syscall 0x4B) is an empty stub, so the CPU breakpoint was never switched on. The plugin now puts
//   its own small kernel function in that slot (and in 0x4C for code breakpoints) while it is loaded.
//   (Same idea as the wiiu-env gdbstub plugin.)
//   v0.8.2: SCREEN ... JPG (JPEG on the Wii U = ~10x less data), G = brighten on the Wii U, time in the reply.
//   v0.8.1: SCREEN up to full size (screenshots), 565 mode (half the data), averaged shrinking in the server thread.
//   v0.8.0: SCREEN [TV|DRC] [W] [H] -> small live picture of the TV / GamePad (for MIYABI's Live Screen tab).
//   v0.7.2: code breakpoint (X) now uses a trap instruction + PROGRAM exception (IABR crashed).
//   BPSET A X [NOREARM]                    -> code breakpoint (trap): catches the moment
//                                             the game RUNS the instruction at code address A (registers!)
//   v0.9.1: BPSET ... COND rN OP VALUE     -> only count a hit when register rN (or LR) fits. OP = EQ NE GT LT (whole numbers, no sign)
//           BPSET ... COND @rN+OFF OP VALUE -> the same for the 4 bytes of memory at rN+OFF
//           BPSET ... SPLIT rN              -> one hit line per value of rN (who is who: player, enemies...)
//           FRAMES                          -> OK FRAMES n = pictures drawn so far (stands still = the game is frozen)
//   v0.8.3: BPSET A [R|W|RW|X] [NOREARM] MEM rN LEN [+OFF] -> also copies LEN (hex, max 100) bytes from
//           register rN (+OFF) at the moment of each new hit; BPHITS then adds "MEM i addr len hex" lines.
//   v0.8.4: crash catcher. CRASHINFO -> crash reports (type, address, LR, DAR, registers, call chain, code words)
//           CRASHCLEAR, CRASHMODE [HOLD|PASS|OFF] (HOLD = crashed thread is parked so MIYABI can still read it)
//   BPINFO                                 -> OK BPINFO PATCHED p DSI d BRK b ARMED a BP A MODE m

#include <wups.h>

#include <coreinit/cache.h>
#include <coreinit/dynload.h>
#include <coreinit/context.h>
#include <coreinit/core.h>
#include <coreinit/exception.h>
#include <coreinit/memory.h>
#include <coreinit/memorymap.h>
#include <coreinit/mutex.h>
#include <coreinit/thread.h>
#include <coreinit/time.h>
#include <coreinit/title.h>
#include <gx2/display.h>
#include <gx2/surface.h>
#include <gx2/mem.h>
#include <gx2/draw.h>
#include <gx2/event.h>
#include <memory/mappedmemory.h>
#include <kernel/kernel.h>
#include <vpad/input.h>
#include <nn/acp/title.h>
#include <malloc.h>

#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <unistd.h>

#include <atomic>
#include <cctype>
#include <cmath>
#include <cstdlib>
#include "toojpeg.h"
#include "webpage.h"
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <thread>
#include <vector>

WUPS_PLUGIN_NAME("MiniGeckou Server");
WUPS_PLUGIN_DESCRIPTION("MiniGeckou memory server for MIYABI (port 7333) - v6, breakpoints, copy, buttons");
WUPS_PLUGIN_VERSION("v0.9.1");
WUPS_PLUGIN_AUTHOR("MiniGeckou");
WUPS_PLUGIN_LICENSE("MIT");

// Sockets: WUPS_PLUGIN_NAME already switches them on in current WUPS (adding WUPS_USE_WUT_SOCKETS() again breaks the build).

static constexpr int SERVER_PORT          = 7333;
static constexpr int WEB_PORT             = 8080;       // v0.9.0: MIYABI Mini web page (iPhone)
static constexpr uint32_t MAX_DUMP        = 0x01000000; // 16 MB per DUMP / DUMPBIN
static constexpr size_t MAX_LINE          = 0x40000;    // 256 KB command line (WRITEHEX, READMANY)
static constexpr int MAX_FREEZE           = 128;
static constexpr uint32_t DEFAULT_RESULTS = 1000;

static std::thread *sServerThread = nullptr;
static std::thread *sFreezeThread = nullptr;
static std::thread *sWebThread    = nullptr;   // v0.9.0
static std::atomic<bool> sRun{false};

// ------------------------------------------------------------------ memory helpers

static bool IsCodeAddress(uint32_t a) {
    return a >= 0x01000000 && a < 0x10000000;
}

// True when every 4 KB page of [a, a+len) is mapped.
static bool RangeValid(uint32_t a, uint32_t len) {
    if (len == 0) return false;
    uint64_t end = (uint64_t) a + len;
    if (end > 0x100000000ULL) return false;
    for (uint64_t p = a & ~0xFFFULL; p < end; p += 0x1000) {
        if (!OSIsAddressValid((uint32_t) p)) return false;
    }
    return true;
}

static uint32_t Read32(uint32_t a) { return *(volatile uint32_t *) a; }
static uint16_t Read16(uint32_t a) { return *(volatile uint16_t *) a; }
static uint8_t Read8(uint32_t a) { return *(volatile uint8_t *) a; }

// ------------------------------------------------------------------ code-safe writes
// The game's code is read-only. We copy bytes into it with Aroma's KernelCopyData, which works
// with PHYSICAL addresses. Two safety rules (v0.5.1):
//  1. The source bytes go in a small buffer borrowed from normal Wii U memory (OSAllocFromSystem),
//     not in plugin memory: converting plugin memory to a physical address can give a wrong answer,
//     and copying from a wrong physical address locks up the whole console.
//  2. Before copying, both physical addresses are checked: they are turned back into a normal address
//     and must show the same bytes. If the check fails, the write is refused (error, no freeze).

static void *CoreinitFunction(const char *name); // defined below
static uint32_t sLastKernelError = 0;
static char sKernelInfo[160] = "";

typedef uint32_t (*PhysToEffFn)(uint32_t);

// v0.5.2: call Aroma's kernel copy syscall (0x25, installed by KernelModule) directly,
// exactly like KernelModule's own KernelCopyDataInternal does ("li r0,0x2500; sc").
// This skips the plugin -> module import link, which is the suspected cause of the freezes.
static void __attribute__((noinline)) SyscallKernelCopy(uint32_t dst, uint32_t src, uint32_t len) {
    asm volatile("mr 3, %0\n"
                 "mr 4, %1\n"
                 "mr 5, %2\n"
                 "li 0, 0x2500\n"
                 "sc\n"
                 :
                 : "r"(dst), "r"(src), "r"(len)
                 : "0", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "ctr", "cr0", "xer", "memory");
}

static PhysToEffFn PhysToEffective() {
    static PhysToEffFn fn = nullptr;
    static bool looked = false;
    if (!looked) {
        looked = true;
        fn = (PhysToEffFn) CoreinitFunction("__OSPhysicalToEffectiveCached");
        if (!fn) fn = (PhysToEffFn) CoreinitFunction("OSPhysicalToEffectiveCached");
    }
    return fn;
}

// Reads 4 bytes at a physical address through a normal (effective) address. Returns false if impossible.
static bool ReadPhys32(uint32_t phys, uint32_t &out) {
    PhysToEffFn p2e = PhysToEffective();
    if (!p2e) return false;
    uint32_t eff = p2e(phys);
    if (eff == 0 || (eff & 3) != 0 || !OSIsAddressValid(eff)) return false;
    out = *(volatile uint32_t *) eff;
    return true;
}

static bool KernelWriteBytes(uint32_t addr, const uint8_t *data, uint32_t len) {
    sLastKernelError = 0;
    if (!PhysToEffective()) { sLastKernelError = 1; snprintf(sKernelInfo, sizeof(sKernelInfo), "no physical->effective function"); return false; }

    uint8_t *buf = (uint8_t *) OSAllocFromSystem(0x1000, 0x40);
    if (!buf) { sLastKernelError = 2; snprintf(sKernelInfo, sizeof(sKernelInfo), "OSAllocFromSystem failed"); return false; }
    bool ok = true;

    while (len > 0 && ok) {
        // Never cross a 4 KB page in one copy: pages can be in different physical places.
        uint32_t pageLeft = 0x1000 - (addr & 0xFFF);
        uint32_t n = len < pageLeft ? len : pageLeft;
        if (n > 0x1000 - 8) n = 0x1000 - 8;

        // Source buffer: first word = check pattern, data follows (32-byte aligned start).
        uint32_t *magic = (uint32_t *) buf;
        *magic = 0x4D474B35 ^ addr; // "MGK5" mixed with the address
        uint8_t *src = buf + 0x20;
        memcpy(src, data, n);
        DCFlushRange(buf, 0x20 + n);

        uint32_t srcPhys  = OSEffectiveToPhysical((uint32_t) src);
        uint32_t bufPhys  = OSEffectiveToPhysical((uint32_t) buf);
        uint32_t dstPhys  = OSEffectiveToPhysical(addr & ~3u);
        uint32_t dstPhysB = OSEffectiveToPhysical(addr);

        // Check 1: the source buffer, seen through its physical address, shows our pattern.
        uint32_t seen = 0;
        if (srcPhys == 0 || bufPhys == 0 || !ReadPhys32(bufPhys, seen) || seen != *magic) {
            sLastKernelError = 3;
            snprintf(sKernelInfo, sizeof(sKernelInfo), "source check failed (buf %08X phys %08X)", (unsigned) (uint32_t) buf, (unsigned) bufPhys);
            ok = false;
            break;
        }
        // Check 2: the destination, seen through its physical address, shows the same word as the code.
        uint32_t viaPhys = 0;
        if (dstPhys == 0 || dstPhysB == 0) {
            sLastKernelError = 4;
            snprintf(sKernelInfo, sizeof(sKernelInfo), "no physical address for %08X", (unsigned) addr);
            ok = false;
            break;
        }
        if (ReadPhys32(dstPhys, viaPhys) && viaPhys != *(volatile uint32_t *) (addr & ~3u)) {
            sLastKernelError = 5;
            snprintf(sKernelInfo, sizeof(sKernelInfo), "destination check failed (%08X phys %08X shows %08X)", (unsigned) addr, (unsigned) dstPhys, (unsigned) viaPhys);
            ok = false;
            break;
        }

        SyscallKernelCopy(dstPhysB, srcPhys, n);

        DCFlushRange((void *) addr, n);
        ICInvalidateRange((void *) addr, n);

        addr += n;
        data += n;
        len -= n;
    }

    OSFreeToSystem(buf);
    return ok;
}

static bool WriteBytes(uint32_t addr, const uint8_t *data, uint32_t len) {
    if (!RangeValid(addr, len)) return false;
    if (IsCodeAddress(addr) || IsCodeAddress(addr + len - 1)) return KernelWriteBytes(addr, data, len);
    for (uint32_t i = 0; i < len; i++) *(volatile uint8_t *) (addr + i) = data[i];
    DCFlushRange((void *) addr, len);
    return true;
}

static bool Write32(uint32_t a, uint32_t v) {
    uint8_t b[4] = {(uint8_t) (v >> 24), (uint8_t) (v >> 16), (uint8_t) (v >> 8), (uint8_t) v};
    if (!IsCodeAddress(a)) {
        if (!RangeValid(a, 4)) return false;
        *(volatile uint32_t *) a = v;
        return true;
    }
    return KernelWriteBytes(a, b, 4);
}

static bool Write16(uint32_t a, uint16_t v) {
    uint8_t b[2] = {(uint8_t) (v >> 8), (uint8_t) v};
    if (!IsCodeAddress(a)) {
        if (!RangeValid(a, 2)) return false;
        *(volatile uint16_t *) a = v;
        return true;
    }
    return KernelWriteBytes(a, b, 2);
}

static bool Write8(uint32_t a, uint8_t v) {
    if (!IsCodeAddress(a)) {
        if (!RangeValid(a, 1)) return false;
        *(volatile uint8_t *) a = v;
        return true;
    }
    return KernelWriteBytes(a, &v, 1);
}

// ------------------------------------------------------------------ system functions looked up at runtime
// (looked up by name, so the plugin still loads if a function doesn't exist)

struct RplInfo {
    char *name;
    uint32_t textAddr, textOffset, textSize;
    uint32_t dataAddr, dataOffset, dataSize;
    uint32_t readAddr, readOffset, readSize;
};

template <typename T>
static OSDynLoad_Error FindFunc(OSDynLoad_Error (*find)(OSDynLoad_Module, T, const char *, void **),
                                OSDynLoad_Module module, const char *name, void **out) {
    return find(module, (T) 0, name, out); // 0 = function export (works with old and new wut)
}

static void *CoreinitFunction(const char *name) {
    OSDynLoad_Module module = nullptr;
    if (OSDynLoad_Acquire("coreinit.rpl", &module) != OS_DYNLOAD_OK || module == nullptr) return nullptr;
    void *ptr = nullptr;
    if (FindFunc(&OSDynLoad_FindExport, module, name, &ptr) != OS_DYNLOAD_OK) ptr = nullptr;
    OSDynLoad_Release(module);
    return ptr;
}

// ------------------------------------------------------------------ freeze list

// ------------------------------------------------------------------ v6: buttons (GamePad)
// VPADRead is hooked, so the plugin knows which GamePad buttons are held right now.
static std::atomic<uint32_t> sButtons{0};

// v6.7 AUTOHOLD: the plugin pretends some buttons are held (e.g. always sprint).
// sAutoMask = buttons to hold, sAutoCombo = buttons that switch it on/off (0 = always on).
static std::atomic<uint32_t> sAutoMask{0};
static std::atomic<uint32_t> sAutoCombo{0};
static std::atomic<bool> sAutoOn{false};
static uint32_t sAutoPrevReal = 0;

// v6.8 TURBO: the plugin presses + releases buttons over and over (e.g. spam-throw grenades).
// sTurboMask = buttons, sTurboCombo = on/off combo (0 = always on), sTurboPeriod = frames down (and frames up).
static std::atomic<uint32_t> sTurboMask{0};
static std::atomic<uint32_t> sTurboCombo{0};
static std::atomic<uint32_t> sTurboPeriod{4};
static std::atomic<bool> sTurboOn{false};
static uint32_t sTurboFrame = 0;
static bool sTurboWasDown = false;

DECL_FUNCTION(int32_t, VPADRead, VPADChan chan, VPADStatus *buffers, uint32_t count, VPADReadError *outError) {
    int32_t r = real_VPADRead(chan, buffers, count, outError);
    if (r > 0 && buffers && (!outError || *outError == VPAD_READ_SUCCESS)) {
        uint32_t real = buffers[0].hold;
        sButtons.store(real);   // activators see the REAL buttons, not the auto-held ones
        uint32_t mask = sAutoMask.load(), combo = sAutoCombo.load();
        if (mask) {
            if (combo && (real & combo) == combo && (sAutoPrevReal & combo) != combo) sAutoOn.store(!sAutoOn.load());
            if (sAutoOn.load() || !combo) {
                for (int32_t i = 0; i < r; i++) {
                    uint32_t newly = mask & ~buffers[i].hold;
                    buffers[i].hold |= mask;
                    buffers[i].release &= ~mask;
                    if (i == 0 && (sAutoPrevReal & mask) == 0 && newly) buffers[i].trigger |= newly & ~real;
                }
            }
        }
        uint32_t tmask = sTurboMask.load(), tcombo = sTurboCombo.load();
        if (tmask) {
            if (tcombo && (real & tcombo) == tcombo && (sAutoPrevReal & tcombo) != tcombo) { sTurboOn.store(!sTurboOn.load()); sTurboFrame = 0; }
            if (sTurboOn.load() || !tcombo) {
                uint32_t per = sTurboPeriod.load(); if (per < 1) per = 1;
                bool down = ((sTurboFrame / per) % 2) == 0;
                sTurboFrame++;
                for (int32_t i = 0; i < r; i++) {
                    if (down) {
                        buffers[i].hold |= tmask;
                        buffers[i].release &= ~tmask;
                        if (i == 0 && !sTurboWasDown) buffers[i].trigger |= tmask;
                    } else {
                        uint32_t realT = real & tmask;          // don't hide buttons you really hold
                        buffers[i].hold = (buffers[i].hold & ~tmask) | realT;
                        buffers[i].trigger &= ~(tmask & ~realT);
                        if (i == 0 && sTurboWasDown) buffers[i].release |= tmask & ~realT;
                    }
                }
                sTurboWasDown = down;
            } else if (sTurboWasDown) {
                buffers[0].release |= tmask & ~real;
                sTurboWasDown = false;
            }
        }
        sAutoPrevReal = real;
    }
    return r;
}
WUPS_MUST_REPLACE(VPADRead, WUPS_LOADER_LIBRARY_VPAD, VPADRead);

// HOLD   = only while the buttons are held.  TOGGLE = press the buttons once for on, again for off.
enum ActMode : uint32_t { ACT_ALWAYS = 0, ACT_HOLD = 1, ACT_TOGGLE = 2 };

struct Activator {
    uint32_t btn  = 0;
    uint32_t mode = ACT_ALWAYS;
    bool toggledOn = false;
    bool wasHeld   = false;
};

// Called once per loop. Returns true when the entry should run now.
static bool ActivatorRun(Activator &a, uint32_t held) {
    if (a.mode == ACT_ALWAYS || a.btn == 0) return true;
    bool now = (held & a.btn) == a.btn;
    if (a.mode == ACT_HOLD) { a.wasHeld = now; return now; }
    if (now && !a.wasHeld) a.toggledOn = !a.toggledOn;
    a.wasHeld = now;
    return a.toggledOn;
}

// ------------------------------------------------------------------ v6: pointer paths
// "10B8CA20" = plain address. "10B8CA20>58>-1C" = read [10B8CA20], add 58, read that, add -1C.
static constexpr int MAX_PATH_OFFS = 8;
struct AddrPath {
    uint32_t base = 0;
    int count = 0;
    int32_t offs[MAX_PATH_OFFS] = {};
};

static bool ParsePath(const std::string &s, AddrPath &p) {
    p = AddrPath{};
    size_t i = s.find('>');
    std::string head = s.substr(0, i);
    char *end = nullptr;
    p.base = (uint32_t) strtoul(head.c_str(), &end, 16);
    if (head.empty() || !end || *end) return false;
    while (i != std::string::npos) {
        size_t j = s.find('>', i + 1);
        std::string part = s.substr(i + 1, j == std::string::npos ? std::string::npos : j - i - 1);
        if (part.empty() || p.count >= MAX_PATH_OFFS) return false;
        bool neg = part[0] == '-';
        if (neg || part[0] == '+') part = part.substr(1);
        uint32_t v = (uint32_t) strtoul(part.c_str(), &end, 16);
        if (part.empty() || !end || *end) return false;
        p.offs[p.count++] = neg ? -(int32_t) v : (int32_t) v;
        i = j;
    }
    return true;
}

// Returns 0 when a step points to unmapped memory.
static uint32_t ResolvePath(const AddrPath &p) {
    uint32_t a = p.base;
    for (int k = 0; k < p.count; k++) {
        if ((a & 3) || !OSIsAddressValid(a)) return 0;
        uint32_t v = Read32(a);
        if (v < 0x10000000 || v >= 0x50000000) return 0;
        a = v + (uint32_t) p.offs[k];
    }
    return a;
}

// ------------------------------------------------------------------ freeze (v6: with buttons and hold-add)

// KIND_SET = keep writing the value.  KIND_ADDF = add a float every second while active (for flying).
enum FreezeKind : uint32_t { KIND_SET = 0, KIND_ADDF = 1 };

struct FreezeEntry {
    uint32_t addr;
    uint32_t value;
    uint32_t bits;
    uint32_t kind;
    Activator act;
};

static FreezeEntry sFreeze[MAX_FREEZE];
static int sFreezeCount = 0;
static OSMutex sFreezeMutex;
static OSMutex sCmdMutex;      // v0.9.0: one command at a time (MIYABI + web page)

// ------------------------------------------------------------------ v6: copy every frame
// Copies 1-3 words from SRC to DST over and over. With offsets, the words are floats and the
// offset is added (X+ox, Y+oy, Z+oz). Used for Magnet / Teleport-to-target.
static constexpr int MAX_COPY = 32;
struct CopyEntry {
    int id;
    AddrPath src, dst;
    uint32_t count;
    float off[3];
    bool useOff;
    Activator act;
};
static CopyEntry sCopy[MAX_COPY];
static int sCopyCount = 0;

static void WriteWordIfValid(uint32_t a, uint32_t v) {
    if ((a & 3) || IsCodeAddress(a) || !OSIsAddressValid(a)) return;
    *(volatile uint32_t *) a = v;
}

// ------------------------------------------------------------------ v6: write/read breakpoint
// Uses the CPU's data breakpoint (DABR). When the game touches the address, the CPU stops it
// BEFORE the instruction runs; we write down the instruction address, LR and registers, switch the
// breakpoint off on that core and let the game go on (the instruction then runs normally).
// "Re-arm" switches it back on after a short pause, so you collect every different writer.
// v7: on retail the kernel's DABR/IABR syscalls are empty stubs. We install our own kernel functions.
// They run in kernel mode (called through the syscall table), so they only touch CPU registers and
// the kernel's own "tell the other cores" helpers (addresses for firmware 5.5.x, as in wiiu-env gdbstub).
#define MG_KiInitRendezvous      ((void (*)(void *)) 0xfff097c4)
#define MG_KiSendICIToOtherCores ((void (*)(uint32_t, uint32_t, uint32_t, uint32_t)) 0xfff052c8)
#define MG_KiWaitRendezvous      ((void (*)(void *, uint32_t)) 0xfff097e0)
static constexpr uint32_t SC_SET_DABR = 0x4B, SC_SET_IABR = 0x4C;
static constexpr uint32_t SC_ORIG_DABR = 0xfff036a0, SC_ORIG_IABR = 0xfff0370c;
static bool sSyscallsPatched = false;

// Kernel side. value = finished register value (address | flags), allCores = also the other 2 cores.
extern "C" void __attribute__((noinline)) MgKernelSetDABR(uint32_t value, int32_t allCores) {
    asm volatile("mtspr 1013, %0\n" : : "r"(value) :);
    if (allCores != 0) {
        register int r13 asm("r13");
        MG_KiInitRendezvous(reinterpret_cast<void *>(r13 + -0x72a0));
        MG_KiSendICIToOtherCores(5, value, 0, 1);
        MG_KiWaitRendezvous(reinterpret_cast<void *>(r13 + -0x72a0), 7);
    }
}
extern "C" void __attribute__((noinline)) MgKernelSetIABR(uint32_t value, int32_t allCores) {
    asm volatile("mtspr 1010, %0\n" : : "r"(value) :);
    if (allCores != 0) {
        register int r13 asm("r13");
        MG_KiInitRendezvous(reinterpret_cast<void *>(r13 + -0x7290));
        MG_KiSendICIToOtherCores(10, value, 0, 1);
        MG_KiWaitRendezvous(reinterpret_cast<void *>(r13 + -0x7290), 7);
    }
}

// User side: call our syscalls directly ("li r0,N<<8; sc", like SyscallKernelCopy above).
static void __attribute__((noinline)) ScSetDABR(uint32_t value, int32_t allCores) {
    asm volatile("mr 3, %0\n"
                 "mr 4, %1\n"
                 "li 0, 0x4B00\n"
                 "sc\n"
                 :
                 : "r"(value), "r"(allCores)
                 : "0", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "ctr", "cr0", "xer", "memory");
}
static void __attribute__((noinline, unused)) ScSetIABR(uint32_t value, int32_t allCores) {
    asm volatile("mr 3, %0\n"
                 "mr 4, %1\n"
                 "li 0, 0x4C00\n"
                 "sc\n"
                 :
                 : "r"(value), "r"(allCores)
                 : "0", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "ctr", "cr0", "xer", "memory");
}

static void PatchBreakpointSyscalls() {
    if (sSyscallsPatched) return;
    KernelPatchSyscall(SC_SET_DABR, (uint32_t) &MgKernelSetDABR);
    KernelPatchSyscall(SC_SET_IABR, (uint32_t) &MgKernelSetIABR);
    sSyscallsPatched = true;
}
static void RestoreBreakpointSyscalls() {
    if (!sSyscallsPatched) return;
    KernelPatchSyscall(SC_SET_DABR, SC_ORIG_DABR);
    KernelPatchSyscall(SC_SET_IABR, SC_ORIG_IABR);
    sSyscallsPatched = false;
}

// DABR value: address (8-byte block) | 4 (translation on, like the game) | 1 read | 2 write. 0 = off.
static uint32_t DabrValue(uint32_t addr, bool rd, bool wr) {
    if (!addr || (!rd && !wr)) return 0;
    return (addr & ~7u) | 4u | (rd ? 1u : 0u) | (wr ? 2u : 0u);
}
// IABR value: address | 2 (translation on) | 1 (enabled). 0 = off.
static __attribute__((unused)) uint32_t IabrValue(uint32_t addr) { return addr ? ((addr & ~3u) | 3u) : 0; }

static OSExceptionCallbackFn sPrevDsi = nullptr, sPrevBrk = nullptr;
static bool sDsiInstalled = false, sBrkInstalled = false;

struct BpHit {
    uint32_t srr0, lr, dar, count, split;
    uint32_t gpr[32];
    uint32_t memAddr, memLen;   // v0.8.3: memory copied at the moment of the hit (BPSET ... MEM rN LEN [+OFF])
    uint8_t mem[256];
};
static constexpr int MAX_HITS = 32;
static BpHit sHits[MAX_HITS];
static volatile int sHitCount = 0;
static volatile uint32_t sBpAddr = 0;      // 0 = no breakpoint
static volatile bool sBpRead = false, sBpWrite = true, sBpRearm = true, sBpExec = false;
static volatile bool sBpArmed = false;
static volatile uint64_t sBpLastHitTick = 0;
static volatile uint32_t sBpTotal = 0;
static volatile int sDabrResult = -1;     // 1 = our kernel function is in place and was called
static volatile uint32_t sDsiCalls = 0;   // how often our DSI catcher ran
static volatile uint32_t sBrkCalls = 0;   // how often our code-breakpoint catcher ran
static volatile int sMemReg = -1;          // v0.8.3: register whose memory is copied at a hit (-1 = off)
static volatile int32_t sMemOff = 0;
static volatile uint32_t sMemLen = 0;

// v0.9.1: condition ("only when r3 = ...") and split ("one line per r3"). 32 = LR.
static volatile int sCondReg = -1, sCondOp = 0, sSplitReg = -1;   // op: 0 EQ, 1 NE, 2 GT, 3 LT
static volatile bool sCondMem = false;
static volatile int32_t sCondOff = 0;
static volatile uint32_t sCondVal = 0;
static volatile uint32_t sBpSkipped = 0;   // hits that did not fit the condition
static volatile bool sBpSkip = false;      // last one did not fit: arm again right away
static volatile int sStepBudget = 0;       // how many times we may step over the breakpoint before the next loop round

static uint32_t CtxReg(OSContext *ctx, int r) { return r == 32 ? ctx->lr : ctx->gpr[r & 31]; }

static bool CondFits(OSContext *ctx) {
    if (sCondReg < 0) return true;
    uint32_t v = CtxReg(ctx, sCondReg);
    if (sCondMem) {
        uint32_t a = v + (uint32_t) sCondOff;
        if ((a & 3) || a < 0x10000000 || a >= 0x50000000 || !OSIsAddressValid(a)) return false;
        v = *(volatile uint32_t *) a;
    }
    uint32_t w = sCondVal;
    return sCondOp == 0 ? v == w : (sCondOp == 1 ? v != w : (sCondOp == 2 ? v > w : v < w));
}

static void CopyHitMemory(BpHit &h, OSContext *ctx) {
    h.memAddr = 0; h.memLen = 0;
    if (sMemReg < 0 || sMemReg > 31 || sMemLen == 0) return;
    uint32_t a = ctx->gpr[sMemReg] + (uint32_t) sMemOff;
    uint32_t len = sMemLen;
    h.memAddr = a;
    // Only plain game memory, and only pages the OS says exist (a bad read here would crash).
    if (a < 0x10000000 || (uint64_t) a + len > 0x50000000ULL) return;
    if (!OSIsAddressValid(a & ~0xFFFu) || !OSIsAddressValid((a + len - 1) & ~0xFFFu)) return;
    const volatile uint8_t *src = (const volatile uint8_t *) a;
    for (uint32_t i = 0; i < len; i++) h.mem[i] = src[i];
    h.memLen = len;
}

static void RecordHit(OSContext *ctx) {
    sBpArmed = false;
    sBpTotal = sBpTotal + 1;
    int n = sHitCount, i = 0;
    for (; i < n; i++) if (sHits[i].srr0 == ctx->srr0 && (sSplitReg < 0 || sHits[i].split == CtxReg(ctx, sSplitReg))) break;
    if (i < n) sHits[i].count++;
    else if (n < MAX_HITS) {
        BpHit &h = sHits[n];
        h.srr0 = ctx->srr0; h.lr = ctx->lr; h.dar = sBpExec ? ctx->srr0 : ctx->dar; h.count = 1;
        for (int r = 0; r < 32; r++) h.gpr[r] = ctx->gpr[r];
        h.split = sSplitReg < 0 ? 0 : CtxReg(ctx, sSplitReg);
        CopyHitMemory(h, ctx);
        sHitCount = n + 1;
    }
    sBpLastHitTick = (uint64_t) OSGetSystemTime();
}


// ------------------------------------------------------------------ v0.8.4: crash catcher
// When a game thread crashes (DSI = bad memory read/write, ISI = jump to a bad code address,
// PROGRAM = illegal instruction / trap), we save a crash report: where, who called, registers,
// the call chain (stack) and the code words around the crash. MIYABI reads it with CRASHINFO.
// CRASHMODE HOLD (default): the crashed thread is parked in a sleep loop, so the Wii U and this
//   server keep running and MIYABI can read the report (the game itself stays frozen).
// CRASHMODE PASS: report saved, then the normal crash handling happens.
// CRASHMODE OFF:  nothing is saved (like v0.8.3).
struct CrashRec {
    uint32_t type, core, srr0, srr1, lr, ctr, cr, xer, dar, dsisr;
    uint64_t time;
    uint32_t gpr[32];
    uint32_t stack[16]; uint32_t stackN;
    uint32_t code[9];   uint32_t codeOk;   // srr0-0x10 .. srr0+0x10, bit i = word i readable
    char thread[32];
};
static constexpr int MAX_CRASH = 8;
static CrashRec sCrash[MAX_CRASH];
static volatile int sCrashCount = 0;
static volatile uint32_t sCrashTotal = 0;
static volatile int sCrashMode = 1;   // 0 off, 1 hold, 2 pass
static OSExceptionCallbackFn sPrevIsi = nullptr;
static bool sCrashInstalled = false;

static bool CrashReadOk(uint32_t a) {
    if (a & 3) return false;
    if (a < 0x01000000 || a >= 0x50000000) return false;
    return OSIsAddressValid(a & ~0xFFFu);
}

static void CrashParkLoop() {
    // The crashed game thread ends up here and sleeps forever.
    while (true) OSSleepTicks(OSMillisecondsToTicks(1000));
}

static void CrashRecord(OSContext *ctx, uint32_t type) {
    sCrashTotal = sCrashTotal + 1;
    int n = sCrashCount;
    if (n >= MAX_CRASH) return;
    CrashRec &c = sCrash[n];
    c.type = type; c.core = OSGetCoreId();
    c.srr0 = ctx->srr0; c.srr1 = ctx->srr1; c.lr = ctx->lr; c.ctr = ctx->ctr;
    c.cr = ctx->cr; c.xer = ctx->xer; c.dar = ctx->dar; c.dsisr = ctx->dsisr;
    c.time = (uint64_t) OSGetTime();
    for (int r = 0; r < 32; r++) c.gpr[r] = ctx->gpr[r];
    // call chain: r1 -> back chain; the caller's return address is at [frame+4]
    c.stackN = 0;
    uint32_t f = ctx->gpr[1];
    for (int i = 0; i < 16 && CrashReadOk(f); i++) {
        uint32_t back = *(volatile uint32_t *) f;
        if (!CrashReadOk(back) || !CrashReadOk(back + 4) || back <= f) break;
        c.stack[c.stackN++] = *(volatile uint32_t *) (back + 4);
        f = back;
    }
    c.codeOk = 0;
    for (int i = 0; i < 9; i++) {
        uint32_t a = c.srr0 - 0x10 + i * 4;
        c.code[i] = 0;
        if (CrashReadOk(a)) { c.code[i] = *(volatile uint32_t *) a; c.codeOk |= 1u << i; }
    }
    c.thread[0] = 0;
    OSThread *t = (OSThread *) ctx;
    if (CrashReadOk((uint32_t) &t->tag) && t->tag == OS_THREAD_TAG) {
        const char *nm = t->name;
        if (nm && OSIsAddressValid(((uint32_t) nm) & ~0xFFFu)) {
            int k = 0;
            for (; k < 31 && nm[k]; k++) { char ch = nm[k]; c.thread[k] = (ch <= ' ' || ch > '~') ? '_' : ch; }
            c.thread[k] = 0;
        }
    }
    if (!c.thread[0]) { c.thread[0] = '-'; c.thread[1] = 0; }
    sCrashCount = n + 1;
}

// Returns TRUE when we handled it (parked), FALSE = let the next handler / normal crash run.
static BOOL CrashHandle(OSContext *ctx, uint32_t type) {
    if (sCrashMode == 0) return FALSE;
    CrashRecord(ctx, type);
    if (sCrashMode != 1) return FALSE;
    // parking needs a usable stack; with a broken stack the normal crash handling runs instead
    uint32_t sp = ctx->gpr[1];
    if (!CrashReadOk(sp) || !CrashReadOk(sp - 0x200)) return FALSE;
    ctx->gpr[1] = (sp - 0x100) & ~0xFu;   // fresh frame below, the crashed frames stay readable
    ctx->srr0 = (uint32_t) &CrashParkLoop;
    ctx->lr = (uint32_t) &CrashParkLoop;
    return TRUE;
}

static BOOL DsiCallback(OSContext *ctx) {
    sDsiCalls = sDsiCalls + 1;
    uint32_t bp = sBpAddr;
    // DSISR bit 0x00400000 = "data breakpoint matched".
    if (bp && !sBpExec && (ctx->dsisr & 0x00400000)) {
        ScSetDABR(0, FALSE);   // off on this core, so the instruction can run (re-armed 50 ms later)
        if (CondFits(ctx)) RecordHit(ctx);
        else { sBpSkipped = sBpSkipped + 1; sBpSkip = true; sBpArmed = false; }   // v0.9.1: armed again within 5 ms
        return TRUE;           // go on
    }
    if (CrashHandle(ctx, OS_EXCEPTION_TYPE_DSI)) return TRUE;   // v0.8.4
    if (sPrevDsi) return sPrevDsi(ctx);
    return FALSE;              // not ours: the normal crash handling happens
}

// v0.7.2: code breakpoints use a TRAP instruction (like gdbstub's software breakpoints) instead of
// the CPU's IABR (IABR crashed the console: the kernel does not hand that exception to us).
// Arm = put "trap" (7FE00008) at the address. When the game runs it, a PROGRAM exception comes to us:
// we put the original instruction back, note the hit and let the game run that instruction.
// 50 ms later the trap goes back in (re-arm), like the data breakpoints.
// The two 4-byte sources (original word, trap word) are prepared in normal Wii U memory beforehand,
// so inside the exception we only do one kernel copy (no memory allocation there).
static constexpr uint32_t TRAP_WORD = 0x7FE00008;
static uint32_t sSwAddr = 0, sSwOrig = 0, sSwDstPhys = 0, sSwOrigPhys = 0, sSwTrapPhys = 0;
static uint8_t *sSwBuf = nullptr;
static volatile bool sSwTrapIn = false;

// v0.9.1: with a condition or split we may not miss the next call (it can come microseconds later, for the
// next kart or enemy). So the trap goes back right after the instruction ran: a second trap on the NEXT
// instruction (sStep...) tells us when that is. Not possible on a jump: then we wait for the loop as before.
static uint32_t sStepAddr = 0, sStepDstPhys = 0, sStepOrigPhys = 0;
static bool sStepOk = false;
static volatile bool sStepIn = false;

static void SwPutAt(uint32_t addr, uint32_t dstPhys, uint32_t srcPhys) {
    SyscallKernelCopy(dstPhys, srcPhys, 4);
    DCFlushRange((void *) addr, 4);
    ICInvalidateRange((void *) addr, 4);
}
static void SwPut(uint32_t srcPhys) { SwPutAt(sSwAddr, sSwDstPhys, srcPhys); }

static void SwRemove() {
    if (sSwTrapIn && sSwAddr) SwPut(sSwOrigPhys);
    sSwTrapIn = false;
    if (sStepIn && sStepAddr) SwPutAt(sStepAddr, sStepDstPhys, sStepOrigPhys);
    sStepIn = false;
}

static bool IsJump(uint32_t w) {
    uint32_t op = w >> 26, xo = (w >> 1) & 0x3FF;
    return op == 16 || op == 17 || op == 18 || (op == 19 && (xo == 16 || xo == 528 || xo == 50));
}

// Prepares a code breakpoint at addr. Returns an error text, or nullptr when OK.
static const char *SwPrepare(uint32_t addr) {
    SwRemove();
    if (!PhysToEffective()) return "no physical->effective function";
    if (!sSwBuf) sSwBuf = (uint8_t *) OSAllocFromSystem(0x80, 0x40);
    if (!sSwBuf) return "OSAllocFromSystem failed";
    uint32_t cur = *(volatile uint32_t *) addr;
    if (cur == TRAP_WORD) return "there is already a trap at that address";
    uint32_t *w = (uint32_t *) sSwBuf;
    w[0]  = 0x4D474B42 ^ addr;  // check pattern
    w[8]  = cur;                // +0x20 original
    w[16] = TRAP_WORD;          // +0x40 trap
    DCFlushRange(sSwBuf, 0x80);
    uint32_t bufPhys = OSEffectiveToPhysical((uint32_t) sSwBuf);
    uint32_t seen = 0;
    if (!bufPhys || !ReadPhys32(bufPhys, seen) || seen != w[0]) return "source check failed";
    uint32_t dst = OSEffectiveToPhysical(addr);
    uint32_t via = 0;
    if (!dst) return "no physical address for that code";
    if (ReadPhys32(dst, via) && via != cur) return "destination check failed";
    sSwAddr = addr; sSwOrig = cur; sSwDstPhys = dst;
    sSwOrigPhys = bufPhys + 0x20; sSwTrapPhys = bufPhys + 0x40;
    // the instruction after it (for stepping over)
    sStepOk = false; sStepAddr = 0;
    uint32_t next = addr + 4;
    if (!IsJump(cur) && IsCodeAddress(next) && OSIsAddressValid(next)) {
        uint32_t nw = *(volatile uint32_t *) next, nd = OSEffectiveToPhysical(next), nv = 0;
        if (nd && nw != TRAP_WORD && (!ReadPhys32(nd, nv) || nv == nw)) {
            w[24] = nw;         // +0x60 original of the next instruction
            DCFlushRange(sSwBuf, 0x80);
            sStepDstPhys = nd; sStepOrigPhys = bufPhys + 0x60; sStepAddr = next;
            sStepOk = true;
        }
    }
    return nullptr;
}

static BOOL PrgCallback(OSContext *ctx) {
    sBrkCalls = sBrkCalls + 1;
    if (sBpExec && sStepAddr && ctx->srr0 == sStepAddr) {       // v0.9.1: the instruction has run
        if (sStepIn) {
            SwPutAt(sStepAddr, sStepDstPhys, sStepOrigPhys);
            sStepIn = false;
            if (sBpAddr && !sSwTrapIn) { SwPut(sSwTrapPhys); sSwTrapIn = true; sBpArmed = true; }
        } else {
            ICInvalidateRange((void *) sStepAddr, 4);
        }
        return TRUE;
    }
    if (sBpExec && sSwAddr && ctx->srr0 == sSwAddr) {
        if (sSwTrapIn) {
            SwPut(sSwOrigPhys);   // original back: the game runs it when we return
            sSwTrapIn = false;
            bool fits = CondFits(ctx);
            if (fits) RecordHit(ctx);
            else { sBpSkipped = sBpSkipped + 1; sBpArmed = false; }
            if ((sCondReg >= 0 || sSplitReg >= 0) && (!fits || sBpRearm) && sBpAddr && sStepOk && !sStepIn && sStepBudget > 0) {
                sStepBudget = sStepBudget - 1;
                SwPutAt(sStepAddr, sStepDstPhys, sSwTrapPhys);
                sStepIn = true;
            } else if (!fits) sBpSkip = true;
        } else {
            ICInvalidateRange((void *) sSwAddr, 4);  // another core still had the trap cached
        }
        return TRUE;
    }
    if (CrashHandle(ctx, OS_EXCEPTION_TYPE_PROGRAM)) return TRUE;   // v0.8.4
    if (sPrevBrk) return sPrevBrk(ctx);
    return FALSE;
}

static BOOL IsiCallback(OSContext *ctx) {
    if (CrashHandle(ctx, OS_EXCEPTION_TYPE_ISI)) return TRUE;
    if (sPrevIsi) return sPrevIsi(ctx);
    return FALSE;
}

static void AttachCatchers() {
    OSExceptionCallbackFn prev = OSSetExceptionCallbackEx(OS_EXCEPTION_MODE_GLOBAL_ALL_CORES, OS_EXCEPTION_TYPE_DSI, DsiCallback);
    if (prev != DsiCallback && prev != nullptr) sPrevDsi = prev;
    sDsiInstalled = true;
    if (sBpExec || sCrashMode != 0) {
        prev = OSSetExceptionCallbackEx(OS_EXCEPTION_MODE_GLOBAL_ALL_CORES, OS_EXCEPTION_TYPE_PROGRAM, PrgCallback);
        if (prev != PrgCallback && prev != nullptr) sPrevBrk = prev;
        sBrkInstalled = true;
    }
}

// v0.8.4: crash catchers are on from the game start (DSI + PROGRAM + ISI).
static void InstallCrashCatchers() {
    if (sCrashMode == 0) return;
    AttachCatchers();
    OSExceptionCallbackFn prev = OSSetExceptionCallbackEx(OS_EXCEPTION_MODE_GLOBAL_ALL_CORES, OS_EXCEPTION_TYPE_ISI, IsiCallback);
    if (prev != IsiCallback && prev != nullptr) sPrevIsi = prev;
    sCrashInstalled = true;
}

static void UninstallCrashCatchers() {
    if (sCrashInstalled) {
        OSSetExceptionCallbackEx(OS_EXCEPTION_MODE_GLOBAL_ALL_CORES, OS_EXCEPTION_TYPE_ISI, sPrevIsi);
        sPrevIsi = nullptr;
        sCrashInstalled = false;
    }
}

static bool BpArm() {
    if (!sSyscallsPatched || !sBpAddr) return false;
    AttachCatchers();   // again each time (another plugin or the game may have replaced it)
    if (sBpExec) {
        if (!sSwAddr) return false;
        if (!sSwTrapIn) { SwPut(sSwTrapPhys); sSwTrapIn = true; }
    } else ScSetDABR(DabrValue(sBpAddr, sBpRead, sBpWrite), TRUE);
    sDabrResult = 1;
    sBpSkip  = false;
    sBpArmed = true;
    return true;
}

static void BpOff() {
    bool stepping = sBpAddr && sBpExec && (sCondReg >= 0 || sSplitReg >= 0);
    sBpAddr = 0;         // first: nobody may arm it again
    if (stepping) OSSleepTicks(OSMillisecondsToTicks(2));   // let a core that is in our catcher finish
    SwRemove();          // code breakpoint: original instruction back
    sBpSkip = false;
    sBpArmed = false;
    if (sSyscallsPatched) ScSetDABR(0, TRUE);
}

static bool BpInstall() {
    PatchBreakpointSyscalls();
    return sSyscallsPatched;
}

static void BpUninstall() {
    BpOff();
    UninstallCrashCatchers();
    if (sDsiInstalled) {
        OSSetExceptionCallbackEx(OS_EXCEPTION_MODE_GLOBAL_ALL_CORES, OS_EXCEPTION_TYPE_DSI, sPrevDsi);
        sDsiInstalled = false;
        sPrevDsi      = nullptr;
    }
    if (sBrkInstalled) {
        OSSetExceptionCallbackEx(OS_EXCEPTION_MODE_GLOBAL_ALL_CORES, OS_EXCEPTION_TYPE_PROGRAM, sPrevBrk);
        sBrkInstalled = false;
        sPrevBrk      = nullptr;
    }
}

// ------------------------------------------------------------------ v0.8: live screen (SCREEN command)
// Same way as wiiu-env's ScreenshotWUPS: when MIYABI asks for a picture, the next time the game copies
// its finished picture to the TV (or GamePad), we let the GPU copy it into a plain (linear) RGBA8 picture
// and wait for the GPU. That is all the game thread does (v0.8.1: the shrinking moved to the server thread,
// so the game stutters less). Nothing happens unless MIYABI asks.
static volatile uint32_t sFrames = 0;    // v0.9.1: pictures the game drew for the TV
static volatile int sScrWant = 0;        // 0 = nothing, 1 = TV, 2 = GamePad
static volatile int sScrReady = 0;       // 1 = sScrCopy holds a fresh picture
static volatile uint32_t sScrSrcW = 0, sScrSrcH = 0;
static volatile uint32_t sScrSrgb = 0;
static uint8_t *sScrOut = nullptr;       // output picture (RGBA8 or RGB565)
static uint32_t sScrOutSize = 0;
static GX2Surface sScrCopy;              // linear RGBA8 copy of the full picture
static bool sScrCopyOk = false;
static uint32_t sTvFormat = 0, sDrcFormat = 0;
static constexpr uint32_t SCR_MAX_W = 1920, SCR_MAX_H = 1080;

static void ScrFreeCopy() {
    if (sScrCopyOk && sScrCopy.image) MEMFreeToMappedMemory(sScrCopy.image);
    sScrCopy.image = nullptr;
    sScrCopyOk = false;
    if (sScrOut) MEMFreeToMappedMemory(sScrOut);
    sScrOut = nullptr;
    sScrOutSize = 0;
}

static bool ScrPrepareCopy(uint32_t w, uint32_t h) {
    if (sScrCopyOk && sScrCopy.width == w && sScrCopy.height == h) return true;
    if (sScrCopyOk && sScrCopy.image) MEMFreeToMappedMemory(sScrCopy.image);
    sScrCopyOk = false;
    memset(&sScrCopy, 0, sizeof(sScrCopy));
    sScrCopy.dim       = GX2_SURFACE_DIM_TEXTURE_2D;
    sScrCopy.width     = w;
    sScrCopy.height    = h;
    sScrCopy.depth     = 1;
    sScrCopy.mipLevels = 1;
    sScrCopy.format    = GX2_SURFACE_FORMAT_UNORM_R8_G8_B8_A8;
    sScrCopy.aa        = GX2_AA_MODE1X;
    sScrCopy.use       = (GX2SurfaceUse) (GX2_SURFACE_USE_COLOR_BUFFER | GX2_SURFACE_USE_TEXTURE);
    sScrCopy.tileMode  = GX2_TILE_MODE_LINEAR_ALIGNED;
    GX2CalcSurfaceSizeAndAlignment(&sScrCopy);
    sScrCopy.image = MEMAllocFromMappedMemoryForGX2Ex(sScrCopy.imageSize, sScrCopy.alignment);
    if (!sScrCopy.image) return false;
    sScrCopyOk = true;
    return true;
}

static void ScrCapture(const GX2ColorBuffer *cb, int target) {
    if (!cb) return;
    const GX2Surface &src = cb->surface;
    if (src.width == 0 || src.height == 0) return;
    if (src.aa != GX2_AA_MODE1X) { sScrReady = -2; sScrWant = 0; return; }   // anti-aliased: not supported yet
    if (!ScrPrepareCopy(src.width, src.height)) { sScrReady = -1; sScrWant = 0; return; }
    GX2Invalidate(GX2_INVALIDATE_MODE_CPU, sScrCopy.image, sScrCopy.imageSize);
    GX2CopySurface(&src, cb->viewMip, cb->viewFirstSlice, &sScrCopy, 0, 0);
    GX2Invalidate(GX2_INVALIDATE_MODE_COLOR_BUFFER, sScrCopy.image, sScrCopy.imageSize);
    GX2DrawDone();
    DCInvalidateRange(sScrCopy.image, sScrCopy.imageSize);
    sScrSrcW = src.width;
    sScrSrcH = src.height;
    sScrSrgb = ((target == 1 ? sTvFormat : sDrcFormat) & 0x400) ? 1 : 0;
    OSMemoryBarrier();
    sScrWant = 0;
    sScrReady = 1;
}

DECL_FUNCTION(void, GX2CopyColorBufferToScanBuffer, const GX2ColorBuffer *colorBuffer, GX2ScanTarget scanTarget) {
    if (scanTarget == GX2_SCAN_TARGET_TV) sFrames = sFrames + 1;
    int want = sScrWant;
    if (want != 0 && colorBuffer) {
        if ((want == 1 && scanTarget == GX2_SCAN_TARGET_TV) || (want == 2 && scanTarget == GX2_SCAN_TARGET_DRC0)) ScrCapture(colorBuffer, want);
    }
    real_GX2CopyColorBufferToScanBuffer(colorBuffer, scanTarget);
}
DECL_FUNCTION(void, GX2SetTVBuffer, void *buffer, uint32_t size, int32_t mode, GX2SurfaceFormat format, GX2BufferingMode buffering) {
    sTvFormat = (uint32_t) format;
    real_GX2SetTVBuffer(buffer, size, mode, format, buffering);
}
DECL_FUNCTION(void, GX2SetDRCBuffer, void *buffer, uint32_t size, uint32_t mode, GX2SurfaceFormat format, GX2BufferingMode buffering) {
    sDrcFormat = (uint32_t) format;
    real_GX2SetDRCBuffer(buffer, size, mode, format, buffering);
}
WUPS_MUST_REPLACE(GX2CopyColorBufferToScanBuffer, WUPS_LOADER_LIBRARY_GX2, GX2CopyColorBufferToScanBuffer);
WUPS_MUST_REPLACE(GX2SetTVBuffer, WUPS_LOADER_LIBRARY_GX2, GX2SetTVBuffer);
WUPS_MUST_REPLACE(GX2SetDRCBuffer, WUPS_LOADER_LIBRARY_GX2, GX2SetDRCBuffer);

// ------------------------------------------------------------------ the loop (every 5 ms)

static void FreezeLoop() {
    OSTime last = OSGetSystemTime();
    while (sRun) {
        OSTime now = OSGetSystemTime();
        float dt   = (float) OSTicksToMicroseconds(now - last) / 1000000.0f;
        last       = now;
        if (dt > 0.1f) dt = 0.1f;
        uint32_t held = sButtons.load();

        OSLockMutex(&sFreezeMutex);
        for (int i = 0; i < sFreezeCount; i++) {
            FreezeEntry &e = sFreeze[i];
            if (!ActivatorRun(e.act, held)) continue;
            if (e.kind == KIND_ADDF) {
                float perSec, cur;
                uint32_t bitsVal = e.value, curBits = *(volatile uint32_t *) e.addr;
                memcpy(&perSec, &bitsVal, 4);
                memcpy(&cur, &curBits, 4);
                cur += perSec * dt;
                memcpy(&curBits, &cur, 4);
                *(volatile uint32_t *) e.addr = curBits;
            } else if (e.bits == 8) *(volatile uint8_t *) e.addr = (uint8_t) e.value;
            else if (e.bits == 16) *(volatile uint16_t *) e.addr = (uint16_t) e.value;
            else *(volatile uint32_t *) e.addr = e.value;
        }
        for (int i = 0; i < sCopyCount; i++) {
            CopyEntry &c = sCopy[i];
            if (!ActivatorRun(c.act, held)) continue;
            uint32_t s = ResolvePath(c.src), d = ResolvePath(c.dst);
            if (!s || !d || (s & 3) || (d & 3) || !RangeValid(s, c.count * 4)) continue;
            for (uint32_t k = 0; k < c.count; k++) {
                uint32_t v = Read32(s + k * 4);
                if (c.useOff) {
                    float f;
                    memcpy(&f, &v, 4);
                    f += c.off[k];
                    memcpy(&v, &f, 4);
                }
                WriteWordIfValid(d + k * 4, v);
            }
        }
        OSUnlockMutex(&sFreezeMutex);

        // Re-arm the breakpoint 50 ms after a hit (so the game can go on between hits).
        sStepBudget = 60;     // v0.9.1: at most 12,000 steps a second, so a busy function can't stop the game
        if (sBpAddr && !sBpArmed && (sBpSkip || (sBpRearm &&
            OSTicksToMilliseconds(OSGetSystemTime() - (OSTime) sBpLastHitTick) > 50))) BpArm();

        OSSleepTicks(OSMillisecondsToTicks(5));
    }
}

// ------------------------------------------------------------------ connection helpers

struct Conn {
    int fd;
    std::string inbuf;
};

static bool SendAll(int fd, const char *p, size_t left) {
    while (left > 0) {
        size_t chunk = left > 0x10000 ? 0x10000 : left;
        int n = send(fd, p, chunk, 0);
        if (n <= 0) return false;
        p += n;
        left -= (size_t) n;
    }
    return true;
}

static bool SendStr(int fd, const std::string &s) { return SendAll(fd, s.data(), s.size()); }

static bool SendF(int fd, const char *fmt, ...) __attribute__((format(printf, 2, 3)));
static bool SendF(int fd, const char *fmt, ...) {
    char buf[512];
    va_list args;
    va_start(args, fmt);
    vsnprintf(buf, sizeof(buf), fmt, args);
    va_end(args);
    return SendAll(fd, buf, strlen(buf));
}

// Waits for the next command line. Returns false when the connection should close:
// the client left, was idle too long, or another client is waiting while this one is idle.
static bool NextLine(Conn &c, int listenFd, std::string &line) {
    int idleMs = 0;
    while (sRun) {
        size_t nl = c.inbuf.find('\n');
        if (nl != std::string::npos) {
            line = c.inbuf.substr(0, nl);
            c.inbuf.erase(0, nl + 1);
            while (!line.empty() && (line.back() == '\r' || line.back() == ' ')) line.pop_back();
            return true;
        }
        if (c.inbuf.size() > MAX_LINE) return false;

        fd_set fds;
        FD_ZERO(&fds);
        FD_SET(c.fd, &fds);
        FD_SET(listenFd, &fds);
        int maxFd = c.fd > listenFd ? c.fd : listenFd;
        timeval tv{};
        tv.tv_sec  = 0;
        tv.tv_usec = 200000;
        int r = select(maxFd + 1, &fds, nullptr, nullptr, &tv);
        if (r < 0) return false;
        if (r == 0) {
            idleMs += 200;
            if (idleMs >= 60000) return false; // idle for a minute
            continue;
        }
        if (FD_ISSET(c.fd, &fds)) {
            char buf[4096];
            int n = recv(c.fd, buf, sizeof(buf), 0);
            if (n <= 0) return false;
            c.inbuf.append(buf, (size_t) n);
            idleMs = 0;
            continue;
        }
        // Only the listen socket is ready: a new client is waiting and this one is idle.
        if (FD_ISSET(listenFd, &fds) && c.inbuf.empty()) return false;
    }
    return false;
}

static std::vector<std::string> Split(const std::string &s) {
    std::vector<std::string> out;
    size_t i = 0;
    while (i < s.size()) {
        while (i < s.size() && (s[i] == ' ' || s[i] == '\t')) i++;
        size_t j = i;
        while (j < s.size() && s[j] != ' ' && s[j] != '\t') j++;
        if (j > i) out.push_back(s.substr(i, j - i));
        i = j;
    }
    return out;
}

static bool ParseHex(const std::string &s, uint32_t &out) {
    if (s.empty()) return false;
    const char *p = s.c_str();
    if (s.size() > 2 && p[0] == '0' && (p[1] == 'x' || p[1] == 'X')) p += 2;
    if (*p == 0 || strlen(p) > 8) return false;
    char *end = nullptr;
    unsigned long v = strtoul(p, &end, 16);
    if (end == nullptr || *end != 0) return false;
    out = (uint32_t) v;
    return true;
}

static bool ParseSignedHex(const std::string &s, int64_t &out) {
    if (!s.empty() && s[0] == '-') {
        uint32_t v;
        if (!ParseHex(s.substr(1), v)) return false;
        out = -(int64_t) v;
        return true;
    }
    uint32_t v;
    if (!ParseHex(s, v)) return false;
    out = v;
    return true;
}

static int HexNibble(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    return -1;
}

static const char HEXCHARS[] = "0123456789ABCDEF";

// ------------------------------------------------------------------ commands

static void CmdRead(int fd, const std::vector<std::string> &a, int bits) {
    uint32_t addr;
    const char *name = bits == 32 ? "READ32" : bits == 16 ? "READ16" : "READ8";
    if (a.size() < 2 || !ParseHex(a[1], addr)) { SendF(fd, "ERR USAGE %s ADDRESS\n", name); return; }
    uint32_t size = (uint32_t) bits / 8;
    if (addr % size != 0) { SendStr(fd, "ERR UNALIGNED_ADDRESS\n"); return; }
    if (!RangeValid(addr, size)) { SendStr(fd, "ERR BAD_ADDRESS\n"); return; }
    if (bits == 32) SendF(fd, "OK %08X\n", (unsigned) Read32(addr));
    else if (bits == 16) SendF(fd, "OK %04X\n", (unsigned) Read16(addr));
    else SendF(fd, "OK %02X\n", (unsigned) Read8(addr));
}

static void CmdWrite(int fd, const std::vector<std::string> &a, int bits, bool forceKernel) {
    uint32_t addr, value;
    const char *name = forceKernel ? "WRITECODE" : bits == 32 ? "WRITE32" : bits == 16 ? "WRITE16" : "WRITE8";
    if (a.size() < 3 || !ParseHex(a[1], addr)) { SendF(fd, "ERR USAGE %s ADDRESS VALUE\n", name); return; }
    if (!ParseHex(a[2], value)) { SendStr(fd, "ERR BAD_VALUE\n"); return; }
    uint32_t size = (uint32_t) bits / 8;
    if (addr % size != 0) { SendStr(fd, "ERR UNALIGNED_ADDRESS\n"); return; }
    if (!RangeValid(addr, size)) { SendStr(fd, "ERR BAD_ADDRESS\n"); return; }

    bool ok;
    if (forceKernel) {
        uint8_t b[4] = {(uint8_t) (value >> 24), (uint8_t) (value >> 16), (uint8_t) (value >> 8), (uint8_t) value};
        ok = KernelWriteBytes(addr, b, 4);
    } else if (bits == 32) ok = Write32(addr, value);
    else if (bits == 16) ok = Write16(addr, (uint16_t) value);
    else ok = Write8(addr, (uint8_t) value);
    if (!ok) {
        if (sLastKernelError) SendF(fd, "ERR CODE_WRITE_REFUSED %u %s\n", (unsigned) sLastKernelError, sKernelInfo);
        else SendStr(fd, "ERR WRITE_FAILED\n");
        return;
    }

    if (bits == 32) SendF(fd, "OK WROTE %08X READBACK %08X\n", (unsigned) value, (unsigned) Read32(addr));
    else if (bits == 16) SendF(fd, "OK WROTE %04X READBACK %04X\n", (unsigned) (value & 0xFFFF), (unsigned) Read16(addr));
    else SendF(fd, "OK WROTE %02X READBACK %02X\n", (unsigned) (value & 0xFF), (unsigned) Read8(addr));
}

static void CmdWriteHex(int fd, const std::vector<std::string> &a) {
    uint32_t addr;
    if (a.size() < 3 || !ParseHex(a[1], addr)) { SendStr(fd, "ERR USAGE WRITEHEX ADDRESS HEXBYTES\n"); return; }
    const std::string &h = a[2];
    if (h.size() % 2 != 0 || h.empty()) { SendStr(fd, "ERR BAD_VALUE\n"); return; }
    std::vector<uint8_t> bytes(h.size() / 2);
    for (size_t i = 0; i < bytes.size(); i++) {
        int hi = HexNibble(h[i * 2]), lo = HexNibble(h[i * 2 + 1]);
        if (hi < 0 || lo < 0) { SendStr(fd, "ERR BAD_VALUE\n"); return; }
        bytes[i] = (uint8_t) ((hi << 4) | lo);
    }
    if (!RangeValid(addr, (uint32_t) bytes.size())) { SendStr(fd, "ERR BAD_ADDRESS\n"); return; }
    if (!WriteBytes(addr, bytes.data(), (uint32_t) bytes.size())) {
        if (sLastKernelError) SendF(fd, "ERR CODE_WRITE_REFUSED %u %s\n", (unsigned) sLastKernelError, sKernelInfo);
        else SendStr(fd, "ERR WRITE_FAILED\n");
        return;
    }
    SendF(fd, "OK WROTE %u BYTES\n", (unsigned) bytes.size());
}

static void CmdReadMany(int fd, const std::vector<std::string> &a) {
    if (a.size() < 2) { SendStr(fd, "ERR USAGE READMANY ADDRESS [ADDRESS ...]\n"); return; }
    if (a.size() > 1025) { SendStr(fd, "ERR TOO_MANY\n"); return; }
    std::string out = "OK";
    char buf[16];
    for (size_t i = 1; i < a.size(); i++) {
        uint32_t addr;
        if (ParseHex(a[i], addr) && (addr & 3) == 0 && RangeValid(addr, 4)) {
            snprintf(buf, sizeof(buf), " %08X", (unsigned) Read32(addr));
            out += buf;
        } else {
            out += " --------";
        }
    }
    out += "\n";
    SendStr(fd, out);
}

static void CmdPointer(int fd, const std::vector<std::string> &a) {
    uint32_t addr;
    if (a.size() < 2 || !ParseHex(a[1], addr)) { SendStr(fd, "ERR USAGE POINTER BASE [OFFSET ...]\n"); return; }
    for (size_t i = 2; i < a.size(); i++) {
        int64_t off;
        if (!ParseSignedHex(a[i], off)) { SendStr(fd, "ERR BAD_OFFSET\n"); return; }
        if ((addr & 3) != 0 || !RangeValid(addr, 4)) { SendF(fd, "ERR BAD_POINTER STEP %u AT %08X\n", (unsigned) (i - 1), (unsigned) addr); return; }
        addr = (uint32_t) ((int64_t) Read32(addr) + off);
    }
    if ((addr & 3) != 0 || !RangeValid(addr, 4)) { SendF(fd, "OK %08X --------\n", (unsigned) addr); return; }
    SendF(fd, "OK %08X %08X\n", (unsigned) addr, (unsigned) Read32(addr));
}

static bool ParseRange(int fd, const std::string &s, const std::string &e, uint32_t &start, uint32_t &end) {
    if (!ParseHex(s, start)) { SendStr(fd, "ERR BAD_START\n"); return false; }
    if (!ParseHex(e, end)) { SendStr(fd, "ERR BAD_END\n"); return false; }
    if (end <= start) { SendStr(fd, "ERR BAD_RANGE\n"); return false; }
    return true;
}

// Calls fn(pageStart, pageEnd) for every readable 4 KB page in [start, end).
template <typename F>
static uint32_t ForEachReadablePage(uint32_t start, uint32_t end, F fn) {
    uint32_t reads = 0;
    uint64_t p = start;
    while (p < end && sRun) {
        uint64_t pageEnd = (p & ~0xFFFULL) + 0x1000;
        if (pageEnd > end) pageEnd = end;
        if (OSIsAddressValid((uint32_t) p)) {
            reads++;
            if (!fn((uint32_t) p, (uint32_t) pageEnd)) break;
        }
        p = pageEnd;
    }
    return reads;
}

static void CmdSearch32(int fd, const std::vector<std::string> &a) {
    if (a.size() < 4) { SendStr(fd, "ERR USAGE SEARCH32 START END VALUE [MAX_RESULTS]\n"); return; }
    uint32_t start, end, value, maxResults = DEFAULT_RESULTS;
    if (!ParseRange(fd, a[1], a[2], start, end)) return;
    if (!ParseHex(a[3], value)) { SendStr(fd, "ERR BAD_VALUE\n"); return; }
    if (a.size() > 4) {
        char *e = nullptr;
        unsigned long m = strtoul(a[4].c_str(), &e, 10);
        if (e == nullptr || *e != 0 || m == 0) { SendStr(fd, "ERR BAD_MAX_RESULTS\n"); return; }
        maxResults = (uint32_t) m;
    }
    start &= ~3u;
    SendF(fd, "OK SEARCH32 START %08X END %08X VALUE %08X MAX %u\n", (unsigned) start, (unsigned) end, (unsigned) value, (unsigned) maxResults);
    std::string out;
    uint32_t matches = 0;
    bool limit = false;
    char buf[16];
    uint32_t reads = ForEachReadablePage(start, end, [&](uint32_t ps, uint32_t pe) {
        for (uint32_t x = (ps + 3) & ~3u; x + 4 <= pe; x += 4) {
            if (Read32(x) != value) continue;
            snprintf(buf, sizeof(buf), "%08X\n", (unsigned) x);
            out += buf;
            if (++matches >= maxResults) { limit = true; return false; }
        }
        if (out.size() > 0x8000) { SendStr(fd, out); out.clear(); }
        return true;
    });
    if (limit) out += "LIMIT\n";
    SendStr(fd, out);
    SendF(fd, "END MATCHES %u READS %u\n", (unsigned) matches, (unsigned) reads);
}

static void CmdSearchRange(int fd, const std::vector<std::string> &a) {
    if (a.size() < 6) { SendStr(fd, "ERR USAGE SEARCHRANGE START END MIN MAX TYPE [MAX_RESULTS]  (TYPE: U32 S32 F32 U16 U8)\n"); return; }
    uint32_t start, end, maxResults = DEFAULT_RESULTS;
    if (!ParseRange(fd, a[1], a[2], start, end)) return;
    std::string type = a[5];
    for (auto &ch : type) ch = (char) toupper((unsigned char) ch);
    int step;
    if (type == "U32" || type == "S32" || type == "F32") step = 4;
    else if (type == "U16") step = 2;
    else if (type == "U8") step = 1;
    else { SendStr(fd, "ERR BAD_TYPE (use U32 S32 F32 U16 U8)\n"); return; }

    float fmin = 0, fmax = 0;
    uint32_t umin = 0, umax = 0;
    int32_t smin = 0, smax = 0;
    if (type == "F32") {
        char *e1 = nullptr, *e2 = nullptr;
        fmin = strtof(a[3].c_str(), &e1);
        fmax = strtof(a[4].c_str(), &e2);
        if (e1 == nullptr || *e1 != 0 || e2 == nullptr || *e2 != 0) { SendStr(fd, "ERR BAD_VALUE\n"); return; }
        if (fmin > fmax) { float t = fmin; fmin = fmax; fmax = t; }
    } else if (type == "S32") {
        int64_t v1, v2;
        if (!ParseSignedHex(a[3], v1) || !ParseSignedHex(a[4], v2)) { SendStr(fd, "ERR BAD_VALUE\n"); return; }
        smin = (int32_t) v1;
        smax = (int32_t) v2;
        if (smin > smax) { int32_t t = smin; smin = smax; smax = t; }
    } else {
        if (!ParseHex(a[3], umin) || !ParseHex(a[4], umax)) { SendStr(fd, "ERR BAD_VALUE\n"); return; }
        if (umin > umax) { uint32_t t = umin; umin = umax; umax = t; }
    }
    if (a.size() > 6) {
        char *e = nullptr;
        unsigned long m = strtoul(a[6].c_str(), &e, 10);
        if (e == nullptr || *e != 0 || m == 0) { SendStr(fd, "ERR BAD_MAX_RESULTS\n"); return; }
        maxResults = (uint32_t) m;
    }
    start &= ~(uint32_t) (step - 1);
    const int mode = type == "U32" ? 0 : type == "S32" ? 1 : type == "F32" ? 2 : 3; // 3 = U16/U8

    SendF(fd, "OK SEARCHRANGE START %08X END %08X TYPE %s MAX %u\n", (unsigned) start, (unsigned) end, type.c_str(), (unsigned) maxResults);
    std::string out;
    uint32_t matches = 0;
    bool limit = false;
    char buf[24];
    ForEachReadablePage(start, end, [&](uint32_t ps, uint32_t pe) {
        uint32_t x = (ps + (uint32_t) step - 1) & ~(uint32_t) (step - 1);
        for (; x + (uint32_t) step <= pe; x += (uint32_t) step) {
            uint32_t raw;
            bool hit;
            if (step == 4) {
                raw = Read32(x);
                if (mode == 2) {
                    float f;
                    memcpy(&f, &raw, 4);
                    hit = !std::isnan(f) && f >= fmin && f <= fmax;
                } else if (mode == 1) {
                    int32_t s = (int32_t) raw;
                    hit = s >= smin && s <= smax;
                } else hit = raw >= umin && raw <= umax;
            } else if (step == 2) {
                raw = Read16(x);
                hit = raw >= umin && raw <= umax;
            } else {
                raw = Read8(x);
                hit = raw >= umin && raw <= umax;
            }
            if (!hit) continue;
            snprintf(buf, sizeof(buf), "%08X %08X\n", (unsigned) x, (unsigned) raw);
            out += buf;
            if (++matches >= maxResults) { limit = true; return false; }
        }
        if (out.size() > 0x8000) {
            if (!SendStr(fd, out)) return false;
            out.clear();
        }
        return true;
    });
    if (limit) out += "LIMIT\n";
    SendStr(fd, out);
    SendF(fd, "END MATCHES %u\n", (unsigned) matches);
}

static void CmdDump(int fd, const std::vector<std::string> &a, bool binary) {
    uint32_t start, length;
    if (a.size() < 3 || !ParseHex(a[1], start)) { SendStr(fd, binary ? "ERR USAGE DUMPBIN START LENGTH\n" : "ERR USAGE DUMP START LENGTH\n"); return; }
    if (!ParseHex(a[2], length) || length == 0) { SendStr(fd, "ERR BAD_LENGTH\n"); return; }
    if (length > MAX_DUMP) { SendStr(fd, "ERR LENGTH_TOO_BIG\n"); return; }
    if (!RangeValid(start, length)) { SendStr(fd, "ERR BAD_ADDRESS\n"); return; }

    if (binary) {
        SendF(fd, "OK DUMPBIN START %08X LENGTH %08X\n", (unsigned) start, (unsigned) length);
        // Copy through a buffer so the game can't change bytes halfway through a send() call.
        static uint8_t chunk[0x10000];
        uint32_t done = 0;
        while (done < length) {
            uint32_t n = length - done > sizeof(chunk) ? sizeof(chunk) : length - done;
            memcpy(chunk, (const void *) (start + done), n);
            if (!SendAll(fd, (const char *) chunk, n)) return;
            done += n;
        }
        return;
    }

    SendF(fd, "OK DUMP START %08X LENGTH %08X\n", (unsigned) start, (unsigned) length);
    static char line[5 + 512 + 2];
    std::string out;
    out.reserve(0x12000);
    uint32_t done = 0;
    while (done < length) {
        uint32_t n = length - done > 256 ? 256 : length - done;
        const uint8_t *src = (const uint8_t *) (start + done);
        memcpy(line, "DATA ", 5);
        char *p = line + 5;
        for (uint32_t i = 0; i < n; i++) {
            uint8_t b = src[i];
            *p++ = HEXCHARS[b >> 4];
            *p++ = HEXCHARS[b & 15];
        }
        *p++ = '\n';
        out.append(line, (size_t) (p - line));
        done += n;
        if (out.size() >= 0x10000) {
            if (!SendStr(fd, out)) return;
            out.clear();
        }
    }
    SendStr(fd, out);
    SendF(fd, "END BYTES %u\n", (unsigned) length);
}

static void CmdMemMap(int fd) {
    SendStr(fd, "OK MEMMAP\n");
    std::string out;
    char buf[32];
    unsigned count = 0;
    const uint32_t areas[][2] = {{0x01000000, 0x60000000}, {0xF4000000, 0xF6000000}};
    for (auto &area : areas) {
        bool in = false;
        uint32_t runStart = 0;
        uint64_t prev = area[0];
        for (uint64_t p = area[0]; p < area[1]; p += 0x20000) { // 128 KB steps, edges refined to 4 KB
            bool ok = OSIsAddressValid((uint32_t) p);
            if (ok && !in) {
                uint64_t q = p;
                while (q > prev && q - 0x1000 >= area[0] && OSIsAddressValid((uint32_t) (q - 0x1000))) q -= 0x1000;
                in       = true;
                runStart = (uint32_t) q;
            }
            if (!ok && in) {
                uint64_t q = p > 0x20000 ? p - 0x20000 : p;
                if (q < runStart) q = runStart;
                while (q < p && OSIsAddressValid((uint32_t) q)) q += 0x1000;
                in = false;
                snprintf(buf, sizeof(buf), "%08X %08X\n", (unsigned) runStart, (unsigned) q);
                out += buf;
                count++;
            }
            prev = p;
        }
        if (in) {
            snprintf(buf, sizeof(buf), "%08X %08X\n", (unsigned) runStart, (unsigned) area[1]);
            out += buf;
            count++;
        }
    }
    out += "END MEMMAP " + std::to_string(count) + "\n";
    SendStr(fd, out);
}

static void CmdModules(int fd) {
    typedef int32_t (*GetNumberFn)();
    typedef BOOL (*GetInfoFn)(uint32_t, uint32_t, RplInfo *);
    auto getNumber = (GetNumberFn) CoreinitFunction("OSDynLoad_GetNumberOfRPLs");
    auto getInfo   = (GetInfoFn) CoreinitFunction("OSDynLoad_GetRPLInfo");
    if (!getNumber || !getInfo) { SendStr(fd, "ERR NOT_AVAILABLE\n"); return; }
    int32_t n = getNumber();
    if (n <= 0 || n > 512) { SendStr(fd, "ERR NOT_AVAILABLE\n"); return; }
    std::vector<RplInfo> infos((size_t) n);
    memset(infos.data(), 0, sizeof(RplInfo) * infos.size());
    if (!getInfo(0, (uint32_t) n, infos.data())) { SendStr(fd, "ERR NOT_AVAILABLE\n"); return; }

    std::string out = "OK MODULES " + std::to_string(n) + "\n";
    char buf[384];
    for (const RplInfo &r : infos) {
        const char *name = "?";
        if (r.name && OSIsAddressValid((uint32_t) r.name)) name = r.name;
        // Names can contain spaces or paths: keep only the file name, spaces -> '_'.
        char clean[128];
        const char *slash = strrchr(name, '/');
        if (slash) name = slash + 1;
        size_t k = 0;
        for (; name[k] && k < sizeof(clean) - 1; k++) clean[k] = name[k] == ' ' ? '_' : name[k];
        clean[k] = 0;
        snprintf(buf, sizeof(buf), "%s TEXT %08X %08X DATA %08X %08X READ %08X %08X\n", clean,
                 (unsigned) r.textAddr, (unsigned) r.textSize, (unsigned) r.dataAddr, (unsigned) r.dataSize,
                 (unsigned) r.readAddr, (unsigned) r.readSize);
        out += buf;
    }
    out += "END MODULES " + std::to_string(n) + "\n";
    SendStr(fd, out);
}

static void CmdSymbol(int fd, const std::vector<std::string> &a) {
    uint32_t addr;
    if (a.size() < 2 || !ParseHex(a[1], addr)) { SendStr(fd, "ERR USAGE SYMBOL ADDRESS\n"); return; }
    typedef uint32_t (*GetSymbolFn)(uint32_t, char *, uint32_t);
    auto getSymbol = (GetSymbolFn) CoreinitFunction("OSGetSymbolName");
    if (!getSymbol) { SendStr(fd, "ERR NOT_AVAILABLE\n"); return; }
    char name[256];
    memset(name, 0, sizeof(name));
    getSymbol(addr, name, sizeof(name) - 1);
    if (name[0] == 0) { SendStr(fd, "ERR NOT_FOUND\n"); return; }
    for (char *p = name; *p; p++) if (*p == '\n' || *p == '\r') *p = ' ';
    SendF(fd, "OK SYMBOL %08X %s\n", (unsigned) addr, name);
}

// Extra words after the needed ones (any order): 8|16|32  BTN=8000  MODE=HOLD|TOGGLE  ADDF
static void ParseActOptions(const std::vector<std::string> &a, size_t from, Activator &act, uint32_t *bits, uint32_t *kind) {
    for (size_t i = from; i < a.size(); i++) {
        std::string w = a[i];
        for (auto &ch : w) ch = (char) toupper((unsigned char) ch);
        if (w.rfind("BTN=", 0) == 0) act.btn = (uint32_t) strtoul(w.c_str() + 4, nullptr, 16);
        else if (w == "MODE=HOLD") act.mode = ACT_HOLD;
        else if (w == "MODE=TOGGLE") act.mode = ACT_TOGGLE;
        else if (w == "MODE=ALWAYS") act.mode = ACT_ALWAYS;
        else if (w == "ADDF" && kind) *kind = KIND_ADDF;
        else if (bits && (w == "8" || w == "16" || w == "32")) *bits = (uint32_t) strtoul(w.c_str(), nullptr, 10);
    }
    if (act.btn == 0) act.mode = ACT_ALWAYS;
    else if (act.mode == ACT_ALWAYS) act.mode = ACT_HOLD;   // buttons given = hold, unless TOGGLE
}

static const char *ModeName(uint32_t m) { return m == ACT_HOLD ? "HOLD" : m == ACT_TOGGLE ? "TOGGLE" : "ALWAYS"; }

static void CmdFreeze(int fd, const std::vector<std::string> &a) {
    uint32_t addr, value, bits = 32, kind = KIND_SET;
    Activator act;
    if (a.size() < 3 || !ParseHex(a[1], addr) || !ParseHex(a[2], value)) { SendStr(fd, "ERR USAGE FREEZE ADDRESS VALUE [8|16|32] [BTN=hex] [MODE=HOLD|TOGGLE] [ADDF]\n"); return; }
    ParseActOptions(a, 3, act, &bits, &kind);
    if (kind == KIND_ADDF) bits = 32;
    if (addr % (bits / 8) != 0) { SendStr(fd, "ERR UNALIGNED_ADDRESS\n"); return; }
    if (IsCodeAddress(addr)) { SendStr(fd, "ERR CODE_ADDRESS (use WRITECODE once instead)\n"); return; }
    if (!RangeValid(addr, bits / 8)) { SendStr(fd, "ERR BAD_ADDRESS\n"); return; }
    OSLockMutex(&sFreezeMutex);
    int i = 0;
    // v6.3: same address is only replaced when the buttons AND the kind are the same too,
    // so "fly up on X" and "fly down on B" on one address can both run.
    for (; i < sFreezeCount; i++)
        if (sFreeze[i].addr == addr && sFreeze[i].act.btn == act.btn && sFreeze[i].kind == kind) break;
    if (i == sFreezeCount) {
        if (sFreezeCount >= MAX_FREEZE) { OSUnlockMutex(&sFreezeMutex); SendStr(fd, "ERR FREEZE_FULL\n"); return; }
        sFreezeCount++;
    }
    sFreeze[i] = {addr, value, bits, kind, act};
    int count = sFreezeCount;
    OSUnlockMutex(&sFreezeMutex);
    SendF(fd, "OK FROZEN %08X %08X %u ACTIVE %d BTN=%X MODE=%s%s\n", (unsigned) addr, (unsigned) value, (unsigned) bits, count,
          (unsigned) act.btn, ModeName(act.mode), kind == KIND_ADDF ? " ADDF" : "");
}

static void CmdUnfreeze(int fd, const std::vector<std::string> &a, bool all) {
    OSLockMutex(&sFreezeMutex);
    if (all) {
        sFreezeCount = 0;
        OSUnlockMutex(&sFreezeMutex);
        SendStr(fd, "OK UNFROZEN ALL\n");
        return;
    }
    uint32_t addr;
    if (a.size() < 2 || !ParseHex(a[1], addr)) { OSUnlockMutex(&sFreezeMutex); SendStr(fd, "ERR USAGE UNFREEZE ADDRESS\n"); return; }
    bool found = false;
    for (int i = 0; i < sFreezeCount;) {   // v6.3: removes every entry on this address
        if (sFreeze[i].addr != addr) { i++; continue; }
        sFreeze[i] = sFreeze[sFreezeCount - 1];
        sFreezeCount--;
        found = true;
    }
    int count = sFreezeCount;
    OSUnlockMutex(&sFreezeMutex);
    if (found) SendF(fd, "OK UNFROZEN %08X ACTIVE %d\n", (unsigned) addr, count);
    else SendStr(fd, "ERR NOT_FROZEN\n");
}

static void CmdFreezeList(int fd) {
    std::string out;
    char buf[96];
    OSLockMutex(&sFreezeMutex);
    int n = sFreezeCount;
    out = "OK FREEZELIST " + std::to_string(n) + "\n";
    for (int i = 0; i < n; i++) {
        snprintf(buf, sizeof(buf), "%08X %08X %u BTN=%X MODE=%s%s\n", (unsigned) sFreeze[i].addr, (unsigned) sFreeze[i].value, (unsigned) sFreeze[i].bits,
                 (unsigned) sFreeze[i].act.btn, ModeName(sFreeze[i].act.mode), sFreeze[i].kind == KIND_ADDF ? " ADDF" : "");
        out += buf;
    }
    OSUnlockMutex(&sFreezeMutex);
    out += "END FREEZELIST " + std::to_string(n) + "\n";
    SendStr(fd, out);
}

// Shows the physical addresses a code write would use, without writing anything.
static void CmdKInfo(int fd, const std::vector<std::string> &a) {
    uint32_t addr;
    if (a.size() < 2 || !ParseHex(a[1], addr)) { SendStr(fd, "ERR USAGE KINFO ADDRESS\n"); return; }
    uint8_t *buf = (uint8_t *) OSAllocFromSystem(0x1000, 0x40);
    uint32_t bufPhys = buf ? OSEffectiveToPhysical((uint32_t) buf) : 0;
    uint32_t back = 0, viaPhys = 0;
    bool backOk = false, dstOk = false;
    if (buf) {
        *(uint32_t *) buf = 0x12345678;
        DCFlushRange(buf, 4);
        backOk = ReadPhys32(bufPhys, back);
    }
    uint32_t dstPhys = OSEffectiveToPhysical(addr & ~3u);
    if (dstPhys) dstOk = ReadPhys32(dstPhys, viaPhys);
    uint32_t now = RangeValid(addr & ~3u, 4) ? Read32(addr & ~3u) : 0;
    SendF(fd, "OK KINFO ADDR %08X PHYS %08X VIAPHYS %s%08X NOW %08X BUF %08X BUFPHYS %08X BUFCHECK %s P2E %s\n",
          (unsigned) addr, (unsigned) dstPhys, dstOk ? "" : "?", (unsigned) viaPhys, (unsigned) now,
          (unsigned) (uint32_t) buf, (unsigned) bufPhys, backOk ? (back == 0x12345678 ? "OK" : "BAD") : "?",
          PhysToEffective() ? "yes" : "no");
    if (buf) OSFreeToSystem(buf);
}

// Small tests to find which step freezes (run in this order: FLUSH, SC, LIB).
//   KTEST FLUSH A : cache flush/invalidate on address A only (no copy)
//   KTEST SC      : kernel copy between two normal memory buffers, direct syscall
//   KTEST LIB     : the same through libkernel's KernelCopyData (the old way)
static void CmdKTest(int fd, const std::vector<std::string> &a) {
    if (a.size() < 2) { SendStr(fd, "ERR USAGE KTEST FLUSH A | KTEST SC | KTEST LIB\n"); return; }
    std::string what = a[1];
    for (auto &ch : what) ch = (char) toupper((unsigned char) ch);
    if (what == "FLUSH") {
        uint32_t addr;
        if (a.size() < 3 || !ParseHex(a[2], addr) || !RangeValid(addr & ~3u, 4)) { SendStr(fd, "ERR BAD_ADDRESS\n"); return; }
        DCFlushRange((void *) (addr & ~31u), 32);
        ICInvalidateRange((void *) (addr & ~31u), 32);
        SendF(fd, "OK KTEST FLUSH %08X\n", (unsigned) addr);
        return;
    }
    if (what != "SC" && what != "LIB") { SendStr(fd, "ERR USAGE KTEST FLUSH A | KTEST SC | KTEST LIB\n"); return; }
    uint8_t *buf = (uint8_t *) OSAllocFromSystem(0x100, 0x40);
    if (!buf) { SendStr(fd, "ERR NO_MEMORY\n"); return; }
    uint8_t *src = buf, *dst = buf + 0x40;
    for (int i = 0; i < 16; i++) { src[i] = (uint8_t) (0xA0 + i); dst[i] = 0; }
    DCFlushRange(buf, 0x100);
    uint32_t sp = OSEffectiveToPhysical((uint32_t) src), dp = OSEffectiveToPhysical((uint32_t) dst);
    if (!sp || !dp) { OSFreeToSystem(buf); SendStr(fd, "ERR NO_PHYS\n"); return; }
    if (what == "SC") SyscallKernelCopy(dp, sp, 16);
    else KernelCopyData(dp, sp, 16);
    DCInvalidateRange(dst, 32);
    bool ok = memcmp(src, dst, 16) == 0;
    SendF(fd, "OK KTEST %s %s (src %08X dst %08X)\n", what.c_str(), ok ? "COPIED" : "NOT_COPIED", (unsigned) sp, (unsigned) dp);
    OSFreeToSystem(buf);
}

// ------------------------------------------------------------------ v6 commands

// COPY ID SRC DST COUNT [OX OY OZ] [BTN=hex] [MODE=HOLD|TOGGLE]
static void CmdCopy(int fd, const std::vector<std::string> &a) {
    if (a.size() < 5) { SendStr(fd, "ERR USAGE COPY ID SRC DST COUNT [OX OY OZ] [BTN=hex] [MODE=HOLD|TOGGLE]\n"); return; }
    CopyEntry c{};
    c.id = (int) strtol(a[1].c_str(), nullptr, 10);
    if (!ParsePath(a[2], c.src) || !ParsePath(a[3], c.dst)) { SendStr(fd, "ERR BAD_ADDRESS\n"); return; }
    c.count = (uint32_t) strtoul(a[4].c_str(), nullptr, 10);
    if (c.count < 1 || c.count > 3) { SendStr(fd, "ERR COUNT_1_TO_3\n"); return; }
    size_t next = 5;
    c.useOff = false;
    for (int k = 0; k < 3; k++) {
        c.off[k] = 0.0f;
        if (next < a.size() && a[next].find('=') == std::string::npos) {
            c.off[k] = strtof(a[next].c_str(), nullptr);
            next++;
            c.useOff = true;
        }
    }
    ParseActOptions(a, next, c.act, nullptr, nullptr);
    if (IsCodeAddress(c.dst.base) && c.dst.count == 0) { SendStr(fd, "ERR CODE_ADDRESS\n"); return; }
    OSLockMutex(&sFreezeMutex);
    int i = 0;
    for (; i < sCopyCount; i++) if (sCopy[i].id == c.id) break;
    if (i == sCopyCount) {
        if (sCopyCount >= MAX_COPY) { OSUnlockMutex(&sFreezeMutex); SendStr(fd, "ERR COPY_FULL\n"); return; }
        sCopyCount++;
    }
    sCopy[i] = c;
    int n = sCopyCount;
    OSUnlockMutex(&sFreezeMutex);
    SendF(fd, "OK COPY %d ACTIVE %d BTN=%X MODE=%s\n", c.id, n, (unsigned) c.act.btn, ModeName(c.act.mode));
}

static void CmdUncopy(int fd, const std::vector<std::string> &a, bool all) {
    OSLockMutex(&sFreezeMutex);
    if (all) { sCopyCount = 0; OSUnlockMutex(&sFreezeMutex); SendStr(fd, "OK COPYCLEAR\n"); return; }
    int id = a.size() > 1 ? (int) strtol(a[1].c_str(), nullptr, 10) : -1;
    bool found = false;
    for (int i = 0; i < sCopyCount; i++) {
        if (sCopy[i].id != id) continue;
        sCopy[i] = sCopy[sCopyCount - 1];
        sCopyCount--;
        found = true;
        break;
    }
    int n = sCopyCount;
    OSUnlockMutex(&sFreezeMutex);
    if (found) SendF(fd, "OK UNCOPY %d ACTIVE %d\n", id, n);
    else SendStr(fd, "ERR NOT_FOUND\n");
}

static void CmdCopyList(int fd) {
    std::string out;
    char buf[160];
    OSLockMutex(&sFreezeMutex);
    int n = sCopyCount;
    out = "OK COPYLIST " + std::to_string(n) + "\n";
    for (int i = 0; i < n; i++) {
        const CopyEntry &c = sCopy[i];
        snprintf(buf, sizeof(buf), "%d SRC=%08X DST=%08X COUNT=%u ON=%d BTN=%X MODE=%s\n", c.id, (unsigned) ResolvePath(c.src), (unsigned) ResolvePath(c.dst),
                 (unsigned) c.count, (c.act.mode != ACT_TOGGLE || c.act.toggledOn) ? 1 : 0, (unsigned) c.act.btn, ModeName(c.act.mode));
        out += buf;
    }
    OSUnlockMutex(&sFreezeMutex);
    out += "END COPYLIST\n";
    SendStr(fd, out);
}

static bool ParseReg(std::string t, int &reg) {   // "r3", "3" or "LR" (= 32)
    for (auto &ch : t) ch = (char) toupper((unsigned char) ch);
    if (t == "LR") { reg = 32; return true; }
    if (!t.empty() && t[0] == 'R') t = t.substr(1);
    if (t.empty() || t.size() > 2 || t.find_first_not_of("0123456789") != std::string::npos) return false;
    int n = atoi(t.c_str());
    if (n > 31) return false;
    reg = n;
    return true;
}

// BPSET ADDRESS R|W|RW|X [NOREARM] [MEM ...] [COND ...] [SPLIT ...]
static void CmdBpSet(int fd, const std::vector<std::string> &a) {
    uint32_t addr;
    if (a.size() < 2 || !ParseHex(a[1], addr)) { SendStr(fd, "ERR USAGE BPSET ADDRESS [R|W|RW|X] [NOREARM]\n"); return; }
    std::string m = a.size() > 2 ? a[2] : "W";
    for (auto &ch : m) ch = (char) toupper((unsigned char) ch);
    bool rearm = true;
    int memReg = -1; int32_t memOff = 0; uint32_t memLen = 0;
    int condReg = -1, condOp = 0, splitReg = -1; bool condMem = false; int32_t condOff = 0; uint32_t condVal = 0;
    for (size_t i = 2; i < a.size(); i++) {
        std::string w = a[i];
        for (auto &ch : w) ch = (char) toupper((unsigned char) ch);
        if (w == "NOREARM") rearm = false;
        if (w == "SPLIT") {
            if (i + 1 >= a.size() || !ParseReg(a[i + 1], splitReg)) { SendStr(fd, "ERR BAD_SPLIT (example: SPLIT r3)\n"); return; }
        }
        if (w == "COND") {   // COND rN OP VALUE  or  COND @rN[+OFF|-OFF] OP VALUE
            bool good = i + 3 < a.size() && ParseHex(a[i + 3], condVal);
            if (good) {
                std::string t = a[i + 1], op = a[i + 2];
                for (auto &ch : op) ch = (char) toupper((unsigned char) ch);
                condMem = !t.empty() && t[0] == '@';
                if (condMem) t = t.substr(1);
                size_t p = t.find_first_of("+-");
                if (p != std::string::npos) {
                    uint32_t o = 0;
                    good = condMem && ParseHex(t.substr(p + 1), o);
                    condOff = t[p] == '-' ? -(int32_t) o : (int32_t) o;
                    t = t.substr(0, p);
                }
                condOp = op == "EQ" ? 0 : (op == "NE" ? 1 : (op == "GT" ? 2 : (op == "LT" ? 3 : -1)));
                good = good && condOp >= 0 && ParseReg(t, condReg);
            }
            if (!good) { SendStr(fd, "ERR BAD_COND (example: COND r3 EQ 12345678)\n"); return; }
        }
        if (w == "MEM" && i + 2 < a.size()) {   // MEM rN LEN [+OFF|-OFF]  (LEN and OFF hex)
            std::string r = a[i + 1];
            if (!r.empty() && (r[0] == 'r' || r[0] == 'R')) r = r.substr(1);
            int rn = atoi(r.c_str());
            uint32_t ln = 0;
            if (rn >= 0 && rn <= 31 && ParseHex(a[i + 2], ln)) {
                memReg = rn; memLen = ln > 256 ? 256 : ln;
                if (i + 3 < a.size() && (a[i + 3][0] == '+' || a[i + 3][0] == '-')) {
                    uint32_t o = 0;
                    if (ParseHex(a[i + 3].substr(1), o)) memOff = a[i + 3][0] == '-' ? -(int32_t) o : (int32_t) o;
                }
            }
        }
    }
    bool exec = m == "X";
    if (exec) {
        if (!IsCodeAddress(addr) || (addr & 3)) { SendStr(fd, "ERR BAD_ADDRESS (X needs a code address)\n"); return; }
    } else if (IsCodeAddress(addr) || !RangeValid(addr, 4)) { SendStr(fd, "ERR BAD_ADDRESS (use a data address, not code)\n"); return; }
    if (!BpInstall()) { SendStr(fd, "ERR NO_DABR (could not install the kernel function)\n"); return; }
    BpOff();
    sSwAddr = 0;
    if (exec) {
        const char *err = SwPrepare(addr);
        if (err) { SendF(fd, "ERR CODE_BP %s\n", err); return; }
    }
    sHitCount = 0;
    sBpTotal  = 0;
    sBpExec   = exec;
    sBpRead   = !exec && m.find('R') != std::string::npos;
    sBpWrite  = !exec && m.find('W') != std::string::npos;
    if (!exec && !sBpRead && !sBpWrite) sBpWrite = true;
    sBpRearm = rearm;
    sMemReg = -1;            // no copying during the self-test
    sCondReg = -1; sSplitReg = -1; sBpSkipped = 0;

    // Self-test (data breakpoints only): arm as READ, read the address ourselves, see if our catcher runs.
    const char *selftest = "SKIPPED";
    if (!exec) {
        bool wantR = sBpRead, wantW = sBpWrite;
        sBpRead = true; sBpWrite = false; sBpRearm = false;
        sBpAddr = addr;
        uint32_t before = sDsiCalls;
        BpArm();
        volatile uint32_t probe = *(volatile uint32_t *) (addr & ~3u);
        (void) probe;
        OSSleepTicks(OSMillisecondsToTicks(2));
        bool fired = sDsiCalls != before;
        BpOff();
        selftest = fired ? "OK" : "NONE";
        sHitCount = 0; sBpTotal = 0;
        sBpRead = wantR; sBpWrite = wantW;
        sBpRearm = rearm;
    }
    sMemOff = memOff; sMemLen = memLen; sMemReg = memReg;
    sCondMem = condMem; sCondOff = condOff; sCondOp = condOp; sCondVal = condVal; sCondReg = condReg;
    sSplitReg = splitReg;
    sBpAddr = addr;
    BpArm();
    SendF(fd, "OK BPSET %08X %s%s%s%s DABR=%d SELFTEST=%s MEM=%d COND=%d SPLIT=%d STEP=%d\n", (unsigned) addr, exec ? "X" : "", sBpRead ? "R" : "", sBpWrite ? "W" : "",
          rearm ? "" : " NOREARM", (int) sDabrResult, selftest, memReg >= 0 ? (int) memLen : 0,
          condReg >= 0 ? 1 : 0, splitReg, exec && sStepOk ? 1 : 0);
}

static void CmdBpInfo(int fd) {
    SendF(fd, "OK BPINFO PATCHED %d DSI %u BRK %u ARMED %d BP %08X MODE %s TOTAL %u\n", sSyscallsPatched ? 1 : 0, (unsigned) sDsiCalls,
          (unsigned) sBrkCalls, sBpArmed ? 1 : 0, (unsigned) sBpAddr, sBpExec ? "X" : (sBpRead && sBpWrite ? "RW" : (sBpRead ? "R" : "W")),
          (unsigned) sBpTotal);
}

static void CmdBpHits(int fd) {
    std::string out;
    char buf[192];
    int n = sHitCount;
    snprintf(buf, sizeof(buf), "OK BPHITS %d TOTAL %u ARMED %d BP %08X DABR %d DSI %u BRK %u SKIPPED %u\n", n, (unsigned) sBpTotal, sBpArmed ? 1 : 0, (unsigned) sBpAddr, (int) sDabrResult, (unsigned) sDsiCalls, (unsigned) sBrkCalls, (unsigned) sBpSkipped);
    out = buf;
    for (int i = 0; i < n; i++) {
        const BpHit &h = sHits[i];
        snprintf(buf, sizeof(buf), "HIT %08X LR %08X DAR %08X COUNT %u", (unsigned) h.srr0, (unsigned) h.lr, (unsigned) h.dar, (unsigned) h.count);
        out += buf;
        for (int r = 0; r < 32; r++) {
            snprintf(buf, sizeof(buf), " %08X", (unsigned) h.gpr[r]);
            out += buf;
        }
        out += "\n";
        if (sMemReg >= 0) {   // v0.8.3: "MEM index address length hexbytes" (length 0 = address not readable)
            snprintf(buf, sizeof(buf), "MEM %d %08X %u ", i, (unsigned) h.memAddr, (unsigned) h.memLen);
            out += buf;
            static const char *hx = "0123456789ABCDEF";
            for (uint32_t k = 0; k < h.memLen; k++) { out += hx[h.mem[k] >> 4]; out += hx[h.mem[k] & 15]; }
            out += "\n";
        }
    }
    out += "END BPHITS\n";
    SendStr(fd, out);
}


// SCREEN [TV|DRC] [W] [H] [RGBA|565|JPG] [quality] [G] -> "OK SCREEN w h srcW srcH srgb bytes fmt ms\n" + picture
//   RGBA: w*h*4 bytes (R,G,B,A).  565: w*h*2 bytes (big endian).  JPG (v0.8.2): a JPEG file, about 10x smaller = much less delay.
//   G (v0.8.2): brighten (linear -> sRGB) on the Wii U before sending.  ms = time the Wii U needed (capture + shrink + JPEG).
//   Shrinking averages the pixels and runs here, not in the game thread.
static uint8_t *sJpgBuf = nullptr, *sJpgRgb = nullptr;
static uint32_t sJpgBufSize = 0, sJpgRgbSize = 0, sJpgLen = 0;
static bool sJpgFull = false;
static void JpgPut(unsigned char b) {
    if (sJpgLen < sJpgBufSize) sJpgBuf[sJpgLen++] = b;
    else sJpgFull = true;
}
static uint8_t sGammaLut[256];
static bool sGammaReady = false;
static void ScrGammaPrep() {
    if (sGammaReady) return;
    for (int i = 0; i < 256; i++) {
        double c = i / 255.0;
        double v = c <= 0.0031308 ? 12.92 * c : 1.055 * pow(c, 1.0 / 2.4) - 0.055;
        int o = (int) (v * 255.0 + 0.5);
        sGammaLut[i] = (uint8_t) (o < 0 ? 0 : (o > 255 ? 255 : o));
    }
    sGammaReady = true;
}
static bool ScrEnsure(uint8_t *&buf, uint32_t &size, uint32_t need) {
    if (need <= size && buf) return true;
    if (buf) MEMFreeToMappedMemory(buf);
    buf = (uint8_t *) MEMAllocFromMappedMemoryEx(need, 0x40);
    size = buf ? need : 0;
    return buf != nullptr;
}

static void ScrFreeJpg() {
    if (sJpgBuf) MEMFreeToMappedMemory(sJpgBuf);
    if (sJpgRgb) MEMFreeToMappedMemory(sJpgRgb);
    sJpgBuf = sJpgRgb = nullptr;
    sJpgBufSize = sJpgRgbSize = 0;
}

static void CmdScreen(int fd, const std::vector<std::string> &a) {
    OSTime t0 = OSGetTime();
    int target = 1;
    uint32_t w = 320, h = 180;
    int fmt = 0;   // 0 RGBA, 1 565, 2 JPG
    int quality = 60;
    bool gamma = false;
    if (a.size() > 1) { std::string t = a[1]; for (auto &ch : t) ch = (char) toupper((unsigned char) ch); if (t == "DRC" || t == "GAMEPAD") target = 2; }
    if (a.size() > 3) { w = (uint32_t) strtoul(a[2].c_str(), nullptr, 10); h = (uint32_t) strtoul(a[3].c_str(), nullptr, 10); }
    if (a.size() > 4) { if (a[4] == "565") fmt = 1; else if (a[4] == "JPG") fmt = 2; }
    if (a.size() > 5) { quality = atoi(a[5].c_str()); if (quality < 10) quality = 10; if (quality > 95) quality = 95; }
    if (a.size() > 6 && a[6] == "G") gamma = true;
    if (w < 16) w = 16;
    if (h < 9) h = 9;
    if (w > SCR_MAX_W) w = SCR_MAX_W;
    if (h > SCR_MAX_H) h = SCR_MAX_H;
    sScrReady = 0;
    OSMemoryBarrier();
    sScrWant = target;
    for (int i = 0; i < 400 && sScrReady == 0; i++) OSSleepTicks(OSMillisecondsToTicks(2));   // up to ~1 s
    int r = sScrReady;
    sScrWant = 0;
    if (r == 0) { SendStr(fd, "ERR SCREEN no picture (game paused or not drawing to that screen?)\n"); return; }
    if (r == -1) { SendStr(fd, "ERR SCREEN could not get GPU memory\n"); return; }
    if (r == -2) { SendStr(fd, "ERR SCREEN anti-aliased picture not supported yet\n"); return; }
    uint32_t sw = sScrSrcW, sh = sScrSrcH;
    if (w > sw) w = sw;
    if (h > sh) h = sh;
    if (gamma) ScrGammaPrep();
    uint32_t bpp = fmt == 1 ? 2 : (fmt == 2 ? 3 : 4);
    uint8_t *dst;
    if (fmt == 2) { if (!ScrEnsure(sJpgRgb, sJpgRgbSize, w * h * 3)) { SendStr(fd, "ERR SCREEN no memory\n"); return; } dst = sJpgRgb; }
    else { if (!ScrEnsure(sScrOut, sScrOutSize, w * h * bpp)) { SendStr(fd, "ERR SCREEN no memory\n"); return; } dst = sScrOut; }
    const uint32_t *in = (const uint32_t *) sScrCopy.image;
    uint32_t pitch = sScrCopy.pitch;
    // Average up to 4x4 source pixels per output pixel.
    uint32_t stepX = sw / w, stepY = sh / h;
    if (stepX < 1) stepX = 1;
    if (stepY < 1) stepY = 1;
    uint32_t sx = stepX > 4 ? 4 : stepX, sy = stepY > 4 ? 4 : stepY;
    uint32_t n = sx * sy;
    for (uint32_t y = 0; y < h; y++) {
        uint32_t y0 = (uint32_t) (((uint64_t) y * sh) / h);
        for (uint32_t x = 0; x < w; x++) {
            uint32_t x0 = (uint32_t) (((uint64_t) x * sw) / w);
            uint32_t rr = 0, gg = 0, bb = 0;
            for (uint32_t dy = 0; dy < sy; dy++) {
                const uint32_t *row = in + (size_t) (y0 + dy) * pitch + x0;
                for (uint32_t dx = 0; dx < sx; dx++) {
                    uint32_t p = row[dx];
                    rr += p >> 24; gg += (p >> 16) & 0xFF; bb += (p >> 8) & 0xFF;
                }
            }
            rr /= n; gg /= n; bb /= n;
            if (gamma) { rr = sGammaLut[rr]; gg = sGammaLut[gg]; bb = sGammaLut[bb]; }
            size_t o = (size_t) y * w + x;
            if (fmt == 1) ((uint16_t *) dst)[o] = (uint16_t) (((rr >> 3) << 11) | ((gg >> 2) << 5) | (bb >> 3));
            else if (fmt == 2) { dst[o * 3] = (uint8_t) rr; dst[o * 3 + 1] = (uint8_t) gg; dst[o * 3 + 2] = (uint8_t) bb; }
            else ((uint32_t *) dst)[o] = (rr << 24) | (gg << 16) | (bb << 8) | 0xFF;
        }
    }
    const uint8_t *sendPtr = dst;
    uint32_t bytes = w * h * bpp;
    if (fmt == 2) {
        if (!ScrEnsure(sJpgBuf, sJpgBufSize, w * h * 3 + 4096)) { SendStr(fd, "ERR SCREEN no memory\n"); return; }
        sJpgLen = 0;
        sJpgFull = false;
        bool ok = TooJpeg::writeJpeg(JpgPut, sJpgRgb, (unsigned short) w, (unsigned short) h, true, (unsigned char) quality, true, nullptr);
        if (!ok || sJpgFull) { SendStr(fd, "ERR SCREEN JPEG failed\n"); return; }
        sendPtr = sJpgBuf;
        bytes = sJpgLen;
    }
    unsigned ms = (unsigned) OSTicksToMilliseconds(OSGetTime() - t0);
    const char *fname = fmt == 1 ? "565" : (fmt == 2 ? "JPG" : "RGBA");
    if (!SendF(fd, "OK SCREEN %u %u %u %u %u %u %s %u%s\n", (unsigned) w, (unsigned) h, (unsigned) sw, (unsigned) sh, (unsigned) sScrSrgb, (unsigned) bytes, fname, ms, gamma ? " G" : "")) return;
    SendAll(fd, (const char *) sendPtr, bytes);
}

// TITLEINFO -> OK TITLEINFO <titleid> PRODUCT=<code> NAME=<english name>
// Reads the running game's meta.xml through nn_acp (works for every game, disc or eShop or homebrew).
static void *RplFunction(const char *rpl, const char *name) {
    OSDynLoad_Module module = nullptr;
    if (OSDynLoad_Acquire(rpl, &module) != OS_DYNLOAD_OK || module == nullptr) return nullptr;
    void *ptr = nullptr;
    if (FindFunc(&OSDynLoad_FindExport, module, name, &ptr) != OS_DYNLOAD_OK) ptr = nullptr;
    OSDynLoad_Release(module);
    return ptr;
}

static void CleanMetaText(const char *in, size_t max, char *out, size_t outSize) {
    size_t k = 0;
    for (size_t i = 0; i < max && in[i] && k + 1 < outSize; i++) {
        char c = in[i];
        if (c == '\r' || c == '\n' || c == '\t') c = ' ';
        if (c == ' ' && (k == 0 || out[k - 1] == ' ')) continue;
        out[k++] = c;
    }
    while (k > 0 && out[k - 1] == ' ') k--;
    out[k] = 0;
}

static void CmdTitleInfo(int fd) {
    typedef int32_t (*AcpInitFn)();
    typedef void (*AcpFinFn)();
    typedef int32_t (*AcpMetaFn)(uint64_t, ACPMetaXml *);
    auto acpInit = (AcpInitFn) RplFunction("nn_acp.rpl", "ACPInitialize");
    auto acpFin  = (AcpFinFn) RplFunction("nn_acp.rpl", "ACPFinalize");
    auto acpMeta = (AcpMetaFn) RplFunction("nn_acp.rpl", "ACPGetTitleMetaXml");
    uint64_t tid = OSGetTitleID();
    if (!acpMeta) { SendF(fd, "ERR NO_ACP TITLE %016llX\n", (unsigned long long) tid); return; }
    ACPMetaXml *meta = (ACPMetaXml *) memalign(0x40, sizeof(ACPMetaXml));
    if (!meta) { SendStr(fd, "ERR NO_MEMORY\n"); return; }
    memset(meta, 0, sizeof(ACPMetaXml));
    if (acpInit) acpInit();
    int32_t r = acpMeta(tid, meta);
    if (acpFin) acpFin();
    if (r != 0) {
        free(meta);
        SendF(fd, "ERR ACP %d TITLE %016llX\n", (int) r, (unsigned long long) tid);
        return;
    }
    char name[300], product[48];
    CleanMetaText(meta->longname_en, sizeof(meta->longname_en), name, sizeof(name));
    if (!name[0]) CleanMetaText(meta->shortname_en, sizeof(meta->shortname_en), name, sizeof(name));
    if (!name[0]) CleanMetaText(meta->longname_ja, sizeof(meta->longname_ja), name, sizeof(name));
    CleanMetaText(meta->product_code, sizeof(meta->product_code), product, sizeof(product));
    for (char *c = product; *c; c++) if (*c == ' ') *c = '_';
    free(meta);
    SendF(fd, "OK TITLEINFO %016llX PRODUCT=%s NAME=%s\n", (unsigned long long) tid, product[0] ? product : "-", name[0] ? name : "-");
}

static void CmdHelp(int fd) {
    SendStr(fd,
            "OK HELP\n"
            "PING | VERSION | HELP | QUIT\n"
            "READ32 A | READ16 A | READ8 A | READMANY A1 A2 ...\n"
            "WRITE32 A V | WRITE16 A V | WRITE8 A V | WRITECODE A V | WRITEHEX A HEXBYTES\n"
            "POINTER BASE [OFF ...]\n"
            "SEARCH32 START END VALUE [MAX] | SEARCHRANGE START END MIN MAX U32|S32|F32|U16|U8 [MAX]\n"
            "DUMP START LENGTH | DUMPBIN START LENGTH\n"
            "MEMMAP | MODULES | SYMBOL A | TITLE | TITLEINFO | KINFO A | KTEST FLUSH A / SC / LIB\n"
            "FREEZE A V [8|16|32] [BTN=hex] [MODE=HOLD|TOGGLE] [ADDF] | UNFREEZE A | UNFREEZEALL | FREEZELIST\n"
            "COPY ID SRC DST COUNT [OX OY OZ] [BTN=hex] [MODE=..] | UNCOPY ID | COPYCLEAR | COPYLIST  (SRC/DST: A or A>OFF>OFF)\n"
            "BUTTONS | AUTOHOLD MASK [COMBO] | TURBO MASK [COMBO] [FRAMES] | BPSET A [R|W|RW|X] [NOREARM] [COND rN EQ|NE|GT|LT V] [SPLIT rN] | FRAMES | BPHITS | BPINFO | BPRESET | BPCLEAR\n"
            "CRASHINFO | CRASHCLEAR | CRASHMODE [HOLD|PASS|OFF]\n"
            "END HELP\n");
}

static const char *CrashTypeName(uint32_t t) {
    if (t == OS_EXCEPTION_TYPE_DSI) return "DSI";
    if (t == OS_EXCEPTION_TYPE_ISI) return "ISI";
    if (t == OS_EXCEPTION_TYPE_PROGRAM) return "PROGRAM";
    return "OTHER";
}
static const char *CrashModeName() { return sCrashMode == 1 ? "HOLD" : (sCrashMode == 2 ? "PASS" : "OFF"); }

// CRASHINFO -> OK CRASHINFO n TOTAL t MODE m NOW time / per crash 4 lines / END CRASHINFO
static void CmdCrashInfo(int fd) {
    std::string out;
    char buf[256];
    int n = sCrashCount;
    snprintf(buf, sizeof(buf), "OK CRASHINFO %d TOTAL %u MODE %s NOW %016llX INSTALLED %d\n", n, (unsigned) sCrashTotal, CrashModeName(),
             (unsigned long long) OSGetTime(), sCrashInstalled ? 1 : 0);
    out = buf;
    for (int i = 0; i < n; i++) {
        const CrashRec &c = sCrash[i];
        snprintf(buf, sizeof(buf), "CRASH %d TYPE %s CORE %u SRR0 %08X LR %08X DAR %08X DSISR %08X SRR1 %08X CTR %08X CR %08X XER %08X TIME %016llX THREAD %s\n",
                 i, CrashTypeName(c.type), (unsigned) c.core, (unsigned) c.srr0, (unsigned) c.lr, (unsigned) c.dar, (unsigned) c.dsisr,
                 (unsigned) c.srr1, (unsigned) c.ctr, (unsigned) c.cr, (unsigned) c.xer, (unsigned long long) c.time, c.thread);
        out += buf;
        snprintf(buf, sizeof(buf), "CRASHGPR %d", i); out += buf;
        for (int r = 0; r < 32; r++) { snprintf(buf, sizeof(buf), " %08X", (unsigned) c.gpr[r]); out += buf; }
        out += "\n";
        snprintf(buf, sizeof(buf), "CRASHSTACK %d %u", i, (unsigned) c.stackN); out += buf;
        for (uint32_t k = 0; k < c.stackN; k++) { snprintf(buf, sizeof(buf), " %08X", (unsigned) c.stack[k]); out += buf; }
        out += "\n";
        snprintf(buf, sizeof(buf), "CRASHCODE %d %08X", i, (unsigned) (c.srr0 - 0x10)); out += buf;
        for (int k = 0; k < 9; k++) {
            if (c.codeOk & (1u << k)) snprintf(buf, sizeof(buf), " %08X", (unsigned) c.code[k]);
            else snprintf(buf, sizeof(buf), " --------");
            out += buf;
        }
        out += "\n";
    }
    out += "END CRASHINFO\n";
    SendStr(fd, out);
}

static void CmdCrashMode(int fd, const std::vector<std::string> &a) {
    if (a.size() >= 2) {
        std::string m = a[1];
        for (auto &ch : m) ch = (char) toupper((unsigned char) ch);
        if (m == "HOLD") sCrashMode = 1;
        else if (m == "PASS") sCrashMode = 2;
        else if (m == "OFF") sCrashMode = 0;
        else { SendStr(fd, "ERR CRASHMODE HOLD|PASS|OFF\n"); return; }
        if (sCrashMode != 0) InstallCrashCatchers();
    }
    SendF(fd, "OK CRASHMODE %s\n", CrashModeName());
}

// Returns false when the client asked to close.
static bool HandleCommand(int fd, const std::string &line) {
    std::vector<std::string> a = Split(line);
    if (a.empty()) { SendStr(fd, "ERR EMPTY_COMMAND\n"); return true; }
    std::string cmd = a[0];
    for (auto &ch : cmd) ch = (char) toupper((unsigned char) ch);

    if (cmd == "PING") SendStr(fd, "OK MINIGECKOU 7\n");
    else if (cmd == "VERSION") SendStr(fd, "OK MINIGECKOU 7 v0.9.1\n");
    else if (cmd == "HELP") CmdHelp(fd);
    else if (cmd == "QUIT") { SendStr(fd, "OK BYE\n"); return false; }
    else if (cmd == "READ32") CmdRead(fd, a, 32);
    else if (cmd == "READ16") CmdRead(fd, a, 16);
    else if (cmd == "READ8") CmdRead(fd, a, 8);
    else if (cmd == "WRITE32") CmdWrite(fd, a, 32, false);
    else if (cmd == "WRITE16") CmdWrite(fd, a, 16, false);
    else if (cmd == "WRITE8") CmdWrite(fd, a, 8, false);
    else if (cmd == "WRITECODE") CmdWrite(fd, a, 32, true);
    else if (cmd == "WRITEHEX") CmdWriteHex(fd, a);
    else if (cmd == "READMANY") CmdReadMany(fd, a);
    else if (cmd == "POINTER") CmdPointer(fd, a);
    else if (cmd == "SEARCH32") CmdSearch32(fd, a);
    else if (cmd == "SEARCHRANGE") CmdSearchRange(fd, a);
    else if (cmd == "DUMP") CmdDump(fd, a, false);
    else if (cmd == "DUMPBIN") CmdDump(fd, a, true);
    else if (cmd == "MEMMAP") CmdMemMap(fd);
    else if (cmd == "MODULES") CmdModules(fd);
    else if (cmd == "SYMBOL") CmdSymbol(fd, a);
    else if (cmd == "KINFO") CmdKInfo(fd, a);
    else if (cmd == "KTEST") CmdKTest(fd, a);
    else if (cmd == "TITLEINFO") CmdTitleInfo(fd);
    else if (cmd == "TITLE") SendF(fd, "OK TITLE %016llX\n", (unsigned long long) OSGetTitleID());
    else if (cmd == "FREEZE") CmdFreeze(fd, a);
    else if (cmd == "UNFREEZE") CmdUnfreeze(fd, a, false);
    else if (cmd == "UNFREEZEALL") CmdUnfreeze(fd, a, true);
    else if (cmd == "FREEZELIST") CmdFreezeList(fd);
    else if (cmd == "COPY") CmdCopy(fd, a);
    else if (cmd == "UNCOPY") CmdUncopy(fd, a, false);
    else if (cmd == "COPYCLEAR") CmdUncopy(fd, a, true);
    else if (cmd == "COPYLIST") CmdCopyList(fd);
    else if (cmd == "BUTTONS") SendF(fd, "OK BUTTONS %08X\n", (unsigned) sButtons.load());
    else if (cmd == "AUTOHOLD") {
        // AUTOHOLD <mask> [combo]   mask 0 = off. combo 0/missing = always on, otherwise combo toggles it (starts ON).
        unsigned mask = 0, combo = 0;
        int n = 0;
        if (a.size() >= 2) { mask = (unsigned) strtoul(a[1].c_str(), nullptr, 16); n = 1; }
        if (a.size() >= 3) { combo = (unsigned) strtoul(a[2].c_str(), nullptr, 16); n = 2; }
        if (n < 1) { SendF(fd, "OK AUTOHOLD MASK=%08X COMBO=%08X ON=%d\n", (unsigned) sAutoMask.load(), (unsigned) sAutoCombo.load(), sAutoOn.load() ? 1 : 0); }
        else {
            sAutoCombo.store(combo); sAutoMask.store(mask); sAutoOn.store(mask != 0);
            SendF(fd, "OK AUTOHOLD MASK=%08X COMBO=%08X ON=%d\n", mask, combo, mask ? 1 : 0);
        }
    }
    else if (cmd == "TURBO") {
        // TURBO <mask> [combo] [frames]   mask 0 = off. combo 0 = always on, otherwise combo toggles it (starts ON).
        // frames = how many frames the button stays down (and then up). 4 = about 7 presses per second.
        if (a.size() < 2) { SendF(fd, "OK TURBO MASK=%08X COMBO=%08X FRAMES=%u ON=%d\n", (unsigned) sTurboMask.load(), (unsigned) sTurboCombo.load(), (unsigned) sTurboPeriod.load(), sTurboOn.load() ? 1 : 0); }
        else {
            unsigned mask = (unsigned) strtoul(a[1].c_str(), nullptr, 16);
            unsigned combo = a.size() >= 3 ? (unsigned) strtoul(a[2].c_str(), nullptr, 16) : 0;
            unsigned fr = a.size() >= 4 ? (unsigned) strtoul(a[3].c_str(), nullptr, 10) : 4;
            if (fr < 1) fr = 1; if (fr > 120) fr = 120;
            sTurboPeriod.store(fr); sTurboCombo.store(combo); sTurboFrame = 0; sTurboWasDown = false;
            sTurboMask.store(mask); sTurboOn.store(mask != 0);
            SendF(fd, "OK TURBO MASK=%08X COMBO=%08X FRAMES=%u ON=%d\n", mask, combo, fr, mask ? 1 : 0);
        }
    }
    else if (cmd == "FRAMES") SendF(fd, "OK FRAMES %u\n", (unsigned) sFrames);
    else if (cmd == "BPSET") CmdBpSet(fd, a);
    else if (cmd == "BPHITS") CmdBpHits(fd);
    else if (cmd == "BPRESET") { sHitCount = 0; sBpTotal = 0; sBpSkipped = 0; if (sBpAddr && !sBpArmed) BpArm(); SendStr(fd, "OK BPRESET\n"); }
    else if (cmd == "BPCLEAR") { BpOff(); SendStr(fd, "OK BPCLEAR\n"); }
    else if (cmd == "BPINFO") CmdBpInfo(fd);
    else if (cmd == "CRASHINFO") CmdCrashInfo(fd);
    else if (cmd == "CRASHCLEAR") { sCrashCount = 0; sCrashTotal = 0; SendStr(fd, "OK CRASHCLEAR\n"); }
    else if (cmd == "CRASHMODE") CmdCrashMode(fd, a);
    else if (cmd == "SCREEN") CmdScreen(fd, a);
    else SendStr(fd, "ERR BAD_COMMAND\n");
    return true;
}

// ------------------------------------------------------------------ server

static void ServerLoop() {
    int listenFd = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (listenFd < 0) return;

    int one = 1;
    setsockopt(listenFd, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));

    sockaddr_in addr{};
    addr.sin_family      = AF_INET;
    addr.sin_port        = htons(SERVER_PORT);
    addr.sin_addr.s_addr = htonl(INADDR_ANY);
    if (bind(listenFd, (sockaddr *) &addr, sizeof(addr)) < 0 || listen(listenFd, 8) < 0) {
        close(listenFd);
        return;
    }

    while (sRun) {
        fd_set fds;
        FD_ZERO(&fds);
        FD_SET(listenFd, &fds);
        timeval tv{};
        tv.tv_sec  = 0;
        tv.tv_usec = 200000; // check the stop flag 5x per second
        if (select(listenFd + 1, &fds, nullptr, nullptr, &tv) <= 0) continue;

        int client = accept(listenFd, nullptr, nullptr);
        if (client < 0) continue;
        int sndBuf = 0x40000;   // v0.8.1: bigger send buffer = faster pictures/dumps (ignored if not allowed)
        setsockopt(client, SOL_SOCKET, SO_SNDBUF, &sndBuf, sizeof(sndBuf));

        Conn c{client, std::string()};
        std::string line;
        while (sRun && NextLine(c, listenFd, line)) {
            OSLockMutex(&sCmdMutex);
            bool goOn = HandleCommand(client, line);
            OSUnlockMutex(&sCmdMutex);
            if (!goOn) break;
        }
        close(client);
    }
    close(listenFd);
}


// ------------------------------------------------------------------ v0.9.0: MIYABI Mini web page (port 8080)
// GET /      -> the page (web/index.html, built into src/webpage.h)
// POST /cmd  -> body = command lines (only the safe ones below), answer = the normal answer lines

static bool WebAllowed(const std::string &line) {
    std::vector<std::string> a = Split(line);
    if (a.empty()) return false;
    std::string cmd = a[0];
    for (auto &ch : cmd) ch = (char) toupper((unsigned char) ch);
    static const char *const ok[] = {"PING", "VERSION", "TITLE", "TITLEINFO", "READ32", "READMANY", "WRITE32", "POINTER", nullptr};
    for (int i = 0; ok[i]; i++) if (cmd == ok[i]) return true;
    return false;
}

static bool WebRecv(int fd, std::string &buf, size_t want) {
    // Reads until buf has `want` bytes (want = 0: until the end of the headers). 3 seconds max.
    int waited = 0;
    while (sRun) {
        if (want == 0 && buf.find("\r\n\r\n") != std::string::npos) return true;
        if (want != 0 && buf.size() >= want) return true;
        if (buf.size() > MAX_LINE) return false;
        fd_set fds;
        FD_ZERO(&fds);
        FD_SET(fd, &fds);
        timeval tv{};
        tv.tv_usec = 200000;
        int r = select(fd + 1, &fds, nullptr, nullptr, &tv);
        if (r < 0) return false;
        if (r == 0) { waited += 200; if (waited >= 3000) return false; continue; }
        char tmp[4096];
        int n = recv(fd, tmp, sizeof(tmp), 0);
        if (n <= 0) return false;
        buf.append(tmp, (size_t) n);
    }
    return false;
}

static void WebHandle(int fd) {
    std::string buf;
    if (!WebRecv(fd, buf, 0)) return;
    size_t hdrEnd = buf.find("\r\n\r\n") + 4;
    std::string head = buf.substr(0, hdrEnd);
    std::string method = head.substr(0, head.find(' '));
    size_t p1 = head.find(' ') + 1;
    std::string path = head.substr(p1, head.find(' ', p1) - p1);
    size_t q = path.find('?');
    if (q != std::string::npos) path = path.substr(0, q);

    if (method == "GET" && (path == "/" || path == "/index.html")) {
        size_t len = 0;
        for (int i = 0; kWebPage[i]; i++) len += strlen(kWebPage[i]);
        SendF(fd, "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: %u\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n", (unsigned) len);
        for (int i = 0; kWebPage[i]; i++) SendStr(fd, kWebPage[i]);
        return;
    }
    if (method == "POST" && path == "/cmd") {
        size_t clen = 0;
        std::string low = head;
        for (auto &ch : low) ch = (char) tolower((unsigned char) ch);
        size_t cl = low.find("content-length:");
        if (cl != std::string::npos) clen = (size_t) strtoul(low.c_str() + cl + 15, nullptr, 10);
        if (clen > MAX_LINE) { SendStr(fd, "HTTP/1.1 413 Too Large\r\nConnection: close\r\n\r\n"); return; }
        if (!WebRecv(fd, buf, hdrEnd + clen)) return;
        std::string body = buf.substr(hdrEnd, clen);
        SendStr(fd, "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        size_t pos = 0;
        while (pos < body.size()) {
            size_t nl = body.find('\n', pos);
            if (nl == std::string::npos) nl = body.size();
            std::string line = body.substr(pos, nl - pos);
            pos = nl + 1;
            while (!line.empty() && (line.back() == '\r' || line.back() == ' ')) line.pop_back();
            if (line.empty()) continue;
            if (!WebAllowed(line)) { SendStr(fd, "ERR NOT_ALLOWED_FROM_WEB\n"); continue; }
            OSLockMutex(&sCmdMutex);
            HandleCommand(fd, line);
            OSUnlockMutex(&sCmdMutex);
        }
        return;
    }
    SendStr(fd, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
}

static void WebLoop() {
    int listenFd = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (listenFd < 0) return;
    int one = 1;
    setsockopt(listenFd, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
    sockaddr_in addr{};
    addr.sin_family      = AF_INET;
    addr.sin_port        = htons(WEB_PORT);
    addr.sin_addr.s_addr = htonl(INADDR_ANY);
    if (bind(listenFd, (sockaddr *) &addr, sizeof(addr)) < 0 || listen(listenFd, 8) < 0) {
        close(listenFd);
        return;
    }
    while (sRun) {
        fd_set fds;
        FD_ZERO(&fds);
        FD_SET(listenFd, &fds);
        timeval tv{};
        tv.tv_usec = 200000;
        if (select(listenFd + 1, &fds, nullptr, nullptr, &tv) <= 0) continue;
        int client = accept(listenFd, nullptr, nullptr);
        if (client < 0) continue;
        WebHandle(client);
        shutdown(client, SHUT_WR);
        close(client);
    }
    close(listenFd);
}

static void StartServer() {
    if (sServerThread) return;
    sRun          = true;
    sServerThread = new std::thread(ServerLoop);
    sFreezeThread = new std::thread(FreezeLoop);
    sWebThread    = new std::thread(WebLoop);
}

static void StopServer() {
    if (!sServerThread) return;
    sRun = false;
    sServerThread->join();
    delete sServerThread;
    sServerThread = nullptr;
    if (sWebThread) {
        sWebThread->join();
        delete sWebThread;
        sWebThread = nullptr;
    }
    if (sFreezeThread) {
        sFreezeThread->join();
        delete sFreezeThread;
        sFreezeThread = nullptr;
    }
}

// ------------------------------------------------------------------ plugin lifecycle

INITIALIZE_PLUGIN() {
    OSInitMutex(&sFreezeMutex);
    OSInitMutex(&sCmdMutex);
    // v0.7.1: the breakpoint syscalls are installed only when you set the first breakpoint
    // (v0.7.0 did it here at boot and the console stayed on a black screen).
}

DEINITIALIZE_PLUGIN() {
    ScrFreeCopy();
    ScrFreeJpg();
    // The syscall table must not point into a plugin that is gone.
    BpUninstall();
    RestoreBreakpointSyscalls();
}

ON_APPLICATION_START() {
    // New game: old frozen addresses mean nothing anymore.
    OSLockMutex(&sFreezeMutex);
    sFreezeCount = 0;
    sCopyCount   = 0;
    OSUnlockMutex(&sFreezeMutex);
    sHitCount = 0;
    sCrashCount = 0;
    sCrashTotal = 0;
    InstallCrashCatchers();   // v0.8.4
    StartServer();
}

ON_APPLICATION_REQUESTS_EXIT() {
    BpUninstall();
    StopServer();
}

ON_APPLICATION_ENDS() {
    ScrFreeCopy();
    ScrFreeJpg();
    BpUninstall();
    StopServer();
}
