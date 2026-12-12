using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace Mambo
{
    // v20.8: Progress tab - your own to-do list for a hacking project.
    //  Each item has a status (To do / In progress / On hold / Done / Skipped / Not possible), a number, a title,
    //  a category, notes and codes. Saved in Progress.json next to the other MIYABI data.
    //  Import adds items from a JSON file (items with the same number + title are updated, not doubled).
    public sealed partial class Form1
    {
        public sealed class PgItem
        {
            public string Number { get; set; } = "";
            public string Title { get; set; } = "";
            public string Status { get; set; } = "To do";
            public string Category { get; set; } = "";
            public string Notes { get; set; } = "";
            public string Codes { get; set; } = "";
            public string Updated { get; set; } = "";
        }

        private static readonly string[] PgStatuses = { "To do", "In progress", "On hold", "Done", "Skipped", "Not possible" };
        private List<PgItem> pgItems = new List<PgItem>();
        private ListView lvPg;
        private ComboBox cmbPgFilter, cmbPgStatus, cmbPgCat;
        private TextBox txtPgSearch, txtPgNumber, txtPgTitle, txtPgCategory, txtPgNotes, txtPgCodes;
        private Label lblPgCounts, lblPgUpdated;
        private PgItem pgEditing;
        private bool pgLoaded;

        private string PgPath { get { return Path.Combine(AtDataDir, "Progress.json"); } }

        private void PgLoad()
        {
            pgLoaded = true;
            try
            {
                if (File.Exists(PgPath)) pgItems = JsonSerializer.Deserialize<List<PgItem>>(File.ReadAllText(PgPath)) ?? new List<PgItem>();
            }
            catch (Exception ex) { Log("Progress: could not read " + PgPath + " (" + ex.Message + ")."); pgItems = new List<PgItem>(); }
        }

        private void PgSave()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PgPath));
                File.WriteAllText(PgPath, JsonSerializer.Serialize(pgItems, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log("Progress: could not save (" + ex.Message + ")."); }
        }

        private static Color PgColor(string status)
        {
            switch (status)
            {
                case "Done": return Color.FromArgb(200, 240, 200);
                case "In progress": return Color.FromArgb(200, 220, 250);
                case "On hold": return Color.FromArgb(250, 235, 190);
                case "Skipped": return Color.FromArgb(225, 225, 240);
                case "Not possible": return Color.FromArgb(235, 235, 235);
                default: return Color.White;
            }
        }

        private TabPage PgBuildTab()
        {
            var page = new TabPage("Progress");
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(8) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(root);

            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            top.Controls.Add(new Label { Text = "Show:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            cmbPgFilter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
            cmbPgFilter.Items.Add("All");
            cmbPgFilter.Items.AddRange(PgStatuses);
            cmbPgFilter.SelectedIndex = 0;
            cmbPgFilter.SelectedIndexChanged += delegate { PgRefresh(); };
            top.Controls.Add(cmbPgFilter);
            top.Controls.Add(new Label { Text = "Category:", AutoSize = true, Padding = new Padding(8, 7, 0, 0) });
            cmbPgCat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
            cmbPgCat.Items.Add("All");
            cmbPgCat.SelectedIndex = 0;
            cmbPgCat.SelectedIndexChanged += delegate { PgRefresh(); };
            top.Controls.Add(cmbPgCat);
            top.Controls.Add(new Label { Text = "Search:", AutoSize = true, Padding = new Padding(8, 7, 0, 0) });
            txtPgSearch = new TextBox { Width = 160 };
            txtPgSearch.TextChanged += delegate { PgRefresh(); };
            Tip(txtPgSearch, "Shows only items with this text in the number, title, category, notes or codes.");
            top.Controls.Add(txtPgSearch);
            AddButton(top, "New Item", 85, PgNew, "Adds an empty item. Fill it in on the right and click Save.");
            AddButton(top, "Delete", 70, PgDelete, "Deletes the selected item (asks first).");
            AddButton(top, "Import...", 75, PgImport, "Adds items from a Progress JSON file. Items with the same number and title are updated instead of added twice.");
            AddButton(top, "Export...", 75, PgExport, "Saves the whole list as a JSON file (backup or to share).");
            lblPgCounts = new Label { AutoSize = true, Padding = new Padding(8, 7, 0, 0) };
            top.Controls.Add(lblPgCounts);
            root.Controls.Add(top, 0, 0);
            root.SetColumnSpan(top, 2);

            lvPg = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowGroups = true };
            lvPg.Columns.Add("Status", 95);
            lvPg.Columns.Add("#", 45);
            lvPg.Columns.Add("Title", 300);
            lvPg.Columns.Add("Category", 110);
            lvPg.SelectedIndexChanged += delegate { PgShowSelected(); };
            root.Controls.Add(lvPg, 0, 1);

            var ed = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 8 };
            ed.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ed.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) ed.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            ed.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            ed.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            ed.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            ed.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            ed.Controls.Add(new Label { Text = "Number / Title:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            var nt = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
            txtPgNumber = new TextBox { Width = 50 };
            txtPgTitle = new TextBox { Width = 330 };
            nt.Controls.Add(txtPgNumber);
            nt.Controls.Add(txtPgTitle);
            ed.Controls.Add(nt, 1, 0);

            ed.Controls.Add(new Label { Text = "Status:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            cmbPgStatus = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
            cmbPgStatus.Items.AddRange(PgStatuses);
            cmbPgStatus.SelectedIndex = 0;
            ed.Controls.Add(cmbPgStatus, 1, 1);

            ed.Controls.Add(new Label { Text = "Category:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
            txtPgCategory = new TextBox { Width = 200 };
            ed.Controls.Add(txtPgCategory, 1, 2);

            lblPgUpdated = new Label { AutoSize = true, ForeColor = Color.DimGray };
            ed.Controls.Add(lblPgUpdated, 1, 3);

            ed.Controls.Add(new Label { Text = "Notes:", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top }, 0, 4);
            txtPgNotes = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical };
            Tip(txtPgNotes, "What works, what doesn't, what to try next.");
            ed.Controls.Add(txtPgNotes, 1, 4);

            ed.Controls.Add(new Label { Text = "Codes:", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top }, 0, 5);
            txtPgCodes = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9f) };
            Tip(txtPgCodes, "Addresses and values that belong to this item (caves, hooks, undo lines).");
            ed.Controls.Add(txtPgCodes, 1, 5);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            AddButton(bar, "Save", 80, PgSaveEditor, "Saves the changes of this item.");
            AddButton(bar, "Copy Codes", 95, delegate { if (txtPgCodes.Text.Length > 0) Clipboard.SetText(txtPgCodes.Text); }, "Copies the codes box, ready to paste into Multi-write.");
            ed.Controls.Add(bar, 1, 6);
            root.Controls.Add(ed, 1, 1);

            page.Enter += delegate { if (!pgLoaded) PgLoad(); PgRefresh(); };
            return page;
        }

        private static int PgNumberSort(string n)
        {
            int v;
            return int.TryParse((n ?? "").Trim(), out v) ? v : int.MaxValue;
        }

        private void PgRefresh()
        {
            if (lvPg == null) return;
            if (!pgLoaded) PgLoad();
            string filter = cmbPgFilter.SelectedItem as string ?? "All";
            string q = (txtPgSearch.Text ?? "").Trim();
            PgItem keep = pgEditing;
            // category list (keeps the current choice)
            string catSel = cmbPgCat.SelectedItem as string ?? "All";
            var cats = pgItems.Select(delegate (PgItem x) { return x.Category ?? ""; }).Where(delegate (string c) { return c.Length > 0; }).Distinct().OrderBy(delegate (string c) { return c; }).ToList();
            if (cmbPgCat.Items.Count != cats.Count + 1 || !cats.All(delegate (string c) { return cmbPgCat.Items.Contains(c); }))
            {
                cmbPgCat.BeginUpdate();
                cmbPgCat.Items.Clear();
                cmbPgCat.Items.Add("All");
                foreach (string c in cats) cmbPgCat.Items.Add(c);
                cmbPgCat.SelectedItem = cmbPgCat.Items.Contains(catSel) ? catSel : "All";
                cmbPgCat.EndUpdate();
            }
            string catFilter = cmbPgCat.SelectedItem as string ?? "All";
            lvPg.BeginUpdate();
            lvPg.Items.Clear();
            lvPg.Groups.Clear();
            var groups = new Dictionary<string, ListViewGroup>();
            foreach (PgItem it in pgItems.OrderBy(delegate (PgItem x) { return PgNumberSort(x.Number); }).ThenBy(delegate (PgItem x) { return x.Title; }))
            {
                if (filter != "All" && it.Status != filter) continue;
                if (catFilter != "All" && (it.Category ?? "") != catFilter) continue;
                if (q.Length > 0 && (it.Number + " " + it.Title + " " + it.Category + " " + it.Notes + " " + it.Codes).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                string gname = (it.Category ?? "").Length > 0 ? it.Category : "(no category)";
                ListViewGroup g;
                if (!groups.TryGetValue(gname, out g)) { g = new ListViewGroup(gname, gname); groups[gname] = g; lvPg.Groups.Add(g); }
                var row = new ListViewItem(new[] { it.Status, it.Number, it.Title, it.Category }, g) { Tag = it, BackColor = PgColor(it.Status) };
                lvPg.Items.Add(row);
                if (it == keep) row.Selected = true;
            }
            lvPg.EndUpdate();
            lblPgCounts.Text = string.Join("   ", PgStatuses.Select(delegate (string s) { return s + ": " + pgItems.Count(delegate (PgItem x) { return x.Status == s; }); }));
        }

        private void PgShowSelected()
        {
            if (lvPg.SelectedItems.Count == 0) return;
            PgItem it = lvPg.SelectedItems[0].Tag as PgItem;
            if (it == null) return;
            pgEditing = it;
            txtPgNumber.Text = it.Number;
            txtPgTitle.Text = it.Title;
            int idx = Array.IndexOf(PgStatuses, it.Status);
            cmbPgStatus.SelectedIndex = idx >= 0 ? idx : 0;
            txtPgCategory.Text = it.Category;
            txtPgNotes.Text = (it.Notes ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            txtPgCodes.Text = (it.Codes ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            lblPgUpdated.Text = it.Updated.Length > 0 ? "Last changed: " + it.Updated : "";
        }

        private void PgNew()
        {
            var it = new PgItem { Status = "To do", Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
            pgItems.Add(it);
            pgEditing = it;
            PgSave();
            cmbPgFilter.SelectedIndex = 0;
            txtPgSearch.Text = "";
            PgRefresh();
            PgShowSelected();
            txtPgTitle.Focus();
        }

        private void PgSaveEditor()
        {
            if (pgEditing == null) { Log("Progress: select an item first (or click New Item)."); return; }
            pgEditing.Number = txtPgNumber.Text.Trim();
            pgEditing.Title = txtPgTitle.Text.Trim();
            pgEditing.Status = cmbPgStatus.SelectedItem as string ?? "To do";
            pgEditing.Category = txtPgCategory.Text.Trim();
            pgEditing.Notes = txtPgNotes.Text.TrimEnd();
            pgEditing.Codes = txtPgCodes.Text.TrimEnd();
            pgEditing.Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            PgSave();
            PgRefresh();
            lblPgUpdated.Text = "Last changed: " + pgEditing.Updated;
            Log("Progress: saved '" + (pgEditing.Number.Length > 0 ? pgEditing.Number + ". " : "") + pgEditing.Title + "' (" + pgEditing.Status + ").");
        }

        private void PgDelete()
        {
            if (pgEditing == null) return;
            if (MessageBox.Show(this, "Delete '" + pgEditing.Title + "'?", "Progress", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            pgItems.Remove(pgEditing);
            pgEditing = null;
            PgSave();
            PgRefresh();
        }

        private void PgImport()
        {
            using (var d = new OpenFileDialog { Filter = "Progress list (*.json)|*.json|All files (*.*)|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!pgLoaded) PgLoad();
                List<PgItem> list;
                try { list = JsonSerializer.Deserialize<List<PgItem>>(File.ReadAllText(d.FileName)) ?? new List<PgItem>(); }
                catch (Exception ex) { Log("Progress: that file is not a progress list (" + ex.Message + ")."); return; }
                int added = 0, updated = 0;
                foreach (PgItem it in list)
                {
                    PgItem same = pgItems.FirstOrDefault(delegate (PgItem x) { return x.Number == it.Number && string.Equals(x.Title, it.Title, StringComparison.OrdinalIgnoreCase); });
                    if (same != null)
                    {
                        same.Status = it.Status; same.Category = it.Category; same.Notes = it.Notes; same.Codes = it.Codes;
                        same.Updated = it.Updated.Length > 0 ? it.Updated : DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                        updated++;
                    }
                    else { pgItems.Add(it); added++; }
                }
                PgSave();
                PgRefresh();
                Log("Progress: imported " + added + " new and updated " + updated + " item(s).");
            }
        }

        private void PgExport()
        {
            using (var d = new SaveFileDialog { Filter = "Progress list (*.json)|*.json", FileName = "Progress_" + DateTime.Now.ToString("yyyyMMdd") + ".json" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(d.FileName, JsonSerializer.Serialize(pgItems, new JsonSerializerOptions { WriteIndented = true }));
                Log("Progress: exported " + pgItems.Count + " items to " + d.FileName);
            }
        }
    }
}
