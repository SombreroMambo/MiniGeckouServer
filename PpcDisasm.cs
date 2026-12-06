using System;
using System.Globalization;

namespace Mambo
{
    // Small PowerPC (Wii U Espresso) disassembler for the Code tab.
    // Covers the instructions games use most; anything else is shown as ".word".
    // Tracks "lis/addi/ori" register constants so loads like lfs f1,0x2484(r11)
    // get their real data address (e.g. 10522484).
    internal static class PpcDisasm
    {
        internal sealed class Insn
        {
            public uint Address;
            public uint Word;
            public string Text = "";
            public uint? DataAddress;      // memory address read/written by a load/store
            public uint? ValueAddress;     // address constant built with lis+addi/ori
            public uint? BranchTarget;
            public bool IsLoad, IsStore, IsFloat, IsCall, IsReturn, IsUnconditionalBranch;
            public int DestReg = -1;       // register written by a load (GPR or FPR number)
        }

        internal sealed class RegState
        {
            public readonly uint?[] Gpr = new uint?[32];
            public void Clear() { for (int i = 0; i < 32; i++) Gpr[i] = null; }
        }

        private static readonly string[] LoadStoreNames = BuildLoadStoreNames();

        private static string[] BuildLoadStoreNames()
        {
            var n = new string[64];
            n[32] = "lwz"; n[33] = "lwzu"; n[34] = "lbz"; n[35] = "lbzu";
            n[36] = "stw"; n[37] = "stwu"; n[38] = "stb"; n[39] = "stbu";
            n[40] = "lhz"; n[41] = "lhzu"; n[42] = "lha"; n[43] = "lhau";
            n[44] = "sth"; n[45] = "sthu"; n[46] = "lmw"; n[47] = "stmw";
            n[48] = "lfs"; n[49] = "lfsu"; n[50] = "lfd"; n[51] = "lfdu";
            n[52] = "stfs"; n[53] = "stfsu"; n[54] = "stfd"; n[55] = "stfdu";
            return n;
        }

        private static int S16(uint w) { return (short)(w & 0xFFFF); }
        private static string H(uint v) { return v.ToString("X8", CultureInfo.InvariantCulture); }
        private static string Imm(int v) { return v < 0 ? "-0x" + (-v).ToString("X", CultureInfo.InvariantCulture) : "0x" + v.ToString("X", CultureInfo.InvariantCulture); }

