using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Mambo
{
    // Round 5 - notes extras, settings switches for rounds 2-5, game profiles, keyboard shortcuts,
    // window memory, hover info, pop-out tabs and help.
    public sealed partial class Form1
    {
        // ------------------------------------------------------------------ notes extras

        private void CfAddNotesExtras(FlowLayoutPanel notesBar)
        {
            notesBar.Controls.Add(NewLabel("Tags:"));
            txtAtNoteTags = new TextBox { Width = 110 };
            Tip(txtAtNoteTags, "Words to group notes, e.g. camera, kart, item, 200cc.");
            notesBar.Controls.Add(txtAtNoteTags);
            AddButton(notesBar, "Attach File...", 100, CfAttachToSelectedNote, "Attaches a screenshot or video to the selected note (copied into the MIYABI folder).");
            notesBar.Controls.Add(NewLabel("Search:"));
            txtAtNoteFilter = new TextBox { Width = 120 };
            Tip(txtAtNoteFilter, "Shows only notes containing this text (address, note, tags, function or name).");
            txtAtNoteFilter.TextChanged += delegate { AtRefreshNotes(); };
            notesBar.Controls.Add(txtAtNoteFilter);
        }

        private void CfAttachToSelectedNote()
        {
            if (gridAtNotes.CurrentRow == null || !(gridAtNotes.CurrentRow.Tag is int)) { Log("Notes: select a note first."); return; }
            int i = (int)gridAtNotes.CurrentRow.Tag;
            using (var d = new OpenFileDialog { Filter = "Pictures and videos|*.png;*.jpg;*.jpeg;*.gif;*.mp4;*.mov;*.avi;*.mkv|All files (*.*)|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string folder = Path.Combine(AtDataDir, "Attachments");
                Directory.CreateDirectory(folder);
                string name = atNotes[i].Address + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + Path.GetExtension(d.FileName);
                File.Copy(d.FileName, Path.Combine(folder, name), true);
                atNotes[i].Attachment = name;
                AtSaveNotes();
                AtRefreshNotes();
                Log("Notes: attached " + Path.GetFileName(d.FileName) + ". Double-click the Attachment cell to open it.");
            }
        }

        private void CfOpenAttachment(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            string path = Path.Combine(AtDataDir, "Attachments", name);
            if (!File.Exists(path)) { Log("Notes: attachment not found: " + path); return; }
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }

        // First code function that reads the address (when Load Code was done), for notes.
        private string CfFunctionUsing(uint address)
        {
            if (codeData == null || !codeIndexReady || CodeUseCount(address) == 0) return "";
            List<CodeRef> refs = CodeFindRefs(address);
            if (refs.Count == 0) return "";
            int functions = refs.Select(delegate (CodeRef r) { return r.Function; }).Distinct().Count();
            return CodeFunctionText(refs[0].Function) + (functions > 1 ? " +" + (functions - 1) + " more" : "");
        }

        // Result of earlier tests for the Nearby Memory "Tested" column.
        private string AtTestedText(string address)
        {
            for (int i = atNotes.Count - 1; i >= 0; i--)
            {
                AtNote n = atNotes[i];
                if (n.Address != address) continue;
                string note = n.Note ?? "";
                if (note.StartsWith("Works", StringComparison.OrdinalIgnoreCase)) return "✓ " + note;
                if (note.IndexOf("no effect", StringComparison.OrdinalIgnoreCase) >= 0) return "✗ no effect";
                return "note: " + (note.Length > 40 ? note.Substring(0, 40) + "..." : note);
            }
            foreach (AtQueueItem q in atQueue)
                if (q.Address == address) return q.Status.Length > 0 ? q.Status : "in queue";
            return "";
        }

        // ------------------------------------------------------------------ settings for rounds 2-5

        private void CfAddExtraSettings(FlowLayoutPanel stack)
        {
            Func<string, string, bool, Action<bool>, CheckBox> add = delegate (string text, string tip, bool value, Action<bool> set)
            {
                var c = new CheckBox { Text = text, Checked = value, AutoSize = true, Margin = new Padding(3, 4, 3, 4) };
                Tip(c, tip);
                c.CheckedChanged += delegate { set(c.Checked); AtSaveSettings(); };
                stack.Controls.Add(c);
                return c;
            };

            stack.Controls.Add(new Label { Text = "Live values, finding and codes", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 10, 3, 2) });
            add("Show the Watch tab", "Live values, graph, freezes and alerts (inside the Address Tester).", atSettings.ShowWatchTab, delegate (bool v) { atSettings.ShowWatchTab = v; CfApplyTabVisibility(); });
            add("Show the Finder tab", "Searches, compare A/B, tables, text and value names.", atSettings.ShowFinderTab, delegate (bool v) { atSettings.ShowFinderTab = v; CfApplyTabVisibility(); });
            add("Live checkbox in Nearby Memory", "Shows the Live option that lights up changing values.", atSettings.LiveNearby, delegate (bool v) { atSettings.LiveNearby = v; if (chkAtNearbyLive != null) { chkAtNearbyLive.Visible = v; if (!v) chkAtNearbyLive.Checked = false; } });
            add("Colours in the Code tab disassembly", "Loads blue, stores red, calls purple, returns orange, float math green.", atSettings.CodeColors, delegate (bool v) { atSettings.CodeColors = v; });

            stack.Controls.Add(new Label { Text = "Comfort", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 10, 3, 2) });
            add("Keyboard shortcuts (F1 help, F5 Read, F6 Write Once, F7 Blink, F8 Stop + Restore, F9 Run Value, F10 Works, F11 Nothing)",
                "Work anywhere in MIYABI. F12 (Restore All) has its own switch above.", atSettings.Shortcuts, delegate (bool v) { atSettings.Shortcuts = v; });
            add("Address boxes suggest recent addresses", "Start typing an address and recent ones are offered.", atSettings.AutoComplete, delegate (bool v) { atSettings.AutoComplete = v; AwApplyAutoComplete(); });
            add("Drag addresses from tables into address boxes", "Drag a row onto any address box to fill it in.", atSettings.DragDrop, delegate (bool v) { atSettings.DragDrop = v; });
            add("Hover info on hex values (float, whole number, text, name)", "Hold the mouse over an 8-digit hex value in any table.", atSettings.HoverInfo, delegate (bool v) { atSettings.HoverInfo = v; });
            add("Remember window size and the last open tab", "MIYABI opens the way you left it.", atSettings.RememberWindow, delegate (bool v) { atSettings.RememberWindow = v; });

            stack.Controls.Add(new Label { Text = "Game profile (separate notes, names, codes, queue and watch list per game)", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 10, 3, 2) });
            var prof = new FlowLayoutPanel { AutoSize = true };
            var cmb = new ComboBox { Width = 200, Text = atSettings.Profile };
            cmb.Items.Add("Default");
            string profiles = Path.Combine(AtDir, "Profiles");
            if (Directory.Exists(profiles)) foreach (string d in Directory.GetDirectories(profiles)) cmb.Items.Add(Path.GetFileName(d));
            prof.Controls.Add(cmb);
            AddButton(prof, "Switch Profile", 110, delegate
            {
                string name = cmb.Text.Trim();
                if (name.Length == 0) name = "Default";
                atSettings.Profile = name;
                AtSaveSettings();
                CfReloadProfileData();
                if (!cmb.Items.Contains(name)) cmb.Items.Add(name);
                Log("Profile: now using '" + name + "' (" + AtDataDir + ").");
            }, "Type a new name (e.g. MK8, Splatoon) to start an empty profile, or pick an existing one.");
            AddButton(prof, "Help (F1)", 80, CfShowHelp, "Explains every tab and button.");
            stack.Controls.Add(prof);
        }

        private void CfReloadProfileData()
        {
            AtLoadSavedOriginals();
            AtLoadNotes();
            AtLoadQueue();
            AwLoad();
            CodeLoadLabels();
            FdLoadNames();
            McLoad();
        }

        private void CfSetTabVisible(TabControl tabs, TabPage page, bool visible, int preferredIndex)
        {
            if (tabs == null || page == null) return;
            bool has = tabs.TabPages.Contains(page);
            if (visible && !has) tabs.TabPages.Insert(Math.Min(Math.Max(0, preferredIndex), tabs.TabPages.Count), page);
            else if (!visible && has) tabs.TabPages.Remove(page);
        }

        private void CfApplyTabVisibility()
        {
            CfSetTabVisible(atInnerTabs, pageAw, atSettings.ShowWatchTab, 6);
            CfSetTabVisible(mainTabs, pageFinder, atSettings.ShowFinderTab, 3);
            CfSetTabVisible(mainTabs, pageMc, false, 4);   // v18.9: My Codes tab removed (Cheats does the same)
            if (!atSettings.ShowWatchTab && chkAwLive != null) chkAwLive.Checked = false;
        }

        // ------------------------------------------------------------------ wiring after all tabs exist

        private void CfAfterBuild()
        {
            foreach (TextBox b in new[] { txtAtAddress, txtCodeFind, txtCodeAt, txtAddress })
                if (b != null) AwSetupAddressBox(b);
            foreach (Control c in ControlsRecursive(this))
            {
                var g = c as DataGridView;
                if (g == null) continue;
                AwEnableGridDrag(g);
                CfAddHover(g);
            }

            KeyDown += CfKeyDown;
            Shown += delegate { CfRestoreWindow(); WarmUpAllTabs(this); AttachQuickMenus(this); AfAttachAll(this); };
            FormClosing += delegate { CfSaveWindow(); };
            mainTabs.MouseUp += CfTabsMouseUp;
            CfApplyTabVisibility();
        }

        // ------------------------------------------------------------------ shortcuts

        private async void CfKeyDown(object sender, KeyEventArgs e)
        {
            if (!atSettings.Shortcuts || e.Control || e.Alt) return;
            try
            {
                switch (e.KeyCode)
                {
                    case Keys.F1: e.Handled = true; CfShowHelp(); break;
                    case Keys.F5: e.Handled = true; await RunSafeAsync(AtReadAsync); break;
                    case Keys.F6: e.Handled = true; await RunSafeAsync(AtWriteOnceAsync); break;
                    case Keys.F7: e.Handled = true; await RunSafeAsync(AtBlinkAsync); break;
                    case Keys.F8: e.Handled = true; atKeep = false; atStop = true; break;
                    case Keys.F9: e.Handled = true; AtQueueRunNext(); break;
                    case Keys.F10: e.Handled = true; e.SuppressKeyPress = true; AtQueueResult("Works"); break;
                    case Keys.F11: e.Handled = true; AtQueueResult("No effect"); break;
                }
            }
            catch (Exception ex)
            {
                Log("Shortcut: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ window memory

        private void CfSaveWindow()
        {
            if (!atSettings.RememberWindow) return;
            Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            atSettings.WindowBounds = string.Join(",", b.X, b.Y, b.Width, b.Height, WindowState == FormWindowState.Maximized ? 1 : 0);
            atSettings.LastTab = mainTabs.SelectedTab != null ? mainTabs.SelectedTab.Text : "";
            AtSaveSettings();
        }

        private void CfRestoreWindow()
        {
            if (!atSettings.RememberWindow) return;
            string[] p = (atSettings.WindowBounds ?? "").Split(',');
            int x, y, w, h, max;
            if (p.Length == 5 && int.TryParse(p[0], out x) && int.TryParse(p[1], out y) && int.TryParse(p[2], out w) && int.TryParse(p[3], out h) && int.TryParse(p[4], out max) && w > 300 && h > 200)
            {
                var r = new Rectangle(x, y, w, h);
                if (Screen.AllScreens.Any(delegate (Screen s) { return s.WorkingArea.IntersectsWith(r); }))
                {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = r;
                    if (max == 1) WindowState = FormWindowState.Maximized;
                }
            }
            foreach (TabPage page in mainTabs.TabPages)
                if (page.Text == atSettings.LastTab) { mainTabs.SelectedTab = page; break; }
        }

        // ------------------------------------------------------------------ hover info

        private void CfAddHover(DataGridView grid)
        {
            grid.ShowCellToolTips = true;
            grid.CellMouseEnter += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (!atSettings.HoverInfo || e.RowIndex < 0 || e.ColumnIndex < 0 || e.RowIndex >= grid.Rows.Count) return;
                DataGridViewCell cell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
                string t = CleanHex(Convert.ToString(cell.Value) ?? "");
                if (!IsEightHex(t)) return;
                uint v = ParseHexUInt(t);
                string text = AtAscii(v);
                string name = CodeLabelFor(v);
                cell.ToolTipText = t + "\nFloat: " + AtFmt(UIntToFloat(v)) + "\nWhole number: " + unchecked((int)v).ToString(CultureInfo.InvariantCulture) +
                    (text.Length > 0 ? "\nText: \"" + text + "\"" : "") + (name != null ? "\nName: " + name : "") +
                    (v >= AtDataMin && v < AtDataMax && codeIndexReady ? "\nUsed by code: " + AtSharedText(v) : "");
            };
        }

        // ------------------------------------------------------------------ pop-out tabs

        private void CfTabsMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            for (int i = 0; i < mainTabs.TabCount; i++)
            {
                if (!mainTabs.GetTabRect(i).Contains(e.Location)) continue;
                TabPage page = mainTabs.TabPages[i];
                var menu = new ContextMenuStrip();
                menu.Items.Add("Pop out \"" + page.Text + "\" into its own window", null, delegate { CfPopOut(page); });
                menu.Show(mainTabs, e.Location);
                return;
            }
        }

        private void CfPopOut(TabPage page)
        {
            if (page.Tag as string == "popped") return;
            Control[] controls = page.Controls.Cast<Control>().ToArray();
            var f = new Form { Text = "MIYABI - " + page.Text, Width = Math.Max(900, page.Width + 20), Height = Math.Max(600, page.Height + 40), StartPosition = FormStartPosition.CenterParent };
            f.BackColor = page.BackColor;
            foreach (Control c in controls) f.Controls.Add(c);
            page.Tag = "popped";
            var back = new Button { Text = "Bring \"" + page.Text + "\" back here", Width = 260, Height = 32, Left = 20, Top = 20 };
            back.Click += delegate { f.Close(); };
            page.Controls.Add(back);
            f.FormClosing += delegate
            {
                page.Controls.Remove(back);
                foreach (Control c in controls) page.Controls.Add(c);
                page.Tag = null;
            };
            f.Show(this);
        }

        // ------------------------------------------------------------------ help

        private void CfShowHelp()
        {
            string help = string.Join(Environment.NewLine, new[]
            {
                "MAMBO ADDRESS TOOLS - QUICK HELP",
                "",
                "ADDRESS TESTER",
                "  Read: shows the value and remembers the original. Write Once / Freeze / Blink / Sweep test a value.",
                "  Stop + Restore Original puts it back. Stop + Restore All (F12) puts everything back.",
                "  Nearby Memory: values around the address with guesses, names, 'Used by code' and 'Tested'. Live lights up changes.",
                "  What Else Changed: snapshots before/after your value.  Who Points Here: pointers to the address.",
                "  Files Loaded: needs MamboFileLog.wps; records which files the game opens.",
                "  Test Queue: Run Value, then Works / Nothing / Skip (F9 / F10 / F11). Results go to My Notes.",
                "  History: every change with its time.  Watch: live values, graph, min/max, freeze, alerts.",
                "  My Notes: tags, search, code function, attachments.  Settings: every feature can be switched off.",
                "",
                "CODE TAB",
                "  Load Code once (saved copy afterwards). Who uses address: all code that reads/writes it and how.",
                "  Whole Function: disassembly with values, names, text, jumps and colours; Values In Function; Calls.",
                "  Name It, Bookmark, Back/Forward, Who Calls This, instruction text search, object offset search.",
                "  Patch: NOP / Return / Word and Undo Patches (the plugin may not be allowed to change game code).",
                "",
                "FINDER TAB",
                "  Search a float, a range, a hex/whole number, a number you see on screen, or an unknown value,",
                "  then narrow down with Changed / Unchanged / Increased / Decreased / Equal Again.",
                "  Compare: A (e.g. 150cc) vs B (e.g. 200cc).  Tables: rows of related floats.  Text: readable words.",
                "  Value Names: give whole numbers a meaning (3 = Peach).",
                "",
                "MY CODES TAB",
                "  Codes MIYABI applies while 'Codes active' is on: Keep or Once, conditions, random ranges, delays,",
                "  groups as profiles, export/import, overlay window.",
                "",
                "TIPS",
                "  Right-click a tab name to pop it out into its own window. Drag a row onto an address box.",
                "  Hover over a hex value for float / whole number / text / name.",
                "  Data is saved in Documents\\Mambo (per game profile in Documents\\Mambo\\Profiles)."
            });
            using (var f = new Form { Text = "MIYABI help", Width = 820, Height = 640, StartPosition = FormStartPosition.CenterParent })
            {
                var box = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 10f), Text = help };
                f.Controls.Add(box);
                f.ShowDialog(this);
            }
        }
    }
}
