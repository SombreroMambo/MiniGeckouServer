using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Mambo
{
    // v17.6 - right-click menus everywhere + list editing in the Search tab.
    public sealed partial class Form1
    {
        // ================================================================== Search tab: list editing

        private bool SearchListEditable()
        {
            if (searchBusy) { Log("Search: wait until the scan has finished."); return false; }
            if (searchBigMode) { Log("Search: there are too many results to edit the list. Narrow it down below 1,000,000 first."); return false; }
            return true;
        }

        private void SearchRemoveSelected()
        {
            if (!SearchListEditable()) return;
            var pick = new HashSet<SearchResultItem>(GetSearchResultItems(false));
            if (pick.Count == 0) { Log("Search: select one or more results first."); return; }
            searchResults.RemoveAll(delegate (SearchResultItem x) { return pick.Contains(x); });
            RefreshSearchResultsGridCount();
            SetProgress(progressSearch, lblSearchProgress, 100, "Done: " + searchResults.Count.ToString("N0", CultureInfo.InvariantCulture) + " results");
            Log("Search: removed " + pick.Count + " result(s) from the list, " + searchResults.Count + " left.");
        }

        private void SearchKeepSelected()
        {
            if (!SearchListEditable()) return;
            var pick = new HashSet<SearchResultItem>(GetSearchResultItems(false));
            if (pick.Count == 0) { Log("Search: select the results you want to keep first."); return; }
            searchResults.RemoveAll(delegate (SearchResultItem x) { return !pick.Contains(x); });
            RefreshSearchResultsGridCount();
            SetProgress(progressSearch, lblSearchProgress, 100, "Done: " + searchResults.Count.ToString("N0", CultureInfo.InvariantCulture) + " results");
            Log("Search: kept only the " + searchResults.Count + " selected result(s).");
        }

        // Empties the result list only (the search settings and boxes stay). Reset Scan also forgets the saved snapshot.
        private void SearchClearList()
        {
            if (searchBusy) { Log("Search: wait until the scan has finished (or click Stop Scan)."); return; }
            int n = searchBigMode ? (int)Math.Min(int.MaxValue, searchBigCount) : searchResults.Count;
            ClearSearchState();
            SetProgress(progressSearch, lblSearchProgress, 0, "List cleared");
            Log("Search: deleted all " + n.ToString("N0", CultureInfo.InvariantCulture) + " addresses from the list. Start again with First Scan.");
        }

        private async System.Threading.Tasks.Task SearchPokeWithValueAsync(bool all)
        {
            string v = QmAsk(all ? "Poke ALL results with this value" : "Poke the SELECTED results with this value",
                             "Value (uses the Value type chosen in the Search tab, e.g. 999 for Dec, 1.5 for Float, 000003E7 for Hex):",
                             txtSearchPokeValue.Text);
            if (v == null) return;
            txtSearchPokeValue.Text = v.Trim();
            await RunSafeAsync(delegate { return MassPokeSearchResultsAsync(all); });
        }

        private void SearchAddSelectedToMyCodes()
        {
            var items = GetSearchResultItems(false);
            if (items.Count == 0) { Log("Search: select one or more results first."); return; }
            foreach (SearchResultItem it in items.Take(200))
                ChtAddCode(it.Address.ToString("X8"), it.Value.ToString("X8"), "Hex", "Keep", "From search " + it.Address.ToString("X8"));
            ChtAddCodesDone(Math.Min(items.Count, 200), "Search");
        }

        private void SearchUseAsPointerTarget()
        {
            var items = GetSearchResultItems(false);
            if (items.Count == 0) { Log("Search: select a result first."); return; }
            QmSetPointerTarget(items[0].Address.ToString("X8"));
        }

        private void QmAddSearchExtras(ContextMenuStrip menu)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Poke Selected With Value...", null, async delegate { await SearchPokeWithValueAsync(false); });
            menu.Items.Add("Poke All With Value...", null, async delegate { await SearchPokeWithValueAsync(true); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Remove Selected From List", null, delegate { SearchRemoveSelected(); });
            menu.Items.Add("Keep Only Selected", null, delegate { SearchKeepSelected(); });
            menu.Items.Add("Delete All Addresses (clear list)", null, delegate { SearchClearList(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Add Selected to Cheats (freeze)", null, delegate { SearchAddSelectedToMyCodes(); });
            menu.Items.Add("Use as Pointer Scan Target", null, delegate { SearchUseAsPointerTarget(); });
            menu.Items.Add("Copy All Addresses + Values", null, delegate { CopyAllSearchAddressValues(); });
        }

        // ================================================================== right-click menu for every other list

        private static readonly Regex QmHex8 = new Regex("^[0-9A-Fa-f]{8}$");

        // Gives every list (grid) in Mambo that has no menu yet a right-click menu.
        private void AttachQuickMenus(Control root)
        {
            foreach (Control c in root.Controls)
            {
                var g = c as DataGridView;
                if (g != null && g.ContextMenuStrip == null && !g.VirtualMode) QmAttach(g);
                AttachQuickMenus(c);
            }
        }

        private void QmAttach(DataGridView grid)
        {
            var menu = new ContextMenuStrip();
            var copyCell = new ToolStripMenuItem("Copy Cell", null, delegate { QmCopyCell(grid); });
            var copyRows = new ToolStripMenuItem("Copy Selected Rows", null, delegate { QmCopyRows(grid, false); });
            var copyAll = new ToolStripMenuItem("Copy Whole List", null, delegate { QmCopyRows(grid, true); });
            var openRw = new ToolStripMenuItem("Open Address in Read / Write", null, delegate { QmOpenReadWrite(grid); });
            var tester = new ToolStripMenuItem("Send Address to Address Tester", null, delegate { string a = QmAddress(grid); if (a != null && QmHex8.IsMatch(a)) CodeSendToTester(ParseHexUInt(a)); });
            var addCode = new ToolStripMenuItem("Add Address to Cheats", null, delegate { QmAddToCodes(grid); });
            var ptrTarget = new ToolStripMenuItem("Use Address as Pointer Scan Target", null, delegate { string a = QmAddress(grid); if (a != null && QmHex8.IsMatch(a)) QmSetPointerTarget(a); });
            var follow = new ToolStripMenuItem("Follow Pointer in Calculator", null, delegate { string a = QmAddress(grid); if (a != null) { txtPcExpr.Text = a; SelectTabByText("Pointers"); } });
            menu.Items.AddRange(new ToolStripItem[] { copyCell, copyRows, copyAll, new ToolStripSeparator(), openRw, tester, addCode, ptrTarget, follow });
            menu.Opening += delegate
            {
                string a = QmAddress(grid);
                bool plain = a != null && QmHex8.IsMatch(a);
                bool ptr = a != null && a.StartsWith("[", StringComparison.Ordinal);
                openRw.Enabled = tester.Enabled = ptrTarget.Enabled = plain;
                addCode.Enabled = plain || ptr;
                follow.Enabled = ptr;
                follow.Visible = ptr;
                openRw.Text = plain ? "Open " + a + " in Read / Write" : "Open Address in Read / Write";
            };
            grid.ContextMenuStrip = menu;
            // Right-clicking a row selects it first (so the menu acts on the row you clicked).
            grid.CellMouseDown += delegate (object s, DataGridViewCellMouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;
                try
                {
                    if (!grid.Rows[e.RowIndex].Selected) { grid.ClearSelection(); grid.Rows[e.RowIndex].Selected = true; }
                    grid.CurrentCell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
                }
                catch (InvalidOperationException) { }
            };
        }

        private static DataGridViewRow QmRow(DataGridView g)
        {
            if (g.CurrentCell != null && g.CurrentCell.RowIndex >= 0) return g.Rows[g.CurrentCell.RowIndex];
            if (g.SelectedRows.Count > 0) return g.SelectedRows[0];
            return null;
        }

        // Finds the address in the current row: a column called Address / Pointer first, otherwise the first 8-digit hex cell.
        private static string QmAddress(DataGridView g)
        {
            DataGridViewRow r = QmRow(g);
            if (r == null) return null;
            foreach (DataGridViewColumn col in g.Columns)
            {
                string h = (col.HeaderText ?? "") + " " + (col.Name ?? "");
                if (h.IndexOf("Address", StringComparison.OrdinalIgnoreCase) < 0 && h.IndexOf("Pointer", StringComparison.OrdinalIgnoreCase) < 0 && col.Name != "Expr") continue;
                string v = Convert.ToString(r.Cells[col.Index].Value).Trim();
                if (QmHex8.IsMatch(v)) return v.ToUpperInvariant();
                uint b; List<long> o;
                if (PtrTryParse(v, out b, out o)) return PtrFormat(b, o);
            }
            foreach (DataGridViewCell cell in r.Cells)
            {
                string v = Convert.ToString(cell.Value).Trim();
                if (QmHex8.IsMatch(v)) return v.ToUpperInvariant();
            }
            return null;
        }

        private static string QmValue(DataGridView g)
        {
            DataGridViewRow r = QmRow(g);
            if (r == null) return "";
            foreach (DataGridViewColumn col in g.Columns)
            {
                string h = (col.HeaderText ?? "") + " " + (col.Name ?? "");
                if (h.IndexOf("Value", StringComparison.OrdinalIgnoreCase) < 0 || h.IndexOf("Old", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                string v = Convert.ToString(r.Cells[col.Index].Value).Trim();
                if (QmHex8.IsMatch(v)) return v.ToUpperInvariant();
            }
            return "";
        }

        private void QmCopyCell(DataGridView g)
        {
            if (g.CurrentCell == null) return;
            string t = Convert.ToString(g.CurrentCell.Value);
            if (!string.IsNullOrEmpty(t)) Clipboard.SetText(t);
        }

        private void QmCopyRows(DataGridView g, bool all)
        {
            var rows = new List<DataGridViewRow>();
            if (all) foreach (DataGridViewRow r in g.Rows) { if (!r.IsNewRow) rows.Add(r); }
            else
            {
                foreach (DataGridViewRow r in g.SelectedRows) rows.Add(r);
                if (rows.Count == 0) { DataGridViewRow r = QmRow(g); if (r != null) rows.Add(r); }
                rows.Sort(delegate (DataGridViewRow a, DataGridViewRow b) { return a.Index.CompareTo(b.Index); });
            }
            if (rows.Count == 0) return;
            var sb = new StringBuilder();
            foreach (DataGridViewRow r in rows)
            {
                var parts = new List<string>();
                foreach (DataGridViewCell c in r.Cells) if (c.Visible) parts.Add(Convert.ToString(c.Value));
                sb.AppendLine(string.Join("\t", parts));
            }
            Clipboard.SetText(sb.ToString());
            Log("Copied " + rows.Count + " row(s).");
        }

        private void QmOpenReadWrite(DataGridView g)
        {
            string a = QmAddress(g);
            if (a == null || !QmHex8.IsMatch(a)) return;
            txtAddress.Text = a;
            string v = QmValue(g);
            if (v.Length == 8) { txtValue.Text = v; SetConverterFromHex(v); }
            txtOriginal.Text = GetKnownOriginal(a);
            SelectTabByText("Read / Write");
            Log("Opened " + a + " in Read / Write.");
        }

        private void QmAddToCodes(DataGridView g)
        {
            string a = QmAddress(g);
            if (a == null) return;
            string v = QmValue(g);
            ChtAddCode(a, v, "Hex", "Keep", "From list " + a);
            ChtAddCodesDone(1, "List");
        }

        private void QmSetPointerTarget(string address)
        {
            if (txtPtrTarget == null) return;
            txtPtrTarget.Text = address;
            if (txtPcTarget != null) txtPcTarget.Text = address;
            SelectTabByText("Pointers");
            Log("Pointers: target set to " + address + ". Click Use Game Data, then Scan.");
        }

        // Small "type a value" box.
        private string QmAsk(string title, string label, string initial)
        {
            using (var f = new Form { Text = title, Width = 460, Height = 160, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false })
            {
                var l = new Label { Text = label, Left = 10, Top = 10, Width = 430, Height = 32 };
                var t = new TextBox { Text = initial ?? "", Left = 10, Top = 46, Width = 420 };
                var ok = new Button { Text = "OK", Left = 270, Top = 80, Width = 75, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", Left = 355, Top = 80, Width = 75, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { l, t, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? t.Text : null;
            }
        }
    }
}
