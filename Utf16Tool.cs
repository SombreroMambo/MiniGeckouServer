using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v19.8: UTF-16 text tool (Read / Write tab > Converter).
    // Wii U menus and many games keep their text as UTF-16 big endian: every letter is 00 + the ASCII code.
    // Type the start address of the old text and the new text. MIYABI reads the old text from the console,
    // then makes the write lines (with 0000 at the end) and the undo lines, ready for Multi-write.
    public sealed partial class Form1
    {
        private TextBox txtU16Address, txtU16Text, txtU16Old, txtU16On, txtU16Off;
        private Label lblU16Info;

        private Control BuildUtf16Tool()
        {
            var box = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };

            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            row.Controls.Add(new Label { Text = "UTF-16 text   Address:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            txtU16Address = new TextBox { Width = 110 };
            Tip(txtU16Address, "Start address of the old text (where its first letter is), for example 1EA2C780.");
            row.Controls.Add(txtU16Address);
            row.Controls.Add(new Label { Text = "New text:", AutoSize = true, Padding = new Padding(8, 7, 0, 0) });
            txtU16Text = new TextBox { Width = 260 };
            Tip(txtU16Text, "The new text. It should not be longer than the old text.");
            row.Controls.Add(txtU16Text);
            AddButton(row, "Make Lines", 100, async delegate { await RunSafeAsync(U16MakeLinesAsync); }, "Reads the old text from the console and makes the write lines and the undo lines.");
            AddButton(row, "Text → Hex", 100, U16OfflineLines, "Makes lines without reading the console (start address must end in 0, 4, 8 or C). No undo lines.");
            box.Controls.Add(row);

            var row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            row2.Controls.Add(new Label { Text = "Old text:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            txtU16Old = new TextBox { Width = 300, ReadOnly = true };
            Tip(txtU16Old, "The text that is there now (read from the console).");
            row2.Controls.Add(txtU16Old);
            lblU16Info = new Label { AutoSize = true, Padding = new Padding(8, 7, 0, 0), Text = "Type an address and the new text, then click Make Lines." };
            row2.Controls.Add(lblU16Info);
            box.Controls.Add(row2);

            var row3 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            var onCol = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 10, 0) };
            onCol.Controls.Add(new Label { Text = "Write lines (On):", AutoSize = true });
            txtU16On = new TextBox { Width = 260, Height = 150, Multiline = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9.5f), ReadOnly = true };
            onCol.Controls.Add(txtU16On);
            var onBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            AddButton(onBtns, "Copy", 70, delegate { U16Copy(txtU16On); }, "Copies the write lines.");
            AddButton(onBtns, "Write Now", 90, async delegate { await RunSafeAsync(delegate { return U16WriteAsync(txtU16On.Text, "new text"); }); }, "Writes the new text to the console right now.");
            AddButton(onBtns, "To Multi-write", 110, delegate { U16ToMulti(txtU16On.Text); }, "Puts the write lines in the Multi-write paste box.");
            onCol.Controls.Add(onBtns);
            row3.Controls.Add(onCol);

            var offCol = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            offCol.Controls.Add(new Label { Text = "Undo lines (Off):", AutoSize = true });
            txtU16Off = new TextBox { Width = 260, Height = 150, Multiline = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9.5f), ReadOnly = true };
            offCol.Controls.Add(txtU16Off);
            var offBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            AddButton(offBtns, "Copy", 70, delegate { U16Copy(txtU16Off); }, "Copies the undo lines.");
            AddButton(offBtns, "Undo Now", 90, async delegate { await RunSafeAsync(delegate { return U16WriteAsync(txtU16Off.Text, "old text"); }); }, "Writes the old text back right now.");
            offCol.Controls.Add(offBtns);
            row3.Controls.Add(offCol);
            box.Controls.Add(row3);

            return box;
        }

        private bool U16ParseInput(out uint start, out byte[] newBytes)
        {
            start = 0; newBytes = null;
            string a = CleanHex(txtU16Address.Text);
            if (a.Length == 0 || a.Length > 8 || !IsHexString(a)) { lblU16Info.Text = "Type a valid address, for example 1EA2C780."; return false; }
            start = ParseHexUInt(a.PadLeft(8, '0'));
            if ((start & 1) != 0) { lblU16Info.Text = "UTF-16 text always starts on an even address (ends in 0,2,4,6,8,A,C,E)."; return false; }
            string t = txtU16Text.Text ?? "";
            if (t.Length == 0) { lblU16Info.Text = "Type the new text."; return false; }
            newBytes = Encoding.BigEndianUnicode.GetBytes(t + "\0");
            return true;
        }

        private async Task U16MakeLinesAsync()
        {
            uint start; byte[] nb;
            if (!U16ParseInput(out start, out nb)) return;

            // Read the old text (up to 200 letters) to know its length.
            uint first = start & ~3u;
            var words = new Dictionary<uint, uint>();
            Func<uint, Task<byte>> readByte = async delegate (uint addr)
            {
                uint w = addr & ~3u, v;
                if (!words.TryGetValue(w, out v)) { v = await AtRead32Async(w); words[w] = v; }
                return (byte)(v >> (int)((3 - (addr & 3)) * 8));
            };

            var old = new StringBuilder();
            int oldLetters = -1;
            for (int i = 0; i < 200; i++)
            {
                uint p = start + (uint)(i * 2);
                int ch = (await readByte(p) << 8) | await readByte(p + 1);
                if (ch == 0) { oldLetters = i; break; }
                old.Append((char)ch);
            }
            txtU16Old.Text = oldLetters < 0 ? old.ToString() + " ..." : old.ToString();

            // Build the new bytes over the old words (other halves stay as they are).
            uint end = start + (uint)nb.Length;
            uint last = (end + 3u) & ~3u;
            for (uint w = first; w < last; w += 4) await readByte(w);
            var on = new StringBuilder();
            var off = new StringBuilder();
            for (uint w = first; w < last; w += 4)
            {
                uint orig = words[w];
                uint nv = orig;
                for (uint k = 0; k < 4; k++)
                {
                    uint addr = w + k;
                    if (addr < start || addr >= end) continue;
                    int shift = (int)((3 - k) * 8);
                    nv = (nv & ~(0xFFu << shift)) | ((uint)nb[addr - start] << shift);
                }
                if (nv == orig) continue;
                on.Append(w.ToString("X8")).Append(' ').Append(nv.ToString("X8")).Append("\r\n");
                off.Append(w.ToString("X8")).Append(' ').Append(orig.ToString("X8")).Append("\r\n");
            }
            txtU16On.Text = on.ToString();
            txtU16Off.Text = off.ToString();

            int newLetters = nb.Length / 2 - 1;
            if (oldLetters < 0)
                lblU16Info.Text = "Warning: no end found in the old text (200+ letters). Is the address right?";
            else if (newLetters > oldLetters)
                lblU16Info.Text = "Warning: new text is LONGER (" + newLetters + " letters) than the old (" + oldLetters + "). It will overwrite what comes after!";
            else
                lblU16Info.Text = "OK: new " + newLetters + " letters, old " + oldLetters + " letters.";
            if (oldLetters < 0 || newLetters > oldLetters) lblU16Info.ForeColor = Color.OrangeRed; else lblU16Info.ResetForeColor();
            Log("UTF-16 lines made for " + start.ToString("X8") + ": \"" + txtU16Old.Text + "\" -> \"" + txtU16Text.Text + "\"");
        }

        private void U16OfflineLines()
        {
            uint start; byte[] nb;
            if (!U16ParseInput(out start, out nb)) return;
            if ((start & 3) != 0) { lblU16Info.Text = "Without the console the address must end in 0, 4, 8 or C. Use Make Lines instead."; return; }
            var on = new StringBuilder();
            for (int i = 0; i < nb.Length; i += 4)
            {
                uint v = 0;
                for (int k = 0; k < 4; k++) v = (v << 8) | (i + k < nb.Length ? nb[i + k] : (byte)0);
                on.Append((start + (uint)i).ToString("X8")).Append(' ').Append(v.ToString("X8")).Append("\r\n");
            }
            txtU16On.Text = on.ToString();
            txtU16Off.Text = "";
            txtU16Old.Text = "";
            lblU16Info.ResetForeColor();
            lblU16Info.Text = "Made without reading: no undo lines, and the length is not checked.";
        }

        private async Task U16WriteAsync(string lines, string what)
        {
            int n = 0;
            foreach (string raw in (lines ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] p = raw.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 2) continue;
                await AtWrite32Async(ParseHexUInt(CleanHex(p[0])), ParseHexUInt(CleanHex(p[1])));
                n++;
            }
            lblU16Info.ResetForeColor();
            lblU16Info.Text = n == 0 ? "Nothing to write. Click Make Lines first." : "Wrote the " + what + " (" + n + " lines).";
        }

        private void U16Copy(TextBox box)
        {
            if (!string.IsNullOrEmpty(box.Text)) Clipboard.SetText(box.Text);
        }

        private void U16ToMulti(string lines)
        {
            if (string.IsNullOrWhiteSpace(lines)) return;
            txtMultiPaste.Text = lines;
            foreach (TabPage tp in mainTabs.TabPages)
                if (tp.Text == "Multi-write") { mainTabs.SelectedTab = tp; break; }
        }
    }
}
