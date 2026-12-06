using System;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Mambo
{
    // v17.8 - "All forms": every value can be seen as hex, whole number, float and text at the same time.
    //  * A bar at the very bottom of the window shows the selected value in all forms
    //    (click a cell in ANY list, or type / select a value in ANY box).
    //  * Hovering a cell in any list shows the same in a tooltip.
    //  * Right-click the bar to copy one of the forms.
    public sealed partial class Form1
    {
        private ToolStripStatusLabel afLabel;
        private string afHex = "", afDec = "", afFloat = "";
        private static readonly Regex AfHex8 = new Regex(@"^(0x)?[0-9A-Fa-f]{8}$", RegexOptions.Compiled);
        private static readonly Regex AfDecRx = new Regex(@"^-?\d{1,11}$", RegexOptions.Compiled);
        private static readonly Regex AfFloatRx = new Regex(@"^-?\d*[.,]\d+([eE][-+]?\d+)?$|^-?\d+([eE][-+]?\d+)$", RegexOptions.Compiled);

        private void AfAttachAll(Form form)
        {
            try
            {
                var strip = new StatusStrip { SizingGrip = false };
                afLabel = new ToolStripStatusLabel
                {
                    Spring = true,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Font = new Font("Consolas", 9.5f),
                    Text = "All forms: click a value in any list or box to see it as hex, whole number, float and text."
                };
                strip.Items.Add(afLabel);
                var menu = new ContextMenuStrip();
                menu.Items.Add("Copy Hex", null, delegate { AfCopy(afHex); });
                menu.Items.Add("Copy Whole Number", null, delegate { AfCopy(afDec); });
                menu.Items.Add("Copy Float", null, delegate { AfCopy(afFloat); });
                strip.ContextMenuStrip = menu;
                form.Controls.Add(strip);
                AfWalk(form);
            }
            catch (Exception ex) { DebugWrite("ALL FORMS", ex.ToString()); }
        }

        private void AfCopy(string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            try { Clipboard.SetText(s); Log("Copied " + s); } catch (Exception ex) { DebugWrite("ALL FORMS COPY", ex.ToString()); }
        }

        private void AfWalk(Control root)
        {
            foreach (Control c in root.Controls)
            {
                var g = c as DataGridView;
                if (g != null)
                {
                    DataGridView grid = g;
                    grid.ShowCellToolTips = true;
                    grid.CellToolTipTextNeeded += delegate (object s, DataGridViewCellToolTipTextNeededEventArgs e)
                    {
                        if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
                        string d = AfDescribe(AfCellText(grid, e.RowIndex, e.ColumnIndex), true, false);
                        if (d != null) e.ToolTipText = d;
                    };
                    grid.CurrentCellChanged += delegate
                    {
                        if (grid.CurrentCell == null) return;
                        AfShow(AfCellText(grid, grid.CurrentCell.RowIndex, grid.CurrentCell.ColumnIndex));
                    };
                }
                var t = c as TextBox;
                if (t != null && !t.Multiline)
                {
                    TextBox box = t;
                    box.TextChanged += delegate { if (box.Focused) AfShow(box.Text); };
                    box.Enter += delegate { AfShow(box.Text); };
                    box.MouseUp += delegate { AfShow(box.SelectionLength > 0 ? box.SelectedText : box.Text); };
                }
                AfWalk(c);
            }
        }

        private static string AfCellText(DataGridView grid, int row, int col)
        {
            try
            {
                if (row < 0 || col < 0 || row >= grid.RowCount || col >= grid.ColumnCount) return null;
                object v = grid.Rows[row].Cells[col].Value;
                return v == null ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
            }
            catch (Exception) { return null; }
        }

        private void AfShow(string text)
        {
            if (afLabel == null) return;
            string d = AfDescribe(text, false, true);
            if (d == null) return;   // keep the last useful value on screen
            afLabel.Text = d;
        }

        // Turns "3F800000", "127500", "1.5", "00000005 = 7.006E-45" or "0x3F800000" into all forms. Null if it isn't a value.
        private string AfDescribe(string text, bool multiLine, bool remember)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string s = text.Trim();
            int sp = s.IndexOfAny(new[] { ' ', '\t', '=' });
            if (sp > 0) s = s.Substring(0, sp).Trim();
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
            if (s.EndsWith("f", StringComparison.OrdinalIgnoreCase) && s.Contains(".")) s = s.Substring(0, s.Length - 1);
            if (s.Length == 0) return null;
            string sep = multiLine ? "\r\n" : "   |   ";

            if (AfHex8.IsMatch(s))
            {
                uint raw = uint.Parse(s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s.Substring(2) : s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return AfRaw(raw, sep, null, remember);
            }
            if (AfDecRx.IsMatch(s))
            {
                long n;
                if (!long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n < int.MinValue || n > uint.MaxValue) return null;
                uint raw = unchecked((uint)n);
                float asFloat = (float)n;
                uint fbits = BitConverter.ToUInt32(BitConverter.GetBytes(asFloat), 0);
                return AfRaw(raw, sep, "as a float number: " + AfF(asFloat) + " = hex " + fbits.ToString("X8", CultureInfo.InvariantCulture), remember);
            }
            if (AfFloatRx.IsMatch(s))
            {
                float f;
                if (!float.TryParse(s.Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) return null;
                uint raw = BitConverter.ToUInt32(BitConverter.GetBytes(f), 0);
                return AfRaw(raw, sep, null, remember);
            }
            return null;
        }

        private string AfRaw(uint raw, string sep, string extra, bool remember)
        {
            float f = BitConverter.ToSingle(BitConverter.GetBytes(raw), 0);
            int signed = unchecked((int)raw);
            string hex = raw.ToString("X8", CultureInfo.InvariantCulture);
            string dec = raw.ToString(CultureInfo.InvariantCulture);
            string fl = AfF(f);
            if (remember) { afHex = hex; afDec = dec; afFloat = fl; }
            var sb = new StringBuilder();
            sb.Append("Hex ").Append(hex);
            sb.Append(sep).Append("Dec ").Append(dec);
            if (signed < 0) sb.Append(" (signed ").Append(signed.ToString(CultureInfo.InvariantCulture)).Append(')');
            sb.Append(sep).Append("Float ").Append(fl);
            sb.Append(sep).Append("Text '").Append(AfAscii(raw)).Append('\'');
            if (extra != null) sb.Append(sep).Append(extra);
            return sb.ToString();
        }

        private static string AfF(float f)
        {
            if (float.IsNaN(f)) return "not a number";
            if (float.IsInfinity(f)) return f > 0 ? "infinity" : "-infinity";
            return f.ToString("G7", CultureInfo.InvariantCulture);
        }

        private static string AfAscii(uint raw)
        {
            var sb = new StringBuilder(4);
            for (int i = 3; i >= 0; i--)
            {
                int b = (int)((raw >> (i * 8)) & 0xFF);
                sb.Append(b >= 32 && b < 127 ? (char)b : '.');
            }
            return sb.ToString();
        }
    }
}
