using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v19.0 - "What writes / reads this?" right-click menus, and 9. Cave Helper:
    // builds a code cave (jump from the game's code to your own lines and back), the same way the
    // Watch Dogs One-Hit Kills and Enemy Bullets Fake codes were made by hand.
    public sealed partial class Form1
    {
        private TabControl ltTabs;

        // ================================================================== right-click: breakpoint on this address

        private void LtAddBpMenu(DataGridView grid, Func<int, int, uint?> addressAt)
        {
            var menu = new ContextMenuStrip();
            int row = -1, col = -1;
            Func<uint?> current = delegate { return row >= 0 ? addressAt(row, col) : null; };
            menu.Items.Add("Breakpoint: what WRITES this?", null, async delegate { uint? a = current(); if (a.HasValue) await RunSafeAsync(delegate { return LtBpQuickSetAsync(a.Value, 0); }); });
            menu.Items.Add("Breakpoint: what READS this?", null, async delegate { uint? a = current(); if (a.HasValue) await RunSafeAsync(delegate { return LtBpQuickSetAsync(a.Value, 1); }); });
            menu.Items.Add("Value Graph: draw this value", null, delegate { uint? a = current(); if (a.HasValue) LtGrQuickAdd(a.Value); });
            menu.Items.Add("Copy address", null, delegate { uint? a = current(); if (a.HasValue) Clipboard.SetText(a.Value.ToString("X8")); });
            menu.Opening += delegate (object s, System.ComponentModel.CancelEventArgs e)
            {
                Point p = grid.PointToClient(Cursor.Position);
                DataGridView.HitTestInfo hit = grid.HitTest(p.X, p.Y);
                row = hit.RowIndex; col = hit.ColumnIndex;
                uint? a = current();
                if (!a.HasValue) { e.Cancel = true; return; }
                menu.Items[0].Text = "Breakpoint: what WRITES " + a.Value.ToString("X8") + "?";
                menu.Items[1].Text = "Breakpoint: what READS " + a.Value.ToString("X8") + "?";
            };
            grid.ContextMenuStrip = menu;
        }

        private async Task LtBpQuickSetAsync(uint address, int typeIndex)
        {
            txtLtBpAddr.Text = (address & ~3u).ToString("X8");
            cmbLtBpType.SelectedIndex = typeIndex;
            if (ltTabs != null) foreach (TabPage p in ltTabs.TabPages) if (p.Text == "Breakpoint") { ltTabs.SelectedTab = p; break; }
            await LtBpSetAsync();
        }

        private void LtGrQuickAdd(uint address)
        {
            for (int i = 0; i < gridLtGr.Rows.Count; i++)
            {
                DataGridViewRow r = gridLtGr.Rows[i];
                if (LtCell(r, "Addr").Length > 0 && LtCellOn(r, "On")) continue;
                r.Cells["Addr"].Value = (address & ~3u).ToString("X8");
                r.Cells["On"].Value = true;
                LtSaveGrid(gridLtGr, "ValueGraph.json");
                if (ltTabs != null) foreach (TabPage p in ltTabs.TabPages) if (p.Text == "Value Graph") { ltTabs.SelectedTab = p; break; }
                Log("Value Graph: added " + address.ToString("X8") + " as line " + (i + 1) + ". Click Start.");
                return;
            }
            Log("Value Graph: all 8 lines are in use. Untick one first.");
        }

        // ================================================================== 9. Cave Helper

        private TextBox txtLtCvHook, txtLtCvCave, txtLtCvBody, txtLtCvName, txtLtCvPreview;
        private CheckBox chkLtCvOrigFirst, chkLtCvBack;
        private Label lblLtCv;
        private List<KeyValuePair<uint, uint>> ltCvOn = new List<KeyValuePair<uint, uint>>();
        private List<KeyValuePair<uint, uint>> ltCvOff = new List<KeyValuePair<uint, uint>>();

        private TabPage LtBuildCavePage()
        {
            var page = new TabPage("Cave Helper");
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(6) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            txtLtCvHook = new TextBox { Width = 120, Font = new Font("Consolas", 10f) };
            txtLtCvCave = new TextBox { Width = 120, Font = new Font("Consolas", 10f), Text = "0E250000" };
            txtLtCvName = new TextBox { Width = 300, Text = "My cave code" };
            Tip(txtLtCvHook, "The game instruction where your code should run (4 instructions there are replaced by a jump).");
            Tip(txtLtCvCave, "Free memory for your lines. 0E250000 was free in Watch Dogs. Use Find Free Space to check.");
            var row1 = new FlowLayoutPanel { AutoSize = true };
            row1.Controls.Add(txtLtCvHook);
            var row2 = new FlowLayoutPanel { AutoSize = true };
            row2.Controls.Add(txtLtCvCave);
            AddButton(row2, "Find Free Space", 110, async delegate { await RunSafeAsync(LtCvFindFreeAsync); }, "Looks for empty memory (all 00000000) from the cave address on.");
            chkLtCvOrigFirst = new CheckBox { Text = "Run the 4 replaced game instructions first", Checked = true, AutoSize = true };
            chkLtCvBack = new CheckBox { Text = "Jump back to the game after my lines", Checked = true, AutoSize = true };
            txtLtCvBody = new TextBox { Multiline = true, Height = 140, Width = 360, Font = new Font("Consolas", 10f), ScrollBars = ScrollBars.Vertical };
            Tip(txtLtCvBody, "Your instructions as hex words, one per line (# or // starts a comment). Example: 38600000 (li r3,0).");

            Action<string, Control, int> add = delegate (string label, Control c, int r)
            {
                top.Controls.Add(new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 6, 0) }, 0, r);
                top.Controls.Add(c, 1, r);
            };
            add("Hook at (code):", row1, 0);
            add("Cave at:", row2, 1);
            add("", chkLtCvOrigFirst, 2);
            add("", chkLtCvBack, 3);
            add("My lines (hex):", txtLtCvBody, 4);
            add("Cheat name:", txtLtCvName, 5);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "1. Build Preview", 110, async delegate { await RunSafeAsync(LtCvBuildAsync); }, "Reads the game instructions at the hook and shows every line that will be written.");
            AddButton(bar, "2. Make Cheat", 100, async delegate { await RunSafeAsync(LtCvMakeAsync); }, "Makes a cheat: cave lines first, the jump last. OFF puts the game code back and empties the cave.");
            lblLtCv = NewLabel("Uses r12 and CTR for the jumps (the game rarely needs them at a hook).");
            bar.Controls.Add(lblLtCv);

            txtLtCvPreview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 10f) };

            page.Controls.Add(txtLtCvPreview);
            page.Controls.Add(bar);
            page.Controls.Add(top);
            return page;
        }

        private static uint LtCvLis12(uint target) { return 0x3D800000u | (target >> 16); }
        private static uint LtCvOri12(uint target) { return 0x618C0000u | (target & 0xFFFF); }
        private const uint LtCvMtctr12 = 0x7D8903A6, LtCvBctr = 0x4E800420;

        private static bool LtCvIsRelativeBranch(uint w)
        {
            uint op = w >> 26;
            return (op == 18 || op == 16) && (w & 2) == 0;   // b / bc without "absolute"
        }

        private async Task LtCvFindFreeAsync()
        {
            uint start = ParseHexUInt(CleanHex(txtLtCvCave.Text).PadLeft(8, '0')) & ~3u;
            int need = Math.Max(16, LtCvBodyWords().Count + 12);
            DumpReply r = await DumpBytesStreamAsync(start, 0x10000, 15000);
            if (r == null || r.Bytes == null) throw new InvalidOperationException("Can't read memory at " + start.ToString("X8") + ".");
            int run = 0;
            for (int i = 0; i + 4 <= r.Bytes.Length; i += 4)
            {
                run = LtWordAt(r.Bytes, i) == 0 ? run + 1 : 0;
                if (run >= need)
                {
                    uint found = start + (uint)((i / 4 - run + 1) * 4);
                    found = (found + 0xF) & ~0xFu;
                    txtLtCvCave.Text = found.ToString("X8");
                    lblLtCv.Text = "Free space at " + found.ToString("X8") + " (" + need + "+ empty words). Check it's not used by your other cave cheats.";
                    return;
                }
            }
            lblLtCv.Text = "No " + need + " empty words in a row found after " + start.ToString("X8") + ".";
        }

        private List<uint> LtCvBodyWords()
        {
            var list = new List<uint>();
            foreach (string raw in txtLtCvBody.Lines)
            {
                string l = raw;
                int c = l.IndexOf("//", StringComparison.Ordinal); if (c >= 0) l = l.Substring(0, c);
                c = l.IndexOf('#'); if (c >= 0) l = l.Substring(0, c);
                l = l.Trim();
                if (l.Length == 0) continue;
                string w = CleanHex(l.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0]);
                if (!IsEightHex(w)) throw new FormatException("\"" + raw.Trim() + "\" is not an 8-digit hex instruction.");
                list.Add(ParseHexUInt(w));
            }
            return list;
        }

        private async Task LtCvBuildAsync()
        {
            string hookText = CleanHex(txtLtCvHook.Text);
            string caveText = CleanHex(txtLtCvCave.Text);
            if (!IsEightHex(hookText) || !IsEightHex(caveText)) throw new FormatException("Hook and Cave must be 8-digit hex addresses.");
            uint hook = ParseHexUInt(hookText), cave = ParseHexUInt(caveText);
            if ((hook & 3) != 0 || (cave & 3) != 0) throw new FormatException("Hook and Cave must end in 0, 4, 8 or C.");
            if (hook >= 0x10000000 || hook < 0x01000000) throw new FormatException("The hook must be a game code address (below 10000000).");
            List<uint> body = LtCvBodyWords();

            var orig = new uint[4];
            for (int i = 0; i < 4; i++) orig[i] = await AtRead32Async(hook + (uint)(i * 4));
            if (orig[0] == LtCvLis12(cave) && orig[1] == LtCvOri12(cave)) throw new InvalidOperationException("The hook is already in place (the game code there already jumps to the cave). Turn the old cheat OFF first.");
            if (chkLtCvOrigFirst.Checked)
                for (int i = 0; i < 4; i++)
                    if (LtCvIsRelativeBranch(orig[i]))
                        throw new InvalidOperationException("Game instruction " + (hook + (uint)(i * 4)).ToString("X8") + " is a jump that can't be moved into the cave. Pick a hook 1-2 instructions earlier or later, or untick 'Run the 4 replaced game instructions first'.");

            var caveWords = new List<uint>();
            if (chkLtCvOrigFirst.Checked) caveWords.AddRange(orig);
            caveWords.AddRange(body);
            if (chkLtCvBack.Checked)
            {
                uint back = hook + 16;
                caveWords.Add(LtCvLis12(back)); caveWords.Add(LtCvOri12(back)); caveWords.Add(LtCvMtctr12); caveWords.Add(LtCvBctr);
            }

            // the cave must be empty (or already hold exactly our lines)
            DumpReply r = await DumpBytesStreamAsync(cave, (uint)(caveWords.Count * 4), 8000);
            int used = 0;
            if (r != null && r.Bytes != null)
                for (int i = 0; i < caveWords.Count && i * 4 + 4 <= r.Bytes.Length; i++)
                {
                    uint w = LtWordAt(r.Bytes, i * 4);
                    if (w != 0 && w != caveWords[i]) used++;
                }

            ltCvOn = new List<KeyValuePair<uint, uint>>();
            ltCvOff = new List<KeyValuePair<uint, uint>>();
            for (int i = 0; i < caveWords.Count; i++)
            {
                ltCvOn.Add(new KeyValuePair<uint, uint>(cave + (uint)(i * 4), caveWords[i]));
                ltCvOff.Add(new KeyValuePair<uint, uint>(cave + (uint)(i * 4), 0));
            }
            uint[] hookWords = { LtCvLis12(cave), LtCvOri12(cave), LtCvMtctr12, LtCvBctr };
            for (int i = 0; i < 4; i++)
            {
                ltCvOn.Add(new KeyValuePair<uint, uint>(hook + (uint)(i * 4), hookWords[i]));
                ltCvOff.Add(new KeyValuePair<uint, uint>(hook + (uint)(i * 4), orig[i]));
            }

            var sb = new StringBuilder();
            sb.AppendLine("Game code at the hook (will be replaced by the jump):");
            for (int i = 0; i < 4; i++) sb.AppendLine("  " + (hook + (uint)(i * 4)).ToString("X8") + "  " + orig[i].ToString("X8") + "  " + PpcDisasm.Decode(hook + (uint)(i * 4), orig[i], new PpcDisasm.RegState()).Text);
            sb.AppendLine();
            sb.AppendLine("Lines in order (cave first, jump last):");
            foreach (var kv in ltCvOn)
                sb.AppendLine("  " + kv.Key.ToString("X8") + " " + kv.Value.ToString("X8") + "    " + PpcDisasm.Decode(kv.Key, kv.Value, new PpcDisasm.RegState()).Text);
            sb.AppendLine();
            sb.AppendLine("Undo:");
            foreach (var kv in ltCvOff.Skip(caveWords.Count)) sb.AppendLine("  " + kv.Key.ToString("X8") + " " + kv.Value.ToString("X8"));
            if (used > 0) sb.AppendLine("\r\n!! WARNING: " + used + " word(s) in the cave are NOT empty. Another cave code may be there. Use Find Free Space.");
            txtLtCvPreview.Text = sb.ToString();
            lblLtCv.Text = (ltCvOn.Count) + " lines. " + (used > 0 ? "Cave NOT empty!" : "Cave is empty.") + " Check the preview, then Make Cheat.";
        }

        private async Task LtCvMakeAsync()
        {
            await LtCvBuildAsync();
            if (ltCvOn.Count == 0) return;
            if (txtLtCvPreview.Text.Contains("WARNING") &&
                MessageBox.Show(this, "The cave is not empty. Make the cheat anyway?", "Cave Helper", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            chtItems.Add(new ChtCode
            {
                Name = string.IsNullOrWhiteSpace(txtLtCvName.Text) ? "Cave code" : txtLtCvName.Text.Trim(),
                Mode = "Once",
                Lines = string.Join("\r\n", ltCvOn.Select(delegate (KeyValuePair<uint, uint> kv) { return kv.Key.ToString("X8") + " " + kv.Value.ToString("X8"); })),
                OffLines = string.Join("\r\n", ltCvOff.Select(delegate (KeyValuePair<uint, uint> kv) { return kv.Key.ToString("X8") + " " + kv.Value.ToString("X8"); })),
                Note = "UNTESTED. Made with Cave Helper: hook " + txtLtCvHook.Text.Trim() + ", cave " + txtLtCvCave.Text.Trim() + ". Turn it on while nothing related is happening in the game."
            });
            ChtAddCodesDone(1, "Cave Helper");
        }
    }
}
