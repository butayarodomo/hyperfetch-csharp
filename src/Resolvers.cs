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
            GofileOptions opts = Gofile.GlobalOptions != null ? Gofile.GlobalOptions : GofileOptions.FromConfig(config);
            GofileResolution res = Gofile.Resolve(url, opts);
            ShareResolutionResult outRes = new ShareResolutionResult
            {
                ResolverName = Name,
                SourceUrl = url,
                FolderName = res.FolderName
            };
            string cookie = Gofile.AccountCookie(res.AccountToken);
            string ua = opts != null ? opts.UserAgent : Gofile.DefaultUserAgent;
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
        private static readonly Regex ConfirmInputRegex = new Regex("name=\"confirm\"\\s+value=\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UuidInputRegex = new Regex("name=\"uuid\"\\s+value=\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);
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

            try
            {
                HttpWebRequest req = ShareResolverRegistry.CreateResolverRequest(directUrl, "GET", config);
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
                            Match cm = ConfirmInputRegex.Match(html);
                            Match um = UuidInputRegex.Match(html);
                            if (cm.Success)
                            {
                                directUrl = "https://drive.usercontent.google.com/download?id=" + Uri.EscapeDataString(fileId) +
                                    "&export=download&confirm=" + Uri.EscapeDataString(cm.Groups[1].Value);
                                if (um.Success)
                                    directUrl += "&uuid=" + Uri.EscapeDataString(um.Groups[1].Value);
                            }
                        }
                    }
                    else if (resp.ResponseUri != null)
                    {
                        directUrl = resp.ResponseUri.AbsoluteUri;
                    }
                }
            }
            catch { }

            ShareResolutionResult res = new ShareResolutionResult
            {
                ResolverName = Name,
                SourceUrl = url
            };
            res.Files.Add(new ShareResolvedFile
            {
                Name = fileName,
                DirectUrl = directUrl,
                Referer = "https://drive.google.com/"
            });
            return res;
        }

        private static string ParseCdName(string cd)
        {
            Match m = Regex.Match(cd, @"filename\*?=(?:UTF-8'')?""?([^"";\r\n]+)", RegexOptions.IgnoreCase);
            return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value.Trim()) : null;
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
                Match m2 = DirectLinkRegex.Match(html);
                if (m2.Success) direct = WebUtility.HtmlDecode(m2.Groups[1].Value);
            }
            if (string.IsNullOrEmpty(direct))
                throw new InvalidOperationException("Could not find direct download link on MediaFire page.");

            Uri du = new Uri(direct);
            string name = FormatUtils.SanitizeFileName(Uri.UnescapeDataString(Path.GetFileName(du.LocalPath)));
            ShareResolutionResult res = new ShareResolutionResult { ResolverName = Name, SourceUrl = url };
            res.Files.Add(new ShareResolvedFile { Name = name, DirectUrl = direct, Referer = url });
            return res;
        }
    }

    public sealed class GitHubReleaseResolver : IShareResolver
    {
        public static string GitHubApiBase = "https://api.github.com";
        private static readonly Regex ReleaseRegex = new Regex(
            @"^/([^/]+)/([^/]+)/releases(?:/(latest|tag/([^/]+)))?/?$",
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

        public ShareResolutionResult Resolve(string url, AppConfig config)
        {
            Uri u = new Uri(url.Trim());
            Match m = ReleaseRegex.Match(u.AbsolutePath);
            if (!m.Success) throw new InvalidOperationException("Invalid GitHub release URL.");
            string owner = m.Groups[1].Value;
            string repo = m.Groups[2].Value;
            string tag = m.Groups[4].Success ? m.Groups[4].Value : null;

            string apiRoot = (GitHubApiBase ?? "https://api.github.com").TrimEnd('/');
            string apiUrl = string.IsNullOrEmpty(tag)
                ? string.Format("{0}/repos/{1}/{2}/releases/latest", apiRoot, Uri.EscapeDataString(owner), Uri.EscapeDataString(repo))
                : string.Format("{0}/repos/{1}/{2}/releases/tags/{3}", apiRoot, Uri.EscapeDataString(owner), Uri.EscapeDataString(repo), Uri.EscapeDataString(tag));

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
                        res.Files.Add(new ShareResolvedFile
                        {
                            Name = name,
                            DirectUrl = dlUrl,
                            Size = size,
                            Hash = digest,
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
            @"^/([^/]+/[^/]+)/blob/([^/]+)/(.+)$",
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
            string fileName = FormatUtils.SanitizeFileName(Path.GetFileName(m.Groups[3].Value));
            string sha256 = null;
            long size = 0;

            try
            {
                HttpWebRequest req = ShareResolverRegistry.CreateResolverRequest(resolveUrl, "HEAD", config);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    if (resp.ContentLength > 0) size = resp.ContentLength;
                    string linked = resp.Headers["X-Linked-Etag"] ?? resp.Headers["ETag"];
                    if (!string.IsNullOrEmpty(linked))
                    {
                        string clean = linked.Trim().Trim('"');
                        if (clean.Length == 64 && Regex.IsMatch(clean, "^[0-9a-fA-F]{64}$"))
                            sha256 = "sha256:" + clean.ToLowerInvariant();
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
                Match bm = Regex.Match(line, @"BANDWIDTH=(\d+)");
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
                    Match mm = Regex.Match(line, @"METHOD=([^,]+)");
                    string method = mm.Success ? mm.Groups[1].Value.Trim().ToUpperInvariant() : "NONE";
                    if (method == "NONE")
                    {
                        currentKeyUrl = null;
                        currentExplicitIv = null;
                    }
                    else if (method == "AES-128")
                    {
                        Match um = Regex.Match(line, @"URI=""([^""]+)""");
                        if (um.Success) currentKeyUrl = new Uri(baseUri, um.Groups[1].Value).AbsoluteUri;
                        Match ivm = Regex.Match(line, @"IV=0x([0-9a-fA-F]{32})");
                        currentExplicitIv = ivm.Success ? HexToBytes(ivm.Groups[1].Value) : null;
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
            item.Status = "Connecting";
            if (onUpdated != null) onUpdated(item);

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
            item.Status = "Downloading";

            int resumeCount = 0;
            if (item.Segments != null && item.Segments.Count == segments.Count && File.Exists(workPath))
            {
                for (int i = 0; i < item.Segments.Count; i++)
                {
                    if (item.Segments[i].Status == "Completed") resumeCount++;
                    else break;
                }
            }
            else
            {
                item.Segments = new List<SegmentState>(segments.Count);
                for (int i = 0; i < segments.Count; i++)
                {
                    item.Segments.Add(new SegmentState { Id = i + 1, StartByte = i, CurrentByte = i, EndByte = i, Status = "Waiting" });
                }
                if (File.Exists(workPath)) File.Delete(workPath);
            }

            string dir = Path.GetDirectoryName(workPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            long writtenTotal = resumeCount > 0 && File.Exists(workPath) ? new FileInfo(workPath).Length : 0;
            item.DownloadedBytes = writtenTotal;
            Stopwatch speedSw = Stopwatch.StartNew();
            long speedWindowBytes = 0;

            using (FileStream fs = new FileStream(workPath, resumeCount > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 131072))
            {
                for (int i = resumeCount; i < segments.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    HlsSegmentInfo seg = segments[i];
                    SegmentState st = item.Segments[i];
                    st.Status = "Receiving";

                    byte[] rawSeg = FetchBytes(item, seg.Url, token);
                    if (!string.IsNullOrEmpty(seg.KeyUrl))
                    {
                        byte[] keyBytes;
                        if (!keyCache.TryGetValue(seg.KeyUrl, out keyBytes))
                        {
                            keyBytes = FetchBytes(item, seg.KeyUrl, token);
                            keyCache[seg.KeyUrl] = keyBytes;
                        }
                        rawSeg = DecryptAes128(rawSeg, keyBytes, seg.Iv);
                    }

                    int offset = 0;
                    while (offset < rawSeg.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        int chunk = Math.Min(65536, rawSeg.Length - offset);
                        GlobalSpeedLimiter.Throttle(chunk, token);
                        if (itemLimiter != null) itemLimiter.Throttle(chunk, token);
                        fs.Write(rawSeg, offset, chunk);
                        offset += chunk;
                        writtenTotal += chunk;
                        speedWindowBytes += chunk;
                    }

                    st.CurrentByte = st.EndByte + 1;
                    st.Status = "Completed";
                    item.DownloadedBytes = writtenTotal;
                    long avgSeg = writtenTotal / Math.Max(1, i + 1);
                    item.TotalBytes = Math.Max(writtenTotal, avgSeg * segments.Count);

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
            if (item.Headers != null)
            {
                string val;
                if (item.Headers.TryGetValue("User-Agent", out val) && !string.IsNullOrWhiteSpace(val)) req.UserAgent = val;
                if (item.Headers.TryGetValue("Referer", out val) && !string.IsNullOrWhiteSpace(val)) req.Referer = val;
                if (item.Headers.TryGetValue("Cookie", out val) && !string.IsNullOrWhiteSpace(val)) req.Headers["Cookie"] = val;
            }
            HostRule hr;
            NetworkProxyHelper.ApplyProxyAndHostRules(req, url, NetworkProxyHelper.ActiveConfig, out hr);
            return req;
        }

        private static string FetchText(DownloadItem item, string url, CancellationToken token)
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

        private static byte[] FetchBytes(DownloadItem item, string url, CancellationToken token)
        {
            HttpWebRequest req = CreateHlsRequest(item, url);
            using (token.Register(() => { try { req.Abort(); } catch { } }))
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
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
            string exe = FindYtDlpExe();
            if (string.IsNullOrEmpty(exe))
            {
                error = "yt-dlp.exe was not found next to HyperFetch.exe or in PATH.";
                return false;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, "--no-playlist -g --get-filename \"" + pageUrl.Replace("\"", "") + "\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(20000))
                    {
                        try { p.Kill(); } catch { }
                        error = "yt-dlp timed out.";
                        return false;
                    }
                    string stdout = p.StandardOutput.ReadToEnd();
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
                    error = p.StandardError.ReadToEnd().Trim();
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
