using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Media;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v20.5: Crashes tab. Reads the crash reports of MiniGeckou v0.8.4 (CRASHINFO) and explains them:
    // what went wrong, where (address + game function name), who called it, the code around it,
    // and whether one of your codes (a cave 0E24xxxx-0E25xxxx, or an address you wrote) is involved.
    // Function names come from names_<titleid>.txt.gz next to MIYABI.exe (built in for Watch Dogs).
    public sealed partial class Form1
    {
        private sealed class CrRec
        {
            public int Index;
            public string Type = "", Thread = "";
            public uint Core, Srr0, Lr, Dar, Dsisr, Srr1, Ctr, Cr, Xer;
            public ulong Time;
            public uint[] Gpr = new uint[32];
            public List<uint> Stack = new List<uint>();
            public uint CodeStart;
            public uint?[] Code = new uint?[9];
            public DateTime SeenLocal;
            public string StopwatchAt = "";
        }

        private const double CrTicksPerSecond = 62156250.0;   // Wii U OSGetTime ticks per second
        private const uint CrCaveStart = 0x0E240000, CrCaveEnd = 0x0E260000;

        private DataGridView gridCr;
        private TextBox txtCrReport;
        private Label lblCr;
        private CheckBox chkCrAuto;
        private ComboBox cmbCrMode;
        private Timer tmrCr;
        private bool crBusy;
        private readonly List<CrRec> crList = new List<CrRec>();
        private readonly Dictionary<string, string> crStopwatchByKey = new Dictionary<string, string>();

        // function names
        private string crNamesTitle;
        private uint[] crNameAddr = new uint[0];
        private uint[] crNameSize = new uint[0];
        private string[] crNameText = new string[0];

        private TabPage CrBuildTab()
        {
            var page = new TabPage("Crashes");

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            AddButton(bar, "Read Crashes", 100, async delegate { await CrReadAsync(true); }, "Asks the plugin for its crash reports (needs MiniGeckou v0.8.4).");
            chkCrAuto = new CheckBox { Text = "Watch for crashes", AutoSize = true, Checked = true, Padding = new Padding(6, 6, 0, 0) };
            Tip(chkCrAuto, "Checks every 2 seconds. When the game crashes you hear a sound and the report shows up here by itself.");
            bar.Controls.Add(chkCrAuto);
            AddButton(bar, "Clear", 60, async delegate { await CrClearAsync(); }, "Empties the crash list on the Wii U and here.");
            AddButton(bar, "Copy Report", 95, CrCopyReport, "Copies the report of the selected crash, ready to paste into a chat.");
            AddButton(bar, "Save Report", 95, CrSaveReport, "Saves the reports of all crashes as a text file.");
            bar.Controls.Add(new Label { Text = "When it crashes:", AutoSize = true, Padding = new Padding(10, 7, 0, 0) });
            cmbCrMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210 };
            cmbCrMode.Items.AddRange(new object[] { "Hold (freeze, report readable)", "Pass (normal crash)", "Off (no reports)" });
            cmbCrMode.SelectedIndex = 0;
            Tip(cmbCrMode, "Hold: the crashed part of the game is stopped, the Wii U keeps running so MIYABI can read the report (restart the game after). Pass: report saved, then the normal crash. Off: like before.");
            bar.Controls.Add(cmbCrMode);
            AddButton(bar, "Set", 45, async delegate { await RunSafeAsync(CrSetModeAsync); }, "Sends the choice to the plugin.");
            lblCr = new Label { AutoSize = true, Padding = new Padding(10, 7, 0, 0), Text = "Connect, then play. Crashes show up here." };
            bar.Controls.Add(lblCr);

            gridCr = new DataGridView
            {
                Dock = DockStyle.Top,
                Height = 170,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            LtTextCol(gridCr, "N", "#", 12);
            LtTextCol(gridCr, "When", "When", 45);
            LtTextCol(gridCr, "Type", "What", 70);
            LtTextCol(gridCr, "Where", "Crashed at", 150);
            LtTextCol(gridCr, "Caller", "Called from", 150);
            LtTextCol(gridCr, "Ours", "Our code?", 60);
            gridCr.SelectionChanged += delegate { CrShowSelected(); };

            txtCrReport = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 9.5f)
            };

            var split = new Splitter { Dock = DockStyle.Top, Height = 5 };
            page.Controls.Add(txtCrReport);
            page.Controls.Add(split);
            page.Controls.Add(gridCr);
            page.Controls.Add(bar);

            tmrCr = new Timer { Interval = 2000 };
            tmrCr.Tick += async delegate
            {
                if (chkCrAuto == null || !chkCrAuto.Checked || !memoryConnected || crBusy) return;
                try { await CrReadAsync(false); } catch { }
            };
            tmrCr.Start();
            return page;
        }

        // ------------------------------------------------------------------ plugin talk

        private async Task CrReadAsync(bool manual)
        {
            if (crBusy) return;
            if (!memoryConnected) { if (manual) lblCr.Text = "Connect to the plugin first."; return; }
            crBusy = true;
            try
            {
                List<string> lines = await SendLinesAsync("CRASHINFO", "END CRASHINFO", 5000);
                if (lines.Count == 0 || !lines[0].StartsWith("OK CRASHINFO", StringComparison.OrdinalIgnoreCase))
                {
                    if (manual) lblCr.Text = "The plugin doesn't know CRASHINFO. Put MiniGeckoUServer v0.8.4 on the SD card.";
                    if (!manual) chkCrAuto.Checked = false;
                    return;
                }
                string[] head = lines[0].Split(' ');
                ulong now = CrHex64(CrAfter(head, "NOW"));
                string mode = CrAfter(head, "MODE");
                var recs = new List<CrRec>();
                foreach (string line in lines.Skip(1)) CrParseLine(line, recs);
                DateTime nowLocal = DateTime.Now;
                foreach (CrRec r in recs)
                {
                    double ago = now >= r.Time ? (now - r.Time) / CrTicksPerSecond : 0;
                    r.SeenLocal = nowLocal.AddSeconds(-ago);
                    string key = r.Time.ToString("X16") + r.Srr0.ToString("X8");
                    string sw;
                    if (!crStopwatchByKey.TryGetValue(key, out sw))
                    {
                        sw = tmStopwatch != null && (tmStopwatch.IsRunning || tmStopwatch.ElapsedTicks > 0) ? TmFormat(tmStopwatch.Elapsed - TimeSpan.FromSeconds(Math.Min(ago, tmStopwatch.Elapsed.TotalSeconds))) : "";
                        crStopwatchByKey[key] = sw;
                    }
                    r.StopwatchAt = sw;
                }
                bool isNew = recs.Count > crList.Count;
                crList.Clear();
                crList.AddRange(recs);
                if (isNew || manual) CrFillGrid();
                lblCr.Text = (recs.Count == 0 ? "No crashes caught." : recs.Count + " crash(es) caught.") + "  Mode: " + mode + "   (checked " + nowLocal.ToString("HH:mm:ss") + ")";
                if (isNew && !manual)
                {
                    SystemSounds.Exclamation.Play();
                    CrRec last = recs[recs.Count - 1];
                    Log("CRASH caught: " + last.Type + " at " + last.Srr0.ToString("X8") + " " + CrName(last.Srr0) + "  (Crashes tab has the full report)");
                    if (gridCr.Rows.Count > 0) { gridCr.ClearSelection(); gridCr.Rows[gridCr.Rows.Count - 1].Selected = true; }
                }
            }
            finally { crBusy = false; }
        }

        private async Task CrClearAsync()
        {
            if (memoryConnected) await SendCommandAsync("CRASHCLEAR", 5000, null);
            crList.Clear();
            crStopwatchByKey.Clear();
            CrFillGrid();
            lblCr.Text = "Crash list cleared.";
        }

        private async Task CrSetModeAsync()
        {
            string m = cmbCrMode.SelectedIndex == 1 ? "PASS" : (cmbCrMode.SelectedIndex == 2 ? "OFF" : "HOLD");
            string reply = await SendCommandAsync("CRASHMODE " + m, 5000, null);
            lblCr.Text = reply.Trim();
            Log("Crash mode: " + reply.Trim());
        }

        private static string CrAfter(string[] parts, string key)
        {
            for (int i = 0; i + 1 < parts.Length; i++) if (string.Equals(parts[i], key, StringComparison.OrdinalIgnoreCase)) return parts[i + 1];
            return "";
        }
        private static uint CrHex(string s)
        {
            uint v; return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : 0;
        }
        private static ulong CrHex64(string s)
        {
            ulong v; return ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        private static void CrParseLine(string line, List<CrRec> recs)
        {
            string[] p = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 2) return;
            int idx;
            if (!int.TryParse(p[1], out idx)) return;
            CrRec r = recs.FirstOrDefault(delegate (CrRec x) { return x.Index == idx; });
            if (p[0] == "CRASH")
            {
                r = new CrRec { Index = idx };
                r.Type = CrAfter(p, "TYPE");
                r.Core = CrHex(CrAfter(p, "CORE"));
                r.Srr0 = CrHex(CrAfter(p, "SRR0")); r.Lr = CrHex(CrAfter(p, "LR")); r.Dar = CrHex(CrAfter(p, "DAR"));
                r.Dsisr = CrHex(CrAfter(p, "DSISR")); r.Srr1 = CrHex(CrAfter(p, "SRR1")); r.Ctr = CrHex(CrAfter(p, "CTR"));
                r.Cr = CrHex(CrAfter(p, "CR")); r.Xer = CrHex(CrAfter(p, "XER"));
                r.Time = CrHex64(CrAfter(p, "TIME"));
                int t = Array.IndexOf(p, "THREAD");
                r.Thread = t >= 0 && t + 1 < p.Length ? string.Join(" ", p.Skip(t + 1)) : "-";
                recs.Add(r);
                return;
            }
            if (r == null) return;
            if (p[0] == "CRASHGPR") { for (int i = 0; i < 32 && i + 2 < p.Length; i++) r.Gpr[i] = CrHex(p[i + 2]); }
            else if (p[0] == "CRASHSTACK") { for (int i = 3; i < p.Length; i++) r.Stack.Add(CrHex(p[i])); }
            else if (p[0] == "CRASHCODE" && p.Length >= 3)
            {
                r.CodeStart = CrHex(p[2]);
                for (int i = 0; i < 9 && i + 3 < p.Length; i++) r.Code[i] = p[i + 3].StartsWith("-") ? (uint?)null : CrHex(p[i + 3]);
            }
        }

        // ------------------------------------------------------------------ names

        private void CrLoadNames()
        {
            string tid = currentTitleId ?? "";
            if (crNamesTitle == tid) return;
            crNamesTitle = tid;
            crNameAddr = new uint[0]; crNameSize = new uint[0]; crNameText = new string[0];
            string path = Path.Combine(Application.StartupPath, "names_" + tid + ".txt.gz");
            if (!File.Exists(path))
            {
                // Watch Dogs is the only built-in list; use it when the title isn't known yet
                string wd = Path.Combine(Application.StartupPath, "names_0005000010140500.txt.gz");
                if (tid.Length == 16 || !File.Exists(wd)) return;
                path = wd;
            }
            try
            {
                var a = new List<uint>(); var s = new List<uint>(); var n = new List<string>();
                using (var fs = File.OpenRead(path))
                using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                using (var rd = new StreamReader(gz))
                {
                    string line;
                    while ((line = rd.ReadLine()) != null)
                    {
                        int s1 = line.IndexOf(' '); if (s1 < 0) continue;
                        int s2 = line.IndexOf(' ', s1 + 1); if (s2 < 0) continue;
                        a.Add(CrHex(line.Substring(0, s1)));
                        s.Add(CrHex(line.Substring(s1 + 1, s2 - s1 - 1)));
                        n.Add(line.Substring(s2 + 1));
                    }
                }
                crNameAddr = a.ToArray(); crNameSize = s.ToArray(); crNameText = n.ToArray();
            }
            catch (Exception ex) { Log("Could not load function names: " + ex.Message); }
        }

        // index of the function that holds addr, or -1
        private int CrFunc(uint addr)
        {
            CrLoadNames();
            int lo = 0, hi = crNameAddr.Length - 1, best = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (crNameAddr[mid] <= addr) { best = mid; lo = mid + 1; } else hi = mid - 1;
            }
            if (best < 0) return -1;
            return addr < crNameAddr[best] + Math.Max(crNameSize[best], 4u) ? best : -1;
        }

        private string CrName(uint addr)
        {
            if (addr >= CrCaveStart && addr < CrCaveEnd) return "[our code cave]";
            int i = CrFunc(addr);
            if (i < 0) return "";
            return CrPretty(crNameText[i]) + " +" + (addr - crNameAddr[i]).ToString("X");
        }

        // GHS names -> "Class::Function" (simple, the raw name is in the report too)
        private static string CrPretty(string n)
        {
            string raw = n;
            bool stub = false;
            const string patch = "__ghscallpatch_.text_";
            if (n.StartsWith(patch, StringComparison.Ordinal)) { n = n.Substring(patch.Length); if (n.EndsWith("_0", StringComparison.Ordinal)) n = n.Substring(0, n.Length - 2); stub = true; }
            int i = n.IndexOf("__", 1, StringComparison.Ordinal);
            while (i > 0 && i + 2 < n.Length && !(char.IsDigit(n[i + 2]) || n[i + 2] == 'Q' || n[i + 2] == 'F')) i = n.IndexOf("__", i + 1, StringComparison.Ordinal);
            if (i <= 0 || i + 2 >= n.Length) return stub ? n + " (stub)" : n;
            string fn = n.Substring(0, i);
            string rest = n.Substring(i + 2);
            var parts = new List<string>();
            int pos = 0;
            try
            {
                if (rest[0] == 'Q' && rest.Length > 2 && char.IsDigit(rest[1]))
                {
                    int count = rest[1] - '0';
                    pos = rest.IndexOf('_') + 1;
                    for (int k = 0; k < count; k++) { string part; pos = CrReadLenName(rest, pos, out part); if (part == null) break; parts.Add(part); }
                }
                else if (char.IsDigit(rest[0])) { string part; pos = CrReadLenName(rest, 0, out part); if (part != null) parts.Add(part); }
            }
            catch { parts.Clear(); }
            string res = parts.Count > 0 ? string.Join("::", parts) + "::" + fn : fn;
            if (res.Length == 0) res = raw;
            return stub ? res + " (stub)" : res;
        }
        private static int CrReadLenName(string s, int pos, out string name)
        {
            name = null;
            int st = pos;
            while (pos < s.Length && char.IsDigit(s[pos])) pos++;
            int len;
            if (pos == st || !int.TryParse(s.Substring(st, pos - st), out len) || pos + len > s.Length) return pos;
            name = s.Substring(pos, len);
            int tm = name.IndexOf("__tm__", StringComparison.Ordinal);
            if (tm > 0) name = name.Substring(0, tm) + "<..>";
            return pos + len;
        }

        // ------------------------------------------------------------------ show

        private void CrFillGrid()
        {
            gridCr.Rows.Clear();
            foreach (CrRec r in crList)
            {
                gridCr.Rows.Add((r.Index + 1).ToString(), r.SeenLocal.ToString("HH:mm:ss") + (r.StopwatchAt.Length > 0 ? "  (⏱ " + r.StopwatchAt + ")" : ""),
                    CrShortWhat(r), r.Srr0.ToString("X8") + "  " + CrName(r.Srr0), r.Lr.ToString("X8") + "  " + CrName(r.Lr), CrOursShort(r));
            }
            if (gridCr.Rows.Count > 0) { gridCr.ClearSelection(); gridCr.Rows[gridCr.Rows.Count - 1].Selected = true; }
            else txtCrReport.Text = "";
            CrShowSelected();
        }

        private void CrShowSelected()
        {
            if (gridCr.SelectedRows.Count == 0) return;
            int i = gridCr.SelectedRows[0].Index;
            if (i < 0 || i >= crList.Count) return;
            txtCrReport.Text = CrReport(crList[i]);
        }

        private static bool CrIsStore(CrRec r) { return (r.Dsisr & 0x02000000) != 0; }

        private static string CrShortWhat(CrRec r)
        {
            if (r.Type == "DSI") return (CrIsStore(r) ? "Bad write to " : "Bad read from ") + r.Dar.ToString("X8");
            if (r.Type == "ISI") return "Jumped to bad address";
            if (r.Type == "PROGRAM") return (r.Srr1 & 0x00020000) != 0 ? "Trap (game stopped itself)" : "Illegal instruction";
            return r.Type;
        }

        private List<string> CrOursList(CrRec r)
        {
            var hits = new List<string>();
            if (r.Srr0 >= CrCaveStart && r.Srr0 < CrCaveEnd) hits.Add("It crashed INSIDE a code cave (" + r.Srr0.ToString("X8") + "): one of our codes.");
            if (r.Lr >= CrCaveStart && r.Lr < CrCaveEnd) hits.Add("It was called from a code cave (LR " + r.Lr.ToString("X8") + ").");
            if (r.Type == "ISI" && r.Lr >= CrCaveStart && r.Lr < CrCaveEnd) hits.Add("A jump from our cave went to a bad address: check the jump numbers in that code.");
            foreach (uint s in r.Stack) if (s >= CrCaveStart && s < CrCaveEnd) { hits.Add("A code cave is in the call chain (" + s.ToString("X8") + ")."); break; }
            // addresses you wrote with MIYABI (Write Log) inside the crashed function or the callers
            var funcs = new List<int>();
            foreach (uint a in new[] { r.Srr0, r.Lr }.Concat(r.Stack.Take(4))) { int f = CrFunc(a); if (f >= 0 && !funcs.Contains(f)) funcs.Add(f); }
            foreach (string key in writeLogOrder)
            {
                uint w = CrHex(key);
                if (w == 0) continue;
                if (Math.Abs((long)w - r.Srr0) <= 0x10) { hits.Add("You wrote " + key + " right at the crash spot."); continue; }
                int fw = CrFunc(w);
                if (fw >= 0 && funcs.Contains(fw)) hits.Add("You wrote " + key + " inside " + CrPretty(crNameText[fw]) + " (in the crash chain).");
            }
            return hits;
        }

        private string CrOursShort(CrRec r)
        {
            var h = CrOursList(r);
            return h.Count == 0 ? "not seen" : "YES (" + h.Count + ")";
        }

        private string CrReport(CrRec r)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== CRASH #" + (r.Index + 1) + "  (" + r.SeenLocal.ToString("yyyy-MM-dd HH:mm:ss") + (r.StopwatchAt.Length > 0 ? ", stopwatch " + r.StopwatchAt : "") + ") ===");
            sb.AppendLine("Game: " + currentTitleName + " [" + currentTitleId + "]   Thread: " + r.Thread + "   Core: " + r.Core);
            sb.AppendLine();
            sb.AppendLine("WHAT HAPPENED");
            if (r.Type == "DSI")
            {
                string rw = CrIsStore(r) ? "WRITE to" : "READ from";
                sb.AppendLine("  The game tried to " + rw + " memory at " + r.Dar.ToString("X8") + ", but nothing usable is there.");
                if (r.Dar < 0x10000) sb.AppendLine("  That address is (almost) 0: a pointer was empty (null) - something it expected doesn't exist (yet / anymore).");
                else if (r.Dar >= 0x50000000) sb.AppendLine("  That address is far outside game memory: a pointer holds garbage (wrong value, or a float/number used as an address).");
                if ((r.Dsisr & 0x00400000) != 0) sb.AppendLine("  (A data breakpoint matched here.)");
            }
            else if (r.Type == "ISI") sb.AppendLine("  The game jumped to " + r.Srr0.ToString("X8") + ", which is not runnable code. Usually a wrong jump/call address or a broken function pointer.");
            else if (r.Type == "PROGRAM")
            {
                if ((r.Srr1 & 0x00020000) != 0) sb.AppendLine("  A trap instruction ran at " + r.Srr0.ToString("X8") + ": the game (or a breakpoint) stopped on purpose, often a failed safety check.");
                else sb.AppendLine("  The CPU found an instruction it can't run at " + r.Srr0.ToString("X8") + " (a wrong word written into code?).");
            }
            sb.AppendLine("  Crashed at : " + r.Srr0.ToString("X8") + "  " + CrName(r.Srr0));
            sb.AppendLine("  Called from: " + r.Lr.ToString("X8") + "  " + CrName(r.Lr) + "   (LR, may be stale if the function made calls)");
            sb.AppendLine();
            sb.AppendLine("OUR CODES INVOLVED?");
            var ours = CrOursList(r);
            if (ours.Count == 0) sb.AppendLine("  No cave or written address of this MIYABI session found near the crash (cheats from other tools are not known here).");
            foreach (string h in ours) sb.AppendLine("  - " + h);
            sb.AppendLine();
            sb.AppendLine("CODE AROUND THE CRASH (>> = crash)");
            var regs = new PpcDisasm.RegState();
            for (int i = 0; i < 9; i++)
            {
                uint a = r.CodeStart + (uint)(i * 4);
                string mark = a == r.Srr0 ? ">>" : "  ";
                if (r.Code[i].HasValue)
                {
                    string dis;
                    try { dis = PpcDisasm.Decode(a, r.Code[i].Value, regs).Text; } catch { dis = "?"; }
                    sb.AppendLine("  " + mark + " " + a.ToString("X8") + "  " + r.Code[i].Value.ToString("X8") + "  " + dis);
                }
                else sb.AppendLine("  " + mark + " " + a.ToString("X8") + "  --------  (not readable)");
            }
            sb.AppendLine();
            sb.AppendLine("CALL CHAIN (newest first, return addresses)");
            sb.AppendLine("  " + r.Srr0.ToString("X8") + "  " + CrName(r.Srr0) + "   <- crash");
            sb.AppendLine("  " + r.Lr.ToString("X8") + "  " + CrName(r.Lr) + "   (LR)");
            foreach (uint s in r.Stack) sb.AppendLine("  " + s.ToString("X8") + "  " + CrName(s));
            if (r.Stack.Count == 0) sb.AppendLine("  (stack could not be followed)");
            sb.AppendLine();
            sb.AppendLine("REGISTERS");
            for (int i = 0; i < 32; i += 4)
            {
                sb.Append("  ");
                for (int k = i; k < i + 4; k++) sb.Append(("r" + k).PadLeft(4) + "=" + r.Gpr[k].ToString("X8") + "  ");
                sb.AppendLine();
            }
            sb.AppendLine("  SRR0=" + r.Srr0.ToString("X8") + "  LR=" + r.Lr.ToString("X8") + "  CTR=" + r.Ctr.ToString("X8") + "  CR=" + r.Cr.ToString("X8") +
                          "  XER=" + r.Xer.ToString("X8") + "  SRR1=" + r.Srr1.ToString("X8") + "  DAR=" + r.Dar.ToString("X8") + "  DSISR=" + r.Dsisr.ToString("X8"));
            if (crNameAddr.Length == 0) sb.AppendLine("\r\n(No function name list for this game: names_" + currentTitleId + ".txt.gz)");
            if (cmbCrMode.SelectedIndex == 0) sb.AppendLine("\r\nThe game is held (frozen) after this crash: restart it to play again.");
            return sb.ToString();
        }

        private void CrCopyReport()
        {
            if (txtCrReport.Text.Length == 0) { lblCr.Text = "No crash selected."; return; }
            Clipboard.SetText(txtCrReport.Text);
            lblCr.Text = "Report copied. Paste it into the chat.";
        }

        private void CrSaveReport()
        {
            if (crList.Count == 0) { lblCr.Text = "No crashes to save."; return; }
            using (var dlg = new SaveFileDialog { Filter = "Text|*.txt", FileName = "MIYABI_crash_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(dlg.FileName, string.Join("\r\n\r\n", crList.Select(CrReport)));
                lblCr.Text = "Saved: " + dlg.FileName;
            }
        }
    }
}
