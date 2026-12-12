using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v17.7 - "Cheats" tab: codes with MANY lines that switch on and off as one.
    //  v18.10: folders on the left (Group = folder), drag cheats onto a folder or use Move to Folder.
    //  v18.9: details open in an edit window (double-click a cheat); the list only shows On + Name. Replaces the My Codes tab.
    //  Each cheat = a name + a list of "ADDRESS VALUE" lines (+ optional "normal" lines for switching off).
    //  On  -> all lines are written in order (Keep = rewritten while active, Once = written one time).
    //  Off -> the normal lines are written back (in reverse order). If you left them empty,
    //         Mambo reads the real values just before it first writes and keeps them as the normal lines.
    //  Addresses can be pointers like [10B8CA20]+58. Values are hex (8 digits), or 1.5f (float, with a dot), or #123 (whole number).
    public sealed partial class Form1
    {
        public sealed class ChtCode
        {
            public bool Enabled { get; set; }
            public string Name { get; set; } = "";
            public string Group { get; set; } = "";
            public string Mode { get; set; } = "Keep";   // Keep, Once
            public string Lines { get; set; } = "";      // one "ADDRESS VALUE" per line
            public string OffLines { get; set; } = "";   // normal values, written when switched off
            public string Note { get; set; } = "";
            public string Game { get; set; } = "";       // v19.9: title ID of the game (16 hex), "" = no game
        }

        // v19.9: what a node in the folder tree stands for
        private sealed class ChtNode
        {
            public bool All;
            public string Game;     // null = any game, "" = no game, else title ID
            public string Folder;   // null = whole game, else folder name
        }

        private sealed class ChtLine
        {
            public string AddressText = "";
            public uint Value;
        }

        private readonly List<ChtCode> chtItems = new List<ChtCode>();
        private readonly HashSet<ChtCode> chtOnceDone = new HashSet<ChtCode>();
        private readonly HashSet<ChtCode> chtWasOn = new HashSet<ChtCode>();
        private readonly List<ChtCode> chtTurnOff = new List<ChtCode>();
        private DataGridView gridCht;
        private TextBox txtChtSearch;   // v20.9: search all cheats
        private CheckBox chkChtActive;
        private Label lblChtStatus;
        private TextBox txtChtName, txtChtNote, txtChtLines, txtChtOff;
        private ComboBox txtChtGroup;   // v18.10: the folder (stored in Group), pick or type
        private TreeView treeCht;        // v18.10: folders on the left
        private readonly List<string> chtFolders = new List<string>();   // folders, also empty ones
        private string chtFolderFilter;  // null = all cheats, "" = no folder, else folder name
        private string chtGameFilter;    // v19.9: null = all games, "" = no game, else title ID
        private const string ChtAllTag = "\u0001ALL";
        private ComboBox cmbChtMode;
        private System.Windows.Forms.Timer chtTimer;
        private bool chtBusy, chtRefreshing;
        private int chtEditing = -1;
        private Form chtEditForm;   // v18.9: cheat details open in their own window (double-click a cheat)

        private string ChtPath { get { return Path.Combine(AtDataDir, "Cheats.json"); } }
        private string ChtFoldersPath { get { return Path.Combine(AtDataDir, "CheatFolders.json"); } }

        // ------------------------------------------------------------------ UI

        private TabPage ChtBuildTab()
        {
            var page = new TabPage("Cheats");

            var bar1 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 4, 4, 0) };
            chkChtActive = new CheckBox { Text = "Cheats active", AutoSize = true, Padding = new Padding(4, 6, 8, 0), Font = new Font(Font, FontStyle.Bold) };
            Tip(chkChtActive, "While on, MIYABI writes every ticked cheat (checked twice a second). Unticking a cheat writes its normal values back.");
            chkChtActive.CheckedChanged += delegate
            {
                chtTimer.Enabled = chkChtActive.Checked;
                chtOnceDone.Clear();
                if (!chkChtActive.Checked) chtWasOn.Clear();
                lblChtStatus.Text = chkChtActive.Checked ? "Applying cheats..." : "Stopped. (Cheats stay as they are in the game until you untick them while active, or use Restore All / F12.)";
            };
            bar1.Controls.Add(chkChtActive);
            bar1.Controls.Add(new Label { Text = "Search:", AutoSize = true, Padding = new Padding(4, 7, 0, 0) });
            txtChtSearch = new TextBox { Width = 170 };
            Tip(txtChtSearch, "Shows only cheats with this text in the name, folder, note or lines - in ALL folders and games. Empty = normal view.");
            txtChtSearch.TextChanged += delegate { ChtRefreshGrid(); };
            txtChtSearch.KeyDown += delegate (object ks, KeyEventArgs ke) { if (ke.KeyCode == Keys.Escape) { ke.SuppressKeyPress = true; txtChtSearch.Text = ""; } };
            bar1.Controls.Add(txtChtSearch);
            AddButton(bar1, "New Cheat", 85, ChtNew, "Makes a new empty cheat and opens its edit window.");
            AddButton(bar1, "Edit...", 60, ChtOpenEditor, "Opens the edit window of the selected cheat (or double-click it).");
            AddButton(bar1, "Move to Folder...", 120, ChtMoveMenu, "Moves the selected cheats into a folder. You can also drag cheats onto a folder on the left.");
            AddButton(bar1, "Set Game...", 90, ChtGameMenu, "Gives the selected cheats to a game (name + title ID). You can also drag cheats onto a game on the left.");
            AddButton(bar1, "Duplicate", 80, ChtDuplicate, "Copies the selected cheat.");
            AddButton(bar1, "Remove", 70, ChtRemove, "Removes the selected cheats.");
            AddButton(bar1, "Up", 40, delegate { ChtMove(-1); }, "Moves the selected cheat up.");
            AddButton(bar1, "Down", 50, delegate { ChtMove(1); }, "Moves the selected cheat down.");
            AddButton(bar1, "Import...", 75, ChtImport, "Adds cheats from one or more files (pick several with Ctrl/Shift). You can also drag JSON files onto the list, or onto a game/folder on the left.");
            AddButton(bar1, "Export...", 75, ChtExport, "Saves all cheats to a file you can share or keep.");
            AddButton(bar1, "All Off (write normal)", 150, ChtAllOffAsync, "Unticks every cheat and writes all normal values back now.");
            lblChtStatus = NewLabel("Stopped.");
            bar1.Controls.Add(lblChtStatus);

            gridCht = NewGrid();
            gridCht.ReadOnly = false;
            gridCht.MultiSelect = true;
            gridCht.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Enabled", HeaderText = "On", FillWeight = 22 });
            AddGridColumn(gridCht, "Name", "Name");
            gridCht.Columns["Enabled"].FillWeight = 8;
            gridCht.Columns["Name"].FillWeight = 300;
            foreach (DataGridViewColumn c in gridCht.Columns) if (c.Name != "Enabled") c.ReadOnly = true;
            gridCht.CurrentCellDirtyStateChanged += delegate { if (gridCht.IsCurrentCellDirty) gridCht.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            gridCht.CellValueChanged += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (chtRefreshing || e.RowIndex < 0 || e.RowIndex >= gridCht.Rows.Count) return;
                if (gridCht.Columns[e.ColumnIndex].Name != "Enabled") return;
                object v = gridCht.Rows[e.RowIndex].Cells[e.ColumnIndex].Value;
                ChtCode c = gridCht.Rows[e.RowIndex].Tag as ChtCode;
                if (c == null) return;
                bool on = v is bool && (bool)v;
                if (c.Enabled == on) return;
                c.Enabled = on;
                if (!on && chtWasOn.Contains(c) && !chtTurnOff.Contains(c)) chtTurnOff.Add(c);
                if (on) chtOnceDone.Remove(c);
                ChtSave();
            };
            gridCht.SelectionChanged += delegate { if (!chtRefreshing) ChtShowSelected(); };
            gridCht.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= gridCht.Rows.Count) return;
                if (e.ColumnIndex >= 0 && gridCht.Columns[e.ColumnIndex].Name == "Enabled") return;   // double-clicking the tick box only ticks
                ChtCode dc = gridCht.Rows[e.RowIndex].Tag as ChtCode;
                if (dc == null) return;
                ChtSelect(chtItems.IndexOf(dc));
                ChtOpenEditor();
            };
            gridCht.KeyDown += delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ChtOpenEditor(); } };
            // v18.10: drag cheats onto a folder on the left
            Point chtDown = Point.Empty; int chtDownRow = -1;
            gridCht.MouseDown += delegate (object s, MouseEventArgs e)
            {
                DataGridView.HitTestInfo hit = gridCht.HitTest(e.X, e.Y);
                bool onName = hit.ColumnIndex >= 0 && gridCht.Columns[hit.ColumnIndex].Name == "Name";
                chtDownRow = e.Button == MouseButtons.Left && onName ? hit.RowIndex : -1;
                chtDown = e.Location;
            };
            gridCht.MouseMove += delegate (object s, MouseEventArgs e)
            {
                if (chtDownRow < 0 || e.Button != MouseButtons.Left) return;
                if (Math.Abs(e.X - chtDown.X) < SystemInformation.DragSize.Width && Math.Abs(e.Y - chtDown.Y) < SystemInformation.DragSize.Height) return;
                List<ChtCode> drag = ChtSelectedCodes();
                if (chtDownRow < gridCht.Rows.Count)
                {
                    ChtCode under = gridCht.Rows[chtDownRow].Tag as ChtCode;
                    if (under != null && !drag.Contains(under)) drag = new List<ChtCode> { under };
                }
                chtDownRow = -1;
                if (drag.Count > 0) gridCht.DoDragDrop(new DataObject("MiyabiCheats", drag), DragDropEffects.Move);
            };
            // v20.9: drop JSON files on the list = import them
            gridCht.AllowDrop = true;
            gridCht.DragEnter += delegate (object s, DragEventArgs e) { e.Effect = ChtDroppedFiles(e) != null ? DragDropEffects.Copy : DragDropEffects.None; };
            gridCht.DragOver += delegate (object s, DragEventArgs e) { e.Effect = ChtDroppedFiles(e) != null ? DragDropEffects.Copy : DragDropEffects.None; };
            gridCht.DragDrop += delegate (object s, DragEventArgs e) { string[] f = ChtDroppedFiles(e); if (f != null) ChtImportFiles(f, null); };
            var gridMenu = new ContextMenuStrip();
            var miMove = new ToolStripMenuItem("Move to Folder");
            var miGame = new ToolStripMenuItem("Set Game");
            gridMenu.Items.Add("Edit...", null, delegate { ChtOpenEditor(); });
            gridMenu.Items.Add(miMove);
            gridMenu.Items.Add(miGame);
            gridMenu.Items.Add("Duplicate", null, delegate { ChtDuplicate(); });
            gridMenu.Items.Add("Remove", null, delegate { ChtRemove(); });
            gridMenu.Opening += delegate { miMove.DropDownItems.Clear(); ChtFillMoveItems(miMove.DropDownItems); miGame.DropDownItems.Clear(); ChtFillGameItems(miGame.DropDownItems); };
            gridCht.ContextMenuStrip = gridMenu;   // own menu, so the general quick menu is not added here
            gridCht.CellMouseDown += delegate (object s, DataGridViewCellMouseEventArgs e)
            {
                // right-click selects the row under the mouse (keeps a multi-selection if it is part of it)
                if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
                if (!gridCht.Rows[e.RowIndex].Selected) { gridCht.ClearSelection(); gridCht.Rows[e.RowIndex].Selected = true; }
                try { gridCht.CurrentCell = gridCht.Rows[e.RowIndex].Cells["Name"]; } catch (InvalidOperationException) { }
            };

            // editor on the right
            var editor = new TableLayoutPanel { Dock = DockStyle.Right, Width = 430, ColumnCount = 2, Padding = new Padding(6) };
            editor.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            txtChtName = new TextBox { Dock = DockStyle.Fill };
            txtChtGroup = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
            Tip(txtChtGroup, "The folder this cheat is in. Pick one or type a new name (empty = no folder).");
            cmbChtMode = new ComboBox { Dock = DockStyle.Left, Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbChtMode.Items.AddRange(new object[] { "Keep", "Once" });
            cmbChtMode.SelectedIndex = 0;
            txtChtNote = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, WordWrap = true };
            txtChtLines = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 10f), AcceptsReturn = true, Height = 170 };
            txtChtOff = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 10f), AcceptsReturn = true, Height = 110 };
            foreach (Control tb in new Control[] { txtChtName, txtChtGroup, txtChtNote, txtChtLines, txtChtOff })
                tb.KeyDown += delegate (object ks, KeyEventArgs ke)
                {
                    if (ke.Control && ke.KeyCode == Keys.S) { ke.SuppressKeyPress = true; ChtSaveEditor(); }
                };
            Tip(txtChtLines, "One line each: ADDRESS VALUE. Example: 093C17D8 48074435. Pointers work: [10B8CA20]+58 #9999999. Lines starting with # or // are ignored.");
            Tip(txtChtOff, "The normal values, same format. Written (bottom line first) when you untick the cheat. Leave empty: MIYABI reads them before its first write.");
            Tip(cmbChtMode, "Keep = rewritten while active (for values the game changes back). Once = written one time (enough for code patches).");

            int row = 0;
            Action<string, Control, float> addRow = delegate (string label, Control ctl, float height)
            {
                editor.RowStyles.Add(height > 0 ? new RowStyle(SizeType.Absolute, height) : new RowStyle(SizeType.AutoSize));
                editor.Controls.Add(new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, 0, row);
                editor.Controls.Add(ctl, 1, row);
                row++;
            };
            addRow("Name", txtChtName, 0);
            addRow("Folder", txtChtGroup, 0);
            addRow("Mode", cmbChtMode, 0);
            addRow("Note", txtChtNote, 110);
            addRow("Lines (ON)", txtChtLines, 180);
            addRow("Normal (OFF)", txtChtOff, 120);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            AddButton(buttons, "Save", 70, ChtSaveEditor, "Saves the cheat you are editing.");
            AddButton(buttons, "Read normal values now", 165, ChtReadNormalAsync, "Reads the current values of all lines from the Wii U and puts them in Normal (OFF). Do this BEFORE turning the cheat on.");
            AddButton(buttons, "Write ON once", 105, delegate { return ChtWriteEditorAsync(true); }, "Writes the ON lines once, to test (without ticking).");
            AddButton(buttons, "Write OFF once", 105, delegate { return ChtWriteEditorAsync(false); }, "Writes the normal lines once.");
            editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            AddButton(buttons, "Close", 70, delegate { if (chtEditForm != null) chtEditForm.Hide(); }, "Closes this window (unsaved changes are lost).");
            editor.Controls.Add(buttons, 1, row); row++;
            var help = new Label
            {
                AutoSize = false, Dock = DockStyle.Fill, Height = 70,
                Text = "Values: 8 hex digits (48074435), or 1.5f for a float (with a dot), or #123 for a whole number.\r\n" +
                       "Tick 'On' in the list and 'Cheats active' at the top. Untick a cheat while active to write its normal values back."
            };
            editor.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            editor.Controls.Add(help, 1, row); row++;
            editor.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            editor.Dock = DockStyle.Fill;
            chtEditForm = new Form
            {
                Text = "Edit cheat",
                StartPosition = FormStartPosition.CenterParent,
                Size = new Size(620, 720),
                MinimumSize = new Size(480, 560),
                ShowInTaskbar = false,
                MinimizeBox = false,
                KeyPreview = true
            };
            chtEditForm.Controls.Add(editor);
            chtEditForm.FormClosing += delegate (object fs, FormClosingEventArgs fe)
            {
                if (fe.CloseReason == CloseReason.UserClosing) { fe.Cancel = true; chtEditForm.Hide(); }
            };
            chtEditForm.KeyDown += delegate (object ks, KeyEventArgs ke) { if (ke.KeyCode == Keys.Escape) chtEditForm.Hide(); };

            // v18.10: folder list on the left
            var folderPanel = new Panel { Dock = DockStyle.Left, Width = 330 };   // v19.9: wider for game names + title IDs
            var folderBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
            AddButton(folderBar, "New Folder", 85, ChtNewFolder, "Makes a new folder.");
            AddButton(folderBar, "Rename", 62, ChtRenameFolder, "Renames the selected folder (the cheats in it move along).");
            AddButton(folderBar, "Delete", 55, ChtDeleteFolder, "Deletes the selected folder. Its cheats are NOT deleted, they go to (No folder).");
            treeCht = new TreeView { Dock = DockStyle.Fill, HideSelection = false, AllowDrop = true, FullRowSelect = true, ShowLines = false, ShowPlusMinus = true, ShowRootLines = true, ItemHeight = 24 };   // v19.9: games with folders inside
            treeCht.AfterSelect += delegate (object s, TreeViewEventArgs e)
            {
                if (chtRefreshing || e.Node == null) return;
                ChtNode t = e.Node.Tag as ChtNode;
                if (t == null) return;
                chtGameFilter = t.All ? null : t.Game;
                chtFolderFilter = t.All ? null : t.Folder;
                ChtRefreshGrid();
                ChtShowSelected();
            };
            // v20.0: drag a whole folder (or game) on the left onto a game = all its cheats move along
            treeCht.ItemDrag += delegate (object s, ItemDragEventArgs e)
            {
                TreeNode src = e.Item as TreeNode;
                ChtNode st = src != null ? src.Tag as ChtNode : null;
                if (st == null || st.All) return;
                var codes = chtItems.Where(delegate (ChtCode c)
                {
                    if (!string.Equals(ChtGameOf(c), st.Game ?? "", StringComparison.OrdinalIgnoreCase)) return false;
                    return st.Folder == null || string.Equals(ChtFolderOf(c), st.Folder, StringComparison.OrdinalIgnoreCase);
                }).ToList();
                if (codes.Count > 0) treeCht.DoDragDrop(new DataObject("MiyabiCheats", codes), DragDropEffects.Move);
            };
            treeCht.DragEnter += delegate (object s, DragEventArgs e) { if (ChtDroppedFiles(e) != null) e.Effect = DragDropEffects.Copy; else if (e.Data.GetDataPresent("MiyabiCheats")) e.Effect = DragDropEffects.Move; };
            treeCht.DragOver += delegate (object s, DragEventArgs e)
            {
                if (ChtDroppedFiles(e) != null) { e.Effect = DragDropEffects.Copy; return; }   // v20.9: JSON files onto a game/folder
                if (!e.Data.GetDataPresent("MiyabiCheats")) { e.Effect = DragDropEffects.None; return; }
                TreeNode n = treeCht.GetNodeAt(treeCht.PointToClient(new Point(e.X, e.Y)));
                ChtNode t = n != null ? n.Tag as ChtNode : null;
                e.Effect = t != null && !t.All ? DragDropEffects.Move : DragDropEffects.None;
            };
            treeCht.DragDrop += delegate (object s, DragEventArgs e)
            {
                string[] dropped = ChtDroppedFiles(e);
                if (dropped != null)
                {
                    TreeNode fn = treeCht.GetNodeAt(treeCht.PointToClient(new Point(e.X, e.Y)));
                    ChtImportFiles(dropped, fn != null ? fn.Tag as ChtNode : null);
                    return;
                }
                var codes = e.Data.GetData("MiyabiCheats") as List<ChtCode>;
                TreeNode n = treeCht.GetNodeAt(treeCht.PointToClient(new Point(e.X, e.Y)));
                ChtNode t = n != null ? n.Tag as ChtNode : null;
                if (codes == null || t == null || t.All) return;
                // v19.9: onto a game = give them to that game; onto a folder = that game + that folder
                foreach (ChtCode c in codes) { c.Game = GiNormalize(t.Game); if (t.Folder != null) c.Group = t.Folder; }
                ChtSave(); ChtSaveFolders(); ChtRefresh();
                Log("Cheats: moved " + codes.Count + " cheat(s) to " + ChtGameLabel(GiNormalize(t.Game)) + (!string.IsNullOrEmpty(t.Folder) ? " > " + t.Folder : "") + ".");
            };
            folderPanel.Controls.Add(treeCht);
            folderPanel.Controls.Add(folderBar);
            var folderSplit = new Splitter { Dock = DockStyle.Left, Width = 4 };

            page.Controls.Add(gridCht);
            page.Controls.Add(folderSplit);
            page.Controls.Add(folderPanel);
            page.Controls.Add(bar1);

            chtTimer = new System.Windows.Forms.Timer { Interval = 500 };
            chtTimer.Tick += async delegate { await ChtTickAsync(); };
            ChtLoad();
            return page;
        }

        // ------------------------------------------------------------------ storage

        private void ChtLoad()
        {
            chtItems.Clear();
            try
            {
                if (File.Exists(ChtPath))
                {
                    var l = JsonSerializer.Deserialize<List<ChtCode>>(File.ReadAllText(ChtPath));
                    if (l != null) chtItems.AddRange(l);
                }
            }
            catch (Exception ex) { DebugWrite("CHEATS LOAD", ex.ToString()); }
            ChtMigrateMyCodes();
            ChtLoadFolders();
            foreach (ChtCode c in chtItems) c.Enabled = false;   // always start with everything off
            ChtRefresh();
        }

        private void ChtSave() { AtSaveJson(ChtPath, chtItems); }

        // v18.9: the My Codes tab is gone. Codes saved there are moved into Cheats one time (MyCodes.json is kept as a backup).
        private void ChtMigrateMyCodes()
        {
            try
            {
                string mcFile = Path.Combine(AtDataDir, "MyCodes.json");
                string flag = Path.Combine(AtDataDir, "MyCodes_moved_to_Cheats.txt");
                if (!File.Exists(mcFile) || File.Exists(flag)) return;
                var mc = JsonSerializer.Deserialize<List<McItem>>(File.ReadAllText(mcFile)) ?? new List<McItem>();
                var moved = ChtFromMyCodes(mc);
                if (moved.Count > 0) { chtItems.AddRange(moved); ChtSave(); }
                File.WriteAllText(flag, "My Codes were moved to Cheats on " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (" + moved.Count + " cheats).");
                if (moved.Count > 0) Log("Cheats: moved " + moved.Count + " code(s) from the old My Codes tab into Cheats.");
            }
            catch (Exception ex) { DebugWrite("CHEATS MIGRATE", ex.ToString()); }
        }

        // My Codes list -> cheats: codes with the same Group (and a "/" in the name) become one cheat, others stay single.
        private List<ChtCode> ChtFromMyCodes(List<McItem> mc)
        {
            var added = new List<ChtCode>();
            var byGroup = new Dictionary<string, ChtCode>(StringComparer.OrdinalIgnoreCase);
            foreach (McItem m in mc)
            {
                uint raw;
                if (!McParse(m.Value, m.Type, out raw)) continue;
                string line = m.Address + " " + raw.ToString("X8", CultureInfo.InvariantCulture);
                bool multi = (m.Name ?? "").Contains("/") && (m.Group ?? "").Length > 0;
                if (multi)
                {
                    ChtCode g;
                    if (!byGroup.TryGetValue(m.Group, out g))
                    {
                        g = new ChtCode { Name = m.Group, Group = m.Group, Mode = m.Mode == "Once" ? "Once" : "Keep", Note = "" };
                        byGroup[m.Group] = g; added.Add(g);
                    }
                    g.Lines = (g.Lines.Length > 0 ? g.Lines + "\r\n" : "") + line;
                }
                else
                {
                    added.Add(new ChtCode { Name = m.Name, Group = m.Group ?? "", Mode = m.Mode == "Once" ? "Once" : "Keep", Lines = line, Note = m.Note ?? "" });
                }
            }
            return added;
        }

        private void ChtRefresh()
        {
            ChtRefreshTree();
            ChtRefreshGrid();
        }

        private static string ChtFolderOf(ChtCode c) { return (c.Group ?? "").Trim(); }
        private static string ChtGameOf(ChtCode c) { return GiNormalize(c.Game); }

        // v19.9: the game MIYABI is connected to right now ("" = none)
        private string ChtCurrentGame() { return memoryConnected ? GiNormalize(currentTitleId) : ""; }

        private string ChtGameLabel(string id)
        {
            if (id.Length == 0) return "No game";
            string name = null;
            if (string.Equals(id, GiNormalize(currentTitleId), StringComparison.OrdinalIgnoreCase) && !currentTitleName.StartsWith("Unknown", StringComparison.Ordinal)) name = currentTitleName;
            if (name == null) { try { GiLoad().TryGetValue(id, out name); } catch (Exception) { } }
            return (string.IsNullOrWhiteSpace(name) ? "Unknown game" : name) + "  [" + id + "]";
        }

        // every game that has cheats, the connected game and the games MIYABI knows by name
        private List<string> ChtAllGames()
        {
            var ids = new List<string>();
            Action<string> add = delegate (string g) { g = GiNormalize(g); if (g.Length > 0 && !ids.Contains(g, StringComparer.OrdinalIgnoreCase)) ids.Add(g); };
            add(ChtCurrentGame());
            foreach (ChtCode c in chtItems) add(c.Game);
            try { foreach (string k in GiLoad().Keys) add(k); } catch (Exception) { }
            string cur = ChtCurrentGame();
            return ids.OrderBy(delegate (string g) { return string.Equals(g, cur, StringComparison.OrdinalIgnoreCase) ? 0 : 1; })
                      .ThenBy(delegate (string g) { return ChtGameLabel(g); }, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private bool ChtInFilter(ChtCode c)
        {
            string q = txtChtSearch != null ? txtChtSearch.Text.Trim() : "";
            if (q.Length > 0)   // v20.9: search ignores the folder/game on the left
                return ((c.Name ?? "") + "\n" + ChtFolderOf(c) + "\n" + (c.Note ?? "") + "\n" + (c.Lines ?? "") + "\n" + (c.OffLines ?? "")).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
            if (chtGameFilter != null && !string.Equals(ChtGameOf(c), chtGameFilter, StringComparison.OrdinalIgnoreCase)) return false;
            if (chtFolderFilter == null) return true;
            return string.Equals(ChtFolderOf(c), chtFolderFilter, StringComparison.OrdinalIgnoreCase);
        }

        private List<string> ChtAllFolders()
        {
            var all = new List<string>();
            foreach (string f in chtFolders.Concat(chtItems.Select(ChtFolderOf)))
                if (f.Length > 0 && !all.Contains(f, StringComparer.OrdinalIgnoreCase)) all.Add(f);
            all.Sort(StringComparer.OrdinalIgnoreCase);
            return all;
        }

        private void ChtRefreshGrid()
        {
            if (gridCht == null) return;
            chtRefreshing = true;
            try
            {
                gridCht.Rows.Clear();
                foreach (ChtCode c in chtItems)
                {
                    if (!ChtInFilter(c)) continue;
                    int r = gridCht.Rows.Add(c.Enabled, c.Name);
                    gridCht.Rows[r].Tag = c;
                    gridCht.Rows[r].Cells["Name"].ToolTipText = ChtGameLabel(ChtGameOf(c)) + "\r\n" + (ChtFolderOf(c).Length > 0 ? "[" + ChtFolderOf(c) + "] " : "") + ChtParse(c.Lines).Count + " lines, " + c.Mode + ((c.Note ?? "").Length > 0 ? "\r\n" + c.Note : "") + "\r\nDouble-click to edit.";
                }
            }
            catch (InvalidOperationException ex) { DebugWrite("CHEATS GRID", ex.ToString()); }
            finally { chtRefreshing = false; }
        }

        private void ChtRefreshTree()
        {
            if (treeCht == null) return;
            chtRefreshing = true;
            try
            {
                treeCht.BeginUpdate();
                treeCht.Nodes.Clear();
                TreeNode select = null;
                TreeNode all = treeCht.Nodes.Add("All cheats (" + chtItems.Count + ")");
                all.Tag = new ChtNode { All = true };
                all.NodeFont = new Font(treeCht.Font, FontStyle.Bold);
                all.Text = all.Text;   // re-set so the bold text is not cut off
                if (chtGameFilter == null && chtFolderFilter == null) select = all;

                // v19.9: one node per game (name + title ID), with that game's folders inside
                string cur = ChtCurrentGame();
                var games = ChtAllGames();
                games.Add("");   // "No game" at the end
                foreach (string g in games)
                {
                    string game = g;
                    var inGame = chtItems.Where(delegate (ChtCode c) { return string.Equals(ChtGameOf(c), game, StringComparison.OrdinalIgnoreCase); }).ToList();
                    bool isCur = game.Length > 0 && string.Equals(game, cur, StringComparison.OrdinalIgnoreCase);
                    TreeNode gn = treeCht.Nodes.Add((game.Length == 0 ? "❔ " : "🎮 ") + ChtGameLabel(game) + " (" + inGame.Count + ")" + (isCur ? "  ◀ connected" : ""));
                    gn.Tag = new ChtNode { Game = game };
                    if (isCur) { gn.NodeFont = new Font(treeCht.Font, FontStyle.Bold); gn.Text = gn.Text; }
                    bool thisGame = chtGameFilter != null && string.Equals(chtGameFilter, game, StringComparison.OrdinalIgnoreCase);
                    if (thisGame && chtFolderFilter == null) select = gn;

                    // folders with cheats of this game; empty folders are shown under "No game"
                    var folders = new List<string>();
                    foreach (ChtCode c in inGame) { string f = ChtFolderOf(c); if (f.Length > 0 && !folders.Contains(f, StringComparer.OrdinalIgnoreCase)) folders.Add(f); }
                    if (game.Length == 0)
                        foreach (string f in ChtAllFolders())
                            if (!folders.Contains(f, StringComparer.OrdinalIgnoreCase) && !chtItems.Any(delegate (ChtCode c) { return string.Equals(ChtFolderOf(c), f, StringComparison.OrdinalIgnoreCase); })) folders.Add(f);
                    if (thisGame && !string.IsNullOrEmpty(chtFolderFilter) && !folders.Contains(chtFolderFilter, StringComparer.OrdinalIgnoreCase)) folders.Add(chtFolderFilter);
                    folders.Sort(StringComparer.OrdinalIgnoreCase);
                    foreach (string f in folders)
                    {
                        string folder = f;
                        int n = inGame.Count(delegate (ChtCode c) { return string.Equals(ChtFolderOf(c), folder, StringComparison.OrdinalIgnoreCase); });
                        TreeNode fn = gn.Nodes.Add("📁 " + f + " (" + n + ")");
                        fn.Tag = new ChtNode { Game = game, Folder = f };
                        if (thisGame && chtFolderFilter != null && string.Equals(chtFolderFilter, f, StringComparison.OrdinalIgnoreCase)) select = fn;
                    }
                    gn.Expand();
                }
                if (select == null) { chtGameFilter = null; chtFolderFilter = null; select = all; }
                treeCht.SelectedNode = select;
            }
            finally { treeCht.EndUpdate(); chtRefreshing = false; }
        }

        // v19.9: give the selected cheats to a game
        private void ChtSetGame(List<ChtCode> codes, string game)
        {
            if (codes == null || codes.Count == 0) return;
            game = GiNormalize(game);
            foreach (ChtCode c in codes) c.Game = game;
            ChtSave(); ChtRefresh();
            Log("Cheats: " + codes.Count + " cheat(s) now belong to " + ChtGameLabel(game) + ".");
        }

        private void ChtFillGameItems(ToolStripItemCollection items)
        {
            string cur = ChtCurrentGame();
            foreach (string g in ChtAllGames())
            {
                string game = g;
                items.Add("🎮 " + ChtGameLabel(g) + (string.Equals(g, cur, StringComparison.OrdinalIgnoreCase) ? "  (connected)" : ""), null, delegate { ChtSetGame(ChtSelectedCodes(), game); });
            }
            items.Add("❔ No game", null, delegate { ChtSetGame(ChtSelectedCodes(), ""); });
        }

        private void ChtGameMenu()
        {
            if (ChtSelectedCodes().Count == 0) { Log("Cheats: select one or more cheats first."); return; }
            var menu = new ContextMenuStrip();
            ChtFillGameItems(menu.Items);
            menu.Show(Cursor.Position);
        }

        // v19.9: called after Connect found the game: show that game's cheats
        private void ChtOnGameDetected()
        {
            string g = GiNormalize(currentTitleId);
            if (g.Length == 0 || treeCht == null) return;
            chtGameFilter = g; chtFolderFilter = null;
            ChtRefresh();
        }

        private List<ChtCode> ChtSelectedCodes()
        {
            var list = new List<ChtCode>();
            if (gridCht == null) return list;
            foreach (DataGridViewRow r in gridCht.SelectedRows.Cast<DataGridViewRow>().OrderBy(delegate (DataGridViewRow x) { return x.Index; }))
            {
                ChtCode c = r.Tag as ChtCode;
                if (c != null) list.Add(c);
            }
            if (list.Count == 0 && gridCht.CurrentRow != null && gridCht.CurrentRow.Tag is ChtCode) list.Add((ChtCode)gridCht.CurrentRow.Tag);
            return list;
        }

        private int ChtSelectedIndex()
        {
            if (gridCht == null || gridCht.CurrentRow == null) return -1;
            ChtCode c = gridCht.CurrentRow.Tag as ChtCode;
            return c == null ? -1 : chtItems.IndexOf(c);
        }

        private void ChtSelect(int i)
        {
            if (i < 0 || i >= chtItems.Count) return;
            ChtCode want = chtItems[i];
            if (!ChtInFilter(want)) { chtGameFilter = ChtGameOf(want); chtFolderFilter = ChtFolderOf(want).Length > 0 ? ChtFolderOf(want) : null; ChtRefresh(); }   // jump to its folder
            foreach (DataGridViewRow r in gridCht.Rows)
            {
                if (r.Tag != want) continue;
                try
                {
                    gridCht.ClearSelection();
                    r.Selected = true;
                    gridCht.CurrentCell = r.Cells["Name"];
                }
                catch (InvalidOperationException) { }
                break;
            }
            ChtShowSelected();
        }

        // ------------------------------------------------------------------ folders (v18.10)

        private void ChtLoadFolders()
        {
            chtFolders.Clear();
            try
            {
                if (File.Exists(ChtFoldersPath))
                {
                    var l = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ChtFoldersPath));
                    if (l != null) chtFolders.AddRange(l.Where(delegate (string f) { return !string.IsNullOrWhiteSpace(f); }).Select(delegate (string f) { return f.Trim(); }));
                }
            }
            catch (Exception ex) { DebugWrite("CHEATS FOLDERS LOAD", ex.ToString()); }
        }

        private void ChtSaveFolders()
        {
            // keep every folder (also empty ones) so a new folder stays until you delete it
            foreach (string f in ChtAllFolders()) if (!chtFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) chtFolders.Add(f);
            AtSaveJson(ChtFoldersPath, chtFolders);
        }

        private string ChtSelectedFolder()
        {
            if (treeCht == null || treeCht.SelectedNode == null) return null;
            ChtNode t = treeCht.SelectedNode.Tag as ChtNode;
            return t == null || t.All || string.IsNullOrEmpty(t.Folder) ? null : t.Folder;
        }

        private string ChtAskNewFolder()
        {
            string name = PromptForText("New folder", "Name of the new folder:", "");
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            if (!chtFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) chtFolders.Add(name);
            ChtSaveFolders();
            return name;
        }

        private void ChtNewFolder()
        {
            string name = ChtAskNewFolder();
            if (name == null) return;
            chtFolderFilter = name;
            if (chtGameFilter == null) chtGameFilter = "";
            ChtRefresh();
            Log("Cheats: folder '" + name + "' made. Drag cheats onto it, or use Move to Folder.");
        }

        private void ChtRenameFolder()
        {
            string old = ChtSelectedFolder();
            if (old == null) { Log("Cheats: select a folder on the left first."); return; }
            string name = PromptForText("Rename folder", "New name for '" + old + "':", old);
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == old) return;
            name = name.Trim();
            foreach (ChtCode c in chtItems) if (string.Equals(ChtFolderOf(c), old, StringComparison.OrdinalIgnoreCase)) c.Group = name;
            chtFolders.RemoveAll(delegate (string f) { return string.Equals(f, old, StringComparison.OrdinalIgnoreCase); });
            if (!chtFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) chtFolders.Add(name);
            chtFolderFilter = name;
            ChtSave(); ChtSaveFolders(); ChtRefresh();
            Log("Cheats: folder '" + old + "' renamed to '" + name + "'.");
        }

        private void ChtDeleteFolder()
        {
            string f = ChtSelectedFolder();
            if (f == null) { Log("Cheats: select a folder on the left first."); return; }
            int n = chtItems.Count(delegate (ChtCode c) { return string.Equals(ChtFolderOf(c), f, StringComparison.OrdinalIgnoreCase); });
            if (MessageBox.Show(this, "Delete the folder '" + f + "'?" + (n > 0 ? "\r\n\r\nIts " + n + " cheat(s) are kept and go to (No folder)." : ""), "Cheats", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            foreach (ChtCode c in chtItems) if (string.Equals(ChtFolderOf(c), f, StringComparison.OrdinalIgnoreCase)) c.Group = "";
            chtFolders.RemoveAll(delegate (string x) { return string.Equals(x, f, StringComparison.OrdinalIgnoreCase); });
            chtFolderFilter = null; chtGameFilter = null;
            ChtSave(); AtSaveJson(ChtFoldersPath, chtFolders); ChtRefresh();
            Log("Cheats: folder '" + f + "' deleted" + (n > 0 ? ", " + n + " cheat(s) moved to (No folder)." : "."));
        }

        private void ChtMoveTo(List<ChtCode> codes, string folder)
        {
            if (codes == null || codes.Count == 0) return;
            folder = (folder ?? "").Trim();
            foreach (ChtCode c in codes) c.Group = folder;
            ChtSave(); ChtSaveFolders(); ChtRefresh();
            Log("Cheats: moved " + codes.Count + " cheat(s) to " + (folder.Length > 0 ? "'" + folder + "'" : "(No folder)") + ".");
        }

        private void ChtFillMoveItems(ToolStripItemCollection items)
        {
            foreach (string f in ChtAllFolders())
            {
                string folder = f;
                items.Add("📁 " + f, null, delegate { ChtMoveTo(ChtSelectedCodes(), folder); });
            }
            items.Add("(No folder)", null, delegate { ChtMoveTo(ChtSelectedCodes(), ""); });
            items.Add(new ToolStripSeparator());
            items.Add("New folder...", null, delegate
            {
                var codes = ChtSelectedCodes();
                string name = ChtAskNewFolder();
                if (name != null) ChtMoveTo(codes, name);
            });
        }

        private void ChtMoveMenu()
        {
            if (ChtSelectedCodes().Count == 0) { Log("Cheats: select one or more cheats first."); return; }
            var menu = new ContextMenuStrip();
            ChtFillMoveItems(menu.Items);
            menu.Show(Cursor.Position);
        }

        private void ChtShowSelected()
        {
            int i = ChtSelectedIndex();
            chtEditing = i;
            ChtCode c = i >= 0 ? chtItems[i] : null;
            txtChtName.Text = c != null ? c.Name : "";
            txtChtGroup.Text = c != null ? c.Group : "";
            txtChtNote.Text = c != null ? c.Note : "";
            cmbChtMode.SelectedItem = c != null && c.Mode == "Once" ? "Once" : "Keep";
            txtChtLines.Text = c != null ? ChtNice(c.Lines) : "";
            txtChtOff.Text = c != null ? ChtNice(c.OffLines) : "";
        }

        private static string ChtNice(string lines)
        {
            return (lines ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        // ------------------------------------------------------------------ editing

        private void ChtNew()
        {
            chtItems.Add(new ChtCode { Name = "New cheat", Mode = "Keep", Group = chtFolderFilter ?? "", Game = chtGameFilter ?? ChtCurrentGame() });
            ChtSave(); ChtRefresh(); ChtSelect(chtItems.Count - 1);
            Log("Cheats: new cheat added. Type its lines (ADDRESS VALUE) and click Save.");
            ChtOpenEditor();
        }

        // v18.9: opens the edit window for the selected cheat
        private void ChtOpenEditor()
        {
            if (chtEditForm == null) return;
            int i = ChtSelectedIndex();
            if (i < 0) { Log("Cheats: select a cheat first (or click New Cheat)."); return; }
            txtChtGroup.Items.Clear();
            foreach (string f in ChtAllFolders()) txtChtGroup.Items.Add(f);
            ChtShowSelected();
            chtEditForm.Text = "Edit cheat - " + chtItems[i].Name;
            try { ApplyThemeToControlTree(chtEditForm); } catch (Exception ex) { DebugWrite("CHEATS EDIT THEME", ex.ToString()); }
            if (chtEditForm.Visible) { chtEditForm.Activate(); return; }
            chtEditForm.ActiveControl = txtChtName;
            chtEditForm.ShowDialog(this);   // stays on top of MIYABI until you Save or Close
        }

        // v18.9: other tabs ("Add to Cheats") put a single code in as a one-line cheat (replaces the old My Codes tab)
        private void ChtAddCode(string address, string value, string type, string mode, string name)
        {
            string line;
            uint raw;
            if (!string.IsNullOrWhiteSpace(value) && McParse(value.Trim(), string.IsNullOrEmpty(type) ? "Hex" : type, out raw))
                line = address + " " + raw.ToString("X8", CultureInfo.InvariantCulture);
            else
                line = "// " + address + " VALUE   <- type the value here and remove the //";
            chtItems.Add(new ChtCode { Name = string.IsNullOrWhiteSpace(name) ? address : name, Mode = mode == "Once" ? "Once" : "Keep", Lines = line });
        }

        private void ChtAddCodesDone(int count, string from)
        {
            ChtSave(); ChtRefresh();
            if (count > 0) ChtSelect(chtItems.Count - 1);
            Log(from + ": added " + count + " code(s) to Cheats. Double-click one there to edit it, tick On and 'Cheats active' to use it.");
        }

        private void ChtDuplicate()
        {
            int i = ChtSelectedIndex(); if (i < 0) return;
            ChtCode s = chtItems[i];
            chtItems.Insert(i + 1, new ChtCode { Name = s.Name + " (copy)", Group = s.Group, Mode = s.Mode, Lines = s.Lines, OffLines = s.OffLines, Note = s.Note });
            ChtSave(); ChtRefresh(); ChtSelect(i + 1);
        }

        private void ChtRemove()
        {
            foreach (ChtCode c in ChtSelectedCodes()) { chtWasOn.Remove(c); chtItems.Remove(c); }
            ChtSave(); ChtRefresh(); ChtShowSelected();
        }

        private void ChtMove(int dir)
        {
            int i = ChtSelectedIndex();
            if (i < 0) return;
            int j = i + dir;
            while (j >= 0 && j < chtItems.Count && !ChtInFilter(chtItems[j])) j += dir;   // swap with the next cheat you can see
            if (j < 0 || j >= chtItems.Count) return;
            ChtCode c = chtItems[i]; chtItems[i] = chtItems[j]; chtItems[j] = c;
            ChtSave(); ChtRefreshGrid(); ChtSelect(j);
        }

        private void ChtSaveEditor()
        {
            int i = chtEditing;
            if (i < 0 || i >= chtItems.Count) { chtItems.Add(new ChtCode()); i = chtItems.Count - 1; }
            string bad = ChtCheck(txtChtLines.Text) ?? ChtCheck(txtChtOff.Text);
            if (bad != null) { Log("Cheats: not saved, this line is not valid: " + bad); MessageBox.Show(this, "This line is not valid:\r\n\r\n" + bad + "\r\n\r\nUse: ADDRESS VALUE  (for example 093C17D8 48074435)", "Cheats", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            ChtCode c = chtItems[i];
            c.Name = txtChtName.Text.Trim().Length > 0 ? txtChtName.Text.Trim() : "Cheat";
            c.Group = txtChtGroup.Text.Trim();
            c.Note = txtChtNote.Text.Trim();
            c.Mode = Convert.ToString(cmbChtMode.SelectedItem) == "Once" ? "Once" : "Keep";
            c.Lines = txtChtLines.Text.Trim();
            c.OffLines = txtChtOff.Text.Trim();
            chtOnceDone.Remove(c);
            ChtSave(); ChtSaveFolders(); ChtRefresh(); ChtSelect(i);
            Log("Cheats: saved '" + c.Name + "' (" + ChtParse(c.Lines).Count + " lines" + (ChtParse(c.OffLines).Count > 0 ? ", " + ChtParse(c.OffLines).Count + " normal lines" : ", normal values will be read before the first write") + ").");
            if (chtEditForm != null && chtEditForm.Visible) chtEditForm.Hide();
        }

        // ------------------------------------------------------------------ parsing

        // Returns the first bad line, or null when every line is fine.
        private static string ChtCheck(string text)
        {
            foreach (string raw in (text ?? "").Replace("\r", "").Split('\n'))
            {
                string l = raw.Trim();
                if (l.Length == 0 || l.StartsWith("#", StringComparison.Ordinal) || l.StartsWith("//", StringComparison.Ordinal)) continue;
                ChtLine x;
                if (!ChtParseLine(l, out x)) return l;
            }
            return null;
        }

        private static List<ChtLine> ChtParse(string text)
        {
            var list = new List<ChtLine>();
            foreach (string raw in (text ?? "").Replace("\r", "").Split('\n'))
            {
                ChtLine x;
                if (ChtParseLine(raw.Trim(), out x)) list.Add(x);
            }
            return list;
        }

        // "ADDRESS VALUE", "ADDRESS = VALUE", "ADDRESS:VALUE". Address = 8 hex or pointer [A]+B. Value = hex, 1.5f, or #123.
        private static bool ChtParseLine(string l, out ChtLine line)
        {
            line = null;
            if (string.IsNullOrEmpty(l) || l.StartsWith("//", StringComparison.Ordinal) || l.StartsWith("#", StringComparison.Ordinal)) return false;
            int cmt = l.IndexOf("//", StringComparison.Ordinal);
            if (cmt > 0) l = l.Substring(0, cmt).Trim();
            l = l.Replace("=", " ").Replace("\t", " ");
            string[] parts = l.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;
            string a = parts[0].Trim();
            if (a.EndsWith(":", StringComparison.Ordinal)) a = a.Substring(0, a.Length - 1);
            string addr;
            if (IsEightHex(a)) addr = CleanHex(a);
            else
            {
                uint pb; List<long> po;
                if (!PtrTryParse(a, out pb, out po)) return false;
                addr = PtrFormat(pb, po);
            }
            string v = parts[1].Trim();
            uint value;
            if (v.EndsWith("f", StringComparison.OrdinalIgnoreCase) && v.Contains(".") && v.Length > 2)
            {
                float f;
                if (!float.TryParse(v.Substring(0, v.Length - 1).Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) return false;
                value = ParseHexUInt(FloatToHex(f));
            }
            else if (v.StartsWith("#", StringComparison.Ordinal))
            {
                long n;
                if (!long.TryParse(v.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return false;
                value = unchecked((uint)n);
            }
            else
            {
                string h = CleanHex(v);
                if (!IsHexString(h) || h.Length > 8) return false;
                value = ParseHexUInt(h.PadLeft(8, '0'));
            }
            line = new ChtLine { AddressText = addr, Value = value };
            return true;
        }

        private async Task<uint?> ChtResolveAsync(string addressText)
        {
            if (IsEightHex(addressText)) return ParseHexUInt(addressText);
            uint? r = await PtrResolveTextAsync(addressText);
            if (r.HasValue && (r.Value & 3) == 0) return r;
            return null;
        }

        // v18.11: resolve many lines at once. Simple pointers [A]+B are read together in one go
        // (big cheats with hundreds of pointer lines went from minutes to seconds).
        private async Task<List<uint?>> ChtResolveManyAsync(List<string> texts)
        {
            var result = new List<uint?>(new uint?[texts.Count]);
            var simple = new Dictionary<int, KeyValuePair<uint, long>>();
            for (int i = 0; i < texts.Count; i++)
            {
                string t = texts[i];
                if (IsEightHex(t)) { result[i] = ParseHexUInt(t); continue; }
                uint b; List<long> offs;
                if (PtrTryParse(t, out b, out offs) && offs.Count == 1) { simple[i] = new KeyValuePair<uint, long>(b, offs[0]); continue; }
                result[i] = await ChtResolveAsync(t);
            }
            if (simple.Count > 0)
            {
                Dictionary<uint, uint> bases = await CodeReadWordsAsync(simple.Values.Select(delegate (KeyValuePair<uint, long> p) { return p.Key; }));
                foreach (var kv in simple)
                {
                    uint v;
                    if ((kv.Value.Key & 3) != 0 || !bases.TryGetValue(kv.Value.Key, out v) || v < AtDataMin || v >= AtDataMax) { result[kv.Key] = null; continue; }
                    uint a = unchecked((uint)((long)v + kv.Value.Value));
                    result[kv.Key] = (a & 3) == 0 ? (uint?)a : null;
                }
            }
            return result;
        }

        // v18.11: keep the normal values of many addresses in one read (instead of one read per line).
        private async Task ChtCaptureOriginalsAsync(IEnumerable<uint> addresses, Dictionary<uint, uint> known)
        {
            var need = new List<uint>();
            foreach (uint a in addresses.Distinct())
            {
                string hex;
                string key = a.ToString("X8", CultureInfo.InvariantCulture);
                if (originalValuesByAddress.TryGetValue(key, out hex) && IsEightHex(hex)) continue;
                need.Add(a);
            }
            if (need.Count < 2) return;   // one address: the normal way below is fine
            Dictionary<uint, uint> now = known;
            if (now == null || need.Any(delegate (uint a) { return !now.ContainsKey(a); })) now = await CodeReadWordsAsync(need);
            int n = 0;
            foreach (uint a in need)
            {
                uint v;
                if (!now.TryGetValue(a, out v)) continue;
                originalValuesByAddress[a.ToString("X8", CultureInfo.InvariantCulture)] = v.ToString("X8", CultureInfo.InvariantCulture);
                n++;
            }
            if (n > 0) Log("Cheats: kept the normal values of " + n + " addresses.");
        }

        // v20.7: current values straight from the Wii U. The Code tab keeps a dump of the ORIGINAL code, so
        // CodeReadWordsAsync returns old values for code addresses: a cheat's normal (OFF) line looked "already
        // written" and was skipped. Code addresses are read live one by one, data addresses in chunks.
        private async Task<Dictionary<uint, uint>> ChtReadLiveWordsAsync(IEnumerable<uint> addresses)
        {
            var list = addresses.Select(delegate (uint a) { return a & ~3u; }).Distinct().ToList();
            var code = list.Where(delegate (uint a) { return CodeWordAt(a).HasValue; }).ToList();
            var data = list.Where(delegate (uint a) { return !CodeWordAt(a).HasValue; }).ToList();
            Dictionary<uint, uint> result = data.Count > 0 ? await CodeReadWordsAsync(data) : new Dictionary<uint, uint>();
            foreach (uint a in code)
            {
                try { result[a] = await AtRead32Async(a); } catch (Exception) { }   // unknown = always write
            }
            return result;
        }

        // ------------------------------------------------------------------ writing

        private async Task<int> ChtWriteLinesAsync(List<ChtLine> lines, bool onlyIfDifferent)
        {
            var where = new List<KeyValuePair<uint, uint>>();
            List<uint?> resolved = await ChtResolveManyAsync(lines.Select(delegate (ChtLine x) { return x.AddressText; }).ToList());
            for (int i = 0; i < lines.Count; i++)
            {
                uint? a = resolved[i];
                if (!a.HasValue) return -1;   // a pointer isn't valid right now: write nothing (half a cheat can crash)
                where.Add(new KeyValuePair<uint, uint>(a.Value, lines[i].Value));
            }
            Dictionary<uint, uint> now = onlyIfDifferent ? await ChtReadLiveWordsAsync(where.Select(delegate (KeyValuePair<uint, uint> p) { return p.Key; })) : null;
            await ChtCaptureOriginalsAsync(where.Select(delegate (KeyValuePair<uint, uint> p) { return p.Key; }), null);   // v20.7: originals from the code dump (true originals), not the live values
            int written = 0;
            foreach (var p in where)
            {
                uint cur;
                if (now != null && now.TryGetValue(p.Key, out cur) && cur == p.Value) continue;
                try { await AtCaptureOriginalAsync(p.Key); } catch (Exception) { }
                // v20.6: write, read back, try again. If a line still did not land, STOP here so the
                // lines after it (usually the hook that jumps into a cave) are never written onto a broken cave.
                bool ok = false;
                for (int attempt = 1; attempt <= 4 && !ok; attempt++)
                {
                    try
                    {
                        await AtWrite32Async(p.Key, p.Value);
                        uint back = await AtRead32Async(p.Key);
                        ok = back == p.Value;
                    }
                    catch (Exception) { ok = false; }
                    if (!ok && attempt < 4) await Task.Delay(60);
                }
                if (!ok)
                {
                    Log("Cheats: WRITE CHECK FAILED at " + p.Key.ToString("X8", CultureInfo.InvariantCulture) + " (wanted " + p.Value.ToString("X8", CultureInfo.InvariantCulture) + "). Stopped this cheat here, the lines after it were NOT written. It will try again.");
                    return -2;
                }
                if (now != null) now[p.Key] = p.Value;   // v20.7: same address twice in one cheat compares with the new value
                written++;
            }
            return written;
        }

        // Before the first write of a cheat without normal lines, read and keep the real values.
        private async Task ChtEnsureNormalAsync(ChtCode c)
        {
            if (ChtParse(c.OffLines).Count > 0) return;
            var lines = ChtParse(c.Lines);
            if (lines.Count == 0) return;
            var resolved = new List<KeyValuePair<string, uint>>();
            List<uint?> many = await ChtResolveManyAsync(lines.Select(delegate (ChtLine x) { return x.AddressText; }).ToList());
            for (int i = 0; i < lines.Count; i++)
            {
                uint? a = many[i];
                if (!a.HasValue) return;
                resolved.Add(new KeyValuePair<string, uint>(lines[i].AddressText, a.Value));
            }
            Dictionary<uint, uint> now = await CodeReadWordsAsync(resolved.Select(delegate (KeyValuePair<string, uint> p) { return p.Value; }));
            var sb = new StringBuilder();
            foreach (var p in resolved)
            {
                uint v;
                if (!now.TryGetValue(p.Value, out v)) return;
                sb.Append(p.Key).Append(' ').Append(v.ToString("X8", CultureInfo.InvariantCulture)).Append("\r\n");
            }
            c.OffLines = sb.ToString().Trim();
            ChtSave();
            if (chtEditing >= 0 && chtEditing < chtItems.Count && chtItems[chtEditing] == c) txtChtOff.Text = ChtNice(c.OffLines);
            Log("Cheats: read the normal values of '" + c.Name + "' before writing it.");
        }

        private async Task ChtTickAsync()
        {
            if (chtBusy || !memoryConnected) return;
            chtBusy = true;
            try
            {
                // 1) cheats that were switched off: write their normal values, bottom line first
                int turnedOff = 0;
                foreach (ChtCode c in chtTurnOff.ToList())
                {
                    var off = ChtParse(c.OffLines);
                    off.Reverse();
                    int offResult = off.Count > 0 ? await ChtWriteLinesAsync(off, true) : 0;
                    if (offResult == -2) continue;   // v20.6: a normal line did not land, try again next round
                    if (off.Count > 0 && offResult >= 0) turnedOff++;
                    chtTurnOff.Remove(c);
                    chtWasOn.Remove(c);
                    chtOnceDone.Remove(c);
                }

                // 2) cheats that are on
                int applied = 0, broken = 0, failedWrite = 0;
                string curGame = ChtCurrentGame();
                int otherGame = 0;
                foreach (ChtCode c in chtItems.Where(delegate (ChtCode x) { return x.Enabled; }).ToList())
                {
                    // v19.9: never write a cheat into a different game
                    if (ChtGameOf(c).Length > 0 && curGame.Length > 0 && !string.Equals(ChtGameOf(c), curGame, StringComparison.OrdinalIgnoreCase)) { otherGame++; continue; }
                    if (c.Mode == "Once" && chtOnceDone.Contains(c)) { applied++; continue; }
                    var lines = ChtParse(c.Lines);
                    if (lines.Count == 0) continue;
                    if (!chtWasOn.Contains(c)) await ChtEnsureNormalAsync(c);
                    int r = await ChtWriteLinesAsync(lines, true);
                    if (r == -2) { failedWrite++; continue; }
                    if (r < 0) { broken++; continue; }
                    chtWasOn.Add(c);
                    if (c.Mode == "Once") chtOnceDone.Add(c);
                    applied++;
                }
                lblChtStatus.Text = "Active: " + applied + " cheat(s) on" + (turnedOff > 0 ? ", " + turnedOff + " switched back to normal" : "") + (broken > 0 ? ", " + broken + " waiting (pointer not valid right now)" : "") + (failedWrite > 0 ? ", " + failedWrite + " write check failed (trying again)" : "") + (otherGame > 0 ? ", " + otherGame + " skipped (other game)" : "") + ".";
            }
            catch (InvalidOperationException ex) when (ex.Message.IndexOf("display rows", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                DebugWrite("CHEATS DISPLAY", ex.ToString());
            }
            catch (Exception ex)
            {
                chkChtActive.Checked = false;
                lblChtStatus.Text = "Stopped: " + ex.Message;
                Log("Cheats: stopped (" + ex.Message + ").");
            }
            finally { chtBusy = false; }
        }

        private async Task ChtReadNormalAsync()
        {
            if (!memoryConnected) { Log("Cheats: NOT CONNECTED - connect to the Wii U first."); return; }
            var lines = ChtParse(txtChtLines.Text);
            if (lines.Count == 0) { Log("Cheats: type the ON lines first."); return; }
            var sb = new StringBuilder();
            foreach (ChtLine l in lines)
            {
                uint? a = await ChtResolveAsync(l.AddressText);
                if (!a.HasValue) { Log("Cheats: pointer " + l.AddressText + " is not valid right now."); return; }
                Dictionary<uint, uint> now = await CodeReadWordsAsync(new[] { a.Value });
                uint v;
                if (!now.TryGetValue(a.Value, out v)) { Log("Cheats: could not read " + l.AddressText + "."); return; }
                sb.Append(l.AddressText).Append(' ').Append(v.ToString("X8", CultureInfo.InvariantCulture)).Append("\r\n");
            }
            txtChtOff.Text = sb.ToString().Trim();
            Log("Cheats: read " + lines.Count + " normal values. Click Save to keep them. (Only correct if the cheat is OFF in the game right now.)");
        }

        private async Task ChtWriteEditorAsync(bool on)
        {
            if (!memoryConnected) { Log("Cheats: NOT CONNECTED - connect to the Wii U first."); return; }
            var lines = ChtParse(on ? txtChtLines.Text : txtChtOff.Text);
            if (!on) lines.Reverse();
            if (lines.Count == 0) { Log("Cheats: no valid lines to write."); return; }
            try
            {
                int n = await ChtWriteLinesAsync(lines, false);
                Log(n == -2 ? "Cheats: a line did not write (see above), stopped there." : n < 0 ? "Cheats: a pointer is not valid right now, nothing written." : "Cheats: wrote " + n + " line(s) (" + (on ? "ON" : "normal") + ").");
            }
            catch (Exception ex) { Log("Cheats: write failed: " + ex.Message); }
        }

        private async Task ChtAllOffAsync()
        {
            var on = chtItems.Where(delegate (ChtCode c) { return c.Enabled || chtWasOn.Contains(c); }).ToList();
            foreach (ChtCode c in chtItems) c.Enabled = false;
            ChtSave(); ChtRefresh();
            if (!memoryConnected) { Log("Cheats: all unticked (not connected, nothing written)."); return; }
            int n = 0;
            foreach (ChtCode c in on)
            {
                var off = ChtParse(c.OffLines);
                off.Reverse();
                try { if (off.Count > 0 && await ChtWriteLinesAsync(off, true) >= 0) n++; }
                catch (Exception ex) { Log("Cheats: could not switch off '" + c.Name + "': " + ex.Message); }
            }
            chtWasOn.Clear(); chtTurnOff.Clear(); chtOnceDone.Clear();
            Log("Cheats: all off, " + n + " cheat(s) put back to normal.");
        }

        // Called by Restore All (F12).
        private void ChtStopEngine(string reason)
        {
            if (chkChtActive != null && chkChtActive.Checked)
            {
                chkChtActive.Checked = false;
                Log("Cheats: stopped (" + reason + ").");
            }
        }

        // ------------------------------------------------------------------ import / export

        private void ChtExport()
        {
            using (var d = new SaveFileDialog { Filter = "MIYABI cheats (*.json)|*.json", FileName = "Cheats_" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(d.FileName, JsonSerializer.Serialize(chtItems, new JsonSerializerOptions { WriteIndented = true }));
                Log("Cheats: exported " + chtItems.Count + " cheats to " + d.FileName);
            }
        }

        private void ChtImport()
        {
            using (var d = new OpenFileDialog { Filter = "MIYABI cheats or codes (*.json)|*.json|All files (*.*)|*.*", Multiselect = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                ChtImportFiles(d.FileNames, null);
            }
        }

        // v20.9: import one or more files (Import button with several files picked, or files dragged onto the tab).
        // target = folder node they were dropped on (null = the game/folder selected on the left, or the connected game).
        private void ChtImportFiles(IEnumerable<string> files, ChtNode target)
        {
            int total = 0, fileCount = 0;
            string importGame = target != null && !target.All ? GiNormalize(target.Game) : (chtGameFilter ?? ChtCurrentGame());
            foreach (string f in files)
            {
                if (!File.Exists(f)) continue;
                var added = new List<ChtCode>();
                try
                {
                    string text = File.ReadAllText(f);
                    using (JsonDocument doc = JsonDocument.Parse(text))
                    {
                        if (doc.RootElement.ValueKind != JsonValueKind.Array) { Log("Cheats: " + Path.GetFileName(f) + " is not a list of cheats, skipped."); continue; }
                        bool isCheats = doc.RootElement.EnumerateArray().Any(delegate (JsonElement e) { JsonElement x; return e.ValueKind == JsonValueKind.Object && e.TryGetProperty("Lines", out x); });
                        if (isCheats)
                        {
                            var l = JsonSerializer.Deserialize<List<ChtCode>>(text);
                            if (l != null) added.AddRange(l);
                        }
                        else
                        {
                            // My Codes file: codes with the same Group become one cheat, codes without a group stay single.
                            var mc = JsonSerializer.Deserialize<List<McItem>>(text) ?? new List<McItem>();
                            added.AddRange(ChtFromMyCodes(mc));
                        }
                    }
                }
                catch (Exception ex) { Log("Cheats: could not read " + Path.GetFileName(f) + " (" + ex.Message + "), skipped."); continue; }
                foreach (ChtCode c in added)
                {
                    c.Enabled = false;
                    if (ChtGameOf(c).Length == 0) c.Game = importGame;   // v19.9
                    if (target != null && !target.All && !string.IsNullOrEmpty(target.Folder)) c.Group = target.Folder;
                }
                chtItems.AddRange(added);
                total += added.Count;
                fileCount++;
                Log("Cheats: " + Path.GetFileName(f) + " -> " + added.Count + " cheats.");
            }
            if (fileCount == 0) return;
            ChtSave(); ChtSaveFolders(); ChtRefresh();
            Log("Cheats: imported " + total + " cheats from " + fileCount + " file(s) into " + ChtGameLabel(GiNormalize(importGame)) + (target != null && !string.IsNullOrEmpty(target.Folder) ? " > " + target.Folder : "") + " (all off until you tick them).");
        }

        private static string[] ChtDroppedFiles(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
            var f = e.Data.GetData(DataFormats.FileDrop) as string[];
            return f != null && f.Length > 0 ? f : null;
        }
    }
}
