using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v19.0 - more Live Tools pages:
    //  6. Struct Viewer : look at memory as a list of values; MIYABI guesses what each one is
    //                     (pointer, float, number, text). Double-click a pointer to follow it, Back to return.
    //  7. Value Graph   : draws up to 4 values over time (find the one that goes up while something fills,
    //                     like a call bar or a timer).
    //  8. Bulk Lines    : makes a cheat that changes the same offset in many objects at once
    //                     (fixed pointer list, or an array with equal steps), with the normal values filled in.
    // Plus Breakpoint helpers (NOP to Cheats, Find Pointer, plugin check).
    public sealed partial class Form1
    {
        // ================================================================== Breakpoint helpers

        // "NOP to Cheats": the selected instruction becomes a one-line patch cheat (normal value filled in).
        private async Task LtBpNopToCheatsAsync()
        {
            if (gridLtBp.SelectedRows.Count == 0) { Log("Breakpoint: select a row first."); return; }
            string ins = Convert.ToString(gridLtBp.SelectedRows[0].Cells["Ins"].Value);
            uint a = ParseHexUInt(ins);
            uint orig = await AtRead32Async(a);
            string dis = PpcDisasm.Decode(a, orig, new PpcDisasm.RegState()).Text;
            chtItems.Add(new ChtCode
            {
                Name = "NOP " + ins + " (" + dis + ")",
                Mode = "Once",
                Lines = ins + " 60000000",
                OffLines = ins + " " + orig.ToString("X8", CultureInfo.InvariantCulture),
                Note = "UNTESTED. Made from a breakpoint hit. Turns off the instruction " + dis + " at " + ins + ". Normal = " + orig.ToString("X8", CultureInfo.InvariantCulture) + "."
            });
            ChtAddCodesDone(1, "Breakpoint");
        }

        // "Find Pointer": the hit instruction used [base register] + offset. The base is usually the start of the object.
        private void LtBpFindPointer()
        {
            if (gridLtBp.SelectedRows.Count == 0) { Log("Breakpoint: select a row first."); return; }
            DataGridViewRow row = gridLtBp.SelectedRows[0];
            string ins = Convert.ToString(row.Cells["Ins"].Value);
            uint[] regs;
            if (!ltBpRegs.TryGetValue(ins, out regs)) return;
            string code = Convert.ToString(row.Cells["Code"].Value);
            uint word = 0;
            if (code.Length >= 8 && IsHexString(code.Substring(0, 8))) word = ParseHexUInt(code.Substring(0, 8));
            int op = (int)(word >> 26);
            string dar = Convert.ToString(row.Cells["Dar"].Value);
            if (op >= 32 && op <= 55)
            {
                int ra = (int)((word >> 16) & 31);
                int d = unchecked((short)(word & 0xFFFF));
                uint baseAddr = regs[ra];
                string offText = (d < 0 ? "-" : "+") + Math.Abs(d).ToString("X", CultureInfo.InvariantCulture);
                string msg = "The game used r" + ra + " " + offText + ".\r\n" +
                             "r" + ra + " = " + baseAddr.ToString("X8") + "  <- this is most likely the START of the object.\r\n" +
                             "So your value = [object] " + offText + ".\r\n\r\n" +
                             "Next: the Pointers tab looks for a fixed address that holds " + baseAddr.ToString("X8") + ".\r\n" +
                             "Open the Pointers tab now with this filled in?";
                if (MessageBox.Show(this, msg, "Find Pointer", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    try
                    {
                        txtPtrTarget.Text = dar.Length == 8 ? dar : baseAddr.ToString("X8");
                        txtPtrMaxOff.Text = Math.Max(0x100, Math.Abs(d) + 0x10).ToString("X", CultureInfo.InvariantCulture);
                    }
                    catch { }
                    foreach (TabPage p in mainTabs.TabPages) if (p.Text == "Pointers") { mainTabs.SelectedTab = p; break; }
                }
            }
            else
            {
                MessageBox.Show(this, "This instruction (" + code + ") is not a simple load/store with [register + offset].\r\nData address: " + dar,
                    "Find Pointer", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        // "Check Plugin": asks the plugin how the breakpoint is doing, in plain words.
        private async Task LtBpCheckAsync()
        {
            string ver = "";
            try { ver = (await SendCommandWithRetryAsync("VERSION", 3000, null, 1) ?? "").Trim(); } catch { }
            string info;
            try { info = await LtCmdAsync("BPINFO"); }
            catch
            {
                MessageBox.Show(this, "The plugin on the Wii U is too old for working breakpoints (" + (ver.Length > 0 ? ver : "unknown version") + ").\r\n\r\n" +
                    "Install MiniGeckoUServer v0.7.2 or newer: put MiniGeckoUServer.wps in sd:/wiiu/environments/aroma/plugins/ (only one copy), restart the Wii U.",
                    "Breakpoint check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // OK BPINFO PATCHED p DSI d BRK b ARMED a BP A MODE m TOTAL t
            string[] p = info.Split(' ');
            Func<string, string> get = delegate (string key) { int i = Array.IndexOf(p, key); return i >= 0 && i + 1 < p.Length ? p[i + 1] : "?"; };
            var sb = new StringBuilder();
            sb.AppendLine("Plugin: " + ver);
            sb.AppendLine(get("PATCHED") == "1" ? "✔ The breakpoint kernel function is installed." : "• The breakpoint kernel function is not installed yet. That's normal: the plugin installs it the first time you click Set Breakpoint.");
            sb.AppendLine("Breakpoint: " + (get("BP") == "00000000" ? "off" : get("BP") + " (" + get("MODE") + ")" + (get("ARMED") == "1" ? ", waiting" : ", just hit")));
            sb.AppendLine("Catcher ran: " + get("DSI") + "x (data), " + get("BRK") + "x (code).  Hits: " + get("TOTAL"));
            sb.AppendLine();
            sb.AppendLine("Tip: test with something that changes all the time (a timer, the clock) as Write.");
            if (!LtPluginAtLeast(ver, 0, 7, 2)) sb.AppendLine("Note: Execute breakpoints need plugin v0.7.2 or newer (older ones crash the console with Execute).");
            // v19.1: if a breakpoint is on but MIYABI stopped asking for hits (e.g. after a freeze), start asking again.
            if (get("BP") != "00000000" && get("BP") != "?" && !ltBpTimer.Enabled) { ltBpPollFails = 0; ltBpTimer.Start(); sb.AppendLine("(Hit list was not updating; it is updating again now.)"); }
            MessageBox.Show(this, sb.ToString(), "Breakpoint check", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // "OK MINIGECKOU 7 v0.7.2" -> true if >= major.minor.patch
        private static bool LtPluginAtLeast(string ver, int ma, int mi, int pa)
        {
            var m = System.Text.RegularExpressions.Regex.Match(ver ?? "", @"v(\d+)\.(\d+)\.(\d+)");
            if (!m.Success) return false;
            int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value), c = int.Parse(m.Groups[3].Value);
            if (a != ma) return a > ma;
            if (b != mi) return b > mi;
            return c >= pa;
        }

        // ================================================================== 6. Struct Viewer

        private TextBox txtLtStAddr;
        private NumericUpDown numLtStRows;
        private CheckBox chkLtStLive;
        private DataGridView gridLtSt;
        private Label lblLtSt;
        private System.Windows.Forms.Timer ltStTimer;
        private bool ltStBusy;
        private uint ltStStart;
        private byte[] ltStBytes = new byte[0], ltStOld = new byte[0];
        private readonly Stack<uint> ltStBack = new Stack<uint>();

        private TabPage LtBuildStructPage()
        {
            var page = new TabPage("Struct Viewer");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            bar.Controls.Add(NewLabel("Object at:"));
            txtLtStAddr = new TextBox { Width = 160, Font = new Font("Consolas", 10f) };
            Tip(txtLtStAddr, "Start of the object: 8 hex digits or a pointer like [4919DF54]. Press Enter to go.");
            txtLtStAddr.KeyDown += async delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await RunSafeAsync(delegate { return LtStGoAsync(true); }); } };
            bar.Controls.Add(txtLtStAddr);
            AddButton(bar, "Go", 40, async delegate { await RunSafeAsync(delegate { return LtStGoAsync(true); }); }, "Reads the object.");
            AddButton(bar, "◀ Back", 60, async delegate { await RunSafeAsync(LtStBackAsync); }, "Back to the object you came from.");
            bar.Controls.Add(NewLabel("Size (words):"));
            numLtStRows = new NumericUpDown { Minimum = 8, Maximum = 2048, Value = 128, Width = 70 };
            bar.Controls.Add(numLtStRows);
            chkLtStLive = new CheckBox { Text = "Live", AutoSize = true, Padding = new Padding(8, 6, 4, 0) };
            Tip(chkLtStLive, "Reads again twice per second. Changed values turn orange.");
            chkLtStLive.CheckedChanged += delegate { if (chkLtStLive.Checked) ltStTimer.Start(); else ltStTimer.Stop(); };
            bar.Controls.Add(chkLtStLive);
            AddButton(bar, "Add to Cheats", 100, LtStAddToCheats, "Adds the selected rows to Cheats (as pointer lines if you typed a pointer).");
            AddButton(bar, "Copy", 50, delegate { LtCopyGrid(gridLtSt); }, "Copies the list as text.");
            LtStAddSnapshotButtons(bar);
            lblLtSt = NewLabel("Type an object address and click Go.");
            bar.Controls.Add(lblLtSt);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Shows an object one value per row, with a guess of what each value is. Double-click a POINTER row to jump into that object (◀ Back returns). " +
                       "Double-click any other row to change it (Ctrl+double-click follows it as a pointer anyway). Good for settings objects: find a value you know (like 50.0 or 200.0), then try the ones around it."
            };

            gridLtSt = NewGrid();
            gridLtSt.Font = new Font("Consolas", 10f);
            AddGridColumn(gridLtSt, "Off", "Offset");
            AddGridColumn(gridLtSt, "Addr", "Address");
            AddGridColumn(gridLtSt, "Hex", "Hex");
            AddGridColumn(gridLtSt, "Kind", "Looks like");
            AddGridColumn(gridLtSt, "Val", "Value");
            AddGridColumn(gridLtSt, "AB", "A → B");
            gridLtSt.Columns["Val"].FillWeight = 200;
            gridLtSt.Columns["AB"].FillWeight = 220;
            gridLtSt.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) await RunSafeAsync(delegate { return LtStDoubleClickAsync(e.RowIndex); }); };

            page.Controls.Add(gridLtSt);
            page.Controls.Add(help);
            page.Controls.Add(bar);
            ltStTimer = new System.Windows.Forms.Timer { Interval = 500 };
            ltStTimer.Tick += async delegate { await LtStReadAsync(false); };
            return page;
        }

        private async Task LtStGoAsync(bool clearOld)
        {
            uint a = await LtResolveAsync(txtLtStAddr.Text);
            ltStStart = a & ~3u;
            if (clearOld) ltStBytes = new byte[0];
            await LtStReadAsync(true);
        }

        private async Task LtStBackAsync()
        {
            if (ltStBack.Count == 0) { Log("Struct Viewer: nothing to go back to."); return; }
            uint a = ltStBack.Pop();
            txtLtStAddr.Text = a.ToString("X8");
            ltStStart = a;
            ltStBytes = new byte[0];
            await LtStReadAsync(true);
        }

        private async Task LtStReadAsync(bool throwErrors)
        {
            if (ltStBusy || !memoryConnected || ltStStart == 0) return;
            ltStBusy = true;
            try
            {
                uint len = (uint)numLtStRows.Value * 4;
                DumpReply r = await DumpBytesStreamAsync(ltStStart, len, 5000);
                if (r == null || r.Bytes == null || r.Bytes.Length < len) throw new InvalidOperationException("Can't read " + ltStStart.ToString("X8") + (r != null && r.Error != null ? ": " + r.Error : ""));
                ltStOld = ltStBytes.Length == r.Bytes.Length ? ltStBytes : new byte[0];
                ltStBytes = r.Bytes;
                LtStFill();
            }
            catch (Exception ex)
            {
                if (throwErrors) throw;
                chkLtStLive.Checked = false;
                Log("Struct Viewer stopped: " + ex.Message);
            }
            finally { ltStBusy = false; }
        }

        // What does this word look like?
        private static bool LtLooksRoundFloat(uint w)
        {
            if ((w & 0xFFF) != 0) return false;
            float a = Math.Abs(LtF(w));
            return !float.IsNaN(a) && !float.IsInfinity(a) && a >= 0.0001f && a < 10000000f;
        }

        private static string LtGuessKind(uint w, out string value)
        {
            float f = LtF(w);
            float a = Math.Abs(f);
            if (w == 0) { value = "0"; return "zero"; }
            // v19.1: round floats like 3F800000 (1.0), 42100000 (36.0), 42C80000 (100) also fall in the
            // pointer range. A real pointer almost never has its last 12 bits all zero, a round float does.
            if ((w & 3) == 0 && w >= 0x10000000 && w < 0x50000000 && !LtLooksRoundFloat(w)) { value = "→ " + w.ToString("X8") + "   (double-click to follow)"; return "POINTER"; }
            if ((w & 3) == 0 && w >= 0x02000000 && w < 0x10000000) { value = "code " + w.ToString("X8"); return "code address"; }
            if (w <= 0xFFFF) { value = w.ToString(CultureInfo.InvariantCulture); return "number"; }
            if (w >= 0xFFFF0000) { value = unchecked((int)w).ToString(CultureInfo.InvariantCulture); return "number (-)"; }
            if (!float.IsNaN(f) && !float.IsInfinity(f) && a >= 0.0001f && a < 10000000f) { value = LtFloatText(w); return "float"; }
            byte[] b = { (byte)(w >> 24), (byte)(w >> 16), (byte)(w >> 8), (byte)w };
            if (b.All(delegate (byte c) { return c >= 32 && c < 127; })) { value = "\"" + Encoding.ASCII.GetString(b) + "\""; return "text"; }
            if ((w & 0x00FFFFFF) == 0) { value = "first byte " + (w >> 24); return "byte + filler"; }
            value = unchecked((int)w).ToString(CultureInfo.InvariantCulture);
            return "hex / id";
        }

        private void LtStFill()
        {
            int rows = ltStBytes.Length / 4;
            if (gridLtSt.Rows.Count != rows) { gridLtSt.Rows.Clear(); if (rows > 0) gridLtSt.Rows.Add(rows); }
            Color changed = Color.FromArgb(255, 140, 0);
            int pointers = 0, floats = 0;
            for (int r = 0; r < rows; r++)
            {
                uint w = LtWordAt(ltStBytes, r * 4);
                string val;
                string kind = LtGuessKind(w, out val);
                if (kind == "POINTER") pointers++;
                if (kind == "float") floats++;
                DataGridViewRow row = gridLtSt.Rows[r];
                row.Cells["Off"].Value = "+" + (r * 4).ToString("X3", CultureInfo.InvariantCulture);
                row.Cells["Addr"].Value = (ltStStart + (uint)(r * 4)).ToString("X8");
                row.Cells["Hex"].Value = w.ToString("X8");
                row.Cells["Kind"].Value = kind;
                row.Cells["Val"].Value = val;
                bool diff = ltStOld.Length == ltStBytes.Length && LtWordAt(ltStOld, r * 4) != w;
                row.DefaultCellStyle.ForeColor = diff ? changed : (kind == "POINTER" ? Color.RoyalBlue : Color.Empty);
            }
            lblLtSt.Text = "Object " + ltStStart.ToString("X8") + ": " + rows + " values, " + pointers + " pointers, " + floats + " floats." + (ltStBack.Count > 0 ? "  (Back: " + ltStBack.Count + ")" : "");
            LtStDecorate();
        }

        private async Task LtStDoubleClickAsync(int rowIndex)
        {
            if (rowIndex < 0 || rowIndex * 4 + 4 > ltStBytes.Length) return;
            uint w = LtWordAt(ltStBytes, rowIndex * 4);
            uint addr = ltStStart + (uint)(rowIndex * 4);
            string val;
            bool forceFollow = (Control.ModifierKeys & Keys.Control) != 0 && (w & 3) == 0 && w >= 0x10000000 && w < 0x50000000;
            if (LtGuessKind(w, out val) == "POINTER" || forceFollow)
            {
                ltStBack.Push(ltStStart);
                txtLtStAddr.Text = w.ToString("X8");
                ltStStart = w;
                ltStBytes = new byte[0];
                await LtStReadAsync(true);
                return;
            }
            string input = LtPrompt("Change " + addr.ToString("X8"),
                "Now: " + w.ToString("X8") + "  (float " + LtFloatText(w) + ", whole " + unchecked((int)w) + ")\r\nNew value: hex (3F800000), float with a dot (1.0) or whole number (#99):",
                w.ToString("X8"));
            if (input == null) return;
            uint value = LtParseValue(input);
            await AtWrite32Async(addr, value);
            Log("Struct Viewer: wrote " + value.ToString("X8") + " to " + addr.ToString("X8") + " (was " + w.ToString("X8") + ")");
            await LtStReadAsync(true);
        }

        private void LtStAddToCheats()
        {
            if (gridLtSt.SelectedRows.Count == 0) { Log("Struct Viewer: select rows first."); return; }
            string baseText = (txtLtStAddr.Text ?? "").Trim();
            bool usePointer = !IsEightHex(baseText) && ltStBack.Count == 0;
            int n = 0;
            foreach (DataGridViewRow r in gridLtSt.SelectedRows.Cast<DataGridViewRow>().OrderBy(delegate (DataGridViewRow x) { return x.Index; }))
            {
                int off = r.Index * 4;
                string hex = Convert.ToString(r.Cells["Hex"].Value);
                string addr = usePointer ? LtJoinPointer(baseText, off) : Convert.ToString(r.Cells["Addr"].Value);
                chtItems.Add(new ChtCode { Name = addr + " (" + Convert.ToString(r.Cells["Kind"].Value) + ")", Mode = "Keep", Lines = addr + " " + hex, OffLines = addr + " " + hex, Note = "From Struct Viewer. Change the ON value. Normal = " + hex + "." });
                n++;
            }
            ChtAddCodesDone(n, "Struct Viewer");
        }

        // "[4919DF54]" + 0xCA8 -> "[4919DF54]+CA8";  "[A]+10" + 8 -> "[A]+18"
        private static string LtJoinPointer(string ptr, int add)
        {
            uint b; List<long> offs;
            if (!PtrTryParse(ptr, out b, out offs)) return ptr;
            if (offs.Count == 0) return ptr;
            offs[offs.Count - 1] += add;
            string s = "";
            for (int i = 0; i < offs.Count; i++) s += "[";
            s += b.ToString("X8", CultureInfo.InvariantCulture);
            foreach (long o in offs) s += "]" + (o < 0 ? "-" + (-o).ToString("X", CultureInfo.InvariantCulture) : (o == 0 ? "" : "+" + o.ToString("X", CultureInfo.InvariantCulture)));
            return s;
        }

        // ================================================================== 7. Value Graph

        private sealed class LtGraphPanel : Panel
        {
            public LtGraphPanel() { DoubleBuffered = true; ResizeRedraw = true; }
        }

        private DataGridView gridLtGr;
        private LtGraphPanel pnlLtGr;
        private NumericUpDown numLtGrMs, numLtGrKeep;
        private CheckBox chkLtGrOwnScale;
        private Label lblLtGr;
        private System.Windows.Forms.Timer ltGrTimer;
        private bool ltGrBusy;
        // v19.2: 8 lines instead of 4, and Export CSV.
        private const int LtGrLines = 8;
        private readonly List<double>[] ltGrData = Enumerable.Range(0, LtGrLines).Select(delegate (int i) { return new List<double>(); }).ToArray();
        private readonly uint[] ltGrAddr = new uint[LtGrLines];
        private readonly string[] ltGrType = new string[LtGrLines];
        private static readonly Color[] LtGrColors = { Color.DodgerBlue, Color.OrangeRed, Color.SeaGreen, Color.MediumPurple, Color.Goldenrod, Color.DeepPink, Color.Teal, Color.SaddleBrown };

        private TabPage LtBuildGraphPage()
        {
            var page = new TabPage("Value Graph");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Start", 60, async delegate { await RunSafeAsync(LtGrStartAsync); }, "Starts reading the ticked rows.");
            AddButton(bar, "Stop", 60, delegate { ltGrTimer.Stop(); lblLtGr.Text = "Stopped."; }, "Stops reading.");
            AddButton(bar, "Clear", 60, delegate { foreach (var l in ltGrData) l.Clear(); pnlLtGr.Invalidate(); }, "Empties the graph.");
            AddButton(bar, "Export CSV", 85, LtGrExportCsv, "Saves the points of all lines to a CSV file (opens in Excel).");
            bar.Controls.Add(NewLabel("Every (ms):"));
            numLtGrMs = new NumericUpDown { Minimum = 50, Maximum = 5000, Value = 100, Increment = 50, Width = 70 };
            bar.Controls.Add(numLtGrMs);
            bar.Controls.Add(NewLabel("Keep points:"));
            numLtGrKeep = new NumericUpDown { Minimum = 50, Maximum = 5000, Value = 400, Increment = 50, Width = 70 };
            bar.Controls.Add(numLtGrKeep);
            chkLtGrOwnScale = new CheckBox { Text = "Each line its own scale", Checked = true, AutoSize = true, Padding = new Padding(8, 6, 4, 0) };
            chkLtGrOwnScale.CheckedChanged += delegate { pnlLtGr.Invalidate(); };
            bar.Controls.Add(chkLtGrOwnScale);
            lblLtGr = NewLabel("Fill in up to 8 addresses and click Start.");
            bar.Controls.Add(lblLtGr);

            gridLtGr = LtEditGrid();
            gridLtGr.Dock = DockStyle.Top;
            gridLtGr.Height = 240;
            gridLtGr.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On", HeaderText = "On", FillWeight = 25 });
            LtTextCol(gridLtGr, "Name", "Name", 80);
            LtTextCol(gridLtGr, "Addr", "Address or pointer", 120);
            var type = new DataGridViewComboBoxColumn { Name = "Type", HeaderText = "Type", FillWeight = 60 };
            type.Items.AddRange("Float", "Whole number", "Byte (first)");
            gridLtGr.Columns.Add(type);
            LtTextCol(gridLtGr, "Now", "Now", 70).ReadOnly = true;
            LtTextCol(gridLtGr, "Min", "Min", 70).ReadOnly = true;
            LtTextCol(gridLtGr, "Max", "Max", 70).ReadOnly = true;
            for (int i = 0; i < LtGrLines; i++)
            {
                int r = gridLtGr.Rows.Add();
                gridLtGr.Rows[r].Cells["On"].Value = false;
                gridLtGr.Rows[r].Cells["Name"].Value = "Line " + (i + 1) + " (" + LtGrColors[i].Name + ")";
                gridLtGr.Rows[r].Cells["Type"].Value = "Float";
                gridLtGr.Rows[r].DefaultCellStyle.ForeColor = LtGrColors[i];
            }
            LtLoadGrid(gridLtGr, "ValueGraph.json");
            while (gridLtGr.Rows.Count < LtGrLines) gridLtGr.Rows.Add();
            for (int i = 0; i < LtGrLines; i++)
            {
                DataGridViewRow r = gridLtGr.Rows[i];
                if (r.Cells["On"].Value == null) r.Cells["On"].Value = false;
                if (LtCell(r, "Name").Length == 0) r.Cells["Name"].Value = "Line " + (i + 1) + " (" + LtGrColors[i].Name + ")";
                if (LtCell(r, "Type").Length == 0) r.Cells["Type"].Value = "Float";
                r.DefaultCellStyle.ForeColor = LtGrColors[i];
            }
            gridLtGr.CellEndEdit += delegate { LtSaveGrid(gridLtGr, "ValueGraph.json"); };

            pnlLtGr = new LtGraphPanel { Dock = DockStyle.Fill, BackColor = Color.White, MinimumSize = new Size(200, 150) };
            pnlLtGr.Paint += LtGrPaint;

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Draws values over time. Use it to recognize a value: a call bar goes up then stops, a timer counts down, a speed follows your driving."
            };

            page.Controls.Add(pnlLtGr);
            page.Controls.Add(gridLtGr);
            page.Controls.Add(help);
            page.Controls.Add(bar);
            ltGrTimer = new System.Windows.Forms.Timer();
            ltGrTimer.Tick += async delegate { await LtGrTickAsync(); };
            return page;
        }

        private async Task LtGrStartAsync()
        {
            gridLtGr.EndEdit();
            int on = 0;
            for (int i = 0; i < LtGrLines && i < gridLtGr.Rows.Count; i++)
            {
                ltGrAddr[i] = 0;
                DataGridViewRow r = gridLtGr.Rows[i];
                ltGrType[i] = LtCell(r, "Type");
                if (!LtCellOn(r, "On") || LtCell(r, "Addr").Length == 0) continue;
                ltGrAddr[i] = (await LtResolveAsync(LtCell(r, "Addr"))) & ~3u;
                on++;
            }
            if (on == 0) { lblLtGr.Text = "Tick at least one row with an address."; return; }
            foreach (var l in ltGrData) l.Clear();
            ltGrTimer.Interval = (int)numLtGrMs.Value;
            ltGrTimer.Start();
            lblLtGr.Text = "Reading " + on + " value(s)...";
            LtSaveGrid(gridLtGr, "ValueGraph.json");
        }

        private async Task LtGrTickAsync()
        {
            if (ltGrBusy || !memoryConnected) return;
            ltGrBusy = true;
            try
            {
                var idx = new List<int>();
                var sb = new StringBuilder("READMANY");
                for (int i = 0; i < LtGrLines; i++) if (ltGrAddr[i] != 0) { idx.Add(i); sb.Append(' ').Append(ltGrAddr[i].ToString("X8")); }
                if (idx.Count == 0) { ltGrTimer.Stop(); return; }
                string reply = (await SendCommandWithRetryAsync(sb.ToString(), 3000, null, 1) ?? "").Trim();
                string[] p = reply.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < idx.Count + 1 || p[0] != "OK") return;
                int keep = (int)numLtGrKeep.Value;
                for (int k = 0; k < idx.Count; k++)
                {
                    int i = idx[k];
                    if (!IsEightHex(p[k + 1])) continue;
                    uint w = ParseHexUInt(p[k + 1]);
                    double v = ltGrType[i] == "Whole number" ? unchecked((int)w) : ltGrType[i] == "Byte (first)" ? (w >> 24) : LtF(w);
                    if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
                    List<double> l = ltGrData[i];
                    l.Add(v);
                    while (l.Count > keep) l.RemoveAt(0);
                    DataGridViewRow r = gridLtGr.Rows[i];
                    r.Cells["Now"].Value = v.ToString("0.####", CultureInfo.InvariantCulture);
                    r.Cells["Min"].Value = l.Min().ToString("0.####", CultureInfo.InvariantCulture);
                    r.Cells["Max"].Value = l.Max().ToString("0.####", CultureInfo.InvariantCulture);
                }
                pnlLtGr.Invalidate();
            }
            catch (Exception ex)
            {
                ltGrTimer.Stop();
                lblLtGr.Text = "Stopped: " + ex.Message;
            }
            finally { ltGrBusy = false; }
        }

        private void LtGrExportCsv()
        {
            int n = ltGrData.Max(delegate (List<double> l) { return l.Count; });
            if (n == 0) { lblLtGr.Text = "Nothing to export yet. Click Start first."; return; }
            using (var d = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = "ValueGraph_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder();
                var cols = new List<int>();
                for (int i = 0; i < LtGrLines; i++) if (ltGrData[i].Count > 0) cols.Add(i);
                sb.Append("Point");
                foreach (int i in cols) sb.Append(';').Append((LtCell(gridLtGr.Rows[i], "Name") + " " + LtCell(gridLtGr.Rows[i], "Addr")).Replace(';', ','));
                sb.AppendLine();
                for (int k = 0; k < n; k++)
                {
                    sb.Append(k + 1);
                    foreach (int i in cols)
                    {
                        List<double> l = ltGrData[i];
                        int idx = k - (n - l.Count);
                        sb.Append(';');
                        if (idx >= 0) sb.Append(l[idx].ToString("0.######", CultureInfo.InvariantCulture));
                    }
                    sb.AppendLine();
                }
                File.WriteAllText(d.FileName, sb.ToString());
                lblLtGr.Text = "Saved " + n + " points to " + Path.GetFileName(d.FileName) + ".";
            }
        }

        private void LtGrPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Rectangle box = new Rectangle(40, 10, Math.Max(10, pnlLtGr.Width - 55), Math.Max(10, pnlLtGr.Height - 30));
            using (var grid = new Pen(Color.FromArgb(225, 225, 225)))
            {
                for (int i = 0; i <= 4; i++) { int y = box.Top + box.Height * i / 4; g.DrawLine(grid, box.Left, y, box.Right, y); }
            }
            double gMin = double.MaxValue, gMax = double.MinValue;
            foreach (var l in ltGrData) if (l.Count > 0) { gMin = Math.Min(gMin, l.Min()); gMax = Math.Max(gMax, l.Max()); }
            if (gMin == double.MaxValue) { g.DrawString("No data yet.", Font, Brushes.Gray, box.Left + 10, box.Top + 10); return; }
            if (!chkLtGrOwnScale.Checked)
            {
                g.DrawString(gMax.ToString("0.###", CultureInfo.InvariantCulture), Font, Brushes.Gray, 2, box.Top - 6);
                g.DrawString(gMin.ToString("0.###", CultureInfo.InvariantCulture), Font, Brushes.Gray, 2, box.Bottom - 8);
            }
            int keep = (int)numLtGrKeep.Value;
            for (int s = 0; s < LtGrLines; s++)
            {
                List<double> l = ltGrData[s];
                if (l.Count < 2) continue;
                double mn = chkLtGrOwnScale.Checked ? l.Min() : gMin, mx = chkLtGrOwnScale.Checked ? l.Max() : gMax;
                if (mx - mn < 1e-9) { mx += 0.5; mn -= 0.5; }
                var pts = new PointF[l.Count];
                for (int i = 0; i < l.Count; i++)
                {
                    float x = box.Left + (float)box.Width * i / Math.Max(1, keep - 1);
                    float y = box.Bottom - (float)((l[i] - mn) / (mx - mn) * box.Height);
                    pts[i] = new PointF(x, y);
                }
                using (var pen = new Pen(LtGrColors[s], 2f)) g.DrawLines(pen, pts);
            }
        }

        // ================================================================== 8. Bulk Lines

        private ComboBox cmbLtBlMode;
        private TextBox txtLtBlStart, txtLtBlEnd, txtLtBlStep, txtLtBlCheckOff, txtLtBlCheckVal, txtLtBlFields, txtLtBlName;
        private DataGridView gridLtBl;
        private Label lblLtBl;
        private readonly List<string> ltBlBases = new List<string>();   // "[P]" or "XXXXXXXX" per object
        private readonly List<uint> ltBlObjects = new List<uint>();

        private TabPage LtBuildBulkPage()
        {
            var page = new TabPage("Bulk Lines");
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(6) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            cmbLtBlMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
            cmbLtBlMode.Items.AddRange(new object[] { "Pointer list (fixed list of pointers)", "Array (same step between objects)" });
            cmbLtBlMode.SelectedIndex = 0;
            Tip(cmbLtBlMode, "Pointer list: a fixed place in memory holds pointers to all the objects (like 48CBC1FC.. for the police chase settings). " +
                             "Array: the objects sit one after another with the same distance between them.");
            txtLtBlStart = new TextBox { Width = 250, Font = new Font("Consolas", 10f), Text = "48CBC1FC" };
            txtLtBlEnd = new TextBox { Width = 250, Font = new Font("Consolas", 10f), Text = "48CBCCEC" };
            txtLtBlStep = new TextBox { Width = 250, Font = new Font("Consolas", 10f), Text = "4" };
            txtLtBlCheckOff = new TextBox { Width = 250, Font = new Font("Consolas", 10f), Text = "9C" };
            txtLtBlCheckVal = new TextBox { Width = 250, Font = new Font("Consolas", 10f), Text = "42480000" };
            txtLtBlName = new TextBox { Width = 250, Text = "My bulk cheat" };
            txtLtBlFields = new TextBox { Multiline = true, Height = 110, Width = 300, Font = new Font("Consolas", 10f), ScrollBars = ScrollBars.Vertical, Text = "1C 00000000\r\n20 00000000" };
            Tip(txtLtBlStart, "Pointer list: where the list starts. Array: address of the first object.");
            Tip(txtLtBlEnd, "Pointer list: where the list ends (the last pointer is before this). Array: leave empty and use Count in 'Step / count'.");
            Tip(txtLtBlStep, "Pointer list: look at every Nth word (4 = every word). Array: distance between objects, then a space and how many (example: 2C0 219).");
            Tip(txtLtBlCheckOff, "Optional: only keep objects where [object + this offset] has the check value. Leave empty to keep all.");
            Tip(txtLtBlCheckVal, "Optional: the value the check offset must have (hex, 1.5 or #99).");
            Tip(txtLtBlFields, "One line per change: OFFSET VALUE. Example: 1C 00000000 (offset 1C = 0). Values: hex, float with a dot (50.0) or #number.");

            Action<Control, string, int, int> add = delegate (Control c, string label, int col, int row)
            {
                top.Controls.Add(new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 4, 0) }, col, row);
                top.Controls.Add(c, col + 1, row);
            };
            add(cmbLtBlMode, "Mode:", 0, 0);
            add(txtLtBlStart, "Start:", 0, 1);
            add(txtLtBlEnd, "End:", 0, 2);
            add(txtLtBlStep, "Step / count:", 0, 3);
            add(txtLtBlCheckOff, "Check offset:", 0, 4);
            add(txtLtBlCheckVal, "Check value:", 0, 5);
            add(txtLtBlName, "Cheat name:", 0, 6);
            top.Controls.Add(new Label { Text = "Changes (OFFSET VALUE per line):", AutoSize = true, Padding = new Padding(10, 6, 4, 0) }, 2, 0);
            top.Controls.Add(txtLtBlFields, 3, 0);
            top.SetRowSpan(txtLtBlFields, 5);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "1. Find Objects", 110, async delegate { await RunSafeAsync(LtBlFindAsync); }, "Finds the objects and shows their current values.");
            AddButton(bar, "2. Make Cheat", 100, async delegate { await RunSafeAsync(LtBlMakeAsync); }, "Makes one cheat with all the lines, the normal values read right now.");
            AddButton(bar, "Copy Lines", 80, LtBlCopyLines, "Copies the ON lines (for Multi-write).");
            lblLtBl = NewLabel("Example filled in: the police chase settings (No Police Cars + No Cops On Foot).");
            bar.Controls.Add(lblLtBl);

            gridLtBl = NewGrid();
            gridLtBl.Font = new Font("Consolas", 10f);
            AddGridColumn(gridLtBl, "Base", "Line base");
            AddGridColumn(gridLtBl, "Obj", "Object now");
            AddGridColumn(gridLtBl, "Vals", "Current values of your offsets");
            gridLtBl.Columns["Vals"].FillWeight = 250;

            page.Controls.Add(gridLtBl);
            page.Controls.Add(bar);
            page.Controls.Add(top);
            return page;
        }

        private List<KeyValuePair<int, uint>> LtBlFields()
        {
            var list = new List<KeyValuePair<int, uint>>();
            foreach (string raw in txtLtBlFields.Lines)
            {
                string l = raw.Trim();
                if (l.Length == 0 || l.StartsWith("#") && l.Length > 1 && !char.IsDigit(l[1]) || l.StartsWith("//")) continue;
                string[] p = l.Replace("=", " ").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 2) throw new FormatException("Line \"" + l + "\": write OFFSET VALUE, like 1C 00000000.");
                string o = CleanHex(p[0].TrimStart('+'));
                if (!IsHexString(o) || o.Length > 5) throw new FormatException("Line \"" + l + "\": the offset must be hex, like 1C.");
                int off = (int)ParseHexUInt(o.PadLeft(8, '0'));
                if ((off & 3) != 0) throw new FormatException("Line \"" + l + "\": the offset must be a multiple of 4 (0, 4, 8, C...).");
                list.Add(new KeyValuePair<int, uint>(off, LtParseValue(p[1])));
            }
            if (list.Count == 0) throw new FormatException("Type at least one change, like 1C 00000000.");
            return list;
        }

        private static uint LtBlHex(TextBox box, string what)
        {
            string h = CleanHex((box.Text ?? "").Trim());
            if (!IsHexString(h) || h.Length == 0 || h.Length > 8) throw new FormatException(what + " must be hex.");
            return ParseHexUInt(h.PadLeft(8, '0'));
        }

        private async Task LtBlFindAsync()
        {
            var fields = LtBlFields();
            ltBlBases.Clear(); ltBlObjects.Clear();
            gridLtBl.Rows.Clear();
            uint start = LtBlHex(txtLtBlStart, "Start");
            bool hasCheck = (txtLtBlCheckOff.Text ?? "").Trim().Length > 0 && (txtLtBlCheckVal.Text ?? "").Trim().Length > 0;
            int checkOff = hasCheck ? (int)LtBlHex(txtLtBlCheckOff, "Check offset") : 0;
            uint checkVal = hasCheck ? LtParseValue(txtLtBlCheckVal.Text) : 0;

            var candidates = new List<KeyValuePair<string, uint>>();   // base text, object address
            if (cmbLtBlMode.SelectedIndex == 0)
            {
                uint end = LtBlHex(txtLtBlEnd, "End");
                uint step = LtBlHex(txtLtBlStep, "Step");
                if (step == 0 || (step & 3) != 0) throw new FormatException("Step must be 4, 8, C...");
                if (end <= start || end - start > 0x100000) throw new FormatException("End must be after Start (at most 1 MB).");
                DumpReply r = await DumpBytesStreamAsync(start & ~3u, end - (start & ~3u), 15000);
                if (r == null || r.Bytes == null) throw new InvalidOperationException("Can't read the list.");
                for (uint a = start & ~3u; a + 4 <= end && (a - (start & ~3u)) + 4 <= r.Bytes.Length; a += step)
                {
                    uint w = LtWordAt(r.Bytes, (int)(a - (start & ~3u)));
                    if ((w & 3) == 0 && w >= 0x10000000 && w < 0x50000000) candidates.Add(new KeyValuePair<string, uint>("[" + a.ToString("X8") + "]", w));
                }
            }
            else
            {
                string[] sc = (txtLtBlStep.Text ?? "").Trim().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                if (sc.Length < 2) throw new FormatException("Array mode: write the step and the count, like 2C0 219.");
                uint step = ParseHexUInt(CleanHex(sc[0]).PadLeft(8, '0'));
                int count = int.Parse(sc[1], CultureInfo.InvariantCulture);
                if (count < 1 || count > 5000) throw new FormatException("Count must be 1 to 5000.");
                for (int i = 0; i < count; i++)
                {
                    uint o = start + (uint)i * step;
                    candidates.Add(new KeyValuePair<string, uint>(o.ToString("X8"), o));
                }
            }
            if (candidates.Count == 0) { lblLtBl.Text = "No objects found."; return; }

            var want = new List<uint>();
            foreach (var c in candidates)
            {
                if (hasCheck) want.Add(c.Value + (uint)checkOff);
                foreach (var f in fields) want.Add(c.Value + (uint)f.Key);
            }
            Dictionary<uint, uint> now = await CodeReadWordsAsync(want);
            foreach (var c in candidates)
            {
                uint v;
                if (hasCheck && (!now.TryGetValue(c.Value + (uint)checkOff, out v) || v != checkVal)) continue;
                var vals = new StringBuilder();
                foreach (var f in fields)
                {
                    uint fv;
                    vals.Append("+" + f.Key.ToString("X") + "=" + (now.TryGetValue(c.Value + (uint)f.Key, out fv) ? fv.ToString("X8") : "?") + "  ");
                }
                ltBlBases.Add(c.Key); ltBlObjects.Add(c.Value);
                int i = gridLtBl.Rows.Add();
                gridLtBl.Rows[i].Cells["Base"].Value = c.Key;
                gridLtBl.Rows[i].Cells["Obj"].Value = c.Value.ToString("X8");
                gridLtBl.Rows[i].Cells["Vals"].Value = vals.ToString();
            }
            lblLtBl.Text = ltBlBases.Count + " objects found" + (hasCheck ? " (" + (candidates.Count - ltBlBases.Count) + " skipped by the check)" : "") + ". " + (ltBlBases.Count * fields.Count) + " lines.";
        }

        private string LtBlLine(int i, int off, uint value)
        {
            string b = ltBlBases[i];
            string addr = b.StartsWith("[") ? b + "+" + off.ToString("X", CultureInfo.InvariantCulture) : (ParseHexUInt(b) + (uint)off).ToString("X8");
            return addr + " " + value.ToString("X8", CultureInfo.InvariantCulture);
        }

        private async Task LtBlMakeAsync()
        {
            if (ltBlBases.Count == 0) await LtBlFindAsync();
            if (ltBlBases.Count == 0) return;
            var fields = LtBlFields();
            var want = new List<uint>();
            foreach (uint o in ltBlObjects) foreach (var f in fields) want.Add(o + (uint)f.Key);
            Dictionary<uint, uint> now = await CodeReadWordsAsync(want);
            var on = new StringBuilder(); var off = new StringBuilder();
            foreach (var f in fields)
                for (int i = 0; i < ltBlBases.Count; i++)
                {
                    uint cur;
                    if (!now.TryGetValue(ltBlObjects[i] + (uint)f.Key, out cur)) throw new InvalidOperationException("Could not read the normal value of object " + ltBlObjects[i].ToString("X8") + ".");
                    on.AppendLine(LtBlLine(i, f.Key, f.Value));
                    off.AppendLine(LtBlLine(i, f.Key, cur));
                }
            chtItems.Add(new ChtCode
            {
                Name = string.IsNullOrWhiteSpace(txtLtBlName.Text) ? "Bulk cheat" : txtLtBlName.Text.Trim(),
                Mode = "Once",
                Lines = on.ToString().Trim(),
                OffLines = off.ToString().Trim(),
                Note = "UNTESTED. Made with Bulk Lines: " + ltBlBases.Count + " objects x " + fields.Count + " changes. Normal values were read when it was made (turn it OFF to put them back)."
            });
            ChtAddCodesDone(1, "Bulk Lines");
        }

        private void LtBlCopyLines()
        {
            try
            {
                if (ltBlBases.Count == 0) { Log("Bulk Lines: click Find Objects first."); return; }
                var fields = LtBlFields();
                var sb = new StringBuilder();
                foreach (var f in fields) for (int i = 0; i < ltBlBases.Count; i++) sb.AppendLine(LtBlLine(i, f.Key, f.Value));
                Clipboard.SetText(sb.ToString());
                Log("Bulk Lines: copied " + (fields.Count * ltBlBases.Count) + " lines.");
            }
            catch (Exception ex) { Log("Bulk Lines: " + ex.Message); }
        }
    }
}
