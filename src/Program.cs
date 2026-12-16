using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace HyperFetch
{
    static class Program
    {
        private const string MutexName = "Local\\HyperFetch_SingleInstance_Mutex";

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        private static void EnableHighDpi()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
                if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return;
            }
            catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            EnableHighDpi();
            IconFactory.EnsureAppUserModelId();
            WebRequest.DefaultWebProxy = null;
            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls12 |
                SecurityProtocolType.Tls11 |
                SecurityProtocolType.Tls;
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; // Tls13 when supported by OS
            }
            catch { }
            ServicePointManager.DefaultConnectionLimit = 128;
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.UseNagleAlgorithm = false;

            int minWorker, minIo;
            ThreadPool.GetMinThreads(out minWorker, out minIo);
            if (minWorker < 32 || minIo < 32)
            {
                ThreadPool.SetMinThreads(Math.Max(minWorker, 32), Math.Max(minIo, 32));
            }

            if (args != null && args.Length >= 2 && args[0] == "--capture-preview")
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                CaptureOffscreenPreviews(args[1]);
                return;
            }

            bool createdNew = false;
            Mutex mutex = null;
            try
            {
                mutex = new Mutex(true, MutexName, out createdNew);
            }
            catch (UnauthorizedAccessException)
            {
                createdNew = false;
            }

            using (mutex)
            {
                if (!createdNew)
                {
                    NotifyRunningInstance(args);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // A startup entry written by an older build launches the exe with no
                // switch, which opened the dashboard at every boot. Fix it in place the
                // first time the new build runs.
                try { StartupRegistrar.RepairRunEntryForTray(Application.ExecutablePath); } catch { }

                Application.Run(new MainForm(args));
            }
        }

        private static void NotifyRunningInstance(string[] args)
        {
            string url = ExtractLaunchUrl(args);
            if (!string.IsNullOrEmpty(url))
            {
                ForwardUrlToRunningInstance(url);
                return;
            }

            if (StartupOptions.ShouldStartHidden(args)) return;

            bool signaled = false;
            for (int attempt = 0; attempt < 3 && !signaled; attempt++)
            {
                try
                {
                    using (EventWaitHandle showEv = EventWaitHandle.OpenExisting(AppConstants.ShowWindowEventName))
                    {
                        showEv.Set();
                        signaled = true;
                    }
                }
                catch
                {
                    if (attempt < 2) Thread.Sleep(40);
                }
            }

            if (!signaled)
            {
                SendLoopbackPost("/api/action", new { id = "global", action = "show" }, 2000);
            }
        }

        private static bool IsHttpOrHttpsUrl(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string s = value.Trim();
            return s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        private static string ExtractLaunchUrl(string[] args)
        {
            if (args == null || args.Length == 0) return null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.IsNullOrWhiteSpace(a)) continue;
                string trimmed = a.Trim();
                if ((string.Equals(trimmed, "/d", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(trimmed, "-d", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(trimmed, "--url", StringComparison.OrdinalIgnoreCase)) &&
                    i + 1 < args.Length)
                {
                    string candidate = (args[i + 1] ?? "").Trim();
                    if (IsHttpOrHttpsUrl(candidate))
                        return candidate;
                }
                if (IsHttpOrHttpsUrl(trimmed))
                    return trimmed;
            }
            return null;
        }

        private static void ForwardUrlToRunningInstance(string url)
        {
            if (!IsHttpOrHttpsUrl(url)) return;
            SendLoopbackPost("/api/downloads", new { url = url.Trim() }, 3000);
        }

        private static void SendLoopbackPost(string endpointPath, object payloadObj, int timeoutMs)
        {
            try
            {
                AppConfig cfg = StorageManager.LoadConfig();
                int port = (cfg != null && cfg.ServerPort > 0 && cfg.ServerPort <= 65535)
                    ? cfg.ServerPort
                    : AppConstants.DefaultPort;
                JavaScriptSerializer ser = new JavaScriptSerializer();
                byte[] body = Encoding.UTF8.GetBytes(ser.Serialize(payloadObj));

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + endpointPath);
                req.Method = "POST";
                req.Proxy = null;
                req.ContentType = "application/json";
                req.ContentLength = body.Length;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                if (cfg != null && !string.IsNullOrWhiteSpace(cfg.BridgeAuthToken))
                {
                    req.Headers["X-Hyperfetch-Token"] = cfg.BridgeAuthToken.Trim();
                }
                using (Stream s = req.GetRequestStream())
                {
                    s.Write(body, 0, body.Length);
                }
                using (WebResponse resp = req.GetResponse()) { }
            }
            catch { }
        }

        private static void CaptureFormPng(Form form, string outFile)
        {
            using (Bitmap bmp = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    try
                    {
                        PrintWindow(form.Handle, hdc, 2);
                    }
                    finally
                    {
                        g.ReleaseHdc(hdc);
                    }
                }
                bmp.Save(outFile, ImageFormat.Png);
            }
        }

        private static void CaptureOffscreenPreviews(string outDir)
        {
            Directory.CreateDirectory(outDir);
            using (MainForm mf = new MainForm(null))
            {
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(-3200, 80);
                mf.ShowInTaskbar = false;
                mf.Show();
                for (int i = 0; i < 10; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(40);
                }
                CaptureFormPng(mf, Path.Combine(outDir, "mainform_preview.png"));
                using (Bitmap b = new Bitmap(Path.Combine(outDir, "mainform_preview.png")))
                {
                    b.Save(Path.Combine(outDir, "mainform_preview.jpg"), ImageFormat.Jpeg);
                }

                mf.ApplySpeedLimit(2048);
                mf.ApplyThemeMode("Light");
                for (int i = 0; i < 8; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(30);
                }
                CaptureFormPng(mf, Path.Combine(outDir, "mainform_light_preview.png"));
                using (Bitmap bLight = new Bitmap(Path.Combine(outDir, "mainform_light_preview.png")))
                {
                    bLight.Save(Path.Combine(outDir, "mainform_light_preview.jpg"), ImageFormat.Jpeg);
                }
                mf.ApplySpeedLimit(0);
                mf.ApplyThemeMode("Dark");

                DownloadItem sample = new DownloadItem
                {
                    FileName = "ubuntu-24.04.2-desktop-amd64.iso",
                    Url = "https://releases.ubuntu.com/24.04/ubuntu-24.04.2-desktop-amd64.iso",
                    TotalBytes = 5905580032L,
                    DownloadedBytes = 3897682820L,
                    SupportsRange = true,
                    Status = "Downloading",
                    SpeedBps = 48234496.0,
                    Category = "Programs",
                    MaxConnections = 8,
                    Segments = new List<SegmentState>
                    {
                        new SegmentState { Id = 1, StartByte = 0, CurrentByte = 620000000L, EndByte = 738197503L, Status = "Receiving", SpeedBps = 6291456 },
                        new SegmentState { Id = 2, StartByte = 738197504L, CurrentByte = 1350000000L, EndByte = 1476395007L, Status = "Receiving", SpeedBps = 6081740 },
                        new SegmentState { Id = 3, StartByte = 1476395008L, CurrentByte = 2214592511L, EndByte = 2214592511L, Status = "Completed", SpeedBps = 0 },
                        new SegmentState { Id = 4, StartByte = 2214592512L, CurrentByte = 2810000000L, EndByte = 2952790015L, Status = "Receiving", SpeedBps = 5976883 }
                    }
                };

                using (DownloadProgressForm pf = new DownloadProgressForm(sample, null))
                {
                    pf.StartPosition = FormStartPosition.Manual;
                    pf.Location = new Point(-3200, 120);
                    pf.ShowInTaskbar = false;
                    pf.Show();
                    for (int i = 0; i < 8; i++)
                    {
                        Application.DoEvents();
                        Thread.Sleep(30);
                    }
                    CaptureFormPng(pf, Path.Combine(outDir, "progress_preview.png"));
                    using (Bitmap b2 = new Bitmap(Path.Combine(outDir, "progress_preview.png")))
                    {
                        b2.Save(Path.Combine(outDir, "progress_preview.jpg"), ImageFormat.Jpeg);
                    }
                    pf.Close();
                }

                DownloadItem compSample = new DownloadItem
                {
                    FileName = "VSCodeUserSetup-x64-1.96.2.exe",
                    Url = "https://update.code.visualstudio.com/1.96.2/win32-x64-user/stable",
                    TotalBytes = 104523912L,
                    DownloadedBytes = 104523912L,
                    Status = "Completed",
                    ActiveSeconds = 12.8,
                    Category = "Programs",
                    SavePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "HyperFetch", "Programs", "VSCodeUserSetup-x64-1.96.2.exe")
                };

                using (DownloadProgressForm cf = new DownloadProgressForm(compSample, null))
                {
                    cf.StartPosition = FormStartPosition.Manual;
                    cf.Location = new Point(-3200, 120);
                    cf.ShowInTaskbar = false;
                    cf.Show();
                    for (int i = 0; i < 8; i++)
                    {
                        Application.DoEvents();
                        Thread.Sleep(30);
                    }
                    CaptureFormPng(cf, Path.Combine(outDir, "completed_preview.png"));
                    using (Bitmap bComp = new Bitmap(Path.Combine(outDir, "completed_preview.png")))
                    {
                        bComp.Save(Path.Combine(outDir, "completed_preview.jpg"), ImageFormat.Jpeg);
                    }
                    cf.Close();
                }

                mf.ExitApplication();
            }
        }
    }
}
