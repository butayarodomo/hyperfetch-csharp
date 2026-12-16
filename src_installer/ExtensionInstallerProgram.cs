using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using HyperFetch;

namespace HyperFetchInstaller
{
    public class InstallerForm : Form
    {
        private TextBox _txtLog;
        private readonly string _baseDir;

        public InstallerForm(string baseDir)
        {
            _baseDir = baseDir;
            InitializeUi();
            RunRegistration();
        }

        private void InitializeUi()
        {
            this.Text = "Hyperfetch Browser Integration Setup";
            this.Size = new Size(660, 456);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);

            RoundedCardPanel mainCard = new RoundedCardPanel();
            mainCard.Dock = DockStyle.Fill;
            mainCard.CornerRadius = 16;
            mainCard.FillColor = DarkTheme.BgSurface;
            mainCard.StrokeColor = DarkTheme.BorderSubtle;
            this.Controls.Add(mainCard);

            Label lblHeader = new BufferedLabel
            {
                Text = "Chrome / Edge / Brave integration",
                Location = new Point(20, 16),
                Size = new Size(580, 24),
                Font = DarkTheme.Display(11.5F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };
            mainCard.Controls.Add(lblHeader);

            Label lblSub = new BufferedLabel
            {
                Text = "Registers the native messaging host and writes the rounded extension package.",
                Location = new Point(20, 42),
                Size = new Size(580, 20),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };
            mainCard.Controls.Add(lblSub);

            _txtLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextSecondary,
                BorderStyle = BorderStyle.None,
                Font = DarkTheme.Mono(9F, FontStyle.Regular)
            };
            DarkTheme.ApplyDarkScrollbars(_txtLog);
            RoundedCardPanel logBox = DarkTheme.CreateRoundedInputContainer(_txtLog, 20, 70, 580, 248, 12);
            mainCard.Controls.Add(logBox);

            RoundedButton btnReinstall = CreateButton("Re-register host", 20, 332, 180, DarkTheme.AccentPrimary);
            btnReinstall.Click += (s, e) => RunRegistration();
            mainCard.Controls.Add(btnReinstall);

            RoundedButton btnLaunch = CreateButton("Launch Chrome", 212, 332, 170, DarkTheme.AccentActive);
            btnLaunch.Click += (s, e) => LaunchChromeWithExtension();
            mainCard.Controls.Add(btnLaunch);

            RoundedButton btnStart = CreateButton("Start Hyperfetch", 394, 332, 206, DarkTheme.BgElevated);
            btnStart.Click += (s, e) =>
            {
                string exe = Path.Combine(_baseDir, "HyperFetch.exe");
                if (File.Exists(exe))
                {
                    try
                    {
                        using (Process p = Process.Start(new ProcessStartInfo(exe)
                        {
                            WorkingDirectory = _baseDir,
                            UseShellExecute = true
                        }))
                        {
                        }
                    }
                    catch { }
                }
            };
            mainCard.Controls.Add(btnStart);
        }

        private RoundedButton CreateButton(string text, int x, int y, int w, Color bg)
        {
            return DarkTheme.CreateRoundedActionButton(
                text,
                x,
                y,
                w,
                38,
                bg,
                DarkTheme.Ui(8.75F, FontStyle.Bold));
        }

        private void RunRegistration()
        {
            try
            {
                string summary = ExtensionRegistrar.InstallAndRegisterAll(_baseDir);
                string extDir = Path.Combine(_baseDir, "extension");
                try { Clipboard.SetText(extDir); } catch { }

                _txtLog.Text =
                    "[OK] Native host registered and extension package written.\r\n" +
                    "--------------------------------------------------------\r\n" +
                    summary + "\r\n\r\n" +
                    "Activate in Chrome (the folder path is on your clipboard):\r\n" +
                    "1. Open chrome://extensions and enable Developer mode.\r\n" +
                    "2. Click Load unpacked and paste:\r\n   " + extDir + "\r\n";
            }
            catch (Exception ex)
            {
                _txtLog.Text = "[ERROR] " + ex;
            }
        }

