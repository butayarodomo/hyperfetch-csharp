using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace HyperFetch
{
    /// <summary>
    /// Checksums supported for verification: the server's announced digest or a hash the
    /// user pasted. STRONG is preferred over weak when a server announces several.
    /// </summary>
    public enum HashAlgorithmKind
    {
        Crc32 = 0,
        Md5 = 1,
        Sha1 = 2,
        Sha256 = 3,
        Sha512 = 4
    }

    /// <summary>
    /// One expected digest, with the algorithm it belongs to. Parsed from a user string
    /// ("sha256:ab12…", "md5=…", or a bare hex digest whose length names the algorithm) or
    /// from a server response header (Digest, Repr-Digest, Content-MD5, x-goog-hash).
    /// </summary>
    public sealed class HashExpectation
    {
        public HashAlgorithmKind Algo;
        public byte[] Value;
        public string Source;

        public HashExpectation(HashAlgorithmKind algo, byte[] value, string source)
        {
            Algo = algo;
            Value = value;
            Source = source;
        }

        public string AlgoName
        {
            get
            {
                switch (Algo)
                {
                    case HashAlgorithmKind.Crc32: return "CRC32";
                    case HashAlgorithmKind.Md5: return "MD5";
                    case HashAlgorithmKind.Sha1: return "SHA-1";
                    case HashAlgorithmKind.Sha512: return "SHA-512";
                    default: return "SHA-256";
                }
            }
        }

        public string Hex
        {
            get { return Value == null ? "" : FileHasher.ToHex(Value); }
        }

        public string Label
        {
            get { return AlgoName + " " + Hex; }
        }

        /// <summary>Stable round-trip form for downloads.json ("sha256:ab12…").</summary>
        public string ToStorageString()
        {
            return AlgoToken(Algo) + ":" + Hex;
        }

        public static string AlgoToken(HashAlgorithmKind algo)
        {
            switch (algo)
            {
                case HashAlgorithmKind.Crc32: return "crc32";
                case HashAlgorithmKind.Md5: return "md5";
                case HashAlgorithmKind.Sha1: return "sha1";
                case HashAlgorithmKind.Sha512: return "sha512";
                default: return "sha256";
            }
        }

        public static int Strength(HashAlgorithmKind algo)
        {
            switch (algo)
            {
                case HashAlgorithmKind.Sha512: return 5;
                case HashAlgorithmKind.Sha256: return 4;
                case HashAlgorithmKind.Sha1: return 3;
                case HashAlgorithmKind.Md5: return 2;
                default: return 1;
            }
        }

        public static int DigestLength(HashAlgorithmKind algo)
        {
            switch (algo)
            {
                case HashAlgorithmKind.Crc32: return 4;
                case HashAlgorithmKind.Md5: return 16;
                case HashAlgorithmKind.Sha1: return 20;
                case HashAlgorithmKind.Sha512: return 64;
                default: return 32;
            }
        }

        public static bool TryAlgorithmFromName(string name, out HashAlgorithmKind algo)
        {
            algo = HashAlgorithmKind.Sha256;
            if (string.IsNullOrWhiteSpace(name)) return false;

            string n = name.Trim().Trim('"').ToLowerInvariant().Replace("-", "").Replace("_", "");
            switch (n)
            {
                case "crc32":
                case "crc":
                    algo = HashAlgorithmKind.Crc32; return true;
                case "md5":
                    algo = HashAlgorithmKind.Md5; return true;
                case "sha1":
                    algo = HashAlgorithmKind.Sha1; return true;
                case "sha256":
                case "sha2256":
                    algo = HashAlgorithmKind.Sha256; return true;
                case "sha512":
                    algo = HashAlgorithmKind.Sha512; return true;
            }
            return false;
        }

        private static readonly char[] SpaceTabStar = new char[] { ' ', '\t', '*' };
        private static readonly char[] SpaceTab = new char[] { ' ', '\t' };

        private static bool ResolveAlgorithm(HashAlgorithmKind? named, int digestLength, out HashAlgorithmKind algo)
        {
            if (named.HasValue)
            {
                algo = named.Value;
                return digestLength == DigestLength(algo);
            }

            switch (digestLength)
            {
                case 4: algo = HashAlgorithmKind.Crc32; return true;
                case 16: algo = HashAlgorithmKind.Md5; return true;
                case 20: algo = HashAlgorithmKind.Sha1; return true;
                case 32: algo = HashAlgorithmKind.Sha256; return true;
                case 64: algo = HashAlgorithmKind.Sha512; return true;
                default: algo = HashAlgorithmKind.Sha256; return false;
            }
        }

        /// <summary>
        /// A digest typed or pasted by the user: "sha256:ab…", "sha-256=ab…", a bare hex
        /// digest (length decides), optionally followed by a file name (`… *file.iso`).
        /// Returns null when the text cannot be read as a digest.
        /// </summary>
        public static HashExpectation Parse(string text, string source)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            string body = text.Trim();
            HashAlgorithmKind? named = null;

            int sep = body.IndexOf(':');
            int eq = body.IndexOf('=');
            if (eq >= 0 && (sep < 0 || eq < sep)) sep = eq;

            if (sep > 0)
            {
                string candidate = body.Substring(0, sep);
                HashAlgorithmKind parsed;
                if (TryAlgorithmFromName(candidate, out parsed))
                {
                    named = parsed;
                    body = body.Substring(sep + 1);
                }
            }

            string token = body.Trim();
            int space = token.IndexOfAny(SpaceTabStar);
            if (space >= 0) token = token.Substring(0, space);

            token = token.Trim().Trim(':').Trim('"').Trim();

            byte[] value = DecodeDigest(token);
            if (value == null) return null;

            HashAlgorithmKind algo;
            if (!ResolveAlgorithm(named, value.Length, out algo)) return null;

            return new HashExpectation(algo, value, source);
        }

        /// <summary>
        /// One name=value pair from a server header. Bare values (Content-MD5, and the
        /// md5/crc32c pairs of x-goog-hash) are decoded and typed by their length.
        /// </summary>
        public static HashExpectation FromHeaderValue(string headerName, string part, string source)
        {
            if (string.IsNullOrWhiteSpace(part)) return null;

            string text = part.Trim();
            HashAlgorithmKind? named = null;

            int eq = text.IndexOf('=');
            if (eq > 0)
            {
                HashAlgorithmKind parsed;
                if (TryAlgorithmFromName(text.Substring(0, eq), out parsed))
                {
                    named = parsed;
                    text = text.Substring(eq + 1);
                }
            }

            text = text.Trim().Trim(':').Trim('"');
            int space = text.IndexOfAny(SpaceTab);
            if (space >= 0) text = text.Substring(0, space);
            if (text.Length == 0) return null;

            byte[] value = DecodeDigest(text);
            if (value == null) return null;

            HashAlgorithmKind algo;
            if (!ResolveAlgorithm(named, value.Length, out algo)) return null;

            return new HashExpectation(algo, value, source);
        }

        private static int HexNibble(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        private static byte[] DecodeDigest(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;

            if ((token.Length & 1) == 0)
            {
                int byteLen = token.Length >> 1;
                byte[] raw = new byte[byteLen];
                bool allHex = true;
                for (int i = 0; i < byteLen; i++)
                {
                    int hi = HexNibble(token[i * 2]);
                    int lo = HexNibble(token[i * 2 + 1]);
                    if (hi < 0 || lo < 0)
                    {
                        allHex = false;
                        break;
                    }
                    raw[i] = (byte)((hi << 4) | lo);
                }
                if (allHex) return raw;
            }

            try
            {
                string b64 = token.Replace('-', '+').Replace('_', '/');
                int pad = b64.Length % 4;
                if (pad == 2) b64 += "==";
                else if (pad == 3) b64 += "=";
                else if (pad == 1) return null;
                return Convert.FromBase64String(b64);
            }
            catch { }

            return null;
        }
    }

    /// <summary>
    /// Reads whole-file digests that a server announces. Verifying one turns "the bytes
    /// arrived" into "the bytes are the file the server meant to send", which is the only
    /// check that catches content-level corruption (a duplicated head, an HTML error page
    /// saved as the download).
    /// </summary>
    public static class ServerDigest
    {
        private static readonly string[] HeaderNames = new string[]
        {
            "Repr-Digest", "Content-Digest", "Digest", "x-goog-hash", "Content-MD5", "Content-SHA256"
        };

        public static HashExpectation FromResponse(HttpWebResponse resp, out string rawHeader)
        {
            return FromResponse(resp, false, null, 0, out rawHeader);
        }

        public static HashExpectation FromResponse(HttpWebResponse resp, bool isPartial206, byte[] probeSample, int probeSampleLen, out string rawHeader)
        {
            rawHeader = null;
            if (resp == null) return null;

            HashExpectation best = null;

            foreach (string name in HeaderNames)
            {
                // RFC 9530 Content-Digest and RFC 2616 Content-MD5 on 206 Partial Content
                // describe the partial range payload, NOT the complete representation.
                if (isPartial206 &&
                    (string.Equals(name, "Content-Digest", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(name, "Content-MD5", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string raw;
                try { raw = resp.Headers[name]; }
                catch { continue; }
                if (string.IsNullOrWhiteSpace(raw)) continue;

                string[] parts = raw.Split(',');
                foreach (string part in parts)
                {
                    HashExpectation candidate = HashExpectation.FromHeaderValue(name, part, name);
                    if (candidate == null) continue;
                    if (isPartial206 && probeSample != null && probeSampleLen > 0 &&
                        FileHasher.MatchesBufferDigest(probeSample, probeSampleLen, candidate))
                    {
                        continue;
                    }
                    if (best == null || HashExpectation.Strength(candidate.Algo) > HashExpectation.Strength(best.Algo))
                    {
                        best = candidate;
                        rawHeader = name + ": " + raw.Trim();
                    }
                }
            }

            return best;
        }
    }

    /// <summary>
    /// Streaming digest computation. Reads with a 1 MB buffer so verifying a multi-gigabyte
    /// file stays I/O bound instead of allocating it in memory.
    /// </summary>
    public static class FileHasher
    {
        private const int HashReadBufferBytes = 81920; // < 85 KB LOH threshold
        private static readonly byte[] EmptyBytes = new byte[0];

        public static string ToHex(byte[] value)
        {
            return FormatUtils.ToHex(value);
        }

        private static HashAlgorithm CreateFastSha256()
        {
            try { return new SHA256Cng(); } catch { }
            try { return new SHA256CryptoServiceProvider(); } catch { }
            return SHA256.Create();
        }

        private static HashAlgorithm CreateHashAlgorithm(HashAlgorithmKind algo)
        {
            switch (algo)
            {
                case HashAlgorithmKind.Md5:
                    try { return new MD5CryptoServiceProvider(); } catch { }
                    return MD5.Create();
                case HashAlgorithmKind.Sha1:
                    try { return new SHA1CryptoServiceProvider(); } catch { }
                    return SHA1.Create();
                case HashAlgorithmKind.Sha512:
                    try { return new SHA512CryptoServiceProvider(); } catch { }
                    return SHA512.Create();
                default:
                    return CreateFastSha256();
            }
        }

        private static byte[] FinalizeCrc32(uint crc)
        {
            crc ^= 0xFFFFFFFFu;
            return new byte[]
            {
                (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc
            };
        }

        internal static bool MatchesBufferDigest(byte[] data, int count, HashExpectation expected)
        {
            if (data == null || count < 0 || count > data.Length || expected == null || expected.Value == null)
                return false;
            try
            {
                byte[] actual;
                if (expected.Algo == HashAlgorithmKind.Crc32)
                {
                    uint crc = FileIntegrity.UpdateCrc32(0xFFFFFFFFu, data, 0, count);
                    actual = FinalizeCrc32(crc);
                }
                else
                {
                    using (HashAlgorithm h = CreateHashAlgorithm(expected.Algo))
                    {
                        actual = h.ComputeHash(data, 0, count);
                    }
                }
                return DigestsEqual(expected.Value, actual);
            }
            catch
            {
                return false;
            }
        }

        public static byte[] Compute(string path, HashAlgorithmKind algo, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                problem = "file not found";
                return null;
            }

            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan))
                {
                    byte[] buffer = new byte[HashReadBufferBytes];
                    if (algo == HashAlgorithmKind.Crc32)
                    {
                        uint crc = 0xFFFFFFFFu;
                        int read;
                        while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            crc = FileIntegrity.UpdateCrc32(crc, buffer, 0, read);
                        }
                        return FinalizeCrc32(crc);
                    }

                    using (HashAlgorithm hasher = CreateHashAlgorithm(algo))
                    {
                        int read;
                        while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            hasher.TransformBlock(buffer, 0, read, null, 0);
                        }
                        hasher.TransformFinalBlock(EmptyBytes, 0, 0);
                        return hasher.Hash;
                    }
                }
            }
            catch (Exception ex)
            {
                problem = ex.Message;
                return null;
            }
        }

        public static string ComputeHex(string path, HashAlgorithmKind algo, out string problem)
        {
            byte[] digest = Compute(path, algo, out problem);
            return digest == null ? null : ToHex(digest);
        }

        private static bool DigestsEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        private static string FormatMismatch(HashExpectation expected, string actualHex)
        {
            return string.Format(
                "Checksum mismatch: expected {0} {1} (from the {2}), but the file on disk is {3}. " +
                "The file was kept so you can inspect it; download it again to get a clean copy.",
                expected.AlgoName, ToHex(expected.Value), expected.Source ?? "server", actualHex);
        }

        /// <summary>
        /// Computes the file's SHA-256 and, when an expected digest is present, verifies it
        /// in the same single sequential disk pass.
        /// </summary>
        public static bool ComputeSha256AndVerify(string path, HashExpectation expected, out string sha256Hex, out string problem)
        {
            sha256Hex = null;
            problem = null;
            bool hasExpected = expected != null && expected.Value != null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                if (hasExpected) problem = "file not found";
                return !hasExpected;
            }

            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan))
                using (HashAlgorithm sha256 = CreateFastSha256())
                {
                    bool needSecondAlgo = hasExpected && expected.Algo != HashAlgorithmKind.Sha256;
                    bool needCrc = needSecondAlgo && expected.Algo == HashAlgorithmKind.Crc32;
                    HashAlgorithm second = (needSecondAlgo && !needCrc) ? CreateHashAlgorithm(expected.Algo) : null;
                    try
                    {
                        uint crc = 0xFFFFFFFFu;
                        byte[] buffer = new byte[HashReadBufferBytes];
                        int read;
                        while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            sha256.TransformBlock(buffer, 0, read, null, 0);
                            if (needCrc)
                            {
                                crc = FileIntegrity.UpdateCrc32(crc, buffer, 0, read);
                            }
                            else if (second != null)
                            {
                                second.TransformBlock(buffer, 0, read, null, 0);
                            }
                        }

                        sha256.TransformFinalBlock(EmptyBytes, 0, 0);
                        byte[] shaDigest = sha256.Hash;
                        sha256Hex = ToHex(shaDigest);

                        if (!hasExpected) return true;

                        byte[] actualDigest;
                        if (expected.Algo == HashAlgorithmKind.Sha256)
                        {
                            actualDigest = shaDigest;
                        }
                        else if (needCrc)
                        {
                            actualDigest = FinalizeCrc32(crc);
                        }
                        else
                        {
                            second.TransformFinalBlock(EmptyBytes, 0, 0);
                            actualDigest = second.Hash;
                        }

                        if (DigestsEqual(expected.Value, actualDigest)) return true;

                        problem = FormatMismatch(expected, ToHex(actualDigest));
                        return false;
                    }
                    finally
                    {
                        if (second != null) second.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                if (hasExpected)
                {
                    problem = ex.Message;
                    return false;
                }
                return true;
            }
        }

        /// <summary>
        /// Computes the expected algorithm's digest and compares it. A mismatch is reported
        /// with both digests so the message is actionable rather than "corrupt".
        /// </summary>
        public static bool Verify(string path, HashExpectation expected, out string actualHex, out string problem)
        {
            actualHex = null;
            problem = null;
            if (expected == null || expected.Value == null)
            {
                problem = "no expected digest";
                return true;
            }

            byte[] actual = Compute(path, expected.Algo, out problem);
            if (actual == null) return false;

            actualHex = ToHex(actual);
            if (DigestsEqual(expected.Value, actual)) return true;

            problem = FormatMismatch(expected, actualHex);
            return false;
        }
    }

    /// <summary>
    /// Free-space guard. Preallocating a file the disk cannot hold used to fill the volume
    /// and leave a truncated download that looked in-progress; the transfer is now refused
    /// before a single byte is written.
    /// </summary>
    public static class DiskGuard
    {
        public const long ReserveBytes = 32L * 1024 * 1024;

        public static bool Check(string directory, long neededBytes, out long freeBytes, out string problem)
        {
            return Check(directory, neededBytes, null, out freeBytes, out problem);
        }

        public static bool Check(string directory, long neededBytes, string existingFilePath, out long freeBytes, out string problem)
        {
            freeBytes = -1;
            problem = null;
            if (neededBytes <= 0) return true;

            try
            {
                long additionalNeeded = neededBytes;
                if (!string.IsNullOrEmpty(existingFilePath) && File.Exists(existingFilePath))
                {
                    long existingLen = new FileInfo(existingFilePath).Length;
                    if (existingLen > 0)
                        additionalNeeded = Math.Max(0L, neededBytes - existingLen);
                }
                if (additionalNeeded <= 0) return true;

                string dir = directory;
                while (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    dir = Path.GetDirectoryName(dir);
                if (string.IsNullOrEmpty(dir)) return true;

                string root = Path.GetPathRoot(dir);
                if (string.IsNullOrEmpty(root)) return true;

                DriveInfo drive = new DriveInfo(root);
                if (!drive.IsReady) return true;

                freeBytes = drive.AvailableFreeSpace;
                if (freeBytes >= ReserveBytes && (freeBytes - ReserveBytes) >= additionalNeeded)
                    return true;

                problem = string.Format(
                    "Not enough free disk space on {0}: {1} is needed but only {2} is available. " +
                    "Free some space, then press Resume.",
                    drive.Name.TrimEnd('\\'), FormatUtils.FormatBytes(additionalNeeded), FormatUtils.FormatBytes(freeBytes));
                return false;
            }
            catch
            {
                return true;   // never block a download because the check itself failed
            }
        }
    }

    /// <summary>
    /// Makes a finished file durable before it is reported as complete: without this the
    /// bytes can still sit in the OS cache when the user opens the file or the machine loses
    /// power, and a "Completed" download is then a lie.
    /// </summary>
    public static class Durability
    {
        public static bool FlushToDisk(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 4096))
                {
                    fs.Flush(true);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
