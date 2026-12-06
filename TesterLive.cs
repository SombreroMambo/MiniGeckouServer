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
    // Round 2 - live values:
    //  Watch tab: live values, min/max, changes per second, last change time, change alerts,
    //  freeze checkboxes, and a live graph of the selected rows.
    //  Nearby Memory "Live" checkbox: changing values light up.
    //  Address boxes remember recent addresses; addresses can be dragged from tables into boxes.
    public sealed partial class Form1
    {
        public sealed class AwItem
        {
            public string Address { get; set; } = "";
            public string Name { get; set; } = "";
            public string Type { get; set; } = "Float";   // Float, Hex, Int
            public bool Freeze { get; set; }
            public string FreezeValue { get; set; } = "";
            public bool Alert { get; set; }
        }

        private sealed class AwState
        {
            public uint Last;
            public bool HasLast;
            public double Min = double.MaxValue, Max = double.MinValue;
            public DateTime LastChange = DateTime.MinValue;
            public readonly Queue<DateTime> Changes = new Queue<DateTime>();
            public readonly List<double> Samples = new List<double>();
        }

        private sealed class AwGraphPanel : Panel
        {
            public AwGraphPanel() { DoubleBuffered = true; ResizeRedraw = true; }
        }

        private readonly List<AwItem> awItems = new List<AwItem>();
        private readonly Dictionary<string, AwState> awStates = new Dictionary<string, AwState>();
        private DataGridView gridAw;
        private AwGraphPanel panelAwGraph;
        private CheckBox chkAwLive;
        private NumericUpDown numAwMs;
        private Label lblAwStatus;
        private System.Windows.Forms.Timer awTimer;
        private bool awBusy;
        private TabPage pageAw;

        private CheckBox chkAtNearbyLive;
        private System.Windows.Forms.Timer awNearbyTimer;
        private bool awNearbyBusy;
        private readonly Dictionary<int, DateTime> awNearbyChanged = new Dictionary<int, DateTime>();

        private string AwPath { get { return Path.Combine(AtDataDir, "WatchList.json"); } }

        private TabPage AwBuildWatchPage()
        {
            pageAw = new TabPage("Watch");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(bar, "Add Current Address", 145, delegate { AwAdd(CleanHex(txtAtAddress.Text), null); }, "Adds the address from the top of the Address Tester.");
            AddButton(bar, "Remove Selected", 120, delegate
            {
                var rows = gridAw.SelectedRows.Cast<DataGridViewRow>().Select(delegate (DataGridViewRow r) { return r.Index; }).OrderByDescending(delegate (int i) { return i; }).ToList();
                foreach (int i in rows) if (i < awItems.Count) awItems.RemoveAt(i);
                AwSave(); AwRefreshGrid();
            }, "Removes the selected rows.");
            AddButton(bar, "Reset Min/Max", 105, delegate { awStates.Clear(); AwRefreshGrid(); }, "Starts min, max, change counts and the graph fresh.");
            chkAwLive = new CheckBox { Text = "Live", AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
            Tip(chkAwLive, "Reads all watched values again and again, applies freezes and checks alerts.");
            chkAwLive.CheckedChanged += delegate { awTimer.Enabled = chkAwLive.Checked; lblAwStatus.Text = chkAwLive.Checked ? "Live" : "Paused"; };
            bar.Controls.Add(chkAwLive);
            bar.Controls.Add(NewLabel("every"));
            numAwMs = new NumericUpDown { Minimum = 100, Maximum = 5000, Increment = 50, Value = Math.Max(100, Math.Min(5000, atSettings.WatchIntervalMs)), Width = 65 };
            numAwMs.ValueChanged += delegate { atSettings.WatchIntervalMs = (int)numAwMs.Value; awTimer.Interval = atSettings.WatchIntervalMs; AtSaveSettings(); };
            bar.Controls.Add(numAwMs);
            bar.Controls.Add(NewLabel("ms"));
            lblAwStatus = NewLabel("Paused");
            bar.Controls.Add(lblAwStatus);

            gridAw = NewGrid();
            gridAw.ReadOnly = false;
            AddGridColumn(gridAw, "Address", "Address");
            AddGridColumn(gridAw, "Name", "Name (edit)");
            AddGridColumn(gridAw, "Type", "Type (Float/Hex/Int)");
            AddGridColumn(gridAw, "Value", "Value");
            AddGridColumn(gridAw, "Min", "Min");
            AddGridColumn(gridAw, "Max", "Max");
            AddGridColumn(gridAw, "Rate", "Changes/s");
            AddGridColumn(gridAw, "Changed", "Last change");
            gridAw.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Freeze", HeaderText = "Freeze", Width = 55, FillWeight = 40 });
            AddGridColumn(gridAw, "FreezeValue", "Freeze at (edit)");
            gridAw.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Alert", HeaderText = "Alert", Width = 45, FillWeight = 35 });
            foreach (DataGridViewColumn c in gridAw.Columns)
                c.ReadOnly = !(c.Name == "Name" || c.Name == "Type" || c.Name == "Freeze" || c.Name == "FreezeValue" || c.Name == "Alert");
            gridAw.CurrentCellDirtyStateChanged += delegate { if (gridAw.IsCurrentCellDirty) gridAw.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            gridAw.CellValueChanged += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= awItems.Count) return;
                AwItem it = awItems[e.RowIndex];
                object v = gridAw.Rows[e.RowIndex].Cells[e.ColumnIndex].Value;
                switch (gridAw.Columns[e.ColumnIndex].Name)
                {
                    case "Name": it.Name = Convert.ToString(v) ?? ""; break;
                    case "Type":
                        string t = (Convert.ToString(v) ?? "").Trim();
                        it.Type = t.StartsWith("h", StringComparison.OrdinalIgnoreCase) ? "Hex" : t.StartsWith("i", StringComparison.OrdinalIgnoreCase) ? "Int" : "Float";
                        break;
                    case "Freeze":
                        it.Freeze = v is bool && (bool)v;
                        if (it.Freeze && it.FreezeValue.Length == 0)
                        {
                            AwState st;
                            if (awStates.TryGetValue(it.Address, out st) && st.HasLast) it.FreezeValue = AwFormat(st.Last, it.Type);
                            gridAw.Rows[e.RowIndex].Cells["FreezeValue"].Value = it.FreezeValue;
                        }
                        break;
                    case "FreezeValue": it.FreezeValue = (Convert.ToString(v) ?? "").Trim(); break;
                    case "Alert": it.Alert = v is bool && (bool)v; break;
                }
                AwSave();
            };
            gridAw.SelectionChanged += delegate { if (panelAwGraph != null) panelAwGraph.Invalidate(); };
            gridAw.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || !gridAw.Columns[e.ColumnIndex].ReadOnly) return;
                txtAtAddress.Text = Convert.ToString(gridAw.Rows[e.RowIndex].Cells["Address"].Value);
            };
            AtAddExportButtons(bar, gridAw, "WatchList");

            panelAwGraph = new AwGraphPanel { Dock = DockStyle.Bottom, Height = 170, BackColor = Color.FromArgb(24, 26, 30) };
            panelAwGraph.Paint += AwPaintGraph;
            var graphLabel = new Label { Dock = DockStyle.Bottom, Height = 18, Text = "Graph: select up to 3 rows (Ctrl + click). Values are drawn while Live is on." };

            pageAw.Controls.Add(gridAw);
            pageAw.Controls.Add(graphLabel);
            pageAw.Controls.Add(panelAwGraph);
            pageAw.Controls.Add(bar);

            awTimer = new System.Windows.Forms.Timer { Interval = Math.Max(100, atSettings.WatchIntervalMs) };
            awTimer.Tick += async delegate { await AwTickAsync(); };
            AwLoad();
            return pageAw;
        }

        // ------------------------------------------------------------------ list management

        private void AwLoad()
        {
            awItems.Clear();
            try
            {
                if (File.Exists(AwPath))
                {
                    var l = JsonSerializer.Deserialize<List<AwItem>>(File.ReadAllText(AwPath));
                    if (l != null) awItems.AddRange(l);
                }
            }
            catch (Exception ex) { DebugWrite("WATCH LOAD", ex.ToString()); }
            AwRefreshGrid();
        }

        private void AwSave() { AtSaveJson(AwPath, awItems); }

        private void AwAdd(string address, string typeHint)
        {
            if (!IsEightHex(address)) { Log("Watch: not a valid address."); return; }
            if (awItems.Any(delegate (AwItem w) { return w.Address == address; })) { Log("Watch: " + address + " is already watched."); return; }
            string name = CodeLabelFor(ParseHexUInt(address)) ?? "";
            awItems.Add(new AwItem { Address = address, Name = name, Type = typeHint ?? "Float" });
            AwSave();
            AwRefreshGrid();
            Log("Watch: added " + address + ".");
        }

        private void AwAddFromGrid(DataGridView grid, string addressColumn)
        {
            int n = 0;
            foreach (DataGridViewRow r in grid.SelectedRows.Cast<DataGridViewRow>().OrderBy(delegate (DataGridViewRow x) { return x.Index; }))
            {
                string a = CleanHex(Convert.ToString(r.Cells[addressColumn].Value));
                if (!IsEightHex(a) || awItems.Any(delegate (AwItem w) { return w.Address == a; })) continue;
                awItems.Add(new AwItem { Address = a, Name = CodeLabelFor(ParseHexUInt(a)) ?? "" });
                n++;
            }
            AwSave();
            AwRefreshGrid();
            Log("Watch: added " + n + " addresses." + (n == 0 ? " Select rows first." : ""));
        }

        private void AwRefreshGrid()
        {
            if (gridAw == null) return;
            gridAw.Rows.Clear();
            foreach (AwItem it in awItems)
                gridAw.Rows.Add(it.Address, it.Name, it.Type, "", "", "", "", "", it.Freeze, it.FreezeValue, it.Alert);
        }

        private static double AwNumber(uint raw, string type)
        {
            if (type == "Int") return unchecked((int)raw);
            if (type == "Hex") return raw;
            return UIntToFloat(raw);
        }

        private string AwFormat(uint raw, string type)
        {
            if (type == "Int") return unchecked((int)raw).ToString(CultureInfo.InvariantCulture);
            if (type == "Hex") return raw.ToString("X8");
            return AtFmt(UIntToFloat(raw));
        }

        private static string AwFormatNumber(double v, string type)
        {
            if (type == "Hex") return ((uint)v).ToString("X8");
            if (type == "Int") return ((long)v).ToString(CultureInfo.InvariantCulture);
            return AtFmt((float)v);
        }

        private bool AwParseFreeze(AwItem it, out uint raw)
        {
            raw = 0;
            string t = (it.FreezeValue ?? "").Trim();
            if (t.Length == 0) return false;
            if (it.Type == "Hex") { t = CleanHex(t); if (!IsHexString(t) || t.Length > 8) return false; raw = ParseHexUInt(t.PadLeft(8, '0')); return true; }
            if (it.Type == "Int") { int i; if (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return false; raw = unchecked((uint)i); return true; }
            float f;
            if (!float.TryParse(t.Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) return false;
            raw = ParseHexUInt(FloatToHex(f));
            return true;
        }

        // ------------------------------------------------------------------ live reading

        private async Task AwTickAsync()
        {
            if (awBusy || awItems.Count == 0 || !memoryConnected) return;
            awBusy = true;
            try
            {
                var addresses = awItems.Where(delegate (AwItem w) { return IsEightHex(w.Address); }).Select(delegate (AwItem w) { return ParseHexUInt(w.Address); }).ToList();
                Dictionary<uint, uint> values = await CodeReadWordsAsync(addresses);
                DateTime now = DateTime.Now;
                for (int i = 0; i < awItems.Count && i < gridAw.Rows.Count; i++)
                {
                    AwItem it = awItems[i];
                    if (!IsEightHex(it.Address)) continue;
                    uint a = ParseHexUInt(it.Address);
                    uint raw;
                    if (!values.TryGetValue(a, out raw)) continue;
                    AwState st;
                    if (!awStates.TryGetValue(it.Address, out st)) { st = new AwState(); awStates[it.Address] = st; }

                    if (st.HasLast && st.Last != raw)
                    {
                        st.LastChange = now;
                        st.Changes.Enqueue(now);
                        if (it.Alert)
                        {
                            Log("Watch alert: " + it.Address + (it.Name.Length > 0 ? " (" + it.Name + ")" : "") + " changed " + AwFormat(st.Last, it.Type) + " -> " + AwFormat(raw, it.Type));
                            AtHistoryAdd(a, raw, "changed by game (alert)");
                            System.Media.SystemSounds.Asterisk.Play();
                        }
                    }
                    while (st.Changes.Count > 0 && (now - st.Changes.Peek()).TotalSeconds > 2) st.Changes.Dequeue();
                    st.Last = raw;
                    st.HasLast = true;
                    double num = AwNumber(raw, it.Type);
                    if (!double.IsNaN(num) && !double.IsInfinity(num))
                    {
                        st.Min = Math.Min(st.Min, num);
                        st.Max = Math.Max(st.Max, num);
                        st.Samples.Add(num);
                        if (st.Samples.Count > 600) st.Samples.RemoveAt(0);
                    }

                    DataGridViewRow row = gridAw.Rows[i];
                    row.Cells["Value"].Value = AwFormat(raw, it.Type) + AwValueNameSuffix(a, raw);
                    row.Cells["Min"].Value = st.Min == double.MaxValue ? "" : AwFormatNumber(st.Min, it.Type);
                    row.Cells["Max"].Value = st.Max == double.MinValue ? "" : AwFormatNumber(st.Max, it.Type);
                    row.Cells["Rate"].Value = (st.Changes.Count / 2.0).ToString("0.#", CultureInfo.InvariantCulture);
                    row.Cells["Changed"].Value = st.LastChange == DateTime.MinValue ? "" : st.LastChange.ToString("HH:mm:ss.f", CultureInfo.InvariantCulture);

                    uint frozen;
                    if (it.Freeze && AwParseFreeze(it, out frozen) && raw != frozen)
                    {
                        await AtCaptureOriginalAsync(a);
                        await AtWrite32Async(a, frozen);
                    }
                }
                panelAwGraph.Invalidate();
            }
            catch (Exception ex)
            {
                chkAwLive.Checked = false;
                lblAwStatus.Text = "Stopped: " + ex.Message;
            }
            finally
            {
                awBusy = false;
            }
        }

        private void AwPaintGraph(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = panelAwGraph.ClientRectangle;
            g.Clear(panelAwGraph.BackColor);
            if (gridAw == null) return;
            var rows = gridAw.SelectedRows.Cast<DataGridViewRow>().Select(delegate (DataGridViewRow x) { return x.Index; }).Where(delegate (int i) { return i < awItems.Count; }).OrderBy(delegate (int i) { return i; }).Take(3).ToList();
            Color[] colors = { Color.FromArgb(90, 200, 255), Color.FromArgb(255, 170, 60), Color.FromArgb(120, 230, 120) };
            using (var font = new Font("Consolas", 8.5f))
            using (var gridPen = new Pen(Color.FromArgb(55, 60, 66)))
            {
                for (int k = 1; k < 4; k++) g.DrawLine(gridPen, 0, r.Height * k / 4, r.Width, r.Height * k / 4);
                if (rows.Count == 0) { g.DrawString("Select rows in the watch list to graph them.", font, Brushes.Gray, 8, 8); return; }
                int line = 0;
                foreach (int idx in rows)
                {
                    AwItem it = awItems[idx];
                    AwState st;
                    Color col = colors[line % colors.Length];
                    string title = it.Address + (it.Name.Length > 0 ? " " + it.Name : "");
                    if (!awStates.TryGetValue(it.Address, out st) || st.Samples.Count < 2)
                    {
                        using (var b = new SolidBrush(col)) g.DrawString(title + ": no data yet", font, b, 8, 6 + line * 14);
                        line++;
                        continue;
                    }
                    double min = st.Samples.Min(), max = st.Samples.Max();
                    if (max - min < 1e-9) { max += 1; min -= 1; }
                    var pts = new PointF[st.Samples.Count];
                    for (int i = 0; i < st.Samples.Count; i++)
                    {
                        float x = r.Width * i / (float)Math.Max(1, 599);
                        float y = (float)(r.Height - 6 - (st.Samples[i] - min) / (max - min) * (r.Height - 26));
                        pts[i] = new PointF(x, y);
                    }
                    using (var pen = new Pen(col, 1.6f)) g.DrawLines(pen, pts);
                    using (var b = new SolidBrush(col))
                        g.DrawString(title + "  now " + AwFormatNumber(st.Samples[st.Samples.Count - 1], it.Type) + "  (" + AwFormatNumber(min, it.Type) + " .. " + AwFormatNumber(max, it.Type) + ")", font, b, 8, 6 + line * 14);
                    line++;
                }
            }
        }

        // ------------------------------------------------------------------ live Nearby Memory

        private void AwAddNearbyLive(FlowLayoutPanel nearBar)
        {
            chkAtNearbyLive = new CheckBox { Text = "Live", AutoSize = true, Padding = new Padding(8, 6, 0, 0), Visible = atSettings.LiveNearby };
            Tip(chkAtNearbyLive, "Keeps reading the scanned area; values that change light up orange for 2 seconds.");
            chkAtNearbyLive.CheckedChanged += delegate { awNearbyTimer.Enabled = chkAtNearbyLive.Checked; awNearbyChanged.Clear(); };
            nearBar.Controls.Add(chkAtNearbyLive);
            AddButton(nearBar, "Selected To Watch", 130, delegate { AwAddFromGrid(gridAtNearby, "Address"); }, "Adds the selected rows to the Watch tab.");
            awNearbyTimer = new System.Windows.Forms.Timer { Interval = 500 };
            awNearbyTimer.Tick += async delegate { await AwNearbyTickAsync(); };
        }

        private async Task AwNearbyTickAsync()
        {
            if (awNearbyBusy || gridAtNearby == null || gridAtNearby.Rows.Count == 0 || !memoryConnected) return;
            awNearbyBusy = true;
            try
            {
                string first = CleanHex(Convert.ToString(gridAtNearby.Rows[0].Cells["Address"].Value));
                string last = CleanHex(Convert.ToString(gridAtNearby.Rows[gridAtNearby.Rows.Count - 1].Cells["Address"].Value));
                if (!IsEightHex(first) || !IsEightHex(last)) return;
                uint start = ParseHexUInt(first), end = ParseHexUInt(last) + 4;
                byte[] data = await DumpChunkBytesAsync(start, end - start, 15000);
                if (data == null) return;
                DateTime now = DateTime.Now;
                string current = CleanHex(txtAtAddress.Text);
                for (int i = 0; i < gridAtNearby.Rows.Count && i * 4 + 3 < data.Length; i++)
                {
                    DataGridViewRow row = gridAtNearby.Rows[i];
                    uint v = ReadUInt32BE(data, i * 4);
                    string hex = v.ToString("X8");
                    if (Convert.ToString(row.Cells["Hex"].Value) != hex)
                    {
                        row.Cells["Hex"].Value = hex;
                        row.Cells["Float"].Value = AtFmt(UIntToFloat(v));
                        row.Cells["Text"].Value = AtAscii(v);
                        awNearbyChanged[i] = now;
                        row.DefaultCellStyle.BackColor = Color.FromArgb(255, 200, 120);
                        row.DefaultCellStyle.ForeColor = Color.Black;
                    }
                    else
                    {
                        DateTime when;
                        if (awNearbyChanged.TryGetValue(i, out when) && (now - when).TotalSeconds > 2)
                        {
                            awNearbyChanged.Remove(i);
                            bool mine = Convert.ToString(row.Cells["Address"].Value) == current;
                            row.DefaultCellStyle.BackColor = mine ? Color.Khaki : Color.Empty;
                            row.DefaultCellStyle.ForeColor = mine ? Color.Black : Color.Empty;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                chkAtNearbyLive.Checked = false;
                Log("Nearby live stopped: " + ex.Message);
            }
            finally
            {
                awNearbyBusy = false;
            }
        }

        // ------------------------------------------------------------------ recent addresses + drag & drop

        private readonly List<TextBox> awAddressBoxes = new List<TextBox>();

        private void AwSetupAddressBox(TextBox box)
        {
            if (box == null || awAddressBoxes.Contains(box)) return;
            awAddressBoxes.Add(box);
            box.AutoCompleteSource = AutoCompleteSource.CustomSource;
            box.AutoCompleteMode = atSettings.AutoComplete ? AutoCompleteMode.SuggestAppend : AutoCompleteMode.None;
            var source = new AutoCompleteStringCollection();
            source.AddRange(atSettings.RecentAddresses.ToArray());
            box.AutoCompleteCustomSource = source;
            box.AllowDrop = true;
            box.DragEnter += delegate (object s, DragEventArgs e)
            {
                e.Effect = atSettings.DragDrop && e.Data.GetDataPresent(DataFormats.Text) ? DragDropEffects.Copy : DragDropEffects.None;
            };
            box.DragDrop += delegate (object s, DragEventArgs e)
            {
                string t = Convert.ToString(e.Data.GetData(DataFormats.Text)) ?? "";
                if (IsEightHex(CleanHex(t))) box.Text = CleanHex(t);
            };
        }

        private void AwRememberAddress(uint address)
        {
            string a = address.ToString("X8");
            atSettings.RecentAddresses.Remove(a);
            atSettings.RecentAddresses.Insert(0, a);
            if (atSettings.RecentAddresses.Count > 40) atSettings.RecentAddresses.RemoveRange(40, atSettings.RecentAddresses.Count - 40);
            AtSaveSettings();
            foreach (TextBox b in awAddressBoxes)
                if (!b.AutoCompleteCustomSource.Contains(a)) b.AutoCompleteCustomSource.Add(a);
        }

        private void AwApplyAutoComplete()
        {
            foreach (TextBox b in awAddressBoxes) b.AutoCompleteMode = atSettings.AutoComplete ? AutoCompleteMode.SuggestAppend : AutoCompleteMode.None;
        }

        // Lets you drag the address of a row onto any address box.
        private void AwEnableGridDrag(DataGridView grid)
        {
            Point down = Point.Empty;
            int downRow = -1;
            grid.MouseDown += delegate (object s, MouseEventArgs e)
            {
                DataGridView.HitTestInfo hit = grid.HitTest(e.X, e.Y);
                downRow = e.Button == MouseButtons.Left ? hit.RowIndex : -1;
                down = e.Location;
            };
            grid.MouseMove += delegate (object s, MouseEventArgs e)
            {
                if (!atSettings.DragDrop || downRow < 0 || e.Button != MouseButtons.Left) return;
                if (Math.Abs(e.X - down.X) < SystemInformation.DragSize.Width && Math.Abs(e.Y - down.Y) < SystemInformation.DragSize.Height) return;
                if (grid.IsCurrentCellInEditMode || downRow >= grid.Rows.Count) return;
                string address = null;
                foreach (string name in new[] { "Address", "Site", "Location", "Addr", "Start" })
                    if (grid.Columns.Contains(name)) { address = CleanHex(Convert.ToString(grid.Rows[downRow].Cells[name].Value)); break; }
                if (address == null || !IsEightHex(address)) return;
                downRow = -1;
                grid.DoDragDrop(address, DragDropEffects.Copy);
            };
        }
    }
}
