using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v18.7 - Code patch helper:
    //   * Patch: Always / Never  (turn an "if" branch into "always jump" or "never jump")
    //   * Class Functions...     (find a class by its name, list its functions = where to start looking)
    //   * Patch Ideas tab        (your to-do list of things that need a code patch, saved to a file)
    //   * What is a code patch?  (easy explanation)
    public sealed partial class Form1
    {
        public sealed class PatchIdea
        {
            public string Idea { get; set; } = "";
            public string Status { get; set; } = "To do";
            public string ClassHint { get; set; } = "";
            public string Notes { get; set; } = "";
        }

        private readonly List<PatchIdea> patchIdeas = new List<PatchIdea>();
        private DataGridView gridPatchIdeas;
        private byte[] codeDataSeg;      // the game's data area (class names live here)
        private uint codeDataSegBase;

        private string PatchIdeasPath { get { return Path.Combine(AtDataDir, "CodePatchIdeas.json"); } }

        private void CodeBuildPatchHelper(Control page)
        {
            var bar5 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 0, 4, 0) };
            AddButton(bar5, "Patch: Always", 105, async delegate { await RunSafeAsync(delegate { return CodePatchBranchAsync(true); }); },
                "Select an 'if' line (blt, bge, beq, bne, bgt, ble...). The game will ALWAYS take that jump. Undo Patches puts it back.");
            AddButton(bar5, "Patch: Never", 100, async delegate { await RunSafeAsync(delegate { return CodePatchBranchAsync(false); }); },
                "Select an 'if' line. The game will NEVER take that jump. Undo Patches puts it back.");
            AddButton(bar5, "Class Functions...", 130, async delegate { await RunSafeAsync(CodeClassFunctionsPromptAsync); },
                "Type a class name (for example CCivilianState_Denunciator). Lists its functions in the Calls tab. Double-click one to open it.");
            AddButton(bar5, "Which Class?", 100, async delegate { await RunSafeAsync(CodeWhichClassAsync); },
                "Select a line of a function. Shows which class that function belongs to (from the game's function tables), so you know what it is for.");
            AddButton(bar5, "What is a code patch?", 155, CodeShowPatchHelp, "Easy explanation of code patches.");
            page.Controls.Add(bar5);

            var pageIdeas = new TabPage("Patch Ideas");
            gridPatchIdeas = NewGrid();
            gridPatchIdeas.ReadOnly = false;
            gridPatchIdeas.AllowUserToAddRows = true;
            AddGridColumn(gridPatchIdeas, "Idea", "Idea");
            AddGridColumn(gridPatchIdeas, "Status", "Status");
            AddGridColumn(gridPatchIdeas, "ClassHint", "Class to start with");
            AddGridColumn(gridPatchIdeas, "Notes", "Notes");
            gridPatchIdeas.CellEndEdit += delegate { PatchIdeasSaveFromGrid(); };
            gridPatchIdeas.UserDeletedRow += delegate { PatchIdeasSaveFromGrid(); };
            gridPatchIdeas.CellDoubleClick += async delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
                if (gridPatchIdeas.Columns[e.ColumnIndex].Name != "ClassHint") return;
                string cls = Convert.ToString(gridPatchIdeas.Rows[e.RowIndex].Cells["ClassHint"].Value) ?? "";
                if (cls.Trim().Length == 0) return;
                await RunSafeAsync(delegate { return CodeClassFunctionsAsync(cls.Trim()); });
            };
            var ideasBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            ideasBar.Controls.Add(NewLabel("Your list of things that need a code patch. Edit cells freely (saved automatically). Double-click a class name to list its functions."));
            pageIdeas.Controls.Add(gridPatchIdeas);
            pageIdeas.Controls.Add(ideasBar);
            tabsCodeInner.TabPages.Add(pageIdeas);
            PatchIdeasLoad();
        }

        // ------------------------------------------------------------------ Patch: Always / Never

        private Task CodePatchBranchAsync(bool always)
        {
            uint addr = CodeSelectedAddress();
            uint? w = CodeWordAt(addr);
            if (!w.HasValue) throw new InvalidOperationException("That line is not in the loaded code.");
            uint x = w.Value;
            if ((x >> 26) != 16)
                throw new InvalidOperationException("The selected line is not an 'if' jump (bc / blt / bge / beq / bne...). Pick a line whose text starts with b and has a condition.");
            if (!always) return CodePatchAsync(addr, 0x60000000, "never jump (NOP)");

            if ((x & 2) != 0) throw new InvalidOperationException("This jump uses an absolute address. Use Patch: Word... instead.");
            int bd = (int)(x & 0xFFFC);
            if ((bd & 0x8000) != 0) bd -= 0x10000;
            uint target = (uint)(addr + bd);
            int li = (int)target - (int)addr;
            uint word = 0x48000000u | ((uint)li & 0x03FFFFFCu) | (x & 1u);
            return CodePatchAsync(addr, word, "always jump to " + target.ToString("X8"));
        }

        // ------------------------------------------------------------------ Class Functions (RTTI)

        private Task CodeClassFunctionsPromptAsync() { return CodeClassFunctionsAsync(null); }

        private async Task CodeClassFunctionsAsync(string className)
        {
            CodeRequireLoaded();
            if (className == null)
            {
                className = Prompt("Class Functions", "Class name (exact, for example CCivilianState_Denunciator):", "");
                if (string.IsNullOrWhiteSpace(className)) return;
                className = className.Trim();
            }
            await CodeEnsureDataSegAsync();

            byte[] needle = Encoding.ASCII.GetBytes("\0" + className + "\0");
            var nameAddrs = new List<uint>();
            for (int i = CodeIndexOf(codeDataSeg, needle, 0); i >= 0 && nameAddrs.Count < 8; i = CodeIndexOf(codeDataSeg, needle, i + 1))
                nameAddrs.Add(codeDataSegBase + (uint)i + 1);
            if (nameAddrs.Count == 0) { lblCodeStatus.Text = "Class \"" + className + "\" not found in the game's data area."; return; }

            // typeinfo = a record whose 2nd word points to the name; vtables start with a word pointing to the typeinfo.
            var typeinfos = new List<uint>();
            foreach (uint na in nameAddrs)
                foreach (uint r in CodeFindWord(na)) typeinfos.Add(r - 4);
            gridCodeCalls.Rows.Clear();
            int found = 0;
            foreach (uint ti in typeinfos)
            {
                foreach (uint vt in CodeFindWord(ti))
                {
                    int n = 0;
                    for (int k = 0; k < 120; k++)
                    {
                        uint? fn = CodeSegWord(vt + 8 + (uint)k * 8);
                        if (!fn.HasValue || !CodeWordAt(fn.Value).HasValue) break;
                        gridCodeCalls.Rows.Add(className + " #" + k, vt.ToString("X8"), fn.Value.ToString("X8"), CodeLabelFor(fn.Value) ?? "");
                        n++; found++;
                    }
                }
            }
            lblCodeStatus.Text = found > 0
                ? className + ": " + found + " functions listed in the Calls tab. Double-click one to open it."
                : className + ": name found, but no function table. Try the class name with 'CEntityComponentUpdaterInstanceData<...>' around it, or another class.";
            tabsCodeInner.SelectedTab = pageCodeCalls;
        }

        private async Task CodeEnsureDataSegAsync()
        {
            if (codeDataSeg != null) return;
            string range = Prompt("Class Functions", "Game data area to read once (start-end). Watch Dogs: 10000000-10E00000. Other games: the area after the code, usually starts at 10000000.", "10000000-10E00000");
            if (string.IsNullOrWhiteSpace(range)) throw new OperationCanceledException();
            string[] p = range.Replace(" ", "").Split('-');
            if (p.Length != 2 || !IsEightHex(CleanHex(p[0])) || !IsEightHex(CleanHex(p[1]))) throw new FormatException("Use start-end, for example 10000000-10E00000.");
            uint start = ParseHexUInt(CleanHex(p[0])), end = ParseHexUInt(CleanHex(p[1]));
            if (end <= start || end - start > 0x04000000) throw new FormatException("The area must be bigger than 0 and at most 64 MB.");
            var data = new byte[end - start];
            for (uint pos = start; pos < end; pos += CodeChunk)
            {
                uint n = Math.Min(CodeChunk, end - pos);
                byte[] part = await DumpChunkBytesAsync(pos, n, 120000);
                if (part != null && part.Length >= n) Buffer.BlockCopy(part, 0, data, (int)(pos - start), (int)n);
                lblCodeStatus.Text = "Reading game data area " + ((ulong)(pos + n - start) * 100UL / (end - start)) + "%";
            }
            codeDataSeg = data;
            codeDataSegBase = start;
        }

        private uint? CodeSegWord(uint a)
        {
            if (codeDataSeg == null || a < codeDataSegBase) return null;
            ulong off = (ulong)a - codeDataSegBase;
            if (off + 4 > (ulong)codeDataSeg.Length) return null;
            return ReadUInt32BE(codeDataSeg, (int)off);
        }

        private List<uint> CodeFindWord(uint value)
        {
            var hits = new List<uint>();
            for (int i = 0; i + 4 <= codeDataSeg.Length && hits.Count < 64; i += 4)
                if (ReadUInt32BE(codeDataSeg, i) == value) hits.Add(codeDataSegBase + (uint)i);
            return hits;
        }

        private static int CodeIndexOf(byte[] hay, byte[] needle, int from)
        {
            for (int i = from; i <= hay.Length - needle.Length; i++)
            {
                if (hay[i] != needle[0]) continue;
                int j = 1;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        // ------------------------------------------------------------------ Patch ideas list

        private void PatchIdeasLoad()
        {
            patchIdeas.Clear();
            try
            {
                if (File.Exists(PatchIdeasPath))
                {
                    var l = JsonSerializer.Deserialize<List<PatchIdea>>(File.ReadAllText(PatchIdeasPath));
                    if (l != null) patchIdeas.AddRange(l);
                }
            }
            catch (Exception ex) { DebugWrite("PATCH IDEAS LOAD", ex.ToString()); }
            if (patchIdeas.Count == 0) patchIdeas.AddRange(PatchIdeasDefault());
            gridPatchIdeas.Rows.Clear();
            foreach (var p in patchIdeas) gridPatchIdeas.Rows.Add(p.Idea, p.Status, p.ClassHint, p.Notes);
        }

        private void PatchIdeasSaveFromGrid()
        {
            patchIdeas.Clear();
            foreach (DataGridViewRow r in gridPatchIdeas.Rows)
            {
                if (r.IsNewRow) continue;
                string idea = Convert.ToString(r.Cells["Idea"].Value) ?? "";
                if (idea.Trim().Length == 0) continue;
                patchIdeas.Add(new PatchIdea
                {
                    Idea = idea,
                    Status = Convert.ToString(r.Cells["Status"].Value) ?? "",
                    ClassHint = Convert.ToString(r.Cells["ClassHint"].Value) ?? "",
                    Notes = Convert.ToString(r.Cells["Notes"].Value) ?? ""
                });
            }
            AtSaveJson(PatchIdeasPath, patchIdeas);
        }

        private static List<PatchIdea> PatchIdeasDefault()
        {
            Func<string, string, string, PatchIdea> P = (i, c, n) => new PatchIdea { Idea = i, ClassHint = c, Notes = n };
            return new List<PatchIdea>
            {
                P("Watch Dogs: No 911 calls", "CCivilianState_Denunciator", "Witness settings [[10D77CE8]+74] did nothing (delays +D1C/+D2C, chances +D84/+D88/+D8C). Look for the 'start call' check."),
                P("Watch Dogs: Silencer on every gun", "CWeaponSoundAndFXComponent", "Flag bIsSilencedWeapon. Patch the 'is silenced?' check to always yes."),
                P("Watch Dogs: Climb wired fences / anything", "", "Climb height works ([[10C6C2F0]+0]+7C +FC). Angle values did nothing. Need the 'is climbable?' check."),
                P("Watch Dogs: Shoot while sprinting", "", "No setting exists. Sprint state blocks firing."),
                P("Watch Dogs: Free camera", "CCameraFreeComponent", "Search 1093AC50 = F. F+20=01000000, F+28=1 freezes view only if game cam (107B1BBC)+20=0 -> softlock/crash. Find the active-camera switch."),
                P("Watch Dogs: Grenade blast radius", "", "Explosion data only exists in compressed library. Patch where an explosion reads its radius."),
                P("Watch Dogs: Throw distance", "CHumanProjectileThrowState", "Frag uses SProjectileParameters set 2 (48BCFF00), but its curves did nothing."),
                P("Watch Dogs: Weapon damage / bullet push", "", "SWeaponParameters via [48B6FD7C] (P9mm) - values did nothing (templates)."),
                P("Watch Dogs: Faster weapon switching (only)", "", "Animation-driven. Skill 'Quick Switch' exists - find its speed value."),
                P("Watch Dogs: Faster climbing / crouch walk (only)", "", "Animation-driven. Same kind as the Run Speed code (09FC6210)."),
                P("Watch Dogs: Gun while driving", "", "WD1 has no drive-by at all. Very hard."),
                P("Watch Dogs: Head / NPC size", "", "Bones rebuilt every frame. Hard."),
                P("Watch Dogs: Drain water", "", "Water height 59.0 is baked into the water shapes. Patch the 'water height here?' function.")
            };
        }

        // ------------------------------------------------------------------ help

        private void CodeShowPatchHelp()
        {
            string text =
@"WHAT IS A CODE PATCH?

Normal codes change the game's DATA (money, heights, labels).
A code patch changes the game's INSTRUCTIONS.

Think of the game as a cook with a recipe:
  - Data = the ingredients ('3 eggs'). Changing data = 3 eggs -> 10 eggs.
  - Code = the recipe text ('IF the dough is dry, add water').
    A code patch rewrites one line: 'ALWAYS add water' or 'NEVER add water'.

One instruction is 4 bytes, so a patch is one short line, for example:
  0C38D09C = 48000020   (Watch Dogs darker windows: 'if' -> 'always jump')

HOW TO MAKE ONE IN MIYABI (Code tab):
  1. Load Code (or Load BIN Dump...).
  2. Find a starting point:
       - Class Functions... : type a class name (e.g. CCivilianState_Denunciator)
         and double-click one of its functions, or
       - Find / Find Offset / Search Text, or a value from Address Tester.
  3. Read the function in the Disassembly tab. Look for the 'if' lines
     (blt, bge, beq, bne, bgt, ble) right after a compare (cmpwi, cmplwi, fcmpu).
  4. Select a line and try:
       - Patch: Always  -> the jump always happens
       - Patch: Never   -> the jump never happens
       - Patch: NOP     -> the line does nothing
       - Patch: Return  -> the whole function does nothing
  5. Test in the game. Wrong line? Undo Patches. A crash is fine: restart, nothing is saved.
  6. When it works, write it down: ADDRESS = NEW VALUE (shown in the Log).

TIPS:
  - Most features need a few tries. Write down which lines you tried in the Patch Ideas tab.
  - A function with many callers is used for many things: patching it changes more than you want.
  - Patches are gone after a restart (like all MIYABI writes).";
            MessageBox.Show(this, text, "What is a code patch?", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
