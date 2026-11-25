using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace HyperFetch
{
    /// <summary>
    /// Post-download structural checks for binaries. Size checks catch a short body;
    /// these catch an .exe whose PE headers describe more data than the file holds, which
    /// is what a truncated or badly reconstructed installer looks like.
    /// </summary>
    public static class FileIntegrity
    {
        private static readonly HashSet<string> PortableExecutableExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".sys", ".ocx", ".cpl", ".scr", ".efi"
        };

        /// <summary>
        /// Returns false with a reason only when the file is provably broken: the PE header
        /// parses but declares sections/payload beyond the end of the file. Files that are
        /// not portable executables are accepted untouched, so odd but valid downloads are
        /// never rejected.
        /// </summary>
        public static bool ValidateCompletedBinary(string path, out string problem)
        {
            problem = null;

            string ext = Path.GetExtension(path ?? "");
            if (string.IsNullOrEmpty(ext) || !PortableExecutableExtensions.Contains(ext)) return true;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return true;

            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long length = fs.Length;
                    if (length < 0x40) return true;

                    byte[] head = new byte[0x40];
                    if (fs.Read(head, 0, head.Length) != head.Length) return true;
                    if (head[0] != 'M' || head[1] != 'Z') return true;   // not a PE: leave it alone

                    int peOffset = BitConverter.ToInt32(head, 0x3C);
                    if (peOffset <= 0 || peOffset > length - 24) return true;   // unparsable: accept

                    fs.Seek(peOffset, SeekOrigin.Begin);
                    byte[] header = new byte[24];
                    if (fs.Read(header, 0, header.Length) != header.Length) return true;
                    if (!(header[0] == 'P' && header[1] == 'E' && header[2] == 0 && header[3] == 0)) return true;

                    int sectionCount = BitConverter.ToInt16(header, 6);
                    int optionalHeaderSize = BitConverter.ToInt16(header, 20);
                    if (sectionCount <= 0 || sectionCount > 96) return true;

                    long sectionTableOffset = (long)peOffset + 24 + optionalHeaderSize;
                    long declaredEnd = sectionTableOffset;

                    int tableBytes = sectionCount * 40;
                    if (sectionTableOffset > length - tableBytes)
                    {
                        problem = "Portable executable is truncated: its section table is cut off.";
                        return false;
                    }

                    byte[] table = new byte[tableBytes];
                    fs.Seek(sectionTableOffset, SeekOrigin.Begin);
                    int tableRead = 0;
                    while (tableRead < tableBytes)
                    {
                        int n = fs.Read(table, tableRead, tableBytes - tableRead);
                        if (n <= 0)
                        {
                            problem = "Portable executable is truncated: its section table is cut off.";
                            return false;
                        }
                        tableRead += n;
                    }

                    for (int i = 0; i < sectionCount; i++)
                    {
                        int off = i * 40;
                        uint rawSize = BitConverter.ToUInt32(table, off + 16);
                        uint rawPointer = BitConverter.ToUInt32(table, off + 20);
                        long end = (long)rawPointer + (long)rawSize;
                        if (rawSize > 0 && end > declaredEnd) declaredEnd = end;
                    }

                    if (declaredEnd > length)
                    {
                        problem = string.Format(
                            "Portable executable is truncated: headers describe {0} bytes but the file holds {1} bytes. Press Resume to fetch the rest, or download the file again.",
                            declaredEnd, length);
                        return false;
                    }
                }
            }
            catch
            {
                return true;   // never fail a download because the check itself misfired
            }

            return true;
        }
    }

    /// <summary>
    /// Command line switches understood at process start.
    /// </summary>
    public static class StartupOptions
    {
        public const string TraySwitch = "--tray";

        private static readonly string[] HiddenSwitches = new string[]
        {
            "--tray", "/tray", "-tray", "--hidden", "--minimized", "--silent", "/minimized"
        };

        /// <summary>
        /// True when the process was launched by the Windows startup entry, in which case
        /// the dashboard must stay in the notification area instead of popping up.
        /// </summary>
        public static bool ShouldStartHidden(string[] args)
        {
            if (args == null) return false;
            foreach (string arg in args)
            {
                if (string.IsNullOrWhiteSpace(arg)) continue;
                string trimmed = arg.Trim();
                foreach (string sw in HiddenSwitches)
                {
                    if (string.Equals(trimmed, sw, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        public static string BuildRunCommand(string exePath)
        {
            return "\"" + exePath + "\" " + TraySwitch;
        }
    }

    /// <summary>
    /// Keeps the per-user Windows startup entry in sync with the tray behaviour.
    /// </summary>
    public static class StartupRegistrar
    {
        public const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunValueName = "HyperFetch";

        /// <summary>
        /// An entry written by an older build is a bare exe path, which opened the
        /// dashboard on every boot. Rewrite it to use the tray switch. Entries that point
        /// at another copy of HyperFetch are left alone.
        /// </summary>
        public static bool RepairRunEntryForTray(string exePath, string regKey, string valueName)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            if (string.IsNullOrEmpty(regKey)) regKey = RunRegKey;
            if (string.IsNullOrEmpty(valueName)) valueName = RunValueName;

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(regKey, true))
                {
                    if (key == null) return false;

                    object raw = key.GetValue(valueName);
                    if (raw == null) return false;

                    string current = raw.ToString();
                    if (current.IndexOf(StartupOptions.TraySwitch, StringComparison.OrdinalIgnoreCase) >= 0) return false;
                    if (current.IndexOf(exePath, StringComparison.OrdinalIgnoreCase) < 0) return false;

                    key.SetValue(valueName, StartupOptions.BuildRunCommand(exePath), RegistryValueKind.String);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool RepairRunEntryForTray(string exePath)
        {
            return RepairRunEntryForTray(exePath, RunRegKey, RunValueName);
        }

        /// <summary>
        /// True when a startup entry exists and launches this very copy of HyperFetch.
        /// Used so an upgrade never silently drops an autorun the user already had.
        /// </summary>
        public static bool HasRunEntry(string exePath, string regKey, string valueName)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            if (string.IsNullOrEmpty(regKey)) regKey = RunRegKey;
            if (string.IsNullOrEmpty(valueName)) valueName = RunValueName;

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(regKey, false))
                {
                    if (key == null) return false;
                    object raw = key.GetValue(valueName);
                    if (raw == null) return false;
                    return raw.ToString().IndexOf(exePath, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                return false;
            }
        }
    }

    public static class AppConstants
    {
        public const string AppName = "Hyperfetch";
        public const string Version = "1.2.0";
        public const int DefaultPort = 10014;
        public const int DefaultConnections = 8;
        public const string ShowWindowEventName = "Local\\HyperFetch_ShowWindow_Event";

        public static readonly int[] SpeedPresetsKbps = new int[]
        {
            0, 512, 1024, 2048, 5120, 10240
        };

        public static readonly string[] QueueCategories = new string[]
        {
            "All Downloads",
            "Unfinished",
            "Finished",
            "Compressed",
            "Programs",
            "Video",
            "Music",
            "Documents",
            "General"
        };
    }

    public class SegmentState
    {
        public int Id { get; set; }
        public long StartByte { get; set; }
        public long CurrentByte { get; set; }
        public long EndByte { get; set; }
        public string Status { get; set; }
        public double SpeedBps { get; set; }

        public SegmentState()
        {
            Status = "Waiting";
        }

        public long DownloadedBytes
        {
            get { return Math.Max(0L, CurrentByte - StartByte); }
        }

        public long TotalBytes
        {
            get { return EndByte >= StartByte ? (EndByte - StartByte + 1L) : 0L; }
        }

        public long RemainingBytes
        {
            get { return Math.Max(0L, EndByte - CurrentByte + 1L); }
        }
    }

    public class DownloadItem
    {
        public string Id { get; set; }
        public string Url { get; set; }

        /// <summary>The page the user actually asked for when Url is a resolved direct link
        /// (a Gofile share is the case today). Kept so re-pasting that page is recognised as the
        /// same download instead of queueing a second copy of the file.</summary>
        public string SourceUrl { get; set; }

        public string FileName { get; set; }
        public string SavePath { get; set; }
        public string Category { get; set; }
        public long TotalBytes { get; set; }
        public long DownloadedBytes { get; set; }
        public bool SupportsRange { get; set; }
        public string Status { get; set; }
        public string ErrorMessage { get; set; }
        public double SpeedBps { get; set; }
        public int MaxConnections { get; set; }
        public Dictionary<string, string> Headers { get; set; }
        public string AddedAt { get; set; }
        public string CompletedAt { get; set; }
        public double ActiveSeconds { get; set; }
        public List<SegmentState> Segments { get; set; }

        /// <summary>Digest to verify when the transfer finishes ("sha256:ab12…"), from a
        /// server Digest/Content-MD5 header or pasted by the user. Empty means "none known".</summary>
        public string ExpectedHash { get; set; }

        /// <summary>Who supplied ExpectedHash: "server" (a response header) or "user"
        /// (pasted, or passed through the local API). Only used to explain a mismatch.</summary>
        public string ExpectedHashSource { get; set; }

        /// <summary>SHA-256 of the finished file, always computed so a download can be
        /// re-checked later without downloading it again.</summary>
        public string Sha256 { get; set; }

        /// <summary>Validators kept from the probe so a resume can send If-Range and the
        /// server answers 200 (file changed) instead of a byte range of the wrong file.</summary>
        public string ETag { get; set; }
        public string LastModified { get; set; }

        /// <summary>Why the engine threw away a partial plan (file changed on the server,
        /// plan incoherent). Kept after the transfer so the task window can explain why a
        /// download restarted from byte 0.</summary>
        public string RestartReason { get; set; }

        /// <summary>Connections the engine currently uses; drops when the server answers 429/503
        /// so a rate-limited host is not hammered by the full connection count.</summary>
        public int AdaptiveConnections { get; set; }

        /// <summary>Resolved origin IP address, human-friendly server location, and probe RTT (ms).</summary>
        public string ServerIp { get; set; }
        public string ServerLocation { get; set; }
        public int? LatencyMs { get; set; }

        public DownloadItem()
        {
            Id = Guid.NewGuid().ToString("N");
            Status = "Queued";
            MaxConnections = 8;
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Segments = new List<SegmentState>();
            AddedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        }

        public double ProgressPercent
        {
            get
            {
                if (TotalBytes <= 0) return Status == "Completed" ? 100.0 : 0.0;
                double pct = (double)DownloadedBytes * 100.0 / (double)TotalBytes;
                return Math.Max(0.0, Math.Min(100.0, pct));
            }
        }

        public string MetaFilePath
        {
            get { return SavePath + ".hyperfetch.json"; }
        }
    }

    public static class ProbeDisplay
    {
        public static string ServerLocationLabel(DownloadItem item)
        {
            if (item == null) return "-";
            if (!string.IsNullOrWhiteSpace(item.ServerLocation))
                return item.ServerLocation.Trim();
            if (!string.IsNullOrWhiteSpace(item.ServerIp))
                return item.ServerIp.Trim();
            if (!string.IsNullOrWhiteSpace(item.Url))
            {
                try
                {
                    Uri u = new Uri(item.Url);
                    if (!string.IsNullOrWhiteSpace(u.Host))
                        return u.Host + " (pending)";
                }
                catch { }
            }
            return "-";
        }

        public static string LatencyLabel(DownloadItem item)
        {
            if (item == null || !item.LatencyMs.HasValue || item.LatencyMs.Value <= 0)
                return "-";
            return item.LatencyMs.Value + " ms";
        }

        /// <summary>
        /// Parses user input for Custom Speed Limit dialog into KB/s (0 = Unlimited, -1 = invalid).
        /// </summary>
        public static int ParseSpeedLimitKbps(string rawText, bool isMbUnit)
        {
            string s = (rawText ?? "").Trim();
            if (s.Length == 0) return -1;
            s = s.Replace(',', '.');
            double parsed;
            if (!double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out parsed))
            {
                return -1;
            }
            if (double.IsNaN(parsed) || double.IsInfinity(parsed) || parsed < 0)
                return -1;
            if (parsed == 0)
                return 0;
            double kbpsDouble = isMbUnit ? parsed * 1024.0 : parsed;
            if (kbpsDouble > 1000000.0) kbpsDouble = 1000000.0;
            int kbps = (int)Math.Round(kbpsDouble);
            return Math.Max(1, Math.Min(1000000, kbps));
        }
    }

    public class AppConfig
    {
        public int DefaultConnections { get; set; }
        public int ServerPort { get; set; }
        public string BaseDownloadDir { get; set; }
        public bool AutoStartDownload { get; set; }
        public bool ShowProgressDialogOnCapture { get; set; }
        public bool ShowCompletionPopup { get; set; }
        public string CapturedExtensions { get; set; }
        public string ExcludedHosts { get; set; }
        public int SpeedLimitKbps { get; set; }
        public string ThemeMode { get; set; }
        public bool AskBeforeCapture { get; set; }

        /// <summary>Proxy used to reach api.gofile.io, "http://user:pass@host:port". Some ISPs
        /// (Indonesian ones included) drop that host outright while the store hosts that serve
        /// the bytes stay reachable, so the proxy is needed for the listing call.</summary>
        public string ProxyUrl { get; set; }

        /// <summary>Send every request through ProxyUrl instead of only Gofile API calls.</summary>
        public bool ProxyForAllRequests { get; set; }

        /// <summary>Optional Gofile account token; a premium token also lifts the guest rate
        /// limit on content listings. Empty means "create and reuse a guest account".</summary>
        public string GofileToken { get; set; }

        /// <summary>Salt embedded in gofile.io's wt.obf.js, used to compute the X-Website-Token.
        /// Set a new value when Gofile rotates it (the symptom is error-notPremium).</summary>
        public string GofileWtSalt { get; set; }


        public AppConfig()
        {
            DefaultConnections = 8;
            ServerPort = 10014;
            BaseDownloadDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "HyperFetch");
            AutoStartDownload = true;
            ShowProgressDialogOnCapture = true;
            ShowCompletionPopup = true;
            AskBeforeCapture = true;
            CapturedExtensions = "3GP 7Z AAC ACE AIF APK ARJ ASF AVI BIN BZ2 DMG DOC DOCX EXE GZ GZIP IMG ISO LZH M4A M4V MKV MOV MP3 MP4 MPA MPE MPEG MPG MSI MSU OGG OGV PDF PLJ PPS PPT PPTX QT R0* R1* RA RAR RM RMVB SEA SIT SITX TAR TIF TIFF WAV WMA WMV Z ZIP ZST";
            ExcludedHosts = "web.telegram.org webk.telegram.org webz.telegram.org web.whatsapp.com";
            SpeedLimitKbps = 0;
            ThemeMode = "Dark";
            ProxyUrl = "";
            ProxyForAllRequests = false;
            GofileToken = "";
            GofileWtSalt = Gofile.DefaultWtSalt;
        }

        private static readonly char[] HostSeparators = new char[] { ' ', ',', ';', '\r', '\n', '\t' };

        public static bool IsExcludedHost(string url, string customExcluded = null)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            try
            {
                Uri uri = new Uri(url.Trim());
                string host = uri.Host.ToLowerInvariant();
                string path = uri.AbsolutePath.ToLowerInvariant();

                // Telegram Web endpoints use client-side MTProto WebWorker/ServiceWorker streams
                // and return 302/SPA HTML when requested via standard HTTP.
                if (host == "web.telegram.org" || host == "webk.telegram.org" || host == "webz.telegram.org" || host.EndsWith(".web.telegram.org") ||
                    (host.EndsWith(".telegram.org") && (path.StartsWith("/k/d/") || path.StartsWith("/k/stream/") || path.StartsWith("/a/stream/"))))
                {
                    return true;
                }

                // WhatsApp Web decrypted media blob endpoints
                if (host == "web.whatsapp.com" || host.EndsWith(".web.whatsapp.com"))
                {
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(customExcluded))
                {
                    string[] parts = customExcluded.Split(HostSeparators, StringSplitOptions.RemoveEmptyEntries);
                    foreach (string p in parts)
                    {
                        string clean = p.Trim().ToLowerInvariant();
                        if (string.IsNullOrEmpty(clean)) continue;
                        if (clean.StartsWith("*."))
                        {
                            string root = clean.Substring(2);
                            if (host == root || host.EndsWith("." + root)) return true;
                        }
                        else
                        {
                            if (host == clean || host.EndsWith("." + clean)) return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }
    }

    public static class FormatUtils
    {
        private static readonly HashSet<string> CompressedExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".zst", ".tgz", ".cab", ".arj", ".lzh"
        };

        private static readonly HashSet<string> ProgramsExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".msu", ".apk", ".dmg", ".iso", ".img", ".bin", ".bat", ".cmd"
        };

        private static readonly HashSet<string> VideoExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".3gp", ".ts"
        };

        private static readonly HashSet<string> MusicExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".flac", ".wav", ".aac", ".ogg", ".wma", ".m4a", ".opus"
        };

        private static readonly HashSet<string> DocsExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".epub", ".csv", ".chm"
        };

        public static string GetCategory(string fileName)
        {
            string ext = Path.GetExtension(fileName ?? "");
            if (string.IsNullOrEmpty(ext)) return "General";
            if (CompressedExt.Contains(ext)) return "Compressed";
            if (ProgramsExt.Contains(ext)) return "Programs";
            if (VideoExt.Contains(ext)) return "Video";
            if (MusicExt.Contains(ext)) return "Music";
            if (DocsExt.Contains(ext)) return "Documents";
            return "General";
        }

        private static readonly string[] SizeUnits = new string[] { "B", "KB", "MB", "GB", "TB" };
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
        private const string HexAlphabet = "0123456789abcdef";

        public static string ToHex(byte[] value)
        {
            if (value == null || value.Length == 0) return "";
            char[] chars = new char[value.Length * 2];
            for (int i = 0; i < value.Length; i++)
            {
                byte b = value[i];
                chars[i * 2] = HexAlphabet[b >> 4];
                chars[i * 2 + 1] = HexAlphabet[b & 0x0F];
            }
            return new string(chars);
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "Unknown";
            if (bytes == 0) return "0 B";
            double val = bytes;
            int idx = 0;
            while (val >= 1024.0 && idx < SizeUnits.Length - 1)
            {
                val /= 1024.0;
                idx++;
            }
            return idx == 0 ? string.Format("{0:0} {1}", val, SizeUnits[idx]) : string.Format("{0:0.00} {1}", val, SizeUnits[idx]);
        }

        public static string FormatSpeed(double bps)
        {
            if (bps <= 0.1) return "-";
            return FormatBytes((long)bps) + "/s";
        }

        public static string FormatSpeedLimitShort(int kbps)
        {
            if (kbps <= 0) return "Unlimited";
            if (kbps >= 1024 && kbps % 1024 == 0)
                return (kbps / 1024) + " MB/s";
            if (kbps >= 1024)
                return string.Format("{0:0.0} MB/s", kbps / 1024.0);
            return kbps + " KB/s";
        }

        public static string FormatSpeedButtonLabel(int kbps)
        {
            return kbps <= 0 ? "Speed: Unlimited" : ("Speed: " + FormatSpeedLimitShort(kbps));
        }

        public static string FormatEta(long remainingBytes, double speedBps)
        {
            if (remainingBytes <= 0) return "0s";
            if (speedBps <= 1.0) return "--";
            long sec = (long)(remainingBytes / speedBps);
            if (sec < 60) return sec + " sec";
            if (sec < 3600) return (sec / 60) + " min " + (sec % 60) + " sec";
            return (sec / 3600) + " hr " + ((sec % 3600) / 60) + " min";
        }

        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "download.bin";
            if (name.IndexOfAny(InvalidFileNameChars) >= 0)
            {
                foreach (char c in InvalidFileNameChars)
                {
                    name = name.Replace(c, '_');
                }
            }
            name = name.Trim();
            return string.IsNullOrEmpty(name) ? "download.bin" : name;
        }
    }

    public static class StorageManager
    {
        private static readonly object SyncRoot = new object();
        private static readonly System.Text.Encoding Utf8NoBom = new System.Text.UTF8Encoding(false);

        [ThreadStatic]
        private static JavaScriptSerializer _threadSerializer;

        public static string BaseAppDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory; }
        }

        public static string ConfigFilePath
        {
            get { return Path.Combine(BaseAppDir, "config.json"); }
        }

        public static string DownloadsFilePath
        {
            get { return Path.Combine(BaseAppDir, "downloads.json"); }
        }

        private static JavaScriptSerializer CreateSerializer()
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

        public static AppConfig LoadConfig()
        {
            lock (SyncRoot)
            {
                try
                {
                    if (File.Exists(ConfigFilePath))
                    {
                        string json = File.ReadAllText(ConfigFilePath);
                        AppConfig cfg = CreateSerializer().Deserialize<AppConfig>(json);
                        if (cfg != null)
                        {
                            cfg.DefaultConnections = cfg.DefaultConnections <= 0
                                ? AppConstants.DefaultConnections
                                : Math.Max(1, Math.Min(32, cfg.DefaultConnections));
                            return cfg;
                        }
                    }
                }
                catch { }
                AppConfig def = new AppConfig();
                SaveConfig(def);
                return def;
            }
        }

        public static void SaveConfig(AppConfig config)
        {
            lock (SyncRoot)
            {
                try
                {
                    string tmp = ConfigFilePath + ".tmp";
                    string json = CreateSerializer().Serialize(config);
                    File.WriteAllText(tmp, json);
                    if (File.Exists(ConfigFilePath))
                        File.Delete(ConfigFilePath);
                    File.Move(tmp, ConfigFilePath);
                }
                catch { }
            }
        }

        public static List<DownloadItem> LoadDownloads()
        {
            lock (SyncRoot)
            {
                try
                {
                    if (File.Exists(DownloadsFilePath))
                    {
                        string json = File.ReadAllText(DownloadsFilePath);
                        List<DownloadItem> list = CreateSerializer().Deserialize<List<DownloadItem>>(json);
                        if (list != null)
                        {
                            foreach (DownloadItem item in list)
                            {
                                if (item.Status == "Downloading" || item.Status == "Connecting")
                                {
                                    item.Status = "Paused";
                                    item.SpeedBps = 0;
                                    if (item.Segments != null)
                                    {
                                        foreach (SegmentState seg in item.Segments)
                                        {
                                            if (seg.Status == "Receiving" || seg.Status == "Connecting")
                                                seg.Status = "Paused";
                                            seg.SpeedBps = 0;
                                        }
                                    }
                                }
                            }
                            return list;
                        }
                    }
                }
                catch { }
                return new List<DownloadItem>();
            }
        }

        public static void SaveDownloads(List<DownloadItem> items)
        {
            lock (SyncRoot)
            {
                try
                {
                    string tmp = DownloadsFilePath + ".tmp";
                    string json = CreateSerializer().Serialize(items);
                    File.WriteAllText(tmp, json);
                    if (File.Exists(DownloadsFilePath))
                        File.Delete(DownloadsFilePath);
                    File.Move(tmp, DownloadsFilePath);
                }
                catch { }
            }
        }

        /// <summary>
        /// Writes the resume metadata atomically: a crash mid-write used to leave a truncated
        /// JSON file, and the next start then either lost the plan or resumed from nonsense.
        /// Write to a temp file, flush it, then swap it in.
        /// </summary>
        public static void SaveItemMeta(DownloadItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.SavePath)) return;

            string target = item.MetaFilePath;
            string tmp = target + ".tmp";

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    string json = CreateSerializer().Serialize(item);
                    using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (StreamWriter writer = new StreamWriter(fs, Utf8NoBom))
                    {
                        writer.Write(json);
                        writer.Flush();
                        fs.Flush(true);
                    }

                    if (File.Exists(target)) File.Delete(target);
                    File.Move(tmp, target);
                    return;
                }
                catch
                {
                    // A reader (or antivirus) holding the file: back off briefly and retry.
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    System.Threading.Thread.Sleep(30 * (attempt + 1));
                }
            }
        }

        public static void DeleteItemMeta(DownloadItem item)
        {
            try
            {
                if (item == null || string.IsNullOrEmpty(item.SavePath)) return;
                string meta = item.MetaFilePath;
                if (File.Exists(meta))
                    File.Delete(meta);
                string tmp = meta + ".tmp";
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
            catch { }
        }
    }
}
