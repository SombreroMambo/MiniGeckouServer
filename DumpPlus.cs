using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v18.1 - "Big Dumps" tab.
    //  - Region list from the Wii U (MODULES + MEMMAP) plus ready-made ranges, tick what you want.
    //  - Dump Everything: code first (it never changes), then data, in 16 MB pieces, straight to files.
    //    Unreadable holes are filled with zeros and written in the manifest. Progress, speed, time left, Stop.
    //  - Every dump gets its own folder with manifest.txt (title, time, modules, ranges, holes). Optional ZIP.
    //  - Offline tools on dump files: compare two dumps (changed / unchanged / bigger / smaller / equal),
    //    several rounds like the Finder, and text search (ASCII + UTF-16).
    // Works with the MiniGeckou v5 and v6 plugins (uses DUMPBIN, MODULES, MEMMAP, TITLE).
    public sealed partial class Form1
    {
        private DataGridView gridBd;
        private TextBox txtBdLabel, txtBdCustomStart, txtBdCustomEnd;
        private CheckBox chkBdZip, chkBdSkipZero;
        private ProgressBar progressBd;
        private Label lblBd;
        private volatile bool bdStop;
        private const uint BdChunk = 0x01000000;   // 16 MB = the plugin's DUMPBIN limit
        private List<string> bdModuleLines = new List<string>();

        private string BdRoot { get { return Path.Combine(AtDataDir, "Dumps"); } }

        private TabPage BdBuildTab()
        {
            var page = new TabPage("Big Dumps");
            var tabs = new TabControl { Dock = DockStyle.Fill };
            tabs.TabPages.Add(BdBuildDumpPage());
            tabs.TabPages.Add(BdBuildComparePage());
            tabs.TabPages.Add(BdBuildTextPage());
            page.Controls.Add(tabs);
            return page;
        }

        // ================================================================== dumping

        private TabPage BdBuildDumpPage()
        {
            var page = new TabPage("Dump");

            var bar1 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar1, "Read Regions from Wii U", 165, async delegate { await RunSafeAsync(BdRefreshAsync); }, "Asks the plugin which modules (game + system) and memory areas exist, and fills the list.");
            bar1.Controls.Add(NewLabel("Tick:"));
            AddButton(bar1, "Everything", 85, delegate { BdTick(r => true); }, "Ticks every row (code + data). Big: up to about 1.2 GB.");
            AddButton(bar1, "Game Code", 85, delegate { BdTick(r => BdKind(r) == "Game code"); }, "Only the game's own code (.rpx). Small, and it never changes.");
            AddButton(bar1, "Game Code + Data", 120, delegate { BdTick(r => BdKind(r) == "Game code" || BdKind(r) == "Game data" || BdKind(r) == "Heap"); }, "The game's code, its data section and the big game memory (heap). The 'whole game' dump.");
            AddButton(bar1, "Heap Only", 80, delegate { BdTick(r => BdKind(r) == "Heap"); }, "Only the big game memory (10000000-50000000 area): positions, health, money, objects.");
            AddButton(bar1, "All Modules", 90, delegate { BdTick(r => BdKind(r).EndsWith("code") || BdKind(r).EndsWith("data")); }, "Code + data of the game AND every system library.");
            AddButton(bar1, "None", 55, delegate { BdTick(r => false); }, "Unticks everything.");

            var bar2 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            bar2.Controls.Add(NewLabel("Ready-made:"));
            cmbBdPreset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
            Tip(cmbBdPreset, "Ranges that work for every Wii U game, plus the presets you saved for THIS game (marked with *).");
            bar2.Controls.Add(cmbBdPreset);
            AddButton(bar2, "Add", 45, delegate { BdAddPreset(); }, "Adds the chosen ranges to the list (ticked).");
            AddButton(bar2, "Save Ticked as Game Preset", 175, async delegate { await RunSafeAsync(BdSavePresetAsync); },
                "Saves the ticked rows under a name, only for the game that is running now (found by its title ID).");
            AddButton(bar2, "Delete Game Preset", 130, delegate { BdDeletePreset(); }, "Deletes the chosen * preset.");
            bar2.Controls.Add(NewLabel("Own range:"));
            txtBdCustomStart = new TextBox { Width = 85, Font = new Font("Consolas", 9.5f), Text = "10000000" };
            txtBdCustomEnd = new TextBox { Width = 85, Font = new Font("Consolas", 9.5f), Text = "11000000" };
            bar2.Controls.Add(txtBdCustomStart);
            bar2.Controls.Add(NewLabel("to"));
            bar2.Controls.Add(txtBdCustomEnd);
            AddButton(bar2, "Add Own", 70, delegate
            {
                string s = CleanHex(txtBdCustomStart.Text), e = CleanHex(txtBdCustomEnd.Text);
                if (!IsEightHex(s) || !IsEightHex(e) || ParseHexUInt(e) <= ParseHexUInt(s)) throw new FormatException("Start and end must be 8 hex digits, end bigger than start.");
                BdAddRow(true, "Own range", ParseHexUInt(s), ParseHexUInt(e), "Own");
            }, "Adds your own start-end range.");
            AddButton(bar2, "Remove", 65, delegate { foreach (DataGridViewRow r in gridBd.SelectedRows) gridBd.Rows.Remove(r); BdUpdateTotal(); }, "Removes the selected rows.");

            var bar3 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            bar3.Controls.Add(NewLabel("Name for this dump:"));
            txtBdLabel = new TextBox { Width = 160, Text = "freeroam" };
            Tip(txtBdLabel, "Goes into the folder name, like 'freeroam', 'before_buy', 'after_buy', 'top_of_stairs'.");
            bar3.Controls.Add(txtBdLabel);
            chkBdSkipZero = new CheckBox { Text = "Skip ranges the Wii U can't read", Checked = true, AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
            Tip(chkBdSkipZero, "Uses the memory map, so holes are skipped instead of filled with zeros (smaller files). Needs 'Read Regions' first.");
            bar3.Controls.Add(chkBdSkipZero);
            chkBdZip = new CheckBox { Text = "Make a ZIP when done", Checked = false, AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
            Tip(chkBdZip, "Packs the folder into one .zip (much smaller, empty memory packs well). Easy to upload.");
            bar3.Controls.Add(chkBdZip);
            AddButton(bar3, "Dump Ticked", 105, async delegate { await RunSafeAsync(BdDumpAsync); }, "Dumps every ticked row into a new folder. Code goes first, then data.");
            AddButton(bar3, "Stop Dump", 85, delegate { bdStop = true; }, "Stops after the current 16 MB piece. What's done so far is kept.");
            AddButton(bar3, "Open Dumps Folder", 130, delegate { Directory.CreateDirectory(BdRoot); System.Diagnostics.Process.Start("explorer.exe", BdRoot); }, "Opens Documents\\Mambo\\Dumps.");

            var prog = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(4) };
            prog.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            prog.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            progressBd = new ProgressBar { Dock = DockStyle.Fill, Height = 22, Minimum = 0, Maximum = 1000 };
            lblBd = new Label { AutoSize = true, Text = "Click 'Read Regions from Wii U' first (game running).", Padding = new Padding(8, 3, 0, 0) };
            prog.Controls.Add(progressBd, 0, 0);
            prog.Controls.Add(lblBd, 1, 0);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Tip: code never changes, so a code + data dump is like one photo of the game. The data part takes a few minutes: stand still in free roam while it runs. " +
                       "Speed is about 2-6 MB per second over Wi-Fi (a LAN adapter is faster). Each dump goes into its own folder with manifest.txt."
            };

            gridBd = LtEditGrid();
            gridBd.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On", HeaderText = "Dump", FillWeight = 35 });
            LtTextCol(gridBd, "Name", "Name", 170);
            LtTextCol(gridBd, "Start", "Start", 70);
            LtTextCol(gridBd, "End", "End", 70);
            LtTextCol(gridBd, "Size", "Size", 60);
            LtTextCol(gridBd, "Kind", "Kind", 80);
            gridBd.Columns["Size"].ReadOnly = true;
            gridBd.Columns["Kind"].ReadOnly = true;
            gridBd.CellValueChanged += delegate { BdUpdateTotal(); };
            gridBd.CurrentCellDirtyStateChanged += delegate { if (gridBd.IsCurrentCellDirty) gridBd.CommitEdit(DataGridViewDataErrorContexts.Commit); };

            foreach (string[] p in BdPresets.Take(2))
                BdAddRow(false, p[0], ParseHexUInt(p[1]), ParseHexUInt(p[2]), p[3]);
            BdFillPresets();

            page.Controls.Add(gridBd);
            page.Controls.Add(help);
            page.Controls.Add(prog);
            page.Controls.Add(bar3);
            page.Controls.Add(bar2);
            page.Controls.Add(bar1);
            return page;
        }

        // name, start, end, kind
        private static readonly string[][] BdPresets =
        {
            new[] { "Whole code area (02000000-10000000)", "02000000", "10000000", "Code area" },
            new[] { "Whole game memory / heap (10000000-50000000)", "10000000", "50000000", "Heap" },
            new[] { "Heap part 1 (10000000-20000000)", "10000000", "20000000", "Heap" },
            new[] { "Heap part 2 (20000000-30000000)", "20000000", "30000000", "Heap" },
            new[] { "Heap part 3 (30000000-40000000)", "30000000", "40000000", "Heap" },
            new[] { "Heap part 4 (40000000-50000000)", "40000000", "50000000", "Heap" },
            new[] { "First 16 MB of the heap (10000000-11000000)", "10000000", "11000000", "Heap" },
            new[] { "MEM1 (fast memory, 00800000-01000000)", "00800000", "01000000", "System" },
            new[] { "System memory (F4000000-F6000000)", "F4000000", "F6000000", "System" },
        };

        private static string BdKind(DataGridViewRow r) { return Convert.ToString(r.Cells["Kind"].Value ?? ""); }

        private void BdTick(Func<DataGridViewRow, bool> pick)
        {
            gridBd.EndEdit();
            foreach (DataGridViewRow r in gridBd.Rows) r.Cells["On"].Value = pick(r);
            BdUpdateTotal();
        }

        private void BdAddRow(bool on, string name, uint start, uint end, string kind)
        {
            foreach (DataGridViewRow r in gridBd.Rows)
                if (Convert.ToString(r.Cells["Start"].Value) == start.ToString("X8") && Convert.ToString(r.Cells["End"].Value) == end.ToString("X8"))
                {
                    if (on) r.Cells["On"].Value = true;
                    BdUpdateTotal();
                    return;
                }
            int i = gridBd.Rows.Add();
            DataGridViewRow row = gridBd.Rows[i];
            row.Cells["On"].Value = on;
            row.Cells["Name"].Value = name;
            row.Cells["Start"].Value = start.ToString("X8");
            row.Cells["End"].Value = end.ToString("X8");
            row.Cells["Size"].Value = BdSize((ulong)(end - start));
            row.Cells["Kind"].Value = kind;
            BdUpdateTotal();
        }

        private static string BdSize(ulong bytes)
        {
            if (bytes >= 1UL << 30) return (bytes / (double)(1UL << 30)).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
            if (bytes >= 1UL << 20) return (bytes / (double)(1UL << 20)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            return (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
        }

        private readonly List<KeyValuePair<uint, uint>> bdReadable = new List<KeyValuePair<uint, uint>>();

        private async Task BdRefreshAsync()
        {
            await BdGetTitleAsync();
            bdModuleLines = await SendLinesAsync("MODULES", "END MODULES", 15000);
            int mods = 0;
            if (bdModuleLines.Count > 0 && bdModuleLines[0].StartsWith("OK MODULES", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string l in bdModuleLines)
                {
                    string[] p = l.Split(' ');
                    if (p.Length < 9 || p[1] != "TEXT") continue;
                    uint ta, ts, da, ds;
                    if (!uint.TryParse(p[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ta) ||
                        !uint.TryParse(p[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ts) ||
                        !uint.TryParse(p[5], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out da) ||
                        !uint.TryParse(p[6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ds)) continue;
                    bool game = p[0].EndsWith(".rpx", StringComparison.OrdinalIgnoreCase);
                    if (ts > 0) BdAddRow(game, p[0] + " code", ta & ~0xFFFu, (ta + ts + 0xFFFu) & ~0xFFFu, game ? "Game code" : "System code");
                    if (ds > 0) BdAddRow(game, p[0] + " data", da & ~0xFFFu, (da + ds + 0xFFFu) & ~0xFFFu, game ? "Game data" : "System data");
                    mods++;
                }
            }
            else Log("Big Dumps: MODULES -> " + (bdModuleLines.Count > 0 ? bdModuleLines[0] : "no answer") + " (needs MiniGeckou v5 or newer).");

            List<string> map = await SendLinesAsync("MEMMAP", "END MEMMAP", 20000);
            bdReadable.Clear();
            if (map.Count > 0 && map[0].StartsWith("OK MEMMAP", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string l in map.Skip(1))
                {
                    string[] p = l.Split(' ');
                    uint a, b;
                    if (p.Length < 2 || !uint.TryParse(p[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a) ||
                        !uint.TryParse(p[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b) || b <= a) continue;
                    bdReadable.Add(new KeyValuePair<uint, uint>(a, b));
                    string kind = a >= 0x10000000 && a < 0x50000000 ? "Heap" : a < 0x10000000 ? (b > 0x10000000 ? "Code + heap" : "Code area") : "System";
                    BdAddRow(false, "Readable memory", a, b, kind);
                }
            }
            lblBd.Text = mods + " modules and " + bdReadable.Count + " readable areas found. Tick what you want, then Dump Ticked.";
        }

        private void BdUpdateTotal()
        {
            if (gridBd == null || lblBd == null) return;
            ulong total = 0;
            foreach (var iv in BdMergedTicked()) total += (ulong)(iv.Value - iv.Key);
            lblBd.Text = "Ticked: " + BdSize(total) + (total > 0 ? " (about " + Math.Max(1, (int)(total / (4.0 * 1024 * 1024) / 60)) + " min at 4 MB/s)" : "");
        }

        // ------------------------------------------------------------------ per-game presets
        private ComboBox cmbBdPreset;
        private string bdTitle = "";

        private sealed class BdGamePreset
        {
            public string Title { get; set; } = "";
            public string Name { get; set; } = "";
            public List<string> Ranges { get; set; } = new List<string>();   // "START END Name"
        }

        private string BdPresetFile { get { return Path.Combine(BdRoot, "GamePresets.json"); } }

        private List<BdGamePreset> BdLoadPresets()
        {
            try
            {
                if (File.Exists(BdPresetFile))
                    return System.Text.Json.JsonSerializer.Deserialize<List<BdGamePreset>>(File.ReadAllText(BdPresetFile)) ?? new List<BdGamePreset>();
            }
            catch (Exception ex) { Log("Could not read GamePresets.json: " + ex.Message); }
            return new List<BdGamePreset>();
        }

        private void BdWritePresets(List<BdGamePreset> list)
        {
            Directory.CreateDirectory(BdRoot);
            File.WriteAllText(BdPresetFile, System.Text.Json.JsonSerializer.Serialize(list, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }

        private async Task BdGetTitleAsync()
        {
            if (GiNormalize(currentTitleId).Length == 16) { bdTitle = GiNormalize(currentTitleId); BdFillPresets(); return; }
            try
            {
                string r = (await SendCommandWithRetryAsync("TITLE", 5000, null, 1) ?? "").Trim();
                string[] p = r.Split(' ');
                if (p.Length >= 3 && p[0] == "OK") bdTitle = p[2];
            }
            catch { }
            BdFillPresets();
        }

        private List<BdGamePreset> BdThisGamePresets()
        {
            if (string.IsNullOrEmpty(bdTitle)) return new List<BdGamePreset>();
            return BdLoadPresets().Where(x => x.Title == bdTitle).ToList();
        }

        private void BdFillPresets()
        {
            if (cmbBdPreset == null) return;
            cmbBdPreset.Items.Clear();
            foreach (string[] p in BdPresets) cmbBdPreset.Items.Add(p[0]);
            foreach (BdGamePreset g in BdThisGamePresets()) cmbBdPreset.Items.Add("* " + g.Name + " (" + (currentTitleName != null && !currentTitleName.StartsWith("Unknown") ? currentTitleName : "this game") + ")");
            if (cmbBdPreset.Items.Count > 0) cmbBdPreset.SelectedIndex = 0;
        }

        private void BdAddPreset()
        {
            int i = cmbBdPreset.SelectedIndex;
            if (i < 0) return;
            if (i < BdPresets.Length)
            {
                string[] p = BdPresets[i];
                BdAddRow(true, p[0], ParseHexUInt(p[1]), ParseHexUInt(p[2]), p[3]);
                return;
            }
            List<BdGamePreset> mine = BdThisGamePresets();
            int k = i - BdPresets.Length;
            if (k >= mine.Count) return;
            foreach (string line in mine[k].Ranges)
            {
                string[] p = line.Split(new[] { ' ' }, 3);
                if (p.Length < 2 || !IsEightHex(p[0]) || !IsEightHex(p[1])) continue;
                uint a = ParseHexUInt(p[0]), b = ParseHexUInt(p[1]);
                string kind = a >= 0x10000000 && a < 0x50000000 ? "Heap" : a < 0x10000000 ? "Code area" : "System";
                BdAddRow(true, "* " + (p.Length > 2 ? p[2] : mine[k].Name), a, b, kind);
            }
        }

        private async Task BdSavePresetAsync()
        {
            gridBd.EndEdit();
            if (string.IsNullOrEmpty(bdTitle)) await BdGetTitleAsync();
            if (string.IsNullOrEmpty(bdTitle)) throw new InvalidOperationException("Can't read the game's title ID. Connect with the game running.");
            var ranges = new List<string>();
            foreach (DataGridViewRow r in gridBd.Rows)
            {
                if (!LtCellOn(r, "On")) continue;
                ranges.Add(Convert.ToString(r.Cells["Start"].Value) + " " + Convert.ToString(r.Cells["End"].Value) + " " + Convert.ToString(r.Cells["Name"].Value).TrimStart('*', ' '));
            }
            if (ranges.Count == 0) throw new InvalidOperationException("Tick the rows you want to save first.");
            string name = LtPrompt("Save game preset", "Name for these " + ranges.Count + " ranges (only for " + currentTitleName + ", " + bdTitle + "):", "My ranges");
            if (string.IsNullOrWhiteSpace(name)) return;
            List<BdGamePreset> all = BdLoadPresets();
            all.RemoveAll(x => x.Title == bdTitle && x.Name == name.Trim());
            all.Add(new BdGamePreset { Title = bdTitle, Name = name.Trim(), Ranges = ranges });
            BdWritePresets(all);
            BdFillPresets();
            Log("Saved game preset \"" + name.Trim() + "\" for title " + bdTitle + " (" + ranges.Count + " ranges).");
        }

        private void BdDeletePreset()
        {
            int k = cmbBdPreset.SelectedIndex - BdPresets.Length;
            List<BdGamePreset> mine = BdThisGamePresets();
            if (k < 0 || k >= mine.Count) throw new InvalidOperationException("Choose one of your * presets first.");
            List<BdGamePreset> all = BdLoadPresets();
            all.RemoveAll(x => x.Title == bdTitle && x.Name == mine[k].Name);
            BdWritePresets(all);
            BdFillPresets();
        }

        // Ticked rows merged (no double bytes), sorted by address.
        private List<KeyValuePair<uint, uint>> BdMergedTicked()
        {
            var list = new List<KeyValuePair<uint, uint>>();
            foreach (DataGridViewRow r in gridBd.Rows)
            {
                if (!LtCellOn(r, "On")) continue;
                string s = Convert.ToString(r.Cells["Start"].Value), e = Convert.ToString(r.Cells["End"].Value);
                if (!IsEightHex(s) || !IsEightHex(e)) continue;
                uint a = ParseHexUInt(s), b = ParseHexUInt(e);
                if (b > a) list.Add(new KeyValuePair<uint, uint>(a, b));
            }
            list.Sort((x, y) => x.Key.CompareTo(y.Key));
            var merged = new List<KeyValuePair<uint, uint>>();
            foreach (var iv in list)
            {
                if (merged.Count > 0 && iv.Key <= merged[merged.Count - 1].Value)
                {
                    var last = merged[merged.Count - 1];
                    merged[merged.Count - 1] = new KeyValuePair<uint, uint>(last.Key, Math.Max(last.Value, iv.Value));
                }
                else merged.Add(iv);
            }
            return merged;
        }

        // Cut the ranges to the readable areas (when known).
        private List<KeyValuePair<uint, uint>> BdClipReadable(List<KeyValuePair<uint, uint>> ranges)
        {
            if (!chkBdSkipZero.Checked || bdReadable.Count == 0) return ranges;
            var outList = new List<KeyValuePair<uint, uint>>();
            foreach (var r in ranges)
                foreach (var m in bdReadable)
                {
                    uint a = Math.Max(r.Key, m.Key), b = Math.Min(r.Value, m.Value);
                    if (b > a) outList.Add(new KeyValuePair<uint, uint>(a, b));
                }
            outList.Sort((x, y) => x.Key.CompareTo(y.Key));
            return outList;
        }

        private async Task BdDumpAsync()
        {
            gridBd.EndEdit();
            var ranges = BdClipReadable(BdMergedTicked());
            if (ranges.Count == 0) throw new InvalidOperationException("Nothing ticked (or nothing readable in the ticked rows).");
            // Code first (never changes), then everything else.
            ranges = ranges.OrderBy(r => r.Key >= 0x10000000 ? 1 : 0).ThenBy(r => r.Key).ToList();

            string label = new string((txtBdLabel.Text.Trim().Length == 0 ? "dump" : txtBdLabel.Text.Trim()).Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());
            string game = currentTitleName == null || currentTitleName.StartsWith("Unknown") || currentTitleName == "Current Title Files" ? "" :
                new string(currentTitleName.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()) + "_";
            if (game.Length > 41) game = game.Substring(0, 40) + "_";
            string folder = Path.Combine(BdRoot, game + DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture) + "_" + label);
            Directory.CreateDirectory(folder);

            ulong total = 0, done = 0;
            foreach (var r in ranges) total += (ulong)(r.Value - r.Key);
            var holes = new List<string>();
            var files = new List<string>();
            bdStop = false;
            DateTime t0 = DateTime.Now;
            string title = "";
            try { title = (await SendCommandWithRetryAsync("TITLE", 5000, null, 1) ?? "").Trim(); } catch { }

            foreach (var r in ranges)
            {
                if (bdStop) break;
                string kind = r.Key >= 0x10000000 && r.Key < 0x50000000 ? "data" : r.Key < 0x10000000 ? (r.Value > 0x10000000 ? "code+data" : "code") : "system";
                string file = Path.Combine(folder, kind + "_" + r.Key.ToString("X8") + "-" + r.Value.ToString("X8") + ".bin");
                files.Add(Path.GetFileName(file));
                using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20))
                {
                    uint at = r.Key;
                    while (at < r.Value && !bdStop)
                    {
                        uint len = Math.Min(BdChunk, r.Value - at);
                        byte[] bytes = await BdReadPieceAsync(at, len, holes);
                        await fs.WriteAsync(bytes, 0, bytes.Length);
                        at += len;
                        done += len;
                        double secs = Math.Max(0.5, (DateTime.Now - t0).TotalSeconds);
                        double speed = done / secs;
                        double left = speed > 0 ? (total - done) / speed : 0;
                        progressBd.Value = (int)Math.Min(1000, done * 1000 / Math.Max(1UL, total));
                        lblBd.Text = BdSize(done) + " / " + BdSize(total) + "  -  " + (speed / 1048576).ToString("0.0", CultureInfo.InvariantCulture) +
                                     " MB/s  -  " + TimeSpan.FromSeconds(left).ToString(@"h\:mm\:ss") + " left";
                    }
                }
            }

            var man = new StringBuilder();
            man.AppendLine(Text + " dump");   // v19.8: was a fixed old "v18.3" label
            man.AppendLine("Name: " + label);
            man.AppendLine("Time: " + t0.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " (took " + (DateTime.Now - t0).ToString(@"h\:mm\:ss") + ")");
            man.AppendLine("Title: " + title);
            man.AppendLine("Game: " + currentTitleName + (currentProductCode.Length > 0 ? " (" + currentProductCode + ")" : ""));
            man.AppendLine("Finished: " + (bdStop ? "NO (stopped)" : "yes"));
            man.AppendLine();
            man.AppendLine("Files (file name = start-end address, big endian, raw bytes):");
            foreach (string f in files) man.AppendLine("  " + f);
            man.AppendLine();
            man.AppendLine("Holes filled with zeros (could not be read): " + (holes.Count == 0 ? "none" : ""));
            foreach (string h in holes) man.AppendLine("  " + h);
            man.AppendLine();
            man.AppendLine("Modules (MODULES):");
            foreach (string l in bdModuleLines) man.AppendLine("  " + l);
            File.WriteAllText(Path.Combine(folder, "manifest.txt"), man.ToString());

            string zip = null;
            if (chkBdZip.Checked && !bdStop)
            {
                lblBd.Text = "Making the ZIP...";
                zip = folder + ".zip";
                string src = folder;
                await Task.Run(delegate { if (File.Exists(zip)) File.Delete(zip); ZipFile.CreateFromDirectory(src, zip, CompressionLevel.Optimal, true); });
            }
            progressBd.Value = bdStop ? progressBd.Value : 1000;
            lblBd.Text = (bdStop ? "Stopped. " : "Done. ") + BdSize(done) + " in " + (DateTime.Now - t0).ToString(@"h\:mm\:ss") + (holes.Count > 0 ? ", " + holes.Count + " holes" : "");
            Log("Big Dump saved: " + folder + (zip != null ? " and " + zip : ""));
        }

        // Reads one piece. If the plugin refuses (unreadable part), retries in 64 KB parts and fills failures with zeros.
        private async Task<byte[]> BdReadPieceAsync(uint start, uint len, List<string> holes)
        {
            DumpReply r = await DumpBytesStreamAsync(start, len, 120000);
            if (r != null && r.Error == null && r.Bytes != null && r.Bytes.Length == len) return r.Bytes;
            var buf = new byte[len];
            const uint small = 0x10000;
            uint holeStart = 0;
            bool inHole = false;
            for (uint off = 0; off < len && !bdStop; off += small)
            {
                uint n = Math.Min(small, len - off);
                DumpReply p = null;
                try { p = await DumpBytesStreamAsync(start + off, n, 30000); } catch { p = null; }
                bool ok = p != null && p.Error == null && p.Bytes != null && p.Bytes.Length == n;
                if (ok) Buffer.BlockCopy(p.Bytes, 0, buf, (int)off, (int)n);
                if (!ok && !inHole) { inHole = true; holeStart = start + off; }
                if (ok && inHole) { inHole = false; holes.Add(holeStart.ToString("X8") + "-" + (start + off).ToString("X8")); }
            }
            if (inHole) holes.Add(holeStart.ToString("X8") + "-" + (start + len).ToString("X8"));
            return buf;
        }

        // ================================================================== compare two dumps (offline search)

        private TextBox txtBdCmpA, txtBdCmpB, txtBdCmpStart, txtBdCmpValue;
        private ComboBox cmbBdCmpType, cmbBdCmpMode;
        private CheckBox chkBdCmpPrev;
        private Label lblBdCmp;
        private TextBox txtBdCmpOut;
        private List<uint> bdCmpResults = new List<uint>();

        private TabPage BdBuildComparePage()
        {
            var page = new TabPage("Compare Dumps");
            var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(6) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            txtBdCmpA = new TextBox { Dock = DockStyle.Fill };
            txtBdCmpB = new TextBox { Dock = DockStyle.Fill };
            BdFileRow(grid, 0, "Dump 1 (before):", txtBdCmpA);
            BdFileRow(grid, 1, "Dump 2 (after):", txtBdCmpB);

            var opts = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            opts.Controls.Add(NewLabel("Start address:"));
            txtBdCmpStart = new TextBox { Width = 85, Font = new Font("Consolas", 9.5f) };
            Tip(txtBdCmpStart, "Filled in from the file name (like data_10000000-20000000.bin). Change it only for other files.");
            opts.Controls.Add(txtBdCmpStart);
            opts.Controls.Add(NewLabel("Type:"));
            cmbBdCmpType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
            cmbBdCmpType.Items.AddRange(new object[] { "32-bit", "Float", "16-bit", "8-bit" });
            cmbBdCmpType.SelectedIndex = 0;
            opts.Controls.Add(cmbBdCmpType);
            opts.Controls.Add(NewLabel("Find:"));
            cmbBdCmpMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
            cmbBdCmpMode.Items.AddRange(new object[] { "Changed", "Unchanged", "Bigger in dump 2", "Smaller in dump 2", "Dump 2 equals value", "Dump 1 equals value, dump 2 changed" });
            cmbBdCmpMode.SelectedIndex = 0;
            opts.Controls.Add(cmbBdCmpMode);
            opts.Controls.Add(NewLabel("Value:"));
            txtBdCmpValue = new TextBox { Width = 90 };
            Tip(txtBdCmpValue, "For 'equals value': hex (3F800000), a float with a dot (1.0) or a whole number (#500).");
            opts.Controls.Add(txtBdCmpValue);
            chkBdCmpPrev = new CheckBox { Text = "Only in the last results (next round)", AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
            Tip(chkBdCmpPrev, "Like the Finder: each round keeps only addresses that passed every round so far.");
            opts.Controls.Add(chkBdCmpPrev);
            grid.Controls.Add(opts, 0, 2);
            grid.SetColumnSpan(opts, 3);

            var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            AddButton(bar, "Compare", 85, async delegate { await RunSafeAsync(BdCompareAsync); }, "Compares the two dumps word by word.");
            AddButton(bar, "Save Results", 100, delegate { BdSaveText(txtBdCmpOut.Text, "compare_results.txt"); }, "Saves the list as a text file.");
            AddButton(bar, "Reset Rounds", 100, delegate { bdCmpResults.Clear(); lblBdCmp.Text = "Rounds reset."; }, "Forgets the last results.");
            lblBdCmp = NewLabel("Pick two dumps of the SAME range, made at different moments.");
            bar.Controls.Add(lblBdCmp);
            grid.Controls.Add(bar, 0, 3);
            grid.SetColumnSpan(bar, 3);

            txtBdCmpOut = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9.5f) };
            page.Controls.Add(txtBdCmpOut);
            page.Controls.Add(grid);
            txtBdCmpA.TextChanged += delegate { BdGuessStart(txtBdCmpA.Text, txtBdCmpStart); };
            return page;
        }

        private void BdFileRow(TableLayoutPanel grid, int row, string label, TextBox box)
        {
            grid.Controls.Add(NewLabel(label), 0, row);
            grid.Controls.Add(box, 1, row);
            var b = new Button { Text = "Browse...", Width = 80 };
            b.Click += delegate
            {
                using (var d = new OpenFileDialog { Filter = "Dump files (*.bin)|*.bin|All files (*.*)|*.*", InitialDirectory = Directory.Exists(BdRoot) ? BdRoot : "" })
                    if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.FileName;
            };
            grid.Controls.Add(b, 2, row);
        }

        private static void BdGuessStart(string file, TextBox target)
        {
            string n = Path.GetFileNameWithoutExtension(file ?? "");
            int dash = n.LastIndexOf('-');
            if (dash < 8) return;
            string s = n.Substring(dash - 8, 8);
            if (IsEightHex(s)) target.Text = s;
        }

        private void BdSaveText(string text, string defName)
        {
            using (var d = new SaveFileDialog { FileName = defName, Filter = "Text (*.txt)|*.txt" })
                if (d.ShowDialog(this) == DialogResult.OK) File.WriteAllText(d.FileName, text);
        }

        private async Task BdCompareAsync()
        {
            string fa = txtBdCmpA.Text.Trim().Trim('"'), fb = txtBdCmpB.Text.Trim().Trim('"');
            if (!File.Exists(fa) || !File.Exists(fb)) throw new FileNotFoundException("Pick two dump files.");
            if (!IsEightHex(CleanHex(txtBdCmpStart.Text))) throw new FormatException("Start address must be 8 hex digits.");
            uint start = ParseHexUInt(CleanHex(txtBdCmpStart.Text));
            int type = cmbBdCmpType.SelectedIndex;      // 0=32, 1=float, 2=16, 3=8
            int mode = cmbBdCmpMode.SelectedIndex;
            int size = type == 2 ? 2 : type == 3 ? 1 : 4;
            uint want = 0;
            if (mode >= 4) want = LtParseValue(txtBdCmpValue.Text);
            bool usePrev = chkBdCmpPrev.Checked && bdCmpResults.Count > 0;
            var prev = usePrev ? new HashSet<uint>(bdCmpResults) : null;
            const int maxShow = 2000;
            const int maxKeep = 5000000;

            var found = new List<uint>();
            var shown = new StringBuilder();
            long total = Math.Min(new FileInfo(fa).Length, new FileInfo(fb).Length);
            lblBdCmp.Text = "Comparing...";

            await Task.Run(delegate
            {
                const int block = 1 << 24;
                var a = new byte[block];
                var b = new byte[block];
                using (var sa = File.OpenRead(fa))
                using (var sb = File.OpenRead(fb))
                {
                    long pos = 0;
                    while (pos < total)
                    {
                        int n = (int)Math.Min(block, total - pos);
                        BdReadFull(sa, a, n);
                        BdReadFull(sb, b, n);
                        for (int i = 0; i + size <= n; i += size)
                        {
                            uint addr = start + (uint)(pos + i);
                            if (prev != null && !prev.Contains(addr)) continue;
                            uint va = BdWord(a, i, size), vb = BdWord(b, i, size);
                            bool hit;
                            switch (mode)
                            {
                                case 0: hit = va != vb; break;
                                case 1: hit = va == vb; break;
                                case 2: hit = BdLess(va, vb, type); break;
                                case 3: hit = BdLess(vb, va, type); break;
                                case 4: hit = vb == want; break;
                                default: hit = va == want && vb != va; break;
                            }
                            if (!hit) continue;
                            if (mode == 1 && prev == null && va == 0) continue;   // skip empty memory on a first 'unchanged'
                            if (found.Count < maxKeep) found.Add(addr);
                            if (found.Count <= maxShow)
                                shown.Append(addr.ToString("X8")).Append("   ").Append(BdShow(va, type, size)).Append("  ->  ").Append(BdShow(vb, type, size)).Append("\r\n");
                        }
                        pos += n;
                    }
                }
            });

            bdCmpResults = found;
            txtBdCmpOut.Text = (found.Count > maxShow ? "First " + maxShow + " of " + found.Count + " (do another round to get fewer):\r\n" : "") + shown;
            lblBdCmp.Text = found.Count + " addresses" + (usePrev ? " (round on the last results)" : "") + (found.Count >= maxKeep ? " - list is full, do a smaller range" : "") + ".";
        }

        private static void BdReadFull(Stream s, byte[] buf, int n)
        {
            int got = 0;
            while (got < n) { int r = s.Read(buf, got, n - got); if (r <= 0) break; got += r; }
            if (got < n) Array.Clear(buf, got, n - got);
        }

        private static uint BdWord(byte[] b, int i, int size)
        {
            if (size == 1) return b[i];
            if (size == 2) return (uint)(b[i] << 8 | b[i + 1]);
            return (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);
        }

        private static bool BdLess(uint x, uint y, int type)
        {
            if (type == 1)
            {
                float fx = LtF(x), fy = LtF(y);
                if (float.IsNaN(fx) || float.IsNaN(fy)) return false;
                return fx < fy;
            }
            if (type == 0) return unchecked((int)x) < unchecked((int)y);
            return x < y;
        }

        private static string BdShow(uint v, int type, int size)
        {
            if (type == 1) return v.ToString("X8") + " (" + LtFloatText(v) + ")";
            return v.ToString(size == 1 ? "X2" : size == 2 ? "X4" : "X8") + " (" + v.ToString(CultureInfo.InvariantCulture) + ")";
        }

        // ================================================================== text search in a dump

        private TextBox txtBdTxtFile, txtBdTxtFind, txtBdTxtStart, txtBdTxtOut;
        private CheckBox chkBdTxtCase;
        private Label lblBdTxt;

        private TabPage BdBuildTextPage()
        {
            var page = new TabPage("Find Text in Dump");
            var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(6) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            txtBdTxtFile = new TextBox { Dock = DockStyle.Fill };
            BdFileRow(grid, 0, "Dump file:", txtBdTxtFile);

            var opts = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            opts.Controls.Add(NewLabel("Text:"));
            txtBdTxtFind = new TextBox { Width = 260 };
            Tip(txtBdTxtFind, "Exactly as you see it in the game, like 'Plays bingo online'.");
            opts.Controls.Add(txtBdTxtFind);
            opts.Controls.Add(NewLabel("Start address:"));
            txtBdTxtStart = new TextBox { Width = 85, Font = new Font("Consolas", 9.5f) };
            opts.Controls.Add(txtBdTxtStart);
            chkBdTxtCase = new CheckBox { Text = "Ignore upper/lower case", Checked = true, AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
            opts.Controls.Add(chkBdTxtCase);
            AddButton(opts, "Find", 60, async delegate { await RunSafeAsync(BdFindTextAsync); }, "Finds the text as normal letters (ASCII/UTF-8) and as UTF-16 (letters with 00 between).");
            AddButton(opts, "Save Results", 100, delegate { BdSaveText(txtBdTxtOut.Text, "text_results.txt"); }, "Saves the list.");
            grid.Controls.Add(opts, 0, 1);
            grid.SetColumnSpan(opts, 3);
            lblBdTxt = NewLabel("Results show the address, the kind (ASCII or UTF-16) and the text around it. Open the address in Live Tools > Memory Viewer to change it.");
            grid.Controls.Add(lblBdTxt, 0, 2);
            grid.SetColumnSpan(lblBdTxt, 3);

            txtBdTxtOut = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9.5f) };
            page.Controls.Add(txtBdTxtOut);
            page.Controls.Add(grid);
            txtBdTxtFile.TextChanged += delegate { BdGuessStart(txtBdTxtFile.Text, txtBdTxtStart); };
            return page;
        }

        private async Task BdFindTextAsync()
        {
            string file = txtBdTxtFile.Text.Trim().Trim('"');
            if (!File.Exists(file)) throw new FileNotFoundException("Pick a dump file.");
            string text = txtBdTxtFind.Text;
            if (text.Length < 2) throw new FormatException("Type at least 2 letters.");
            uint start = IsEightHex(CleanHex(txtBdTxtStart.Text)) ? ParseHexUInt(CleanHex(txtBdTxtStart.Text)) : 0;
            bool ignoreCase = chkBdTxtCase.Checked;
            byte[] ascii = Encoding.UTF8.GetBytes(text);
            byte[] utf16 = Encoding.BigEndianUnicode.GetBytes(text);
            var outText = new StringBuilder();
            int count = 0;
            const int maxShow = 3000;
            lblBdTxt.Text = "Searching...";

            await Task.Run(delegate
            {
                byte[] data = File.ReadAllBytes(file);
                foreach (var pat in new[] { new { Name = "ASCII ", Bytes = ascii }, new { Name = "UTF-16", Bytes = utf16 } })
                {
                    byte[] p = pat.Bytes;
                    for (int i = 0; i + p.Length <= data.Length; i++)
                    {
                        if (!BdEq(data[i], p[0], ignoreCase)) continue;
                        int k = 1;
                        while (k < p.Length && BdEq(data[i + k], p[k], ignoreCase)) k++;
                        if (k < p.Length) continue;
                        count++;
                        if (count <= maxShow)
                            outText.Append((start + (uint)i).ToString("X8")).Append("  ").Append(pat.Name).Append("  ").Append(BdContext(data, i, pat.Name == "UTF-16")).Append("\r\n");
                    }
                }
            });
            txtBdTxtOut.Text = outText.ToString();
            lblBdTxt.Text = count + " found" + (count > maxShow ? " (first " + maxShow + " shown)" : "") + ".";
        }

        private static bool BdEq(byte a, byte b, bool ignoreCase)
        {
            if (a == b) return true;
            if (!ignoreCase) return false;
            if (a >= 'A' && a <= 'Z') a = (byte)(a + 32);
            if (b >= 'A' && b <= 'Z') b = (byte)(b + 32);
            return a == b;
        }

        private static string BdContext(byte[] d, int at, bool wide)
        {
            var sb = new StringBuilder();
            int step = wide ? 2 : 1;
            int from = Math.Max(0, at - 16 * step), to = Math.Min(d.Length, at + 48 * step);
            for (int i = from; i + step <= to; i += step)
            {
                int c = wide ? (d[i] << 8 | d[i + 1]) : d[i];
                sb.Append(c >= 32 && c < 127 ? (char)c : '.');
            }
            return sb.ToString();
        }
    }
}
