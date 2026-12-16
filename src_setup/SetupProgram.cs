using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using HyperFetch;
using Microsoft.Win32;

namespace HyperFetchSetup
{
    public static class InstallerEngine
    {
        public const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunValueName = "HyperFetch";
        public const string UninstallRegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\HyperFetch";

        public static string DefaultInstallDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs",
                    "HyperFetch");
            }
        }

        public static void StopRunningProcessesInDir(string targetDir)
        {
            string fullTarget = string.IsNullOrEmpty(targetDir)
                ? ""
                : Path.GetFullPath(targetDir).TrimEnd('\\', '/');
            string fullTargetWithSep = string.IsNullOrEmpty(fullTarget)
                ? ""
                : (fullTarget + Path.DirectorySeparatorChar);
            int currentPid;
            using (Process cur = Process.GetCurrentProcess())
            {
                currentPid = cur.Id;
            }

            string[] names = new string[] { "HyperFetch", "HyperFetchHost", "HyperFetch_Extension_Installer" };
            foreach (string procName in names)
            {
                try
                {
                    Process[] procs = Process.GetProcessesByName(procName);
                    foreach (Process p in procs)
                    {
                        try
                        {
                            if (p.Id == currentPid) continue;
                            if (!string.IsNullOrEmpty(fullTarget))
                            {
                                string exePath = null;
                                try
                                {
                                    exePath = p.MainModule != null ? p.MainModule.FileName : null;
                                }
                                catch
                                {
                                    // Do not blindly kill an inaccessible/elevated process from an unverified folder.
                                    continue;
                                }
                                if (string.IsNullOrEmpty(exePath)) continue;
                                string procDir = Path.GetDirectoryName(Path.GetFullPath(exePath));
                                if (string.IsNullOrEmpty(procDir)) continue;
                                string cleanProcDir = procDir.TrimEnd('\\', '/');
                                bool insideTarget =
                                    string.Equals(cleanProcDir, fullTarget, StringComparison.OrdinalIgnoreCase) ||
                                    cleanProcDir.StartsWith(fullTargetWithSep, StringComparison.OrdinalIgnoreCase);
                                if (!insideTarget) continue;
                            }

                            try
                            {
                                if (p.CloseMainWindow())
                                {
                                    if (p.WaitForExit(600))
                                        continue;
                                }
                            }
                            catch { }

                            p.Kill();
                            p.WaitForExit(4000);
                        }
                        catch { }
                        finally
                        {
                            p.Dispose();
                        }
                    }
                }
                catch { }
            }
        }

        public static int ExtractEmbeddedPayload(string installDir, Action<string> log)
        {
            Directory.CreateDirectory(installDir);
            string fullInstallRoot = Path.GetFullPath(installDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            Assembly asm = Assembly.GetExecutingAssembly();
            Stream resStream = asm.GetManifestResourceStream("HyperFetchPayload.zip");
            if (resStream == null)
            {
                throw new InvalidOperationException("Embedded payload resource 'HyperFetchPayload.zip' not found.");
            }

            int extractedCount = 0;
            using (resStream)
            using (ZipArchive archive = new ZipArchive(resStream, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string relPath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    string destPath = Path.GetFullPath(Path.Combine(installDir, relPath));
                    if (!destPath.StartsWith(fullInstallRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("Invalid archive entry path: " + entry.FullName);
                    }

                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(destPath);
                        continue;
                    }

                    string parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);

                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            using (Stream inStream = entry.Open())
                            using (FileStream outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                inStream.CopyTo(outStream);
                            }
                            break;
                        }
                        catch (IOException)
                        {
                            if (attempt >= 8) throw;
                            StopRunningProcessesInDir(installDir);
                            System.Threading.Thread.Sleep(200);
                        }
                    }
                    extractedCount++;
                    if (log != null) log("Extracted: " + relPath);
                }
            }
            return extractedCount;
        }

        public static void CreateShortcut(string lnkPath, string targetExe, string workingDir, string iconPath, string description)
        {
            string dir = Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            object shell = null;
            object shortcut = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                shortcut = shellType.InvokeMember(
                    "CreateShortcut",
                    BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { lnkPath });

                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetExe });
                scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDir });
                if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
                {
                    scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { iconPath });
                }
                if (!string.IsNullOrEmpty(description))
                {
                    scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
                }
                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            finally
            {
                if (shortcut != null && Marshal.IsComObject(shortcut))
                {
                    try { Marshal.FinalReleaseComObject(shortcut); } catch { }
                }
                if (shell != null && Marshal.IsComObject(shell))
                {
                    try { Marshal.FinalReleaseComObject(shell); } catch { }
                }
            }
        }

        public static void ConfigureAutostart(string exePath, bool enable)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunRegKey))
            {
                if (key == null) return;
                if (enable)
                {
                    key.SetValue(RunValueName, StartupOptions.BuildRunCommand(exePath), RegistryValueKind.String);
                }
                else
                {
                    key.DeleteValue(RunValueName, false);
                }
            }
        }

        public static void RegisterUninstaller(string installDir, string mainExe, string uninstallerExe)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallRegKey))
            {
                if (key == null) return;
                key.SetValue("DisplayName", "Hyperfetch Download Accelerator", RegistryValueKind.String);
                key.SetValue("DisplayVersion", AppConstants.Version, RegistryValueKind.String);
                key.SetValue("Publisher", "Hyperfetch", RegistryValueKind.String);
                key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
                key.SetValue("DisplayIcon", mainExe, RegistryValueKind.String);
                key.SetValue("UninstallString", "\"" + uninstallerExe + "\" --uninstall", RegistryValueKind.String);
                key.SetValue("QuietUninstallString", "\"" + uninstallerExe + "\" --uninstall --silent", RegistryValueKind.String);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);

                try
                {
                    long totalBytes = 0;
                    if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
                    {
                        foreach (string f in Directory.GetFiles(installDir, "*", SearchOption.AllDirectories))
                        {
                            try { totalBytes += new FileInfo(f).Length; } catch { }
                        }
                    }
                    int sizeKb = (int)Math.Max(128L, totalBytes / 1024L);
                    key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
                }
                catch { }
            }
        }

        private static void DeleteFileIfExists(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }

        public static void RunInstall(
            string installDir,
            bool desktopShortcut,
            bool startMenuShortcut,
            bool registerBrowser,
            bool autoStartWindows,
            Action<string> log)
        {
            if (log != null) log("Stopping existing Hyperfetch instances if running...");
            StopRunningProcessesInDir(installDir);

            int count = ExtractEmbeddedPayload(installDir, log);
            if (log != null) log("Extracted " + count + " files to " + installDir);

            // Remove legacy/older-cased icon artifacts so NTFS uses clean Hyperfetch.ico.
            DeleteFileIfExists(Path.Combine(installDir, "HyperFetch_ab_v2.ico"));
            DeleteFileIfExists(Path.Combine(installDir, "Hyperfetch.ico"));

            string mainExe = Path.Combine(installDir, "HyperFetch.exe");
            string defaultIcoPath = Path.Combine(installDir, "Hyperfetch.ico");
            try { IconFactory.WriteMultiSizeIco(defaultIcoPath); } catch { }
            string iconPath = Path.Combine(installDir, IconFactory.ShortcutIconFileName);
            if (!File.Exists(iconPath)) iconPath = defaultIcoPath;
            string uninstallExe = Path.Combine(installDir, "Uninstall_HyperFetch.exe");

            try
            {
                string selfExe = Application.ExecutablePath;
                if (!string.Equals(Path.GetFullPath(selfExe), Path.GetFullPath(uninstallExe), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(selfExe, uninstallExe, true);
                }
            }
            catch { }

            if (desktopShortcut)
            {
                string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                DeleteFileIfExists(Path.Combine(desktopDir, "HyperFetch.lnk"));
                string deskLnk = Path.Combine(desktopDir, "Hyperfetch.lnk");
                CreateShortcut(deskLnk, mainExe, installDir, iconPath, "Hyperfetch Multi-Segment Download Manager");
                if (log != null) log("Created Desktop shortcut: " + deskLnk);
            }

            if (startMenuShortcut)
            {
                string programsRoot = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                string legacyProgramsDir = Path.Combine(programsRoot, "HyperFetch");
                DeleteFileIfExists(Path.Combine(legacyProgramsDir, "HyperFetch.lnk"));
                DeleteFileIfExists(Path.Combine(legacyProgramsDir, "Uninstall HyperFetch.lnk"));

                string programsDir = Path.Combine(programsRoot, "Hyperfetch");
                Directory.CreateDirectory(programsDir);
                string smLnk = Path.Combine(programsDir, "Hyperfetch.lnk");
                string unLnk = Path.Combine(programsDir, "Uninstall Hyperfetch.lnk");
                CreateShortcut(smLnk, mainExe, installDir, iconPath, "Hyperfetch Multi-Segment Download Manager");
                if (File.Exists(uninstallExe))
                {
                    CreateShortcut(unLnk, uninstallExe, installDir, iconPath, "Uninstall Hyperfetch");
                }
                if (log != null) log("Created Start Menu shortcuts.");
            }

            // An upgrade must not drop an autorun entry that already exists; if one does,
            // keep it (rewritten to start in the tray).
            bool keepAutostart = !autoStartWindows && StartupRegistrar.HasRunEntry(mainExe, null, null);
            ConfigureAutostart(mainExe, autoStartWindows || keepAutostart);
            if (autoStartWindows && log != null) log("Enabled Windows startup registration (starts in the tray).");
            if (keepAutostart && log != null) log("Kept the existing Windows startup entry (starts in the tray).");

            if (registerBrowser)
            {
                string regSummary = ExtensionRegistrar.InstallAndRegisterAll(installDir);
                if (log != null) log("Registered Chrome / Edge / Brave integration:\r\n" + regSummary);
            }

            RegisterUninstaller(installDir, mainExe, uninstallExe);
            IconFactory.NotifyShellIconCacheRefresh();
            if (log != null) log("[OK] Hyperfetch installation completed.");
        }

        public static string ResolveRegisteredInstallDir(string installDirHint)
        {
            string installDir = installDirHint;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallRegKey))
                {
                    if (key != null)
                    {
                        object loc = key.GetValue("InstallLocation");
                        if (loc != null && !string.IsNullOrEmpty(loc.ToString()))
                            installDir = loc.ToString();
                    }
                }
            }
            catch { }

            if (string.IsNullOrEmpty(installDir))
                installDir = DefaultInstallDir;
            return installDir;
        }

        public static void ScheduleDirectorySelfDelete(string installDir)
        {
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir)) return;
            try
            {
                string cleanDir = Path.GetFullPath(installDir).TrimEnd('\\', '/');
                if (cleanDir.Length <= 4) return;
                string cmdArgs = string.Format(
                    "/c for /L %i in (1,1,5) do (ping 127.0.0.1 -n 2 > nul & rmdir /s /q \"{0}\" 2>nul & if not exist \"{0}\" exit /b 0)",
                    cleanDir);
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", cmdArgs)
                {
                    WorkingDirectory = Path.GetTempPath(),
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi))
                {
                }
            }
            catch { }
        }

        public static void RunUninstall(string installDirHint)
        {
            RunUninstall(installDirHint, true);
        }

        public static void RunUninstall(string installDirHint, bool scheduleSelfDeleteNow)
        {
            string installDir = ResolveRegisteredInstallDir(installDirHint);

            StopRunningProcessesInDir(installDir);

            try { ConfigureAutostart("", false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegKey, false); } catch { }

            string[] browserReg = new string[]
            {
                @"Software\Google\Chrome\NativeMessagingHosts\" + ExtensionRegistrar.NativeHostName,
                @"Software\Microsoft\Edge\NativeMessagingHosts\" + ExtensionRegistrar.NativeHostName,
                @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + ExtensionRegistrar.NativeHostName,
                @"Software\Chromium\NativeMessagingHosts\" + ExtensionRegistrar.NativeHostName,
                @"Software\Mozilla\NativeMessagingHosts\" + ExtensionRegistrar.NativeHostName
            };
            foreach (string rp in browserReg)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(rp, false); } catch { }
            }

            try
            {
                string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                DeleteFileIfExists(Path.Combine(desktopDir, "HyperFetch.lnk"));
                DeleteFileIfExists(Path.Combine(desktopDir, "Hyperfetch.lnk"));
            }
            catch { }

            try
            {
                string programsRoot = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                string smDir = Path.Combine(programsRoot, "Hyperfetch");
                if (Directory.Exists(smDir)) Directory.Delete(smDir, true);
                string legacySmDir = Path.Combine(programsRoot, "HyperFetch");
                if (Directory.Exists(legacySmDir)) Directory.Delete(legacySmDir, true);
            }
            catch { }

            DeleteFileIfExists(Path.Combine(installDir, "HyperFetch_ab_v2.ico"));
            DeleteFileIfExists(Path.Combine(installDir, "Hyperfetch.ico"));

            if (Directory.Exists(installDir))
            {
                string selfExe = "";
                try { selfExe = Path.GetFullPath(Application.ExecutablePath); } catch { }
                try
                {
                    foreach (string f in Directory.GetFiles(installDir, "*", SearchOption.AllDirectories))
                    {
                        if (!string.IsNullOrEmpty(selfExe) &&
                            string.Equals(Path.GetFullPath(f), selfExe, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        DeleteFileIfExists(f);
                    }
                }
                catch { }

                if (scheduleSelfDeleteNow)
                {
                    ScheduleDirectorySelfDelete(installDir);
                }
            }
        }
    }

    public class SetupForm : Form
    {
        private readonly bool _isUninstallMode;
        private readonly string _uninstallDirHint;
        private int _stepIndex = 0; // 0 = Configure/Confirm, 1 = Running, 2 = Done

        private BufferedPanel _topStrip;
        private BufferedPanel _headerPanel;
        private PictureBox _picLogo;
        private BufferedLabel _lblTitle;
        private BufferedLabel _lblSub;
        private RoundedCardPanel _verPill;
        private BufferedLabel _lblVer;
        private RoundedButton _btnTheme;
        private BufferedPanel _stepBar;
        private RoundedCardPanel _bodyCard;

        private BufferedLabel _lblPath;
        private RoundedCardPanel _pathBox;
        private TextBox _txtInstallDir;
        private RoundedButton _btnBrowse;
        private BufferedLabel _lblUninstallWarn;
        private CheckBox _chkDesktop;
        private CheckBox _chkStartMenu;
        private CheckBox _chkBrowser;
        private CheckBox _chkAutostart;
        private CheckBox _chkLaunchNow;
        private RoundedCardPanel _logBox;
        private TextBox _txtLog;
        private RoundedButton _btnExtFolder;
        private RoundedButton _btnCopyChrome;
        private RoundedButton _btnInstall;
        private RoundedButton _btnClose;
        private bool _completed;
        private string _pendingSelfDeleteDir;

        public SetupForm() : this(false, null)
        {
        }

        public SetupForm(bool isUninstallMode, string uninstallDirHint)
        {
            _isUninstallMode = isUninstallMode;
            _uninstallDirHint = string.IsNullOrEmpty(uninstallDirHint)
                ? InstallerEngine.DefaultInstallDir
                : uninstallDirHint;
            InitializeUi();
        }

        private void InitializeUi()
        {
            this.Text = _isUninstallMode
                ? "Uninstall Hyperfetch v" + AppConstants.Version
                : "Hyperfetch Setup v" + AppConstants.Version;
            this.Size = new Size(664, 584);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);
            this.Padding = new Padding(0);
            DarkTheme.ApplyDarkWindowChrome(this);

            // 1. 3px Top cyan-to-purple gradient accent strip (matches Rust setup_wizard.rs)
            _topStrip = new BufferedPanel { Dock = DockStyle.Top, Height = 3, BackColor = DarkTheme.AccentCyan };
            _topStrip.Paint += (s, e) =>
            {
                RectangleF rf = new RectangleF(0f, 0f, Math.Max(4f, _topStrip.Width), _topStrip.Height);
                using (LinearGradientBrush grad = DarkTheme.CreateAccentGradientBrush(rf))
                {
                    e.Graphics.FillRectangle(grad, rf);
                }
            };

            // 2. Compact header bar (Logo + Title + Version Pill + Dark/White Theme Toggle)
            _headerPanel = new BufferedPanel
            {
                Dock = DockStyle.Top,
                Height = 68,
                BackColor = DarkTheme.BgCanvas
            };
            _headerPanel.Paint += (s, e) =>
            {
                using (Pen hairline = new Pen(DarkTheme.BorderSubtle, 1f))
                {
                    e.Graphics.DrawLine(hairline, 0, _headerPanel.Height - 1, _headerPanel.Width, _headerPanel.Height - 1);
                }
            };

            _picLogo = new PictureBox
            {
                Location = new Point(18, 12),
                Size = new Size(44, 44),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = DarkTheme.BgCanvas,
                Image = IconFactory.RenderLogoBitmap(44, DarkTheme.BgCanvas, DarkTheme.AccentCyan)
            };
            _headerPanel.Controls.Add(_picLogo);

            _lblTitle = new BufferedLabel
            {
                Text = _isUninstallMode ? "Uninstall Hyperfetch" : "Hyperfetch Setup",
                Location = new Point(72, 13),
                Size = new Size(340, 22),
                Font = DarkTheme.Display(12F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgCanvas
            };
            _headerPanel.Controls.Add(_lblTitle);

            _lblSub = new BufferedLabel
            {
                Text = _isUninstallMode
                    ? "Remove Hyperfetch application, shortcuts, startup entry, and browser hosts."
                    : "Desktop download accelerator · Browser bridge · Chrome extension",
                Location = new Point(72, 37),
                Size = new Size(390, 18),
                Font = DarkTheme.Ui(8.5F, FontStyle.Regular),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgCanvas
            };
            _headerPanel.Controls.Add(_lblSub);

            _verPill = new RoundedCardPanel
            {
                Location = new Point(470, 19),
                Size = new Size(64, 28),
                CornerRadius = 14,
                FillColor = DarkTheme.BgSurface,
                StrokeColor = DarkTheme.BorderSubtle
            };
            _lblVer = new BufferedLabel
            {
                Text = "v" + AppConstants.Version,
                Location = new Point(6, 3),
                Size = new Size(52, 22),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = DarkTheme.Mono(8.25F, FontStyle.Bold),
                ForeColor = DarkTheme.AccentOnSurface,
                BackColor = DarkTheme.BgSurface
            };
            _verPill.Controls.Add(_lblVer);
            _headerPanel.Controls.Add(_verPill);

            _btnTheme = DarkTheme.CreateRoundedActionButton(
                DarkTheme.IsLightMode ? "White" : "Dark",
                542, 19, 92, 28, DarkTheme.BgSurface, DarkTheme.Ui(8.5F, FontStyle.Bold));
            _btnTheme.IconName = DarkTheme.IsLightMode ? "sun" : "moon";
            _btnTheme.IconColor = DarkTheme.IsLightMode ? DarkTheme.AccentWarn : DarkTheme.AccentCyan;
            _btnTheme.CornerRadius = 14;
            _btnTheme.ShowBorder = true;
            _btnTheme.Click += (s, e) => ToggleTheme();
            _headerPanel.Controls.Add(_btnTheme);

            // 3. 3-Step indicator strip
            _stepBar = new BufferedPanel
            {
                Dock = DockStyle.Top,
                Height = 40,
                BackColor = DarkTheme.BgCanvas
            };
            _stepBar.Paint += (s, e) => PaintStepStrip(e.Graphics, _stepBar.ClientRectangle);

            // 4. Main Content Area Container
            BufferedPanel contentHost = new BufferedPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16, 4, 16, 16),
                BackColor = DarkTheme.BgCanvas
            };

            _bodyCard = new RoundedCardPanel
            {
                Dock = DockStyle.Fill,
                CornerRadius = 12,
                FillColor = DarkTheme.BgSurface,
                StrokeColor = DarkTheme.BorderSubtle
            };
            contentHost.Controls.Add(_bodyCard);

            if (_isUninstallMode)
            {
                BuildUninstallBody(_bodyCard);
            }
            else
            {
                BuildInstallBody(_bodyCard);
            }

            this.Controls.Add(contentHost);
            this.Controls.Add(_stepBar);
            this.Controls.Add(_headerPanel);
            this.Controls.Add(_topStrip);
        }

        private void BuildInstallBody(RoundedCardPanel card)
        {
            _lblPath = new BufferedLabel
            {
                Text = "Install folder",
                Location = new Point(20, 22),
                Size = new Size(96, 20),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface,
                Font = DarkTheme.Ui(9F, FontStyle.Bold)
            };
            card.Controls.Add(_lblPath);

            _txtInstallDir = new TextBox
            {
                Text = InstallerEngine.DefaultInstallDir,
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            _pathBox = DarkTheme.CreateRoundedInputContainer(_txtInstallDir, 120, 16, 378, 32, 8);
            card.Controls.Add(_pathBox);

            _btnBrowse = DarkTheme.CreateRoundedActionButton(
                "Browse...", 506, 16, 88, 32, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Bold));
            _btnBrowse.CornerRadius = 16;
            _btnBrowse.ShowBorder = true;
            _btnBrowse.Click += (s, e) =>
            {
                using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                {
                    fbd.SelectedPath = _txtInstallDir.Text;
                    if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                    {
                        _txtInstallDir.Text = fbd.SelectedPath;
                    }
                }
            };
            card.Controls.Add(_btnBrowse);

            _chkDesktop = MakeCheck("Create Desktop shortcut", 20, 62, true);
            _chkStartMenu = MakeCheck("Create Start Menu shortcut", 310, 62, true);
            _chkBrowser = MakeCheck("Register Chrome / Edge / Brave extension", 20, 88, true);
            _chkAutostart = MakeCheck("Run Hyperfetch at Windows startup (tray)", 310, 88, false);
            _chkLaunchNow = MakeCheck("Launch Hyperfetch after setup completes", 20, 114, true);

            card.Controls.AddRange(new Control[] { _chkDesktop, _chkStartMenu, _chkBrowser, _chkAutostart, _chkLaunchNow });

            _txtLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextSecondary,
                BorderStyle = BorderStyle.None,
                Font = DarkTheme.Mono(8.5F, FontStyle.Regular),
                Text = "Ready to install Hyperfetch into your user profile (no UAC prompt needed).\r\nClick 'Install Hyperfetch' below to begin."
            };
            DarkTheme.ApplyDarkScrollbars(_txtLog);
            _logBox = DarkTheme.CreateRoundedInputContainer(_txtLog, 20, 148, 574, 186, 10);
            card.Controls.Add(_logBox);

            _btnExtFolder = DarkTheme.CreateRoundedActionButton(
                "Open Extension Folder", 20, 352, 166, 36, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Regular));
            _btnExtFolder.IconName = "folder";
            _btnExtFolder.CornerRadius = 18;
            _btnExtFolder.ShowBorder = true;
            _btnExtFolder.Visible = false;
            _btnExtFolder.Click += (s, e) =>
            {
                string extDir = Path.Combine(_txtInstallDir.Text.Trim(), "extension");
                if (Directory.Exists(extDir))
                {
                    try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + extDir + "\"") { UseShellExecute = true }); } catch { }
                }
            };
            card.Controls.Add(_btnExtFolder);

            _btnCopyChrome = DarkTheme.CreateRoundedActionButton(
                "Copy chrome://extensions", 194, 352, 212, 36, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Regular));
            _btnCopyChrome.IconName = "copy";
            _btnCopyChrome.CornerRadius = 18;
            _btnCopyChrome.ShowBorder = true;
            _btnCopyChrome.Visible = false;
            _btnCopyChrome.Click += (s, e) =>
            {
                try { Clipboard.SetText("chrome://extensions"); } catch { }
                AppendLog("Copied chrome://extensions to clipboard.");
            };
            card.Controls.Add(_btnCopyChrome);

            _btnInstall = DarkTheme.CreateRoundedActionButton(
                "Install Hyperfetch", 316, 352, 170, 36, DarkTheme.AccentPrimary, DarkTheme.Display(9F, FontStyle.Bold));
            _btnInstall.IconName = "cloud-down";
            _btnInstall.CornerRadius = 18;
            _btnInstall.Click += (s, e) => ExecuteInstallUi();
            card.Controls.Add(_btnInstall);

            _btnClose = DarkTheme.CreateRoundedActionButton(
                "Cancel", 494, 352, 100, 36, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Regular));
            _btnClose.CornerRadius = 18;
            _btnClose.ShowBorder = true;
            _btnClose.Click += (s, e) => this.Close();
            card.Controls.Add(_btnClose);
        }

        private void BuildUninstallBody(RoundedCardPanel card)
        {
            _lblUninstallWarn = new BufferedLabel
            {
                Text = "Are you sure you want to uninstall Hyperfetch?\r\n\r\n" +
                       "Install location: " + _uninstallDirHint + "\r\n\r\n" +
                       "This will stop running Hyperfetch processes, remove Desktop and Start Menu shortcuts, " +
                       "unregister browser native messaging hosts, and remove the program directory.",
                Location = new Point(22, 22),
                Size = new Size(568, 114),
                Font = DarkTheme.Ui(9F, FontStyle.Regular),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };
            card.Controls.Add(_lblUninstallWarn);

            _txtLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextSecondary,
                BorderStyle = BorderStyle.None,
                Font = DarkTheme.Mono(8.5F, FontStyle.Regular),
                Text = "Ready to uninstall Hyperfetch from:\r\n" + _uninstallDirHint
            };
            DarkTheme.ApplyDarkScrollbars(_txtLog);
            _logBox = DarkTheme.CreateRoundedInputContainer(_txtLog, 20, 148, 574, 186, 10);
            card.Controls.Add(_logBox);

            _btnInstall = DarkTheme.CreateRoundedActionButton(
                "Uninstall Hyperfetch", 310, 352, 176, 36, DarkTheme.AccentDanger, DarkTheme.Display(9F, FontStyle.Bold));
            _btnInstall.Variant = ButtonVariant.Danger;
            _btnInstall.IconName = "trash";
            _btnInstall.CornerRadius = 18;
            _btnInstall.ShowBorder = true;
            _btnInstall.Click += (s, e) => ExecuteUninstallUi();
            card.Controls.Add(_btnInstall);

            _btnClose = DarkTheme.CreateRoundedActionButton(
                "Cancel", 494, 352, 100, 36, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Regular));
            _btnClose.CornerRadius = 18;
            _btnClose.ShowBorder = true;
            _btnClose.Click += (s, e) => this.Close();
            card.Controls.Add(_btnClose);
        }

        private void PaintStepStrip(Graphics g, Rectangle bounds)
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            using (SolidBrush clr = new SolidBrush(DarkTheme.BgCanvas))
            {
                g.FillRectangle(clr, bounds);
            }

            string[] steps = _isUninstallMode
                ? new string[] { "1. Confirm", "2. Remove", "3. Finish" }
                : new string[] { "1. Configure", "2. Install", "3. Finish" };

            int startX = 18;
            int pillW = 192;
            int gap = 12;
            for (int i = 0; i < steps.Length; i++)
            {
                Rectangle r = new Rectangle(startX + i * (pillW + gap), 6, pillW, 28);
                bool done = i < _stepIndex || (_completed && i == 2);
                bool active = i == _stepIndex && !_completed;
                Color bg = active ? DarkTheme.BgElevated : (done ? DarkTheme.BgSurface : DarkTheme.BgCanvas);
                Color stroke = done ? DarkTheme.AccentSuccess : (active ? DarkTheme.AccentCyan : DarkTheme.BorderSubtle);
                Color doneFg = DarkTheme.IsLightMode ? Color.FromArgb(20, 128, 56) : DarkTheme.AccentSuccess;
                Color fg = done ? doneFg : (active ? DarkTheme.TextPrimary : DarkTheme.TextMuted);

                using (GraphicsPath gp = DarkTheme.CreateRoundRect(r, 14f))
                using (SolidBrush sb = new SolidBrush(bg))
                using (Pen bp = new Pen(stroke, active ? 1.3f : 1f))
                {
                    g.FillPath(sb, gp);
                    g.DrawPath(bp, gp);
                }
                TextRenderer.DrawText(g, steps[i], DarkTheme.Ui(8.5F, active || done ? FontStyle.Bold : FontStyle.Regular),
                    r, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }

        private void ToggleTheme()
        {
            string next = DarkTheme.IsLightMode ? "Dark" : "Light";
            DarkTheme.SetTheme(next);
            if (_btnTheme != null)
            {
                _btnTheme.Text = DarkTheme.IsLightMode ? "White" : "Dark";
                _btnTheme.IconName = DarkTheme.IsLightMode ? "sun" : "moon";
                _btnTheme.IconColor = DarkTheme.IsLightMode ? DarkTheme.AccentWarn : DarkTheme.AccentCyan;
            }
            if (_picLogo != null)
            {
                Image oldImg = _picLogo.Image;
                _picLogo.BackColor = DarkTheme.BgCanvas;
                _picLogo.Image = IconFactory.RenderLogoBitmap(44, DarkTheme.BgCanvas, DarkTheme.AccentCyan);
                if (oldImg != null) oldImg.Dispose();
            }
            DarkTheme.ApplyThemeToControlTree(this);
            if (_btnTheme != null) _btnTheme.BaseColor = DarkTheme.BgSurface;
            if (_verPill != null) _verPill.FillColor = DarkTheme.BgSurface;
            if (_stepBar != null) _stepBar.Invalidate();
            this.Invalidate(true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_picLogo != null && _picLogo.Image != null)
                {
                    _picLogo.Image.Dispose();
                    _picLogo.Image = null;
                }
            }
            base.Dispose(disposing);
        }

        private CheckBox MakeCheck(string text, int x, int y, bool defChecked)
        {
            return new CheckBox
            {
                Text = text,
                Checked = defChecked,
                Location = new Point(x, y),
                Size = new Size(282, 22),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };
        }

        private void AppendLog(string line)
        {
            if (this.IsDisposed || this.Disposing) return;
            if (this.InvokeRequired)
            {
                try
                {
                    if (!this.IsDisposed && !this.Disposing && this.IsHandleCreated)
                    {
                        this.BeginInvoke(new Action<string>(AppendLog), line);
                    }
                }
                catch { }
                return;
            }
            if (_txtLog != null && !_txtLog.IsDisposed)
            {
                _txtLog.AppendText(line + "\r\n");
            }
        }

        private void SafeUiInvoke(Action action)
        {
            if (this.IsDisposed || this.Disposing || !this.IsHandleCreated) return;
            try
            {
                this.BeginInvoke(action);
            }
            catch { }
        }

        private void ExecuteInstallUi()
        {
            if (_completed)
            {
                this.Close();
                return;
            }

            string targetDir = _txtInstallDir.Text.Trim();
            if (string.IsNullOrEmpty(targetDir)) return;

            bool desk = _chkDesktop.Checked;
            bool sm = _chkStartMenu.Checked;
            bool br = _chkBrowser.Checked;
            bool auto = _chkAutostart.Checked;
            bool launchNow = _chkLaunchNow.Checked;

            _stepIndex = 1;
            _stepBar.Invalidate();
            _btnInstall.Enabled = false;
            _btnInstall.Text = "Installing...";
            _btnBrowse.Enabled = false;
            _txtInstallDir.Enabled = false;
            _txtLog.Clear();
            AppendLog("Installing to: " + targetDir);

            Task.Run(() =>
            {
                string errorMsg = null;
                try
                {
                    InstallerEngine.RunInstall(targetDir, desk, sm, br, auto, AppendLog);
                }
                catch (Exception ex)
                {
                    errorMsg = ex.Message;
                }

                SafeUiInvoke(() =>
                {
                    if (this.IsDisposed || this.Disposing) return;
                    if (errorMsg != null)
                    {
                        _stepIndex = 0;
                        _stepBar.Invalidate();
                        AppendLog("[ERROR] " + errorMsg);
                        _btnInstall.Text = "Install Hyperfetch";
                        _btnInstall.Enabled = true;
                        _btnBrowse.Enabled = true;
                        _txtInstallDir.Enabled = true;
                        return;
                    }

                    _completed = true;
                    _stepIndex = 2;
                    _stepBar.Invalidate();
                    _btnInstall.Text = "Finish";
                    _btnInstall.IconName = "check";
                    _btnInstall.Enabled = true;
                    _btnClose.Visible = false;
                    _btnInstall.Location = new Point(444, 352);
                    _btnInstall.Size = new Size(150, 36);
                    if (_btnExtFolder != null) _btnExtFolder.Visible = true;
                    if (_btnCopyChrome != null) _btnCopyChrome.Visible = true;
                    AppendLog("Chrome Tip: open chrome://extensions -> Developer mode -> Load unpacked -> " + Path.Combine(targetDir, "extension"));

                    if (launchNow)
                    {
                        string mainExe = Path.Combine(targetDir, "HyperFetch.exe");
                        if (File.Exists(mainExe))
                        {
                            try
                            {
                                using (Process p = Process.Start(new ProcessStartInfo(mainExe)
                                {
                                    WorkingDirectory = targetDir,
                                    UseShellExecute = true
                                }))
                                {
                                }
                            }
                            catch { }
                        }
                    }
                });
            });
        }

        private void ExecuteUninstallUi()
        {
            if (_completed)
            {
                this.Close();
                return;
            }

            _stepIndex = 1;
            _stepBar.Invalidate();
            _btnInstall.Enabled = false;
            _btnInstall.Text = "Removing...";
            _btnClose.Enabled = false;
            _txtLog.Clear();
            AppendLog("Removing Hyperfetch from: " + _uninstallDirHint);

            Task.Run(() =>
            {
                string errorMsg = null;
                string resolvedDir = InstallerEngine.ResolveRegisteredInstallDir(_uninstallDirHint);
                try
                {
                    InstallerEngine.RunUninstall(resolvedDir, false);
                }
                catch (Exception ex)
                {
                    errorMsg = ex.Message;
                }

                SafeUiInvoke(() =>
                {
                    if (this.IsDisposed || this.Disposing) return;
                    if (errorMsg != null)
                    {
                        AppendLog("[ERROR] " + errorMsg);
                        _btnInstall.Enabled = true;
                        _btnInstall.Text = "Uninstall Hyperfetch";
                        _btnClose.Enabled = true;
                        return;
                    }
                    _completed = true;
                    _pendingSelfDeleteDir = resolvedDir;
                    _stepIndex = 2;
                    _stepBar.Invalidate();
                    AppendLog("[OK] Hyperfetch has been uninstalled.");
                    _btnClose.Visible = false;
                    _btnInstall.Variant = ButtonVariant.Primary;
                    _btnInstall.BaseColor = DarkTheme.AccentPrimary;
                    _btnInstall.Text = "Finish";
                    _btnInstall.IconName = "check";
                    _btnInstall.Enabled = true;
                    _btnInstall.Location = new Point(444, 352);
                    _btnInstall.Size = new Size(150, 36);
                });
            });
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (!string.IsNullOrEmpty(_pendingSelfDeleteDir))
            {
                InstallerEngine.ScheduleDirectorySelfDelete(_pendingSelfDeleteDir);
                _pendingSelfDeleteDir = null;
            }
        }
    }

    static class SetupProgram
    {
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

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
            EnableHighDpi();
            IconFactory.EnsureAppUserModelId();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string selfName = "";
            try { selfName = Path.GetFileNameWithoutExtension(Application.ExecutablePath) ?? ""; } catch { }
            bool launchedAsUninstaller = selfName.IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) >= 0;

            if (args != null && args.Length > 0)
            {
                if (args[0].Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    bool silentUninstall = args.Length > 1 && args[1].Equals("--silent", StringComparison.OrdinalIgnoreCase);
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
                    if (silentUninstall)
                    {
                        try
                        {
                            InstallerEngine.RunUninstall(baseDir);
                            return 0;
                        }
                        catch
                        {
                            return 1;
                        }
                    }
                    Application.Run(new SetupForm(true, baseDir));
                    return 0;
                }

                if (args[0].Equals("--silent", StringComparison.OrdinalIgnoreCase) ||
                    args[0].Equals("/S", StringComparison.OrdinalIgnoreCase))
                {
                    string dir = InstallerEngine.DefaultInstallDir;
                    for (int i = 1; i < args.Length; i++)
                    {
                        if (args[i].StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                        {
                            dir = args[i].Substring(6).Trim('"');
                        }
                    }
                    try
                    {
                        InstallerEngine.RunInstall(dir, true, true, true, false, null);
                        return 0;
                    }
                    catch
                    {
                        return 1;
                    }
                }

                if (args[0].Equals("--capture-preview", StringComparison.OrdinalIgnoreCase) && args.Length >= 2)
                {
                    using (SetupForm sf = new SetupForm())
                    {
                        sf.StartPosition = FormStartPosition.Manual;
                        sf.Location = new Point(-3200, 100);
                        sf.ShowInTaskbar = false;
                        sf.Show();
                        for (int i = 0; i < 8; i++)
                        {
                            Application.DoEvents();
                            System.Threading.Thread.Sleep(30);
                        }
                        using (Bitmap bmp = new Bitmap(sf.Width, sf.Height, PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(bmp))
                            {
                                IntPtr hdc = g.GetHdc();
                                try { PrintWindow(sf.Handle, hdc, 2); }
                                finally { g.ReleaseHdc(hdc); }
                            }
                            bmp.Save(args[1], ImageFormat.Jpeg);
                        }
                        sf.Close();
                    }
                    return 0;
                }
            }

            if (launchedAsUninstaller)
            {
                Application.Run(new SetupForm(true, AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/')));
            }
            else
            {
                Application.Run(new SetupForm());
            }
            return 0;
        }
    }
}