        private static string Spr(int spr)
        {
            switch (spr)
            {
                case 1: return "xer";
                case 8: return "lr";
                case 9: return "ctr";
                default: return spr.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string Cond(int bo, int bi, out bool always)
        {
            always = false;
            string[] t = { "lt", "gt", "eq", "so" };
            string[] f = { "ge", "le", "ne", "ns" };
            int cr = bi >> 2, bit = bi & 3;
            string crs = cr == 0 ? "" : "cr" + cr + ",";
            if ((bo & 0x14) == 0x14) { always = true; return ""; }
            if ((bo & 0x1C) == 0x0C) return t[bit] + "|" + crs;
            if ((bo & 0x1C) == 0x04) return f[bit] + "|" + crs;
            if ((bo & 0x16) == 0x10) return "dnz|";
            if ((bo & 0x16) == 0x12) return "dz|";
            return "c" + bo + "," + bi + "|";
        }

        public static Insn Decode(uint addr, uint w, RegState regs)
        {
            var ins = new Insn { Address = addr, Word = w };
            int op = (int)(w >> 26);
            int rD = (int)((w >> 21) & 31), rA = (int)((w >> 16) & 31), rB = (int)((w >> 11) & 31);
            int si = S16(w);
            uint ui = w & 0xFFFF;
            uint?[] g = regs != null ? regs.Gpr : new uint?[32];
            int clearReg = -1;

            switch (op)
            {
                case 7: ins.Text = "mulli r" + rD + ", r" + rA + ", " + si; clearReg = rD; break;
                case 8: ins.Text = "subfic r" + rD + ", r" + rA + ", " + si; clearReg = rD; break;
                case 10: ins.Text = "cmplwi " + (rD >> 2 != 0 ? "cr" + (rD >> 2) + ", " : "") + "r" + rA + ", " + ui; break;
                case 11: ins.Text = "cmpwi " + (rD >> 2 != 0 ? "cr" + (rD >> 2) + ", " : "") + "r" + rA + ", " + si; break;
                case 12: ins.Text = "addic r" + rD + ", r" + rA + ", " + si; clearReg = rD; break;
                case 13: ins.Text = "addic. r" + rD + ", r" + rA + ", " + si; clearReg = rD; break;
                case 14:
                    if (rA == 0) { ins.Text = "li r" + rD + ", " + si; g[rD] = (uint)si; }
                    else
                    {
                        ins.Text = "addi r" + rD + ", r" + rA + ", " + Imm(si);
                        if (g[rA].HasValue) { g[rD] = (uint)(g[rA].Value + si); ins.ValueAddress = g[rD]; }
                        else clearReg = rD;
                    }
                    break;
                case 15:
                    if (rA == 0) { ins.Text = "lis r" + rD + ", 0x" + ui.ToString("X", CultureInfo.InvariantCulture); g[rD] = ui << 16; }
                    else
                    {
                        ins.Text = "addis r" + rD + ", r" + rA + ", " + Imm(si);
                        if (g[rA].HasValue) g[rD] = (uint)(g[rA].Value + (uint)(si << 16)); else clearReg = rD;
                    }
                    break;
                case 16:
                {
                    int bd = (short)(w & 0xFFFC);
                    uint target = (w & 2) != 0 ? (uint)bd : (uint)(addr + bd);
                    bool always;
                    string c = Cond(rD, rA, out always);
                    string lk = (w & 1) != 0 ? "l" : "";
                    if (always) { ins.Text = "b" + lk + " " + H(target); ins.IsUnconditionalBranch = lk.Length == 0; }
                    else
                    {
                        string[] parts = c.Split('|');
                        ins.Text = "b" + parts[0] + lk + " " + parts[1] + H(target);
                    }
                    ins.BranchTarget = target;
                    ins.IsCall = lk.Length > 0;
                    break;
                }
                case 17: ins.Text = "sc"; break;
                case 18:
                {
                    int li = (int)(w & 0x03FFFFFC);
                    if ((li & 0x02000000) != 0) li -= 0x04000000;
                    uint target = (w & 2) != 0 ? (uint)li : (uint)(addr + li);
                    bool link = (w & 1) != 0;
                    ins.Text = (link ? "bl " : "b ") + H(target);
                    ins.BranchTarget = target;
                    ins.IsCall = link;
                    ins.IsUnconditionalBranch = !link;
                    break;
                }
                case 19:
                {
                    int xo = (int)((w >> 1) & 0x3FF);
                    string lk = (w & 1) != 0 ? "l" : "";
                    if (xo == 16 || xo == 528)
                    {
                        string reg = xo == 16 ? "lr" : "ctr";
                        bool always;
                        string c = Cond(rD, rA, out always);
                        if (always)
                        {
                            ins.Text = "b" + reg + lk;
                            if (xo == 16 && lk.Length == 0) ins.IsReturn = true;
                            if (lk.Length > 0) ins.IsCall = true;
                            else if (xo == 528) ins.IsUnconditionalBranch = true;
                        }
                        else
                        {
                            string[] parts = c.Split('|');
                            ins.Text = "b" + parts[0] + reg + lk + (parts[1].Length > 0 ? " " + parts[1].TrimEnd(',') : "");
                        }
                    }
                    else if (xo == 150) ins.Text = "isync";
                    else if (xo == 0) ins.Text = "mcrf";
                    else ins.Text = "cr-op " + xo;
                    break;
                }
                case 20: ins.Text = "rlwimi r" + rA + ", r" + rD + ", " + rB + ", " + ((w >> 6) & 31) + ", " + ((w >> 1) & 31); clearReg = rA; break;
                case 21:
                {
                    int sh = rB, mb = (int)((w >> 6) & 31), me = (int)((w >> 1) & 31);
                    string dot = (w & 1) != 0 ? "." : "";
                    if (mb == 0 && me == 31 - sh) ins.Text = "slwi" + dot + " r" + rA + ", r" + rD + ", " + sh;
                    else if (me == 31 && sh == 32 - mb && sh != 0) ins.Text = "srwi" + dot + " r" + rA + ", r" + rD + ", " + mb;
                    else if (sh == 0 && me == 31) ins.Text = "clrlwi" + dot + " r" + rA + ", r" + rD + ", " + mb;
                    else ins.Text = "rlwinm" + dot + " r" + rA + ", r" + rD + ", " + sh + ", " + mb + ", " + me;
                    clearReg = rA;
                    break;
                }
                case 23: ins.Text = "rlwnm r" + rA + ", r" + rD + ", r" + rB; clearReg = rA; break;
                case 24:
                    if (w == 0x60000000) { ins.Text = "nop"; break; }
                    ins.Text = "ori r" + rA + ", r" + rD + ", 0x" + ui.ToString("X", CultureInfo.InvariantCulture);
                    if (g[rD].HasValue) { g[rA] = g[rD].Value | ui; ins.ValueAddress = g[rA]; } else clearReg = rA;
                    break;
                case 25: ins.Text = "oris r" + rA + ", r" + rD + ", 0x" + ui.ToString("X", CultureInfo.InvariantCulture); clearReg = rA; break;
                case 26: ins.Text = "xori r" + rA + ", r" + rD + ", 0x" + ui.ToString("X", CultureInfo.InvariantCulture); clearReg = rA; break;
                case 27: ins.Text = "xoris r" + rA + ", r" + rD + ", 0x" + ui.ToString("X", CultureInfo.InvariantCulture); clearReg = rA; break;
                case 28: ins.Text = "andi. r" + rA + ", r" + rD + ", 0x" + ui.ToString("X", CultureInfo.InvariantCulture); clearReg = rA; break;
                case 29: ins.Text = "andis. r" + rA + ", r" + rD + ", 0x" + ui.ToString("X", CultureInfo.InvariantCulture); clearReg = rA; break;
                case 31: clearReg = DecodeOp31(ins, w, rD, rA, rB); break;
                case 56: case 57: case 60: case 61:
                {
                    string[] pn = { "psq_l", "psq_lu", "", "", "psq_st", "psq_stu" };
                    int d12 = (int)(w & 0xFFF); if ((d12 & 0x800) != 0) d12 -= 0x1000;
                    ins.Text = pn[op - 56] + " f" + rD + ", " + Imm(d12) + "(r" + rA + "), " + ((w >> 15) & 1) + ", qr" + ((w >> 12) & 7);
                    ins.IsFloat = true;
                    if (op <= 57) { ins.IsLoad = true; ins.DestReg = rD; } else ins.IsStore = true;
                    if (g[rA].HasValue) ins.DataAddress = (uint)(g[rA].Value + d12);
                    break;
                }
                case 59: DecodeFloatA(ins, w, rD, rA, rB, true); break;
                case 63: DecodeFloat63(ins, w, rD, rA, rB); break;
                case 4: ins.Text = "ps-op " + ((w >> 1) & 0x3FF); break;
                default:
                    if (op >= 32 && op <= 55 && LoadStoreNames[op] != null)
                    {
                        string name = LoadStoreNames[op];
                        bool isFloat = op >= 48;
                        bool isStore = name.StartsWith("st", StringComparison.Ordinal);
                        string reg = (isFloat ? "f" : "r") + rD;
                        ins.Text = name + " " + reg + ", " + Imm(si) + "(r" + rA + ")";
                        ins.IsFloat = isFloat;
                        if (isStore) ins.IsStore = true;
                        else { ins.IsLoad = true; ins.DestReg = rD; }
                        if (rA != 0 && g[rA].HasValue) ins.DataAddress = (uint)(g[rA].Value + si);
                        if (!isStore && !isFloat) clearReg = rD;
                        bool update = name.EndsWith("u", StringComparison.Ordinal);
                        if (update && rA != 0) { if (g[rA].HasValue) g[rA] = (uint)(g[rA].Value + si); }
                    }
                    else ins.Text = ".word 0x" + H(w);
                    break;
            }

            if (clearReg >= 0 && clearReg < 32) g[clearReg] = null;
            return ins;
        }

        private static int DecodeOp31(Insn ins, uint w, int rD, int rA, int rB)
        {
            int xo = (int)((w >> 1) & 0x3FF);
            string dot = (w & 1) != 0 ? "." : "";
            switch (xo)
            {
                case 0: ins.Text = "cmpw " + ((rD >> 2) != 0 ? "cr" + (rD >> 2) + ", " : "") + "r" + rA + ", r" + rB; return -1;
                case 32: ins.Text = "cmplw " + ((rD >> 2) != 0 ? "cr" + (rD >> 2) + ", " : "") + "r" + rA + ", r" + rB; return -1;
                case 8: ins.Text = "subfc r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 10: ins.Text = "addc r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 11: ins.Text = "mulhwu r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 19: ins.Text = "mfcr r" + rD; return rD;
                case 23: ins.Text = "lwzx r" + rD + ", r" + rA + ", r" + rB; ins.IsLoad = true; ins.DestReg = rD; return rD;
                case 24: ins.Text = "slw" + dot + " r" + rA + ", r" + rD + ", r" + rB; return rA;
                case 26: ins.Text = "cntlzw r" + rA + ", r" + rD; return rA;
                case 28: ins.Text = "and" + dot + " r" + rA + ", r" + rD + ", r" + rB; return rA;
                case 40: ins.Text = "subf" + dot + " r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 60: ins.Text = "andc r" + rA + ", r" + rD + ", r" + rB; return rA;
                case 75: ins.Text = "mulhw r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 87: ins.Text = "lbzx r" + rD + ", r" + rA + ", r" + rB; ins.IsLoad = true; ins.DestReg = rD; return rD;
                case 104: ins.Text = "neg r" + rD + ", r" + rA; return rD;
                case 124: ins.Text = "nor r" + rA + ", r" + rD + ", r" + rB; return rA;
                case 136: ins.Text = "subfe r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 138: ins.Text = "adde r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 151: ins.Text = "stwx r" + rD + ", r" + rA + ", r" + rB; ins.IsStore = true; return -1;
                case 183: ins.Text = "stwux r" + rD + ", r" + rA + ", r" + rB; ins.IsStore = true; return rA;
                case 215: ins.Text = "stbx r" + rD + ", r" + rA + ", r" + rB; ins.IsStore = true; return -1;
                case 235: ins.Text = "mullw" + dot + " r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 266: ins.Text = "add" + dot + " r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 279: ins.Text = "lhzx r" + rD + ", r" + rA + ", r" + rB; ins.IsLoad = true; ins.DestReg = rD; return rD;
                case 316: ins.Text = "xor" + dot + " r" + rA + ", r" + rD + ", r" + rB; return rA;
                case 339: ins.Text = "mf" + Spr(rA | (rB << 5)) + " r" + rD; return rD;
                case 343: ins.Text = "lhax r" + rD + ", r" + rA + ", r" + rB; ins.IsLoad = true; ins.DestReg = rD; return rD;
                case 407: ins.Text = "sthx r" + rD + ", r" + rA + ", r" + rB; ins.IsStore = true; return -1;
                case 444:
                    if (rD == rB) { ins.Text = "mr" + dot + " r" + rA + ", r" + rD; return rA; }
                    ins.Text = "or" + dot + " r" + rA + ", r" + rD + ", r" + rB; return rA;
                case 459: ins.Text = "divwu r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 467: ins.Text = "mt" + Spr(rA | (rB << 5)) + " r" + rD; return -1;
                case 491: ins.Text = "divw r" + rD + ", r" + rA + ", r" + rB; return rD;
                case 535: ins.Text = "lfsx f" + rD + ", r" + rA + ", r" + rB; ins.IsLoad = true; ins.IsFloat = true; ins.DestReg = rD; return -1;
                case 536: ins.Text = "srw r" + rA + ", r" + rD + ", r" + rB; return rA;
                case 599: ins.Text = "lfdx f" + rD + ", r" + rA + ", r" + rB; ins.IsLoad = true; ins.IsFloat = true; ins.DestReg = rD; return -1;
                case 598: ins.Text = "sync"; return -1;
                case 663: ins.Text = "stfsx f" + rD + ", r" + rA + ", r" + rB; ins.IsStore = true; ins.IsFloat = true; return -1;
                case 727: ins.Text = "stfdx f" + rD + ", r" + rA + ", r" + rB; ins.IsStore = true; ins.IsFloat = true; return -1;
                case 792: ins.Text = "sraw r" + rA + ", r" + rD + ", r" + rB; return rA;
                case 824: ins.Text = "srawi" + dot + " r" + rA + ", r" + rD + ", " + rB; return rA;
                case 922: ins.Text = "extsh r" + rA + ", r" + rD; return rA;
                case 954: ins.Text = "extsb r" + rA + ", r" + rD; return rA;
                case 86: ins.Text = "dcbf r" + rA + ", r" + rB; return -1;
                case 54: ins.Text = "dcbst r" + rA + ", r" + rB; return -1;
                case 982: ins.Text = "icbi r" + rA + ", r" + rB; return -1;
                case 1014: ins.Text = "dcbz r" + rA + ", r" + rB; return -1;
                default: ins.Text = "op31/" + xo + " r" + rD + ", r" + rA + ", r" + rB; return rD;
            }
        }

        private static readonly string[] FloatA = BuildFloatA();

        private static string[] BuildFloatA()
        {
            var n = new string[32];
            n[18] = "fdiv"; n[20] = "fsub"; n[21] = "fadd"; n[22] = "fsqrt"; n[23] = "fsel"; n[24] = "fres";
            n[25] = "fmul"; n[26] = "frsqrte"; n[28] = "fmsub"; n[29] = "fmadd"; n[30] = "fnmsub"; n[31] = "fnmadd";
            return n;
        }

        private static void DecodeFloatA(Insn ins, uint w, int rD, int rA, int rB, bool single)
        {
            int xo5 = (int)((w >> 1) & 31), rC = (int)((w >> 6) & 31);
            string n = FloatA[xo5];
            if (n == null) { ins.Text = (single ? "fpu59/" : "fpu63/") + xo5; return; }
            n += single ? "s" : "";
            if (xo5 == 25) ins.Text = n + " f" + rD + ", f" + rA + ", f" + rC;
            else if (xo5 >= 28 || xo5 == 23) ins.Text = n + " f" + rD + ", f" + rA + ", f" + rC + ", f" + rB;
            else if (xo5 == 22 || xo5 == 24 || xo5 == 26) ins.Text = n + " f" + rD + ", f" + rB;
            else ins.Text = n + " f" + rD + ", f" + rA + ", f" + rB;
        }

        private static void DecodeFloat63(Insn ins, uint w, int rD, int rA, int rB)
        {
            int xo10 = (int)((w >> 1) & 0x3FF);
            switch (xo10)
            {
                case 0: ins.Text = "fcmpu cr" + (rD >> 2) + ", f" + rA + ", f" + rB; return;
                case 32: ins.Text = "fcmpo cr" + (rD >> 2) + ", f" + rA + ", f" + rB; return;
                case 12: ins.Text = "frsp f" + rD + ", f" + rB; return;
                case 14: ins.Text = "fctiw f" + rD + ", f" + rB; return;
                case 15: ins.Text = "fctiwz f" + rD + ", f" + rB; return;
                case 40: ins.Text = "fneg f" + rD + ", f" + rB; return;
                case 72: ins.Text = "fmr f" + rD + ", f" + rB; return;
                case 136: ins.Text = "fnabs f" + rD + ", f" + rB; return;
                case 264: ins.Text = "fabs f" + rD + ", f" + rB; return;
                case 583: ins.Text = "mffs f" + rD; return;
                case 711: ins.Text = "mtfsf f" + rB; return;
            }
            DecodeFloatA(ins, w, rD, rA, rB, false);
        }

        // ---------------------------------------------------------------- how a loaded value is used

        // Looks at the next instructions after a float load into fReg and says what happens to it.
        public static string ClassifyFloatUse(Func<uint, uint?> wordAt, uint loadAddress, int fReg)
        {
            for (int k = 1; k <= 10; k++)
            {
                uint? wq = wordAt(loadAddress + (uint)(k * 4));
                if (!wq.HasValue) break;
                uint x = wq.Value;
                int op = (int)(x >> 26);
                int d = (int)((x >> 21) & 31), a = (int)((x >> 16) & 31), b = (int)((x >> 11) & 31), c = (int)((x >> 6) & 31);
                if (op == 59 || op == 63)
                {
                    int xo5 = (int)((x >> 1) & 31), xo10 = (int)((x >> 1) & 0x3FF);
                    if (op == 63 && (xo10 == 0 || xo10 == 32) && (a == fReg || b == fReg)) return "compared";
                    if ((xo5 == 25 || xo5 >= 28) && (a == fReg || c == fReg || (xo5 >= 28 && b == fReg))) return "multiplied";
                    if ((xo5 == 20 || xo5 == 21) && (a == fReg || b == fReg)) return "added";
                    if (xo5 == 18 && (a == fReg || b == fReg)) return "divided";
                    if (op == 63 && xo10 == 72 && b == fReg) return "copied";
                    if (d == fReg) return "used";
                }
                if ((op == 52 || op == 54) && d == fReg) return "stored";
                if (x == 0x4E800020) return "returned";
                if (op == 18 && (x & 1) != 0) return "passed to function";
            }
            return "used";
        }
    }
}
