using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mambo
{
    // v17.1 search engine.
    //
    // "Big mode":  used while there are more than SearchListThreshold candidates.
    //              RAM holds only 1 bit per address (still a candidate yes/no).
    //              The old values live in a temp file on disk (raw bytes of the whole range).
    //              A 256 MB range costs 8 MB of RAM instead of several GB.
    // "List mode": used once the candidates fit in SearchListThreshold.
    //              The candidates are the normal searchResults list, and Next Scan only
    //              reads the memory around those addresses, so it is much faster.
    //
    // Next Scan now always filters the current results, for every search type
    // (Exact / Between / Decreased / ...), so you can mix them freely.
    public sealed partial class Form1
    {
        private const int SearchListThreshold = 1000000;
        private const ulong SearchMergeGapBytes = 0x8000;

        private bool searchActive;
        private bool searchBusy;
        private bool searchBigMode;
        private bool searchCleanupHooked;
        private uint searchStartAddr, searchEndAddr;
        private string searchRangeStartText, searchRangeEndText;
        private ulong[] searchBits;
        private long searchBigCount;
        private string searchSnapshotPath;

        // ------------------------------------------------------------------ filter

        private sealed class SearchFilter
        {
            public string Mode;
            public string Type;
            public uint V1;
            public uint V2;

            public bool Match(uint value, uint oldValue)
            {
                switch (Mode)
                {
                    case "Exact Value": return value == V1;
                    case "Greater Than": return CompareSearchValues(value, V1, Type) > 0;
                    case "Less Than": return CompareSearchValues(value, V1, Type) < 0;
                    case "Between": return CompareSearchValues(value, V1, Type) >= 0 && CompareSearchValues(value, V2, Type) <= 0;
                    case "Changed Value": return value != oldValue;
                    case "Unchanged Value": return value == oldValue;
                    case "Increased Value": return CompareSearchValues(value, oldValue, Type) > 0;
                    case "Decreased Value": return CompareSearchValues(value, oldValue, Type) < 0;
                    default: return true; // Unknown Initial Value: keep everything, just refresh the values
                }
            }
        }

        private static bool IsCompareMode(string mode)
        {
            return mode == "Changed Value" || mode == "Unchanged Value" || mode == "Increased Value" || mode == "Decreased Value";
        }

        private SearchFilter BuildSearchFilter(string mode)
        {
            string type = Convert.ToString(cmbSearchType.SelectedItem);
            var filter = new SearchFilter { Mode = mode, Type = type };

            bool usesValue = mode == "Exact Value" || mode == "Greater Than" || mode == "Less Than" || mode == "Between";
            if (usesValue) filter.V1 = ParseSearchTypedValue(txtSearchValue.Text, type);
            if (mode == "Between")
            {
                filter.V2 = ParseSearchTypedValue(txtSearchValue2.Text, type);
                if (CompareSearchValues(filter.V1, filter.V2, type) > 0)
                {
                    uint temp = filter.V1;
                    filter.V1 = filter.V2;
                    filter.V2 = temp;
                }
            }

            return filter;
        }

        // ------------------------------------------------------------------ buttons

        private async Task SearchAsync()
        {
            await SearchExactAsync();
        }

        private async Task SearchExactAsync()
        {
            await RunSearchGuardedAsync(delegate { return SearchStartNewAsync("Exact Value"); });
        }

        private async Task SearchFirstScanAsync()
        {
            string mode = Convert.ToString(cmbSearchMode.SelectedItem);
            await RunSearchGuardedAsync(delegate { return SearchStartNewAsync(mode); });
        }

        private async Task SearchNextScanAsync()
        {
            string mode = Convert.ToString(cmbSearchMode.SelectedItem);
            await RunSearchGuardedAsync(async delegate
            {
                if (!searchActive)
                {
                    Log("No search running yet, so this Next Scan works as a First Scan.");
                    await SearchStartNewAsync(mode);
                    return;
                }

                string startText = CleanHex(txtSearchStart.Text);
                string endText = CleanHex(txtSearchEnd.Text);
                if (!string.Equals(startText, searchRangeStartText, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(endText, searchRangeEndText, StringComparison.OrdinalIgnoreCase))
                {
                    Log("Next Scan failed: range changed. Click Reset Scan, then First Scan again.");
                    return;
                }

                SearchFilter filter = BuildSearchFilter(mode);
                searchCancelRequested = false;

                if (searchBigMode) await SearchFilterBigAsync(filter);
                else await SearchFilterListAsync(filter);
            });
        }

        private async Task RunSearchGuardedAsync(Func<Task> work)
        {
            if (!memoryConnected)
            {
                Log("Search: NOT CONNECTED. Click Connect first (a search without a connection finds nothing).");
                SetProgress(progressSearch, lblSearchProgress, 0, "Not connected");
                return;
            }
            if (searchBusy)
            {
                Log("A scan is already running. Wait for it, or click Stop Scan.");
                return;
            }

            searchBusy = true;
            try
            {
                await work();
            }
            finally
            {
                searchBusy = false;
            }
        }

        private void ResetSearchSnapshot()
        {
            if (searchBusy)
            {
                searchCancelRequested = true;
                Log("Stopping the running scan first. Click Reset Scan again when it has stopped.");
                return;
            }

            ClearSearchState();
            searchCancelRequested = false;
            SetProgress(progressSearch, lblSearchProgress, 0, "Idle");
            Log("Search snapshot and results cleared.");
        }

        private void ClearSearchState()
        {
            DeleteSearchSnapshotFile();
            searchActive = false;
            searchBigMode = false;
            searchBits = null;
            searchBigCount = 0;
            searchRangeStartText = null;
            searchRangeEndText = null;
            ClearSearchResults();
        }

        private void DeleteSearchSnapshotFile()
        {
            if (string.IsNullOrEmpty(searchSnapshotPath)) return;
            try { if (File.Exists(searchSnapshotPath)) File.Delete(searchSnapshotPath); }
            catch (Exception ex) { DebugWrite("SEARCH TEMP DELETE", ex.ToString()); }
            searchSnapshotPath = null;
        }

        private static void DeleteOldSearchTempFiles()
        {
            try
            {
                foreach (string file in Directory.GetFiles(Path.GetTempPath(), "Mambo_search_*.bin"))
                {
                    try { File.Delete(file); } catch { } // still in use by another Mambo window
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ first scan

        private async Task SearchStartNewAsync(string mode)
        {
            string startText = CleanHex(txtSearchStart.Text);
            string endText = CleanHex(txtSearchEnd.Text);
            if (!IsEightHex(startText) || !IsEightHex(endText))
            {
                Log("Search failed: start and end must be 8 hex digits.");
                return;
            }

            uint start = ParseHexUInt(startText) & ~3u;
            uint endRaw = ParseHexUInt(endText);
            if (endRaw <= start || endRaw - start < 4)
            {
                Log("Search failed: end address must be at least 4 bytes higher than start address.");
                return;
            }
            uint end = start + ((endRaw - start) & ~3u);

            if (IsCompareMode(mode))
            {
                Log(mode + " needs an earlier scan to compare with, so this First Scan just saves every value (same as Unknown Initial Value). Use Next Scan with " + mode + " after the value has changed.");
                mode = "Unknown Initial Value";
            }

            SearchFilter filter = BuildSearchFilter(mode);

            // New plugin: value searches run on the Wii U itself (seconds instead of minutes).
            searchCancelRequested = false;
            if (await TryQuickSearchAsync(mode, filter, start, end, startText, endText)) return;

            ClearSearchState();
            DeleteOldSearchTempFiles();
            if (!searchCleanupHooked)
            {
                searchCleanupHooked = true;
                Application.ApplicationExit += delegate { DeleteSearchSnapshotFile(); };
            }

            searchCancelRequested = false;
            long words = (long)(end - start) / 4;
            var bits = new ulong[(words + 63) / 64];
            string path = Path.Combine(Path.GetTempPath(), "Mambo_search_" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ".bin");
            searchSnapshotPath = path;

            uint chunk = GetSearchChunkLength();
            long count = 0;
            bool ok = true;

            Log("First Scan (" + mode + ", " + filter.Type + ") " + start.ToString("X8") + " - " + end.ToString("X8") + ". Old values are kept in a temp file, not in RAM.");
            SetProgress(progressSearch, lblSearchProgress, 0, "First scan 0%");

            try
            {
                using (var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 20))
                {
                    fs.SetLength(end - start);
                    uint cur = start;

                    while (cur < end)
                    {
                        if (searchCancelRequested)
                        {
                            Log("First Scan stopped. Nothing was kept.");
                            ok = false;
                            break;
                        }

                        uint len = Math.Min(chunk, end - cur);
                        byte[] bytes = await TryDumpForSearchAsync(cur, len, 120000);
                        if (bytes == null)
                        {
                            // v17.4: empty (unmapped) memory is skipped instead of stopping the whole scan.
                            Log("Skipped " + cur.ToString("X8") + "-" + (cur + len).ToString("X8") + " (memory can't be read there).");
                            cur += len;
                            UpdateRangeProgress(progressSearch, lblSearchProgress, start, end, cur, "First scan");
                            continue;
                        }

                        int usable = Math.Min(bytes.Length, (int)len) & ~3;
                        fs.Position = cur - start;
                        fs.Write(bytes, 0, usable);

                        long baseWord = (long)(cur - start) / 4;
                        for (int off = 0; off < usable; off += 4)
                        {
                            if (filter.Match(ReadUInt32BE(bytes, off), 0))
                            {
                                long w = baseWord + off / 4;
                                bits[w >> 6] |= 1UL << (int)(w & 63);
                                count++;
                            }
                        }

                        cur += len;
                        UpdateRangeProgress(progressSearch, lblSearchProgress, start, end, cur, "First scan");
                        PumpUi();
                    }
                }
            }
            catch (Exception ex)
            {
                Log("First Scan failed: " + ex.Message);
                DebugWrite("SEARCH FIRST SCAN", ex.ToString());
                ok = false;
            }

            if (!ok)
            {
                ClearSearchState();
                SetProgress(progressSearch, lblSearchProgress, 0, "Stopped");
                return;
            }

            searchActive = true;
            searchBigMode = true;
            searchStartAddr = start;
            searchEndAddr = end;
            searchRangeStartText = startText;
            searchRangeEndText = endText;
            searchBits = bits;
            searchBigCount = count;

            FinishSearchPass(mode, false);
        }

        // ------------------------------------------------------------------ next scan, big mode

        private async Task SearchFilterBigAsync(SearchFilter filter)
        {
            uint start = searchStartAddr;
            uint end = searchEndAddr;
            uint chunk = GetSearchChunkLength();
            ulong[] bits = searchBits;
            bool stopped = false;
            byte[] oldBuf = new byte[chunk];

            Log("Next Scan (" + filter.Mode + ", " + filter.Type + ") on " + searchBigCount.ToString("N0", CultureInfo.InvariantCulture) + " candidates.");
            SetProgress(progressSearch, lblSearchProgress, 0, "Next scan 0%");

            try
            {
                using (var fs = new FileStream(searchSnapshotPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1 << 20))
                {
                    uint cur = start;
                    while (cur < end)
                    {
                        if (searchCancelRequested) { stopped = true; break; }

                        uint len = Math.Min(chunk, end - cur);
                        long baseWord = (long)(cur - start) / 4;
                        int wordCount = (int)(len / 4);

                        // No candidates left in this part: don't even read it from the Wii U.
                        if (!AnyBitsSet(bits, baseWord, wordCount))
                        {
                            cur += len;
                            UpdateRangeProgress(progressSearch, lblSearchProgress, start, end, cur, "Next scan");
                            continue;
                        }

                        byte[] bytes = await TryDumpForSearchAsync(cur, len, 120000);
                        if (bytes == null)
                        {
                            // v17.4: unreadable part: drop its candidates and go on.
                            for (int i = 0; i < wordCount; i++)
                            {
                                long w = baseWord + i;
                                bits[w >> 6] &= ~(1UL << (int)(w & 63));
                            }
                            Log("Skipped " + cur.ToString("X8") + "-" + (cur + len).ToString("X8") + " (memory can't be read there).");
                            cur += len;
                            UpdateRangeProgress(progressSearch, lblSearchProgress, start, end, cur, "Next scan");
                            continue;
                        }

                        int usable = Math.Min(bytes.Length, (int)len) & ~3;
                        fs.Position = cur - start;
                        fs.ReadExactly(oldBuf, 0, wordCount * 4);

                        for (int i = 0; i < wordCount; i++)
                        {
                            long w = baseWord + i;
                            ulong mask = 1UL << (int)(w & 63);
                            if ((bits[w >> 6] & mask) == 0) continue;

                            int off = i * 4;
                            if (off >= usable || !filter.Match(ReadUInt32BE(bytes, off), ReadUInt32BE(oldBuf, off)))
                                bits[w >> 6] &= ~mask;
                        }

                        // The values read now become the "old" values for the next scan.
                        fs.Position = cur - start;
                        fs.Write(bytes, 0, usable);

                        cur += len;
                        UpdateRangeProgress(progressSearch, lblSearchProgress, start, end, cur, "Next scan");
                        PumpUi();
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Next Scan failed: " + ex.Message + " The rest of the range was not filtered.");
                DebugWrite("SEARCH NEXT SCAN BIG", ex.ToString());
                stopped = true;
            }

            searchBigCount = CountBits(bits);
            FinishSearchPass(filter.Mode, stopped);
        }

        // ------------------------------------------------------------------ next scan, list mode

        private async Task SearchFilterListAsync(SearchFilter filter)
        {
            var items = new List<SearchResultItem>(searchResults);
            var kept = new List<SearchResultItem>();
            uint chunk = GetSearchChunkLength();
            bool stopped = false;
            int i = 0;

            Log("Next Scan (" + filter.Mode + ", " + filter.Type + ") on " + items.Count.ToString("N0", CultureInfo.InvariantCulture) + " results.");
            SetProgress(progressSearch, lblSearchProgress, 0, "Next scan 0%");

            try
            {
                while (i < items.Count)
                {
                    if (searchCancelRequested) { stopped = true; break; }

                    // Read nearby results with one DUMP instead of one DUMP each.
                    ulong blockStart = items[i].Address;
                    ulong blockEnd = blockStart + 4;
                    int j = i;
                    while (j + 1 < items.Count)
                    {
                        ulong next = items[j + 1].Address;
                        if (next < blockEnd) { j++; continue; }
                        if (next + 4 - blockStart > chunk) break;
                        if (next - blockEnd > SearchMergeGapBytes) break;
                        j++;
                        blockEnd = next + 4;
                    }

                    byte[] bytes = await TryDumpForSearchAsync((uint)blockStart, (uint)(blockEnd - blockStart), 60000);
                    if (bytes == null)
                    {
                        Log("Reading " + ((uint)blockStart).ToString("X8") + " failed. The remaining results were kept without filtering.");
                        stopped = true;
                        break;
                    }

                    for (int k = i; k <= j; k++)
                    {
                        SearchResultItem item = items[k];
                        long off = (long)item.Address - (long)blockStart;
                        if (off < 0 || off + 4 > bytes.Length) continue;

                        uint value = ReadUInt32BE(bytes, (int)off);
                        if (filter.Match(value, item.Value))
                            kept.Add(new SearchResultItem { Address = item.Address, Value = value, OldValue = item.Value, HasOldValue = true });
                    }

                    i = j + 1;
                    SetProgress(progressSearch, lblSearchProgress, (int)((long)i * 100 / items.Count), "Next scan " + ((long)i * 100 / items.Count).ToString(CultureInfo.InvariantCulture) + "%");
                    PumpUi();
                }
            }
            catch (Exception ex)
            {
                Log("Next Scan failed: " + ex.Message + " The remaining results were kept without filtering.");
                DebugWrite("SEARCH NEXT SCAN LIST", ex.ToString());
                stopped = true;
            }

            // Anything not checked (stopped / read error) stays as it was.
            for (int k = i; k < items.Count; k++) kept.Add(items[k]);

            long max = GetMaxResults(numSearchMax);
            if (max > 0 && kept.Count > max) kept.RemoveRange((int)max, kept.Count - (int)max);

            searchResults.Clear();
            searchResults.AddRange(kept);
            FinishSearchPass(filter.Mode, stopped);
        }

        // ------------------------------------------------------------------ shared

        private void FinishSearchPass(string mode, bool stopped)
        {
            if (searchBigMode) TrySwitchToListMode();

            RefreshSearchResultsGridCount();

            long left = searchBigMode ? searchBigCount : searchResults.Count;
            string leftText = left.ToString("N0", CultureInfo.InvariantCulture);
            string state = stopped ? "Stopped" : "Done";

            if (searchBigMode)
            {
                SetProgress(progressSearch, lblSearchProgress, stopped ? progressSearch.Value : 100, state + ": " + leftText + " left");
                Log(mode + " " + state.ToLowerInvariant() + ". " + leftText + " candidates left. Too many to list; keep scanning, the list appears below " + SearchListThreshold.ToString("N0", CultureInfo.InvariantCulture) + ".");
            }
            else
            {
                SetProgress(progressSearch, lblSearchProgress, stopped ? progressSearch.Value : 100, state + ": " + leftText + " results");
                Log(mode + " " + state.ToLowerInvariant() + ". Results: " + leftText + ".");
            }

            if (left == 0) Log("No results left. Click Reset Scan and try another value type (Float / Hex) or range.");
        }

        private void TrySwitchToListMode()
        {
            long max = GetMaxResults(numSearchMax);
            bool fits = searchBigCount <= SearchListThreshold;
            bool capped = max > 0 && max <= SearchListThreshold;
            if (!fits && !capped) return;

            long limit = fits ? searchBigCount : max;
            if (max > 0 && max < limit) limit = max;

            searchResults.Clear();
            uint start = searchStartAddr;
            long totalBytes = (long)(searchEndAddr - start);
            uint chunk = GetSearchChunkLength();
            byte[] buf = new byte[chunk];
            ulong[] bits = searchBits;

            using (var fs = new FileStream(searchSnapshotPath, FileMode.Open, FileAccess.Read, FileShare.None, 1 << 20))
            {
                long pos = 0;
                while (pos < totalBytes && searchResults.Count < limit)
                {
                    int len = (int)Math.Min(chunk, totalBytes - pos);
                    long baseWord = pos / 4;
                    int wordCount = len / 4;

                    if (AnyBitsSet(bits, baseWord, wordCount))
                    {
                        fs.Position = pos;
                        fs.ReadExactly(buf, 0, len);
                        for (int i = 0; i < wordCount && searchResults.Count < limit; i++)
                        {
                            long w = baseWord + i;
                            if ((bits[w >> 6] & (1UL << (int)(w & 63))) == 0) continue;
                            searchResults.Add(new SearchResultItem { Address = start + (uint)(w * 4), Value = ReadUInt32BE(buf, i * 4), OldValue = 0, HasOldValue = false });
                        }
                    }

                    pos += len;
                }
            }

            searchBigMode = false;
            searchBits = null;
            searchBigCount = 0;
            DeleteSearchSnapshotFile();
            Log("Switched to the result list: Next Scan now only reads around these addresses, so it is much faster.");
        }

        private async Task<byte[]> TryDumpForSearchAsync(uint start, uint length, int timeoutMs)
        {
            try
            {
                return await DumpChunkBytesAsync(start, length, timeoutMs);
            }
            catch (Exception ex)
            {
                Log("DUMP " + start.ToString("X8") + " failed: " + ex.Message);
                return null;
            }
        }

        private static bool AnyBitsSet(ulong[] bits, long firstBit, int count)
        {
            if (count <= 0) return false;
            long last = firstBit + count - 1;
            long firstWord = firstBit >> 6;
            long lastWord = last >> 6;

            for (long w = firstWord; w <= lastWord; w++)
            {
                ulong v = bits[w];
                if (w == firstWord) v &= ulong.MaxValue << (int)(firstBit & 63);
                if (w == lastWord && (last & 63) != 63) v &= (1UL << (int)((last & 63) + 1)) - 1;
                if (v != 0) return true;
            }

            return false;
        }

        private static long CountBits(ulong[] bits)
        {
            long total = 0;
            for (int i = 0; i < bits.Length; i++) total += BitOperations.PopCount(bits[i]);
            return total;
        }

        // ------------------------------------------------------------------ fast DUMP

        // The old DUMP reader rebuilt the whole reply text after every network read and searched it again,
        // which gets slower and slower as the reply grows (a 16 MB chunk is about 32 MB of hex text).
        // This one parses the hex as it arrives, straight into a byte array.
        private sealed class DumpReply
        {
            public byte[] Bytes;
            public string Error;
        }

        private async Task<DumpReply> DumpBytesTextAsync(uint start, uint length, int timeoutMs)
        {
            if (!memoryConnected)
                throw new InvalidOperationException("Connect to the Mambo plugin first.");

            string ip = txtIp.Text.Trim();
            int port = (int)numPort.Value;
            string command = "DUMP " + start.ToString("X8", CultureInfo.InvariantCulture) + " " + length.ToString("X8", CultureInfo.InvariantCulture) + "\n";

            return await Task.Run(delegate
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

                        var parser = new DumpStreamParser((int)Math.Min(length, (uint)int.MaxValue));
                        var buffer = new byte[1 << 16];

                        while (!parser.Done)
                        {
                            int read = stream.Read(buffer, 0, buffer.Length);
                            if (read <= 0) break;
                            parser.Feed(buffer, read);
                        }

                        parser.Finish();
                        return new DumpReply { Bytes = parser.GetBytes(), Error = parser.Error };
                    }
                }
            });
        }

        private sealed class DumpStreamParser
        {
            private byte[] output;
            private int outPos;
            private byte[] line = new byte[1 << 16];
            private int lineLen;

            public bool Done;
            public string Error;

            public DumpStreamParser(int expectedBytes)
            {
                output = new byte[Math.Max(expectedBytes, 16)];
            }

            public void Feed(byte[] buffer, int count)
            {
                for (int p = 0; p < count && !Done; p++)
                {
                    byte b = buffer[p];
                    if (b == (byte)'\n')
                    {
                        ProcessLine();
                        lineLen = 0;
                        continue;
                    }

                    if (lineLen == line.Length) Array.Resize(ref line, line.Length * 2);
                    line[lineLen++] = b;
                }

                // Footer without a trailing newline (the old reader accepted that too).
                if (!Done && lineLen >= 9 && (line[0] == (byte)'E' || line[0] == (byte)'e') && LineContains("END BYTES "))
                    Done = true;
            }

            public void Finish()
            {
                if (!Done && lineLen > 0) ProcessLine();
                lineLen = 0;
            }

            public byte[] GetBytes()
            {
                if (outPos == output.Length) return output;
                var result = new byte[outPos];
                Buffer.BlockCopy(output, 0, result, 0, outPos);
                return result;
            }

            private void ProcessLine()
            {
                int len = lineLen;
                if (len > 0 && line[len - 1] == (byte)'\r') len--;
                if (len == 0) return;

                if (len >= 5 && line[0] == (byte)'D' && line[1] == (byte)'A' && line[2] == (byte)'T' && line[3] == (byte)'A' && line[4] == (byte)' ')
                {
                    int hi = -1;
                    for (int i = 5; i < len; i++)
                    {
                        int n = HexNibble(line[i]);
                        if (n < 0) continue;
                        if (hi < 0) { hi = n; continue; }

                        if (outPos == output.Length) Array.Resize(ref output, output.Length * 2);
                        output[outPos++] = (byte)((hi << 4) | n);
                        hi = -1;
                    }
                    return;
                }

                if (len >= 3 && (line[0] | 0x20) == 'e' && (line[1] | 0x20) == 'r' && (line[2] | 0x20) == 'r')
                {
                    Error = Encoding.ASCII.GetString(line, 0, len).Trim();
                    Done = true;
                    return;
                }

                lineLen = len;
                if (LineContains("END BYTES ")) Done = true;
            }

            private bool LineContains(string text)
            {
                int n = text.Length;
                for (int s = 0; s + n <= lineLen; s++)
                {
                    int k = 0;
                    while (k < n && char.ToUpperInvariant((char)line[s + k]) == text[k]) k++;
                    if (k == n) return true;
                }
                return false;
            }

            private static int HexNibble(byte c)
            {
                if (c >= (byte)'0' && c <= (byte)'9') return c - (byte)'0';
                if (c >= (byte)'A' && c <= (byte)'F') return c - (byte)'A' + 10;
                if (c >= (byte)'a' && c <= (byte)'f') return c - (byte)'a' + 10;
                return -1;
            }
        }
    }
}
