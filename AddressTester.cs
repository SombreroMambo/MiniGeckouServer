using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // "Address Tester" tab: find out what an address does in-game.
    // Blink test, sweep, freeze, nearby-memory guesses and notes.
    // Uses the same Mambo plugin commands as the rest of Mambo (READ32, WRITE32, DUMP).
    public sealed partial class Form1
    {
        private TextBox txtAtAddress, txtAtValue, txtAtNote, txtAtNoteTags, txtAtNoteFilter;
        private TextBox txtAtSweepFrom, txtAtSweepTo;
        private ComboBox cmbAtMode;
        private NumericUpDown numAtBlinkMs, numAtSweepSteps, numAtSweepMs;
        private CheckBox chkAtHold, chkAtSweepBack;
        private Label lblAtPreview, lblAtCurrent, lblAtOriginal, lblAtBig;
        private DataGridView gridAtNearby, gridAtNotes;
        private TabControl atInnerTabs;
        private NumericUpDown numAtNearWords;

        private volatile bool atStop;
        private bool atKeep;
        private bool atRunning;
        private uint atRunAddress;
        private uint atRunOriginal;
        private readonly List<AtNote> atNotes = new List<AtNote>();

        private const uint AtDataMin = 0x10000000;
        private const uint AtDataMax = 0x50000000;

        private static string AtNotesPath
        {
            get { return Path.Combine(atInstance != null ? atInstance.AtDataDir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mambo"), "AddressTesterNotes.json"); }
        }

        // ------------------------------------------------------------------ UI

        private TabPage BuildAddressTesterTab()
        {
            AtInstallSafety(); // loads settings first, so all switches start in the saved state
            var page = new TabPage("Address Tester");
            // Drag the bar between the buttons and the tables to resize them.
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel1, SplitterWidth = 6 };
            page.Controls.Add(split);

            var stack = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(4) };
            split.Panel1.Controls.Add(stack);
            bool splitPlaced = false;
            split.SizeChanged += delegate
            {
                if (splitPlaced || split.Height < 250) return;
                int wanted = stack.GetPreferredSize(new Size(split.Width, 0)).Height + 4;
                int max = split.Height - split.SplitterWidth - 120;
                split.SplitterDistance = Math.Max(60, Math.Min(wanted, max));
                splitPlaced = true;
            };

            // Address row
            var row1 = NewRow(stack);
            row1.Controls.Add(NewLabel("Address:"));
            txtAtAddress = new TextBox { Width = 120, Font = new Font("Consolas", 11f) };
            txtAtAddress.KeyDown += async delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await RunSafeAsync(AtReadAsync); }
            };
            Tip(txtAtAddress, "Address to test, 8 hex digits, for example 10A2B3C0.");
            row1.Controls.Add(txtAtAddress);
            AddButton(row1, "From Read/Write", 120, delegate { if (txtAddress != null) txtAtAddress.Text = CleanHex(txtAddress.Text); }, "Copies the address from the Read / Write tab.");
            AddButton(row1, "Read", 70, async delegate { await RunSafeAsync(AtReadAsync); }, "Reads the address and captures its original value.");
            AddButton(row1, "Restore Original", 120, async delegate { await RunSafeAsync(AtRestoreAsync); }, "Writes the captured original value back.");
            lblAtCurrent = NewLabel("Current: -");
            lblAtCurrent.Font = new Font("Consolas", 10f);
            row1.Controls.Add(lblAtCurrent);
            lblAtOriginal = NewLabel("Original: -");
            lblAtOriginal.Font = new Font("Consolas", 10f);
            row1.Controls.Add(lblAtOriginal);
            lblAtUsage = NewLabel("");
            lblAtUsage.ForeColor = Color.DarkOrange;
            row1.Controls.Add(lblAtUsage);

            // Value row
            var row2 = NewRow(stack);
            row2.Controls.Add(NewLabel("Test value:"));
            cmbAtMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
            cmbAtMode.Items.AddRange(new object[] { "Hex", "Float" });
            cmbAtMode.SelectedIndex = 0;
            cmbAtMode.SelectedIndexChanged += delegate { AtUpdatePreview(); };
            row2.Controls.Add(cmbAtMode);
            txtAtValue = new TextBox { Width = 110, Text = "40000000", Font = new Font("Consolas", 11f) };
            txtAtValue.TextChanged += delegate { AtUpdatePreview(); };
            Tip(txtAtValue, "Short hex is filled with zeros on the right: 3F8 = 3F800000 (1.0), 42 = 42000000 (32.0).");
            row2.Controls.Add(txtAtValue);
            lblAtPreview = NewLabel("");
            lblAtPreview.Font = new Font("Consolas", 10f);
            row2.Controls.Add(lblAtPreview);
            foreach (string q in new[] { "0", "0.1", "0.5", "1", "2", "5", "10", "100", "-1" })
            {
                string qq = q;
                AddButton(row2, qq, 42, delegate { cmbAtMode.SelectedItem = "Float"; txtAtValue.Text = qq; }, "Use float " + qq + ".");
            }

            // Set / freeze / blink
            var row3 = NewRow(stack);
            AddButton(row3, "Write Once", 95, async delegate { await RunSafeAsync(AtWriteOnceAsync); }, "Writes the test value one time.");
            AddButton(row3, "Freeze", 75, async delegate { await RunSafeAsync(AtFreezeAsync); }, "Keeps writing the test value until you press Stop.");
            row3.Controls.Add(NewLabel("   Blink every"));
            numAtBlinkMs = new NumericUpDown { Minimum = 200, Maximum = 10000, Increment = 250, Value = 1000, Width = 70 };
            row3.Controls.Add(numAtBlinkMs);
            row3.Controls.Add(NewLabel("ms"));
            AddButton(row3, "Start Blink", 95, async delegate { await RunSafeAsync(AtBlinkAsync); }, "Switches between the test value and the original. Whatever flickers in-game is linked to this address.");
            chkAtHold = new CheckBox { Text = "Hold (rewrite constantly)", Checked = true, AutoSize = true, Padding = new Padding(12, 4, 0, 0) };
            Tip(chkAtHold, "Rewrites the value about 10 times per second, for values the game resets every frame.");
            row3.Controls.Add(chkAtHold);

            // Sweep
            var row4 = NewRow(stack);
            row4.Controls.Add(NewLabel("Sweep float from"));
            txtAtSweepFrom = new TextBox { Width = 60, Text = "0.5" };
            row4.Controls.Add(txtAtSweepFrom);
            row4.Controls.Add(NewLabel("to"));
            txtAtSweepTo = new TextBox { Width = 60, Text = "5" };
            row4.Controls.Add(txtAtSweepTo);
            row4.Controls.Add(NewLabel("steps"));
            numAtSweepSteps = new NumericUpDown { Minimum = 1, Maximum = 1000, Value = 20, Width = 60 };
            row4.Controls.Add(numAtSweepSteps);
            row4.Controls.Add(NewLabel("ms/step"));
            numAtSweepMs = new NumericUpDown { Minimum = 100, Maximum = 10000, Increment = 100, Value = 500, Width = 70 };
            row4.Controls.Add(numAtSweepMs);
            chkAtSweepBack = new CheckBox { Text = "and back", Checked = true, AutoSize = true, Padding = new Padding(6, 4, 0, 0) };
            row4.Controls.Add(chkAtSweepBack);
            AddButton(row4, "Start Sweep", 95, async delegate { await RunSafeAsync(AtSweepAsync); }, "Slowly walks through float values so you can see what grows or shrinks.");

            // Stop row (button texts start with "Stop" so Mambo keeps them enabled while running)
            var row5 = NewRow(stack);
            AddButton(row5, "Stop + Restore Original", 170, delegate { atKeep = false; atStop = true; }, "Stops blink/sweep/freeze and writes the original value back.");
            AddButton(row5, "Stop + Keep Value", 140, delegate { atKeep = true; atStop = true; }, "Stops and leaves the current value in memory.");
            AddButton(row5, "Stop + Restore All", 140, AtRestoreAllSafe, "Puts back every value changed this session (also F12).");
            var chkBig = new CheckBox { Text = "Big table (small log)", AutoSize = true, Padding = new Padding(10, 6, 0, 0) };
            Tip(chkBig, "Makes the log at the bottom of MIYABI small so the tables get more room.");
            chkBig.CheckedChanged += delegate
            {
                var root = mainTabs != null ? mainTabs.Parent as TableLayoutPanel : null;
                if (root == null || root.RowStyles.Count < 3) return;
                root.RowStyles[1].Height = chkBig.Checked ? 88 : 66;
                root.RowStyles[2].Height = chkBig.Checked ? 12 : 34;
                root.PerformLayout();
            };
            row5.Controls.Add(chkBig);
            lblAtBig = new Label { AutoSize = false, Width = 520, Height = 40, Font = new Font("Consolas", 18f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter };
            row5.Controls.Add(lblAtBig);

            // Bottom: nearby memory + notes
            var inner = new TabControl { Dock = DockStyle.Fill };
            split.Panel2.Controls.Add(inner);

            var nearPage = new TabPage("Nearby Memory");
            var nearBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            nearBar.Controls.Add(NewLabel("Values before/after:"));
            numAtNearWords = new NumericUpDown { Minimum = 4, Maximum = 4096, Increment = 32, Value = 64, Width = 70 };
            Tip(numAtNearWords, "How many 4-byte values to show on each side of your address (64 = 256 bytes each way).");
            nearBar.Controls.Add(numAtNearWords);
            AddButton(nearBar, "Scan Around Address", 150, async delegate { await RunSafeAsync(AtScanNearbyAsync); }, "Reads the values before and after the address and guesses what they are.");
            gridAtNearby = NewGrid();
            AddGridColumn(gridAtNearby, "Address", "Address");
            AddGridColumn(gridAtNearby, "Hex", "Hex");
            AddGridColumn(gridAtNearby, "Float", "As Float");
            AddGridColumn(gridAtNearby, "Text", "Text");
            AddGridColumn(gridAtNearby, "Guess", "Guess");
            AddGridColumn(gridAtNearby, "Shared", "Used by code (Shared?)");
            AddGridColumn(gridAtNearby, "Tested", "Tested");
            gridAtNearby.Columns["Guess"].FillWeight = 260;
            gridAtNearby.Columns["Shared"].FillWeight = 160;
            gridAtNearby.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                txtAtAddress.Text = Convert.ToString(gridAtNearby.Rows[e.RowIndex].Cells["Address"].Value);
                await RunSafeAsync(AtReadAsync);
            };
            AtAddExportButtons(nearBar, gridAtNearby, "NearbyMemory");
            AwAddNearbyLive(nearBar);
            AddButton(nearBar, "Selected To Test Queue", 165, delegate { AtQueueAddFromGrid(gridAtNearby, "Address", "Hex", true); },
                "Adds the selected rows to the Test Queue with suggested test values.");
            nearBar.Controls.Add(NewLabel("Double-click a row to test it. Yellow = your address."));
            nearPage.Controls.Add(gridAtNearby);
            nearPage.Controls.Add(nearBar);
            inner.TabPages.Add(nearPage);
            inner.TabPages.Add(AtBuildDiffPage());
            inner.TabPages.Add(AtBuildPointerPage());
            inner.TabPages.Add(AtBuildFilesPage());
            inner.TabPages.Add(AtBuildQueuePage());
            inner.TabPages.Add(AtBuildHistoryPage());
            inner.TabPages.Add(AwBuildWatchPage());
            atInnerTabs = inner;

            var notesPage = new TabPage("My Notes");
            var notesBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            notesBar.Controls.Add(NewLabel("What it does:"));
            txtAtNote = new TextBox { Width = 360 };
            notesBar.Controls.Add(txtAtNote);
            AddButton(notesBar, "Save Note", 90, AtAddNote, "Saves the address, original value, test value and your note.");
            AddButton(notesBar, "Delete Selected", 120, AtDeleteNotes, "Deletes the selected notes.");
            AddButton(notesBar, "Open Notes Folder", 135, delegate
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AtNotesPath));
                Process.Start(new ProcessStartInfo { FileName = Path.GetDirectoryName(AtNotesPath), UseShellExecute = true });
            }, "Notes are saved in Documents\\Mambo\\AddressTesterNotes.json.");
            gridAtNotes = NewGrid();
            AddGridColumn(gridAtNotes, "Address", "Address");
            AddGridColumn(gridAtNotes, "Original", "Original");
            AddGridColumn(gridAtNotes, "Tested", "Tested");
            AddGridColumn(gridAtNotes, "Note", "Note (edit)");
            AddGridColumn(gridAtNotes, "Tags", "Tags (edit)");
            AddGridColumn(gridAtNotes, "Function", "Code function");
            AddGridColumn(gridAtNotes, "Attachment", "Attachment");
            AddGridColumn(gridAtNotes, "Saved", "Saved");
            gridAtNotes.Columns["Note"].FillWeight = 250;
            gridAtNotes.ReadOnly = false;
            foreach (DataGridViewColumn c in gridAtNotes.Columns) c.ReadOnly = c.Name != "Note" && c.Name != "Tags";
            gridAtNotes.CellEndEdit += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || !(gridAtNotes.Rows[e.RowIndex].Tag is int)) return;
                int i = (int)gridAtNotes.Rows[e.RowIndex].Tag;
                if (i >= atNotes.Count) return;
                string text = Convert.ToString(gridAtNotes.Rows[e.RowIndex].Cells[e.ColumnIndex].Value) ?? "";
                if (gridAtNotes.Columns[e.ColumnIndex].Name == "Note") atNotes[i].Note = text;
                if (gridAtNotes.Columns[e.ColumnIndex].Name == "Tags") atNotes[i].Tags = text;
                AtSaveNotes();
            };
            CfAddNotesExtras(notesBar);
            AtAddExportButtons(notesBar, gridAtNotes, "AddressNotes");
            gridAtNotes.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
                if (gridAtNotes.Columns[e.ColumnIndex].Name == "Attachment") { CfOpenAttachment(Convert.ToString(gridAtNotes.Rows[e.RowIndex].Cells["Attachment"].Value)); return; }
                if (!gridAtNotes.Columns[e.ColumnIndex].ReadOnly) return;
                txtAtAddress.Text = Convert.ToString(gridAtNotes.Rows[e.RowIndex].Cells["Address"].Value);
            };
            notesPage.Controls.Add(gridAtNotes);
            notesPage.Controls.Add(notesBar);
            inner.TabPages.Add(notesPage);

            inner.TabPages.Add(AtBuildSettingsPage());
            if (txtAddress != null) txtAtAddress.Text = CleanHex(txtAddress.Text);
            AtUpdatePreview();
            AtLoadNotes();
            AtLoadQueue();
            FormClosing += AtOnFormClosing;
            return page;
        }

        private static FlowLayoutPanel NewRow(FlowLayoutPanel stack)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            stack.Controls.Add(row);
            return row;
        }

        private static Label NewLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Padding = new Padding(4, 7, 4, 0) };
        }

        private static DataGridView NewGrid()
        {
            return new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                ReadOnly = true,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                MinimumSize = new Size(120, 90)   // a grid with no height can't take rows ("No room is available to display rows")
            };
        }

        // ------------------------------------------------------------------ value helpers

        private static string AtFmt(float f)
        {
            if (float.IsNaN(f)) return "NaN";
            if (float.IsInfinity(f)) return f > 0 ? "inf" : "-inf";
            if (f != 0 && (Math.Abs(f) < 1e-4f || Math.Abs(f) >= 1e7f)) return f.ToString("G4", CultureInfo.InvariantCulture);
            return f.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static string AtDescribe(uint v)
        {
            return v.ToString("X8", CultureInfo.InvariantCulture) + " = " + AtFmt(UIntToFloat(v));
        }

        private uint AtParseValue()
        {
            string t = (txtAtValue.Text ?? "").Trim().Replace(" ", "");
            if (Convert.ToString(cmbAtMode.SelectedItem) == "Float")
            {
                float f;
                if (!float.TryParse(t.Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                    throw new FormatException("Test value is not a valid float.");
                return ParseHexUInt(FloatToHex(f));
            }
            t = CleanHex(t);
            if (t.Length == 0 || t.Length > 8 || !IsHexString(t))
                throw new FormatException("Test value must be 1 to 8 hex digits.");
            return ParseHexUInt(t.PadRight(8, '0'));
        }

        private void AtUpdatePreview()
        {
            if (lblAtPreview == null) return;
            try
            {
                lblAtPreview.Text = "-> " + AtDescribe(AtParseValue());
            }
            catch (FormatException)
            {
                lblAtPreview.Text = "invalid value";
            }
        }

        private uint AtGetAddress()
        {
            string t = CleanHex((txtAtAddress.Text ?? "").Replace(" ", ""));
            if (!IsEightHex(t)) throw new FormatException("Address must be 8 hex digits.");
            uint a = ParseHexUInt(t);
            if (a % 4 != 0) throw new FormatException("Address must end in 0, 4, 8 or C.");
            if (a < AtDataMin || a >= AtDataMax)
            {
                var answer = MessageBox.Show(this,
                    a.ToString("X8") + " is outside the normal game-data range (10000000-50000000).\nReading or writing there can freeze the Wii U. Continue?",
                    "Unusual address", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes) throw new OperationCanceledException("Cancelled.");
            }
            return a;
        }

        // ------------------------------------------------------------------ plugin commands

        private async Task<uint> AtRead32Async(uint address)
        {
            string reply = await SendCommandWithRetryAsync("READ32 " + address.ToString("X8", CultureInfo.InvariantCulture), 5000, null, 1);
            string hex = ExtractOkHex(reply);
            if (hex.Length != 8 || !IsHexString(hex)) throw new InvalidOperationException("READ32 failed: " + reply);
            return ParseHexUInt(hex);
        }

        private async Task AtWrite32Async(uint address, uint value)
        {
            // MiniGeckou v0.4.1 often closes the connection after a write without sending its "OK WROTE" line,
            // even though the write happened (Mambo's own Write shows the same empty reply). So only a real
            // "ERR ..." or a connection failure counts as an error.
            string reply = await SendCommandWithRetryAsync("WRITE32 " + address.ToString("X8", CultureInfo.InvariantCulture) + " " + value.ToString("X8", CultureInfo.InvariantCulture), 5000, null, 1);
            string r = (reply ?? "").Trim();
            if (r.StartsWith("ERR", StringComparison.OrdinalIgnoreCase) || r.StartsWith("FAILED", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("WRITE32 failed: " + r);
            AtAfterWrite(address, value);
        }

        private async Task<uint> AtCaptureOriginalAsync(uint address)
        {
            string key = address.ToString("X8", CultureInfo.InvariantCulture);
            string hex;
            if (!originalValuesByAddress.TryGetValue(key, out hex) || !IsEightHex(hex))
            {
                string saved;
                if (atSettings.RememberOriginals && atSavedOriginals.TryGetValue(key, out saved) && IsEightHex(saved))
                {
                    hex = saved;
                    originalValuesByAddress[key] = hex;
                    Log("Address Tester: using saved original " + key + " " + hex + " (from an earlier session)");
                    AtHistoryAdd(address, ParseHexUInt(hex), "original (saved)");
                }
                else
                {
                    uint v = await AtRead32Async(address);
                    hex = v.ToString("X8", CultureInfo.InvariantCulture);
                    originalValuesByAddress[key] = hex;
                    Log("Address Tester: captured original " + key + " " + hex);
                    AtHistoryAdd(address, v, "original captured");
                    if (atSettings.RememberOriginals) { atSavedOriginals[key] = hex; AtSaveOriginals(); }
                }
            }
            uint original = ParseHexUInt(hex);
            lblAtOriginal.Text = "Original: " + AtDescribe(original);
            return original;
        }

        private async Task AtShowCurrentAsync(uint address)
        {
            uint v = await AtRead32Async(address);
            lblAtCurrent.Text = "Current: " + AtDescribe(v);
        }

        // ------------------------------------------------------------------ actions

        private async Task AtReadAsync()
        {
            uint a = AtGetAddress();
            await AtCaptureOriginalAsync(a);
            await AtShowCurrentAsync(a);
            Log("Address Tester: read " + a.ToString("X8") + " -> " + lblAtCurrent.Text);
            AtAfterRead(a);
        }

        private async Task AtRestoreAsync()
        {
            uint a = AtGetAddress();
            string hex;
            if (!originalValuesByAddress.TryGetValue(a.ToString("X8"), out hex) || !IsEightHex(hex))
            {
                Log("Address Tester: no original captured for " + a.ToString("X8") + ". Press Read first.");
                return;
            }
            await AtWrite32Async(a, ParseHexUInt(hex));
            await AtShowCurrentAsync(a);
            Log("Address Tester: restored " + a.ToString("X8") + " to " + hex);
        }

        private async Task AtWriteOnceAsync()
        {
            uint a = AtGetAddress();
            uint v = AtParseValue();
            await AtCaptureOriginalAsync(a);
            if (!await AtConfirmRiskyAsync(a)) return;
            AtRememberTestValue(a);
            await AtWrite32Async(a, v);
            RegisterWriteLog(a.ToString("X8"), v.ToString("X8"));
            await AtReadbackAsync(a, v);
            AtScheduleAutoRestore(a);
            await AtShowCurrentAsync(a);
            Log("Address Tester: wrote " + AtDescribe(v) + " to " + a.ToString("X8"));
        }

        // Writes v and keeps it for ms milliseconds. Returns false when Stop was pressed.
        private async Task<bool> AtHoldAsync(uint address, uint value, int ms)
        {
            var sw = Stopwatch.StartNew();
            await AtWrite32Async(address, value);
            while (sw.ElapsedMilliseconds < ms)
            {
                if (atStop) return false;
                int left = ms - (int)sw.ElapsedMilliseconds;
                await Task.Delay(Math.Max(1, Math.Min(100, left)));
                if (atStop) return false;
                if (chkAtHold.Checked && sw.ElapsedMilliseconds < ms) await AtWrite32Async(address, value);
            }
            return !atStop;
        }

        private void AtBig(string text, Color back)
        {
            lblAtBig.Text = text;
            if (text.Length == 0)
            {
                lblAtBig.BackColor = lblAtBig.Parent != null ? lblAtBig.Parent.BackColor : SystemColors.Control;
            }
            else
            {
                lblAtBig.BackColor = back;
                lblAtBig.ForeColor = Color.Black;
            }
        }

        private async Task AtRunAsync(string name, Func<uint, uint, Task> body)
        {
            if (atRunning) return;
            uint a = AtGetAddress();
            uint original = await AtCaptureOriginalAsync(a);
            if (!await AtConfirmRiskyAsync(a)) return;
            AtRememberTestValue(a);

            atStop = false;
            atKeep = false;
            atRunning = true;
            atRunAddress = a;
            atRunOriginal = original;
            Log("Address Tester: " + name + " started on " + a.ToString("X8") + ". Watch the game.");
            AtHistoryAdd(a, original, name + " started");
            try
            {
                await body(a, original);
            }
            finally
            {
                atRunning = false;
                AtBig("", Color.Empty);
                try
                {
                    if (!atKeep)
                    {
                        await AtWrite32Async(a, original);
                        Log("Address Tester: " + name + " stopped, original " + AtDescribe(original) + " restored.");
                    }
                    else
                    {
                        Log("Address Tester: " + name + " stopped, current value kept.");
                    }
                    await AtShowCurrentAsync(a);
                }
                catch (Exception ex)
                {
                    Log("Address Tester: could not restore " + a.ToString("X8") + ": " + ex.Message);
                }
            }
        }

        private async Task AtFreezeAsync()
        {
            uint v = AtParseValue();
            await AtRunAsync("Freeze", async delegate (uint a, uint original)
            {
                AtBig("FROZEN at " + AtFmt(UIntToFloat(v)), Color.LightSkyBlue);
                bool oldHold = chkAtHold.Checked;
                chkAtHold.Checked = true;
                try
                {
                    while (await AtHoldAsync(a, v, 1000)) { }
                }
                finally
                {
                    chkAtHold.Checked = oldHold;
                }
            });
        }

        private async Task AtBlinkAsync()
        {
            uint v = AtParseValue();
            int ms = (int)numAtBlinkMs.Value;
            await AtRunAsync("Blink", async delegate (uint a, uint original)
            {
                while (true)
                {
                    AtBig("NEW   " + AtFmt(UIntToFloat(v)), Color.Orange);
                    if (!await AtHoldAsync(a, v, ms)) break;
                    AtBig("ORIGINAL   " + AtFmt(UIntToFloat(original)), Color.LightGreen);
                    if (!await AtHoldAsync(a, original, ms)) break;
                }
            });
        }

        private async Task AtSweepAsync()
        {
            float f0, f1;
            if (!float.TryParse(txtAtSweepFrom.Text.Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out f0) ||
                !float.TryParse(txtAtSweepTo.Text.Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out f1))
                throw new FormatException("Sweep From and To must be numbers.");
            int steps = (int)numAtSweepSteps.Value;
            int ms = (int)numAtSweepMs.Value;

            var values = new List<float>();
            for (int i = 0; i <= steps; i++) values.Add(f0 + (f1 - f0) * i / steps);
            if (chkAtSweepBack.Checked)
                for (int i = steps - 1; i >= 0; i--) values.Add(values[i]);

            await AtRunAsync("Sweep", async delegate (uint a, uint original)
            {
                for (int i = 0; i < values.Count; i++)
                {
                    uint h = ParseHexUInt(FloatToHex(values[i]));
                    AtBig(AtFmt(values[i]) + "   (" + h.ToString("X8") + ")   " + (i + 1) + "/" + values.Count, Color.Plum);
                    lblAtCurrent.Text = "Current: " + AtDescribe(h);
                    if (!await AtHoldAsync(a, h, ms)) return;
                }
            });
        }

        private void AtOnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!atRunning || atKeep) return;
            atStop = true;
            try
            {
                // Synchronous restore: the async path cannot finish while the window closes.
                using (var client = new TcpClient())
                {
                    if (!client.ConnectAsync(txtIp.Text.Trim(), (int)numPort.Value).Wait(2000)) return;
                    client.ReceiveTimeout = 2000;
                    using (NetworkStream stream = client.GetStream())
                    {
                        byte[] request = Encoding.ASCII.GetBytes("WRITE32 " + atRunAddress.ToString("X8") + " " + atRunOriginal.ToString("X8") + "\n");
                        stream.Write(request, 0, request.Length);
                        stream.Flush();
                        var buffer = new byte[256];
                        stream.Read(buffer, 0, buffer.Length);
                    }
                }
            }
            catch (Exception ex)
            {
                DebugWrite("ADDRESS TESTER CLOSE RESTORE", ex.ToString());
            }
        }

        // ------------------------------------------------------------------ nearby memory

        private async Task AtScanNearbyAsync()
        {
            uint a = AtGetAddress();
            uint span = (uint)numAtNearWords.Value * 4;
            uint start = a >= AtDataMin + span ? a - span : (a >= AtDataMin ? AtDataMin : a);
            uint length = (a - start) + span + 4;
            if (start + length > AtDataMax) length = AtDataMax - start;
            byte[] data = await DumpChunkBytesAsync(start, length, 30000);
            if (data == null || data.Length < 4) throw new InvalidOperationException("DUMP failed, see the log.");

            int n = data.Length / 4;
            var words = new uint[n];
            for (int i = 0; i < n; i++) words[i] = ReadUInt32BE(data, i * 4);
            string[] guesses = AtAnalyse(words);

            gridAtNearby.Rows.Clear();
            int selected = -1;
            for (int i = 0; i < n; i++)
            {
                uint ad = start + (uint)(i * 4);
                string label = CodeLabelFor(ad);
                string guess = (label != null ? "[" + label + "] " : "") + guesses[i] + AwValueNameSuffix(ad, words[i]);
                int r = gridAtNearby.Rows.Add(ad.ToString("X8"), words[i].ToString("X8"), AtFmt(UIntToFloat(words[i])), AtAscii(words[i]), guess, AtSharedText(ad), AtTestedText(ad.ToString("X8")));
                if (ad == a)
                {
                    selected = r;
                    gridAtNearby.Rows[r].DefaultCellStyle.BackColor = Color.Khaki;
                    gridAtNearby.Rows[r].DefaultCellStyle.ForeColor = Color.Black;
                }
            }
            if (selected >= 0) GridScrollTo(gridAtNearby, Math.Max(0, selected - 8));
            int tested = 0;
            foreach (DataGridViewRow row in gridAtNearby.Rows) if (Convert.ToString(row.Cells["Tested"].Value).Length > 0) tested++;
            Log("Address Tester: scanned " + start.ToString("X8") + " - " + (start + (uint)data.Length).ToString("X8") + " (" + tested + " of " + n + " values here already tested)");
        }

        private static string AtAscii(uint v)
        {
            var sb = new StringBuilder();
            for (int shift = 24; shift >= 0; shift -= 8)
            {
                int c = (int)((v >> shift) & 0xFF);
                if (c < 32 || c > 126) return "";
                sb.Append((char)c);
            }
            return sb.ToString();
        }

        private static bool AtPlausibleFloat(uint v)
        {
            if (v == 0) return true;
            float f = UIntToFloat(v);
            if (float.IsNaN(f) || float.IsInfinity(f)) return false;
            float abs = Math.Abs(f);
            return abs >= 1e-4f && abs <= 1e6f;
        }

        private static string[] AtAnalyse(uint[] words)
        {
            int n = words.Length;
            var kind = new string[n];
            var guess = new string[n];
            for (int i = 0; i < n; i++)
            {
                uint v = words[i];
                if (v == 0) kind[i] = "zero";
                else if (AtAscii(v).Length > 0) kind[i] = "text";
                else if (AtPlausibleFloat(v)) kind[i] = "float";
                else if (v >= AtDataMin && v < AtDataMax && v % 4 == 0) kind[i] = "ptr";
                else kind[i] = v < 0x10000 ? "int" : "other";
                guess[i] = "";
            }

            int k = 0;
            while (k < n)
            {
                if (kind[k] != "float") { k++; continue; }
                int j = k;
                while (j + 1 < n)
                {
                    if (kind[j + 1] == "float") j++;
                    else if (kind[j + 1] == "zero" && j + 2 < n && kind[j + 2] == "float") j += 2; // one 0.0 inside a group
                    else break;
                }
                int length = j - k + 1;
                bool allUnit = true;
                for (int m = k; m <= j; m++)
                {
                    float f = UIntToFloat(words[m]);
                    if (f < 0 || f > 1) allUnit = false;
                }
                string label;
                if (length == 3) label = "3 floats: maybe X/Y/Z (position, scale, speed)";
                else if (length == 4 && allUnit) label = "4 floats 0-1: maybe color R/G/B/A";
                else if (length == 4) label = "4 floats: maybe rotation or a rectangle";
                else if (length == 2) label = "2 floats: maybe min/max or X/Y";
                else if (length >= 9 && length <= 16) label = length + " floats: maybe a matrix (position/rotation)";
                else if (length > 1) label = length + " floats in a row: settings table?";
                else label = "float";
                for (int m = k; m <= j; m++) guess[m] = label;
                k = j + 1;
            }

            for (int i = 0; i < n; i++)
            {
                if (guess[i].Length > 0) continue;
                if (kind[i] == "ptr") guess[i] = "pointer to other data?";
                else if (kind[i] == "text") guess[i] = "text: " + AtAscii(words[i]);
                else if (kind[i] == "int") guess[i] = "small number (count / ID / flag?)";
            }
            return guess;
        }


        // ------------------------------------------------------------------ what else changed (snapshot diff)

        private ComboBox cmbAtDiffSize;
        private NumericUpDown numAtDiffWait, numAtPtrBack;
        private TextBox txtAtPtrStart, txtAtPtrEnd;
        private Label lblAtDiffProgress, lblAtPtrProgress;
        private DataGridView gridAtDiff, gridAtPtr;

        private const uint AtDumpChunk = 0x00100000; // 1 MB per DUMP command
        private const int AtMaxRows = 5000;

        private TabPage AtBuildDiffPage()
        {
            var page = new TabPage("What Else Changed");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            bar.Controls.Add(NewLabel("Check memory around address:"));
            cmbAtDiffSize = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
            cmbAtDiffSize.Items.AddRange(new object[] { "64 KB", "256 KB", "1 MB", "4 MB", "16 MB", "64 MB" });
            cmbAtDiffSize.SelectedItem = "1 MB";
            Tip(cmbAtDiffSize, "Bigger ranges find more, but every snapshot takes longer to download.");
            bar.Controls.Add(cmbAtDiffSize);
            bar.Controls.Add(NewLabel("wait"));
            numAtDiffWait = new NumericUpDown { Minimum = 100, Maximum = 30000, Increment = 250, Value = 1000, Width = 70 };
            Tip(numAtDiffWait, "How long the game runs with your value before the 'after' snapshot.");
            bar.Controls.Add(numAtDiffWait);
            bar.Controls.Add(NewLabel("ms"));
            AddButton(bar, "Run Change Test", 130, async delegate { await RunSafeAsync(AtDiffAsync); },
                "Takes 2 snapshots (to find values that change by themselves), writes the test value, takes a 3rd snapshot, then restores the original. Lists only what changed because of your value.");
            lblAtDiffProgress = NewLabel("Idle");
            bar.Controls.Add(lblAtDiffProgress);

            gridAtDiff = NewGrid();
            AddGridColumn(gridAtDiff, "Address", "Address");
            AddGridColumn(gridAtDiff, "Offset", "Offset from yours");
            AddGridColumn(gridAtDiff, "Before", "Before");
            AddGridColumn(gridAtDiff, "After", "After");
            AddGridColumn(gridAtDiff, "BeforeF", "Before (float)");
            AddGridColumn(gridAtDiff, "AfterF", "After (float)");
            gridAtDiff.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                txtAtAddress.Text = Convert.ToString(gridAtDiff.Rows[e.RowIndex].Cells["Address"].Value);
                await RunSafeAsync(AtReadAsync);
            };
            AtAddExportButtons(bar, gridAtDiff, "WhatElseChanged");
            page.Controls.Add(gridAtDiff);
            page.Controls.Add(bar);
            return page;
        }

        private uint AtSelectedDiffSize()
        {
            switch (Convert.ToString(cmbAtDiffSize.SelectedItem))
            {
                case "64 KB": return 0x10000;
                case "256 KB": return 0x40000;
                case "4 MB": return 0x400000;
                case "16 MB": return 0x1000000;
                case "64 MB": return 0x4000000;
                default: return 0x100000;
            }
        }

        private static void AtClampRange(uint center, uint size, out uint start, out uint length)
        {
            ulong half = size / 2;
            ulong s = center >= AtDataMin + half ? center - half : AtDataMin;
            if (s < AtDataMin) s = AtDataMin;
            ulong e = s + size;
            if (e > AtDataMax) { e = AtDataMax; s = e > size ? e - size : AtDataMin; if (s < AtDataMin) s = AtDataMin; }
            s &= ~3UL;
            start = (uint)s;
            length = (uint)((e - s) & ~3UL);
        }

        // Downloads a range in 1 MB DUMP commands. betweenChunks runs after every chunk (used to keep holding a value).
        private async Task<byte[]> AtDumpRangeAsync(uint start, uint length, string what, Label progress, Func<Task> betweenChunks)
        {
            var result = new byte[length];
            uint done = 0;
            while (done < length)
            {
                if (atStop) throw new OperationCanceledException("Stopped.");
                uint n = Math.Min(AtDumpChunk, length - done);
                byte[] part = await DumpChunkBytesAsync(start + done, n, 60000);
                if (part == null || part.Length < n)
                    throw new InvalidOperationException("DUMP failed at " + (start + done).ToString("X8") + ". Try a smaller range.");
                Buffer.BlockCopy(part, 0, result, (int)done, (int)n);
                done += n;
                progress.Text = what + " " + ((ulong)done * 100UL / length).ToString(CultureInfo.InvariantCulture) + "%";
                if (betweenChunks != null) await betweenChunks();
            }
            return result;
        }

        private async Task AtDiffAsync()
        {
            if (atRunning) return;
            uint a = AtGetAddress();
            uint v = AtParseValue();
            uint start, length;
            AtClampRange(a, AtSelectedDiffSize(), out start, out length);
            int waitMs = (int)numAtDiffWait.Value;
            uint original = await AtCaptureOriginalAsync(a);
            if (!await AtConfirmRiskyAsync(a)) return;

            atStop = false;
            atKeep = false;
            atRunning = true;
            atRunAddress = a;
            atRunOriginal = original;
            gridAtDiff.Rows.Clear();
            Log("Address Tester: change test on " + a.ToString("X8") + ", range " + start.ToString("X8") + " - " + (start + length).ToString("X8"));

            byte[] s1, s2, s3;
            try
            {
                AtBig("SNAPSHOT (original value)", Color.LightGreen);
                s1 = await AtDumpRangeAsync(start, length, "Snapshot 1/3 (before)", lblAtDiffProgress, null);
                await Task.Delay(waitMs);
                s2 = await AtDumpRangeAsync(start, length, "Snapshot 2/3 (noise check)", lblAtDiffProgress, null);

                AtBig("NEW   " + AtFmt(UIntToFloat(v)), Color.Orange);
                if (!await AtHoldAsync(a, v, waitMs)) throw new OperationCanceledException("Stopped.");
                Func<Task> hold = null;
                if (chkAtHold.Checked) hold = delegate { return AtWrite32Async(a, v); };
                s3 = await AtDumpRangeAsync(start, length, "Snapshot 3/3 (after change)", lblAtDiffProgress, hold);
            }
            finally
            {
                atRunning = false;
                AtBig("", Color.Empty);
                try
                {
                    if (!atKeep) await AtWrite32Async(a, original);
                    await AtShowCurrentAsync(a);
                }
                catch (Exception ex)
                {
                    Log("Address Tester: could not restore " + a.ToString("X8") + ": " + ex.Message);
                }
            }

            int changed = 0, noisy = 0, shown = 0;
            for (int i = 0; i + 3 < s1.Length; i += 4)
            {
                uint w1 = ReadUInt32BE(s1, i), w2 = ReadUInt32BE(s2, i), w3 = ReadUInt32BE(s3, i);
                uint ad = start + (uint)i;
                if (w1 != w2) { noisy++; continue; }
                if (w3 == w2 || ad == a) continue;
                changed++;
                if (shown >= AtMaxRows) continue;
                long off = (long)ad - a;
                gridAtDiff.Rows.Add(ad.ToString("X8"), (off >= 0 ? "+" : "-") + Math.Abs(off).ToString("X", CultureInfo.InvariantCulture),
                    w2.ToString("X8"), w3.ToString("X8"), AtFmt(UIntToFloat(w2)), AtFmt(UIntToFloat(w3)));
                shown++;
            }
            lblAtDiffProgress.Text = changed + " values changed because of your value" + (changed > shown ? " (first " + shown + " shown)" : "") +
                ", " + noisy + " ignored (they change by themselves)";
            Log("Address Tester: " + lblAtDiffProgress.Text);
        }

        // ------------------------------------------------------------------ who points here (pointer scan)

        private TabPage AtBuildPointerPage()
        {
            var page = new TabPage("Who Points Here");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            bar.Controls.Add(NewLabel("Search from"));
            txtAtPtrStart = new TextBox { Width = 90, Text = "auto" };
            Tip(txtAtPtrStart, "Start of the search range, or 'auto' for 8 MB before the address.");
            bar.Controls.Add(txtAtPtrStart);
            bar.Controls.Add(NewLabel("to"));
            txtAtPtrEnd = new TextBox { Width = 90, Text = "auto" };
            Tip(txtAtPtrEnd, "End of the search range, or 'auto' for 8 MB after the address.");
            bar.Controls.Add(txtAtPtrEnd);
            bar.Controls.Add(NewLabel("look back"));
            numAtPtrBack = new NumericUpDown { Minimum = 0, Maximum = 0x10000, Increment = 0x100, Hexadecimal = true, Value = 0x1000, Width = 70 };
            Tip(numAtPtrBack, "Finds pointers to your address or up to this many bytes before it (the start of the object your value is in).");
            bar.Controls.Add(numAtPtrBack);
            AddButton(bar, "Find Pointers", 110, async delegate { await RunSafeAsync(AtPointerScanAsync); },
                "Searches memory for values that point at (the object around) your address. These show which bigger structure owns it.");
            AddButton(bar, "Stop Pointer Scan", 135, delegate { atStop = true; }, "Stops the pointer scan.");
            lblAtPtrProgress = NewLabel("Idle");
            bar.Controls.Add(lblAtPtrProgress);

            gridAtPtr = NewGrid();
            AddGridColumn(gridAtPtr, "Location", "Pointer stored at");
            AddGridColumn(gridAtPtr, "Value", "Points to");
            AddGridColumn(gridAtPtr, "Offset", "Your address = target +");
            AddGridColumn(gridAtPtr, "Hint", "Hint");
            gridAtPtr.Columns["Hint"].FillWeight = 200;
            gridAtPtr.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                txtAtAddress.Text = Convert.ToString(gridAtPtr.Rows[e.RowIndex].Cells["Location"].Value);
                await RunSafeAsync(AtReadAsync);
            };
            AtAddExportButtons(bar, gridAtPtr, "WhoPointsHere");
            page.Controls.Add(gridAtPtr);
            page.Controls.Add(bar);
            return page;
        }

        private static uint AtParseRangeBox(string text, uint autoValue)
        {
            string t = CleanHex((text ?? "").Trim());
            if (t.Length == 0 || t.Equals("AUTO", StringComparison.OrdinalIgnoreCase)) return autoValue;
            if (!IsHexString(t) || t.Length > 8) throw new FormatException("Range must be hex or 'auto'.");
            return ParseHexUInt(t);
        }

        private async Task AtPointerScanAsync()
        {
            uint a = AtGetAddress();
            uint back = (uint)numAtPtrBack.Value;
            uint autoStart = a >= AtDataMin + 0x800000 ? a - 0x800000 : AtDataMin;
            uint autoEnd = a <= AtDataMax - 0x800000 ? a + 0x800000 : AtDataMax;
            uint start = AtParseRangeBox(txtAtPtrStart.Text, autoStart) & ~3u;
            uint end = AtParseRangeBox(txtAtPtrEnd.Text, autoEnd) & ~3u;
            if (start < AtDataMin) start = AtDataMin;
            if (end > AtDataMax) end = AtDataMax;
            if (end <= start) throw new FormatException("End must be after start.");
            uint lowTarget = a >= back ? a - back : 0;

            atStop = false;
            gridAtPtr.Rows.Clear();
            int found = 0;
            Log("Address Tester: pointer scan " + start.ToString("X8") + " - " + end.ToString("X8") + " for targets " + lowTarget.ToString("X8") + " - " + a.ToString("X8"));
            for (uint pos = start; pos < end;)
            {
                if (atStop) { Log("Address Tester: pointer scan stopped."); break; }
                uint n = Math.Min(AtDumpChunk, end - pos);
                byte[] part = await DumpChunkBytesAsync(pos, n, 60000);
                if (part == null)
                {
                    Log("Address Tester: could not read " + pos.ToString("X8") + ", skipped.");
                }
                else
                {
                    for (int i = 0; i + 3 < part.Length; i += 4)
                    {
                        uint w = ReadUInt32BE(part, i);
                        if (w < lowTarget || w > a || (w & 3) != 0) continue;
                        found++;
                        if (found > AtMaxRows) continue;
                        uint at = pos + (uint)i;
                        uint off = a - w;
                        string hint = off == 0 ? "points exactly at your address" : "your value is field +" + off.ToString("X") + " of the object at " + w.ToString("X8");
                        gridAtPtr.Rows.Add(at.ToString("X8"), w.ToString("X8"), "0x" + off.ToString("X"), hint);
                    }
                }
                pos += n;
                lblAtPtrProgress.Text = "Scanning " + ((ulong)(pos - start) * 100UL / (end - start)).ToString(CultureInfo.InvariantCulture) + "%, " + found + " found";
            }
            lblAtPtrProgress.Text = found + " pointers found" + (found > AtMaxRows ? " (first " + AtMaxRows + " shown)" : "");
            Log("Address Tester: " + lblAtPtrProgress.Text);
        }


        // ------------------------------------------------------------------ files loaded (needs MamboFileLog.wps, port 7334)

        private NumericUpDown numAtFilePort, numAtRecordSec;
        private TextBox txtAtFileFilter;
        private CheckBox chkAtFileLive, chkAtFileDedupe;
        private Label lblAtFileStatus;
        private DataGridView gridAtFiles;
        private System.Windows.Forms.Timer atFileTimer;
        private uint atFileNext;
        private bool atFileBusy;
        private string atLastFilePath = "";

        private sealed class AtFileLine
        {
            public uint Seq;
            public uint Ms;
            public string Mode;
            public string Path;
        }

        private TabPage AtBuildFilesPage()
        {
            var page = new TabPage("Files Loaded");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            bar.Controls.Add(NewLabel("FileLog port"));
            numAtFilePort = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 7334, Width = 70 };
            bar.Controls.Add(numAtFilePort);
            AddButton(bar, "Test FileLog", 100, async delegate { await RunSafeAsync(AtFilePingAsync); }, "Checks that MamboFileLog.wps is running on the Wii U.");
            AddButton(bar, "Show Recent", 100, async delegate { await RunSafeAsync(AtFileShowRecentAsync); }, "Shows the last files the game opened (up to 1024).");
            AddButton(bar, "Clear", 60, async delegate { await RunSafeAsync(AtFileClearAsync); }, "Empties the file list on the Wii U.");
            chkAtFileLive = new CheckBox { Text = "Live", AutoSize = true, Padding = new Padding(6, 4, 0, 0) };
            chkAtFileLive.CheckedChanged += delegate { atFileTimer.Enabled = chkAtFileLive.Checked; };
            Tip(chkAtFileLive, "Adds new files to the list every second while the game runs.");
            bar.Controls.Add(chkAtFileLive);
            chkAtFileDedupe = new CheckBox { Text = "Hide repeats", Checked = true, AutoSize = true, Padding = new Padding(6, 4, 0, 0) };
            Tip(chkAtFileDedupe, "Hides a file when it is opened again right after itself.");
            bar.Controls.Add(chkAtFileDedupe);
            bar.Controls.Add(NewLabel("Filter"));
            txtAtFileFilter = new TextBox { Width = 120 };
            Tip(txtAtFileFilter, "Only show paths containing this text, e.g. Course, Audio, Driver.");
            bar.Controls.Add(txtAtFileFilter);

            var bar2 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            bar2.Controls.Add(NewLabel("Record for"));
            numAtRecordSec = new NumericUpDown { Minimum = 2, Maximum = 300, Value = 15, Width = 60 };
            bar2.Controls.Add(numAtRecordSec);
            bar2.Controls.Add(NewLabel("seconds:"));
            AddButton(bar2, "Freeze Value + Record Files", 190, async delegate { await RunSafeAsync(AtFileRecordWithValueAsync); },
                "Freezes the test value at the address, records every file the game opens meanwhile (start a race or change menu now), then restores.");
            AddButton(bar2, "Record Only (no change)", 170, async delegate { await RunSafeAsync(AtFileRecordOnlyAsync); },
                "Records files without changing anything, to compare with the result above.");
            lblAtFileStatus = NewLabel("Needs MamboFileLog.wps on the Wii U.");
            bar2.Controls.Add(lblAtFileStatus);

            gridAtFiles = NewGrid();
            AddGridColumn(gridAtFiles, "Seq", "#");
            AddGridColumn(gridAtFiles, "Time", "Time (s)");
            AddGridColumn(gridAtFiles, "Mode", "Mode");
            AddGridColumn(gridAtFiles, "Path", "File");
            gridAtFiles.Columns["Path"].FillWeight = 500;
            gridAtFiles.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                string path = Convert.ToString(gridAtFiles.Rows[e.RowIndex].Cells["Path"].Value);
                if (!string.IsNullOrEmpty(path)) { Clipboard.SetText(path); Log("Copied: " + path); }
            };
            AtAddExportButtons(bar2, gridAtFiles, "FilesLoaded");
            page.Controls.Add(gridAtFiles);
            page.Controls.Add(bar2);
            page.Controls.Add(bar);

            atFileTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            atFileTimer.Tick += async delegate { await AtFileLiveTickAsync(); };
            return page;
        }

        private async Task<string> AtFileCommandAsync(string command, bool multiLine)
        {
            string ip = txtIp.Text.Trim();
            int port = (int)numAtFilePort.Value;
            return await Task.Run(async () =>
            {
                using (var client = new TcpClient())
                {
                    Task connect = client.ConnectAsync(ip, port);
                    if (await Task.WhenAny(connect, Task.Delay(4000)) != connect)
                        throw new TimeoutException("No answer on port " + port + ". Is MamboFileLog.wps in the plugins folder and the game running?");
                    await connect;
                    client.ReceiveTimeout = 8000;
                    using (NetworkStream stream = client.GetStream())
                    {
                        byte[] request = Encoding.ASCII.GetBytes(command + "\n");
                        await stream.WriteAsync(request, 0, request.Length);
                        var sb = new StringBuilder();
                        var buffer = new byte[65536];
                        while (true)
                        {
                            int n = stream.Read(buffer, 0, buffer.Length);
                            if (n <= 0) break;
                            sb.Append(Encoding.UTF8.GetString(buffer, 0, n));
                            string text = sb.ToString();
                            if (text.StartsWith("ERR", StringComparison.OrdinalIgnoreCase) && text.EndsWith("\n")) break;
                            if (!multiLine && text.EndsWith("\n")) break;
                            if (multiLine && text.IndexOf("END FILES", StringComparison.Ordinal) >= 0 && text.EndsWith("\n")) break;
                        }
                        return sb.ToString();
                    }
                }
            });
        }

        // Returns the file lines after `since` and sets next = the next sequence number.
        private async Task<List<AtFileLine>> AtFetchFilesAsync(uint since)
        {
            string reply = await AtFileCommandAsync("FILES " + since.ToString(CultureInfo.InvariantCulture), true);
            if (!reply.StartsWith("OK FILES", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("FileLog answered: " + reply.Trim());
            var result = new List<AtFileLine>();
            foreach (string raw in reply.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith("OK FILES", StringComparison.OrdinalIgnoreCase))
                {
                    string[] head = line.Split(' ');
                    for (int i = 0; i + 1 < head.Length; i++)
                        if (head[i] == "NEXT") uint.TryParse(head[i + 1], out atFileNext);
                    continue;
                }
                if (!line.StartsWith("F ")) continue;
                string[] parts = line.Split(new[] { ' ' }, 5);
                if (parts.Length < 5) continue;
                uint seq, ms;
                uint.TryParse(parts[1], out seq);
                uint.TryParse(parts[2], out ms);
                result.Add(new AtFileLine { Seq = seq, Ms = ms, Mode = parts[3], Path = parts[4] });
            }
            return result;
        }

        private int AtShowFiles(List<AtFileLine> lines, bool clearFirst)
        {
            if (clearFirst) { gridAtFiles.Rows.Clear(); atLastFilePath = ""; }
            string filter = (txtAtFileFilter.Text ?? "").Trim();
            int added = 0;
            foreach (AtFileLine f in lines)
            {
                if (filter.Length > 0 && f.Path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (chkAtFileDedupe.Checked && f.Path == atLastFilePath) continue;
                atLastFilePath = f.Path;
                gridAtFiles.Rows.Add(f.Seq, (f.Ms / 1000.0).ToString("0.00", CultureInfo.InvariantCulture), f.Mode, f.Path);
                added++;
            }
            if (gridAtFiles.Rows.Count > 0) GridScrollTo(gridAtFiles, gridAtFiles.Rows.Count - 1);
            return added;
        }

        private async Task AtFilePingAsync()
        {
            string reply = (await AtFileCommandAsync("PING", false)).Trim();
            lblAtFileStatus.Text = reply.StartsWith("OK", StringComparison.OrdinalIgnoreCase) ? "FileLog connected (" + reply + ")" : "Unexpected answer: " + reply;
            Log("Address Tester FileLog: " + reply);
        }

        private async Task AtFileShowRecentAsync()
        {
            List<AtFileLine> lines = await AtFetchFilesAsync(0);
            int shown = AtShowFiles(lines, true);
            lblAtFileStatus.Text = shown + " files shown (" + lines.Count + " in the log)";
        }

        private async Task AtFileClearAsync()
        {
            string reply = (await AtFileCommandAsync("CLEAR", false)).Trim();
            gridAtFiles.Rows.Clear();
            atLastFilePath = "";
            lblAtFileStatus.Text = "Cleared";
            Log("Address Tester FileLog: " + reply);
        }

        private async Task AtFileLiveTickAsync()
        {
            if (atFileBusy) return;
            atFileBusy = true;
            try
            {
                if (atFileNext == 0) await AtFetchFilesAsync(uint.MaxValue); // only learn the current position
                else
                {
                    List<AtFileLine> lines = await AtFetchFilesAsync(atFileNext);
                    if (AtShowFiles(lines, false) > 0) lblAtFileStatus.Text = "Live: " + gridAtFiles.Rows.Count + " files";
                }
            }
            catch (Exception ex)
            {
                chkAtFileLive.Checked = false;
                lblAtFileStatus.Text = "Live stopped: " + ex.Message;
            }
            finally
            {
                atFileBusy = false;
            }
        }

        private async Task AtFileRecordOnlyAsync()
        {
            await AtFetchFilesAsync(uint.MaxValue);
            uint mark = atFileNext;
            int seconds = (int)numAtRecordSec.Value;
            atStop = false;
            for (int left = seconds; left > 0 && !atStop; left--)
            {
                AtBig("RECORDING FILES   " + left + " s", Color.LightSkyBlue);
                await Task.Delay(1000);
            }
            AtBig("", Color.Empty);
            List<AtFileLine> lines = await AtFetchFilesAsync(mark);
            int shown = AtShowFiles(lines, true);
            lblAtFileStatus.Text = "Recorded without change: " + shown + " files";
            Log("Address Tester FileLog: " + lblAtFileStatus.Text);
        }

        private async Task AtFileRecordWithValueAsync()
        {
            uint v = AtParseValue();
            int seconds = (int)numAtRecordSec.Value;
            await AtFetchFilesAsync(uint.MaxValue); // check FileLog works before touching memory
            uint mark = atFileNext;
            List<AtFileLine> lines = null;

            await AtRunAsync("Freeze + record files", async delegate (uint a, uint original)
            {
                bool oldHold = chkAtHold.Checked;
                chkAtHold.Checked = true;
                try
                {
                    for (int left = seconds; left > 0; left--)
                    {
                        AtBig("FROZEN " + AtFmt(UIntToFloat(v)) + " - load something now   " + left + " s", Color.Orange);
                        if (!await AtHoldAsync(a, v, 1000)) break;
                    }
                }
                finally
                {
                    chkAtHold.Checked = oldHold;
                }
                lines = await AtFetchFilesAsync(mark);
            });

            if (lines != null)
            {
                int shown = AtShowFiles(lines, true);
                lblAtFileStatus.Text = "With value " + AtFmt(UIntToFloat(v)) + ": " + shown + " files opened";
                Log("Address Tester FileLog: " + lblAtFileStatus.Text);
            }
        }


        // ------------------------------------------------------------------ copy / save tables

        private void AtAddExportButtons(FlowLayoutPanel bar, DataGridView grid, string name)
        {
            AddButton(bar, "Copy Table", 90, delegate
            {
                string text = AtGridText(grid, '\t');
                if (text.Length == 0) { Log("Address Tester: table is empty."); return; }
                Clipboard.SetText(text);
                Log("Address Tester: copied " + grid.Rows.Count + " rows (" + name + ") to the clipboard.");
            }, "Copies the whole table (tab separated) so you can paste it in a chat, Notepad or Excel.");
            AddButton(bar, "Save TXT/CSV", 100, delegate
            {
                if (grid.Rows.Count == 0) { Log("Address Tester: table is empty."); return; }
                using (var dialog = new SaveFileDialog())
                {
                    dialog.Filter = "Text, tab separated (*.txt)|*.txt|CSV for Excel (*.csv)|*.csv";
                    dialog.FileName = name + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".txt";
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    bool csv = dialog.FilterIndex == 2 || dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
                    File.WriteAllText(dialog.FileName, AtGridText(grid, csv ? ',' : '\t'), new UTF8Encoding(false));
                    Log("Address Tester: saved " + grid.Rows.Count + " rows to " + dialog.FileName);
                }
            }, "Saves the whole table to a file.");
        }

        private static string AtGridText(DataGridView grid, char separator)
        {
            if (grid == null || grid.Rows.Count == 0) return "";
            var sb = new StringBuilder();
            var header = new List<string>();
            foreach (DataGridViewColumn column in grid.Columns) header.Add(AtCell(column.HeaderText, separator));
            sb.AppendLine(string.Join(separator.ToString(), header));
            foreach (DataGridViewRow row in grid.Rows)
            {
                var cells = new List<string>();
                foreach (DataGridViewCell cell in row.Cells) cells.Add(AtCell(Convert.ToString(cell.Value), separator));
                sb.AppendLine(string.Join(separator.ToString(), cells));
            }
            return sb.ToString();
        }

        private static string AtCell(string value, char separator)
        {
            value = value ?? "";
            if (separator == ',' && (value.IndexOf(',') >= 0 || value.IndexOf('"') >= 0))
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value.Replace('\t', ' ');
        }

        // ------------------------------------------------------------------ notes

        public sealed class AtNote
        {
            public string Address { get; set; }
            public string Original { get; set; }
            public string Tested { get; set; }
            public string Note { get; set; }
            public string Saved { get; set; }
            public string Tags { get; set; } = "";
            public string Function { get; set; } = "";
            public string Attachment { get; set; } = "";
        }

        private void AtLoadNotes()
        {
            atNotes.Clear();
            try
            {
                if (File.Exists(AtNotesPath))
                {
                    var loaded = JsonSerializer.Deserialize<List<AtNote>>(File.ReadAllText(AtNotesPath));
                    if (loaded != null) atNotes.AddRange(loaded);
                }
            }
            catch (Exception ex)
            {
                DebugWrite("ADDRESS TESTER NOTES LOAD", ex.ToString());
            }
            AtRefreshNotes();
        }

        private void AtSaveNotes()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AtNotesPath));
            File.WriteAllText(AtNotesPath, JsonSerializer.Serialize(atNotes, new JsonSerializerOptions { WriteIndented = true }));
        }

        private void AtRefreshNotes()
        {
            if (gridAtNotes == null) return;
            gridAtNotes.Rows.Clear();
            string filter = txtAtNoteFilter != null ? txtAtNoteFilter.Text.Trim() : "";
            for (int i = 0; i < atNotes.Count; i++)
            {
                AtNote note = atNotes[i];
                if (filter.Length > 0)
                {
                    string all = string.Join(" ", note.Address, note.Original, note.Tested, note.Note, note.Saved, note.Tags, note.Function, CodeLabelFor(IsEightHex(note.Address ?? "") ? ParseHexUInt(note.Address) : 0) ?? "");
                    if (all.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }
                int r = gridAtNotes.Rows.Add(note.Address, note.Original, note.Tested, note.Note, note.Tags, note.Function, note.Attachment, note.Saved);
                gridAtNotes.Rows[r].Tag = i;
            }
        }

        private void AtAddNote()
        {
            string address = CleanHex((txtAtAddress.Text ?? "").Trim());
            if (!IsEightHex(address)) throw new FormatException("Address must be 8 hex digits.");
            string original;
            originalValuesByAddress.TryGetValue(address, out original);
            string tested = "";
            try { tested = AtDescribe(AtParseValue()); } catch (FormatException) { }
            atNotes.Add(new AtNote
            {
                Address = address,
                Original = IsEightHex(original ?? "") ? AtDescribe(ParseHexUInt(original)) : "",
                Tested = tested,
                Note = (txtAtNote.Text ?? "").Trim(),
                Saved = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Tags = txtAtNoteTags != null ? txtAtNoteTags.Text.Trim() : "",
                Function = CfFunctionUsing(ParseHexUInt(address))
            });
            AtSaveNotes();
            AtRefreshNotes();
            txtAtNote.Clear();
            Log("Address Tester: note saved for " + address);
        }

        private void AtDeleteNotes()
        {
            var indexes = new List<int>();
            foreach (DataGridViewRow row in gridAtNotes.SelectedRows) if (row.Tag is int) indexes.Add((int)row.Tag);
            indexes.Sort();
            indexes.Reverse();
            foreach (int i in indexes)
                if (i >= 0 && i < atNotes.Count) atNotes.RemoveAt(i);
            AtSaveNotes();
            AtRefreshNotes();
        }
    }
}
