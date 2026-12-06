using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // Round 5 - "My Codes" tab: turn finds into codes that Mambo applies while you play.
    //  Per code: on/off, group, value (float/hex/whole), Keep (rewrite) or Once, condition
    //  ("10522E84 == 7.6", "106ADA98 != 0"), random range, re-roll every X s, delay after start.
    //  Groups work as profiles ("big karts + high camera"). Auto-start on connect, export/import, overlay.
    public sealed partial class Form1
    {
        public sealed class McItem
        {
            public bool Enabled { get; set; }
            public string Name { get; set; } = "";
            public string Group { get; set; } = "";
            public string Address { get; set; } = "";
            public string Value { get; set; } = "";
            public string Type { get; set; } = "Float";   // Float, Hex, Int
            public string Mode { get; set; } = "Keep";    // Keep, Once
            public string Condition { get; set; } = "";
            public string Random { get; set; } = "";      // e.g. 0.5-3
            public int Every { get; set; }                // seconds between random rolls (0 = once per start)
            public int Delay { get; set; }                // seconds after the codes start
            public string Note { get; set; } = "";
        }

        private sealed class McRuntime
        {
            public bool Applied;
            public uint RandomRaw;
            public DateTime RandomAt = DateTime.MinValue;
        }

        private readonly List<McItem> mcItems = new List<McItem>();
        private readonly Dictionary<McItem, McRuntime> mcRun = new Dictionary<McItem, McRuntime>();
        private readonly Random mcRandom = new Random();
        private DataGridView gridMc;
        private CheckBox chkMcActive;
        private ComboBox cmbMcGroup;
        private Label lblMcStatus;
        private System.Windows.Forms.Timer mcTimer;
        private bool mcBusy;
        private DateTime mcStartedAt;
        private TabPage pageMc;
        private Form mcOverlay;
        private Label lblMcOverlay;

        private string McPath { get { return Path.Combine(AtDataDir, "MyCodes.json"); } }

        private TabPage McBuildTab()
        {
            pageMc = new TabPage("My Codes");
            var bar1 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 4, 4, 0) };
            chkMcActive = new CheckBox { Text = "Codes active", AutoSize = true, Padding = new Padding(4, 6, 8, 0), Font = new Font(Font, FontStyle.Bold) };
            Tip(chkMcActive, "While on, MIYABI applies every enabled code (checked twice a second). Restore All / F12 switches it off.");
            chkMcActive.CheckedChanged += delegate
            {
                mcTimer.Enabled = chkMcActive.Checked;
                if (chkMcActive.Checked) { mcStartedAt = DateTime.Now; mcRun.Clear(); }
                lblMcStatus.Text = chkMcActive.Checked ? "Applying codes..." : "Stopped. Use Restore All (F12) to put the original values back.";
                McUpdateOverlay();
            };
            bar1.Controls.Add(chkMcActive);
            AddButton(bar1, "Add Current Test Value", 165, McAddCurrent, "Makes a code from the Address Tester's address and test value.");
            AddButton(bar1, "Add Empty Code", 110, delegate
            {
                mcItems.Add(new McItem { Address = "", Value = "", Type = "Int", Mode = "Keep", Name = "New code" });
                McSave(); McRefresh();
                Log("My Codes: added an empty code. Type an address (or a pointer like [10B8CA20]+58), a value and a type.");
            }, "Adds an empty row you fill in yourself (address or pointer, value, type).");
            AddButton(bar1, "Add From Selected Notes", 170, McAddFromNotes, "Makes codes from the selected rows in My Notes (uses their tested value).");
            AddButton(bar1, "Remove Selected", 120, delegate
            {
                foreach (int i in gridMc.SelectedRows.Cast<DataGridViewRow>().Select(delegate (DataGridViewRow r) { return r.Index; }).OrderByDescending(delegate (int k) { return k; }).ToList())
                    if (i < mcItems.Count) mcItems.RemoveAt(i);
                McSave(); McRefresh();
            }, "Removes the selected codes.");
            AddButton(bar1, "Export...", 75, McExport, "Saves the codes to a file you can share or keep.");
            AddButton(bar1, "Import...", 75, McImport, "Adds codes from a file.");
            AddButton(bar1, "Overlay", 70, McToggleOverlay, "A small always-on-top window that shows which codes are on.");

            var bar2 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 0, 4, 0) };
            bar2.Controls.Add(NewLabel("Group / profile:"));
            cmbMcGroup = new ComboBox { Width = 160 };
            bar2.Controls.Add(cmbMcGroup);
            AddButton(bar2, "Use Only This Group", 145, delegate
            {
                string g = cmbMcGroup.Text.Trim();
                foreach (McItem c in mcItems) c.Enabled = string.Equals(c.Group, g, StringComparison.OrdinalIgnoreCase);
                McSave(); McRefresh();
                Log("My Codes: only group '" + g + "' is on.");
            }, "Turns on every code in this group and turns all others off (one-click profiles).");
            AddButton(bar2, "All On", 60, delegate { foreach (McItem c in mcItems) c.Enabled = true; McSave(); McRefresh(); }, "Turns every code on.");
            AddButton(bar2, "All Off", 60, delegate { foreach (McItem c in mcItems) c.Enabled = false; McSave(); McRefresh(); }, "Turns every code off.");
            lblMcStatus = NewLabel("Stopped.");
            bar2.Controls.Add(lblMcStatus);

            var help = new Label
            {
                Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 2, 4, 0),
                Text = "Address can be a pointer: [10B8CA20]+58 (followed every time, works in every session). Condition examples: 106ADA98 == 3   10522E84 != 0   1068E9EC > 2.5.   " +
                       "Random: 0.5-3 picks a new value every 'Every' seconds (0 = once per start). Delay: seconds to wait after 'Codes active'."
            };

            gridMc = NewGrid();
            gridMc.ReadOnly = false;
            gridMc.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Enabled", HeaderText = "On", FillWeight = 25 });
            foreach (var c in new[] { new[] { "Name", "Name" }, new[] { "Group", "Group" }, new[] { "Address", "Address" }, new[] { "Value", "Value" },
                                      new[] { "Type", "Float/Hex/Int" }, new[] { "Mode", "Keep/Once" }, new[] { "Condition", "Only when" },
                                      new[] { "Random", "Random range" }, new[] { "Every", "Every (s)" }, new[] { "Delay", "Delay (s)" }, new[] { "Note", "Note" } })
                AddGridColumn(gridMc, c[0], c[1]);
            gridMc.Columns["Condition"].FillWeight = 140;
            gridMc.CurrentCellDirtyStateChanged += delegate { if (gridMc.IsCurrentCellDirty) gridMc.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            gridMc.CellValueChanged += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= mcItems.Count || mcRefreshing) return;
                McItem it = mcItems[e.RowIndex];
                object v = gridMc.Rows[e.RowIndex].Cells[e.ColumnIndex].Value;
                string t = (Convert.ToString(v) ?? "").Trim();
                int n;
                switch (gridMc.Columns[e.ColumnIndex].Name)
                {
                    case "Enabled": it.Enabled = v is bool && (bool)v; break;
                    case "Name": it.Name = t; break;
                    case "Group": it.Group = t; McRefreshGroups(); break;
                    case "Address":
                        if (IsEightHex(CleanHex(t))) it.Address = CleanHex(t);
                        else { uint pb; List<long> po; if (PtrTryParse(t, out pb, out po)) it.Address = PtrFormat(pb, po); else Log("My Codes: address must be 8 hex digits or a pointer like [10B8CA20]+58."); }
                        break;
                    case "Value": it.Value = t; break;
                    case "Type": it.Type = t.StartsWith("h", StringComparison.OrdinalIgnoreCase) ? "Hex" : t.StartsWith("i", StringComparison.OrdinalIgnoreCase) ? "Int" : "Float"; break;
                    case "Mode": it.Mode = t.StartsWith("o", StringComparison.OrdinalIgnoreCase) ? "Once" : "Keep"; break;
                    case "Condition": it.Condition = t; break;
                    case "Random": it.Random = t; break;
                    case "Every": it.Every = int.TryParse(t, out n) ? Math.Max(0, n) : 0; break;
                    case "Delay": it.Delay = int.TryParse(t, out n) ? Math.Max(0, n) : 0; break;
                    case "Note": it.Note = t; break;
                }
                mcRun.Remove(it);
                McSave();
                McUpdateOverlay();
            };
            AtAddExportButtons(bar1, gridMc, "MyCodes");

            pageMc.Controls.Add(gridMc);
            pageMc.Controls.Add(help);
            pageMc.Controls.Add(bar2);
            pageMc.Controls.Add(bar1);

            mcTimer = new System.Windows.Forms.Timer { Interval = 500 };
            mcTimer.Tick += async delegate { await McTickAsync(); };
            McLoad();
            return pageMc;
        }

        private bool mcRefreshing;

        // ------------------------------------------------------------------ storage

        private void McLoad()
        {
            mcItems.Clear();
            try
            {
                if (File.Exists(McPath))
                {
                    var l = JsonSerializer.Deserialize<List<McItem>>(File.ReadAllText(McPath));
                    if (l != null) mcItems.AddRange(l);
                }
            }
            catch (Exception ex) { DebugWrite("MY CODES LOAD", ex.ToString()); }
            McRefresh();
        }

        private void McSave() { AtSaveJson(McPath, mcItems); }

        private void McRefresh()
        {
            if (gridMc == null) return;
            mcRefreshing = true;
            try
            {
                gridMc.Rows.Clear();
                foreach (McItem c in mcItems)
                    gridMc.Rows.Add(c.Enabled, c.Name, c.Group, c.Address, c.Value, c.Type, c.Mode, c.Condition, c.Random, c.Every, c.Delay, c.Note);
            }
            finally { mcRefreshing = false; }
            McRefreshGroups();
            McUpdateOverlay();
        }

        private void McRefreshGroups()
        {
            if (cmbMcGroup == null) return;
            string current = cmbMcGroup.Text;
            cmbMcGroup.Items.Clear();
            foreach (string g in mcItems.Select(delegate (McItem c) { return c.Group; }).Where(delegate (string g) { return g.Length > 0; }).Distinct(StringComparer.OrdinalIgnoreCase))
                cmbMcGroup.Items.Add(g);
            cmbMcGroup.Text = current;
        }

        // ------------------------------------------------------------------ adding

        private void McAddCurrent()
        {
            string a = CleanHex(txtAtAddress.Text);
            if (!IsEightHex(a)) { Log("My Codes: put an address in the Address Tester first."); return; }
            string mode = Convert.ToString(cmbAtMode.SelectedItem) == "Float" ? "Float" : "Hex";
            string name = CodeLabelFor(ParseHexUInt(a)) ?? "";
            mcItems.Add(new McItem { Address = a, Value = txtAtValue.Text.Trim(), Type = mode, Name = name });
            McSave(); McRefresh();
            Log("My Codes: added " + a + " = " + txtAtValue.Text.Trim() + ". Tick 'On' and 'Codes active' to use it.");
        }

        private void McAddFromNotes()
        {
            int n = 0;
            foreach (DataGridViewRow r in gridAtNotes.SelectedRows.Cast<DataGridViewRow>().OrderBy(delegate (DataGridViewRow x) { return x.Index; }))
            {
                if (!(r.Tag is int) || (int)r.Tag >= atNotes.Count) continue;
                AtNote note = atNotes[(int)r.Tag];
                string tested = (note.Tested ?? "").Trim();
                string hex = tested.Length >= 8 ? tested.Substring(0, 8) : "";
                if (!IsEightHex(note.Address ?? "") || !IsEightHex(hex)) continue;
                mcItems.Add(new McItem { Address = note.Address, Value = hex, Type = "Hex", Name = (note.Note ?? "").Length > 40 ? note.Note.Substring(0, 40) : note.Note ?? "" });
                n++;
            }
            McSave(); McRefresh();
            Log("My Codes: added " + n + " codes from notes." + (n == 0 ? " Select note rows that have a tested value." : ""));
        }

        private void McExport()
        {
            using (var d = new SaveFileDialog { Filter = "MIYABI codes (*.json)|*.json", FileName = "MyCodes_" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(d.FileName, JsonSerializer.Serialize(mcItems, new JsonSerializerOptions { WriteIndented = true }));
                Log("My Codes: exported " + mcItems.Count + " codes to " + d.FileName);
            }
        }

        private void McImport()
        {
            using (var d = new OpenFileDialog { Filter = "MIYABI codes (*.json)|*.json|All files (*.*)|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var l = JsonSerializer.Deserialize<List<McItem>>(File.ReadAllText(d.FileName));
                if (l == null) return;
                foreach (McItem c in l) c.Enabled = false;
                mcItems.AddRange(l);
                McSave(); McRefresh();
                Log("My Codes: imported " + l.Count + " codes (all off until you tick them).");
            }
        }

        // ------------------------------------------------------------------ engine

        private bool McParse(string text, string type, out uint raw)
        {
            raw = 0;
            string t = (text ?? "").Trim();
            if (t.Length == 0) return false;
            if (type == "Hex") { t = CleanHex(t); if (!IsHexString(t) || t.Length > 8) return false; raw = ParseHexUInt(t.PadLeft(8, '0')); return true; }
            if (type == "Int") { int i; if (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return false; raw = unchecked((uint)i); return true; }
            float f;
            if (!float.TryParse(t.Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) return false;
            raw = ParseHexUInt(FloatToHex(f));
            return true;
        }

        // "ADDRESS op VALUE" -> address; value compared as float when it has a dot, else as whole number or hex.
        private static bool McParseCondition(string cond, out uint address, out string op, out string value)
        {
            address = 0; op = ""; value = "";
            string c = (cond ?? "").Trim();
            if (c.Length == 0) return false;
            foreach (string o in new[] { "==", "!=", ">=", "<=", ">", "<", "=" })
            {
                int i = c.IndexOf(o, StringComparison.Ordinal);
                if (i <= 0) continue;
                string a = CleanHex(c.Substring(0, i).Trim());
                if (!IsEightHex(a)) return false;
                address = ParseHexUInt(a);
                op = o == "=" ? "==" : o;
                value = c.Substring(i + o.Length).Trim();
                return value.Length > 0;
            }
            return false;
        }

        private static bool McConditionTrue(uint current, string op, string value)
        {
            double a, b;
            string v = value.Replace(",", ".");
            if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                uint h; if (!uint.TryParse(v.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h)) return false;
                a = current; b = h;
            }
            else if (v.Contains("."))
            {
                if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out b)) return false;
                a = UIntToFloat(current);
            }
            else
            {
                long l; if (!long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return false;
                a = unchecked((int)current); b = l;
            }
            switch (op)
            {
                case "==": return Math.Abs(a - b) < 1e-5;
                case "!=": return Math.Abs(a - b) >= 1e-5;
                case ">": return a > b;
                case "<": return a < b;
                case ">=": return a >= b;
                case "<=": return a <= b;
            }
            return false;
        }

        private bool McTarget(McItem c, McRuntime rt, out uint raw)
        {
            raw = 0;
            string r = (c.Random ?? "").Trim();
            int dash = r.Length > 1 ? r.IndexOf('-', 1) : -1;
            if (dash > 0)
            {
                float lo, hi;
                if (float.TryParse(r.Substring(0, dash).Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out lo) &&
                    float.TryParse(r.Substring(dash + 1).Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out hi))
                {
                    bool reroll = rt.RandomAt == DateTime.MinValue || (c.Every > 0 && (DateTime.Now - rt.RandomAt).TotalSeconds >= c.Every);
                    if (reroll)
                    {
                        float v = Math.Min(lo, hi) + (float)mcRandom.NextDouble() * Math.Abs(hi - lo);
                        rt.RandomRaw = c.Type == "Float" ? ParseHexUInt(FloatToHex(v)) : unchecked((uint)(int)Math.Round(v));
                        rt.RandomAt = DateTime.Now;
                    }
                    raw = rt.RandomRaw;
                    return true;
                }
            }
            return McParse(c.Value, c.Type, out raw);
        }

        private async Task McTickAsync()
        {
            if (mcBusy || !memoryConnected) return;
            mcBusy = true;
            try
            {
                var enabled = mcItems.Where(delegate (McItem c) { return c.Enabled && McAddressOk(c.Address); }).ToList();
                // Pointer codes: follow the pointer every tick (the target moves between sessions).
                var where = new Dictionary<McItem, uint>();
                int broken = 0;
                foreach (McItem c in enabled)
                {
                    if (IsEightHex(c.Address)) { where[c] = ParseHexUInt(c.Address); continue; }
                    uint? r = await PtrResolveTextAsync(c.Address);
                    if (r.HasValue && (r.Value & 3) == 0) where[c] = r.Value; else broken++;
                }
                enabled = enabled.Where(delegate (McItem c) { return where.ContainsKey(c); }).ToList();
                var reads = new List<uint>();
                foreach (McItem c in enabled)
                {
                    reads.Add(where[c]);
                    uint ca; string op, val;
                    if (McParseCondition(c.Condition, out ca, out op, out val)) reads.Add(ca);
                }
                Dictionary<uint, uint> now = await CodeReadWordsAsync(reads);
                double elapsed = (DateTime.Now - mcStartedAt).TotalSeconds;
                int applied = 0, waiting = 0;
                foreach (McItem c in enabled)
                {
                    McRuntime rt;
                    if (!mcRun.TryGetValue(c, out rt)) { rt = new McRuntime(); mcRun[c] = rt; }
                    if (elapsed < c.Delay) { waiting++; continue; }
                    uint ca; string op, val;
                    if (McParseCondition(c.Condition, out ca, out op, out val))
                    {
                        uint cv;
                        if (!now.TryGetValue(ca, out cv) || !McConditionTrue(cv, op, val)) { rt.Applied = false; waiting++; continue; }
                    }
                    uint target;
                    if (!McTarget(c, rt, out target)) continue;
                    uint address = where[c];
                    uint current;
                    if (!now.TryGetValue(address, out current)) continue;
                    if (c.Mode == "Once" && rt.Applied) continue;
                    if (current != target)
                    {
                        await AtCaptureOriginalAsync(address);
                        await AtWrite32Async(address, target);
                    }
                    rt.Applied = true;
                    applied++;
                }
                lblMcStatus.Text = "Active: " + applied + " applied" + (waiting > 0 ? ", " + waiting + " waiting (delay or condition)" : "") + (broken > 0 ? ", " + broken + " pointer(s) not valid right now" : "") + ".";
                McUpdateOverlay();
            }
            catch (InvalidOperationException ex) when (ex.Message.IndexOf("display rows", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // Only a display problem in another tab; the codes keep running.
                DebugWrite("MY CODES DISPLAY", ex.ToString());
            }
            catch (Exception ex)
            {
                chkMcActive.Checked = false;
                lblMcStatus.Text = "Stopped: " + ex.Message;
            }
            finally
            {
                mcBusy = false;
            }
        }

        private static bool McAddressOk(string a)
        {
            if (IsEightHex(a)) return true;
            uint b; List<long> o;
            return PtrTryParse(a, out b, out o);
        }

        private void McStopEngine(string reason)
        {
            if (chkMcActive != null && chkMcActive.Checked)
            {
                chkMcActive.Checked = false;
                Log("My Codes: stopped (" + reason + ").");
            }
        }

        private void McOnConnected()
        {
            // v18.9: the My Codes tab is gone (its codes were moved into Cheats), so nothing starts here anymore.
        }

        // ------------------------------------------------------------------ overlay

        private void McToggleOverlay()
        {
            if (mcOverlay != null && !mcOverlay.IsDisposed) { mcOverlay.Close(); mcOverlay = null; return; }
            mcOverlay = new Form
            {
                Text = "MIYABI codes", TopMost = true, Width = 260, Height = 220, FormBorderStyle = FormBorderStyle.SizableToolWindow,
                StartPosition = FormStartPosition.Manual, Location = new Point(Right - 280, Top + 80), BackColor = Color.FromArgb(28, 30, 34), ShowInTaskbar = false
            };
            lblMcOverlay = new Label { Dock = DockStyle.Fill, ForeColor = Color.Gainsboro, Font = new Font("Consolas", 9.5f), Padding = new Padding(6) };
            mcOverlay.Controls.Add(lblMcOverlay);
            mcOverlay.FormClosed += delegate { mcOverlay = null; };
            mcOverlay.Show(this);
            McUpdateOverlay();
        }

        private void McUpdateOverlay()
        {
            if (mcOverlay == null || mcOverlay.IsDisposed || lblMcOverlay == null) return;
            var lines = new List<string> { chkMcActive != null && chkMcActive.Checked ? "● CODES ACTIVE" : "○ codes stopped", "" };
            foreach (McItem c in mcItems.Where(delegate (McItem x) { return x.Enabled; }))
                lines.Add("✓ " + (c.Name.Length > 0 ? c.Name : c.Address) + (c.Group.Length > 0 ? "  [" + c.Group + "]" : ""));
            if (lines.Count == 2) lines.Add("(no codes on)");
            lblMcOverlay.Text = string.Join(Environment.NewLine, lines);
        }
    }
}
