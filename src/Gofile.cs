using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace HyperFetch
{
    /// <summary>
    /// Settings the Gofile resolver needs. Mirrors the options that matter to a share link:
    /// the proxy that reaches api.gofile.io (blocked outright by some ISPs, including the one
    /// this build was developed against), an optional account token, and the rotating website
    /// token salt.
    /// </summary>
    public class GofileOptions
    {
        /// <summary>HTTP proxy used for Gofile API calls, e.g. "http://user:pass@host:port".</summary>
        public string ProxyUrl { get; set; }

        /// <summary>True when the same proxy is also used for the file transfers themselves.</summary>
        public bool ProxyForAllRequests { get; set; }

        /// <summary>Account token to use instead of creating a guest account. A premium token
        /// also lifts the guest rate limit on content listings.</summary>
        public string AccountToken { get; set; }

        /// <summary>Salt embedded in gofile.io's wt.obf.js; the website token is rejected when
        /// it has rotated, and this is the knob that fixes it without a code change.</summary>
        public string WtSalt { get; set; }

        public string Language { get; set; }
        public string UserAgent { get; set; }

        /// <summary>Where the guest account token is cached between runs.</summary>
        public string AccountStorePath { get; set; }

        /// <summary>Clock used for the 4-hour website-token window, injectable for tests.</summary>
        public Func<DateTime> Clock { get; set; }

        public GofileOptions()
        {
            ProxyUrl = "";
            ProxyForAllRequests = false;
            AccountToken = "";
            WtSalt = Gofile.DefaultWtSalt;
            Language = Gofile.DefaultLanguage;
            UserAgent = Gofile.DefaultUserAgent;
            AccountStorePath = Path.Combine(StorageManager.BaseAppDir ?? ".", "gofile_account.json");
            Clock = delegate { return DateTime.UtcNow; };
        }

        public static GofileOptions FromConfig(AppConfig config)
        {
            GofileOptions options = new GofileOptions();
            if (config == null) return options;

            options.ProxyUrl = config.ProxyUrl ?? "";
            options.ProxyForAllRequests = config.ProxyForAllRequests;
            options.AccountToken = config.GofileToken ?? "";
            if (!string.IsNullOrWhiteSpace(config.GofileWtSalt)) options.WtSalt = config.GofileWtSalt.Trim();
            return options;
        }

        public GofileOptions Clone()
        {
            return (GofileOptions)MemberwiseClone();
        }
    }

    /// <summary>One file inside a Gofile share.</summary>
    public class GofileShareFile
    {
        public string Name { get; set; }
        public string RelativePath { get; set; }
        public long Size { get; set; }
        public string Md5 { get; set; }
        public string Mimetype { get; set; }
        public string Link { get; set; }

        /// <summary>Entry name shown in the queue, including the folder prefix a nested file lives in.</summary>
        public string DisplayName
        {
            get
            {
                return string.IsNullOrWhiteSpace(RelativePath)
                    ? Name
                    : Path.Combine(RelativePath, Name);
            }
        }
    }

    /// <summary>Everything a resolved share hands to the queue.</summary>
    public class GofileResolution
    {
        public string ContentId { get; set; }
        public string FolderName { get; set; }
        public string AccountToken { get; set; }
        public List<GofileShareFile> Files { get; set; }

        public GofileResolution()
        {
            Files = new List<GofileShareFile>();
        }
    }

    /// <summary>
    /// A Gofile reply that carries a status other than "ok". The status string is kept so the
    /// caller can explain the failure instead of printing a raw HTTP code.
    /// </summary>
    public class GofileException : Exception
    {
        public string Status { get; private set; }

        public GofileException(string status, string message)
            : base(message)
        {
            Status = status;
        }
    }

    /// <summary>
    /// Resolves a Gofile share page (https://gofile.io/d/XXXX) into direct download links.
    ///
    /// The share URL is a web page, so handing it to a download engine saves HTML. The direct
    /// link lives behind api.gofile.io, which authenticates with an account token plus an
    /// "X-Website-Token" computed in the browser as
    ///
    ///     sha256("{userAgent}::{language}::{accountToken}::{window}::{salt}"),
    ///     window = floor(unixTime / 14400)
    ///
    /// (go file's wt.obf.js). The long-published static website token is now a decoy: sending
    /// it answers "error-notPremium" however valid the account is, which is exactly how this
    /// URL failed before the resolver existed.
    ///
    /// The CDN link itself then needs the account token as a Cookie - without it the store
    /// host answers 200 with a text/html download page instead of the bytes.
    /// </summary>
    public static class Gofile
    {
        /// <summary>Gofile API root. Mutable so the test suite can point the resolver at a local
        /// fake that reproduces the account/contents/cookie handshake without the live service.</summary>
        public static string ApiBase = "https://api.gofile.io";

        /// <summary>Salt read out of the live wt.obf.js bundle. Rotating it is Gofile's change,
        /// not a bug here; AppConfig.GofileWtSalt overrides it without a rebuild.</summary>
        public const string DefaultWtSalt = "12af056dacea0b";

        public const string DefaultLanguage = "en-US";

        public const string DefaultUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        /// <summary>Website tokens rotate every four hours; a stale window is rejected.</summary>
        public const int WebsiteTokenWindowSeconds = 14400;

        private const int ApiTimeoutMs = 30000;
        private const int NestedFolderDepthLimit = 8;
        private const int MaxFilesPerShare = 5000;

        /// <summary>Options used by the running app (and by tests that drive the resolver directly).</summary>
        public static volatile GofileOptions GlobalOptions = new GofileOptions();

        /// <summary>Optional delegate registered by NetworkProxyHelper so SOCKS5 proxies work inside Gofile API calls
        /// without introducing a hard compile-time dependency from SHARED_UI_SRC on NetworkHelpers.cs.</summary>
        public static Func<string, IWebProxy> CustomProxyBuilder;

        // ------------------------------------------------------------------ URL shape

        /// <summary>
        /// True for a Gofile share page, false for the CDN links the resolver produces
        /// (store4.gofile.io/download/...) and for every other host.
        /// </summary>
        public static bool IsShareUrl(string url)
        {
            string id;
            return TryGetContentId(url, out id);
        }

        public static bool TryGetContentId(string url, out string contentId)
        {
            contentId = null;
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                return false;

            string host = uri.Host.ToLowerInvariant();
            bool isGofileHost = host == "gofile.io" || host.EndsWith(".gofile.io", StringComparison.Ordinal);
            if (!isGofileHost) return false;

            string path = uri.AbsolutePath;
            if (!path.StartsWith("/d/", StringComparison.OrdinalIgnoreCase)) return false;

            string rest = path.Substring(3);
            int slash = rest.IndexOf('/');
            if (slash >= 0) rest = rest.Substring(0, slash);
            rest = rest.Trim();
            if (rest.Length == 0) return false;

            contentId = rest;
            return true;
        }

        // ------------------------------------------------------------------ website token

        private static readonly object ProxyCacheLock = new object();
        private static string _cachedProxyUrl;
        private static IWebProxy _cachedProxy;

        private static readonly object AccountSync = new object();

        [ThreadStatic]
        private static JavaScriptSerializer _threadSerializer;

        private static JavaScriptSerializer GetSerializer()
        {
            JavaScriptSerializer ser = _threadSerializer;
            if (ser == null)
            {
                ser = new JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                _threadSerializer = ser;
            }
            return ser;
        }

        public static string ComputeWebsiteToken(string userAgent, string language, string accountToken, DateTime utcNow, string salt)
        {
            long window = UnixSeconds(utcNow) / WebsiteTokenWindowSeconds;
            string raw = string.Format(
                CultureInfo.InvariantCulture,
                "{0}::{1}::{2}::{3}::{4}",
                userAgent ?? "",
                language ?? "",
                accountToken ?? "",
                window,
                salt ?? "");

            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                return FormatUtils.ToHex(digest);
            }
        }

        private static long UnixSeconds(DateTime utc)
        {
            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (long)(utc.ToUniversalTime() - epoch).TotalSeconds;
        }

        // ------------------------------------------------------------------ proxy

        /// <summary>
        /// Attaches the configured proxy to a request. Gofile's API host is unreachable on
        /// networks that block it, while the store hosts that serve the bytes usually are not,
        /// so the default scope is the API alone.
        /// </summary>
        public static void ApplyProxy(HttpWebRequest req, GofileOptions options, string url)
        {
            if (req == null) return;
            req.Proxy = null;
            if (options == null || string.IsNullOrWhiteSpace(options.ProxyUrl)) return;

            if (!options.ProxyForAllRequests && !IsGofileApiHost(url)) return;
            if (options.ProxyForAllRequests && !IsGofileHost(url)) return;

            try
            {
                req.Proxy = GetCachedProxy(options.ProxyUrl);
            }
            catch
            {
                // A malformed proxy setting must not break a transfer that would work directly.
                req.Proxy = null;
            }
        }

        private static IWebProxy GetCachedProxy(string proxyUrl)
        {
            string trimmed = (proxyUrl ?? "").Trim();
            if ((trimmed.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase) ||
                 trimmed.StartsWith("socks5h://", StringComparison.OrdinalIgnoreCase)) &&
                CustomProxyBuilder != null)
            {
                return CustomProxyBuilder(trimmed);
            }
            lock (ProxyCacheLock)
            {
                if (string.Equals(_cachedProxyUrl, proxyUrl, StringComparison.Ordinal) && _cachedProxy != null)
                    return _cachedProxy;
            }
            IWebProxy built = BuildProxy(proxyUrl);
            lock (ProxyCacheLock)
            {
                _cachedProxyUrl = proxyUrl;
                _cachedProxy = built;
            }
            return built;
        }

        public static bool IsGofileHost(string url)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return false;
            string host = uri.Host.ToLowerInvariant();
            return host == "gofile.io" || host.EndsWith(".gofile.io", StringComparison.Ordinal);
        }

        private static bool IsGofileApiHost(string url)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return false;
            return uri.Host.Equals("api.gofile.io", StringComparison.OrdinalIgnoreCase);
        }

        public static IWebProxy BuildProxy(string proxyUrl)
        {
            string text = (proxyUrl ?? "").Trim();
            if (text.Length == 0) return null;

            if (!text.Contains("://")) text = "http://" + text;

            Uri uri;
            if (!Uri.TryCreate(text, UriKind.Absolute, out uri))
                throw new FormatException("Proxy must look like http://user:pass@host:port");

            if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("Only http:// (or socks5://) proxies are supported.");

            int port = uri.Port > 0 ? uri.Port : (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? 443 : 8080);
            WebProxy proxy = new WebProxy(uri.Scheme + "://" + uri.Host + ":" + port);
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                string[] parts = uri.UserInfo.Split(new char[] { ':' }, 2);
                string user = Uri.UnescapeDataString(parts[0]);
                string pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
                proxy.Credentials = new NetworkCredential(user, pass);
            }
            proxy.BypassProxyOnLocal = true;
            return proxy;
        }

        // ------------------------------------------------------------------ API plumbing

        private static HttpWebRequest CreateApiRequest(string url, GofileOptions options, string method)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Proxy = null;
            req.AllowAutoRedirect = true;
            req.Timeout = ApiTimeoutMs;
            req.ReadWriteTimeout = ApiTimeoutMs;
            req.UserAgent = options.UserAgent;
            req.Accept = "*/*";
            req.AutomaticDecompression = DecompressionMethods.None;
            req.ServicePoint.ConnectionLimit = 128;
            req.ServicePoint.Expect100Continue = false;
            req.ServicePoint.UseNagleAlgorithm = false;
            try
            {
                req.Headers["Origin"] = "https://gofile.io";
                req.Referer = "https://gofile.io/";
            }
            catch { }
            ApplyProxy(req, options, url);
            return req;
        }

        private static string ReadResponseBody(HttpWebResponse resp)
        {
            using (Stream stream = resp.GetResponseStream())
            {
                if (stream == null) return "";
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        private sealed class ApiReply
        {
            public int HttpStatus;
            public string Body;
            public bool TransportFailure;
            public string TransportError;
        }

        /// <summary>
        /// One API call. A non-2xx answer still carries Gofile's JSON envelope (a 401 with
        /// "error-notPremium" is the interesting case), so it is read rather than thrown away.
        /// </summary>
        private static ApiReply CallApi(string url, GofileOptions options, string method, string jsonBody, Action<HttpWebRequest> configureRequest)
        {
            ApiReply reply = new ApiReply();
            try
            {
                HttpWebRequest req = CreateApiRequest(url, options, method);
                if (configureRequest != null) configureRequest(req);
                if (jsonBody != null)
                {
                    byte[] payload = Encoding.UTF8.GetBytes(jsonBody);
                    req.ContentType = "application/json";
                    req.ContentLength = payload.Length;
                    using (Stream rs = req.GetRequestStream()) rs.Write(payload, 0, payload.Length);
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    reply.HttpStatus = (int)resp.StatusCode;
                    reply.Body = ReadResponseBody(resp);
                }
            }
            catch (WebException wex)
            {
                HttpWebResponse resp = wex.Response as HttpWebResponse;
                if (resp != null)
                {
                    using (resp)
                    {
                        reply.HttpStatus = (int)resp.StatusCode;
                        try { reply.Body = ReadResponseBody(resp); } catch { }
                    }
                }
                else
                {
                    reply.TransportFailure = true;
                    reply.TransportError = wex.Status + ": " + wex.Message;
                }
            }
            catch (Exception ex)
            {
                reply.TransportFailure = true;
                reply.TransportError = ex.Message;
            }
            return reply;
        }

        private static Dictionary<string, object> ParseEnvelope(string body, out string status)
        {
            status = null;
            if (string.IsNullOrWhiteSpace(body)) return null;
            try
            {
                object parsed = GetSerializer().DeserializeObject(body);
                Dictionary<string, object> map = parsed as Dictionary<string, object>;
                if (map == null) return null;
                if (map.ContainsKey("status")) status = Convert.ToString(map["status"], CultureInfo.InvariantCulture);
                return map;
            }
            catch
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ account

        private class GuestAccount
        {
            public string Id { get; set; }
            public string Token { get; set; }
        }

        private static GuestAccount LoadCachedAccount(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                GuestAccount account = GetSerializer().Deserialize<GuestAccount>(json);
                if (account == null || string.IsNullOrWhiteSpace(account.Token)) return null;
                return account;
            }
            catch
            {
                return null;
            }
        }

        private static void SaveCachedAccount(string path, GuestAccount account)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = GetSerializer().Serialize(account);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, json, Encoding.UTF8);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }

        /// <summary>
        /// Returns the account token to authenticate with: the configured one when set,
        /// otherwise a cached guest token, otherwise a freshly created guest account. One
        /// account is reused for every call - minting one per download is what Gofile's docs
        /// tell integrators not to do.
        /// </summary>
        public static string EnsureAccountToken(GofileOptions options)
        {
            if (options == null) throw new ArgumentNullException("options");

            if (!string.IsNullOrWhiteSpace(options.AccountToken))
                return options.AccountToken.Trim();

            lock (AccountSync)
            {
                GuestAccount cached = LoadCachedAccount(options.AccountStorePath);
                if (cached != null) return cached.Token;

                ApiReply reply = CallApi(ApiBase + "/accounts", options, "POST", "{}", null);
                if (reply.TransportFailure)
                    throw new GofileException("error-transport", DescribeTransportFailure(options, reply.TransportError));

                string status;
                Dictionary<string, object> envelope = ParseEnvelope(reply.Body, out status);
                Dictionary<string, object> data = envelope != null && envelope.ContainsKey("data")
                    ? envelope["data"] as Dictionary<string, object>
                    : null;

                if (status != "ok" || data == null || !data.ContainsKey("token"))
                {
                    if (reply.HttpStatus == 0 || reply.HttpStatus >= 500 || string.IsNullOrEmpty(reply.Body))
                    {
                        throw new GofileException("error-transport",
                            DescribeTransportFailure(options, "HTTP " + reply.HttpStatus));
                    }
                    throw new GofileException(status ?? ("http-" + reply.HttpStatus),
                        "Gofile refused to create a download account (status: " + (status ?? reply.HttpStatus.ToString(CultureInfo.InvariantCulture)) + ").");
                }

                GuestAccount account = new GuestAccount
                {
                    Id = Convert.ToString(data.ContainsKey("id") ? data["id"] : "", CultureInfo.InvariantCulture),
                    Token = Convert.ToString(data["token"], CultureInfo.InvariantCulture)
                };
                SaveCachedAccount(options.AccountStorePath, account);
                return account.Token;
            }
        }

        private static string DescribeTransportFailure(GofileOptions options, string detail)
        {
            string proxyNote = string.IsNullOrWhiteSpace(options.ProxyUrl)
                ? " No proxy is configured; many Indonesian ISPs drop api.gofile.io outright, so set one in Settings (Proxy)."
                : " Proxy in use: " + MaskProxy(options.ProxyUrl) + ".";
            return "Could not reach api.gofile.io (" + detail + ")." + proxyNote;
        }

        private static string MaskProxy(string proxyUrl)
        {
            try
            {
                string text = proxyUrl.Contains("://") ? proxyUrl : "http://" + proxyUrl;
                Uri uri = new Uri(text);
                return uri.Scheme + "://" + uri.Host + ":" + uri.Port;
            }
            catch
            {
                return "(configured)";
            }
        }

        // ------------------------------------------------------------------ contents

        public static GofileResolution Resolve(string shareUrl, GofileOptions options)
        {
            if (options == null) options = GlobalOptions;

            string contentId;
            if (!TryGetContentId(shareUrl, out contentId))
                throw new GofileException("error-url", "Not a Gofile share link (expected https://gofile.io/d/<id>).");

            string token = EnsureAccountToken(options);
            GofileResolution resolution = new GofileResolution();
            resolution.ContentId = contentId;
            resolution.AccountToken = token;

            List<GofileShareFile> files = new List<GofileShareFile>();
            Queue<KeyValuePair<string, string>> pending = new Queue<KeyValuePair<string, string>>();
            pending.Enqueue(new KeyValuePair<string, string>(contentId, ""));
            int depth = 0;

            while (pending.Count > 0 && depth <= NestedFolderDepthLimit && files.Count < MaxFilesPerShare)
            {
                int levelCount = pending.Count;
                for (int i = 0; i < levelCount; i++)
                {
                    KeyValuePair<string, string> entry = pending.Dequeue();
                    Dictionary<string, object> data = FetchContents(entry.Key, token, options, resolution);

                    if (string.IsNullOrEmpty(resolution.FolderName) && data != null && data.ContainsKey("name"))
                        resolution.FolderName = Convert.ToString(data["name"], CultureInfo.InvariantCulture);

                    CollectFiles(data, entry.Value, files, pending);
                }
                depth++;
            }

            if (files.Count == 0)
                throw new GofileException("error-empty", "That Gofile share contains no downloadable file.");

            resolution.Files = files;
            return resolution;
        }

        private static void CollectFiles(
            Dictionary<string, object> data,
            string relativePath,
            List<GofileShareFile> files,
            Queue<KeyValuePair<string, string>> pending)
        {
            if (data == null || !data.ContainsKey("children")) return;
            IDictionary<string, object> children = data["children"] as IDictionary<string, object>;
            if (children == null) return;

            foreach (KeyValuePair<string, object> child in children)
            {
                Dictionary<string, object> node = child.Value as Dictionary<string, object>;
                if (node == null) continue;

                string type = node.ContainsKey("type") ? Convert.ToString(node["type"], CultureInfo.InvariantCulture) : "";
                string name = node.ContainsKey("name") ? Convert.ToString(node["name"], CultureInfo.InvariantCulture) : "";
                string id = node.ContainsKey("id") ? Convert.ToString(node["id"], CultureInfo.InvariantCulture) : "";

                if (string.Equals(type, "file", StringComparison.OrdinalIgnoreCase))
                {
                    string link = node.ContainsKey("link") ? Convert.ToString(node["link"], CultureInfo.InvariantCulture) : null;
                    if (string.IsNullOrWhiteSpace(link)) continue;
                    if (files.Count >= MaxFilesPerShare) return;

                    files.Add(new GofileShareFile
                    {
                        Name = name,
                        RelativePath = relativePath,
                        Size = node.ContainsKey("size") ? ToInt64(node["size"]) : 0L,
                        Md5 = node.ContainsKey("md5") ? Convert.ToString(node["md5"], CultureInfo.InvariantCulture) : null,
                        Mimetype = node.ContainsKey("mimetype") ? Convert.ToString(node["mimetype"], CultureInfo.InvariantCulture) : null,
                        Link = link
                    });
                }
                else if (string.Equals(type, "folder", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(id))
                {
                    // Folders nested in the payload are walked here; a folder that arrives
                    // without its children is fetched on the next pass.
                    bool hasChildren = node.ContainsKey("children") && node["children"] is IDictionary<string, object>;
                    string childPath = string.IsNullOrEmpty(relativePath) ? name : Path.Combine(relativePath, name);
                    if (hasChildren)
                        CollectFiles(node, childPath, files, pending);
                    else
                        pending.Enqueue(new KeyValuePair<string, string>(id, childPath));
                }
            }
        }

        private static long ToInt64(object value)
        {
            if (value == null) return 0L;
            try { return Convert.ToInt64(value, CultureInfo.InvariantCulture); }
            catch { return 0L; }
        }

        private static Dictionary<string, object> FetchContents(string contentId, string token, GofileOptions options, GofileResolution resolution)
        {
            Dictionary<string, object> firstPage = FetchContentsPage(contentId, 1, ref token, options, resolution);
            if (firstPage == null) return null;

            int totalPages = 1;
            if (firstPage.ContainsKey("totalPages"))
            {
                int tp = (int)ToInt64(firstPage["totalPages"]);
                if (tp > 1) totalPages = Math.Min(tp, 5);
            }
            else if (firstPage.ContainsKey("childrenCount"))
            {
                long cc = ToInt64(firstPage["childrenCount"]);
                if (cc > 1000) totalPages = (int)Math.Min(5L, (cc + 999L) / 1000L);
            }

            if (totalPages > 1 && firstPage.ContainsKey("children") && firstPage["children"] is IDictionary<string, object>)
            {
                IDictionary<string, object> mergedChildren = (IDictionary<string, object>)firstPage["children"];
                for (int page = 2; page <= totalPages; page++)
                {
                    try
                    {
                        Dictionary<string, object> nextData = FetchContentsPage(contentId, page, ref token, options, resolution);
                        if (nextData == null || !nextData.ContainsKey("children")) break;
                        IDictionary<string, object> nextChildren = nextData["children"] as IDictionary<string, object>;
                        if (nextChildren == null || nextChildren.Count == 0) break;
                        foreach (KeyValuePair<string, object> kv in nextChildren)
                        {
                            if (!mergedChildren.ContainsKey(kv.Key))
                                mergedChildren[kv.Key] = kv.Value;
                        }
                    }
                    catch
                    {
                        break;
                    }
                }
            }

            return firstPage;
        }

        private static Dictionary<string, object> FetchContentsPage(string contentId, int page, ref string token, GofileOptions options, GofileResolution resolution)
        {
            string url = ApiBase + "/contents/" + Uri.EscapeDataString(contentId) +
                "?contentFilter=&page=" + page.ToString(CultureInfo.InvariantCulture) + "&pageSize=1000&sortField=createTime&sortDirection=-1&maxdepth=1";

            int[] rateLimitDelays = new int[] { 2000, 5000, 10000 };
            int windowOffset = 0;
            int windowRetryStage = 0;
            int rateLimitAttempt = 0;
            bool tokenRetried = false;
            string lastStatus = null;

            for (int attempt = 0; attempt < 7; attempt++)
            {
                DateTime now = options.Clock != null ? options.Clock() : DateTime.UtcNow;
                if (windowOffset != 0) now = now.AddSeconds(windowOffset * WebsiteTokenWindowSeconds);
                string currentToken = token;
                string websiteToken = ComputeWebsiteToken(options.UserAgent, options.Language, currentToken, now, options.WtSalt);

                ApiReply reply = CallApi(url, options, "GET", null, req =>
                {
                    try
                    {
                        req.Headers["Authorization"] = "Bearer " + currentToken;
                        req.Headers["X-Website-Token"] = websiteToken;
                        req.Headers["X-BL"] = options.Language;
                        req.Headers["Cookie"] = "accountToken=" + currentToken;
                    }
                    catch { }
                });

                if (reply.TransportFailure)
                {
                    if (attempt < 2)
                    {
                        Thread.Sleep(1500 * (attempt + 1));
                        continue;
                    }
                    throw new GofileException("error-transport", DescribeTransportFailure(options, reply.TransportError));
                }

                string status;
                Dictionary<string, object> envelope = ParseEnvelope(reply.Body, out status);
                lastStatus = status;

                if (status == "ok")
                {
                    Dictionary<string, object> data = envelope.ContainsKey("data")
                        ? envelope["data"] as Dictionary<string, object>
                        : null;
                    if (data == null)
                        throw new GofileException("error-format", "Gofile returned a listing this build could not read.");
                    return data;
                }

                if (status == "error-rateLimit")
                {
                    if (rateLimitAttempt < rateLimitDelays.Length)
                    {
                        Thread.Sleep(rateLimitDelays[rateLimitAttempt]);
                        rateLimitAttempt++;
                        continue;
                    }
                    throw new GofileException(status,
                        "Gofile is rate-limiting guest content requests. Wait a minute and press Resume, or put a premium account token in Settings (Gofile token).");
                }

                if (status == "error-notPremium")
                {
                    // A correct website token passes the premium gate; this answer means the
                    // token was rejected. Try the previous and next 4-hour windows first (a clock-boundary
                    // mismatch in either direction looks identical), then blame a rotated salt.
                    if (windowRetryStage == 0)
                    {
                        windowRetryStage = 1;
                        windowOffset = -1;
                        continue;
                    }
                    if (windowRetryStage == 1)
                    {
                        windowRetryStage = 2;
                        windowOffset = 1;
                        continue;
                    }
                    throw new GofileException(status,
                        "Gofile rejected the website token (error-notPremium). Its wt.obf.js salt has most likely rotated: set the new 14-character salt in Settings (Gofile wt salt).");
                }

                if (status == "error-token" || status == "error-accountId")
                {
                    // The cached guest account died (reset/expired): mint a new one and retry once.
                    if (!tokenRetried && string.IsNullOrWhiteSpace(options.AccountToken))
                    {
                        tokenRetried = true;
                        string fresh;
                        lock (AccountSync)
                        {
                            try { if (File.Exists(options.AccountStorePath)) File.Delete(options.AccountStorePath); } catch { }
                            fresh = EnsureAccountToken(options);
                        }
                        if (!string.Equals(fresh, token, StringComparison.Ordinal))
                        {
                            token = fresh;
                            windowOffset = 0;
                            windowRetryStage = 0;
                            if (resolution != null) resolution.AccountToken = fresh;
                            continue;
                        }
                    }
                    throw new GofileException(status, "Gofile rejected the account token. Clear the cached Gofile account or set a valid token in Settings.");
                }

                if (status == "error-passwordRequired")
                    throw new GofileException(status, "That Gofile share is password protected; Hyperfetch cannot open it yet.");

                if (status == "error-notFound")
                    throw new GofileException(status, "Gofile says that share no longer exists (expired or deleted).");

                if (status == "error-limits")
                    throw new GofileException(status, "Gofile quota exceeded for this account.");

                if (status == null && reply.HttpStatus >= 200 && reply.HttpStatus < 300)
                    throw new GofileException("error-format",
                        "Gofile answered HTTP " + reply.HttpStatus + " with a body this build could not read: " + Snippet(reply.Body));

                if (status == null)
                {
                    if (attempt < 2)
                    {
                        Thread.Sleep(1500 * (attempt + 1));
                        continue;
                    }
                    throw new GofileException("http-" + reply.HttpStatus,
                        "Gofile API answered HTTP " + reply.HttpStatus + " with no usable body.");
                }

                throw new GofileException(status, "Gofile refused the listing (status: " + status + ").");
            }

            throw new GofileException(lastStatus ?? "error-transport", "Gofile listing failed after several attempts" +
                (lastStatus != null ? " (status: " + lastStatus + ")" : "") + ".");
        }

        private static string Snippet(string body)
        {
            if (string.IsNullOrEmpty(body)) return "(empty)";
            StringBuilder flat = new StringBuilder(body.Length);
            for (int i = 0; i < body.Length && flat.Length < 200; i++)
            {
                char c = body[i];
                flat.Append(c == '\r' || c == '\n' || c == '\t' ? ' ' : c);
            }
            return body.Length <= 200 ? flat.ToString() : flat.ToString() + "...";
        }
        /// <summary>
        /// Parses a contents response body. Exposed so the parsing rules are testable against a
        /// recorded real response instead of only through a live call.
        /// </summary>
        public static List<GofileShareFile> ParseContentsBody(string body, out string folderName, out string status)
        {
            folderName = null;
            status = null;
            Dictionary<string, object> envelope = ParseEnvelope(body, out status);
            if (envelope == null || status != "ok") return null;

            Dictionary<string, object> data = envelope.ContainsKey("data") ? envelope["data"] as Dictionary<string, object> : null;
            if (data == null) return null;
            if (data.ContainsKey("name")) folderName = Convert.ToString(data["name"], CultureInfo.InvariantCulture);

            List<GofileShareFile> files = new List<GofileShareFile>();
            CollectFiles(data, "", files, new Queue<KeyValuePair<string, string>>());
            return files;
        }

        /// <summary>Cookie the store hosts require; without it they answer 200 with HTML.</summary>
        public static string AccountCookie(string accountToken)
        {
            return "accountToken=" + (accountToken ?? "");
        }
    }
}
