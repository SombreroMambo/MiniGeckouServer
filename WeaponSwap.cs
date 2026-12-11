using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v20.2: Weapon Swap (Live Tools > Weapon Swap). Watch Dogs (Wii U, 0005000010140500) only.
    // Every gun keeps a link to its "settings block" at gun + 3BC (how it shoots). The game sets it when you take out a gun
    // (099A8C20, at 099A8E50/E64). Cave 0E251100 (hook 099A8E6C) reads the block's name code (block + 0C, fixed for every session),
    // looks it up in the list at 0E251200 (3 words each: from code, distance to the other block, to code; 0 = end), and swaps
    // only if the block at that distance really has the 'to' code. The blocks move between sessions, but all by the same amount,
    // so the distances stay the same: the list works in every session (tested in one session: D50 gold -> AK-47, PX4 -> U100).
    // The list sits in the code area: the game can read it but never writes there.
    public sealed partial class Form1
    {
        private sealed class WsGun
        {
            public readonly string Name; public readonly uint Code; public readonly uint Block;
            public WsGun(string n, uint c, uint b) { Name = n; Code = c; Block = b; }
        }

        // name code (block + 0C) and the block address from a dump of 2026-12-02 (only the distances matter)
        private static readonly WsGun[] WsGuns =
        {
            new WsGun("GrenadeLaunchers.GL94", 0xB3A97CED, 0x2045E900),
            new WsGun("AssaultRifles.Goblin.SpecOps", 0x43732F1E, 0x2045EEC0),
            new WsGun("SMGs.Vector45ACP.SpecOps", 0x4AEB3CE1, 0x2045F480),
            new WsGun("Pistols.P9mm", 0xA02198F2, 0x2045F760),
            new WsGun("SniperRifles.ACE", 0xC8B76318, 0x2045FA40),
            new WsGun("SMGs.R2000", 0x6641DEDE, 0x204602E0),
            new WsGun("Shotguns.RSG12", 0x734D9120, 0x20460B80),
            new WsGun("Pistols.D50", 0x86509342, 0x20461420),
            new WsGun("SniperRifles.SR25.JordiSniper", 0xA3AF43B3, 0x20461700),
            new WsGun("Shotguns.RSG12.07_People", 0xA569DE69, 0x204619E0),
            new WsGun("AssaultRifles.ACR.ULC_Biometric", 0x798FA7D9, 0x20461CC0),
            new WsGun("SniperRifles.M107.Sig_Destroyer", 0x97E5E85F, 0x20461FA0),
            new WsGun("SniperRifles.M107.Sig_Destroyer.07_SpiderTank", 0xCCD23B09, 0x20462280),
            new WsGun("SMGs.MP9mm", 0x00C0D4DA, 0x20462560),
            new WsGun("AssaultRifles.417", 0x6F8F7508, 0x20462B20),
            new WsGun("Pistols.R33.ULC_R33b", 0x43109691, 0x204633C0),
            new WsGun("Shotguns.M590.Sig_Piledriver", 0x706FE0C2, 0x20463F40),
            new WsGun("07_Pills_Alone.07_StunGun", 0x941288E3, 0x204647E0),
            new WsGun("Shotguns.2xSawedOff", 0xE9231344, 0x20464AC0),
            new WsGun("SMGs.ULC_M1SMG.Sig_Gold", 0x990D9E16, 0x20464DA0),
            new WsGun("Pistols.M8M", 0x129BDB01, 0x20465360),
            new WsGun("Pistols.357REX", 0xE2FBE078, 0x20465640),
            new WsGun("SniperRifles.M107.MP", 0x01A8C5A7, 0x20465920),
            new WsGun("GrenadeLaunchers.G106", 0x8DA7CCBF, 0x20466A60),
            new WsGun("ARARPistol", 0xF9C1E621, 0x20467020),
            new WsGun("AssaultRifles.OCP11", 0x3C40112F, 0x20467300),
            new WsGun("AssaultRifles.AK47", 0x4AA1A32E, 0x20468720),
            new WsGun("Pills.SpiderTank.SpiderTank_Gatling", 0x761094D1, 0x20468A00),
            new WsGun("Pills.SpiderTank.SpiderTank_AntiTank", 0xD9D88F9D, 0x20468FC0),
            new WsGun("Shotguns.M590.07_People", 0xE744B006, 0x20469860),
            new WsGun("SMGs.MP5", 0xA6471D1D, 0x20469B40),
            new WsGun("SMGs.SMG11.SpecOps", 0xEB80DAA4, 0x20469E20),
            new WsGun("Pistols.R33", 0xB22A974A, 0x2046A100),
            new WsGun("Shotguns.M590", 0xE0F42F42, 0x2046A3E0),
            new WsGun("SniperRifles.SVD.07_People", 0xABFAB2DC, 0x2046AC80),
            new WsGun("SniperRifles.SVD", 0x97A7C284, 0x2046AF60),
            new WsGun("Pistols.1911", 0x57680713, 0x2046B240),
            new WsGun("Pistols.M8M.Sig_Chrome", 0xCF1ED38B, 0x2046B520),
            new WsGun("SniperRifles.SR25", 0x109FBDF9, 0x2046B800),
            new WsGun("AssaultRifles.U100", 0x36B4DEC7, 0x2046C0A0),
            new WsGun("Pistols.M8M.ULC_Cyberpunk", 0x42D5AE21, 0x2046C380),
            new WsGun("Pistols.PX4", 0xDFC56DBF, 0x2046C660),
            new WsGun("Pistols.1911.SpecOps", 0x2C72F411, 0x2046CC20),
            new WsGun("Shotguns.M1014", 0xB80F751B, 0x2046D1E0),
            new WsGun("AssaultRifles.ACR", 0x1D645110, 0x2046D4C0),
            new WsGun("SMGs.Vector45ACP", 0x1D4B639C, 0x2046DA80),
            new WsGun("Pistols.D50.07_People", 0x8F751326, 0x2046E600),
            new WsGun("AssaultRifles.416.Sig_Sprayer", 0xB0BF074F, 0x2046F740),
            new WsGun("SMGs.ULC_M1SMG", 0xBF1C76F2, 0x2046FFE0),
            new WsGun("AssaultRifles.416", 0x1888459E, 0x204702C0),
            new WsGun("SMGs.SMG11", 0x57DF38A6, 0x20470880),
            new WsGun("Pistols.D50.Uplay_Gold", 0xA9795ECE, 0x20470B60),
            new WsGun("SniperRifles.M107", 0x36F0EB82, 0x20470E40),
            new WsGun("Shotguns.ACS12", 0x1F3B2041, 0x204716E0),
            new WsGun("AssaultRifles.Goblin", 0x77A3C467, 0x204719C0),
        };

        private const uint WsListAddr = 0x0E251200;
        private const int WsMaxPairs = 40;
        private const string WsPairsFile = "WeaponSwapPairs2.json";
        private const uint WsCaveAddr = 0x0E251100;
        private const uint WsHookAddr = 0x099A8E6C;
        private static readonly uint[] WsCave =
        {
            0x819E03BC, 0x812C000C, 0x3D600E25, 0x616B1200, 0x814B0000, 0x2C0A0000, 0x41820038, 0x7C0A4800,
            0x40820028, 0x814B0004, 0x7D4C5214, 0x810A000C, 0x80EB0008, 0x7C083800, 0x40820010, 0x7D4C5378,
            0x919E03BC, 0x4800000C, 0x396B000C, 0x4BFFFFC4, 0x386C008C, 0x3D80098B, 0x618C9BD0, 0x7D8903A6,
            0x4E800421, 0x80FE03BC, 0x38670098, 0x3D80099A, 0x618C8E7C, 0x7D8903A6, 0x4E800420
        };
        private static readonly uint[] WsHookOn = { 0x3D800E25, 0x618C1100, 0x7D8903A6, 0x4E800420 };
        private static readonly uint[] WsHookOff = { 0x386C008C, 0x4BF10D61, 0x80FE03BC, 0x38670098 };

        private DataGridView gridWsPairs;
        private Label lblWs;

        private TabPage LtBuildWeaponSwapPage()
        {
            var page = new TabPage("Weapon Swap");

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Turn On", 75, async delegate { await RunSafeAsync(WsTurnOnAsync); }, "Writes the swap code and your list to the game. Then take out the gun (switch away and back).");
            AddButton(bar, "Turn Off", 75, async delegate { await RunSafeAsync(WsTurnOffAsync); }, "Puts the game code back. Guns are normal again the next time you take them out.");
            AddButton(bar, "Apply List", 85, async delegate { await RunSafeAsync(WsApplyListAsync); }, "Writes the list again after you changed it. Take out the gun again to see it.");
            AddButton(bar, "Copy Lines", 85, WsCopyLines, "Copies the On lines (cave, list, hook) so you can keep them as a cheat. They work in every session.");
            AddButton(bar, "Add Swap", 80, delegate
            {
                if (gridWsPairs.Rows.Count >= WsMaxPairs) { lblWs.Text = "The list is full (" + WsMaxPairs + " swaps)."; return; }
                int i = gridWsPairs.Rows.Add(); gridWsPairs.Rows[i].Cells["On"].Value = true; LtSaveGrid(gridWsPairs, WsPairsFile);
            }, "Adds a swap row. Pick the two guns.");
            AddButton(bar, "Remove Swap", 95, delegate
            {
                foreach (DataGridViewRow r in gridWsPairs.SelectedRows.Cast<DataGridViewRow>().ToList()) gridWsPairs.Rows.Remove(r);
                LtSaveGrid(gridWsPairs, WsPairsFile);
            }, "Removes the selected rows.");
            lblWs = NewLabel("Add a swap, pick the guns, click Turn On, then switch to another gun and back.");
            bar.Controls.Add(lblWs);

            var help = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 0, 8, 4),
                Text = "Makes one gun shoot like another (any gun on any gun, up to " + WsMaxPairs + " swaps). All " + WsGuns.Length + " guns are built in: no grabbing needed, " +
                       "and the same list works in every game session. A swap is only done when the other gun's settings are really there, so a wrong pick can't break anything. " +
                       "Grenade launchers don't work as the 'shoots like' gun (still bullets). Cops carrying the exact same gun swap too. Don't switch weapons while it writes."
            };

            gridWsPairs = LtEditGrid();
            gridWsPairs.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On", HeaderText = "On", FillWeight = 20 });
            var from = new DataGridViewComboBoxColumn { Name = "From", HeaderText = "This gun...", FillWeight = 100 };
            var to = new DataGridViewComboBoxColumn { Name = "To", HeaderText = "...shoots like", FillWeight = 100 };
            foreach (WsGun g in WsGuns.OrderBy(delegate (WsGun x) { return x.Name; })) { from.Items.Add(g.Name); to.Items.Add(g.Name); }
            gridWsPairs.Columns.Add(from);
            gridWsPairs.Columns.Add(to);
            gridWsPairs.DataError += delegate (object s, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; };
            LtLoadGrid(gridWsPairs, WsPairsFile);
            gridWsPairs.CellEndEdit += delegate { LtSaveGrid(gridWsPairs, WsPairsFile); };
            gridWsPairs.CurrentCellDirtyStateChanged += delegate { if (gridWsPairs.IsCurrentCellDirty) gridWsPairs.CommitEdit(DataGridViewDataErrorContexts.Commit); };

            page.Controls.Add(gridWsPairs);
            page.Controls.Add(help);
            page.Controls.Add(bar);
            return page;
        }

        private static WsGun WsFind(string name)
        {
            foreach (WsGun g in WsGuns) if (string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)) return g;
            return null;
        }

        private List<KeyValuePair<uint, uint>> WsListLines(List<string> skipped)
        {
            gridWsPairs.EndEdit();
            var lines = new List<KeyValuePair<uint, uint>>();
            uint a = WsListAddr;
            int n = 0;
            foreach (DataGridViewRow r in gridWsPairs.Rows)
            {
                if (!LtCellOn(r, "On")) continue;
                WsGun f = WsFind(Convert.ToString(r.Cells["From"].Value ?? "")), t = WsFind(Convert.ToString(r.Cells["To"].Value ?? ""));
                if (f == null || t == null || f == t) continue;
                if (t.Name.StartsWith("GrenadeLaunchers", StringComparison.Ordinal)) skipped.Add(f.Name + " -> " + t.Name + " (may still shoot bullets)");
                if (n >= WsMaxPairs) { skipped.Add("more than " + WsMaxPairs + " swaps"); break; }
                lines.Add(new KeyValuePair<uint, uint>(a, f.Code));
                lines.Add(new KeyValuePair<uint, uint>(a + 4, unchecked(t.Block - f.Block)));
                lines.Add(new KeyValuePair<uint, uint>(a + 8, t.Code));
                a += 12; n++;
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

        private async Task WsWriteAsync(uint addr, uint[] words)
        {
            for (int i = 0; i < words.Length; i++) await AtWrite32Async(addr + (uint)(i * 4), words[i]);
        }

        private async Task WsApplyListAsync()
        {
            if (!WsCheckGame()) return;
            var notes = new List<string>();
            var lines = WsListLines(notes);
            foreach (var kv in lines) await AtWrite32Async(kv.Key, kv.Value);
            int pairs = (lines.Count - 1) / 3;
            lblWs.Text = "List written: " + pairs + " swap(s). Switch to another gun and back to see it." + (notes.Count > 0 ? "  Note: " + string.Join(", ", notes) : "");
            LtSaveGrid(gridWsPairs, WsPairsFile);
        }

        private async Task WsTurnOnAsync()
        {
            if (!WsCheckGame()) return;
            var notes = new List<string>();
            var lines = WsListLines(notes);
            await WsWriteAsync(WsHookAddr, WsHookOff);      // hook off first, so the old cave never runs half-written
            await WsWriteAsync(WsCaveAddr, WsCave);
            foreach (var kv in lines) await AtWrite32Async(kv.Key, kv.Value);
            await WsWriteAsync(WsHookAddr, WsHookOn);
            int pairs = (lines.Count - 1) / 3;
            lblWs.Text = "Weapon Swap ON with " + pairs + " swap(s). Switch to another gun and back to see it." + (notes.Count > 0 ? "  Note: " + string.Join(", ", notes) : "");
            Log("Weapon Swap: ON, " + pairs + " swap(s).");
            LtSaveGrid(gridWsPairs, WsPairsFile);
        }

        private async Task WsTurnOffAsync()
        {
            await WsWriteAsync(WsHookAddr, WsHookOff);
            lblWs.Text = "Weapon Swap OFF. Guns are normal again the next time you take them out.";
            Log("Weapon Swap: OFF.");
        }

        private void WsCopyLines()
        {
            var notes = new List<string>();
            var lines = WsListLines(notes);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < WsCave.Length; i++) sb.AppendLine((WsCaveAddr + (uint)(i * 4)).ToString("X8") + " " + WsCave[i].ToString("X8"));
            foreach (var kv in lines) sb.AppendLine(kv.Key.ToString("X8") + " " + kv.Value.ToString("X8"));
            for (int i = 0; i < WsHookOn.Length; i++) sb.AppendLine((WsHookAddr + (uint)(i * 4)).ToString("X8") + " " + WsHookOn[i].ToString("X8"));
            Clipboard.SetText(sb.ToString());
            lblWs.Text = "On lines copied (cave, list, hook). Off = the 4 hook lines: 099A8E6C 386C008C / 70 4BF10D61 / 74 80FE03BC / 78 38670098.";
        }
    }
}