        private void LaunchChromeWithExtension()
        {
            string extDir = Path.Combine(_baseDir, "extension");
            string[] candidates = new string[]
            {
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            };

            foreach (string c in candidates)
            {
                if (File.Exists(c))
                {
                    try
                    {
                        using (Process p = Process.Start(new ProcessStartInfo(c, "--load-extension=\"" + extDir + "\" chrome://extensions/")
                        {
                            UseShellExecute = true
                        }))
                        {
                        }
                    }
                    catch { }
                    return;
                }
            }

            try
            {
                using (Process p = Process.Start(new ProcessStartInfo("explorer.exe", "\"" + extDir + "\"")
                {
                    UseShellExecute = true
                }))
                {
                }
            }
            catch { }
        }
    }

    static class ExtensionInstallerProgram
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        private static void EnableHighDpi()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        [STAThread]
        static int Main(string[] args)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (args != null && args.Length >= 2 && args[0] == "--pack-payload")
            {
                string outZip = args[1];
                string tmpZip = outZip + ".tmp." + Process.GetCurrentProcess().Id;
                try
                {
                    if (File.Exists(tmpZip)) File.Delete(tmpZip);
                    using (FileStream fs = new FileStream(tmpZip, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (ZipArchive za = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        string[] rootFiles = new string[]
                        {
                            "HyperFetch.exe",
                            "HyperFetchHost.exe",
                            "HyperFetch_Extension_Installer.exe",
                            "Hyperfetch.ico"
                        };
                        foreach (string rf in rootFiles)
                        {
                            string fp = Path.Combine(baseDir, rf);
                            if (File.Exists(fp)) za.CreateEntryFromFile(fp, rf, CompressionLevel.Optimal);
                        }
                        if (!string.IsNullOrEmpty(IconFactory.ShortcutIconFileName) &&
                            !string.Equals(IconFactory.ShortcutIconFileName, "Hyperfetch.ico", StringComparison.OrdinalIgnoreCase))
                        {
                            string scIco = Path.Combine(baseDir, IconFactory.ShortcutIconFileName);
                            if (File.Exists(scIco)) za.CreateEntryFromFile(scIco, IconFactory.ShortcutIconFileName, CompressionLevel.Optimal);
                        }
                        string extRoot = Path.Combine(baseDir, "extension");
                        if (Directory.Exists(extRoot))
                        {
                            foreach (string ef in Directory.GetFiles(extRoot, "*", SearchOption.AllDirectories))
                            {
                                string rel = "extension/" + ef.Substring(extRoot.Length).TrimStart('\\', '/').Replace('\\', '/');
                                za.CreateEntryFromFile(ef, rel, CompressionLevel.Optimal);
                            }
                        }
                    }
                    if (File.Exists(outZip)) File.Delete(outZip);
                    File.Move(tmpZip, outZip);
                    return 0;
                }
                catch (Exception ex)
                {
                    try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                    Console.Error.WriteLine("[ERROR] " + ex.Message);
                    return 1;
                }
            }
            if (args != null && args.Length > 0 && args[0] == "--gen-icon")
            {
                string legacyAbIco = Path.Combine(baseDir, "HyperFetch_ab_v2.ico");
                if (File.Exists(legacyAbIco)) File.Delete(legacyAbIco);
                string icoPath = Path.Combine(baseDir, "Hyperfetch.ico");
                if (File.Exists(icoPath)) File.Delete(icoPath);
                IconFactory.WriteMultiSizeIco(icoPath);
                IconFactory.EnsureExtensionIcons(Path.Combine(baseDir, "extension", "icons"));
                return 0;
            }
            if (args != null && args.Length > 0 && (args[0] == "--silent" || args[0] == "/S"))
            {
                try
                {
                    Console.WriteLine(ExtensionRegistrar.InstallAndRegisterAll(baseDir));
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[ERROR] " + ex.Message);
                    return 1;
                }
            }

            EnableHighDpi();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallerForm(baseDir));
            return 0;
        }
    }
}
