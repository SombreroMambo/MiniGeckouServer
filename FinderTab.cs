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
    // Round 4 - "Finder" tab:
    //  Search: exact float, float range, exact hex/whole number, on-screen number, unknown value,
    //          then narrow down with Changed / Unchanged / Increased / Decreased / Equal again.
    //  Compare: snapshot A (twice, to ignore self-changing values) vs snapshot B, e.g. 150cc vs 200cc.
    //  Tables: rows of 3+ related floats.   Text: every readable word.   Value Names: name whole-number values.
    public sealed partial class Form1
    {
        public sealed class FdValueName
        {
            public string Address { get; set; } = "";
            public int Value { get; set; }
            public string Name { get; set; } = "";
        }

        private TextBox txtFdFrom, txtFdTo, txtFdValue, txtFdValue2;
        private ComboBox cmbFdMode;
        private CheckBox chkFdFloat, chkFdWhole, chkFdPointer, chkFdText, chkFdOther;
        private Label lblFdStatus;
        private DataGridView gridFdResults, gridFdCompare, gridFdTables, gridFdText, gridFdNames;
        private TabControl tabsFd;
        private TabPage pageFinder;
        private volatile bool fdStop;

        private byte[] fdSnap;
        private uint fdBase;
        private List<int> fdCands = new List<int>();
        private string fdModeUsed = "";
        private byte[] fdA1, fdA2, fdB;
        private uint fdCompareBase;
        private readonly List<FdValueName> fdNames = new List<FdValueName>();

        private string FdNamesPath { get { return Path.Combine(AtDataDir, "ValueNames.json"); } }

        private TabPage FdBuildFinderTab()
        {
            pageFinder = new TabPage("Finder");

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 4, 4, 0) };
            top.Controls.Add(NewLabel("Memory area from"));
            txtFdFrom = new TextBox { Width = 85, Text = "10500000" };
            top.Controls.Add(txtFdFrom);
            top.Controls.Add(NewLabel("to"));
            txtFdTo = new TextBox { Width = 85, Text = "10600000" };
            top.Controls.Add(txtFdTo);
            AwSetupAddressBox(txtFdFrom);
            AwSetupAddressBox(txtFdTo);
            AddButton(top, "Around Tester Address", 155, delegate
            {
                string a = CleanHex(txtAtAddress.Text);
                if (!IsEightHex(a)) return;
                uint v = ParseHexUInt(a);
                txtFdFrom.Text = (v >= AtDataMin + 0x10000 ? v - 0x10000 : AtDataMin).ToString("X8");
                txtFdTo.Text = (v <= AtDataMax - 0x10000 ? v + 0x10000 : AtDataMax).ToString("X8");
            }, "Uses 64 KB before and after the Address Tester's address.");
            AddButton(top, "Stop Finder", 90, delegate { fdStop = true; }, "Stops a download that takes too long.");
            lblFdStatus = NewLabel("1 MB takes about 15 seconds to read.");
            top.Controls.Add(lblFdStatus);

            tabsFd = new TabControl { Dock = DockStyle.Fill };
            tabsFd.TabPages.Add(FdBuildSearchPage());
            tabsFd.TabPages.Add(FdBuildComparePage());
            tabsFd.TabPages.Add(FdBuildTablesPage());
            tabsFd.TabPages.Add(FdBuildTextPage());
            tabsFd.TabPages.Add(FdBuildNamesPage());

            pageFinder.Controls.Add(tabsFd);
            pageFinder.Controls.Add(top);
            FdLoadNames();
            return pageFinder;
        }

        private DataGridView FdResultGrid(Control page, FlowLayoutPanel bar, string exportName)
        {
            DataGridView g = NewGrid();
            g.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                string a = CleanHex(Convert.ToString(g.Rows[e.RowIndex].Cells[0].Value));
                if (IsEightHex(a)) CodeSendToTester(ParseHexUInt(a));
            };
            AtAddExportButtons(bar, g, exportName);
            AddButton(bar, "Selected To Test Queue", 165, delegate { AtQueueAddFromGrid(g, g.Columns[0].Name, "Hex", true); }, "Adds the selected rows to the Test Queue.");
            AddButton(bar, "Selected To Watch", 130, delegate { AwAddFromGrid(g, g.Columns[0].Name); }, "Adds the selected rows to the Watch tab.");
            page.Controls.Add(g);
            page.Controls.Add(bar);
            return g;
        }

        // ------------------------------------------------------------------ reading memory

        private void FdRange(out uint start, out uint length)
        {
            string a = CleanHex(txtFdFrom.Text), b = CleanHex(txtFdTo.Text);
            if (!IsEightHex(a) || !IsEightHex(b)) throw new FormatException("Memory area must be two 8-digit hex addresses.");
            start = ParseHexUInt(a) & ~3u;
            uint end = ParseHexUInt(b) & ~3u;
            if (start < AtDataMin) start = AtDataMin;
            if (end > AtDataMax) end = AtDataMax;
            if (end <= start) throw new FormatException("The end must be after the start.");
            if (end - start > 0x02000000) throw new FormatException("The Finder reads at most 32 MB at a time.");
            length = end - start;
        }

        private async Task<byte[]> FdDumpAsync(uint start, uint length, string what)
        {
            fdStop = false;
            var data = new byte[length];
            for (uint done = 0; done < length;)
            {
                if (fdStop) throw new OperationCanceledException("Stopped.");
                uint n = Math.Min(0x100000u, length - done);
                byte[] part = await DumpChunkBytesAsync(start + done, n, 60000);
                if (part == null || part.Length < n) throw new InvalidOperationException("Could not read " + (start + done).ToString("X8") + ". Try a smaller area.");
                Buffer.BlockCopy(part, 0, data, (int)done, (int)n);
                done += n;
                lblFdStatus.Text = what + " " + ((ulong)done * 100UL / length) + "%";
            }
            return data;
        }

        private string FdKind(uint raw)
        {
            if (AtAscii(raw).Length > 0) return "text";
            if (raw != 0 && raw < 0x10000) return "whole";
            if (AtPlausibleFloat(raw)) return "float";
            if (raw >= AtDataMin && raw < AtDataMax && raw % 4 == 0) return "pointer";
            return "other";
        }

        private bool FdKindAllowed(uint raw)
        {
            switch (FdKind(raw))
            {
                case "text": return chkFdText.Checked;
                case "whole": return chkFdWhole.Checked;
                case "float": return chkFdFloat.Checked;
                case "pointer": return chkFdPointer.Checked;
                default: return chkFdOther.Checked;
            }
        }

        // ------------------------------------------------------------------ search

        private TabPage FdBuildSearchPage()
        {
            var page = new TabPage("Search");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            cmbFdMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
            cmbFdMode.Items.AddRange(new object[] { "Exact float", "Float range", "Exact hex / whole number", "On-screen number", "Unknown value" });
            cmbFdMode.SelectedIndex = 0;
            Tip(cmbFdMode, "Unknown value: start without a number, then narrow down with Changed / Increased / ... while playing.");
            bar.Controls.Add(cmbFdMode);
            txtFdValue = new TextBox { Width = 90 };
            Tip(txtFdValue, "The value, or the minimum for Float range.");
            bar.Controls.Add(txtFdValue);
            bar.Controls.Add(NewLabel("to"));
            txtFdValue2 = new TextBox { Width = 80 };
            Tip(txtFdValue2, "Maximum, only for Float range.");
            bar.Controls.Add(txtFdValue2);
            bar.Controls.Add(NewLabel("Wait (s):"));
            numFdWait = new NumericUpDown { Minimum = 0, Maximum = 60, Value = 0, Width = 50 };
            Tip(numFdWait, "v18.4: seconds to wait after you click, before MIYABI reads. Time to grab the GamePad and drive, run, fall... A beep sounds when reading starts and when it's done.");
            bar.Controls.Add(numFdWait);
            AddButton(bar, "New Search", 90, async delegate { await RunSafeAsync(FdNewSearchAsync); }, "Reads the memory area and keeps everything that matches.");
            AddButton(bar, "Changed", 70, async delegate { await RunSafeAsync(delegate { return FdRefineAsync("changed"); }); }, "Keeps only values that changed since the last read.");
            AddButton(bar, "Unchanged", 80, async delegate { await RunSafeAsync(delegate { return FdRefineAsync("unchanged"); }); }, "Keeps only values that stayed the same.");
            AddButton(bar, "Increased", 75, async delegate { await RunSafeAsync(delegate { return FdRefineAsync("up"); }); }, "Keeps only values that went up.");
            AddButton(bar, "Decreased", 80, async delegate { await RunSafeAsync(delegate { return FdRefineAsync("down"); }); }, "Keeps only values that went down.");
            AddButton(bar, "Equal Again", 90, async delegate { await RunSafeAsync(delegate { return FdRefineAsync("equal"); }); }, "Keeps only values that match the number in the box now (type the new number first).");

            var kinds = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            kinds.Controls.Add(NewLabel("Show:"));
            chkFdFloat = new CheckBox { Text = "Floats", Checked = true, AutoSize = true };
            chkFdWhole = new CheckBox { Text = "Whole numbers", Checked = true, AutoSize = true };
            chkFdPointer = new CheckBox { Text = "Pointers", Checked = false, AutoSize = true };
            chkFdText = new CheckBox { Text = "Text", Checked = false, AutoSize = true };
            chkFdOther = new CheckBox { Text = "Other", Checked = true, AutoSize = true };
            foreach (CheckBox c in new[] { chkFdFloat, chkFdWhole, chkFdPointer, chkFdText, chkFdOther })
            {
                c.Padding = new Padding(4, 6, 4, 0);
                c.CheckedChanged += delegate { FdShowResults(null); };
                kinds.Controls.Add(c);
            }

            var resultsBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            gridFdResults = FdResultGrid(page, resultsBar, "FinderSearch");
            AddGridColumn(gridFdResults, "Address", "Address");
            AddGridColumn(gridFdResults, "Hex", "Hex");
            AddGridColumn(gridFdResults, "Float", "As float");
            AddGridColumn(gridFdResults, "Int", "As whole number");
            AddGridColumn(gridFdResults, "Previous", "Previous");
            AddGridColumn(gridFdResults, "Kind", "Kind / match");
            AddGridColumn(gridFdResults, "Name", "Name");
            AddGridColumn(gridFdResults, "Shared", "Used by code");
            page.Controls.Add(kinds);
            page.Controls.Add(bar);
            return page;
        }

        private bool FdMatches(uint raw, string mode, out string how)
        {
            how = "";
            string t = (txtFdValue.Text ?? "").Trim().Replace(",", ".");
            float f = UIntToFloat(raw);
            switch (mode)
            {
                case "Exact float":
                {
                    float v;
                    if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) throw new FormatException("Type a number, e.g. 0.85");
                    how = "float";
                    return Math.Abs(f - v) <= Math.Max(1e-6f, Math.Abs(v) * 1e-5f);
                }
                case "Float range":
                {
                    float lo, hi;
                    if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out lo) ||
                        !float.TryParse((txtFdValue2.Text ?? "").Trim().Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out hi))
                        throw new FormatException("Type a minimum and a maximum, e.g. 0.9 to 1.1");
                    how = "float";
                    return AtPlausibleFloat(raw) && f >= Math.Min(lo, hi) && f <= Math.Max(lo, hi);
                }
                case "Exact hex / whole number":
                {
                    if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || (t.Length == 8 && IsHexString(t)))
                    {
                        string h = CleanHex(t);
                        if (!IsHexString(h) || h.Length > 8) throw new FormatException("Hex must be up to 8 digits.");
                        how = "hex";
                        return raw == ParseHexUInt(h.PadLeft(8, '0'));
                    }
                    int i;
                    if (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) throw new FormatException("Type a whole number or hex (0x...).");
                    how = "whole number";
                    return unchecked((int)raw) == i;
                }
                case "On-screen number":
                {
                    int n;
                    if (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) throw new FormatException("Type the whole number you see on screen, e.g. 7 coins.");
                    if (unchecked((int)raw) == n) { how = "whole number"; return true; }
                    if (AtPlausibleFloat(raw) && Math.Abs(f - n) < 1e-4f) { how = "float"; return true; }
                    if (n >= 0 && n <= 0xFFFF && (raw >> 16) == (uint)n && (raw & 0xFFFF) != 0) { how = "first half"; return true; }
                    if (n >= 0 && n <= 0xFFFF && (raw & 0xFFFF) == (uint)n && (raw >> 16) != 0) { how = "second half"; return true; }
                    if (n >= 0 && n <= 0xFF && (raw >> 24) == (uint)n && (raw & 0xFFFFFF) != 0) { how = "first byte"; return true; }
                    return false;
                }
                default:
                    how = "start";
                    return true;
            }
        }

        private NumericUpDown numFdWait;

        // v18.4: countdown before reading, so you can get back to the game first.
        private async Task FdWaitAsync()
        {
            int secs = numFdWait == null ? 0 : (int)numFdWait.Value;
            fdStop = false;
            for (int s = secs; s > 0; s--)
            {
                if (fdStop) throw new OperationCanceledException("Stopped.");
                lblFdStatus.Text = "Reading in " + s + " s... go do it in the game now (keep doing it until the second beep).";
                await Task.Delay(1000);
            }
            if (secs > 0) System.Media.SystemSounds.Beep.Play();
        }

        private void FdDoneBeep()
        {
            if (numFdWait != null && numFdWait.Value > 0) System.Media.SystemSounds.Asterisk.Play();
        }

        private async Task FdNewSearchAsync()
        {
            uint start, length;
            FdRange(out start, out length);
            string mode = Convert.ToString(cmbFdMode.SelectedItem);
            if (mode != "Unknown value" && (txtFdValue.Text ?? "").Trim().Length == 0) throw new FormatException("Type a value first (or choose Unknown value).");
            await FdWaitAsync();
            byte[] data = await FdDumpAsync(start, length, "Reading");
            FdDoneBeep();
            var cands = new List<int>();
            string how;
            for (int i = 0; i + 3 < data.Length; i += 4)
            {
                uint raw = ReadUInt32BE(data, i);
                if (FdMatches(raw, mode, out how)) cands.Add(i);
            }
            fdSnap = data;
            fdBase = start;
            fdCands = cands;
            fdModeUsed = mode;
            FdShowResults(null);
            lblFdStatus.Text = cands.Count + " matches. " + (cands.Count > 50 ? "Now change something in the game and narrow down." : "");
        }

        private async Task FdRefineAsync(string how)
        {
            if (fdSnap == null) throw new InvalidOperationException("Press New Search first.");
            await FdWaitAsync();
            byte[] now = await FdDumpAsync(fdBase, (uint)fdSnap.Length, "Reading again");
            FdDoneBeep();
            var keep = new List<int>();
            string mode = Convert.ToString(cmbFdMode.SelectedItem);
            if (how == "equal" && mode == "Unknown value") throw new InvalidOperationException("Choose a mode with a number for Equal Again.");
            foreach (int i in fdCands)
            {
                uint oldRaw = ReadUInt32BE(fdSnap, i), newRaw = ReadUInt32BE(now, i);
                bool ok;
                string m;
                switch (how)
                {
                    case "changed": ok = oldRaw != newRaw; break;
                    case "unchanged": ok = oldRaw == newRaw; break;
                    case "equal": ok = FdMatches(newRaw, mode, out m); break;
                    default:
                    {
                        double a, b;
                        if (AtPlausibleFloat(oldRaw) && AtPlausibleFloat(newRaw) && (oldRaw > 0xFFFF || newRaw > 0xFFFF)) { a = UIntToFloat(oldRaw); b = UIntToFloat(newRaw); }
                        else { a = unchecked((int)oldRaw); b = unchecked((int)newRaw); }
                        ok = how == "up" ? b > a : b < a;
                        break;
                    }
                }
                if (ok) keep.Add(i);
            }
            byte[] previous = fdSnap;
            fdSnap = now;
            fdCands = keep;
            FdShowResults(previous);
            lblFdStatus.Text = keep.Count + " left after '" + how + "'.";
        }

        private void FdShowResults(byte[] previous)
        {
            if (gridFdResults == null || fdSnap == null) return;
            gridFdResults.Rows.Clear();
            int shown = 0, hidden = 0;
            string dummy;
            foreach (int i in fdCands)
            {
                uint raw = ReadUInt32BE(fdSnap, i);
                if (!FdKindAllowed(raw)) { hidden++; continue; }
                if (shown >= 2000) { hidden++; continue; }
                uint address = fdBase + (uint)i;
                try { FdMatches(raw, fdModeUsed == "" ? "Unknown value" : fdModeUsed, out dummy); }
                catch (FormatException) { dummy = ""; }
                string prev = previous != null ? ReadUInt32BE(previous, i).ToString("X8") : "";
                gridFdResults.Rows.Add(address.ToString("X8"), raw.ToString("X8"), AtFmt(UIntToFloat(raw)), unchecked((int)raw).ToString(CultureInfo.InvariantCulture),
                    prev, FdKind(raw) + (dummy.Length > 0 && dummy != "start" ? " (" + dummy + ")" : ""), CodeLabelFor(address) ?? "", AtSharedText(address));
                shown++;
            }
            if (hidden > 0) lblFdStatus.Text = fdCands.Count + " matches, " + shown + " shown (" + hidden + " hidden by the Show filter or the 2000 limit).";
        }

        // ------------------------------------------------------------------ compare two game states

        private TabPage FdBuildComparePage()
        {
            var page = new TabPage("Compare");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(bar, "1. Take A", 80, async delegate { await RunSafeAsync(FdTakeAAsync); }, "Reads the area twice (2 s apart) in the first situation, e.g. 150cc or Mario. Values that change by themselves are remembered and ignored.");
            AddButton(bar, "2. Take B + Compare", 140, async delegate { await RunSafeAsync(FdTakeBAsync); }, "Reads the area in the second situation, e.g. 200cc or Bowser, and lists what is different.");
            bar.Controls.Add(NewLabel("Example: A in a 150cc race, B in a 200cc race = values that depend on the cc."));
            var resultsBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            gridFdCompare = FdResultGrid(page, resultsBar, "FinderCompare");
            AddGridColumn(gridFdCompare, "Address", "Address");
            AddGridColumn(gridFdCompare, "A", "In A");
            AddGridColumn(gridFdCompare, "Hex", "In B");
            AddGridColumn(gridFdCompare, "AF", "A as float");
            AddGridColumn(gridFdCompare, "BF", "B as float");
            AddGridColumn(gridFdCompare, "Name", "Name");
            AddGridColumn(gridFdCompare, "Shared", "Used by code");
            page.Controls.Add(bar);
            return page;
        }

        private async Task FdTakeAAsync()
        {
            uint start, length;
            FdRange(out start, out length);
            fdA1 = await FdDumpAsync(start, length, "A, first read");
            await Task.Delay(2000);
            fdA2 = await FdDumpAsync(start, length, "A, second read");
            fdCompareBase = start;
            fdB = null;
            int noise = 0;
            for (int i = 0; i + 3 < fdA1.Length; i += 4) if (ReadUInt32BE(fdA1, i) != ReadUInt32BE(fdA2, i)) noise++;
            lblFdStatus.Text = "A taken (" + noise + " values change by themselves and will be ignored). Now change the situation and press 2.";
        }

        private async Task FdTakeBAsync()
        {
            if (fdA2 == null) throw new InvalidOperationException("Press 1. Take A first.");
            fdB = await FdDumpAsync(fdCompareBase, (uint)fdA2.Length, "B");
            gridFdCompare.Rows.Clear();
            int diffs = 0;
            for (int i = 0; i + 3 < fdB.Length; i += 4)
            {
                uint a1 = ReadUInt32BE(fdA1, i), a2 = ReadUInt32BE(fdA2, i), b = ReadUInt32BE(fdB, i);
                if (a1 != a2 || a2 == b) continue;
                diffs++;
                if (diffs > 3000) continue;
                uint address = fdCompareBase + (uint)i;
                gridFdCompare.Rows.Add(address.ToString("X8"), a2.ToString("X8"), b.ToString("X8"), AtFmt(UIntToFloat(a2)), AtFmt(UIntToFloat(b)), CodeLabelFor(address) ?? "", AtSharedText(address));
            }
            lblFdStatus.Text = diffs + " values differ between A and B" + (diffs > 3000 ? " (first 3000 shown)" : "") + ".";
        }

        // ------------------------------------------------------------------ tables and text

        private TabPage FdBuildTablesPage()
        {
            var page = new TabPage("Tables");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(bar, "Find Tables", 90, async delegate { await RunSafeAsync(FdFindTablesAsync); }, "Finds rows of 3 or more related floats in the memory area, like your small/medium/large kart size table.");
            var resultsBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            gridFdTables = FdResultGrid(page, resultsBar, "FinderTables");
            AddGridColumn(gridFdTables, "Address", "Starts at");
            AddGridColumn(gridFdTables, "Count", "Values");
            AddGridColumn(gridFdTables, "Preview", "Values (first 8)");
            AddGridColumn(gridFdTables, "Hex", "First hex");
            AddGridColumn(gridFdTables, "Name", "Name");
            gridFdTables.Columns["Preview"].FillWeight = 300;
            page.Controls.Add(bar);
            return page;
        }

        private async Task FdFindTablesAsync()
        {
            uint start, length;
            FdRange(out start, out length);
            await FdWaitAsync();
            byte[] data = await FdDumpAsync(start, length, "Reading");
            FdDoneBeep();
            gridFdTables.Rows.Clear();
            int n = data.Length / 4, found = 0;
            uint[] limits = { 0xC0400000, 0x42C80000, 0xC3C80000, 0x437A0000, 0xC3FA0000 };
            int i = 0;
            while (i < n)
            {
                uint raw = ReadUInt32BE(data, i * 4);
                if (raw == 0 || !AtPlausibleFloat(raw) || AtAscii(raw).Length > 0) { i++; continue; }
                int j = i;
                while (j + 1 < n)
                {
                    uint next = ReadUInt32BE(data, (j + 1) * 4);
                    if (next != 0 && AtPlausibleFloat(next) && AtAscii(next).Length == 0) j++;
                    else break;
                }
                int count = j - i + 1;
                bool isLimits = count >= 5 && Enumerable.Range(0, 5).All(delegate (int k) { return i + k < n && limits.Contains(ReadUInt32BE(data, (i + k) * 4)); });
                if (count >= 3 && !isLimits)
                {
                    var preview = new List<string>();
                    for (int k = i; k <= j && k < i + 8; k++) preview.Add(AtFmt(UIntToFloat(ReadUInt32BE(data, k * 4))));
                    uint address = start + (uint)(i * 4);
                    gridFdTables.Rows.Add(address.ToString("X8"), count, string.Join("  ", preview) + (count > 8 ? "  ..." : ""), raw.ToString("X8"), CodeLabelFor(address) ?? "");
                    found++;
                    if (found >= 3000) break;
                }
                i = j + 1;
            }
            lblFdStatus.Text = found + " float tables found.";
        }

        private TabPage FdBuildTextPage()
        {
            var page = new TabPage("Text");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(bar, "Find Text", 80, async delegate { await RunSafeAsync(FdFindTextAsync); }, "Lists every readable word of 4+ letters in the memory area, like Scale, KartUnit or Adjuster200cc.");
            var resultsBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            gridFdText = FdResultGrid(page, resultsBar, "FinderText");
            AddGridColumn(gridFdText, "Address", "Address");
            AddGridColumn(gridFdText, "Text", "Text");
            AddGridColumn(gridFdText, "Hex", "First hex");
            gridFdText.Columns["Text"].FillWeight = 400;
            page.Controls.Add(bar);
            return page;
        }

        private async Task FdFindTextAsync()
        {
            uint start, length;
            FdRange(out start, out length);
            await FdWaitAsync();
            byte[] data = await FdDumpAsync(start, length, "Reading");
            FdDoneBeep();
            gridFdText.Rows.Clear();
            int found = 0, i = 0;
            while (i < data.Length && found < 5000)
            {
                if (data[i] < 32 || data[i] > 126) { i++; continue; }
                int j = i;
                while (j < data.Length && data[j] >= 32 && data[j] <= 126) j++;
                if (j - i >= 4 && j < data.Length && data[j] == 0)
                {
                    uint address = start + (uint)i;
                    uint word = (address & 3) == 0 && i + 3 < data.Length ? ReadUInt32BE(data, i) : 0;
                    gridFdText.Rows.Add(address.ToString("X8"), Encoding.ASCII.GetString(data, i, j - i), word.ToString("X8"));
                    found++;
                }
                i = j + 1;
            }
            lblFdStatus.Text = found + " texts found" + (found >= 5000 ? " (first 5000)" : "") + ". Don't poke text: it's names the game looks up.";
        }

        // ------------------------------------------------------------------ value names

        private TabPage FdBuildNamesPage()
        {
            var page = new TabPage("Value Names");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(bar, "Add For Tester Address", 160, delegate
            {
                string a = CleanHex(txtAtAddress.Text);
                if (!IsEightHex(a)) return;
                fdNames.Add(new FdValueName { Address = a, Value = 0, Name = "" });
                FdSaveNames(); FdRefreshNames();
            }, "Adds a row for the Address Tester's address. Then type a value and what it means, e.g. 3 = Peach.");
            AddButton(bar, "Remove Selected", 120, delegate
            {
                if (gridFdNames.CurrentRow == null || gridFdNames.CurrentRow.Index >= fdNames.Count) return;
                fdNames.RemoveAt(gridFdNames.CurrentRow.Index); FdSaveNames(); FdRefreshNames();
            }, "Removes the selected row.");
            bar.Controls.Add(NewLabel("Give whole-number values a meaning (e.g. character 3 = Peach). Shown in Watch and Nearby Memory."));
            gridFdNames = NewGrid();
            gridFdNames.ReadOnly = false;
            AddGridColumn(gridFdNames, "Address", "Address (edit)");
            AddGridColumn(gridFdNames, "Value", "Value (whole number)");
            AddGridColumn(gridFdNames, "Name", "Means");
            gridFdNames.CellEndEdit += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= fdNames.Count) return;
                FdValueName v = fdNames[e.RowIndex];
                string text = Convert.ToString(gridFdNames.Rows[e.RowIndex].Cells[e.ColumnIndex].Value) ?? "";
                switch (gridFdNames.Columns[e.ColumnIndex].Name)
                {
                    case "Address": if (IsEightHex(CleanHex(text))) v.Address = CleanHex(text); break;
                    case "Value": int n; if (int.TryParse(text.Trim(), out n)) v.Value = n; break;
                    case "Name": v.Name = text.Trim(); break;
                }
                FdSaveNames();
                FdRefreshNames();
            };
            page.Controls.Add(gridFdNames);
            page.Controls.Add(bar);
            return page;
        }

        private void FdLoadNames()
        {
            fdNames.Clear();
            try
            {
                if (File.Exists(FdNamesPath))
                {
                    var l = JsonSerializer.Deserialize<List<FdValueName>>(File.ReadAllText(FdNamesPath));
                    if (l != null) fdNames.AddRange(l);
                }
            }
            catch (Exception ex) { DebugWrite("VALUE NAMES LOAD", ex.ToString()); }
            FdRefreshNames();
        }

        private void FdSaveNames() { AtSaveJson(FdNamesPath, fdNames); }

        private void FdRefreshNames()
        {
            if (gridFdNames == null) return;
            gridFdNames.Rows.Clear();
            foreach (FdValueName v in fdNames) gridFdNames.Rows.Add(v.Address, v.Value, v.Name);
        }

        // " (Peach)" when the value at this address has a name.
        private string AwValueNameSuffix(uint address, uint raw)
        {
            if (fdNames.Count == 0) return "";
            string a = address.ToString("X8");
            int value = unchecked((int)raw);
            foreach (FdValueName v in fdNames)
                if (v.Address == a && v.Value == value && v.Name.Length > 0) return " (" + v.Name + ")";
            return "";
        }
    }
}
