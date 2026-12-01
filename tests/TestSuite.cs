using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using System.Windows.Forms;
using HyperFetch;

namespace HyperFetchTests
{
    static class TestSuite
    {
        static int Main()
        {
            ServicePointManager.DefaultConnectionLimit = 128;
            Console.WriteLine("=== Hyperfetch verification suite ===");

            byte[] testData = new byte[3 * 1024 * 1024];
            new Random(42).NextBytes(testData);
            string expectedHash = Sha256Hex(testData);

            int rangePort = 18924;
            int rangeRequests = 0;
            TcpListener rangeServer = new TcpListener(IPAddress.Loopback, rangePort);
            rangeServer.Start();
            bool serverRunning = true;

            Task serverTask = Task.Run(async () =>
            {
                while (serverRunning)
                {
                    try
                    {
                        TcpClient c = await rangeServer.AcceptTcpClientAsync().ConfigureAwait(false);
                        Task ignored = Task.Run(() => ServeRange(c, testData, ref rangeRequests));
                    }
                    catch
                    {
                        if (!serverRunning) break;
                    }
                }
            });

            string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "downloaded_test.zip");
            if (File.Exists(outPath)) File.Delete(outPath);

            // ---- Test 1: dynamic segmentation + in-flight work stealing ----
            DownloadItem item = new DownloadItem
            {
                Url = "http://127.0.0.1:" + rangePort + "/sample_archive.zip",
                FileName = "sample_archive.zip",
                SavePath = outPath,
                Category = "Compressed",
                MaxConnections = 8
            };

            DownloadRunner runner = new DownloadRunner(item, null);
            runner.Start();
            while (runner.IsRunning) Thread.Sleep(50);

            if (item.Status != "Completed")
            {
                Console.WriteLine("[FAIL] Test 1 status=" + item.Status + " err=" + item.ErrorMessage);
                return 1;
            }

            string actualHash = Sha256Hex(File.ReadAllBytes(outPath));
            if (actualHash != expectedHash)
            {
                Console.WriteLine("[FAIL] Test 1 hash mismatch");
                return 1;
            }
            Console.WriteLine("[PASS] Test 1 dynamic segmentation: segments=" + item.Segments.Count +
                              " rangeRequests=" + rangeRequests + " sha256=" + actualHash.Substring(0, 16) + "...");
            File.Delete(outPath);

            // ---- Test 2: pause/resume keeps byte integrity ----
            if (File.Exists(outPath)) File.Delete(outPath);
            DownloadItem resumeItem = new DownloadItem
            {
                Url = "http://127.0.0.1:" + rangePort + "/sample_archive.zip",
                FileName = "sample_archive.zip",
                SavePath = outPath,
                Category = "Compressed",
                MaxConnections = 4
            };

            DownloadRunner runner2 = new DownloadRunner(resumeItem, null);
            runner2.Start();
            Thread.Sleep(350);
            runner2.Pause();
            Thread.Sleep(400);
            long pausedBytes = resumeItem.DownloadedBytes;
            string pausedStatus = resumeItem.Status;

            DownloadRunner runner3 = new DownloadRunner(resumeItem, null);
            runner3.Start();
            while (runner3.IsRunning) Thread.Sleep(50);

            if (resumeItem.Status != "Completed")
            {
                Console.WriteLine("[FAIL] Test 2 resume status=" + resumeItem.Status + " err=" + resumeItem.ErrorMessage);
                return 1;
            }
            string resumeHash = Sha256Hex(File.ReadAllBytes(outPath));
            if (resumeHash != expectedHash)
            {
                Console.WriteLine("[FAIL] Test 2 hash mismatch after resume");
                return 1;
            }
            Console.WriteLine("[PASS] Test 2 pause/resume: pausedAt=" + pausedBytes + "B status=" + pausedStatus +
                              " finalSha=" + resumeHash.Substring(0, 16) + "...");
            File.Delete(outPath);

            // ---- Test 3: native host stdio framing -> local bridge ----
            // A HyperFetch instance running in the tray owns the production port, so the
            // suite brings its own bridge up on a spare one (the native host reads the
            // port from config.json next to it, which is this tests\ folder).
            const int suiteBridgePort = 10015;
            AppConfig suiteConfig = StorageManager.LoadConfig();
            suiteConfig.ServerPort = suiteBridgePort;
            StorageManager.SaveConfig(suiteConfig);

            CapturePayload captured = null;
            using (LocalApiServer api = new LocalApiServer(
                suiteBridgePort,
                p => { captured = p; },
                () => new { ok = true, app = "Hyperfetch" },
                (id, action) => { }))
            {
                try
                {
                    api.Start();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[FAIL] Test 3 could not start the verification bridge on port " + suiteBridgePort +
                                      " (" + ex.Message + "). Close whatever is using that port and re-run.");
                    return 1;
                }

