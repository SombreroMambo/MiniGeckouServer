using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // Test Queue for the Address Tester: a list of addresses with test values.
    // Load a row, press Run Value to try its next test value (Blink or Write Once),
    // then Works / Nothing / Skip: the original comes back, the result goes into My Notes,
    // and the next row loads. Addresses marked "No effect" are skipped when adding.
    public sealed partial class Form1
    {
        public sealed class AtQueueItem
        {
            public string Address { get; set; } = "";
            public string Original { get; set; } = "";
            public string Values { get; set; } = "";
            public string Status { get; set; } = "";
            public string Note { get; set; } = "";
        }

        private readonly List<AtQueueItem> atQueue = new List<AtQueueItem>();
        private DataGridView gridAtQueue;
        private ComboBox cmbAtQueueMode;
        private TextBox txtAtQueueNote;
        private Label lblAtQueueStatus;
        private int atQueueRow = -1;
        private int atQueueValueIndex;

        private string AtQueuePath { get { return Path.Combine(AtDataDir, "TestQueue.json"); } }

        private TabPage AtBuildQueuePage()
        {
            var page = new TabPage("Test Queue");

            var bar1 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(bar1, "Add Current Address", 145, delegate { AtQueueAddCurrent(); }, "Adds the address from the top of the Address Tester with suggested test values.");
            AddButton(bar1, "Load Selected", 105, async delegate { await RunSafeAsync(AtQueueLoadSelectedAsync); }, "Puts the selected row's address in the tester and reads it.");
            bar1.Controls.Add(NewLabel("Test with"));
            cmbAtQueueMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
            cmbAtQueueMode.Items.AddRange(new object[] { "Blink", "Write Once" });
            cmbAtQueueMode.SelectedIndex = 0;
            Tip(cmbAtQueueMode, "Blink for things you can see live. Write Once for things that load at race start (then restart the race).");
            bar1.Controls.Add(cmbAtQueueMode);
            AddButton(bar1, "Run Value", 85, AtQueueRunNext, "Tries the row's next test value. Press again for the next one in the list.");
            AddButton(bar1, "Remove Done", 100, delegate { atQueue.RemoveAll(delegate (AtQueueItem q) { return q.Status.Length > 0; }); atQueueRow = -1; AtSaveQueue(); AtQueueRefresh(); }, "Removes rows that already have a result.");
            AddButton(bar1, "Clear All", 75, delegate
            {
                if (atQueue.Count == 0 || MessageBox.Show(this, "Empty the whole Test Queue?", "Test Queue", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                atQueue.Clear(); atQueueRow = -1; AtSaveQueue(); AtQueueRefresh();
            }, "Empties the queue.");

            var bar2 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            bar2.Controls.Add(NewLabel("What happened:"));
            txtAtQueueNote = new TextBox { Width = 300 };
            Tip(txtAtQueueNote, "Optional. Saved with the result in My Notes, e.g. 'camera goes higher'.");
            bar2.Controls.Add(txtAtQueueNote);
            AddButton(bar2, "Works ✓", 80, delegate { AtQueueResult("Works"); }, "Something changed: restores, saves a note and loads the next row.");
            AddButton(bar2, "Nothing ✗", 85, delegate { AtQueueResult("No effect"); }, "Nothing visible: restores, marks it 'No effect' and loads the next row.");
            AddButton(bar2, "Skip", 55, delegate { AtQueueResult("Skipped"); }, "Leaves it for later and loads the next row.");
            lblAtQueueStatus = NewLabel("Add addresses from Nearby Memory, Values In Function (Code tab) or the address above.");
            bar2.Controls.Add(lblAtQueueStatus);

            gridAtQueue = NewGrid();
            gridAtQueue.ReadOnly = false;
            gridAtQueue.MultiSelect = false;
            AddGridColumn(gridAtQueue, "Address", "Address");
            AddGridColumn(gridAtQueue, "Original", "Original");
            AddGridColumn(gridAtQueue, "Values", "Test values (edit, ; between)");
            AddGridColumn(gridAtQueue, "Status", "Result");
            AddGridColumn(gridAtQueue, "Note", "Note (edit)");
            AddGridColumn(gridAtQueue, "Shared", "Used by code");
            foreach (DataGridViewColumn c in gridAtQueue.Columns) c.ReadOnly = c.Name != "Values" && c.Name != "Note";
            gridAtQueue.Columns["Note"].FillWeight = 180;
            gridAtQueue.CellEndEdit += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= atQueue.Count) return;
                string text = Convert.ToString(gridAtQueue.Rows[e.RowIndex].Cells[e.ColumnIndex].Value) ?? "";
                if (gridAtQueue.Columns[e.ColumnIndex].Name == "Values") atQueue[e.RowIndex].Values = text;
                if (gridAtQueue.Columns[e.ColumnIndex].Name == "Note") atQueue[e.RowIndex].Note = text;
                AtSaveQueue();
            };
            gridAtQueue.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || !gridAtQueue.Columns[e.ColumnIndex].ReadOnly) return;
                await RunSafeAsync(AtQueueLoadSelectedAsync);
            };
            AtAddExportButtons(bar1, gridAtQueue, "TestQueue");

            page.Controls.Add(gridAtQueue);
            page.Controls.Add(bar2);
            page.Controls.Add(bar1);
            return page;
        }

        // ------------------------------------------------------------------ storage

        private void AtLoadQueue()
        {
            atQueue.Clear();
            try
            {
                if (File.Exists(AtQueuePath))
                {
                    var loaded = JsonSerializer.Deserialize<List<AtQueueItem>>(File.ReadAllText(AtQueuePath));
                    if (loaded != null) atQueue.AddRange(loaded);
                }
            }
            catch (Exception ex)
            {
                DebugWrite("TEST QUEUE LOAD", ex.ToString());
            }
            AtQueueRefresh();
        }

        private void AtSaveQueue() { AtSaveJson(AtQueuePath, atQueue); }

        private void AtQueueRefresh()
        {
            if (gridAtQueue == null) return;
            gridAtQueue.Rows.Clear();
            for (int i = 0; i < atQueue.Count; i++)
            {
                AtQueueItem q = atQueue[i];
                string shared = IsEightHex(q.Address) ? AtSharedText(ParseHexUInt(q.Address)) : "";
                int r = gridAtQueue.Rows.Add(q.Address, q.Original, q.Values, q.Status, q.Note, shared);
                Color back = q.Status == "Works" ? Color.FromArgb(200, 240, 200) : q.Status == "No effect" ? Color.FromArgb(235, 235, 235) : Color.Empty;
                if (i == atQueueRow) back = Color.Khaki;
                if (back != Color.Empty)
                {
                    gridAtQueue.Rows[r].DefaultCellStyle.BackColor = back;
                    gridAtQueue.Rows[r].DefaultCellStyle.ForeColor = Color.Black;
                }
            }
            int pending = atQueue.FindAll(delegate (AtQueueItem q) { return q.Status.Length == 0; }).Count;
            if (lblAtQueueStatus != null && atQueue.Count > 0) lblAtQueueStatus.Text = pending + " of " + atQueue.Count + " still to test.";
        }

        // ------------------------------------------------------------------ adding

        private bool AtIsNoEffect(string address)
        {
            foreach (AtQueueItem q in atQueue) if (q.Address == address && q.Status == "No effect") return true;
            foreach (AtNote n in atNotes)
                if (n.Address == address && (n.Note ?? "").IndexOf("no effect", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // Suggested test values for a raw 32-bit value, or null when it is not worth testing.
        private string AtSuggestValues(uint address, uint raw, out string why)
        {
            why = "";
            float f = UIntToFloat(raw);
            if (raw == 0xFF7FFFFF || raw == 0x7F7FFFFF) { why = "limit marker"; return null; }
            if (raw == 0x43300000 || raw == 0x4E22F983 || raw == 0x33800000 || raw == 0x34000000 || raw == 0xB4000000) { why = "number-conversion helper"; return null; }
            if (AtAscii(raw).Length > 0) { why = "text"; return null; }
            if (raw >= AtDataMin && raw < AtDataMax && !AtPlausibleFloat(raw)) { why = "pointer"; return null; }
            float a = Math.Abs(f);
            if (Math.Abs(a - 6.283185f) < 1e-4f || Math.Abs(a - 3.141593f) < 1e-4f || Math.Abs(a - 1.570796f) < 1e-4f ||
                Math.Abs(a - 57.29578f) < 1e-3f || Math.Abs(a - 0.0174533f) < 1e-6f) { why = "math constant"; return null; }
            int uses = CodeUseCount(address);
            if (codeIndexReady && uses >= atSettings.SharedThreshold) { why = "shared (" + uses + " uses)"; return null; }
            bool common = raw == 0 || raw == 0x3F800000 || raw == 0xBF800000 || raw == 0x3F000000;
            if (common && (!codeIndexReady || uses > 3)) { why = "common 0/1/-1/0.5 (check Who uses address first)"; return null; }

            if (raw == 0) return "1; -1";
            if (raw > 0 && raw < 0x10000) // small whole number
                return "0x" + Math.Max(1u, raw / 2).ToString("X8") + "; 0x" + (raw * 2).ToString("X8");
            if (!AtPlausibleFloat(raw)) { why = "not a normal number"; return null; }
            return AtFmt(f * 0.5f) + "; " + AtFmt(f * 3f);
        }

        private bool AtQueueAdd(uint address, uint raw, out string why)
        {
            string key = address.ToString("X8");
            why = "";
            foreach (AtQueueItem q in atQueue) if (q.Address == key) { why = "already in queue"; return false; }
            if (atSettings.SkipNoEffect && AtIsNoEffect(key)) { why = "marked No effect before"; return false; }
            string values = AtSuggestValues(address, raw, out why);
            if (values == null) return false;
            atQueue.Add(new AtQueueItem { Address = key, Original = AtDescribe(raw), Values = values });
            return true;
        }

        private void AtQueueAddFromGrid(DataGridView grid, string addressColumn, string hexColumn, bool selectedOnly)
        {
            int added = 0, skipped = 0;
            var reasons = new Dictionary<string, int>();
            var rows = new List<DataGridViewRow>();
            if (selectedOnly) foreach (DataGridViewRow r in grid.SelectedRows) rows.Add(r);
            else foreach (DataGridViewRow r in grid.Rows) rows.Add(r);
            rows.Sort(delegate (DataGridViewRow x, DataGridViewRow y) { return x.Index.CompareTo(y.Index); });
            foreach (DataGridViewRow r in rows)
            {
                string a = CleanHex(Convert.ToString(r.Cells[addressColumn].Value));
                string h = CleanHex(Convert.ToString(r.Cells[hexColumn].Value));
                if (!IsEightHex(a) || !IsEightHex(h)) continue;
                string why;
                if (AtQueueAdd(ParseHexUInt(a), ParseHexUInt(h), out why)) added++;
                else
                {
                    skipped++;
                    int c; reasons.TryGetValue(why, out c); reasons[why] = c + 1;
                }
            }
            AtSaveQueue();
            AtQueueRefresh();
            var parts = new List<string>();
            foreach (var kv in reasons) parts.Add(kv.Value + " " + kv.Key);
            Log("Test Queue: added " + added + ", skipped " + skipped + (parts.Count > 0 ? " (" + string.Join(", ", parts) + ")" : "") + ".");
            if (selectedOnly && rows.Count == 0) Log("Test Queue: select rows first (Ctrl or Shift + click for several).");
        }

        private async void AtQueueAddCurrent()
        {
            try
            {
                uint a = AtGetAddress();
                uint raw = await AtRead32Async(a);
                string why;
                if (AtQueueAdd(a, raw, out why)) { AtSaveQueue(); AtQueueRefresh(); Log("Test Queue: added " + a.ToString("X8") + "."); }
                else
                {
                    // Added by hand: the user decides, so only refuse duplicates.
                    if (why == "already in queue") { Log("Test Queue: " + a.ToString("X8") + " is already in the queue."); return; }
                    float f = UIntToFloat(raw);
                    string values = AtPlausibleFloat(raw) && raw != 0 ? AtFmt(f * 0.5f) + "; " + AtFmt(f * 3f) : "1; -1";
                    atQueue.Add(new AtQueueItem { Address = a.ToString("X8"), Original = AtDescribe(raw), Values = values, Note = "(" + why + ")" });
                    AtSaveQueue(); AtQueueRefresh();
                    Log("Test Queue: added " + a.ToString("X8") + " (careful: " + why + ").");
                }
            }
            catch (Exception ex)
            {
                Log("Test Queue: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ running

        private async Task AtQueueLoadSelectedAsync()
        {
            if (gridAtQueue.CurrentRow == null || gridAtQueue.CurrentRow.Index >= atQueue.Count) throw new InvalidOperationException("Select a row in the Test Queue first.");
            await AtQueueLoadRowAsync(gridAtQueue.CurrentRow.Index);
        }

        private async Task AtQueueLoadRowAsync(int row)
        {
            atQueueRow = row;
            atQueueValueIndex = 0;
            AtQueueItem q = atQueue[row];
            txtAtAddress.Text = q.Address;
            txtAtQueueNote.Text = "";
            await AtReadAsync();
            AtQueueSetTestValue(q, 0);
            AtQueueRefresh();
            if (row < gridAtQueue.Rows.Count) { try { gridAtQueue.CurrentCell = gridAtQueue.Rows[row].Cells[0]; } catch (InvalidOperationException) { } }
            lblAtQueueStatus.Text = "Loaded " + q.Address + " - press Run Value.";
        }

        private static string[] AtQueueValues(AtQueueItem q)
        {
            var list = new List<string>();
            foreach (string part in (q.Values ?? "").Split(';'))
                if (part.Trim().Length > 0) list.Add(part.Trim());
            return list.ToArray();
        }

        private bool AtQueueSetTestValue(AtQueueItem q, int index)
        {
            string[] values = AtQueueValues(q);
            if (values.Length == 0) return false;
            string v = values[index % values.Length];
            if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                cmbAtMode.SelectedItem = "Hex";
                txtAtValue.Text = v.Substring(2).PadLeft(8, '0');
            }
            else
            {
                cmbAtMode.SelectedItem = "Float";
                txtAtValue.Text = v;
            }
            return true;
        }

        private async Task AtQueueStopCurrentAsync()
        {
            atKeep = false;
            atStop = true;
            for (int waited = 0; atRunning && waited < 3000; waited += 50) await Task.Delay(50);
        }

        private async void AtQueueRunNext()
        {
            try
            {
                if (atQueueRow < 0 || atQueueRow >= atQueue.Count)
                {
                    int first = atQueue.FindIndex(delegate (AtQueueItem x) { return x.Status.Length == 0; });
                    if (first < 0) { Log("Test Queue: nothing left to test."); return; }
                    await AtQueueLoadRowAsync(first);
                }
                AtQueueItem q = atQueue[atQueueRow];
                await AtQueueStopCurrentAsync();
                if (!AtQueueSetTestValue(q, atQueueValueIndex)) { Log("Test Queue: this row has no test values."); return; }
                string[] values = AtQueueValues(q);
                lblAtQueueStatus.Text = q.Address + ": testing " + values[atQueueValueIndex % values.Length] +
                    " (" + (atQueueValueIndex % values.Length + 1) + "/" + values.Length + ")";
                atQueueValueIndex++;
                if (Convert.ToString(cmbAtQueueMode.SelectedItem) == "Write Once") await AtWriteOnceAsync();
                else await AtBlinkAsync();
            }
            catch (Exception ex)
            {
                Log("Test Queue: " + ex.Message);
            }
        }

        private async void AtQueueResult(string status)
        {
            try
            {
                if (atQueueRow < 0 || atQueueRow >= atQueue.Count) { Log("Test Queue: load a row first."); return; }
                AtQueueItem q = atQueue[atQueueRow];
                await AtQueueStopCurrentAsync();
                uint address = ParseHexUInt(q.Address);
                uint original;
                if (AtTryGetOriginal(address, out original))
                {
                    try { await AtWrite32Async(address, original); }
                    catch (Exception ex) { Log("Test Queue: could not restore " + q.Address + ": " + ex.Message); }
                }

                q.Status = status;
                string note = txtAtQueueNote.Text.Trim();
                if (note.Length > 0) q.Note = note;
                if (status != "Skipped")
                {
                    atNotes.Add(new AtNote
                    {
                        Address = q.Address,
                        Original = q.Original,
                        Tested = q.Values,
                        Note = status + (q.Note.Length > 0 ? ": " + q.Note : ""),
                        Saved = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                    });
                    AtSaveNotes();
                    AtRefreshNotes();
                }
                AtSaveQueue();
                Log("Test Queue: " + q.Address + " = " + status + (note.Length > 0 ? " (" + note + ")" : ""));

                int next = atQueue.FindIndex(atQueueRow + 1, delegate (AtQueueItem x) { return x.Status.Length == 0; });
                if (next < 0) next = atQueue.FindIndex(delegate (AtQueueItem x) { return x.Status.Length == 0; });
                if (next < 0) { atQueueRow = -1; AtQueueRefresh(); lblAtQueueStatus.Text = "All done!"; return; }
                await AtQueueLoadRowAsync(next);
            }
            catch (Exception ex)
            {
                Log("Test Queue: " + ex.Message);
            }
        }
    }
}
