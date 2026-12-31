# MiniGeckou Server v7 (Wii U side of Echidna, port 7333)

v0.9.1: breakpoints with a condition ("only when r3 = ...") and split ("one line per r3"), and FRAMES
(counts the pictures the game draws, so Echidna can see a frozen game). Needed for Echidna v26.

v0.9.0: **MIYABI Mini** web page for your phone. Open `http://<Wii U IP>:8080` in Safari/Brave/Firefox on the
same Wi-Fi while a game runs. Tabs: Cheats (import MIYABI cheat JSONs, tick/untick, Keep mode while the page is open),
Multi-write (with read-back, stops at a failed line, Restore originals) and Quick read. The page only allows
PING, VERSION, TITLE, TITLEINFO, READ32, READMANY, WRITE32 and POINTER. MIYABI on port 7333 works as before.
The page source is web/index.html; after changing it run `python3 web/make_header.py` (makes src/webpage.h).

v7.0 makes breakpoints really work. On a normal Wii U the kernel's "set data breakpoint" call is an
empty stub, so before v7 the CPU breakpoint was never switched on (MIYABI showed "catcher ran 0x").
The plugin now installs its own small kernel function for it while it is loaded (same idea as the
wiiu-env gdbstub plugin), and restores the original when it is unloaded.
Also new: code breakpoints (BPSET A X) and BPINFO. v0.7.2: code breakpoints use a trap instruction instead of the CPU IABR (IABR crashed the console).
v0.8.2: Live Screen JPEG mode (much less delay), uses TooJpeg by Stephan Brumme (zlib license, src/toojpeg_LICENSE.txt). v0.8.1: sharper + faster SCREEN, full-size screenshots. v0.8.0: SCREEN command = small live picture of the TV/GamePad for MIYABI's Live Screen tab (uses the MemoryMapping module like ScreenshotWUPS).


v6.1 adds TITLEINFO (game name + product code, used by MIYABI v18.2).
v6 adds: write/read breakpoints, copy-every-frame (magnet / teleport), GamePad button activators
and hold-to-add (flying). Needed for the "Live Tools" tab in MIYABI v18. Older MIYABI versions keep working.

(Old v5 notes below.)

Replaces the old MiniGeckoUServer.wps (v4). Old Mambo versions keep working with it.

New: code-safe writes (Patch: NOP / Return / Word in Mambo no longer crash the game),
fast binary dumps, searches that run on the Wii U, freeze, pointers, 8/16-bit reads/writes,
title ID, code area / memory map and Wii U function names. Full command list: top of src/main.cpp,
or send HELP.

## Build it on GitHub (same as MamboFileLog)
1. On github.com click **+** -> **New repository**, name it `MiniGeckouServer`, Create.
2. Click **uploading an existing file** and drag in `Makefile`, `README.md` and the `src` folder. Commit.
3. Click **Add file -> Create new file**. As the name, type `.github/workflows/build.yml`
   and paste the contents of the `build.yml` file from this folder. Commit.
4. Open the **Actions** tab. The build starts by itself. Wait for the green check.
5. Click the finished run and download **MiniGeckoUServer** at the bottom (a ZIP with `MiniGeckoUServer.wps`).
   A red cross = the build failed: open it, copy the red error lines and send them.

## Install
1. Turn the Wii U off and put the SD card in your laptop.
2. In `sd:/wiiu/environments/aroma/plugins/`, move the old `MiniGeckoUServer.wps` to a backup folder on your laptop
   (only ONE MiniGeckou may be in the plugins folder: both use port 7333).
3. Copy the new `MiniGeckoUServer.wps` into `sd:/wiiu/environments/aroma/plugins/`.
4. Put the SD card back, start the Wii U and Mario Kart 8, connect with Mambo.
   The log should say `Successfully connected (OK MINIGECKOU 6)`.

## Going back
Delete the new file and put the old `MiniGeckoUServer.wps` back.