                string hostExe = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HyperFetchHost.exe"));
                if (!File.Exists(hostExe))
                {
                    // build.bat keeps a copy next to the suite; older layouts had it one level up.
                    hostExe = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "HyperFetchHost.exe"));
                }
                if (!File.Exists(hostExe))
                {
                    Console.WriteLine("[FAIL] Test 3 host exe missing: " + hostExe);
                    return 1;
                }

                ProcessStartInfo psi = new ProcessStartInfo(hostExe)
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };

                using (Process proc = Process.Start(psi))
                {
                    string reqJson = "{\"type\":\"download\",\"url\":\"https://example.com/setup.exe\",\"fileName\":\"setup.exe\",\"referer\":\"https://example.com/\"}";
                    byte[] payload = Encoding.UTF8.GetBytes(reqJson);
                    proc.StandardInput.BaseStream.Write(BitConverter.GetBytes(payload.Length), 0, 4);
                    proc.StandardInput.BaseStream.Write(payload, 0, payload.Length);
                    proc.StandardInput.BaseStream.Flush();
                    proc.StandardInput.Close();

                    byte[] lenBytes = new byte[4];
                    proc.StandardOutput.BaseStream.Read(lenBytes, 0, 4);
                    int len = BitConverter.ToInt32(lenBytes, 0);
                    byte[] respBytes = new byte[len];
                    proc.StandardOutput.BaseStream.Read(respBytes, 0, len);
                    string respStr = Encoding.UTF8.GetString(respBytes);
                    proc.WaitForExit(3000);

                    if (captured == null || captured.url != "https://example.com/setup.exe")
                    {
                        Console.WriteLine("[FAIL] Test 3 capture missing. Response: " + respStr);
                        return 1;
                    }
                    Console.WriteLine("[PASS] Test 3 native host framing -> bridge: " + respStr);
                }

                // ---- Test 4: dark/light web dashboard served over the bridge ----
                using (WebClient wc = new WebClient())
                {
                    string html = wc.DownloadString("http://127.0.0.1:" + suiteBridgePort + "/");
                    if (html.IndexOf("Hyperfetch Accelerator", StringComparison.Ordinal) < 0 ||
                        html.IndexOf("#0d0e10", StringComparison.Ordinal) < 0 ||
                        html.IndexOf("data-theme=\"light\"", StringComparison.Ordinal) < 0)
                    {
                        Console.WriteLine("[FAIL] Test 4 dashboard html not served correctly");
                        return 1;
                    }
                    Console.WriteLine("[PASS] Test 4 web dashboard served with dark/light theme support (" + html.Length + " bytes)");
                }
            }

            // ---- Test 5: GlobalSpeedLimiter token-bucket throttling ----
            GlobalSpeedLimiter.SetLimitKbps(256); // 256 KB/s
            Stopwatch swLimit = Stopwatch.StartNew();
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                GlobalSpeedLimiter.Throttle(192 * 1024, cts.Token); // 192 KB with 64 KB max burst -> ~500ms
            }
            swLimit.Stop();
            GlobalSpeedLimiter.SetLimitKbps(0);
            if (swLimit.ElapsedMilliseconds < 320)
            {
                Console.WriteLine("[FAIL] Test 5 speed limiter did not throttle (" + swLimit.ElapsedMilliseconds + "ms)");
                return 1;
            }
            Console.WriteLine("[PASS] Test 5 GlobalSpeedLimiter throttled 192KB at 256KB/s in " + swLimit.ElapsedMilliseconds + "ms");

            // ---- Test 6: download table hover/double-click behaviour ----
            string tableErr = RunTableBehaviourTest();
            if (tableErr != null)
            {
                Console.WriteLine("[FAIL] Test 6 table behaviour: " + tableErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 6 table: double-click opens task, hover/static text cause no repaint storm");

            // ---- Test 7: closing the dashboard must not freeze an open task popup ----
            string popupErr = RunPopupSurvivesDashboardCloseTest();
            if (popupErr != null)
            {
                Console.WriteLine("[FAIL] Test 7 popup after dashboard close: " + popupErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 7 task popup keeps updating after dashboard is closed to tray");

            // ---- Test 8: task popup transitions to completed view with Open file/folder ----
            string compErr = RunCompletedViewTransitionTest();
            if (compErr != null)
            {
                Console.WriteLine("[FAIL] Test 8 completed view transition: " + compErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 8 task popup transitions to completed view with open file/folder");

            // ---- Test 9: server that lies about byte ranges must not corrupt the file ----
            string rangeLieErr = RunRangeIgnoringServerTest();
            if (rangeLieErr != null)
            {
                Console.WriteLine("[FAIL] Test 9 range-ignoring server: " + rangeLieErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 9 server that advertises Accept-Ranges but ignores Range falls back to one connection, bytes identical");

            // ---- Test 10: Windows startup runs in the tray instead of popping a window ----
            string startupErr = RunStartupHiddenTest();
            if (startupErr != null)
            {
                Console.WriteLine("[FAIL] Test 10 startup to tray: " + startupErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 10 --tray startup stays in the notification area, plain start still shows the dashboard");

            // ---- Test 11: opening the file/folder from the completion popup closes it ----
            string closeErr = RunCompletionPopupAutoCloseTest();
            if (closeErr != null)
            {
                Console.WriteLine("[FAIL] Test 11 completion popup auto close: " + closeErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 11 Open file / Open folder on a finished download closes the popup");

            // ---- Test 12: protocol misbehaviour matrix ----
            string protoErr = RunMisbehavingServerTest();
            if (protoErr != null)
            {
                Console.WriteLine("[FAIL] Test 12 protocol matrix: " + protoErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 12 shifted ranges, dropped bodies, chunked, gzip, 416, 429+Retry-After and mid-range drops all end byte-exact or as a clear error");

            // ---- Test 13: a stale segment plan must be rebuilt, not resumed ----
            string staleErr = RunStalePlanTest();
            if (staleErr != null)
            {
                Console.WriteLine("[FAIL] Test 13 stale plan: " + staleErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 13 plan with a hole is discarded and rebuilt byte-exact");

            // ---- Test 14: PE structure validation ----
            string peErr = RunPeValidationTest();
            if (peErr != null)
            {
                Console.WriteLine("[FAIL] Test 14 PE validation: " + peErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 14 truncated .exe is rejected, complete .exe and non-PE files pass");

            // ---- Test 15: concurrent writers never duplicate or drop bytes ----
            string raceErr = RunConcurrentWriteStressTest();
            if (raceErr != null)
            {
                Console.WriteLine("[FAIL] Test 15 concurrent writes: " + raceErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 15 16-connection writes stay byte-exact across 3 rounds, coverage exact");

            // ---- Test 16: excluded host bypass and telegram web service-worker handling ----
            string excludedErr = RunExcludedHostTest();
            if (excludedErr != null)
            {
                Console.WriteLine("[FAIL] Test 16 excluded hosts: " + excludedErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 16 Telegram Web / ServiceWorker endpoints excluded and 302 without location handled clearly");

            // ---- Test 17: whole-file checksum verification (server digest + user digest) ----
            string integrityErr = RunIntegrityTest();
            if (integrityErr != null)
            {
                Console.WriteLine("[FAIL] Test 17 integrity: " + integrityErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 17 announced sha-256 is captured, verified and stored; a wrong digest fails the download and keeps the file");

            // ---- Test 18: a partial file from a different payload must not be resumed blindly ----
            string changedErr = RunResumeChangedFileTest();
            if (changedErr != null)
            {
                Console.WriteLine("[FAIL] Test 18 resume overlap: " + changedErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 18 resume spot-checks written bytes, discards a foreign partial file and re-downloads it byte-exact");

            // ---- Test 19: free-space guard and digest parsing ----
            string spaceErr = RunSpaceAndDigestGuardTest();
            if (spaceErr != null)
            {
                Console.WriteLine("[FAIL] Test 19 space/digest guard: " + spaceErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 19 disk-space guard refuses an impossible download, digest parser reads hex/base64/named/naked forms");

            // ---- Test 20: adaptive connections + If-Range on resume ----
            string adaptiveErr = RunAdaptiveConnectionsTest();
            if (adaptiveErr != null)
            {
                Console.WriteLine("[FAIL] Test 20 adaptive connections: " + adaptiveErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 20 a host allowing 2 connections drives the pool down and still finishes byte-exact; resumes send If-Range");

            // ---- Test 21: custom speed parser, server location / latency probe, AskBeforeCapture config ----
            string probeErr = RunCustomSpeedAndProbeTest();
            if (probeErr != null)
            {
                Console.WriteLine("[FAIL] Test 21 custom speed & server probe: " + probeErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 21 custom speed parser, PoP/GeoIP probe metadata, and AskBeforeCapture persistence");

            // ---- Test 22: DownloadProgressForm centering & Progress<->Completed anchor stability ----
            string anchorErr = RunProgressCenteringAndAnchorTest();
            if (anchorErr != null)
            {
                Console.WriteLine("[FAIL] Test 22 popup centering & anchor: " + anchorErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 22 DownloadProgressForm centers properly and preserves anchor across Progress<->Completed switches");

            // ---- Test 23: Rust-parity MainForm chrome, version footer, Chrome Ext button, unified icon ----
            string parityErr = RunRustUiParityDashboardTest();
            if (parityErr != null)
            {
                Console.WriteLine("[FAIL] Test 23 Rust UI parity: " + parityErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 23 MainForm removes legacy File/Tasks/Tools/Help menus, shows Version & Chrome Extension button, unifies logos");

            // ---- Test 24: Segmented 403/429 hardening, resume cap, EOF progress reset, default connections = 8 ----
            string segErr = RunSegmentedThrottleAndResumeHardeningTest();
            if (segErr != null)
            {
                Console.WriteLine("[FAIL] Test 24 segmented hardening & defaults: " + segErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 24 concurrency 403 recovery, 16-segment resume cap, EOF progress reset, 429/403 messages & DefaultConnections=8");

            // ---- Test 25: PNA CORS bridge headers, CaptureConfirmDialog TopMost/metadata & Gofile HTML guard ----
            string captureErr = RunChromeExtensionGofileCaptureHardeningTest();
            if (captureErr != null)
            {
                Console.WriteLine("[FAIL] Test 25 extension & Gofile capture hardening: " + captureErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 25 bridge PNA CORS, CaptureConfirmDialog TopMost/metadata preservation & Gofile HTML share guard");

            // ---- Test 26: Gofile website-token (wt) algorithm, share URL shape, proxy scope ----
            string gofileUnitErr = RunGofileResolverUnitTest();
            if (gofileUnitErr != null)
            {
                Console.WriteLine("[FAIL] Test 26 Gofile resolver unit: " + gofileUnitErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 26 Gofile wt = sha256(ua::lang::token::window::salt) matches gofile.io's wt.obf.js, share URLs classified, proxy scoped to the API");

            // ---- Test 27: Gofile contents listing parsing (recorded live response + synthetic tree) ----
            string gofileParseErr = RunGofileContentsParseTest();
            if (gofileParseErr != null)
            {
                Console.WriteLine("[FAIL] Test 27 Gofile contents parsing: " + gofileParseErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 27 recorded api.gofile.io listing parses to the real file (4 GB, md5), error envelopes and nested folders handled");

            // ---- Test 28: share link downloads end-to-end, account cookie required, HTML page refused ----
            string gofileFlowErr = RunGofileShareDownloadTest();
            if (gofileFlowErr != null)
            {
                Console.WriteLine("[FAIL] Test 28 Gofile share download: " + gofileFlowErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 28 share page resolves through the engine, bytes are byte-exact, account cookie sent on every data request, download page refused as Error");

            // ---- Test 29: startup-latency guards (WPAD Proxy=null, ThreadPool MinThreads>=32, CaptureConfirmDialog center across Hide) ----
            string latencyErr = RunStartupLatencyRegressionTest();
            if (latencyErr != null)
            {
                Console.WriteLine("[FAIL] Test 29 startup-latency guards: " + latencyErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 29 WPAD Proxy=null, ThreadPool MinThreads>=32, and CaptureConfirmDialog immediate hide preserve DialogCenter");

            // ---- Test 30: Hyperfetch branding, Option 4 Hex Core icon, Hyperfetch.ico, and zero ABDM strings ----
            string brandErr = RunHyperfetchBrandingAndIconTest();
            if (brandErr != null)
            {
                Console.WriteLine("[FAIL] Test 30 branding & icon: " + brandErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 30 Hyperfetch branding, Hyperfetch.ico, Hex Core icon, /api/ping app name, and zero ABDM labels verified");

            // ---- Test 31: MaxConnections=8 cap and tail-splitting connection churn prevention ----
            string tailInfo;
            string tailErr = RunTailSplitAndConnectionCapTest(out tailInfo);
            if (tailErr != null)
            {
                Console.WriteLine("[FAIL] Test 31 tail-split & connection cap: " + tailErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 31 MaxConnections=8 strictly capped with zero tail-splitting storm (" + tailInfo + ")");

            // ---- Test 32: corruption prevention matrix (HTML guard, ETag drift, Content-Length, archive validation, runner lock, seam auto-repair) ----
            string corruptErr = RunCorruptionPreventionMatrixTest();
            if (corruptErr != null)
            {
                Console.WriteLine("[FAIL] Test 32 corruption prevention: " + corruptErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 32 HTML guard, ETag drift, Content-Length validation, archive headers, rapid pause/resume lock & seam auto-repair verified");

            // ---- Test 33: fast CNG SHA-256 and NTFS sparse preallocation ----
            string optInfo;
            string optErr = RunIntegrityOptimizationTest(out optInfo);
            if (optErr != null)
            {
                Console.WriteLine("[FAIL] Test 33 integrity optimization: " + optErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 33 fast SHA-256 & sparse preallocation (" + optInfo + ")");

            // ---- Test 34: Verifying animation, shimmer meter, dots, progress window & web dashboard ----
            string verifyAnimErr = RunVerifyingAnimationTest();
            if (verifyAnimErr != null)
            {
                Console.WriteLine("[FAIL] Test 34 verifying animation: " + verifyAnimErr);
                return 1;
            }
            Console.WriteLine("[PASS] Test 34 Verifying shimmer meter, animated dots, progress form banner/guards & dashboard animation verified");

            serverRunning = false;
            try { rangeServer.Stop(); } catch { }
            Console.WriteLine("=== ALL TESTS PASSED ===");
            return 0;
        }

        /// <summary>
        /// The website token gofile.io computes client-side, the share-URL shape, and where the
        /// proxy is applied. The expected digest comes from gofile.io's own wt.obf.js (observed in
        /// a browser for these exact inputs), so a match is not this code agreeing with itself.
        /// </summary>
        private static string RunGofileResolverUnitTest()
        {
            const string browserUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36";
            const string expected = "4b548f3c3568d3fc861cd70d6a9e92ebd462ce970ca4f23753efaf145a02fee0";
            DateTime windowStart = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(124638L * 14400L);
            DateTime windowEnd = windowStart.AddSeconds(14399);

            string token = Gofile.ComputeWebsiteToken(browserUa, "en-US", "TESTTOKEN123", windowStart, "12af056dacea0b");
            if (!string.Equals(token, expected, StringComparison.Ordinal))
                return "website token mismatch at the window start: " + token;
            if (token.Length != 64 || token != token.ToLowerInvariant())
                return "website token is not 64 lowercase hex characters: " + token;

            // The window is a four-hour bucket: every second inside it hashes the same.
            string sameBucket = Gofile.ComputeWebsiteToken(browserUa, "en-US", "TESTTOKEN123", windowEnd, "12af056dacea0b");
            if (!string.Equals(sameBucket, token, StringComparison.Ordinal))
                return "a timestamp inside the same four-hour window produced a different token";

            string nextBucket = Gofile.ComputeWebsiteToken(browserUa, "en-US", "TESTTOKEN123", windowStart.AddSeconds(14400), "12af056dacea0b");
            if (string.Equals(nextBucket, token, StringComparison.Ordinal))
                return "the next four-hour window produced the same token";

            if (string.Equals(Gofile.ComputeWebsiteToken(browserUa, "en-US", "TESTTOKEN123", windowStart, "00000000000000"), token, StringComparison.Ordinal))
                return "changing the salt did not change the token";

            string[] shares = new string[]
            {
                "https://gofile.io/d/l4koBrno",
                "https://www.gofile.io/d/l4koBrno",
                "http://gofile.io/d/l4koBrno?x=1",
                "https://gofile.io/d/l4koBrno/",
                "https://gofile.io/d/l4koBrno#top"
            };
            foreach (string url in shares)
            {
                if (!Gofile.IsShareUrl(url))
                    return "share link not recognised: " + url;
            }

            string[] notShares = new string[]
            {
                "",
                "gofile.io/d/l4koBrno",
                "https://gofile.io/",
                "https://gofile.io/store",
                "https://store4.gofile.io/download/web/8a5d39ec-4e40-4e72-a7cc-31a0e67dd3df/file.rar",
                "https://api.gofile.io/contents/l4koBrno",
                "https://example.com/d/l4koBrno",
                "http://127.0.0.1/d/l4koBrno"
            };
            foreach (string url in notShares)
            {
                if (Gofile.IsShareUrl(url))
                    return "non-share URL accepted as a Gofile share: " + url;
            }

            string contentId;
            if (!Gofile.TryGetContentId("https://gofile.io/d/l4koBrno/extra", out contentId) || contentId != "l4koBrno")
                return "content id extracted as " + (contentId ?? "(null)");

            // Proxy scope: the API host needs it (some ISPs drop it outright), while the store host
            // that serves the bytes usually does not and must not be pushed through a slow proxy.
            GofileOptions scoped = new GofileOptions { ProxyUrl = "http://user:pass@127.0.0.1:3128", ProxyForAllRequests = false };
            HttpWebRequest apiReq = (HttpWebRequest)WebRequest.Create("https://api.gofile.io/contents/x");
            apiReq.Proxy = null;
            Gofile.ApplyProxy(apiReq, scoped, "https://api.gofile.io/contents/x");
            WebProxy scopedProxy = apiReq.Proxy as WebProxy;
            if (scopedProxy == null)
                return "the configured proxy was not applied to api.gofile.io";
            if (!scopedProxy.Address.Host.Equals("127.0.0.1") || scopedProxy.Address.Port != 3128)
                return "proxy address was parsed as " + scopedProxy.Address;

            HttpWebRequest storeReq = (HttpWebRequest)WebRequest.Create("https://store4.gofile.io/download/web/x/y.bin");
            storeReq.Proxy = null;
            Gofile.ApplyProxy(storeReq, scoped, "https://store4.gofile.io/download/web/x/y.bin");
            if (storeReq.Proxy != null)
                return "the API-only proxy was attached to a store host transfer";

            GofileOptions allScope = new GofileOptions { ProxyUrl = "127.0.0.1:3128", ProxyForAllRequests = true };
            HttpWebRequest storeReq2 = (HttpWebRequest)WebRequest.Create("https://store4.gofile.io/download/web/x/y.bin");
            storeReq2.Proxy = null;
            Gofile.ApplyProxy(storeReq2, allScope, "https://store4.gofile.io/download/web/x/y.bin");
            if (storeReq2.Proxy == null)
                return "ProxyForAllRequests did not apply the proxy to a store host";

            WebProxy bareProxy = Gofile.BuildProxy("127.0.0.1:3128") as WebProxy;
            if (bareProxy == null || bareProxy.Address.Port != 3128 || bareProxy.Address.Host != "127.0.0.1")
                return "a bare host:port proxy string did not parse";

            bool rejectedSocks = false;
            try { Gofile.BuildProxy("socks5://127.0.0.1:1080"); }
            catch (FormatException) { rejectedSocks = true; }
            if (!rejectedSocks)
                return "a socks5 proxy was accepted although HttpWebRequest cannot speak SOCKS";

            if (!Gofile.AccountCookie("abc").Equals("accountToken=abc", StringComparison.Ordinal))
                return "the store-host cookie is not accountToken=<token>";

            return null;
        }

        /// <summary>
        /// Parses a listing recorded from the live api.gofile.io for https://gofile.io/d/l4koBrno,
        /// so the field names the resolver depends on are pinned to real data instead of to this
        /// build's idea of them.
        /// </summary>
        private static string RunGofileContentsParseTest()
        {
            string fixture = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "gofile_contents_l4koBrno.json");
            if (!File.Exists(fixture))
                return "missing recorded listing at " + fixture;

            string body = File.ReadAllText(fixture, Encoding.UTF8);
            string folderName;
            string status;
            List<GofileShareFile> files = Gofile.ParseContentsBody(body, out folderName, out status);
            if (status != "ok" || files == null)
                return "recorded listing parsed as status=" + (status ?? "(null)");
            if (files.Count != 1)
                return "recorded listing yielded " + files.Count + " files instead of 1";

            GofileShareFile file = files[0];
            if (file.Name != "doctor.x.mafia.in.white.s1.web.108-pahe.in.part1.rar")
                return "file name parsed as " + file.Name;
            if (file.Size != 4026531840L)
                return "file size parsed as " + file.Size;
            if (!string.Equals(file.Md5, "fde3fcf5f493570ea368f1be553f591e", StringComparison.OrdinalIgnoreCase))
                return "md5 parsed as " + (file.Md5 ?? "(null)");
            if (file.Link == null || !file.Link.StartsWith("https://store", StringComparison.OrdinalIgnoreCase) ||
                file.Link.IndexOf("/download/web/", StringComparison.Ordinal) < 0)
                return "direct link parsed as " + (file.Link ?? "(null)");
            if (folderName != "doctor.x.mafia.in.white.s1.web.108-pahe.in.part1.rar")
                return "folder name parsed as " + (folderName ?? "(null)");

            // error-notPremium is what this URL used to answer; it must never look like a file.
            files = Gofile.ParseContentsBody("{\"status\":\"error-notPremium\",\"data\":{}}", out folderName, out status);
            if (status != "error-notPremium" || files != null)
                return "error-notPremium was not reported as a status";

            files = Gofile.ParseContentsBody("not json at all", out folderName, out status);
            if (files != null) return "garbage body parsed as a listing";

            string nested = "{\"status\":\"ok\",\"data\":{\"name\":\"pack\",\"type\":\"folder\",\"children\":{"
                + "\"a\":{\"id\":\"a\",\"type\":\"file\",\"name\":\"one.bin\",\"size\":100,\"md5\":\"aa\",\"link\":\"https://store1.gofile.io/download/web/a/one.bin\"},"
                + "\"b\":{\"id\":\"b\",\"type\":\"file\",\"name\":\"two.bin\",\"size\":200,\"md5\":\"bb\",\"link\":\"https://store1.gofile.io/download/web/b/two.bin\"},"
                + "\"c\":{\"id\":\"c\",\"type\":\"folder\",\"name\":\"sub\",\"children\":{"
                + "\"d\":{\"id\":\"d\",\"type\":\"file\",\"name\":\"three.bin\",\"size\":300,\"md5\":\"cc\",\"link\":\"https://store2.gofile.io/download/web/d/three.bin\"}"
                + "}}}}}";
            files = Gofile.ParseContentsBody(nested, out folderName, out status);
            if (files == null || files.Count != 3)
                return "nested listing yielded " + (files == null ? "(null)" : files.Count.ToString()) + " files instead of 3";

            GofileShareFile nestedFile = null;
            foreach (GofileShareFile f in files) if (f.Name == "three.bin") nestedFile = f;
            if (nestedFile == null) return "a file inside a nested folder was dropped";
            if (nestedFile.DisplayName != Path.Combine("sub", "three.bin"))
                return "nested file display name is " + nestedFile.DisplayName;

            // A child without a direct link cannot be downloaded and must not reach the queue.
            string noLink = "{\"status\":\"ok\",\"data\":{\"name\":\"x\",\"type\":\"folder\",\"children\":{"
                + "\"a\":{\"id\":\"a\",\"type\":\"file\",\"name\":\"gone.bin\",\"size\":1}}}}";
            files = Gofile.ParseContentsBody(noLink, out folderName, out status);
            if (files == null || files.Count != 0)
                return "a child without a direct link was queued anyway";

            return null;
        }

        /// <summary>
        /// The whole share-link path against a local stand-in for api.gofile.io and the store host:
        /// resolve, queue, range download, verified bytes. The stand-in refuses to serve data
        /// without the accountToken cookie and answers text/html without it, which is how the real
        /// store hosts behave and how a web page ends up saved as a "completed" download.
        /// </summary>
        private static string RunGofileShareDownloadTest()
        {
            const string shareUrl = "https://gofile.io/d/FAKE0001";
            byte[] payload = new byte[3 * 1024 * 1024];
            new Random(4711).NextBytes(payload);
            string payloadMd5 = Md5Hex(payload);

            string previousApiBase = Gofile.ApiBase;
            GofileOptions previousOptions = Gofile.GlobalOptions;
            string accountStore = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "gofile_account_test.json");
            if (File.Exists(accountStore)) File.Delete(accountStore);

            try
            {
                Gofile.ApiBase = "http://127.0.0.1:18950";
                DateTime fixedWindow = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(124638L * 14400L);
                Gofile.GlobalOptions = new GofileOptions
                {
                    AccountStorePath = accountStore,
                    Clock = delegate { return fixedWindow; },
                    WtSalt = "12af056dacea0b"
                };

                using (GofileFakeServer srv = new GofileFakeServer(18950, payload, "FAKE0001", "payload.bin"))
                {
                    string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "gofile_share_download.bin");
                    DeleteTestArtefact(outPath);

                    DownloadItem item = DownloadAndReturn(shareUrl, "FAKE0001", outPath, 4, 0);

                    if (item.Status != "Completed")
                    {
                        string trace;
                        lock (srv.Trace) trace = string.Join(" | ", srv.Trace.ToArray());
                        return "share download ended as " + item.Status + ": " + (item.ErrorMessage ?? "(no message)")
                            + "  [requests: " + trace + "] [last listing body: " + srv.LastBody + "]";
                    }
                    // The API names the file, so an item created from the share page ("FAKE0001",
                    // no extension) must be renamed to the real name once the listing lands.
                    if (item.FileName != "payload.bin")
                        return "the item kept the share-page name instead of the API file name: " + item.FileName;
                    if (!File.Exists(item.SavePath))
                        return "the resolved download produced no file at " + item.SavePath;
                    if (!string.Equals(Sha256Hex(File.ReadAllBytes(item.SavePath)), Sha256Hex(payload), StringComparison.Ordinal))
                        return "downloaded bytes differ from what the store host served";
                    DeleteTestArtefact(item.SavePath);

                    if (srv.AccountCreations != 1)
                        return "expected exactly one guest account for the run, saw " + srv.AccountCreations;
                    if (!srv.WebsiteTokenSeen)
                        return "no X-Website-Token header reached the API, so the listing would answer error-notPremium";
                    if (srv.ContentsCalls < 1)
                        return "the contents endpoint was never called";
                    if (srv.DataRequestsWithoutCookie != 0)
                        return "a data request went out without accountToken; the store host would answer its HTML page";
                    if (srv.DataRequestsWithCookie < 1)
                        return "no data request carried the accountToken cookie";

                    if (string.IsNullOrEmpty(item.Url) || item.Url.IndexOf("/download/web/", StringComparison.Ordinal) < 0)
                        return "the queued URL was not rewritten to the direct link: " + (item.Url ?? "(null)");
                    if (!string.Equals(item.SourceUrl, shareUrl, StringComparison.Ordinal))
                        return "the share page was not remembered as SourceUrl: " + (item.SourceUrl ?? "(null)");
                    if (item.Headers == null || !item.Headers.ContainsKey("Cookie") ||
                        item.Headers["Cookie"].IndexOf("accountToken=", StringComparison.Ordinal) < 0)
                        return "the account cookie was not stored on the item, so a resume would fetch the HTML page";
                    if (!string.Equals(item.ExpectedHash, "md5:" + payloadMd5, StringComparison.OrdinalIgnoreCase))
                        return "the md5 published by the API was not used as the expected digest: " + (item.ExpectedHash ?? "(null)");
                    if (item.TotalBytes != payload.Length)
                        return "the size published by the API was not applied: " + item.TotalBytes;

                    // The guest account is reused: a second resolution must not mint another one.
                    GofileResolution again = Gofile.Resolve(shareUrl, Gofile.GlobalOptions);
                    if (again.Files.Count != 1 || srv.AccountCreations != 1)
                        return "the guest account was recreated for a second download (creations: " + srv.AccountCreations + ")";
                    if (string.IsNullOrWhiteSpace(again.AccountToken))
                        return "the resolver returned no account token";

                    // Cookie rejected or expired: the store host answers 200 with its HTML page.
                    DeleteTestArtefact(outPath);
                    DownloadItem rejected = new DownloadItem
                    {
                        Url = srv.DirectLink,
                        SourceUrl = shareUrl,
                        FileName = "payload.bin",
                        SavePath = outPath,
                        Category = "Programs",
                        MaxConnections = 4,
                        Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    };
                    rejected.Headers["Cookie"] = "accountToken=expired-token";
                    DownloadRunner rejectedRunner = new DownloadRunner(rejected, null);
                    rejectedRunner.Start();
                    while (rejectedRunner.IsRunning) Thread.Sleep(30);

                    if (rejected.Status == "Completed")
                        return "Gofile's text/html download page was saved as a completed download";
                    if (string.IsNullOrEmpty(rejected.ErrorMessage) ||
                        rejected.ErrorMessage.IndexOf("download page", StringComparison.OrdinalIgnoreCase) < 0)
                        return "the HTML-page refusal lost its reason: " + (rejected.ErrorMessage ?? "(null)");
                    DeleteTestArtefact(outPath);

                    // A share that holds no file must fail loudly instead of queueing an empty item.
                    GofileResolution empty = null;
                    try { empty = Gofile.Resolve("https://gofile.io/d/NOTHING1", Gofile.GlobalOptions); }
                    catch (GofileException) { }
                    if (empty != null)
                        return "a share with no files resolved successfully";
                }
            }
            finally
            {
                Gofile.ApiBase = previousApiBase;
                Gofile.GlobalOptions = previousOptions;
                try { if (File.Exists(accountStore)) File.Delete(accountStore); } catch { }
            }

            return null;
        }

        /// <summary>
        /// Stand-in for api.gofile.io plus the store host. The API half refuses a listing without a
        /// 64-character X-Website-Token (the error-notPremium gate the live service applies), and
        /// the store half serves bytes only to a request carrying the account cookie - otherwise it
        /// answers HTTP 200 with a text/html download page.
        /// </summary>
        private sealed class GofileFakeServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly byte[] _payload;
            private readonly string _contentId;
            private readonly string _fileName;
            private readonly string _token = "guest-token-abc123";
            private readonly string _fileId = "8a5d39ec-4e40-4e72-a7cc-31a0e67dd3df";
            private volatile bool _running = true;

            public int AccountCreations;
            public int ContentsCalls;
            public int DataRequestsWithCookie;
            public int DataRequestsWithoutCookie;
            public volatile bool WebsiteTokenSeen;
            public readonly List<string> Trace = new List<string>();
            public volatile string LastBody = "";

            public GofileFakeServer(int port, byte[] payload, string contentId, string fileName)
            {
                _payload = payload;
                _contentId = contentId;
                _fileName = fileName;
                _listener = new TcpListener(IPAddress.Loopback, port);
                _listener.Start();
                Task.Run(() => Loop());
            }

            public string BaseUrl { get { return "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port; } }

            public string DirectLink
            {
                get { return BaseUrl + "/download/web/" + _fileId + "/" + _fileName; }
            }

            private void Loop()
            {
                while (_running)
                {
                    try
                    {
                        TcpClient c = _listener.AcceptTcpClient();
                        Task ignored = Task.Run(() => Serve(c));
                    }
                    catch { if (!_running) break; }
                }
            }

            private void Serve(TcpClient client)
            {
                using (client)
                using (NetworkStream ns = client.GetStream())
                {
                    byte[] buffer = new byte[8192];
                    MemoryStream ms = new MemoryStream();
                    int headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        int read = ns.Read(buffer, 0, buffer.Length);
                        if (read <= 0) return;
                        ms.Write(buffer, 0, read);
                        byte[] cur = ms.ToArray();
                        for (int i = 0; i <= cur.Length - 4; i++)
                        {
                            if (cur[i] == 13 && cur[i + 1] == 10 && cur[i + 2] == 13 && cur[i + 3] == 10) { headerEnd = i; break; }
                        }
                    }

                    string head = Encoding.ASCII.GetString(ms.ToArray(), 0, headerEnd);
                    string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    string requestLine = lines.Length > 0 ? lines[0] : "";
                    string[] requestParts = requestLine.Split(' ');
                    string path = requestParts.Length > 1 ? requestParts[1] : "/";

                    bool hasCookie = head.IndexOf("accountToken=" + _token, StringComparison.Ordinal) >= 0;
                    bool hasWebsiteToken = false;
                    foreach (string line in lines)
                    {
                        if (line.StartsWith("X-Website-Token:", StringComparison.OrdinalIgnoreCase))
                        {
                            string value = line.Substring(line.IndexOf(':') + 1).Trim();
                            if (value.Length == 64) hasWebsiteToken = true;
                        }
                    }
                    if (hasWebsiteToken) WebsiteTokenSeen = true;

                    lock (Trace) Trace.Add("POST/GET " + path + (hasWebsiteToken ? " [wt]" : " [no-wt]") + (hasCookie ? " [cookie]" : ""));

                    if (path.StartsWith("/accounts", StringComparison.OrdinalIgnoreCase))
                    {
                        Interlocked.Increment(ref AccountCreations);
                        SendJson(ns, 200, "{\"status\":\"ok\",\"data\":{\"id\":\"acct-1\",\"rootFolder\":\"root\",\"tier\":\"guest\",\"token\":\"" + _token + "\"}}");
                        return;
                    }

                    if (path.StartsWith("/contents/", StringComparison.OrdinalIgnoreCase))
                    {
                        Interlocked.Increment(ref ContentsCalls);

                        if (!hasWebsiteToken)
                        {
                            SendJson(ns, 401, "{\"status\":\"error-notPremium\",\"data\":{}}");
                            return;
                        }
                        if (path.IndexOf("NOTHING1", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            SendJson(ns, 404, "{\"status\":\"error-notFound\",\"data\":{}}");
                            return;
                        }

                        string body = "{\"status\":\"ok\",\"data\":{\"id\":\"folder-1\",\"type\":\"folder\",\"name\":\"" + _fileName + "\","
                            + "\"code\":\"" + _contentId + "\",\"public\":true,\"childrenCount\":1,\"children\":{"
                            + "\"" + _fileId + "\":{\"id\":\"" + _fileId + "\",\"type\":\"file\",\"name\":\"" + _fileName + "\","
                            + "\"size\":" + _payload.Length + ",\"md5\":\"" + Md5Hex(_payload) + "\","
                            + "\"mimetype\":\"application/octet-stream\",\"servers\":[\"store4\"],\"serverSelected\":\"store4\","
                            + "\"link\":\"" + DirectLink + "\"}}}}";
                        LastBody = body;
                        SendJson(ns, 200, body);
                        return;
                    }

                    if (path.StartsWith("/download/web/", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!hasCookie)
                        {
                            Interlocked.Increment(ref DataRequestsWithoutCookie);
                            SendJson(ns, 200, "<!doctype html>\n<html><body>gofile download page</body></html>", "text/html; charset=utf-8");
                            return;
                        }

                        Interlocked.Increment(ref DataRequestsWithCookie);

                        long start = 0;
                        long end = _payload.Length - 1;
                        bool ranged = false;
                        foreach (string line in lines)
                        {
                            if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                            {
                                ranged = true;
                                string spec = line.Substring("Range: bytes=".Length).Trim();
                                string[] parts = spec.Split('-');
                                long.TryParse(parts[0], out start);
                                if (parts.Length > 1 && parts[1].Length > 0) long.TryParse(parts[1], out end);
                            }
                        }
                        if (start < 0) start = 0;
                        if (end > _payload.Length - 1) end = _payload.Length - 1;
                        int length = (int)(end - start + 1);
                        if (length < 0) length = 0;

                        StringBuilder header = new StringBuilder();
                        header.Append(ranged ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                        header.Append("Content-Type: application/octet-stream\r\n");
                        header.Append("Accept-Ranges: bytes\r\n");
                        header.Append("Content-Length: ").Append(length).Append("\r\n");
                        if (ranged)
                            header.Append("Content-Range: bytes ").Append(start).Append("-").Append(end).Append("/").Append(_payload.Length).Append("\r\n");
                        header.Append("Connection: close\r\n\r\n");
                        byte[] headBytes = Encoding.ASCII.GetBytes(header.ToString());
                        ns.Write(headBytes, 0, headBytes.Length);
                        if (length > 0) ns.Write(_payload, (int)start, length);
                        ns.Flush();
                        return;
                    }

                    SendJson(ns, 404, "{\"status\":\"error-notFound\",\"data\":{}}");
                }
            }

            private static void SendJson(NetworkStream ns, int status, string body)
            {
                SendJson(ns, status, body, "application/json");
            }

            private static void SendJson(NetworkStream ns, int status, string body, string contentType)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                string reason = status == 200 ? "OK" : (status == 206 ? "Partial Content" : (status == 404 ? "Not Found" : "Unauthorized"));
                StringBuilder header = new StringBuilder();
                header.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
                header.Append("Content-Type: ").Append(contentType).Append("\r\n");
                header.Append("Content-Length: ").Append(bytes.Length).Append("\r\n");
                header.Append("Connection: close\r\n\r\n");
                byte[] headBytes = Encoding.ASCII.GetBytes(header.ToString());
                ns.Write(headBytes, 0, headBytes.Length);
                ns.Write(bytes, 0, bytes.Length);
                ns.Flush();
            }

            public void Dispose()
            {
                _running = false;
                try { _listener.Stop(); } catch { }
            }
        }


        private sealed class ProbeListView : BufferedListView
        {
            public int InvalidateCount;
            public ProbeListView() { this.Invalidated += (s, e) => InvalidateCount++; }
            public void HoverAt(int x, int y) { OnMouseMove(new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.None, 0, x, y, 0)); }
            public void PressAt(int x, int y, int clicks) { OnMouseDown(new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, clicks, x, y, 0)); }
        }

        private sealed class TrayLikeDashboard : System.Windows.Forms.Form
        {
            protected override void OnFormClosing(System.Windows.Forms.FormClosingEventArgs e)
            {
                if (e.CloseReason == System.Windows.Forms.CloseReason.UserClosing || e.CloseReason == System.Windows.Forms.CloseReason.TaskManagerClosing)
                {
                    e.Cancel = true;
                    this.Hide();
                    return;
                }
                base.OnFormClosing(e);
            }
        }

        private static string RunPopupSurvivesDashboardCloseTest()
        {
            string result = null;
            Thread t = new Thread(() =>
            {
                try
                {
                    TrayLikeDashboard dash = new TrayLikeDashboard();
                    dash.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                    dash.Location = new System.Drawing.Point(-4000, -4000);
                    dash.ShowInTaskbar = false;
                    dash.Show();

                    DownloadItem item = new DownloadItem { Url = "http://127.0.0.1/x.bin", FileName = "x.bin", TotalBytes = 1000, DownloadedBytes = 100, Status = "Downloading" };
                    DownloadProgressForm popup = new DownloadProgressForm(item, null); popup.Show();
                    popup.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                    popup.Location = new System.Drawing.Point(-3000, -3000);
                    PumpFor(400);

                    // User clicks X on the dashboard (WM_SYSCOMMAND SC_CLOSE -> UserClosing).
                    SendMessage(dash.Handle, 0x0112, (IntPtr)0xF060, IntPtr.Zero);
                    PumpFor(300);
                    if (dash.Visible) { result = "dashboard did not hide to tray"; return; }
                    if (popup.IsDisposed || !popup.Visible) { result = "popup was closed or hidden with the dashboard"; return; }

                    item.DownloadedBytes = 750;
                    PumpFor(900);
                    if (!popup.Text.StartsWith("75"))
                    { result = "popup froze after dashboard close (title='" + popup.Text + "')"; return; }

                    popup.Close();
                    dash.Dispose();
                }
                catch (Exception ex) { result = ex.GetType().Name + ": " + ex.Message; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(20000);
            return result;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private static void PumpFor(int ms)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                System.Windows.Forms.Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        private static string RunCompletedViewTransitionTest()
        {
            string result = null;
            Thread t = new Thread(() =>
            {
                try
                {
                    DownloadItem item = new DownloadItem
                    {
                        Url = "http://127.0.0.1/test.iso",
                        FileName = "test.iso",
                        TotalBytes = 1048576,
                        DownloadedBytes = 524288,
                        Status = "Downloading",
                        SavePath = Path.Combine(Path.GetTempPath(), "test_" + Guid.NewGuid().ToString("N") + ".iso")
                    };

                    using (DownloadProgressForm popup = new DownloadProgressForm(item, null))
                    {
                        popup.StartPosition = FormStartPosition.Manual;
                        popup.Location = new Point(-3500, -3500);
                        popup.ShowInTaskbar = false;
                        popup.Show();
                        PumpFor(100);

                        if (popup.IsCompletedView)
                        {
                            result = "popup started in completed view while still downloading";
                            return;
                        }

                        // Complete the download and refresh
                        item.Status = "Completed";
                        item.DownloadedBytes = 1048576;
                        item.ActiveSeconds = 5.2;
                        popup.RefreshStats();
                        PumpFor(100);

                        if (!popup.IsCompletedView)
                        {
                            result = "popup did not switch to completed view after status became Completed";
                            return;
                        }

                        if (!popup.Text.StartsWith("Download Completed"))
                        {
                            result = "popup title was not updated for completed download: " + popup.Text;
                            return;
                        }

                        // Verify Open file and Open folder buttons exist
                        bool hasOpenFile = false;
                        bool hasOpenFolder = false;
                        Action<Control> scan = null;
                        scan = c =>
                        {
                            if (c.Text == "Open file") hasOpenFile = true;
                            if (c.Text == "Open folder") hasOpenFolder = true;
                            foreach (Control child in c.Controls) scan(child);
                        };
                        scan(popup);

                        if (!hasOpenFile || !hasOpenFolder)
                        {
                            result = string.Format("missing action buttons: openFile={0}, openFolder={1}", hasOpenFile, hasOpenFolder);
                            return;
                        }

                        popup.Close();
                    }

                    // Also test direct open of an already-completed download
                    DownloadItem finished = new DownloadItem
                    {
                        Url = "http://127.0.0.1/finished.zip",
                        FileName = "finished.zip",
                        TotalBytes = 2048,
                        DownloadedBytes = 2048,
                        Status = "Completed"
                    };
                    using (DownloadProgressForm popupDone = new DownloadProgressForm(finished, null))
                    {
                        popupDone.StartPosition = FormStartPosition.Manual;
                        popupDone.Location = new Point(-3500, -3500);
                        popupDone.ShowInTaskbar = false;
                        popupDone.Show();
                        PumpFor(100);

                        if (!popupDone.IsCompletedView)
                        {
                            result = "directly opened finished item did not open in completed view";
                            return;
                        }
                        popupDone.Close();
                    }
                }
                catch (Exception ex)
                {
                    result = ex.GetType().Name + ": " + ex.Message;
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(20000);
            return result;
        }

        private static string RunTableBehaviourTest()
        {
            string result = null;
            Thread t = new Thread(() =>
            {
                try
                {
                    using (System.Windows.Forms.Form host = new System.Windows.Forms.Form())
                    {
                        host.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                        host.Location = new System.Drawing.Point(-4000, -4000);
                        host.Size = new System.Drawing.Size(900, 400);
                        host.ShowInTaskbar = false;
                        ProbeListView lv = new ProbeListView();
                        lv.Dock = System.Windows.Forms.DockStyle.Fill;
                        lv.Columns.Add("File Name", 220);
                        lv.Columns.Add("Size", 148);
                        lv.Columns.Add("Status", 104);
                        lv.Columns.Add("Progress", 132);
                        DarkTheme.ConfigureDarkListView(lv, 3);
                        host.Controls.Add(lv);
                        host.Show();
                        System.Windows.Forms.Application.DoEvents();

                        int activated = 0;
                        lv.RowActivated += (s, e) => activated++;
                        for (int i = 0; i < 3; i++)
                        {
                            LVItem it = new LVItem("file" + i + ".bin");
                            LVSubItemHelper.AddSubItem(it, "1 MB");
                            LVSubItemHelper.AddSubItem(it, "Downloading");
                            LVSubItemHelper.AddSubItem(it, "10.0%");
                            lv.Items.Add(it);
                        }

                        // Row 1 sits at y = header(32) + 36 + 10
                        int rowY = ProbeListView.HeaderHeightPx + ProbeListView.RowHeightPx + ProbeListView.RowHeightPx / 2;
                        lv.HoverAt(50, rowY);
                        int afterFirstHover = lv.InvalidateCount;
                        for (int i = 0; i < 25; i++) lv.HoverAt(50 + i, rowY + (i % 5));
                        if (lv.InvalidateCount != afterFirstHover)
                        { result = "hover within same row invalidated " + (lv.InvalidateCount - afterFirstHover) + "x"; return; }

                        int beforeSame = lv.InvalidateCount;
                        lv.BeginUpdate();
                        lv.Items[1].SubItems[3].Text = "10.0%";
                        lv.Items[1].SubItems[0].Text = "file1.bin";
                        lv.EndUpdate();
                        if (lv.InvalidateCount != beforeSame)
                        { result = "identical text update triggered repaint"; return; }

                        lv.PressAt(50, rowY, 1);
                        if (lv.SelectedItems.Count != 1 || !object.ReferenceEquals(lv.SelectedItems[0], lv.Items[1]))
                        { result = "single click did not select row 1"; return; }
                        if (activated != 0) { result = "single click activated row"; return; }
                        lv.PressAt(50, rowY, 2);
                        if (activated != 1) { result = "double click did not raise RowActivated (count=" + activated + ")"; return; }

                        // Timer-style refresh must keep selection so a later double-click still works.
                        lv.BeginUpdate();
                        lv.Items[1].SubItems[3].Text = "11.0%";
                        lv.EndUpdate();
                        if (lv.SelectedItems.Count != 1) { result = "refresh dropped selection"; return; }
                        lv.PressAt(50, rowY, 1);
                        lv.PressAt(50, rowY, 1);
                        if (activated != 2) { result = "two quick clicks not treated as double click"; return; }
                        host.Close();
                    }
                }
                catch (Exception ex) { result = ex.GetType().Name + ": " + ex.Message; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(20000);
            return result;
        }

        /// <summary>
        /// A server that advertises "Accept-Ranges: bytes" but answers every request,
        /// range included, with 200 and the whole body from byte 0 - the behaviour of
        /// Proton's download CDN on ProtonVPN_v5.1.9_x64.exe. The engine must notice that
        /// the ranges were not really served, fall back to one connection, and still
        /// deliver a byte-exact file.
        /// </summary>
        private static string RunRangeIgnoringServerTest()
        {
            byte[] data = new byte[2 * 1024 * 1024];
            new Random(4711).NextBytes(data);
            string expected = Sha256Hex(data);

            int port = 18925;
            TcpListener srv = new TcpListener(IPAddress.Loopback, port);
            srv.Start();
            bool running = true;
            int rangeRequestsSeen = 0;

            Task.Run(async () =>
            {
                while (running)
                {
                    try
                    {
                        TcpClient c = await srv.AcceptTcpClientAsync().ConfigureAwait(false);
                        Task ignored = Task.Run(() => ServeIgnoringRange(c, data, ref rangeRequestsSeen));
                    }
                    catch { if (!running) break; }
                }
            });

            string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "range_lie_test.exe");
            if (File.Exists(outPath)) File.Delete(outPath);

            DownloadItem item = new DownloadItem
            {
                Url = "http://127.0.0.1:" + port + "/ProtonVPN_like_setup.exe",
                FileName = "ProtonVPN_like_setup.exe",
                SavePath = outPath,
                Category = "Programs",
                MaxConnections = 8
            };

            DownloadRunner runner = new DownloadRunner(item, null);
            runner.Start();
            while (runner.IsRunning) Thread.Sleep(50);

            running = false;
            try { srv.Stop(); } catch { }

            if (item.Status != "Completed")
                return "status=" + item.Status + " err=" + item.ErrorMessage + " (should have fallen back and completed)";

            if (item.SupportsRange)
                return "engine still believes the server honours byte ranges";

            if (item.Segments == null || item.Segments.Count != 1)
                return "expected a single-connection plan after the fallback, got " + (item.Segments == null ? -1 : item.Segments.Count) + " segment(s)";

            if (!File.Exists(outPath)) return "output file missing";

            FileInfo fi = new FileInfo(outPath);
            if (fi.Length != data.Length)
                return "size mismatch: " + fi.Length + " vs " + data.Length;

            string actual = Sha256Hex(File.ReadAllBytes(outPath));
            if (actual != expected)
                return "file content corrupt: sha256 " + actual.Substring(0, 16) + "... vs expected " + expected.Substring(0, 16) + "...";

            File.Delete(outPath);
            if (rangeRequestsSeen == 0)
                return "test server never saw a range request, the scenario was not exercised";

            return null;
        }

        private static void ServeIgnoringRange(TcpClient c, byte[] data, ref int counter)
        {
            using (c)
            using (NetworkStream ns = c.GetStream())
            {
                byte[] reqBuf = new byte[4096];
                int r = ns.Read(reqBuf, 0, reqBuf.Length);
                if (r <= 0) return;

                string reqStr = Encoding.ASCII.GetString(reqBuf, 0, r);
                if (reqStr.IndexOf("Range:", StringComparison.OrdinalIgnoreCase) >= 0)
                    Interlocked.Increment(ref counter);

                // Deliberately ignores Range while still claiming support for it.
                string hdr = string.Format(
                    "HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Disposition: attachment; filename=\"ProtonVPN_like_setup.exe\"\r\nContent-Type: application/octet-stream\r\nContent-Length: {0}\r\nConnection: close\r\n\r\n",
                    data.Length);
                byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
                ns.Write(hdrBytes, 0, hdrBytes.Length);

                int offset = 0;
                while (offset < data.Length)
                {
                    int chunk = Math.Min(32768, data.Length - offset);
                    ns.Write(data, offset, chunk);
                    offset += chunk;
                    Thread.Sleep(2);
                }
                ns.Flush();
            }
        }

        private static string RunStartupHiddenTest()
        {
            // Switch parsing and the startup command line used by the installer.
            if (StartupOptions.ShouldStartHidden(null)) return "null args should not mean hidden";
            if (StartupOptions.ShouldStartHidden(new string[0])) return "empty args should not mean hidden";
            if (!StartupOptions.ShouldStartHidden(new string[] { "--tray" })) return "--tray was not recognised";
            if (!StartupOptions.ShouldStartHidden(new string[] { "--TRAY" })) return "--tray must be case-insensitive";
            if (StartupOptions.ShouldStartHidden(new string[] { "/d", "https://example.com/a.zip" })) return "a normal capture start must not be hidden";

            string cmd = StartupOptions.BuildRunCommand(@"C:\Apps\HyperFetch\HyperFetch.exe");
            if (cmd != "\"C:\\Apps\\HyperFetch\\HyperFetch.exe\" --tray")
                return "startup command line wrong: " + cmd;

            // Repair of a bare legacy startup entry (no tray switch).
            string regKey = @"Software\HyperFetchVerification\Run";
            string exePath = @"C:\Apps\HyperFetch\HyperFetch.exe";
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(regKey))
                {
                    key.SetValue("HyperFetch", "\"" + exePath + "\"");
                }

                if (!StartupRegistrar.RepairRunEntryForTray(exePath, regKey, "HyperFetch"))
                    return "legacy startup entry was not repaired";

                string repaired;
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(regKey))
                {
                    repaired = key.GetValue("HyperFetch") as string;
                }
                if (repaired != cmd) return "repaired value is '" + repaired + "' instead of '" + cmd + "'";

                if (StartupRegistrar.RepairRunEntryForTray(exePath, regKey, "HyperFetch"))
                    return "already correct entry was rewritten";

                // An upgrade with autostart unchecked must not drop an entry that exists.
                if (!StartupRegistrar.HasRunEntry(exePath, regKey, "HyperFetch"))
                    return "an entry pointing at this install was not detected";
                if (StartupRegistrar.HasRunEntry(@"C:\Another\Place\HyperFetch.exe", regKey, "HyperFetch"))
                    return "HasRunEntry matched an unrelated exe path";

                // An entry pointing at a different copy must be left alone.
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(regKey))
                {
                    key.SetValue("HyperFetch", "\"D:\\Other\\HyperFetch.exe\"");
                }
                if (StartupRegistrar.RepairRunEntryForTray(exePath, regKey, "HyperFetch"))
                    return "entry belonging to another install was rewritten";
                if (StartupRegistrar.HasRunEntry(exePath, regKey, "HyperFetch"))
                    return "HasRunEntry matched a foreign install";
            }
            finally
            {
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\HyperFetchVerification", false); } catch { }
            }

            // Real dashboard: a --tray start must never show a window, a plain start must.
            string uiErr = null;
            Thread t = new Thread(() =>
            {
                bool prevLight = DarkTheme.IsLightMode;
                try
                {
                    DarkTheme.SetTheme("Dark");
                    MainForm hidden = new MainForm(new string[] { "--tray" }, false);
                    hidden.StartPosition = FormStartPosition.Manual;
                    hidden.Location = new Point(-3600, -3600);
                    hidden.Show();
                    PumpFor(300);
                    if (hidden.Visible)
                    {
                        uiErr = "dashboard became visible on a --tray startup";
                        hidden.ShutdownRuntime();
                        hidden.Dispose();
                        return;
                    }
                    IntPtr initialHandle = hidden.Handle;

                    string testEvName = "Local\\HyperFetch_TestShow_" + Guid.NewGuid().ToString("N");
                    hidden.RegisterShowWindowWakeup(testEvName);
                    using (EventWaitHandle sig = EventWaitHandle.OpenExisting(testEvName))
                    {
                        sig.Set();
                    }
                    PumpFor(300);
                    if (!hidden.Visible)
                    {
                        uiErr = "single-instance show wakeup event did not restore --tray dashboard";
                        hidden.ShutdownRuntime();
                        hidden.Dispose();
                        return;
                    }
                    if (hidden.WindowState != FormWindowState.Normal)
                    {
                        uiErr = "restored dashboard is not in the normal state: " + hidden.WindowState;
                        hidden.ShutdownRuntime();
                        hidden.Dispose();
                        return;
                    }

                    bool appliedLight;
                    if (!DarkTheme.HasAppliedChromeToCurrentHandle(hidden, out appliedLight) || appliedLight)
                    {
                        uiErr = "DWM dark chrome was not applied to restored handle (initial=" + initialHandle + ", current=" + hidden.Handle + ", appliedLight=" + appliedLight + ")";
                        hidden.ShutdownRuntime();
                        hidden.Dispose();
                        return;
                    }
                    bool dwmDark;
                    if (DarkTheme.TryQueryDwmDarkMode(hidden, out dwmDark) && !dwmDark)
                    {
                        uiErr = "DWM dark mode attribute was not enabled after --tray restore";
                        hidden.ShutdownRuntime();
                        hidden.Dispose();
                        return;
                    }

                    DarkTheme.SetTheme("Light");
                    DarkTheme.ApplyDwmWindowChrome(hidden);
                    if (!DarkTheme.HasAppliedChromeToCurrentHandle(hidden, out appliedLight) || !appliedLight)
                    {
                        uiErr = "DWM chrome did not record Light mode after toggle";
                        hidden.ShutdownRuntime();
                        hidden.Dispose();
                        return;
                    }
                    if (DarkTheme.TryQueryDwmDarkMode(hidden, out dwmDark) && dwmDark)
                    {
                        uiErr = "DWM dark mode attribute stayed enabled after toggling to Light";
                        hidden.ShutdownRuntime();
                        hidden.Dispose();
                        return;
                    }

                    DarkTheme.SetTheme("Dark");
                    DarkTheme.ApplyDwmWindowChrome(hidden);
                    if (!DarkTheme.HasAppliedChromeToCurrentHandle(hidden, out appliedLight) || appliedLight)
                    {
                        uiErr = "DWM chrome did not record Dark mode after toggling back";
                        hidden.ShutdownRuntime();
                        hidden.Dispose();
                        return;
                    }
                    if (DarkTheme.TryQueryDwmDarkMode(hidden, out dwmDark) && !dwmDark)
                    {
                        uiErr = "DWM dark mode attribute was not re-enabled after toggling back to Dark";
                        hidden.ShutdownRuntime();
                        hidden.Dispose();
                        return;
                    }

                    hidden.ShutdownRuntime();
                    hidden.Dispose();

                    MainForm plain = new MainForm(null, false);
                    plain.StartPosition = FormStartPosition.Manual;
                    plain.Location = new Point(-3600, -3600);
                    plain.Show();
                    PumpFor(250);
                    if (!plain.Visible)
                    {
                        uiErr = "a plain start hid the dashboard";
                        plain.ShutdownRuntime();
                        plain.Dispose();
                        return;
                    }
                    plain.ShutdownRuntime();
                    plain.Dispose();
                }
                catch (Exception ex)
                {
                    uiErr = ex.GetType().Name + ": " + ex.Message;
                }
                finally
                {
                    DarkTheme.SetTheme(prevLight ? "Light" : "Dark");
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(30000);

            return uiErr;
        }

        private static string RunCompletionPopupAutoCloseTest()
        {
            string result = null;
            Thread t = new Thread(() =>
            {
                try
                {
                    string outPath = Path.Combine(Path.GetTempPath(), "hf_popup_" + Guid.NewGuid().ToString("N") + ".bin");
                    File.WriteAllBytes(outPath, new byte[512]);

                    DownloadItem finished = new DownloadItem
                    {
                        Url = "http://127.0.0.1/finished.bin",
                        FileName = "finished.bin",
                        SavePath = outPath,
                        TotalBytes = 512,
                        DownloadedBytes = 512,
                        Status = "Completed"
                    };

                    string openedFile = null;
                    using (DownloadProgressForm popup = new DownloadProgressForm(finished, null))
                    {
                        popup.StartPosition = FormStartPosition.Manual;
                        popup.Location = new Point(-3600, -3600);
                        popup.ShowInTaskbar = false;
                        popup.Show();
                        PumpFor(150);

                        if (!popup.IsCompletedView) { result = "popup did not open in the completed view"; return; }
                        if (!popup.CloseAfterOpenAction) { result = "auto close after opening a finished download is disabled"; return; }

                        popup.OpenFileHandler = p => openedFile = p;
                        popup.PerformOpenFileAction();
                        PumpFor(200);

                        if (openedFile != outPath) { result = "Open file did not launch '" + outPath + "' (got '" + openedFile + "')"; return; }
                        if (popup.Visible || !popup.IsDisposed) { result = "popup stayed open after Open file on a finished download"; return; }
                    }

                    string openedFolder = null;
                    using (DownloadProgressForm popup2 = new DownloadProgressForm(finished, null))
                    {
                        popup2.StartPosition = FormStartPosition.Manual;
                        popup2.Location = new Point(-3600, -3600);
                        popup2.ShowInTaskbar = false;
                        popup2.Show();
                        PumpFor(150);
                        popup2.OpenFolderHandler = p => openedFolder = p;
                        popup2.PerformOpenFolderAction();
                        PumpFor(200);

                        if (openedFolder != outPath) { result = "Open folder did not use '" + outPath + "' (got '" + openedFolder + "')"; return; }
                        if (popup2.Visible || !popup2.IsDisposed) { result = "popup stayed open after Open folder on a finished download"; return; }
                    }

                    // A live progress window is a monitor, not a notification: it must stay open.
                    DownloadItem running = new DownloadItem
                    {
                        Url = "http://127.0.0.1/running.bin",
                        FileName = "running.bin",
                        SavePath = outPath,
                        TotalBytes = 1024,
                        DownloadedBytes = 256,
                        Status = "Downloading"
                    };
                    using (DownloadProgressForm live = new DownloadProgressForm(running, null))
                    {
                        live.StartPosition = FormStartPosition.Manual;
                        live.Location = new Point(-3600, -3600);
                        live.ShowInTaskbar = false;
                        live.Show();
                        PumpFor(150);

                        string folder = null;
                        live.OpenFolderHandler = p => folder = p;
                        live.PerformOpenFolderAction();
                        PumpFor(150);
                        if (folder != outPath) { result = "live window Open folder did not use '" + outPath + "'"; return; }
                        if (live.IsDisposed || !live.Visible) { result = "live progress window closed itself while the download was still running"; return; }
                        live.Close();
                    }

                    try { File.Delete(outPath); } catch { }
                }
                catch (Exception ex)
                {
                    result = ex.GetType().Name + ": " + ex.Message;
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(30000);
            return result;
        }

        /// <summary>
        /// Small programmable HTTP server for protocol misbehaviour tests. Each mode
        /// reproduces one real-world server defect that a download engine must survive
        /// without corrupting the file.
        /// </summary>
        private sealed class MisbehavingServer : IDisposable
        {
            private readonly TcpListener _listener;
            private volatile bool _running = true;
            private readonly byte[] _payload;
            private readonly string _mode;
            public int RequestCount;
            private int _rangeHits;

            public MisbehavingServer(int port, byte[] payload, string mode)
            {
                _payload = payload;
                _mode = mode;
                _listener = new TcpListener(IPAddress.Loopback, port);
                _listener.Start();
                Task.Run(() => Loop());
            }

            public string UrlFor(string path)
            {
                IPEndPoint ep = (IPEndPoint)_listener.LocalEndpoint;
                return "http://127.0.0.1:" + ep.Port + path;
            }

            private async Task Loop()
            {
                while (_running)
                {
                    try
                    {
                        TcpClient c = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                        Task ignored = Task.Run(() => Serve(c));
                    }
                    catch { if (!_running) break; }
                }
            }

            private void Serve(TcpClient c)
            {
                using (c)
                using (NetworkStream ns = c.GetStream())
                {
                    byte[] buf = new byte[8192];
                    MemoryStream ms = new MemoryStream();
                    int headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        int r = ns.Read(buf, 0, buf.Length);
                        if (r <= 0) return;
                        ms.Write(buf, 0, r);
                        byte[] cur = ms.ToArray();
                        for (int i = 0; i <= cur.Length - 4; i++)
                            if (cur[i] == 13 && cur[i + 1] == 10 && cur[i + 2] == 13 && cur[i + 3] == 10) { headerEnd = i; break; }
                    }

                    Interlocked.Increment(ref RequestCount);

                    string head = Encoding.ASCII.GetString(ms.ToArray(), 0, headerEnd);
                    bool hasRange = false;
                    long rangeStart = 0;
                    long rangeEnd = _payload.Length - 1;
                    foreach (string line in head.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase)) continue;
                        hasRange = true;
                        string spec = line.Substring("Range: bytes=".Length).Trim();
                        string[] parts = spec.Split('-');
                        long.TryParse(parts[0], out rangeStart);
                        if (parts.Length > 1 && parts[1].Length > 0) long.TryParse(parts[1], out rangeEnd);
                    }
                    if (rangeEnd >= _payload.Length) rangeEnd = _payload.Length - 1;

                    int rangeHit = 0;
                    if (hasRange) rangeHit = Interlocked.Increment(ref _rangeHits);

                    switch (_mode)
                    {
                        case "range416":
                            if (hasRange)
                            {
                                WriteHead(ns, "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */" + _payload.Length + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                return;
                            }
                            WriteBody(ns, "HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nContent-Length: " + _payload.Length + "\r\nConnection: close\r\n\r\n", 0, _payload.Length);
                            return;

                        case "chunked":
                            ns.Write(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n"), 0, Encoding.ASCII.GetByteCount("HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n"));
                            for (int off = 0; off < _payload.Length; off += 16384)
                            {
                                int n = Math.Min(16384, _payload.Length - off);
                                byte[] sizeLine = Encoding.ASCII.GetBytes(n.ToString("x") + "\r\n");
                                ns.Write(sizeLine, 0, sizeLine.Length);
                                ns.Write(_payload, off, n);
                                ns.Write(new byte[] { 13, 10 }, 0, 2);
                                Thread.Sleep(2);
                            }
                            byte[] tail = Encoding.ASCII.GetBytes("0\r\n\r\n");
                            ns.Write(tail, 0, tail.Length);
                            ns.Flush();
                            return;

                        case "gzip":
                        {
                            byte[] coded;
                            using (MemoryStream outMs = new MemoryStream())
                            {
                                using (System.IO.Compression.GZipStream gz = new System.IO.Compression.GZipStream(outMs, System.IO.Compression.CompressionMode.Compress, true))
                                {
                                    gz.Write(_payload, 0, _payload.Length);
                                }
                                coded = outMs.ToArray();
                            }
                            string h = "HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Encoding: gzip\r\nContent-Type: application/octet-stream\r\nContent-Length: " + coded.Length + "\r\nConnection: close\r\n\r\n";
                            byte[] hb = Encoding.ASCII.GetBytes(h);
                            ns.Write(hb, 0, hb.Length);
                            ns.Write(coded, 0, coded.Length);
                            ns.Flush();
                            return;
                        }

                        case "shortbody":
                        {
                            long len = rangeEnd - rangeStart + 1;
                            string h = string.Format(
                                "HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {0}-{1}/{2}\r\nContent-Type: application/octet-stream\r\nContent-Length: {3}\r\nConnection: close\r\n\r\n",
                                rangeStart, rangeEnd, _payload.Length, len);
                            byte[] hb = Encoding.ASCII.GetBytes(h);
                            ns.Write(hb, 0, hb.Length);
                            int send = (int)Math.Min(16384, len);
                            ns.Write(_payload, (int)rangeStart, send);
                            ns.Flush();
                            return;
                        }

                        case "shifted":
                            if (hasRange)
                            {
                                // Claims 206 but always answers with the head of the file.
                                string h = string.Format(
                                    "HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nContent-Range: bytes 0-{0}/{1}\r\nContent-Type: application/octet-stream\r\nContent-Length: {2}\r\nConnection: close\r\n\r\n",
                                    _payload.Length - 1, _payload.Length, _payload.Length);
                                WriteBody(ns, h, 0, _payload.Length);
                                return;
                            }
                            WriteBody(ns, "HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nContent-Length: " + _payload.Length + "\r\nConnection: close\r\n\r\n", 0, _payload.Length);
                            return;

                        case "failone":
                            // One slice of the file is permanently forbidden: must surface as a
                            // 403 with the real reason, never as a silent success.
                            if (hasRange && rangeStart >= 1048576 && rangeStart < 1310720)
                            {
                                WriteHead(ns, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                return;
                            }
                            goto default;

                        case "flaky429":
                            // Rate limiting must be retried, not mistaken for "no byte ranges":
                            // the probe retries too, so the first two hits are rejected here.
                            if (hasRange && rangeHit <= 2)
                            {
                                WriteHead(ns, "HTTP/1.1 429 Too Many Requests\r\nRetry-After: 1\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                return;
                            }
                            goto default;

                        case "droponce":
                            if (!hasRange)
                            {
                                WriteBody(ns, "HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Length: " + _payload.Length + "\r\nConnection: close\r\n\r\n", 0, _payload.Length);
                                return;
                            }
                            if (rangeHit == 1)
                            {
                                // Correct headers, then the connection dies mid-body.
                                int len0 = (int)(rangeEnd - rangeStart + 1);
                                string h0 = string.Format(
                                    "HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {0}-{1}/{2}\r\nContent-Length: {3}\r\nConnection: close\r\n\r\n",
                                    rangeStart, rangeEnd, _payload.Length, len0);
                                WriteHead(ns, h0);
                                ns.Write(_payload, (int)rangeStart, Math.Min(8192, len0));
                                ns.Flush();
                                return;
                            }
                            goto default;

                        default:   // honest byte-range server
                            if (hasRange)
                            {
                                int len = (int)(rangeEnd - rangeStart + 1);
                                string h = string.Format(
                                    "HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {0}-{1}/{2}\r\nContent-Type: application/octet-stream\r\nContent-Length: {3}\r\nConnection: close\r\n\r\n",
                                    rangeStart, rangeEnd, _payload.Length, len);
                                WriteBody(ns, h, (int)rangeStart, len);
                                return;
                            }
                            WriteBody(ns, "HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nContent-Length: " + _payload.Length + "\r\nConnection: close\r\n\r\n", 0, _payload.Length);
                            return;
                    }
                }
            }

            private static void WriteHead(NetworkStream ns, string head)
            {
                byte[] hb = Encoding.ASCII.GetBytes(head);
                ns.Write(hb, 0, hb.Length);
                ns.Flush();
            }

            private void WriteBody(NetworkStream ns, string head, int offset, int length)
            {
                WriteHead(ns, head);
                int sent = 0;
                while (sent < length)
                {
                    int chunk = Math.Min(32768, length - sent);
                    ns.Write(_payload, offset + sent, chunk);
                    sent += chunk;
                    Thread.Sleep(2);
                }
                ns.Flush();
            }

            public void Dispose()
            {
                _running = false;
                try { _listener.Stop(); } catch { }
            }
        }

        /// <summary>
        /// A well-behaved byte-range server with the knobs the robustness tests need: it can
        /// announce a whole-file digest, publish an ETag, and enforce a connection ceiling by
        /// answering 429 once more requests are in flight than it allows - the behaviour of a
        /// host that only permits N connections.
        /// </summary>
        private sealed class FeatureServer : IDisposable
        {
            private readonly TcpListener _listener;
            private volatile bool _running = true;
            private readonly byte[] _payload;
            private readonly string _digestHeader;
            private readonly string _etag;
            private int _active;

            public int MaxConcurrent;
            public int RateLimitStatusCode = 429;
            public int MaxBytesPerResponse;
            public int RequestCount;
            public int RateLimitedCount;
            public int IfRangeSeen;
            public int MaxObservedConcurrency;

            public FeatureServer(int port, byte[] payload, string digestHeader, string etag)
            {
                _payload = payload;
                _digestHeader = digestHeader;
                _etag = etag;
                _listener = new TcpListener(IPAddress.Loopback, port);
                _listener.Start();
                Task.Run(() => Loop());
            }

            public string UrlFor(string path)
            {
                IPEndPoint ep = (IPEndPoint)_listener.LocalEndpoint;
                return "http://127.0.0.1:" + ep.Port + path;
            }

            private async Task Loop()
            {
                while (_running)
                {
                    try
                    {
                        TcpClient c = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                        Task ignored = Task.Run(() => Serve(c));
                    }
                    catch { if (!_running) break; }
                }
            }

            private void Serve(TcpClient c)
            {
                using (c)
                using (NetworkStream ns = c.GetStream())
                {
                    byte[] buf = new byte[8192];
                    MemoryStream ms = new MemoryStream();
                    int headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        int r = ns.Read(buf, 0, buf.Length);
                        if (r <= 0) return;
                        ms.Write(buf, 0, r);
                        byte[] cur = ms.ToArray();
                        for (int i = 0; i <= cur.Length - 4; i++)
                            if (cur[i] == 13 && cur[i + 1] == 10 && cur[i + 2] == 13 && cur[i + 3] == 10) { headerEnd = i; break; }
                    }

                    Interlocked.Increment(ref RequestCount);

                    string head = Encoding.ASCII.GetString(ms.ToArray(), 0, headerEnd);
                    bool hasRange = false;
                    long rangeStart = 0;
                    long rangeEnd = _payload.Length - 1;
                    string ifRange = null;

                    foreach (string line in head.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                        {
                            hasRange = true;
                            string spec = line.Substring("Range: bytes=".Length).Trim();
                            string[] parts = spec.Split('-');
                            long.TryParse(parts[0], out rangeStart);
                            if (parts.Length > 1 && parts[1].Length > 0) long.TryParse(parts[1], out rangeEnd);
                        }
                        else if (line.StartsWith("If-Range:", StringComparison.OrdinalIgnoreCase))
                        {
                            ifRange = line.Substring("If-Range:".Length).Trim();
                            Interlocked.Increment(ref IfRangeSeen);
                        }
                    }

                    if (rangeEnd >= _payload.Length) rangeEnd = _payload.Length - 1;
                    if (rangeStart < 0) rangeStart = 0;

                    int active = Interlocked.Increment(ref _active);
                    try
                    {
                        int observed;
                        while (active > (observed = MaxObservedConcurrency))
                            Interlocked.CompareExchange(ref MaxObservedConcurrency, active, observed);

                        if (MaxConcurrent > 0 && active > MaxConcurrent)
                        {
                            Interlocked.Increment(ref RateLimitedCount);
                            if (RateLimitStatusCode == 403)
                                WriteHead(ns, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                            else
                                WriteHead(ns, "HTTP/1.1 429 Too Many Requests\r\nRetry-After: 1\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                            return;
                        }

                        StringBuilder extra = new StringBuilder();
                        if (!string.IsNullOrEmpty(_etag)) extra.Append("ETag: " + _etag + "\r\n");
                        if (!string.IsNullOrEmpty(_digestHeader)) extra.Append("Digest: " + _digestHeader + "\r\n");
                        extra.Append("Last-Modified: Wed, 01 Jan 2025 00:00:00 GMT\r\n");

                        bool served206 = hasRange && (ifRange == null || string.Equals(ifRange, _etag, StringComparison.Ordinal));

                        if (served206)
                        {
                            long length = rangeEnd - rangeStart + 1;
                            string h = string.Format(
                                "HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\n{0}Content-Type: application/octet-stream\r\n" +
                                "Content-Range: bytes {1}-{2}/{3}\r\nContent-Length: {4}\r\nConnection: close\r\n\r\n",
                                extra, rangeStart, rangeEnd, _payload.Length, length);
                            WriteHead(ns, h);
                            WriteRange(ns, (int)rangeStart, (int)length);
                            return;
                        }

                        string full = "HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\n" + extra +
                                      "Content-Type: application/octet-stream\r\nContent-Length: " + _payload.Length +
                                      "\r\nConnection: close\r\n\r\n";
                        WriteHead(ns, full);
                        WriteRange(ns, 0, _payload.Length);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _active);
                    }
                }
            }

            private void WriteRange(NetworkStream ns, int offset, int length)
            {
                int limit = (MaxBytesPerResponse > 0 && length > MaxBytesPerResponse) ? MaxBytesPerResponse : length;
                int sent = 0;
                while (sent < limit)
                {
                    int chunk = Math.Min(32768, limit - sent);
                    ns.Write(_payload, offset + sent, chunk);
                    sent += chunk;
                    Thread.Sleep(1);
                }
                ns.Flush();
            }

            private static void WriteHead(NetworkStream ns, string head)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(head);
                ns.Write(bytes, 0, bytes.Length);
                ns.Flush();
            }

            public void Dispose()
            {
                _running = false;
                try { _listener.Stop(); } catch { }
            }
        }

        /// <summary>
        /// Whole-file checksums: a server digest is captured at probe time and enforced at the
        /// end; a wrong digest fails the download instead of reporting a finished file; the
        /// stored SHA-256 makes the download re-checkable; the parser reads every form a user or
        /// a server can express.
        /// </summary>
        private static string RunIntegrityTest()
        {
            byte[] data = new byte[1024 * 1024];
            new Random(9001).NextBytes(data);
            string expected = Sha256Hex(data);
            string announced = "sha-256=" + Convert.ToBase64String(Sha256Bytes(data));
            string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "integrity_ok.bin");

            using (FeatureServer srv = new FeatureServer(18940, data, announced, "\"v1\""))
            {
                DeleteTestArtefact(outPath);
                DownloadItem item = DownloadAndReturn(srv.UrlFor("/ok.bin"), "ok.bin", outPath, 4, 0);

                if (item.Status != "Completed")
                    return "a verifiable download ended as " + item.Status + ": " + item.ErrorMessage;
                if (string.IsNullOrEmpty(item.ExpectedHash))
                    return "the announced Digest header was not captured (ExpectedHash is empty)";
                if (!string.Equals(item.Sha256, expected, StringComparison.OrdinalIgnoreCase))
                    return "the stored SHA-256 is wrong: " + item.Sha256;
                if (File.Exists(outPath + ".hyperfetch.json"))
                    return "resume metadata survived a completed download";
                DeleteTestArtefact(outPath);
            }

            string bogus = "sha-256=" + Convert.ToBase64String(new byte[32]);
            using (FeatureServer srv = new FeatureServer(18941, data, bogus, "\"v1\""))
            {
                DeleteTestArtefact(outPath);
                DownloadItem item = DownloadAndReturn(srv.UrlFor("/ok.bin"), "ok.bin", outPath, 4, 0);

                if (item.Status == "Completed")
                    return "a wrong announced digest was reported as Completed";
                if (string.IsNullOrEmpty(item.ErrorMessage) ||
                    item.ErrorMessage.IndexOf("Checksum mismatch", StringComparison.OrdinalIgnoreCase) < 0)
                    return "the mismatch reason was lost: " + item.ErrorMessage;
                if (!File.Exists(outPath))
                    return "the mismatching file was deleted, so the user cannot inspect it";
                DeleteTestArtefact(outPath);
            }

            HashExpectation parsed = HashExpectation.Parse("sha256:" + expected, "user");
            if (parsed == null || parsed.Algo != HashAlgorithmKind.Sha256 || parsed.Hex != expected)
                return "\"sha256:<hex>\" did not parse";

            parsed = HashExpectation.Parse(expected.Substring(0, 40) + " *file.iso", "user");
            if (parsed == null || parsed.Algo != HashAlgorithmKind.Sha1)
                return "a naked 40-character digest with a trailing file name was not read as SHA-1";

            parsed = HashExpectation.Parse("md5=" + Convert.ToBase64String(Md5Bytes(data)), "user");
            if (parsed == null || parsed.Algo != HashAlgorithmKind.Md5)
                return "\"md5=<base64>\" did not parse";

            if (HashExpectation.Parse("this-is-not-a-digest", "user") != null)
                return "garbage text was accepted as a digest";

            parsed = HashExpectation.FromHeaderValue("Repr-Digest", "sha-256=:" + Convert.ToBase64String(Sha256Bytes(data)) + ":", "Repr-Digest");
            if (parsed == null || parsed.Algo != HashAlgorithmKind.Sha256)
                return "the RFC 9530 Repr-Digest form did not parse";

            string crcPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crc32_vector.bin");
            File.WriteAllBytes(crcPath, Encoding.ASCII.GetBytes("123456789"));
            string crcProblem;
            string crc = FileHasher.ComputeHex(crcPath, HashAlgorithmKind.Crc32, out crcProblem);
            DeleteTestArtefact(crcPath);
            if (!string.Equals(crc, "cbf43926", StringComparison.OrdinalIgnoreCase))
                return "CRC32 of \"123456789\" was " + (crc ?? crcProblem) + " instead of cbf43926";

            return null;
        }

        /// <summary>
        /// A partial file that does not belong to the payload now served (an older build under
        /// the same URL) must not be resumed: the engine spot-checks written bytes, throws the
        /// plan away and fetches the whole file again.
        /// </summary>
        private static string RunResumeChangedFileTest()
        {
            byte[] data = new byte[3 * 1024 * 1024];
            new Random(31337).NextBytes(data);
            string expected = Sha256Hex(data);

            using (FeatureServer srv = new FeatureServer(18942, data, null, "\"fresh\""))
            {
                string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resume_changed.bin");
                DeleteTestArtefact(outPath);

                byte[] stale = new byte[data.Length];
                for (int i = 0; i < stale.Length; i++) stale[i] = 0xAA;
                File.WriteAllBytes(outPath, stale);

                DownloadItem item = new DownloadItem
                {
                    Url = srv.UrlFor("/changed.bin"),
                    FileName = "changed.bin",
                    SavePath = outPath,
                    Category = "Programs",
                    MaxConnections = 4,
                    SupportsRange = true,
                    TotalBytes = data.Length,
                    Segments = new List<SegmentState>
                    {
                        new SegmentState { Id = 1, StartByte = 0, CurrentByte = 1536 * 1024, EndByte = data.Length - 1, Status = "Paused" }
                    }
                };

                DownloadRunner runner = new DownloadRunner(item, null);
                runner.Start();
                while (runner.IsRunning) Thread.Sleep(30);

                string actual = File.Exists(outPath) ? Sha256Hex(File.ReadAllBytes(outPath)) : "(missing)";
                bool restarted = !string.IsNullOrEmpty(item.RestartReason);
                DeleteTestArtefact(outPath);

                if (item.Status != "Completed")
                    return "resuming over a foreign partial file ended as " + item.Status + ": " + item.ErrorMessage;
                if (!restarted)
                    return "the engine resumed over foreign bytes without noticing (no restart reason recorded)";
                if (actual != expected)
                    return "the resumed file is corrupt: " + actual.Substring(0, 16) + " vs " + expected.Substring(0, 16);
            }

            return null;
        }

        /// <summary>
        /// Free-space guard and digest parsing, checked directly: a transfer bigger than the
        /// volume must be refused with a usable message before anything is preallocated.
        /// </summary>
        private static string RunSpaceAndDigestGuardTest()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            long freeBytes;
            string problem;

            if (!DiskGuard.Check(dir, 1024, out freeBytes, out problem))
                return "the guard blocked a 1 KB download: " + problem;

            DriveInfo drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir)));
            long impossible = drive.AvailableFreeSpace + 1024L * 1024 * 1024;
            if (DiskGuard.Check(dir, impossible, out freeBytes, out problem))
                return "the guard allowed a download larger than the free space";

            if (problem == null || problem.IndexOf("Not enough free disk space", StringComparison.OrdinalIgnoreCase) < 0)
                return "the guard message is not actionable: " + problem;

            if (!DiskGuard.Check(dir, 0, out freeBytes, out problem))
                return "the guard rejected a zero-length download: " + problem;

            return null;
        }

        /// <summary>
        /// Adaptive connections: a host that only allows two parallel connections answers 429
        /// to the rest, so the engine must shrink its pool and still finish byte-exact; and a
        /// resume must carry If-Range so a changed file cannot be stitched together.
        /// </summary>
        private static string RunAdaptiveConnectionsTest()
        {
            byte[] data = new byte[4 * 1024 * 1024];
            new Random(5150).NextBytes(data);
            string expected = Sha256Hex(data);
            string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "adaptive_conn.bin");

            using (FeatureServer srv = new FeatureServer(18943, data, null, "\"abc123\""))
            {
                srv.MaxConcurrent = 2;
                DeleteTestArtefact(outPath);

                DownloadItem item = DownloadAndReturn(srv.UrlFor("/limited.bin"), "limited.bin", outPath, 8, 0);

                string actual = File.Exists(outPath) ? Sha256Hex(File.ReadAllBytes(outPath)) : "(missing)";
                int adaptive = item.AdaptiveConnections;
                int rateLimited = srv.RateLimitedCount;
                int observed = srv.MaxObservedConcurrency;
                DeleteTestArtefact(outPath);

                if (item.Status != "Completed")
                    return "a rate-limited download ended as " + item.Status + ": " + item.ErrorMessage;
                if (actual != expected)
                    return "the rate-limited download is corrupt";
                if (rateLimited == 0)
                    return "the test server never rate limited (concurrency peaked at " + observed + "), scenario not exercised";
                if (adaptive >= 8)
                    return "the engine kept all 8 connections against a host allowing 2 (adaptive=" + adaptive + ")";
                if (adaptive < 1)
                    return "adaptation produced an impossible connection count: " + adaptive;
            }

            using (FeatureServer srv = new FeatureServer(18944, data, null, "\"abc123\""))
            {
                string resumePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ifrange.bin");
                DeleteTestArtefact(resumePath);

                int prefix = 1024 * 1024;
                byte[] head = new byte[prefix];
                Array.Copy(data, head, prefix);
                File.WriteAllBytes(resumePath, head);

                DownloadItem item = new DownloadItem
                {
                    Url = srv.UrlFor("/resume.bin"),
                    FileName = "resume.bin",
                    SavePath = resumePath,
                    Category = "Programs",
                    MaxConnections = 2,
                    SupportsRange = true,
                    TotalBytes = data.Length,
                    ETag = "\"abc123\"",
                    Segments = new List<SegmentState>
                    {
                        new SegmentState { Id = 1, StartByte = 0, CurrentByte = prefix, EndByte = data.Length - 1, Status = "Paused" }
                    }
                };

                DownloadRunner runner = new DownloadRunner(item, null);
                runner.Start();
                while (runner.IsRunning) Thread.Sleep(30);

                string actual = File.Exists(resumePath) ? Sha256Hex(File.ReadAllBytes(resumePath)) : "(missing)";
                int ifRange = srv.IfRangeSeen;
                DeleteTestArtefact(resumePath);

                if (item.Status != "Completed")
                    return "the resumed download ended as " + item.Status + ": " + item.ErrorMessage;
                if (actual != expected)
                    return "the resumed download is corrupt";
                if (ifRange == 0)
                    return "a resume never sent If-Range, so a file that changed cannot be detected";
            }

            return null;
        }

        /// <summary>
        /// Removes a test artefact and the resume metadata the engine keeps next to it.
        /// (Failed/paused items intentionally keep that metadata so Resume can continue.)
        /// </summary>
        private static void DeleteTestArtefact(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            try { if (File.Exists(path + ".hyperfetch.json")) File.Delete(path + ".hyperfetch.json"); } catch { }
        }

        private static string CheckSegmentCoverage(DownloadItem item)
        {
            if (item.Segments == null || item.Segments.Count == 0) return "no segments recorded";
            List<SegmentState> segs = new List<SegmentState>(item.Segments);
            segs.Sort((a, b) => a.StartByte.CompareTo(b.StartByte));
            long expected = 0;
            foreach (SegmentState s in segs)
            {
                if (s.StartByte != expected)
                    return "gap or overlap at byte " + s.StartByte + " while " + expected + " was expected";
                expected = s.EndByte + 1;
            }
            if (item.TotalBytes > 0 && expected != item.TotalBytes)
                return "coverage ends at " + expected + " but the file is " + item.TotalBytes + " bytes";
            return null;
        }

        private static DownloadItem DownloadAndReturn(string url, string fileName, string outPath, int connections, long presetTotal)
        {
            DownloadItem item = new DownloadItem
            {
                Url = url,
                FileName = fileName,
                SavePath = outPath,
                Category = "Programs",
                MaxConnections = connections,
                TotalBytes = presetTotal
            };

            DownloadRunner runner = new DownloadRunner(item, null);
            runner.Start();
            while (runner.IsRunning) Thread.Sleep(30);
            return item;
        }

        /// <summary>
        /// Protocol misbehaviour matrix. Every mode must end with either a byte-exact file or
        /// a clear Error - never a silently corrupt file reported as Completed.
        /// </summary>
        private static string RunMisbehavingServerTest()
        {
            // Bigger than 2 x MinSplitBytes (256 KB) so the engine really opens several
            // connections; a small file is never split, which would make the
            // "acceleration preserved" assertion meaningless.
            byte[] data = new byte[3 * 1024 * 1024];
            new Random(2024).NextBytes(data);
            string expected = Sha256Hex(data);

            string[][] cases = new string[][]
            {
                new string[] { "shifted",    "silent full-body answers to range requests", "any" },
                new string[] { "shortbody",  "connection dropped before the range is complete", "any" },
                new string[] { "chunked",    "chunked body without Content-Length", "any" },
                new string[] { "gzip",       "gzip content-coding on the body", "any" },
                new string[] { "range416",   "416 to every Range request", "any" },
                new string[] { "flaky429",   "rate limited with Retry-After, then served", "multi" },
                new string[] { "droponce",   "connection dropped mid-range once", "any" },
                new string[] { "failone",    "one byte range permanently forbidden", "error403" }
            };

            int port = 18926;
            foreach (string[] c in cases)
            {
                string mode = c[0];
                using (MisbehavingServer srv = new MisbehavingServer(port, data, mode))
                {
                    string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "misbehave_" + mode + ".bin");
                    if (File.Exists(outPath)) File.Delete(outPath);

                    DownloadItem item = DownloadAndReturn(srv.UrlFor("/file.bin"), "file.bin", outPath, 8, 0);
                    bool exists = File.Exists(outPath);
                    string actual = exists ? Sha256Hex(File.ReadAllBytes(outPath)) : "(missing)";

                    if (c[2] == "error403")
                    {
                        if (item.Status == "Completed")
                            return "mode '" + mode + "' (" + c[1] + ") was reported as Completed";
                        if (string.IsNullOrEmpty(item.ErrorMessage) || item.ErrorMessage.IndexOf("403") < 0)
                            return "mode '" + mode + "' lost the real reason: " + item.ErrorMessage;
                    }
                    else if (mode == "shortbody")
                    {
                        // A body cut short can be recovered by resuming at the byte where it
                        // stopped, so a byte-exact Completed is a correct outcome. What must never
                        // happen is Completed with the wrong bytes, or a failure without a reason.
                        if (item.Status == "Completed" && actual != expected)
                            return "mode 'shortbody' (connection dropped before the range is complete) was reported as Completed with corrupt bytes";
                        if (item.Status != "Completed" && string.IsNullOrEmpty(item.ErrorMessage))
                            return "mode 'shortbody' failed without an error message";
                    }
                    else
                    {
                        if (item.Status != "Completed")
                            return "mode '" + mode + "' (" + c[1] + ") ended as " + item.Status + ": " + item.ErrorMessage;
                        if (actual != expected)
                            return "mode '" + mode + "' (" + c[1] + ") produced corrupt bytes";
                        string coverage = CheckSegmentCoverage(item);
                        if (coverage != null) return "mode '" + mode + "': " + coverage;
                        if (c[2] == "multi" && item.Segments.Count < 2)
                            return "mode '" + mode + "' (" + c[1] + ") lost multi-connection acceleration, ended with " +
                                   item.Segments.Count + " segment(s)";
                    }

                    DeleteTestArtefact(outPath);
                }
                port++;
            }

            return null;
        }

        /// <summary>
        /// A stale plan (gap in the middle, file longer than the plan says) must not be
        /// resumed blindly: the engine has to rebuild it and still deliver exact bytes.
        /// </summary>
        private static string RunStalePlanTest()
        {
            byte[] data = new byte[512 * 1024];
            new Random(777).NextBytes(data);
            string expected = Sha256Hex(data);

            using (MisbehavingServer srv = new MisbehavingServer(18930, data, "normal"))
            {
                string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "stale_plan.bin");
                if (File.Exists(outPath)) File.Delete(outPath);

                // Preallocate the file with garbage, then hand the runner a plan with a hole.
                File.WriteAllBytes(outPath, new byte[data.Length]);

                DownloadItem item = new DownloadItem
                {
                    Url = srv.UrlFor("/file.bin"),
                    FileName = "stale_plan.bin",
                    SavePath = outPath,
                    Category = "Programs",
                    MaxConnections = 8,
                    SupportsRange = true,
                    TotalBytes = data.Length,
                    Segments = new List<SegmentState>
                    {
                        new SegmentState { Id = 1, StartByte = 0, CurrentByte = 102400, EndByte = 102399, Status = "Completed" },
                        new SegmentState { Id = 2, StartByte = 204800, CurrentByte = 204800, EndByte = data.Length - 1, Status = "Waiting" }
                    }
                };

                DownloadRunner runner = new DownloadRunner(item, null);
                runner.Start();
                while (runner.IsRunning) Thread.Sleep(30);

                if (item.Status != "Completed")
                    return "stale plan run ended as " + item.Status + ": " + item.ErrorMessage;

                string actual = Sha256Hex(File.ReadAllBytes(outPath));
                string coverage = CheckSegmentCoverage(item);
                DeleteTestArtefact(outPath);

                if (coverage != null) return "stale plan was resumed without repair: " + coverage;
                if (actual != expected) return "stale plan produced corrupt bytes";
            }

            return null;
        }

        /// <summary>
        /// A truncated .exe must not be reported as a finished download: the PE headers
        /// describe more bytes than the file holds.
        /// </summary>
        private static string RunPeValidationTest()
        {
            string realExe = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TestSuite.exe"));
            if (!File.Exists(realExe)) return "TestSuite.exe not found for the PE test";

            byte[] full = File.ReadAllBytes(realExe);

            // Sanity: the validator must accept the real, complete binary.
            string problem;
            if (!FileIntegrity.ValidateCompletedBinary(realExe, out problem))
                return "valid PE was rejected: " + problem;

            using (MisbehavingServer srv = new MisbehavingServer(18931, full, "normal"))
            {
                string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pe_ok.exe");
                if (File.Exists(outPath)) File.Delete(outPath);

                DownloadItem item = DownloadAndReturn(srv.UrlFor("/app.exe"), "pe_ok.exe", outPath, 8, 0);
                if (item.Status != "Completed") return "complete PE download ended as " + item.Status + ": " + item.ErrorMessage;
                if (Sha256Hex(File.ReadAllBytes(outPath)) != Sha256Hex(full)) return "complete PE download was byte-different";
                DeleteTestArtefact(outPath);
            }

            // Truncated PE: size matches what the (broken) server advertised, so only the
            // structural check can catch it.
            byte[] cut = new byte[full.Length * 4 / 5];
            Array.Copy(full, cut, cut.Length);
            using (MisbehavingServer srv = new MisbehavingServer(18932, cut, "normal"))
            {
                string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pe_cut.exe");
                if (File.Exists(outPath)) File.Delete(outPath);

                DownloadItem item = DownloadAndReturn(srv.UrlFor("/app.exe"), "pe_cut.exe", outPath, 8, 0);
                DeleteTestArtefact(outPath);

                if (item.Status == "Completed")
                    return "truncated .exe was reported as Completed";
                if (string.IsNullOrEmpty(item.ErrorMessage) || item.ErrorMessage.IndexOf("truncated", StringComparison.OrdinalIgnoreCase) < 0)
                    return "truncated .exe failed without a truncation message: " + item.ErrorMessage;
            }

            // Non-PE content must never be rejected by the structural check.
            string zipPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pe_notpe.zip");
            File.WriteAllBytes(zipPath, new byte[] { 0x50, 0x4B, 0x03, 0x04, 1, 2, 3, 4 });
            bool zipOk = FileIntegrity.ValidateCompletedBinary(zipPath, out problem);
            File.Delete(zipPath);
            if (!zipOk) return "non-PE file was rejected: " + problem;

            return null;
        }

        /// <summary>
        /// Concurrent writers must never duplicate or drop bytes. Repeated downloads of the
        /// same payload with many connections must be hash-identical every time.
        /// </summary>
        private static string RunConcurrentWriteStressTest()
        {
            byte[] data = new byte[4 * 1024 * 1024];
            new Random(31337).NextBytes(data);
            string expected = Sha256Hex(data);

            using (MisbehavingServer srv = new MisbehavingServer(18933, data, "normal"))
            {
                string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "race_stress.bin");
                for (int round = 1; round <= 3; round++)
                {
                    if (File.Exists(outPath)) File.Delete(outPath);
                    DownloadItem item = DownloadAndReturn(srv.UrlFor("/big.bin"), "race_stress.bin", outPath, 16, 0);

                    if (item.Status != "Completed")
                        return "round " + round + " ended as " + item.Status + ": " + item.ErrorMessage;

                    string coverage = CheckSegmentCoverage(item);
                    if (coverage != null) return "round " + round + ": " + coverage;

                    long declared = 0;
                    foreach (SegmentState s in item.Segments) declared += s.EndByte - s.StartByte + 1;
                    if (item.TotalBytes > 0 && declared != item.TotalBytes)
                        return "round " + round + ": segments declare " + declared + " bytes for a " + item.TotalBytes + " byte file";

                    string actual = Sha256Hex(File.ReadAllBytes(outPath));
                    if (actual != expected)
                        return "round " + round + ": concurrent writes produced " + actual.Substring(0, 16) + " instead of " + expected.Substring(0, 16);
                }
                if (File.Exists(outPath)) File.Delete(outPath);
            }

            return null;
        }

        private static void ServeRange(TcpClient c, byte[] data, ref int counter)
        {
            using (c)
            using (NetworkStream ns = c.GetStream())
            {
                byte[] reqBuf = new byte[4096];
                int r = ns.Read(reqBuf, 0, reqBuf.Length);
                if (r <= 0) return;

                string reqStr = Encoding.ASCII.GetString(reqBuf, 0, r);
                long start = 0;
                long end = data.Length - 1;
                bool hasRange = false;

                foreach (string line in reqStr.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                    {
                        hasRange = true;
                        string spec = line.Substring("Range: bytes=".Length).Trim();
                        string[] parts = spec.Split('-');
                        long.TryParse(parts[0], out start);
                        if (parts.Length > 1 && !string.IsNullOrEmpty(parts[1]))
                            long.TryParse(parts[1], out end);
                    }
                }

                if (hasRange) Interlocked.Increment(ref counter);
                end = Math.Min(end, data.Length - 1);
                long len = end - start + 1;

                string hdr = hasRange
                    ? string.Format("HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nContent-Disposition: attachment; filename=\"sample_archive.zip\"\r\nContent-Range: bytes {0}-{1}/{2}\r\nContent-Length: {3}\r\nConnection: close\r\n\r\n",
                        start, end, data.Length, len)
                    : string.Format("HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Length: {0}\r\nConnection: close\r\n\r\n", data.Length);

                byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
                ns.Write(hdrBytes, 0, hdrBytes.Length);

                int offset = (int)start;
                int rem = (int)len;
                while (rem > 0)
                {
                    int chunk = Math.Min(32768, rem);
                    ns.Write(data, offset, chunk);
                    offset += chunk;
                    rem -= chunk;
                    Thread.Sleep(4);
                }
                ns.Flush();
            }
        }

        private static byte[] Sha256Bytes(byte[] data)
        {
            using (SHA256 sha = SHA256.Create()) return sha.ComputeHash(data);
        }

        private static byte[] Md5Bytes(byte[] data)
        {
            using (MD5 md5 = MD5.Create()) return md5.ComputeHash(data);
        }

        private static string Md5Hex(byte[] data)
        {
            using (MD5 md5 = MD5.Create())
            {
                StringBuilder sb = new StringBuilder(32);
                foreach (byte b in md5.ComputeHash(data)) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static string Sha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                StringBuilder sb = new StringBuilder(64);
                foreach (byte b in sha.ComputeHash(data)) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static string RunExcludedHostTest()
        {
            if (!AppConfig.IsExcludedHost("https://web.telegram.org/k/d/1484203921", null))
                return "web.telegram.org/k/d should be excluded";
            if (!AppConfig.IsExcludedHost("https://web.telegram.org/k/stream/doc.pdf", null))
                return "web.telegram.org/k/stream should be excluded";
            if (!AppConfig.IsExcludedHost("https://webk.telegram.org/a/stream/doc.pdf", null))
                return "webk.telegram.org should be excluded";
            if (!AppConfig.IsExcludedHost("https://webz.telegram.org/file.pdf", null))
                return "webz.telegram.org should be excluded";
            if (!AppConfig.IsExcludedHost("https://web.whatsapp.com/doc/abc.pdf", null))
                return "web.whatsapp.com should be excluded";
            if (!AppConfig.IsExcludedHost("https://custom.test.com/file.pdf", "test.com"))
                return "custom test.com should be excluded";
            if (!AppConfig.IsExcludedHost("https://sub.wildcard.org/file.pdf", "*.wildcard.org"))
                return "wildcard.org should be excluded";

            if (AppConfig.IsExcludedHost("https://proof.ovh.net/files/100Mb.dat", null))
                return "proof.ovh.net should NOT be excluded";
            if (AppConfig.IsExcludedHost("https://drive.usercontent.google.com/download?id=123", null))
                return "google drive should NOT be excluded";

            // Test mock server answering 302 without Location (like Telegram Web nginx does for direct /k/d/... requests)
            int noLocPort = 18935;
            TcpListener noLocServer = new TcpListener(IPAddress.Loopback, noLocPort);
            noLocServer.Start();
            bool running = true;
            Task.Run(async () =>
            {
                while (running)
                {
                    try
                    {
                        TcpClient client = await noLocServer.AcceptTcpClientAsync().ConfigureAwait(false);
                        Task.Run(() =>
                        {
                            using (client)
                            using (NetworkStream ns = client.GetStream())
                            {
                                byte[] buf = new byte[1024];
                                int read = ns.Read(buf, 0, buf.Length);
                                if (read > 0)
                                {
                                    string resp = "HTTP/1.1 302 Found\r\nContent-Type: text/html\r\nContent-Length: 21\r\nConnection: close\r\n\r\n<h1>Web Client</h1>";
                                    byte[] b = Encoding.UTF8.GetBytes(resp);
                                    ns.Write(b, 0, b.Length);
                                }
                            }
                        });
                    }
                    catch { if (!running) break; }
                }
            });

            try
            {
                string testOut = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test_noloc.bin");
                if (File.Exists(testOut)) File.Delete(testOut);
                DownloadItem item = new DownloadItem
                {
                    Url = "http://127.0.0.1:" + noLocPort + "/fake_tg/doc.pdf",
                    SavePath = testOut,
                    FileName = "doc.pdf"
                };
                DownloadRunner runner = new DownloadRunner(item, null);
                runner.Start();
                while (runner.IsRunning) Thread.Sleep(50);

                if (item.Status != "Error")
                {
                    return "Download against 302 without location should have failed with Error, got: " + item.Status;
                }
                if (string.IsNullOrEmpty(item.ErrorMessage) || item.ErrorMessage.IndexOf("without a target Location", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return "ErrorMessage should mention missing target Location header, got: " + item.ErrorMessage;
                }
            }
            finally
            {
                running = false;
                try { noLocServer.Stop(); } catch { }
            }

            return null;
        }

        private static string RunCustomSpeedAndProbeTest()
        {
            if (ProbeDisplay.ParseSpeedLimitKbps("512", false) != 512) return "512 KB/s parse failed";
            if (ProbeDisplay.ParseSpeedLimitKbps("2.5", true) != 2560) return "2.5 MB/s parse failed";
            if (ProbeDisplay.ParseSpeedLimitKbps("2,5", true) != 2560) return "comma decimal 2,5 MB/s parse failed";
            if (ProbeDisplay.ParseSpeedLimitKbps("0", false) != 0) return "0 parse failed";
            if (ProbeDisplay.ParseSpeedLimitKbps("-10", false) != -1) return "negative speed should fail";
            if (ProbeDisplay.ParseSpeedLimitKbps("invalid", false) != -1) return "non-numeric speed should fail";
            if (ProbeDisplay.ParseSpeedLimitKbps("2000000", false) != 1000000) return "max clamp failed";

            WebHeaderCollection h1 = new WebHeaderCollection();
            h1["CF-Ray"] = "8a9911-SIN";
            if (ServerOriginResolver.PopLocationFromHeaders(h1) != "Singapore, SG")
                return "CF-Ray SIN PoP decode failed";

            WebHeaderCollection h2 = new WebHeaderCollection();
            h2["X-Amz-Cf-Pop"] = "FRA56-P1";
            if (ServerOriginResolver.PopLocationFromHeaders(h2) != "Frankfurt, DE")
                return "CloudFront FRA PoP decode failed";

            WebHeaderCollection h3 = new WebHeaderCollection();
            h3["X-Served-By"] = "cache-nrt20045-NRT";
            if (ServerOriginResolver.PopLocationFromHeaders(h3) != "Tokyo, JP")
                return "Fastly NRT PoP decode failed";

            if (!ServerOriginResolver.IsLocalOrPrivate(IPAddress.Parse("127.0.0.1"))) return "127.0.0.1 must be local";
            if (!ServerOriginResolver.IsLocalOrPrivate(IPAddress.Parse("192.168.1.10"))) return "192.168.1.10 must be private";
            if (ServerOriginResolver.IsLocalOrPrivate(IPAddress.Parse("1.1.1.1"))) return "1.1.1.1 must be public";

            AppConfig cfgDef = new AppConfig();
            if (!cfgDef.AskBeforeCapture) return "AppConfig.AskBeforeCapture should default to true";
            System.Web.Script.Serialization.JavaScriptSerializer ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            AppConfig roundFalse = ser.Deserialize<AppConfig>("{\"AskBeforeCapture\":false}");
            if (roundFalse.AskBeforeCapture) return "AppConfig.AskBeforeCapture failed to deserialize false";
            AppConfig roundOmitted = ser.Deserialize<AppConfig>("{\"ServerPort\":10015}");
            if (!roundOmitted.AskBeforeCapture) return "AppConfig.AskBeforeCapture should stay true when omitted from legacy JSON";

            // Live loopback probe to confirm ServerIp, ServerLocation, LatencyMs population
            TcpListener srv = new TcpListener(IPAddress.Loopback, 0);
            srv.Start();
            int port = ((IPEndPoint)srv.LocalEndpoint).Port;
            bool running = true;
            byte[] payload = new byte[4096];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i & 0xff);
            Task.Run(async () =>
            {
                while (running)
                {
                    try
                    {
                        TcpClient cli = await srv.AcceptTcpClientAsync().ConfigureAwait(false);
                        Task.Run(() =>
                        {
                            using (cli)
                            using (NetworkStream ns = cli.GetStream())
                            {
                                byte[] reqBuf = new byte[1024];
                                ns.Read(reqBuf, 0, reqBuf.Length);
                                string hdr = "HTTP/1.1 200 OK\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n";
                                byte[] hb = Encoding.ASCII.GetBytes(hdr);
                                ns.Write(hb, 0, hb.Length);
                                ns.Write(payload, 0, payload.Length);
                            }
                        });
                    }
                    catch { if (!running) break; }
                }
            });

            string tempFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test_probe_meta.bin");
            try
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
                DownloadItem it = new DownloadItem
                {
                    Url = "http://127.0.0.1:" + port + "/test_probe_meta.bin",
                    FileName = "test_probe_meta.bin",
                    SavePath = tempFile,
                    Category = "Programs",
                    MaxConnections = 2
                };
                DownloadRunner runner = new DownloadRunner(it, null);
                runner.Start();
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (runner.IsRunning && DateTime.UtcNow < deadline) Thread.Sleep(30);

                if (it.Status != "Completed") return "Loopback probe download did not complete: " + it.Status + " / " + it.ErrorMessage;
                if (it.ServerIp != "127.0.0.1") return "Expected ServerIp 127.0.0.1, got: " + it.ServerIp;
                if (it.ServerLocation != "Localhost (127.0.0.1)") return "Expected Localhost (127.0.0.1), got: " + it.ServerLocation;
                if (!it.LatencyMs.HasValue || it.LatencyMs.Value <= 0) return "Expected positive LatencyMs, got: " + it.LatencyMs;

                string json = ser.Serialize(it);
                DownloadItem rt = ser.Deserialize<DownloadItem>(json);
                if (rt.ServerLocation != "Localhost (127.0.0.1)" || rt.LatencyMs != it.LatencyMs)
                    return "DownloadItem probe metadata JSON roundtrip mismatch";
            }
            finally
            {
                running = false;
                try { srv.Stop(); } catch { }
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
                try { if (File.Exists(tempFile + ".hyperfetch.json")) File.Delete(tempFile + ".hyperfetch.json"); } catch { }
            }
            return null;
        }

        private static string RunProgressCenteringAndAnchorTest()
        {
            string result = null;
            Thread sta = new Thread(() =>
            {
                try
                {
                    DownloadItem item = new DownloadItem
                    {
                        Url = "http://127.0.0.1:18999/archive.zip",
                        FileName = "archive.zip",
                        SavePath = Path.Combine(Path.GetTempPath(), "hf_missing_anchor.zip"),
                        Category = "Compressed",
                        Status = "Downloading",
                        TotalBytes = 1048576,
                        DownloadedBytes = 524288,
                        ServerIp = "127.0.0.1",
                        ServerLocation = "Localhost (127.0.0.1)",
                        LatencyMs = 12
                    };

                    Rectangle wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
                    Point anchor = new Point(wa.X + Math.Min(650, wa.Width / 2), wa.Y + Math.Min(420, wa.Height / 2));

                    using (DownloadProgressForm frm = new DownloadProgressForm(item, null, anchor))
                    {
                        frm.ShowInTaskbar = false;
                        frm.Show();
                        System.Windows.Forms.Application.DoEvents();

                        int cx1 = frm.Left + (frm.Width / 2);
                        int cy1 = frm.Top + (frm.Height / 2);
                        if (Math.Abs(cx1 - anchor.X) > 20 || Math.Abs(cy1 - anchor.Y) > 20)
                        {
                            result = string.Format("Progress form did not open at anchor {0} (got center {1},{2} pos {3},{4})", anchor, cx1, cy1, frm.Left, frm.Top);
                            return;
                        }

                        item.Status = "Completed";
                        item.DownloadedBytes = item.TotalBytes;
                        frm.SwitchToCompletedMode();
                        System.Windows.Forms.Application.DoEvents();

                        if (frm.Left <= 25 && frm.Top <= 25 && anchor.X > 420 && anchor.Y > 280)
                        {
                            result = string.Format("Completed mode jumped to top-left ({0},{1})", frm.Left, frm.Top);
                            return;
                        }
                        int cx2 = frm.Left + (frm.Width / 2);
                        int cy2 = frm.Top + (frm.Height / 2);
                        if (Math.Abs(cx2 - cx1) > 40 || Math.Abs(cy2 - cy1) > 40)
                        {
                            result = string.Format("Completed mode drifted from anchor center ({0},{1}) -> ({2},{3})", cx1, cy1, cx2, cy2);
                            return;
                        }

                        frm.SwitchToProgressMode();
                        System.Windows.Forms.Application.DoEvents();
                        int cx3 = frm.Left + (frm.Width / 2);
                        int cy3 = frm.Top + (frm.Height / 2);
                        if (Math.Abs(cx3 - cx1) > 40 || Math.Abs(cy3 - cy1) > 40)
                        {
                            result = string.Format("Returning to progress mode drifted center ({0},{1}) -> ({2},{3})", cx1, cy1, cx3, cy3);
                            return;
                        }
                    }

                    // Ensure explicit offscreen manual positioning used by tests stays offscreen
                    DownloadItem doneItem = new DownloadItem
                    {
                        Url = "http://127.0.0.1:18999/done.exe",
                        FileName = "done.exe",
                        SavePath = Path.Combine(Path.GetTempPath(), "hf_missing_done.exe"),
                        Status = "Completed",
                        TotalBytes = 1024,
                        DownloadedBytes = 1024
                    };
                    using (DownloadProgressForm off = new DownloadProgressForm(doneItem, null))
                    {
                        off.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                        off.Location = new Point(-3500, -3500);
                        off.ShowInTaskbar = false;
                        off.Show();
                        System.Windows.Forms.Application.DoEvents();
                        if (off.Left != -3500 || off.Top != -3500)
                        {
                            result = string.Format("Offscreen manual position overwritten to ({0},{1})", off.Left, off.Top);
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    result = ex.ToString();
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            return result;
        }

        private static string RunRustUiParityDashboardTest()
        {
            string result = null;
            Thread sta = new Thread(() =>
            {
                try
                {
                    using (Bitmap b1 = IconFactory.RenderLogoBitmap(32, Color.Black, DarkTheme.AccentCyan))
                    using (Bitmap b2 = IconFactory.RenderLogoBitmap(32, Color.Black, DarkTheme.AccentSuccess))
                    {
                        if (b1.Width != 32 || b2.Width != 32)
                        {
                            result = "Unified logo bitmap unexpected dimensions";
                            return;
                        }
                        for (int y = 0; y < 32; y += 4)
                        {
                            for (int x = 0; x < 32; x += 4)
                            {
                                if (b1.GetPixel(x, y) != b2.GetPixel(x, y))
                                {
                                    result = string.Format("Logo mismatch between normal and active bolt hint at ({0},{1})", x, y);
                                    return;
                                }
                            }
                        }
                    }

                    using (MainForm form = new MainForm(null, false))
                    {
                        form.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                        form.Location = new Point(-3500, -3500);
                        form.ShowInTaskbar = false;
                        form.Show();
                        System.Windows.Forms.Application.DoEvents();

                        List<System.Windows.Forms.Control> all = new List<System.Windows.Forms.Control>();
                        CollectAllControls(form, all);

                        bool hasChromeExt = false;
                        bool hasVersion = false;
                        bool hasRemove = false;
                        BufferedCategoryList catList = null;

                        for (int i = 0; i < all.Count; i++)
                        {
                            System.Windows.Forms.Control c = all[i];
                            string txt = c.Text ?? "";
                            if (txt == "File" || txt == "Tasks" || txt == "Tools" || txt == "Help")
                            {
                                result = "Legacy menu button still present on MainForm: " + txt;
                                return;
                            }
                            if (txt == "Chrome Extension") hasChromeExt = true;
                            if (txt == "Remove") hasRemove = true;
                            if (txt.StartsWith("Version v" + AppConstants.Version)) hasVersion = true;
                            if (c is BufferedCategoryList) catList = (BufferedCategoryList)c;
                        }

                        if (!hasChromeExt) { result = "Missing Chrome Extension button on MainForm toolbar"; return; }
                        if (!hasRemove) { result = "Missing Remove button on MainForm toolbar"; return; }
                        if (!hasVersion) { result = "Missing Version footer label under Bridge in left rail"; return; }
                        if (catList == null) { result = "Missing BufferedCategoryList"; return; }

                        // Verify expandable All Downloads chevron toggles children
                        catList.CategoriesExpanded = false;
                        if (catList.CategoriesExpanded) { result = "CategoriesExpanded did not collapse"; return; }
                        catList.CategoriesExpanded = true;
                        if (!catList.CategoriesExpanded) { result = "CategoriesExpanded did not expand"; return; }
                    }
                }
                catch (Exception ex)
                {
                    result = ex.ToString();
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            return result;
        }

        private static void CollectAllControls(System.Windows.Forms.Control root, List<System.Windows.Forms.Control> dest)
        {
            foreach (System.Windows.Forms.Control c in root.Controls)
            {
                dest.Add(c);
                CollectAllControls(c, dest);
            }
        }

        private static string RunSegmentedThrottleAndResumeHardeningTest()
        {
            // (A) Default connections must be 8 and LoadConfig normalizes invalid <=0 values.
            int defConst = AppConstants.DefaultConnections;
            if (defConst != 8)
                return "AppConstants.DefaultConnections expected 8, got " + defConst;
            AppConfig freshCfg = new AppConfig();
            if (freshCfg.DefaultConnections != 8)
                return "AppConfig().DefaultConnections expected 8, got " + freshCfg.DefaultConnections;
            DownloadItem freshItem = new DownloadItem();
            if (freshItem.MaxConnections != 8)
                return "DownloadItem().MaxConnections expected 8, got " + freshItem.MaxConnections;

            string cfgPath = StorageManager.ConfigFilePath;
            string origCfg = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : null;
            try
            {
                File.WriteAllText(cfgPath, "{\"DefaultConnections\":0,\"ServerPort\":10015}");
                AppConfig normalizedCfg = StorageManager.LoadConfig();
                if (normalizedCfg.DefaultConnections != 8)
                    return "LoadConfig did not normalize 0 DefaultConnections back to 8, got " + normalizedCfg.DefaultConnections;
            }
            finally
            {
                if (origCfg != null) File.WriteAllText(cfgPath, origCfg);
                else if (File.Exists(cfgPath)) File.Delete(cfgPath);
            }

            // (B) Concurrency-induced 403 throttling shrinks EffectiveConnections and completes byte-exact.
            byte[] data = new byte[4 * 1024 * 1024];
            new Random(42903).NextBytes(data);
            string expectedSha = Sha256Hex(data);

            using (FeatureServer srv403 = new FeatureServer(0, data, null, "\"v-403-throttle\""))
            {
                srv403.MaxConcurrent = 2;
                srv403.RateLimitStatusCode = 403;
                string out403 = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "throttle403.bin");
                if (File.Exists(out403)) File.Delete(out403);

                DownloadItem item403 = DownloadAndReturn(srv403.UrlFor("/cdn403.bin"), "cdn403.bin", out403, 8, 0);
                if (item403.Status != "Completed")
                    return "concurrency-403 download failed: " + item403.Status + " / " + item403.ErrorMessage;
                if (srv403.RateLimitedCount == 0)
                    return "expected server to trigger concurrency 403 at least once";
                if (item403.AdaptiveConnections >= 8 || item403.AdaptiveConnections < 1)
                    return "expected AdaptiveConnections to drop below 8, got " + item403.AdaptiveConnections;
                if (Sha256Hex(File.ReadAllBytes(out403)) != expectedSha)
                    return "concurrency-403 output bytes corrupted";
            }

            // (C) Multi-segment resume must respect MaxConnections instead of blasting all saved segments.
            using (FeatureServer srvResume = new FeatureServer(0, data, null, "\"v-resume-cap\""))
            {
                srvResume.MaxConcurrent = 0;
                string outResume = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resume16_cap4.bin");
                if (File.Exists(outResume)) File.Delete(outResume);
                using (FileStream fs = new FileStream(outResume, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                {
                    fs.SetLength(data.Length);
                }

                DownloadItem resumeItem = new DownloadItem
                {
                    Url = srvResume.UrlFor("/resume16.bin"),
                    FileName = "resume16.bin",
                    SavePath = outResume,
                    MaxConnections = 4,
                    TotalBytes = data.Length,
                    SupportsRange = true,
                    ETag = "\"v-resume-cap\""
                };
                long slice = data.Length / 16;
                for (int i = 0; i < 16; i++)
                {
                    long sStart = i * slice;
                    long sEnd = (i == 15) ? (data.Length - 1) : ((i + 1) * slice - 1);
                    resumeItem.Segments.Add(new SegmentState
                    {
                        Id = i + 1,
                        StartByte = sStart,
                        CurrentByte = sStart,
                        EndByte = sEnd,
                        Status = "Paused"
                    });
                }

                DownloadRunner runner = new DownloadRunner(resumeItem, null);
                runner.Start();
                while (runner.IsRunning) Thread.Sleep(30);

                if (resumeItem.Status != "Completed")
                    return "16-segment resume did not complete: " + resumeItem.Status + " / " + resumeItem.ErrorMessage;
                if (runner.PeakActiveWorkers > 4 || runner.PeakActiveWorkers < 2)
                    return "16-segment resume worker concurrency expected 2..4, observed " + runner.PeakActiveWorkers;
                if (resumeItem.Segments.Count != 16)
                    return "16-segment resume needlessly re-split saved segments: count=" + resumeItem.Segments.Count;
                if (srvResume.RequestCount != 16)
                    return "16-segment resume expected exactly 16 range requests, got " + srvResume.RequestCount;
                if (Sha256Hex(File.ReadAllBytes(outResume)) != expectedSha)
                    return "16-segment resume output bytes corrupted";
            }

            // (D) Clean premature EOF after forward byte progress resets retry counter across >5 chunks.
            byte[] eofData = new byte[2 * 1024 * 1024];
            new Random(5151).NextBytes(eofData);
            string expectedEofSha = Sha256Hex(eofData);
            using (FeatureServer srvEof = new FeatureServer(0, eofData, null, "\"v-eof-reset\""))
            {
                srvEof.MaxBytesPerResponse = 128 * 1024;
                string outEof = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "eof_reset.bin");
                if (File.Exists(outEof)) File.Delete(outEof);

                DownloadItem eofItem = DownloadAndReturn(srvEof.UrlFor("/eof.bin"), "eof.bin", outEof, 2, 0);
                if (eofItem.Status != "Completed")
                    return "premature-EOF progress download failed: " + eofItem.Status + " / " + eofItem.ErrorMessage;
                if (Sha256Hex(File.ReadAllBytes(outEof)) != expectedEofSha)
                    return "premature-EOF output bytes corrupted";
            }

            // (E) Verify improved HTTP 429 and HTTP 403 error message phrasing (no raw "Server answered").
            string[] statusChecks = new string[]
            {
                "HTTP/1.1 429 Too Many Requests\r\nRetry-After: 1\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
                "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            };
            string[] expectSubstrs = new string[] { "429", "403" };
            for (int idx = 0; idx < statusChecks.Length; idx++)
            {
                string rawResp = statusChecks[idx];
                TcpListener srv = new TcpListener(IPAddress.Loopback, 0);
                srv.Start();
                int port = ((IPEndPoint)srv.LocalEndpoint).Port;
                CancellationTokenSource srvCts = new CancellationTokenSource();
                Task acceptLoop = Task.Run(() =>
                {
                    while (!srvCts.IsCancellationRequested)
                    {
                        try
                        {
                            using (TcpClient c = srv.AcceptTcpClient())
                            using (NetworkStream ns = c.GetStream())
                            {
                                byte[] b = new byte[4096];
                                ns.Read(b, 0, b.Length);
                                byte[] hdr = Encoding.ASCII.GetBytes(rawResp);
                                ns.Write(hdr, 0, hdr.Length);
                                ns.Flush();
                            }
                        }
                        catch { break; }
                    }
                });

                try
                {
                    string errOut = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "err_msg_" + expectSubstrs[idx] + ".bin");
                    if (File.Exists(errOut)) File.Delete(errOut);
                    DownloadItem errItem = DownloadAndReturn("http://127.0.0.1:" + port + "/err.bin", "err.bin", errOut, 1, 0);
                    if (errItem.Status != "Error")
                        return "expected Error status for HTTP " + expectSubstrs[idx] + ", got " + errItem.Status;
                    if (string.IsNullOrEmpty(errItem.ErrorMessage) || errItem.ErrorMessage.IndexOf(expectSubstrs[idx], StringComparison.Ordinal) < 0)
                        return "expected '" + expectSubstrs[idx] + "' in ErrorMessage, got: " + errItem.ErrorMessage;
                    if (errItem.ErrorMessage.IndexOf("Server answered", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "old 'Server answered' text leaked in HTTP " + expectSubstrs[idx] + " message: " + errItem.ErrorMessage;
                }
                finally
                {
                    srvCts.Cancel();
                    try { srv.Stop(); } catch { }
                    try { acceptLoop.Wait(500); } catch { }
                    srvCts.Dispose();
                }
            }

            return null;
        }

        private static string RunChromeExtensionGofileCaptureHardeningTest()
        {
            // (a) LocalApiServer returns Private Network Access CORS headers on OPTIONS preflight and POST /api/downloads
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int bridgePort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            CapturePayload received = null;
            ManualResetEventSlim gotCapture = new ManualResetEventSlim(false);
            using (LocalApiServer api = new LocalApiServer(
                bridgePort,
                p =>
                {
                    received = p;
                    gotCapture.Set();
                },
                () => new { ok = true, capturedExtensions = "RAR R0*", excludedHosts = "web.telegram.org" },
                (id, action) => { }))
            {
                api.Start();

                using (TcpClient c = new TcpClient("127.0.0.1", bridgePort))
                using (NetworkStream ns = c.GetStream())
                {
                    string optReq =
                        "OPTIONS /api/downloads HTTP/1.1\r\n" +
                        "Host: 127.0.0.1:" + bridgePort + "\r\n" +
                        "Origin: chrome-extension://test\r\n" +
                        "Access-Control-Request-Method: POST\r\n" +
                        "Access-Control-Request-Private-Network: true\r\n" +
                        "Connection: close\r\n\r\n";
                    byte[] reqBytes = Encoding.ASCII.GetBytes(optReq);
                    ns.Write(reqBytes, 0, reqBytes.Length);
                    ns.Flush();
                    using (StreamReader sr = new StreamReader(ns, Encoding.UTF8))
                    {
                        string resp = sr.ReadToEnd();
                        if (resp.IndexOf("Access-Control-Allow-Private-Network: true", StringComparison.OrdinalIgnoreCase) < 0)
                            return "OPTIONS preflight missing Access-Control-Allow-Private-Network: true -> " + resp;
                        if (resp.IndexOf("Access-Control-Request-Private-Network", StringComparison.OrdinalIgnoreCase) < 0)
                            return "OPTIONS preflight missing Access-Control-Request-Private-Network in Allow-Headers -> " + resp;
                    }
                }

                using (TcpClient c = new TcpClient("127.0.0.1", bridgePort))
                using (NetworkStream ns = c.GetStream())
                {
                    string body = "{\"url\":\"https://file-ap-sgp-3.gofile.io/download/123/test.part1.rar\",\"fileName\":\"test.part1.rar\",\"fileSize\":5242880,\"headers\":{\"Accept-Language\":\"en-US\"}}";
                    string postReq =
                        "POST /api/downloads HTTP/1.1\r\n" +
                        "Host: 127.0.0.1:" + bridgePort + "\r\n" +
                        "Content-Type: application/json\r\n" +
                        "Content-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n" +
                        "Connection: close\r\n\r\n" + body;
                    byte[] reqBytes = Encoding.UTF8.GetBytes(postReq);
                    ns.Write(reqBytes, 0, reqBytes.Length);
                    ns.Flush();
                    using (StreamReader sr = new StreamReader(ns, Encoding.UTF8))
                    {
                        string resp = sr.ReadToEnd();
                        if (resp.IndexOf("200 OK", StringComparison.OrdinalIgnoreCase) < 0)
                            return "POST /api/downloads expected 200 OK, got -> " + resp;
                        if (resp.IndexOf("Access-Control-Allow-Private-Network: true", StringComparison.OrdinalIgnoreCase) < 0)
                            return "POST /api/downloads missing Access-Control-Allow-Private-Network: true -> " + resp;
                    }
                }

                if (!gotCapture.Wait(2000) || received == null || received.fileSize != 5242880)
                    return "POST /api/downloads capture callback failed or lost fileSize";
            }

            // (b) CaptureConfirmDialog starts TopMost and preserves fileSize & headers when accepted
            CapturePayload initial = new CapturePayload
            {
                url = "https://file-ap-sgp-3.gofile.io/download/123/test.part1.rar",
                fileName = "test.part1.rar",
                referer = "https://gofile.io/",
                cookies = "accountToken=tok123",
                userAgent = "ChromeTest",
                fileSize = 987654321L,
                headers = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "Accept-Language", "en-US" },
                    { "Origin", "https://gofile.io" }
                }
            };
            CapturePayload decidedPayload = null;
            string dlgThreadErr = null;
            Thread dlgThread = new Thread(() =>
            {
                try
                {
                    using (CaptureConfirmDialog dlg = new CaptureConfirmDialog(
                        initial,
                        AppDomain.CurrentDomain.BaseDirectory,
                        8,
                        (form, upd, dir, conns, startNow, autoNext) => { decidedPayload = upd; }))
                    {
                        if (!dlg.TopMost)
                        {
                            dlgThreadErr = "CaptureConfirmDialog.TopMost must be true so popup appears above Chrome";
                            return;
                        }
                        if (dlg.AcceptButton == null)
                        {
                            dlgThreadErr = "CaptureConfirmDialog.AcceptButton should be set";
                            return;
                        }
                        dlg.Location = new Point(-3600, -3600);
                        dlg.ShowInTaskbar = false;
                        dlg.Show();
                        PumpFor(80);
                        dlg.AcceptButton.PerformClick();
                        PumpFor(80);
                    }
                }
                catch (Exception ex)
                {
                    dlgThreadErr = "CaptureConfirmDialog UI test error: " + ex.Message;
                }
            });
            dlgThread.SetApartmentState(ApartmentState.STA);
            dlgThread.Start();
            dlgThread.Join();
            if (dlgThreadErr != null)
                return dlgThreadErr;
            if (decidedPayload == null)
                return "CaptureConfirmDialog decision callback did not run";
            if (decidedPayload.fileSize != 987654321L)
                return "CaptureConfirmDialog dropped fileSize: " + decidedPayload.fileSize;
            if (decidedPayload.headers == null || !decidedPayload.headers.ContainsKey("Accept-Language") || decidedPayload.headers["Accept-Language"] != "en-US")
                return "CaptureConfirmDialog dropped headers dictionary";

            // (c) Gofile share HTML guard (direct helper + live mock /d/l4koBrno HTML server)
            string gofileWarn = DownloadRunner.CheckGofileShareHtml("https://gofile.io/d/l4koBrno", "text/html; charset=utf-8");
            if (string.IsNullOrEmpty(gofileWarn) || gofileWarn.IndexOf("Gofile", StringComparison.OrdinalIgnoreCase) < 0)
                return "CheckGofileShareHtml should flag https://gofile.io/d/l4koBrno with text/html";
            string directOk = DownloadRunner.CheckGofileShareHtml("https://file-ap-sgp-3.gofile.io/download/123/test.part1.rar", "application/octet-stream");
            if (directOk != null)
                return "CheckGofileShareHtml falsely flagged direct binary download: " + directOk;

            TcpListener goSrv = new TcpListener(IPAddress.Loopback, 0);
            goSrv.Start();
            int goPort = ((IPEndPoint)goSrv.LocalEndpoint).Port;
            CancellationTokenSource goCts = new CancellationTokenSource();
            Task goLoop = Task.Run(() =>
            {
                while (!goCts.IsCancellationRequested)
                {
                    try
                    {
                        using (TcpClient c = goSrv.AcceptTcpClient())
                        using (NetworkStream ns = c.GetStream())
                        {
                            byte[] b = new byte[4096];
                            ns.Read(b, 0, b.Length);
                            string html = "<!doctype html><html><head><title>doctor.x.part1.rar · Gofile</title></head><body><div id=\"fm-main\"></div></body></html>";
                            byte[] bodyBytes = Encoding.UTF8.GetBytes(html);
                            string hdr =
                                "HTTP/1.1 200 OK\r\n" +
                                "Content-Type: text/html; charset=utf-8\r\n" +
                                "Content-Length: " + bodyBytes.Length + "\r\n" +
                                "Connection: close\r\n\r\n";
                            byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
                            ns.Write(hdrBytes, 0, hdrBytes.Length);
                            ns.Write(bodyBytes, 0, bodyBytes.Length);
                            ns.Flush();
                        }
                    }
                    catch { break; }
                }
            });

            try
            {
                string goOut = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "gofile_html_guard.bin");
                if (File.Exists(goOut)) File.Delete(goOut);
                DownloadItem goItem = DownloadAndReturn("http://127.0.0.1:" + goPort + "/d/l4koBrno", "download.bin", goOut, 1, 0);
                if (goItem.Status != "Error")
                    return "Expected Gofile HTML mock download to fail with Error, got " + goItem.Status;
                if (string.IsNullOrEmpty(goItem.ErrorMessage) ||
                    goItem.ErrorMessage.IndexOf("Gofile", StringComparison.OrdinalIgnoreCase) < 0)
                    return "Expected clear Gofile error message, got: " + goItem.ErrorMessage;
                if (File.Exists(goOut))
                    return "Gofile HTML response should not be written to disk as output file";
            }
            finally
            {
                goCts.Cancel();
                try { goSrv.Stop(); } catch { }
                try { goLoop.Wait(500); } catch { }
                goCts.Dispose();
            }

            // (e) & (g) GET /api/ping is lock-free without calling _getStatusPayload, and GET /api/status disables browser caching
            TcpListener statusProbe = new TcpListener(IPAddress.Loopback, 0);
            statusProbe.Start();
            int statusPort = ((IPEndPoint)statusProbe.LocalEndpoint).Port;
            statusProbe.Stop();
            int statusPayloadCalls = 0;
            using (LocalApiServer statusApi = new LocalApiServer(
                statusPort,
                p => { },
                () =>
                {
                    System.Threading.Interlocked.Increment(ref statusPayloadCalls);
                    return new { ok = true, capturedExtensions = "RAR" };
                },
                (id, action) => { }))
            {
                statusApi.Start();
                using (TcpClient cPing = new TcpClient("127.0.0.1", statusPort))
                using (NetworkStream nsPing = cPing.GetStream())
                {
                    byte[] pingReq = Encoding.ASCII.GetBytes(
                        "GET /api/ping HTTP/1.1\r\nHost: 127.0.0.1:" + statusPort + "\r\nConnection: close\r\n\r\n");
                    nsPing.Write(pingReq, 0, pingReq.Length);
                    nsPing.Flush();
                    using (StreamReader srPing = new StreamReader(nsPing, Encoding.UTF8))
                    {
                        string pingResp = srPing.ReadToEnd();
                        if (pingResp.IndexOf("200 OK", StringComparison.OrdinalIgnoreCase) < 0)
                            return "GET /api/ping expected 200 OK -> " + pingResp;
                        if (pingResp.IndexOf("Cache-Control: no-store", StringComparison.OrdinalIgnoreCase) < 0)
                            return "GET /api/ping missing Cache-Control: no-store -> " + pingResp;
                        if (pingResp.IndexOf("\"ping\":true", StringComparison.Ordinal) < 0)
                            return "GET /api/ping missing ping:true payload -> " + pingResp;
                    }
                }
                if (System.Threading.Volatile.Read(ref statusPayloadCalls) != 0)
                    return "GET /api/ping should not invoke _getStatusPayload, got calls=" + statusPayloadCalls;

                using (TcpClient c = new TcpClient("127.0.0.1", statusPort))
                using (NetworkStream ns = c.GetStream())
                {
                    byte[] reqBytes = Encoding.ASCII.GetBytes(
                        "GET /api/status HTTP/1.1\r\nHost: 127.0.0.1:" + statusPort + "\r\nConnection: close\r\n\r\n");
                    ns.Write(reqBytes, 0, reqBytes.Length);
                    ns.Flush();
                    using (StreamReader sr = new StreamReader(ns, Encoding.UTF8))
                    {
                        string resp = sr.ReadToEnd();
                        if (resp.IndexOf("Cache-Control: no-store", StringComparison.OrdinalIgnoreCase) < 0)
                            return "GET /api/status missing Cache-Control: no-store -> " + resp;
                        if (resp.IndexOf("Pragma: no-cache", StringComparison.OrdinalIgnoreCase) < 0)
                            return "GET /api/status missing Pragma: no-cache -> " + resp;
                    }
                }
                if (System.Threading.Volatile.Read(ref statusPayloadCalls) != 1)
                    return "GET /api/status expected 1 _getStatusPayload invocation, got " + statusPayloadCalls;
            }

            // (f) BridgeUiDispatcher queues early captures before HandleCreated and flushes in FIFO order
            BridgeUiDispatcher dispatcher = new BridgeUiDispatcher();
            List<int> invokedOrder = new List<int>();
            using (Form hiddenHost = new Form())
            {
                hiddenHost.ShowInTaskbar = false;
                hiddenHost.Opacity = 0;
                if (hiddenHost.IsHandleCreated)
                    return "Expected new Form to start without handle before CreateControl/Handle";

                if (dispatcher.DispatchOrQueue(hiddenHost, () => invokedOrder.Add(1)))
                    return "Expected pre-handle capture #1 to queue instead of returning dispatched immediately";
                if (dispatcher.DispatchOrQueue(hiddenHost, () => invokedOrder.Add(2)))
                    return "Expected pre-handle capture #2 to queue instead of returning dispatched immediately";
                if (dispatcher.PendingCount != 2)
                    return "Expected PendingCount == 2 before handle creation, got " + dispatcher.PendingCount;

                hiddenHost.HandleCreated += (s, ev) => dispatcher.Flush(hiddenHost);
                IntPtr createdHandle = hiddenHost.Handle;
                if (createdHandle == IntPtr.Zero || !hiddenHost.IsHandleCreated)
                    return "Failed to materialize native handle for BridgeUiDispatcher test";

                if (!dispatcher.DispatchOrQueue(hiddenHost, () => invokedOrder.Add(3)))
                    return "Expected post-handle capture #3 to dispatch directly";

                Application.DoEvents();
                if (dispatcher.PendingCount != 0)
                    return "Expected PendingCount == 0 after HandleCreated flush, got " + dispatcher.PendingCount;
                if (invokedOrder.Count != 3 || invokedOrder[0] != 1 || invokedOrder[1] != 2 || invokedOrder[2] != 3)
                    return "Expected FIFO dispatch order [1,2,3], got [" + string.Join(",", invokedOrder) + "]";
            }

            // (h) Extension bundle v1.0.4 hardening: loopback permissions, responsive Gofile fallback, ping/popup diagnostics
            string extDir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "extension"));
            if (!Directory.Exists(extDir))
                return "Missing extension directory at " + extDir;
            string manifestSrc = File.ReadAllText(Path.Combine(extDir, "manifest.json"), Encoding.UTF8);
            if (manifestSrc.IndexOf("\"version\": \"1.0.4\"", StringComparison.Ordinal) < 0 ||
                manifestSrc.IndexOf("http://127.0.0.1/*", StringComparison.Ordinal) < 0 ||
                manifestSrc.IndexOf("http://localhost/*", StringComparison.Ordinal) < 0)
                return "manifest.json missing v1.0.4 or explicit loopback host_permissions";

            string gofileSrc = File.ReadAllText(Path.Combine(extDir, "gofile_content.js"), Encoding.UTF8);
            if (gofileSrc.IndexOf("isUsableResponsiveAction", StringComparison.Ordinal) < 0 ||
                gofileSrc.IndexOf("[data-item-id]", StringComparison.Ordinal) < 0)
                return "gofile_content.js missing responsive <1024px download button fallback";

            string bgSrc = File.ReadAllText(Path.Combine(extDir, "background.js"), Encoding.UTF8);
            if (bgSrc.IndexOf("probeLocalPing", StringComparison.Ordinal) < 0 ||
                bgSrc.IndexOf("httpError", StringComparison.Ordinal) < 0 ||
                bgSrc.IndexOf("nativeError", StringComparison.Ordinal) < 0)
                return "background.js missing probeLocalPing or parallel status diagnostics";
            if (bgSrc.IndexOf("application/x-rar", StringComparison.Ordinal) < 0 ||
                bgSrc.IndexOf("inferCandidateExtensions", StringComparison.Ordinal) < 0)
                return "background.js missing application/x-rar MIME or multi-candidate extension capture";

            string popupSrc = File.ReadAllText(Path.Combine(extDir, "popup.js"), Encoding.UTF8);
            if (popupSrc.IndexOf("sendCheckStatusWithRetry", StringComparison.Ordinal) < 0 ||
                popupSrc.IndexOf("probeDirectHttpPing", StringComparison.Ordinal) < 0)
                return "popup.js missing SW retry or direct /api/ping fallback";

            return null;
        }

        private static string RunStartupLatencyRegressionTest()
        {
            // 1) Gofile.ApplyProxy clears inherited DefaultWebProxy when no custom proxy applies.
            HttpWebRequest apiReq = (HttpWebRequest)WebRequest.Create("https://api.gofile.io/contents/x");
            apiReq.Proxy = new WebProxy("http://127.0.0.1:9999");
            Gofile.ApplyProxy(apiReq, null, "https://api.gofile.io/contents/x");
            if (apiReq.Proxy != null)
                return "Gofile.ApplyProxy(null) left non-null Proxy (WPAD risk)";

            HttpWebRequest storeReq = (HttpWebRequest)WebRequest.Create("https://store4.gofile.io/download/web/x/y.bin");
            storeReq.Proxy = new WebProxy("http://127.0.0.1:9999");
            Gofile.ApplyProxy(storeReq, new GofileOptions { ProxyUrl = "http://127.0.0.1:3128", ProxyForAllRequests = false }, "https://store4.gofile.io/download/web/x/y.bin");
            if (storeReq.Proxy != null)
                return "Gofile.ApplyProxy left non-null Proxy on store host when ProxyForAllRequests=false";

            // 2) DownloadRunner static ctor raises ThreadPool minimum threads to avoid 500ms cold-start stall.
            int minWorker;
            int minIo;
            ThreadPool.GetMinThreads(out minWorker, out minIo);
            if (minWorker < 32 || minIo < 32)
                return "ThreadPool MinThreads too low after DownloadRunner init: worker=" + minWorker + " io=" + minIo;

            // 3) CaptureConfirmDialog hides immediately before invoking onDecision and keeps valid DialogCenter.
            string dlgErr = null;
            CapturePayload payload = new CapturePayload
            {
                url = "https://example.com/archive.zip",
                fileName = "archive.zip"
            };
            Thread sta = new Thread(() =>
            {
                try
                {
                    bool wasHiddenInCallback = false;
                    Point callbackCenter = Point.Empty;
                    using (CaptureConfirmDialog dlg = new CaptureConfirmDialog(
                        payload,
                        AppDomain.CurrentDomain.BaseDirectory,
                        8,
                        (form, upd, dir, conns, startNow, autoNext) =>
                        {
                            wasHiddenInCallback = !form.Visible;
                            callbackCenter = form.DialogCenter;
                        }))
                    {
                        dlg.StartPosition = FormStartPosition.Manual;
                        dlg.Location = new Point(-3500, -3500);
                        dlg.ShowInTaskbar = false;
                        dlg.Show();
                        PumpFor(50);
                        dlg.AcceptButton.PerformClick();
                        PumpFor(50);
                    }
                    if (!wasHiddenInCallback)
                        dlgErr = "CaptureConfirmDialog was still visible during onDecision callback";
                    else if (callbackCenter == Point.Empty)
                        dlgErr = "CaptureConfirmDialog.DialogCenter was lost after immediate Hide()";
                }
                catch (Exception ex)
                {
                    dlgErr = "CaptureConfirmDialog latency test exception: " + ex.Message;
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (dlgErr != null) return dlgErr;

            return null;
        }

        private static string RunHyperfetchBrandingAndIconTest()
        {
            if (!string.Equals(AppConstants.AppName, "Hyperfetch", StringComparison.Ordinal))
                return "AppConstants.AppName expected 'Hyperfetch', got '" + AppConstants.AppName + "'";
            if (!string.Equals(IconFactory.ShortcutIconFileName, "Hyperfetch.ico", StringComparison.Ordinal))
                return "IconFactory.ShortcutIconFileName expected 'Hyperfetch.ico', got '" + IconFactory.ShortcutIconFileName + "'";
            if (!string.Equals(IconFactory.AppUserModelId, "Hyperfetch.DownloadManager.UI", StringComparison.Ordinal))
                return "IconFactory.AppUserModelId expected 'Hyperfetch.DownloadManager.UI', got '" + IconFactory.AppUserModelId + "'";

            string extIconsDir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "extension", "icons"));
            string icon128 = Path.Combine(extIconsDir, "icon128.png");
            if (!File.Exists(icon128) || new FileInfo(icon128).Length < 100)
                return "Missing or empty extension icon128.png at " + icon128;

            using (Bitmap logo = IconFactory.RenderLogoBitmap(128, DarkTheme.BgCanvas, DarkTheme.AccentCyan))
            {
                if (logo.Width != 128 || logo.Height != 128)
                    return "Hex Core logo unexpected size: " + logo.Size;
                Color corner = logo.GetPixel(2, 2);
                Color center = logo.GetPixel(64, 64);
                if (corner.A != 0)
                    return "Hex Core logo corner pixel should be transparent, got alpha=" + corner.A;
                if (center.A == 0)
                    return "Hex Core logo center pixel should be opaque";
            }

            // Verify /api/ping reports "app":"Hyperfetch"
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int pingPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            using (LocalApiServer api = new LocalApiServer(pingPort, p => { }, () => new { ok = true }, (id, act) => { }))
            {
                api.Start();
                using (WebClient wc = new WebClient())
                {
                    string pingJson = wc.DownloadString("http://127.0.0.1:" + pingPort + "/api/ping");
                    if (pingJson.IndexOf("\"app\":\"Hyperfetch\"", StringComparison.Ordinal) < 0)
                        return "GET /api/ping did not report app=Hyperfetch: " + pingJson;
                }
            }

            // Verify MainForm & OptionsDialog labels use Hyperfetch and contain no ABDM or HyperFetch
            string uiErr = null;
            Thread sta = new Thread(() =>
            {
                try
                {
                    using (MainForm form = new MainForm(null, false))
                    {
                        form.StartPosition = FormStartPosition.Manual;
                        form.Location = new Point(-3500, -3500);
                        form.ShowInTaskbar = false;
                        form.Show();
                        Application.DoEvents();

                        if (form.Text.IndexOf("Hyperfetch", StringComparison.Ordinal) < 0 ||
                            form.Text.IndexOf("HyperFetch", StringComparison.Ordinal) >= 0)
                        {
                            uiErr = "MainForm.Text branding invalid: " + form.Text;
                            return;
                        }

                        List<Control> ctrls = new List<Control>();
                        CollectAllControls(form, ctrls);
                        for (int i = 0; i < ctrls.Count; i++)
                        {
                            if (ctrls[i] is TextBox) continue;
                            string t = ctrls[i].Text ?? "";
                            if (t.IndexOf("ABDM", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                t.IndexOf("AB Download", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                t.IndexOf("HyperFetch", StringComparison.Ordinal) >= 0)
                            {
                                uiErr = "MainForm control text retained legacy branding: " + t;
                                return;
                            }
                        }
                    }

                    using (OptionsDialog opt = new OptionsDialog(new AppConfig()))
                    {
                        opt.StartPosition = FormStartPosition.Manual;
                        opt.Location = new Point(-3500, -3500);
                        opt.ShowInTaskbar = false;
                        opt.Show();
                        Application.DoEvents();

                        if (opt.Text.IndexOf("HyperFetch", StringComparison.Ordinal) >= 0 ||
                            opt.Text.IndexOf("ABDM", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            uiErr = "OptionsDialog.Text retained legacy branding: " + opt.Text;
                            return;
                        }

                        List<Control> octrls = new List<Control>();
                        CollectAllControls(opt, octrls);
                        for (int i = 0; i < octrls.Count; i++)
                        {
                            string t = octrls[i].Text ?? "";
                            if (t.IndexOf("ABDM", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                t.IndexOf("AB Download", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                uiErr = "OptionsDialog control text retained ABDM branding: " + t;
                                return;
                            }
                            if (!(octrls[i] is TextBox) && t.IndexOf("HyperFetch", StringComparison.Ordinal) >= 0)
                            {
                                uiErr = "OptionsDialog control text retained legacy HyperFetch branding: " + t;
                                return;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    uiErr = ex.Message;
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (uiErr != null) return uiErr;

            return null;
        }

        private static string RunTailSplitAndConnectionCapTest(out string info)
        {
            info = "";
            // 24 MB payload => 8 initial 3 MB segments (each > 2 MB ActiveSplitMinRemainingBytes).
            // Healthy fast streams finishing within < 2s must not trigger tail-splitting churn.
            byte[] data = new byte[24 * 1024 * 1024];
            new Random(88088).NextBytes(data);
            string expectedSha = Sha256Hex(data);

            using (FeatureServer srv = new FeatureServer(0, data, null, "\"v-tail-cap-8\""))
            {
                string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tail_cap_24mb.bin");
                DeleteTestArtefact(outPath);

                DownloadItem item = new DownloadItem
                {
                    Url = srv.UrlFor("/tail24.bin"),
                    FileName = "tail24.bin",
                    SavePath = outPath,
                    Category = "Programs",
                    MaxConnections = 8
                };

                DownloadRunner runner = new DownloadRunner(item, null);
                runner.Start();
                while (runner.IsRunning) Thread.Sleep(25);

                string actualSha = File.Exists(outPath) ? Sha256Hex(File.ReadAllBytes(outPath)) : "(missing)";
                string coverage = CheckSegmentCoverage(item);
                DeleteTestArtefact(outPath);

                int segCount = item.Segments == null ? -1 : item.Segments.Count;
                info = string.Format("segs={0} requests={1} peakWorkers={2} srvMaxActive={3}",
                    segCount, srv.RequestCount, runner.PeakActiveWorkers, srv.MaxObservedConcurrency);

                if (item.Status != "Completed")
                    return "24 MB download ended as " + item.Status + ": " + item.ErrorMessage + " (" + info + ")";
                if (actualSha != expectedSha)
                    return "24 MB download bytes corrupted (" + info + ")";
                if (coverage != null)
                    return "segment coverage error: " + coverage + " (" + info + ")";
                if (runner.PeakActiveWorkers > 8 || runner.PeakActiveWorkers < 1)
                    return "PeakActiveWorkers exceeded MaxConnections=8 (" + info + ")";
                if (item.Segments == null || segCount > 16)
                    return "segment count exceeded 2*MaxConnections cap (" + info + ")";
                if (srv.RequestCount > 11)
                    return "excessive tail-splitting opened too many HTTP requests (" + info + ")";
                if (srv.MaxObservedConcurrency > 9)
                    return "server observed > 9 concurrent requests (even allowing probe overlap) (" + info + ")";
            }

            return null;
        }

        private sealed class CorruptionScenarioServer : IDisposable
        {
            private readonly TcpListener _listener;
            private volatile bool _running = true;
            private readonly byte[] _payload;
            private readonly string _mode;
            private int _corruptInjected;
            public int NonRangeRequests;

            public CorruptionScenarioServer(byte[] payload, string mode)
            {
                _payload = payload;
                _mode = mode;
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Task.Run(() => Loop());
            }

            public string UrlFor(string path)
            {
                IPEndPoint ep = (IPEndPoint)_listener.LocalEndpoint;
                return "http://127.0.0.1:" + ep.Port + path;
            }

            private async Task Loop()
            {
                while (_running)
                {
                    try
                    {
                        TcpClient c = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                        Task ignored = Task.Run(() => Serve(c));
                    }
                    catch { if (!_running) break; }
                }
            }

            private void Serve(TcpClient c)
            {
                using (c)
                using (NetworkStream ns = c.GetStream())
                {
                    byte[] buf = new byte[8192];
                    MemoryStream ms = new MemoryStream();
                    int headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        int r = ns.Read(buf, 0, buf.Length);
                        if (r <= 0) return;
                        ms.Write(buf, 0, r);
                        byte[] cur = ms.ToArray();
                        for (int i = 0; i <= cur.Length - 4; i++)
                            if (cur[i] == 13 && cur[i + 1] == 10 && cur[i + 2] == 13 && cur[i + 3] == 10) { headerEnd = i; break; }
                    }

                    string head = Encoding.ASCII.GetString(ms.ToArray(), 0, headerEnd);
                    bool hasRange = false;
                    long rangeStart = 0;
                    long rangeEnd = _payload.Length - 1;
                    foreach (string line in head.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                        {
                            hasRange = true;
                            string spec = line.Substring("Range: bytes=".Length).Trim();
                            string[] parts = spec.Split('-');
                            long.TryParse(parts[0], out rangeStart);
                            if (parts.Length > 1 && parts[1].Length > 0) long.TryParse(parts[1], out rangeEnd);
                        }
                    }
                    if (rangeEnd >= _payload.Length) rangeEnd = _payload.Length - 1;
                    if (rangeStart < 0) rangeStart = 0;

                    if (!hasRange) Interlocked.Increment(ref NonRangeRequests);

                    if (_mode == "html")
                    {
                        byte[] html = Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body>Session expired</body></html>");
                        string h = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + html.Length + "\r\nConnection: close\r\n\r\n";
                        byte[] hb = Encoding.ASCII.GetBytes(h);
                        ns.Write(hb, 0, hb.Length);
                        ns.Write(html, 0, html.Length);
                        ns.Flush();
                        return;
                    }

                    if (_mode == "etag_drift")
                    {
                        string etag = (rangeStart > 0) ? "\"v2\"" : "\"v1\"";
                        int len = (int)(rangeEnd - rangeStart + 1);
                        string h = string.Format(
                            "HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nETag: {0}\r\nContent-Type: application/octet-stream\r\nContent-Range: bytes {1}-{2}/{3}\r\nContent-Length: {4}\r\nConnection: close\r\n\r\n",
                            etag, rangeStart, rangeEnd, _payload.Length, len);
                        byte[] hb = Encoding.ASCII.GetBytes(h);
                        ns.Write(hb, 0, hb.Length);
                        ns.Write(_payload, (int)rangeStart, len);
                        ns.Flush();
                        return;
                    }

                    if (_mode == "bad_cl")
                    {
                        if (hasRange && !(rangeStart == 0 && rangeEnd == 0))
                        {
                            long fullLen = rangeEnd - rangeStart + 1;
                            int shortLen = (int)Math.Min(500L, fullLen);
                            string h = string.Format(
                                "HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nContent-Range: bytes {0}-{1}/{2}\r\nContent-Length: {3}\r\nConnection: close\r\n\r\n",
                                rangeStart, rangeEnd, _payload.Length, shortLen);
                            byte[] hb = Encoding.ASCII.GetBytes(h);
                            ns.Write(hb, 0, hb.Length);
                            ns.Write(_payload, (int)rangeStart, shortLen);
                            ns.Flush();
                            return;
                        }
                        if (hasRange && rangeStart == 0 && rangeEnd == 0)
                        {
                            string hp = string.Format(
                                "HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nContent-Range: bytes 0-0/{0}\r\nContent-Length: 1\r\nConnection: close\r\n\r\n",
                                _payload.Length);
                            byte[] hpb = Encoding.ASCII.GetBytes(hp);
                            ns.Write(hpb, 0, hpb.Length);
                            ns.Write(_payload, 0, 1);
                            ns.Flush();
                            return;
                        }
                        string hfull = "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: " + _payload.Length + "\r\nConnection: close\r\n\r\n";
                        byte[] hfb = Encoding.ASCII.GetBytes(hfull);
                        ns.Write(hfb, 0, hfb.Length);
                        ns.Write(_payload, 0, _payload.Length);
                        ns.Flush();
                        return;
                    }

                    if (_mode == "corrupt_seam_once")
                    {
                        int len = (int)(rangeEnd - rangeStart + 1);
                        string h = string.Format(
                            "HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nContent-Range: bytes {0}-{1}/{2}\r\nContent-Length: {3}\r\nConnection: close\r\n\r\n",
                            rangeStart, rangeEnd, _payload.Length, len);
                        byte[] hb = Encoding.ASCII.GetBytes(h);
                        ns.Write(hb, 0, hb.Length);
                        if (rangeStart > 0 && Interlocked.CompareExchange(ref _corruptInjected, 1, 0) == 0)
                        {
                            byte[] copy = new byte[len];
                            Array.Copy(_payload, (int)rangeStart, copy, 0, len);
                            copy[0] ^= 0xFF;
                            ns.Write(copy, 0, len);
                        }
                        else
                        {
                            ns.Write(_payload, (int)rangeStart, len);
                        }
                        ns.Flush();
                        return;
                    }
                }
            }

            public void Dispose()
            {
                _running = false;
                try { _listener.Stop(); } catch { }
            }
        }

        private static string RunCorruptionPreventionMatrixTest()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;

            // 1. HTML response saved as .rar must fail cleanly.
            using (CorruptionScenarioServer srvHtml = new CorruptionScenarioServer(new byte[1024], "html"))
            {
                string outHtml = Path.Combine(baseDir, "c32_html.rar");
                DeleteTestArtefact(outHtml);
                DownloadItem item = DownloadAndReturn(srvHtml.UrlFor("/game.rar"), "game.rar", outHtml, 4, 0);
                DeleteTestArtefact(outHtml);
                if (item.Status != "Error")
                    return "HTML interstitial for .rar ended as " + item.Status + " instead of Error";
            }

            // 2. Strong ETag drift mid-download must reject 206 and fail rather than stitch two versions.
            byte[] driftData = new byte[1024 * 1024];
            new Random(901).NextBytes(driftData);
            using (CorruptionScenarioServer srvDrift = new CorruptionScenarioServer(driftData, "etag_drift"))
            {
                string outDrift = Path.Combine(baseDir, "c32_drift.bin");
                DeleteTestArtefact(outDrift);
                DownloadItem item = DownloadAndReturn(srvDrift.UrlFor("/drift.bin"), "drift.bin", outDrift, 4, 0);
                DeleteTestArtefact(outDrift);
                if (item.Status != "Error")
                    return "strong ETag drift ended as " + item.Status + " instead of Error";
            }

            // 3. Truncated Content-Length on 206 must trigger fallback & strict Content-Range parse checks.
            long s0, e0, t0;
            if (DownloadRunner.TryParseContentRange("bytes 0-*/100", out s0, out e0, out t0))
                return "TryParseContentRange accepted wildcard end";
            if (DownloadRunner.TryParseContentRange("bytes 10-5/100", out s0, out e0, out t0))
                return "TryParseContentRange accepted inverted range";

            byte[] clData = new byte[1024 * 1024];
            new Random(902).NextBytes(clData);
            string clExpectedSha = Sha256Hex(clData);
            using (CorruptionScenarioServer srvBadCl = new CorruptionScenarioServer(clData, "bad_cl"))
            {
                string outCl = Path.Combine(baseDir, "c32_badcl.bin");
                DeleteTestArtefact(outCl);
                DownloadItem item = DownloadAndReturn(srvBadCl.UrlFor("/badcl.bin"), "badcl.bin", outCl, 4, 0);
                string actualSha = File.Exists(outCl) ? Sha256Hex(File.ReadAllBytes(outCl)) : "(missing)";
                DeleteTestArtefact(outCl);
                if (item.Status != "Completed" || actualSha != clExpectedSha || srvBadCl.NonRangeRequests == 0)
                    return "bad Content-Length 206 did not safely fall back to clean single-stream (status=" + item.Status + ", nonRange=" + srvBadCl.NonRangeRequests + ")";
            }

            // 4. Archive & HTML structural checks in FileIntegrity.ValidateCompletedBinary.
            string prob;
            string pHtmlRar = Path.Combine(baseDir, "c32_fake.rar");
            File.WriteAllText(pHtmlRar, "<!DOCTYPE html><html><body>Cloudflare block</body></html>");
            bool okHtmlRar = FileIntegrity.ValidateCompletedBinary(pHtmlRar, out prob);
            File.Delete(pHtmlRar);
            if (okHtmlRar) return "ValidateCompletedBinary accepted HTML saved as .rar";

            string pTruncZip = Path.Combine(baseDir, "c32_trunc.zip");
            byte[] truncZip = new byte[128];
            truncZip[0] = 0x50; truncZip[1] = 0x4B; truncZip[2] = 0x03; truncZip[3] = 0x04;
            File.WriteAllBytes(pTruncZip, truncZip);
            bool okTruncZip = FileIntegrity.ValidateCompletedBinary(pTruncZip, out prob);
            File.Delete(pTruncZip);
            if (okTruncZip) return "ValidateCompletedBinary accepted truncated PK0304 .zip without EOCD";

            string pBad7z = Path.Combine(baseDir, "c32_bad.7z");
            byte[] bad7z = new byte[64];
            bad7z[0] = 0x37; bad7z[1] = 0x7A; bad7z[2] = 0xBC; bad7z[3] = 0xAF; bad7z[4] = 0x27; bad7z[5] = 0x1C;
            File.WriteAllBytes(pBad7z, bad7z);
            bool okBad7z = FileIntegrity.ValidateCompletedBinary(pBad7z, out prob);
            File.Delete(pBad7z);
            if (okBad7z) return "ValidateCompletedBinary accepted corrupt .7z header";

            string pBadRar = Path.Combine(baseDir, "c32_bad.rar");
            byte[] badRar = new byte[40];
            badRar[0] = 0x52; badRar[1] = 0x61; badRar[2] = 0x72; badRar[3] = 0x21;
            badRar[4] = 0x1A; badRar[5] = 0x07; badRar[6] = 0x01; badRar[7] = 0x00;
            badRar[8] = 0xDE; badRar[9] = 0xAD; badRar[10] = 0xBE; badRar[11] = 0xEF;
            badRar[12] = 0x10;
            File.WriteAllBytes(pBadRar, badRar);
            bool okBadRar = FileIntegrity.ValidateCompletedBinary(pBadRar, out prob);
            File.Delete(pBadRar);
            if (okBadRar) return "ValidateCompletedBinary accepted RAR5 with invalid header CRC";

            string pValidZip = Path.Combine(baseDir, "c32_valid.zip");
            DeleteTestArtefact(pValidZip);
            using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.Open(pValidZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                System.IO.Compression.ZipArchiveEntry e = za.CreateEntry("hello.txt");
                using (StreamWriter sw = new StreamWriter(e.Open())) sw.Write("hyperfetch");
            }
            bool okValidZip = FileIntegrity.ValidateCompletedBinary(pValidZip, out prob);
            File.Delete(pValidZip);
            if (!okValidZip) return "ValidateCompletedBinary rejected valid ZipArchive: " + prob;

            string pRandZip = Path.Combine(baseDir, "c32_rand.zip");
            byte[] randZip = new byte[4096];
            new Random(903).NextBytes(randZip);
            randZip[0] = 0x01;
            File.WriteAllBytes(pRandZip, randZip);
            bool okRandZip = FileIntegrity.ValidateCompletedBinary(pRandZip, out prob);
            File.Delete(pRandZip);
            if (!okRandZip) return "ValidateCompletedBinary rejected synthetic non-PK .zip: " + prob;

            // 5. Rapid Pause + immediate second DownloadRunner.Start() on the same file must serialize safely.
            byte[] raceData = new byte[2 * 1024 * 1024];
            new Random(904).NextBytes(raceData);
            string raceExpected = Sha256Hex(raceData);
            using (FeatureServer srvRace = new FeatureServer(0, raceData, null, "\"v-race\""))
            {
                srvRace.MaxBytesPerResponse = 65536;
                string outRace = Path.Combine(baseDir, "c32_race.bin");
                DeleteTestArtefact(outRace);

                DownloadItem item = new DownloadItem
                {
                    Url = srvRace.UrlFor("/race.bin"),
                    FileName = "race.bin",
                    SavePath = outRace,
                    Category = "Programs",
                    MaxConnections = 4
                };
                DownloadRunner r1 = new DownloadRunner(item, null);
                r1.Start();
                Thread.Sleep(120);
                r1.Pause();

                DownloadRunner r2 = new DownloadRunner(item, null);
                r2.Start();
                while (r1.IsRunning || r2.IsRunning) Thread.Sleep(30);

                string actualSha = File.Exists(outRace) ? Sha256Hex(File.ReadAllBytes(outRace)) : "(missing)";
                DeleteTestArtefact(outRace);
                if (item.Status != "Completed" || actualSha != raceExpected)
                    return "rapid pause/resume race failed (status=" + item.Status + ", err=" + item.ErrorMessage + ")";
            }

            // 6. Post-download seam spot-check detects 1-byte segment corruption and auto-repairs.
            byte[] seamData = new byte[1024 * 1024];
            new Random(905).NextBytes(seamData);
            string seamExpected = Sha256Hex(seamData);
            using (CorruptionScenarioServer srvSeam = new CorruptionScenarioServer(seamData, "corrupt_seam_once"))
            {
                string outSeam = Path.Combine(baseDir, "c32_seam.bin");
                DeleteTestArtefact(outSeam);

                DownloadItem item = new DownloadItem
                {
                    Url = srvSeam.UrlFor("/seam.bin"),
                    FileName = "seam.bin",
                    SavePath = outSeam,
                    Category = "Programs",
                    MaxConnections = 4
                };
                DownloadRunner runner = new DownloadRunner(item, null);
                runner.ForcePostSpotCheck = true;
                runner.Start();
                while (runner.IsRunning) Thread.Sleep(30);

                string actualSha = File.Exists(outSeam) ? Sha256Hex(File.ReadAllBytes(outSeam)) : "(missing)";
                DeleteTestArtefact(outSeam);
                if (item.Status != "Completed" || actualSha != seamExpected)
                    return "post-download seam auto-repair failed (status=" + item.Status + ", err=" + item.ErrorMessage + ")";
            }

            return null;
        }

        private static string RunIntegrityOptimizationTest(out string info)
        {
            info = "";
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;

            byte[] data = new byte[4 * 1024 * 1024];
            new Random(906).NextBytes(data);
            string expectedSha;
            using (SHA256Managed swSha = new SHA256Managed())
            {
                expectedSha = FormatUtils.ToHex(swSha.ComputeHash(data));
            }

            string path = Path.Combine(baseDir, "c33_opt.bin");
            DeleteTestArtefact(path);
            File.WriteAllBytes(path, data);

            string fastSha;
            string prob;
            bool ok = FileHasher.ComputeSha256AndVerify(path, null, out fastSha, out prob);
            if (!ok || !string.Equals(fastSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                DeleteTestArtefact(path);
                return "fast SHA-256 mismatch: expected=" + expectedSha + ", actual=" + fastSha;
            }

            bool sparseSupported = false;
            bool sparseAfterSet = false;
            bool sparseAfterClear = false;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                sparseSupported = DownloadRunner.TrySetSparse(fs, true);
                if (sparseSupported)
                {
                    sparseAfterSet = (File.GetAttributes(path) & FileAttributes.SparseFile) != 0;
                    DownloadRunner.TrySetSparse(fs, false);
                    sparseAfterClear = (File.GetAttributes(path) & FileAttributes.SparseFile) != 0;
                }
            }

            string afterSha = Sha256Hex(File.ReadAllBytes(path));
            DeleteTestArtefact(path);
            if (afterSha != expectedSha)
                return "TrySetSparse modified file bytes";
            if (sparseSupported && (!sparseAfterSet || sparseAfterClear))
                return "sparse attribute toggle failed (set=" + sparseAfterSet + ", stillSparseAfterClear=" + sparseAfterClear + ")";

            info = "sha256=match sparseSupported=" + sparseSupported;
            return null;
        }

        private static string RunVerifyingAnimationTest()
        {
            // 1. Animated dots cadence
            if (VerifyingAnimation.GetDots(0.0) != ".")
                return "GetDots(0.0) expected '.'";
            if (VerifyingAnimation.GetDots(0.45) != "..")
                return "GetDots(0.45) expected '..'";
            if (VerifyingAnimation.GetDots(0.85) != "...")
                return "GetDots(0.85) expected '...'";
            if (VerifyingAnimation.GetDots(1.25) != ".")
                return "GetDots(1.25) expected '.'";

            // 2. Theme status accent for Verifying
            if (DarkTheme.GetStatusAccentColor("Verifying").ToArgb() != DarkTheme.AccentPurple.ToArgb())
                return "GetStatusAccentColor('Verifying') did not return AccentPurple";
            if (DarkTheme.GetStatusAccentColor("Verifying file integrity...").ToArgb() != DarkTheme.AccentPurple.ToArgb())
                return "GetStatusAccentColor('Verifying file integrity...') did not return AccentPurple";

            // 3. ProgressPercent when TotalBytes == 0 and Status == Verifying
            DownloadItem zeroItem = new DownloadItem { Status = "Verifying", TotalBytes = 0, DownloadedBytes = 0 };
            if (Math.Abs(zeroItem.ProgressPercent - 100.0) > 0.01)
                return "ProgressPercent for 0-byte Verifying item expected 100.0, got " + zeroItem.ProgressPercent;

            // 4. Shimmer movement across two timestamps and non-green gradient fill
            using (Bitmap bmp1 = new Bitmap(200, 14))
            using (Bitmap bmp2 = new Bitmap(200, 14))
            {
                using (Graphics g1 = Graphics.FromImage(bmp1))
                {
                    g1.Clear(DarkTheme.BgCanvas);
                    VerifyingAnimation.PaintVerifyingMeter(g1, new RectangleF(1f, 1f, 198f, 12f), 0.10, DarkTheme.BorderSubtle);
                }
                using (Graphics g2 = Graphics.FromImage(bmp2))
                {
                    g2.Clear(DarkTheme.BgCanvas);
                    VerifyingAnimation.PaintVerifyingMeter(g2, new RectangleF(1f, 1f, 198f, 12f), 0.50, DarkTheme.BorderSubtle);
                }

                int diffPixels = 0;
                for (int x = 6; x < 194; x++)
                {
                    Color c1 = bmp1.GetPixel(x, 7);
                    Color c2 = bmp2.GetPixel(x, 7);
                    if (c1.ToArgb() != c2.ToArgb()) diffPixels++;
                    if (c1.R == DarkTheme.AccentSuccess.R && c1.G == DarkTheme.AccentSuccess.G && c1.B == DarkTheme.AccentSuccess.B)
                        return "PaintVerifyingMeter painted solid AccentSuccess instead of cyan-purple shimmer";
                }
                if (diffPixels < 10)
                    return "Shimmer band did not move noticeably between t=0.10 and t=0.50 (diffPixels=" + diffPixels + ")";
            }

            // 5. STA WinForms controls: MeterRule, SegmentVisualizerPanel, BufferedListView, DownloadProgressForm
            string staErr = null;
            string tempFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "verify_test.bin");
            File.WriteAllBytes(tempFile, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

            Thread sta = new Thread(() =>
            {
                try
                {
                    using (MeterRule meter = new MeterRule { Width = 200, Height = 14, Value = 100.0, IsVerifying = true })
                    using (Bitmap mb1 = new Bitmap(200, 14))
                    using (Bitmap mb2 = new Bitmap(200, 14))
                    {
                        meter.DrawToBitmap(mb1, new Rectangle(0, 0, 200, 14));
                        Color midVer = mb1.GetPixel(100, 7);
                        if (midVer.R == DarkTheme.AccentSuccess.R && midVer.G == DarkTheme.AccentSuccess.G && midVer.B == DarkTheme.AccentSuccess.B)
                        {
                            staErr = "MeterRule with IsVerifying=true painted green AccentSuccess";
                            return;
                        }

                        meter.IsVerifying = false;
                        meter.DrawToBitmap(mb2, new Rectangle(0, 0, 200, 14));
                        Color midDone = mb2.GetPixel(100, 7);
                        if (midDone.R != DarkTheme.AccentSuccess.R || midDone.G != DarkTheme.AccentSuccess.G || midDone.B != DarkTheme.AccentSuccess.B)
                        {
                            staErr = "MeterRule with IsVerifying=false at 100% did not restore AccentSuccess";
                            return;
                        }
                    }

                    DownloadItem segItem = new DownloadItem
                    {
                        Url = "http://127.0.0.1/verify_test.bin",
                        FileName = "verify_test.bin",
                        SavePath = tempFile,
                        TotalBytes = 8,
                        DownloadedBytes = 8,
                        MaxConnections = 4,
                        Status = "Verifying"
                    };
                    segItem.Segments.Add(new SegmentState { Id = 1, StartByte = 0, CurrentByte = 4, EndByte = 3, Status = "Completed" });
                    segItem.Segments.Add(new SegmentState { Id = 2, StartByte = 4, CurrentByte = 8, EndByte = 7, Status = "Completed" });

                    using (SegmentVisualizerPanel segPanel = new SegmentVisualizerPanel { Width = 180, Height = 14 })
                    using (Bitmap segBmp = new Bitmap(180, 14))
                    {
                        segPanel.SetItem(segItem);
                        segPanel.DrawToBitmap(segBmp, new Rectangle(0, 0, 180, 14));
                    }

                    using (BufferedListView lv = new BufferedListView { Width = 760, Height = 120 })
                    using (Bitmap lvBmp = new Bitmap(760, 120))
                    {
                        lv.Columns.Add("Name", 180);
                        lv.Columns.Add("Size", 90);
                        lv.Columns.Add("Status", 110);
                        lv.Columns.Add("Progress", 110);
                        lv.Columns.Add("Speed", 80);
                        lv.Columns.Add("Time Left", 90);
                        lv.Columns.Add("Parts", 50);
                        lv.Columns.Add("Added", 80);
                        DarkTheme.ConfigureDarkListView(lv, 3);
                        LVItem row = new LVItem("verify_test.bin");
                        row.Tag = segItem;
                        LVSubItemHelper.AddSubItem(row, "8 B / 8 B");
                        LVSubItemHelper.AddSubItem(row, "Verifying");
                        LVSubItemHelper.AddSubItem(row, "100.0%");
                        LVSubItemHelper.AddSubItem(row, "-");
                        LVSubItemHelper.AddSubItem(row, "Checking...");
                        LVSubItemHelper.AddSubItem(row, "2/4");
                        LVSubItemHelper.AddSubItem(row, "Just now");
                        lv.Items.Add(row);
                        lv.DrawToBitmap(lvBmp, new Rectangle(0, 0, 760, 120));
                    }

                    using (DownloadProgressForm frm = new DownloadProgressForm(segItem, null))
                    {
                        frm.StartPosition = FormStartPosition.Manual;
                        frm.Location = new Point(-3600, -3600);
                        frm.ShowInTaskbar = false;
                        frm.Show();
                        Application.DoEvents();

                        if (frm.Text != "Verifying - verify_test.bin")
                        {
                            staErr = "Unexpected Verifying form title: " + frm.Text;
                            return;
                        }

                        List<Control> controls = new List<Control>();
                        CollectAllControls(frm, controls);

                        RoundedButton btnPause = null;
                        RoundedButton btnOpenFile = null;
                        Label lblStatus = null;
                        Label lblSpeed = null;
                        Control verifyBanner = null;

                        for (int i = 0; i < controls.Count; i++)
                        {
                            Control c = controls[i];
                            if (!c.Visible) continue;
                            if (c is RoundedButton)
                            {
                                if (c.Text == "Pause") btnPause = (RoundedButton)c;
                                else if (c.Text == "Open file") btnOpenFile = (RoundedButton)c;
                            }
                            else if (c is Label)
                            {
                                if (c.Text != null && c.Text.StartsWith("Verifying file integrity")) lblStatus = (Label)c;
                                else if (c.Text == "Checking integrity...") lblSpeed = (Label)c;
                            }
                            else if (c.GetType().Name == "VerifyingNoticeBanner")
                            {
                                verifyBanner = c;
                            }
                        }

                        if (btnPause == null || btnPause.Enabled)
                        {
                            staErr = "Pause button missing or still enabled during Verifying";
                            return;
                        }
                        if (btnOpenFile == null || btnOpenFile.Enabled)
                        {
                            staErr = "Open file button missing or still enabled during Verifying";
                            return;
                        }
                        if (lblStatus == null || lblStatus.ForeColor.ToArgb() != DarkTheme.AccentPurple.ToArgb())
                        {
                            staErr = "Verifying status label missing or wrong color";
                            return;
                        }
                        if (lblSpeed == null || lblSpeed.ForeColor.ToArgb() != DarkTheme.AccentPurple.ToArgb())
                        {
                            staErr = "Checking integrity speed label missing or wrong color";
                            return;
                        }
                        if (verifyBanner == null || !verifyBanner.Visible)
                        {
                            staErr = "VerifyingNoticeBanner missing or hidden during Verifying";
                            return;
                        }

                        System.Reflection.PropertyInfo msgProp = verifyBanner.GetType().GetProperty("MessageText");
                        string msg1 = msgProp != null ? (msgProp.GetValue(verifyBanner, null) as string) : "";
                        if (msg1 != "Download reached 100%. Flushing to disk and verifying file integrity (SHA-256)...")
                        {
                            staErr = "Unexpected SHA-256 verifying banner text: " + msg1;
                            return;
                        }

                        segItem.ExpectedHash = "sha256:abcd";
                        frm.RefreshStats();
                        string msg2 = msgProp != null ? (msgProp.GetValue(verifyBanner, null) as string) : "";
                        if (msg2 != "Download reached 100%. Flushing to disk and verifying checksum...")
                        {
                            staErr = "Unexpected checksum verifying banner text: " + msg2;
                            return;
                        }

                        segItem.Status = "Completed";
                        frm.RefreshStats();
                        Application.DoEvents();
                        if (!frm.IsCompletedView)
                        {
                            staErr = "DownloadProgressForm did not switch to Completed view after Verifying finished";
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    staErr = ex.ToString();
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join(30000);
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            if (staErr != null) return staErr;

            // 6. Web dashboard HTML verifying CSS & animation
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int dashPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            using (LocalApiServer api = new LocalApiServer(dashPort, p => { }, () => new { ok = true }, (id, act) => { }))
            {
                api.Start();
                using (WebClient wc = new WebClient())
                {
                    string html = wc.DownloadString("http://127.0.0.1:" + dashPort + "/dashboard");
                    if (html.IndexOf(".prog-fill.verifying", StringComparison.Ordinal) < 0 ||
                        html.IndexOf("@keyframes verifyPulse", StringComparison.Ordinal) < 0 ||
                        html.IndexOf(".status-pill.verifying", StringComparison.Ordinal) < 0)
                    {
                        return "Web dashboard HTML missing verifying CSS/animation rules";
                    }
                }
            }

            return null;
        }
    }
}
