using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mambo
{
    internal sealed class FtpIiuClient
    {
        private readonly string host;
        private readonly int port;
        private readonly int timeoutMs;

        public FtpIiuClient(string host, int port, int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("FTP host is required.", nameof(host));
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));

            this.host = host.Trim();
            this.port = port;
            this.timeoutMs = Math.Max(1000, timeoutMs);
        }

        public async Task TestConnectionAsync(CancellationToken cancellationToken)
        {
            using (FtpSession session = await OpenSessionAsync(cancellationToken))
            {
                FtpResponse response = await session.SendCommandAsync("PWD", cancellationToken);
                EnsureExpected(response, 257);
                await session.TryQuitAsync();
            }
        }

        public async Task<List<FtpDirectoryEntry>> ListDirectoryAsync(string remotePath, CancellationToken cancellationToken)
        {
            remotePath = NormalizeRemotePath(remotePath);
            using (FtpSession session = await OpenSessionAsync(cancellationToken))
            {
                await session.SetBinaryModeAsync(cancellationToken);
                using (TcpClient dataClient = await session.OpenPassiveDataClientAsync(cancellationToken))
                {
                    FtpResponse preliminary = await session.SendCommandAsync("MLSD " + remotePath, cancellationToken);
                    EnsurePreliminary(preliminary);

                    var entries = new List<FtpDirectoryEntry>();
                    using (NetworkStream dataStream = dataClient.GetStream())
                    using (var reader = new StreamReader(dataStream, new UTF8Encoding(false), true, 16384, false))
                    {
                        while (true)
                        {
                            string line = await ReadLineWithTimeoutAsync(reader, timeoutMs, cancellationToken);
                            if (line == null) break;
                            FtpDirectoryEntry entry = ParseMlsdLine(remotePath, line);
                            if (entry != null) entries.Add(entry);
                        }
                    }

                    FtpResponse complete = await session.ReadResponseAsync(cancellationToken);
                    EnsureTransferComplete(complete);

                    entries.Sort(delegate(FtpDirectoryEntry a, FtpDirectoryEntry b)
                    {
                        if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    });

                    await session.TryQuitAsync();
                    return entries;
                }
            }
        }

        public async Task<byte[]> DownloadFileBytesAsync(string remotePath, CancellationToken cancellationToken)
        {
            using (var memory = new MemoryStream())
            {
                await DownloadFileAsync(remotePath, memory, -1, null, cancellationToken);
                return memory.ToArray();
            }
        }

        public async Task DownloadFileAsync(
            string remotePath,
            Stream destination,
            long expectedLength,
            IProgress<long> progress,
            CancellationToken cancellationToken)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (!destination.CanWrite) throw new ArgumentException("The destination stream must be writable.", nameof(destination));

            remotePath = NormalizeRemotePath(remotePath);
            using (FtpSession session = await OpenSessionAsync(cancellationToken))
            {
                await session.SetBinaryModeAsync(cancellationToken);
                using (TcpClient dataClient = await session.OpenPassiveDataClientAsync(cancellationToken))
                {
                    FtpResponse preliminary = await session.SendCommandAsync("RETR " + remotePath, cancellationToken);
                    EnsurePreliminary(preliminary);

                    long total = 0;
                    byte[] buffer = new byte[128 * 1024];
                    using (NetworkStream dataStream = dataClient.GetStream())
                    {
                        while (true)
                        {
                            int read = await ReadWithTimeoutAsync(dataStream, buffer, timeoutMs, cancellationToken);
                            if (read <= 0) break;
                            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            total += read;
                            if (progress != null) progress.Report(total);
                        }
                    }

                    FtpResponse complete = await session.ReadResponseAsync(cancellationToken);
                    EnsureTransferComplete(complete);

                    if (expectedLength >= 0 && total != expectedLength)
                    {
                        throw new EndOfStreamException(
                            "FTPiiU transferred " + total.ToString(CultureInfo.InvariantCulture) +
                            " bytes, but the directory listing reported " + expectedLength.ToString(CultureInfo.InvariantCulture) + " bytes.");
                    }

                    await session.TryQuitAsync();
                }
            }
        }

        private async Task<FtpSession> OpenSessionAsync(CancellationToken cancellationToken)
        {
            var client = new TcpClient();
            try
            {
                await ConnectWithTimeoutAsync(client, host, port, timeoutMs, cancellationToken);
                var session = new FtpSession(client, host, timeoutMs);
                FtpResponse greeting = await session.ReadResponseAsync(cancellationToken);
                EnsureExpected(greeting, 220);

                FtpResponse user = await session.SendCommandAsync("USER anonymous", cancellationToken);
                if (user.Code == 331)
                {
                    FtpResponse pass = await session.SendCommandAsync("PASS anonymous@", cancellationToken);
                    EnsureExpected(pass, 230);
                }
                else
                {
                    EnsureExpected(user, 230);
                }

                return session;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private static FtpDirectoryEntry ParseMlsdLine(string parentPath, string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            int separator = line.IndexOf(' ');
            if (separator <= 0 || separator >= line.Length - 1) return null;

            string factsText = line.Substring(0, separator).Trim();
            string name = line.Substring(separator + 1).Trim();
            if (!IsSafeName(name)) return null;

            bool isDirectory = false;
            bool isFile = false;
            long size = -1;
            bool hasSize = false;
            string[] facts = factsText.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string fact in facts)
            {
                int equals = fact.IndexOf('=');
                if (equals <= 0) continue;
                string key = fact.Substring(0, equals).Trim();
                string value = fact.Substring(equals + 1).Trim();

                if (key.Equals("type", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.Equals("dir", StringComparison.OrdinalIgnoreCase)) isDirectory = true;
                    else if (value.Equals("file", StringComparison.OrdinalIgnoreCase)) isFile = true;
                    else if (value.Equals("cdir", StringComparison.OrdinalIgnoreCase) || value.Equals("pdir", StringComparison.OrdinalIgnoreCase)) return null;
                }
                else if (key.Equals("size", StringComparison.OrdinalIgnoreCase))
                {
                    long parsed;
                    if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed >= 0)
                    {
                        size = parsed;
                        hasSize = true;
                    }
                }
            }

            if (!isDirectory && !isFile) return null;
            return new FtpDirectoryEntry
            {
                Name = name,
                FullPath = CombineRemotePath(parentPath, name),
                IsDirectory = isDirectory,
                Size = isDirectory ? 0 : (hasSize ? size : -1)
            };
        }

        private static string NormalizeRemotePath(string path)
        {
            path = (path ?? string.Empty).Trim().Replace('\\', '/');
            if (path.Length == 0) path = "/";
            if (!path.StartsWith("/", StringComparison.Ordinal)) path = "/" + path;
            return path;
        }

        private static string CombineRemotePath(string parentPath, string name)
        {
            parentPath = NormalizeRemotePath(parentPath);
            return parentPath.EndsWith("/", StringComparison.Ordinal) ? parentPath + name : parentPath + "/" + name;
        }

        private static bool IsSafeName(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && name != "." && name != ".." &&
                   name.IndexOf('/') < 0 && name.IndexOf('\\') < 0 && name.IndexOf('\0') < 0;
        }

        private static void EnsureExpected(FtpResponse response, params int[] codes)
        {
            foreach (int code in codes)
                if (response.Code == code) return;
            throw new IOException("FTPiiU error: " + response.Message);
        }

        private static void EnsurePreliminary(FtpResponse response)
        {
            if (response.Code == 125 || response.Code == 150) return;
            throw new IOException("FTPiiU could not start the transfer: " + response.Message);
        }

        private static void EnsureTransferComplete(FtpResponse response)
        {
            if (response.Code == 226 || response.Code == 250) return;
            throw new IOException("FTPiiU transfer did not finish correctly: " + response.Message);
        }

        private static async Task ConnectWithTimeoutAsync(TcpClient client, string targetHost, int targetPort, int timeout, CancellationToken cancellationToken)
        {
            using (var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutSource.CancelAfter(timeout);
                try
                {
                    await client.ConnectAsync(targetHost, targetPort, timeoutSource.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException("Timed out connecting to FTPiiU at " + targetHost + ":" + targetPort.ToString(CultureInfo.InvariantCulture) + ".");
                }
            }
        }

        private static async Task<int> ReadWithTimeoutAsync(Stream stream, byte[] buffer, int timeout, CancellationToken cancellationToken)
        {
            using (var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutSource.CancelAfter(timeout);
                try
                {
                    return await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutSource.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException("FTPiiU data transfer timed out.");
                }
            }
        }

        private static async Task<string> ReadLineWithTimeoutAsync(StreamReader reader, int timeout, CancellationToken cancellationToken)
        {
            using (var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutSource.CancelAfter(timeout);
                try
                {
                    return await reader.ReadLineAsync(timeoutSource.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException("FTPiiU directory listing timed out.");
                }
            }
        }

        internal sealed class FtpDirectoryEntry
        {
            public string Name { get; set; }
            public string FullPath { get; set; }
            public bool IsDirectory { get; set; }
            public long Size { get; set; }
        }

        private sealed class FtpSession : IDisposable
        {
            private readonly TcpClient client;
            private readonly string dataHost;
            private readonly int timeoutMs;
            private readonly StreamReader reader;
            private readonly StreamWriter writer;

            public FtpSession(TcpClient client, string dataHost, int timeoutMs)
            {
                this.client = client;
                this.dataHost = dataHost;
                this.timeoutMs = timeoutMs;
                NetworkStream stream = client.GetStream();
                reader = new StreamReader(stream, new UTF8Encoding(false), true, 4096, true);
                writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true)
                {
                    AutoFlush = true,
                    NewLine = "\r\n"
                };
            }

            public async Task SetBinaryModeAsync(CancellationToken cancellationToken)
            {
                FtpResponse response = await SendCommandAsync("TYPE I", cancellationToken);
                EnsureExpected(response, 200);
            }

            public async Task<TcpClient> OpenPassiveDataClientAsync(CancellationToken cancellationToken)
            {
                FtpResponse response = await SendCommandAsync("PASV", cancellationToken);
                EnsureExpected(response, 227);
                int dataPort = ParsePassivePort(response.Message);
                var dataClient = new TcpClient();
                try
                {
                    await ConnectWithTimeoutAsync(dataClient, dataHost, dataPort, timeoutMs, cancellationToken);
                    return dataClient;
                }
                catch
                {
                    dataClient.Dispose();
                    throw;
                }
            }

            public async Task<FtpResponse> SendCommandAsync(string command, CancellationToken cancellationToken)
            {
                await writer.WriteLineAsync(command.AsMemory(), cancellationToken);
                return await ReadResponseAsync(cancellationToken);
            }

            public async Task<FtpResponse> ReadResponseAsync(CancellationToken cancellationToken)
            {
                string first = await ReadLineWithTimeoutAsync(reader, timeoutMs, cancellationToken);
                if (first == null) throw new EndOfStreamException("FTPiiU closed the control connection unexpectedly.");
                if (first.Length < 3 || !int.TryParse(first.Substring(0, 3), NumberStyles.Integer, CultureInfo.InvariantCulture, out int code))
                    throw new IOException("Invalid FTPiiU response: " + first);

                var message = new StringBuilder(first);
                if (first.Length > 3 && first[3] == '-')
                {
                    string terminator = code.ToString("000", CultureInfo.InvariantCulture) + " ";
                    while (true)
                    {
                        string line = await ReadLineWithTimeoutAsync(reader, timeoutMs, cancellationToken);
                        if (line == null) throw new EndOfStreamException("FTPiiU closed a multiline response unexpectedly.");
                        message.Append("\n").Append(line);
                        if (line.StartsWith(terminator, StringComparison.Ordinal)) break;
                    }
                }

                return new FtpResponse { Code = code, Message = message.ToString() };
            }

            public async Task TryQuitAsync()
            {
                try
                {
                    using (var timeout = new CancellationTokenSource(1000))
                    {
                        await SendCommandAsync("QUIT", timeout.Token);
                    }
                }
                catch
                {
                    // Closing the socket is enough if QUIT is unavailable or times out.
                }
            }

            public void Dispose()
            {
                writer.Dispose();
                reader.Dispose();
                client.Dispose();
            }

            private static int ParsePassivePort(string response)
            {
                int open = response.LastIndexOf('(');
                int close = response.IndexOf(')', open + 1);
                if (open < 0 || close <= open) throw new IOException("FTPiiU returned an invalid PASV response: " + response);

                string[] parts = response.Substring(open + 1, close - open - 1).Split(',');
                if (parts.Length != 6 ||
                    !int.TryParse(parts[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int high) ||
                    !int.TryParse(parts[5].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int low) ||
                    high < 0 || high > 255 || low < 0 || low > 255)
                    throw new IOException("FTPiiU returned an invalid PASV port: " + response);

                return high * 256 + low;
            }
        }

        private sealed class FtpResponse
        {
            public int Code { get; set; }
            public string Message { get; set; }
        }
    }
}
