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
    // v18.0 - "Live Tools" tab. Needs the MiniGeckou v6 plugin for Breakpoint, Copy and Activators.
    //  1. Breakpoint   : write/read breakpoint on a data address -> instruction address + LR + registers.
    //  2. Copy         : copy address A (A+4, A+8) to address B every frame, with float offsets (Magnet / Teleport-to-target).
    //  3. Activators   : write only while GamePad buttons are held, or press once to switch (Flying, toggles).
    //  4. Positions    : save / load position slots, nudge buttons (one-click teleport).
    //  5. Memory Viewer: hex / float / whole number view of memory, live, double-click to edit.
    public sealed partial class Form1
    {
        // ------------------------------------------------------------------ shared helpers

        private static readonly string[] LtButtonNames = { "A", "B", "X", "Y", "L", "R", "ZL", "ZR", "PLUS", "MINUS", "UP", "DOWN", "LEFT", "RIGHT", "LSTICK", "RSTICK", "HOME" };
        private static readonly uint[] LtButtonBits = { 0x8000, 0x4000, 0x2000, 0x1000, 0x0020, 0x0010, 0x0080, 0x0040, 0x0008, 0x0004, 0x0200, 0x0100, 0x0800, 0x0400, 0x40000, 0x20000, 0x0002 };

        // v20.4: the plugin answers "OK BUTTONS 00000100". The old code read the word "BUTTONS" as the value,
        // so held buttons always came back as 0 (code toggles and "Hold Buttons..." never saw a press).
        private static uint LtParseButtonsReply(string reply)
        {
            string[] parts = (reply ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !parts[0].Equals("OK", StringComparison.OrdinalIgnoreCase)) return 0;
            string hex = CleanHex(parts[parts.Length - 1]);
            return IsHexString(hex) ? ParseHexUInt(hex) : 0;
        }

        private static uint LtButtonsToMask(string text)
        {
            uint mask = 0;
            foreach (string raw in (text ?? "").Split(new[] { '+', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string n = raw.Trim().ToUpperInvariant();
                if (n == "-") n = "MINUS";
                if (n == "START") n = "PLUS";
                if (n == "SELECT") n = "MINUS";
                if (n == "L3") n = "LSTICK";
                if (n == "R3") n = "RSTICK";
                int i = Array.IndexOf(LtButtonNames, n);
                if (i < 0) throw new FormatException("Unknown button \"" + raw + "\". Use: " + string.Join(" ", LtButtonNames));
                mask |= LtButtonBits[i];
            }
            return mask;
        }

        private static string LtMaskToButtons(uint mask)
        {
            var parts = new List<string>();
            for (int i = 0; i < LtButtonNames.Length; i++) if ((mask & LtButtonBits[i]) != 0) parts.Add(LtButtonNames[i]);
            return string.Join("+", parts);
        }

        private static float LtF(uint bits) { return BitConverter.ToSingle(BitConverter.GetBytes(bits), 0); }
        private static uint LtBits(float f) { return BitConverter.ToUInt32(BitConverter.GetBytes(f), 0); }

        private static string LtFloatText(uint bits)
        {
            float f = LtF(bits);
            if (float.IsNaN(f) || float.IsInfinity(f)) return "nan";
            float a = Math.Abs(f);
            if (a != 0 && (a < 0.0001f || a >= 10000000f)) return f.ToString("0.###E+0", CultureInfo.InvariantCulture);
            string s = f.ToString("0.0#####", CultureInfo.InvariantCulture);
            return s;
        }

        private static float LtParseFloat(string text, float fallback)
        {
            float f;
            string t = (text ?? "").Trim().TrimEnd('f', 'F');
            if (t.Length == 0) return fallback;
            if (float.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) return f;
            throw new FormatException("\"" + text + "\" is not a number.");
        }

        // Hex (8 digits or less) = hex. With a dot or ending in f = float. #123 = whole number.
        private static uint LtParseValue(string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0) throw new FormatException("Value is empty.");
            if (t.StartsWith("#")) return unchecked((uint)long.Parse(t.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture));
            if (t.StartsWith("-") || t.StartsWith("+")) return LtBits(LtParseFloat(t, 0f));   // v18.4: -2 = float -2.0
            if (t.Contains(".") || t.EndsWith("f", StringComparison.OrdinalIgnoreCase) && !IsHexString(t))
                return LtBits(LtParseFloat(t, 0f));
            string h = CleanHex(t);
            if (!IsHexString(h) || h.Length > 8) throw new FormatException("\"" + text + "\" is not hex, a float (1.5) or a whole number (#123).");
            return ParseHexUInt(h.PadLeft(8, '0'));
        }

        // Address text -> plugin path. "10B8CA20" or "[10B8CA20]+58" -> "10B8CA20>58".
        private static string LtPath(string text)
        {
            string t = (text ?? "").Trim();
            if (IsEightHex(t)) return CleanHex(t);
            uint b; List<long> offs;
            if (!PtrTryParse(t, out b, out offs)) throw new FormatException("\"" + text + "\" is not an address (8 hex digits) or a pointer like [10B8CA20]+58.");
            var sb = new StringBuilder(b.ToString("X8", CultureInfo.InvariantCulture));
            foreach (long o in offs)
            {
                sb.Append('>');
                if (o < 0) sb.Append('-').Append((-o).ToString("X", CultureInfo.InvariantCulture));
                else sb.Append(o.ToString("X", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private async Task<uint> LtResolveAsync(string text)
        {
            string t = (text ?? "").Trim();
            if (IsEightHex(t)) return ParseHexUInt(t);
            uint? r = await PtrResolveTextAsync(t);
            if (!r.HasValue) throw new InvalidOperationException("Pointer \"" + text + "\" doesn't point anywhere right now (game not loaded?).");
            return r.Value;
        }

        private async Task<string> LtCmdAsync(string command)
        {
            string reply = (await SendCommandWithRetryAsync(command, 5000, null, 1) ?? "").Trim();
            if (reply.StartsWith("ERR BAD_COMMAND", StringComparison.OrdinalIgnoreCase) || reply.StartsWith("ERR UNKNOWN", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The plugin doesn't know \"" + command.Split(' ')[0] + "\". Install MiniGeckou v6 (MiniGeckoUServer.wps from the v18 ZIP).");
            if (reply.StartsWith("ERR", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(command.Split(' ')[0] + ": " + reply);
            return reply;
        }

        private static DataGridViewTextBoxColumn LtTextCol(DataGridView g, string name, string header, int weight)
        {
            var c = new DataGridViewTextBoxColumn { Name = name, HeaderText = header, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable };
            g.Columns.Add(c);
            return c;
        }

        private static DataGridView LtEditGrid()
        {
            var g = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                ReadOnly = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                EditMode = DataGridViewEditMode.EditOnEnter,
                MinimumSize = new Size(120, 90)
            };
            g.DataError += delegate (object s, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; };
            return g;
        }

        private static string LtCell(DataGridViewRow r, string col)
        {
            return Convert.ToString(r.Cells[col].Value ?? "").Trim();
        }

        private static bool LtCellOn(DataGridViewRow r, string col)
        {
            object v = r.Cells[col].Value;
            return v is bool && (bool)v;
        }

        private sealed class LtSavedRow
        {
            public Dictionary<string, string> Cells { get; set; } = new Dictionary<string, string>();
        }

        private void LtSaveGrid(DataGridView g, string file)
        {
            var rows = new List<LtSavedRow>();
            foreach (DataGridViewRow r in g.Rows)
            {
                var s = new LtSavedRow();
                foreach (DataGridViewColumn c in g.Columns)
                {
                    object v = r.Cells[c.Name].Value;
                    s.Cells[c.Name] = v is bool ? ((bool)v ? "1" : "0") : Convert.ToString(v ?? "");
                }
                rows.Add(s);
            }
            try
            {
                Directory.CreateDirectory(AtDataDir);
                File.WriteAllText(Path.Combine(AtDataDir, file), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log("Could not save " + file + ": " + ex.Message); }
        }

        private void LtLoadGrid(DataGridView g, string file)
        {
            try
            {
                string path = Path.Combine(AtDataDir, file);
                if (!File.Exists(path)) return;
                var rows = JsonSerializer.Deserialize<List<LtSavedRow>>(File.ReadAllText(path));
                if (rows == null) return;
                g.Rows.Clear();
                foreach (LtSavedRow s in rows)
                {
                    int i = g.Rows.Add();
                    foreach (DataGridViewColumn c in g.Columns)
                    {
                        string v;
                        if (!s.Cells.TryGetValue(c.Name, out v)) continue;
                        if (c is DataGridViewCheckBoxColumn) g.Rows[i].Cells[c.Name].Value = v == "1";
                        else if (c is DataGridViewComboBoxColumn)
                        {
                            var cc = (DataGridViewComboBoxColumn)c;
                            if (cc.Items.Contains(v)) g.Rows[i].Cells[c.Name].Value = v;
                        }
                        else g.Rows[i].Cells[c.Name].Value = v;
                    }
                }
            }
            catch (Exception ex) { Log("Could not load " + file + ": " + ex.Message); }
        }

        // "Hold buttons" helper: counts down 3 seconds, then reads the held GamePad buttons.
        private async Task<string> LtReadHeldButtonsAsync(Label status)
        {
            for (int s = 3; s > 0; s--)
            {
                if (status != null) status.Text = "Hold the buttons on the GamePad now... " + s;
                await Task.Delay(1000);
            }
            uint mask = LtParseButtonsReply(await LtCmdAsync("BUTTONS"));
            string names = LtMaskToButtons(mask);
            if (status != null) status.Text = mask == 0 ? "No buttons were held." : "Buttons: " + names;
            return names;
        }

        // ------------------------------------------------------------------ the tab

        private TabPage LtBuildTab()
        {
            var page = new TabPage("Live Tools");
            var tabs = new TabControl { Dock = DockStyle.Fill };
            ltTabs = tabs;
            tabs.TabPages.Add(LtBuildBreakpointPage());
            tabs.TabPages.Add(LtBuildCopyPage());
            tabs.TabPages.Add(LtBuildActivatorPage());
            tabs.TabPages.Add(LtBuildPositionPage());
            tabs.TabPages.Add(LtBuildViewerPage());
            tabs.TabPages.Add(LtBuildStructPage());
            tabs.TabPages.Add(LtBuildGraphPage());
            tabs.TabPages.Add(LtBuildBulkPage());
            tabs.TabPages.Add(LtBuildCavePage());
            tabs.TabPages.Add(LtBuildGroupFinderPage());
            tabs.TabPages.Add(LtBuildBpQueuePage());
            tabs.TabPages.Add(LtBuildComparePage());
            tabs.TabPages.Add(LtBuildScreenPage());
            tabs.TabPages.Add(LtBuildWeaponSwapPage());
            LtAddBpMenu(gridLtView, delegate (int row, int col)
            {
                string name = col >= 0 ? gridLtView.Columns[col].Name : "";
                if (!name.StartsWith("W") || ltViewStart == 0) return null;
                return ltViewStart + (uint)(row * 16 + (name[1] - '0') * 4);
            });
            LtAddBpMenu(gridLtSt, delegate (int row, int col) { return ltStStart == 0 ? (uint?)null : ltStStart + (uint)(row * 4); });
            page.Controls.Add(tabs);
            return page;
        }

        // ================================================================== 1. Breakpoint

        private TextBox txtLtBpAddr;
        private ComboBox cmbLtBpType;
        private CheckBox chkLtBpRearm;
        private CheckBox chkLtBpMem;
        private ComboBox cmbLtBpMemReg;
        private TextBox txtLtBpMemLen, txtLtBpMemOff;
        private readonly Dictionary<string, Tuple<uint, byte[]>> ltBpMem = new Dictionary<string, Tuple<uint, byte[]>>();
        private DataGridView gridLtBp;
        private TextBox txtLtBpRegs;
        private Label lblLtBp;
        private System.Windows.Forms.Timer ltBpTimer;
        private bool ltBpBusy;
        private int ltBpPollFails;
        private readonly Dictionary<string, uint[]> ltBpRegs = new Dictionary<string, uint[]>();
        private readonly Dictionary<uint, string> ltBpDis = new Dictionary<uint, string>();

        private TabPage LtBuildBreakpointPage()
        {
            var page = new TabPage("Breakpoint");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            bar.Controls.Add(NewLabel("Address:"));
            txtLtBpAddr = new TextBox { Width = 140, Font = new Font("Consolas", 10f) };
            Tip(txtLtBpAddr, "A DATA address (like your ammo or health), 8 hex digits, or a pointer like [10B8CA20]+58.");
            bar.Controls.Add(txtLtBpAddr);
            cmbLtBpType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
            cmbLtBpType.Items.AddRange(new object[] { "Write", "Read", "Read + Write", "Execute (code, test)" });
            cmbLtBpType.SelectedIndex = 0;
            Tip(cmbLtBpType, "Write = which code CHANGES this address. Read = which code USES it. Execute = catch the moment the game RUNS a code address (experimental, plugin v0.7.0+).");
            bar.Controls.Add(cmbLtBpType);
            chkLtBpRearm = new CheckBox { Text = "Keep catching", Checked = true, AutoSize = true, Padding = new Padding(4, 6, 4, 0) };
            Tip(chkLtBpRearm, "On: after each hit the breakpoint switches back on, so you collect every different instruction. Off: stops after the first hit.");
            bar.Controls.Add(chkLtBpRearm);
            // v19.7: copy memory at the moment of the hit (plugin v0.8.3+)
            chkLtBpMem = new CheckBox { Text = "Copy memory at:", Checked = false, AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
            Tip(chkLtBpMem, "At the moment of the hit, the plugin copies a piece of memory from where a register points (for example a damage message in r4). Needs plugin v0.8.3.");
            bar.Controls.Add(chkLtBpMem);
            cmbLtBpMemReg = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 50 };
            for (int r = 0; r < 32; r++) cmbLtBpMemReg.Items.Add("r" + r);
            cmbLtBpMemReg.SelectedIndex = 4;
            Tip(cmbLtBpMemReg, "The register that points to the memory to copy.");
            bar.Controls.Add(cmbLtBpMemReg);
            bar.Controls.Add(NewLabel("+"));
            txtLtBpMemOff = new TextBox { Width = 40, Text = "0", Font = new Font("Consolas", 9.5f) };
            Tip(txtLtBpMemOff, "Start this many bytes after the register's address (hex, 0 = right there).");
            bar.Controls.Add(txtLtBpMemOff);
            bar.Controls.Add(NewLabel("bytes:"));
            txtLtBpMemLen = new TextBox { Width = 40, Text = "100", Font = new Font("Consolas", 9.5f) };
            Tip(txtLtBpMemLen, "How many bytes to copy (hex, max 100 = 256 bytes).");
            bar.Controls.Add(txtLtBpMemLen);
            AddButton(bar, "Set Breakpoint", 110, async delegate { await RunSafeAsync(LtBpSetAsync); }, "Switches the breakpoint on. Then do the thing in the game (shoot, get hit...).");
            AddButton(bar, "Stop Breakpoint", 115, async delegate { await RunSafeAsync(LtBpStopAsync); }, "Switches the breakpoint off.");
            AddButton(bar, "Clear Hits", 80, async delegate { await RunSafeAsync(LtBpResetAsync); }, "Empties the list (the breakpoint stays on).");
            AddButton(bar, "Copy", 60, delegate { LtCopyGrid(gridLtBp); }, "Copies the list as text.");
            AddButton(bar, "Copy Details", 95, delegate { if (txtLtBpRegs.Text.Length > 0) { Clipboard.SetText(txtLtBpRegs.Text); Log("Breakpoint: details copied."); } }, "Copies the registers (and copied memory) of the selected row.");
            AddButton(bar, "Show in Code Tab", 120, async delegate { await RunSafeAsync(LtBpShowInCodeAsync); }, "Opens the selected instruction in the Code tab (load the code area there first).");
            AddButton(bar, "NOP to Cheats", 100, async delegate { await RunSafeAsync(LtBpNopToCheatsAsync); }, "Makes a cheat that turns the selected instruction off (60000000), with the normal value filled in.");
            AddButton(bar, "Find Pointer", 90, LtBpFindPointer, "Shows which register + offset the game used, and opens the Pointers tab to find a fixed pointer to that object.");
            AddButton(bar, "History...", 75, LtBpHistShow, "All earlier breakpoint results with date and time (saved when you click Stop Breakpoint).");
            AddButton(bar, "Check Plugin", 95, async delegate { await RunSafeAsync(LtBpCheckAsync); }, "Asks the plugin if breakpoints work (needs MiniGeckou v0.7.0).");
            lblLtBp = NewLabel("Off.");
            bar.Controls.Add(lblLtBp);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "How to use: type an address you found with a search (health, ammo, position...), pick Write, click Set Breakpoint and do the thing in the game. " +
                       "Every instruction that touches the address shows up below. The \"Instruction\" address is where you patch codes (nop, li...). " +
                       "LR = the code that called that function. A data breakpoint watches 8 bytes, so neighbours can show up too (see Data address)."
            };

            gridLtBp = NewGrid();
            AddGridColumn(gridLtBp, "Ins", "Instruction");
            AddGridColumn(gridLtBp, "Code", "Code there");
            AddGridColumn(gridLtBp, "LR", "LR (caller)");
            AddGridColumn(gridLtBp, "Dar", "Data address");
            AddGridColumn(gridLtBp, "Count", "Hits");
            AddGridColumn(gridLtBp, "R3", "r3");
            AddGridColumn(gridLtBp, "R4", "r4");
            AddGridColumn(gridLtBp, "R31", "r31");
            gridLtBp.Columns["Code"].FillWeight = 220;
            gridLtBp.SelectionChanged += delegate { LtBpShowRegs(); };
            gridLtBp.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) await RunSafeAsync(LtBpShowInCodeAsync); };
            txtLtBpRegs = new TextBox { Dock = DockStyle.Bottom, Height = 230, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 9.5f), WordWrap = false };
            Tip(txtLtBpRegs, "All 32 registers at the moment of the hit, for the selected row.");

            page.Controls.Add(gridLtBp);
            page.Controls.Add(txtLtBpRegs);
            page.Controls.Add(help);
            page.Controls.Add(bar);

            ltBpTimer = new System.Windows.Forms.Timer { Interval = 500 };
            ltBpTimer.Tick += async delegate { await LtBpPollAsync(); };
            return page;
        }

        private async Task LtBpSetAsync()
        {
            uint addr = await LtResolveAsync(txtLtBpAddr.Text);
            string type = cmbLtBpType.SelectedIndex == 1 ? "R" : cmbLtBpType.SelectedIndex == 2 ? "RW" : cmbLtBpType.SelectedIndex == 3 ? "X" : "W";
            if (type == "X")
            {
                if (addr >= 0x10000000) throw new FormatException("Execute needs a CODE address (02000000-0FFFFFFF), like an instruction from the Code tab.");
                string ver = "";
                try { ver = (await SendCommandWithRetryAsync("VERSION", 3000, null, 1) ?? "").Trim(); } catch { }
                if (!LtPluginAtLeast(ver, 0, 7, 2))
                {
                    MessageBox.Show(this, "Execute breakpoints need MiniGeckoUServer v0.7.2 or newer.\r\nThe older plugin (" + (ver.Length > 0 ? ver : "unknown") + ") crashes the console with Execute.\r\n\r\n" +
                        "Put the new MiniGeckoUServer.wps in sd:/wiiu/environments/aroma/plugins/ and restart the Wii U.",
                        "Code breakpoint", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (MessageBox.Show(this, "Execute breakpoint (new in plugin v0.7.2, still being tested): the plugin puts a 'trap' in the game's code for a moment.\r\nSave your game first, just in case.\r\n\r\nContinue?",
                    "Code breakpoint", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            }
            if (ltBpLastAddrText.Length > 0) LtBpHistSave("(not stopped, replaced)");
            string memArg = "";
            if (chkLtBpMem.Checked)
            {
                string ver2 = "";
                try { ver2 = (await SendCommandWithRetryAsync("VERSION", 3000, null, 1) ?? "").Trim(); } catch { }
                if (!LtPluginAtLeast(ver2, 0, 8, 3))
                {
                    MessageBox.Show(this, "\"Copy memory at\" needs MiniGeckoUServer v0.8.3 or newer (yours: " + (ver2.Length > 0 ? ver2 : "unknown") + ").\r\n" +
                        "Put the new MiniGeckoUServer.wps in sd:/wiiu/environments/aroma/plugins/ and restart the Wii U.\r\n\r\nThe breakpoint will be set without copying memory.",
                        "Copy memory", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    uint len = 0x100, off = 0;
                    try { len = ParseHexUInt(txtLtBpMemLen.Text.Trim()); } catch { }
                    try { off = ParseHexUInt(txtLtBpMemOff.Text.Trim().TrimStart('+')); } catch { }
                    if (len == 0 || len > 0x100) len = 0x100;
                    memArg = " MEM r" + cmbLtBpMemReg.SelectedIndex + " " + len.ToString("X") + " +" + off.ToString("X");
                }
            }
            string reply = await LtCmdAsync("BPSET " + addr.ToString("X8") + " " + type + (chkLtBpRearm.Checked ? "" : " NOREARM") + memArg);
            ltBpMem.Clear();
            ltBpLastAddrText = txtLtBpAddr.Text.Trim();
            ltBpLastType = type;
            gridLtBp.Rows.Clear();
            ltBpRegs.Clear();
            lblLtBp.Text = "On at " + addr.ToString("X8") + " (" + cmbLtBpType.Text + "). Do the thing in the game now.";
            Log("Breakpoint: " + reply);
            if (reply.IndexOf("SELFTEST=OK", StringComparison.OrdinalIgnoreCase) >= 0)
                Log("Breakpoint: self-test OK - breakpoints work on this Wii U.");
            else if (reply.IndexOf("SELFTEST=NONE", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Log("Breakpoint: self-test FAILED - the catcher did not run. Plugin older than v0.7.0? (Check Plugin button)");
                lblLtBp.Text = "Self-test failed: breakpoints won't catch anything. Install MiniGeckou v0.7.0 and click Check Plugin.";
            }
            ltBpPollFails = 0;
            ltBpTimer.Start();
        }

        private async Task LtBpStopAsync()
        {
            ltBpTimer.Stop();
            await LtCmdAsync("BPCLEAR");
            await LtBpPollAsync();
            lblLtBp.Text = "Off. (" + gridLtBp.Rows.Count + " instructions found, saved in History)";
            LtBpHistSave("");
        }

        private async Task LtBpResetAsync()
        {
            await LtCmdAsync("BPRESET");
            gridLtBp.Rows.Clear();
            ltBpRegs.Clear();
        }

        private async Task LtBpPollAsync()
        {
            if (ltBpBusy || !memoryConnected) return;
            ltBpBusy = true;
            try
            {
                List<string> lines = await SendLinesAsync("BPHITS", "END BPHITS", 5000);
                if (lines.Count == 0 || !lines[0].StartsWith("OK BPHITS", StringComparison.OrdinalIgnoreCase)) return;
                // v20.3: plugin v0.8.3 builds its first line in a 64-byte buffer. When the counters get long
                // (e.g. "BRK 38") the newline is cut off and the first HIT/MEM line sticks to it. Split it off again.
                foreach (string tag in new[] { "HIT ", "MEM " })
                {
                    int cut = lines[0].IndexOf(tag, 9, StringComparison.Ordinal);
                    if (cut > 0)
                    {
                        lines.Insert(1, lines[0].Substring(cut));
                        lines[0] = lines[0].Substring(0, cut);
                        break;
                    }
                }
                string[] head = lines[0].Split(' ');
                // OK BPHITS n TOTAL t ARMED a BP addr
                string total = head.Length > 4 ? head[4] : "?";
                bool armed = head.Length > 6 && head[6] == "1";
                string bp = head.Length > 8 ? head[8] : "00000000";

                var hitOrder = new List<string>();
                foreach (string line in lines.Skip(1))
                {
                    if (line.StartsWith("MEM "))
                    {
                        // v19.7: MEM index address length hexbytes
                        string[] m = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        int idx;
                        if (m.Length >= 4 && int.TryParse(m[1], out idx) && idx >= 0 && idx < hitOrder.Count)
                        {
                            int mlen; int.TryParse(m[3], out mlen);
                            string hex = m.Length > 4 ? m[4] : "";
                            var bytes = new byte[Math.Min(mlen, hex.Length / 2)];
                            for (int k = 0; k < bytes.Length; k++) bytes[k] = Convert.ToByte(hex.Substring(k * 2, 2), 16);
                            ltBpMem[hitOrder[idx]] = Tuple.Create(ParseHexUInt(m[2]), bytes);
                        }
                        continue;
                    }
                    if (!line.StartsWith("HIT ")) continue;
                    string[] p = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    // HIT ins LR lr DAR dar COUNT c r0..r31
                    if (p.Length < 8 + 32) continue;
                    string ins = p[1];
                    hitOrder.Add(ins);
                    var regs = new uint[32];
                    for (int r = 0; r < 32; r++) regs[r] = ParseHexUInt(p[8 + r]);
                    ltBpRegs[ins] = regs;

                    DataGridViewRow row = null;
                    foreach (DataGridViewRow r in gridLtBp.Rows) if (Convert.ToString(r.Cells["Ins"].Value) == ins) { row = r; break; }
                    if (row == null)
                    {
                        uint insAddr = ParseHexUInt(ins);
                        string dis;
                        if (!ltBpDis.TryGetValue(insAddr, out dis))
                        {
                            try
                            {
                                uint w = await AtRead32Async(insAddr);
                                dis = w.ToString("X8") + "  " + PpcDisasm.Decode(insAddr, w, new PpcDisasm.RegState()).Text;
                            }
                            catch { dis = "?"; }
                            ltBpDis[insAddr] = dis;
                        }
                        int i = gridLtBp.Rows.Add();
                        row = gridLtBp.Rows[i];
                        row.Cells["Ins"].Value = ins;
                        row.Cells["Code"].Value = dis;
                    }
                    row.Cells["LR"].Value = p[3];
                    row.Cells["Dar"].Value = p[5];
                    row.Cells["Count"].Value = p[7];
                    row.Cells["R3"].Value = regs[3].ToString("X8");
                    row.Cells["R4"].Value = regs[4].ToString("X8");
                    row.Cells["R31"].Value = regs[31].ToString("X8");
                }
                // v18.3: plugin v6.4+ adds "DABR d DSI n" (did the Wii U accept it, how often the catcher ran)
                string dabr = head.Length > 10 ? head[10] : "?";
                string dsi = head.Length > 12 ? head[12] : "?";
                string brk = head.Length > 14 ? head[14] : "";
                if (bp != "00000000") lblLtBp.Text = "On at " + bp + (armed ? " (waiting)" : " (just hit)") + " - " + gridLtBp.Rows.Count + " instructions, " + total + " hits." +
                                                     "  [DABR=" + dabr + ", catcher ran " + dsi + "x" + (brk.Length > 0 ? ", code " + brk + "x" : ", plugin older than v0.7.0?") + "]";
                LtBpShowRegs();
            }
            catch (Exception ex)
            {
                // v19.1: don't give up after one failed poll (the Wii U can be busy for a moment,
                // e.g. right after a big search). Only stop after 20 failures in a row (~10 s).
                ltBpPollFails++;
                if (ltBpPollFails >= 20)
                {
                    ltBpTimer.Stop();
                    lblLtBp.Text = "Stopped: " + ex.Message + "  (click Set Breakpoint again)";
                    Log("Breakpoint: hit polling stopped after 20 failed tries: " + ex.Message);
                }
                else lblLtBp.Text = "Wii U didn't answer (" + ltBpPollFails + "/20), trying again...";
                return;
            }
            finally { ltBpBusy = false; }
            ltBpPollFails = 0;
        }

        private void LtBpShowRegs()
        {
            if (gridLtBp.SelectedRows.Count == 0) return;
            string ins = Convert.ToString(gridLtBp.SelectedRows[0].Cells["Ins"].Value);
            uint[] regs;
            if (!ltBpRegs.TryGetValue(ins, out regs)) return;
            var sb = new StringBuilder();
            sb.AppendLine("Instruction " + ins + "   " + Convert.ToString(gridLtBp.SelectedRows[0].Cells["Code"].Value));
            sb.AppendLine("LR " + Convert.ToString(gridLtBp.SelectedRows[0].Cells["LR"].Value) + "   Data address " + Convert.ToString(gridLtBp.SelectedRows[0].Cells["Dar"].Value));
            for (int r = 0; r < 32; r++)
            {
                sb.Append(("r" + r).PadRight(4)).Append(regs[r].ToString("X8")).Append("   ");
                if (r % 4 == 3) sb.AppendLine();
            }
            Tuple<uint, byte[]> mem;
            if (ltBpMem.TryGetValue(ins, out mem))
            {
                sb.AppendLine();
                if (mem.Item2.Length == 0) sb.AppendLine("Memory at " + mem.Item1.ToString("X8") + ": could not be read (not a normal game address).");
                else
                {
                    sb.AppendLine("Memory copied at the hit, from " + mem.Item1.ToString("X8") + " (" + mem.Item2.Length + " bytes):");
                    sb.AppendLine("Offset  Address   Hex       Float / number");
                    for (int k = 0; k + 3 < mem.Item2.Length; k += 4)
                    {
                        uint w = (uint) (mem.Item2[k] << 24 | mem.Item2[k + 1] << 16 | mem.Item2[k + 2] << 8 | mem.Item2[k + 3]);
                        float f = BitConverter.ToSingle(BitConverter.GetBytes(w), 0);
                        string look = w == 0 ? "0" : (!float.IsNaN(f) && !float.IsInfinity(f) && Math.Abs(f) >= 0.0001f && Math.Abs(f) < 1e7f) ? f.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) : ((int) w).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        sb.AppendLine(("+" + k.ToString("X3")).PadRight(8) + (mem.Item1 + (uint) k).ToString("X8") + "  " + w.ToString("X8") + "  " + look);
                    }
                }
            }
            txtLtBpRegs.Text = sb.ToString();
        }

        private async Task LtBpShowInCodeAsync()
        {
            if (gridLtBp.SelectedRows.Count == 0) return;
            txtCodeAt.Text = Convert.ToString(gridLtBp.SelectedRows[0].Cells["Ins"].Value);
            foreach (TabPage p in mainTabs.TabPages) if (p.Text == "Code") { mainTabs.SelectedTab = p; break; }
            await CodeShowAsync(false);
        }

        private void LtCopyGrid(DataGridView g)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join("\t", g.Columns.Cast<DataGridViewColumn>().Select(delegate (DataGridViewColumn c) { return c.HeaderText; })));
            foreach (DataGridViewRow r in g.Rows)
                sb.AppendLine(string.Join("\t", r.Cells.Cast<DataGridViewCell>().Select(delegate (DataGridViewCell c) { return Convert.ToString(c.Value); })));
            if (sb.Length > 0) Clipboard.SetText(sb.ToString());
        }

        // ================================================================== 2. Copy every frame

        private DataGridView gridLtCopy;
        private Label lblLtCopy;
        private const string LtCopyFile = "LiveCopies.json";

        private TabPage LtBuildCopyPage()
        {
            var page = new TabPage("Copy Every Frame");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Add", 50, delegate { LtCopyAdd("New", "", "", "3", "0", "0", "0", "", "Always"); }, "Adds an empty row.");
            AddButton(bar, "Add Teleport-to-target", 155, delegate { LtCopyAdd("Teleport to target", "target X address", "your X address", "3", "0", "0", "2.0", "L+R", "Hold"); },
                "Example row: hold L+R and you stand on the target (2 units above it). Fill in the addresses.");
            AddButton(bar, "Add Magnet", 90, delegate { LtCopyAdd("Magnet", "your X address", "enemy X address", "3", "1.5", "0", "0", "", "Toggle"); },
                "Example row: the target sticks next to you (1.5 units away). Fill in the addresses.");
            AddButton(bar, "Remove", 70, delegate { foreach (DataGridViewRow r in gridLtCopy.SelectedRows) gridLtCopy.Rows.Remove(r); LtSaveGrid(gridLtCopy, LtCopyFile); }, "Removes the selected rows.");
            AddButton(bar, "Hold Buttons...", 105, async delegate { await RunSafeAsync(delegate { return LtFillButtonsAsync(gridLtCopy, lblLtCopy); }); }, "Hold buttons on the GamePad for 3 seconds: they go into the selected row.");
            AddButton(bar, "Apply (send ticked)", 135, async delegate { await RunSafeAsync(LtCopyApplyAsync); }, "Sends every ticked row to the Wii U. It copies about 200 times per second.");
            AddButton(bar, "Stop All", 70, async delegate { await RunSafeAsync(LtCopyStopAsync); }, "Stops all copying.");
            lblLtCopy = NewLabel("Nothing sent yet.");
            bar.Controls.Add(lblLtCopy);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Copies Words (1-3) from Source to Dest over and over. Source/Dest can be pointers like [10B8CA20]+58 (they are followed every frame). " +
                       "Offsets: the words are floats (X, Y, Z) and the offset is added (leave all 0 for a plain copy). Buttons empty = always on. " +
                       "Hold = only while held. Toggle = press once for on, again for off."
            };

            gridLtCopy = LtEditGrid();
            gridLtCopy.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On", HeaderText = "On", FillWeight = 30 });
            LtTextCol(gridLtCopy, "Name", "Name", 120);
            LtTextCol(gridLtCopy, "Src", "Source (A)", 120);
            LtTextCol(gridLtCopy, "Dst", "Dest (B)", 120);
            LtTextCol(gridLtCopy, "Words", "Words", 45);
            LtTextCol(gridLtCopy, "OX", "Offset X", 55);
            LtTextCol(gridLtCopy, "OY", "Offset Y", 55);
            LtTextCol(gridLtCopy, "OZ", "Offset Z", 55);
            LtTextCol(gridLtCopy, "Btn", "Buttons", 80);
            var mode = new DataGridViewComboBoxColumn { Name = "Mode", HeaderText = "Mode", FillWeight = 65 };
            mode.Items.AddRange("Always", "Hold", "Toggle");
            gridLtCopy.Columns.Add(mode);
            gridLtCopy.CellEndEdit += delegate { LtSaveGrid(gridLtCopy, LtCopyFile); };
            LtLoadGrid(gridLtCopy, LtCopyFile);

            page.Controls.Add(gridLtCopy);
            page.Controls.Add(help);
            page.Controls.Add(bar);
            return page;
        }

        private void LtCopyAdd(string name, string src, string dst, string words, string ox, string oy, string oz, string btn, string mode)
        {
            int i = gridLtCopy.Rows.Add();
            DataGridViewRow r = gridLtCopy.Rows[i];
            r.Cells["On"].Value = true;
            r.Cells["Name"].Value = name;
            r.Cells["Src"].Value = src;
            r.Cells["Dst"].Value = dst;
            r.Cells["Words"].Value = words;
            r.Cells["OX"].Value = ox;
            r.Cells["OY"].Value = oy;
            r.Cells["OZ"].Value = oz;
            r.Cells["Btn"].Value = btn;
            r.Cells["Mode"].Value = mode;
            LtSaveGrid(gridLtCopy, LtCopyFile);
        }

        private async Task LtFillButtonsAsync(DataGridView g, Label status)
        {
            if (g.SelectedRows.Count == 0) throw new InvalidOperationException("Select a row first.");
            DataGridViewRow row = g.SelectedRows[0];
            string names = await LtReadHeldButtonsAsync(status);
            row.Cells["Btn"].Value = names;
            if (names.Length > 0 && LtCell(row, "Mode") == "Always") row.Cells["Mode"].Value = "Hold";
            LtSaveGrid(g, g == gridLtCopy ? LtCopyFile : LtActFile);
        }

        private static string LtModeWord(string mode, uint mask)
        {
            if (mask == 0) return "";
            return mode == "Toggle" ? " MODE=TOGGLE" : " MODE=HOLD";
        }

        private async Task LtCopyApplyAsync()
        {
            gridLtCopy.EndEdit();
            LtSaveGrid(gridLtCopy, LtCopyFile);
            await LtCmdAsync("COPYCLEAR");
            int sent = 0;
            for (int i = 0; i < gridLtCopy.Rows.Count; i++)
            {
                DataGridViewRow r = gridLtCopy.Rows[i];
                if (!LtCellOn(r, "On")) continue;
                string name = LtCell(r, "Name");
                try
                {
                    int words;
                    if (!int.TryParse(LtCell(r, "Words"), out words)) words = 3;
                    if (words < 1 || words > 3) throw new FormatException("Words must be 1, 2 or 3.");
                    float ox = LtParseFloat(LtCell(r, "OX"), 0f), oy = LtParseFloat(LtCell(r, "OY"), 0f), oz = LtParseFloat(LtCell(r, "OZ"), 0f);
                    uint mask = LtButtonsToMask(LtCell(r, "Btn"));
                    var cmd = new StringBuilder("COPY " + i + " " + LtPath(LtCell(r, "Src")) + " " + LtPath(LtCell(r, "Dst")) + " " + words);
                    if (ox != 0 || oy != 0 || oz != 0)
                        cmd.Append(' ').Append(ox.ToString("R", CultureInfo.InvariantCulture))
                           .Append(' ').Append(oy.ToString("R", CultureInfo.InvariantCulture))
                           .Append(' ').Append(oz.ToString("R", CultureInfo.InvariantCulture));
                    if (mask != 0) cmd.Append(" BTN=").Append(mask.ToString("X")).Append(LtModeWord(LtCell(r, "Mode"), mask));
                    string reply = await LtCmdAsync(cmd.ToString());
                    Log("Copy \"" + name + "\": " + reply);
                    sent++;
                }
                catch (Exception ex) { Log("Copy \"" + name + "\" not sent: " + ex.Message); }
            }
            lblLtCopy.Text = sent + " copy rows running on the Wii U.";
        }

        private async Task LtCopyStopAsync()
        {
            await LtCmdAsync("COPYCLEAR");
            lblLtCopy.Text = "All copying stopped.";
        }

        // ================================================================== 3. Button activators

        private DataGridView gridLtAct;
        private Label lblLtAct;
        private const string LtActFile = "LiveActivators.json";
        private readonly List<uint> ltActFrozen = new List<uint>();
        private readonly List<LtCodeToggle> ltActCode = new List<LtCodeToggle>();
        private System.Windows.Forms.Timer ltActTimer;
        private bool ltActBusy;

        private sealed class LtCodeToggle
        {
            public string Name;
            public uint Address, Value, Original;
            public uint Mask;
            public bool Toggle, On, WasHeld;
        }

        // v18.6: plugin auto-hold (always sprint etc.)
        private async Task LtAutoHoldAsync()
        {
            string btn = Prompt("Auto-hold", "Button(s) the plugin should hold for you (e.g. B, or ZR, or L+B):", "B");
            if (string.IsNullOrWhiteSpace(btn)) return;
            string combo = Prompt("Auto-hold", "Combo to switch it on/off on the GamePad (e.g. L+R). Leave empty = always on:", "L+R");
            uint mask = LtButtonsToMask(btn);
            uint cm = string.IsNullOrWhiteSpace(combo) ? 0 : LtButtonsToMask(combo);
            string reply = await LtCmdAsync("AUTOHOLD " + mask.ToString("X8", CultureInfo.InvariantCulture) + " " + cm.ToString("X8", CultureInfo.InvariantCulture));
            lblLtAct.Text = "Auto-hold " + LtMaskToButtons(mask) + (cm != 0 ? " (switch with " + LtMaskToButtons(cm) + ")" : " (always)") + ": " + reply;
            Log(lblLtAct.Text);
        }

        // v18.8: plugin turbo (press a button over and over, e.g. spam-throw grenades)
        private async Task LtTurboAsync()
        {
            string btn = Prompt("Turbo (auto-press)", "Button(s) the plugin should press over and over (e.g. R, or ZR):", "R");
            if (string.IsNullOrWhiteSpace(btn)) return;
            string combo = Prompt("Turbo (auto-press)", "Combo to switch it on/off on the GamePad (e.g. L+R+X). Leave empty = always on:", "L+R+X");
            string speed = Prompt("Turbo (auto-press)", "Speed: frames down / frames up (1 = fastest, 4 = normal, 15 = slow):", "4");
            uint mask = LtButtonsToMask(btn);
            uint cm = string.IsNullOrWhiteSpace(combo) ? 0 : LtButtonsToMask(combo);
            int fr;
            if (!int.TryParse((speed ?? "").Trim(), out fr) || fr < 1) fr = 4;
            string reply = await LtCmdAsync("TURBO " + mask.ToString("X8", CultureInfo.InvariantCulture) + " " + cm.ToString("X8", CultureInfo.InvariantCulture) + " " + fr.ToString(CultureInfo.InvariantCulture));
            lblLtAct.Text = "Turbo " + LtMaskToButtons(mask) + (cm != 0 ? " (switch with " + LtMaskToButtons(cm) + ")" : " (always)") + ", speed " + fr + ": " + reply;
            Log(lblLtAct.Text);
        }

        private TabPage LtBuildActivatorPage()
        {
            var page = new TabPage("Button Activators");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Add", 50, delegate { LtActAdd("New", "", "", "32", "Set", "", "Hold"); }, "Adds an empty row.");
            AddButton(bar, "Add Flying (up)", 110, delegate { LtActAdd("Fly up", "your Z (height) address", "5.0", "32", "Add per second", "ZR", "Hold"); },
                "Example row: hold ZR and your height goes up 5 units per second. Fill in the address.");
            AddButton(bar, "Add Code Toggle", 115, delegate { LtActAdd("Toggle code", "code address", "60000000", "32", "Set", "L+R+Y", "Toggle"); },
                "Example row: press L+R+Y to switch a code patch on, again for off (the normal value is read when you click Apply).");
            AddButton(bar, "Remove", 70, delegate { foreach (DataGridViewRow r in gridLtAct.SelectedRows) gridLtAct.Rows.Remove(r); LtSaveGrid(gridLtAct, LtActFile); }, "Removes the selected rows.");
            AddButton(bar, "Hold Buttons...", 105, async delegate { await RunSafeAsync(delegate { return LtFillButtonsAsync(gridLtAct, lblLtAct); }); }, "Hold buttons on the GamePad for 3 seconds: they go into the selected row.");
            AddButton(bar, "Apply (send ticked)", 135, async delegate { await RunSafeAsync(LtActApplyAsync); }, "Starts every ticked row.");
            AddButton(bar, "Stop All", 70, async delegate { await RunSafeAsync(LtActStopAsync); }, "Stops all activators and writes code toggles back to normal.");
            AddButton(bar, "Auto-hold...", 90, async delegate { await RunSafeAsync(LtAutoHoldAsync); },
                "v18.6: the plugin holds a button for you (e.g. the sprint button = always sprint). Optional combo switches it on/off on the GamePad. Needs plugin v6.7.");
            AddButton(bar, "Auto-hold Off", 95, async delegate { await RunSafeAsync(async delegate { lblLtAct.Text = await LtCmdAsync("AUTOHOLD 0"); }); }, "Stops auto-hold.");
            AddButton(bar, "Turbo...", 70, async delegate { await RunSafeAsync(LtTurboAsync); },
                "v18.8: the plugin presses a button over and over for you (e.g. spam-throw grenades). Optional combo switches it on/off on the GamePad. Needs plugin v6.8.");
            AddButton(bar, "Turbo Off", 75, async delegate { await RunSafeAsync(async delegate { lblLtAct.Text = await LtCmdAsync("TURBO 0"); }); }, "Stops turbo.");
            lblLtAct = NewLabel("Nothing running.");
            bar.Controls.Add(lblLtAct);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Kind Set = write the value while active. Kind Add per second = the value is a float that is ADDED every second (flying: Z address, 5.0, Hold). " +
                       "Values: hex (3F800000), float with a dot (1.0) or whole number (#99). Buttons: like L+R+A (GamePad). " +
                       "Data addresses run on the Wii U itself. Code addresses (patches) are switched by MIYABI, so keep MIYABI open."
            };

            gridLtAct = LtEditGrid();
            gridLtAct.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On", HeaderText = "On", FillWeight = 30 });
            LtTextCol(gridLtAct, "Name", "Name", 120);
            LtTextCol(gridLtAct, "Addr", "Address", 120);
            LtTextCol(gridLtAct, "Value", "Value", 90);
            var size = new DataGridViewComboBoxColumn { Name = "Size", HeaderText = "Size", FillWeight = 45 };
            size.Items.AddRange("32", "16", "8");
            gridLtAct.Columns.Add(size);
            var kind = new DataGridViewComboBoxColumn { Name = "Kind", HeaderText = "Kind", FillWeight = 90 };
            kind.Items.AddRange("Set", "Add per second");
            gridLtAct.Columns.Add(kind);
            LtTextCol(gridLtAct, "Btn", "Buttons", 80);
            var mode = new DataGridViewComboBoxColumn { Name = "Mode", HeaderText = "Mode", FillWeight = 65 };
            mode.Items.AddRange("Hold", "Toggle", "Always");
            gridLtAct.Columns.Add(mode);
            gridLtAct.CellEndEdit += delegate { LtSaveGrid(gridLtAct, LtActFile); };
            LtLoadGrid(gridLtAct, LtActFile);

            page.Controls.Add(gridLtAct);
            page.Controls.Add(help);
            page.Controls.Add(bar);

            ltActTimer = new System.Windows.Forms.Timer { Interval = 100 };
            ltActTimer.Tick += async delegate { await LtActTickAsync(); };
            return page;
        }

        private void LtActAdd(string name, string addr, string value, string size, string kind, string btn, string mode)
        {
            int i = gridLtAct.Rows.Add();
            DataGridViewRow r = gridLtAct.Rows[i];
            r.Cells["On"].Value = true;
            r.Cells["Name"].Value = name;
            r.Cells["Addr"].Value = addr;
            r.Cells["Value"].Value = value;
            r.Cells["Size"].Value = size;
            r.Cells["Kind"].Value = kind;
            r.Cells["Btn"].Value = btn;
            r.Cells["Mode"].Value = mode;
            LtSaveGrid(gridLtAct, LtActFile);
        }

        private static bool LtIsCode(uint a) { return a >= 0x01000000 && a < 0x10000000; }

        private async Task LtActApplyAsync()
        {
            gridLtAct.EndEdit();
            LtSaveGrid(gridLtAct, LtActFile);
            await LtActStopAsync();
            int sent = 0;
            foreach (DataGridViewRow r in gridLtAct.Rows)
            {
                if (!LtCellOn(r, "On")) continue;
                string name = LtCell(r, "Name");
                try
                {
                    uint addr = await LtResolveAsync(LtCell(r, "Addr"));
                    bool add = LtCell(r, "Kind") == "Add per second";
                    uint value = add ? LtBits(LtParseFloat(LtCell(r, "Value"), 0f)) : LtParseValue(LtCell(r, "Value"));
                    string size = LtCell(r, "Size");
                    if (size != "16" && size != "8") size = "32";
                    if (add) size = "32";
                    uint mask = LtButtonsToMask(LtCell(r, "Btn"));
                    string mode = LtCell(r, "Mode");
                    if (mode == "Always") mask = 0;

                    if (LtIsCode(addr))
                    {
                        if (add) throw new InvalidOperationException("Add per second doesn't work on code addresses.");
                        if (mask == 0) throw new InvalidOperationException("A code address needs buttons here (use the Cheats tab for always-on codes).");
                        uint original = await AtRead32Async(addr & ~3u);
                        ltActCode.Add(new LtCodeToggle { Name = name, Address = addr & ~3u, Value = value, Original = original, Mask = mask, Toggle = mode == "Toggle" });
                        Log("Activator \"" + name + "\": code toggle on " + (addr & ~3u).ToString("X8") + " (normal " + original.ToString("X8") + "), buttons " + LtMaskToButtons(mask));
                    }
                    else
                    {
                        string cmd = "FREEZE " + addr.ToString("X8") + " " + value.ToString("X8") + " " + size +
                                     (mask != 0 ? " BTN=" + mask.ToString("X") + LtModeWord(mode, mask) : "") + (add ? " ADDF" : "");
                        string reply = await LtCmdAsync(cmd);
                        if (reply.IndexOf("BTN=", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            try { await SendCommandWithRetryAsync("UNFREEZE " + addr.ToString("X8"), 5000, null, 1); } catch { }
                            throw new InvalidOperationException("Old plugin (it ignores buttons and Add per second). Install MiniGeckou v6.");
                        }
                        ltActFrozen.Add(addr);
                        Log("Activator \"" + name + "\": " + reply);
                    }
                    sent++;
                }
                catch (Exception ex) { Log("Activator \"" + name + "\" not started: " + ex.Message); }
            }
            if (ltActCode.Count > 0) ltActTimer.Start();
            lblLtAct.Text = sent + " activators running" + (ltActCode.Count > 0 ? " (" + ltActCode.Count + " code toggles: keep MIYABI open)." : ".");
        }

        private async Task LtActStopAsync()
        {
            ltActTimer.Stop();
            foreach (uint a in ltActFrozen)
            {
                try { await SendCommandWithRetryAsync("UNFREEZE " + a.ToString("X8"), 5000, null, 1); } catch { }
            }
            ltActFrozen.Clear();
            foreach (LtCodeToggle t in ltActCode)
            {
                if (!t.On) continue;
                try { await AtWrite32Async(t.Address, t.Original); } catch (Exception ex) { Log("Could not write back " + t.Address.ToString("X8") + ": " + ex.Message); }
            }
            ltActCode.Clear();
            lblLtAct.Text = "Nothing running.";
        }

        private async Task LtActTickAsync()
        {
            if (ltActBusy || !memoryConnected || ltActCode.Count == 0) return;
            ltActBusy = true;
            try
            {
                uint held = LtParseButtonsReply(await LtCmdAsync("BUTTONS"));
                foreach (LtCodeToggle t in ltActCode)
                {
                    bool now = (held & t.Mask) == t.Mask;
                    bool want = t.On;
                    if (t.Toggle) { if (now && !t.WasHeld) want = !t.On; }
                    else want = now;
                    t.WasHeld = now;
                    if (want == t.On) continue;
                    await AtWrite32Async(t.Address, want ? t.Value : t.Original);
                    t.On = want;
                    lblLtAct.Text = "\"" + t.Name + "\" " + (want ? "ON" : "off");
                }
            }
            catch (Exception ex)
            {
                ltActTimer.Stop();
                lblLtAct.Text = "Code toggles stopped: " + ex.Message;
            }
            finally { ltActBusy = false; }
        }

        // ================================================================== 4. Positions

        private TextBox txtLtPosAddr, txtLtPosStep;
        private Label lblLtPosNow;
        private CheckBox chkLtPosLive, chkLtPosHold;
        private readonly TextBox[] txtLtPosName = new TextBox[6];
        private readonly Label[] lblLtPosSlot = new Label[6];
        private System.Windows.Forms.Timer ltPosTimer;
        private bool ltPosBusy;

        private sealed class LtPosFile
        {
            public string Address { get; set; } = "";
            public string Step { get; set; } = "1.0";
            public List<string> Names { get; set; } = new List<string>();
            public List<string> Values { get; set; } = new List<string>();   // "XXXXXXXX YYYYYYYY ZZZZZZZZ"
        }

        private string LtPosPath { get { return Path.Combine(AtDataDir, "Positions.json"); } }

        private TabPage LtBuildPositionPage()
        {
            var page = new TabPage("Positions");
            var stack = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(6) };

            var row1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row1.Controls.Add(NewLabel("Position X address:"));
            txtLtPosAddr = new TextBox { Width = 170, Font = new Font("Consolas", 10f) };
            Tip(txtLtPosAddr, "The address of your X position (Y = +4, Z = +8). 8 hex digits or a pointer like [10B8CA20]+58.");
            row1.Controls.Add(txtLtPosAddr);
            chkLtPosLive = new CheckBox { Text = "Live", AutoSize = true, Padding = new Padding(8, 6, 4, 0) };
            Tip(chkLtPosLive, "Shows X / Y / Z 4 times per second.");
            chkLtPosLive.CheckedChanged += delegate { if (chkLtPosLive.Checked) ltPosTimer.Start(); else ltPosTimer.Stop(); };
            row1.Controls.Add(chkLtPosLive);
            chkLtPosHold = new CheckBox { Text = "Hold for half a second when loading", Checked = true, AutoSize = true, Padding = new Padding(8, 6, 4, 0) };
            Tip(chkLtPosHold, "Some games put you back right away. This keeps writing the position for 0.5 s (needs MiniGeckou v5 or v6).");
            row1.Controls.Add(chkLtPosHold);
            stack.Controls.Add(row1);

            lblLtPosNow = new Label { AutoSize = true, Font = new Font("Consolas", 11f, FontStyle.Bold), Padding = new Padding(4, 6, 4, 6), Text = "X: -   Y: -   Z: -" };
            stack.Controls.Add(lblLtPosNow);

            var row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row2.Controls.Add(NewLabel("Nudge step:"));
            txtLtPosStep = new TextBox { Width = 60, Text = "1.0" };
            Tip(txtLtPosStep, "How far one nudge click moves you. Small steps (0.5 - 2) let you go through walls.");
            row2.Controls.Add(txtLtPosStep);
            string[] axes = { "X", "Y", "Z" };
            for (int k = 0; k < 3; k++)
            {
                int axis = k;
                AddButton(row2, axes[k] + " -", 45, async delegate { await RunSafeAsync(delegate { return LtPosNudgeAsync(axis, -1); }); }, "Moves you a step on " + axes[k] + ".");
                AddButton(row2, axes[k] + " +", 45, async delegate { await RunSafeAsync(delegate { return LtPosNudgeAsync(axis, 1); }); }, "Moves you a step on " + axes[k] + ".");
            }
            stack.Controls.Add(row2);

            for (int s = 0; s < 6; s++)
            {
                int slot = s;
                var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
                row.Controls.Add(NewLabel("Slot " + (s + 1) + ":"));
                txtLtPosName[s] = new TextBox { Width = 140, Text = "" };
                Tip(txtLtPosName[s], "A name for this spot, like \"roof\" or \"safe house\".");
                txtLtPosName[s].Leave += delegate { LtPosSave(); };
                row.Controls.Add(txtLtPosName[s]);
                AddButton(row, "Save here", 80, async delegate { await RunSafeAsync(delegate { return LtPosSaveSlotAsync(slot); }); }, "Stores where you stand now.");
                AddButton(row, "Teleport", 75, async delegate { await RunSafeAsync(delegate { return LtPosLoadSlotAsync(slot); }); }, "Puts you back at this spot.");
                lblLtPosSlot[s] = NewLabel("(empty)");
                lblLtPosSlot[s].Font = new Font("Consolas", 9.5f);
                row.Controls.Add(lblLtPosSlot[s]);
                stack.Controls.Add(row);
            }

            stack.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(900, 0),
                Padding = new Padding(4, 10, 4, 0),
                Text = "Finding your position: in the Finder/Search tab search a float in your area of memory, walk up stairs -> \"bigger\", walk down -> \"smaller\", " +
                       "repeat until few are left. The one that moves you when you change it is your height (Z or Y). X is usually 4 or 8 bytes before it. " +
                       "Positions often move every game start: make a pointer for it in the Pointers tab and use that here."
            });

            page.Controls.Add(stack);
            ltPosTimer = new System.Windows.Forms.Timer { Interval = 250 };
            ltPosTimer.Tick += async delegate { await LtPosRefreshAsync(); };
            LtPosLoad();
            return page;
        }

        private uint[] ltPosSlots = new uint[18];
        private bool[] ltPosHas = new bool[6];

        private void LtPosLoad()
        {
            try
            {
                if (!File.Exists(LtPosPath)) return;
                var f = JsonSerializer.Deserialize<LtPosFile>(File.ReadAllText(LtPosPath));
                if (f == null) return;
                txtLtPosAddr.Text = f.Address ?? "";
                txtLtPosStep.Text = string.IsNullOrEmpty(f.Step) ? "1.0" : f.Step;
                for (int s = 0; s < 6; s++)
                {
                    if (s < f.Names.Count) txtLtPosName[s].Text = f.Names[s];
                    if (s < f.Values.Count && !string.IsNullOrWhiteSpace(f.Values[s]))
                    {
                        string[] p = f.Values[s].Split(' ');
                        if (p.Length == 3 && p.All(IsEightHex))
                        {
                            for (int k = 0; k < 3; k++) ltPosSlots[s * 3 + k] = ParseHexUInt(p[k]);
                            ltPosHas[s] = true;
                            LtPosShowSlot(s);
                        }
                    }
                }
            }
            catch (Exception ex) { Log("Could not load Positions.json: " + ex.Message); }
        }

        private void LtPosSave()
        {
            try
            {
                var f = new LtPosFile { Address = txtLtPosAddr.Text.Trim(), Step = txtLtPosStep.Text.Trim() };
                for (int s = 0; s < 6; s++)
                {
                    f.Names.Add(txtLtPosName[s].Text);
                    f.Values.Add(ltPosHas[s] ? ltPosSlots[s * 3].ToString("X8") + " " + ltPosSlots[s * 3 + 1].ToString("X8") + " " + ltPosSlots[s * 3 + 2].ToString("X8") : "");
                }
                Directory.CreateDirectory(AtDataDir);
                File.WriteAllText(LtPosPath, JsonSerializer.Serialize(f, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log("Could not save Positions.json: " + ex.Message); }
        }

        private void LtPosShowSlot(int s)
        {
            lblLtPosSlot[s].Text = ltPosHas[s]
                ? "X " + LtFloatText(ltPosSlots[s * 3]) + "  Y " + LtFloatText(ltPosSlots[s * 3 + 1]) + "  Z " + LtFloatText(ltPosSlots[s * 3 + 2])
                : "(empty)";
        }

        private async Task<uint[]> LtPosReadAsync(uint addr)
        {
            var v = new uint[3];
            for (int k = 0; k < 3; k++) v[k] = await AtRead32Async(addr + (uint)(k * 4));
            return v;
        }

        private async Task LtPosWriteAsync(uint addr, uint[] v)
        {
            for (int k = 0; k < 3; k++) await AtWrite32Async(addr + (uint)(k * 4), v[k]);
            if (!chkLtPosHold.Checked) return;
            // Keep it there for half a second, then let go.
            bool froze = true;
            for (int k = 0; k < 3; k++)
            {
                try { await LtCmdAsync("FREEZE " + (addr + (uint)(k * 4)).ToString("X8") + " " + v[k].ToString("X8") + " 32"); }
                catch { froze = false; }
            }
            if (!froze) return;
            await Task.Delay(500);
            for (int k = 0; k < 3; k++)
            {
                try { await SendCommandWithRetryAsync("UNFREEZE " + (addr + (uint)(k * 4)).ToString("X8"), 5000, null, 1); } catch { }
            }
        }

        private async Task LtPosSaveSlotAsync(int s)
        {
            uint addr = await LtResolveAsync(txtLtPosAddr.Text);
            uint[] v = await LtPosReadAsync(addr);
            for (int k = 0; k < 3; k++) ltPosSlots[s * 3 + k] = v[k];
            ltPosHas[s] = true;
            LtPosShowSlot(s);
            LtPosSave();
            Log("Position slot " + (s + 1) + " saved: " + lblLtPosSlot[s].Text);
        }

        private async Task LtPosLoadSlotAsync(int s)
        {
            if (!ltPosHas[s]) throw new InvalidOperationException("Slot " + (s + 1) + " is empty. Click \"Save here\" first.");
            uint addr = await LtResolveAsync(txtLtPosAddr.Text);
            await LtPosWriteAsync(addr, new[] { ltPosSlots[s * 3], ltPosSlots[s * 3 + 1], ltPosSlots[s * 3 + 2] });
            Log("Teleported to slot " + (s + 1) + ".");
        }

        private async Task LtPosNudgeAsync(int axis, int dir)
        {
            uint addr = await LtResolveAsync(txtLtPosAddr.Text);
            float step = LtParseFloat(txtLtPosStep.Text, 1f);
            uint[] v = await LtPosReadAsync(addr);
            v[axis] = LtBits(LtF(v[axis]) + dir * step);
            await LtPosWriteAsync(addr, v);
            LtPosSave();
        }

        private async Task LtPosRefreshAsync()
        {
            if (ltPosBusy || !memoryConnected) return;
            ltPosBusy = true;
            try
            {
                uint addr = await LtResolveAsync(txtLtPosAddr.Text);
                uint[] v = await LtPosReadAsync(addr);
                lblLtPosNow.Text = "X: " + LtFloatText(v[0]) + "   Y: " + LtFloatText(v[1]) + "   Z: " + LtFloatText(v[2]);
            }
            catch (Exception ex)
            {
                lblLtPosNow.Text = "Can't read: " + ex.Message;
            }
            finally { ltPosBusy = false; }
        }

        // ================================================================== 5. Memory Viewer

        private TextBox txtLtViewAddr;
        private ComboBox cmbLtViewMode;
        private NumericUpDown numLtViewRows;
        private CheckBox chkLtViewLive;
        private DataGridView gridLtView;
        private System.Windows.Forms.Timer ltViewTimer;
        private bool ltViewBusy;
        private uint ltViewStart;
        private byte[] ltViewBytes = new byte[0];

        private TabPage LtBuildViewerPage()
        {
            var page = new TabPage("Memory Viewer");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            bar.Controls.Add(NewLabel("Address:"));
            txtLtViewAddr = new TextBox { Width = 150, Font = new Font("Consolas", 10f), Text = "10000000" };
            Tip(txtLtViewAddr, "Where to look. 8 hex digits or a pointer like [10B8CA20]+58. Press Enter to go.");
            txtLtViewAddr.KeyDown += async delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await RunSafeAsync(LtViewGoAsync); } };
            bar.Controls.Add(txtLtViewAddr);
            AddButton(bar, "Go", 40, async delegate { await RunSafeAsync(LtViewGoAsync); }, "Reads memory at the address.");
            AddButton(bar, "▲", 30, async delegate { await RunSafeAsync(delegate { return LtViewMoveAsync(-1); }); }, "One page up.");
            AddButton(bar, "▼", 30, async delegate { await RunSafeAsync(delegate { return LtViewMoveAsync(1); }); }, "One page down.");
            bar.Controls.Add(NewLabel("Show as:"));
            cmbLtViewMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
            cmbLtViewMode.Items.AddRange(new object[] { "Hex + Float", "Float", "Hex", "Whole number" });
            cmbLtViewMode.SelectedIndex = 0;
            cmbLtViewMode.SelectedIndexChanged += delegate { LtViewFill(); };
            Tip(cmbLtViewMode, "Float shows 1.0 instead of 3F800000.");
            bar.Controls.Add(cmbLtViewMode);
            bar.Controls.Add(NewLabel("Rows:"));
            numLtViewRows = new NumericUpDown { Minimum = 4, Maximum = 256, Value = 32, Width = 60 };
            bar.Controls.Add(numLtViewRows);
            chkLtViewLive = new CheckBox { Text = "Live", AutoSize = true, Padding = new Padding(8, 6, 4, 0) };
            Tip(chkLtViewLive, "Reads again twice per second. Changed values turn orange.");
            chkLtViewLive.CheckedChanged += delegate { if (chkLtViewLive.Checked) ltViewTimer.Start(); else ltViewTimer.Stop(); };
            bar.Controls.Add(chkLtViewLive);
            bar.Controls.Add(NewLabel("Double-click a value to change it (hex, 1.5 or #99)."));

            gridLtView = NewGrid();
            gridLtView.MultiSelect = false;
            gridLtView.SelectionMode = DataGridViewSelectionMode.CellSelect;
            gridLtView.Font = new Font("Consolas", 10f);
            AddGridColumn(gridLtView, "Addr", "Address");
            AddGridColumn(gridLtView, "W0", "+0");
            AddGridColumn(gridLtView, "W1", "+4");
            AddGridColumn(gridLtView, "W2", "+8");
            AddGridColumn(gridLtView, "W3", "+C");
            AddGridColumn(gridLtView, "Text", "Text");
            gridLtView.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e) { await RunSafeAsync(delegate { return LtViewEditAsync(e.RowIndex, e.ColumnIndex); }); };

            page.Controls.Add(gridLtView);
            page.Controls.Add(bar);
            ltViewTimer = new System.Windows.Forms.Timer { Interval = 500 };
            ltViewTimer.Tick += async delegate { await LtViewReadAsync(false); };
            return page;
        }

        private async Task LtViewGoAsync()
        {
            uint exact = await LtResolveAsync(txtLtViewAddr.Text);
            ltViewStart = exact & ~0xFu;
            ltViewBytes = new byte[0];
            await LtViewReadAsync(true);
            // v18.3: select the exact cell of the address you typed
            try
            {
                int col = (int)((exact & 0xF) / 4);
                if (gridLtView.Rows.Count > 0) gridLtView.CurrentCell = gridLtView.Rows[0].Cells["W" + col];
            }
            catch { }
        }

        private async Task LtViewMoveAsync(int dir)
        {
            if (ltViewStart == 0) ltViewStart = (await LtResolveAsync(txtLtViewAddr.Text)) & ~0xFu;
            uint page = (uint)numLtViewRows.Value * 16;
            ltViewStart = dir < 0 ? ltViewStart - page : ltViewStart + page;
            txtLtViewAddr.Text = ltViewStart.ToString("X8");
            ltViewBytes = new byte[0];
            await LtViewReadAsync(true);
        }

        private byte[] ltViewOld = new byte[0];

        private async Task LtViewReadAsync(bool throwErrors)
        {
            if (ltViewBusy || !memoryConnected || ltViewStart == 0) return;
            ltViewBusy = true;
            try
            {
                uint len = (uint)numLtViewRows.Value * 16;
                DumpReply r = await DumpBytesStreamAsync(ltViewStart, len, 5000);
                if (r == null || r.Bytes == null || r.Bytes.Length < len) throw new InvalidOperationException("Can't read " + ltViewStart.ToString("X8") + (r != null && r.Error != null ? ": " + r.Error : ""));
                ltViewOld = ltViewBytes.Length == r.Bytes.Length ? ltViewBytes : new byte[0];
                ltViewBytes = r.Bytes;
                LtViewFill();
            }
            catch (Exception ex)
            {
                if (throwErrors) throw;
                chkLtViewLive.Checked = false;
                Log("Memory Viewer stopped: " + ex.Message);
            }
            finally { ltViewBusy = false; }
        }

        private static uint LtWordAt(byte[] b, int i)
        {
            return (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);
        }

        private void LtViewFill()
        {
            if (gridLtView == null) return;
            int rows = ltViewBytes.Length / 16;
            if (gridLtView.Rows.Count != rows) { gridLtView.Rows.Clear(); if (rows > 0) gridLtView.Rows.Add(rows); }
            int mode = cmbLtViewMode.SelectedIndex;
            Color changed = Color.FromArgb(255, 140, 0);
            for (int r = 0; r < rows; r++)
            {
                DataGridViewRow row = gridLtView.Rows[r];
                row.Cells["Addr"].Value = (ltViewStart + (uint)(r * 16)).ToString("X8");
                var text = new StringBuilder();
                for (int k = 0; k < 4; k++)
                {
                    int i = r * 16 + k * 4;
                    uint w = LtWordAt(ltViewBytes, i);
                    string s;
                    if (mode == 1) s = LtFloatText(w);
                    else if (mode == 2) s = w.ToString("X8");
                    else if (mode == 3) s = unchecked((int)w).ToString(CultureInfo.InvariantCulture);
                    else
                    {
                        float f = LtF(w);
                        float a = Math.Abs(f);
                        bool looksFloat = !float.IsNaN(f) && !float.IsInfinity(f) && (w == 0 || (a >= 0.0001f && a < 1000000f));
                        s = w.ToString("X8") + (looksFloat && w != 0 ? "  (" + LtFloatText(w) + ")" : "");
                    }
                    DataGridViewCell cell = row.Cells["W" + k];
                    cell.Value = s;
                    bool diff = ltViewOld.Length == ltViewBytes.Length && LtWordAt(ltViewOld, i) != w;
                    cell.Style.ForeColor = diff ? changed : Color.Empty;
                    for (int j = 0; j < 4; j++)
                    {
                        byte c = ltViewBytes[i + j];
                        text.Append(c >= 32 && c < 127 ? (char)c : '.');
                    }
                }
                row.Cells["Text"].Value = text.ToString();
            }
        }

        private async Task LtViewEditAsync(int rowIndex, int colIndex)
        {
            if (rowIndex < 0 || colIndex < 0) return;
            string col = gridLtView.Columns[colIndex].Name;
            if (!col.StartsWith("W")) return;
            int k = col[1] - '0';
            uint addr = ltViewStart + (uint)(rowIndex * 16 + k * 4);
            uint old = LtWordAt(ltViewBytes, rowIndex * 16 + k * 4);
            string input = LtPrompt("Change " + addr.ToString("X8"),
                "Now: " + old.ToString("X8") + "  (float " + LtFloatText(old) + ", whole " + unchecked((int)old) + ")\r\nNew value: hex (3F800000), float with a dot (1.0) or whole number (#99):",
                cmbLtViewMode.SelectedIndex == 1 ? LtFloatText(old) : old.ToString("X8"));
            if (input == null) return;
            uint value = LtParseValue(input);
            await AtWrite32Async(addr, value);
            Log("Memory Viewer: wrote " + value.ToString("X8") + " to " + addr.ToString("X8") + " (was " + old.ToString("X8") + ")");
            await LtViewReadAsync(true);
        }

        private string LtPrompt(string title, string text, string value)
        {
            using (var f = new Form { Text = title, Width = 460, Height = 190, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false })
            {
                var lbl = new Label { Left = 10, Top = 10, Width = 425, Height = 50, Text = text };
                var box = new TextBox { Left = 10, Top = 65, Width = 425, Text = value, Font = new Font("Consolas", 10f) };
                var ok = new Button { Text = "Write", Left = 275, Width = 75, Top = 100, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", Left = 360, Width = 75, Top = 100, DialogResult = DialogResult.Cancel };
                f.Controls.Add(lbl); f.Controls.Add(box); f.Controls.Add(ok); f.Controls.Add(cancel);
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
            }
        }
    }
}
