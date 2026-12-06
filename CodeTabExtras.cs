using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // Round 3 - Code tab extras: your own names (labels), callers and call list, bookmarks,
    // back/forward, instruction patches with undo, text pattern search, object-offset search.
    public sealed partial class Form1
    {
        public sealed class CodeBookmark
        {
            public string Address { get; set; } = "";
            public string Name { get; set; } = "";
        }

        private readonly Dictionary<uint, string> codeLabels = new Dictionary<uint, string>();
        private readonly List<CodeBookmark> codeBookmarks = new List<CodeBookmark>();
        private readonly Dictionary<uint, uint> codePatches = new Dictionary<uint, uint>(); // address -> original word
        private readonly List<uint> codeNav = new List<uint>();
        private int codeNavIndex = -1;
        private DataGridView gridCodeCalls, gridCodeMarks;
        private TabPage pageCodeCalls, pageCodeMarks;
        private TextBox txtCodePattern, txtCodeOffset;

        private string CodeLabelsPath { get { return Path.Combine(AtDataDir, "Labels.json"); } }
        private string CodeBookmarksPath { get { return Path.Combine(AtDataDir, "CodeBookmarks.json"); } }

        // ------------------------------------------------------------------ UI pieces added to the Code tab

        private void CodeBuildExtras(Control page)
        {
            var bar3 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 0, 4, 0) };
            AddButton(bar3, "◀ Back", 70, async delegate { await RunSafeAsync(delegate { return CodeNavGoAsync(-1); }); }, "Goes back to the previous function you looked at.");
            AddButton(bar3, "Forward ▶", 85, async delegate { await RunSafeAsync(delegate { return CodeNavGoAsync(1); }); }, "Goes forward again.");
            AddButton(bar3, "Name It...", 80, CodeNameCurrent, "Gives your own name to the selected line's value, or to the function shown. Names appear everywhere in MIYABI.");
            AddButton(bar3, "Bookmark", 80, CodeBookmarkCurrent, "Saves the current function in the Bookmarks list.");
            AddButton(bar3, "Who Calls This", 115, async delegate { await RunSafeAsync(CodeShowCallersAsync); }, "Lists every place that calls the function shown.");
            AddButton(bar3, "Patch: NOP", 85, async delegate { await RunSafeAsync(delegate { return CodePatchSelectedAsync(0x60000000, "NOP"); }); }, "Replaces the selected instruction with 'do nothing'. Undo Patches puts it back.");
            AddButton(bar3, "Patch: Return", 100, async delegate { await RunSafeAsync(CodePatchReturnAsync); }, "Makes the shown function return immediately (switches it off). Undo Patches puts it back.");
            AddButton(bar3, "Patch: Word...", 100, async delegate { await RunSafeAsync(CodePatchWordAsync); }, "Writes your own 8-digit instruction at the selected line.");
            AddButton(bar3, "Undo Patches", 100, async delegate { await RunSafeAsync(CodeUndoPatchesAsync); }, "Puts every patched instruction back.");

            var bar4 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 0, 4, 0) };
            bar4.Controls.Add(NewLabel("Search instruction text:"));
            txtCodePattern = new TextBox { Width = 170, Font = new Font("Consolas", 9.5f) };
            Tip(txtCodePattern, "For example: lfs*0x2484   or   bl 0E8BD360   or   fcmpu. * = anything.");
            bar4.Controls.Add(txtCodePattern);
            AddButton(bar4, "Search Text", 90, async delegate { await RunSafeAsync(CodePatternSearchAsync); }, "Searches every instruction in the loaded code (first 2000 hits).");
            bar4.Controls.Add(NewLabel("   Object offset:"));
            txtCodeOffset = new TextBox { Width = 70, Font = new Font("Consolas", 9.5f) };
            Tip(txtCodeOffset, "For example 0x1A4 from a line like lfs f1, 0x1A4(r31). Finds all code reading or writing that field.");
            bar4.Controls.Add(txtCodeOffset);
            AddButton(bar4, "Find Offset", 90, async delegate { await RunSafeAsync(CodeOffsetSearchAsync); }, "Finds all loads and stores at this offset from any object.");

            page.Controls.Add(bar4);
            page.Controls.Add(bar3);

            pageCodeCalls = new TabPage("Calls");
            gridCodeCalls = NewGrid();
            CodeAddCopySupport(gridCodeCalls);
            AddGridColumn(gridCodeCalls, "Direction", "");
            AddGridColumn(gridCodeCalls, "Site", "Call at");
            AddGridColumn(gridCodeCalls, "Function", "Function");
            AddGridColumn(gridCodeCalls, "Name", "Name");
            gridCodeCalls.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                txtCodeAt.Text = Convert.ToString(gridCodeCalls.Rows[e.RowIndex].Cells["Function"].Value);
                await RunSafeAsync(delegate { return CodeShowAsync(true); });
            };
            var callsBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AtAddExportButtons(callsBar, gridCodeCalls, "Calls");
            callsBar.Controls.Add(NewLabel("Shows what the current function calls and who calls it. Double-click to open."));
            pageCodeCalls.Controls.Add(gridCodeCalls);
            pageCodeCalls.Controls.Add(callsBar);

            pageCodeMarks = new TabPage("Bookmarks");
            gridCodeMarks = NewGrid();
            CodeAddCopySupport(gridCodeMarks);
            gridCodeMarks.ReadOnly = false;
            AddGridColumn(gridCodeMarks, "Address", "Address");
            AddGridColumn(gridCodeMarks, "Name", "Name (edit)");
            gridCodeMarks.Columns["Address"].ReadOnly = true;
            gridCodeMarks.CellEndEdit += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= codeBookmarks.Count) return;
                codeBookmarks[e.RowIndex].Name = Convert.ToString(gridCodeMarks.Rows[e.RowIndex].Cells["Name"].Value) ?? "";
                AtSaveJson(CodeBookmarksPath, codeBookmarks);
            };
            gridCodeMarks.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || !gridCodeMarks.Columns[e.ColumnIndex].ReadOnly) return;
                txtCodeAt.Text = Convert.ToString(gridCodeMarks.Rows[e.RowIndex].Cells["Address"].Value);
                await RunSafeAsync(delegate { return CodeShowAsync(true); });
            };
            var marksBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(marksBar, "Remove Selected", 120, delegate
            {
                if (gridCodeMarks.CurrentRow == null || gridCodeMarks.CurrentRow.Index >= codeBookmarks.Count) return;
                codeBookmarks.RemoveAt(gridCodeMarks.CurrentRow.Index);
                AtSaveJson(CodeBookmarksPath, codeBookmarks);
                CodeRefreshBookmarks();
            }, "Removes the selected bookmark.");
            pageCodeMarks.Controls.Add(gridCodeMarks);
            pageCodeMarks.Controls.Add(marksBar);

            tabsCodeInner.TabPages.Add(pageCodeCalls);
            tabsCodeInner.TabPages.Add(pageCodeMarks);
            CodeLoadLabels();
        }

        // ------------------------------------------------------------------ labels

        private void CodeLoadLabels()
        {
            codeLabels.Clear();
            codeBookmarks.Clear();
            try
            {
                if (File.Exists(CodeLabelsPath))
                {
                    var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CodeLabelsPath));
                    if (d != null) foreach (var kv in d) if (IsEightHex(kv.Key)) codeLabels[ParseHexUInt(kv.Key)] = kv.Value;
                }
                if (File.Exists(CodeBookmarksPath))
                {
                    var b = JsonSerializer.Deserialize<List<CodeBookmark>>(File.ReadAllText(CodeBookmarksPath));
                    if (b != null) codeBookmarks.AddRange(b);
                }
            }
            catch (Exception ex) { DebugWrite("LABELS LOAD", ex.ToString()); }
            CodeRefreshBookmarks();
        }

        private void CodeSaveLabels()
        {
            var d = new Dictionary<string, string>();
            foreach (var kv in codeLabels) d[kv.Key.ToString("X8")] = kv.Value;
            AtSaveJson(CodeLabelsPath, d);
        }

        // Your own name for an address or function (null when none).
        private string CodeLabelFor(uint address)
        {
            string name;
            return codeLabels.TryGetValue(address & ~3u, out name) && name.Length > 0 ? name : null;
        }

        private void CodeSetLabel(uint address, string name)
        {
            address &= ~3u;
            if (string.IsNullOrWhiteSpace(name)) codeLabels.Remove(address);
            else codeLabels[address] = name.Trim();
            CodeSaveLabels();
            Log("Name: " + address.ToString("X8") + (string.IsNullOrWhiteSpace(name) ? " name removed" : " = " + name.Trim()));
        }

        private string AtPrompt(string title, string text, string initial)
        {
            using (var f = new Form { Text = title, Width = 460, Height = 160, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false })
            {
                var l = new Label { Text = text, Left = 10, Top = 10, Width = 420, Height = 32 };
                var t = new TextBox { Text = initial ?? "", Left = 10, Top = 46, Width = 420 };
                var ok = new Button { Text = "OK", Left = 270, Top = 80, Width = 75, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", Left = 355, Top = 80, Width = 75, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { l, t, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? t.Text : null;
            }
        }

        private void CodeNameCurrent()
        {
            uint target;
            string what;
            var ins = gridCodeDis.CurrentRow != null ? gridCodeDis.CurrentRow.Tag as PpcDisasm.Insn : null;
            if (ins != null && (ins.DataAddress.HasValue || ins.ValueAddress.HasValue || ins.BranchTarget.HasValue) && tabsCodeInner.SelectedTab == pageCodeDis)
            {
                target = ins.DataAddress ?? ins.ValueAddress ?? ins.BranchTarget.Value;
                what = ins.BranchTarget.HasValue && !ins.DataAddress.HasValue ? "function" : "value";
            }
            else
            {
                string t = CleanHex(txtCodeAt.Text);
                if (!IsEightHex(t)) { Log("Name: open a function or select a line first."); return; }
                target = codeData != null ? CodeFunctionStart(ParseHexUInt(t)) : ParseHexUInt(t);
                what = "function";
            }
            string name = AtPrompt("Name " + what, "Name for " + what + " " + target.ToString("X8") + " (empty = remove):", CodeLabelFor(target));
            if (name == null) return;
            CodeSetLabel(target, name);
        }

        // ------------------------------------------------------------------ navigation + bookmarks

        private void CodeNavPush(uint address)
        {
            if (codeNavIndex >= 0 && codeNavIndex < codeNav.Count && codeNav[codeNavIndex] == address) return;
            if (codeNavIndex < codeNav.Count - 1) codeNav.RemoveRange(codeNavIndex + 1, codeNav.Count - codeNavIndex - 1);
            codeNav.Add(address);
            if (codeNav.Count > 100) codeNav.RemoveAt(0);
            codeNavIndex = codeNav.Count - 1;
        }

        private async Task CodeNavGoAsync(int step)
        {
            int target = codeNavIndex + step;
            if (target < 0 || target >= codeNav.Count) { Log("Code: nothing further " + (step < 0 ? "back." : "forward.")); return; }
            codeNavIndex = target;
            txtCodeAt.Text = codeNav[target].ToString("X8");
            codeNavSuppress = true;
            try { await CodeShowAsync(true); }
            finally { codeNavSuppress = false; }
        }

        private bool codeNavSuppress;

        private void CodeBookmarkCurrent()
        {
            string t = CleanHex(txtCodeAt.Text);
            if (!IsEightHex(t)) { Log("Bookmark: open a function first."); return; }
            uint a = codeData != null ? CodeFunctionStart(ParseHexUInt(t)) : ParseHexUInt(t);
            string name = AtPrompt("Bookmark", "Name for bookmark " + a.ToString("X8") + ":", CodeLabelFor(a) ?? "");
            if (name == null) return;
            codeBookmarks.Add(new CodeBookmark { Address = a.ToString("X8"), Name = name });
            AtSaveJson(CodeBookmarksPath, codeBookmarks);
            CodeRefreshBookmarks();
        }

        private void CodeRefreshBookmarks()
        {
            if (gridCodeMarks == null) return;
            gridCodeMarks.Rows.Clear();
            foreach (CodeBookmark b in codeBookmarks) gridCodeMarks.Rows.Add(b.Address, b.Name);
        }

        // ------------------------------------------------------------------ calls

        private List<uint> CodeFindCallers(uint function)
        {
            var sites = new List<uint>();
            int n = codeData.Length / 4;
            for (int i = 0; i < n; i++)
            {
                uint w = ReadUInt32BE(codeData, i * 4);
                if ((w >> 26) != 18 || (w & 1) == 0) continue; // bl
                int li = (int)(w & 0x03FFFFFC);
                if ((li & 0x02000000) != 0) li -= 0x04000000;
                uint site = codeBase + (uint)(i * 4);
                uint t = (w & 2) != 0 ? (uint)li : (uint)(site + li);
                if (t == function) sites.Add(site);
            }
            return sites;
        }

        private void CodeFillCalls(List<PpcDisasm.Insn> lines, uint functionStart, List<uint> callers)
        {
            gridCodeCalls.Rows.Clear();
            foreach (PpcDisasm.Insn ins in lines)
                if (ins.IsCall && ins.BranchTarget.HasValue)
                    gridCodeCalls.Rows.Add("calls →", ins.Address.ToString("X8"), ins.BranchTarget.Value.ToString("X8"), CodeLabelFor(ins.BranchTarget.Value) ?? "");
            foreach (uint site in callers)
            {
                uint f = CodeFunctionStart(site);
                gridCodeCalls.Rows.Add("← called by", site.ToString("X8"), f.ToString("X8"), CodeLabelFor(f) ?? "");
            }
        }

        private async Task CodeShowCallersAsync()
        {
            CodeRequireLoaded();
            string t = CleanHex(txtCodeAt.Text);
            if (!IsEightHex(t)) throw new FormatException("Open a function first (Disassemble at).");
            uint f = CodeFunctionStart(ParseHexUInt(t));
            List<uint> callers = await Task.Run(delegate { return CodeFindCallers(f); });
            gridCodeCalls.Rows.Clear();
            foreach (uint site in callers)
            {
                uint cf = CodeFunctionStart(site);
                gridCodeCalls.Rows.Add("← called by", site.ToString("X8"), cf.ToString("X8"), CodeLabelFor(cf) ?? "");
            }
            lblCodeStatus.Text = f.ToString("X8") + " is called from " + callers.Count + " places.";
            tabsCodeInner.SelectedTab = pageCodeCalls;
        }

        // ------------------------------------------------------------------ patches

        private async Task CodePatchAsync(uint address, uint word, string what)
        {
            uint? original = CodeWordAt(address);
            if (!original.HasValue) throw new InvalidOperationException(address.ToString("X8") + " is not in the loaded code.");
            string key = address.ToString("X8");
            if (!codePatches.ContainsKey(address)) codePatches[address] = original.Value;
            originalValuesByAddress[key] = codePatches[address].ToString("X8");
            if (!await AtConfirmRiskyAsync(address)) return;
            await AtWrite32Async(address, word);
            uint back = await AtRead32Async(address);
            if (back != word)
                Log("Patch: " + key + " did not change (reads " + back.ToString("X8") + "). The plugin may not be allowed to write game code.");
            else
                Log("Patch: " + key + " = " + word.ToString("X8") + " (" + what + "). The game may keep running the old code for a moment until its cache refreshes.");
        }

        private uint CodeSelectedAddress()
        {
            var ins = gridCodeDis.CurrentRow != null ? gridCodeDis.CurrentRow.Tag as PpcDisasm.Insn : null;
            if (ins == null) throw new InvalidOperationException("Select a line in the Disassembly tab first.");
            return ins.Address;
        }

        private Task CodePatchSelectedAsync(uint word, string what) { return CodePatchAsync(CodeSelectedAddress(), word, what); }

        private Task CodePatchReturnAsync()
        {
            string t = CleanHex(txtCodeAt.Text);
            if (!IsEightHex(t)) throw new FormatException("Open a function first.");
            uint f = CodeFunctionStart(ParseHexUInt(t));
            return CodePatchAsync(f, 0x4E800020, "return immediately");
        }

        private async Task CodePatchWordAsync()
        {
            uint a = CodeSelectedAddress();
            uint? cur = CodeWordAt(a);
            string w = AtPrompt("Patch instruction", "New 8-digit hex instruction for " + a.ToString("X8") + ":", cur.HasValue ? cur.Value.ToString("X8") : "");
            if (w == null) return;
            w = CleanHex(w);
            if (!IsEightHex(w)) throw new FormatException("Enter 8 hex digits, e.g. 60000000.");
            await CodePatchAsync(a, ParseHexUInt(w), "custom");
        }

        private async Task CodeUndoPatchesAsync()
        {
            if (codePatches.Count == 0) { Log("Patch: nothing to undo."); return; }
            foreach (var kv in codePatches.ToList())
            {
                await AtWrite32Async(kv.Key, kv.Value);
                codePatches.Remove(kv.Key);
            }
            Log("Patch: all patches undone.");
        }

        // ------------------------------------------------------------------ searches

        private async Task CodePatternSearchAsync()
        {
            CodeRequireLoaded();
            string pattern = (txtCodePattern.Text ?? "").Trim();
            if (pattern.Length < 2) throw new FormatException("Type at least 2 characters to search for.");
            var rx = new Regex("^.*" + Regex.Escape(pattern).Replace("\\*", ".*") + ".*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            lblCodeStatus.Text = "Searching instruction text...";
            var hits = await Task.Run(delegate
            {
                var found = new List<Tuple<uint, string>>();
                var regs = new PpcDisasm.RegState();
                int n = codeData.Length / 4;
                for (int i = 0; i < n && found.Count < 2000; i++)
                {
                    uint addr = codeBase + (uint)(i * 4);
                    PpcDisasm.Insn ins = PpcDisasm.Decode(addr, ReadUInt32BE(codeData, i * 4), regs);
                    if (ins.IsReturn || ins.IsCall) regs.Clear();
                    if (rx.IsMatch(ins.Text)) found.Add(Tuple.Create(addr, ins.Text));
                }
                return found;
            });
            gridCodeRefs.Rows.Clear();
            foreach (var h in hits)
            {
                uint f = CodeFunctionStart(h.Item1);
                gridCodeRefs.Rows.Add(h.Item1.ToString("X8"), CodeFunctionText(f), "", "text match", h.Item2);
            }
            lblCodeStatus.Text = hits.Count + (hits.Count >= 2000 ? "+" : "") + " instructions match \"" + pattern + "\".";
            tabsCodeInner.SelectedTab = pageCodeRefs;
        }

        private async Task CodeOffsetSearchAsync()
        {
            CodeRequireLoaded();
            string t = (txtCodeOffset.Text ?? "").Trim().Replace("+", "");
            int offset;
            bool ok = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? int.TryParse(t.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset)
                : int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset);
            if (!ok || offset < 0 || offset > 0x7FFF) throw new FormatException("Offset must be hex, e.g. 0x1A4.");
            var hits = await Task.Run(delegate
            {
                var found = new List<Tuple<uint, uint>>();
                int n = codeData.Length / 4;
                for (int i = 0; i < n && found.Count < 5000; i++)
                {
                    uint w = ReadUInt32BE(codeData, i * 4);
                    int op = (int)(w >> 26), rA = (int)((w >> 16) & 31);
                    if (op < 32 || op > 55 || (short)(w & 0xFFFF) != offset) continue;
                    if (rA == 0 || rA == 1 || rA == 2 || rA == 13) continue; // not an object: stack / small-data registers
                    found.Add(Tuple.Create(codeBase + (uint)(i * 4), w));
                }
                return found;
            });
            gridCodeRefs.Rows.Clear();
            foreach (var h in hits)
            {
                PpcDisasm.Insn ins = PpcDisasm.Decode(h.Item1, h.Item2, null);
                string kind = ins.IsStore ? "WRITES field" : ins.IsFloat ? "float read, " + PpcDisasm.ClassifyFloatUse(CodeWordAt, h.Item1, ins.DestReg) : "read (whole number)";
                gridCodeRefs.Rows.Add(h.Item1.ToString("X8"), CodeFunctionText(CodeFunctionStart(h.Item1)), "+0x" + offset.ToString("X"), kind, ins.Text);
            }
            lblCodeStatus.Text = hits.Count + (hits.Count >= 5000 ? "+" : "") + " loads/stores use offset +0x" + offset.ToString("X") + ".";
            tabsCodeInner.SelectedTab = pageCodeRefs;
        }

        // "0E338380 (size table)" when named
        private string CodeFunctionText(uint f)
        {
            string name = CodeLabelFor(f);
            return f.ToString("X8") + (name != null ? " (" + name + ")" : "");
        }

        // Reads a zero-terminated text at a data address (null when it isn't readable text).
        private static string CodeTextFrom(Dictionary<uint, uint> words, uint address)
        {
            var sb = new StringBuilder();
            for (uint a = address & ~3u, k = 0; k < 16; a += 4, k++)
            {
                uint w;
                if (!words.TryGetValue(a, out w)) break;
                for (int shift = 24; shift >= 0; shift -= 8)
                {
                    if (a == (address & ~3u) && 24 - shift < (int)(address & 3) * 8) continue;
                    int c = (int)((w >> shift) & 0xFF);
                    if (c == 0) return sb.Length >= 3 ? sb.ToString() : null;
                    if (c < 32 || c > 126) return null;
                    sb.Append((char)c);
                }
            }
            return sb.Length >= 3 ? sb.ToString() : null;
        }
    }
}
