using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    // Round 1 (safety + bookkeeping) for the Address Tester:
    //  - Settings tab with an on/off switch per feature (saved to Documents\Mambo\AddressTesterSettings.json)
    //  - Restore All (button + F12 panic key)
    //  - Auto-restore after Write Once
    //  - Originals remembered across sessions
    //  - Risky-write warnings (code area, text, shared values)
    //  - Restore prompt after a connection drop or a Mambo restart
    //  - Readback check after Write Once
    //  - Timestamped history of every change (History tab + daily PokeLog file)
    public sealed partial class Form1
    {
        public sealed class AtSettingsData
        {
            public bool RememberOriginals { get; set; } = true;
            public bool PokeLog { get; set; } = true;
            public bool PanicHotkey { get; set; } = true;
            public int AutoRestoreSeconds { get; set; } = 0;
            public bool RememberLastTestValue { get; set; } = true;
            public bool RiskyWarnings { get; set; } = true;
            public int SharedThreshold { get; set; } = 20;
            public bool RestorePrompt { get; set; } = true;
            public bool Readback { get; set; } = true;
            public bool SharedColumn { get; set; } = true;
            public bool SkipNoEffect { get; set; } = true;
            public Dictionary<string, string> LastTestValues { get; set; } = new Dictionary<string, string>();
            // rounds 2-5
            public int WatchIntervalMs { get; set; } = 250;
            public List<string> RecentAddresses { get; set; } = new List<string>();
            public bool LiveNearby { get; set; } = true;
            public bool DragDrop { get; set; } = true;
            public bool AutoComplete { get; set; } = true;
            public bool CodeColors { get; set; } = true;
            public bool ShowWatchTab { get; set; } = true;
            public bool ShowFinderTab { get; set; } = true;
            public bool ShowCodesTab { get; set; } = true;
            public bool Shortcuts { get; set; } = true;
            public bool HoverInfo { get; set; } = true;
            public bool RememberWindow { get; set; } = true;
            public bool AutoApplyCodes { get; set; } = false;
            public string Profile { get; set; } = "Default";
            public string WindowBounds { get; set; } = "";
            public string LastTab { get; set; } = "";
        }

        private static Form1 atInstance;

        // Per-game data (notes, originals, queue, watch list, labels, codes...). "Default" = Documents\Mambo itself.
        private string AtDataDir
        {
            get
            {
                string p = atSettings != null ? (atSettings.Profile ?? "Default").Trim() : "Default";
                if (p.Length == 0 || p == "Default") return AtDir;
                foreach (char c in Path.GetInvalidFileNameChars()) p = p.Replace(c, '_');
                return Path.Combine(AtDir, "Profiles", p);
            }
        }

        private sealed class AtHistoryEntry
        {
            public string Time = "";
            public uint Address;
            public uint Value;
            public string Action = "";
        }

        private AtSettingsData atSettings = new AtSettingsData();
        private readonly Dictionary<string, string> atSavedOriginals = new Dictionary<string, string>();
        private readonly Dictionary<uint, uint> atChanged = new Dictionary<uint, uint>();   // address -> original, changed this session
        private readonly Dictionary<uint, uint> atPending = new Dictionary<uint, uint>();   // from a previous session / dropped connection
        private readonly Dictionary<uint, uint> atLastLogged = new Dictionary<uint, uint>();
        private readonly List<AtHistoryEntry> atHistory = new List<AtHistoryEntry>();
        private readonly HashSet<uint> atRiskAcknowledged = new HashSet<uint>();
        private readonly Dictionary<uint, int> atAutoTokens = new Dictionary<uint, int>();
        private System.Windows.Forms.Timer atConnTimer;
        private bool atWasConnected;
        private DataGridView gridAtHistory;
        private CheckBox chkAtHistoryOnly;
        private Label lblAtUsage;

        private static string AtDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mambo"); } }
        private static string AtSettingsPath { get { return Path.Combine(AtDir, "AddressTesterSettings.json"); } }
        private string AtOriginalsPath { get { return Path.Combine(AtDataDir, "AddressTesterOriginals.json"); } }
        private static string AtPendingPath { get { return Path.Combine(AtDir, "AddressTesterPending.json"); } }
        private static string AtPokeLogPath { get { return Path.Combine(AtDir, "PokeLog_" + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".txt"); } }

        // ------------------------------------------------------------------ load / save

        private void AtLoadSafetyData()
        {
            try
            {
                if (File.Exists(AtSettingsPath))
                {
                    AtSettingsData s = JsonSerializer.Deserialize<AtSettingsData>(File.ReadAllText(AtSettingsPath));
                    if (s != null) atSettings = s;
                    if (atSettings.LastTestValues == null) atSettings.LastTestValues = new Dictionary<string, string>();
                }
                AtLoadSavedOriginals();
                if (File.Exists(AtPendingPath))
                {
                    var p = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(AtPendingPath));
                    if (p != null)
                        foreach (var kv in p)
                            if (IsEightHex(kv.Key) && IsEightHex(kv.Value)) atPending[ParseHexUInt(kv.Key)] = ParseHexUInt(kv.Value);
                }
            }
            catch (Exception ex)
            {
                DebugWrite("ADDRESS TESTER SAFETY LOAD", ex.ToString());
            }
        }

        private void AtLoadSavedOriginals()
        {
            atSavedOriginals.Clear();
            try
            {
                if (File.Exists(AtOriginalsPath))
                {
                    var o = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(AtOriginalsPath));
                    if (o != null) foreach (var kv in o) atSavedOriginals[kv.Key] = kv.Value;
                }
            }
            catch (Exception ex)
            {
                DebugWrite("ADDRESS TESTER ORIGINALS LOAD", ex.ToString());
            }
        }

        private void AtSaveJson(string path, object data)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                DebugWrite("ADDRESS TESTER SAVE " + Path.GetFileName(path), ex.ToString());
            }
        }

        private void AtSaveSettings() { AtSaveJson(AtSettingsPath, atSettings); }
        private void AtSaveOriginals() { AtSaveJson(AtOriginalsPath, atSavedOriginals); }

        private void AtSavePending()
        {
            var all = new Dictionary<string, string>();
            foreach (var kv in atPending) all[kv.Key.ToString("X8")] = kv.Value.ToString("X8");
            foreach (var kv in atChanged) all[kv.Key.ToString("X8")] = kv.Value.ToString("X8");
            AtSaveJson(AtPendingPath, all);
        }

        // ------------------------------------------------------------------ hooks called from AddressTester.cs

        private bool AtTryGetOriginal(uint address, out uint original)
        {
            original = 0;
            string hex;
            if (!originalValuesByAddress.TryGetValue(address.ToString("X8"), out hex) || !IsEightHex(hex)) return false;
            original = ParseHexUInt(hex);
            return true;
        }

        // Called after every successful WRITE32 from the tester (also the constant rewrites of Hold).
        private void AtAfterWrite(uint address, uint value)
        {
            uint original;
            bool hasOriginal = AtTryGetOriginal(address, out original);
            bool membershipChanged = false;
            if (hasOriginal && value == original)
            {
                membershipChanged = atChanged.Remove(address) | atPending.Remove(address);
            }
            else if (hasOriginal && !atChanged.ContainsKey(address))
            {
                atChanged[address] = original;
                membershipChanged = true;
            }
            if (membershipChanged) AtSavePending();

            uint last;
            if (!atLastLogged.TryGetValue(address, out last) || last != value)
            {
                atLastLogged[address] = value;
                AtHistoryAdd(address, value, hasOriginal && value == original ? "restored" : "written");
            }
        }

        private void AtHistoryAdd(uint address, uint value, string action)
        {
            var entry = new AtHistoryEntry
            {
                Time = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
                Address = address,
                Value = value,
                Action = action
            };
            atHistory.Add(entry);
            if (atHistory.Count > 5000) atHistory.RemoveRange(0, 1000);

            if (atSettings.PokeLog)
            {
                try
                {
                    Directory.CreateDirectory(AtDir);
                    File.AppendAllText(AtPokeLogPath, entry.Time + "  " + address.ToString("X8") + "  " + value.ToString("X8") +
                        "  " + AtFmt(UIntToFloat(value)) + "  " + action + Environment.NewLine);
                }
                catch (Exception ex)
                {
                    DebugWrite("POKE LOG", ex.ToString());
                }
            }
            if (gridAtHistory != null && AtHistoryMatches(entry)) AtHistoryShowRow(entry, true);
        }

        private bool AtHistoryMatches(AtHistoryEntry e)
        {
            if (chkAtHistoryOnly == null || !chkAtHistoryOnly.Checked) return true;
            string current = CleanHex(txtAtAddress != null ? txtAtAddress.Text : "");
            return IsEightHex(current) && ParseHexUInt(current) == e.Address;
        }

        private void AtHistoryShowRow(AtHistoryEntry e, bool scroll)
        {
            // A grid on a hidden tab can throw "No room is available to display rows". The history is only a display,
            // so that must never stop a write, a code or a scan.
            try
            {
                gridAtHistory.Rows.Add(e.Time, e.Address.ToString("X8"), e.Value.ToString("X8"), AtFmt(UIntToFloat(e.Value)), e.Action);
                if (scroll && gridAtHistory.Rows.Count > 0) GridScrollTo(gridAtHistory, gridAtHistory.Rows.Count - 1);
            }
            catch (InvalidOperationException ex) { DebugWrite("HISTORY ROW", ex.Message); }
        }

        private void AtHistoryRefresh()
        {
            if (gridAtHistory == null) return;
            gridAtHistory.Rows.Clear();
            foreach (AtHistoryEntry e in atHistory)
                if (AtHistoryMatches(e)) AtHistoryShowRow(e, false);
            if (gridAtHistory.Rows.Count > 0) GridScrollTo(gridAtHistory, gridAtHistory.Rows.Count - 1);
        }

        // Called after Read in the Address Tester.
        private void AtAfterRead(uint address)
        {
            AwRememberAddress(address);
            if (lblAtUsage != null) lblAtUsage.Text = AtUsageText(address);
            if (atSettings.RememberLastTestValue)
            {
                string saved;
                if (atSettings.LastTestValues.TryGetValue(address.ToString("X8"), out saved) && saved.IndexOf('|') > 0)
                {
                    string[] parts = saved.Split(new[] { '|' }, 2);
                    cmbAtMode.SelectedItem = parts[0] == "Float" ? "Float" : "Hex";
                    txtAtValue.Text = parts[1];
                }
            }
        }

        private void AtRememberTestValue(uint address)
        {
            if (!atSettings.RememberLastTestValue) return;
            atSettings.LastTestValues[address.ToString("X8")] = Convert.ToString(cmbAtMode.SelectedItem) + "|" + txtAtValue.Text.Trim();
            AtSaveSettings();
        }

        // Returns false when the user cancels after a warning.
        private async Task<bool> AtConfirmRiskyAsync(uint address)
        {
            if (!atSettings.RiskyWarnings || atRiskAcknowledged.Contains(address)) return true;
            var reasons = new List<string>();
            if (address < AtDataMin) reasons.Add("it is in the game's code area, not in data");
            try
            {
                uint current = await AtRead32Async(address);
                string text = AtAscii(current);
                if (text.Length > 0) reasons.Add("its value looks like text (\"" + text + "\"), probably part of a name");
            }
            catch (InvalidOperationException) { }
            int uses = CodeUseCount(address);
            if (uses >= atSettings.SharedThreshold) reasons.Add("the game code reads it in " + uses + " places, so it is probably a shared value (changing it changes all of them)");
            if (reasons.Count == 0) return true;

            DialogResult answer = MessageBox.Show(this,
                "Careful with " + address.ToString("X8") + ":\n\n- " + string.Join("\n- ", reasons) + "\n\nChange it anyway?",
                "Risky address", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes) { Log("Address Tester: cancelled change of " + address.ToString("X8") + "."); return false; }
            atRiskAcknowledged.Add(address);
            return true;
        }

        private async Task AtReadbackAsync(uint address, uint expected)
        {
            if (!atSettings.Readback) return;
            uint back = await AtRead32Async(address);
            if (back != expected)
            {
                Log("Address Tester: " + address.ToString("X8") + " did not stick - it reads " + AtDescribe(back) +
                    ". The game may rewrite it every frame: try Freeze, or Hold with Blink.");
                AtHistoryAdd(address, back, "did not stick");
            }
        }

        private void AtScheduleAutoRestore(uint address)
        {
            int seconds = atSettings.AutoRestoreSeconds;
            if (seconds <= 0) return;
            int token;
            atAutoTokens.TryGetValue(address, out token);
            token++;
            atAutoTokens[address] = token;
            AtAutoRestoreLater(address, token, seconds);
        }

        private async void AtAutoRestoreLater(uint address, int token, int seconds)
        {
            await Task.Delay(seconds * 1000);
            int now;
            if (!atAutoTokens.TryGetValue(address, out now) || now != token || atRunning) return;
            uint original;
            if (!atChanged.TryGetValue(address, out original)) return;
            try
            {
                await AtWrite32Async(address, original);
                Log("Address Tester: auto-restored " + address.ToString("X8") + " after " + seconds + " s.");
            }
            catch (Exception ex)
            {
                Log("Address Tester: auto-restore of " + address.ToString("X8") + " failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ restore all / reconnect

        private async Task AtRestoreAllAsync()
        {
            McStopEngine("Restore All");
            ChtStopEngine("Restore All");
            atKeep = false;
            atStop = true;
            for (int waited = 0; atRunning && waited < 3000; waited += 50) await Task.Delay(50);

            var all = new Dictionary<uint, uint>(atPending);
            foreach (var kv in atChanged) all[kv.Key] = kv.Value;
            if (all.Count == 0) { Log("Address Tester: nothing to restore."); return; }

            int ok = 0, failed = 0;
            foreach (var kv in all.OrderBy(delegate (KeyValuePair<uint, uint> p) { return p.Key; }))
            {
                try { await AtWrite32Async(kv.Key, kv.Value); atChanged.Remove(kv.Key); atPending.Remove(kv.Key); ok++; }
                catch (Exception ex) { failed++; Log("Address Tester: could not restore " + kv.Key.ToString("X8") + ": " + ex.Message); }
            }
            AtSavePending();
            Log("Address Tester: restored " + ok + " values" + (failed > 0 ? ", " + failed + " failed" : "") + ".");
        }

        private async void AtRestoreAllSafe()
        {
            try { await AtRestoreAllAsync(); }
            catch (Exception ex) { Log("Address Tester: Restore All failed: " + ex.Message); }
        }

        private void AtConnTick()
        {
            bool now = memoryConnected;
            if (now && !atWasConnected) { AtOnConnected(); McOnConnected(); }
            atWasConnected = now;
        }

        private void AtOnConnected()
        {
            if (!atSettings.RestorePrompt || atPending.Count == 0) return;
            DialogResult answer = MessageBox.Show(this,
                atPending.Count + " value(s) changed by the Address Tester were not put back (MIYABI closed or the connection dropped).\n\n" +
                "Restore them now?\n\n(No = forget them. After a console restart they are usually back to normal anyway.)",
                "Restore values?", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes) AtRestoreAllSafe();
            else { atPending.Clear(); AtSavePending(); }
        }

        private void AtInstallSafety()
        {
            atInstance = this;
            AtLoadSafetyData();
            KeyPreview = true;
            KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (atSettings.PanicHotkey && e.KeyCode == Keys.F12)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    Log("Address Tester: F12 - restoring everything.");
                    AtRestoreAllSafe();
                }
            };
            atConnTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            atConnTimer.Tick += delegate { AtConnTick(); };
            atConnTimer.Start();
        }

        // ------------------------------------------------------------------ pages

        private TabPage AtBuildHistoryPage()
        {
            var page = new TabPage("History");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            chkAtHistoryOnly = new CheckBox { Text = "Only the current address", AutoSize = true, Padding = new Padding(4, 6, 8, 0) };
            chkAtHistoryOnly.CheckedChanged += delegate { AtHistoryRefresh(); };
            bar.Controls.Add(chkAtHistoryOnly);
            AddButton(bar, "Refresh", 70, AtHistoryRefresh, "Shows the history again with the filter applied.");
            gridAtHistory = NewGrid();
            AddGridColumn(gridAtHistory, "Time", "Time");
            AddGridColumn(gridAtHistory, "Address", "Address");
            AddGridColumn(gridAtHistory, "Value", "Value");
            AddGridColumn(gridAtHistory, "Float", "As float");
            AddGridColumn(gridAtHistory, "Action", "What");
            AtAddExportButtons(bar, gridAtHistory, "History");
            AddButton(bar, "Open Today's Poke Log", 160, delegate
            {
                if (!File.Exists(AtPokeLogPath)) { Log("Address Tester: no poke log yet today."); return; }
                Process.Start(new ProcessStartInfo { FileName = AtPokeLogPath, UseShellExecute = true });
            }, "Every change with its time, saved per day in Documents\\Mambo. Handy to match with phone videos.");
            gridAtHistory.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                txtAtAddress.Text = Convert.ToString(gridAtHistory.Rows[e.RowIndex].Cells["Address"].Value);
            };
            page.Controls.Add(gridAtHistory);
            page.Controls.Add(bar);
            return page;
        }

        private TabPage AtBuildSettingsPage()
        {
            var page = new TabPage("Settings");
            var stack = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(8) };
            page.Controls.Add(stack);

            Func<string, string, bool, Action<bool>, CheckBox> add = delegate (string text, string tip, bool value, Action<bool> set)
            {
                var c = new CheckBox { Text = text, Checked = value, AutoSize = true, Margin = new Padding(3, 4, 3, 4) };
                Tip(c, tip);
                c.CheckedChanged += delegate { set(c.Checked); AtSaveSettings(); };
                stack.Controls.Add(c);
                return c;
            };

            stack.Controls.Add(new Label { Text = "Safety", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 4, 3, 2) });
            add("F12 = restore everything (panic key)", "Press F12 anywhere in MIYABI to stop tests and put every changed value back.", atSettings.PanicHotkey, delegate (bool v) { atSettings.PanicHotkey = v; });
            add("Warn before risky changes (code area, text, shared values)", "Asks before changing an address that looks dangerous. Asked once per address per session.", atSettings.RiskyWarnings, delegate (bool v) { atSettings.RiskyWarnings = v; });
            var shared = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(20, 0, 0, 0) };
            shared.Controls.Add(NewLabel("Count as shared when read in at least"));
            var numShared = new NumericUpDown { Minimum = 3, Maximum = 500, Value = Math.Max(3, Math.Min(500, atSettings.SharedThreshold)), Width = 60 };
            numShared.ValueChanged += delegate { atSettings.SharedThreshold = (int)numShared.Value; AtSaveSettings(); };
            shared.Controls.Add(numShared);
            shared.Controls.Add(NewLabel("places (needs Load Code in the Code tab)"));
            stack.Controls.Add(shared);
            add("Check that Write Once really changed the value (readback)", "Reads the address after Write Once and tells you when the game put its own value back.", atSettings.Readback, delegate (bool v) { atSettings.Readback = v; });
            add("Offer to restore values after a dropped connection or a MIYABI restart", "Remembers changed values on disk and asks to put them back the next time MIYABI connects.", atSettings.RestorePrompt, delegate (bool v) { atSettings.RestorePrompt = v; });
            var auto = new FlowLayoutPanel { AutoSize = true };
            auto.Controls.Add(NewLabel("Auto-restore after Write Once after"));
            var numAuto = new NumericUpDown { Minimum = 0, Maximum = 3600, Value = Math.Max(0, Math.Min(3600, atSettings.AutoRestoreSeconds)), Width = 60 };
            Tip(numAuto, "0 = off. Otherwise the original value comes back by itself after this many seconds.");
            numAuto.ValueChanged += delegate { atSettings.AutoRestoreSeconds = (int)numAuto.Value; AtSaveSettings(); };
            auto.Controls.Add(numAuto);
            auto.Controls.Add(NewLabel("seconds (0 = off)"));
            stack.Controls.Add(auto);

            stack.Controls.Add(new Label { Text = "Remembering", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 10, 3, 2) });
            add("Remember original values across sessions", "Restore Original keeps working after closing MIYABI. Saved in Documents\\Mambo\\AddressTesterOriginals.json.", atSettings.RememberOriginals, delegate (bool v) { atSettings.RememberOriginals = v; });
            add("Remember the last test value per address", "When you Read an address again, its last test value is filled in.", atSettings.RememberLastTestValue, delegate (bool v) { atSettings.RememberLastTestValue = v; });
            add("Write every change to a daily poke log file", "Documents\\Mambo\\PokeLog_<date>.txt, with the time of each change.", atSettings.PokeLog, delegate (bool v) { atSettings.PokeLog = v; });

            stack.Controls.Add(new Label { Text = "Finding", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 10, 3, 2) });
            add("Show how often the game code reads each value (Shared? column)", "Needs Load Code in the Code tab. Shown in Nearby Memory, Values In Function and next to Read.", atSettings.SharedColumn, delegate (bool v) { atSettings.SharedColumn = v; });
            add("Test Queue skips addresses already marked 'No effect'", "Addresses you marked Nothing in the Test Queue or noted as 'No effect' are not added again.", atSettings.SkipNoEffect, delegate (bool v) { atSettings.SkipNoEffect = v; });

            CfAddExtraSettings(stack);

            var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
            AddButton(buttons, "Stop + Restore All", 140, AtRestoreAllSafe, "Same as F12: puts every changed value back.");
            AddButton(buttons, "Forget Saved Originals", 160, delegate
            {
                if (MessageBox.Show(this, "Forget all saved original values? (Use this after a game update.)", "Forget originals", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                atSavedOriginals.Clear();
                AtSaveOriginals();
                Log("Address Tester: saved originals forgotten.");
            }, "Clears the remembered originals, e.g. after a game update.");
            AddButton(buttons, "Open MIYABI Folder", 130, delegate
            {
                Directory.CreateDirectory(AtDir);
                Process.Start(new ProcessStartInfo { FileName = AtDir, UseShellExecute = true });
            }, "Opens Documents\\Mambo with notes, logs, caches and settings.");
            stack.Controls.Add(buttons);
            return page;
        }
    }
}
