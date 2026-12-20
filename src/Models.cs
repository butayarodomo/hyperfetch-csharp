using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyProduct("Hyperfetch")]
[assembly: System.Reflection.AssemblyVersion("1.3.3.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.3.3.0")]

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

        private static readonly HashSet<string> BinaryNonHtmlExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".rar", ".zip", ".7z", ".exe", ".msi", ".msu", ".iso", ".img", ".bin", ".dat",
            ".mkv", ".mp4", ".avi", ".mov", ".mp3", ".flac", ".pdf",
            ".gz", ".gzip", ".tar", ".bz2", ".xz", ".zst", ".apk", ".dmg", ".cab", ".dll", ".sys"
        };

        public static bool IsBinaryNonHtmlExtension(string ext)
        {
            return !string.IsNullOrEmpty(ext) && BinaryNonHtmlExtensions.Contains(ext);
        }

        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            uint[] table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = ((c & 1) != 0) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                table[i] = c;
            }
            return table;
        }

        public static uint UpdateCrc32(uint crc, byte[] data, int offset, int count)
        {
            uint[] table = CrcTable;
            for (int i = 0; i < count; i++)
                crc = table[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        public static uint ComputeCrc32(byte[] data, int offset, int count)
        {
            return UpdateCrc32(0xFFFFFFFFu, data, offset, count) ^ 0xFFFFFFFFu;
        }

        private static bool MatchesMagic(byte[] buf, int len, byte[] magic)
        {
            if (len < magic.Length) return false;
            for (int i = 0; i < magic.Length; i++)
            {
                if (buf[i] != magic[i]) return false;
            }
            return true;
        }

        private static readonly byte[] Magic7z = new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C };
        private static readonly byte[] MagicZipLocal = new byte[] { 0x50, 0x4B, 0x03, 0x04 };
        private static readonly byte[] MagicRar5 = new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00 };
        private static readonly byte[] MagicRar4 = new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00 };

        private static bool LooksLikeHtmlDocument(FileStream fs, long length)
        {
            int headTake = (int)Math.Min(length, 2048L);
            if (headTake < 5) return false;
            fs.Seek(0, SeekOrigin.Begin);
            byte[] headBuf = new byte[headTake];
            int headRead = 0;
            while (headRead < headTake)
            {
                int n = fs.Read(headBuf, headRead, headTake - headRead);
                if (n <= 0) break;
                headRead += n;
            }
            if (headRead < 5) return false;

            int start = 0;
            if (headRead >= 3 && headBuf[0] == 0xEF && headBuf[1] == 0xBB && headBuf[2] == 0xBF)
                start = 3;

            string prefix = Encoding.UTF8.GetString(headBuf, start, headRead - start).TrimStart();
            while (prefix.StartsWith("<!--", StringComparison.Ordinal))
            {
                int closeComment = prefix.IndexOf("-->", 4, StringComparison.Ordinal);
                if (closeComment < 0) break;
                prefix = prefix.Substring(closeComment + 3).TrimStart();
            }
            if (prefix.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            {
                int closeXml = prefix.IndexOf("?>", 5, StringComparison.Ordinal);
                if (closeXml >= 0) prefix = prefix.Substring(closeXml + 2).TrimStart();
            }
            bool hasHtmlStart =
                prefix.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) ||
                prefix.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
                prefix.StartsWith("<head", StringComparison.OrdinalIgnoreCase);
            if (!hasHtmlStart) return false;

            int sampleLen = (int)Math.Min(length, 65536L);
            byte[] sampleBuf = new byte[sampleLen];
            fs.Seek(Math.Max(0L, length - sampleLen), SeekOrigin.Begin);
            int sampleRead = 0;
            while (sampleRead < sampleLen)
            {
                int n = fs.Read(sampleBuf, sampleRead, sampleLen - sampleRead);
                if (n <= 0) break;
                sampleRead += n;
            }
            string tail = Encoding.UTF8.GetString(sampleBuf, 0, sampleRead);
            if (tail.IndexOf("</html>", StringComparison.OrdinalIgnoreCase) >= 0 ||
                tail.IndexOf("</body>", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            if (length > 65536L)
            {
                fs.Seek(0, SeekOrigin.Begin);
                sampleRead = 0;
                while (sampleRead < sampleLen)
                {
                    int n = fs.Read(sampleBuf, sampleRead, sampleLen - sampleRead);
                    if (n <= 0) break;
                    sampleRead += n;
                }
                string headText = Encoding.UTF8.GetString(sampleBuf, 0, sampleRead);
                if (headText.IndexOf("</html>", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    headText.IndexOf("</body>", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            return false;
        }

        private static bool Validate7zArchive(FileStream fs, long length, out string problem)
        {
            problem = null;
            if (length < 32)
            {
                problem = "7z archive is truncated: file is smaller than the 32-byte header.";
                return false;
            }
            fs.Seek(0, SeekOrigin.Begin);
            byte[] h = new byte[32];
            if (fs.Read(h, 0, 32) != 32)
            {
                problem = "7z archive is truncated: unable to read start header.";
                return false;
            }
            uint expectedCrc = BitConverter.ToUInt32(h, 8);
            uint actualCrc = ComputeCrc32(h, 12, 20);
            if (actualCrc != expectedCrc)
            {
                problem = "7z archive header is corrupted (CRC mismatch). Download the file again.";
                return false;
            }
            ulong nextOffset = BitConverter.ToUInt64(h, 12);
            ulong nextSize = BitConverter.ToUInt64(h, 20);
            ulong avail = (ulong)(length - 32);
            if (nextOffset > avail || nextSize > avail - nextOffset)
            {
                problem = "7z archive is truncated: end header extends past end of file.";
                return false;
            }
            return true;
        }

        private static bool ValidateZipArchive(FileStream fs, long length, out string problem)
        {
            problem = null;
            if (length < 30) return true; // smaller than a 30-byte ZIP local file header (synthetic stub)
            int tailLen = (int)Math.Min(length, 65557L);
            byte[] tail = new byte[tailLen];
            fs.Seek(length - tailLen, SeekOrigin.Begin);
            int read = 0;
            while (read < tailLen)
            {
                int n = fs.Read(tail, read, tailLen - read);
                if (n <= 0) break;
                read += n;
            }
            for (int i = read - 22; i >= 0; i--)
            {
                if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                {
                    ushort commentLen = BitConverter.ToUInt16(tail, i + 20);
                    if (i + 22 + commentLen > read)
                        continue;
                    uint cdSize = BitConverter.ToUInt32(tail, i + 12);
                    uint cdOffset = BitConverter.ToUInt32(tail, i + 16);
                    if (cdSize != 0xFFFFFFFFu && cdOffset != 0xFFFFFFFFu)
                    {
                        if ((long)cdOffset + (long)cdSize > length)
                        {
                            problem = "ZIP archive is truncated or corrupted: central directory extends past end of file.";
                            return false;
                        }
                    }
                    return true;
                }
            }
            problem = "ZIP archive is truncated or corrupted: missing/invalid End of Central Directory.";
            return false;
        }

        private static bool ValidateRarArchive(FileStream fs, long length, byte[] head, int headRead, out string problem)
        {
            problem = null;
            if (MatchesMagic(head, headRead, MagicRar5))
            {
                if (length < 20 || headRead < 20)
                {
                    problem = "RAR5 archive is truncated: file header is incomplete.";
                    return false;
                }
                uint expectedCrc = BitConverter.ToUInt32(head, 8);
                int pos = 12;
                long headerSize = 0;
                int shift = 0;
                bool vintDone = false;
                while (pos < headRead && pos < 22)
                {
                    byte b = head[pos++];
                    headerSize |= (long)(b & 0x7F) << shift;
                    if ((b & 0x80) == 0)
                    {
                        vintDone = true;
                        break;
                    }
                    shift += 7;
                }
                if (!vintDone || headerSize <= 0 || headerSize > 65536 || (long)pos + headerSize > length)
                {
                    problem = "RAR5 archive header is truncated or invalid.";
                    return false;
                }
                int totalNeeded = pos + (int)headerSize;
                byte[] hbuf = head;
                if (totalNeeded > headRead)
                {
                    hbuf = new byte[totalNeeded];
                    fs.Seek(0, SeekOrigin.Begin);
                    int r = 0;
                    while (r < totalNeeded)
                    {
                        int n = fs.Read(hbuf, r, totalNeeded - r);
                        if (n <= 0)
                        {
                            problem = "RAR5 archive header is truncated.";
                            return false;
                        }
                        r += n;
                    }
                }
                uint actualCrc = ComputeCrc32(hbuf, 12, totalNeeded - 12);
                if (actualCrc != expectedCrc)
                {
                    problem = "RAR5 archive header is corrupted (CRC mismatch). Download the file again.";
                    return false;
                }
                return true;
            }

            if (MatchesMagic(head, headRead, MagicRar4))
            {
                if (length < 20 || headRead < 20)
                {
                    problem = "RAR archive is truncated: file header is incomplete.";
                    return false;
                }
                ushort expectedCrc16 = BitConverter.ToUInt16(head, 7);
                ushort headerSize = BitConverter.ToUInt16(head, 12);
                if (headerSize < 7 || 7L + headerSize > length)
                {
                    problem = "RAR archive header is truncated or invalid.";
                    return false;
                }
                int totalNeeded = 7 + headerSize;
                byte[] hbuf = head;
                if (totalNeeded > headRead)
                {
                    hbuf = new byte[totalNeeded];
                    fs.Seek(0, SeekOrigin.Begin);
                    int r = 0;
                    while (r < totalNeeded)
                    {
                        int n = fs.Read(hbuf, r, totalNeeded - r);
                        if (n <= 0)
                        {
                            problem = "RAR archive header is truncated.";
                            return false;
                        }
                        r += n;
                    }
                }
                uint crc32 = ComputeCrc32(hbuf, 9, totalNeeded - 9);
                ushort actualCrc16 = (ushort)(crc32 & 0xFFFFu);
                if (actualCrc16 != expectedCrc16)
                {
                    problem = "RAR archive header is corrupted (CRC mismatch). Download the file again.";
                    return false;
                }
                return true;
            }

            return true;
        }

        /// <summary>
        /// Returns false with a reason only when the file is provably broken: an HTML page
        /// saved as a binary download, an archive with magic bytes whose header/directory
        /// fails structural/CRC checks, or a PE whose headers describe data beyond EOF.
        /// Files without matching magic (e.g. synthetic test blobs) are left untouched.
        /// </summary>
        public static bool ValidateCompletedBinary(string path, out string problem)
        {
            return ValidateCompletedBinary(path, path, out problem);
        }

        public static bool ValidateCompletedBinary(string actualPath, string logicalPathForExt, out string problem)
        {
            problem = null;

            string ext = Path.GetExtension(logicalPathForExt ?? actualPath ?? "");
            if (string.IsNullOrEmpty(ext)) return true;
            if (string.IsNullOrEmpty(actualPath) || !File.Exists(actualPath)) return true;

            bool isPeExt = PortableExecutableExtensions.Contains(ext);
            bool isBinaryExt = BinaryNonHtmlExtensions.Contains(ext);
            if (!isPeExt && !isBinaryExt) return true;

            try
            {
                using (FileStream fs = new FileStream(actualPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long length = fs.Length;
                    if (isBinaryExt && LooksLikeHtmlDocument(fs, length))
                    {
                        problem = "Downloaded file is an HTML webpage instead of the expected binary file (" + Path.GetFileName(logicalPathForExt ?? actualPath) + ").";
                        return false;
                    }

                    if (ext.Equals(".7z", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".rar", StringComparison.OrdinalIgnoreCase))
                    {
                        int headLen = (int)Math.Min(length, 256L);
                        byte[] archHead = new byte[headLen];
                        fs.Seek(0, SeekOrigin.Begin);
                        int archRead = 0;
                        while (archRead < headLen)
                        {
                            int n = fs.Read(archHead, archRead, headLen - archRead);
                            if (n <= 0) break;
                            archRead += n;
                        }

                        if (ext.Equals(".7z", StringComparison.OrdinalIgnoreCase) && MatchesMagic(archHead, archRead, Magic7z))
                        {
                            return Validate7zArchive(fs, length, out problem);
                        }
                        if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) && MatchesMagic(archHead, archRead, MagicZipLocal))
                        {
                            return ValidateZipArchive(fs, length, out problem);
                        }
                        if (ext.Equals(".rar", StringComparison.OrdinalIgnoreCase) &&
                            (MatchesMagic(archHead, archRead, MagicRar5) || MatchesMagic(archHead, archRead, MagicRar4)))
                        {
                            return ValidateRarArchive(fs, length, archHead, archRead, out problem);
                        }
                        return true;
                    }

                    if (!isPeExt) return true;
                    if (length < 0x40) return true;

                    fs.Seek(0, SeekOrigin.Begin);
                    byte[] head = new byte[0x40];
                    if (fs.Read(head, 0, head.Length) != head.Length) return true;
                    if (head[0] != 'M' || head[1] != 'Z') return true;   // not a PE: leave it alone

                    int peOffset = BitConverter.ToInt32(head, 0x3C);
                    if (peOffset <= 0 || peOffset > length - 24) return true;   // unparsable: accept

                    fs.Seek(peOffset, SeekOrigin.Begin);
                    byte[] header = new byte[24];
                    if (fs.Read(header, 0, header.Length) != header.Length) return true;
                    if (!(header[0] == 'P' && header[1] == 'E' && header[2] == 0 && header[3] == 0)) return true;

                    int sectionCount = BitConverter.ToUInt16(header, 6);
                    int optionalHeaderSize = BitConverter.ToUInt16(header, 20);
                    if (sectionCount <= 0 || sectionCount > 96) return true;

                    long optionalHeaderOffset = (long)peOffset + 24;
                    long sectionTableOffset = optionalHeaderOffset + optionalHeaderSize;
                    long declaredEnd = sectionTableOffset;

                    if (optionalHeaderSize >= 136 && optionalHeaderOffset <= length - optionalHeaderSize)
                    {
                        byte[] optBuf = new byte[Math.Min(optionalHeaderSize, 160)];
                        fs.Seek(optionalHeaderOffset, SeekOrigin.Begin);
                        if (fs.Read(optBuf, 0, optBuf.Length) == optBuf.Length)
                        {
                            ushort magic = BitConverter.ToUInt16(optBuf, 0);
                            int certDirOffset = (magic == 0x20B) ? 144 : ((magic == 0x10B) ? 128 : -1);
                            if (certDirOffset > 0 && certDirOffset + 8 <= optBuf.Length)
                            {
                                uint certFileOffset = BitConverter.ToUInt32(optBuf, certDirOffset);
                                uint certSize = BitConverter.ToUInt32(optBuf, certDirOffset + 4);
                                if (certFileOffset > 0 && certSize > 0)
                                {
                                    long certEnd = (long)certFileOffset + (long)certSize;
                                    if (certEnd > declaredEnd) declaredEnd = certEnd;
                                }
                            }
                        }
                    }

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
        public const string Version = "1.3.3";
        public const int DefaultPort = 10014;
        public const int DefaultConnections = 8;
        public const string ShowWindowEventName = "Local\\HyperFetch_ShowWindow_Event";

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

    public static class DownloadStatus
    {
        public const string Queued = "Queued";
        public const string Connecting = "Connecting";
        public const string Downloading = "Downloading";
        public const string Verifying = "Verifying";
        public const string Paused = "Paused";
        public const string Completed = "Completed";
        public const string Error = "Error";
    }

    public static class SegmentStatus
    {
        public const string Waiting = "Waiting";
        public const string Connecting = "Connecting";
        public const string Receiving = "Receiving";
        public const string Paused = "Paused";
        public const string Completed = "Completed";
        public const string Error = "Error";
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
            Status = SegmentStatus.Waiting;
        }

        [ScriptIgnore]
        public long DownloadedBytes
        {
            get { return Math.Max(0L, CurrentByte - StartByte); }
        }

        [ScriptIgnore]
        public long TotalBytes
        {
            get { return EndByte >= StartByte ? (EndByte - StartByte + 1L) : 0L; }
        }

        [ScriptIgnore]
        public long RemainingBytes
        {
            get { return Math.Max(0L, EndByte - CurrentByte + 1L); }
        }

        public SegmentState Clone()
        {
            return new SegmentState
            {
                Id = Id,
                StartByte = StartByte,
                CurrentByte = CurrentByte,
                EndByte = EndByte,
                Status = Status,
                SpeedBps = SpeedBps
            };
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

        /// <summary>When true, bytes are written to SavePath + ".hfpart" until verification succeeds.</summary>
        public bool UsePartFile { get; set; }

        /// <summary>Optional per-item speed cap in KB/s (0 = unlimited).</summary>
        public int SpeedLimitKbps { get; set; }

        /// <summary>Higher numbers start earlier when queued downloads wait for a concurrency slot.</summary>
        public int Priority { get; set; }

        /// <summary>Name of the share resolver that expanded this item, if any.</summary>
        public string ResolverName { get; set; }

        /// <summary>True when the URL is an HLS (.m3u8) playlist handled by HlsDownloader.</summary>
        public bool IsHlsStream { get; set; }

        /// <summary>Summary of post-download automation (Defender scan / archive extraction).</summary>
        public string PostActionStatus { get; set; }

        /// <summary>Runtime-only flag tracking items automatically paused outside the active schedule window.</summary>
        [ScriptIgnore]
        public bool PausedByScheduler { get; set; }

        /// <summary>Runtime-only guard ensuring post-download actions run at most once per completion.</summary>
        [ScriptIgnore]
        public bool PostActionsCompleted { get; set; }

        /// <summary>Shared synchronization lock protecting Segments and Headers across worker, UI, and persistence threads.</summary>
        internal readonly object SyncRoot = new object();

        public DownloadItem()
        {
            Id = Guid.NewGuid().ToString("N");
            Status = DownloadStatus.Queued;
            MaxConnections = 8;
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Segments = new List<SegmentState>();
            AddedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        }

        public double ProgressPercent
        {
            get
            {
                if (TotalBytes <= 0) return (Status == DownloadStatus.Completed || Status == DownloadStatus.Verifying) ? 100.0 : 0.0;
                double pct = (double)DownloadedBytes * 100.0 / (double)TotalBytes;
                return Math.Max(0.0, Math.Min(100.0, pct));
            }
        }

        [ScriptIgnore]
        public string MetaFilePath
        {
            get { return string.IsNullOrEmpty(SavePath) ? SavePath : (SavePath + ".hyperfetch.json"); }
        }

        [ScriptIgnore]
        public string PartFilePath
        {
            get { return string.IsNullOrEmpty(SavePath) ? SavePath : (SavePath + ".hfpart"); }
        }

        /// <summary>
        /// Builds an isolated, thread-safe deep snapshot of this DownloadItem (including Segments and Headers)
        /// for JSON persistence or SSE/API serialization so serializers never race with worker mutations.
        /// </summary>
        public DownloadItem CreatePersistenceSnapshot(IDictionary<int, long> flushedBytesBySegment = null)
        {
            lock (SyncRoot)
            {
                DownloadItem snap = new DownloadItem
                {
                    Id = Id,
                    Url = Url,
                    SourceUrl = SourceUrl,
                    FileName = FileName,
                    SavePath = SavePath,
                    Category = Category,
                    TotalBytes = TotalBytes,
                    DownloadedBytes = DownloadedBytes,
                    SupportsRange = SupportsRange,
                    Status = Status,
                    ErrorMessage = ErrorMessage,
                    SpeedBps = SpeedBps,
                    MaxConnections = MaxConnections,
                    AddedAt = AddedAt,
                    CompletedAt = CompletedAt,
                    ActiveSeconds = ActiveSeconds,
                    ExpectedHash = ExpectedHash,
                    ExpectedHashSource = ExpectedHashSource,
                    Sha256 = Sha256,
                    ETag = ETag,
                    LastModified = LastModified,
                    RestartReason = RestartReason,
                    AdaptiveConnections = AdaptiveConnections,
                    ServerIp = ServerIp,
                    ServerLocation = ServerLocation,
                    LatencyMs = LatencyMs,
                    UsePartFile = UsePartFile,
                    SpeedLimitKbps = SpeedLimitKbps,
                    Priority = Priority,
                    ResolverName = ResolverName,
                    IsHlsStream = IsHlsStream,
                    PostActionStatus = PostActionStatus,
                    Headers = Headers != null
                        ? new Dictionary<string, string>(Headers, StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                    Segments = new List<SegmentState>(Segments != null ? Segments.Count : 0)
                };

                if (Segments != null && Segments.Count > 0)
                {
                    long sum = 0;
                    for (int i = 0; i < Segments.Count; i++)
                    {
                        SegmentState s = Segments[i];
                        if (s == null) continue;
                        long current = s.CurrentByte;
                        if (flushedBytesBySegment != null)
                        {
                            long flushedPos;
                            if (flushedBytesBySegment.TryGetValue(s.Id, out flushedPos))
                                current = Math.Max(s.StartByte, Math.Min(s.CurrentByte, flushedPos));
                        }
                        if (s.EndByte >= s.StartByte && current > s.EndByte + 1)
                            current = s.EndByte + 1;
                        sum += Math.Max(0L, current - s.StartByte);
                        snap.Segments.Add(new SegmentState
                        {
                            Id = s.Id,
                            StartByte = s.StartByte,
                            CurrentByte = current,
                            EndByte = s.EndByte,
                            Status = s.Status,
                            SpeedBps = s.SpeedBps
                        });
                    }
                    if (flushedBytesBySegment != null)
                    {
                        snap.DownloadedBytes = sum;
                    }
                }
                return snap;
            }
        }
    }

    public class HostRule
    {
        public string HostPattern { get; set; }
        public int MaxConnections { get; set; }
        public int SpeedLimitKbps { get; set; }
        public string ProxyUrl { get; set; }
        public string AuthHeader { get; set; }

        public HostRule()
        {
            HostPattern = "";
            ProxyUrl = "";
            AuthHeader = "";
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
        /// Parses user input for Speed Limit into KB/s (0 = Unlimited, -1 = invalid).
        /// </summary>
        public static int ParseSpeedLimitKbps(string rawText, bool isMbUnit)
        {
            return ParseSpeedLimitKbps(rawText, isMbUnit ? 1 : 0);
        }

        /// <summary>
        /// Parses user input for Speed Limit into KB/s (unitMode: 0=KB/s, 1=MB/s, 2=Mbps).
        /// </summary>
        public static int ParseSpeedLimitKbps(string rawText, int unitMode)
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
            double kbpsDouble;
            if (unitMode == 1)
                kbpsDouble = parsed * 1024.0;
            else if (unitMode == 2)
                kbpsDouble = (parsed * 1000000.0) / 8.0 / 1024.0;
            else
                kbpsDouble = parsed;
            if (kbpsDouble > 1000000.0) kbpsDouble = 1000000.0;
            int kbps = (int)Math.Round(kbpsDouble);
            return Math.Max(1, Math.Min(1000000, kbps));
        }

        public static string FormatSpeedConversionHint(int kbps)
        {
            if (kbps < 0) return "Enter a valid number in Mbps (0 = Unlimited).";
            if (kbps == 0) return "Unlimited (no max cap).";
            double mbps = Math.Round(((double)kbps * 1024.0 * 8.0) / 1000000.0, 2);
            return string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "Max cap: {0:0.##} Mbps  (0 = Unlimited)",
                mbps);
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
        public string SpeedLimitUnit { get; set; }
        public string ThemeMode { get; set; }
        public bool AskBeforeCapture { get; set; }

        /// <summary>Proxy used to reach api.gofile.io, "http://user:pass@host:port". Some ISPs
        /// (Indonesian ones included) drop that host outright while the store hosts that serve
        /// the bytes stay reachable, so the proxy is needed for the listing call.</summary>
        public string ProxyUrl { get; set; }

        /// <summary>Send every request through ProxyUrl instead of only Gofile API calls.</summary>
        public bool ProxyForAllRequests { get; set; }

        public int MaxConcurrentDownloads { get; set; }
        public bool UseTempPartFile { get; set; }
        public string BridgeAuthToken { get; set; }
        public bool UseSystemProxy { get; set; }
        public List<HostRule> HostRules { get; set; }
        public bool ClipboardMonitorEnabled { get; set; }
        public bool SchedulerEnabled { get; set; }
        public int ScheduleStartHour { get; set; }
        public int ScheduleEndHour { get; set; }
        public int ScheduleSpeedLimitKbps { get; set; }
        public bool AutoExtractArchives { get; set; }
        public bool DefenderScanOnComplete { get; set; }
        public string PostQueueAction { get; set; }
        public string UpdateRepo { get; set; }
        public Dictionary<string, string> CategoryFolders { get; set; }
        public Dictionary<string, string> CategoryExtensions { get; set; }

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
            CapturedExtensions = "00* 3GP 7Z AAC ACE AIF APK ARJ ASF AVI BIN BZ2 DAT DMG DOC DOCX EXE GZ GZIP IMG ISO LZH M4A M4V MKV MOV MP3 MP4 MPA MPE MPEG MPG MSI MSU OGG OGV PDF PLJ PPS PPT PPTX QT R0* R1* RA RAR RM RMVB SEA SIT SITX TAR TIF TIFF WAV WMA WMV Z ZIP ZST";
            ExcludedHosts = "web.telegram.org webk.telegram.org webz.telegram.org web.whatsapp.com";
            SpeedLimitKbps = 0;
            SpeedLimitUnit = "Mbps";
            ThemeMode = "Dark";
            ProxyUrl = "";
            ProxyForAllRequests = false;
            MaxConcurrentDownloads = 3;
            UseTempPartFile = true;
            BridgeAuthToken = "";
            UseSystemProxy = false;
            HostRules = new List<HostRule>();
            ClipboardMonitorEnabled = false;
            SchedulerEnabled = false;
            ScheduleStartHour = 0;
            ScheduleEndHour = 6;
            ScheduleSpeedLimitKbps = 0;
            AutoExtractArchives = false;
            DefenderScanOnComplete = false;
            PostQueueAction = "None";
            UpdateRepo = "";
            CategoryFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            CategoryExtensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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
            return GetCategory(fileName, null);
        }

        public static string GetCategory(string fileName, AppConfig config)
        {
            string ext = Path.GetExtension(fileName ?? "");
            if (string.IsNullOrEmpty(ext)) return "General";
            if (config != null && config.CategoryExtensions != null && config.CategoryExtensions.Count > 0)
            {
                string bare = ext.TrimStart('.').ToLowerInvariant();
                foreach (KeyValuePair<string, string> kv in config.CategoryExtensions)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value)) continue;
                    string[] parts = kv.Value.Split(new char[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string p = parts[i].Trim().TrimStart('.').ToLowerInvariant();
                        if (p == bare) return kv.Key.Trim();
                    }
                }
            }
            if (CompressedExt.Contains(ext)) return "Compressed";
            if (ProgramsExt.Contains(ext)) return "Programs";
            if (VideoExt.Contains(ext)) return "Video";
            if (MusicExt.Contains(ext)) return "Music";
            if (DocsExt.Contains(ext)) return "Documents";
            return "General";
        }

        public static string ResolveCategoryFolder(string category, AppConfig config)
        {
            string baseDir = (config != null && !string.IsNullOrWhiteSpace(config.BaseDownloadDir))
                ? config.BaseDownloadDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "HyperFetch");
            string cat = string.IsNullOrWhiteSpace(category) ? "General" : category.Trim();
            if (config != null && config.CategoryFolders != null)
            {
                string custom;
                if (config.CategoryFolders.TryGetValue(cat, out custom) && !string.IsNullOrWhiteSpace(custom))
                    return custom.Trim();
            }
            return Path.Combine(baseDir, cat);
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
            double mbps = (bps * 8.0) / 1000000.0;
            return string.Format("{0:0.00} Mbps", mbps);
        }

        public static string FormatSpeedLimitMbpsValue(int kbps)
        {
            if (kbps <= 0) return "0";
            double mbps = Math.Round(((double)kbps * 1024.0 * 8.0) / 1000000.0, 2);
            return mbps.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string FormatSpeedLimitMbps(int kbps)
        {
            if (kbps <= 0) return "Unlimited";
            return FormatSpeedLimitMbpsValue(kbps) + " Mbps";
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

        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "download.bin";

            StringBuilder sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c < 32 || Array.IndexOf(InvalidFileNameChars, c) >= 0)
                    sb.Append('_');
                else
                    sb.Append(c);
            }

            string clean = sb.ToString().Trim().TrimEnd('.', ' ');
            if (string.IsNullOrEmpty(clean) || clean == "." || clean == "..")
                return "download.bin";

            string stem = Path.GetFileNameWithoutExtension(clean);
            string ext = Path.GetExtension(clean) ?? "";
            if (!string.IsNullOrEmpty(stem) && ReservedDeviceNames.Contains(stem))
            {
                stem = "_" + stem;
                clean = stem + ext;
            }

            if (clean.Length > 160)
            {
                if (ext.Length > 24) ext = ext.Substring(0, 24);
                int maxStem = Math.Max(1, 160 - ext.Length);
                if (stem.Length > maxStem)
                    stem = stem.Substring(0, maxStem).TrimEnd('.', ' ');
                if (string.IsNullOrEmpty(stem)) stem = "download";
                clean = stem + ext;
            }

            return string.IsNullOrEmpty(clean) ? "download.bin" : clean;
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

        private static bool WriteTextAtomic(string targetPath, string content, int maxAttempts = 3)
        {
            if (string.IsNullOrEmpty(targetPath)) return false;
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                try { Directory.CreateDirectory(dir); } catch { }
            }
            string tmp = targetPath + ".tmp";

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (StreamWriter writer = new StreamWriter(fs, Utf8NoBom))
                    {
                        writer.Write(content ?? "");
                        writer.Flush();
                        fs.Flush(true);
                    }

                    if (File.Exists(targetPath))
                    {
                        string bakPath = targetPath + ".bak";
                        File.Replace(tmp, targetPath, bakPath, true);
                    }
                    else
                    {
                        File.Move(tmp, targetPath);
                    }
                    return true;
                }
                catch
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    if (attempt + 1 < maxAttempts)
                        System.Threading.Thread.Sleep(25 * (attempt + 1));
                }
            }
            return false;
        }

        public static string GenerateRandomToken()
        {
            byte[] buf = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            return FormatUtils.ToHex(buf);
        }

        private static bool TryLoadJsonWithBackup<T>(string primaryPath, out T result, out string rawJson, out bool recoveredFromBackup, out bool existedOnDisk) where T : class
        {
            result = null;
            rawJson = null;
            recoveredFromBackup = false;
            existedOnDisk = File.Exists(primaryPath);

            if (existedOnDisk)
            {
                try
                {
                    string json = File.ReadAllText(primaryPath);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        T parsed = CreateSerializer().Deserialize<T>(json);
                        if (parsed != null)
                        {
                            result = parsed;
                            rawJson = json;
                            return true;
                        }
                    }
                }
                catch { }
            }

            string bakPath = primaryPath + ".bak";
            if (File.Exists(bakPath))
            {
                try
                {
                    string bakJson = File.ReadAllText(bakPath);
                    if (!string.IsNullOrWhiteSpace(bakJson))
                    {
                        T parsedBak = CreateSerializer().Deserialize<T>(bakJson);
                        if (parsedBak != null)
                        {
                            result = parsedBak;
                            rawJson = bakJson;
                            recoveredFromBackup = true;
                            return true;
                        }
                    }
                }
                catch { }
            }

            string tmpPath = primaryPath + ".tmp";
            if (File.Exists(tmpPath))
            {
                try
                {
                    string tmpJson = File.ReadAllText(tmpPath);
                    if (!string.IsNullOrWhiteSpace(tmpJson))
                    {
                        T parsedTmp = CreateSerializer().Deserialize<T>(tmpJson);
                        if (parsedTmp != null)
                        {
                            result = parsedTmp;
                            rawJson = tmpJson;
                            recoveredFromBackup = true;
                            return true;
                        }
                    }
                }
                catch { }
            }

            return false;
        }

        public static AppConfig LoadConfig()
        {
            lock (SyncRoot)
            {
                AppConfig cfg;
                string json;
                bool recoveredFromBackup;
                bool existedOnDisk;
                if (TryLoadJsonWithBackup<AppConfig>(ConfigFilePath, out cfg, out json, out recoveredFromBackup, out existedOnDisk) && cfg != null)
                {
                    bool dirty = recoveredFromBackup;
                    cfg.DefaultConnections = cfg.DefaultConnections <= 0
                        ? AppConstants.DefaultConnections
                        : Math.Max(1, Math.Min(32, cfg.DefaultConnections));
                    cfg.MaxConcurrentDownloads = cfg.MaxConcurrentDownloads <= 0
                        ? 3
                        : Math.Max(1, Math.Min(16, cfg.MaxConcurrentDownloads));
                    if (cfg.ServerPort <= 0 || cfg.ServerPort > 65535)
                    {
                        cfg.ServerPort = AppConstants.DefaultPort;
                        dirty = true;
                    }
                    if (json.IndexOf("\"UseTempPartFile\"", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        cfg.UseTempPartFile = true;
                        dirty = true;
                    }
                    if (string.IsNullOrWhiteSpace(cfg.BridgeAuthToken))
                    {
                        cfg.BridgeAuthToken = GenerateRandomToken();
                        dirty = true;
                    }
                    if (cfg.HostRules == null) cfg.HostRules = new List<HostRule>();
                    if (cfg.CategoryFolders == null)
                        cfg.CategoryFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    else
                        cfg.CategoryFolders = new Dictionary<string, string>(cfg.CategoryFolders, StringComparer.OrdinalIgnoreCase);
                    if (cfg.CategoryExtensions == null)
                        cfg.CategoryExtensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    else
                        cfg.CategoryExtensions = new Dictionary<string, string>(cfg.CategoryExtensions, StringComparer.OrdinalIgnoreCase);
                    if (string.IsNullOrWhiteSpace(cfg.PostQueueAction)) cfg.PostQueueAction = "None";
                    cfg.ScheduleStartHour = Math.Max(0, Math.Min(23, cfg.ScheduleStartHour));
                    cfg.ScheduleEndHour = Math.Max(0, Math.Min(23, cfg.ScheduleEndHour));
                    if (cfg.SpeedLimitKbps < 0) cfg.SpeedLimitKbps = 0;
                    if (!string.IsNullOrWhiteSpace(cfg.ProxyUrl) && !cfg.ProxyForAllRequests)
                    {
                        cfg.ProxyForAllRequests = true;
                        dirty = true;
                    }
                    if (cfg.SpeedLimitUnit != "Mbps")
                    {
                        cfg.SpeedLimitUnit = "Mbps";
                        dirty = true;
                    }
                    if (cfg.ScheduleSpeedLimitKbps < 0) cfg.ScheduleSpeedLimitKbps = 0;
                    if (dirty) SaveConfig(cfg);
                    return cfg;
                }

                if (existedOnDisk)
                {
                    try { File.Copy(ConfigFilePath, ConfigFilePath + ".corrupt", true); } catch { }
                }

                AppConfig def = new AppConfig();
                def.BridgeAuthToken = GenerateRandomToken();
                SaveConfig(def);
                return def;
            }
        }

        public static void SaveConfig(AppConfig config)
        {
            if (config == null) return;
            lock (SyncRoot)
            {
                try
                {
                    string json = CreateSerializer().Serialize(config);
                    WriteTextAtomic(ConfigFilePath, json);
                }
                catch { }
            }
        }

        private static void NormalizeDeserializedItem(DownloadItem item)
        {
            if (item == null) return;
            if (string.IsNullOrWhiteSpace(item.Id))
                item.Id = Guid.NewGuid().ToString("N");
            item.Headers = item.Headers != null
                ? new Dictionary<string, string>(item.Headers, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            List<SegmentState> cleanSegs = new List<SegmentState>();
            if (item.Segments != null)
            {
                for (int i = 0; i < item.Segments.Count; i++)
                {
                    if (item.Segments[i] != null)
                        cleanSegs.Add(item.Segments[i]);
                }
            }
            item.Segments = cleanSegs;

            if (string.IsNullOrWhiteSpace(item.Category))
                item.Category = FormatUtils.GetCategory(item.FileName);
            if (item.MaxConnections <= 0)
                item.MaxConnections = AppConstants.DefaultConnections;
        }

        public static bool TryHydrateFromSidecarMeta(DownloadItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.SavePath)) return false;
            if (item.Status == DownloadStatus.Completed) return false;

            string metaPath = item.MetaFilePath;
            if (string.IsNullOrEmpty(metaPath) || !File.Exists(metaPath)) return false;

            try
            {
                string metaJson = File.ReadAllText(metaPath);
                DownloadItem meta = CreateSerializer().Deserialize<DownloadItem>(metaJson);
                if (meta == null) return false;
                NormalizeDeserializedItem(meta);

                bool sameItem =
                    (!string.IsNullOrEmpty(meta.Id) && string.Equals(meta.Id, item.Id, StringComparison.Ordinal)) ||
                    (!string.IsNullOrEmpty(meta.Url) && string.Equals(meta.Url, item.Url, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(meta.SourceUrl) && !string.IsNullOrEmpty(item.SourceUrl) &&
                     string.Equals(meta.SourceUrl, item.SourceUrl, StringComparison.OrdinalIgnoreCase));
                if (!sameItem) return false;

                bool metaHasBetterProgress =
                    meta.DownloadedBytes > item.DownloadedBytes ||
                    (item.Segments.Count == 0 && meta.Segments.Count > 0);
                if (!metaHasBetterProgress) return false;

                lock (item.SyncRoot)
                {
                    if (meta.TotalBytes > 0) item.TotalBytes = meta.TotalBytes;
                    item.DownloadedBytes = meta.DownloadedBytes;
                    item.SupportsRange = meta.SupportsRange;
                    item.UsePartFile = meta.UsePartFile;
                    if (!string.IsNullOrEmpty(meta.ETag)) item.ETag = meta.ETag;
                    if (!string.IsNullOrEmpty(meta.LastModified)) item.LastModified = meta.LastModified;
                    if (!string.IsNullOrEmpty(meta.ExpectedHash) && string.IsNullOrEmpty(item.ExpectedHash))
                    {
                        item.ExpectedHash = meta.ExpectedHash;
                        item.ExpectedHashSource = meta.ExpectedHashSource;
                    }
                    if (meta.Segments.Count > 0)
                    {
                        item.Segments = meta.Segments;
                    }
                    if (item.Status == DownloadStatus.Queued && item.DownloadedBytes > 0)
                    {
                        item.Status = DownloadStatus.Paused;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static List<DownloadItem> LoadDownloads()
        {
            lock (SyncRoot)
            {
                List<DownloadItem> rawList;
                string json;
                bool recoveredFromBackup;
                bool existedOnDisk;
                if (TryLoadJsonWithBackup<List<DownloadItem>>(DownloadsFilePath, out rawList, out json, out recoveredFromBackup, out existedOnDisk) && rawList != null)
                {
                    List<DownloadItem> list = new List<DownloadItem>(rawList.Count);
                    for (int i = 0; i < rawList.Count; i++)
                    {
                        DownloadItem item = rawList[i];
                        if (item == null) continue;
                        NormalizeDeserializedItem(item);
                        TryHydrateFromSidecarMeta(item);

                        if (item.Status == DownloadStatus.Downloading ||
                            item.Status == DownloadStatus.Connecting ||
                            item.Status == DownloadStatus.Verifying)
                        {
                            item.Status = DownloadStatus.Paused;
                        }
                        item.SpeedBps = 0;
                        if (item.Segments != null)
                        {
                            for (int s = 0; s < item.Segments.Count; s++)
                            {
                                SegmentState seg = item.Segments[s];
                                if (seg == null) continue;
                                if (seg.Status == SegmentStatus.Receiving || seg.Status == SegmentStatus.Connecting)
                                    seg.Status = SegmentStatus.Paused;
                                seg.SpeedBps = 0;
                            }
                        }
                        list.Add(item);
                    }
                    if (recoveredFromBackup)
                    {
                        try { WriteTextAtomic(DownloadsFilePath, json); } catch { }
                    }
                    return list;
                }
                return new List<DownloadItem>();
            }
        }

        public static void SaveDownloads(List<DownloadItem> items)
        {
            if (items == null) return;
            List<DownloadItem> snapshots = new List<DownloadItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] != null)
                    snapshots.Add(items[i].CreatePersistenceSnapshot());
            }

            lock (SyncRoot)
            {
                try
                {
                    string json = CreateSerializer().Serialize(snapshots);
                    WriteTextAtomic(DownloadsFilePath, json);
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

            DownloadItem snapshot = item.CreatePersistenceSnapshot();
            string target = snapshot.MetaFilePath;
            if (string.IsNullOrEmpty(target)) return;

            try
            {
                string json = CreateSerializer().Serialize(snapshot);
                WriteTextAtomic(target, json, 3);
            }
            catch { }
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

        public static void DeleteDownloadFilesOnDisk(DownloadItem item)
        {
            if (item == null) return;
            DeleteItemMeta(item);
            try
            {
                if (!string.IsNullOrEmpty(item.PartFilePath) && File.Exists(item.PartFilePath))
                    File.Delete(item.PartFilePath);
            }
            catch { }
            try
            {
                if (!string.IsNullOrEmpty(item.SavePath) && File.Exists(item.SavePath))
                    File.Delete(item.SavePath);
            }
            catch { }
        }
    }
}
