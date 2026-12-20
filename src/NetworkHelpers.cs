using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HyperFetch
{
    /// <summary>
    /// Instance-scoped token bucket speed limiter for per-download and per-host throttling.
    /// </summary>
    public sealed class PerItemSpeedLimiter
    {
        private readonly object _sync = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _limitBytesPerSec;
        private double _nextAllowedSec;
        private int _generation;

        public int LimitKbps
        {
            get { return (int)(Interlocked.Read(ref _limitBytesPerSec) / 1024L); }
        }

        public int GetRecommendedReadSize(int maxBufferSize)
        {
            if (maxBufferSize <= 1024) return maxBufferSize;
            long rate = Interlocked.Read(ref _limitBytesPerSec);
            if (rate <= 0) return maxBufferSize;
            long cap = rate / 16L;
            if (cap < 1024L) cap = 1024L;
            if (cap >= maxBufferSize) return maxBufferSize;
            return (int)cap;
        }

        public void SetLimitKbps(int kbps)
        {
            lock (_sync)
            {
                long bps = kbps > 0 ? (long)kbps * 1024L : 0L;
                long prev = Interlocked.Read(ref _limitBytesPerSec);
                if (prev == bps) return;

                Interlocked.Exchange(ref _limitBytesPerSec, bps);
                _generation++;
                double now = _clock.Elapsed.TotalSeconds;
                // Keep zero free burst when changing to a tighter limit so caps take effect immediately.
                _nextAllowedSec = now;
                Monitor.PulseAll(_sync);
            }
        }

        public void Throttle(int bytesCount, CancellationToken token)
        {
            int remaining = bytesCount;
            while (remaining > 0 && !token.IsCancellationRequested)
            {
                int granted = ThrottleSome(remaining, token);
                if (granted <= 0) break;
                remaining -= granted;
            }
        }

        /// <summary>
        /// Throttles at most one pacing slice under the current limit and returns how many
        /// bytes were granted, so callers immediately flush small chunks and react cleanly
        /// when the speed cap drops mid-transfer across many workers.
        /// </summary>
        public int ThrottleSome(int maxBytes, CancellationToken token)
        {
            int gen;
            return ThrottleSome(maxBytes, token, out gen);
        }

        public int ThrottleSome(int maxBytes, CancellationToken token, out int reservationGen)
        {
            reservationGen = -1;
            if (maxBytes <= 0 || token.IsCancellationRequested) return 0;
            if (Interlocked.Read(ref _limitBytesPerSec) <= 0) return maxBytes;

            CancellationTokenRegistration reg = default(CancellationTokenRegistration);
            if (token.CanBeCanceled)
            {
                reg = token.Register(() =>
                {
                    lock (_sync)
                    {
                        Monitor.PulseAll(_sync);
                    }
                });
            }

            try
            {
                bool hasReservation = false;
                double reservedSendAt = 0.0;
                int reservedBytes = 0;
                int reservedGen = 0;

                while (!token.IsCancellationRequested)
                {
                    lock (_sync)
                    {
                        long rate = Interlocked.Read(ref _limitBytesPerSec);
                        if (rate <= 0)
                        {
                            reservationGen = -1;
                            return maxBytes;
                        }

                        if (hasReservation && reservedGen != _generation)
                        {
                            hasReservation = false;
                        }

                        double now = _clock.Elapsed.TotalSeconds;
                        if (!hasReservation)
                        {
                            double maxBurstBytes = Math.Max(4096.0, Math.Min(4.0 * 1024.0 * 1024.0, (double)rate * 0.04));
                            double earliest = now - (maxBurstBytes / (double)rate);
                            if (_nextAllowedSec < earliest)
                                _nextAllowedSec = earliest;

                            int maxSlice = (int)Math.Max(1024L, Math.Min(65536L, rate / 16L));
                            int slice = Math.Min(maxBytes, maxSlice);

                            double endAt = _nextAllowedSec + ((double)slice / (double)rate);
                            _nextAllowedSec = endAt;
                            reservedSendAt = endAt;
                            reservedBytes = slice;
                            reservedGen = _generation;
                            hasReservation = true;
                        }

                        double waitSec = reservedSendAt - now;
                        if (waitSec < 0.008)
                        {
                            reservationGen = reservedGen;
                            return reservedBytes;
                        }

                        int waitMs = (int)Math.Ceiling(waitSec * 1000.0);
                        if (waitMs < 1) waitMs = 1;
                        if (waitMs > 5000) waitMs = 5000;
                        Monitor.Wait(_sync, waitMs);
                    }
                }
                return 0;
            }
            finally
            {
                reg.Dispose();
            }
        }

        public void RefundBytes(int unusedBytes, int reservationGen)
        {
            if (unusedBytes <= 0 || reservationGen < 0) return;
            lock (_sync)
            {
                if (reservationGen != _generation) return;
                long rate = Interlocked.Read(ref _limitBytesPerSec);
                if (rate <= 0) return;
                double now = _clock.Elapsed.TotalSeconds;
                double maxBurstBytes = Math.Max(4096.0, Math.Min(4.0 * 1024.0 * 1024.0, (double)rate * 0.04));
                double earliest = now - (maxBurstBytes / (double)rate);
                _nextAllowedSec -= (double)unusedBytes / (double)rate;
                if (_nextAllowedSec < earliest)
                    _nextAllowedSec = earliest;
                Monitor.PulseAll(_sync);
            }
        }
    }

    /// <summary>
    /// Lightweight loopback HTTP-CONNECT / HTTP-forward proxy bridge that tunnels requests
    /// through an upstream SOCKS5 proxy (RFC 1928 + RFC 1929 user/pass auth) for .NET 4.x.
    /// </summary>
    public sealed class Socks5LocalBridge : IDisposable
    {
        private const int MaxActiveSockets = 256;
        private readonly string _socksHost;
        private readonly int _socksPort;
        private readonly string _username;
        private readonly string _password;
        private readonly object _sync = new object();
        private readonly HashSet<TcpClient> _activeClients = new HashSet<TcpClient>();
        private TcpListener _listener;
        private volatile bool _running;
        private volatile bool _disposed;

        public int LocalPort { get; private set; }
        public string ProxyAddress { get { return "http://127.0.0.1:" + LocalPort; } }

        public Socks5LocalBridge(string socksProxyUrl)
        {
            if (string.IsNullOrWhiteSpace(socksProxyUrl))
                throw new ArgumentException("socksProxyUrl required");

            Uri uri;
            if (!Uri.TryCreate(socksProxyUrl.Trim(), UriKind.Absolute, out uri))
                throw new FormatException("Invalid SOCKS5 proxy URL: " + socksProxyUrl);

            string scheme = (uri.Scheme ?? "").ToLowerInvariant();
            if (scheme != "socks5" && scheme != "socks5h")
                throw new FormatException("Expected socks5:// scheme: " + socksProxyUrl);

            _socksHost = uri.Host;
            _socksPort = uri.Port > 0 ? uri.Port : 1080;
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                int colon = uri.UserInfo.IndexOf(':');
                if (colon >= 0)
                {
                    _username = Uri.UnescapeDataString(uri.UserInfo.Substring(0, colon));
                    _password = Uri.UnescapeDataString(uri.UserInfo.Substring(colon + 1));
                }
                else
                {
                    _username = Uri.UnescapeDataString(uri.UserInfo);
                    _password = "";
                }
            }

            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            LocalPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _running = true;
            Task.Run(() => AcceptLoop());
        }

        private bool TrackClient(TcpClient client)
        {
            if (client == null) return false;
            lock (_sync)
            {
                if (_disposed || _activeClients.Count >= MaxActiveSockets)
                {
                    try { client.Close(); } catch { }
                    return false;
                }
                _activeClients.Add(client);
                return true;
            }
        }

        private void UntrackClient(TcpClient client)
        {
            if (client == null) return;
            lock (_sync)
            {
                _activeClients.Remove(client);
            }
            try { client.Close(); } catch { }
        }

        private async Task AcceptLoop()
        {
            while (_running && !_disposed)
            {
                try
                {
                    TcpListener l = _listener;
                    if (l == null) break;
                    TcpClient client = await l.AcceptTcpClientAsync().ConfigureAwait(false);
                    if (!TrackClient(client))
                    {
                        if (_disposed) break;
                        continue;
                    }
                    if (_disposed)
                    {
                        UntrackClient(client);
                        break;
                    }
                    Task ignored = Task.Run(() => HandleClient(client));
                }
                catch
                {
                    if (!_running || _disposed) break;
                }
            }
        }

        private void HandleClient(TcpClient localClient)
        {
            TcpClient remoteClient = null;
            try
            {
                localClient.NoDelay = true;
                NetworkStream localStream = localClient.GetStream();
                localStream.ReadTimeout = 30000;
                localStream.WriteTimeout = 30000;

                byte[] headerBuf = new byte[16384];
                int totalRead = 0;
                int headerEnd = -1;
                while (totalRead < headerBuf.Length)
                {
                    int r = localStream.Read(headerBuf, totalRead, headerBuf.Length - totalRead);
                    if (r <= 0) return;
                    totalRead += r;
                    headerEnd = FindHeaderEnd(headerBuf, totalRead);
                    if (headerEnd >= 0) break;
                }
                if (headerEnd < 0) return;

                string headerStr = Encoding.ASCII.GetString(headerBuf, 0, headerEnd);
                string[] lines = headerStr.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0) return;
                string[] reqParts = lines[0].Split(' ');
                if (reqParts.Length < 2) return;

                string method = reqParts[0].ToUpperInvariant();
                string target = reqParts[1];
                string version = reqParts.Length >= 3 ? reqParts[2] : "HTTP/1.1";

                string targetHost;
                int targetPort;
                byte[] initialForwardBytes = null;

                if (method == "CONNECT")
                {
                    if (!ParseHostPort(target, 443, out targetHost, out targetPort))
                        return;
                }
                else
                {
                    Uri targetUri;
                    if (!Uri.TryCreate(target, UriKind.Absolute, out targetUri))
                        return;
                    targetHost = targetUri.Host;
                    targetPort = targetUri.Port > 0 ? targetUri.Port : 80;

                    StringBuilder rewritten = new StringBuilder();
                    rewritten.Append(method).Append(' ').Append(targetUri.PathAndQuery).Append(' ').Append(version).Append("\r\n");
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("Proxy-Connection:", StringComparison.OrdinalIgnoreCase) ||
                            lines[i].StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
                            continue;
                        rewritten.Append(lines[i]).Append("\r\n");
                    }
                    rewritten.Append("Connection: close\r\n\r\n");
                    byte[] hdrBytes = Encoding.ASCII.GetBytes(rewritten.ToString());
                    int bodyStart = headerEnd + 4;
                    int extraLen = totalRead - bodyStart;
                    if (extraLen > 0)
                    {
                        initialForwardBytes = new byte[hdrBytes.Length + extraLen];
                        Buffer.BlockCopy(hdrBytes, 0, initialForwardBytes, 0, hdrBytes.Length);
                        Buffer.BlockCopy(headerBuf, bodyStart, initialForwardBytes, hdrBytes.Length, extraLen);
                    }
                    else
                    {
                        initialForwardBytes = hdrBytes;
                    }
                }

                remoteClient = ConnectViaSocks5(targetHost, targetPort);
                if (!TrackClient(remoteClient))
                {
                    remoteClient = null;
                    return;
                }
                NetworkStream remoteStream = remoteClient.GetStream();
                remoteStream.ReadTimeout = 30000;
                remoteStream.WriteTimeout = 30000;

                if (method == "CONNECT")
                {
                    byte[] okResp = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                    localStream.Write(okResp, 0, okResp.Length);
                    localStream.Flush();
                    int bodyStart = headerEnd + 4;
                    if (totalRead > bodyStart)
                    {
                        remoteStream.Write(headerBuf, bodyStart, totalRead - bodyStart);
                        remoteStream.Flush();
                    }
                }
                else if (initialForwardBytes != null && initialForwardBytes.Length > 0)
                {
                    remoteStream.Write(initialForwardBytes, 0, initialForwardBytes.Length);
                    remoteStream.Flush();
                }

                Task up = Task.Run(() => Relay(localStream, remoteStream));
                Relay(remoteStream, localStream);
                try { localClient.Client.Shutdown(SocketShutdown.Both); } catch { }
                try { remoteClient.Client.Shutdown(SocketShutdown.Both); } catch { }
                try { localStream.Close(); } catch { }
                try { remoteStream.Close(); } catch { }
                try { up.Wait(150); } catch { }
            }
            catch { }
            finally
            {
                if (remoteClient != null) UntrackClient(remoteClient);
                UntrackClient(localClient);
            }
        }

        private TcpClient ConnectViaSocks5(string destHost, int destPort)
        {
            TcpClient client = new TcpClient();
            try
            {
                client.NoDelay = true;
                client.Connect(_socksHost, _socksPort);
                NetworkStream s = client.GetStream();
                s.ReadTimeout = 15000;
                s.WriteTimeout = 15000;

                bool hasAuth = !string.IsNullOrEmpty(_username) || !string.IsNullOrEmpty(_password);
                byte[] greeting = hasAuth
                    ? new byte[] { 0x05, 0x02, 0x00, 0x02 }
                    : new byte[] { 0x05, 0x01, 0x00 };
                s.Write(greeting, 0, greeting.Length);
                s.Flush();

                byte[] gReply = new byte[2];
                ReadExact(s, gReply, 0, 2);
                if (gReply[0] != 0x05 || gReply[1] == 0xFF)
                    throw new IOException("SOCKS5 handshake rejected");

                if (gReply[1] == 0x02)
                {
                    byte[] uBytes = Encoding.UTF8.GetBytes(_username ?? "");
                    byte[] pBytes = Encoding.UTF8.GetBytes(_password ?? "");
                    if (uBytes.Length > 255 || pBytes.Length > 255)
                        throw new IOException("SOCKS5 credentials too long");
                    byte[] authPkt = new byte[3 + uBytes.Length + pBytes.Length];
                    authPkt[0] = 0x01;
                    authPkt[1] = (byte)uBytes.Length;
                    Buffer.BlockCopy(uBytes, 0, authPkt, 2, uBytes.Length);
                    authPkt[2 + uBytes.Length] = (byte)pBytes.Length;
                    Buffer.BlockCopy(pBytes, 0, authPkt, 3 + uBytes.Length, pBytes.Length);
                    s.Write(authPkt, 0, authPkt.Length);
                    s.Flush();

                    byte[] aReply = new byte[2];
                    ReadExact(s, aReply, 0, 2);
                    if (aReply[1] != 0x00)
                        throw new IOException("SOCKS5 authentication failed");
                }
                else if (gReply[1] != 0x00)
                {
                    throw new IOException("Unsupported SOCKS5 auth method");
                }

                IPAddress ipAddr;
                byte[] req;
                if (IPAddress.TryParse(destHost, out ipAddr) &&
                    (ipAddr.AddressFamily == AddressFamily.InterNetwork || ipAddr.AddressFamily == AddressFamily.InterNetworkV6))
                {
                    byte[] addrBytes = ipAddr.GetAddressBytes();
                    req = new byte[6 + addrBytes.Length];
                    req[0] = 0x05;
                    req[1] = 0x01; // CONNECT
                    req[2] = 0x00;
                    req[3] = (byte)(ipAddr.AddressFamily == AddressFamily.InterNetwork ? 0x01 : 0x04);
                    Buffer.BlockCopy(addrBytes, 0, req, 4, addrBytes.Length);
                    req[4 + addrBytes.Length] = (byte)((destPort >> 8) & 0xFF);
                    req[5 + addrBytes.Length] = (byte)(destPort & 0xFF);
                }
                else
                {
                    byte[] hostBytes = Encoding.ASCII.GetBytes(destHost);
                    if (hostBytes.Length > 255) throw new IOException("Host too long for SOCKS5");

                    req = new byte[7 + hostBytes.Length];
                    req[0] = 0x05;
                    req[1] = 0x01; // CONNECT
                    req[2] = 0x00;
                    req[3] = 0x03; // DOMAINNAME
                    req[4] = (byte)hostBytes.Length;
                    Buffer.BlockCopy(hostBytes, 0, req, 5, hostBytes.Length);
                    req[5 + hostBytes.Length] = (byte)((destPort >> 8) & 0xFF);
                    req[6 + hostBytes.Length] = (byte)(destPort & 0xFF);
                }
                s.Write(req, 0, req.Length);
                s.Flush();

                byte[] respHead = new byte[4];
                ReadExact(s, respHead, 0, 4);
                if (respHead[0] != 0x05 || respHead[1] != 0x00)
                    throw new IOException("SOCKS5 connect failed with code " + respHead[1]);

                int skipLen = 0;
                if (respHead[3] == 0x01) skipLen = 4 + 2;
                else if (respHead[3] == 0x04) skipLen = 16 + 2;
                else if (respHead[3] == 0x03)
                {
                    byte[] lenBuf = new byte[1];
                    ReadExact(s, lenBuf, 0, 1);
                    skipLen = lenBuf[0] + 2;
                }
                if (skipLen > 0)
                {
                    byte[] discard = new byte[skipLen];
                    ReadExact(s, discard, 0, skipLen);
                }
                return client;
            }
            catch
            {
                try { client.Close(); } catch { }
                throw;
            }
        }

        private static void ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int done = 0;
            while (done < count)
            {
                int r = s.Read(buf, offset + done, count - done);
                if (r <= 0) throw new EndOfStreamException();
                done += r;
            }
        }

        private static void Relay(Stream src, Stream dst)
        {
            byte[] buf = new byte[16384];
            try
            {
                while (true)
                {
                    int r = src.Read(buf, 0, buf.Length);
                    if (r <= 0) break;
                    dst.Write(buf, 0, r);
                    dst.Flush();
                }
            }
            catch { }
        }

        private static int FindHeaderEnd(byte[] buf, int len)
        {
            for (int i = 0; i <= len - 4; i++)
            {
                if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private static bool ParseHostPort(string target, int defaultPort, out string host, out int port)
        {
            host = null;
            port = defaultPort;
            if (string.IsNullOrWhiteSpace(target)) return false;
            int idx = target.LastIndexOf(':');
            if (idx > 0 && idx < target.Length - 1)
            {
                int p;
                if (int.TryParse(target.Substring(idx + 1), out p) && p > 0 && p <= 65535)
                {
                    host = target.Substring(0, idx).Trim('[', ']');
                    port = p;
                    return !string.IsNullOrEmpty(host);
                }
            }
            host = target.Trim('[', ']');
            return !string.IsNullOrEmpty(host);
        }

        public void Dispose()
        {
            List<TcpClient> toClose;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _running = false;
                toClose = new List<TcpClient>(_activeClients);
                _activeClients.Clear();
            }
            TcpListener l = _listener;
            _listener = null;
            try { if (l != null) l.Stop(); } catch { }
            foreach (TcpClient c in toClose)
            {
                try { c.Close(); } catch { }
            }
        }
    }

    public static class NetworkProxyHelper
    {
        public static volatile AppConfig ActiveConfig;

        private static readonly object BridgeLock = new object();
        private static readonly Dictionary<string, Socks5LocalBridge> SocksBridges =
            new Dictionary<string, Socks5LocalBridge>(StringComparer.OrdinalIgnoreCase);

        static NetworkProxyHelper()
        {
            Gofile.CustomProxyBuilder = BuildAnyProxy;
        }

        public static HostRule MatchHostRule(string url, AppConfig config)
        {
            if (string.IsNullOrWhiteSpace(url) || config == null || config.HostRules == null)
                return null;

            HostRule[] rules;
            try
            {
                rules = config.HostRules.ToArray();
            }
            catch
            {
                return null;
            }
            if (rules.Length == 0) return null;

            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                return null;
            string host = (uri.Host ?? "").ToLowerInvariant();
            if (string.IsNullOrEmpty(host)) return null;

            HostRule best = null;
            int bestScore = -1;
            for (int i = 0; i < rules.Length; i++)
            {
                HostRule rule = rules[i];
                if (rule == null || string.IsNullOrWhiteSpace(rule.HostPattern)) continue;
                string pat = rule.HostPattern.Trim().ToLowerInvariant();
                bool matched = false;
                int score = pat.Length;
                if (pat.StartsWith("*."))
                {
                    string root = pat.Substring(2);
                    if (host == root || host.EndsWith("." + root)) matched = true;
                }
                else if (host == pat || host.EndsWith("." + pat))
                {
                    matched = true;
                    if (host == pat) score += 1000;
                }
                if (matched && score > bestScore)
                {
                    bestScore = score;
                    best = rule;
                }
            }
            return best;
        }

        public static bool IsSocks5ProxyUrl(string proxyUrl)
        {
            if (string.IsNullOrWhiteSpace(proxyUrl)) return false;
            string s = proxyUrl.Trim();
            return s.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase) ||
                   s.StartsWith("socks5h://", StringComparison.OrdinalIgnoreCase);
        }

        public static bool TryValidateProxyUrl(string proxyUrl, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(proxyUrl)) return true;

            string trimmed = proxyUrl.Trim();
            if (IsSocks5ProxyUrl(trimmed))
            {
                Uri uri;
                if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri) || string.IsNullOrWhiteSpace(uri.Host))
                {
                    error = "Invalid SOCKS5 proxy. Use socks5://host:port or socks5://user:pass@host:port";
                    return false;
                }
                if (uri.Port < -1 || uri.Port == 0 || uri.Port > 65535)
                {
                    error = "Proxy port must be between 1 and 65535.";
                    return false;
                }
                return true;
            }

            try
            {
                string withScheme = trimmed.Contains("://") ? trimmed : ("http://" + trimmed);
                Uri uri;
                if (!Uri.TryCreate(withScheme, UriKind.Absolute, out uri) || string.IsNullOrWhiteSpace(uri.Host))
                {
                    error = "Invalid proxy URL. Use http://host:port or socks5://user:pass@host:port";
                    return false;
                }
                if (uri.Port < -1 || uri.Port == 0 || uri.Port > 65535)
                {
                    error = "Proxy port must be between 1 and 65535.";
                    return false;
                }
                IWebProxy built = Gofile.BuildProxy(trimmed);
                if (built == null)
                {
                    error = "Invalid proxy URL. Use http://host:port or socks5://user:pass@host:port";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static IWebProxy BuildAnyProxy(string proxyUrl)
        {
            if (string.IsNullOrWhiteSpace(proxyUrl)) return null;
            string trimmed = proxyUrl.Trim();
            if (IsSocks5ProxyUrl(trimmed))
            {
                Socks5LocalBridge bridge = GetOrCreateSocksBridge(trimmed);
                return new WebProxy("http://127.0.0.1:" + bridge.LocalPort);
            }
            return Gofile.BuildProxy(trimmed);
        }

        private static Socks5LocalBridge GetOrCreateSocksBridge(string socksUrl)
        {
            lock (BridgeLock)
            {
                Socks5LocalBridge existing;
                if (SocksBridges.TryGetValue(socksUrl, out existing))
                    return existing;

                if (SocksBridges.Count >= 16)
                {
                    string firstKey = null;
                    foreach (string k in SocksBridges.Keys)
                    {
                        firstKey = k;
                        break;
                    }
                    if (firstKey != null)
                    {
                        Socks5LocalBridge evicted = SocksBridges[firstKey];
                        SocksBridges.Remove(firstKey);
                        try { evicted.Dispose(); } catch { }
                    }
                }

                Socks5LocalBridge created = new Socks5LocalBridge(socksUrl);
                SocksBridges[socksUrl] = created;
                return created;
            }
        }

        public static void ApplyProxyAndHostRules(HttpWebRequest req, string url, AppConfig config, out HostRule matchedRule)
        {
            matchedRule = MatchHostRule(url, config);
            if (req == null) return;

            if (matchedRule != null && !string.IsNullOrWhiteSpace(matchedRule.AuthHeader))
            {
                if (string.IsNullOrEmpty(req.Headers["Authorization"]))
                {
                    try { req.Headers["Authorization"] = matchedRule.AuthHeader.Trim(); } catch { }
                }
            }

            string effectiveProxy = null;
            if (matchedRule != null && !string.IsNullOrWhiteSpace(matchedRule.ProxyUrl))
            {
                effectiveProxy = matchedRule.ProxyUrl.Trim();
            }
            else if (config != null && config.ProxyForAllRequests && !string.IsNullOrWhiteSpace(config.ProxyUrl))
            {
                effectiveProxy = config.ProxyUrl.Trim();
            }

            if (!string.IsNullOrEmpty(effectiveProxy))
            {
                try { req.Proxy = BuildAnyProxy(effectiveProxy); } catch { }
                return;
            }

            if (Gofile.GlobalOptions != null && !string.IsNullOrWhiteSpace(Gofile.GlobalOptions.ProxyUrl) &&
                IsSocks5ProxyUrl(Gofile.GlobalOptions.ProxyUrl) && Gofile.IsGofileHost(url))
            {
                if (Gofile.GlobalOptions.ProxyForAllRequests || IsGofileApiUrl(url))
                {
                    try { req.Proxy = BuildAnyProxy(Gofile.GlobalOptions.ProxyUrl); } catch { }
                    return;
                }
            }

            Gofile.ApplyProxy(req, Gofile.GlobalOptions, url);
            if (req.Proxy == null && config != null && config.UseSystemProxy)
            {
                try { req.Proxy = WebRequest.GetSystemWebProxy(); } catch { }
            }
        }

        private static bool IsGofileApiUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            try
            {
                Uri u = new Uri(url);
                return u.Host.Equals("api.gofile.io", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static void ShutdownAllBridges()
        {
            lock (BridgeLock)
            {
                foreach (Socks5LocalBridge b in SocksBridges.Values)
                {
                    try { b.Dispose(); } catch { }
                }
                SocksBridges.Clear();
            }
        }
    }

    /// <summary>
    /// Tracks OS network availability transitions and unsubscribes cleanly on Dispose().
    /// </summary>
    public sealed class NetworkWatcher : IDisposable
    {
        private readonly object _sync = new object();
        private readonly NetworkAvailabilityChangedEventHandler _handler;
        private Action _onNetworkRestored;
        private bool _wasOffline;
        private bool _disposed;

        public NetworkWatcher(Action onNetworkRestored)
        {
            _onNetworkRestored = onNetworkRestored;
            try
            {
                _wasOffline = !NetworkInterface.GetIsNetworkAvailable();
            }
            catch
            {
                _wasOffline = false;
            }
            _handler = new NetworkAvailabilityChangedEventHandler(OnAvailabilityChanged);
            NetworkChange.NetworkAvailabilityChanged += _handler;
        }

        private void OnAvailabilityChanged(object sender, NetworkAvailabilityEventArgs e)
        {
            Action cb = null;
            lock (_sync)
            {
                if (_disposed) return;
                if (!e.IsAvailable)
                {
                    _wasOffline = true;
                    return;
                }
                if (_wasOffline)
                {
                    _wasOffline = false;
                    cb = _onNetworkRestored;
                }
            }
            if (cb != null)
            {
                try { cb(); } catch { }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _onNetworkRestored = null;
            }
            try
            {
                NetworkChange.NetworkAvailabilityChanged -= _handler;
            }
            catch { }
        }
    }
}
