using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace HyperFetch
{
    public class ShareResolvedFile
    {
        public string Name { get; set; }
        public string DirectUrl { get; set; }
        public long Size { get; set; }
        public string Hash { get; set; }
        public string Referer { get; set; }
        public string Cookies { get; set; }
        public string UserAgent { get; set; }
        public Dictionary<string, string> Headers { get; set; }

        public ShareResolvedFile()
        {
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class ShareResolutionResult
    {
        public string ResolverName { get; set; }
        public string SourceUrl { get; set; }
        public string FolderName { get; set; }
        public List<ShareResolvedFile> Files { get; set; }

        public ShareResolutionResult()
        {
            Files = new List<ShareResolvedFile>();
        }
    }

    public interface IShareResolver
    {
        string Name { get; }
        bool CanResolve(string url);
        ShareResolutionResult Resolve(string url, AppConfig config);
    }

    public static class ShareResolverRegistry
    {
        private static readonly IShareResolver[] Resolvers = new IShareResolver[]
        {
            new GofileShareResolver(),
            new GoogleDriveResolver(),
            new PixeldrainResolver(),
            new MediaFireResolver(),
            new GitHubReleaseResolver(),
            new HuggingFaceResolver()
        };

        public static IShareResolver TryGetResolver(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            for (int i = 0; i < Resolvers.Length; i++)
            {
                try
                {
                    if (Resolvers[i].CanResolve(url)) return Resolvers[i];
                }
                catch { }
            }
            return null;
        }

        public static bool IsShareUrl(string url)
        {
            return TryGetResolver(url) != null;
        }

        public static ShareResolutionResult Resolve(string url, AppConfig config)
        {
            IShareResolver r = TryGetResolver(url);
            if (r == null) return null;
            return r.Resolve(url, config);
        }

        internal static HttpWebRequest CreateResolverRequest(string url, string method, AppConfig config)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Proxy = null;
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 10;
            req.Timeout = 20000;
            req.ReadWriteTimeout = 25000;
            req.UserAgent = Gofile.DefaultUserAgent;
            req.ServicePoint.Expect100Continue = false;
            HostRule rule;
            NetworkProxyHelper.ApplyProxyAndHostRules(req, url, config, out rule);
            return req;
        }

        internal static string ReadTextResponse(HttpWebRequest req)
        {
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }
    }

    public sealed class GofileShareResolver : IShareResolver
    {
        public string Name { get { return "Gofile"; } }

        public bool CanResolve(string url)
        {
            return Gofile.IsShareUrl(url);
        }

        public ShareResolutionResult Resolve(string url, AppConfig config)
        {
            GofileOptions baseOpts = Gofile.GlobalOptions != null ? Gofile.GlobalOptions.Clone() : new GofileOptions();
            if (config != null)
            {
                if (!string.IsNullOrWhiteSpace(config.ProxyUrl))
                    baseOpts.ProxyUrl = config.ProxyUrl.Trim();
                if (config.ProxyForAllRequests)
                    baseOpts.ProxyForAllRequests = true;
            }
            GofileResolution res = Gofile.Resolve(url, baseOpts);
            ShareResolutionResult outRes = new ShareResolutionResult
            {
                ResolverName = Name,
                SourceUrl = url,
                FolderName = res.FolderName
            };
            string cookie = Gofile.AccountCookie(res.AccountToken);
            string ua = baseOpts != null ? baseOpts.UserAgent : Gofile.DefaultUserAgent;
            foreach (GofileShareFile f in res.Files)
            {
                outRes.Files.Add(new ShareResolvedFile
                {
                    Name = f.DisplayName,
                    DirectUrl = f.Link,
                    Size = f.Size,
                    Hash = string.IsNullOrWhiteSpace(f.Md5) ? null : ("md5:" + f.Md5.Trim()),
                    Referer = "https://gofile.io/",
                    Cookies = cookie,
                    UserAgent = ua
                });
            }
            return outRes;
        }
    }

    public sealed class GoogleDriveResolver : IShareResolver
    {
        private static readonly Regex FileDRegex = new Regex(@"/file/d/([A-Za-z0-9_-]{10,})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex QueryIdRegex = new Regex(@"[?&]id=([A-Za-z0-9_-]{10,})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex InputTagRegex = new Regex(@"<input\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TitleNameRegex = new Regex("<span class=\"uc-name-size\"><a[^>]*>([^<]+)</a>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public string Name { get { return "Google Drive"; } }

        public static bool TryExtractFileId(string url, out string fileId)
        {
            fileId = null;
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return false;
            string host = (u.Host ?? "").ToLowerInvariant();
            if (host != "drive.google.com" && host != "docs.google.com") return false;

            Match m = FileDRegex.Match(u.AbsolutePath);
            if (m.Success)
            {
                fileId = m.Groups[1].Value;
                return true;
            }
            Match q = QueryIdRegex.Match(u.Query ?? "");
            if (q.Success && (u.AbsolutePath.StartsWith("/open", StringComparison.OrdinalIgnoreCase) ||
                              u.AbsolutePath.StartsWith("/uc", StringComparison.OrdinalIgnoreCase)))
            {
                fileId = q.Groups[1].Value;
                return true;
            }
            return false;
        }

        public bool CanResolve(string url)
        {
            string id;
            return TryExtractFileId(url, out id);
        }

        public ShareResolutionResult Resolve(string url, AppConfig config)
        {
            string fileId;
            if (!TryExtractFileId(url, out fileId))
                throw new InvalidOperationException("Not a valid Google Drive file URL.");

            string directUrl = "https://drive.usercontent.google.com/download?id=" + Uri.EscapeDataString(fileId) + "&export=download&confirm=t";
            string fileName = "gdrive_" + fileId;
            long detectedSize = 0;
            string cookieHeader = null;
            CookieContainer jar = new CookieContainer();

            HttpWebRequest req = null;
            try
            {
                req = ShareResolverRegistry.CreateResolverRequest(directUrl, "GET", config);
                req.CookieContainer = jar;
                req.AddRange(0, 0);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    string ct = (resp.ContentType ?? "").ToLowerInvariant();
                    string cd = resp.Headers["Content-Disposition"];
                    if (!string.IsNullOrEmpty(cd))
                    {
                        string parsed = ParseCdName(cd);
                        if (!string.IsNullOrEmpty(parsed)) fileName = parsed;
                    }
                    if (ct.Contains("text/html"))
                    {
                        using (Stream s = resp.GetResponseStream())
                        using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                        {
                            string html = sr.ReadToEnd();
                            Match tm = TitleNameRegex.Match(html);
                            if (tm.Success) fileName = WebUtility.HtmlDecode(tm.Groups[1].Value.Trim());
                            string confirmVal = ExtractInputValue(html, "confirm");
                            string uuidVal = ExtractInputValue(html, "uuid");
                            if (!string.IsNullOrEmpty(confirmVal))
                            {
                                directUrl = "https://drive.usercontent.google.com/download?id=" + Uri.EscapeDataString(fileId) +
                                    "&export=download&confirm=" + Uri.EscapeDataString(confirmVal);
                                if (!string.IsNullOrEmpty(uuidVal))
                                    directUrl += "&uuid=" + Uri.EscapeDataString(uuidVal);
                            }
                        }
                    }
                    else
                    {
                        if (resp.ResponseUri != null)
                            directUrl = resp.ResponseUri.AbsoluteUri;
                        long rs, re, rt;
                        if (DownloadRunner.TryParseContentRange(resp.Headers["Content-Range"], out rs, out re, out rt) && rt > 0)
                            detectedSize = rt;
                        else if (resp.StatusCode == HttpStatusCode.OK && resp.ContentLength > 0)
                            detectedSize = resp.ContentLength;

                        // Abort before Close() so a 200 OK binary stream is never drained in full during resolve.
                        if (resp.StatusCode == HttpStatusCode.OK)
                        {
                            try { req.Abort(); } catch { }
                        }
                    }
                    try
                    {
                        cookieHeader = jar.GetCookieHeader(new Uri(directUrl));
                    }
                    catch { }
                }
            }
            catch (WebException wex)
            {
                HttpWebResponse errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    int code = (int)errResp.StatusCode;
                    string desc = errResp.StatusDescription ?? "";
                    try { errResp.Close(); } catch { }
                    if (code == 401 || code == 403 || code == 404 || code == 410)
                    {
                        throw new InvalidOperationException(
                            "Google Drive returned HTTP " + code +
                            (string.IsNullOrEmpty(desc) ? "" : (" (" + desc + ")")) +
                            ". Make sure the file exists and link sharing is public.");
                    }
                }
            }

            ShareResolutionResult res = new ShareResolutionResult
            {
                ResolverName = Name,
                SourceUrl = url
            };
            res.Files.Add(new ShareResolvedFile
            {
                Name = FormatUtils.SanitizeFileName(fileName),
                DirectUrl = directUrl,
                Size = detectedSize,
                Cookies = string.IsNullOrWhiteSpace(cookieHeader) ? null : cookieHeader,
                Referer = "https://drive.google.com/"
            });
            return res;
        }

        private static string ExtractInputValue(string html, string targetName)
        {
            if (string.IsNullOrEmpty(html) || string.IsNullOrEmpty(targetName)) return null;
            MatchCollection matches = InputTagRegex.Matches(html);
            for (int i = 0; i < matches.Count; i++)
            {
                string tag = matches[i].Value;
                Match nm = Regex.Match(tag, @"\bname\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                if (!nm.Success || !string.Equals(nm.Groups[1].Value, targetName, StringComparison.OrdinalIgnoreCase))
                    continue;
                Match vm = Regex.Match(tag, @"\bvalue\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase);
                if (vm.Success) return WebUtility.HtmlDecode(vm.Groups[1].Value);
            }
            return null;
        }

        private static string ParseCdName(string cd)
        {
            if (string.IsNullOrWhiteSpace(cd)) return null;
            Match mStar = Regex.Match(cd, @"filename\*\s*=\s*UTF-8''([^;\r\n]+)", RegexOptions.IgnoreCase);
            if (mStar.Success)
            {
                string raw = mStar.Groups[1].Value.Trim().Trim('"');
                try { return Uri.UnescapeDataString(raw); }
                catch { return raw; }
            }
            Match m = Regex.Match(cd, @"filename\s*=\s*""?([^"";\r\n]+)", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            string plain = m.Groups[1].Value.Trim();
            try { return Uri.UnescapeDataString(plain); }
            catch { return plain; }
        }
    }

    public sealed class PixeldrainResolver : IShareResolver
    {
        public static string PixeldrainApiBase = "https://pixeldrain.com";

        public string Name { get { return "Pixeldrain"; } }

        public static bool TryExtractKindAndId(string url, out bool isList, out string id)
        {
            isList = false;
            id = null;
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return false;
            string host = (u.Host ?? "").ToLowerInvariant();
            if (host != "pixeldrain.com" && host != "www.pixeldrain.com") return false;
            string[] segs = u.AbsolutePath.Trim('/').Split('/');
            if (segs.Length >= 2 && (segs[0] == "u" || segs[0] == "l") && !string.IsNullOrEmpty(segs[1]))
            {
                isList = (segs[0] == "l");
                id = segs[1];
                return true;
            }
            return false;
        }

        public bool CanResolve(string url)
        {
            bool isList;
            string id;
            return TryExtractKindAndId(url, out isList, out id);
        }

        public ShareResolutionResult Resolve(string url, AppConfig config)
        {
            bool isList;
            string id;
            if (!TryExtractKindAndId(url, out isList, out id))
                throw new InvalidOperationException("Invalid Pixeldrain URL.");

            string apiRoot = (PixeldrainApiBase ?? "https://pixeldrain.com").TrimEnd('/');
            JavaScriptSerializer ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            ShareResolutionResult res = new ShareResolutionResult
            {
                ResolverName = Name,
                SourceUrl = url
            };

            if (!isList)
            {
                string infoJson = ShareResolverRegistry.ReadTextResponse(
                    ShareResolverRegistry.CreateResolverRequest(apiRoot + "/api/file/" + Uri.EscapeDataString(id) + "/info", "GET", config));
                Dictionary<string, object> obj = ser.Deserialize<Dictionary<string, object>>(infoJson);
                if (obj == null) throw new InvalidOperationException("Empty Pixeldrain metadata.");
                string name = GetStr(obj, "name") ?? (id + ".bin");
                long size = GetLong(obj, "size");
                string sha256 = GetStr(obj, "hash_sha256");
                res.Files.Add(new ShareResolvedFile
                {
                    Name = name,
                    Size = size,
                    Hash = string.IsNullOrWhiteSpace(sha256) ? null : ("sha256:" + sha256.Trim()),
                    DirectUrl = apiRoot + "/api/file/" + Uri.EscapeDataString(id) + "?download",
                    Referer = url
                });
                return res;
            }

            string listJson = ShareResolverRegistry.ReadTextResponse(
                ShareResolverRegistry.CreateResolverRequest(apiRoot + "/api/list/" + Uri.EscapeDataString(id), "GET", config));
            Dictionary<string, object> lobj = ser.Deserialize<Dictionary<string, object>>(listJson);
            if (lobj == null) throw new InvalidOperationException("Empty Pixeldrain album.");
            res.FolderName = GetStr(lobj, "title");
            object filesObj;
            if (lobj.TryGetValue("files", out filesObj))
            {
                System.Collections.ArrayList arr = filesObj as System.Collections.ArrayList;
                if (arr != null)
                {
                    foreach (object elem in arr)
                    {
                        Dictionary<string, object> f = elem as Dictionary<string, object>;
                        if (f == null) continue;
                        string fid = GetStr(f, "id");
                        if (string.IsNullOrEmpty(fid)) continue;
                        string sha256 = GetStr(f, "hash_sha256");
                        res.Files.Add(new ShareResolvedFile
                        {
                            Name = GetStr(f, "name") ?? (fid + ".bin"),
                            Size = GetLong(f, "size"),
                            Hash = string.IsNullOrWhiteSpace(sha256) ? null : ("sha256:" + sha256.Trim()),
                            DirectUrl = apiRoot + "/api/file/" + Uri.EscapeDataString(fid) + "?download",
                            Referer = url
                        });
                    }
                }
            }
            if (res.Files.Count == 0)
                throw new InvalidOperationException("Pixeldrain album contains no downloadable files.");
            return res;
        }

        private static string GetStr(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : null;
        }

        private static long GetLong(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                long r;
                if (long.TryParse(v.ToString(), out r)) return r;
            }
            return 0;
        }
    }

    public sealed class MediaFireResolver : IShareResolver
    {
        private static readonly Regex DirectLinkRegex = new Regex(
            @"href=""(https?://download[0-9]*\.mediafire\.com/[^""]+)""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DownloadBtnRegex = new Regex(
            @"aria-label=""Download file""[^>]*href=""([^""]+)""|id=""downloadButton""[^>]*href=""([^""]+)""|href=""([^""]+)""[^>]*id=""downloadButton""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ScrambledUrlRegex = new Regex(
            @"data-scrambled-url=""([A-Za-z0-9+/=]+)""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public string Name { get { return "MediaFire"; } }

        public bool CanResolve(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return false;
            string host = (u.Host ?? "").ToLowerInvariant();
            return (host == "mediafire.com" || host == "www.mediafire.com") &&
                   (u.AbsolutePath.StartsWith("/file/", StringComparison.OrdinalIgnoreCase) ||
                    u.AbsolutePath.StartsWith("/file_premium/", StringComparison.OrdinalIgnoreCase));
        }

        public ShareResolutionResult Resolve(string url, AppConfig config)
        {
            string html = ShareResolverRegistry.ReadTextResponse(
                ShareResolverRegistry.CreateResolverRequest(url, "GET", config));
            string direct = null;
            Match m1 = DownloadBtnRegex.Match(html);
            if (m1.Success)
            {
                for (int g = 1; g < m1.Groups.Count; g++)
                {
                    if (m1.Groups[g].Success && m1.Groups[g].Value.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        direct = WebUtility.HtmlDecode(m1.Groups[g].Value);
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(direct))
            {
                Match ms = ScrambledUrlRegex.Match(html);
                if (ms.Success)
                {
                    try
                    {
                        string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(ms.Groups[1].Value));
                        if (decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        {
                            direct = decoded.Trim();
                        }
                    }
                    catch { }
                }
            }
            if (string.IsNullOrEmpty(direct))
            {
                Match m2 = DirectLinkRegex.Match(html);
                if (m2.Success) direct = WebUtility.HtmlDecode(m2.Groups[1].Value);
            }
            if (string.IsNullOrEmpty(direct))
                throw new InvalidOperationException("Could not find direct download link on MediaFire page.");

            Uri du = new Uri(direct);
            string rawFile = Path.GetFileName(du.LocalPath);
            try { rawFile = Uri.UnescapeDataString(rawFile); } catch { }
            string name = FormatUtils.SanitizeFileName(rawFile);
            ShareResolutionResult res = new ShareResolutionResult { ResolverName = Name, SourceUrl = url };
            res.Files.Add(new ShareResolvedFile { Name = name, DirectUrl = direct, Referer = url });
            return res;
        }
    }

    public sealed class GitHubReleaseResolver : IShareResolver
    {
        public static string GitHubApiBase = "https://api.github.com";
        private static readonly Regex ReleaseRegex = new Regex(
            @"^/([^/]+)/([^/]+)/releases(?:/(latest|tag/(.+?)))?/?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public string Name { get { return "GitHub Releases"; } }

        public bool CanResolve(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return false;
            string host = (u.Host ?? "").ToLowerInvariant();
            if (host != "github.com" && host != "www.github.com") return false;
            return ReleaseRegex.IsMatch(u.AbsolutePath);
        }

        private static string ReescapeSegment(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try { return Uri.EscapeDataString(Uri.UnescapeDataString(s)); }
            catch { return Uri.EscapeDataString(s); }
        }

        public ShareResolutionResult Resolve(string url, AppConfig config)
        {
            Uri u = new Uri(url.Trim());
            Match m = ReleaseRegex.Match(u.AbsolutePath);
            if (!m.Success) throw new InvalidOperationException("Invalid GitHub release URL.");
            string owner = m.Groups[1].Value;
            string repo = m.Groups[2].Value;
            string tag = m.Groups[4].Success ? m.Groups[4].Value : null;

            string apiRoot = (GitHubApiBase ?? "https://api.github.com").TrimEnd('/');
            string escapedTag = null;
            if (!string.IsNullOrEmpty(tag))
            {
                string[] tagParts = tag.Split('/');
                for (int i = 0; i < tagParts.Length; i++)
                    tagParts[i] = ReescapeSegment(tagParts[i]);
                escapedTag = string.Join("/", tagParts);
            }
            string apiUrl = string.IsNullOrEmpty(escapedTag)
                ? string.Format("{0}/repos/{1}/{2}/releases/latest", apiRoot, ReescapeSegment(owner), ReescapeSegment(repo))
                : string.Format("{0}/repos/{1}/{2}/releases/tags/{3}", apiRoot, ReescapeSegment(owner), ReescapeSegment(repo), escapedTag);

            HttpWebRequest req = ShareResolverRegistry.CreateResolverRequest(apiUrl, "GET", config);
            req.Accept = "application/vnd.github+json";
            string json = ShareResolverRegistry.ReadTextResponse(req);

            JavaScriptSerializer ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            Dictionary<string, object> rel = ser.Deserialize<Dictionary<string, object>>(json);
            if (rel == null) throw new InvalidOperationException("Empty GitHub release response.");

            string tagName = rel.ContainsKey("tag_name") && rel["tag_name"] != null ? rel["tag_name"].ToString() : "release";
            ShareResolutionResult res = new ShareResolutionResult
            {
                ResolverName = Name,
                SourceUrl = url,
                FolderName = repo + "-" + tagName
            };

            object assetsObj;
            if (rel.TryGetValue("assets", out assetsObj))
            {
                System.Collections.ArrayList arr = assetsObj as System.Collections.ArrayList;
                if (arr != null)
                {
                    foreach (object elem in arr)
                    {
                        Dictionary<string, object> a = elem as Dictionary<string, object>;
                        if (a == null) continue;
                        object urlObj, nameObj, sizeObj, digestObj;
                        string dlUrl = a.TryGetValue("browser_download_url", out urlObj) && urlObj != null ? urlObj.ToString() : null;
                        if (string.IsNullOrEmpty(dlUrl)) continue;
                        string name = a.TryGetValue("name", out nameObj) && nameObj != null ? nameObj.ToString() : "asset.bin";
                        long size = 0;
                        if (a.TryGetValue("size", out sizeObj) && sizeObj != null) long.TryParse(sizeObj.ToString(), out size);
                        string digest = a.TryGetValue("digest", out digestObj) && digestObj != null ? digestObj.ToString() : null;
                        string normalizedDigest = null;
                        if (!string.IsNullOrWhiteSpace(digest))
                        {
                            HashExpectation parsedHash = HashExpectation.Parse(digest, "server");
                            if (parsedHash != null) normalizedDigest = parsedHash.ToStorageString();
                        }
                        res.Files.Add(new ShareResolvedFile
                        {
                            Name = name,
                            DirectUrl = dlUrl,
                            Size = size,
                            Hash = normalizedDigest,
                            Referer = url
                        });
                    }
                }
            }
            if (res.Files.Count == 0)
                throw new InvalidOperationException("No downloadable release assets found.");
            return res;
        }
    }

    public sealed class HuggingFaceResolver : IShareResolver
    {
        private static readonly Regex BlobRegex = new Regex(
            @"^/((?:datasets/|spaces/)?[^/]+/[^/]+)/blob/([^/]+)/(.+)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public string Name { get { return "Hugging Face"; } }

        public bool CanResolve(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return false;
            string host = (u.Host ?? "").ToLowerInvariant();
            return (host == "huggingface.co" || host == "www.huggingface.co") && BlobRegex.IsMatch(u.AbsolutePath);
        }

        public ShareResolutionResult Resolve(string url, AppConfig config)
        {
            Uri u = new Uri(url.Trim());
            Match m = BlobRegex.Match(u.AbsolutePath);
            if (!m.Success) throw new InvalidOperationException("Invalid Hugging Face file URL.");
            string resolveUrl = u.Scheme + "://" + u.Host + "/" + m.Groups[1].Value + "/resolve/" + m.Groups[2].Value + "/" + m.Groups[3].Value;
            string rawTail = Path.GetFileName(m.Groups[3].Value);
            try { rawTail = Uri.UnescapeDataString(rawTail); } catch { }
            string fileName = FormatUtils.SanitizeFileName(rawTail);
            string sha256 = null;
            long size = 0;

            try
            {
                HttpWebRequest req = ShareResolverRegistry.CreateResolverRequest(resolveUrl, "HEAD", config);
                req.AllowAutoRedirect = false;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    long linkedSize;
                    if (!string.IsNullOrEmpty(resp.Headers["X-Linked-Size"]) &&
                        long.TryParse(resp.Headers["X-Linked-Size"].Trim(), out linkedSize) &&
                        linkedSize > 0)
                    {
                        size = linkedSize;
                    }
                    else if (resp.ContentLength > 0)
                    {
                        size = resp.ContentLength;
                    }

                    string linked = resp.Headers["X-Linked-Etag"] ?? resp.Headers["ETag"];
                    if (!string.IsNullOrEmpty(linked))
                    {
                        string clean = linked.Trim();
                        if (!clean.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
                        {
                            clean = clean.Trim('"');
                            if (clean.Length == 64 && Regex.IsMatch(clean, "^[0-9a-fA-F]{64}$"))
                                sha256 = "sha256:" + clean.ToLowerInvariant();
                        }
                    }
                }
            }
            catch { }

            ShareResolutionResult res = new ShareResolutionResult { ResolverName = Name, SourceUrl = url };
            res.Files.Add(new ShareResolvedFile
            {
                Name = fileName,
                DirectUrl = resolveUrl,
                Size = size,
                Hash = sha256,
                Referer = url
            });
            return res;
        }
    }

    public sealed class HlsSegmentInfo
    {
        public string Url { get; set; }
        public string KeyUrl { get; set; }
        public byte[] Iv { get; set; }
        public long Sequence { get; set; }
    }

    public static class HlsPlaylistParser
    {
        public static bool IsHlsUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return false;
            return u.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
        }

        public static string PickHighestBandwidthVariant(string playlistText, Uri baseUri)
        {
            if (string.IsNullOrEmpty(playlistText)) return null;
            string[] lines = playlistText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            long bestBw = -1;
            string bestUrl = null;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (!line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase)) continue;
                long bw = 0;
                Match bm = Regex.Match(line, @"(?:^|[:,])\s*BANDWIDTH=(\d+)", RegexOptions.IgnoreCase);
                if (bm.Success) long.TryParse(bm.Groups[1].Value, out bw);
                for (int j = i + 1; j < lines.Length; j++)
                {
                    string next = lines[j].Trim();
                    if (next.Length == 0 || next.StartsWith("#", StringComparison.Ordinal)) continue;
                    if (bw >= bestBw)
                    {
                        bestBw = bw;
                        bestUrl = new Uri(baseUri, next).AbsoluteUri;
                    }
                    break;
                }
            }
            return bestUrl;
        }

        public static List<HlsSegmentInfo> ParseMediaPlaylist(string playlistText, Uri baseUri)
        {
            List<HlsSegmentInfo> segs = new List<HlsSegmentInfo>();
            if (string.IsNullOrEmpty(playlistText)) return segs;
            string[] lines = playlistText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            long seq = 0;
            string currentKeyUrl = null;
            byte[] currentExplicitIv = null;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.OrdinalIgnoreCase))
                {
                    long.TryParse(line.Substring(22).Trim(), out seq);
                    continue;
                }
                if (line.StartsWith("#EXT-X-KEY:", StringComparison.OrdinalIgnoreCase))
                {
                    Match mm = Regex.Match(line, @"METHOD=([^,\s""]+)", RegexOptions.IgnoreCase);
                    string method = mm.Success ? mm.Groups[1].Value.Trim().ToUpperInvariant() : "NONE";
                    Match kfm = Regex.Match(line, @"KEYFORMAT=""([^""]+)""", RegexOptions.IgnoreCase);
                    if (kfm.Success && !string.Equals(kfm.Groups[1].Value.Trim(), "identity", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new NotSupportedException("DRM-protected HLS stream (" + kfm.Groups[1].Value + ") cannot be decrypted.");
                    }
                    if (method == "NONE")
                    {
                        currentKeyUrl = null;
                        currentExplicitIv = null;
                    }
                    else if (method == "AES-128")
                    {
                        Match um = Regex.Match(line, @"URI=""([^""]+)""", RegexOptions.IgnoreCase);
                        if (um.Success) currentKeyUrl = new Uri(baseUri, um.Groups[1].Value).AbsoluteUri;
                        Match ivm = Regex.Match(line, @"IV=0x([0-9a-fA-F]{1,32})", RegexOptions.IgnoreCase);
                        currentExplicitIv = ivm.Success ? HexToBytes(ivm.Groups[1].Value.PadLeft(32, '0')) : null;
                    }
                    else
                    {
                        throw new NotSupportedException("Unsupported HLS encryption method '" + method + "' (only NONE and AES-128 are supported).");
                    }
                    continue;
                }
                if (line.StartsWith("#EXT-X-MAP:", StringComparison.OrdinalIgnoreCase))
                {
                    Match um = Regex.Match(line, @"URI=""([^""]+)""");
                    if (um.Success)
                    {
                        segs.Add(new HlsSegmentInfo
                        {
                            Url = new Uri(baseUri, um.Groups[1].Value).AbsoluteUri,
                            KeyUrl = currentKeyUrl,
                            Iv = currentExplicitIv ?? BuildSequenceIv(seq),
                            Sequence = seq
                        });
                    }
                    continue;
                }
                if (line.StartsWith("#", StringComparison.Ordinal)) continue;

                segs.Add(new HlsSegmentInfo
                {
                    Url = new Uri(baseUri, line).AbsoluteUri,
                    KeyUrl = currentKeyUrl,
                    Iv = currentExplicitIv ?? BuildSequenceIv(seq),
                    Sequence = seq
                });
                seq++;
            }
            return segs;
        }

        private static byte[] BuildSequenceIv(long seq)
        {
            byte[] iv = new byte[16];
            byte[] b = BitConverter.GetBytes(seq);
            if (BitConverter.IsLittleEndian) Array.Reverse(b);
            Buffer.BlockCopy(b, 0, iv, 8, 8);
            return iv;
        }

        private static byte[] HexToBytes(string hex)
        {
            byte[] raw = new byte[16];
            for (int i = 0; i < 16; i++)
                raw[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return raw;
        }
    }

    public static class HlsDownloader
    {
        public static bool Download(
            DownloadItem item,
            string workPath,
            PerItemSpeedLimiter itemLimiter,
            CancellationToken token,
            Action<DownloadItem> onUpdated)
        {
            item.IsHlsStream = true;
            item.Status = DownloadStatus.Connecting;
            if (onUpdated != null) onUpdated(item);

            if (token.IsCancellationRequested) return false;

            Uri playlistUri = new Uri(item.Url);
            string playlistBody = FetchText(item, playlistUri.AbsoluteUri, token);
            string variant = HlsPlaylistParser.PickHighestBandwidthVariant(playlistBody, playlistUri);
            if (!string.IsNullOrEmpty(variant))
            {
                playlistUri = new Uri(variant);
                playlistBody = FetchText(item, playlistUri.AbsoluteUri, token);
            }

            List<HlsSegmentInfo> segments = HlsPlaylistParser.ParseMediaPlaylist(playlistBody, playlistUri);
            if (segments.Count == 0)
                throw new InvalidDataException("HLS playlist contained no media segments.");

            Dictionary<string, byte[]> keyCache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            item.SupportsRange = false;
            item.Status = DownloadStatus.Downloading;

            int resumeCount = 0;
            long writtenTotal = 0;
            long existingDiskLen = File.Exists(workPath) ? new FileInfo(workPath).Length : 0;

            lock (item.SyncRoot)
            {
                if (item.Segments != null && item.Segments.Count == segments.Count && File.Exists(workPath))
                {
                    long expectedOffset = 0;
                    for (int i = 0; i < item.Segments.Count; i++)
                    {
                        SegmentState st = item.Segments[i];
                        if (st != null &&
                            st.Status == SegmentStatus.Completed &&
                            st.StartByte == expectedOffset &&
                            st.CurrentByte >= st.StartByte &&
                            st.CurrentByte <= existingDiskLen)
                        {
                            expectedOffset = st.CurrentByte;
                            resumeCount++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    writtenTotal = expectedOffset;
                    for (int j = resumeCount; j < item.Segments.Count; j++)
                    {
                        if (item.Segments[j] != null)
                        {
                            item.Segments[j].Status = SegmentStatus.Waiting;
                            item.Segments[j].SpeedBps = 0;
                        }
                    }
                }
                else
                {
                    item.Segments = new List<SegmentState>(segments.Count);
                    for (int i = 0; i < segments.Count; i++)
                    {
                        item.Segments.Add(new SegmentState
                        {
                            Id = i + 1,
                            StartByte = 0,
                            CurrentByte = 0,
                            EndByte = 0,
                            Status = SegmentStatus.Waiting
                        });
                    }
                    writtenTotal = 0;
                }
            }

            string dir = Path.GetDirectoryName(workPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            item.DownloadedBytes = writtenTotal;
            Stopwatch speedSw = Stopwatch.StartNew();
            Stopwatch metaSw = Stopwatch.StartNew();
            long speedWindowBytes = 0;

            try
            {
                using (FileStream fs = new FileStream(workPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite, 131072))
                {
                    // Truncate any partial bytes from an interrupted segment before resuming sequential writes.
                    fs.SetLength(writtenTotal);
                    fs.Seek(writtenTotal, SeekOrigin.Begin);

                    for (int i = resumeCount; i < segments.Count; i++)
                    {
                        if (token.IsCancellationRequested)
                        {
                            fs.Flush(true);
                            StorageManager.SaveItemMeta(item);
                            return false;
                        }

                        HlsSegmentInfo seg = segments[i];
                        SegmentState st;
                        lock (item.SyncRoot)
                        {
                            st = item.Segments[i];
                            st.Status = SegmentStatus.Receiving;
                        }

                        byte[] rawSeg = FetchBytes(item, seg.Url, itemLimiter, token);
                        if (!string.IsNullOrEmpty(seg.KeyUrl))
                        {
                            byte[] keyBytes;
                            if (!keyCache.TryGetValue(seg.KeyUrl, out keyBytes))
                            {
                                keyBytes = FetchBytes(item, seg.KeyUrl, itemLimiter, token);
                                if (keyBytes == null || keyBytes.Length != 16)
                                    throw new InvalidDataException("HLS AES-128 key must be 16 bytes.");
                                keyCache[seg.KeyUrl] = keyBytes;
                            }
                            rawSeg = DecryptAes128(rawSeg, keyBytes, seg.Iv);
                        }

                        long segStartOffset = writtenTotal;
                        int offset = 0;
                        while (offset < rawSeg.Length)
                        {
                            if (token.IsCancellationRequested)
                            {
                                lock (item.SyncRoot)
                                {
                                    st.Status = SegmentStatus.Paused;
                                    st.SpeedBps = 0;
                                }
                                fs.SetLength(segStartOffset);
                                fs.Flush(true);
                                item.DownloadedBytes = segStartOffset;
                                item.SpeedBps = 0;
                                StorageManager.SaveItemMeta(item);
                                return false;
                            }

                            int chunk = Math.Min(65536, rawSeg.Length - offset);
                            fs.Write(rawSeg, offset, chunk);
                            offset += chunk;
                            writtenTotal += chunk;
                            speedWindowBytes += chunk;
                        }

                        lock (item.SyncRoot)
                        {
                            st.StartByte = segStartOffset;
                            st.EndByte = writtenTotal > segStartOffset ? (writtenTotal - 1) : segStartOffset;
                            st.CurrentByte = writtenTotal;
                            st.Status = SegmentStatus.Completed;
                            st.SpeedBps = 0;
                        }
                        item.DownloadedBytes = writtenTotal;
                        long avgSeg = writtenTotal / Math.Max(1, i + 1);
                        item.TotalBytes = Math.Max(writtenTotal, avgSeg * segments.Count);

                        if (metaSw.ElapsedMilliseconds >= 3000)
                        {
                            fs.Flush();
                            StorageManager.SaveItemMeta(item);
                            metaSw.Restart();
                        }

                        if (speedSw.ElapsedMilliseconds >= 400)
                        {
                            double bps = speedWindowBytes / Math.Max(0.05, speedSw.Elapsed.TotalSeconds);
                            item.SpeedBps = bps;
                            speedWindowBytes = 0;
                            speedSw.Restart();
                        }
                        if (onUpdated != null) onUpdated(item);
                    }
                    fs.Flush(true);
                }
            }
            catch (OperationCanceledException)
            {
                item.SpeedBps = 0;
                StorageManager.SaveItemMeta(item);
                return false;
            }
            catch (WebException)
            {
                if (token.IsCancellationRequested)
                {
                    item.SpeedBps = 0;
                    StorageManager.SaveItemMeta(item);
                    return false;
                }
                throw;
            }

            item.TotalBytes = writtenTotal;
            item.DownloadedBytes = writtenTotal;
            item.SpeedBps = 0;
            return true;
        }

        private static HttpWebRequest CreateHlsRequest(DownloadItem item, string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.AllowAutoRedirect = true;
            req.Timeout = 20000;
            req.ReadWriteTimeout = 25000;
            req.UserAgent = Gofile.DefaultUserAgent;
            req.ServicePoint.Expect100Continue = false;
            req.ServicePoint.UseNagleAlgorithm = false;

            HostRule hr;
            NetworkProxyHelper.ApplyProxyAndHostRules(req, url, NetworkProxyHelper.ActiveConfig, out hr);

            Dictionary<string, string> headersSnap = null;
            if (item != null)
            {
                lock (item.SyncRoot)
                {
                    if (item.Headers != null && item.Headers.Count > 0)
                        headersSnap = new Dictionary<string, string>(item.Headers, StringComparer.OrdinalIgnoreCase);
                }
            }

            if (headersSnap != null)
            {
                foreach (KeyValuePair<string, string> kv in headersSnap)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value)) continue;
                    string k = kv.Key.Trim();
                    string v = kv.Value.Trim();
                    if (k.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) req.UserAgent = v;
                    else if (k.Equals("Referer", StringComparison.OrdinalIgnoreCase)) req.Referer = v;
                    else if (k.Equals("Accept", StringComparison.OrdinalIgnoreCase)) req.Accept = v;
                    else if (k.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ||
                             k.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                        req.Headers[k] = v;
                    else if (!WebHeaderCollection.IsRestricted(k) &&
                             !k.Equals("Host", StringComparison.OrdinalIgnoreCase) &&
                             !k.Equals("Connection", StringComparison.OrdinalIgnoreCase) &&
                             !k.Equals("Range", StringComparison.OrdinalIgnoreCase) &&
                             !k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        try { req.Headers[k] = v; } catch { }
                    }
                }
            }
            return req;
        }

        private static string FetchText(DownloadItem item, string url, CancellationToken token)
        {
            const int maxAttempts = 3;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    HttpWebRequest req = CreateHlsRequest(item, url);
                    using (token.Register(() => { try { req.Abort(); } catch { } }))
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream s = resp.GetResponseStream())
                    using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                    {
                        return sr.ReadToEnd();
                    }
                }
                catch (Exception ex)
                {
                    WebException wex = ex as WebException;
                    if (wex != null && wex.Response != null)
                    {
                        HttpWebResponse r = wex.Response as HttpWebResponse;
                        int code = r != null ? (int)r.StatusCode : 0;
                        try { wex.Response.Close(); } catch { }
                        if (code >= 400 && code < 500 && code != 408 && code != 429) throw;
                    }
                    if (token.IsCancellationRequested || attempt >= maxAttempts) throw;
                    try { token.WaitHandle.WaitOne(300 * attempt); } catch (ObjectDisposedException) { }
                }
            }
            throw new IOException("Failed to fetch HLS playlist.");
        }

        private static byte[] FetchBytes(DownloadItem item, string url, PerItemSpeedLimiter itemLimiter, CancellationToken token)
        {
            const int maxAttempts = 3;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    HttpWebRequest req = CreateHlsRequest(item, url);
                    using (token.Register(() => { try { req.Abort(); } catch { } }))
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream s = resp.GetResponseStream())
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[65536];
                        while (!token.IsCancellationRequested)
                        {
                            int want = GlobalSpeedLimiter.GetRecommendedReadSize(buf.Length);
                            if (itemLimiter != null)
                            {
                                int iw = itemLimiter.GetRecommendedReadSize(buf.Length);
                                if (iw < want) want = iw;
                            }
                            int r = s.Read(buf, 0, want);
                            if (r <= 0) break;
                            GlobalSpeedLimiter.Throttle(r, token);
                            if (itemLimiter != null) itemLimiter.Throttle(r, token);
                            if (token.IsCancellationRequested) break;
                            ms.Write(buf, 0, r);
                        }
                        token.ThrowIfCancellationRequested();
                        return ms.ToArray();
                    }
                }
                catch (Exception ex)
                {
                    WebException wex = ex as WebException;
                    if (wex != null && wex.Response != null)
                    {
                        HttpWebResponse r = wex.Response as HttpWebResponse;
                        int code = r != null ? (int)r.StatusCode : 0;
                        try { wex.Response.Close(); } catch { }
                        if (code >= 400 && code < 500 && code != 408 && code != 429) throw;
                    }
                    if (token.IsCancellationRequested || attempt >= maxAttempts) throw;
                    try { token.WaitHandle.WaitOne(300 * attempt); } catch (ObjectDisposedException) { }
                }
            }
            throw new IOException("Failed to fetch HLS segment.");
        }

        private static byte[] DecryptAes128(byte[] data, byte[] key, byte[] iv)
        {
            using (AesCryptoServiceProvider aes = new AesCryptoServiceProvider())
            {
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using (ICryptoTransform dec = aes.CreateDecryptor())
                {
                    return dec.TransformFinalBlock(data, 0, data.Length);
                }
            }
        }
    }

    public static class YtDlpHelper
    {
        public static string FindYtDlpExe()
        {
            string local = Path.Combine(StorageManager.BaseAppDir ?? ".", "yt-dlp.exe");
            if (File.Exists(local)) return local;
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            string[] dirs = pathEnv.Split(Path.PathSeparator);
            for (int i = 0; i < dirs.Length; i++)
            {
                string d = dirs[i].Trim();
                if (string.IsNullOrEmpty(d)) continue;
                try
                {
                    string cand = Path.Combine(d, "yt-dlp.exe");
                    if (File.Exists(cand)) return cand;
                }
                catch { }
            }
            return null;
        }

        public static bool TryResolveDirectUrl(string pageUrl, out string directUrl, out string suggestedName, out string error)
        {
            directUrl = null;
            suggestedName = null;
            error = null;
            if (string.IsNullOrWhiteSpace(pageUrl))
            {
                error = "URL is empty.";
                return false;
            }
            string cleanUrl = pageUrl.Trim();
            Uri parsedUri;
            if (!Uri.TryCreate(cleanUrl, UriKind.Absolute, out parsedUri) ||
                (!parsedUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                 !parsedUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
            {
                error = "Only http:// and https:// URLs are supported.";
                return false;
            }
            for (int i = 0; i < cleanUrl.Length; i++)
            {
                if (cleanUrl[i] < 32 || cleanUrl[i] == '"')
                {
                    error = "URL contains unsupported control or quote characters.";
                    return false;
                }
            }

            string exe = FindYtDlpExe();
            if (string.IsNullOrEmpty(exe))
            {
                error = "yt-dlp.exe was not found next to HyperFetch.exe or in PATH.";
                return false;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, "--no-playlist -f \"b\" -g --get-filename -- \"" + cleanUrl + "\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (Process p = Process.Start(psi))
                {
                    System.Threading.Tasks.Task<string> stdoutTask = p.StandardOutput.ReadToEndAsync();
                    System.Threading.Tasks.Task<string> stderrTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(20000))
                    {
                        try { p.Kill(); } catch { }
                        error = "yt-dlp timed out.";
                        return false;
                    }
                    try { System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[] { stdoutTask, stderrTask }, 2000); } catch { }
                    string stdout = stdoutTask.IsCompleted ? (stdoutTask.Result ?? "") : "";
                    string[] lines = stdout.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string l = lines[i].Trim();
                        if (directUrl == null && (l.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || l.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                            directUrl = l;
                        else if (suggestedName == null && !l.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                            suggestedName = FormatUtils.SanitizeFileName(Path.GetFileName(l));
                    }
                    if (!string.IsNullOrEmpty(directUrl)) return true;
                    error = stderrTask.IsCompleted ? (stderrTask.Result ?? "").Trim() : "";
                    if (string.IsNullOrEmpty(error)) error = "yt-dlp returned no URL.";
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
