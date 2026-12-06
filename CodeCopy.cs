using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Mambo
{
    // v17.2: copy anything from the Code tab tables.
    //   Right-click a cell -> Copy <column> / Copy column for selected rows / Copy whole rows.
    //   Ctrl+C = copy the cell you clicked (for each selected row), Ctrl+Shift+C = copy whole rows.
    public sealed partial class Form1
    {
        private void CodeAddCopySupport(DataGridView grid)
        {
            if (grid == null) return;
            int lastColumn = -1;

            grid.ClipboardCopyMode = DataGridViewClipboardCopyMode.Disable; // we handle Ctrl+C ourselves

            grid.CellMouseDown += delegate (object s, DataGridViewCellMouseEventArgs e)
            {
                if (e.ColumnIndex >= 0) lastColumn = e.ColumnIndex;
                if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;

                // Right-click on a row that isn't selected: select just that row (like Explorer).
                // (A row that is already selected keeps the whole multi-selection.)
                if (!grid.Rows[e.RowIndex].Selected)
                {
                    try { grid.CurrentCell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex]; } catch { }
                    grid.ClearSelection();
                    grid.Rows[e.RowIndex].Selected = true;
                }
            };

            grid.CellMouseClick += delegate (object s, DataGridViewCellMouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;
                ShowCodeCopyMenu(grid, e.RowIndex, e.ColumnIndex);
            };

            grid.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (!e.Control || e.KeyCode != Keys.C) return;
                if (grid.IsCurrentCellInEditMode) return; // normal copy while typing a bookmark name
                int col = grid.CurrentCell != null ? grid.CurrentCell.ColumnIndex : lastColumn;
                if (e.Shift || col < 0) CodeCopyRows(grid, true);
                else CodeCopyColumn(grid, col);
                e.Handled = true;
                e.SuppressKeyPress = true;
            };
        }

        private void ShowCodeCopyMenu(DataGridView grid, int row, int col)
        {
            var menu = new ContextMenuStrip();
            string header = CodeColumnHeader(grid, col);
            string cellText = CodeCellText(grid.Rows[row].Cells[col]);
            int selected = CodeSelectedRows(grid).Count;

            string preview = cellText.Length > 40 ? cellText.Substring(0, 40) + "..." : cellText;
            var itemCell = menu.Items.Add("Copy " + header + (preview.Length > 0 ? ":  " + preview : " (empty)"), null,
                delegate { CodeSetClipboard(cellText, grid); });
            itemCell.Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold);
            itemCell.Enabled = cellText.Length > 0;

            if (selected > 1)
                menu.Items.Add("Copy " + header + " of all " + selected + " selected rows", null, delegate { CodeCopyColumn(grid, col); });

            menu.Items.Add(new ToolStripSeparator());

            // One entry per other column of the clicked row, so you can grab any value directly.
            var sub = new ToolStripMenuItem("Copy from this row");
            foreach (DataGridViewColumn c in grid.Columns)
            {
                if (!c.Visible) continue;
                string t = CodeCellText(grid.Rows[row].Cells[c.Index]);
                if (t.Length == 0) continue;
                string p = t.Length > 40 ? t.Substring(0, 40) + "..." : t;
                string copyText = t;
                sub.DropDownItems.Add(CodeColumnHeader(grid, c.Index) + ":  " + p, null, delegate { CodeSetClipboard(copyText, grid); });
            }
            if (sub.DropDownItems.Count > 0) menu.Items.Add(sub);

            menu.Items.Add(selected > 1 ? "Copy " + selected + " selected rows (all columns)" : "Copy whole row (all columns)", null,
                delegate { CodeCopyRows(grid, false); });
            menu.Items.Add(selected > 1 ? "Copy " + selected + " selected rows with headers" : "Copy whole row with headers", null,
                delegate { CodeCopyRows(grid, true); });

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Select all rows", null, delegate { grid.SelectAll(); });

            Control owner = grid;
            menu.Show(owner, owner.PointToClient(Cursor.Position));
        }

        private static string CodeColumnHeader(DataGridView grid, int col)
        {
            string h = grid.Columns[col].HeaderText;
            if (string.IsNullOrWhiteSpace(h)) h = grid.Columns[col].Name;
            if (string.IsNullOrWhiteSpace(h)) h = "cell";
            return h;
        }

        private static string CodeCellText(DataGridViewCell cell)
        {
            object v = cell.FormattedValue ?? cell.Value;
            return v == null ? "" : Convert.ToString(v).Trim();
        }

        private static List<DataGridViewRow> CodeSelectedRows(DataGridView grid)
        {
            var rows = grid.SelectedRows.Cast<DataGridViewRow>().ToList();
            if (rows.Count == 0)
            {
                var fromCells = grid.SelectedCells.Cast<DataGridViewCell>().Select(delegate (DataGridViewCell c) { return c.OwningRow; }).Distinct().ToList();
                rows = fromCells;
            }
            if (rows.Count == 0 && grid.CurrentRow != null) rows.Add(grid.CurrentRow);
            rows.Sort(delegate (DataGridViewRow a, DataGridViewRow b) { return a.Index.CompareTo(b.Index); });
            return rows;
        }

        private void CodeCopyColumn(DataGridView grid, int col)
        {
            if (col < 0 || col >= grid.Columns.Count) return;
            var lines = CodeSelectedRows(grid).Select(delegate (DataGridViewRow r) { return CodeCellText(r.Cells[col]); }).ToList();
            CodeSetClipboard(string.Join(Environment.NewLine, lines), grid, lines.Count > 1 ? lines.Count + " values (" + CodeColumnHeader(grid, col) + ")" : null);
        }

        private void CodeCopyRows(DataGridView grid, bool withHeaders)
        {
            var cols = grid.Columns.Cast<DataGridViewColumn>().Where(delegate (DataGridViewColumn c) { return c.Visible; })
                .OrderBy(delegate (DataGridViewColumn c) { return c.DisplayIndex; }).ToList();
            var sb = new StringBuilder();
            if (withHeaders)
                sb.AppendLine(string.Join("\t", cols.Select(delegate (DataGridViewColumn c) { return CodeColumnHeader(grid, c.Index); })));
            var rows = CodeSelectedRows(grid);
            foreach (DataGridViewRow r in rows)
                sb.AppendLine(string.Join("\t", cols.Select(delegate (DataGridViewColumn c) { return CodeCellText(r.Cells[c.Index]); })));
            CodeSetClipboard(sb.ToString().TrimEnd('\r', '\n'), grid, rows.Count + " row(s)");
        }

        private void CodeSetClipboard(string text, DataGridView grid, string what = null)
        {
            if (string.IsNullOrEmpty(text)) { Log("Nothing to copy."); return; }
            try
            {
                Clipboard.SetText(text);
                string shown = what ?? (text.Length > 60 ? text.Substring(0, 60) + "..." : text);
                Log("Copied: " + shown.Replace(Environment.NewLine, " | "));
            }
            catch (Exception ex)
            {
                Log("Copy failed: " + ex.Message);
            }
        }
    }
}
