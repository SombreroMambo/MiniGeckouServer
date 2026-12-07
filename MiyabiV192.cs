using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v19.2 - new Live Tools tabs (Group Finder, Breakpoint Queue, Compare, Live Screen),
    // breakpoint history, Struct Viewer snapshots + colors, search save/load, "Which class?" in the
    // Code tab and auto-reconnect after a Wii U restart.
    public sealed partial class Form1
    {
        // ================================================================== 1. Group Finder

        private TextBox txtLtGfLines, txtLtGfNormal, txtLtGfLog;
        private Label lblLtGf;
        private Button btnLtGfYes, btnLtGfNo;
        private List<ChtLine> ltGfLines = new List<ChtLine>();
        private uint[] ltGfNormal = new uint[0];
        private List<int> ltGfCand = new List<int>();
        private List<int> ltGfTest = new List<int>();
        private bool ltGfTestingB;
        private int ltGfRound;
        private readonly Stack<List<int>> ltGfUndo = new Stack<List<int>>();

        private TabPage LtBuildGroupFinderPage()
        {
            var page = new TabPage("Group Finder");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Start", 60, async delegate { await RunSafeAsync(LtGfStartAsync); }, "Reads the normal values (cheat must be OFF in the game now), then starts round 1.");
            btnLtGfYes = new Button { Text = "YES, it works", Width = 110, Enabled = false };
            btnLtGfYes.Click += async delegate { await RunSafeAsync(delegate { return LtGfAnswerAsync(true); }); };
            Tip(btnLtGfYes, "The effect (for example: no cops) still happens with only this group switched on.");
            bar.Controls.Add(btnLtGfYes);
            btnLtGfNo = new Button { Text = "NO, it doesn't", Width = 110, Enabled = false };
            btnLtGfNo.Click += async delegate { await RunSafeAsync(delegate { return LtGfAnswerAsync(false); }); };
            Tip(btnLtGfNo, "The effect does NOT happen with only this group switched on.");
            bar.Controls.Add(btnLtGfNo);
            AddButton(bar, "Undo answer", 90, async delegate { await RunSafeAsync(LtGfUndoAsync); }, "Goes back one answer (if you clicked the wrong button).");
            AddButton(bar, "All normal", 85, async delegate { await RunSafeAsync(LtGfAllNormalAsync); }, "Writes the normal value to every line (switches everything off).");
            lblLtGf = NewLabel("Paste the lines of a cheat that WORKS, switch the cheat off, then click Start.");
            bar.Controls.Add(lblLtGf);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Finds which line(s) of a big cheat really do the job. Each round MIYABI switches ON only a group of lines and puts ALL other lines back to normal " +
                       "(the right way, so nothing from earlier rounds stays on). You test in the game and click YES or NO. " +
                       "If neither half works alone, the lines from both halves are needed together and it tells you."
            };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterDistance = 360 };
            txtLtGfLines = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 10f) };
            Tip(txtLtGfLines, "The cheat lines: ADDRESS VALUE per line (pointers like [48CBC994]+1C work too).");
            txtLtGfNormal = new TextBox { Dock = DockStyle.Bottom, Height = 110, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 10f) };
            Tip(txtLtGfNormal, "Optional: the normal lines (same addresses, normal values). Empty = MIYABI reads them from the game when you click Start.");
            var left = new Panel { Dock = DockStyle.Fill };
            left.Controls.Add(txtLtGfLines);
            left.Controls.Add(new Label { Dock = DockStyle.Top, Text = "Cheat lines (ON values):", AutoSize = true });
            left.Controls.Add(txtLtGfNormal);
            left.Controls.Add(new Label { Dock = DockStyle.Bottom, Text = "Normal lines (optional, empty = read from game):", AutoSize = true });
            split.Panel1.Controls.Add(left);
            txtLtGfLog = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9.5f) };
            split.Panel2.Controls.Add(txtLtGfLog);

            page.Controls.Add(split);
            page.Controls.Add(help);
            page.Controls.Add(bar);
            return page;
        }

        private void LtGfSay(string s)
        {
            txtLtGfLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s + "\r\n");
        }

        private async Task LtGfStartAsync()
        {
            ltGfLines = ChtParse(txtLtGfLines.Text);
            if (ltGfLines.Count < 2) throw new FormatException("Paste at least 2 lines (ADDRESS VALUE).");
            ltGfNormal = new uint[ltGfLines.Count];
            List<ChtLine> normals = ChtParse(txtLtGfNormal.Text);
            var normalByAddr = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            foreach (ChtLine n in normals) normalByAddr[n.AddressText] = n.Value;
            var missing = new List<int>();
            for (int i = 0; i < ltGfLines.Count; i++)
            {
                uint v;
                if (normalByAddr.TryGetValue(ltGfLines[i].AddressText, out v)) ltGfNormal[i] = v; else missing.Add(i);
            }
            if (missing.Count > 0)
            {
                List<uint?> res = await ChtResolveManyAsync(missing.Select(delegate (int i) { return ltGfLines[i].AddressText; }).ToList());
                // v19.4: lines whose pointer is empty right now (setting not loaded) are left out instead of stopping.
                var drop = new HashSet<int>();
                for (int k = 0; k < missing.Count; k++) if (!res[k].HasValue) drop.Add(missing[k]);
                if (drop.Count == ltGfLines.Count) throw new InvalidOperationException("None of the pointers point anywhere right now. Load into the game first.");
                if (drop.Count > 0)
                {
                    txtLtGfLog.Clear();
                    LtGfSay("Left out " + drop.Count + " lines: their pointer is empty right now (that part of the game isn't loaded). That's normal.");
                    var keepLines = new List<ChtLine>();
                    var keepNormal = new List<uint>();
                    var keepMissing = new List<int>();
                    var keepRes = new List<uint?>();
                    var newIndex = new Dictionary<int, int>();
                    for (int i = 0; i < ltGfLines.Count; i++)
                    {
                        if (drop.Contains(i)) continue;
                        newIndex[i] = keepLines.Count;
                        keepLines.Add(ltGfLines[i]);
                        keepNormal.Add(ltGfNormal[i]);
                    }
                    for (int k = 0; k < missing.Count; k++) if (!drop.Contains(missing[k])) { keepMissing.Add(newIndex[missing[k]]); keepRes.Add(res[k]); }
                    ltGfLines = keepLines;
                    ltGfNormal = keepNormal.ToArray();
                    missing = keepMissing;
                    res = keepRes;
                }
                Dictionary<uint, uint> now = await CodeReadWordsAsync(res.Select(delegate (uint? a) { return a.Value; }));
                var sb = new StringBuilder();
                for (int k = 0; k < missing.Count; k++)
                {
                    uint v;
                    if (!now.TryGetValue(res[k].Value, out v)) throw new InvalidOperationException("Could not read " + ltGfLines[missing[k]].AddressText + ".");
                    ltGfNormal[missing[k]] = v;
                }
                for (int i = 0; i < ltGfLines.Count; i++) sb.AppendLine(ltGfLines[i].AddressText + " " + ltGfNormal[i].ToString("X8"));
                txtLtGfNormal.Text = sb.ToString();
                int same = Enumerable.Range(0, ltGfLines.Count).Count(delegate (int i) { return ltGfNormal[i] == ltGfLines[i].Value; });
                if (same == ltGfLines.Count) LtGfSay("WARNING: the game already has ALL the cheat values. Is the cheat still on? Switch it off (or reload), then Start again.");
                else if (same > 0) LtGfSay("Note: " + same + " lines already have the cheat value in the game (they may be normal = same as cheat).");
            }
            ltGfCand = Enumerable.Range(0, ltGfLines.Count).ToList();
            ltGfUndo.Clear();
            ltGfRound = 0;
            LtGfSay("Start: " + ltGfLines.Count + " lines.");
            await LtGfNextRoundAsync();
        }

        private async Task LtGfWriteOnlyAsync(List<int> on)
        {
            var set = new HashSet<int>(on);
            var lines = new List<ChtLine>();
            for (int i = 0; i < ltGfLines.Count; i++)
                lines.Add(new ChtLine { AddressText = ltGfLines[i].AddressText, Value = set.Contains(i) ? ltGfLines[i].Value : ltGfNormal[i] });
            // v19.4: write what can be written; lines whose pointer is empty right now are skipped (and reported).
            List<uint?> res = await ChtResolveManyAsync(lines.Select(delegate (ChtLine x) { return x.AddressText; }).ToList());
            var where = new List<KeyValuePair<uint, uint>>();
            int skipped = 0;
            for (int i = 0; i < lines.Count; i++) { if (res[i].HasValue) where.Add(new KeyValuePair<uint, uint>(res[i].Value, lines[i].Value)); else skipped++; }
            if (where.Count == 0) throw new InvalidOperationException("No pointer is valid right now (loading screen?). Nothing was written.");
            Dictionary<uint, uint> now = await CodeReadWordsAsync(where.Select(delegate (KeyValuePair<uint, uint> p) { return p.Key; }));
            int written = 0;
            foreach (var p in where)
            {
                uint cur;
                if (now.TryGetValue(p.Key, out cur) && cur == p.Value) continue;
                await AtWrite32Async(p.Key, p.Value);
                written++;
            }
            if (skipped > 0) LtGfSay("  (" + skipped + " lines skipped: pointer empty right now)");
        }

        private string LtGfRange(List<int> idx)
        {
            if (idx.Count == 0) return "-";
            return "lines " + (idx.First() + 1) + "-" + (idx.Last() + 1) + " (" + idx.Count + ")";
        }

        private async Task LtGfNextRoundAsync()
        {
            if (ltGfCand.Count == 1)
            {
                int i = ltGfCand[0];
                LtGfSay("FOUND: line " + (i + 1) + ":  " + ltGfLines[i].AddressText + " " + ltGfLines[i].Value.ToString("X8") + "   (normal " + ltGfNormal[i].ToString("X8") + ")");
                LtGfSay("It is switched ON now (all other lines normal). Test once more to be sure.");
                await LtGfWriteOnlyAsync(ltGfCand);
                lblLtGf.Text = "Found it: line " + (i + 1) + ". See the list on the right.";
                btnLtGfYes.Enabled = btnLtGfNo.Enabled = false;
                return;
            }
            ltGfRound++;
            ltGfTestingB = false;
            ltGfTest = ltGfCand.Take(ltGfCand.Count / 2).ToList();
            await LtGfWriteOnlyAsync(ltGfTest);
            LtGfSay("Round " + ltGfRound + ": ON = " + LtGfRange(ltGfTest) + ", everything else normal. Test in the game.");
            lblLtGf.Text = "Round " + ltGfRound + ": only " + LtGfRange(ltGfTest) + " ON. Does the effect happen?";
            btnLtGfYes.Enabled = btnLtGfNo.Enabled = true;
        }

        private async Task LtGfAnswerAsync(bool works)
        {
            if (ltGfTest.Count == 0) return;
            ltGfUndo.Push(new List<int>(ltGfCand));
            if (works)
            {
                LtGfSay("  -> YES");
                ltGfCand = new List<int>(ltGfTest);
                await LtGfNextRoundAsync();
                return;
            }
            LtGfSay("  -> NO");
            if (!ltGfTestingB)
            {
                ltGfTestingB = true;
                var setA = new HashSet<int>(ltGfTest);
                ltGfTest = ltGfCand.Where(delegate (int i) { return !setA.Contains(i); }).ToList();
                ltGfUndo.Pop();   // the candidates didn't change yet
                await LtGfWriteOnlyAsync(ltGfTest);
                LtGfSay("Round " + ltGfRound + "b: now the OTHER half ON = " + LtGfRange(ltGfTest) + ". Test again.");
                lblLtGf.Text = "Round " + ltGfRound + "b: only " + LtGfRange(ltGfTest) + " ON. Does the effect happen?";
                return;
            }
            LtGfSay("Neither half works alone: the effect needs lines from BOTH halves (" + LtGfRange(ltGfCand) + ").");
            LtGfSay("Tip: put only these lines in the box and Start again, or test smaller groups by hand.");
            var sb = new StringBuilder();
            foreach (int i in ltGfCand) sb.AppendLine(ltGfLines[i].AddressText + " " + ltGfLines[i].Value.ToString("X8"));
            LtGfSay("The lines:\r\n" + sb);
            lblLtGf.Text = "Stopped: the effect needs lines from both halves. See the list on the right.";
            btnLtGfYes.Enabled = btnLtGfNo.Enabled = false;
        }

        private async Task LtGfUndoAsync()
        {
            if (ltGfUndo.Count == 0) { LtGfSay("Nothing to undo."); return; }
            ltGfCand = ltGfUndo.Pop();
            ltGfRound = Math.Max(0, ltGfRound - 1);
            LtGfSay("Undo: back to " + LtGfRange(ltGfCand) + ".");
            await LtGfNextRoundAsync();
        }

        private async Task LtGfAllNormalAsync()
        {
            if (ltGfLines.Count == 0) { LtGfSay("Click Start first."); return; }
            await LtGfWriteOnlyAsync(new List<int>());
            LtGfSay("All lines written back to normal.");
            lblLtGf.Text = "All normal.";
        }

        // ================================================================== 2. Breakpoint history

        public sealed class LtBpHistEntry
        {
            public string When { get; set; } = "";
            public string Address { get; set; } = "";
            public string Type { get; set; } = "";
            public string Note { get; set; } = "";
            public List<List<string>> Rows { get; set; } = new List<List<string>>();
        }

        private string ltBpLastAddrText = "", ltBpLastType = "";
        private string LtBpHistPath { get { return Path.Combine(AtDataDir, "BreakpointHistory.json"); } }

        private List<LtBpHistEntry> LtBpHistLoad()
        {
            try
            {
                if (File.Exists(LtBpHistPath))
                {
                    var l = JsonSerializer.Deserialize<List<LtBpHistEntry>>(File.ReadAllText(LtBpHistPath));
                    if (l != null) return l;
                }
            }
            catch (Exception ex) { DebugWrite("BP HISTORY LOAD", ex.ToString()); }
            return new List<LtBpHistEntry>();
        }

        // Called when a breakpoint is stopped: keeps what it found (also when it found nothing).
        private void LtBpHistSave(string note)
        {
            if (ltBpLastAddrText.Length == 0) return;
            var e = new LtBpHistEntry
            {
                When = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Address = ltBpLastAddrText,
                Type = ltBpLastType,
                Note = note ?? ""
            };
            foreach (DataGridViewRow r in gridLtBp.Rows)
            {
                var row = new List<string>();
                foreach (string c in new[] { "Ins", "Code", "LR", "Dar", "Count" }) row.Add(Convert.ToString(r.Cells[c].Value ?? ""));
                e.Rows.Add(row);
            }
            List<LtBpHistEntry> all = LtBpHistLoad();
            all.Insert(0, e);
            while (all.Count > 300) all.RemoveAt(all.Count - 1);
            AtSaveJson(LtBpHistPath, all);
            ltBpLastAddrText = "";
        }

        private void LtBpHistShow()
        {
            List<LtBpHistEntry> all = LtBpHistLoad();
            var f = new Form { Text = "Breakpoint History (" + all.Count + ")", Width = 1000, Height = 600, StartPosition = FormStartPosition.CenterParent };
            var list = new ListBox { Dock = DockStyle.Left, Width = 360, Font = new Font("Consolas", 9.5f) };
            var grid = NewGrid();
            AddGridColumn(grid, "Ins", "Instruction");
            AddGridColumn(grid, "Code", "Code there");
            AddGridColumn(grid, "LR", "LR (caller)");
            AddGridColumn(grid, "Dar", "Data address");
            AddGridColumn(grid, "Count", "Hits");
            grid.Columns["Code"].FillWeight = 220;
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            Action fill = delegate
            {
                list.Items.Clear();
                foreach (LtBpHistEntry e in all)
                    list.Items.Add(e.When + "  " + e.Type.PadRight(5) + " " + e.Address + "  (" + (e.Rows.Count == 0 ? "no hits" : e.Rows.Count + " ins") + ")" + (e.Note.Length > 0 ? "  " + e.Note : ""));
            };
            list.SelectedIndexChanged += delegate
            {
                grid.Rows.Clear();
                if (list.SelectedIndex < 0) return;
                foreach (List<string> r in all[list.SelectedIndex].Rows) grid.Rows.Add(r.Cast<object>().ToArray());
            };
            AddButton(bar, "Copy", 60, delegate { LtCopyGrid(grid); }, "Copies the selected result.");
            AddButton(bar, "Use address again", 125, delegate
            {
                if (list.SelectedIndex < 0) return;
                LtBpHistEntry e = all[list.SelectedIndex];
                txtLtBpAddr.Text = e.Address;
                cmbLtBpType.SelectedIndex = e.Type == "R" ? 1 : e.Type == "RW" ? 2 : e.Type == "X" ? 3 : 0;
                f.Close();
            }, "Puts this address and type back in the Breakpoint tab.");
            AddButton(bar, "Delete", 60, delegate
            {
                if (list.SelectedIndex < 0) return;
                all.RemoveAt(list.SelectedIndex);
                AtSaveJson(LtBpHistPath, all);
                fill();
                grid.Rows.Clear();
            }, "Removes the selected result from the history.");
            grid.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs ev)
            {
                if (ev.RowIndex < 0) return;
                string ins = Convert.ToString(grid.Rows[ev.RowIndex].Cells["Ins"].Value);
                if (!IsEightHex(ins)) return;
                txtCodeAt.Text = ins;
                foreach (TabPage p in mainTabs.TabPages) if (p.Text == "Code") { mainTabs.SelectedTab = p; break; }
                await RunSafeAsync(delegate { return CodeShowAsync(false); });
            };
            f.Controls.Add(grid);
            f.Controls.Add(list);
            f.Controls.Add(bar);
            fill();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            f.Show(this);
        }

        // ================================================================== 4. Breakpoint Queue

        private DataGridView gridLtBq;
        private NumericUpDown numLtBqSec;
        private Label lblLtBq;
        private bool ltBqRunning, ltBqStop;

        private TabPage LtBuildBpQueuePage()
        {
            var page = new TabPage("BP Queue");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Run Queue", 85, async delegate { await RunSafeAsync(LtBqRunAsync); }, "Runs a breakpoint on every ticked row, one after another.");
            AddButton(bar, "Stop", 50, delegate { ltBqStop = true; }, "Stops after the current breakpoint.");
            AddButton(bar, "Add row", 70, delegate { int i = gridLtBq.Rows.Add(); gridLtBq.Rows[i].Cells["On"].Value = true; gridLtBq.Rows[i].Cells["Type"].Value = "Write"; }, "Adds an empty row.");
            AddButton(bar, "Remove row", 85, delegate
            {
                foreach (DataGridViewRow r in gridLtBq.SelectedRows.Cast<DataGridViewRow>().ToList()) gridLtBq.Rows.Remove(r);
                LtSaveGrid(gridLtBq, "BreakpointQueue.json");
            }, "Removes the selected rows.");
            AddButton(bar, "History...", 80, LtBpHistShow, "All earlier breakpoint results with date and time.");
            bar.Controls.Add(NewLabel("Seconds each:"));
            numLtBqSec = new NumericUpDown { Minimum = 3, Maximum = 600, Value = 20, Width = 60 };
            bar.Controls.Add(numLtBqSec);
            lblLtBq = NewLabel("Fill in addresses, tick them, click Run Queue, and do the thing in the game the whole time.");
            bar.Controls.Add(lblLtBq);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Tries many breakpoints for you: each ticked address gets a breakpoint for the number of seconds you choose, then the next one. " +
                       "Keep doing the thing in the game (shooting, driving...) while it runs. 'Result' shows how many instructions each one caught. " +
                       "Every result is also saved in History (double-click a row there to open the code). Execute (X) is not allowed here."
            };

            gridLtBq = LtEditGrid();
            gridLtBq.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On", HeaderText = "On", FillWeight = 25 });
            LtTextCol(gridLtBq, "Addr", "Address or pointer", 130);
            var type = new DataGridViewComboBoxColumn { Name = "Type", HeaderText = "Type", FillWeight = 60 };
            type.Items.AddRange("Write", "Read", "Read + Write");
            gridLtBq.Columns.Add(type);
            LtTextCol(gridLtBq, "Note", "Note", 120);
            LtTextCol(gridLtBq, "Result", "Result", 140).ReadOnly = true;
            LtLoadGrid(gridLtBq, "BreakpointQueue.json");
            if (gridLtBq.Rows.Count == 0) for (int k = 0; k < 3; k++) { int i = gridLtBq.Rows.Add(); gridLtBq.Rows[i].Cells["On"].Value = false; gridLtBq.Rows[i].Cells["Type"].Value = "Write"; }
            gridLtBq.CellEndEdit += delegate { LtSaveGrid(gridLtBq, "BreakpointQueue.json"); };

            page.Controls.Add(gridLtBq);
            page.Controls.Add(help);
            page.Controls.Add(bar);
            return page;
        }

        private async Task LtBqRunAsync()
        {
            if (ltBqRunning) { lblLtBq.Text = "Already running."; return; }
            gridLtBq.EndEdit();
            var rows = gridLtBq.Rows.Cast<DataGridViewRow>().Where(delegate (DataGridViewRow r) { return LtCellOn(r, "On") && LtCell(r, "Addr").Length > 0; }).ToList();
            if (rows.Count == 0) { lblLtBq.Text = "Tick at least one row with an address."; return; }
            ltBqRunning = true; ltBqStop = false;
            int done = 0;
            try
            {
                foreach (DataGridViewRow r in rows)
                {
                    if (ltBqStop) break;
                    string t = LtCell(r, "Type");
                    txtLtBpAddr.Text = LtCell(r, "Addr");
                    cmbLtBpType.SelectedIndex = t == "Read" ? 1 : t == "Read + Write" ? 2 : 0;
                    r.Cells["Result"].Value = "running...";
                    try { await LtBpSetAsync(); }
                    catch (Exception ex) { r.Cells["Result"].Value = "error: " + ex.Message; continue; }
                    int sec = (int)numLtBqSec.Value;
                    for (int s = sec; s > 0 && !ltBqStop; s--)
                    {
                        lblLtBq.Text = "Row " + (done + 1) + "/" + rows.Count + ": " + LtCell(r, "Addr") + " (" + t + ") - " + s + " s left. Keep doing the thing in the game.";
                        await Task.Delay(1000);
                    }
                    try { await LtBpStopAsync(); } catch (Exception ex) { Log("BP Queue: stop failed: " + ex.Message); }
                    int ins = gridLtBp.Rows.Count;
                    r.Cells["Result"].Value = (ins == 0 ? "no hits" : ins + " instruction(s)") + "  " + DateTime.Now.ToString("HH:mm");
                    done++;
                }
                lblLtBq.Text = (ltBqStop ? "Stopped. " : "Done. ") + done + " breakpoint(s) ran. Click History... to see each result.";
            }
            finally
            {
                ltBqRunning = false;
                LtSaveGrid(gridLtBq, "BreakpointQueue.json");
            }
        }

        // ================================================================== 3. Compare (two copied lists)

        private DataGridView gridLtCmp;
        private Label lblLtCmp;
        private CheckBox chkLtCmpOnlyDiff;
        private Dictionary<string, string> ltCmpA = new Dictionary<string, string>(), ltCmpB = new Dictionary<string, string>();
        private List<string> ltCmpOrder = new List<string>();
        private string ltCmpNameA = "", ltCmpNameB = "";

        private TabPage LtBuildComparePage()
        {
            var page = new TabPage("Compare");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Load A...", 70, delegate { LtCmpLoad(true, false); }, "File A (for example rain.txt). A copied Struct Viewer list or ADDRESS VALUE lines.");
            AddButton(bar, "Load B...", 70, delegate { LtCmpLoad(false, false); }, "File B (for example dry.txt).");
            AddButton(bar, "Paste A", 60, delegate { LtCmpLoad(true, true); }, "Uses the text on the clipboard as A (after Copy in the Struct Viewer).");
            AddButton(bar, "Paste B", 60, delegate { LtCmpLoad(false, true); }, "Uses the text on the clipboard as B.");
            chkLtCmpOnlyDiff = new CheckBox { Text = "Only differences", Checked = true, AutoSize = true, Padding = new Padding(8, 6, 4, 0) };
            chkLtCmpOnlyDiff.CheckedChanged += delegate { LtCmpFill(); };
            bar.Controls.Add(chkLtCmpOnlyDiff);
            AddButton(bar, "Copy", 50, delegate { LtCopyGrid(gridLtCmp); }, "Copies the list.");
            AddButton(bar, "B lines to clipboard", 135, LtCmpCopyBLines, "Copies the differences as ADDRESS VALUE lines with the B values (ready for Multi-write or Cheats).");
            lblLtCmp = NewLabel("Load two lists (A and B).");
            bar.Controls.Add(lblLtCmp);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Compares two saved lists, like the rain/dry Struct Viewer copies. Lists from the Struct Viewer are matched by offset (+000, +004...), so it also works " +
                       "when the object moved. Other lists (ADDRESS VALUE) are matched by address."
            };
            gridLtCmp = NewGrid();
            gridLtCmp.Font = new Font("Consolas", 10f);
            AddGridColumn(gridLtCmp, "Key", "Offset / address");
            AddGridColumn(gridLtCmp, "AddrB", "Address (B)");
            AddGridColumn(gridLtCmp, "A", "A");
            AddGridColumn(gridLtCmp, "B", "B");
            AddGridColumn(gridLtCmp, "AV", "A as value");
            AddGridColumn(gridLtCmp, "BV", "B as value");
            page.Controls.Add(gridLtCmp);
            page.Controls.Add(help);
            page.Controls.Add(bar);
            return page;
        }

        private readonly Dictionary<string, string> ltCmpAddrB = new Dictionary<string, string>();

        private void LtCmpLoad(bool isA, bool fromClipboard)
        {
            string text, name;
            if (fromClipboard)
            {
                text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                name = "clipboard";
            }
            else
            {
                using (var d = new OpenFileDialog { Filter = "Text files|*.txt;*.tsv;*.csv|All files|*.*" })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    text = File.ReadAllText(d.FileName);
                    name = Path.GetFileName(d.FileName);
                }
            }
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            var addrOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in text.Split('\n'))
            {
                string[] tok = raw.Trim().Split(new[] { '\t', ' ', ';', ',', '=' }, StringSplitOptions.RemoveEmptyEntries);
                if (tok.Length < 2) continue;
                int a = -1;
                for (int i = 0; i < tok.Length; i++) if (IsEightHex(tok[i])) { a = i; break; }
                if (a < 0) continue;
                int v = -1;
                for (int i = a + 1; i < tok.Length; i++) if (IsEightHex(tok[i])) { v = i; break; }
                if (v < 0) continue;
                string key = tok[0].StartsWith("+", StringComparison.Ordinal) ? tok[0].ToUpperInvariant() : tok[a].ToUpperInvariant();
                if (!map.ContainsKey(key)) order.Add(key);
                map[key] = tok[v].ToUpperInvariant();
                addrOf[key] = tok[a].ToUpperInvariant();
            }
            if (map.Count == 0) { lblLtCmp.Text = "No ADDRESS VALUE lines found in " + name + "."; return; }
            if (isA) { ltCmpA = map; ltCmpNameA = name; ltCmpOrder = order; }
            else
            {
                ltCmpB = map; ltCmpNameB = name;
                ltCmpAddrB.Clear();
                foreach (var kv in addrOf) ltCmpAddrB[kv.Key] = kv.Value;
                foreach (string k in order) if (!ltCmpOrder.Contains(k)) ltCmpOrder.Add(k);
            }
            LtCmpFill();
        }

        private static string LtCmpAsValue(string hex)
        {
            if (!IsEightHex(hex)) return "";
            string v;
            LtGuessKind(ParseHexUInt(hex), out v);
            return v;
        }

        private void LtCmpFill()
        {
            gridLtCmp.Rows.Clear();
            int diffs = 0, shown = 0;
            foreach (string k in ltCmpOrder)
            {
                string a, b;
                ltCmpA.TryGetValue(k, out a);
                ltCmpB.TryGetValue(k, out b);
                bool diff = a != b;
                if (diff) diffs++;
                if (chkLtCmpOnlyDiff.Checked && !diff) continue;
                string addrB;
                ltCmpAddrB.TryGetValue(k, out addrB);
                int i = gridLtCmp.Rows.Add(k, addrB ?? "", a ?? "(missing)", b ?? "(missing)", LtCmpAsValue(a), LtCmpAsValue(b));
                if (diff) gridLtCmp.Rows[i].DefaultCellStyle.ForeColor = Color.FromArgb(220, 100, 0);
                shown++;
            }
            lblLtCmp.Text = "A = " + (ltCmpNameA.Length > 0 ? ltCmpNameA + " (" + ltCmpA.Count + ")" : "-") + ",  B = " + (ltCmpNameB.Length > 0 ? ltCmpNameB + " (" + ltCmpB.Count + ")" : "-") +
                            ":  " + diffs + " differences.";
        }

        private void LtCmpCopyBLines()
        {
            var sb = new StringBuilder();
            foreach (DataGridViewRow r in gridLtCmp.Rows)
            {
                string addr = Convert.ToString(r.Cells["AddrB"].Value);
                string key = Convert.ToString(r.Cells["Key"].Value);
                string b = Convert.ToString(r.Cells["B"].Value);
                if (!IsEightHex(b)) continue;
                if (!IsEightHex(addr)) addr = IsEightHex(key) ? key : "";
                if (addr.Length == 0) continue;
                if (Convert.ToString(r.Cells["A"].Value) == b) continue;
                sb.AppendLine(addr + " " + b);
            }
            if (sb.Length == 0) { lblLtCmp.Text = "No differences to copy."; return; }
            Clipboard.SetText(sb.ToString());
            lblLtCmp.Text = "Copied the B values of the differences.";
        }

        // ================================================================== 5. Struct Viewer: snapshots A/B + colors

        private byte[] ltStSnapA, ltStSnapB;
        private uint ltStSnapAStart, ltStSnapBStart;
        private CheckBox chkLtStOnlyAB;

        private void LtStAddSnapshotButtons(FlowLayoutPanel bar)
        {
            AddButton(bar, "Snap A", 60, delegate { LtStSnap(true); }, "Remembers all values now as A (for example while it rains).");
            AddButton(bar, "Snap B", 60, delegate { LtStSnap(false); }, "Remembers all values now as B (for example when it's dry). Rows that differ get an 'A → B' text.");
            chkLtStOnlyAB = new CheckBox { Text = "Only A/B differences", AutoSize = true, Padding = new Padding(4, 6, 4, 0) };
            chkLtStOnlyAB.CheckedChanged += delegate { if (ltStBytes != null && ltStBytes.Length > 0) LtStFill(); };
            bar.Controls.Add(chkLtStOnlyAB);
        }

        private void LtStSnap(bool a)
        {
            if (ltStBytes == null || ltStBytes.Length == 0) { Log("Struct Viewer: click Go first."); return; }
            if (a) { ltStSnapA = (byte[])ltStBytes.Clone(); ltStSnapAStart = ltStStart; }
            else { ltStSnapB = (byte[])ltStBytes.Clone(); ltStSnapBStart = ltStStart; }
            LtStFill();
            Log("Struct Viewer: snapshot " + (a ? "A" : "B") + " taken of " + ltStStart.ToString("X8") + ".");
        }

        // Fills the "A → B" column and the type colors. Called at the end of LtStFill.
        private void LtStDecorate()
        {
            int rows = gridLtSt.Rows.Count;
            bool haveAB = ltStSnapA != null && ltStSnapB != null && ltStSnapAStart == ltStStart && ltStSnapBStart == ltStStart;
            if (haveAB || (chkLtStOnlyAB != null && chkLtStOnlyAB.Checked)) gridLtSt.CurrentCell = null;
            int diffs = 0;
            for (int r = 0; r < rows; r++)
            {
                DataGridViewRow row = gridLtSt.Rows[r];
                string kind = Convert.ToString(row.Cells["Kind"].Value);
                Color back = kind == "POINTER" ? Color.FromArgb(225, 235, 255) : kind == "float" ? Color.FromArgb(225, 245, 225)
                           : kind == "number" || kind == "number (-)" ? Color.FromArgb(255, 248, 215) : kind == "text" ? Color.FromArgb(240, 228, 250)
                           : kind == "code address" ? Color.FromArgb(255, 232, 215) : Color.Empty;
                row.Cells["Kind"].Style.BackColor = back;
                string ab = "";
                if (haveAB && r * 4 + 4 <= ltStSnapA.Length && r * 4 + 4 <= ltStSnapB.Length)
                {
                    uint a = LtWordAt(ltStSnapA, r * 4), b = LtWordAt(ltStSnapB, r * 4);
                    if (a != b)
                    {
                        string va, vb;
                        LtGuessKind(a, out va); LtGuessKind(b, out vb);
                        ab = a.ToString("X8") + " → " + b.ToString("X8") + "   (" + va + " → " + vb + ")";
                        diffs++;
                    }
                }
                row.Cells["AB"].Value = ab;
                row.Cells["AB"].Style.BackColor = ab.Length > 0 ? Color.FromArgb(255, 225, 200) : Color.Empty;
                bool show = !(chkLtStOnlyAB != null && chkLtStOnlyAB.Checked && haveAB) || ab.Length > 0;
                if (row.Visible != show) row.Visible = show;
            }
            if (haveAB) lblLtSt.Text += "  A/B: " + diffs + " different.";
            else if (ltStSnapA != null && ltStSnapB == null && ltStSnapAStart == ltStStart) lblLtSt.Text += "  (Snap A taken, now Snap B.)";
        }

        // ================================================================== 8. Code tab: which class owns this function?

        private async Task CodeWhichClassAsync()
        {
            CodeRequireLoaded();
            uint at;
            try { at = CodeSelectedAddress(); }
            catch { string t = CleanHex(txtCodeAt.Text); if (!IsEightHex(t)) throw; at = ParseHexUInt(t); }
            uint f = CodeFunctionStart(at);
            await CodeEnsureDataSegAsync();
            var found = new List<string>();
            foreach (uint hit in CodeFindWord(f))
            {
                for (int k = 0; k < 400; k++)
                {
                    uint vt = hit - 8 - (uint)k * 8;
                    uint? ti = CodeSegWord(vt);
                    if (!ti.HasValue) break;
                    uint? nameP = CodeSegWord(ti.Value + 4);
                    string name = nameP.HasValue ? CodeSegString(nameP.Value) : null;
                    if (name != null)
                    {
                        string s = name + "  (function #" + k + " in its table at " + vt.ToString("X8") + ")";
                        if (!found.Contains(s)) found.Add(s);
                        break;
                    }
                }
            }
            if (found.Count == 0)
            {
                lblCodeStatus.Text = "Function " + f.ToString("X8") + ": no class found (it is not in a function table, so it's called directly; use 'Who Calls This').";
                return;
            }
            lblCodeStatus.Text = "Function " + f.ToString("X8") + " belongs to: " + string.Join("  |  ", found.Take(4)) + (found.Count > 4 ? "  (+" + (found.Count - 4) + " more, see log)" : "");
            Log("Which class? " + f.ToString("X8") + ": " + string.Join("; ", found));
        }

        // A class name: at least 3 letters/digits/_<>:, ends with 0.
        private string CodeSegString(uint a)
        {
            if (codeDataSeg == null || a < codeDataSegBase) return null;
            long off = (long)a - codeDataSegBase;
            if (off >= codeDataSeg.Length) return null;
            if (off > 0 && codeDataSeg[off - 1] != 0) return null;
            var sb = new StringBuilder();
            for (long i = off; i < codeDataSeg.Length && sb.Length < 200; i++)
            {
                byte c = codeDataSeg[i];
                if (c == 0) break;
                if (c < 32 || c >= 127) return null;
                sb.Append((char)c);
            }
            string s = sb.ToString();
            if (s.Length < 3 || !(char.IsLetter(s[0]) || s[0] == '_')) return null;
            return s;
        }

        // ================================================================== 9. Search: save / load results

        private void SearchSaveResults()
        {
            if (searchBigMode) { Log("Search: too many results to save. Do one more Next Scan first (under " + SearchListThreshold.ToString("N0", CultureInfo.InvariantCulture) + ")."); return; }
            if (searchResults.Count == 0) { Log("Search: no results to save."); return; }
            using (var d = new SaveFileDialog { Filter = "MIYABI search|*.mysearch|Text|*.txt", FileName = "Search_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".mysearch" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder();
                sb.AppendLine("MIYABI-SEARCH 1 " + (searchRangeStartText ?? CleanHex(txtSearchStart.Text)) + " " + (searchRangeEndText ?? CleanHex(txtSearchEnd.Text)) + " " + Convert.ToString(cmbSearchType.SelectedItem).Replace(' ', '_'));
                foreach (SearchResultItem it in searchResults) sb.Append(it.Address.ToString("X8")).Append(' ').Append(it.Value.ToString("X8")).Append('\n');
                File.WriteAllText(d.FileName, sb.ToString());
                Log("Search: saved " + searchResults.Count.ToString("N0", CultureInfo.InvariantCulture) + " results to " + Path.GetFileName(d.FileName) + ".");
            }
        }

        private void SearchLoadResults()
        {
            if (searchBusy) { Log("Search: wait for the scan to finish first."); return; }
            using (var d = new OpenFileDialog { Filter = "MIYABI search|*.mysearch;*.txt|All files|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string[] lines = File.ReadAllLines(d.FileName);
                if (lines.Length == 0 || !lines[0].StartsWith("MIYABI-SEARCH", StringComparison.Ordinal)) { Log("Search: that is not a saved MIYABI search."); return; }
                string[] h = lines[0].Split(' ');
                ClearSearchState();
                for (int i = 1; i < lines.Length; i++)
                {
                    string[] p = lines[i].Split(' ');
                    if (p.Length < 2 || !IsEightHex(p[0]) || !IsEightHex(p[1])) continue;
                    AddSearchResult(ParseHexUInt(p[0]), ParseHexUInt(p[1]), 0, false);
                }
                if (h.Length >= 4)
                {
                    txtSearchStart.Text = h[2];
                    txtSearchEnd.Text = h[3];
                    searchRangeStartText = CleanHex(h[2]);
                    searchRangeEndText = CleanHex(h[3]);
                }
                if (h.Length >= 5)
                {
                    string type = h[4].Replace('_', ' ');
                    for (int i = 0; i < cmbSearchType.Items.Count; i++) if (Convert.ToString(cmbSearchType.Items[i]) == type) { cmbSearchType.SelectedIndex = i; break; }
                }
                searchActive = searchResults.Count > 0;
                searchBigMode = false;
                RefreshSearchResultsGridCount();
                Log("Search: loaded " + searchResults.Count.ToString("N0", CultureInfo.InvariantCulture) + " results. Next Scan with 'Changed Value' / 'Unchanged Value' now compares with the values in the file (no new First Scan needed).");
            }
        }

        // ================================================================== 10. Auto-reconnect

        private System.Windows.Forms.Timer reconnectTimer;
        private CheckBox chkAutoReconnect;
        private int reconnectFails;
        private bool reconnectLost, reconnectBusy;

        private void ReconnectSetup(Control top)
        {
            chkAutoReconnect = new CheckBox { Text = "Auto-reconnect", Checked = true, AutoSize = true, Padding = new Padding(6, 6, 0, 0) };
            Tip(chkAutoReconnect, "Checks the connection every 5 seconds. If the Wii U restarts (or the game reloads the plugin), MIYABI connects again by itself.");
            top.Controls.Add(chkAutoReconnect);
            reconnectTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            reconnectTimer.Tick += async delegate { await ReconnectTickAsync(); };
            reconnectTimer.Start();
        }

        private async Task ReconnectTickAsync()
        {
            if (reconnectBusy || !memoryConnected || chkAutoReconnect == null || !chkAutoReconnect.Checked) return;
            if (searchBusy || ltBpBusy || ltScrBusy) return;
            reconnectBusy = true;
            try
            {
                string reply = "";
                try { reply = await SendCommandAsync("PING", 2500, null); } catch (Exception ex) { reply = "ERR " + ex.Message; }
                bool ok = reply.StartsWith("OK ", StringComparison.OrdinalIgnoreCase);
                if (ok)
                {
                    if (reconnectLost)
                    {
                        reconnectLost = false;
                        Log("Auto-reconnect: the Wii U answers again (" + reply.Trim() + "). Connected. (Breakpoints were reset by the restart: set them again.)");
                        pluginHasDumpBin = null;
                        pluginHasSearchRange = null;
                        try { await GiDetectAsync(); } catch (Exception ex) { DebugWrite("RECONNECT GI", ex.ToString()); }
                    }
                    reconnectFails = 0;
                    return;
                }
                reconnectFails++;
                if (reconnectFails == 3 && !reconnectLost)
                {
                    reconnectLost = true;
                    Log("Auto-reconnect: the Wii U doesn't answer (restarting? game closed?). MIYABI keeps trying every 5 seconds.");
                }
            }
            finally { reconnectBusy = false; }
        }

        // ================================================================== 11. Live Screen

        private PictureBox picLtScr;
        private ComboBox cmbLtScrTarget, cmbLtScrSize;
        private CheckBox chkLtScrFast, chkLtScrNonstop;
        private ComboBox cmbLtScrBright;
        private TcpClient ltScrClient;
        private NumericUpDown numLtScrMs;
        private Label lblLtScr;
        private System.Windows.Forms.Timer ltScrTimer;
        private bool ltScrBusy, ltScrNew, ltScrJpg;
        private ComboBox cmbLtScrFormat;
        private int ltScrFrames;
        private DateTime ltScrFpsStart;

        private TabPage LtBuildScreenPage()
        {
            var page = new TabPage("Live Screen");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Start", 60, async delegate { await RunSafeAsync(LtScrStartAsync); }, "Shows the Wii U picture here (needs plugin v0.8.0).");
            AddButton(bar, "Stop", 50, delegate { ltScrTimer.Stop(); LtScrClose(); lblLtScr.Text = "Stopped."; }, "Stops the picture.");
            AddButton(bar, "One picture", 85, async delegate { await RunSafeAsync(delegate { return LtScrGrabAsync(true); }); }, "Gets one picture.");
            AddButton(bar, "Screenshot (full size)", 145, async delegate { await RunSafeAsync(LtScrScreenshotAsync); },
                "Gets ONE picture in the real size of the game (1280x720), in full colors, and asks where to save it as PNG. Takes a few seconds. Needs plugin v0.8.1.");
            AddButton(bar, "Save PNG...", 85, LtScrSave, "Saves the picture you see now.");
            cmbLtScrTarget = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
            cmbLtScrTarget.Items.AddRange(new object[] { "TV", "GamePad" });
            cmbLtScrTarget.SelectedIndex = 0;
            bar.Controls.Add(cmbLtScrTarget);
            cmbLtScrSize = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
            cmbLtScrSize.Items.AddRange(new object[] { "214x120", "320x180", "427x240", "480x270", "640x360", "854x480" });
            cmbLtScrSize.SelectedIndex = 4;
            Tip(cmbLtScrSize, "Bigger = sharper but slower (and the game may stutter a little).");
            bar.Controls.Add(cmbLtScrSize);
            bar.Controls.Add(NewLabel("Every (ms):"));
            numLtScrMs = new NumericUpDown { Minimum = 20, Maximum = 5000, Value = 100, Increment = 20, Width = 65 };
            numLtScrMs.ValueChanged += delegate { ltScrTimer.Interval = (int)numLtScrMs.Value; };
            bar.Controls.Add(numLtScrMs);
            chkLtScrNonstop = new CheckBox { Text = "Non-stop", Checked = true, AutoSize = true, Padding = new Padding(4, 6, 0, 0) };
            Tip(chkLtScrNonstop, "Asks for the next picture right after the last one arrived (least delay). Off = wait 'Every (ms)' between pictures.");
            bar.Controls.Add(chkLtScrNonstop);
            chkLtScrFast = new CheckBox { Text = "Fast colors", Checked = true, Visible = false };
            cmbLtScrFormat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
            cmbLtScrFormat.Items.AddRange(new object[] { "JPEG (least delay)", "Fast colors", "Full colors" });
            cmbLtScrFormat.SelectedIndex = 0;
            Tip(cmbLtScrFormat, "v19.6: JPEG = the Wii U packs the picture ~10x smaller (needs plugin v0.8.2) = much less delay. Fast colors = half size (v0.8.1). Full colors = biggest, slowest.");
            bar.Controls.Add(cmbLtScrFormat);
            cmbLtScrBright = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
            cmbLtScrBright.Items.AddRange(new object[] { "Bright: Auto", "Bright: On", "Bright: Off" });
            cmbLtScrBright.SelectedIndex = 1;
            Tip(cmbLtScrBright, "v19.5: the game's picture is stored 'dark' (linear) and the Wii U brightens it when it sends it to the TV. On = MIYABI brightens it the same way. Auto = only when the plugin says so. Off = raw.");
            bar.Controls.Add(cmbLtScrBright);
            lblLtScr = NewLabel("EXPERIMENTAL. Needs MiniGeckoUServer v0.8.0 (v0.8.1 for sharper/faster).");
            bar.Controls.Add(lblLtScr);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "A small live picture of the Wii U, so you can watch the game while you test codes from the PC. It is low quality and a few pictures per second on purpose: " +
                       "every picture costs the game a tiny bit of time. Nothing happens to the game when this tab is stopped."
            };
            picLtScr = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };

            page.Controls.Add(picLtScr);
            page.Controls.Add(help);
            page.Controls.Add(bar);
            ltScrTimer = new System.Windows.Forms.Timer();
            ltScrTimer.Tick += async delegate { await LtScrGrabAsync(false); };
            return page;
        }

        private async Task LtScrStartAsync()
        {
            if (!memoryConnected) throw new InvalidOperationException("Connect to the Wii U first.");
            string ver = "";
            try { ver = (await SendCommandWithRetryAsync("VERSION", 3000, null, 1) ?? "").Trim(); } catch { }
            if (!LtPluginAtLeast(ver, 0, 8, 0))
            {
                lblLtScr.Text = "Needs MiniGeckoUServer v0.8.0 or newer (you have " + (ver.Length > 0 ? ver : "an older one") + ").";
                return;
            }
            ltScrNew = LtPluginAtLeast(ver, 0, 8, 1);
            ltScrJpg = LtPluginAtLeast(ver, 0, 8, 2);
            if (!ltScrJpg && cmbLtScrFormat.SelectedIndex == 0) Log("Live Screen: JPEG needs plugin v0.8.2 (you have " + ver + "), using Fast colors for now.");
            if (!ltScrNew) Log("Live Screen: plugin " + ver + " works, but v0.8.1 is sharper and faster (sizes above 480x270, Fast colors, screenshots).");
            ltScrFrames = 0;
            ltScrFpsStart = DateTime.Now;
            ltScrTimer.Interval = (int)numLtScrMs.Value;
            ltScrTimer.Start();
            lblLtScr.Text = "Starting...";
        }

        private async Task LtScrGrabAsync(bool throwErrors)
        {
            if (ltScrBusy || !memoryConnected) return;
            ltScrBusy = true;
            try
            {
                string[] wh = Convert.ToString(cmbLtScrSize.SelectedItem).Split('x');
                int fsel = cmbLtScrFormat.SelectedIndex;
                if (fsel == 0 && !ltScrJpg) fsel = 1;
                string fmtArg = "";
                if (fsel == 0) fmtArg = " JPG 60" + (cmbLtScrBright.SelectedIndex == 1 ? " G" : " N");
                else if (fsel == 1 && ltScrNew) fmtArg = " 565";
                string cmd = "SCREEN " + (cmbLtScrTarget.SelectedIndex == 1 ? "DRC" : "TV") + " " + wh[0] + " " + wh[1] + fmtArg;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var frame = await LtScrRequestAsync(cmd);
                Image old = picLtScr.Image;
                picLtScr.Image = frame.Item1;
                if (old != null) old.Dispose();
                ltScrFrames++;
                frame = Tuple.Create(frame.Item1, frame.Item2 + ", total " + watch.ElapsedMilliseconds + " ms");
                double sec = (DateTime.Now - ltScrFpsStart).TotalSeconds;
                lblLtScr.Text = frame.Item2 + (sec > 1 ? "   " + (ltScrFrames / sec).ToString("0.0", CultureInfo.InvariantCulture) + " pictures/s" : "");
            }
            catch (Exception ex)
            {
                if (throwErrors) throw;
                lblLtScr.Text = "Picture failed: " + ex.Message + (ltScrTimer.Enabled ? " (still trying)" : "");
            }
            finally
            {
                ltScrBusy = false;
                // Non-stop: ask for the next picture right away (the timer then only works as a backup).
                if (ltScrTimer.Enabled && chkLtScrNonstop.Checked && !throwErrors)
                {
                    ltScrTimer.Stop();
                    ltScrTimer.Interval = 15;
                    ltScrTimer.Start();
                }
                else if (ltScrTimer.Enabled && ltScrTimer.Interval != (int)numLtScrMs.Value) ltScrTimer.Interval = (int)numLtScrMs.Value;
            }
        }

        private void LtScrClose()
        {
            try { if (ltScrClient != null) ltScrClient.Close(); } catch { }
            ltScrClient = null;
        }

        // Keeps one connection open for the pictures (no new connection per picture = less delay).
        // The plugin closes it when another MIYABI command comes in; then we simply connect again.
        private async Task<Tuple<Bitmap, string>> LtScrRequestAsync(string cmd)
        {
            string ip = txtIp.Text.Trim();
            int port = (int)numPort.Value;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                TcpClient c = ltScrClient;
                bool fresh = false;
                if (c == null || !c.Connected)
                {
                    LtScrClose();
                    c = new TcpClient { NoDelay = true, ReceiveBufferSize = 1 << 20 };
                    var t = c.ConnectAsync(ip, port);
                    if (await Task.WhenAny(t, Task.Delay(3000)) != t) { try { c.Close(); } catch { } throw new TimeoutException("Connect timeout."); }
                    await t;
                    c.ReceiveTimeout = 6000;
                    c.SendTimeout = 3000;
                    ltScrClient = c;
                    fresh = true;
                }
                try
                {
                    TcpClient cc = c;
                    int bright = cmbLtScrBright.SelectedIndex;
                    return await Task.Run(delegate { return LtScrFetch(cc, cmd, bright); });
                }
                catch (Exception) when (!fresh)
                {
                    LtScrClose();   // old connection was closed by the plugin: try once with a new one
                }
                catch
                {
                    LtScrClose();
                    throw;
                }
            }
            throw new IOException("No connection.");
        }

        private async Task LtScrScreenshotAsync()
        {
            if (!memoryConnected) throw new InvalidOperationException("Connect to the Wii U first.");
            bool wasOn = ltScrTimer.Enabled;
            ltScrTimer.Stop();
            for (int i = 0; i < 100 && ltScrBusy; i++) await Task.Delay(20);
            ltScrBusy = true;
            try
            {
                lblLtScr.Text = "Getting a full-size picture (a few seconds)...";
                var frame = await LtScrRequestAsync("SCREEN " + (cmbLtScrTarget.SelectedIndex == 1 ? "DRC" : "TV") + " 1920 1080");
                Image old = picLtScr.Image;
                picLtScr.Image = frame.Item1;
                if (old != null) old.Dispose();
                lblLtScr.Text = frame.Item2;
                if (frame.Item1.Width <= 480) lblLtScr.Text += "  (small: install plugin v0.8.1 for full size)";
            }
            finally { ltScrBusy = false; }
            LtScrSave();
            if (wasOn) ltScrTimer.Start();
        }

        private static byte[] ltScrGamma;

        // linear -> sRGB (what the Wii U does when it sends an sRGB picture to the TV)
        private static byte[] LtScrGammaTable()
        {
            if (ltScrGamma != null) return ltScrGamma;
            var t = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                double c = i / 255.0;
                double v = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1.0 / 2.4) - 0.055;
                t[i] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(v * 255.0)));
            }
            ltScrGamma = t;
            return t;
        }

        private static Tuple<Bitmap, string> LtScrFetch(TcpClient client, string cmd, int bright)
        {
            {
                NetworkStream s = client.GetStream();
                {
                    byte[] req = Encoding.ASCII.GetBytes(cmd + "\n");
                    s.Write(req, 0, req.Length);
                    var head = new StringBuilder();
                    while (true)
                    {
                        int c = s.ReadByte();
                        if (c < 0) throw new IOException("The Wii U closed the connection.");
                        if (c == '\n') break;
                        head.Append((char)c);
                        if (head.Length > 300) throw new IOException("Bad answer.");
                    }
                    string h = head.ToString().Trim();
                    if (h.StartsWith("ERR BAD_COMMAND", StringComparison.OrdinalIgnoreCase) || h.StartsWith("ERR UNKNOWN", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("the plugin doesn't know SCREEN. Install MiniGeckoUServer v0.8.0.");
                    if (!h.StartsWith("OK SCREEN", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(h);
                    string[] p = h.Split(' ');
                    int w = int.Parse(p[2], CultureInfo.InvariantCulture), hh = int.Parse(p[3], CultureInfo.InvariantCulture);
                    int srcW = int.Parse(p[4], CultureInfo.InvariantCulture), srcH = int.Parse(p[5], CultureInfo.InvariantCulture);
                    int bytes = int.Parse(p[7], CultureInfo.InvariantCulture);
                    bool f565 = p.Length > 8 && p[8] == "565";
                    bool fjpg = p.Length > 8 && p[8] == "JPG";
                    string wiiMs = p.Length > 9 ? p[9] : "";
                    bool gammaDone = p.Length > 10 && p[10] == "G";
                    if (w <= 0 || hh <= 0 || bytes <= 0 || bytes > 64 * 1024 * 1024 || (!fjpg && bytes != w * hh * (f565 ? 2 : 4))) throw new IOException("Bad picture size.");
                    var data = new byte[bytes];
                    int got = 0;
                    while (got < bytes)
                    {
                        int n = s.Read(data, got, bytes - got);
                        if (n <= 0) throw new IOException("Picture cut off.");
                        got += n;
                    }
                    string info = "Picture " + w + "x" + hh + (fjpg ? " JPEG " + (bytes / 1024) + " KB" : f565 ? " fast colors" : "") + " (Wii U " + srcW + "x" + srcH + (wiiMs.Length > 0 ? ", Wii U " + wiiMs + " ms" : "") + ")";
                    if (fjpg)
                    {
                        Bitmap jb;
                        using (var ms = new MemoryStream(data))
                        using (Image img = Image.FromStream(ms))
                            jb = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                        using (var ms2 = new MemoryStream(data))
                        using (Image img2 = Image.FromStream(ms2))
                        using (Graphics gr = Graphics.FromImage(jb)) gr.DrawImage(img2, 0, 0, img2.Width, img2.Height);
                        bool wantG = !gammaDone && (bright == 1 || (bright == 0 && p.Length > 6 && p[6] == "1"));
                        if (wantG)
                        {
                            byte[] g = LtScrGammaTable();
                            BitmapData jd = jb.LockBits(new Rectangle(0, 0, jb.Width, jb.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                            int len = jd.Stride * jb.Height;
                            var buf = new byte[len];
                            Marshal.Copy(jd.Scan0, buf, 0, len);
                            for (int i = 0; i + 3 < len; i += 4) { buf[i] = g[buf[i]]; buf[i + 1] = g[buf[i + 1]]; buf[i + 2] = g[buf[i + 2]]; }
                            Marshal.Copy(buf, 0, jd.Scan0, len);
                            jb.UnlockBits(jd);
                        }
                        return Tuple.Create(jb, info);
                    }
                    if (f565)
                    {
                        // 2 bytes per pixel, big endian RRRRRGGG GGGBBBBB -> B G R A
                        var full = new byte[w * hh * 4];
                        for (int i = 0, o = 0; i < bytes; i += 2, o += 4)
                        {
                            int v = (data[i] << 8) | data[i + 1];
                            int r5 = v >> 11, g6 = (v >> 5) & 63, b5 = v & 31;
                            full[o] = (byte)((b5 << 3) | (b5 >> 2));
                            full[o + 1] = (byte)((g6 << 2) | (g6 >> 4));
                            full[o + 2] = (byte)((r5 << 3) | (r5 >> 2));
                            full[o + 3] = 255;
                        }
                        data = full;
                    }
                    else
                    {
                        // Wii U gives R G B A per pixel; Windows wants B G R A.
                        for (int i = 0; i < bytes; i += 4) { byte r = data[i]; data[i] = data[i + 2]; data[i + 2] = r; data[i + 3] = 255; }
                    }
                    bool srgbFlag = p.Length > 6 && p[6] == "1";
                    bool doGamma = bright == 1 || (bright == 0 && srgbFlag);
                    if (doGamma)
                    {
                        byte[] g = LtScrGammaTable();
                        for (int i = 0; i < data.Length; i += 4) { data[i] = g[data[i]]; data[i + 1] = g[data[i + 1]]; data[i + 2] = g[data[i + 2]]; }
                    }
                    var bmp = new Bitmap(w, hh, PixelFormat.Format32bppArgb);
                    BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, hh), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    for (int y = 0; y < hh; y++) Marshal.Copy(data, y * w * 4, bd.Scan0 + y * bd.Stride, w * 4);
                    bmp.UnlockBits(bd);
                    return Tuple.Create(bmp, info);
                }
            }
        }

        private void LtScrSave()
        {
            if (picLtScr.Image == null) { lblLtScr.Text = "No picture yet."; return; }
            using (var d = new SaveFileDialog { Filter = "PNG picture|*.png", FileName = "WiiU_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                picLtScr.Image.Save(d.FileName, ImageFormat.Png);
                lblLtScr.Text = "Saved " + Path.GetFileName(d.FileName) + ".";
            }
        }
    }
}
