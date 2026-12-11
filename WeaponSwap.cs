using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v20.1: Weapon Swap (Live Tools > Weapon Swap). Watch Dogs (Wii U, 0005000010140500) only.
    // Every gun keeps a link to its "settings block" at gun + 3BC (how it shoots: damage, full-auto, spread...).
    // The game sets that link when you take out a gun (099A8C20, at 099A8E50/E64). A small code cave at 0E251100
    // (hook 099A8E6C) looks the block up in a list at 0E251200 (pairs: from block, to block, 0 = end) and swaps it.
    // The list sits in the code area: the game can read it but never writes there, so it can't be wiped.
    // "Grab Gun" sets a one-time Execute breakpoint on the shoot code 099B0DE8, takes r3 (the gun) and reads gun + 3BC.
    public sealed partial class Form1
    {
        private const uint WsShootCode = 0x099B0DE8;
        private const uint WsListAddr = 0x0E251200;
        private const int WsMaxPairs = 32;
        private const string WsGunsFile = "WeaponSwapGuns.json";
        private const string WsPairsFile = "WeaponSwapPairs.json";

        private static readonly uint[] WsCave =
        {
            0x819E03BC, 0x3D600E25, 0x616B1200, 0x814B0000, 0x2C0A0000, 0x41820020, 0x7C0A6000, 0x40820010,
            0x818B0004, 0x919E03BC, 0x4800000C, 0x396B0008, 0x4BFFFFDC, 0x386C008C, 0x3D80098B, 0x618C9BD0,
            0x7D8903A6, 0x4E800421, 0x80FE03BC, 0x38670098, 0x3D80099A, 0x618C8E7C, 0x7D8903A6, 0x4E800420
        };
        private const uint WsCaveAddr = 0x0E251100;
        private const uint WsHookAddr = 0x099A8E6C;
        private static readonly uint[] WsHookOn = { 0x3D800E25, 0x618C1100, 0x7D8903A6, 0x4E800420 };
        private static readonly uint[] WsHookOff = { 0x386C008C, 0x4BF10D61, 0x80FE03BC, 0x38670098 };

        private DataGridView gridWsGuns, gridWsPairs;
        private TextBox txtWsName;
        private Label lblWs;
        private bool wsBusy;

        private TabPage LtBuildWeaponSwapPage()
        {
            var page = new TabPage("Weapon Swap");

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Turn On", 75, async delegate { await RunSafeAsync(WsTurnOnAsync); }, "Writes the swap code and your list to the game. Then take out a gun to swap it.");
            AddButton(bar, "Turn Off", 75, async delegate { await RunSafeAsync(WsTurnOffAsync); }, "Puts the game code back. Guns become normal the next time you take them out.");
            AddButton(bar, "Apply List", 85, async delegate { await RunSafeAsync(WsApplyListAsync); }, "Writes the swap list again (after you changed it). Take out the gun again to see the change.");
            AddButton(bar, "Copy Lines", 85, WsCopyLines, "Copies all lines (cave, list, hook) so you can keep them as a cheat.");
            lblWs = NewLabel("Watch Dogs only. Step 1: grab your guns. Step 2: make the swap list. Step 3: Turn On, then take out the gun.");
            bar.Controls.Add(lblWs);

            var grabBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            grabBar.Controls.Add(NewLabel("Gun name:"));
            txtWsName = new TextBox { Width = 120 };
            Tip(txtWsName, "Type the name of the gun you are holding, for example U100.");
            grabBar.Controls.Add(txtWsName);
            AddButton(grabBar, "Grab Gun (shoot once)", 150, async delegate { await RunSafeAsync(WsGrabAsync); }, "Hold the gun, click this, then shoot once in the game. MIYABI finds the gun's settings block.");
            AddButton(grabBar, "Remove Gun", 90, delegate
            {
                foreach (DataGridViewRow r in gridWsGuns.SelectedRows.Cast<DataGridViewRow>().ToList()) gridWsGuns.Rows.Remove(r);
                WsSaveAll(); WsRefreshNames();
            }, "Removes the selected guns from the list.");
            AddButton(grabBar, "Clear Guns", 85, delegate
            {
                if (MessageBox.Show(this, "Remove all grabbed guns? (Do this after a restart of the game: the blocks move every session.)", "Weapon Swap", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                gridWsGuns.Rows.Clear(); WsSaveAll(); WsRefreshNames();
            }, "Empties the gun list. The blocks change every game session, so grab them again after a restart.");

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Makes one gun shoot like another (any gun on any gun, up to 32 swaps). Tested: PX4 shoots like the U100, and stays that way after switching weapons. " +
                       "Grab every gun once per game session (the blocks move after a restart). Grab with Weapon Swap OFF, or with a gun that isn't swapped, " +
                       "otherwise you grab the swapped block. Grenade launchers don't work as the 'to' gun (still bullets). Cops carrying the exact same gun swap too."
            };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };

            gridWsGuns = LtEditGrid();
            LtTextCol(gridWsGuns, "Name", "Gun", 110);
            LtTextCol(gridWsGuns, "Block", "Settings block", 100);
            LtTextCol(gridWsGuns, "When", "Grabbed", 90).ReadOnly = true;
            LtLoadGrid(gridWsGuns, WsGunsFile);
            gridWsGuns.CellEndEdit += delegate { WsSaveAll(); WsRefreshNames(); };
            var left = new GroupBox { Text = "1. Your guns", Dock = DockStyle.Fill };
            left.Controls.Add(gridWsGuns);
            split.Panel1.Controls.Add(left);

            gridWsPairs = LtEditGrid();
            gridWsPairs.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On", HeaderText = "On", FillWeight = 25 });
            gridWsPairs.Columns.Add(new DataGridViewComboBoxColumn { Name = "From", HeaderText = "This gun...", FillWeight = 100 });
            gridWsPairs.Columns.Add(new DataGridViewComboBoxColumn { Name = "To", HeaderText = "...shoots like", FillWeight = 100 });
            gridWsPairs.DataError += delegate (object s, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; };
            WsRefreshNames();
            WsLoadPairs();
            gridWsPairs.CellEndEdit += delegate { WsSaveAll(); };
            gridWsPairs.CurrentCellDirtyStateChanged += delegate { if (gridWsPairs.IsCurrentCellDirty) gridWsPairs.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            var pairBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(pairBar, "Add Swap", 80, delegate
            {
                if (gridWsPairs.Rows.Count >= WsMaxPairs) { lblWs.Text = "The list is full (" + WsMaxPairs + " swaps)."; return; }
                int i = gridWsPairs.Rows.Add(); gridWsPairs.Rows[i].Cells["On"].Value = true; WsSaveAll();
            }, "Adds a swap row. Pick the guns in the two columns.");
            AddButton(pairBar, "Remove Swap", 95, delegate
            {
                foreach (DataGridViewRow r in gridWsPairs.SelectedRows.Cast<DataGridViewRow>().ToList()) gridWsPairs.Rows.Remove(r);
                WsSaveAll();
            }, "Removes the selected swap rows.");
            var right = new GroupBox { Text = "2. Swap list", Dock = DockStyle.Fill };
            right.Controls.Add(gridWsPairs);
            right.Controls.Add(pairBar);
            split.Panel2.Controls.Add(right);

            page.Controls.Add(split);
            page.Controls.Add(help);
            page.Controls.Add(grabBar);
            page.Controls.Add(bar);
            return page;
        }

        // ------------------------------------------------------------------ lists

        private void WsRefreshNames()
        {
            if (gridWsPairs == null || gridWsGuns == null) return;
            var names = gridWsGuns.Rows.Cast<DataGridViewRow>().Select(delegate (DataGridViewRow r) { return LtCell(r, "Name"); })
                .Where(delegate (string n) { return n.Length > 0; }).Distinct().ToList();
            // keep names that rows still use, so the grid doesn't complain
            foreach (DataGridViewRow r in gridWsPairs.Rows)
                foreach (string c in new[] { "From", "To" })
                {
                    string v = Convert.ToString(r.Cells[c].Value ?? "");
                    if (v.Length > 0 && !names.Contains(v)) names.Add(v);
                }
            foreach (string c in new[] { "From", "To" })
            {
                var col = (DataGridViewComboBoxColumn)gridWsPairs.Columns[c];
                col.Items.Clear();
                foreach (string n in names) col.Items.Add(n);
            }
        }

        private void WsLoadPairs()
        {
            var tmp = LtEditGrid();
            tmp.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On" });
            LtTextCol(tmp, "From", "From", 10);
            LtTextCol(tmp, "To", "To", 10);
            LtLoadGrid(tmp, WsPairsFile);
            var rows = new List<string[]>();
            foreach (DataGridViewRow r in tmp.Rows) rows.Add(new[] { LtCellOn(r, "On") ? "1" : "0", LtCell(r, "From"), LtCell(r, "To") });
            tmp.Dispose();
            foreach (string[] s in rows)
                foreach (string n in new[] { s[1], s[2] })
                    foreach (string c in new[] { "From", "To" })
                    {
                        var col = (DataGridViewComboBoxColumn)gridWsPairs.Columns[c];
                        if (n.Length > 0 && !col.Items.Contains(n)) col.Items.Add(n);
                    }
            foreach (string[] s in rows)
            {
                int i = gridWsPairs.Rows.Add();
                gridWsPairs.Rows[i].Cells["On"].Value = s[0] == "1";
                if (s[1].Length > 0) gridWsPairs.Rows[i].Cells["From"].Value = s[1];
                if (s[2].Length > 0) gridWsPairs.Rows[i].Cells["To"].Value = s[2];
            }
        }

        private void WsSaveAll()
        {
            try { gridWsGuns.EndEdit(); gridWsPairs.EndEdit(); } catch { }
            LtSaveGrid(gridWsGuns, WsGunsFile);
            LtSaveGrid(gridWsPairs, WsPairsFile);
        }

        private uint? WsBlockOf(string name)
        {
            foreach (DataGridViewRow r in gridWsGuns.Rows)
                if (string.Equals(LtCell(r, "Name"), name, StringComparison.OrdinalIgnoreCase))
                {
                    string b = CleanHex(LtCell(r, "Block"));
                    if (b.Length == 8 && IsHexString(b)) return ParseHexUInt(b);
                }
            return null;
        }

        // The list as memory lines (pairs + 0 at the end). Rows with a missing gun are skipped (reported in 'problems').
        private List<KeyValuePair<uint, uint>> WsListLines(List<string> problems)
        {
            gridWsPairs.EndEdit();
            var lines = new List<KeyValuePair<uint, uint>>();
            uint a = WsListAddr;
            int n = 0;
            foreach (DataGridViewRow r in gridWsPairs.Rows)
            {
                if (!LtCellOn(r, "On")) continue;
                string f = Convert.ToString(r.Cells["From"].Value ?? ""), t = Convert.ToString(r.Cells["To"].Value ?? "");
                if (f.Length == 0 || t.Length == 0) continue;
                uint? bf = WsBlockOf(f), bt = WsBlockOf(t);
                if (!bf.HasValue || !bt.HasValue) { problems.Add(f + " -> " + t + " (gun not grabbed)"); continue; }
                if (bf.Value == bt.Value) continue;
                if (n >= WsMaxPairs) { problems.Add("more than " + WsMaxPairs + " swaps, the rest is left out"); break; }
                lines.Add(new KeyValuePair<uint, uint>(a, bf.Value)); lines.Add(new KeyValuePair<uint, uint>(a + 4, bt.Value));
                a += 8; n++;
            }
            lines.Add(new KeyValuePair<uint, uint>(a, 0));
            return lines;
        }

        private bool WsCheckGame()
        {
            if (string.Equals(currentTitleId, "0005000010140500", StringComparison.OrdinalIgnoreCase)) return true;
            return MessageBox.Show(this, "Weapon Swap is made for WATCH_DOGS (0005000010140500).\r\nThe current game is " + currentTitleName + " [" + currentTitleId + "].\r\n\r\nWrite anyway?",
                "Weapon Swap", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        }

        // ------------------------------------------------------------------ grab

        private async Task WsGrabAsync()
        {
            if (wsBusy) { lblWs.Text = "Busy, wait a moment."; return; }
            string name = (txtWsName.Text ?? "").Trim();
            if (name.Length == 0) { lblWs.Text = "Type the gun's name first (for example U100)."; return; }
            if (!memoryConnected) { lblWs.Text = "Connect first."; return; }
            wsBusy = true;
            if (ltBpTimer != null) ltBpTimer.Stop();
            try
            {
                await LtCmdAsync("BPRESET");
                await LtCmdAsync("BPSET " + WsShootCode.ToString("X8") + " X NOREARM");
                uint gun = 0;
                for (int s = 30; s > 0 && gun == 0; s--)
                {
                    lblWs.Text = "Shoot once with the " + name + " now... (" + s + " s)";
                    for (int k = 0; k < 4 && gun == 0; k++)
                    {
                        await Task.Delay(250);
                        List<string> lines = await SendLinesAsync("BPHITS", "END BPHITS", 5000);
                        foreach (string line in lines)
                        {
                            if (!line.StartsWith("HIT ")) continue;
                            string[] p = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                            if (p.Length < 8 + 32) continue;
                            gun = ParseHexUInt(p[8 + 3]);
                            break;
                        }
                    }
                }
                try { await LtCmdAsync("BPCLEAR"); } catch { }
                if (gun == 0) { lblWs.Text = "No shot seen in 30 seconds. Click Grab Gun again and shoot once."; return; }
                uint block = await AtRead32Async(gun + 0x3BC);
                if (block < 0x10000000 || block >= 0x50000000) { lblWs.Text = "Gun " + gun.ToString("X8") + " has no settings block (" + block.ToString("X8") + "). Try again."; return; }

                bool swapped = false;
                foreach (DataGridViewRow r in gridWsPairs.Rows)
                {
                    string t = Convert.ToString(r.Cells["To"].Value ?? "");
                    uint? bt = t.Length > 0 ? WsBlockOf(t) : null;
                    if (LtCellOn(r, "On") && bt.HasValue && bt.Value == block && !string.Equals(t, name, StringComparison.OrdinalIgnoreCase)) swapped = true;
                }

                DataGridViewRow row = null;
                foreach (DataGridViewRow r in gridWsGuns.Rows) if (string.Equals(LtCell(r, "Name"), name, StringComparison.OrdinalIgnoreCase)) { row = r; break; }
                if (row == null) { int i = gridWsGuns.Rows.Add(); row = gridWsGuns.Rows[i]; }
                row.Cells["Name"].Value = name;
                row.Cells["Block"].Value = block.ToString("X8");
                row.Cells["When"].Value = DateTime.Now.ToString("dd-MM HH:mm");
                WsSaveAll(); WsRefreshNames();
                lblWs.Text = name + " grabbed: gun " + gun.ToString("X8") + ", settings block " + block.ToString("X8") + "." +
                             (swapped ? "  WARNING: this block is a swap target in your list - was this gun already swapped? Grab it with Weapon Swap off." : "");
                txtWsName.Text = "";
            }
            finally
            {
                try { await LtCmdAsync("BPCLEAR"); } catch { }
                wsBusy = false;
            }
        }

        // ------------------------------------------------------------------ write

        private async Task WsWriteAsync(uint addr, uint[] words)
        {
            for (int i = 0; i < words.Length; i++) await AtWrite32Async(addr + (uint)(i * 4), words[i]);
        }

        private async Task WsApplyListAsync()
        {
            if (!WsCheckGame()) return;
            var problems = new List<string>();
            var lines = WsListLines(problems);
            foreach (var kv in lines) await AtWrite32Async(kv.Key, kv.Value);
            int pairs = (lines.Count - 1) / 2;
            lblWs.Text = "List written: " + pairs + " swap(s). Take out the gun again (switch away and back) to see it." +
                         (problems.Count > 0 ? "  Skipped: " + string.Join(", ", problems) : "");
            Log("Weapon Swap: list written, " + pairs + " swap(s).");
        }

        private async Task WsTurnOnAsync()
        {
            if (!WsCheckGame()) return;
            var problems = new List<string>();
            var lines = WsListLines(problems);
            // order: list, cave, then the hook (the hook only runs when a gun is taken out: don't switch weapons while it writes)
            foreach (var kv in lines) await AtWrite32Async(kv.Key, kv.Value);
            await WsWriteAsync(WsCaveAddr, WsCave);
            await WsWriteAsync(WsHookAddr, WsHookOn);
            int pairs = (lines.Count - 1) / 2;
            lblWs.Text = "Weapon Swap ON with " + pairs + " swap(s). Switch to another gun and back to see it." +
                         (problems.Count > 0 ? "  Skipped: " + string.Join(", ", problems) : "");
            Log("Weapon Swap: ON, " + pairs + " swap(s).");
        }

        private async Task WsTurnOffAsync()
        {
            await WsWriteAsync(WsHookAddr, WsHookOff);
            lblWs.Text = "Weapon Swap OFF. Guns are normal again the next time you take them out.";
            Log("Weapon Swap: OFF.");
        }

        private void WsCopyLines()
        {
            var problems = new List<string>();
            var lines = WsListLines(problems);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < WsCave.Length; i++) sb.AppendLine((WsCaveAddr + (uint)(i * 4)).ToString("X8") + " " + WsCave[i].ToString("X8"));
            foreach (var kv in lines) sb.AppendLine(kv.Key.ToString("X8") + " " + kv.Value.ToString("X8"));
            for (int i = 0; i < WsHookOn.Length; i++) sb.AppendLine((WsHookAddr + (uint)(i * 4)).ToString("X8") + " " + WsHookOn[i].ToString("X8"));
            Clipboard.SetText(sb.ToString());
            lblWs.Text = "On lines copied (cave, list, hook, in the right order). Off = Turn Off button (4 hook lines)." + (problems.Count > 0 ? "  Skipped: " + string.Join(", ", problems) : "");
        }
    }
}
