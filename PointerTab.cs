using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v17.5 - "Pointers" tab.
    //  Pointer text format (also accepted in My Codes "Address"):
    //    [10B8CA20]+58          = read 10B8CA20, add 58          (1 level)
    //    [[10B8CA20]+10]+58     = read 10B8CA20, +10, read that, +58 (2 levels)
    //  Parts: 1) Pointer Scanner (find + save candidates, re-check after a restart)
    //         2) Pointer Calculator (follow a pointer step by step, work out an offset, make a code)
    //         3) Number converter / hex calculator
    public sealed partial class Form1
    {
        public sealed class PtrCandidate
        {
            public string Expr { get; set; } = "";
            public string FoundAt { get; set; } = "";   // target address when it was found
        }

        private sealed class PtrStep
        {
            public uint Read;      // address that was read
            public uint Value;     // what it held
            public long Offset;    // offset added after it
        }

        private readonly List<PtrCandidate> ptrSaved = new List<PtrCandidate>();
        private DataGridView gridPtr;
        private TextBox txtPtrTarget, txtPtrMaxOff, txtPtrFrom, txtPtrTo, txtPtrRecheck;
        private ComboBox cmbPtrLevel;
        private Label lblPtrStatus, lblPtrSaved;
        private TextBox txtPcExpr, txtPcOut, txtPcPtrAddr, txtPcTarget, txtPcValue;
        private ComboBox cmbPcType;
        private TextBox txtNcIn, txtNcB, txtNcOut;
        private ComboBox cmbNcType;
        private bool ptrBusy;
        private volatile bool ptrStop;

        // Scrolling a grid that sits on a hidden tab throws "No room is available to display rows". Never let that stop anything.
        private static void GridScrollTo(DataGridView grid, int index)
        {
            if (grid == null || index < 0 || index >= grid.Rows.Count) return;
            if (!grid.Visible || grid.DisplayRectangle.Height <= grid.ColumnHeadersHeight) return;
            try { grid.FirstDisplayedScrollingRowIndex = index; }
            catch (InvalidOperationException) { }
            catch (ArgumentOutOfRangeException) { }
        }

        // Root fix for "No room is available to display rows": a tab that was never opened has no real size yet,
        // so its grids can't take a first row (WinForms tries to scroll the new row into view and fails).
        // Opening every tab once at startup gives every grid its real size. Runs in a blink, before you click anything.
        private void WarmUpAllTabs(Control root)
        {
            try
            {
                SuspendLayout();
                foreach (Control c in root.Controls) WarmUpTabsIn(c);
            }
            catch (Exception ex) { DebugWrite("WARM UP TABS", ex.ToString()); }
            finally { ResumeLayout(true); }
        }

        private static void WarmUpTabsIn(Control c)
        {
            var tc = c as TabControl;
            if (tc != null && tc.TabPages.Count > 0)
            {
                int keep = tc.SelectedIndex;
                for (int i = 0; i < tc.TabPages.Count; i++)
                {
                    tc.SelectedIndex = i;
                    tc.TabPages[i].PerformLayout();
                    foreach (Control child in tc.TabPages[i].Controls) WarmUpTabsIn(child);
                }
                tc.SelectedIndex = keep < 0 ? 0 : keep;
                return;
            }
            foreach (Control child in c.Controls) WarmUpTabsIn(child);
        }

        private string PtrSavedPath { get { return Path.Combine(AtDataDir, "PointerCandidates.json"); } }

        // ================================================================== shared parser / resolver

        internal static bool PtrTryParse(string text, out uint baseAddr, out List<long> offsets)
        {
            baseAddr = 0;
            offsets = new List<long>();
            string s = (text ?? "").Replace(" ", "").Replace("0x", "").Replace("0X", "").ToUpperInvariant();
            int depth = 0;
            while (depth < s.Length && s[depth] == '[') depth++;
            if (depth == 0 || depth > 6) return false;
            int i = depth;
            int close = s.IndexOf(']', i);
            if (close < 0) return false;
            string b = s.Substring(i, close - i);
            if (b.Length == 0 || b.Length > 8 || !IsHexString(b)) return false;
            baseAddr = ParseHexUInt(b.PadLeft(8, '0'));
            i = close;
            for (int level = 0; level < depth; level++)
            {
                if (i >= s.Length || s[i] != ']') return false;
                i++;
                long off = 0;
                if (i < s.Length && (s[i] == '+' || s[i] == '-'))
                {
                    bool neg = s[i] == '-';
                    i++;
                    int j = i;
                    while (j < s.Length && Uri.IsHexDigit(s[j])) j++;
                    string o = s.Substring(i, j - i);
                    if (o.Length == 0 || o.Length > 8) return false;
                    off = long.Parse(o, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    if (neg) off = -off;
                    i = j;
                }
                offsets.Add(off);
            }
            return i == s.Length;
        }

        internal static string PtrFormat(uint baseAddr, IList<long> offsets)
        {
            var sb = new StringBuilder();
            sb.Append('[', offsets.Count);
            sb.Append(baseAddr.ToString("X8", CultureInfo.InvariantCulture));
            foreach (long o in offsets)
            {
                sb.Append(']');
                if (o > 0) sb.Append('+').Append(o.ToString("X", CultureInfo.InvariantCulture));
                else if (o < 0) sb.Append('-').Append((-o).ToString("X", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string PtrOffText(long o)
        {
            return (o < 0 ? "-" : "+") + Math.Abs(o).ToString("X", CultureInfo.InvariantCulture);
        }

        private async Task<uint?> PtrReadWordAsync(uint address)
        {
            if ((address & 3) != 0 || address < AtDataMin || address >= AtDataMax) return null;
            Dictionary<uint, uint> d = await CodeReadWordsAsync(new[] { address });
            uint v;
            if (d.TryGetValue(address, out v)) return v;
            return null;
        }

        // Follows the pointer. Returns the final address, or null if a step pointed somewhere unreadable.
        private async Task<uint?> PtrResolveAsync(uint baseAddr, IList<long> offsets, List<PtrStep> steps)
        {
            uint addr = baseAddr;
            foreach (long off in offsets)
            {
                uint? v = await PtrReadWordAsync(addr);
                if (!v.HasValue) return null;
                if (steps != null) steps.Add(new PtrStep { Read = addr, Value = v.Value, Offset = off });
                if (v.Value < AtDataMin || v.Value >= AtDataMax) return null;
                addr = unchecked((uint)((long)v.Value + off));
            }
            return addr;
        }

        internal async Task<uint?> PtrResolveTextAsync(string text)
        {
            uint b; List<long> offs;
            if (!PtrTryParse(text, out b, out offs)) return null;
            return await PtrResolveAsync(b, offs, null);
        }

        // ================================================================== tab

        private TabPage PtrBuildTab()
        {
            var page = new TabPage("Pointers");
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            bool splitSet = false;
            split.SizeChanged += delegate
            {
                if (splitSet || split.Height < 400) return;
                splitSet = true;
                try { split.SplitterDistance = split.Height * 45 / 100; } catch (InvalidOperationException) { }
            };

            // ---------------- top: scanner
            var scan = new GroupBox { Text = "1. Pointer Scanner  (for things that move every time you start the game)", Dock = DockStyle.Fill };
            var scanTop = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            scanTop.Controls.Add(NewLabel("Target address (the money, health...):"));
            txtPtrTarget = new TextBox { Width = 90 }; scanTop.Controls.Add(txtPtrTarget);
            scanTop.Controls.Add(NewLabel("Max offset:"));
            txtPtrMaxOff = new TextBox { Width = 60, Text = "1000" }; scanTop.Controls.Add(txtPtrMaxOff);
            Tip(txtPtrMaxOff, "How far before the target the start of its block may be (hex). 1000 = 4 KB is a good start.");
            scanTop.Controls.Add(NewLabel("Look for pointers in:"));
            txtPtrFrom = new TextBox { Width = 80, Text = "10000000" }; scanTop.Controls.Add(txtPtrFrom);
            scanTop.Controls.Add(NewLabel("to"));
            txtPtrTo = new TextBox { Width = 80, Text = "11000000" }; scanTop.Controls.Add(txtPtrTo);
            AddButton(scanTop, "Use Game Data", 110, PtrUseGameDataAsync, "Fills in the game's fixed data area (from MODULES). Pointers found there never move.");
            scanTop.Controls.Add(NewLabel("Levels:"));
            cmbPtrLevel = new ComboBox { Width = 45, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbPtrLevel.Items.AddRange(new object[] { "1", "2", "3" }); cmbPtrLevel.SelectedIndex = 0;
            Tip(cmbPtrLevel, "1 = fixed address -> target block. 2 = fixed -> block -> target. 3 = fixed -> block -> block -> target (slow, for things like ammo that sit deep). Try 1, then 2, then 3.");
            scanTop.Controls.Add(cmbPtrLevel);
            AddButton(scanTop, "Scan", 70, PtrScanAsync, "Finds every pointer to the target. Then restart the game and use Re-check.");
            AddButton(scanTop, "Stop", 55, delegate { ptrStop = true; lblPtrStatus.Text = "Stopping..."; }, "Stops a running scan; what was found so far is kept and saved.");

            var scanBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 0, 4, 2) };
            AddButton(scanBar, "Save Candidates", 120, PtrSaveCandidates, "Keeps the current list so you can re-check it after restarting the game.");
            scanBar.Controls.Add(NewLabel("After a restart, the target's NEW address:"));
            txtPtrRecheck = new TextBox { Width = 90 }; scanBar.Controls.Add(txtPtrRecheck);
            AddButton(scanBar, "Re-check Saved", 115, PtrRecheckAsync, "Keeps only the saved pointers that now lead to the new address. Do this after 1 or 2 restarts.");
            AddButton(scanBar, "Refresh Values", 110, PtrRefreshAsync, "Follows every pointer in the list again and shows where it lands now.");
            AddButton(scanBar, "Add Selected to Cheats", 175, PtrAddSelectedToCodes, "Makes a cheat from the selected pointer (fill in the value in its edit window).");
            AddButton(scanBar, "To Calculator", 100, delegate
            {
                if (gridPtr.SelectedRows.Count > 0) { txtPcExpr.Text = Convert.ToString(gridPtr.SelectedRows[0].Cells["Expr"].Value); }
            }, "Puts the selected pointer into the calculator below.");
            lblPtrSaved = NewLabel("Saved: 0");
            scanBar.Controls.Add(lblPtrSaved);
            lblPtrStatus = NewLabel("Find the thing first (Search tab), then put its address in Target and click Scan.");
            scanBar.Controls.Add(lblPtrStatus);

            gridPtr = NewGrid();
            AddGridColumn(gridPtr, "Expr", "Pointer");
            AddGridColumn(gridPtr, "Base", "Fixed address");
            AddGridColumn(gridPtr, "Offsets", "Offsets");
            AddGridColumn(gridPtr, "Now", "Leads to now");
            AddGridColumn(gridPtr, "Value", "Value there");
            gridPtr.Columns["Expr"].FillWeight = 150;
            CodeAddCopySupport(gridPtr);
            scan.Controls.Add(gridPtr);
            scan.Controls.Add(scanBar);
            scan.Controls.Add(scanTop);
            split.Panel1.Controls.Add(scan);

            // ---------------- bottom: calculator + converter
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };

            var calc = new GroupBox { Text = "2. Pointer Calculator", Width = 1100, Height = 250 };
            var cs = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var c1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            c1.Controls.Add(NewLabel("Pointer:"));
            txtPcExpr = new TextBox { Width = 230, Text = "[10B8CA20]+58" }; c1.Controls.Add(txtPcExpr);
            Tip(txtPcExpr, "Example: [10B8CA20]+58   or 2 levels: [[10B8CA20]+10]+58");
            AddButton(c1, "Follow", 70, PtrCalcFollowAsync, "Reads the pointer on the Wii U step by step and shows where it ends up.");
            AddButton(c1, "To Read/Write", 105, PtrCalcToReadWriteAsync, "Follows the pointer and puts the final address in the Address Tester.");
            c1.Controls.Add(NewLabel("Value:"));
            txtPcValue = new TextBox { Width = 90, Text = "9999999" }; c1.Controls.Add(txtPcValue);
            cmbPcType = new ComboBox { Width = 60, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbPcType.Items.AddRange(new object[] { "Int", "Float", "Hex" }); cmbPcType.SelectedIndex = 0;
            c1.Controls.Add(cmbPcType);
            AddButton(c1, "Write Once", 85, PtrCalcWriteAsync, "Follows the pointer and writes the value there one time.");
            AddButton(c1, "Add to Cheats", 120, PtrCalcAddCode, "Makes a cheat that follows this pointer every time (works in every session).");
            cs.Controls.Add(c1);

            var c2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            c2.Controls.Add(NewLabel("Work out an offset:  fixed address"));
            txtPcPtrAddr = new TextBox { Width = 90 }; c2.Controls.Add(txtPcPtrAddr);
            c2.Controls.Add(NewLabel("target address"));
            txtPcTarget = new TextBox { Width = 90 }; c2.Controls.Add(txtPcTarget);
            AddButton(c2, "Work Out", 80, PtrCalcOffsetAsync, "Reads what the fixed address holds now and works out the offset to the target.");
            cs.Controls.Add(c2);

            txtPcOut = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 1080, Height = 140, Font = new Font("Consolas", 9.5f) };
            cs.Controls.Add(txtPcOut);
            calc.Controls.Add(cs);
            bottom.Controls.Add(calc);

            var conv = new GroupBox { Text = "3. Number Converter / Hex Calculator", Width = 1100, Height = 170 };
            var vs = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var v1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            v1.Controls.Add(NewLabel("Number:"));
            txtNcIn = new TextBox { Width = 120 }; v1.Controls.Add(txtNcIn);
            cmbNcType = new ComboBox { Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbNcType.Items.AddRange(new object[] { "Hex (8 digits)", "Whole number", "Float (decimal)" }); cmbNcType.SelectedIndex = 0;
            v1.Controls.Add(cmbNcType);
            v1.Controls.Add(NewLabel("Second number (hex):"));
            txtNcB = new TextBox { Width = 90 }; v1.Controls.Add(txtNcB);
            AddButton(v1, "A + B", 55, delegate { PtrHexMath(true); }, "Adds two hex numbers (for example pointer value + offset).");
            AddButton(v1, "A - B", 55, delegate { PtrHexMath(false); }, "Subtracts two hex numbers (for example target - pointer value = offset).");
            vs.Controls.Add(v1);
            txtNcOut = new TextBox { Multiline = true, ReadOnly = true, Width = 1080, Height = 95, Font = new Font("Consolas", 9.5f) };
            vs.Controls.Add(txtNcOut);
            txtNcIn.TextChanged += delegate { PtrConvert(); };
            cmbNcType.SelectedIndexChanged += delegate { PtrConvert(); };
            conv.Controls.Add(vs);
            bottom.Controls.Add(conv);

            split.Panel2.Controls.Add(bottom);
            page.Controls.Add(split);
            PtrLoadSaved();
            return page;
        }

        // ================================================================== scanner

        private bool PtrReadHexBox(TextBox box, string what, out uint value)
        {
            value = 0;
            string t = CleanHex(box.Text);
            if (t.Length == 0 || t.Length > 8 || !IsHexString(t)) { Log("Pointers: " + what + " must be a hex number."); return false; }
            value = ParseHexUInt(t.PadLeft(8, '0'));
            return true;
        }

        private async Task PtrUseGameDataAsync()
        {
            if (!memoryConnected) { Log("Pointers: connect first."); return; }
            try
            {
                List<string> lines = await SendLinesAsync("MODULES", "END MODULES", 15000);
                foreach (string l in lines)
                {
                    string[] p = l.Split(' ');
                    if (p.Length < 9 || p[1] != "TEXT" || !p[0].EndsWith(".rpx", StringComparison.OrdinalIgnoreCase)) continue;
                    uint da, ds;
                    if (!uint.TryParse(p[5], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out da)) continue;
                    if (!uint.TryParse(p[6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ds)) continue;
                    txtPtrFrom.Text = da.ToString("X8");
                    txtPtrTo.Text = ((da + ds + 3) & ~3u).ToString("X8");
                    Log("Pointers: game data area of " + p[0] + " = " + txtPtrFrom.Text + "-" + txtPtrTo.Text + ".");
                    return;
                }
                Log("Pointers: could not find the game's data area in MODULES. Fill in From/To by hand (Code tab > Detect Code Area shows it).");
            }
            catch (Exception ex) { Log("Pointers: MODULES failed (" + ex.Message + ")."); }
        }

        // One SEARCHRANGE on the Wii U: every 4-byte value between lo and hi inside [from,to). Returns (address, value).
        private async Task<List<KeyValuePair<uint, uint>>> PtrRangeSearchAsync(uint from, uint to, uint lo, uint hi, int max)
        {
            var list = new List<KeyValuePair<uint, uint>>();
            string cmd = "SEARCHRANGE " + from.ToString("X8") + " " + to.ToString("X8") + " " + lo.ToString("X8") + " " + hi.ToString("X8") + " U32 " + max.ToString(CultureInfo.InvariantCulture);
            List<string> lines = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { lines = await SendLinesAsync(cmd, "END MATCHES", 600000); }
                catch (Exception ex) { if (attempt == 2) throw; DebugWrite("POINTER SEARCH RETRY", ex.Message); }
                if (lines != null && lines.Count > 0) break;
                await Task.Delay(400);   // the plugin was busy with another request; try again
            }
            if (lines == null) lines = new List<string>();
            if (lines.Count == 0) throw new InvalidOperationException("the plugin gave no answer for " + from.ToString("X8") + "-" + to.ToString("X8") + " (busy or that memory can't be searched)");
            if (!lines[0].StartsWith("OK SEARCHRANGE", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(lines.Count > 0 ? lines[0] : "no answer (plugin v5 needed)");
            for (int i = 1; i < lines.Count; i++)
            {
                string l = lines[i];
                if (l.Length < 17 || l.StartsWith("END", StringComparison.Ordinal)) continue;
                uint a, v;
                if (!uint.TryParse(l.Substring(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a)) continue;
                if (!uint.TryParse(l.Substring(9, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) continue;
                if ((v & 3) != 0) continue; // block starts are 4-byte aligned
                list.Add(new KeyValuePair<uint, uint>(a, v));
            }
            return list;
        }

        // Static pointers: (value, address) pairs from the fixed data, sorted by value, for fast "who points near X" lookups.
        private uint[] ptrStVal, ptrStAddr;

        private async Task PtrLoadStaticAsync(uint from, uint to)
        {
            lblPtrStatus.Text = "Reading the fixed data once (" + ((to - from) / 1024).ToString("N0", CultureInfo.InvariantCulture) + " KB)...";
            PumpUi();
            atStop = false;
            byte[] bytes = await AtDumpRangeAsync(from, to - from, "Reading fixed data", lblPtrStatus, null);
            var vals = new List<uint>(); var addrs = new List<uint>();
            for (int i = 0; i + 4 <= bytes.Length; i += 4)
            {
                uint v = (uint)(bytes[i] << 24 | bytes[i + 1] << 16 | bytes[i + 2] << 8 | bytes[i + 3]);
                if (v < 0x10000000 || v >= 0x50000000 || (v & 3) != 0) continue;
                vals.Add(v); addrs.Add(from + (uint)i);
            }
            ptrStVal = vals.ToArray(); ptrStAddr = addrs.ToArray();
            Array.Sort(ptrStVal, ptrStAddr);
        }

        // Every fixed address whose value lies in [lo, hi].
        private IEnumerable<KeyValuePair<uint, uint>> PtrStaticPointing(uint lo, uint hi)
        {
            int i = Array.BinarySearch(ptrStVal, lo);
            if (i < 0) i = ~i;
            else while (i > 0 && ptrStVal[i - 1] == lo) i--;
            for (; i < ptrStVal.Length && ptrStVal[i] <= hi; i++)
                yield return new KeyValuePair<uint, uint>(ptrStAddr[i], ptrStVal[i]);
        }

        private async Task PtrScanAsync()
        {
            if (ptrBusy) { Log("Pointers: busy, wait a moment."); return; }
            if (!memoryConnected) { Log("Pointers: connect first."); return; }
            uint target, maxOff, from, to;
            if (!PtrReadHexBox(txtPtrTarget, "Target", out target) || !PtrReadHexBox(txtPtrMaxOff, "Max offset", out maxOff) ||
                !PtrReadHexBox(txtPtrFrom, "From", out from) || !PtrReadHexBox(txtPtrTo, "To", out to)) return;
            if (to <= from) { Log("Pointers: 'to' must be bigger than 'from'."); return; }
            from &= ~3u; to = (to + 3) & ~3u;
            if (maxOff > 0x100000) maxOff = 0x100000;
            int levels = cmbPtrLevel.SelectedIndex + 1;
            ptrBusy = true;
            ptrStop = false;
            bool codesWereOn = mcTimer != null && mcTimer.Enabled;
            if (codesWereOn) mcTimer.Enabled = false;   // My Codes pauses during the scan so they don't fight over the connection
            try
            {
                gridPtr.Rows.Clear();
                await PtrLoadStaticAsync(from, to);
                uint lo = target >= maxOff ? target - maxOff : 0;
                var found = new List<KeyValuePair<string, long>>(); // expr, sort key (total offset size)

                foreach (var kv in PtrStaticPointing(lo, target))
                {
                    long off = (long)target - kv.Value;
                    found.Add(new KeyValuePair<string, long>(PtrFormat(kv.Key, new long[] { off }), off));
                }

                if (levels >= 2)
                {
                    // 1) every block anywhere in memory that points near the target (no small limit any more)
                    var mids = new List<KeyValuePair<uint, uint>>();
                    for (uint piece = 0x10000000; piece < 0x4E000000 && mids.Count < 60000 && !ptrStop; piece += 0x02000000)
                    {
                        lblPtrStatus.Text = "Level 2: looking for blocks that point to the target in " + piece.ToString("X8") + "... (" + mids.Count + " so far)";
                        PumpUi();
                        try { mids.AddRange(await PtrRangeSearchAsync(piece, piece + 0x02000000, lo, target, 20000)); }
                        catch (InvalidOperationException ex) { DebugWrite("POINTER LEVEL2 PIECE", ex.Message); }
                    }
                    // 2) fixed addresses that point near each of those blocks (looked up on the PC, so it's fast)
                    lblPtrStatus.Text = "Level 2: matching " + mids.Count + " blocks with the fixed data...";
                    PumpUi();
                    foreach (var mid in mids)
                    {
                        if (mid.Key >= from && mid.Key < to) continue; // that's already a level-1 pointer
                        uint lo2 = mid.Key >= maxOff ? mid.Key - maxOff : 0;
                        foreach (var top in PtrStaticPointing(lo2, mid.Key))
                        {
                            long o1 = (long)mid.Key - top.Value, o2 = (long)target - mid.Value;
                            found.Add(new KeyValuePair<string, long>(PtrFormat(top.Key, new long[] { o1, o2 }), o1 + o2));
                        }
                        if (found.Count > 50000) break;
                    }

                    if (levels == 3 && !ptrStop)
                    {
                        // Level 3: blocks that point near any of those blocks, then fixed addresses that point near those.
                        var m1Val = new Dictionary<uint, uint>();
                        foreach (var m in mids) if (!(m.Key >= from && m.Key < to) && !m1Val.ContainsKey(m.Key)) m1Val[m.Key] = m.Value;
                        uint[] m1 = m1Val.Keys.OrderBy(x => x).ToArray();
                        // Group the wanted value ranges into spans so one search covers many of them.
                        var spans = new List<KeyValuePair<uint, uint>>();
                        foreach (uint k in m1)
                        {
                            uint a1 = k >= maxOff ? k - maxOff : 0;
                            if (spans.Count > 0 && a1 <= spans[spans.Count - 1].Value + 0x100000 && k - spans[spans.Count - 1].Key <= 0x01000000)
                                spans[spans.Count - 1] = new KeyValuePair<uint, uint>(spans[spans.Count - 1].Key, k);
                            else spans.Add(new KeyValuePair<uint, uint>(a1, k));
                        }
                        Log("Pointers: level 3 has " + m1.Length + " blocks in " + spans.Count + " groups to search. This can take a while (Stop keeps what was found).");
                        int si = 0;
                        foreach (var span in spans)
                        {
                            si++;
                            if (ptrStop || found.Count > 100000) break;
                            for (uint piece = 0x10000000; piece < 0x4E000000 && !ptrStop; piece += 0x08000000)
                            {
                                uint pend = Math.Min(0x4E000000u, piece + 0x08000000);
                                lblPtrStatus.Text = "Level 3: group " + si + " / " + spans.Count + ", memory " + piece.ToString("X8") + "... (" + found.Count + " found)";
                                PumpUi();
                                List<KeyValuePair<uint, uint>> m2;
                                try { m2 = await PtrRangeSearchAsync(piece, pend, span.Key, span.Value, 50000); }
                                catch (InvalidOperationException ex) { DebugWrite("POINTER LEVEL3 PIECE", ex.Message); continue; }
                                foreach (var two in m2)
                                {
                                    if (two.Key >= from && two.Key < to) continue; // a fixed address here = already a level-2 result
                                    // which level-1 blocks does this value point near?
                                    int j = Array.BinarySearch(m1, two.Value);
                                    if (j < 0) j = ~j;
                                    for (; j < m1.Length && m1[j] - two.Value <= maxOff; j++)
                                    {
                                        uint k = m1[j];
                                        uint lo3 = two.Key >= maxOff ? two.Key - maxOff : 0;
                                        foreach (var top in PtrStaticPointing(lo3, two.Key))
                                        {
                                            long o1 = (long)two.Key - top.Value, o2 = (long)k - two.Value, o3 = (long)target - m1Val[k];
                                            found.Add(new KeyValuePair<string, long>(PtrFormat(top.Key, new long[] { o1, o2, o3 }), o1 + o2 + o3));
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                var seen = new HashSet<string>();
                Dictionary<uint, uint> vals = await CodeReadWordsAsync(new[] { target });
                uint tv; string tvText = vals.TryGetValue(target, out tv) ? AtDescribe(tv) : "?";
                var rows = new List<DataGridViewRow>();
                foreach (var f in found.OrderBy(x => x.Value))
                {
                    if (!seen.Add(f.Key)) continue;
                    uint b; List<long> offs;
                    PtrTryParse(f.Key, out b, out offs);
                    if (rows.Count < 5000)
                    {
                        var r = new DataGridViewRow();
                        r.CreateCells(gridPtr, f.Key, b.ToString("X8"), string.Join(" ", offs.Select(PtrOffText)), target.ToString("X8"), tvText);
                        rows.Add(r);
                    }
                }
                gridPtr.Rows.AddRange(rows.ToArray());

                // Save straight away (all of them, not only the ones shown), so a restart can't lose them.
                ptrSaved.Clear();
                foreach (string e in seen) ptrSaved.Add(new PtrCandidate { Expr = e, FoundAt = target.ToString("X8") });
                AtSaveJson(PtrSavedPath, ptrSaved);
                lblPtrSaved.Text = "Saved: " + ptrSaved.Count;

                lblPtrStatus.Text = seen.Count + " pointers found and saved" + (seen.Count > rows.Count ? " (list shows the first " + rows.Count + ")" : "") +
                                    ". Restart the game, find the thing again and use 'Re-check Saved'.";
                Log("Pointers: scan for " + target.ToString("X8") + " found " + seen.Count + " pointers (levels: " + levels + "), all saved.");
            }
            catch (Exception ex)
            {
                lblPtrStatus.Text = "Scan failed: " + ex.Message;
                Log("Pointers: scan failed (" + ex.Message + ").");
            }
            finally
            {
                ptrBusy = false;
                if (codesWereOn && chkMcActive != null && chkMcActive.Checked) mcTimer.Enabled = true;
            }
        }

        private void PtrSaveCandidates()
        {
            ptrSaved.Clear();
            string at = CleanHex(txtPtrTarget.Text);
            foreach (DataGridViewRow r in gridPtr.Rows)
                ptrSaved.Add(new PtrCandidate { Expr = Convert.ToString(r.Cells["Expr"].Value), FoundAt = at });
            AtSaveJson(PtrSavedPath, ptrSaved);
            lblPtrSaved.Text = "Saved: " + ptrSaved.Count;
            Log("Pointers: saved " + ptrSaved.Count + " candidates (kept after closing MIYABI).");
        }

        private void PtrLoadSaved()
        {
            try
            {
                if (File.Exists(PtrSavedPath))
                {
                    var l = JsonSerializer.Deserialize<List<PtrCandidate>>(File.ReadAllText(PtrSavedPath));
                    if (l != null) { ptrSaved.Clear(); ptrSaved.AddRange(l); }
                }
            }
            catch (Exception ex) { DebugWrite("POINTERS LOAD", ex.ToString()); }
            if (lblPtrSaved != null) lblPtrSaved.Text = "Saved: " + ptrSaved.Count;
        }

        // Reads many words in one go (plugin READMANY, up to 1000 per request). Unreadable addresses are left out.
        private async Task<Dictionary<uint, uint>> PtrReadManyAsync(IEnumerable<uint> addresses)
        {
            var result = new Dictionary<uint, uint>();
            var list = addresses.Where(x => (x & 3) == 0 && x >= AtDataMin && x < AtDataMax).Distinct().ToList();
            for (int i = 0; i < list.Count; i += 1000)
            {
                if (ptrStop) break;
                var part = list.Skip(i).Take(1000).ToList();
                var sb = new StringBuilder("READMANY");
                foreach (uint x in part) sb.Append(' ').Append(x.ToString("X8"));
                List<string> lines = null;
                for (int attempt = 0; attempt < 3 && (lines == null || lines.Count == 0); attempt++)
                {
                    try { lines = await SendLinesAsync(sb.ToString(), "OK", 30000); }
                    catch (Exception ex) { if (attempt == 2) throw; DebugWrite("READMANY RETRY", ex.Message); await Task.Delay(300); }
                }
                if (lines == null || lines.Count == 0 || !lines[0].StartsWith("OK", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("READMANY failed: " + (lines != null && lines.Count > 0 ? lines[0] : "no answer"));
                string[] p = lines[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                for (int k = 0; k < part.Count && k + 1 < p.Length; k++)
                {
                    uint v;
                    if (uint.TryParse(p[k + 1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) result[part[k]] = v;
                }
                if (i % 10000 == 0) { lblPtrStatus.Text = "Reading... " + Math.Min(i + 1000, list.Count) + " / " + list.Count; PumpUi(); }
            }
            return result;
        }

        private async Task PtrRecheckAsync()
        {
            if (ptrBusy) return;
            if (!memoryConnected) { Log("Pointers: connect first."); return; }
            if (ptrSaved.Count == 0) { Log("Pointers: nothing saved yet. Scan first (it saves by itself)."); return; }
            uint target;
            if (!PtrReadHexBox(txtPtrRecheck, "New address", out target)) return;
            ptrBusy = true;
            ptrStop = false;
            bool codesWereOn = mcTimer != null && mcTimer.Enabled;
            if (codesWereOn) mcTimer.Enabled = false;
            try
            {
                // Follow all pointers together, one step at a time, reading each step's addresses in big batches.
                int n = ptrSaved.Count;
                var cur = new uint[n]; var offs = new List<long>[n]; var alive = new bool[n];
                int maxDepth = 0;
                for (int i = 0; i < n; i++)
                {
                    uint b; List<long> o;
                    alive[i] = PtrTryParse(ptrSaved[i].Expr, out b, out o);
                    cur[i] = b; offs[i] = o ?? new List<long>();
                    if (alive[i]) maxDepth = Math.Max(maxDepth, offs[i].Count);
                }
                for (int step = 0; step < maxDepth && !ptrStop; step++)
                {
                    lblPtrStatus.Text = "Re-checking step " + (step + 1) + " / " + maxDepth + "...";
                    PumpUi();
                    var want = new List<uint>();
                    for (int i = 0; i < n; i++) if (alive[i] && step < offs[i].Count) want.Add(cur[i]);
                    Dictionary<uint, uint> got = await PtrReadManyAsync(want);
                    for (int i = 0; i < n; i++)
                    {
                        if (!alive[i] || step >= offs[i].Count) continue;
                        uint v;
                        if (!got.TryGetValue(cur[i], out v) || v < AtDataMin || v >= AtDataMax) { alive[i] = false; continue; }
                        cur[i] = unchecked((uint)((long)v + offs[i][step]));
                    }
                }
                if (ptrStop) { lblPtrStatus.Text = "Re-check stopped; nothing changed."; return; }

                var keep = new List<PtrCandidate>();
                for (int i = 0; i < n; i++) if (alive[i] && cur[i] == target) keep.Add(ptrSaved[i]);

                gridPtr.Rows.Clear();
                Dictionary<uint, uint> tv = await PtrReadManyAsync(new[] { target & ~3u });
                uint tvv; string tvText = tv.TryGetValue(target & ~3u, out tvv) ? AtDescribe(tvv) : "?";
                var rows = new List<DataGridViewRow>();
                foreach (PtrCandidate c in keep.Take(5000))
                {
                    uint b; List<long> o; PtrTryParse(c.Expr, out b, out o);
                    var r = new DataGridViewRow();
                    r.CreateCells(gridPtr, c.Expr, b.ToString("X8"), string.Join(" ", o.Select(PtrOffText)), target.ToString("X8"), tvText);
                    rows.Add(r);
                }
                gridPtr.Rows.AddRange(rows.ToArray());

                int before = ptrSaved.Count;
                if (keep.Count > 0)   // when none survive, keep the old list (so a typo in the address can't wipe it)
                {
                    ptrSaved.Clear(); ptrSaved.AddRange(keep);
                    AtSaveJson(PtrSavedPath, ptrSaved);
                }
                lblPtrSaved.Text = "Saved: " + ptrSaved.Count;
                lblPtrStatus.Text = keep.Count + " of " + before + " still lead to " + target.ToString("X8") + "." +
                                    (keep.Count == 0 ? " None survived (the saved list was kept). Scan again with a higher Level or Max offset 2000." :
                                     keep.Count <= 20 ? " Those are your pointers! Pick one (shortest offsets first)." : " Restart once more and re-check again.");
                Log("Pointers: re-check kept " + keep.Count + " of " + before + ".");
            }
            catch (Exception ex) { lblPtrStatus.Text = "Re-check failed: " + ex.Message; Log("Pointers: re-check failed (" + ex.Message + ")."); }
            finally
            {
                ptrBusy = false;
                if (codesWereOn && chkMcActive != null && chkMcActive.Checked) mcTimer.Enabled = true;
            }
        }

        private async Task PtrRefreshAsync()
        {
            if (ptrBusy || !memoryConnected) return;
            ptrBusy = true;
            try
            {
                foreach (DataGridViewRow r in gridPtr.Rows)
                {
                    uint? now = await PtrResolveTextAsync(Convert.ToString(r.Cells["Expr"].Value));
                    if (!now.HasValue) { r.Cells["Now"].Value = "(broken)"; r.Cells["Value"].Value = ""; continue; }
                    uint? v = await PtrReadWordAsync(now.Value & ~3u);
                    r.Cells["Now"].Value = now.Value.ToString("X8");
                    r.Cells["Value"].Value = v.HasValue ? AtDescribe(v.Value) : "?";
                }
                lblPtrStatus.Text = "Refreshed.";
            }
            finally { ptrBusy = false; }
        }

        private void PtrAddSelectedToCodes()
        {
            int n = 0;
            foreach (DataGridViewRow r in gridPtr.SelectedRows)
            {
                ChtAddCode(Convert.ToString(r.Cells["Expr"].Value), "", "Int", "Keep", "Pointer code");
                n++;
            }
            if (n == 0) { Log("Pointers: select a row first."); return; }
            ChtAddCodesDone(n, "Pointers");
        }

        // ================================================================== calculator

        private async Task<uint?> PtrCalcResolveShowAsync()
        {
            uint b; List<long> offs;
            if (!PtrTryParse(txtPcExpr.Text, out b, out offs)) { txtPcOut.Text = "Pointer not understood. Use [10B8CA20]+58  or  [[10B8CA20]+10]+58"; return null; }
            if (!memoryConnected) { txtPcOut.Text = "Connect first."; return null; }
            var steps = new List<PtrStep>();
            uint? final = await PtrResolveAsync(b, offs, steps);
            var sb = new StringBuilder();
            int k = 1;
            foreach (PtrStep s in steps)
            {
                uint next = unchecked((uint)((long)s.Value + s.Offset));
                sb.AppendLine("Step " + k++ + ": read " + s.Read.ToString("X8") + " -> holds " + s.Value.ToString("X8") + "   " + PtrOffText(s.Offset) + "  =  " + next.ToString("X8"));
            }
            if (!final.HasValue)
            {
                sb.AppendLine("Stopped: a step pointed to memory that can't be read (the pointer is not valid right now, maybe not in game yet).");
                txtPcOut.Text = sb.ToString();
                return null;
            }
            uint? v = await PtrReadWordAsync(final.Value & ~3u);
            sb.AppendLine("Final address: " + final.Value.ToString("X8"));
            if (v.HasValue)
                sb.AppendLine("Value there:   hex " + v.Value.ToString("X8") + "   whole number " + unchecked((int)v.Value).ToString("N0", CultureInfo.InvariantCulture) + "   float " + AtFmt(UIntToFloat(v.Value)));
            txtPcOut.Text = sb.ToString();
            return final;
        }

        private async Task PtrCalcFollowAsync() { await PtrCalcResolveShowAsync(); }

        private async Task PtrCalcToReadWriteAsync()
        {
            uint? a = await PtrCalcResolveShowAsync();
            if (a.HasValue) CodeSendToTester(a.Value);
        }

        private bool PtrCalcValue(out uint raw)
        {
            string type = Convert.ToString(cmbPcType.SelectedItem);
            if (!McParse(txtPcValue.Text, type, out raw)) { Log("Pointers: the value doesn't fit the type " + type + "."); return false; }
            return true;
        }

        private async Task PtrCalcWriteAsync()
        {
            uint raw;
            if (!PtrCalcValue(out raw)) return;
            uint? a = await PtrCalcResolveShowAsync();
            if (!a.HasValue) return;
            await AtCaptureOriginalAsync(a.Value);
            await AtWrite32Async(a.Value, raw);
            txtPcOut.AppendText("Wrote " + raw.ToString("X8") + " to " + a.Value.ToString("X8") + "." + Environment.NewLine);
            Log("Pointers: wrote " + raw.ToString("X8") + " to " + a.Value.ToString("X8") + " via " + txtPcExpr.Text.Trim() + ".");
        }

        private void PtrCalcAddCode()
        {
            uint b; List<long> offs;
            if (!PtrTryParse(txtPcExpr.Text, out b, out offs)) { Log("Pointers: pointer not understood."); return; }
            uint raw;
            if (!PtrCalcValue(out raw)) return;
            string expr = PtrFormat(b, offs);
            ChtAddCode(expr, txtPcValue.Text.Trim(), Convert.ToString(cmbPcType.SelectedItem), "Keep", "Pointer code");
            ChtAddCodesDone(1, "Pointers");
        }

        private async Task PtrCalcOffsetAsync()
        {
            uint p, t;
            if (!PtrReadHexBox(txtPcPtrAddr, "Fixed address", out p) || !PtrReadHexBox(txtPcTarget, "Target", out t)) return;
            if (!memoryConnected) { txtPcOut.Text = "Connect first."; return; }
            uint? v = await PtrReadWordAsync(p);
            if (!v.HasValue) { txtPcOut.Text = p.ToString("X8") + " can't be read."; return; }
            long off = (long)t - v.Value;
            string expr = PtrFormat(p, new[] { off });
            txtPcOut.Text = p.ToString("X8") + " holds " + v.Value.ToString("X8") + Environment.NewLine +
                            "Offset = target - that = " + t.ToString("X8") + " - " + v.Value.ToString("X8") + " = " + PtrOffText(off) + Environment.NewLine +
                            "Pointer: " + expr + (Math.Abs(off) > 0x10000 ? "    (big offset: probably not the right pointer)" : "");
            txtPcExpr.Text = expr;
        }

        // ================================================================== converter

        private void PtrConvert()
        {
            string t = (txtNcIn.Text ?? "").Trim();
            if (t.Length == 0) { txtNcOut.Text = ""; return; }
            uint raw;
            string type = cmbNcType.SelectedIndex == 0 ? "Hex" : cmbNcType.SelectedIndex == 1 ? "Int" : "Float";
            if (type == "Int")
            {
                long l;
                if (!long.TryParse(t.Replace(",", "").Replace(".", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out l) || l < int.MinValue || l > uint.MaxValue)
                { txtNcOut.Text = "Not a whole number."; return; }
                raw = unchecked((uint)l);
            }
            else if (!McParse(t, type, out raw)) { txtNcOut.Text = "Can't read that as " + cmbNcType.Text + "."; return; }
            float f = UIntToFloat(raw);
            txtNcOut.Text = "Hex (what MIYABI shows):  " + raw.ToString("X8") + Environment.NewLine +
                            "Whole number:            " + raw.ToString(CultureInfo.InvariantCulture) + (unchecked((int)raw) < 0 ? "   (signed: " + unchecked((int)raw).ToString(CultureInfo.InvariantCulture) + ")" : "") + Environment.NewLine +
                            "As float:                " + AtFmt(f) + Environment.NewLine +
                            "Minutes:seconds format:  " + ((raw >> 16) & 0xFFFF) + ":" + ((raw >> 8) & 0xFF).ToString("00") + "  (MK8-style clock word)";
        }

        private void PtrHexMath(bool add)
        {
            string a = CleanHex(txtNcIn.Text), b = CleanHex(txtNcB.Text);
            if (!IsHexString(a) || !IsHexString(b) || a.Length > 8 || b.Length > 8) { txtNcOut.Text = "For A + B / A - B put two hex numbers (Number box = A, type Hex)."; return; }
            long x = long.Parse(a, NumberStyles.HexNumber, CultureInfo.InvariantCulture), y = long.Parse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            long r = add ? x + y : x - y;
            txtNcOut.Text = a.PadLeft(8, '0') + (add ? " + " : " - ") + b.PadLeft(8, '0') + " = " + (r < 0 ? "-" + (-r).ToString("X") : unchecked((uint)r).ToString("X8")) +
                            Environment.NewLine + "(in normal numbers: " + x + (add ? " + " : " - ") + y + " = " + r + ")";
        }
    }
}
