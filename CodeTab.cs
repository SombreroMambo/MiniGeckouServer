using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // "Code" tab: a small disassembler for the running game.
    //  - Load Code: downloads the game's code area once (cached on disk afterwards), or loads a BIN dump.
    //  - Who Uses It: lists every instruction that reads or writes an address (e.g. 1052262C),
    //    with how the value is used (multiplied, compared, stored...).
    //  - Disassembly: readable instructions with data addresses and their current values filled in.
    //  - Values In Function: every game value a function reads; double-click to test it in Address Tester.
    public sealed partial class Form1
    {
        private TextBox txtCodeStart, txtCodeEnd, txtCodeFind, txtCodeAt;
        private NumericUpDown numCodeLines;
        private Label lblCodeStatus, lblCodeInfo;
        private DataGridView gridCodeRefs, gridCodeDis, gridCodeVals;
        private TabControl tabsCodeInner;
        private TabPage pageCodeRefs, pageCodeDis, pageCodeVals;

        private byte[] codeData;
        private uint codeBase;
        private volatile bool codeStop;

        private const uint CodeChunk = 0x00100000;

        private sealed class CodeRef
        {
            public uint Site, Function, Target;
            public string Kind, Text;
        }

        private sealed class CodeValue
        {
            public uint Address;
            public int Count;
            public string Uses = "";
            public string FirstSite = "";
        }

        private TabPage BuildCodeTab()
        {
            var page = new TabPage("Code");

            var bar1 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 4, 4, 0) };
            bar1.Controls.Add(NewLabel("Code area from"));
            txtCodeStart = new TextBox { Width = 85, Text = "0E000000" };
            Tip(txtCodeStart, "Start of the game's code to load. The default covers the kart code found so far.");
            bar1.Controls.Add(txtCodeStart);
            bar1.Controls.Add(NewLabel("to"));
            txtCodeEnd = new TextBox { Width = 85, Text = "0F000000" };
            Tip(txtCodeEnd, "End of the code area (16 MB by default). Parts that can't be read are skipped.");
            bar1.Controls.Add(txtCodeEnd);
            AddButton(bar1, "Load Code", 90, async delegate { await RunSafeAsync(delegate { return CodeLoadAsync(false); }); },
                "Downloads the code area from the Wii U once. The next time the saved copy is used instantly.");
            AddButton(bar1, "Reload From Wii U", 130, async delegate { await RunSafeAsync(delegate { return CodeLoadAsync(true); }); },
                "Downloads the code again, ignoring the saved copy (use after a game update or with another game).");
            AddButton(bar1, "Load BIN Dump...", 120, CodeLoadBinFile, "Uses a BIN dump you made in the Dump tab instead of downloading.");
            AddButton(bar1, "Stop Code Load", 115, delegate { codeStop = true; }, "Stops the download.");
            AddButton(bar1, "Detect Code Area", 125, async delegate { await RunSafeAsync(CodeDetectAreaAsync); },
                "Asks the Wii U where the game's code is and fills in the area (needs MiniGeckou Server v5).");
            lblCodeStatus = NewLabel("No code loaded yet.");
            bar1.Controls.Add(lblCodeStatus);

            var bar2 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 0, 4, 0) };
            bar2.Controls.Add(NewLabel("Who uses address:"));
            txtCodeFind = new TextBox { Width = 90, Font = new Font("Consolas", 10f) };
            Tip(txtCodeFind, "A game value address like 1052262C. Lists all code that reads or writes it.");
            txtCodeFind.KeyDown += async delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await RunSafeAsync(CodeFindAsync); }
            };
            bar2.Controls.Add(txtCodeFind);
            AddButton(bar2, "From Address Tester", 140, delegate { if (txtAtAddress != null) txtCodeFind.Text = CleanHex(txtAtAddress.Text); }, "Copies the address from the Address Tester tab.");
            AddButton(bar2, "Find", 60, async delegate { await RunSafeAsync(CodeFindAsync); }, "Searches the loaded code.");
            bar2.Controls.Add(NewLabel("   Disassemble at:"));
            txtCodeAt = new TextBox { Width = 90, Font = new Font("Consolas", 10f) };
            Tip(txtCodeAt, "A code address like 0E338380.");
            bar2.Controls.Add(txtCodeAt);
            numCodeLines = new NumericUpDown { Minimum = 8, Maximum = 4000, Value = 120, Width = 65 };
            Tip(numCodeLines, "How many instructions to show.");
            bar2.Controls.Add(numCodeLines);
            AddButton(bar2, "Show", 60, async delegate { await RunSafeAsync(delegate { return CodeShowAsync(false); }); }, "Disassembles from this address.");
            AddButton(bar2, "Whole Function", 115, async delegate { await RunSafeAsync(delegate { return CodeShowAsync(true); }); },
                "Finds the start and end of the function around this address and shows it, plus all values it reads.");

            lblCodeInfo = new Label
            {
                Dock = DockStyle.Top, AutoSize = false, Height = 22, Padding = new Padding(8, 3, 4, 0),
                Text = "Double-click: a found code line opens its function, a value opens it in Address Tester, a call/branch follows it. Right-click any cell to copy it (Ctrl+C = cell, Ctrl+Shift+C = whole rows)."
            };

            tabsCodeInner = new TabControl { Dock = DockStyle.Fill };

            pageCodeRefs = new TabPage("Who Uses It");
            gridCodeRefs = NewGrid();
            CodeAddCopySupport(gridCodeRefs);
            AddGridColumn(gridCodeRefs, "Site", "Code address");
            AddGridColumn(gridCodeRefs, "Function", "Function");
            AddGridColumn(gridCodeRefs, "Target", "Reads/writes");
            AddGridColumn(gridCodeRefs, "Kind", "How");
            AddGridColumn(gridCodeRefs, "Insn", "Instruction");
            gridCodeRefs.Columns["Insn"].FillWeight = 200;
            gridCodeRefs.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                txtCodeAt.Text = Convert.ToString(gridCodeRefs.Rows[e.RowIndex].Cells["Site"].Value);
                await RunSafeAsync(delegate { return CodeShowAsync(true); });
            };
            var refsBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AtAddExportButtons(refsBar, gridCodeRefs, "CodeWhoUses");
            pageCodeRefs.Controls.Add(gridCodeRefs);
            pageCodeRefs.Controls.Add(refsBar);

            pageCodeDis = new TabPage("Disassembly");
            gridCodeDis = NewGrid();
            CodeAddCopySupport(gridCodeDis);
            gridCodeDis.Font = new Font("Consolas", 9.5f);
            AddGridColumn(gridCodeDis, "Addr", "Address");
            AddGridColumn(gridCodeDis, "Hex", "Hex");
            AddGridColumn(gridCodeDis, "Insn", "Instruction");
            AddGridColumn(gridCodeDis, "Note", "Value / note");
            AddGridColumn(gridCodeDis, "Flow", "Jumps");
            gridCodeDis.Columns["Insn"].FillWeight = 160;
            gridCodeDis.Columns["Note"].FillWeight = 200;
            gridCodeDis.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                object tag = gridCodeDis.Rows[e.RowIndex].Tag;
                var ins = tag as PpcDisasm.Insn;
                if (ins == null) return;
                uint? data = ins.DataAddress ?? ins.ValueAddress;
                if (data.HasValue && data.Value >= AtDataMin && data.Value < AtDataMax) { CodeSendToTester(data.Value); return; }
                if (ins.BranchTarget.HasValue && CodeWordAt(ins.BranchTarget.Value).HasValue)
                {
                    txtCodeAt.Text = ins.BranchTarget.Value.ToString("X8");
                    await RunSafeAsync(delegate { return CodeShowAsync(true); });
                }
            };
            var disBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AtAddExportButtons(disBar, gridCodeDis, "Disassembly");
            pageCodeDis.Controls.Add(gridCodeDis);
            pageCodeDis.Controls.Add(disBar);

            pageCodeVals = new TabPage("Values In Function");
            gridCodeVals = NewGrid();
            CodeAddCopySupport(gridCodeVals);
            AddGridColumn(gridCodeVals, "Address", "Address");
            AddGridColumn(gridCodeVals, "Hex", "Hex");
            AddGridColumn(gridCodeVals, "Float", "As float");
            AddGridColumn(gridCodeVals, "Count", "Reads");
            AddGridColumn(gridCodeVals, "Uses", "How");
            AddGridColumn(gridCodeVals, "First", "First at");
            AddGridColumn(gridCodeVals, "Shared", "Whole game (Shared?)");
            AddGridColumn(gridCodeVals, "Name", "Name");
            gridCodeVals.Columns["Uses"].FillWeight = 160;
            gridCodeVals.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                CodeSendToTester(ParseHexUInt(Convert.ToString(gridCodeVals.Rows[e.RowIndex].Cells["Address"].Value)));
            };
            var valsBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AtAddExportButtons(valsBar, gridCodeVals, "FunctionValues");
            AddButton(valsBar, "Send All To Test Queue", 165, delegate { AtQueueAddFromGrid(gridCodeVals, "Address", "Hex", false); },
                "Adds every value of this function to the Test Queue with suggested test values (shared ones and math constants are left out).");
            valsBar.Controls.Add(NewLabel("Skip 0, 1, -1, 0.5 and math constants (6.283, 1.5708, 57.29, 0.01745): they are shared by lots of code."));
            pageCodeVals.Controls.Add(gridCodeVals);
            pageCodeVals.Controls.Add(valsBar);

            tabsCodeInner.TabPages.Add(pageCodeRefs);
            tabsCodeInner.TabPages.Add(pageCodeDis);
            tabsCodeInner.TabPages.Add(pageCodeVals);

            page.Controls.Add(tabsCodeInner);
            page.Controls.Add(lblCodeInfo);
            CodeBuildExtras(page);
            CodeBuildPatchHelper(page);
            page.Controls.Add(bar2);
            page.Controls.Add(bar1);
            return page;
        }

        // ------------------------------------------------------------------ code memory

        private uint? CodeWordAt(uint address)
        {
            if (codeData == null || address < codeBase) return null;
            ulong off = (ulong)address - codeBase;
            if (off + 4 > (ulong)codeData.Length) return null;
            return ReadUInt32BE(codeData, (int)off);
        }

        private static string CodeCachePath(uint start, uint end)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mambo",
                "CodeCache_" + start.ToString("X8") + "_" + end.ToString("X8") + ".bin");
        }

        private void CodeParseRange(out uint start, out uint end)
        {
            string s = CleanHex(txtCodeStart.Text), e = CleanHex(txtCodeEnd.Text);
            if (!IsEightHex(s) || !IsEightHex(e)) throw new FormatException("Code area start and end must be 8 hex digits.");
            start = ParseHexUInt(s) & ~3u;
            end = ParseHexUInt(e) & ~3u;
            if (end <= start) throw new FormatException("Code area end must be after the start.");
            if (end - start > 0x0E000000) throw new FormatException("Code area is limited to 224 MB (the whole game code area 02000000-10000000).");
        }

        private async Task CodeLoadAsync(bool forceReload)
        {
            uint start, end;
            CodeParseRange(out start, out end);
            string cache = CodeCachePath(start, end);

            if (!forceReload && File.Exists(cache))
            {
                codeData = File.ReadAllBytes(cache);
                codeBase = start;
                lblCodeStatus.Text = "Loaded saved copy " + start.ToString("X8") + "-" + end.ToString("X8") + " (" + (codeData.Length / 1024) + " KB).";
                Log("Code: " + lblCodeStatus.Text);
                CodeStartIndex();
                return;
            }

            codeStop = false;
            var data = new byte[end - start];
            int skipped = 0;
            for (uint pos = start; pos < end; pos += CodeChunk)
            {
                if (codeStop) { lblCodeStatus.Text = "Stopped."; Log("Code: download stopped."); return; }
                uint n = Math.Min(CodeChunk, end - pos);
                byte[] part = await DumpChunkBytesAsync(pos, n, 120000);
                if (part == null || part.Length < n) skipped++;
                else Buffer.BlockCopy(part, 0, data, (int)(pos - start), (int)n);
                lblCodeStatus.Text = "Downloading code " + ((ulong)(pos + n - start) * 100UL / (end - start)) + "%" + (skipped > 0 ? ", " + skipped + " MB unreadable" : "");
            }

            codeData = data;
            codeBase = start;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cache));
                File.WriteAllBytes(cache, data);
            }
            catch (Exception ex)
            {
                Log("Code: could not save the copy: " + ex.Message);
            }
            lblCodeStatus.Text = "Code loaded " + start.ToString("X8") + "-" + end.ToString("X8") + (skipped > 0 ? " (" + skipped + " MB could not be read, shown as zeros)" : "") + ".";
            Log("Code: " + lblCodeStatus.Text);
            CodeStartIndex();
        }

        private void CodeLoadBinFile()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Filter = "BIN dump (*.bin)|*.bin|All files (*.*)|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                uint start;
                Match m = Regex.Match(Path.GetFileName(dialog.FileName), @"([0-9A-Fa-f]{8})_([0-9A-Fa-f]{8})");
                if (m.Success) start = ParseHexUInt(m.Groups[1].Value);
                else
                {
                    string s = CleanHex(txtCodeStart.Text);
                    if (!IsEightHex(s)) throw new FormatException("Put the dump's start address in 'Code area from' first.");
                    start = ParseHexUInt(s);
                }
                codeData = File.ReadAllBytes(dialog.FileName);
                codeBase = start & ~3u;
                txtCodeStart.Text = codeBase.ToString("X8");
                txtCodeEnd.Text = (codeBase + (uint)codeData.Length).ToString("X8");
                lblCodeStatus.Text = "Loaded " + Path.GetFileName(dialog.FileName) + " at " + codeBase.ToString("X8") + " (" + (codeData.Length / 1024) + " KB).";
                Log("Code: " + lblCodeStatus.Text);
                CodeStartIndex();
            }
        }

        private void CodeRequireLoaded()
        {
            if (codeData == null) throw new InvalidOperationException("Load the code first (Load Code or Load BIN Dump).");
        }

        // ------------------------------------------------------------------ who uses an address

        private static bool CodeIsDForm(int op) { return op == 14 || (op >= 32 && op <= 55); }

        // Walks all "lis rX,hi" address constructions in the loaded code and reports every memory access
        // they lead to: onRef(site, instruction word, effective address, addressTakenOnly).
        private void CodeScan(Func<uint, bool> wanted, Action<uint, uint, uint, bool> onRef)
        {
            int n = codeData.Length / 4;
            var seen = new HashSet<uint>();
            for (int i = 0; i < n; i++)
            {
                uint w = ReadUInt32BE(codeData, i * 4);
                if ((w >> 26) != 15 || ((w >> 16) & 31) != 0) continue; // lis rD, hi
                int baseReg = (int)((w >> 21) & 31);
                uint baseVal = (w & 0xFFFF) << 16;
                int derivedReg = -1;
                uint derivedVal = 0;

                for (int j = i + 1; j < n && j < i + 24; j++)
                {
                    uint v = ReadUInt32BE(codeData, j * 4);
                    int op = (int)(v >> 26);
                    int vD = (int)((v >> 21) & 31), vA = (int)((v >> 16) & 31);
                    int si = (short)(v & 0xFFFF);
                    if (v == 0x4E800020 || (op == 18 && (v & 1) == 0)) break;

                    int fromReg = -1;
                    uint fromVal = 0;
                    if (vA == baseReg && vA != 0 && CodeIsDForm(op)) { fromReg = baseReg; fromVal = baseVal; }
                    else if (vA == derivedReg && vA != 0 && op >= 32 && op <= 55) { fromReg = derivedReg; fromVal = derivedVal; }

                    if (fromReg >= 0)
                    {
                        uint ea = (uint)(fromVal + si);
                        uint site = codeBase + (uint)(j * 4);
                        if (op == 14)
                        {
                            if (wanted(ea & ~3u) && seen.Add(site)) onRef(site, v, ea, true);
                            if (vD == baseReg) { baseVal = ea; continue; }
                            derivedReg = vD; derivedVal = ea;
                            continue;
                        }
                        if (wanted(ea & ~3u) && seen.Add(site)) onRef(site, v, ea, false);
                        bool gprLoad = op >= 32 && op <= 47 && op != 36 && op != 37 && op != 38 && op != 39 && op != 44 && op != 45 && op != 47;
                        if (gprLoad && vD == baseReg) break;
                        if (gprLoad && vD == derivedReg) derivedReg = -1;
                        continue;
                    }

                    int written = CodeWritesGpr(v);                       // register overwritten: stop following it
                    if (written == baseReg) break;
                    if (written == derivedReg) derivedReg = -1;
                }
            }
        }

        private List<CodeRef> CodeFindRefs(uint target)
        {
            var refs = new List<CodeRef>();
            uint t = target & ~3u;
            CodeScan(delegate (uint ea) { return ea == t; }, delegate (uint site, uint word, uint ea, bool taken)
            {
                refs.Add(CodeMakeRef(site, word, target, taken ? "address taken (pointer)" : null));
            });
            refs.Sort(delegate (CodeRef a, CodeRef b) { return a.Site.CompareTo(b.Site); });
            return refs;
        }

        // ------------------------------------------------------------------ usage index (Shared? column)

        private Dictionary<uint, int> codeUseCount;
        private Dictionary<uint, int> codeUseFlags;
        private volatile bool codeIndexReady;

        private const int UseMultiplied = 1, UseCompared = 2, UseAdded = 4, UseWritten = 8, UseWhole = 16, UsePointer = 32, UseOther = 64;

        private void CodeStartIndex()
        {
            codeIndexReady = false;
            if (codeData == null) return;
            lblCodeStatus.Text += " Counting value uses...";
            Task.Run(delegate
            {
                var count = new Dictionary<uint, int>();
                var flags = new Dictionary<uint, int>();
                CodeScan(delegate (uint ea) { return ea >= AtDataMin && ea < AtDataMax; }, delegate (uint site, uint word, uint ea, bool taken)
                {
                    uint key = ea & ~3u;
                    int c; count.TryGetValue(key, out c); count[key] = c + 1;
                    int op = (int)(word >> 26);
                    int f;
                    if (taken) f = UsePointer;
                    else if (op == 36 || op == 37 || op == 38 || op == 39 || op == 44 || op == 45 || (op >= 52 && op <= 55)) f = UseWritten;
                    else if (op == 48 || op == 49 || op == 50 || op == 51)
                    {
                        string use = PpcDisasm.ClassifyFloatUse(CodeWordAt, site, (int)((word >> 21) & 31));
                        f = use == "multiplied" ? UseMultiplied : use == "compared" ? UseCompared : use == "added" ? UseAdded : UseOther;
                    }
                    else f = UseWhole;
                    int old; flags.TryGetValue(key, out old); flags[key] = old | f;
                });
                return new Tuple<Dictionary<uint, int>, Dictionary<uint, int>>(count, flags);
            }).ContinueWith(delegate (Task<Tuple<Dictionary<uint, int>, Dictionary<uint, int>>> t)
            {
                if (t.IsFaulted) { Log("Code: counting uses failed: " + t.Exception.GetBaseException().Message); return; }
                codeUseCount = t.Result.Item1;
                codeUseFlags = t.Result.Item2;
                codeIndexReady = true;
                lblCodeStatus.Text = lblCodeStatus.Text.Replace(" Counting value uses...", "") + " " + codeUseCount.Count + " game values are used by this code.";
                Log("Code: usage index ready (" + codeUseCount.Count + " values).");
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private int CodeUseCount(uint address)
        {
            if (!codeIndexReady || codeUseCount == null) return 0;
            int c;
            return codeUseCount.TryGetValue(address & ~3u, out c) ? c : 0;
        }

        private static string CodeFlagsText(int f)
        {
            var parts = new List<string>();
            if ((f & UseMultiplied) != 0) parts.Add("multiplied");
            if ((f & UseCompared) != 0) parts.Add("compared");
            if ((f & UseAdded) != 0) parts.Add("added");
            if ((f & UseWritten) != 0) parts.Add("written");
            if ((f & UseWhole) != 0) parts.Add("whole number");
            if ((f & UsePointer) != 0) parts.Add("pointer");
            if ((f & UseOther) != 0) parts.Add("used");
            return string.Join(", ", parts);
        }

        // Text for the Shared? column: "" when off, otherwise e.g. "2× multiplied" or "40× SHARED".
        private string AtSharedText(uint address)
        {
            if (!atSettings.SharedColumn || !codeIndexReady) return "";
            int c = CodeUseCount(address);
            if (c == 0) return "-";
            int f;
            codeUseFlags.TryGetValue(address & ~3u, out f);
            return c + "× " + (c >= atSettings.SharedThreshold ? "SHARED " : "") + CodeFlagsText(f);
        }

        private string AtUsageText(uint address)
        {
            if (!atSettings.SharedColumn) return "";
            if (!codeIndexReady) return "  (Load Code in the Code tab to see how the game uses it)";
            int c = CodeUseCount(address);
            if (c == 0) return "  Not read by the loaded code";
            string t = AtSharedText(address);
            return "  Code: " + t + (c >= atSettings.SharedThreshold ? " - risky to change" : "");
        }

        // Which general register an instruction overwrites (-1 = none).
        private static int CodeWritesGpr(uint v)
        {
            int op = (int)(v >> 26), d = (int)((v >> 21) & 31), a = (int)((v >> 16) & 31);
            if (op == 7 || op == 8 || op == 12 || op == 13 || op == 14 || op == 15) return d;
            if (op >= 32 && op <= 47 && op != 36 && op != 37 && op != 38 && op != 39 && op != 44 && op != 45 && op != 47) return d;
            if (op == 20 || op == 21 || op == 23 || (op >= 24 && op <= 29)) return a;
            if (op == 31)
            {
                int xo = (int)((v >> 1) & 0x3FF);
                switch (xo)
                {
                    case 24: case 26: case 28: case 60: case 124: case 284: case 316: case 412: case 444:
                    case 476: case 536: case 792: case 824: case 922: case 954: case 183:
                        return a;
                    case 0: case 32: case 86: case 54: case 982: case 1014: case 598: case 151:
                    case 215: case 407: case 663: case 727: case 467:
                        return -1;
                    default:
                        return d;
                }
            }
            return -1;
        }

        private static uint? CodeBranchTarget(uint address, uint w)
        {
            int op = (int)(w >> 26);
            if (op == 16)
            {
                int bd = (short)(w & 0xFFFC);
                return (w & 2) != 0 ? (uint)bd : (uint)(address + bd);
            }
            if (op == 18 && (w & 1) == 0)
            {
                int li = (int)(w & 0x03FFFFFC);
                if ((li & 0x02000000) != 0) li -= 0x04000000;
                return (w & 2) != 0 ? (uint)li : (uint)(address + li);
            }
            return null;
        }

        // True when code in the 2 KB before a 'blr' jumps past it: then that blr is an early return, not the function end.
        private bool CodeJumpedOver(uint ret, uint a)
        {
            uint from = ret >= codeBase + 0x800 ? ret - 0x800 : codeBase;
            for (uint q = from; q < ret; q += 4)
            {
                uint? w = CodeWordAt(q);
                if (!w.HasValue) continue;
                uint? t = CodeBranchTarget(q, w.Value);
                if (t.HasValue && t.Value > ret && t.Value <= a + 4) return true;
            }
            return false;
        }

        private CodeRef CodeMakeRef(uint site, uint word, uint target, string kindOverride)
        {
            var regs = new PpcDisasm.RegState();
            regs.Gpr[(word >> 16) & 31] = target - (uint)(short)(word & 0xFFFF); // so the text shows the real address
            PpcDisasm.Insn ins = PpcDisasm.Decode(site, word, regs);
            string kind = kindOverride;
            if (kind == null)
            {
                if (ins.IsStore) kind = "WRITES it";
                else if (ins.IsFloat) kind = "float read, " + PpcDisasm.ClassifyFloatUse(CodeWordAt, site, ins.DestReg);
                else kind = "read (whole number)";
            }
            return new CodeRef { Site = site, Function = CodeFunctionStart(site), Target = target, Kind = kind, Text = ins.Text };
        }

        private async Task CodeFindAsync()
        {
            CodeRequireLoaded();
            string t = CleanHex((txtCodeFind.Text ?? "").Trim());
            if (!IsEightHex(t)) throw new FormatException("Address must be 8 hex digits, e.g. 1052262C.");
            uint target = ParseHexUInt(t);
            lblCodeStatus.Text = "Searching...";
            List<CodeRef> refs = await Task.Run(delegate { return CodeFindRefs(target); });

            gridCodeRefs.Rows.Clear();
            foreach (CodeRef r in refs)
                gridCodeRefs.Rows.Add(r.Site.ToString("X8"), CodeFunctionText(r.Function), r.Target.ToString("X8"), r.Kind, r.Text);
            int functions = refs.Select(delegate (CodeRef r) { return r.Function; }).Distinct().Count();
            lblCodeStatus.Text = refs.Count + " places in " + functions + " functions use " + target.ToString("X8") +
                (refs.Count == 0 ? " (none in the loaded area; try a bigger code area)" : "");
            Log("Code: " + lblCodeStatus.Text);
            tabsCodeInner.SelectedTab = pageCodeRefs;
        }

        // ------------------------------------------------------------------ functions and disassembly

        private static bool CodeIsPrologue(uint w)
        {
            return w == 0x7C0802A6 || ((w & 0xFFFF0000) == 0x94210000 && (w & 0x8000) != 0); // mflr r0 / stwu r1,-X(r1)
        }

        // Best guess at the start of the function that contains address a.
        private uint CodeFunctionStart(uint a)
        {
            uint p = a & ~3u;
            for (int k = 0; k < 0x2000; k++)
            {
                uint? w = CodeWordAt(p);
                if (!w.HasValue) return a;
                if ((w.Value & 0xFFFF0000) == 0x94210000 && (w.Value & 0x8000) != 0)
                {
                    uint? prev = CodeWordAt(p - 4);
                    return prev.HasValue && prev.Value == 0x7C0802A6 ? p - 4 : p;
                }
                if (p != (a & ~3u) && (w.Value == 0x4E800020 || w.Value == 0x4E800420) && !CodeJumpedOver(p, a)) return p + 4; // after blr / bctr
                if (p <= codeBase) return p;
                p -= 4;
            }
            return a;
        }

        private uint CodeFunctionEnd(uint start)
        {
            uint p = start;
            for (int k = 0; k < 3000; k++)
            {
                uint? w = CodeWordAt(p);
                uint? next = CodeWordAt(p + 4);
                if (!w.HasValue || !next.HasValue) return p + 4;
                bool endsHere = w.Value == 0x4E800020 || w.Value == 0x4E800420 || ((w.Value >> 26) == 18 && (w.Value & 1) == 0);
                if (endsHere && k > 0 && (CodeIsPrologue(next.Value) || next.Value == 0)) return p + 4;
                p += 4;
            }
            return p;
        }

        // v19.1: if the address is outside the loaded code area, load 4 MB around it first.
        private async Task CodeEnsureLoadedAsync(uint at)
        {
            if (codeData != null && CodeWordAt(at).HasValue) return;
            if (at < 0x02000000 || at >= 0x10000000) throw new InvalidOperationException(at.ToString("X8") + " is not a code address.");
            uint start = (at & ~0xFFFFFu);
            start = start >= 0x02100000 ? start - 0x100000 : 0x02000000;
            uint end = Math.Min(start + 0x400000u, 0x10000000u);
            txtCodeStart.Text = start.ToString("X8");
            txtCodeEnd.Text = end.ToString("X8");
            Log("Code: " + at.ToString("X8") + " was outside the loaded code area. Loading " + start.ToString("X8") + "-" + end.ToString("X8") + " first...");
            await CodeLoadAsync(false);
            if (codeData == null || !CodeWordAt(at).HasValue) throw new InvalidOperationException("Could not load the code around " + at.ToString("X8") + ".");
        }

        private async Task CodeShowAsync(bool wholeFunction)
        {
            string t = CleanHex((txtCodeAt.Text ?? "").Trim());
            if (!IsEightHex(t)) throw new FormatException("Code address must be 8 hex digits, e.g. 0E338380.");
            uint at = ParseHexUInt(t) & ~3u;
            await CodeEnsureLoadedAsync(at);
            CodeRequireLoaded();

            uint from = at, to;
            if (wholeFunction)
            {
                from = CodeFunctionStart(at);
                to = CodeFunctionEnd(from);
                if (!codeNavSuppress) CodeNavPush(at);
            }
            else to = at + (uint)numCodeLines.Value * 4;

            var lines = new List<PpcDisasm.Insn>();
            var regs = new PpcDisasm.RegState();
            for (uint p = from; p < to; p += 4)
            {
                uint? w = CodeWordAt(p);
                if (!w.HasValue) break;
                PpcDisasm.Insn ins = PpcDisasm.Decode(p, w.Value, regs);
                lines.Add(ins);
                if (ins.IsCall || ins.IsReturn) regs.Clear(); // calls overwrite registers
            }

            // Current values of the game data the lines read, plus the text behind address constants.
            var wanted = new List<uint>();
            foreach (PpcDisasm.Insn ins in lines)
            {
                if (ins.DataAddress.HasValue) wanted.Add(ins.DataAddress.Value);
                if (ins.ValueAddress.HasValue && ins.ValueAddress.Value >= AtDataMin && ins.ValueAddress.Value < AtDataMax)
                    for (uint k = 0; k < 64; k += 4) wanted.Add((ins.ValueAddress.Value & ~3u) + k);
            }
            Dictionary<uint, uint> values = await CodeReadWordsAsync(wanted);

            // Jumps inside the shown lines (for the Jumps column).
            var incoming = new Dictionary<uint, List<uint>>();
            foreach (PpcDisasm.Insn ins in lines)
                if (ins.BranchTarget.HasValue && !ins.IsCall && ins.BranchTarget.Value >= from && ins.BranchTarget.Value < to)
                {
                    List<uint> l;
                    if (!incoming.TryGetValue(ins.BranchTarget.Value, out l)) { l = new List<uint>(); incoming[ins.BranchTarget.Value] = l; }
                    l.Add(ins.Address);
                }

            gridCodeDis.Rows.Clear();
            int highlight = -1;
            var valueRows = new Dictionary<uint, CodeValue>();
            var texts = new List<string>();
            int writes = 0, calls = 0, multiplied = 0;
            for (int li = 0; li < lines.Count; li++)
            {
                PpcDisasm.Insn ins = lines[li];
                string note = "";
                if (ins.DataAddress.HasValue)
                {
                    uint da = ins.DataAddress.Value;
                    uint raw;
                    string what = ins.IsStore ? "writes " : "reads ";
                    string name = CodeLabelFor(da);
                    string label = da.ToString("X8") + (name != null ? " [" + name + "]" : "");
                    if (values.TryGetValue(da & ~3u, out raw))
                        note = what + label + " = " + (ins.IsFloat ? AtFmt(UIntToFloat(raw)) + " (" + raw.ToString("X8") + ")" : raw.ToString("X8"));
                    else note = what + label;
                    if (ins.IsStore) writes++;
                    if (!ins.IsStore && da >= AtDataMin && da < AtDataMax)
                    {
                        string use = ins.IsFloat ? PpcDisasm.ClassifyFloatUse(CodeWordAt, ins.Address, ins.DestReg) : "whole number";
                        if (ins.IsFloat) note += ", " + use;
                        if (use == "multiplied") multiplied++;
                        CodeValue cv;
                        if (!valueRows.TryGetValue(da, out cv)) { cv = new CodeValue { Address = da, FirstSite = ins.Address.ToString("X8") }; valueRows[da] = cv; }
                        cv.Count++;
                        if (cv.Uses.IndexOf(use, StringComparison.Ordinal) < 0) cv.Uses += (cv.Uses.Length > 0 ? ", " : "") + use;
                    }
                }
                else if (ins.ValueAddress.HasValue && ins.ValueAddress.Value >= 0x01000000)
                {
                    uint va = ins.ValueAddress.Value;
                    string text = CodeTextFrom(values, va);
                    string name = CodeLabelFor(va);
                    note = "address " + va.ToString("X8") + (name != null ? " [" + name + "]" : "") + (text != null ? "  text \"" + text + "\"" : "");
                    if (text != null && !texts.Contains(text)) texts.Add(text);
                }
                else if (ins.BranchTarget.HasValue)
                {
                    string name = CodeLabelFor(ins.BranchTarget.Value);
                    note = (ins.IsCall ? "calls function" : "jump") + (name != null ? " [" + name + "]" : "");
                    if (ins.IsCall) calls++;
                }
                if (ins.IsReturn) note = li < lines.Count - 1 && wholeFunction ? "return (early return)" : "return";

                string flow = "";
                if (ins.BranchTarget.HasValue && !ins.IsCall && ins.BranchTarget.Value >= from && ins.BranchTarget.Value < to)
                {
                    long lineDelta = ((long)ins.BranchTarget.Value - ins.Address) / 4;
                    flow = lineDelta < 0 ? "▲ loop back " + (-lineDelta) + " lines" : "▼ skip " + lineDelta + " lines";
                }
                List<uint> from2;
                if (incoming.TryGetValue(ins.Address, out from2))
                    flow += (flow.Length > 0 ? "  " : "") + "◀ target of " + string.Join(", ", from2.Select(delegate (uint a) { return a.ToString("X8"); }));

                int row = gridCodeDis.Rows.Add(ins.Address.ToString("X8"), ins.Word.ToString("X8"), ins.Text, note, flow);
                gridCodeDis.Rows[row].Tag = ins;
                if (codePatches.ContainsKey(ins.Address)) gridCodeDis.Rows[row].Cells["Note"].Value = "PATCHED (original " + codePatches[ins.Address].ToString("X8") + ")  " + note;
                if (atSettings.CodeColors)
                {
                    Color c = Color.Empty;
                    if (ins.IsReturn) c = Color.DarkOrange;
                    else if (ins.IsCall) c = Color.MediumPurple;
                    else if (ins.BranchTarget.HasValue) c = Color.Orchid;
                    else if (ins.IsStore) c = Color.IndianRed;
                    else if (ins.IsLoad) c = Color.SteelBlue;
                    else if ((ins.Word >> 26) == 59 || (ins.Word >> 26) == 63) c = Color.SeaGreen;
                    if (c != Color.Empty) gridCodeDis.Rows[row].DefaultCellStyle.ForeColor = c;
                }
                if (ins.Address == at && wholeFunction)
                {
                    highlight = row;
                    gridCodeDis.Rows[row].DefaultCellStyle.BackColor = Color.Khaki;
                    gridCodeDis.Rows[row].DefaultCellStyle.ForeColor = Color.Black;
                }
            }
            if (highlight >= 0) GridScrollTo(gridCodeDis, Math.Max(0, highlight - 8));

            gridCodeVals.Rows.Clear();
            foreach (CodeValue cv in valueRows.Values.OrderBy(delegate (CodeValue c) { return c.Address; }))
            {
                uint raw;
                bool known = values.TryGetValue(cv.Address & ~3u, out raw);
                gridCodeVals.Rows.Add(cv.Address.ToString("X8"), known ? raw.ToString("X8") : "?", known ? AtFmt(UIntToFloat(raw)) : "?", cv.Count, cv.Uses, cv.FirstSite, AtSharedText(cv.Address), CodeLabelFor(cv.Address) ?? "");
            }

            if (wholeFunction)
            {
                List<uint> callers = await Task.Run(delegate { return CodeFindCallers(from); });
                CodeFillCalls(lines, from, callers);
                string name = CodeLabelFor(from);
                lblCodeStatus.Text = "Function " + from.ToString("X8") + (name != null ? " \"" + name + "\"" : texts.Count > 0 ? " (uses text \"" + texts[0] + "\")" : "") +
                    ": " + lines.Count + " instructions, reads " + valueRows.Count + " game values (" + multiplied + "× multiplied), writes " + writes +
                    ", calls " + calls + ", called from " + callers.Count + " places" + (texts.Count > 1 ? ", texts: " + string.Join(", ", texts.Take(4)) : "") + ".";
            }
            else lblCodeStatus.Text = "From " + from.ToString("X8") + ": " + lines.Count + " instructions, reads " + valueRows.Count + " game values.";
            tabsCodeInner.SelectedTab = pageCodeDis;
        }

        // Reads 32-bit values for many addresses using as few DUMP commands as possible.
        private async Task<Dictionary<uint, uint>> CodeReadWordsAsync(IEnumerable<uint> addresses)
        {
            var result = new Dictionary<uint, uint>();
            var sorted = addresses.Select(delegate (uint a) { return a & ~3u; }).Distinct().OrderBy(delegate (uint a) { return a; }).ToList();
            var pending = new List<uint>();
            foreach (uint a in sorted)
            {
                uint? inCode = CodeWordAt(a);
                if (inCode.HasValue) { result[a] = inCode.Value; continue; }
                if (a >= AtDataMin && a < AtDataMax) pending.Add(a);
            }

            int i = 0;
            while (i < pending.Count)
            {
                uint start = pending[i];
                int j = i;
                while (j + 1 < pending.Count && pending[j + 1] - pending[j] < 0x1000 && pending[j + 1] + 4 - start <= 0x10000) j++;
                uint length = pending[j] + 4 - start;
                byte[] bytes = await DumpChunkBytesAsync(start, length, 15000);
                if (bytes != null && bytes.Length >= length)
                    for (int k = i; k <= j; k++) result[pending[k]] = ReadUInt32BE(bytes, (int)(pending[k] - start));
                i = j + 1;
            }
            return result;
        }

        private void CodeSendToTester(uint address)
        {
            if (txtAtAddress == null) return;
            txtAtAddress.Text = address.ToString("X8");
            foreach (TabPage p in mainTabs.TabPages)
                if (p.Text == "Address Tester") { mainTabs.SelectedTab = p; break; }
            Log("Code: sent " + address.ToString("X8") + " to Address Tester. Press Read there.");
        }
    }
}
