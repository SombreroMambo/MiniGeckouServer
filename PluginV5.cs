using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v17.3: uses the new MiniGeckou Server v5 commands when the plugin has them.
    //  - DUMPBIN: memory comes as raw bytes instead of hex text (half the data, no text parsing).
    //  - SEARCHRANGE: Exact / Greater / Less / Between first scans run on the Wii U itself,
    //    only the matches are sent back.
    //  - MODULES / MEMMAP: "Detect Code Area" button in the Code tab.
    // With the old v4 plugin every feature falls back to the old way by itself.
    public sealed partial class Form1
    {
        private bool? pluginHasDumpBin;      // null = not tried yet
        private bool? pluginHasSearchRange;

        // ------------------------------------------------------------------ generic "lines until END" command

        private async Task<List<string>> SendLinesAsync(string command, string endPrefix, int timeoutMs)
        {
            if (!memoryConnected) throw new InvalidOperationException("Connect to the Mambo plugin first.");
            string ip = txtIp.Text.Trim();
            int port = (int)numPort.Value;

            return await Task.Run(delegate
            {
                var lines = new List<string>();
                using (var client = new TcpClient())
                {
                    client.ReceiveBufferSize = 1 << 20;
                    var connectTask = client.ConnectAsync(ip, port);
                    if (!connectTask.Wait(timeoutMs)) throw new TimeoutException("Connect timeout.");
                    client.ReceiveTimeout = timeoutMs;
                    client.SendTimeout = 3000;
                    using (NetworkStream stream = client.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1 << 16))
                    {
                        byte[] request = Encoding.ASCII.GetBytes(command + "\n");
                        stream.Write(request, 0, request.Length);
                        stream.Flush();

                        string line;
                        bool first = true;
                        while ((line = reader.ReadLine()) != null)
                        {
                            line = line.TrimEnd();
                            lines.Add(line);
                            if (first && line.StartsWith("ERR", StringComparison.OrdinalIgnoreCase)) break;
                            first = false;
                            if (line.StartsWith(endPrefix, StringComparison.OrdinalIgnoreCase)) break;
                        }
                    }
                }
                return lines;
            });
        }

        // ------------------------------------------------------------------ DUMPBIN

        private async Task<DumpReply> DumpBytesStreamAsync(uint start, uint length, int timeoutMs)
        {
            if (pluginHasDumpBin != false)
            {
                DumpReply bin = await DumpBytesBinaryAsync(start, length, timeoutMs);
                if (bin != null) return bin;           // worked, or a real error from the plugin
                pluginHasDumpBin = false;              // old plugin: use text DUMP from now on
                Log("Plugin has no DUMPBIN (old MiniGeckou). Using the slower text DUMP.");
            }
            return await DumpBytesTextAsync(start, length, timeoutMs);
        }

        // Returns null when the plugin doesn't know DUMPBIN.
        private async Task<DumpReply> DumpBytesBinaryAsync(uint start, uint length, int timeoutMs)
        {
            if (!memoryConnected) throw new InvalidOperationException("Connect to the Mambo plugin first.");
            string ip = txtIp.Text.Trim();
            int port = (int)numPort.Value;
            string command = "DUMPBIN " + start.ToString("X8", CultureInfo.InvariantCulture) + " " + length.ToString("X8", CultureInfo.InvariantCulture) + "\n";

            DumpReply result = await Task.Run(delegate
            {
                using (var client = new TcpClient())
                {
                    client.ReceiveBufferSize = 1 << 20;
                    var connectTask = client.ConnectAsync(ip, port);
                    if (!connectTask.Wait(timeoutMs)) throw new TimeoutException("Connect timeout.");
                    client.ReceiveTimeout = timeoutMs;
                    client.SendTimeout = 3000;

                    using (NetworkStream stream = client.GetStream())
                    {
                        byte[] request = Encoding.ASCII.GetBytes(command);
                        stream.Write(request, 0, request.Length);
                        stream.Flush();

                        // Header line, read byte by byte so no data bytes get eaten.
                        var header = new StringBuilder();
                        while (header.Length < 512)
                        {
                            int b = stream.ReadByte();
                            if (b < 0) break;
                            if (b == '\n') break;
                            if (b != '\r') header.Append((char)b);
                        }
                        string h = header.ToString().Trim();
                        if (h.StartsWith("ERR BAD_COMMAND", StringComparison.OrdinalIgnoreCase) || h.Length == 0) return null;
                        if (!h.StartsWith("OK DUMPBIN", StringComparison.OrdinalIgnoreCase)) return new DumpReply { Bytes = new byte[0], Error = h };

                        var data = new byte[length];
                        int got = 0;
                        while (got < data.Length)
                        {
                            int n = stream.Read(data, got, data.Length - got);
                            if (n <= 0) break;
                            got += n;
                        }
                        if (got < data.Length)
                        {
                            var part = new byte[got];
                            Buffer.BlockCopy(data, 0, part, 0, got);
                            data = part;
                        }
                        return new DumpReply { Bytes = data, Error = null };
                    }
                }
            });

            if (result != null && pluginHasDumpBin == null)
            {
                pluginHasDumpBin = true;
                Log("Plugin supports DUMPBIN: memory reads now use the fast binary mode.");
            }
            return result;
        }

        // ------------------------------------------------------------------ SEARCHRANGE (quick first scan)

        // Returns true when the quick search handled the First Scan.
        private async Task<bool> TryQuickSearchAsync(string mode, SearchFilter filter, uint start, uint end, string startText, string endText)
        {
            if (pluginHasSearchRange == false) return false;
            if (mode != "Exact Value" && mode != "Greater Than" && mode != "Less Than" && mode != "Between") return false;
            if (filter.Type != "Float" && filter.Type != "Hex" && filter.Type != "Dec") return false;

            string type, min, max;
            if (filter.Type == "Float")
            {
                type = "F32";
                string v1 = FloatText(filter.V1), v2 = FloatText(filter.V2);
                if (mode == "Exact Value") { min = v1; max = v1; }
                else if (mode == "Greater Than") { min = v1; max = "inf"; }
                else if (mode == "Less Than") { min = "-inf"; max = v1; }
                else { min = v1; max = v2; }
            }
            else
            {
                type = "U32";
                string v1 = filter.V1.ToString("X8"), v2 = filter.V2.ToString("X8");
                if (mode == "Exact Value") { min = v1; max = v1; }
                else if (mode == "Greater Than") { min = v1; max = "FFFFFFFF"; }
                else if (mode == "Less Than") { min = "00000000"; max = v1; }
                else { min = v1; max = v2; }
            }

            string cmd = "SEARCHRANGE " + start.ToString("X8") + " " + end.ToString("X8") + " " + min + " " + max + " " + type + " " +
                         (SearchListThreshold + 1).ToString(CultureInfo.InvariantCulture);
            Log("Quick search on the Wii U: " + cmd);
            SetProgress(progressSearch, lblSearchProgress, 0, "Quick search on the Wii U...");

            List<string> lines;
            try
            {
                lines = await SendLinesAsync(cmd, "END MATCHES", 600000);
            }
            catch (Exception ex)
            {
                Log("Quick search failed (" + ex.Message + "). Doing the normal scan instead.");
                return false;
            }

            if (lines.Count == 0 || lines[0].StartsWith("ERR BAD_COMMAND", StringComparison.OrdinalIgnoreCase))
            {
                pluginHasSearchRange = false;
                Log("Plugin has no SEARCHRANGE (old MiniGeckou). Using the normal scan.");
                return false;
            }
            if (!lines[0].StartsWith("OK SEARCHRANGE", StringComparison.OrdinalIgnoreCase))
            {
                Log("Quick search: " + lines[0] + ". Doing the normal scan instead.");
                return false;
            }
            pluginHasSearchRange = true;
            if (lines.Contains("LIMIT"))
            {
                Log("Quick search found more than " + SearchListThreshold.ToString("N0", CultureInfo.InvariantCulture) + " matches. Doing the normal scan instead.");
                return false;
            }

            ClearSearchState();
            DeleteOldSearchTempFiles();
            for (int i = 1; i < lines.Count; i++)
            {
                string l = lines[i];
                if (l.Length < 17 || l.StartsWith("END", StringComparison.Ordinal)) continue;
                uint addr, value;
                if (!uint.TryParse(l.Substring(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out addr)) continue;
                if (!uint.TryParse(l.Substring(9, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)) continue;
                if (!filter.Match(value, 0)) continue; // strict > / < and exact bit match
                searchResults.Add(new SearchResultItem { Address = addr, Value = value, OldValue = 0, HasOldValue = false });
            }

            long maxKeep = GetMaxResults(numSearchMax);
            if (maxKeep > 0 && searchResults.Count > maxKeep) searchResults.RemoveRange((int)maxKeep, searchResults.Count - (int)maxKeep);

            searchActive = true;
            searchBigMode = false;
            searchStartAddr = start;
            searchEndAddr = end;
            searchRangeStartText = startText;
            searchRangeEndText = endText;
            FinishSearchPass(mode + " (quick search on the Wii U)", false);
            return true;
        }

        private static string FloatText(uint bits)
        {
            float f = BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
            if (float.IsPositiveInfinity(f)) return "inf";
            if (float.IsNegativeInfinity(f)) return "-inf";
            return f.ToString("R", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------ Detect Code Area (MODULES / MEMMAP)

        private async Task CodeDetectAreaAsync()
        {
            List<string> lines = await SendLinesAsync("MODULES", "END MODULES", 15000);
            if (lines.Count > 0 && lines[0].StartsWith("OK MODULES", StringComparison.OrdinalIgnoreCase))
            {
                uint bestStart = 0, bestEnd = 0;
                string bestName = null;
                foreach (string l in lines)
                {
                    string[] p = l.Split(' ');
                    if (p.Length < 9 || p[1] != "TEXT") continue;
                    uint ta, ts;
                    if (!uint.TryParse(p[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ta)) continue;
                    if (!uint.TryParse(p[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ts)) continue;
                    Log("Module " + p[0] + ": code " + ta.ToString("X8") + "-" + (ta + ts).ToString("X8") + "  data " + p[5] + " (" + p[6] + " bytes)");
                    if (p[0].EndsWith(".rpx", StringComparison.OrdinalIgnoreCase) && ts > 0 && (bestName == null || ts > bestEnd - bestStart))
                    {
                        bestName = p[0];
                        bestStart = ta;
                        bestEnd = ta + ts;
                    }
                }
                if (bestName != null)
                {
                    CodeSetArea(bestStart, bestEnd, "the game's main program " + bestName);
                    return;
                }
                Log("Detect Code Area: no .rpx module in the list, trying the memory map.");
            }
            else if (lines.Count > 0)
            {
                Log("Detect Code Area: MODULES -> " + lines[0] + ". Trying the memory map.");
            }

            List<string> map = await SendLinesAsync("MEMMAP", "END MEMMAP", 15000);
            if (map.Count == 0 || !map[0].StartsWith("OK MEMMAP", StringComparison.OrdinalIgnoreCase))
            {
                Log("Detect Code Area needs the new MiniGeckou Server v5 plugin" + (map.Count > 0 ? " (" + map[0] + ")" : "") + ".");
                return;
            }
            uint best0 = 0, best1 = 0;
            foreach (string l in map)
            {
                string[] p = l.Split(' ');
                uint a, b;
                if (p.Length < 2 || !uint.TryParse(p[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a) ||
                    !uint.TryParse(p[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b)) continue;
                Log("Readable memory: " + a.ToString("X8") + "-" + b.ToString("X8"));
                uint s = Math.Max(a, 0x02000000u), e = Math.Min(b, 0x10000000u);
                if (e > s && e - s > best1 - best0) { best0 = s; best1 = e; }
            }
            if (best1 > best0) CodeSetArea(best0, best1, "the biggest readable part of the code area");
            else Log("Detect Code Area: no readable memory found in 02000000-10000000.");
        }

        private void CodeSetArea(uint start, uint end, string what)
        {
            start &= ~0xFFFu;
            end = (end + 0xFFFu) & ~0xFFFu;
            if (end - start > 0x0E000000) end = start + 0x0E000000;
            txtCodeStart.Text = start.ToString("X8");
            txtCodeEnd.Text = end.ToString("X8");
            Log("Code area set to " + start.ToString("X8") + "-" + end.ToString("X8") + " (" + ((end - start) / 1024 / 1024) + " MB, " + what + "). Click Load Code.");
        }
    }
}
