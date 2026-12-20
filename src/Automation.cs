using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace HyperFetch
{
    public static class BatchUrlExpander
    {
        private static readonly Regex NumRangeRegex = new Regex(@"\[(\d+)-(\d+)\]", RegexOptions.Compiled);
        private static readonly Regex AlphaRangeRegex = new Regex(@"\[([a-zA-Z])-([a-zA-Z])\]", RegexOptions.Compiled);

        public static List<string> ExpandInput(string rawText, int maxUrls = 500)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrWhiteSpace(rawText)) return result;
            if (maxUrls <= 0) maxUrls = 500;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = rawText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length && result.Count < maxUrls; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                if (!line.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !line.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                List<string> expanded = ExpandSinglePattern(line, maxUrls - result.Count);
                for (int j = 0; j < expanded.Count && result.Count < maxUrls; j++)
                {
                    string u = expanded[j];
                    if (seen.Add(u)) result.Add(u);
                }
            }
            return result;
        }

        private static List<string> ExpandSinglePattern(string pattern, int remainingBudget)
        {
            List<string> outList = new List<string>();
            if (remainingBudget <= 0) return outList;

            Match nm = NumRangeRegex.Match(pattern);
            if (nm.Success)
            {
                string sStr = nm.Groups[1].Value;
                string eStr = nm.Groups[2].Value;
                int startVal, endVal;
                if (int.TryParse(sStr, out startVal) && int.TryParse(eStr, out endVal))
                {
                    bool zeroPadded = (sStr.Length > 1 && sStr[0] == '0') || (eStr.Length > 1 && eStr[0] == '0');
                    int width = Math.Max(sStr.Length, eStr.Length);
                    long step = startVal <= endVal ? 1L : -1L;
                    long count = Math.Abs((long)endVal - (long)startVal) + 1L;
                    int limit = (int)Math.Min(count, (long)remainingBudget);
                    for (int idx = 0; idx < limit; idx++)
                    {
                        long v = (long)startVal + ((long)idx * step);
                        string token = zeroPadded
                            ? v.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width, '0')
                            : v.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        string next = pattern.Substring(0, nm.Index) + token + pattern.Substring(nm.Index + nm.Length);
                        outList.AddRange(ExpandSinglePattern(next, remainingBudget - outList.Count));
                        if (outList.Count >= remainingBudget) break;
                    }
                    return outList;
                }
            }

            Match am = AlphaRangeRegex.Match(pattern);
            if (am.Success)
            {
                char sc = am.Groups[1].Value[0];
                char ec = am.Groups[2].Value[0];
                bool sameCase = (char.IsLower(sc) && char.IsLower(ec)) || (char.IsUpper(sc) && char.IsUpper(ec));
                if (sameCase)
                {
                    int step = sc <= ec ? 1 : -1;
                    int count = Math.Abs(ec - sc) + 1;
                    int limit = Math.Min(count, remainingBudget);
                    for (int idx = 0; idx < limit; idx++)
                    {
                        char ch = (char)(sc + (idx * step));
                        string next = pattern.Substring(0, am.Index) + ch + pattern.Substring(am.Index + am.Length);
                        outList.AddRange(ExpandSinglePattern(next, remainingBudget - outList.Count));
                        if (outList.Count >= remainingBudget) break;
                    }
                    return outList;
                }
            }

            outList.Add(pattern);
            return outList;
        }

        public static List<string> ParseEf2(string text, int maxUrls = 500)
        {
            List<string> urls = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return urls;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length && urls.Count < maxUrls; i++)
            {
                string t = lines[i].Trim();
                if (t.StartsWith("<", StringComparison.Ordinal) || t.StartsWith(">", StringComparison.Ordinal))
                    continue;
                if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (seen.Add(t)) urls.Add(t);
                }
            }
            return urls;
        }

        public static string ExportListText(IEnumerable<DownloadItem> items)
        {
            StringBuilder sb = new StringBuilder();
            if (items != null)
            {
                foreach (DownloadItem it in items)
                {
                    if (it == null) continue;
                    string u = !string.IsNullOrWhiteSpace(it.SourceUrl) ? it.SourceUrl : it.Url;
                    if (!string.IsNullOrWhiteSpace(u)) sb.AppendLine(u);
                }
            }
            return sb.ToString();
        }
    }

    public enum TaskbarProgressState
    {
        NoProgress = 0,
        Indeterminate = 1,
        Normal = 2,
        Error = 4,
        Paused = 8
    }

    public sealed class TaskbarProgressHelper : IDisposable
    {
        [ComImport]
        [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList3
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(IntPtr hwnd);
            [PreserveSig] int DeleteTab(IntPtr hwnd);
            [PreserveSig] int ActivateTab(IntPtr hwnd);
            [PreserveSig] int SetActiveAlt(IntPtr hwnd);
            [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
            [PreserveSig] int SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
            [PreserveSig] int SetProgressState(IntPtr hwnd, TaskbarProgressState tbpFlags);
        }

        [ComImport]
        [Guid("56fdf344-fd6d-11d0-958a-006097c9a090")]
        [ClassInterface(ClassInterfaceType.None)]
        private class TaskbarListCom
        {
        }

        private readonly object _sync = new object();
        private ITaskbarList3 _taskbar;
        private bool _disposed;
        private IntPtr _lastHwnd = IntPtr.Zero;
        private TaskbarProgressState _lastState = TaskbarProgressState.NoProgress;
        private ulong _lastCompleted = ulong.MaxValue;
        private ulong _lastTotal = ulong.MaxValue;

        public TaskbarProgressHelper()
        {
            try
            {
                _taskbar = (ITaskbarList3)new TaskbarListCom();
                if (_taskbar.HrInit() < 0)
                    _taskbar = null;
            }
            catch
            {
                _taskbar = null;
            }
        }

        public void UpdateProgress(IntPtr hwnd, ulong completed, ulong total, TaskbarProgressState state)
        {
            if (hwnd == IntPtr.Zero) return;
            lock (_sync)
            {
                if (_disposed || _taskbar == null) return;
                try
                {
                    bool hwndChanged = _lastHwnd != hwnd;
                    if (hwndChanged || _lastState != state)
                    {
                        _taskbar.SetProgressState(hwnd, state);
                        _lastState = state;
                    }
                    if (state == TaskbarProgressState.Normal || state == TaskbarProgressState.Paused || state == TaskbarProgressState.Error)
                    {
                        ulong effTotal = total > 0 ? total : 100UL;
                        if (hwndChanged || _lastCompleted != completed || _lastTotal != effTotal)
                        {
                            _taskbar.SetProgressValue(hwnd, completed, effTotal);
                            _lastCompleted = completed;
                            _lastTotal = effTotal;
                        }
                    }
                    _lastHwnd = hwnd;
                }
                catch { }
            }
        }

        public void Dispose()
        {
            ITaskbarList3 comObj;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                comObj = _taskbar;
                _taskbar = null;
            }
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.FinalReleaseComObject(comObj); } catch { }
            }
        }
    }

    public static class DownloadScheduler
    {
        public static bool IsWithinWindow(int startHour, int endHour, int currentHour)
        {
            int s = ((startHour % 24) + 24) % 24;
            int e = ((endHour % 24) + 24) % 24;
            int c = ((currentHour % 24) + 24) % 24;
            if (s == e) return true;
            if (s < e) return c >= s && c < e;
            return c >= s || c < e;
        }

        public static void Evaluate(AppConfig cfg, DateTime now, out bool allowDownloads, out int effectiveSpeedLimitKbps)
        {
            if (cfg == null)
            {
                allowDownloads = true;
                effectiveSpeedLimitKbps = 0;
                return;
            }
            if (!cfg.SchedulerEnabled)
            {
                allowDownloads = true;
                effectiveSpeedLimitKbps = Math.Max(0, cfg.SpeedLimitKbps);
                return;
            }
            bool inWindow = IsWithinWindow(cfg.ScheduleStartHour, cfg.ScheduleEndHour, now.Hour);
            allowDownloads = inWindow;
            int manualCap = Math.Max(0, cfg.SpeedLimitKbps);
            if (inWindow && cfg.ScheduleSpeedLimitKbps > 0)
            {
                effectiveSpeedLimitKbps = manualCap > 0
                    ? Math.Min(manualCap, cfg.ScheduleSpeedLimitKbps)
                    : cfg.ScheduleSpeedLimitKbps;
            }
            else
            {
                effectiveSpeedLimitKbps = manualCap;
            }
        }
    }

    public static class PostDownloadRunner
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool LockWorkStation();

        public static bool TryExtractArchive(string archivePath, out string statusMessage)
        {
            statusMessage = null;
            if (string.IsNullOrEmpty(archivePath) || !File.Exists(archivePath))
            {
                statusMessage = "Archive file not found.";
                return false;
            }

            string ext = (Path.GetExtension(archivePath) ?? "").ToLowerInvariant();
            string parent = Path.GetDirectoryName(archivePath) ?? ".";
            string stem = Path.GetFileNameWithoutExtension(archivePath);
            string destDir = Path.Combine(parent, string.IsNullOrEmpty(stem) ? "Extracted" : stem);

            if (ext == ".zip")
            {
                try
                {
                    Directory.CreateDirectory(destDir);
                    string fullDestRoot = Path.GetFullPath(destDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                    using (ZipArchive za = ZipFile.OpenRead(archivePath))
                    {
                        foreach (ZipArchiveEntry entry in za.Entries)
                        {
                            string rel = (entry.FullName ?? "").Replace('/', Path.DirectorySeparatorChar);
                            string targetPath = Path.GetFullPath(Path.Combine(destDir, rel));
                            if (!targetPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
                            {
                                statusMessage = "Blocked unsafe archive path (Zip-Slip): " + entry.FullName;
                                return false;
                            }
                            if (string.IsNullOrEmpty(entry.Name))
                            {
                                Directory.CreateDirectory(targetPath);
                                continue;
                            }
                            string entryDir = Path.GetDirectoryName(targetPath);
                            if (!string.IsNullOrEmpty(entryDir)) Directory.CreateDirectory(entryDir);
                            entry.ExtractToFile(targetPath, true);
                        }
                    }
                    statusMessage = "Extracted to " + Path.GetFileName(destDir);
                    return true;
                }
                catch (Exception ex)
                {
                    statusMessage = "ZIP extract failed: " + ex.Message;
                    return false;
                }
            }

            if (ext == ".7z" || ext == ".rar")
            {
                string tool = FindExtractorExe(ext);
                if (string.IsNullOrEmpty(tool))
                {
                    statusMessage = "Skipped extract (7-Zip / WinRAR not installed)";
                    return false;
                }
                try
                {
                    string cleanDestDir = Path.GetFullPath(destDir).TrimEnd('\\', '/');
                    Directory.CreateDirectory(cleanDestDir);
                    string args = tool.EndsWith("WinRAR.exe", StringComparison.OrdinalIgnoreCase)
                        ? string.Format("x -o+ -y \"{0}\" \"{1}\\\\\"", archivePath, cleanDestDir)
                        : string.Format("x \"{0}\" -o\"{1}\" -y", archivePath, cleanDestDir);
                    ProcessStartInfo psi = new ProcessStartInfo(tool, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (Process p = Process.Start(psi))
                    {
                        if (!p.WaitForExit(120000))
                        {
                            try { p.Kill(); } catch { }
                            statusMessage = "Archive extract timed out.";
                            return false;
                        }
                        if (p.ExitCode == 0)
                        {
                            statusMessage = "Extracted to " + Path.GetFileName(cleanDestDir);
                            return true;
                        }
                        statusMessage = "Archive extract exited with code " + p.ExitCode;
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    statusMessage = "Extract error: " + ex.Message;
                    return false;
                }
            }

            return true;
        }

        private static string FindExtractorExe(string ext)
        {
            string[] candidates7z = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "7-Zip", "7z.exe")
            };
            for (int i = 0; i < candidates7z.Length; i++)
            {
                if (File.Exists(candidates7z[i])) return candidates7z[i];
            }
            if (ext == ".rar")
            {
                string[] candidatesRar = new string[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinRAR", "WinRAR.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "WinRAR", "WinRAR.exe")
                };
                for (int i = 0; i < candidatesRar.Length; i++)
                {
                    if (File.Exists(candidatesRar[i])) return candidatesRar[i];
                }
            }
            return null;
        }

        public static bool TryDefenderScan(string filePath, out string statusMessage)
        {
            statusMessage = null;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;

            string defenderExe = FindDefenderExe();
            if (string.IsNullOrEmpty(defenderExe))
            {
                statusMessage = "Defender CLI not found";
                return false;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(defenderExe, "-Scan -ScanType 3 -File \"" + filePath.Replace("\"", "") + "\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false,
                    CreateNoWindow = true
                };
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(60000))
                    {
                        try { p.Kill(); } catch { }
                        statusMessage = "Defender scan timed out";
                        return false;
                    }
                    if (p.ExitCode == 0)
                    {
                        statusMessage = "Defender: Clean";
                        return true;
                    }
                    if (p.ExitCode == 2)
                    {
                        statusMessage = "Defender: Threat detected!";
                        return false;
                    }
                    statusMessage = "Defender exit " + p.ExitCode;
                    return false;
                }
            }
            catch (Exception ex)
            {
                statusMessage = "Defender error: " + ex.Message;
                return false;
            }
        }

        private static string FindDefenderExe()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string direct = Path.Combine(pf, "Windows Defender", "MpCmdRun.exe");
            if (File.Exists(direct)) return direct;
            string platformRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform");
            if (Directory.Exists(platformRoot))
            {
                try
                {
                    string[] dirs = Directory.GetDirectories(platformRoot);
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    for (int i = dirs.Length - 1; i >= 0; i--)
                    {
                        string cand = Path.Combine(dirs[i], "MpCmdRun.exe");
                        if (File.Exists(cand)) return cand;
                    }
                }
                catch { }
            }
            return null;
        }

        public static void RunPostDownloadAsync(DownloadItem item, AppConfig cfg, Action<DownloadItem> onUpdated)
        {
            if (item == null || cfg == null) return;
            if (!cfg.DefenderScanOnComplete && !cfg.AutoExtractArchives) return;

            Task.Run(() =>
            {
                List<string> notes = new List<string>();
                bool safeToExtract = true;

                if (cfg.DefenderScanOnComplete)
                {
                    string scanMsg;
                    safeToExtract = TryDefenderScan(item.SavePath, out scanMsg);
                    if (!string.IsNullOrEmpty(scanMsg)) notes.Add(scanMsg);
                }

                if (safeToExtract && cfg.AutoExtractArchives)
                {
                    string ext = (Path.GetExtension(item.SavePath) ?? "").ToLowerInvariant();
                    if (ext == ".zip" || ext == ".7z" || ext == ".rar")
                    {
                        string extMsg;
                        TryExtractArchive(item.SavePath, out extMsg);
                        if (!string.IsNullOrEmpty(extMsg)) notes.Add(extMsg);
                    }
                }

                if (notes.Count > 0)
                {
                    item.PostActionStatus = string.Join(" | ", notes.ToArray());
                    if (onUpdated != null)
                    {
                        try { onUpdated(item); } catch { }
                    }
                }
            });
        }

        public static void ExecutePowerAction(string action)
        {
            if (string.IsNullOrWhiteSpace(action)) return;
            string norm = action.Trim();
            if (norm.Equals("Lock", StringComparison.OrdinalIgnoreCase))
            {
                try { LockWorkStation(); } catch { }
            }
            else if (norm.Equals("Sleep", StringComparison.OrdinalIgnoreCase))
            {
                try { Application.SetSuspendState(PowerState.Suspend, false, false); } catch { }
            }
            else if (norm.Equals("Hibernate", StringComparison.OrdinalIgnoreCase))
            {
                try { Application.SetSuspendState(PowerState.Hibernate, false, false); } catch { }
            }
            else if (norm.Equals("Shutdown", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using (Process p = Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 5")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    })) { }
                }
                catch { }
            }
        }
    }

    public sealed class UpdateCheckResult
    {
        public bool UpdateAvailable { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseNotesUrl { get; set; }
        public string SetupDownloadUrl { get; set; }
        public string ExpectedSha256 { get; set; }
        public string Error { get; set; }
    }

    public static class AppUpdater
    {
        private static readonly Regex OwnerRepoRegex = new Regex(
            @"^([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)$",
            RegexOptions.Compiled);

        public static int CompareVersions(string a, string b)
        {
            string preA, preB;
            Version va = ParseNormalizedVersion(a, out preA);
            Version vb = ParseNormalizedVersion(b, out preB);
            int cmp = va.CompareTo(vb);
            if (cmp != 0) return cmp;

            // SemVer: a release without pre-release tag is newer than a pre-release of the same version (1.3.0 > 1.3.0-beta.1).
            bool hasPreA = !string.IsNullOrEmpty(preA);
            bool hasPreB = !string.IsNullOrEmpty(preB);
            if (!hasPreA && hasPreB) return 1;
            if (hasPreA && !hasPreB) return -1;
            if (hasPreA && hasPreB) return string.Compare(preA, preB, StringComparison.OrdinalIgnoreCase);
            return 0;
        }

        private static Version ParseNormalizedVersion(string s, out string preRelease)
        {
            preRelease = null;
            if (string.IsNullOrWhiteSpace(s)) return new Version(0, 0, 0, 0);
            string clean = s.Trim().TrimStart('v', 'V');
            int plus = clean.IndexOf('+');
            if (plus > 0) clean = clean.Substring(0, plus);
            int dash = clean.IndexOf('-');
            if (dash > 0)
            {
                preRelease = clean.Substring(dash + 1).Trim();
                clean = clean.Substring(0, dash);
            }
            Version v;
            if (Version.TryParse(clean, out v))
            {
                return new Version(
                    Math.Max(0, v.Major),
                    Math.Max(0, v.Minor),
                    v.Build < 0 ? 0 : v.Build,
                    v.Revision < 0 ? 0 : v.Revision);
            }
            return new Version(0, 0, 0, 0);
        }

        private static bool TryNormalizeOwnerRepo(string rawRepo, out string ownerRepo)
        {
            ownerRepo = null;
            if (string.IsNullOrWhiteSpace(rawRepo)) return false;
            string trimmed = rawRepo.Trim();
            Uri parsedUri;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out parsedUri) &&
                (parsedUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                 parsedUri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase)))
            {
                string[] segs = parsedUri.AbsolutePath.Trim('/').Split('/');
                if (segs.Length >= 2)
                {
                    string repoPart = segs[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase)
                        ? segs[1].Substring(0, segs[1].Length - 4)
                        : segs[1];
                    trimmed = segs[0] + "/" + repoPart;
                }
            }
            else
            {
                trimmed = trimmed.Trim('/');
                if (trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                    trimmed = trimmed.Substring(0, trimmed.Length - 4);
            }

            Match m = OwnerRepoRegex.Match(trimmed);
            if (!m.Success) return false;
            ownerRepo = Uri.EscapeDataString(m.Groups[1].Value) + "/" + Uri.EscapeDataString(m.Groups[2].Value);
            return true;
        }

        public static UpdateCheckResult CheckLatestRelease(string repo, string currentVersion, AppConfig cfg)
        {
            UpdateCheckResult res = new UpdateCheckResult();
            string normalizedRepo;
            if (!TryNormalizeOwnerRepo(repo, out normalizedRepo))
            {
                res.Error = "Configure Update Repo as 'owner/repo' in Settings first.";
                return res;
            }
            try
            {
                string apiRoot = (GitHubReleaseResolver.GitHubApiBase ?? "https://api.github.com").TrimEnd('/');
                string url = string.Format("{0}/repos/{1}/releases/latest", apiRoot, normalizedRepo);
                HttpWebRequest req = ShareResolverRegistry.CreateResolverRequest(url, "GET", cfg);
                req.Accept = "application/vnd.github+json";
                string json = ShareResolverRegistry.ReadTextResponse(req);
                JavaScriptSerializer ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                Dictionary<string, object> rel = ser.Deserialize<Dictionary<string, object>>(json);
                if (rel == null)
                {
                    res.Error = "Empty release payload.";
                    return res;
                }
                string tag = rel.ContainsKey("tag_name") && rel["tag_name"] != null ? rel["tag_name"].ToString() : "";
                res.LatestVersion = tag.TrimStart('v', 'V');
                res.ReleaseNotesUrl = rel.ContainsKey("html_url") && rel["html_url"] != null ? rel["html_url"].ToString() : "";
                res.UpdateAvailable = CompareVersions(res.LatestVersion, currentVersion) > 0;

                object assetsObj;
                if (rel.TryGetValue("assets", out assetsObj))
                {
                    System.Collections.ArrayList arr = assetsObj as System.Collections.ArrayList;
                    if (arr != null)
                    {
                        string fallbackUrl = null;
                        string fallbackSha = null;
                        foreach (object elem in arr)
                        {
                            Dictionary<string, object> a = elem as Dictionary<string, object>;
                            if (a == null) continue;
                            string name = a.ContainsKey("name") && a["name"] != null ? a["name"].ToString() : "";
                            string dl = a.ContainsKey("browser_download_url") && a["browser_download_url"] != null ? a["browser_download_url"].ToString() : "";
                            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(dl))
                                continue;

                            string dig = a.ContainsKey("digest") && a["digest"] != null ? a["digest"].ToString() : "";
                            string parsedSha = null;
                            if (!string.IsNullOrWhiteSpace(dig))
                            {
                                HashExpectation he = HashExpectation.Parse(dig, "server");
                                if (he != null) parsedSha = he.ToStorageString();
                            }

                            if (name.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                res.SetupDownloadUrl = dl;
                                res.ExpectedSha256 = parsedSha;
                                break;
                            }
                            if (fallbackUrl == null)
                            {
                                fallbackUrl = dl;
                                fallbackSha = parsedSha;
                            }
                        }
                        if (string.IsNullOrEmpty(res.SetupDownloadUrl) && !string.IsNullOrEmpty(fallbackUrl))
                        {
                            res.SetupDownloadUrl = fallbackUrl;
                            res.ExpectedSha256 = fallbackSha;
                        }
                    }
                }
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                return res;
            }
        }
    }
}
