using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace HyperFetch
{
    public static class GlobalSpeedLimiter
    {
        private static readonly PerItemSpeedLimiter Instance = new PerItemSpeedLimiter();

        public static int LimitKbps
        {
            get { return Instance.LimitKbps; }
        }

        public static int GetRecommendedReadSize(int maxBufferSize)
        {
            return Instance.GetRecommendedReadSize(maxBufferSize);
        }

        public static void SetLimitKbps(int kbps)
        {
            Instance.SetLimitKbps(kbps);
        }

        public static int ThrottleSome(int maxBytes, CancellationToken token)
        {
            return Instance.ThrottleSome(maxBytes, token);
        }

        public static int ThrottleSome(int maxBytes, CancellationToken token, out int reservationGen)
        {
            return Instance.ThrottleSome(maxBytes, token, out reservationGen);
        }

        public static void RefundBytes(int unusedBytes, int reservationGen)
        {
            Instance.RefundBytes(unusedBytes, reservationGen);
        }

        public static void Throttle(int bytesCount, CancellationToken token)
        {
            Instance.Throttle(bytesCount, token);
        }
    }

    public class DownloadRunner : IDisposable
    {
        /// <summary>
        /// A non-2xx answer to a request. Kept separate from protocol violations: an HTTP
        /// error is something to retry or report, while "not a 2xx with the requested range"
        /// means byte ranges are unusable and the run must fall back to one connection.
        /// </summary>
        internal sealed class HttpStatusException : Exception
        {
            public readonly int StatusCode;
            public readonly int RetryAfterSeconds;

            public HttpStatusException(int statusCode, string message, int retryAfterSeconds)
                : base(message)
            {
                StatusCode = statusCode;
                RetryAfterSeconds = retryAfterSeconds;
            }
        }
        private readonly DownloadItem _item;
        private readonly object _segLock;
        private readonly object _disposeLock = new object();
        private readonly PerItemSpeedLimiter _itemLimiter = new PerItemSpeedLimiter();
        private CancellationTokenSource _cts;
        private volatile bool _isRunning;
        private volatile bool _pauseRequested;
        private volatile bool _rangeNotHonored;
        private volatile Exception _workerFailure;
        private volatile bool _disposed;
        private volatile string _workFilePath;
        private int _hostRuleMaxConnections;
        private int _hostRuleSpeedKbps;
        private int _scaleCheckRequested;
        private int _activeWorkers;
        private int _peakActiveWorkers;
        private int _effectiveConnections;
        private int _rateLimitHits;
        private long _lastRateLimitStepTicks;
        private int _transientHandbacks;
        private int _successfulResponses;
        private long _lastProgressTicks;
        private DateTime _runStartedUtc;
        private int _jitterSeed;
        private volatile string _lastTransientError;
        private CancellationTokenSource _workerAbortCts;
        private readonly Action<DownloadItem> _onUpdated;

        private const long MinSplitBytes = 256 * 1024; // 256 KB minimum remaining to split
        private const long ActiveSplitMinRemainingBytes = 2 * 1024 * 1024; // 2 MB floor before splitting a live stream
        private const double ActiveSplitMinEtaSeconds = 2.0; // leave healthy streams finishing within 2s alone
        private const double ActiveSplitStartupGraceSeconds = 1.0; // wait for initial speed sample on Receiving
        private const double ConnectingSplitGraceSeconds = 2.0; // do not split mid-TTFB handshake
        private const int OverlapWindowBytes = 16 * 1024;
        private readonly Dictionary<int, long> _segStatusTicks = new Dictionary<int, long>();
        private readonly Dictionary<int, long> _segReservedEnd = new Dictionary<int, long>();
        private readonly Dictionary<int, long> _segFlushedByte = new Dictionary<int, long>();
        private const int TransferBufferBytes = 81920; // 80 KB (< 85 KB LOH threshold)
        private const int FileStreamBufferBytes = 262144; // 256 KB sequential/range write buffer
        private const int MaxPooledBuffers = 32;
        private static readonly ConcurrentBag<byte[]> BufferPool = new ConcurrentBag<byte[]>();
        private static readonly ConcurrentDictionary<string, DownloadRunner> ActivePathLocks =
            new ConcurrentDictionary<string, DownloadRunner>(StringComparer.OrdinalIgnoreCase);

        private const uint FSCTL_SET_SPARSE = 0x000900C4;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            ref byte lpInBuffer,
            int nInBufferSize,
            IntPtr lpOutBuffer,
            int nOutBufferSize,
            out int lpBytesReturned,
            IntPtr lpOverlapped);

        private readonly ManualResetEventSlim _stoppedEvent = new ManualResetEventSlim(true);
        private volatile bool _retriedOrResumed;
        public bool ForcePostSpotCheck { get; set; }
        public bool PauseRequested { get { return _pauseRequested; } }

        public bool WaitUntilStopped(int timeoutMs)
        {
            if (!_isRunning || _disposed) return true;
            try
            {
                // Do not hold _disposeLock while waiting: ExecuteDownloadAsync's finally and Dispose acquire it.
                return _stoppedEvent.Wait(timeoutMs);
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
            catch
            {
                return !_isRunning;
            }
        }

        public void Dispose()
        {
            lock (_disposeLock)
            {
                if (_disposed) return;
                _disposed = true;
                _pauseRequested = true;
                CancellationTokenSource cts = Interlocked.Exchange(ref _cts, null);
                if (cts != null)
                {
                    try { cts.Cancel(); } catch { }
                    try { cts.Dispose(); } catch { }
                }
                try { _stoppedEvent.Set(); } catch { }
                try { _stoppedEvent.Dispose(); } catch { }
            }
        }

        private string ResolveWorkingFilePath()
        {
            if (_item == null || string.IsNullOrEmpty(_item.SavePath)) return null;
            if (!_item.UsePartFile) return _item.SavePath;
            if (File.Exists(_item.PartFilePath)) return _item.PartFilePath;
            if (_item.Segments != null && _item.Segments.Count > 0 && File.Exists(_item.SavePath))
                return _item.SavePath;
            return _item.PartFilePath;
        }

        private string GetWorkingFilePath()
        {
            string p = _workFilePath;
            if (!string.IsNullOrEmpty(p)) return p;
            return ResolveWorkingFilePath();
        }

        public void UpdateSpeedLimitKbps(int kbps)
        {
            if (_item != null) _item.SpeedLimitKbps = Math.Max(0, kbps);
            RefreshEffectiveItemLimiter();
        }

        public void UpdateMaxConnections(int maxConnections)
        {
            int clamped = Math.Max(1, Math.Min(32, maxConnections));
            if (_item != null) _item.MaxConnections = clamped;
            int effective = NormalizedMaxConnections();
            Interlocked.Exchange(ref _effectiveConnections, effective);
            if (_item != null) _item.AdaptiveConnections = effective;
            Interlocked.Exchange(ref _scaleCheckRequested, 1);
        }

        public void RefreshHostRulesFromConfig()
        {
            HostRule rule = _item != null ? NetworkProxyHelper.MatchHostRule(_item.Url, NetworkProxyHelper.ActiveConfig) : null;
            ApplyHostRuleLimits(rule);
            int effective = NormalizedMaxConnections();
            Interlocked.Exchange(ref _effectiveConnections, effective);
            if (_item != null) _item.AdaptiveConnections = effective;
            Interlocked.Exchange(ref _scaleCheckRequested, 1);
        }

        private void ApplyHostRuleLimits(HostRule hostRule)
        {
            int nextMaxConn = (hostRule != null && hostRule.MaxConnections > 0)
                ? Math.Max(1, Math.Min(32, hostRule.MaxConnections))
                : 0;
            int nextSpeedKbps = (hostRule != null && hostRule.SpeedLimitKbps > 0)
                ? hostRule.SpeedLimitKbps
                : 0;

            int prevMaxConn = Interlocked.Exchange(ref _hostRuleMaxConnections, nextMaxConn);
            if (prevMaxConn != nextMaxConn && _effectiveConnections > 0)
            {
                int effective = NormalizedMaxConnections();
                Interlocked.Exchange(ref _effectiveConnections, effective);
                if (_item != null) _item.AdaptiveConnections = effective;
                if (nextMaxConn == 0 || (prevMaxConn > 0 && nextMaxConn > prevMaxConn))
                    Interlocked.Exchange(ref _scaleCheckRequested, 1);
            }

            if (Interlocked.Exchange(ref _hostRuleSpeedKbps, nextSpeedKbps) != nextSpeedKbps)
            {
                RefreshEffectiveItemLimiter();
            }
        }

        private int GetEffectiveReadSize(int maxBufferSize)
        {
            int g = GlobalSpeedLimiter.GetRecommendedReadSize(maxBufferSize);
            int it = _itemLimiter.GetRecommendedReadSize(maxBufferSize);
            return g < it ? g : it;
        }

        private int ThrottleBothSome(int maxBytes, CancellationToken token)
        {
            int gGen;
            int gSlice = GlobalSpeedLimiter.ThrottleSome(maxBytes, token, out gGen);
            if (gSlice <= 0 || token.IsCancellationRequested)
            {
                if (gSlice > 0) GlobalSpeedLimiter.RefundBytes(gSlice, gGen);
                return 0;
            }
            int itGen;
            int itSlice = _itemLimiter.ThrottleSome(gSlice, token, out itGen);
            if (itSlice < gSlice)
            {
                GlobalSpeedLimiter.RefundBytes(gSlice - Math.Max(0, itSlice), gGen);
            }
            if (itSlice <= 0 || token.IsCancellationRequested)
            {
                if (itSlice > 0) _itemLimiter.RefundBytes(itSlice, itGen);
                return 0;
            }
            return itSlice;
        }

        private void RefreshEffectiveItemLimiter()
        {
            int itemCap = _item != null ? Math.Max(0, _item.SpeedLimitKbps) : 0;
            int hostCap = Math.Max(0, _hostRuleSpeedKbps);
            int effective = 0;
            if (itemCap > 0 && hostCap > 0) effective = Math.Min(itemCap, hostCap);
            else if (itemCap > 0) effective = itemCap;
            else if (hostCap > 0) effective = hostCap;
            _itemLimiter.SetLimitKbps(effective);
        }

        internal static bool TrySetSparse(FileStream fs, bool sparse)
        {
            if (fs == null) return false;
            try
            {
                byte flag = sparse ? (byte)1 : (byte)0;
                int returned;
                return DeviceIoControl(fs.SafeFileHandle, FSCTL_SET_SPARSE, ref flag, 1, IntPtr.Zero, 0, out returned, IntPtr.Zero);
            }
            catch
            {
                return false;
            }
        }

        private static byte[] RentBuffer()
        {
            byte[] buf;
            if (BufferPool.TryTake(out buf)) return buf;
            return new byte[TransferBufferBytes];
        }

        private static void ReturnBuffer(byte[] buf)
        {
            if (buf != null && buf.Length == TransferBufferBytes && BufferPool.Count < MaxPooledBuffers)
                BufferPool.Add(buf);
        }

        public DownloadItem Item { get { return _item; } }
        public bool IsRunning { get { return _isRunning; } }
        public int PeakActiveWorkers { get { return Thread.VolatileRead(ref _peakActiveWorkers); } }

        private int NormalizedMaxConnections()
        {
            int configured = _item != null && _item.MaxConnections > 0
                ? _item.MaxConnections
                : AppConstants.DefaultConnections;
            if (_hostRuleMaxConnections > 0 && _hostRuleMaxConnections < configured)
                configured = _hostRuleMaxConnections;
            return Math.Max(1, Math.Min(32, configured));
        }

        /// <summary>
        /// Connections actually in use. Starts at the user's setting and drops (never grows
        /// back within a run) when the host answers 429/503, so a server that allows two
        /// connections is not hammered with eight - the failure mode that turns a healthy
        /// accelerated transfer into a retry storm.
        /// </summary>
        public int EffectiveConnections
        {
            get
            {
                int value = Thread.VolatileRead(ref _effectiveConnections);
                if (value <= 0) return NormalizedMaxConnections();
                return value;
            }
        }

        static DownloadRunner()
        {
            try
            {
                int minWorker;
                int minIo;
                ThreadPool.GetMinThreads(out minWorker, out minIo);
                if (minWorker < 32 || minIo < 32)
                    ThreadPool.SetMinThreads(Math.Max(minWorker, 32), Math.Max(minIo, 32));
            }
            catch { }
        }

        public DownloadRunner(DownloadItem item, Action<DownloadItem> onUpdated)
        {
            _item = item;
            _segLock = item != null ? item.SyncRoot : new object();
            _onUpdated = onUpdated;
        }

        public void Start()
        {
            CancellationToken token;
            lock (_disposeLock)
            {
                if (_isRunning || _disposed) return;
                _isRunning = true;
                _stoppedEvent.Reset();

                _pauseRequested = false;
                _rangeNotHonored = false;
                _retriedOrResumed = false;
                _workerFailure = null;
                _lastTransientError = null;
                _hostRuleMaxConnections = 0;
                _hostRuleSpeedKbps = 0;
                _workFilePath = ResolveWorkingFilePath();
                RefreshEffectiveItemLimiter();
                _activeWorkers = 0;
                _peakActiveWorkers = 0;
                _rateLimitHits = 0;
                _lastRateLimitStepTicks = 0;
                _transientHandbacks = 0;
                _successfulResponses = 0;
                _lastProgressTicks = DateTime.UtcNow.Ticks;
                _workerAbortCts = null;

                CancellationTokenSource newCts = new CancellationTokenSource();
                CancellationTokenSource prevCts = Interlocked.Exchange(ref _cts, newCts);
                if (prevCts != null)
                {
                    try { prevCts.Dispose(); } catch { }
                }
                token = newCts.Token;
            }
            Task.Run(() => ExecuteDownloadAsync(token));
        }

        public void Pause()
        {
            _pauseRequested = true;
            if (!_isRunning)
            {
                if (_item != null && _item.Status != DownloadStatus.Completed)
                {
                    _item.Status = DownloadStatus.Paused;
                    _item.SpeedBps = 0;
                    NotifyUpdate();
                }
                return;
            }
            CancellationTokenSource cts = _cts;
            try
            {
                if (cts != null) cts.Cancel();
            }
            catch { }
        }

        private void NotifyUpdate()
        {
            if (_onUpdated != null)
            {
                try { _onUpdated(_item); } catch { }
            }
        }

        private HttpWebRequest CreateWebRequest(string url, long? rangeStart, long? rangeEnd)
        {
            return CreateWebRequest(url, rangeStart, rangeEnd, true, true);
        }

        private HttpWebRequest CreateWebRequest(string url, long? rangeStart, long? rangeEnd, bool applyIfRange)
        {
            return CreateWebRequest(url, rangeStart, rangeEnd, applyIfRange, true);
        }

        /// <summary>
        /// <paramref name="applyIfRange"/> adds `If-Range` with the validator kept from the
        /// probe. When the file changed in the meantime the server must answer 200 with the
        /// whole (new) file instead of a byte range of the old one - without it a resume can
        /// stitch two different versions into one corrupt file.
        /// </summary>
        private HttpWebRequest CreateWebRequest(string url, long? rangeStart, long? rangeEnd, bool applyIfRange, bool includeSensitiveHeaders)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 10;
            req.KeepAlive = true;
            req.Timeout = 30000;
            req.ReadWriteTimeout = 35000;
            req.AutomaticDecompression = DecompressionMethods.None;
            req.ServicePoint.ConnectionLimit = 128;
            req.ServicePoint.Expect100Continue = false;
            req.ServicePoint.UseNagleAlgorithm = false;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

            // Only the hosts the user pointed the proxy at go through it, plus optional
            // per-host rules (proxy, auth, concurrency, speed cap) or system proxy.
            HostRule hostRule;
            NetworkProxyHelper.ApplyProxyAndHostRules(req, url, NetworkProxyHelper.ActiveConfig, out hostRule);
            if (!includeSensitiveHeaders)
            {
                try { req.Headers.Remove("Authorization"); } catch { }
            }
            ApplyHostRuleLimits(hostRule);

            Dictionary<string, string> headersSnap = null;
            if (_item != null)
            {
                lock (_segLock)
                {
                    if (_item.Headers != null && _item.Headers.Count > 0)
                        headersSnap = new Dictionary<string, string>(_item.Headers, StringComparer.OrdinalIgnoreCase);
                }
            }

            if (headersSnap != null)
            {
                foreach (KeyValuePair<string, string> kv in headersSnap)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
                        continue;
                    string k = kv.Key.Trim();
                    string v = kv.Value.Trim();
                    if (k.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                        req.UserAgent = v;
                    else if (k.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                        req.Referer = v;
                    else if (k.Equals("Accept", StringComparison.OrdinalIgnoreCase))
                        req.Accept = v;
                    else if (k.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ||
                             k.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                    {
                        if (includeSensitiveHeaders)
                            req.Headers[k] = v;
                    }
                    else if (!WebHeaderCollection.IsRestricted(k) &&
                             !k.Equals("Host", StringComparison.OrdinalIgnoreCase) &&
                             !k.Equals("Connection", StringComparison.OrdinalIgnoreCase) &&
                             !k.Equals("Range", StringComparison.OrdinalIgnoreCase) &&
                             !k.Equals("If-Range", StringComparison.OrdinalIgnoreCase) &&
                             !k.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase) &&
                             !k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        try { req.Headers[k] = v; } catch { }
                    }
                }
            }

            if (rangeStart.HasValue && rangeEnd.HasValue)
            {
                req.AddRange(rangeStart.Value, rangeEnd.Value);
            }
            else if (rangeStart.HasValue)
            {
                req.AddRange(rangeStart.Value);
            }

            if (applyIfRange && rangeStart.HasValue)
            {
                string validator = ValidatorForIfRange();
                if (validator != null)
                {
                    try { req.Headers["If-Range"] = validator; }
                    catch { }
                }
            }

            return req;
        }

        private static bool IsSameSiteHost(string originHost, string targetHost)
        {
            if (string.IsNullOrEmpty(originHost) || string.IsNullOrEmpty(targetHost)) return false;
            if (string.Equals(originHost, targetHost, StringComparison.OrdinalIgnoreCase)) return true;

            IPAddress ipA, ipB;
            if (IPAddress.TryParse(originHost, out ipA) || IPAddress.TryParse(targetHost, out ipB))
                return false;

            string a = originHost.Trim('.').ToLowerInvariant();
            string b = targetHost.Trim('.').ToLowerInvariant();
            if (a.EndsWith("." + b, StringComparison.Ordinal) || b.EndsWith("." + a, StringComparison.Ordinal))
                return true;

            string[] pa = a.Split('.');
            string[] pb = b.Split('.');
            if (pa.Length >= 2 && pb.Length >= 2)
            {
                string tailA = pa[pa.Length - 2] + "." + pa[pa.Length - 1];
                string tailB = pb[pb.Length - 2] + "." + pb[pb.Length - 1];
                if (pa[pa.Length - 2].Length > 3 && tailA == tailB)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Executes an HTTP GET while safely stripping Cookie / Authorization headers if the server
        /// redirects across unrelated domains (preventing S3 pre-signed URL 400 errors and credential leaks).
        /// </summary>
        private HttpWebResponse GetResponseFollowingRedirects(
            string url,
            long? rangeStart,
            long? rangeEnd,
            bool applyIfRange,
            CancellationToken cancelToken,
            out HttpWebRequest activeRequest)
        {
            activeRequest = CreateWebRequest(url, rangeStart, rangeEnd, applyIfRange, true);
            bool hasSensitive =
                !string.IsNullOrEmpty(activeRequest.Headers["Authorization"]) ||
                !string.IsNullOrEmpty(activeRequest.Headers["Cookie"]);

            if (!hasSensitive)
            {
                HttpWebRequest directReq = activeRequest;
                using (cancelToken.Register(() => { try { directReq.Abort(); } catch { } }))
                {
                    return (HttpWebResponse)directReq.GetResponse();
                }
            }

            string currentUrl = url;
            string initialHost = activeRequest.RequestUri.Host;
            bool keepSensitive = true;

            for (int hop = 0; hop <= 10; hop++)
            {
                HttpWebRequest req = (hop == 0)
                    ? activeRequest
                    : CreateWebRequest(currentUrl, rangeStart, rangeEnd, applyIfRange, keepSensitive);
                req.AllowAutoRedirect = false;
                activeRequest = req;

                HttpWebResponse resp;
                using (cancelToken.Register(() => { try { req.Abort(); } catch { } }))
                {
                    resp = (HttpWebResponse)req.GetResponse();
                }

                int code = (int)resp.StatusCode;
                if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                {
                    string location = resp.Headers["Location"];
                    if (string.IsNullOrWhiteSpace(location))
                    {
                        string statusDesc = (resp.StatusDescription ?? "").Trim();
                        try { resp.Close(); } catch { }
                        if (AppConfig.IsExcludedHost(_item != null ? _item.Url : null, null))
                        {
                            throw new NotSupportedException(
                                "In-browser service worker client (Telegram Web): file stream cannot be fetched externally. Download directly in browser.");
                        }
                        throw new HttpStatusException(
                            code,
                            string.Format("Redirect HTTP {0} ({1}) returned without a target Location header.", code, statusDesc),
                            0);
                    }

                    Uri nextUri;
                    if (!Uri.TryCreate(req.RequestUri, location.Trim(), out nextUri))
                    {
                        try { resp.Close(); } catch { }
                        throw new InvalidOperationException("Server returned an invalid redirect Location: " + location);
                    }

                    try { resp.Close(); } catch { }
                    if (keepSensitive && !IsSameSiteHost(initialHost, nextUri.Host))
                    {
                        keepSensitive = false;
                    }
                    currentUrl = nextUri.AbsoluteUri;
                    continue;
                }

                return resp;
            }

            throw new WebException("Too many automatic redirections were attempted.", WebExceptionStatus.ProtocolError);
        }

        /// <summary>
        /// A strong ETag, or the Last-Modified date when the ETag is weak (a weak validator
        /// must not be used in If-Range: the server would be entitled to answer 206 for a
        /// changed file).
        /// </summary>
        private string ValidatorForIfRange()
        {
            if (!string.IsNullOrEmpty(_item.ETag) && !_item.ETag.TrimStart().StartsWith("W/", StringComparison.OrdinalIgnoreCase))
                return _item.ETag.Trim();
            if (!string.IsNullOrEmpty(_item.LastModified)) return _item.LastModified.Trim();
            return null;
        }

        private void CaptureValidators(HttpWebResponse resp, byte[] probeSample = null, int probeSampleLen = 0, long knownTotalBytes = -1)
        {
            if (resp == null) return;
            try
            {
                string etag = resp.Headers["ETag"];
                if (!string.IsNullOrEmpty(etag)) _item.ETag = etag.Trim();

                string lastModified = resp.Headers["Last-Modified"];
                if (!string.IsNullOrEmpty(lastModified)) _item.LastModified = lastModified.Trim();
            }
            catch { }

            if (string.IsNullOrEmpty(_item.ExpectedHash) && !HasNonIdentityContentCoding(resp))
            {
                bool isPartial206 = resp.StatusCode == HttpStatusCode.PartialContent;
                bool checkSingleByteDigest = isPartial206 && probeSample != null && probeSampleLen > 0 &&
                    (knownTotalBytes < 0 || knownTotalBytes > probeSampleLen);
                string rawHeader;
                HashExpectation announced = ServerDigest.FromResponse(
                    resp,
                    isPartial206,
                    checkSingleByteDigest ? probeSample : null,
                    checkSingleByteDigest ? probeSampleLen : 0,
                    out rawHeader);
                if (announced != null)
                {
                    _item.ExpectedHash = announced.ToStorageString();
                    _item.ExpectedHashSource = "server";
                }
            }
        }

        private static void DeleteMetaAtPath(string savePath)
        {
            if (string.IsNullOrEmpty(savePath)) return;
            try
            {
                string meta = savePath + ".hyperfetch.json";
                if (File.Exists(meta)) File.Delete(meta);
                string tmp = meta + ".tmp";
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch { }
        }

        /// <summary>
        /// Range support is only trusted when the server answers the 1-byte probe with
        /// 206 AND a Content-Range that starts at 0 with a usable total. The
        /// "Accept-Ranges: bytes" header alone is not enough: Proton's download CDN sends
        /// that header (and answers bytes=0-0 with 206) but then ignores Range on real
        /// segment requests, replying 200 with the whole file from byte 0.
        /// </summary>
        private void ProbeServer()
        {
            const int maxProbeAttempts = 3;
            CancellationToken probeToken = _cts != null ? _cts.Token : CancellationToken.None;

            for (int attempt = 1; attempt <= maxProbeAttempts; attempt++)
            {
                if (probeToken.IsCancellationRequested) return;

                HttpWebRequest req = null;
                HttpWebResponse resp = null;
                WebException failure = null;
                Stopwatch probeSw = Stopwatch.StartNew();
                try
                {
                    resp = GetResponseFollowingRedirects(_item.Url, 0, 0, false, probeToken, out req);
                }
                catch (WebException wex)
                {
                    failure = wex;
                    resp = wex.Response as HttpWebResponse;
                }
                probeSw.Stop();

                if (failure != null)
                {
                    bool retryable = IsRetryable(failure);
                    int delayMs = (retryable && attempt < maxProbeAttempts) ? ComputeRetryDelayMs(failure, attempt) : 0;

                    if (resp != null)
                    {
                        try { resp.Close(); } catch { }
                    }

                    // 429/408/5xx are worth another attempt before byte ranges are written
                    // off; 416/404/403 mean the answer will not change. Either way this is
                    // only about acceleration - the transfer itself continues regardless.
                    if (probeToken.IsCancellationRequested) return;

                    if (retryable && attempt < maxProbeAttempts)
                    {
                        WaitMillisCancellable(delayMs, probeToken);
                        continue;
                    }

                    _item.SupportsRange = false;
                    return;
                }

                using (resp)
                {
                    _item.LatencyMs = (int)Math.Max(1L, probeSw.ElapsedMilliseconds);
                    ThrowIfGofileShareHtml(resp);
                    ThrowIfGofileDownloadPage(resp);
                    ThrowIfUnexpectedHtmlResponse(resp, false);
                    ServerOriginResolver.PopulateOrigin(resp, _item, NotifyUpdate);

                    string cd = resp.Headers["Content-Disposition"];
                    string cdName = ParseContentDispositionFileName(cd);
                    string detectedName = !string.IsNullOrEmpty(cdName)
                        ? cdName
                        : ExtractFileNameFromUri(resp.ResponseUri ?? new Uri(_item.Url));

                    bool currentIsPlaceholder =
                        string.IsNullOrEmpty(_item.FileName) ||
                        _item.FileName == "download.bin" ||
                        (string.IsNullOrEmpty(Path.GetExtension(_item.FileName)) &&
                         !string.IsNullOrEmpty(detectedName) &&
                         (!string.IsNullOrEmpty(cdName) || !string.IsNullOrEmpty(Path.GetExtension(detectedName))));

                    if (currentIsPlaceholder && !string.IsNullOrEmpty(detectedName) && detectedName != "download.bin")
                    {
                        string oldSavePath = _item.SavePath;
                        string oldDir = Path.GetDirectoryName(oldSavePath);
                        _item.FileName = FormatUtils.SanitizeFileName(detectedName);
                        _item.Category = FormatUtils.GetCategory(_item.FileName, NetworkProxyHelper.ActiveConfig);
                        if (!string.IsNullOrEmpty(oldDir))
                        {
                            _item.SavePath = EnsureUniquePath(Path.Combine(oldDir, _item.FileName), oldSavePath);
                            if (!string.Equals(oldSavePath, _item.SavePath, StringComparison.OrdinalIgnoreCase))
                                DeleteMetaAtPath(oldSavePath);
                            _workFilePath = ResolveWorkingFilePath();
                        }
                    }

                    if (resp.StatusCode != HttpStatusCode.PartialContent && resp.StatusCode != HttpStatusCode.OK)
                    {
                        CaptureValidators(resp);
                        _item.SupportsRange = false;
                        return;
                    }

                    // A coded entity (Content-Encoding: gzip/...) cannot be addressed with byte
                    // offsets: Content-Range would describe the coded octets, so ranges are off
                    // the table and the saved length is the decoded length.
                    bool coded = HasNonIdentityContentCoding(resp);

                    long rangeStart = -1;
                    long rangeEnd = -1;
                    long rangeTotal = -1;
                    bool rangeParsed = TryParseContentRange(resp.Headers["Content-Range"], out rangeStart, out rangeEnd, out rangeTotal);
                    bool rangeVerified = !coded &&
                        resp.StatusCode == HttpStatusCode.PartialContent &&
                        rangeParsed && rangeStart == 0 && rangeTotal > 0;

                    _item.SupportsRange = rangeVerified;

                    if (rangeVerified)
                    {
                        _item.TotalBytes = rangeTotal;
                    }
                    else if (coded)
                    {
                        // Content-Length counts the coded octets, not the file we will write.
                        _item.TotalBytes = 0;
                    }
                    else if (resp.ContentLength > 0)
                    {
                        _item.TotalBytes = resp.ContentLength;
                    }

                    // Drain the tiny 1-byte 206 probe body so ServicePoint returns the warm
                    // TCP/TLS connection to the pool for the first segment worker, and keep
                    // the byte sample so a 1-byte partial Digest is never mistaken for whole-file.
                    byte[] drainBuf = null;
                    int drainedLen = 0;
                    if (resp.StatusCode == HttpStatusCode.PartialContent && resp.ContentLength > 0 && resp.ContentLength <= 16)
                    {
                        try
                        {
                            using (Stream drainStream = resp.GetResponseStream())
                            {
                                if (drainStream != null)
                                {
                                    drainBuf = new byte[16];
                                    int n;
                                    while (drainedLen < drainBuf.Length &&
                                           (n = drainStream.Read(drainBuf, drainedLen, drainBuf.Length - drainedLen)) > 0)
                                    {
                                        drainedLen += n;
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                    else if (resp.StatusCode == HttpStatusCode.OK && req != null)
                    {
                        // Server ignored Range: bytes=0-0 and began streaming the full 200 OK body;
                        // abort the socket promptly instead of letting Close() drain buffered data.
                        CaptureValidators(resp, null, 0, _item.TotalBytes);
                        try { req.Abort(); } catch { }
                        return;
                    }

                    CaptureValidators(resp, drainBuf, drainedLen, rangeTotal);
                    return;
                }
            }
        }

        private const string GofileShareHtmlMessage =
            "URL points to a Gofile share webpage (text/html), not a direct file stream. " +
            "Open the page in Google Chrome and click Download with the Hyperfetch Chrome extension enabled.";

        /// <summary>
        /// Detects when a URL points to a Gofile share webpage (https://gofile.io/d/...) serving
        /// HTML instead of a binary file stream, so the download fails with guidance instead of
        /// saving the web page as Completed.
        /// </summary>
        public static string CheckGofileShareHtml(string urlStr, string contentType)
        {
            Uri uri;
            if (string.IsNullOrEmpty(urlStr) || !Uri.TryCreate(urlStr, UriKind.Absolute, out uri))
                return null;
            bool isGofileHost =
                uri.Host.Equals("gofile.io", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.Equals("www.gofile.io", StringComparison.OrdinalIgnoreCase);
            if (!isGofileHost || !uri.AbsolutePath.StartsWith("/d/", StringComparison.OrdinalIgnoreCase))
                return null;
            if (!string.IsNullOrEmpty(contentType) &&
                contentType.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return GofileShareHtmlMessage;
            }
            return null;
        }

        private static bool IsHtmlShareCandidate(string urlStr, string contentType, string fileName)
        {
            Uri uri;
            if (string.IsNullOrEmpty(urlStr) || !Uri.TryCreate(urlStr, UriKind.Absolute, out uri))
                return false;
            if (!uri.AbsolutePath.StartsWith("/d/", StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.IsNullOrEmpty(contentType) ||
                contentType.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            if (!string.IsNullOrEmpty(fileName) &&
                (fileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
                 fileName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)))
                return false;
            return true;
        }

        internal static string CheckGofileShareBodySample(string urlStr, string contentType, string fileName, byte[] sample, int length)
        {
            if (sample == null || length <= 0 || !IsHtmlShareCandidate(urlStr, contentType, fileName))
                return null;
            int take = Math.Min(length, 4096);
            string head = System.Text.Encoding.UTF8.GetString(sample, 0, take);
            if (head.IndexOf('<') >= 0 && head.IndexOf("gofile", StringComparison.OrdinalIgnoreCase) >= 0)
                return GofileShareHtmlMessage;
            return null;
        }

        private void ThrowIfGofileShareHtml(HttpWebResponse resp)
        {
            if (resp == null) return;
            string effectiveUrl = (resp.ResponseUri != null ? resp.ResponseUri.AbsoluteUri : null) ?? (_item != null ? _item.Url : null);
            string msg = CheckGofileShareHtml(effectiveUrl, resp.ContentType);
            if (msg != null) throw new NotSupportedException(msg);
        }

        /// <summary>
        /// Gofile's store hosts answer 200 with their download page (text/html) when the
        /// account cookie is missing or rejected. Saved as-is that is a "completed" HTML file
        /// standing in for a multi-gigabyte download, so it is refused outright.
        /// </summary>
        private void ThrowIfGofileDownloadPage(HttpWebResponse resp)
        {
            if (resp == null) return;
            string effectiveUrl = (resp.ResponseUri != null ? resp.ResponseUri.AbsoluteUri : null) ?? (_item != null ? _item.Url : null);
            bool isGofile = Gofile.IsGofileHost(effectiveUrl) || (_item != null && Gofile.IsShareUrl(_item.SourceUrl));
            bool resolvedFromShare = _item != null && !string.IsNullOrEmpty(_item.SourceUrl);
            if (!isGofile && !resolvedFromShare) return;
            string contentType = resp.ContentType ?? "";
            if (contentType.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) < 0) return;

            if (isGofile)
            {
                throw new NotSupportedException(
                    "Gofile answered with its download page (text/html) instead of the file: the share link expired " +
                    "or the account cookie that unlocks it was rejected. Paste the https://gofile.io/d/... link again so " +
                    "Hyperfetch can re-resolve it.");
            }

            string provider = (_item != null && !string.IsNullOrEmpty(_item.ResolverName)) ? _item.ResolverName : "Share host";
            throw new NotSupportedException(
                provider + " answered with its download page (text/html) instead of the file stream: " +
                "the direct download link expired or requires browser confirmation.");
        }

        private static bool IsStrongEtagMismatch(string expectedEtag, string actualEtag)
        {
            string a = (expectedEtag ?? "").Trim();
            string b = (actualEtag ?? "").Trim();
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (a.StartsWith("W/", StringComparison.OrdinalIgnoreCase)) return false;
            if (b.StartsWith("W/", StringComparison.OrdinalIgnoreCase)) return false;
            return !string.Equals(a, b, StringComparison.Ordinal);
        }

        private void ThrowIfUnexpectedHtmlResponse(HttpWebResponse resp, bool isSegmentRequest, bool ignoreShareCandidate = false)
        {
            if (resp == null || _item == null || string.IsNullOrEmpty(_item.FileName)) return;
            string ext = Path.GetExtension(_item.FileName);
            if (!FileIntegrity.IsBinaryNonHtmlExtension(ext)) return;

            string ct = resp.ContentType ?? "";
            bool isHtml = ct.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          ct.IndexOf("application/xhtml+xml", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isHtml) return;

            if (!isSegmentRequest && !ignoreShareCandidate)
            {
                string effectiveUrl = (resp.ResponseUri != null ? resp.ResponseUri.AbsoluteUri : null) ?? (_item != null ? _item.Url : null);
                if (IsHtmlShareCandidate(effectiveUrl, resp.ContentType, _item.FileName))
                    return;
            }

            if (isSegmentRequest && Interlocked.CompareExchange(ref _successfulResponses, 0, 0) > 0)
            {
                throw new HttpStatusException(
                    503,
                    "Server returned an HTML page (possible rate limit or WAF challenge) for a binary segment.",
                    2);
            }

            throw new NotSupportedException(
                "Server returned an HTML page (text/html) instead of the expected binary file (" +
                _item.FileName +
                "). The download link may have expired or requires a browser session.");
        }

        /// <summary>
        /// Rewrites a queued share page (Gofile, Google Drive, Pixeldrain, MediaFire, GitHub Release,
        /// Hugging Face) into its direct download link, required headers/cookies, and published size/hash.
        /// </summary>
        private void ResolveShareUrlIfNeeded()
        {
            if (_item == null || string.IsNullOrWhiteSpace(_item.Url)) return;
            IShareResolver resolver = ShareResolverRegistry.TryGetResolver(_item.Url);
            if (resolver == null) return;

            string shareUrl = _item.Url;
            ShareResolutionResult resolution = resolver.Resolve(shareUrl, NetworkProxyHelper.ActiveConfig);
            if (resolution == null || resolution.Files == null || resolution.Files.Count == 0)
                throw new InvalidOperationException((resolver.Name ?? "Share") + " link contained no downloadable files.");

            ShareResolvedFile file = resolution.Files[0];
            _item.SourceUrl = shareUrl;
            _item.ResolverName = resolution.ResolverName ?? resolver.Name;
            _item.Url = file.DirectUrl;

            lock (_segLock)
            {
                if (_item.Headers == null)
                    _item.Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(file.Referer))
                    _item.Headers["Referer"] = file.Referer;
                if (!string.IsNullOrWhiteSpace(file.Cookies))
                    _item.Headers["Cookie"] = file.Cookies;
                if (!string.IsNullOrWhiteSpace(file.UserAgent))
                    _item.Headers["User-Agent"] = file.UserAgent;
                if (file.Headers != null)
                {
                    foreach (KeyValuePair<string, string> kv in file.Headers)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                            _item.Headers[kv.Key.Trim()] = kv.Value.Trim();
                    }
                }
            }

            if (file.Size > 0)
            {
                _item.TotalBytes = file.Size;
                _item.SupportsRange = false;   // the probe decides, not the API listing
            }

            if (!string.IsNullOrWhiteSpace(file.Hash) && string.IsNullOrWhiteSpace(_item.ExpectedHash))
            {
                _item.ExpectedHash = file.Hash.Trim();
                _item.ExpectedHashSource = "server";
            }

            string resolvedName = FormatUtils.SanitizeFileName(file.Name);
            if (string.IsNullOrWhiteSpace(resolvedName)) resolvedName = _item.FileName;
            if (!string.IsNullOrWhiteSpace(resolvedName) && !string.Equals(resolvedName, _item.FileName, StringComparison.Ordinal))
            {
                string oldSavePath = _item.SavePath;
                string dir = Path.GetDirectoryName(oldSavePath);
                if (string.IsNullOrEmpty(dir))
                {
                    dir = Path.Combine(FallbackDirectoryForItem(), FormatUtils.GetCategory(resolvedName));
                }
                _item.FileName = resolvedName;
                _item.Category = FormatUtils.GetCategory(resolvedName, NetworkProxyHelper.ActiveConfig);
                _item.SavePath = EnsureUniquePath(Path.Combine(dir, resolvedName), oldSavePath);
                if (!string.Equals(oldSavePath, _item.SavePath, StringComparison.OrdinalIgnoreCase))
                    DeleteMetaAtPath(oldSavePath);
                _workFilePath = ResolveWorkingFilePath();
            }

            StorageManager.SaveItemMeta(_item);
            NotifyUpdate();
        }

        private string FallbackDirectoryForItem()
        {
            if (_item != null && !string.IsNullOrEmpty(_item.SavePath))
            {
                string dir = Path.GetDirectoryName(_item.SavePath);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            return StorageManager.BaseAppDir ?? ".";
        }

        private static bool HasNonIdentityContentCoding(HttpWebResponse resp)
        {
            string coding = resp.Headers["Content-Encoding"];
            if (string.IsNullOrEmpty(coding)) return false;
            coding = coding.Trim().ToLowerInvariant();
            return coding != "identity" && coding != "none";
        }

        /// <summary>
        /// Wraps a response body in the matching decoder for its Content-Encoding.
        /// Returns the raw stream when there is no coding; sets <paramref name="unsupported"/>
        /// for codings this build cannot decode, so the caller can fail loudly instead of
        /// saving compressed bytes as the downloaded file.
        /// </summary>
        private static Stream OpenDecodedStream(HttpWebResponse resp, Stream raw, out string unsupported)
        {
            unsupported = null;
            string coding = resp.Headers["Content-Encoding"];
            if (string.IsNullOrEmpty(coding)) return raw;

            coding = coding.Trim().ToLowerInvariant();
            if (coding == "identity" || coding == "none") return raw;
            if (coding == "gzip" || coding == "x-gzip") return new GZipStream(raw, CompressionMode.Decompress);
            if (coding == "deflate") return new DeflateStream(raw, CompressionMode.Decompress);

            unsupported = coding;
            return raw;
        }

        private static bool PathOrArtifactsExist(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (File.Exists(path) || File.Exists(path + ".hfpart") || File.Exists(path + ".hyperfetch.json"))
                return true;
            string key = NormalizePathLockKey(path);
            return !string.IsNullOrEmpty(key) && ActivePathLocks.ContainsKey(key);
        }

        private static string EnsureUniquePath(string candidatePath, string currentPath)
        {
            if (string.Equals(candidatePath, currentPath, StringComparison.OrdinalIgnoreCase))
                return candidatePath;
            if (!PathOrArtifactsExist(candidatePath))
                return candidatePath;
            string dir = Path.GetDirectoryName(candidatePath) ?? "";
            string stem = Path.GetFileNameWithoutExtension(candidatePath);
            string ext = Path.GetExtension(candidatePath);
            for (int i = 1; i < 1000; i++)
            {
                string p = Path.Combine(dir, string.Format("{0} ({1}){2}", stem, i, ext));
                if (string.Equals(p, currentPath, StringComparison.OrdinalIgnoreCase) || !PathOrArtifactsExist(p))
                    return p;
            }
            return Path.Combine(dir, string.Format("{0} ({1}){2}", stem, Guid.NewGuid().ToString("N").Substring(0, 8), ext));
        }

        internal static bool TryParseContentRange(string contentRange, out long start, out long end, out long total)
        {
            start = -1;
            end = -1;
            total = -1;
            if (string.IsNullOrEmpty(contentRange)) return false;

            string value = contentRange.Trim();
            if (value.StartsWith("bytes", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(5).Trim();
            int slash = value.LastIndexOf('/');
            if (slash < 0) return false;

            string rangePart = value.Substring(0, slash).Trim();
            string totalPart = value.Substring(slash + 1).Trim();

            int dash = rangePart.IndexOf('-');
            if (dash < 0) return false;

            long parsedStart;
            if (!long.TryParse(rangePart.Substring(0, dash).Trim(), out parsedStart)) return false;
            start = parsedStart;

            string endPart = rangePart.Substring(dash + 1).Trim();
            long parsedEnd;
            if (!long.TryParse(endPart, out parsedEnd) || parsedEnd < start) return false;
            end = parsedEnd;

            long parsedTotal;
            if (long.TryParse(totalPart, out parsedTotal) && parsedTotal > 0)
            {
                if (end >= parsedTotal) return false;
                total = parsedTotal;
            }

            return start >= 0;
        }

        /// <summary>
        /// A segment response is only usable when the server really served the requested
        /// byte range. Anything else (200 with the whole body, a shifted Content-Range,
        /// a different total, truncated Content-Length, or ETag drift) would write bytes
        /// at the wrong offset or stitch two file versions together.
        /// </summary>
        private bool IsRangeResponseValid(
            HttpWebResponse resp,
            long requestedStart,
            long requestedEnd,
            out long respEnd,
            out long respDeclaredLen,
            out string reason,
            out bool etagDrifted)
        {
            respEnd = -1;
            respDeclaredLen = 0;
            reason = null;
            etagDrifted = false;

            if (resp.StatusCode != HttpStatusCode.PartialContent)
            {
                reason = "server answered " + (int)resp.StatusCode + " " + resp.StatusDescription +
                         " instead of 206 Partial Content";
                return false;
            }

            if (HasNonIdentityContentCoding(resp))
            {
                reason = "206 response is Content-Encoding coded (" + resp.Headers["Content-Encoding"] + "), so byte offsets do not address the file";
                return false;
            }

            long start;
            long end;
            long total;
            if (!TryParseContentRange(resp.Headers["Content-Range"], out start, out end, out total))
            {
                reason = "206 response carried no usable Content-Range header";
                return false;
            }

            if (start != requestedStart)
            {
                reason = "Content-Range starts at " + start + " but " + requestedStart + " was requested";
                return false;
            }

            if (end < start || end > requestedEnd)
            {
                reason = "Content-Range ends at " + end + " outside requested range " + requestedStart + "-" + requestedEnd;
                return false;
            }

            if (_item.TotalBytes > 0)
            {
                if (total <= 0)
                {
                    reason = "206 response omitted total size on a known-size transfer";
                    return false;
                }
                if (total != _item.TotalBytes)
                {
                    reason = "remote size changed from " + _item.TotalBytes + " to " + total + " bytes";
                    return false;
                }
            }

            long declaredLen = end - start + 1;
            if (resp.ContentLength >= 0 && resp.ContentLength != declaredLen)
            {
                reason = "206 response declares Content-Length " + resp.ContentLength + " for a " + declaredLen + " byte Content-Range";
                return false;
            }

            string respEtag = resp.Headers["ETag"];
            if (IsStrongEtagMismatch(_item.ETag, respEtag))
            {
                etagDrifted = true;
                reason = "Remote ETag changed during download from " + _item.ETag + " to " + respEtag.Trim();
                return false;
            }

            respEnd = end;
            respDeclaredLen = declaredLen;
            return true;
        }

        /// <summary>
        /// A reusable plan must describe the file exactly: segments inside the known size,
        /// no gaps, no overlaps, and progress that fits the bytes on disk. Anything else
        /// (a plan from a file that changed size, a half-written meta file, a stale entry
        /// pointing past EOF) is rejected rather than resumed.
        /// </summary>
        internal bool IsPlanCoherent()
        {
            List<SegmentState> segs;
            lock (_segLock)
            {
                segs = new List<SegmentState>(_item.Segments);
            }
            if (segs.Count == 0) return false;

            long total = _item.TotalBytes;
            if (total > 0)
            {
                foreach (SegmentState s in segs)
                {
                    if (s.StartByte < 0 || s.EndByte < s.StartByte) return false;
                    if (s.StartByte >= total || s.EndByte >= total) return false;
                    if (s.CurrentByte < s.StartByte || s.CurrentByte > s.EndByte + 1) return false;
                }

                segs.Sort((a, b) => a.StartByte.CompareTo(b.StartByte));
                long expected = 0;
                foreach (SegmentState s in segs)
                {
                    // Every byte of the file must be covered exactly once.
                    if (s.StartByte != expected) return false;
                    expected = s.EndByte + 1;
                }
                if (expected != total) return false;
            }

            long fileLength = -1;
            string workPath = GetWorkingFilePath();
            try { if (!string.IsNullOrEmpty(workPath) && File.Exists(workPath)) fileLength = new FileInfo(workPath).Length; } catch { fileLength = -1; }
            if (fileLength >= 0)
            {
                if (total > 0 && fileLength > total) return false;   // taller than the target
                foreach (SegmentState s in segs)
                {
                    if (s.CurrentByte > fileLength) return false;     // progress ahead of disk
                }
            }

            return true;
        }

        /// <summary>
        /// Spot-checks bytes that were written by an earlier run before the resume continues.
        /// A plan can be internally coherent and still belong to a different file (the URL now
        /// serves a new build, a signed link points somewhere else): writing the rest of the new
        /// file after the old head produces a plausible, broken file. Compare real bytes and
        /// throw the plan away when they disagree.
        /// </summary>
        private bool VerifyResumeOverlap(CancellationToken token)
        {
            string workPath = GetWorkingFilePath();
            if (!_item.SupportsRange || _item.TotalBytes <= 0) return true;
            if (string.IsNullOrEmpty(workPath) || !File.Exists(workPath)) return true;

            List<SegmentState> snapshot;
            lock (_segLock)
            {
                snapshot = new List<SegmentState>(_item.Segments);
            }

            int verified = 0;
            foreach (SegmentState seg in snapshot)
            {
                if (token.IsCancellationRequested) break;
                if (seg.CurrentByte <= seg.StartByte) continue;

                long window = Math.Min((long)OverlapWindowBytes, seg.CurrentByte - seg.StartByte);
                if (window <= 0) continue;

                long from = seg.CurrentByte - window;
                long to = seg.CurrentByte - 1;

                byte[] onDisk = ReadBytesFromDisk(workPath, from, (int)window);
                if (onDisk == null) return false;

                bool differentSize;
                byte[] remote = FetchBytes(from, to, token, out differentSize);
                if (remote == null && !differentSize && !token.IsCancellationRequested)
                {
                    WaitMillisCancellable(150, token);
                    remote = FetchBytes(from, to, token, out differentSize);
                }
                if (remote == null)
                {
                    if (differentSize) return false;   // remote total/ETag changed: definitely another file
                    continue;                          // inconclusive: keep the plan
                }

                if (!BytesEqual(onDisk, remote)) return false;

                verified++;
                if (verified >= 8) break;
            }

            return true;
        }

        private static byte[] ReadBytesFromDisk(string path, long offset, int count)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < offset + count) return null;
                    fs.Seek(offset, SeekOrigin.Begin);
                    byte[] buffer = new byte[count];
                    int read = 0;
                    while (read < count)
                    {
                        int n = fs.Read(buffer, read, count - read);
                        if (n <= 0) return null;
                        read += n;
                    }
                    return buffer;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Reads a small byte range for the overlap check. Returns null when the server did not
        /// serve that exact range (a range-ignoring host cannot be spot-checked through HTTP);
        /// <paramref name="differentSize"/> is set when the answer itself proves the file changed.
        /// </summary>
        private byte[] FetchBytes(long from, long to, CancellationToken token, out bool differentSize)
        {
            differentSize = false;
            try
            {
                HttpWebRequest req;
                using (HttpWebResponse resp = GetResponseFollowingRedirects(_item.Url, from, to, false, token, out req))
                {
                    if (resp.StatusCode != HttpStatusCode.PartialContent) return null;

                    long start;
                    long end;
                    long total;
                    if (!TryParseContentRange(resp.Headers["Content-Range"], out start, out end, out total)) return null;
                    if (start != from) return null;

                    if (total > 0 && _item.TotalBytes > 0 && total != _item.TotalBytes)
                    {
                        differentSize = true;
                        return null;
                    }
                    if (IsStrongEtagMismatch(_item.ETag, resp.Headers["ETag"]))
                    {
                        differentSize = true;
                        return null;
                    }

                    int want = (int)(to - from + 1);
                    byte[] buffer = new byte[want];
                    int read = 0;
                    using (Stream stream = resp.GetResponseStream())
                    {
                        while (read < want)
                        {
                            int n = stream.Read(buffer, read, want - read);
                            if (n <= 0) break;
                            read += n;
                        }
                    }
                    if (read < want) return null;
                    return buffer;
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        /// <summary>
        /// The status of a rate-limit refusal, whichever shape it arrived in: .NET raises a
        /// WebException for a 429 raised by GetResponse, but the engine's own status exception
        /// for one it reads itself. Both mean the same thing.
        /// </summary>
        private static int RateLimitStatus(Exception ex)
        {
            HttpStatusException status = ex as HttpStatusException;
            if (status != null)
                return (status.StatusCode == 429 || status.StatusCode == 503) ? status.StatusCode : 0;

            WebException wex = ex as WebException;
            if (wex != null)
            {
                HttpWebResponse resp = wex.Response as HttpWebResponse;
                if (resp != null)
                {
                    int code = (int)resp.StatusCode;
                    if (code == 429 || code == 503) return code;
                }
                return 0;
            }

            AggregateException aggregate = ex as AggregateException;
            if (aggregate != null)
            {
                AggregateException flat = aggregate.Flatten();
                if (flat.InnerExceptions.Count > 0) return RateLimitStatus(flat.InnerExceptions[0]);
            }

            return 0;
        }

        private static int HttpStatusCodeFromException(Exception ex)
        {
            HttpStatusException status = ex as HttpStatusException;
            if (status != null) return status.StatusCode;

            WebException wex = ex as WebException;
            if (wex != null)
            {
                HttpWebResponse resp = wex.Response as HttpWebResponse;
                if (resp != null) return (int)resp.StatusCode;
                return 0;
            }

            AggregateException aggregate = ex as AggregateException;
            if (aggregate != null)
            {
                AggregateException flat = aggregate.Flatten();
                if (flat.InnerExceptions.Count > 0) return HttpStatusCodeFromException(flat.InnerExceptions[0]);
            }

            return 0;
        }

        private static void CloseExceptionResponse(Exception ex)
        {
            WebException wex = ex as WebException;
            if (wex != null && wex.Response != null)
            {
                try { wex.Response.Close(); } catch { }
            }
            AggregateException aggregate = ex as AggregateException;
            if (aggregate != null)
            {
                foreach (Exception inner in aggregate.Flatten().InnerExceptions)
                {
                    if (inner != ex) CloseExceptionResponse(inner);
                }
            }
        }

        private void TouchProgress()
        {
            Interlocked.Exchange(ref _lastProgressTicks, DateTime.UtcNow.Ticks);
        }

        private bool WithinRecoveryWindow()
        {
            DateTime now = DateTime.UtcNow;
            long lastTicks = Interlocked.Read(ref _lastProgressTicks);
            if (lastTicks > 0 && now - new DateTime(lastTicks, DateTimeKind.Utc) < TimeSpan.FromMinutes(3))
                return true;
            return now - _runStartedUtc < TimeSpan.FromMinutes(15);
        }

        /// <summary>
        /// A timeout on a segment is a sign the host (or the path to it) is saturated, not a
        /// permanent failure: many parallel connections to a rate-limited CDN time out in turn.
        /// </summary>
        private static bool IsTimeout(Exception ex)
        {
            WebException wex = ex as WebException;
            if (wex != null)
                return wex.Status == WebExceptionStatus.Timeout ||
                       (wex.InnerException != null && wex.InnerException is TimeoutException);

            AggregateException aggregate = ex as AggregateException;
            if (aggregate != null)
            {
                AggregateException flat = aggregate.Flatten();
                if (flat.InnerExceptions.Count > 0) return IsTimeout(flat.InnerExceptions[0]);
            }

            return ex is TimeoutException;
        }

        /// <summary>
        /// A 429/503 answer means the host is refusing load, not that the bytes are wrong.
        /// Halving the connection count keeps the transfer moving instead of turning the
        /// remaining workers into a retry storm.
        /// </summary>
        private void NoteRateLimit()
        {
            int hits = Interlocked.Increment(ref _rateLimitHits);
            if (hits < 2) return;

            long nowTicks = DateTime.UtcNow.Ticks;
            long lastStep = Interlocked.Read(ref _lastRateLimitStepTicks);
            if (lastStep > 0 && (nowTicks - lastStep) < TimeSpan.FromMilliseconds(250).Ticks)
                return;

            while (true)
            {
                int current = EffectiveConnections;
                if (current <= 1) return;

                int next = Math.Max(1, current / 2);
                if (next >= current) return;

                if (Interlocked.CompareExchange(ref _effectiveConnections, next, current) == current)
                {
                    Interlocked.Exchange(ref _lastRateLimitStepTicks, nowTicks);
                    _item.AdaptiveConnections = next;
                    return;
                }
            }
        }

        /// <summary>
        /// How many ranges may be handed back to the pool during one run. A flaky host costs
        /// one handback per stalled range; the budget scales with the connection count so a
        /// multi-connection transfer is not failed by its own parallelism.
        /// </summary>
        private int TransientHandbackBudget()
        {
            return 4 + EffectiveConnections * 3;
        }

        /// <summary>
        /// Whole-file integrity gate. The SHA-256 of every finished download is stored; when the
        /// server announced a digest (Digest, Repr-Digest, Content-MD5, x-goog-hash) or the user
        /// supplied one, the file must match it or the download is reported as failed - a
        /// byte-exact-looking file full of HTML, or with a duplicated head, is not a success.
        /// </summary>
        private bool VerifyCompletedFile(string actualPath, out string problem, out bool deferSha256)
        {
            problem = null;
            deferSha256 = false;
            if (string.IsNullOrEmpty(actualPath) || !File.Exists(actualPath)) return true;

            string source = string.IsNullOrEmpty(_item.ExpectedHashSource) ? "server" : _item.ExpectedHashSource;
            HashExpectation announced = HashExpectation.Parse(_item.ExpectedHash, source);

            if (announced == null)
            {
                long len = 0;
                try { len = new FileInfo(actualPath).Length; } catch { }
                if (len > 64L * 1024 * 1024)
                {
                    deferSha256 = true;
                    return true;
                }
            }

            string sha;
            string hashProblem;
            bool ok = FileHasher.ComputeSha256AndVerify(actualPath, announced, out sha, out hashProblem);
            if (sha != null) _item.Sha256 = sha;
            if (!ok) problem = hashProblem;
            return ok;
        }

        private void AbortForRangeViolation()
        {
            _rangeNotHonored = true;
            CancellationTokenSource workerCts = _workerAbortCts;
            try
            {
                if (workerCts != null) workerCts.Cancel();
            }
            catch { }
        }

        /// <summary>
        /// Client errors (404, 403, 401, 410) and undecodable content codings will not fix
        /// themselves, so retrying them only delays the report. Timeouts, resets, 408/429
        /// and 5xx are worth another attempt.
        /// </summary>
        private static bool IsRetryable(Exception ex)
        {
            if (ex is NotSupportedException) return false;

            HttpStatusException status = ex as HttpStatusException;
            if (status != null)
            {
                if (status.StatusCode == 408 || status.StatusCode == 429) return true;
                if (status.StatusCode >= 500) return true;
                return false;
            }

            WebException wex = ex as WebException;
            if (wex == null) return true;

            HttpWebResponse resp = wex.Response as HttpWebResponse;
            if (resp == null) return true;

            int code = (int)resp.StatusCode;
            if (code == 408 || code == 429) return true;
            if (code >= 500) return true;
            return code < 400;
        }

        /// <summary>
        /// Honours Retry-After (seconds or HTTP date) so a rate-limited server is not hammered;
        /// clamped to a sane window.
        /// </summary>
        private int ComputeRetryDelayMs(Exception ex, int attempt)
        {
            int waitSeconds = 0;

            HttpStatusException status = ex as HttpStatusException;
            if (status != null)
            {
                waitSeconds = status.RetryAfterSeconds;
            }
            else
            {
                WebException wex = ex as WebException;
                HttpWebResponse resp = wex != null ? wex.Response as HttpWebResponse : null;
                if (resp != null) waitSeconds = ParseRetryAfterSeconds(resp);
            }

            int code = HttpStatusCodeFromException(ex);
            int baseMs;
            if (waitSeconds > 0)
                baseMs = waitSeconds * 1000;
            else if (code == 429 || code == 503)
                baseMs = Math.Min(1000 * Math.Max(1, attempt), 8000);
            else
                baseMs = Math.Min(500 * Math.Max(1, attempt), 5000);

            int jitterMs = Math.Abs(Interlocked.Increment(ref _jitterSeed) * 197 + attempt * 131) % 350;
            return Math.Min(15000, baseMs + jitterMs);
        }

        private static void WaitMillisCancellable(int ms, CancellationToken token)
        {
            if (ms <= 0 || token.IsCancellationRequested) return;
            try { token.WaitHandle.WaitOne(ms); }
            catch (ObjectDisposedException) { }
        }

        private static int ParseRetryAfterSeconds(HttpWebResponse resp)
        {
            try
            {
                string raw = resp != null ? resp.Headers["Retry-After"] : null;
                if (string.IsNullOrWhiteSpace(raw)) return 0;

                raw = raw.Trim();
                int seconds;
                if (int.TryParse(raw, out seconds)) return Math.Max(0, Math.Min(seconds, 60));

                DateTime when;
                if (DateTime.TryParse(raw, out when))
                {
                    double delta = (when.ToUniversalTime() - DateTime.UtcNow).TotalSeconds;
                    if (delta > 0) return (int)Math.Min(delta, 60);
                }
            }
            catch { }
            return 0;
        }

        private static string FormatHttpStatusFailure(int code, string statusDescription, int retryAfterSeconds)
        {
            if (code == 429)
            {
                if (retryAfterSeconds > 0)
                    return "Too many requests (HTTP 429). Retry after " + retryAfterSeconds + "s or lower Connections and resume.";
                return "Too many requests (HTTP 429). Host rate-limited parallel connections; try lowering Connections or resuming shortly.";
            }
            if (code == 403)
            {
                return "Access forbidden (HTTP 403). Link/session expired or host blocked parallel connections; try lowering Connections or refreshing URL.";
            }
            if (code == 503)
            {
                if (retryAfterSeconds > 0)
                    return "Service unavailable (HTTP 503). Host overloaded; retry after " + retryAfterSeconds + "s or lower Connections.";
                return "Service unavailable (HTTP 503). Host is temporarily overloaded; try lowering Connections or resuming shortly.";
            }

            string desc = (statusDescription ?? "").Trim();
            return string.IsNullOrEmpty(desc)
                ? ("Server returned HTTP " + code + ".")
                : ("Server returned HTTP " + code + " (" + desc + ").");
        }

        private string DescribeFailure(Exception ex)
        {
            AggregateException aggregate = ex as AggregateException;
            if (aggregate != null)
            {
                AggregateException flat = aggregate.Flatten();
                if (flat.InnerExceptions.Count > 0) return DescribeFailure(flat.InnerExceptions[0]);
            }

            HttpStatusException status = ex as HttpStatusException;
            if (status != null) return status.Message;

            NotSupportedException unsupported = ex as NotSupportedException;
            if (unsupported != null) return unsupported.Message;

            WebException wex = ex as WebException;
            if (wex != null)
            {
                HttpWebResponse resp = wex.Response as HttpWebResponse;
                if (resp != null)
                {
                    int code = (int)resp.StatusCode;
                    if (code == 301 || code == 302 || code == 307 || code == 308)
                    {
                        if (AppConfig.IsExcludedHost(_item != null ? _item.Url : null, null))
                        {
                            return "In-browser service worker client (Telegram Web): file stream cannot be fetched externally. Download directly in browser.";
                        }
                        if (string.IsNullOrEmpty(resp.Headers["Location"]))
                        {
                            return string.Format("Redirect HTTP {0} ({1}) returned without a target Location header.", code, (resp.StatusDescription ?? "").Trim());
                        }
                    }
                    return FormatHttpStatusFailure(code, resp.StatusDescription, ParseRetryAfterSeconds(resp));
                }
                return "Connection failed (" + wex.Status + "): " + wex.Message;
            }
            return "Download failed: " + ex.Message;
        }

        /// <summary>
        /// Drops the segmented plan and re-downloads from byte 0 over one connection,
        /// which is exactly what a browser does with a server that ignores Range.
        /// </summary>
        private void RestartAsSingleStream()
        {
            lock (_segLock)
            {
                _rangeNotHonored = false;
                _item.SupportsRange = false;
                _item.DownloadedBytes = 0;
                _item.Segments = new List<SegmentState>();
                _segStatusTicks.Clear();
                _segReservedEnd.Clear();
                _segFlushedByte.Clear();
            }

            Exception truncateFailure = null;
            string workPath = GetWorkingFilePath();
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    using (FileStream fs = new FileStream(workPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                    {
                        fs.SetLength(0);
                    }
                    truncateFailure = null;
                    break;
                }
                catch (Exception ex)
                {
                    truncateFailure = ex;
                    Thread.Sleep(50);
                }
            }
            if (truncateFailure != null)
            {
                throw new IOException("Could not reset file for single-stream download: " + truncateFailure.Message, truncateFailure);
            }

            _item.Status = "Downloading";
            _item.ErrorMessage = null;
            _item.SpeedBps = 0;
            StorageManager.SaveItemMeta(_item);
            NotifyUpdate();
        }

        private static readonly Regex ContentDispUtf8Regex = new Regex(@"filename\*\s*=\s*UTF-8''([^;]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ContentDispQuotedRegex = new Regex(@"filename\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ContentDispPlainRegex = new Regex(@"filename\s*=\s*([^;]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static string ParseContentDispositionFileName(string cd)
        {
            if (string.IsNullOrWhiteSpace(cd)) return null;
            Match mUtf8 = ContentDispUtf8Regex.Match(cd);
            if (mUtf8.Success)
            {
                try { return Uri.UnescapeDataString(mUtf8.Groups[1].Value.Trim('"', ' ')); }
                catch { }
            }
            Match mQuoted = ContentDispQuotedRegex.Match(cd);
            if (mQuoted.Success) return mQuoted.Groups[1].Value.Trim();
            Match mPlain = ContentDispPlainRegex.Match(cd);
            if (mPlain.Success) return mPlain.Groups[1].Value.Trim('"', ' ');
            return null;
        }

        public static string ExtractFileNameFromUri(Uri uri)
        {
            if (uri == null) return "download.bin";
            try
            {
                string path = Uri.UnescapeDataString(uri.AbsolutePath);
                string name = Path.GetFileName(path);
                if (!string.IsNullOrWhiteSpace(name) && name != "/")
                    return FormatUtils.SanitizeFileName(name);
            }
            catch { }
            return "download.bin";
        }

        private static string NormalizePathLockKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return Path.GetFullPath(path.Trim()); }
            catch { return path.Trim(); }
        }

        private string AcquirePathLock(string path)
        {
            string key = NormalizePathLockKey(path);
            if (string.IsNullOrEmpty(key)) return null;

            DownloadRunner blocker;
            if (ActivePathLocks.TryGetValue(key, out blocker) && !object.ReferenceEquals(blocker, this))
            {
                blocker.WaitUntilStopped(5000);
            }

            if (!ActivePathLocks.TryAdd(key, this))
            {
                DownloadRunner existing;
                if (ActivePathLocks.TryGetValue(key, out existing) && !object.ReferenceEquals(existing, this))
                    throw new IOException("Another download is currently writing to this file.");
            }
            return key;
        }

        private void ReleasePathLock(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            ((ICollection<KeyValuePair<string, DownloadRunner>>)ActivePathLocks).Remove(
                new KeyValuePair<string, DownloadRunner>(key, this));
        }

        private static bool PromotePartFileToFinal(string workPath, string finalPath)
        {
            if (string.IsNullOrEmpty(workPath) || string.IsNullOrEmpty(finalPath)) return true;
            if (string.Equals(workPath, finalPath, StringComparison.OrdinalIgnoreCase)) return true;
            if (!File.Exists(workPath)) return File.Exists(finalPath);

            int[] delaysMs = new int[] { 40, 80, 150, 250, 400, 500, 600, 700 };
            for (int attempt = 0; attempt <= delaysMs.Length; attempt++)
            {
                try
                {
                    string dir = Path.GetDirectoryName(finalPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    if (File.Exists(finalPath)) File.Delete(finalPath);
                    File.Move(workPath, finalPath);
                    return true;
                }
                catch
                {
                    if (attempt < delaysMs.Length)
                        Thread.Sleep(delaysMs[attempt]);
                }
            }
            return false;
        }

        private bool TryRefreshExpiredShareLink()
        {
            if (_item == null || _item.DownloadedBytes <= 0 || string.IsNullOrWhiteSpace(_item.SourceUrl)) return false;
            IShareResolver resolver = ShareResolverRegistry.TryGetResolver(_item.SourceUrl);
            if (resolver == null) return false;

            try
            {
                ShareResolutionResult res = resolver.Resolve(_item.SourceUrl, NetworkProxyHelper.ActiveConfig);
                if (res == null || res.Files == null || res.Files.Count == 0) return false;

                ShareResolvedFile match = null;
                foreach (ShareResolvedFile f in res.Files)
                {
                    if (string.Equals(FormatUtils.SanitizeFileName(f.Name), _item.FileName, StringComparison.OrdinalIgnoreCase))
                    {
                        match = f;
                        break;
                    }
                }
                if (match == null && _item.TotalBytes > 0)
                {
                    foreach (ShareResolvedFile f in res.Files)
                    {
                        if (f.Size == _item.TotalBytes)
                        {
                            match = f;
                            break;
                        }
                    }
                }
                if (match == null && res.Files.Count == 1) match = res.Files[0];
                if (match == null || string.IsNullOrEmpty(match.DirectUrl)) return false;

                _item.Url = match.DirectUrl;
                lock (_segLock)
                {
                    if (_item.Headers == null)
                        _item.Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrWhiteSpace(match.Referer))
                        _item.Headers["Referer"] = match.Referer;
                    if (!string.IsNullOrWhiteSpace(match.Cookies))
                        _item.Headers["Cookie"] = match.Cookies;
                    if (!string.IsNullOrWhiteSpace(match.UserAgent))
                        _item.Headers["User-Agent"] = match.UserAgent;
                    if (match.Headers != null)
                    {
                        foreach (KeyValuePair<string, string> kv in match.Headers)
                        {
                            if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                                _item.Headers[kv.Key.Trim()] = kv.Value.Trim();
                        }
                    }
                }
                _item.RestartReason = (resolver.Name ?? "Share") + " link expired during transfer and was automatically refreshed.";
                StorageManager.SaveItemMeta(_item);
                NotifyUpdate();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsExpiredLinkException(Exception ex)
        {
            if (ex == null) return false;
            int code = HttpStatusCodeFromException(ex);
            if (code == 401 || code == 403 || code == 410) return true;
            if (ex is NotSupportedException && (ex.Message ?? "").IndexOf("download page", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        private void StartDeferredSha256Computation(string finalPath)
        {
            if (string.IsNullOrEmpty(finalPath)) return;
            DownloadItem bgItem = _item;
            Action<DownloadItem> bgNotify = _onUpdated;
            Task.Run(() =>
            {
                string bgSha;
                string bgProb;
                if (FileHasher.ComputeSha256AndVerify(finalPath, null, out bgSha, out bgProb) && bgSha != null)
                {
                    bgItem.Sha256 = bgSha;
                    if (bgNotify != null)
                    {
                        try { bgNotify(bgItem); } catch { }
                    }
                }
            });
        }

        private void ExecuteDownloadAsync(CancellationToken token)
        {
            Stopwatch activeSw = Stopwatch.StartNew();
            string lockedPath = null;
            bool shareRefreshedOnce = false;
            try
            {
                StorageManager.TryHydrateFromSidecarMeta(_item);
                lockedPath = AcquirePathLock(_item.SavePath);

                _item.Status = DownloadStatus.Connecting;
                _item.ErrorMessage = null;
                NotifyUpdate();

                // A share page is a web page, not a file: resolve it into the direct link plus
                // the account cookie the store host demands before anything probes the server.
                ResolveShareUrlIfNeeded();

                _workFilePath = ResolveWorkingFilePath();
                string workPath = GetWorkingFilePath();

                if (_item.IsHlsStream || HlsPlaylistParser.IsHlsUrl(_item.Url))
                {
                    if (HlsDownloader.Download(_item, workPath, _itemLimiter, token, delegate { NotifyUpdate(); }))
                    {
                        if (_pauseRequested || token.IsCancellationRequested)
                        {
                            _item.Status = DownloadStatus.Paused;
                            StorageManager.SaveItemMeta(_item);
                            return;
                        }
                        _item.Status = DownloadStatus.Verifying;
                        NotifyUpdate();
                        Durability.FlushToDisk(workPath);
                        string hlsHashProblem;
                        bool hlsDeferSha;
                        if (VerifyCompletedFile(workPath, out hlsHashProblem, out hlsDeferSha))
                        {
                            if (PromotePartFileToFinal(workPath, _item.SavePath))
                            {
                                _item.Status = DownloadStatus.Completed;
                                _item.CompletedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                                StorageManager.DeleteItemMeta(_item);
                                if (hlsDeferSha)
                                    StartDeferredSha256Computation(_item.SavePath);
                                return;
                            }
                            _item.Status = DownloadStatus.Error;
                            _item.ErrorMessage = "Could not move completed stream file into place.";
                            StorageManager.SaveItemMeta(_item);
                            return;
                        }
                        _item.Status = DownloadStatus.Error;
                        _item.ErrorMessage = hlsHashProblem ?? "Stream verification failed.";
                        StorageManager.SaveItemMeta(_item);
                        return;
                    }
                    if (_pauseRequested || token.IsCancellationRequested)
                    {
                        _item.Status = DownloadStatus.Paused;
                        StorageManager.SaveItemMeta(_item);
                        return;
                    }
                }

                if (_effectiveConnections <= 0)
                    _runStartedUtc = DateTime.UtcNow;
                _effectiveConnections = NormalizedMaxConnections();
                _item.AdaptiveConnections = EffectiveConnections;
                lock (_segLock)
                {
                    _segStatusTicks.Clear();
                    _segReservedEnd.Clear();
                    _segFlushedByte.Clear();
                }

            retryAfterShareRefresh:
                if (_item.TotalBytes <= 0 || _item.Segments == null || _item.Segments.Count == 0)
                {
                    try
                    {
                        ProbeServer();
                    }
                    catch (Exception pex)
                    {
                        if (!shareRefreshedOnce && IsExpiredLinkException(pex) && TryRefreshExpiredShareLink())
                        {
                            shareRefreshedOnce = true;
                            goto retryAfterShareRefresh;
                        }
                        throw;
                    }
                }

                workPath = GetWorkingFilePath();
                string updatedLockKey = NormalizePathLockKey(_item.SavePath);
                if (!string.IsNullOrEmpty(updatedLockKey) && !string.Equals(updatedLockKey, lockedPath, StringComparison.OrdinalIgnoreCase))
                {
                    string newLocked = AcquirePathLock(updatedLockKey);
                    ReleasePathLock(lockedPath);
                    lockedPath = newLocked;
                }

                // A segmented plan saved by an earlier run is only reusable when the
                // server really honours byte ranges and the plan still describes the file
                // on disk. A stale/incoherent plan would leave gaps or overwrite good
                // bytes, so it is dropped and rebuilt from scratch.
                if (!_item.SupportsRange && _item.Segments != null && _item.Segments.Count > 1)
                {
                    lock (_segLock)
                    {
                        _item.Segments.Clear();
                        _item.DownloadedBytes = 0;
                    }
                }
                else if (_item.Segments != null && _item.Segments.Count > 0 && !IsPlanCoherent())
                {
                    lock (_segLock)
                    {
                        _item.Segments.Clear();
                        _item.DownloadedBytes = 0;
                    }
                    _item.RestartReason = "The saved segment plan did not describe the file on disk, so it was rebuilt.";
                }

                // A coherent plan can still belong to a different file (the URL now serves a new
                // build). Verified bytes are the difference between "resume" and "stitch two
                // versions together".
                if (_item.Segments != null && _item.Segments.Count > 0 && HasAnyProgress())
                {
                    _retriedOrResumed = true;
                    if (!VerifyResumeOverlap(token))
                    {
                        _item.RestartReason = "The file on the server changed since the partial download; restarting from byte 0.";
                        lock (_segLock)
                        {
                            _item.Segments.Clear();
                            _item.DownloadedBytes = 0;
                            _item.Sha256 = null;
                        }
                        try
                        {
                            if (File.Exists(workPath))
                            {
                                using (FileStream fs = new FileStream(workPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                                {
                                    fs.SetLength(0);
                                }
                            }
                        }
                        catch { }
                        StorageManager.SaveItemMeta(_item);
                        NotifyUpdate();
                    }
                }

                // Refuse to start a transfer the disk cannot hold: preallocating used to fill the
                // volume and leave a partial file that looked like a live download.
                if (_item.TotalBytes > 0)
                {
                    long freeBytes;
                    string spaceProblem;
                    if (!DiskGuard.Check(Path.GetDirectoryName(_item.SavePath), _item.TotalBytes, workPath, out freeBytes, out spaceProblem))
                        throw new IOException(spaceProblem);
                }

                string dir = Path.GetDirectoryName(workPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                lock (_segLock)
                {
                    if (_item.Segments == null)
                        _item.Segments = new List<SegmentState>();

                    if (_item.Segments.Count == 0)
                    {
                        if (_item.SupportsRange && _item.TotalBytes > 0)
                        {
                            using (FileStream fs = new FileStream(workPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, FileStreamBufferBytes))
                            {
                                if (_item.TotalBytes >= 32L * 1024 * 1024)
                                    TrySetSparse(fs, true);
                                fs.SetLength(_item.TotalBytes);
                            }

                            int maxConn = NormalizedMaxConnections();
                            int initCount = (int)Math.Min((long)maxConn, Math.Max(1L, _item.TotalBytes / MinSplitBytes));
                            long chunk = _item.TotalBytes / initCount;
                            for (int i = 0; i < initCount; i++)
                            {
                                long start = i * chunk;
                                long end = (i == initCount - 1) ? (_item.TotalBytes - 1) : ((i + 1) * chunk - 1);
                                _item.Segments.Add(new SegmentState
                                {
                                    Id = i + 1,
                                    StartByte = start,
                                    CurrentByte = start,
                                    EndByte = end,
                                    Status = "Waiting"
                                });
                            }
                        }
                        else
                        {
                            _item.Segments.Add(new SegmentState
                            {
                                Id = 1,
                                StartByte = 0,
                                CurrentByte = 0,
                                EndByte = _item.TotalBytes > 0 ? _item.TotalBytes - 1 : -1,
                                Status = "Waiting"
                            });
                        }
                    }
                }

                _item.Status = "Downloading";
                NotifyUpdate();

                long lastBytes = CalculateTotalDownloaded();
                long lastSavedBytes = lastBytes;
                Stopwatch speedSw = Stopwatch.StartNew();
                Stopwatch metaSw = Stopwatch.StartNew();

                using (CancellationTokenSource monitorCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    CancellationToken monitorToken = monitorCts.Token;
                    Task monitorTask = Task.Run(async () =>
                    {
                        while (!monitorToken.IsCancellationRequested)
                        {
                            try
                            {
                                await Task.Delay(500, monitorToken).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                break;
                            }
                            if (monitorToken.IsCancellationRequested) break;

                            long nowBytes = CalculateTotalDownloaded();
                            double elapsedSec = speedSw.Elapsed.TotalSeconds;
                            if (elapsedSec >= 0.4)
                            {
                                double instSpeed = Math.Max(0, (nowBytes - lastBytes) / elapsedSec);
                                if (_item.SpeedBps <= 0)
                                    _item.SpeedBps = instSpeed;
                                else if (instSpeed < _item.SpeedBps * 0.7)
                                    _item.SpeedBps = _item.SpeedBps * 0.2 + instSpeed * 0.8;
                                else
                                    _item.SpeedBps = _item.SpeedBps * 0.5 + instSpeed * 0.5;
                                lastBytes = nowBytes;
                                speedSw.Restart();
                            }
                            _item.DownloadedBytes = nowBytes;
                            if (nowBytes != lastSavedBytes && metaSw.ElapsedMilliseconds >= 3000)
                            {
                                SaveItemMetaSnapshot();
                                lastSavedBytes = nowBytes;
                                metaSw.Restart();
                            }
                            NotifyUpdate();
                        }
                    });

                    RunCurrentPlan(token);

                    // Some CDNs advertise byte ranges and answer the 1-byte probe with 206,
                    // then ignore Range on the real segment requests and reply 200 with the
                    // whole file from byte 0. Writing that body at a segment offset would
                    // silently corrupt the file, so the run is abandoned and redone on one
                    // connection - keeping the outer CancellationToken and live speed monitor intact.
                    if (_rangeNotHonored && !_pauseRequested && !token.IsCancellationRequested)
                    {
                        RestartAsSingleStream();
                        RunCurrentPlan(token);
                    }

                    try { monitorCts.Cancel(); } catch { }
                    try { monitorTask.Wait(1000); } catch { }
                }

                if (!_pauseRequested && !token.IsCancellationRequested && _workerFailure != null &&
                    !shareRefreshedOnce && IsExpiredLinkException(_workerFailure) && TryRefreshExpiredShareLink())
                {
                    shareRefreshedOnce = true;
                    _workerFailure = null;
                    _item.ErrorMessage = null;
                    goto retryAfterShareRefresh;
                }

                _item.DownloadedBytes = CalculateTotalDownloaded();
                _item.SpeedBps = 0;

                if (_pauseRequested || (token.IsCancellationRequested && _workerFailure == null))
                {
                    _item.Status = "Paused";
                    lock (_segLock)
                    {
                        foreach (SegmentState s in _item.Segments)
                        {
                            if (s.Status == "Receiving" || s.Status == "Connecting")
                                s.Status = "Paused";
                            s.SpeedBps = 0;
                        }
                    }
                    StorageManager.SaveItemMeta(_item);
                }
                else
                {
                    long fileLength = -1;
                    try { fileLength = new FileInfo(workPath).Length; } catch { }
                    bool allSegmentsComplete = AreAllSegmentsComplete();
                    bool sizeKnown = _item.TotalBytes > 0;
                    bool sizeMatches = !sizeKnown || fileLength == _item.TotalBytes;

                    // "Completed" is only reported when every byte range finished, the file
                    // on disk matches the expected size, seam spot-checks pass, archive/PE
                    // structure is intact, and the announced checksum (if any) matches.
                    if (allSegmentsComplete && sizeMatches)
                    {
                        _item.Status = "Verifying";
                        NotifyUpdate();
                    }

                    Durability.FlushToDisk(workPath);

                    string spotProblem = null;
                    bool spotOk = !allSegmentsComplete || !sizeMatches ||
                        VerifyAndRepairCompletedSegments(token, out spotProblem);

                    if (spotOk && allSegmentsComplete && sizeMatches)
                    {
                        try { fileLength = new FileInfo(workPath).Length; } catch { }
                        sizeMatches = !sizeKnown || fileLength == _item.TotalBytes;
                    }

                    if (_item.SupportsRange && _item.TotalBytes >= 32L * 1024 * 1024 && File.Exists(workPath))
                    {
                        try
                        {
                            using (FileStream sfs = new FileStream(workPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                            {
                                TrySetSparse(sfs, false);
                            }
                        }
                        catch { }
                        Durability.FlushToDisk(workPath);
                    }

                    string structureProblem = null;
                    bool structureOk = spotOk && sizeMatches && allSegmentsComplete &&
                        FileIntegrity.ValidateCompletedBinary(workPath, _item.SavePath, out structureProblem);

                    string hashProblem = null;
                    bool deferSha256 = false;
                    bool hashOk = structureOk && VerifyCompletedFile(workPath, out hashProblem, out deferSha256);

                    bool promoted = true;
                    if (allSegmentsComplete && sizeMatches && spotOk && structureOk && hashOk)
                    {
                        promoted = PromotePartFileToFinal(workPath, _item.SavePath);
                    }

                    if (allSegmentsComplete && sizeMatches && spotOk && structureOk && hashOk && promoted)
                    {
                        _item.Status = DownloadStatus.Completed;
                        if (_item.TotalBytes > 0)
                            _item.DownloadedBytes = _item.TotalBytes;
                        _item.CompletedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        StorageManager.DeleteItemMeta(_item);

                        if (deferSha256)
                        {
                            StartDeferredSha256Computation(_item.SavePath);
                        }
                    }
                    else
                    {
                        _item.Status = "Error";
                        if (!promoted)
                        {
                            _item.ErrorMessage = "Downloaded and verified, but could not rename temporary file to " + Path.GetFileName(_item.SavePath) + ".";
                        }
                        else if (!hashOk && !string.IsNullOrEmpty(hashProblem))
                        {
                            _item.ErrorMessage = hashProblem;
                        }
                        else if (!spotOk && !string.IsNullOrEmpty(spotProblem))
                        {
                            _item.ErrorMessage = spotProblem;
                        }
                        else if (string.IsNullOrEmpty(_item.ErrorMessage))
                        {
                            if (_workerFailure != null)
                            {
                                _item.ErrorMessage = DescribeFailure(_workerFailure);
                            }
                            else if (!string.IsNullOrEmpty(_lastTransientError))
                            {
                                _item.ErrorMessage = _lastTransientError;
                            }
                            else if (!sizeMatches || !allSegmentsComplete)
                            {
                                _item.ErrorMessage = sizeKnown
                                    ? string.Format("Incomplete download: {0} bytes expected, {1} bytes written. Press Resume to fetch the rest.",
                                        _item.TotalBytes, fileLength < 0 ? 0 : fileLength)
                                    : "The connection closed before the end of the file was reached. Press Resume to continue.";
                            }
                            else
                            {
                                _item.ErrorMessage = structureProblem;
                            }
                        }
                        StorageManager.SaveItemMeta(_item);
                    }
                }
            }
            catch (Exception ex)
            {
                if (_pauseRequested || (token.IsCancellationRequested && _workerFailure == null))
                {
                    _item.Status = "Paused";
                }
                else
                {
                    _item.Status = "Error";
                    if (string.IsNullOrEmpty(_item.ErrorMessage))
                    {
                        _item.ErrorMessage = DescribeFailure(ex);
                    }
                }
                CloseExceptionResponse(ex);
                _item.SpeedBps = 0;
                StorageManager.SaveItemMeta(_item);
            }
            finally
            {
                // Accumulated transfer time across pause/resume, used for average speed.
                _item.ActiveSeconds += activeSw.Elapsed.TotalSeconds;
                lock (_segLock)
                {
                    _segStatusTicks.Clear();
                    _segReservedEnd.Clear();
                    _segFlushedByte.Clear();
                }
                ReleasePathLock(lockedPath);
                _isRunning = false;
                lock (_disposeLock)
                {
                    if (!_disposed)
                    {
                        try { _stoppedEvent.Set(); } catch { }
                    }
                }
                CancellationTokenSource ctsToDispose = Interlocked.Exchange(ref _cts, null);
                if (ctsToDispose != null)
                {
                    try { ctsToDispose.Dispose(); } catch { }
                }
                NotifyUpdate();
            }
        }

        private List<long[]> BuildPostCheckWindows()
        {
            List<long[]> windows = new List<long[]>();
            long total = _item.TotalBytes;
            if (total <= 0) return windows;

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            Action<long, long> addWindow = (from, to) =>
            {
                long f = Math.Max(0L, from);
                long t = Math.Min(total - 1, to);
                if (t < f) return;
                string key = f + ":" + t;
                if (seen.Add(key))
                    windows.Add(new long[] { f, t });
            };

            addWindow(0L, Math.Min(4095L, total - 1));
            addWindow(Math.Max(0L, total - 4096L), total - 1);

            List<SegmentState> segs;
            lock (_segLock)
            {
                segs = new List<SegmentState>(_item.Segments);
            }
            segs.Sort((a, b) => b.Id.CompareTo(a.Id));
            foreach (SegmentState s in segs)
            {
                if (windows.Count >= 6) break;
                if (s.StartByte <= 0) continue;
                addWindow(s.StartByte - 2048L, s.StartByte + 2047L);
            }

            return windows;
        }

        private List<SegmentState> FindMismatchedSegments(
            List<long[]> windows,
            CancellationToken token,
            out bool remoteChanged,
            out long badOffset)
        {
            remoteChanged = false;
            badOffset = -1;
            List<SegmentState> badSegs = new List<SegmentState>();
            HashSet<int> badIds = new HashSet<int>();

            List<SegmentState> allSegs;
            lock (_segLock)
            {
                allSegs = new List<SegmentState>(_item.Segments);
            }

            foreach (long[] w in windows)
            {
                if (token.IsCancellationRequested) break;
                long from = w[0];
                long to = w[1];
                int len = (int)(to - from + 1);

                byte[] onDisk = ReadBytesFromDisk(GetWorkingFilePath(), from, len);
                bool diffSize = false;
                byte[] remote = FetchBytes(from, to, token, out diffSize);
                if (diffSize)
                {
                    remoteChanged = true;
                    badOffset = from;
                    return badSegs;
                }

                bool mismatch = (onDisk == null) || (remote != null && !BytesEqual(onDisk, remote));
                if (mismatch)
                {
                    if (badOffset < 0) badOffset = from;
                    foreach (SegmentState s in allSegs)
                    {
                        if (s.StartByte <= to && s.EndByte >= from && badIds.Add(s.Id))
                        {
                            badSegs.Add(s);
                        }
                    }
                }
            }

            return badSegs;
        }

        private bool VerifyAndRepairCompletedSegments(CancellationToken token, out string problem)
        {
            problem = null;
            bool shouldSpotCheck =
                _item.SupportsRange &&
                _item.TotalBytes > 0 &&
                _item.Segments != null &&
                _item.Segments.Count > 1 &&
                string.IsNullOrEmpty(_item.ExpectedHash) &&
                (ForcePostSpotCheck ||
                 _item.TotalBytes >= 64L * 1024 * 1024 ||
                 _retriedOrResumed);

            if (!shouldSpotCheck) return true;

            List<long[]> windows = BuildPostCheckWindows();
            if (windows.Count == 0) return true;

            bool remoteChanged;
            long badOffset;
            List<SegmentState> mismatched = FindMismatchedSegments(windows, token, out remoteChanged, out badOffset);
            if (remoteChanged)
            {
                problem = "Remote file changed during download; please download again.";
                return false;
            }
            if (mismatched.Count == 0) return true;

            lock (_segLock)
            {
                foreach (SegmentState s in mismatched)
                {
                    s.CurrentByte = s.StartByte;
                    s.Status = "Waiting";
                    s.SpeedBps = 0;
                    _segReservedEnd.Remove(s.Id);
                    _segFlushedByte.Remove(s.Id);
                }
            }

            RunDynamicSegmentedWorkers(token);
            if (_rangeNotHonored || _workerFailure != null || !AreAllSegmentsComplete())
            {
                problem = "Post-download repair failed: segment re-download did not complete.";
                return false;
            }

            Durability.FlushToDisk(GetWorkingFilePath());

            mismatched = FindMismatchedSegments(windows, token, out remoteChanged, out badOffset);
            if (remoteChanged)
            {
                problem = "Remote file changed during download; please download again.";
                return false;
            }
            if (mismatched.Count > 0)
            {
                problem = "Post-download integrity spot-check failed: byte mismatch at offset " + badOffset + ".";
                return false;
            }

            return true;
        }

        private void SaveItemMetaSnapshot()
        {
            DownloadItem snap;
            lock (_segLock)
            {
                snap = _item.CreatePersistenceSnapshot(_segFlushedByte);
            }
            StorageManager.SaveItemMeta(snap);
        }

        /// <summary>
        /// Runs the plan currently stored on the item: many byte-range workers when the
        /// server proved it honours ranges, otherwise one sequential connection.
        /// </summary>
        private void RunCurrentPlan(CancellationToken token)
        {
            if (!_item.SupportsRange || _item.TotalBytes <= 0)
            {
                if (_item.Segments == null || _item.Segments.Count == 0)
                {
                    lock (_segLock)
                    {
                        _item.Segments = new List<SegmentState>();
                        _item.Segments.Add(new SegmentState
                        {
                            Id = 1,
                            StartByte = 0,
                            CurrentByte = 0,
                            EndByte = _item.TotalBytes > 0 ? _item.TotalBytes - 1 : -1,
                            Status = "Waiting"
                        });
                    }
                }
                RunSingleStreamWorker(_item.Segments[0], token);
                return;
            }

            RunDynamicSegmentedWorkers(token);
        }

        /// <summary>
        /// One sequential connection, like a browser download. Restarts or resumes when
        /// the connection ends early, and never reports the segment as complete unless the
        /// expected number of bytes really landed on disk.
        /// </summary>
        private void RunSingleStreamWorker(SegmentState seg, CancellationToken token)
        {
            const int maxAttempts = 6;
            int attempts = 0;
            byte[] buffer = RentBuffer();

            string workPath = GetWorkingFilePath();
            try
            {
                while (!token.IsCancellationRequested && attempts < maxAttempts)
                {
                    long already = 0;
                    try { if (File.Exists(workPath)) already = new FileInfo(workPath).Length; } catch { already = 0; }

                    long currentSegByte;
                    lock (_segLock)
                    {
                        currentSegByte = seg.CurrentByte;
                        if (_item.TotalBytes > 0 && currentSegByte >= _item.TotalBytes && already >= _item.TotalBytes)
                        {
                            seg.StartByte = 0;
                            seg.CurrentByte = _item.TotalBytes;
                            seg.EndByte = _item.TotalBytes - 1;
                            seg.Status = SegmentStatus.Completed;
                            seg.SpeedBps = 0;
                            return;
                        }
                    }

                    // Ask for a partial body when size is known and progress already exists on disk
                    // (including mid-stream retry after a dropped connection); if the server ignores
                    // Range and answers 200 OK, writeOffset stays 0 and the file is cleanly overwritten.
                    long resumeFrom = (_item.TotalBytes > 0 &&
                        currentSegByte > 0 && already >= currentSegByte && currentSegByte < _item.TotalBytes &&
                        (_item.SupportsRange || attempts > 0))
                        ? currentSegByte
                        : 0;

                    try
                    {
                        HttpWebRequest req;
                        using (HttpWebResponse resp = GetResponseFollowingRedirects(_item.Url, resumeFrom > 0 ? (long?)resumeFrom : null, null, true, token, out req))
                        {
                            ThrowIfGofileShareHtml(resp);
                            ThrowIfGofileDownloadPage(resp);
                            ThrowIfUnexpectedHtmlResponse(resp, false);

                            // Content-Encoding coded entities: the saved file is the decoded
                            // body, so neither the coded Content-Length nor any offset from it
                            // can be used as the file size.
                            bool coded = HasNonIdentityContentCoding(resp);
                            string prevEtag = _item.ETag;
                            CaptureValidators(resp);
                            string unsupportedCoding = null;
                            Stream rawStream = resp.GetResponseStream();
                            Stream netStream = rawStream != null ? OpenDecodedStream(resp, rawStream, out unsupportedCoding) : null;

                            using (netStream)
                            {
                                if (unsupportedCoding != null)
                                {
                                    throw new NotSupportedException(
                                        "Server sent Content-Encoding '" + unsupportedCoding + "', which this build cannot decode. " +
                                        "Saving the coded bytes would produce a corrupt file, so the download was stopped.");
                                }

                                long writeOffset = 0;
                                bool resumed = false;

                                if (!coded && resumeFrom > 0 &&
                                    resp.StatusCode == HttpStatusCode.PartialContent &&
                                    !IsStrongEtagMismatch(prevEtag, resp.Headers["ETag"]))
                                {
                                    long rStart;
                                    long rEnd;
                                    long rTotal;
                                    if (TryParseContentRange(resp.Headers["Content-Range"], out rStart, out rEnd, out rTotal) && rStart == resumeFrom)
                                    {
                                        resumed = true;
                                        writeOffset = rStart;
                                        if (rTotal > 0) _item.TotalBytes = rTotal;
                                    }
                                }

                                if (!resumed)
                                {
                                    writeOffset = 0;
                                    if (coded) _item.TotalBytes = 0;
                                    else if (resp.ContentLength > 0) _item.TotalBytes = resp.ContentLength;
                                }

                                string effectiveUrl = (resp.ResponseUri != null ? resp.ResponseUri.AbsoluteUri : null) ?? _item.Url;
                                int firstRead = 0;
                                if (netStream != null && writeOffset == 0 && IsHtmlShareCandidate(effectiveUrl, resp.ContentType, _item.FileName))
                                {
                                    firstRead = netStream.Read(buffer, 0, buffer.Length);
                                    if (firstRead > 0)
                                    {
                                        string sampleGuard = CheckGofileShareBodySample(
                                            effectiveUrl, resp.ContentType, _item.FileName, buffer, firstRead);
                                        if (sampleGuard != null)
                                            throw new NotSupportedException(sampleGuard);
                                    }
                                    ThrowIfUnexpectedHtmlResponse(resp, false, true);
                                }

                                using (FileStream fs = new FileStream(
                                    workPath,
                                    resumed ? FileMode.OpenOrCreate : FileMode.Create,
                                    FileAccess.Write,
                                    FileShare.ReadWrite,
                                    FileStreamBufferBytes))
                                {
                                    fs.Seek(writeOffset, SeekOrigin.Begin);
                                    lock (_segLock)
                                    {
                                        seg.Status = SegmentStatus.Receiving;
                                        seg.StartByte = 0;
                                        seg.CurrentByte = writeOffset;
                                        seg.EndByte = _item.TotalBytes > 0 ? _item.TotalBytes - 1 : -1;
                                        _segFlushedByte[seg.Id] = writeOffset;
                                    }

                                    if (netStream != null)
                                    {
                                        Stopwatch segSw = Stopwatch.StartNew();
                                        long windowBytes = 0;
                                        int read = firstRead;
                                        bool useFirst = read > 0;
                                        while (!token.IsCancellationRequested && (useFirst || (read = netStream.Read(buffer, 0, GetEffectiveReadSize(buffer.Length))) > 0))
                                        {
                                            useFirst = false;
                                            int offset = 0;
                                            while (offset < read && !token.IsCancellationRequested)
                                            {
                                                int maxChunk = Math.Min(read - offset, GetEffectiveReadSize(read - offset));
                                                int slice = ThrottleBothSome(maxChunk, token);
                                                if (slice <= 0 || token.IsCancellationRequested) break;
                                                fs.Write(buffer, offset, slice);
                                                offset += slice;
                                                long newCur;
                                                lock (_segLock)
                                                {
                                                    seg.CurrentByte += slice;
                                                    newCur = seg.CurrentByte;
                                                }
                                                _item.DownloadedBytes = newCur;
                                                TouchProgress();
                                                windowBytes += slice;
                                                if (segSw.ElapsedMilliseconds >= 400)
                                                {
                                                    double bps = windowBytes / segSw.Elapsed.TotalSeconds;
                                                    lock (_segLock) { seg.SpeedBps = bps; }
                                                    windowBytes = 0;
                                                    segSw.Restart();
                                                }
                                            }
                                        }
                                    }
                                    fs.Flush();
                                    lock (_segLock)
                                    {
                                        _segFlushedByte[seg.Id] = seg.CurrentByte;
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (token.IsCancellationRequested)
                        {
                            CloseExceptionResponse(ex);
                            lock (_segLock) { seg.SpeedBps = 0; }
                            return;
                        }

                        bool retryable = IsRetryable(ex);
                        int delayMs = retryable && attempts + 1 < maxAttempts ? ComputeRetryDelayMs(ex, attempts) : 0;
                        string failureDesc = (!retryable || attempts + 1 >= maxAttempts) ? DescribeFailure(ex) : null;
                        CloseExceptionResponse(ex);

                        if (!retryable)
                        {
                            // 4xx answers (404, 403, 401, 410) will not fix themselves: report
                            // them at once instead of burning five retries.
                            lock (_segLock)
                            {
                                seg.Status = SegmentStatus.Error;
                                seg.SpeedBps = 0;
                            }
                            _item.ErrorMessage = failureDesc;
                            throw;
                        }

                        attempts++;
                        if (attempts >= maxAttempts)
                        {
                            lock (_segLock)
                            {
                                seg.Status = SegmentStatus.Error;
                                seg.SpeedBps = 0;
                            }
                            _item.ErrorMessage = failureDesc;
                            throw;
                        }

                        lock (_segLock)
                        {
                            seg.SpeedBps = 0;
                            seg.Status = SegmentStatus.Connecting;
                        }
                        WaitMillisCancellable(delayMs, token);
                        continue;
                    }

                    long written = 0;
                    try { if (File.Exists(workPath)) written = new FileInfo(workPath).Length; } catch { written = 0; }

                    if (_item.TotalBytes > 0 && written >= _item.TotalBytes)
                    {
                        lock (_segLock)
                        {
                            seg.CurrentByte = _item.TotalBytes;
                            seg.EndByte = _item.TotalBytes - 1;
                            seg.Status = SegmentStatus.Completed;
                            seg.SpeedBps = 0;
                        }
                        return;
                    }

                    if (_item.TotalBytes <= 0 && written > 0)
                    {
                        // Streamed without a length: whatever arrived is the whole file.
                        _item.TotalBytes = written;
                        lock (_segLock)
                        {
                            seg.CurrentByte = written;
                            seg.EndByte = written - 1;
                            seg.Status = SegmentStatus.Completed;
                            seg.SpeedBps = 0;
                        }
                        return;
                    }

                    // The body ended before the expected size: retry (resuming when possible).
                    attempts++;
                    lock (_segLock)
                    {
                        seg.SpeedBps = 0;
                        seg.Status = SegmentStatus.Connecting;
                    }
                    WaitMillisCancellable(Math.Min(400 * attempts, 2000), token);
                }

                if (!token.IsCancellationRequested)
                {
                    lock (_segLock)
                    {
                        seg.Status = SegmentStatus.Error;
                        seg.SpeedBps = 0;
                    }
                    if (string.IsNullOrEmpty(_item.ErrorMessage))
                        _item.ErrorMessage = "The server stopped sending before the file was complete.";
                }
            }
            finally
            {
                ReturnBuffer(buffer);
            }
        }

        private void RunDynamicSegmentedWorkers(CancellationToken token)
        {
            List<Task> runningTasks = new List<Task>();
            object taskListLock = new object();

            using (CancellationTokenSource workerAbortCts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                _workerAbortCts = workerAbortCts;
                CancellationToken workerToken = workerAbortCts.Token;

                try
                {
                    Action<SegmentState> spawnWorker = null;
                    spawnWorker = (SegmentState seg) =>
                    {
                        int nowActive = Interlocked.Increment(ref _activeWorkers);
                        int prevPeak;
                        while (nowActive > (prevPeak = Thread.VolatileRead(ref _peakActiveWorkers)))
                            Interlocked.CompareExchange(ref _peakActiveWorkers, nowActive, prevPeak);
                        Task t = Task.Run(() =>
                        {
                            try
                            {
                                DownloadSegmentRange(seg, token, workerToken);
                                while (!workerToken.IsCancellationRequested)
                                {
                                    // A rate-limited host already made the engine shrink its connection
                                    // count: this worker lets its slot close instead of stealing more work.
                                    if (Thread.VolatileRead(ref _activeWorkers) > EffectiveConnections) break;

                                    SegmentState next = TryClaimNextPendingSegment();
                                    if (next == null) break;
                                    DownloadSegmentRange(next, token, workerToken);
                                }
                            }
                            catch (Exception ex)
                            {
                                if (!token.IsCancellationRequested && _workerFailure == null)
                                {
                                    _workerFailure = ex;
                                    try { workerAbortCts.Cancel(); } catch { }
                                }
                                throw;
                            }
                            finally
                            {
                                Interlocked.Decrement(ref _activeWorkers);
                            }
                        });
                        lock (taskListLock)
                        {
                            runningTasks.Add(t);
                        }
                    };

                    lock (_segLock)
                    {
                        foreach (SegmentState seg in _item.Segments)
                        {
                            if (seg.CurrentByte <= seg.EndByte)
                            {
                                seg.Status = "Waiting";
                            }
                            else
                            {
                                seg.Status = "Completed";
                            }
                        }
                    }

                    // Claim existing waiting segments first, then split remaining work, strictly capped
                    // at EffectiveConnections so a resumed download with dozens of saved slices does
                    // not blast all segments simultaneously.
                    while (!workerToken.IsCancellationRequested &&
                           Thread.VolatileRead(ref _activeWorkers) < EffectiveConnections)
                    {
                        SegmentState next = TryClaimNextPendingSegment();
                        if (next == null) break;
                        spawnWorker(next);
                    }

                    long lastRoundBytes = CalculateTotalDownloaded();
                    int noProgressRounds = 0;
                    while (true)
                    {
                        Task[] snapshot;
                        lock (taskListLock)
                        {
                            snapshot = runningTasks.ToArray();
                        }
                        if (snapshot.Length == 0) break;

                        try
                        {
                            while (true)
                            {
                                Task[] liveSnap;
                                lock (taskListLock)
                                {
                                    runningTasks.RemoveAll(t => t.IsCompleted);
                                    liveSnap = runningTasks.ToArray();
                                }
                                if (liveSnap.Length == 0) break;

                                int doneIdx = Task.WaitAny(liveSnap, 350);
                                if (doneIdx >= 0)
                                {
                                    Task finished = liveSnap[doneIdx];
                                    if (finished.IsFaulted && finished.Exception != null && _workerFailure == null)
                                    {
                                        AggregateException flat = finished.Exception.Flatten();
                                        _workerFailure = flat.InnerExceptions.Count > 0 ? flat.InnerExceptions[0] : (Exception)finished.Exception;
                                    }
                                    break;
                                }

                                if (_workerFailure != null || _rangeNotHonored || token.IsCancellationRequested || workerToken.IsCancellationRequested)
                                    break;

                                if (Interlocked.Exchange(ref _scaleCheckRequested, 0) == 1)
                                {
                                    int scaled = 0;
                                    while (!workerToken.IsCancellationRequested &&
                                           Thread.VolatileRead(ref _activeWorkers) < EffectiveConnections)
                                    {
                                        SegmentState extra = TryClaimNextPendingSegment();
                                        if (extra == null) break;
                                        spawnWorker(extra);
                                        scaled++;
                                    }
                                    if (scaled > 0) continue;
                                }
                            }
                        }
                        catch (AggregateException ae)
                        {
                            // Keep the real reason (429, 403, reset, ...) instead of the wrapper,
                            // and let the lifecycle decide between Completed and Error.
                            AggregateException flat = ae.Flatten();
                            if (_workerFailure == null)
                                _workerFailure = flat.InnerExceptions.Count > 0 ? flat.InnerExceptions[0] : (Exception)ae;
                        }

                        bool newer;
                        lock (taskListLock)
                        {
                            runningTasks.RemoveAll(t => t.IsCompleted);
                            newer = runningTasks.Count > 0;
                        }
                        if (newer) continue;

                        if (_workerFailure != null || _rangeNotHonored || token.IsCancellationRequested || workerToken.IsCancellationRequested) break;
                        if (AreAllSegmentsComplete()) break;

                        // Workers close their slots when the host rate-limits, which can leave ranges
                        // unfinished with nobody left to fetch them. Restart the pool at the reduced
                        // connection count, resetting the budget whenever bytes move forward.
                        long currentBytes = CalculateTotalDownloaded();
                        if (currentBytes > lastRoundBytes)
                        {
                            lastRoundBytes = currentBytes;
                            noProgressRounds = 0;
                            Interlocked.Exchange(ref _transientHandbacks, 0);
                        }
                        else
                        {
                            noProgressRounds++;
                            if (noProgressRounds >= 8) break;
                        }

                        List<SegmentState> pending = CollectPendingSegments();
                        if (pending.Count == 0) break;

                        WaitMillisCancellable(500, token);
                        if (token.IsCancellationRequested) break;

                        lock (_segLock)
                        {
                            foreach (SegmentState seg in pending)
                            {
                                if (seg.CurrentByte <= seg.EndByte && seg.Status != "Completed")
                                    seg.Status = "Waiting";
                            }
                        }

                        int spawned = 0;
                        while (!workerToken.IsCancellationRequested &&
                               spawned < EffectiveConnections &&
                               Thread.VolatileRead(ref _activeWorkers) < EffectiveConnections)
                        {
                            SegmentState next = TryClaimNextPendingSegment();
                            if (next == null) break;
                            spawnWorker(next);
                            spawned++;
                        }
                        if (spawned == 0) break;
                    }
                }
                finally
                {
                    _workerAbortCts = null;
                }
            }
        }

        private List<SegmentState> CollectPendingSegments()
        {
            List<SegmentState> pending = new List<SegmentState>();
            lock (_segLock)
            {
                foreach (SegmentState seg in _item.Segments)
                {
                    if (seg.CurrentByte <= seg.EndByte) pending.Add(seg);
                }
            }
            return pending;
        }

        private SegmentState TryClaimNextPendingSegment()
        {
            if (Thread.VolatileRead(ref _activeWorkers) > EffectiveConnections)
                return null;

            lock (_segLock)
            {
                long nowTicks = DateTime.UtcNow.Ticks;
                foreach (SegmentState s in _item.Segments)
                {
                    if (s.Status == "Waiting" && s.CurrentByte <= s.EndByte)
                    {
                        s.Status = "Connecting";
                        _segStatusTicks[s.Id] = nowTicks;
                        return s;
                    }
                }
            }
            return TrySplitLargestRemainingSegment();
        }

        private bool CanSplitSegmentForSteal(SegmentState s, long rem, long nowTicks)
        {
            if (s.Status == "Waiting")
                return rem >= MinSplitBytes * 2;

            if (s.Status != "Receiving" && s.Status != "Connecting")
                return false;

            if (rem < ActiveSplitMinRemainingBytes)
                return false;

            long statusTicks;
            double statusAgeSec = _segStatusTicks.TryGetValue(s.Id, out statusTicks)
                ? Math.Max(0.0, (nowTicks - statusTicks) / (double)TimeSpan.TicksPerSecond)
                : 0.0;

            if (s.Status == "Connecting")
                return statusAgeSec >= ConnectingSplitGraceSeconds;

            if (s.SpeedBps > 0)
                return (rem / s.SpeedBps) >= ActiveSplitMinEtaSeconds;

            return statusAgeSec >= ActiveSplitStartupGraceSeconds;
        }

        private SegmentState TrySplitLargestRemainingSegment()
        {
            int effective = Math.Max(1, EffectiveConnections);
            if (Thread.VolatileRead(ref _activeWorkers) > effective)
                return null;

            int maxSegments = Math.Min(64, Math.Max(2, effective * 2));
            lock (_segLock)
            {
                if (_item.Segments.Count >= maxSegments) return null;

                long nowTicks = DateTime.UtcNow.Ticks;
                SegmentState largest = null;
                long largestSafeCurrent = 0;
                long maxRem = 0;

                foreach (SegmentState s in _item.Segments)
                {
                    long safeCurrent = s.CurrentByte;
                    long reservedEnd;
                    if (_segReservedEnd.TryGetValue(s.Id, out reservedEnd) && reservedEnd + 1 > safeCurrent)
                        safeCurrent = reservedEnd + 1;

                    long rem = s.EndByte - safeCurrent + 1;
                    if (!CanSplitSegmentForSteal(s, rem, nowTicks))
                        continue;

                    if (rem > maxRem)
                    {
                        maxRem = rem;
                        largest = s;
                        largestSafeCurrent = safeCurrent;
                    }
                }

                if (largest == null)
                    return null;

                long mid = largestSafeCurrent + (maxRem / 2);
                if (mid <= largestSafeCurrent || mid > largest.EndByte)
                    return null;

                long oldEnd = largest.EndByte;
                largest.EndByte = mid - 1;

                SegmentState newSeg = new SegmentState
                {
                    Id = _item.Segments.Count + 1,
                    StartByte = mid,
                    CurrentByte = mid,
                    EndByte = oldEnd,
                    Status = "Connecting"
                };

                _segStatusTicks[newSeg.Id] = nowTicks;
                _item.Segments.Add(newSeg);
                _retriedOrResumed = true;
                return newSeg;
            }
        }

        private void DownloadSegmentRange(SegmentState seg, CancellationToken outerToken, CancellationToken workerToken)
        {
            int retries = 0;
            int retry403Attempts = 0;
            int progressEofResets = 0;
            const int maxRetries = 4;
            byte[] buffer = RentBuffer();

            try
            {
            while (!workerToken.IsCancellationRequested && retries <= maxRetries)
            {
                long startPos;
                long endPos;
                lock (_segLock)
                {
                    startPos = seg.CurrentByte;
                    endPos = seg.EndByte;
                    if (startPos > endPos)
                    {
                        seg.Status = "Completed";
                        seg.SpeedBps = 0;
                        return;
                    }
                    seg.Status = "Connecting";
                    _segStatusTicks[seg.Id] = DateTime.UtcNow.Ticks;
                    if (!_segFlushedByte.ContainsKey(seg.Id))
                        _segFlushedByte[seg.Id] = startPos;
                }

                try
                {
                    HttpWebRequest req;
                    using (HttpWebResponse resp = GetResponseFollowingRedirects(_item.Url, startPos, endPos, true, workerToken, out req))
                    using (Stream netStream = resp.GetResponseStream())
                    {
                        string violationReason;
                        int statusCode = (int)resp.StatusCode;
                        if (statusCode < 200 || statusCode >= 300)
                        {
                            // 429/5xx and friends are server errors, not proof that ranges are
                            // unusable: let the retry policy deal with them. Only a 2xx answer
                            // that does not carry the requested range means "no byte ranges".
                            int retryAfter = ParseRetryAfterSeconds(resp);
                            throw new HttpStatusException(
                                statusCode,
                                FormatHttpStatusFailure(statusCode, resp.StatusDescription, retryAfter),
                                retryAfter);
                        }

                        ThrowIfGofileShareHtml(resp);
                        ThrowIfGofileDownloadPage(resp);
                        ThrowIfUnexpectedHtmlResponse(resp, true);

                        long respEnd;
                        long respDeclaredLen;
                        bool etagDrifted;
                        if (!IsRangeResponseValid(resp, startPos, endPos, out respEnd, out respDeclaredLen, out violationReason, out etagDrifted))
                        {
                            if (etagDrifted)
                            {
                                throw new NotSupportedException(violationReason);
                            }

                            // The server did not deliver the range that was asked for, so its
                            // body must not be written at this offset. Stop the whole run and
                            // let ExecuteDownloadAsync redo it on a single connection.
                            AbortForRangeViolation();
                            lock (_segLock)
                            {
                                seg.Status = "Waiting";
                                seg.SpeedBps = 0;
                            }
                            return;
                        }

                        Interlocked.Increment(ref _successfulResponses);

                        long bytesReadFromResp = 0;
                        bool done = false;

                        using (FileStream fs = new FileStream(GetWorkingFilePath(), FileMode.Open, FileAccess.Write, FileShare.ReadWrite, FileStreamBufferBytes))
                        {
                            fs.Seek(startPos, SeekOrigin.Begin);
                            lock (_segLock)
                            {
                                seg.Status = "Receiving";
                                _segStatusTicks[seg.Id] = DateTime.UtcNow.Ticks;
                            }

                            if (netStream != null)
                            {
                                Stopwatch segSw = Stopwatch.StartNew();
                                long windowBytes = 0;
                                long bytesSinceFlush = 0;

                                while (!workerToken.IsCancellationRequested)
                                {
                                    int read = netStream.Read(buffer, 0, GetEffectiveReadSize(buffer.Length));
                                    if (read <= 0) break;

                                    long writeOffset = 0;
                                    int toWrite = 0;
                                    lock (_segLock)
                                    {
                                        writeOffset = seg.CurrentByte;
                                        long effectiveEnd = Math.Min(seg.EndByte, respEnd);
                                        long allowed = effectiveEnd - writeOffset + 1;
                                        if (allowed <= 0)
                                        {
                                            done = true;
                                        }
                                        else
                                        {
                                            toWrite = (int)Math.Min((long)read, allowed);
                                            _segReservedEnd[seg.Id] = writeOffset + toWrite - 1;
                                        }
                                    }

                                    if (toWrite > 0)
                                    {
                                        try
                                        {
                                            int offset = 0;
                                            long curWriteOffset = writeOffset;
                                            while (offset < toWrite && !workerToken.IsCancellationRequested)
                                            {
                                                int maxChunk = Math.Min(toWrite - offset, GetEffectiveReadSize(toWrite - offset));
                                                int slice = ThrottleBothSome(maxChunk, workerToken);
                                                if (slice <= 0 || workerToken.IsCancellationRequested) break;

                                                if (fs.Position != curWriteOffset)
                                                    fs.Seek(curWriteOffset, SeekOrigin.Begin);

                                                fs.Write(buffer, offset, slice);
                                                offset += slice;
                                                curWriteOffset += slice;
                                                bytesReadFromResp += slice;
                                                bytesSinceFlush += slice;

                                                if (bytesSinceFlush >= 2 * 1024 * 1024)
                                                {
                                                    fs.Flush();
                                                    bytesSinceFlush = 0;
                                                    lock (_segLock)
                                                    {
                                                        _segFlushedByte[seg.Id] = curWriteOffset;
                                                    }
                                                }

                                                lock (_segLock)
                                                {
                                                    seg.CurrentByte = curWriteOffset;
                                                    if (seg.CurrentByte > seg.EndByte || seg.CurrentByte > respEnd)
                                                        done = true;
                                                }

                                                TouchProgress();
                                                windowBytes += slice;
                                                if (segSw.ElapsedMilliseconds >= 400)
                                                {
                                                    double speedBps = windowBytes / segSw.Elapsed.TotalSeconds;
                                                    lock (_segLock)
                                                    {
                                                        seg.SpeedBps = speedBps;
                                                    }
                                                    windowBytes = 0;
                                                    segSw.Restart();
                                                }
                                            }
                                        }
                                        finally
                                        {
                                            lock (_segLock)
                                            {
                                                _segReservedEnd.Remove(seg.Id);
                                            }
                                        }
                                    }

                                    if (done) break;
                                }
                            }

                            fs.Flush();
                            lock (_segLock)
                            {
                                _segFlushedByte[seg.Id] = seg.CurrentByte;
                            }
                        }

                        if (done && bytesReadFromResp < respDeclaredLen)
                        {
                            // Abort the HTTP request so an unread response body never leaves
                            // stale bytes on a recycled keep-alive socket.
                            try { req.Abort(); } catch { }
                        }
                    }

                    lock (_segLock)
                    {
                        if (seg.CurrentByte > seg.EndByte)
                        {
                            seg.Status = "Completed";
                            seg.SpeedBps = 0;
                            return;
                        }
                    }

                    if (_pauseRequested || outerToken.IsCancellationRequested)
                    {
                        lock (_segLock)
                        {
                            seg.Status = "Paused";
                            seg.SpeedBps = 0;
                        }
                        return;
                    }
                    if (workerToken.IsCancellationRequested)
                    {
                        lock (_segLock)
                        {
                            seg.Status = "Waiting";
                            seg.SpeedBps = 0;
                        }
                        return;
                    }

                    long attemptAdvanced = seg.CurrentByte - startPos;
                    if (attemptAdvanced > 0 && progressEofResets < 64)
                    {
                        _retriedOrResumed = true;
                        progressEofResets++;
                        retries = 0;
                        WaitMillisCancellable(150, workerToken);
                        continue;
                    }

                    _retriedOrResumed = true;
                    retries++;
                    if (retries <= maxRetries)
                    {
                        WaitMillisCancellable(Math.Min(400 * retries, 2000), workerToken);
                    }
                }
                catch (Exception ex)
                {
                    if (_pauseRequested || outerToken.IsCancellationRequested)
                    {
                        CloseExceptionResponse(ex);
                        lock (_segLock)
                        {
                            seg.Status = "Paused";
                            seg.SpeedBps = 0;
                        }
                        return;
                    }
                    if (workerToken.IsCancellationRequested)
                    {
                        CloseExceptionResponse(ex);
                        lock (_segLock)
                        {
                            seg.Status = "Waiting";
                            seg.SpeedBps = 0;
                        }
                        return;
                    }

                    int httpStatus = HttpStatusCodeFromException(ex);
                    int rateStatus = RateLimitStatus(ex);
                    bool isTimeout = IsTimeout(ex);
                    bool retryable = IsRetryable(ex);
                    int delayMs = ComputeRetryDelayMs(ex, retries + 1);
                    string failureDesc = DescribeFailure(ex);
                    CloseExceptionResponse(ex);

                    if (rateStatus != 0 || isTimeout)
                        NoteRateLimit();

                    // A 403 triggered while several connections are open may be concurrency throttling
                    // or a WAF burst rather than a hard ACL block: throttle down, let excess workers
                    // step back so active concurrency stays within EffectiveConnections, and retry briefly.
                    if (httpStatus == 403 &&
                        (EffectiveConnections > 1 || Interlocked.CompareExchange(ref _rateLimitHits, 0, 0) > 0))
                    {
                        NoteRateLimit();
                        _lastTransientError = "Segment #" + seg.Id + ": " + failureDesc;

                        if (Thread.VolatileRead(ref _activeWorkers) > EffectiveConnections &&
                            Interlocked.Increment(ref _transientHandbacks) <= TransientHandbackBudget())
                        {
                            lock (_segLock)
                            {
                                seg.Status = "Waiting";
                                seg.SpeedBps = 0;
                            }
                            return;
                        }

                        if (retry403Attempts < 2)
                        {
                            retry403Attempts++;
                            WaitMillisCancellable(delayMs, workerToken);
                            continue;
                        }
                    }

                    if (!retryable)
                    {
                        lock (_segLock)
                        {
                            seg.Status = "Error";
                            seg.SpeedBps = 0;
                        }
                        _item.ErrorMessage = "Segment #" + seg.Id + ": " + failureDesc;
                        throw;
                    }

                    retries++;
                    _retriedOrResumed = true;
                    _lastTransientError = "Segment #" + seg.Id + ": " + failureDesc;

                    if ((rateStatus != 0 || isTimeout) &&
                        Thread.VolatileRead(ref _activeWorkers) > EffectiveConnections &&
                        Interlocked.Increment(ref _transientHandbacks) <= TransientHandbackBudget())
                    {
                        lock (_segLock)
                        {
                            seg.Status = "Waiting";
                            seg.SpeedBps = 0;
                        }
                        return;
                    }

                    if (retries > maxRetries)
                    {
                        if ((rateStatus != 0 || Interlocked.Increment(ref _transientHandbacks) <= TransientHandbackBudget()) &&
                            WithinRecoveryWindow())
                        {
                            // Hand the range back to the pool: the supervisor restarts workers at
                            // the reduced connection count instead of failing the whole download
                            // over a host that is merely refusing load or dropped one connection.
                            lock (_segLock)
                            {
                                seg.Status = "Waiting";
                                seg.SpeedBps = 0;
                            }
                            return;
                        }

                        lock (_segLock)
                        {
                            seg.Status = "Error";
                            seg.SpeedBps = 0;
                        }
                        _item.ErrorMessage = "Segment #" + seg.Id + ": " + failureDesc;
                        throw;
                    }
                    WaitMillisCancellable(delayMs, workerToken);
                }
            }

            lock (_segLock)
            {
                if (seg.CurrentByte > seg.EndByte)
                {
                    seg.Status = "Completed";
                    seg.SpeedBps = 0;
                    return;
                }
                if (_pauseRequested || outerToken.IsCancellationRequested)
                {
                    seg.Status = "Paused";
                    seg.SpeedBps = 0;
                    return;
                }
                if (workerToken.IsCancellationRequested)
                {
                    seg.Status = "Waiting";
                    seg.SpeedBps = 0;
                    return;
                }
                if (WithinRecoveryWindow() && Interlocked.Increment(ref _transientHandbacks) <= TransientHandbackBudget())
                {
                    seg.Status = "Waiting";
                    seg.SpeedBps = 0;
                    return;
                }
                seg.Status = "Error";
                seg.SpeedBps = 0;
            }
            _item.ErrorMessage = "Segment #" + seg.Id + ": Server closed the connection early before the byte range finished.";
            throw new IOException(_item.ErrorMessage);
            }
            finally
            {
                ReturnBuffer(buffer);
            }
        }

        private long CalculateTotalDownloaded()
        {
            lock (_segLock)
            {
                if (_item.Segments == null || _item.Segments.Count == 0)
                    return _item.DownloadedBytes;
                long sum = 0;
                foreach (SegmentState s in _item.Segments)
                {
                    long dl = Math.Max(0L, Math.Min(s.CurrentByte, s.EndByte + 1) - s.StartByte);
                    sum += dl;
                }
                return _item.TotalBytes > 0 ? Math.Min(_item.TotalBytes, sum) : sum;
            }
        }

        private bool HasAnyProgress()
        {
            lock (_segLock)
            {
                if (_item.Segments == null) return false;
                foreach (SegmentState s in _item.Segments)
                {
                    if (s.CurrentByte > s.StartByte) return true;
                }
                return false;
            }
        }

        private bool AreAllSegmentsComplete()
        {
            lock (_segLock)
            {
                if (_item.Segments == null || _item.Segments.Count == 0) return false;
                foreach (SegmentState s in _item.Segments)
                {
                    if (s.CurrentByte <= s.EndByte) return false;
                }
                return true;
            }
        }
    }

    public static class ServerOriginResolver
    {
        private static readonly ConcurrentDictionary<string, string> GeoCache =
            new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, byte> GeoInFlight =
            new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private static readonly Regex ServedByPopRegex =
            new Regex(@"(?:cache-[a-z0-9]+-|-)([A-Za-z]{3})\b", RegexOptions.Compiled);

        [ThreadStatic]
        private static JavaScriptSerializer _geoSerializer;

        private static readonly Dictionary<string, string> PopIataCities =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "SIN", "Singapore, SG" },
                { "CGK", "Jakarta, ID" },
                { "KUL", "Kuala Lumpur, MY" },
                { "BKK", "Bangkok, TH" },
                { "HKG", "Hong Kong, HK" },
                { "TPE", "Taipei, TW" },
                { "NRT", "Tokyo, JP" },
                { "HND", "Tokyo, JP" },
                { "KIX", "Osaka, JP" },
                { "ICN", "Seoul, KR" },
                { "SYD", "Sydney, AU" },
                { "MEL", "Melbourne, AU" },
                { "BOM", "Mumbai, IN" },
                { "DEL", "Delhi, IN" },
                { "MAA", "Chennai, IN" },
                { "DXB", "Dubai, AE" },
                { "FRA", "Frankfurt, DE" },
                { "AMS", "Amsterdam, NL" },
                { "LHR", "London, UK" },
                { "CDG", "Paris, FR" },
                { "MAD", "Madrid, ES" },
                { "MXP", "Milan, IT" },
                { "ZRH", "Zurich, CH" },
                { "ARN", "Stockholm, SE" },
                { "WAW", "Warsaw, PL" },
                { "SJC", "San Jose, US" },
                { "LAX", "Los Angeles, US" },
                { "SFO", "San Francisco, US" },
                { "SEA", "Seattle, US" },
                { "ORD", "Chicago, US" },
                { "DFW", "Dallas, US" },
                { "IAD", "Ashburn, US" },
                { "JFK", "New York, US" },
                { "EWR", "Newark, US" },
                { "MIA", "Miami, US" },
                { "ATL", "Atlanta, US" },
                { "YYZ", "Toronto, CA" },
                { "GRU", "Sao Paulo, BR" }
            };

        public static void PopulateOrigin(HttpWebResponse resp, DownloadItem item, Action onUpdated)
        {
            if (resp == null || item == null) return;
            try
            {
                Uri effectiveUri = resp.ResponseUri;
                if (effectiveUri == null && !string.IsNullOrEmpty(item.Url))
                {
                    Uri.TryCreate(item.Url, UriKind.Absolute, out effectiveUri);
                }
                string host = effectiveUri != null ? effectiveUri.Host : "";
                string popLoc = PopLocationFromHeaders(resp.Headers);
                if (!string.IsNullOrEmpty(popLoc))
                    item.ServerLocation = popLoc;

                IPAddress parsedIp;
                if (!string.IsNullOrWhiteSpace(host) && IPAddress.TryParse(host, out parsedIp))
                {
                    ApplyResolvedOrigin(host, parsedIp, popLoc, item, onUpdated, true);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(host))
                {
                    Task.Run(() =>
                    {
                        try
                        {
                            IPAddress resolved = ResolveHostIp(host);
                            ApplyResolvedOrigin(host, resolved, popLoc, item, onUpdated, false);
                        }
                        catch { }
                    });
                }
            }
            catch { }
        }

        private static void ApplyResolvedOrigin(string host, IPAddress ip, string popLoc, DownloadItem item, Action onUpdated, bool isSyncPath)
        {
            if (item == null) return;
            string ipStr = ip != null ? ip.ToString() : "";
            if (!string.IsNullOrEmpty(ipStr))
                item.ServerIp = ipStr;

            string formatted = FormatOriginLocation(host, ip, popLoc);
            if (!string.IsNullOrEmpty(formatted))
                item.ServerLocation = formatted;

            bool needGeo = false;
            if (ip != null && !IsLocalOrPrivate(ip) && !string.IsNullOrEmpty(ipStr) && string.IsNullOrEmpty(popLoc))
            {
                string cached;
                if (GeoCache.TryGetValue(ipStr, out cached))
                    item.ServerLocation = cached;
                else
                    needGeo = true;
            }

            if (!isSyncPath && onUpdated != null)
                onUpdated();

            if (needGeo)
                TriggerAsyncGeoLookup(ipStr, item, onUpdated);
        }

        public static string FormatOriginLocation(string host, IPAddress ip, string popLocation)
        {
            string ipStr = ip != null ? ip.ToString() : "";
            if (ip != null)
            {
                if (IPAddress.IsLoopback(ip))
                    return "Localhost (" + ipStr + ")";
                if (IsLocalOrPrivate(ip))
                    return "Local Network (" + ipStr + ")";
            }
            if (!string.IsNullOrEmpty(popLocation))
            {
                return !string.IsNullOrEmpty(ipStr) ? (popLocation + " (" + ipStr + ")") : popLocation;
            }
            if (!string.IsNullOrEmpty(ipStr))
            {
                string cached;
                if (GeoCache.TryGetValue(ipStr, out cached))
                    return cached;
                return !string.IsNullOrEmpty(host) && !string.Equals(host, ipStr, StringComparison.OrdinalIgnoreCase)
                    ? (host + " (" + ipStr + ")")
                    : ipStr;
            }
            return string.IsNullOrEmpty(host) ? "-" : host;
        }

        public static string PopLocationFromHeaders(WebHeaderCollection headers)
        {
            if (headers == null) return "";

            string cfRay = headers["CF-Ray"];
            if (!string.IsNullOrEmpty(cfRay))
            {
                int dash = cfRay.LastIndexOf('-');
                if (dash >= 0 && dash + 1 < cfRay.Length)
                {
                    string code = cfRay.Substring(dash + 1).Trim().ToUpperInvariant();
                    if (code.Length == 3) return FormatPopCode(code);
                }
            }

            string amzPop = headers["X-Amz-Cf-Pop"];
            if (!string.IsNullOrEmpty(amzPop) && amzPop.Trim().Length >= 3)
            {
                string code = amzPop.Trim().Substring(0, 3).ToUpperInvariant();
                if (IsAsciiLetters(code)) return FormatPopCode(code);
            }

            string servedBy = headers["X-Served-By"];
            if (!string.IsNullOrEmpty(servedBy))
            {
                Match m = ServedByPopRegex.Match(servedBy);
                if (m.Success)
                {
                    string code = m.Groups[1].Value.ToUpperInvariant();
                    return FormatPopCode(code);
                }
            }

            string flyRegion = headers["Fly-Region"];
            if (!string.IsNullOrEmpty(flyRegion) && flyRegion.Trim().Length == 3)
            {
                string code = flyRegion.Trim().ToUpperInvariant();
                if (IsAsciiLetters(code)) return FormatPopCode(code);
            }

            string edgeLoc = headers["X-Edge-Location"] ?? headers["X-Cache-Location"];
            if (!string.IsNullOrEmpty(edgeLoc))
            {
                string trimmed = edgeLoc.Trim();
                if (trimmed.Length == 3 && IsAsciiLetters(trimmed))
                    return FormatPopCode(trimmed.ToUpperInvariant());
                if (trimmed.Length > 0 && trimmed.Length <= 48)
                    return trimmed;
            }

            return "";
        }

        private static string FormatPopCode(string code)
        {
            string city;
            if (PopIataCities.TryGetValue(code, out city))
                return city;
            return "PoP " + code;
        }

        private static bool IsAsciiLetters(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (!((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z'))) return false;
            }
            return s.Length > 0;
        }

        private static IPAddress ResolveHostIp(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return null;
            IPAddress parsed;
            if (IPAddress.TryParse(host, out parsed)) return parsed;
            try
            {
                IPAddress[] addrs = Dns.GetHostAddresses(host);
                if (addrs == null || addrs.Length == 0) return null;
                for (int i = 0; i < addrs.Length; i++)
                {
                    if (addrs[i].AddressFamily == AddressFamily.InterNetwork)
                        return addrs[i];
                }
                return addrs[0];
            }
            catch
            {
                return null;
            }
        }

        public static bool IsLocalOrPrivate(IPAddress ip)
        {
            if (ip == null) return false;
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4)
            {
                if (b[0] == 10 || b[0] == 127 || b[0] == 0) return true;
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
                if (b[0] == 192 && b[1] == 168) return true;
                if (b[0] == 169 && b[1] == 254) return true;
                if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
            }
            else if (b.Length == 16)
            {
                if ((b[0] & 0xfe) == 0xfc) return true;
            }
            return false;
        }

        private static void TriggerAsyncGeoLookup(string ipStr, DownloadItem item, Action onUpdated)
        {
            if (!GeoInFlight.TryAdd(ipStr, 1)) return;
            Task.Run(() =>
            {
                try
                {
                    string geoUrl = "https://ipwho.is/" + Uri.EscapeDataString(ipStr);
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(geoUrl);
                    req.Method = "GET";
                    req.Proxy = null;
                    HostRule geoRule;
                    NetworkProxyHelper.ApplyProxyAndHostRules(req, geoUrl, NetworkProxyHelper.ActiveConfig, out geoRule);
                    req.Timeout = 1500;
                    req.ReadWriteTimeout = 1500;
                    req.ServicePoint.Expect100Continue = false;
                    req.ServicePoint.UseNagleAlgorithm = false;
                    req.UserAgent = "Hyperfetch/" + AppConstants.Version;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream stream = resp.GetResponseStream())
                    using (StreamReader reader = new StreamReader(stream))
                    {
                        string json = reader.ReadToEnd();
                        JavaScriptSerializer ser = _geoSerializer;
                        if (ser == null)
                        {
                            ser = new JavaScriptSerializer();
                            _geoSerializer = ser;
                        }
                        Dictionary<string, object> obj = ser.Deserialize<Dictionary<string, object>>(json);
                        if (obj != null)
                        {
                            object okObj;
                            bool ok = obj.TryGetValue("success", out okObj) && okObj is bool && (bool)okObj;
                            if (ok)
                            {
                                string city = obj.ContainsKey("city") && obj["city"] != null ? obj["city"].ToString().Trim() : "";
                                string cc = obj.ContainsKey("country_code") && obj["country_code"] != null ? obj["country_code"].ToString().Trim() : "";
                                string country = obj.ContainsKey("country") && obj["country"] != null ? obj["country"].ToString().Trim() : "";
                                string region = !string.IsNullOrEmpty(cc) ? cc : country;
                                string place = "";
                                if (!string.IsNullOrEmpty(city) && !string.IsNullOrEmpty(region))
                                    place = city + ", " + region;
                                else if (!string.IsNullOrEmpty(city))
                                    place = city;
                                else if (!string.IsNullOrEmpty(region))
                                    place = region;

                                if (!string.IsNullOrEmpty(place))
                                {
                                    string label = place + " (" + ipStr + ")";
                                    if (GeoCache.Count >= 512) GeoCache.Clear();
                                    GeoCache[ipStr] = label;
                                    if (item != null)
                                    {
                                        item.ServerLocation = label;
                                        if (onUpdated != null) onUpdated();
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    byte removed;
                    GeoInFlight.TryRemove(ipStr, out removed);
                }
            });
        }
    }
}
