using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v18.2 - recognise the running game automatically when you connect.
    //  1. Plugin v6.1 TITLEINFO: the game's own meta.xml through nn_acp (name + product code). Every game, every region.
    //  2. Otherwise TITLE (title ID only) + the name list MIYABI remembers (TitleNames.json).
    //  3. FTPiiU recognition (Files tab) also fills the list.
    //  4. "Set Game Name..." to type a name yourself.
    public sealed partial class Form1
    {
        private string currentProductCode = "";

        private string GiFile { get { return Path.Combine(AtDataDir, "TitleNames.json"); } }

        private Dictionary<string, string> GiLoad()
        {
            try
            {
                if (File.Exists(GiFile))
                    return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(GiFile)) ?? new Dictionary<string, string>();
            }
            catch (Exception ex) { Log("Could not read TitleNames.json: " + ex.Message); }
            return new Dictionary<string, string>();
        }

        private void GiRemember(string titleId, string name)
        {
            titleId = GiNormalize(titleId);
            if (titleId.Length != 16 || string.IsNullOrWhiteSpace(name) || name.StartsWith("Unknown")) return;
            try
            {
                Dictionary<string, string> all = GiLoad();
                string old;
                if (all.TryGetValue(titleId, out old) && old == name) return;
                all[titleId] = name.Trim();
                Directory.CreateDirectory(AtDataDir);
                File.WriteAllText(GiFile, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log("Could not save TitleNames.json: " + ex.Message); }
        }

        private static string GiNormalize(string id)
        {
            string s = (id ?? "").Replace("-", "").Replace(" ", "").Trim().ToUpperInvariant();
            return s.Length == 16 && IsHexString(s) ? s : "";
        }

        // Called after a successful Connect.
        private async Task GiDetectAsync()
        {
            string id = "", name = "", product = "";
            try
            {
                string r = (await SendCommandWithRetryAsync("TITLEINFO", 8000, null, 1) ?? "").Trim();
                if (r.StartsWith("OK TITLEINFO", StringComparison.OrdinalIgnoreCase))
                {
                    string[] p = r.Split(new[] { ' ' }, 4);
                    if (p.Length >= 3) id = GiNormalize(p[2]);
                    int pi = r.IndexOf(" PRODUCT=", StringComparison.Ordinal), ni = r.IndexOf(" NAME=", StringComparison.Ordinal);
                    if (pi >= 0 && ni > pi) product = r.Substring(pi + 9, ni - pi - 9).Trim();
                    if (ni >= 0) name = r.Substring(ni + 6).Trim();
                    if (name == "-") name = "";
                    if (product == "-") product = "";
                }
                else Log("Game name: plugin answered " + r + (r.Contains("BAD_COMMAND") || r.Contains("UNKNOWN") ? " (needs MiniGeckou v6.1 for names; using the title ID)." : ""));
            }
            catch (Exception ex) { Log("Game name: " + ex.Message); }

            if (id.Length == 0)
            {
                try
                {
                    string r = (await SendCommandWithRetryAsync("TITLE", 5000, null, 1) ?? "").Trim();
                    string[] p = r.Split(' ');
                    if (p.Length >= 3 && p[0] == "OK") id = GiNormalize(p[2]);
                }
                catch { }
            }
            if (id.Length == 0) { Log("Could not read the title ID (old plugin?)."); return; }

            if (name.Length == 0)
            {
                string known;
                if (GiLoad().TryGetValue(id, out known)) name = known;
            }
            else GiRemember(id, name);

            currentTitleId = id;
            currentTitleName = name.Length > 0 ? name : "Unknown game";
            currentProductCode = product;
            RefreshFsTitleLabels();
            bdTitle = id;
            BdFillPresets();
            try { ChtOnGameDetected(); } catch (Exception ex) { DebugWrite("CHEATS GAME", ex.ToString()); }   // v19.9
            Log("Game: " + currentTitleName + " [" + id + "]" + (product.Length > 0 ? " " + product : "") +
                (name.Length == 0 ? "  - click 'Set Game Name...' to give it a name." : ""));
        }

        private void GiSetNameByHand()
        {
            string id = GiNormalize(currentTitleId);
            if (id.Length == 0) throw new InvalidOperationException("Connect first, so MIYABI knows the title ID.");
            string name = LtPrompt("Game name", "Name for title " + id + ":", currentTitleName.StartsWith("Unknown") ? "" : currentTitleName);
            if (string.IsNullOrWhiteSpace(name)) return;
            currentTitleName = name.Trim();
            GiRemember(id, currentTitleName);
            RefreshFsTitleLabels();
            BdFillPresets();
            ChtRefresh();   // v19.9: new name in the Cheats game list
        }
    }
}
