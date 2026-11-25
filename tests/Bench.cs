using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using HyperFetch;

namespace Bench
{
    static class Program
    {
        static int Main(string[] args)
        {
            if (args.Length < 3)
            {
                Console.WriteLine("usage: Bench <url> <connections> <iterations>");
                return 2;
            }

            string url = args[0];
            int conns = int.Parse(args[1]);
            int iterations = int.Parse(args[2]);

            // Mirror Program.Main: the app negotiates TLS 1.2/1.1/1.0 explicitly.
            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            ServicePointManager.DefaultConnectionLimit = 128;

            string outPath = Path.Combine(Path.GetTempPath(), "bench_" + Guid.NewGuid().ToString("N") + ".bin");

            for (int i = 1; i <= iterations; i++)
            {
                if (File.Exists(outPath)) File.Delete(outPath);

                DownloadItem item = new DownloadItem
                {
                    Url = url,
                    FileName = "bench.bin",
                    SavePath = outPath,
                    Category = "General",
                    MaxConnections = conns
                };

                Stopwatch sw = Stopwatch.StartNew();
                DownloadRunner runner = new DownloadRunner(item, null);
                runner.Start();
                while (runner.IsRunning) Thread.Sleep(25);
                sw.Stop();

                long bytes = File.Exists(outPath) ? new FileInfo(outPath).Length : 0;
                double mbps = sw.Elapsed.TotalSeconds > 0 ? (bytes / 1048576.0) / sw.Elapsed.TotalSeconds : 0;

                Console.WriteLine(string.Format(
                    "run {0}: status={1,-9} segs={2,-3} conns={3,-2} bytes={4,-11} {5,7:0.00} s {6,8:0.00} MB/s  sha={7} engine={8} expected={9}",
                    i, item.Status, item.Segments == null ? 0 : item.Segments.Count, conns, bytes,
                    sw.Elapsed.TotalSeconds, mbps, ShortHash(Sha256Hex(outPath)),
                    ShortHash(item.Sha256), string.IsNullOrEmpty(item.ExpectedHash) ? "(none)" : item.ExpectedHash.Substring(0, 16)));

                if (item.Status != "Completed")
                {
                    Console.WriteLine("  error: " + item.ErrorMessage);
                }
            }

            if (File.Exists(outPath)) File.Delete(outPath);
            return 0;
        }

        static string ShortHash(string h)
        {
            return h != null && h.Length >= 16 ? h.Substring(0, 16) : h;
        }

        static string Sha256Hex(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "(missing)";
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                StringBuilder sb = new StringBuilder(64);
                foreach (byte b in sha.ComputeHash(fs)) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}