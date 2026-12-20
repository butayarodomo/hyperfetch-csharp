using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HyperFetch
{
    public class CapturePayload
    {
        public string url { get; set; }
        public string fileName { get; set; }
        public string referer { get; set; }
        public string cookies { get; set; }
        public string userAgent { get; set; }
        public long fileSize { get; set; }

        /// <summary>Optional whole-file digest the caller already knows ("sha256:…"); the
        /// download is only reported as completed when the file matches it.</summary>
        public string hash { get; set; }
        public Dictionary<string, string> headers { get; set; }

        /// <summary>Set by the Gofile expansion so a re-queued direct link is not resolved a
        /// second time (the share page expansion is the only caller that sets it).</summary>
        public bool gofileResolved { get; set; }

        /// <summary>The page the user asked for when <see cref="url"/> is a resolved direct
        /// link, so duplicates are recognised by the link the user actually has.</summary>
        public string sourceUrl { get; set; }
    }

    public class BatchCapturePayload
    {
        public string[] urls { get; set; }
        public string referer { get; set; }
        public string cookies { get; set; }
        public string userAgent { get; set; }
        public Dictionary<string, string> headers { get; set; }
    }

    public class ActionPayload
    {
        public string id { get; set; }
        public string action { get; set; }
        public string url { get; set; }
    }

    public class LocalApiServer : IDisposable
    {
        private const int MaxHeaderBytes = 64 * 1024;
        private const int MaxBodyBytes = 4 * 1024 * 1024;
        private const int MaxSseClients = 16;

        private sealed class SseClient
        {
            public readonly TcpClient Tcp;
            public readonly NetworkStream Stream;
            public readonly object WriteLock = new object();

            public SseClient(TcpClient tcp, NetworkStream stream)
            {
                Tcp = tcp;
                Stream = stream;
            }
        }

        private static readonly byte[] OptionsBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":true}");
        private static readonly byte[] PingBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":true,\"app\":\"Hyperfetch\",\"version\":\"" + AppConstants.Version + "\",\"ping\":true}");
        private static readonly byte[] CapturedBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":true,\"status\":\"captured\"}");
        private static readonly byte[] MissingUrlBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Missing url\"}");
        private static readonly byte[] ExcludedHostBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Excluded host (in-browser service worker/SPA)\"}");
        private static readonly byte[] InvalidJsonBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Invalid JSON\"}");
        private static readonly byte[] NotFoundBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Not found\"}");
        private static readonly byte[] ForbiddenOriginBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Origin not allowed\"}");
        private static readonly byte[] ForbiddenHostBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Host header not allowed\"}");
        private static readonly byte[] UnauthorizedBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Unauthorized\"}");
        private static readonly byte[] BusyBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Too many event streams\"}");
        private static readonly byte[] BadActionBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false}");
        private static readonly byte[] PayloadTooLargeBodyBytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Payload too large\"}");

        private readonly int _port;
        private readonly Action<CapturePayload> _onCapture;
        private readonly Func<object> _getStatusPayload;
        private readonly Action<string, string> _onAction;
        private readonly string _authToken;
        private readonly Action<BatchCapturePayload> _onBatchCapture;
        private readonly Func<string> _getExcludedHosts;
        private readonly string _computedLocalExtId;
        private readonly byte[] _dashboardHtmlBytes;
        private readonly object _sseLock = new object();
        private readonly List<SseClient> _sseClients = new List<SseClient>();
        private long _lastSseBroadcastMs;
        private int _asyncBroadcastInFlight;
        private readonly System.Diagnostics.Stopwatch _sseClock = System.Diagnostics.Stopwatch.StartNew();
        private TcpListener _listener;
        private volatile bool _running;

        public int ActiveSseClientCount
        {
            get { lock (_sseLock) { return _sseClients.Count; } }
        }

        public LocalApiServer(
            int port,
            Action<CapturePayload> onCapture,
            Func<object> getStatusPayload,
            Action<string, string> onAction = null,
            string authToken = null,
            Action<BatchCapturePayload> onBatchCapture = null,
            Func<string> getExcludedHosts = null)
        {
            _port = port;
            _onCapture = onCapture;
            _getStatusPayload = getStatusPayload;
            _onAction = onAction;
            _authToken = string.IsNullOrWhiteSpace(authToken) ? null : authToken.Trim();
            _onBatchCapture = onBatchCapture;
            _getExcludedHosts = getExcludedHosts;
            try
            {
                _computedLocalExtId = ExtensionRegistrar.ComputePathExtensionId(
                    Path.Combine(StorageManager.BaseAppDir, "extension"));
            }
            catch
            {
                _computedLocalExtId = null;
            }
            _dashboardHtmlBytes = Encoding.UTF8.GetBytes(GetDarkWebDashboardHtml(_authToken ?? ""));
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            Task.Run(() => AcceptLoop());
        }

        public void Stop()
        {
            _running = false;
            TcpListener listener = _listener;
            _listener = null;
            try { if (listener != null) listener.Stop(); } catch { }

            List<SseClient> clientsToClose;
            lock (_sseLock)
            {
                clientsToClose = new List<SseClient>(_sseClients);
                _sseClients.Clear();
            }
            for (int i = 0; i < clientsToClose.Count; i++)
            {
                try { clientsToClose[i].Stream.Close(); } catch { }
                try { clientsToClose[i].Tcp.Close(); } catch { }
            }
        }

        public void BroadcastStatus(bool force = false)
        {
            if (!_running) return;
            long now = _sseClock.ElapsedMilliseconds;
            if (!force && (now - Interlocked.Read(ref _lastSseBroadcastMs)) < 350) return;

            lock (_sseLock)
            {
                if (_sseClients.Count == 0) return;
            }

            if (force)
            {
                Interlocked.Exchange(ref _lastSseBroadcastMs, now);
                BroadcastStatusCore();
                return;
            }

            if (Interlocked.CompareExchange(ref _asyncBroadcastInFlight, 1, 0) != 0)
                return;

            Interlocked.Exchange(ref _lastSseBroadcastMs, now);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    BroadcastStatusCore();
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _asyncBroadcastInFlight, 0);
                }
            });
        }

        private void BroadcastStatusCore()
        {
            if (!_running) return;
            List<SseClient> snap;
            lock (_sseLock)
            {
                if (_sseClients.Count == 0) return;
                snap = new List<SseClient>(_sseClients);
            }

            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            object statusObj = _getStatusPayload != null ? _getStatusPayload() : new { ok = true, app = "Hyperfetch" };
            byte[] frame = Encoding.UTF8.GetBytes("data: " + ser.Serialize(statusObj) + "\n\n");

            List<SseClient> dead = null;
            for (int i = 0; i < snap.Count; i++)
            {
                SseClient c = snap[i];
                try
                {
                    lock (c.WriteLock)
                    {
                        c.Stream.Write(frame, 0, frame.Length);
                        c.Stream.Flush();
                    }
                }
                catch
                {
                    if (dead == null) dead = new List<SseClient>();
                    dead.Add(c);
                }
            }
            if (dead != null)
            {
                lock (_sseLock)
                {
                    for (int i = 0; i < dead.Count; i++) _sseClients.Remove(dead[i]);
                }
                for (int i = 0; i < dead.Count; i++)
                {
                    try { dead[i].Stream.Close(); } catch { }
                    try { dead[i].Tcp.Close(); } catch { }
                }
            }
        }

        private async Task AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpListener listener = _listener;
                    if (listener == null) break;
                    TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    try
                    {
                        Task ignored = Task.Run(() => HandleClient(client));
                    }
                    catch
                    {
                        try { client.Close(); } catch { }
                    }
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private static bool IsLoopbackHostHeader(string hostHeader)
        {
            if (string.IsNullOrWhiteSpace(hostHeader)) return true;
            string h = hostHeader.Trim();
            if (h.StartsWith("[", StringComparison.Ordinal))
            {
                int closeBracket = h.IndexOf(']');
                if (closeBracket <= 0) return false;
                string ipv6 = h.Substring(1, closeBracket - 1);
                return string.Equals(ipv6, "::1", StringComparison.OrdinalIgnoreCase);
            }
            int colon = h.IndexOf(':');
            string hostPart = colon >= 0 ? h.Substring(0, colon) : h;
            return string.Equals(hostPart, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(hostPart, "localhost", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsOriginAllowed(string origin)
        {
            if (string.IsNullOrWhiteSpace(origin)) return true;
            string o = origin.Trim().TrimEnd('/');
            if (o.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                o.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase))
            {
                // Allowed at the CORS preflight layer; actual API access still requires either
                // a valid X-Hyperfetch-Token or IsPinnedExtensionOrigin() in IsRequestAuthorized().
                return true;
            }
            if (string.Equals(o, "http://127.0.0.1:" + _port, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(o, "http://localhost:" + _port, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (_port == 80 &&
                (string.Equals(o, "http://127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(o, "http://localhost", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            return false;
        }

        private bool IsPinnedExtensionOrigin(string origin)
        {
            if (string.IsNullOrWhiteSpace(origin)) return false;
            string o = origin.Trim().TrimEnd('/');
            if (string.Equals(o, "chrome-extension://" + ExtensionRegistrar.FixedExtensionId, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(_computedLocalExtId) &&
                string.Equals(o, "chrome-extension://" + _computedLocalExtId, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            byte[] ba = Encoding.UTF8.GetBytes(a);
            byte[] bb = Encoding.UTF8.GetBytes(b);
            if (ba.Length != bb.Length) return false;
            int diff = 0;
            for (int i = 0; i < ba.Length; i++) diff |= (ba[i] ^ bb[i]);
            return diff == 0;
        }

        private static string ExtractQueryParam(string rawPath, string key)
        {
            if (string.IsNullOrEmpty(rawPath)) return null;
            int q = rawPath.IndexOf('?');
            if (q < 0 || q + 1 >= rawPath.Length) return null;
            string[] parts = rawPath.Substring(q + 1).Split('&');
            for (int i = 0; i < parts.Length; i++)
            {
                int eq = parts[i].IndexOf('=');
                if (eq <= 0) continue;
                string k = parts[i].Substring(0, eq);
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                {
                    string rawVal = parts[i].Substring(eq + 1);
                    try { return Uri.UnescapeDataString(rawVal); }
                    catch { return rawVal; }
                }
            }
            return null;
        }

        private bool IsRequestAuthorized(string origin, string headerToken, string rawPath)
        {
            if (string.IsNullOrEmpty(_authToken)) return true;
            if (!string.IsNullOrEmpty(headerToken) && FixedTimeEquals(headerToken.Trim(), _authToken)) return true;
            string qToken = ExtractQueryParam(rawPath, "token");
            if (!string.IsNullOrEmpty(qToken) && FixedTimeEquals(qToken.Trim(), _authToken)) return true;
            if (IsPinnedExtensionOrigin(origin)) return true;
            return false;
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                try { client.NoDelay = true; } catch { }
                using (NetworkStream ns = client.GetStream())
                {
                    ns.ReadTimeout = 5000;
                    ns.WriteTimeout = 5000;

                    try
                    {
                        using (MemoryStream ms = new MemoryStream(4096))
                        {
                            byte[] buf = new byte[4096];
                            int headerEnd = -1;
                            int contentLength = 0;

                            while (headerEnd < 0)
                            {
                                int prevLen = (int)ms.Length;
                                int r = ns.Read(buf, 0, buf.Length);
                                if (r <= 0) break;
                                ms.Write(buf, 0, r);

                                int totalLen = (int)ms.Length;
                                int scanFrom = Math.Max(0, prevLen - 3);
                                headerEnd = FindHeaderEnd(ms.GetBuffer(), scanFrom, totalLen);
                                if (headerEnd < 0 && totalLen > MaxHeaderBytes)
                                {
                                    WriteResponseBytes(ns, 400, "application/json; charset=utf-8", InvalidJsonBodyBytes, null);
                                    return;
                                }
                            }

                            if (headerEnd < 0) return;

                            byte[] rawBuf = ms.GetBuffer();
                            string headerStr = Encoding.UTF8.GetString(rawBuf, 0, headerEnd);
                            string[] lines = headerStr.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                            if (lines.Length == 0) return;

                            string[] reqLine = lines[0].Split(' ');
                            string method = reqLine.Length > 0 ? reqLine[0].ToUpperInvariant() : "GET";
                            string rawPath = reqLine.Length > 1 ? reqLine[1] : "/";
                            int qIdx = rawPath.IndexOf('?');
                            string path = qIdx >= 0 ? rawPath.Substring(0, qIdx) : rawPath;

                            string reqOrigin = null;
                            string reqToken = null;
                            string reqHost = null;
                            for (int i = 1; i < lines.Length; i++)
                            {
                                string line = lines[i];
                                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                {
                                    int parsedLen;
                                    if (int.TryParse(line.Substring(15).Trim(), out parsedLen))
                                    {
                                        contentLength = parsedLen;
                                    }
                                }
                                else if (line.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase))
                                {
                                    reqOrigin = line.Substring(7).Trim();
                                }
                                else if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                                {
                                    reqHost = line.Substring(5).Trim();
                                }
                                else if (line.StartsWith("X-Hyperfetch-Token:", StringComparison.OrdinalIgnoreCase))
                                {
                                    reqToken = line.Substring(19).Trim();
                                }
                            }

                            if (!IsLoopbackHostHeader(reqHost))
                            {
                                BridgeDiagnostics.LogThrottled("api_forbidden_host", 5, "api_forbidden_host", rawPath, reqHost);
                                WriteResponseBytes(ns, 403, "application/json; charset=utf-8", ForbiddenHostBodyBytes, null, false);
                                return;
                            }

                            if (!IsOriginAllowed(reqOrigin))
                            {
                                BridgeDiagnostics.LogThrottled("api_forbidden_origin", 5, "api_forbidden_origin", rawPath, reqOrigin);
                                WriteResponseBytes(ns, 403, "application/json; charset=utf-8", ForbiddenOriginBodyBytes, null, false);
                                return;
                            }

                            string corsOrigin = !string.IsNullOrWhiteSpace(reqOrigin)
                                ? reqOrigin
                                : (string.IsNullOrEmpty(_authToken) ? "*" : null);

                            if (contentLength < 0)
                            {
                                WriteResponseBytes(ns, 400, "application/json; charset=utf-8", InvalidJsonBodyBytes, corsOrigin);
                                return;
                            }
                            if (contentLength > MaxBodyBytes)
                            {
                                WriteResponseBytes(ns, 413, "application/json; charset=utf-8", PayloadTooLargeBodyBytes, corsOrigin);
                                return;
                            }

                            int bodyStart = headerEnd + 4;
                            int bodyReceived = (int)ms.Length - bodyStart;
                            while (bodyReceived < contentLength)
                            {
                                int r = ns.Read(buf, 0, Math.Min(buf.Length, contentLength - bodyReceived));
                                if (r <= 0) break;
                                ms.Write(buf, 0, r);
                                bodyReceived += r;
                            }

                            rawBuf = ms.GetBuffer();
                            int finalLen = (int)ms.Length;
                            string bodyStr = contentLength > 0 && finalLen >= bodyStart + contentLength
                                ? Encoding.UTF8.GetString(rawBuf, bodyStart, contentLength)
                                : "";

                            if (method == "OPTIONS")
                            {
                                WriteResponseBytes(ns, 200, "application/json; charset=utf-8", OptionsBodyBytes, corsOrigin);
                                BridgeDiagnostics.LogThrottled("api_options", 15, "api_options_ok", rawPath);
                                return;
                            }

                            if (method == "GET" && (path == "/" || path.StartsWith("/dashboard", StringComparison.OrdinalIgnoreCase)))
                            {
                                // Never expose the embedded HF_TOKEN HTML page over cross-origin / extension fetch().
                                if (!string.IsNullOrWhiteSpace(reqOrigin) &&
                                    (reqOrigin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                                     reqOrigin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase)))
                                {
                                    WriteResponseBytes(ns, 403, "application/json; charset=utf-8", ForbiddenOriginBodyBytes, null, false);
                                    return;
                                }
                                WriteResponseBytes(ns, 200, "text/html; charset=utf-8", _dashboardHtmlBytes, null, false);
                                return;
                            }

                            if (method == "GET" && (path == "/api/ping" || path.StartsWith("/api/ping/", StringComparison.OrdinalIgnoreCase)))
                            {
                                WriteResponseBytes(ns, 200, "application/json; charset=utf-8", PingBodyBytes, corsOrigin);
                                BridgeDiagnostics.LogThrottled("api_ping", 15, "api_ping_ok", rawPath);
                                return;
                            }

                            if (!IsRequestAuthorized(reqOrigin, reqToken, rawPath))
                            {
                                BridgeDiagnostics.LogThrottled("api_unauthorized", 5, "api_unauthorized", rawPath, reqOrigin ?? "");
                                WriteResponseBytes(ns, 401, "application/json; charset=utf-8", UnauthorizedBodyBytes, corsOrigin);
                                return;
                            }

                            if (method == "GET" && (path == "/api/events" || path.StartsWith("/api/events/", StringComparison.OrdinalIgnoreCase)))
                            {
                                HandleSseStream(client, ns, corsOrigin);
                                return;
                            }

                            JavaScriptSerializer ser = new JavaScriptSerializer();
                            ser.MaxJsonLength = int.MaxValue;

                            if (method == "GET" && (path == "/api/status" || path.StartsWith("/api/status/", StringComparison.OrdinalIgnoreCase) ||
                                path == "/api/downloads" || path.StartsWith("/api/downloads/", StringComparison.OrdinalIgnoreCase)))
                            {
                                object statusObj = _getStatusPayload != null ? _getStatusPayload() : new { ok = true, app = "Hyperfetch" };
                                WriteResponse(ns, 200, "application/json; charset=utf-8", ser.Serialize(statusObj), corsOrigin);
                                BridgeDiagnostics.LogThrottled("api_status", 15, "api_status_ok", rawPath);
                                return;
                            }

                            if (method == "POST" && (path == "/api/batch" || path.StartsWith("/api/batch/", StringComparison.OrdinalIgnoreCase)))
                            {
                                BatchCapturePayload batch;
                                try
                                {
                                    batch = ser.Deserialize<BatchCapturePayload>(bodyStr);
                                }
                                catch
                                {
                                    WriteResponseBytes(ns, 400, "application/json; charset=utf-8", InvalidJsonBodyBytes, corsOrigin);
                                    return;
                                }
                                if (batch == null || batch.urls == null || batch.urls.Length == 0)
                                {
                                    WriteResponseBytes(ns, 400, "application/json; charset=utf-8", MissingUrlBodyBytes, corsOrigin);
                                    return;
                                }
                                string customExcluded = _getExcludedHosts != null ? _getExcludedHosts() : null;
                                int queued = 0;
                                if (_onBatchCapture != null)
                                {
                                    _onBatchCapture(batch);
                                    for (int u = 0; u < batch.urls.Length; u++)
                                    {
                                        if (!string.IsNullOrWhiteSpace(batch.urls[u]) && !AppConfig.IsExcludedHost(batch.urls[u], customExcluded))
                                            queued++;
                                    }
                                }
                                else if (_onCapture != null)
                                {
                                    for (int u = 0; u < batch.urls.Length; u++)
                                    {
                                        string rawU = batch.urls[u];
                                        if (string.IsNullOrWhiteSpace(rawU) || AppConfig.IsExcludedHost(rawU, customExcluded)) continue;
                                        _onCapture(new CapturePayload
                                        {
                                            url = rawU.Trim(),
                                            referer = batch.referer,
                                            cookies = batch.cookies,
                                            userAgent = batch.userAgent,
                                            headers = batch.headers
                                        });
                                        queued++;
                                    }
                                }
                                WriteResponse(ns, 200, "application/json; charset=utf-8", "{\"ok\":true,\"queued\":" + queued + "}", corsOrigin);
                                return;
                            }

                            if (method == "POST" && (path == "/api/downloads" || path.StartsWith("/api/downloads/", StringComparison.OrdinalIgnoreCase)))
                            {
                                CapturePayload payload;
                                try
                                {
                                    payload = ser.Deserialize<CapturePayload>(bodyStr);
                                }
                                catch
                                {
                                    BridgeDiagnostics.Log("api_bad_request", "", "invalid_json");
                                    WriteResponseBytes(ns, 400, "application/json; charset=utf-8", InvalidJsonBodyBytes, corsOrigin);
                                    return;
                                }

                                if (payload != null && !string.IsNullOrWhiteSpace(payload.url))
                                {
                                    string customExcluded = _getExcludedHosts != null ? _getExcludedHosts() : null;
                                    if (AppConfig.IsExcludedHost(payload.url, customExcluded))
                                    {
                                        BridgeDiagnostics.Log("api_excluded", payload.url, payload.fileName);
                                        WriteResponseBytes(ns, 400, "application/json; charset=utf-8", ExcludedHostBodyBytes, corsOrigin);
                                        return;
                                    }

                                    BridgeDiagnostics.Log("api_captured", payload.url, payload.fileName);
                                    if (_onCapture != null)
                                    {
                                        _onCapture(payload);
                                    }
                                    WriteResponseBytes(ns, 200, "application/json; charset=utf-8", CapturedBodyBytes, corsOrigin);
                                }
                                else
                                {
                                    BridgeDiagnostics.Log("api_bad_request", "", "missing_url");
                                    WriteResponseBytes(ns, 400, "application/json; charset=utf-8", MissingUrlBodyBytes, corsOrigin);
                                }
                                return;
                            }

                            if (method == "POST" && (path == "/api/action" || path.StartsWith("/api/action/", StringComparison.OrdinalIgnoreCase)))
                            {
                                ActionPayload act;
                                try
                                {
                                    act = ser.Deserialize<ActionPayload>(bodyStr);
                                }
                                catch
                                {
                                    WriteResponseBytes(ns, 400, "application/json; charset=utf-8", InvalidJsonBodyBytes, corsOrigin);
                                    return;
                                }

                                if (act != null && !string.IsNullOrEmpty(act.id) && !string.IsNullOrEmpty(act.action))
                                {
                                    if (_onAction != null) _onAction(act.id, act.action);
                                    WriteResponseBytes(ns, 200, "application/json; charset=utf-8", OptionsBodyBytes, corsOrigin);
                                }
                                else
                                {
                                    WriteResponseBytes(ns, 400, "application/json; charset=utf-8", BadActionBodyBytes, corsOrigin);
                                }
                                return;
                            }

                            WriteResponseBytes(ns, 404, "application/json; charset=utf-8", NotFoundBodyBytes, corsOrigin);
                            BridgeDiagnostics.LogThrottled("api_404", 5, "api_not_found", rawPath, method);
                        }
                    }
                    catch (Exception ex)
                    {
                        BridgeDiagnostics.Log("api_error", "", ex.Message);
                    }
                }
            }
        }

        private void HandleSseStream(TcpClient client, NetworkStream ns, string corsOrigin)
        {
            SseClient sse = new SseClient(client, ns);
            lock (_sseLock)
            {
                if (_sseClients.Count >= MaxSseClients)
                {
                    WriteResponseBytes(ns, 503, "application/json; charset=utf-8", BusyBodyBytes, corsOrigin);
                    return;
                }
                _sseClients.Add(sse);
            }

            try
            {
                StringBuilder hdr = new StringBuilder();
                hdr.Append("HTTP/1.1 200 OK\r\n");
                hdr.Append("Content-Type: text/event-stream; charset=utf-8\r\n");
                if (!string.IsNullOrEmpty(corsOrigin))
                {
                    hdr.Append("Access-Control-Allow-Origin: ").Append(corsOrigin).Append("\r\n");
                    if (corsOrigin != "*") hdr.Append("Vary: Origin\r\n");
                }
                hdr.Append("Access-Control-Allow-Private-Network: true\r\n");
                hdr.Append("Cache-Control: no-cache\r\n");
                hdr.Append("Connection: keep-alive\r\n\r\n");
                byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr.ToString());

                JavaScriptSerializer ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                object initObj = _getStatusPayload != null ? _getStatusPayload() : new { ok = true, app = "Hyperfetch" };
                byte[] initData = Encoding.UTF8.GetBytes("data: " + ser.Serialize(initObj) + "\n\n");

                lock (sse.WriteLock)
                {
                    ns.Write(hdrBytes, 0, hdrBytes.Length);
                    ns.Write(initData, 0, initData.Length);
                    ns.Flush();
                }

                byte[] heartbeat = Encoding.ASCII.GetBytes(": ping\n\n");
                long lastPingMs = _sseClock.ElapsedMilliseconds;
                while (_running)
                {
                    if (client.Client.Poll(200000, SelectMode.SelectRead))
                    {
                        if (client.Client.Available == 0) break;
                        byte[] drain = new byte[64];
                        int r = ns.Read(drain, 0, drain.Length);
                        if (r <= 0) break;
                    }
                    long now = _sseClock.ElapsedMilliseconds;
                    if (now - lastPingMs >= 15000)
                    {
                        lastPingMs = now;
                        lock (sse.WriteLock)
                        {
                            ns.Write(heartbeat, 0, heartbeat.Length);
                            ns.Flush();
                        }
                    }
                }
            }
            catch { }
            finally
            {
                lock (_sseLock)
                {
                    _sseClients.Remove(sse);
                }
            }
        }

        private static string GetDarkWebDashboardHtml(string authToken)
        {
            string safeToken = (authToken ?? "").Replace("\\", "").Replace("\"", "").Replace("'", "");
            string html = @"<!DOCTYPE html>
<html lang=""en"">
<head>
<meta charset=""UTF-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
<title>Hyperfetch - Dark Dashboard</title>
<style>
  :root {
    --bg-canvas: #0d0e10;
    --bg-surface: #191b22;
    --bg-header: #21232c;
    --bg-elevated: #262934;
    --border: #2e323e;
    --text-main: #eef0f6;
    --text-sec: #b0b6c4;
    --text-muted: #767c8c;
    --accent: #7c72f6;
    --accent-grad: linear-gradient(90deg, #56a8f5, #a367f7);
    --accent-ink: #ffffff;
    --accent-text: #8898fc;
    --success: #34c759;
    --warn: #f59e0b;
    --danger: #ef5350;
  }
  [data-theme=""light""] {
    --bg-canvas: #eaebed;
    --bg-surface: #f3f3f6;
    --bg-header: #dfdfe4;
    --bg-elevated: #d8d9df;
    --border: #ccccd4;
    --text-main: #1c1e24;
    --text-sec: #4e525e;
    --text-muted: #787d8a;
    --accent-text: #5e4ed6;
  }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    padding: 20px 22px;
    background: var(--bg-canvas);
    color: var(--text-main);
    font-family: ""Segoe UI Variable Text"", ""Segoe UI"", system-ui, -apple-system, sans-serif;
    font-size: 13px;
  }
  .shell {
    max-width: 1240px;
    margin: 0 auto;
    display: flex;
    flex-direction: column;
    gap: 12px;
  }
  header.card-bar {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
    padding: 14px 18px;
    background: var(--bg-surface);
    border: 1px solid var(--border);
    border-radius: 12px;
  }
  .brand {
    display: flex;
    align-items: center;
    gap: 12px;
    font-size: 15px;
    font-weight: 700;
  }
  .brand-icon { width: 28px; height: 28px; flex-shrink: 0; }
  .stats-pill {
    padding: 0;
    color: var(--text-muted);
    font-size: 12px;
    font-family: ""Cascadia Mono"", Consolas, monospace;
  }
  .bar-add {
    display: flex;
    gap: 10px;
    padding: 12px 16px;
    background: var(--bg-surface);
    border: 1px solid var(--border);
    border-radius: 12px;
  }
  input[type=""text""] {
    flex: 1;
    background: var(--bg-canvas);
    border: 1px solid var(--border);
    color: var(--text-main);
    padding: 10px 12px;
    border-radius: 8px;
    font-size: 13px;
    font-family: inherit;
  }
  input[type=""text""]:focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 1px;
    border-color: var(--accent);
  }
  button {
    background: var(--accent);
    color: var(--accent-ink);
    border: 0;
    border-radius: 8px;
    padding: 9px 16px;
    font-weight: 700;
    font-size: 13px;
    font-family: inherit;
    cursor: pointer;
    transition: filter 0.15s ease;
  }
  button:hover { filter: brightness(1.06); }
  button:focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 2px;
  }
  button.sec {
    background: transparent;
    border: 1px solid var(--border);
    color: var(--text-sec);
  }
  button.sec:hover { background: var(--bg-elevated); color: var(--text-main); }
  button.danger {
    background: transparent;
    border: 1px solid var(--border);
    color: var(--danger);
  }
  button.danger:hover { background: rgba(217, 105, 95, 0.14); }
  button:disabled { opacity: 0.45; cursor: not-allowed; }
  .table-card {
    background: var(--bg-surface);
    border: 1px solid var(--border);
    border-radius: 12px;
    padding: 4px 12px 12px;
    overflow-x: auto;
  }
  table {
    width: 100%;
    border-collapse: collapse;
  }
  th, td {
    padding: 10px 12px;
    text-align: left;
    vertical-align: middle;
  }
  th {
    color: var(--text-muted);
    font-size: 10.5px;
    font-weight: 700;
    letter-spacing: 0.06em;
    text-transform: uppercase;
    border-bottom: 1px solid var(--border);
  }
  tbody tr + tr td { border-top: 1px solid var(--border); }
  tbody tr:hover td { background: var(--bg-elevated); }
  td:nth-child(2), td:nth-child(5), td:nth-child(6) {
    font-family: ""Cascadia Mono"", Consolas, monospace;
    font-size: 12px;
    color: var(--text-sec);
  }
  select.ctrl-sel {
    background: var(--bg-elevated);
    border: 1px solid var(--border);
    color: var(--text-sec);
    border-radius: 8px;
    padding: 7px 10px;
    font-size: 12px;
    font-family: inherit;
    cursor: pointer;
  }
  .hdr-controls { display: flex; align-items: center; gap: 8px; }
  .status-pill {
    display: inline-flex;
    align-items: center;
    gap: 7px;
    padding: 0;
    background: none;
    font-size: 12px;
    font-weight: 600;
    color: var(--text-sec);
  }
  .status-pill::before {
    content: """";
    width: 6px;
    height: 6px;
    border-radius: 50%;
    background: currentColor;
  }
  .status-pill.done { color: var(--success); }
  .status-pill.verifying { color: #a367f7; }
  .status-pill.active { color: var(--accent-text); }
  .status-pill.error { color: var(--danger); }
  .status-pill.paused { color: var(--warn); }
  .prog-track {
    position: relative;
    width: 100%;
    height: 18px;
    background: transparent;
    border: 0;
    border-radius: 0;
  }
  .prog-track::before {
    content: """";
    position: absolute;
    left: 0;
    right: 0;
    bottom: 0;
    height: 4px;
    background: var(--bg-elevated);
    border-radius: 2px;
  }
  .prog-fill {
    position: absolute;
    left: 0;
    bottom: 0;
    height: 4px;
    background: var(--accent);
    border-radius: 2px;
  }
  .prog-fill.verifying {
    background: linear-gradient(90deg, #56a8f5, #a367f7, #56a8f5);
    background-size: 200% 100%;
    animation: verifyPulse 1.2s linear infinite;
  }
  @keyframes verifyPulse {
    0% { background-position: 0% 50%; }
    100% { background-position: 200% 50%; }
  }
  .prog-fill.done { background: var(--success); }
  .prog-label {
    position: absolute;
    left: 0;
    top: -2px;
    font-family: ""Cascadia Mono"", Consolas, monospace;
    font-size: 11px;
    color: var(--text-sec);
  }
  .seg-map {
    position: relative;
    height: 4px;
    background: var(--bg-elevated);
    border: 0;
    border-radius: 2px;
    margin-top: 7px;
    overflow: hidden;
  }
  .act-group { display: flex; gap: 6px; }
</style>
</head>
<body>
  <div class=""shell"">
    <header class=""card-bar"">
      <div class=""brand"">
        <svg class=""brand-icon"" viewBox=""0 0 64 64"" fill=""none"">
          <defs>
            <linearGradient id=""hfBg"" x1=""8"" y1=""6"" x2=""56"" y2=""58"" gradientUnits=""userSpaceOnUse"">
              <stop offset=""0%"" stop-color=""#191b22""/>
              <stop offset=""100%"" stop-color=""#0f1016""/>
            </linearGradient>
            <linearGradient id=""hfGrad"" x1=""8"" y1=""6"" x2=""56"" y2=""58"" gradientUnits=""userSpaceOnUse"">
              <stop offset=""0%"" stop-color=""#56a8f5""/>
              <stop offset=""100%"" stop-color=""#a367f7""/>
            </linearGradient>
            <linearGradient id=""hfH"" x1=""20"" y1=""18"" x2=""44"" y2=""46"" gradientUnits=""userSpaceOnUse"">
              <stop offset=""0%"" stop-color=""#fafbff""/>
              <stop offset=""100%"" stop-color=""#8898fc""/>
            </linearGradient>
          </defs>
          <polygon points=""32,5 55.5,18.5 55.5,45.5 32,59 8.5,45.5 8.5,18.5"" fill=""url(#hfBg)"" stroke=""url(#hfGrad)"" stroke-width=""3.2"" stroke-linejoin=""round""/>
          <polygon points=""32,9.5 51.5,20.8 51.5,43.2 32,54.5 12.5,43.2 12.5,20.8"" fill=""none"" stroke=""rgba(136,152,252,0.22)"" stroke-width=""1.2"" stroke-linejoin=""round""/>
          <rect x=""20.5"" y=""18.5"" width=""5.6"" height=""27"" rx=""2.8"" fill=""url(#hfH)""/>
          <rect x=""37.9"" y=""18.5"" width=""5.6"" height=""27"" rx=""2.8"" fill=""url(#hfH)""/>
          <path d=""M23.5 29.5 L32 36.2 L40.5 29.5"" fill=""none"" stroke=""url(#hfH)"" stroke-width=""4.6"" stroke-linecap=""round"" stroke-linejoin=""round""/>
          <polygon points=""32,40.5 35.6,44.1 32,47.7 28.4,44.1"" fill=""url(#hfGrad)""/>
        </svg>
        <span>Hyperfetch Accelerator - Dashboard <small style=""font-weight:500;opacity:0.65;font-size:12px;margin-left:6px"">v" + AppConstants.Version + @"</small></span>
      </div>
      <div class=""hdr-controls"">
        <div id=""hdrStats"" class=""stats-pill"">Connecting...</div>
        <select id=""selSpeed"" class=""ctrl-sel"" onchange=""sendAct('global','limit:' + this.value)"">
          <option value=""0"">Speed: Unlimited</option>
          <option value=""122"">Limit: 1 Mbps</option>
          <option value=""610"">Limit: 5 Mbps</option>
          <option value=""1221"">Limit: 10 Mbps</option>
          <option value=""3052"">Limit: 25 Mbps</option>
          <option value=""6104"">Limit: 50 Mbps</option>
          <option value=""12207"">Limit: 100 Mbps</option>
        </select>
        <button class=""sec"" id=""btnTheme"" onclick=""toggleWebTheme()"">Theme: Dark</button>
      </div>
    </header>
    <div class=""bar-add"">
      <input type=""text"" id=""urlInput"" placeholder=""Paste direct HTTP/HTTPS URL to accelerate with multi-segment work stealing..."">
      <button onclick=""addDownload()"">+ Add Download</button>
      <button class=""sec"" onclick=""toggleBatch()"">Batch</button>
    </div>
    <div id=""batchPanel"" class=""bar-add"" style=""display:none;flex-direction:column;gap:8px"">
      <textarea id=""batchInput"" rows=""3"" style=""width:100%;background:var(--bg-canvas);border:1px solid var(--border);color:var(--text-main);border-radius:8px;padding:8px;font-family:inherit"" placeholder=""One URL per line, supports ranges like https://host/part[01-10].rar""></textarea>
      <div style=""display:flex;justify-content:flex-end;gap:8px"">
        <button class=""sec"" onclick=""toggleBatch()"">Cancel</button>
        <button onclick=""addBatch()"">Queue Batch</button>
      </div>
    </div>
    <div class=""bar-add"" style=""padding:8px 14px"">
      <input type=""text"" id=""searchBox"" oninput=""renderLast()"" placeholder=""Filter by filename or URL..."">
      <select id=""catFilter"" class=""ctrl-sel"" onchange=""renderLast()"">
        <option value=""All"">All Categories</option>
        <option value=""Unfinished"">Unfinished</option>
        <option value=""Finished"">Finished</option>
        <option value=""Programs"">Programs</option>
        <option value=""Compressed"">Compressed</option>
        <option value=""Video"">Video</option>
        <option value=""Music"">Music</option>
        <option value=""Documents"">Documents</option>
        <option value=""General"">General</option>
      </select>
    </div>
    <main class=""table-card"">
      <table>
        <thead>
          <tr>
            <th>File Name & Live Byte Map</th>
            <th>Size</th>
            <th>Status</th>
            <th style=""width:185px"">Progress</th>
            <th>Transfer Rate</th>
            <th>Segments</th>
            <th>Category</th>
            <th>Actions</th>
          </tr>
        </thead>
        <tbody id=""rows""></tbody>
      </table>
    </main>
  </div>
<script>
const HF_TOKEN = ""__HF_TOKEN__"";
function apiHeaders(extra) {
  const h = Object.assign({}, extra || {});
  if (HF_TOKEN) h['X-Hyperfetch-Token'] = HF_TOKEN;
  return h;
}
function escHtml(s) {
  return String(s == null ? '' : s)
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/""/g, '&quot;')
    .replace(/'/g, '&#39;');
}
function fmtBytes(b) {
  if (!b || b <= 0) return '0 B';
  const u = ['B','KB','MB','GB','TB'];
  let i = 0, v = b;
  while (v >= 1024 && i < u.length - 1) { v /= 1024; i++; }
  return (i === 0 ? v : v.toFixed(2)) + ' ' + u[i];
}
function toggleBatch() {
  const el = document.getElementById('batchPanel');
  el.style.display = el.style.display === 'none' ? 'flex' : 'none';
}
async function addBatch() {
  const txt = document.getElementById('batchInput').value;
  const urls = txt.split(/\r?\n/).map(s => s.trim()).filter(Boolean);
  if (urls.length === 0) return;
  await fetch('/api/batch', {
    method: 'POST',
    headers: apiHeaders({'Content-Type':'application/json'}),
    body: JSON.stringify({ urls })
  });
  document.getElementById('batchInput').value = '';
  toggleBatch();
  poll();
}
async function addDownload() {
  const inp = document.getElementById('urlInput');
  const url = inp.value.trim();
  if (!url) return;
  await fetch('/api/downloads', {
    method: 'POST',
    headers: apiHeaders({'Content-Type':'application/json'}),
    body: JSON.stringify({ url })
  });
  inp.value = '';
  poll();
}
async function sendAct(id, action) {
  await fetch('/api/action', {
    method: 'POST',
    headers: apiHeaders({'Content-Type':'application/json'}),
    body: JSON.stringify({ id, action })
  });
  poll();
}
document.getElementById('urlInput').addEventListener('keydown', function(e) {
  if (e.key === 'Enter') addDownload();
});
let currentTheme = 'Dark';
let lastPayload = null;
function toggleWebTheme() {
  const next = currentTheme === 'Light' ? 'Dark' : 'Light';
  sendAct('global', 'theme:' + next);
}
function applyStatusPayload(d) {
  if (!d) return;
  lastPayload = d;
  currentTheme = d.themeMode || 'Dark';
  document.documentElement.setAttribute('data-theme', currentTheme === 'Light' ? 'light' : 'dark');
  document.getElementById('btnTheme').textContent = 'Theme: ' + (currentTheme === 'Light' ? 'White' : 'Dark');
  const selSpeed = document.getElementById('selSpeed');
  if (selSpeed && document.activeElement !== selSpeed && typeof d.speedLimitKbps === 'number') {
    const valStr = String(d.speedLimitKbps);
    let hasOpt = Array.from(selSpeed.options).some(o => o.value === valStr);
    let customOpt = document.getElementById('optCustomSpeed');
    if (!hasOpt) {
      if (!customOpt) {
        customOpt = document.createElement('option');
        customOpt.id = 'optCustomSpeed';
        selSpeed.appendChild(customOpt);
      }
      customOpt.value = valStr;
      const mbpsVal = ((d.speedLimitKbps * 1024 * 8) / 1000000).toFixed(2).replace(/\.?0+$/, '');
      customOpt.textContent = 'Custom: ' + mbpsVal + ' Mbps';
    } else if (customOpt && customOpt.value !== valStr) {
      customOpt.remove();
    }
    selSpeed.value = valStr;
  }
  document.getElementById('hdrStats').textContent =
    `Active: ${d.activeDownloads || 0} | Total Queue: ${(d.downloads || []).length} | Port: ${d.port}`;
  const tbody = document.getElementById('rows');
  const q = (document.getElementById('searchBox').value || '').trim().toLowerCase();
  const cat = document.getElementById('catFilter').value || 'All';
  const list = (d.downloads || []).filter(it => {
    if (q && !(String(it.FileName || '').toLowerCase().includes(q) || String(it.Url || '').toLowerCase().includes(q))) return false;
    if (cat === 'Finished') return it.Status === 'Completed';
    if (cat === 'Unfinished') return it.Status !== 'Completed';
    if (cat !== 'All') return String(it.Category || '').toLowerCase() === cat.toLowerCase();
    return true;
  });
  if (list.length === 0) {
    tbody.innerHTML = `<tr><td colspan=""8"" style=""color:var(--text-muted);text-align:center;padding:30px"">Queue is empty. Paste a URL above or click any download link in Chrome.</td></tr>`;
    return;
  }
  tbody.innerHTML = list.map(it => {
    const pct = Math.max(0, Math.min(100, Number(it.ProgressPercent) || 0)).toFixed(1);
    const done = it.Status === 'Completed';
    const verifying = it.Status === 'Verifying';
    const active = it.Status === 'Downloading' || it.Status === 'Connecting';
    const paused = it.Status === 'Paused';
    const stClass = done ? 'done' : (verifying ? 'verifying' : (active ? 'active' : (paused ? 'paused' : (it.Status === 'Error' ? 'error' : ''))));
    const stLabel = verifying ? 'Verifying...' : (it.Status || '');
    const speedLabel = verifying ? 'Checking...' : (it.SpeedBps > 0.1 ? (((Number(it.SpeedBps) * 8) / 1000000).toFixed(2) + ' Mbps') : '-');
    const toggleDisabled = (verifying || done) ? 'disabled' : '';
    const toggleLabel = (it.Status === 'Downloading' || it.Status === 'Connecting' || verifying) ? 'Pause' : 'Resume';
    const segs = it.Segments || [];
    const maxConn = Number(it.MaxConnections) || 1;
    const segLabel = (done && segs.length === 0) ? (maxConn + ' / ' + maxConn) : (segs.length + ' / ' + maxConn);
    let segBars = '';
    if (verifying) {
      segBars = `<div class=""seg-map""><div class=""prog-fill verifying"" style=""position:absolute;inset:0;height:100%;border-radius:0""></div></div>`;
    } else if (it.TotalBytes > 0 && segs.length > 0) {
      segBars = `<div class=""seg-map"">` + segs.map(s => {
        const left = (s.StartByte / it.TotalBytes * 100).toFixed(2);
        const w = Math.max(0, (Math.min(s.CurrentByte, s.EndByte + 1) - s.StartByte) / it.TotalBytes * 100).toFixed(2);
        return `<div style=""position:absolute;left:${left}%;width:${w}%;top:0;bottom:0;background:var(--accent)""></div>`;
      }).join('') + `</div>`;
    }
    const idAttr = escHtml(it.Id);
    const errNote = it.ErrorMessage ? `<div style=""color:var(--danger);font-size:11px;margin-top:3px"">${escHtml(it.ErrorMessage)}</div>` : '';
    const shaNote = it.Sha256 ? `<div style=""color:var(--text-muted);font-size:10.5px;margin-top:2px"">SHA-256: ${escHtml(it.Sha256.slice(0, 16))}...</div>` : '';
    return `<tr>
      <td><strong>${escHtml(it.FileName)}</strong>${segBars}${errNote}${shaNote}</td>
      <td>${fmtBytes(it.DownloadedBytes)} / ${fmtBytes(it.TotalBytes)}</td>
      <td><span class=""status-pill ${stClass}"">${escHtml(stLabel)}</span></td>
      <td>
        <div class=""prog-track"">
          <div class=""prog-fill ${done ? 'done' : (verifying ? 'verifying' : '')}"" style=""width:${pct}%""></div>
          <div class=""prog-label"">${pct}%</div>
        </div>
      </td>
      <td>${speedLabel}</td>
      <td>${segLabel}</td>
      <td>${escHtml(it.Category)}</td>
      <td>
        <div class=""act-group"">
          <button class=""sec"" ${toggleDisabled} onclick=""sendAct('${idAttr}','toggle')"">${toggleLabel}</button>
          <button class=""danger"" onclick=""sendAct('${idAttr}','delete')"">Delete</button>
        </div>
      </td>
    </tr>`;
  }).join('');
}
function renderLast() { if (lastPayload) applyStatusPayload(lastPayload); }
let pollInFlight = false;
let pollTimer = null;
let sseConnected = false;
function scheduleNextPoll() {
  if (pollTimer) clearTimeout(pollTimer);
  if (sseConnected) return;
  pollTimer = setTimeout(poll, document.hidden ? 2500 : 1200);
}
document.addEventListener('visibilitychange', function() {
  if (!document.hidden && !sseConnected) poll();
});
async function poll() {
  if (pollInFlight) return;
  pollInFlight = true;
  const ctrl = new AbortController();
  const timeoutId = setTimeout(() => ctrl.abort(), 3000);
  try {
    const r = await fetch('/api/downloads', { cache: 'no-store', headers: apiHeaders(), signal: ctrl.signal });
    const d = await r.json();
    applyStatusPayload(d);
  } catch {}
  finally {
    clearTimeout(timeoutId);
    pollInFlight = false;
    scheduleNextPoll();
  }
}
try {
  const sseUrl = HF_TOKEN ? ('/api/events?token=' + encodeURIComponent(HF_TOKEN)) : '/api/events';
  const es = new EventSource(sseUrl);
  es.onopen = function() {
    sseConnected = true;
    if (pollTimer) { clearTimeout(pollTimer); pollTimer = null; }
  };
  es.onmessage = function(ev) {
    sseConnected = true;
    try { applyStatusPayload(JSON.parse(ev.data)); } catch {}
  };
  es.onerror = function() {
    sseConnected = false;
    scheduleNextPoll();
  };
} catch {}
poll();
</script>
</body>
</html>";
            return html.Replace("__HF_TOKEN__", safeToken);
        }

        private static int FindHeaderEnd(byte[] data, int startIndex, int length)
        {
            int limit = length - 4;
            for (int i = Math.Max(0, startIndex); i <= limit; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private static void WriteResponse(NetworkStream ns, int statusCode, string contentType, string bodyText, string corsOrigin = "*")
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(bodyText ?? "");
            WriteResponseBytes(ns, statusCode, contentType, bodyBytes, corsOrigin);
        }

        private static void WriteResponseBytes(NetworkStream ns, int statusCode, string contentType, byte[] bodyBytes, string corsOrigin = "*", bool allowPna = true)
        {
            if (bodyBytes == null) bodyBytes = new byte[0];
            string statusText;
            switch (statusCode)
            {
                case 200: statusText = "OK"; break;
                case 400: statusText = "Bad Request"; break;
                case 401: statusText = "Unauthorized"; break;
                case 403: statusText = "Forbidden"; break;
                case 413: statusText = "Payload Too Large"; break;
                case 503: statusText = "Service Unavailable"; break;
                default: statusText = "Not Found"; break;
            }
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(statusCode).Append(' ').Append(statusText).Append("\r\n");
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            if (!string.IsNullOrEmpty(corsOrigin))
            {
                sb.Append("Access-Control-Allow-Origin: ").Append(corsOrigin).Append("\r\n");
                if (corsOrigin != "*") sb.Append("Vary: Origin\r\n");
            }
            if (allowPna)
            {
                sb.Append("Access-Control-Allow-Private-Network: true\r\n");
                sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
                sb.Append("Access-Control-Allow-Headers: Content-Type, X-Hyperfetch-Token, Access-Control-Request-Private-Network\r\n");
            }
            sb.Append("Cache-Control: no-store, no-cache, must-revalidate\r\n");
            sb.Append("Pragma: no-cache\r\n");
            sb.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");

            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            ns.Write(headerBytes, 0, headerBytes.Length);
            if (bodyBytes.Length > 0)
            {
                ns.Write(bodyBytes, 0, bodyBytes.Length);
            }
            ns.Flush();
        }

        public void Dispose()
        {
            Stop();
        }
    }

    /// <summary>
    /// Buffers UI-thread bridge callbacks received before a Form/Control creates its native handle
    /// and flushes them in FIFO order once OnHandleCreated runs.
    /// </summary>
    public sealed class BridgeUiDispatcher
    {
        private readonly object _sync = new object();
        private readonly List<Action> _pending = new List<Action>();

        public int PendingCount
        {
            get { lock (_sync) { return _pending.Count; } }
        }

        public bool DispatchOrQueue(Control target, Action action)
        {
            if (target == null || action == null || target.IsDisposed || target.Disposing) return false;

            List<Action> backlog = null;
            lock (_sync)
            {
                if (target.IsDisposed || target.Disposing) return false;
                if (!target.IsHandleCreated)
                {
                    if (_pending.Count < 256)
                        _pending.Add(action);
                    return false;
                }
                if (_pending.Count > 0)
                {
                    backlog = new List<Action>(_pending);
                    _pending.Clear();
                }
            }

            if (backlog != null)
            {
                foreach (Action queued in backlog)
                {
                    if (target.IsDisposed || target.Disposing || !target.IsHandleCreated) return false;
                    try { target.BeginInvoke(queued); } catch { }
                }
            }

            try
            {
                if (target.IsDisposed || target.Disposing || !target.IsHandleCreated) return false;
                target.BeginInvoke(action);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public int Flush(Control target)
        {
            if (target == null || target.IsDisposed || target.Disposing || !target.IsHandleCreated) return 0;

            List<Action> snapshot;
            lock (_sync)
            {
                if (_pending.Count == 0) return 0;
                snapshot = new List<Action>(_pending);
                _pending.Clear();
            }

            int invoked = 0;
            foreach (Action act in snapshot)
            {
                if (target.IsDisposed || target.Disposing || !target.IsHandleCreated) break;
                try
                {
                    target.BeginInvoke(act);
                    invoked++;
                }
                catch { }
            }
            return invoked;
        }
    }

    /// <summary>
    /// Lightweight rotating bridge capture trace written alongside HyperFetch.exe without tokens/queries.
    /// </summary>
    public static class BridgeDiagnostics
    {
        private static readonly object TraceLock = new object();
        private const long MaxLogBytes = 65536;
        private const int MaxThrottledKeys = 256;

        public static string LogFilePath
        {
            get { return Path.Combine(StorageManager.BaseAppDir, "bridge.log"); }
        }

        public static string SanitizeUrlForLog(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            string trimmed = url.Trim();
            Uri parsed;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out parsed))
            {
                string clean = parsed.Scheme + "://" + parsed.Host + parsed.AbsolutePath;
                return clean.Length > 180 ? clean.Substring(0, 180) : clean;
            }
            return trimmed.Length > 180 ? trimmed.Substring(0, 180) : trimmed;
        }

        public static void Log(string eventName, string url, string detail = null)
        {
            try
            {
                lock (TraceLock)
                {
                    string path = LogFilePath;
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > MaxLogBytes)
                    {
                        string prev = path + ".1";
                        if (File.Exists(prev)) File.Delete(prev);
                        File.Move(path, prev);
                    }

                    string line = string.Format(
                        "{0:yyyy-MM-dd HH:mm:ss.fff} | {1} | {2} | {3}\r\n",
                        DateTime.Now,
                        eventName ?? "",
                        SanitizeUrlForLog(url),
                        (detail ?? "").Replace("\r", " ").Replace("\n", " "));
                    File.AppendAllText(path, line, Encoding.UTF8);
                }
            }
            catch { }
        }

        private static readonly Dictionary<string, DateTime> LastThrottledUtc =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public static void LogThrottled(string key, int minIntervalSeconds, string eventName, string url, string detail = null)
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                lock (TraceLock)
                {
                    DateTime prev;
                    string k = key ?? eventName ?? "";
                    if (LastThrottledUtc.TryGetValue(k, out prev) &&
                        (now - prev).TotalSeconds < minIntervalSeconds)
                    {
                        return;
                    }
                    if (LastThrottledUtc.Count >= MaxThrottledKeys)
                    {
                        List<string> expired = new List<string>();
                        foreach (KeyValuePair<string, DateTime> kv in LastThrottledUtc)
                        {
                            if ((now - kv.Value).TotalMinutes > 5) expired.Add(kv.Key);
                        }
                        if (expired.Count > 0)
                        {
                            foreach (string ek in expired) LastThrottledUtc.Remove(ek);
                        }
                        else
                        {
                            LastThrottledUtc.Clear();
                        }
                    }
                    LastThrottledUtc[k] = now;
                }
                Log(eventName, url, detail);
            }
            catch { }
        }
    }

    public static class ExtensionRegistrar
    {
        public const string NativeHostName = "com.hyperfetch.host";
        public const string FixedExtensionId = "ehccogpojikjgjnghicfgamaikkcnkpo";
        public const string FirefoxExtensionId = "hyperfetch@hyperfetch.app";
        public const string FirefoxExtensionUuidFallback = "hyperfetch@hyperfetch.app";

        public static string ComputePathExtensionId(string unpackedDir)
        {
            string full = Path.GetFullPath(unpackedDir);
            if (full.Length > 3) full = full.TrimEnd('\\', '/');
            if (full.Length >= 2 && full[1] == ':')
            {
                full = char.ToUpperInvariant(full[0]) + full.Substring(1);
            }
            byte[] utf16 = Encoding.Unicode.GetBytes(full);
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(utf16);
                StringBuilder sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++)
                {
                    sb.Append((char)('a' + ((hash[i] >> 4) & 0x0F)));
                    sb.Append((char)('a' + (hash[i] & 0x0F)));
                }
                return sb.ToString();
            }
        }

        public static string InstallAndRegisterAll(string baseDir)
        {
            return InstallAndRegisterAll(baseDir, false);
        }

        public static string InstallAndRegisterAll(string baseDir, bool skipHeavyAssetsIfPresent)
        {
            string extDir = Path.Combine(baseDir, "extension");
            string iconsDir = Path.Combine(extDir, "icons");
            Directory.CreateDirectory(extDir);
            if (!skipHeavyAssetsIfPresent || !File.Exists(Path.Combine(iconsDir, "icon128.png")))
            {
                IconFactory.EnsureExtensionIcons(iconsDir);
            }
            try
            {
                string legacyAbIco = Path.Combine(baseDir, "HyperFetch_ab_v2.ico");
                if (File.Exists(legacyAbIco)) File.Delete(legacyAbIco);
                string icoPath = Path.Combine(baseDir, "Hyperfetch.ico");
                if (!skipHeavyAssetsIfPresent || !File.Exists(icoPath))
                {
                    if (File.Exists(icoPath)) File.Delete(icoPath);
                    IconFactory.WriteMultiSizeIco(icoPath);
                    if (!skipHeavyAssetsIfPresent)
                        IconFactory.NotifyShellIconCacheRefresh();
                }
            }
            catch { }

            string pathExtId = ComputePathExtensionId(extDir);
            string msgHostExe = Path.Combine(baseDir, "HyperFetchHost.exe");
            string msgHostJsonPath = Path.Combine(baseDir, "HyperFetchHost.json");

            string escapedExe = msgHostExe.Replace("\\", "\\\\").Replace("\"", "\\\"");
            string hostManifest =
                "{\r\n" +
                "  \"name\": \"" + NativeHostName + "\",\r\n" +
                "  \"description\": \"Hyperfetch Native Messaging Host Bridge\",\r\n" +
                "  \"path\": \"" + escapedExe + "\",\r\n" +
                "  \"type\": \"stdio\",\r\n" +
                "  \"allowed_origins\": [\r\n" +
                "    \"chrome-extension://" + FixedExtensionId + "/\",\r\n" +
                "    \"chrome-extension://" + pathExtId + "/\"\r\n" +
                "  ]\r\n" +
                "}\r\n";

            File.WriteAllText(msgHostJsonPath, hostManifest, new UTF8Encoding(false));

            string ffHostJsonPath = Path.Combine(baseDir, "HyperFetchHost_firefox.json");
            string ffHostManifest =
                "{\r\n" +
                "  \"name\": \"" + NativeHostName + "\",\r\n" +
                "  \"description\": \"Hyperfetch Native Messaging Host Bridge\",\r\n" +
                "  \"path\": \"" + escapedExe + "\",\r\n" +
                "  \"type\": \"stdio\",\r\n" +
                "  \"allowed_extensions\": [\r\n" +
                "    \"" + FirefoxExtensionId + "\"\r\n" +
                "  ]\r\n" +
                "}\r\n";
            File.WriteAllText(ffHostJsonPath, ffHostManifest, new UTF8Encoding(false));

            string[] regPaths = new string[]
            {
                @"Software\Google\Chrome\NativeMessagingHosts\" + NativeHostName,
                @"Software\Microsoft\Edge\NativeMessagingHosts\" + NativeHostName,
                @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + NativeHostName,
                @"Software\Chromium\NativeMessagingHosts\" + NativeHostName
            };

            foreach (string rp in regPaths)
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(rp))
                {
                    if (key != null)
                    {
                        key.SetValue("", msgHostJsonPath, RegistryValueKind.String);
                    }
                }
            }

            try
            {
                using (RegistryKey ffKey = Registry.CurrentUser.CreateSubKey(@"Software\Mozilla\NativeMessagingHosts\" + NativeHostName))
                {
                    if (ffKey != null) ffKey.SetValue("", ffHostJsonPath, RegistryValueKind.String);
                }
            }
            catch { }

            string zipPath = Path.Combine(baseDir, "HyperFetchExt.zip");
            if (!skipHeavyAssetsIfPresent || !File.Exists(zipPath))
            {
                string tmpZipPath = zipPath + ".tmp." + System.Diagnostics.Process.GetCurrentProcess().Id;
                try
                {
                    if (File.Exists(tmpZipPath)) File.Delete(tmpZipPath);
                    ZipFile.CreateFromDirectory(extDir, tmpZipPath);
                    if (File.Exists(zipPath)) File.Delete(zipPath);
                    File.Move(tmpZipPath, zipPath);
                }
                catch
                {
                    try { if (File.Exists(tmpZipPath)) File.Delete(tmpZipPath); } catch { }
                    if (!skipHeavyAssetsIfPresent) throw;
                }
            }

            return string.Format(
                "Extension ID: {0}\r\nUnpacked Folder: {1}\r\nZip Package: {2}\r\nNative Host Manifest: {3}\r\nRegistry: HKCU\\Software\\Google\\Chrome\\NativeMessagingHosts\\{4}",
                FixedExtensionId,
                extDir,
                zipPath,
                msgHostJsonPath,
                NativeHostName);
        }
    }
}
