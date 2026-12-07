using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace HyperFetch
{
    public class AddDownloadDialog : Form
    {
        public CapturePayload ResultPayload { get; private set; }
        public int SelectedConnections { get; private set; }
        public bool StartImmediately { get; private set; }
        public string SelectedSaveDir { get; private set; }
        public bool RequestedBatchDialog { get; private set; }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        public AddDownloadDialog() : this(AppConstants.DefaultConnections, null)
        {
        }

        public AddDownloadDialog(int defaultConnections) : this(defaultConnections, null)
        {
        }

        public AddDownloadDialog(int defaultConnections, string baseDownloadDir)
        {
            SelectedConnections = defaultConnections;
            StartImmediately = true;

            this.Text = "Add download";
            this.Size = new Size(620, 368);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel();
            card.Dock = DockStyle.Fill;
            card.CornerRadius = 12;
            card.FillColor = DarkTheme.BgSurface;
            card.StrokeColor = DarkTheme.BorderSubtle;
            this.Controls.Add(card);

            // Row 1: Full-width URL box + Paste button
            TextBox txtUrl;
            RoundedCardPanel boxUrl = DarkTheme.CreateRoundedTextBox(18, 18, 496, 36, false, out txtUrl);
            txtUrl.HandleCreated += (s, e) =>
            {
                try { SendMessage(txtUrl.Handle, 0x1501, (IntPtr)1, "https://example.com/file.zip"); } catch { }
            };

            RoundedButton btnPaste = new RoundedButton();
            btnPaste.Text = "";
            btnPaste.IconName = "paste";
            btnPaste.Location = new Point(522, 18);
            btnPaste.Size = new Size(40, 36);
            btnPaste.CornerRadius = 8;
            btnPaste.Variant = ButtonVariant.Ghost;
            btnPaste.BaseColor = DarkTheme.BgHeader;

            // Row 2: Destination folder box + Browse button (left) + File type badge (right)
            string defFolder = !string.IsNullOrEmpty(baseDownloadDir)
                ? baseDownloadDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "HyperFetch");

            TextBox txtFolder;
            RoundedCardPanel boxFolder = DarkTheme.CreateRoundedTextBox(18, 66, 344, 36, false, out txtFolder);
            txtFolder.Text = defFolder;

            RoundedButton btnBrowse = DarkTheme.CreateRoundedActionButton("...", 368, 66, 42, 36, DarkTheme.BgHeader, DarkTheme.Ui(9F, FontStyle.Bold));
            btnBrowse.CornerRadius = 8;
            btnBrowse.ShowBorder = true;

            BufferedLabel lblTypeBadge = new BufferedLabel();
            lblTypeBadge.Location = new Point(426, 68);
            lblTypeBadge.Size = new Size(136, 20);
            lblTypeBadge.TextAlign = ContentAlignment.MiddleCenter;
            lblTypeBadge.Font = DarkTheme.Ui(9F, FontStyle.Bold);
            lblTypeBadge.ForeColor = DarkTheme.TextSecondary;
            lblTypeBadge.BackColor = DarkTheme.BgSurface;
            lblTypeBadge.Text = "Apps  ·  " + defaultConnections + " parts";

            BufferedLabel lblReadyTick = new BufferedLabel();
            lblReadyTick.Location = new Point(426, 88);
            lblReadyTick.Size = new Size(136, 16);
            lblReadyTick.TextAlign = ContentAlignment.MiddleCenter;
            lblReadyTick.Font = DarkTheme.Ui(8F, FontStyle.Bold);
            lblReadyTick.ForeColor = DarkTheme.AccentSuccess;
            lblReadyTick.BackColor = DarkTheme.BgSurface;
            lblReadyTick.Text = "✓ Ready";

            // Row 3: File name box (left) + Refresh & Connections buttons (right)
            TextBox txtName;
            RoundedCardPanel boxName = DarkTheme.CreateRoundedTextBox(18, 114, 392, 36, false, out txtName);
            txtName.HandleCreated += (s, e) =>
            {
                try { SendMessage(txtName.Handle, 0x1501, (IntPtr)1, "File name (auto-detected from URL)"); } catch { }
            };

            RoundedButton btnRefreshName = new RoundedButton();
            btnRefreshName.Text = "";
            btnRefreshName.IconName = "refresh";
            btnRefreshName.Location = new Point(426, 114);
            btnRefreshName.Size = new Size(42, 36);
            btnRefreshName.CornerRadius = 10;
            btnRefreshName.Variant = ButtonVariant.Ghost;
            btnRefreshName.BaseColor = DarkTheme.BgHeader;

            NumericUpDown numConn = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 32,
                Value = Math.Max(1, Math.Min(32, defaultConnections)),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxConn = DarkTheme.CreateRoundedInputContainer(numConn, 476, 114, 86, 36, 10);

            // Row 4: Optional Referer input
            Label lRef = DarkTheme.CreateKeyLabel("Referer (optional)", 18, 166, 124);
            TextBox txtRef;
            RoundedCardPanel boxRef = DarkTheme.CreateRoundedTextBox(148, 160, 414, 32, false, out txtRef);

            // Row 5: Optional Expected Hash input
            Label lHash = DarkTheme.CreateKeyLabel("Expected hash", 18, 208, 124);
            TextBox txtHash;
            RoundedCardPanel boxHash = DarkTheme.CreateRoundedTextBox(148, 202, 414, 32, false, out txtHash);
            txtHash.HandleCreated += (s, e) =>
            {
                try { SendMessage(txtHash.Handle, 0x1501, (IntPtr)1, "sha256:... or md5:... (optional)"); } catch { }
            };

            btnBrowse.Click += (s, e) =>
            {
                try
                {
                    using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                    {
                        fbd.SelectedPath = Directory.Exists(txtFolder.Text) ? txtFolder.Text : defFolder;
                        if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                            txtFolder.Text = fbd.SelectedPath;
                    }
                }
                catch { }
            };

            Action syncFromUrl = () =>
            {
                string u = (txtUrl.Text ?? "").Trim();
                if (!string.IsNullOrEmpty(u))
                {
                    Uri parsedUri;
                    if (Uri.TryCreate(u, UriKind.Absolute, out parsedUri))
                    {
                        string extracted = DownloadRunner.ExtractFileNameFromUri(parsedUri);
                        if (!string.IsNullOrEmpty(extracted) && string.IsNullOrWhiteSpace(txtName.Text))
                        {
                            txtName.Text = extracted;
                        }
                    }
                }
                string fn = !string.IsNullOrWhiteSpace(txtName.Text) ? txtName.Text.Trim() : u;
                string cat = FormatUtils.GetCategory(fn);
                string dispCat = cat == "Programs" ? "Apps" : (cat == "Documents" ? "Document" : cat);
                lblTypeBadge.Text = dispCat + "  ·  " + (int)numConn.Value + " parts";
            };

            txtUrl.TextChanged += (s, e) => syncFromUrl();
            txtName.TextChanged += (s, e) => syncFromUrl();
            numConn.ValueChanged += (s, e) => syncFromUrl();

            btnRefreshName.Click += (s, e) =>
            {
                txtName.Text = "";
                syncFromUrl();
            };

            btnPaste.Click += (s, e) =>
            {
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        txtUrl.Text = Clipboard.GetText().Trim();
                        syncFromUrl();
                    }
                }
                catch { }
            };

            try
            {
                if (Clipboard.ContainsText())
                {
                    string clip = Clipboard.GetText().Trim();
                    if (clip.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        clip.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        txtUrl.Text = clip;
                        syncFromUrl();
                    }
                }
            }
            catch { }

            // Bottom Row: "Add", "Download", "Batch...", and "Cancel"
            Font btnFont = DarkTheme.Ui(9.25F, FontStyle.Regular);
            Font btnBold = DarkTheme.Display(9.25F, FontStyle.Bold);

            RoundedButton btnAdd = DarkTheme.CreateRoundedActionButton("Add", 18, 252, 92, 38, DarkTheme.BgElevated, btnFont);
            btnAdd.CornerRadius = 19;
            btnAdd.ShowBorder = true;
            RoundedButton btnStart = DarkTheme.CreateRoundedActionButton("Download", 118, 252, 146, 38, DarkTheme.AccentPrimary, btnBold);
            btnStart.CornerRadius = 19;
            btnStart.IconName = "cloud-down";
            RoundedButton btnBatch = DarkTheme.CreateRoundedActionButton("Batch...", 272, 252, 108, 38, DarkTheme.BgElevated, btnFont);
            btnBatch.CornerRadius = 19;
            btnBatch.ShowBorder = true;
            RoundedButton btnCancel = DarkTheme.CreateRoundedActionButton("Cancel", 452, 252, 110, 38, DarkTheme.BgElevated, btnFont);
            btnCancel.CornerRadius = 19;
            btnCancel.ShowBorder = true;

            Action<bool> submit = startNow =>
            {
                string u = txtUrl.Text.Trim();
                if (string.IsNullOrEmpty(u)) return;
                SelectedConnections = (int)numConn.Value;
                StartImmediately = startNow;
                string chosenFolder = txtFolder.Text.Trim();
                SelectedSaveDir = !string.IsNullOrEmpty(chosenFolder) && !string.Equals(chosenFolder, defFolder, StringComparison.OrdinalIgnoreCase)
                    ? chosenFolder
                    : null;
                ResultPayload = new CapturePayload
                {
                    url = u,
                    fileName = txtName.Text.Trim(),
                    referer = txtRef.Text.Trim(),
                    hash = txtHash.Text.Trim()
                };
                this.DialogResult = DialogResult.OK;
                this.Hide();
                this.Close();
            };

            btnAdd.Click += (s, e) => submit(false);
            btnStart.Click += (s, e) => submit(true);
            btnBatch.Click += (s, e) =>
            {
                RequestedBatchDialog = true;
                this.DialogResult = DialogResult.Retry;
                this.Hide();
                this.Close();
            };
            btnCancel.Click += (s, e) =>
            {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };

            card.Controls.AddRange(new Control[]
            {
                boxUrl, btnPaste,
                boxFolder, btnBrowse, lblTypeBadge, lblReadyTick,
                boxName, btnRefreshName, boxConn,
                lRef, boxRef,
                lHash, boxHash,
                btnAdd, btnStart, btnBatch, btnCancel
            });
        }
    }

    public class OptionsDialog : Form
    {
        public int NewSpeedLimitKbps { get; private set; }
        public string NewThemeMode { get; private set; }

        private readonly BufferedPanel[] _pages = new BufferedPanel[5];
        private readonly RoundedButton[] _tabButtons = new RoundedButton[5];
        private int _activeTab = 0;

        public void SelectTab(int index)
        {
            if (index < 0 || index >= _pages.Length) return;
            _activeTab = index;
            for (int i = 0; i < _pages.Length; i++)
            {
                if (_pages[i] != null) _pages[i].Visible = (i == index);
                if (_tabButtons[i] != null)
                {
                    bool active = (i == index);
                    _tabButtons[i].BaseColor = active ? DarkTheme.BgSelected : DarkTheme.BgHeader;
                    _tabButtons[i].ForeColor = active ? DarkTheme.TextPrimary : DarkTheme.TextSecondary;
                    _tabButtons[i].BorderColor = active ? DarkTheme.AccentPrimary : DarkTheme.BorderSubtle;
                    _tabButtons[i].Invalidate();
                }
            }
        }

        public OptionsDialog(AppConfig config)
        {
            NewSpeedLimitKbps = config.SpeedLimitKbps;
            NewThemeMode = config.ThemeMode;
            if (config.HostRules == null) config.HostRules = new System.Collections.Generic.List<HostRule>();
            if (config.CategoryFolders == null) config.CategoryFolders = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            this.Text = "Settings - Hyperfetch";
            this.Size = new Size(680, 560);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel();
            card.Dock = DockStyle.Fill;
            card.CornerRadius = 12;
            card.FillColor = DarkTheme.BgSurface;
            card.StrokeColor = DarkTheme.BorderSubtle;
            this.Controls.Add(card);

            string[] tabTitles = new string[]
            {
                "General",
                "Network & Proxy",
                "Queue & Schedule",
                "Browser & Filters",
                "Automation"
            };
            Font tabFont = DarkTheme.Ui(8.75F, FontStyle.Bold);
            for (int i = 0; i < tabTitles.Length; i++)
            {
                int idx = i;
                RoundedButton tb = DarkTheme.CreateRoundedActionButton(tabTitles[i], 14, 18 + (i * 42), 152, 34, DarkTheme.BgHeader, tabFont);
                tb.CornerRadius = 8;
                tb.ShowBorder = true;
                tb.Click += (s, e) => SelectTab(idx);
                _tabButtons[i] = tb;
                card.Controls.Add(tb);

                BufferedPanel page = new BufferedPanel();
                page.Location = new Point(178, 14);
                page.Size = new Size(446, 424);
                page.BackColor = DarkTheme.BgSurface;
                page.Visible = (i == 0);
                _pages[i] = page;
                card.Controls.Add(page);
            }

            // ---- TAB 0: General ----
            BufferedPanel pGen = _pages[0];
            Label l1 = DarkTheme.CreateKeyLabel("Download folder", 6, 12, 128);
            TextBox txtDir;
            RoundedCardPanel boxDir = DarkTheme.CreateRoundedTextBox(140, 6, 258, 32, false, out txtDir);
            txtDir.Text = config.BaseDownloadDir;
            RoundedButton btnDirBrowse = DarkTheme.CreateRoundedActionButton("...", 404, 6, 36, 32, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Bold));
            btnDirBrowse.CornerRadius = 8;
            btnDirBrowse.ShowBorder = true;
            btnDirBrowse.Click += (s, e) =>
            {
                try
                {
                    using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                    {
                        fbd.SelectedPath = Directory.Exists(txtDir.Text) ? txtDir.Text : config.BaseDownloadDir;
                        if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                            txtDir.Text = fbd.SelectedPath;
                    }
                }
                catch { }
            };

            Label l2 = DarkTheme.CreateKeyLabel("Connections", 6, 56, 128);
            NumericUpDown numConn = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 32,
                Value = Math.Max(1, Math.Min(32, config.DefaultConnections)),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxConn = DarkTheme.CreateRoundedInputContainer(numConn, 140, 50, 96, 32, 8);

            Label lSpeed = DarkTheme.CreateKeyLabel("Speed limiter", 6, 100, 128);
            NumericUpDown numSpeed = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 1000000,
                Increment = 256,
                Value = Math.Max(0, Math.Min(1000000, config.SpeedLimitKbps)),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxSpeed = DarkTheme.CreateRoundedInputContainer(numSpeed, 140, 94, 118, 32, 8);
            Label lSpeedHint = new BufferedLabel
            {
                Text = "KB/s (0 = Unlimited)",
                Location = new Point(268, 100),
                Size = new Size(168, 20),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            Label lTheme = DarkTheme.CreateKeyLabel("Appearance", 6, 144, 128);
            RadioButton rbDark = new RadioButton
            {
                Text = "Dark theme",
                Checked = !DarkTheme.IsLightMode,
                Location = new Point(140, 142),
                Size = new Size(120, 24),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };
            RadioButton rbLight = new RadioButton
            {
                Text = "Light theme",
                Checked = DarkTheme.IsLightMode,
                Location = new Point(268, 142),
                Size = new Size(130, 24),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            CheckBox chkPartFile = new CheckBox
            {
                Text = "Use .hfpart temporary file until verified complete",
                Checked = config.UseTempPartFile,
                Location = new Point(140, 180),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            CheckBox chkClipboard = new CheckBox
            {
                Text = "Monitor clipboard for downloadable HTTP/HTTPS URLs",
                Checked = config.ClipboardMonitorEnabled,
                Location = new Point(140, 210),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            Label lRepo = DarkTheme.CreateKeyLabel("Update repo", 6, 254, 128);
            TextBox txtRepo;
            RoundedCardPanel boxRepo = DarkTheme.CreateRoundedTextBox(140, 248, 182, 32, false, out txtRepo);
            txtRepo.Text = config.UpdateRepo ?? "";

            RoundedButton btnCheckUpdate = DarkTheme.CreateRoundedActionButton("Check Update", 328, 248, 112, 32, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Bold));
            btnCheckUpdate.CornerRadius = 8;
            btnCheckUpdate.ShowBorder = true;

            BufferedLabel lblUpdateStatus = new BufferedLabel
            {
                Text = "Current version: v" + AppConstants.Version,
                Location = new Point(140, 288),
                Size = new Size(300, 20),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            btnCheckUpdate.Click += (s, e) =>
            {
                string repo = txtRepo.Text.Trim();
                lblUpdateStatus.Text = "Checking GitHub releases...";
                btnCheckUpdate.Enabled = false;
                System.Threading.Tasks.Task.Run(() =>
                {
                    UpdateCheckResult ures = AppUpdater.CheckLatestRelease(repo, AppConstants.Version, config);
                    if (!this.IsDisposed && this.IsHandleCreated)
                    {
                        try
                        {
                            this.BeginInvoke((Action)delegate
                            {
                                if (this.IsDisposed) return;
                                btnCheckUpdate.Enabled = true;
                                if (!string.IsNullOrEmpty(ures.Error))
                                {
                                    lblUpdateStatus.ForeColor = DarkTheme.AccentWarn;
                                    lblUpdateStatus.Text = ures.Error;
                                }
                                else if (ures.UpdateAvailable)
                                {
                                    lblUpdateStatus.ForeColor = DarkTheme.AccentSuccess;
                                    lblUpdateStatus.Text = "Update v" + ures.LatestVersion + " available!";
                                }
                                else
                                {
                                    lblUpdateStatus.ForeColor = DarkTheme.AccentSuccess;
                                    lblUpdateStatus.Text = "Up to date (latest v" + ures.LatestVersion + ").";
                                }
                            });
                        }
                        catch { }
                    }
                });
            };

            pGen.Controls.AddRange(new Control[]
            {
                l1, boxDir, btnDirBrowse,
                l2, boxConn,
                lSpeed, boxSpeed, lSpeedHint,
                lTheme, rbDark, rbLight,
                chkPartFile, chkClipboard,
                lRepo, boxRepo, btnCheckUpdate, lblUpdateStatus
            });

            // ---- TAB 1: Network & Proxy ----
            BufferedPanel pNet = _pages[1];
            Label lProxy = DarkTheme.CreateKeyLabel("Proxy URL", 6, 12, 128);
            TextBox txtProxy;
            RoundedCardPanel boxProxy = DarkTheme.CreateRoundedTextBox(140, 6, 300, 32, false, out txtProxy);
            txtProxy.Text = config.ProxyUrl ?? "";
            Label lProxyHint = new BufferedLabel
            {
                Text = "Supports http:// and socks5://user:pass@host:port",
                Location = new Point(140, 44),
                Size = new Size(300, 18),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            Label lProxyScope = DarkTheme.CreateKeyLabel("Proxy scope", 6, 74, 128);
            RadioButton rbProxyApi = new RadioButton
            {
                Text = "Gofile API only",
                Checked = !config.ProxyForAllRequests,
                Location = new Point(140, 72),
                Size = new Size(134, 24),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };
            RadioButton rbProxyAll = new RadioButton
            {
                Text = "All HTTP requests",
                Checked = config.ProxyForAllRequests,
                Location = new Point(282, 72),
                Size = new Size(158, 24),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            CheckBox chkSysProxy = new CheckBox
            {
                Text = "Use Windows system proxy when no custom proxy applies",
                Checked = config.UseSystemProxy,
                Location = new Point(140, 108),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            Label lGofileToken = DarkTheme.CreateKeyLabel("Gofile token", 6, 152, 128);
            TextBox txtGofileToken;
            RoundedCardPanel boxGofileToken = DarkTheme.CreateRoundedTextBox(140, 146, 300, 32, false, out txtGofileToken);
            txtGofileToken.Text = config.GofileToken ?? "";

            Label lGofileSalt = DarkTheme.CreateKeyLabel("Gofile wt salt", 6, 196, 128);
            TextBox txtGofileSalt;
            RoundedCardPanel boxGofileSalt = DarkTheme.CreateRoundedTextBox(140, 190, 300, 32, false, out txtGofileSalt);
            txtGofileSalt.Text = string.IsNullOrWhiteSpace(config.GofileWtSalt) ? Gofile.DefaultWtSalt : config.GofileWtSalt;

            Label lRules = DarkTheme.CreateKeyLabel("Per-host rules", 6, 244, 128);
            BufferedLabel lblRuleCount = new BufferedLabel
            {
                Text = config.HostRules.Count + " rule(s) configured",
                Location = new Point(140, 244),
                Size = new Size(156, 20),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };
            RoundedButton btnHostRules = DarkTheme.CreateRoundedActionButton("Manage Rules...", 302, 238, 138, 32, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Bold));
            btnHostRules.CornerRadius = 8;
            btnHostRules.ShowBorder = true;
            System.Collections.Generic.List<HostRule> editedRules = new System.Collections.Generic.List<HostRule>(config.HostRules);
            btnHostRules.Click += (s, e) =>
            {
                using (HostRulesDialog hd = new HostRulesDialog(editedRules))
                {
                    if (hd.ShowDialog(this) == DialogResult.OK)
                    {
                        editedRules = hd.Rules;
                        lblRuleCount.Text = editedRules.Count + " rule(s) configured";
                    }
                }
            };

            pNet.Controls.AddRange(new Control[]
            {
                lProxy, boxProxy, lProxyHint,
                lProxyScope, rbProxyApi, rbProxyAll,
                chkSysProxy,
                lGofileToken, boxGofileToken,
                lGofileSalt, boxGofileSalt,
                lRules, lblRuleCount, btnHostRules
            });

            // ---- TAB 2: Queue & Schedule ----
            BufferedPanel pQueue = _pages[2];
            Label lConc = DarkTheme.CreateKeyLabel("Max concurrent", 6, 12, 128);
            NumericUpDown numConc = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 16,
                Value = Math.Max(1, Math.Min(16, config.MaxConcurrentDownloads <= 0 ? 3 : config.MaxConcurrentDownloads)),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxConc = DarkTheme.CreateRoundedInputContainer(numConc, 140, 6, 96, 32, 8);
            Label lConcHint = new BufferedLabel
            {
                Text = "simultaneous active downloads",
                Location = new Point(246, 12),
                Size = new Size(194, 20),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            CheckBox chkAutoStart = new CheckBox
            {
                Text = "Auto-start new downloads immediately when captured",
                Checked = config.AutoStartDownload,
                Location = new Point(140, 52),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            CheckBox chkSched = new CheckBox
            {
                Text = "Enable scheduled download window",
                Checked = config.SchedulerEnabled,
                Location = new Point(140, 92),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            Label lStartH = DarkTheme.CreateKeyLabel("Start hour (0-23)", 6, 134, 128);
            NumericUpDown numStartH = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 23,
                Value = Math.Max(0, Math.Min(23, config.ScheduleStartHour)),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxStartH = DarkTheme.CreateRoundedInputContainer(numStartH, 140, 128, 96, 32, 8);

            Label lEndH = DarkTheme.CreateKeyLabel("End hour (0-23)", 6, 178, 128);
            NumericUpDown numEndH = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 23,
                Value = Math.Max(0, Math.Min(23, config.ScheduleEndHour)),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxEndH = DarkTheme.CreateRoundedInputContainer(numEndH, 140, 172, 96, 32, 8);

            Label lSchedCap = DarkTheme.CreateKeyLabel("Window limit", 6, 222, 128);
            NumericUpDown numSchedCap = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 1000000,
                Increment = 256,
                Value = Math.Max(0, Math.Min(1000000, config.ScheduleSpeedLimitKbps)),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxSchedCap = DarkTheme.CreateRoundedInputContainer(numSchedCap, 140, 216, 118, 32, 8);
            Label lSchedHint = new BufferedLabel
            {
                Text = "KB/s during active window (0 = default)",
                Location = new Point(266, 222),
                Size = new Size(176, 20),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            pQueue.Controls.AddRange(new Control[]
            {
                lConc, boxConc, lConcHint,
                chkAutoStart,
                chkSched,
                lStartH, boxStartH,
                lEndH, boxEndH,
                lSchedCap, boxSchedCap, lSchedHint
            });

            // ---- TAB 3: Browser & Filters ----
            BufferedPanel pBrowser = _pages[3];
            Label l3 = DarkTheme.CreateKeyLabel("Captured types", 6, 12, 128);
            TextBox txtExts;
            RoundedCardPanel boxExts = DarkTheme.CreateRoundedTextBox(140, 6, 300, 74, true, out txtExts);
            txtExts.Text = config.CapturedExtensions;

            Label lExcluded = DarkTheme.CreateKeyLabel("Excluded sites", 6, 94, 128);
            TextBox txtExcluded;
            RoundedCardPanel boxExcluded = DarkTheme.CreateRoundedTextBox(140, 88, 300, 74, true, out txtExcluded);
            txtExcluded.Text = config.ExcludedHosts ?? "";

            CheckBox chkPopup = new CheckBox
            {
                Text = "Open download progress window when capture starts",
                Checked = config.ShowProgressDialogOnCapture,
                Location = new Point(140, 178),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            CheckBox chkComplete = new CheckBox
            {
                Text = "Show completed download popup when finished",
                Checked = config.ShowCompletionPopup,
                Location = new Point(140, 208),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            CheckBox chkAskCapture = new CheckBox
            {
                Text = "Confirm before starting browser download captures",
                Checked = config.AskBeforeCapture,
                Location = new Point(140, 238),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            pBrowser.Controls.AddRange(new Control[]
            {
                l3, boxExts,
                lExcluded, boxExcluded,
                chkPopup, chkComplete, chkAskCapture
            });

            // ---- TAB 4: Automation ----
            BufferedPanel pAuto = _pages[4];
            CheckBox chkAutoExtract = new CheckBox
            {
                Text = "Auto-extract .zip / .7z / .rar archives on completion",
                Checked = config.AutoExtractArchives,
                Location = new Point(140, 10),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            CheckBox chkDefender = new CheckBox
            {
                Text = "Scan completed downloads with Windows Defender",
                Checked = config.DefenderScanOnComplete,
                Location = new Point(140, 40),
                Size = new Size(300, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            Label lPower = DarkTheme.CreateKeyLabel("When queue ends", 6, 84, 128);
            ComboBox cmbPower = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(140, 80),
                Size = new Size(200, 26),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary
            };
            cmbPower.Items.AddRange(new object[] { "None", "Lock", "Sleep", "Hibernate", "Shutdown" });
            int pIdx = cmbPower.FindStringExact(string.IsNullOrEmpty(config.PostQueueAction) ? "None" : config.PostQueueAction);
            cmbPower.SelectedIndex = pIdx >= 0 ? pIdx : 0;

            Label lCatFld = DarkTheme.CreateKeyLabel("Category folder", 6, 130, 128);
            ComboBox cmbCat = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(140, 126),
                Size = new Size(150, 26),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary
            };
            cmbCat.Items.AddRange(new object[] { "Programs", "Compressed", "Video", "Music", "Documents", "General" });
            cmbCat.SelectedIndex = 0;

            System.Collections.Generic.Dictionary<string, string> editedCatFolders =
                new System.Collections.Generic.Dictionary<string, string>(config.CategoryFolders, StringComparer.OrdinalIgnoreCase);

            TextBox txtCatFolder;
            RoundedCardPanel boxCatFolder = DarkTheme.CreateRoundedTextBox(140, 164, 258, 32, false, out txtCatFolder);
            RoundedButton btnCatBrowse = DarkTheme.CreateRoundedActionButton("...", 404, 164, 36, 32, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Bold));
            btnCatBrowse.CornerRadius = 8;
            btnCatBrowse.ShowBorder = true;

            Action loadSelectedCatFolder = () =>
            {
                string key = cmbCat.SelectedItem != null ? cmbCat.SelectedItem.ToString() : "Programs";
                string val;
                txtCatFolder.Text = editedCatFolders.TryGetValue(key, out val) ? val : "";
            };
            loadSelectedCatFolder();
            cmbCat.SelectedIndexChanged += (s, e) => loadSelectedCatFolder();
            txtCatFolder.TextChanged += (s, e) =>
            {
                string key = cmbCat.SelectedItem != null ? cmbCat.SelectedItem.ToString() : "Programs";
                string v = txtCatFolder.Text.Trim();
                if (string.IsNullOrEmpty(v)) editedCatFolders.Remove(key);
                else editedCatFolders[key] = v;
            };
            btnCatBrowse.Click += (s, e) =>
            {
                try
                {
                    using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                    {
                        if (Directory.Exists(txtCatFolder.Text)) fbd.SelectedPath = txtCatFolder.Text;
                        if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                            txtCatFolder.Text = fbd.SelectedPath;
                    }
                }
                catch { }
            };

            Label lCatHint = new BufferedLabel
            {
                Text = "Leave blank to use default <Download folder>\\<Category>",
                Location = new Point(140, 202),
                Size = new Size(300, 18),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            pAuto.Controls.AddRange(new Control[]
            {
                chkAutoExtract, chkDefender,
                lPower, cmbPower,
                lCatFld, cmbCat, boxCatFolder, btnCatBrowse, lCatHint
            });

            Font btnFont = DarkTheme.Display(9F, FontStyle.Bold);
            RoundedButton btnSave = DarkTheme.CreateRoundedActionButton("Save", 398, 452, 112, 36, DarkTheme.AccentPrimary, btnFont);
            RoundedButton btnCancel = DarkTheme.CreateRoundedActionButton("Cancel", 518, 452, 106, 36, DarkTheme.BgElevated, btnFont);
            btnSave.CornerRadius = 18;
            btnCancel.CornerRadius = 18;
            btnCancel.ShowBorder = true;

            btnCancel.Click += (s, e) =>
            {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };
            btnSave.Click += (s, e) =>
            {
                config.BaseDownloadDir = txtDir.Text.Trim();
                config.DefaultConnections = (int)numConn.Value;
                config.UseTempPartFile = chkPartFile.Checked;
                config.ClipboardMonitorEnabled = chkClipboard.Checked;
                config.UpdateRepo = txtRepo.Text.Trim();

                config.ProxyUrl = txtProxy.Text.Trim();
                config.ProxyForAllRequests = rbProxyAll.Checked;
                config.UseSystemProxy = chkSysProxy.Checked;
                config.GofileToken = txtGofileToken.Text.Trim();
                string salt = txtGofileSalt.Text.Trim();
                config.GofileWtSalt = string.IsNullOrWhiteSpace(salt) ? Gofile.DefaultWtSalt : salt;
                config.HostRules = editedRules;

                config.MaxConcurrentDownloads = (int)numConc.Value;
                config.AutoStartDownload = chkAutoStart.Checked;
                config.SchedulerEnabled = chkSched.Checked;
                config.ScheduleStartHour = (int)numStartH.Value;
                config.ScheduleEndHour = (int)numEndH.Value;
                config.ScheduleSpeedLimitKbps = (int)numSchedCap.Value;

                config.CapturedExtensions = txtExts.Text.Trim();
                config.ExcludedHosts = txtExcluded.Text.Trim();
                config.ShowProgressDialogOnCapture = chkPopup.Checked;
                config.ShowCompletionPopup = chkComplete.Checked;
                config.AskBeforeCapture = chkAskCapture.Checked;

                config.AutoExtractArchives = chkAutoExtract.Checked;
                config.DefenderScanOnComplete = chkDefender.Checked;
                config.PostQueueAction = cmbPower.SelectedItem != null ? cmbPower.SelectedItem.ToString() : "None";
                config.CategoryFolders = editedCatFolders;

                NewSpeedLimitKbps = (int)numSpeed.Value;
                NewThemeMode = rbLight.Checked ? "Light" : "Dark";
                this.DialogResult = DialogResult.OK;
                this.Hide();
                this.Close();
            };

            card.Controls.AddRange(new Control[] { btnSave, btnCancel });
            SelectTab(0);
        }
    }

    public class CustomSpeedDialog : Form
    {
        public int SelectedSpeedLimitKbps { get; private set; }

        public CustomSpeedDialog(int currentKbps)
        {
            SelectedSpeedLimitKbps = currentKbps;

            this.Text = "Custom Speed Limit - Hyperfetch";
            this.Size = new Size(446, 266);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel();
            card.Dock = DockStyle.Fill;
            card.CornerRadius = 12;
            card.FillColor = DarkTheme.BgSurface;
            card.StrokeColor = DarkTheme.BorderSubtle;
            this.Controls.Add(card);

            BufferedLabel lblTitle = new BufferedLabel
            {
                Text = "Custom Speed Limit",
                Location = new Point(20, 18),
                Size = new Size(370, 22),
                Font = DarkTheme.Display(11F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            BufferedLabel lblSub = new BufferedLabel
            {
                Text = "Set a custom global cap across active connections.",
                Location = new Point(20, 42),
                Size = new Size(376, 18),
                Font = DarkTheme.Ui(8.5F, FontStyle.Regular),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            bool startMb = currentKbps >= 1024 && (currentKbps % 1024 == 0);
            TextBox txtVal;
            RoundedCardPanel boxVal = DarkTheme.CreateRoundedTextBox(20, 74, 214, 36, false, out txtVal);
            if (currentKbps <= 0)
                txtVal.Text = "0";
            else if (startMb)
                txtVal.Text = (currentKbps / 1024).ToString(System.Globalization.CultureInfo.InvariantCulture);
            else
                txtVal.Text = currentKbps.ToString(System.Globalization.CultureInfo.InvariantCulture);

            RadioButton rbKb = new RadioButton
            {
                Text = "KB/s",
                Checked = !startMb,
                Location = new Point(246, 80),
                Size = new Size(68, 24),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface,
                Font = DarkTheme.Ui(9F, FontStyle.Bold)
            };

            RadioButton rbMb = new RadioButton
            {
                Text = "MB/s",
                Checked = startMb,
                Location = new Point(320, 80),
                Size = new Size(72, 24),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface,
                Font = DarkTheme.Ui(9F, FontStyle.Bold)
            };

            BufferedLabel lblHint = new BufferedLabel
            {
                Text = "0 = Unlimited  ·  1 MB/s = 1024 KB/s  ·  Max 1,000,000 KB/s",
                Location = new Point(20, 118),
                Size = new Size(382, 18),
                Font = DarkTheme.Ui(8.25F, FontStyle.Regular),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            BufferedLabel lblErr = new BufferedLabel
            {
                Text = "",
                Location = new Point(20, 138),
                Size = new Size(382, 18),
                Font = DarkTheme.Ui(8.25F, FontStyle.Bold),
                ForeColor = DarkTheme.AccentDanger,
                BackColor = DarkTheme.BgSurface
            };

            Font btnFont = DarkTheme.Ui(9F, FontStyle.Regular);
            Font btnBold = DarkTheme.Display(9F, FontStyle.Bold);

            RoundedButton btnUnlimited = DarkTheme.CreateRoundedActionButton("Unlimited", 20, 166, 108, 36, DarkTheme.BgElevated, btnFont);
            btnUnlimited.CornerRadius = 18;
            btnUnlimited.ShowBorder = true;

            RoundedButton btnApply = DarkTheme.CreateRoundedActionButton("Apply", 184, 166, 104, 36, DarkTheme.AccentPrimary, btnBold);
            btnApply.CornerRadius = 18;

            RoundedButton btnCancel = DarkTheme.CreateRoundedActionButton("Cancel", 298, 166, 104, 36, DarkTheme.BgElevated, btnFont);
            btnCancel.CornerRadius = 18;
            btnCancel.ShowBorder = true;

            btnUnlimited.Click += (s, e) =>
            {
                SelectedSpeedLimitKbps = 0;
                this.DialogResult = DialogResult.OK;
                this.Hide();
                this.Close();
            };

            btnApply.Click += (s, e) =>
            {
                int kbps = ProbeDisplay.ParseSpeedLimitKbps(txtVal.Text, rbMb.Checked);
                if (kbps < 0)
                {
                    lblErr.Text = "Enter a valid non-negative number (e.g. 512 or 2.5).";
                    return;
                }
                SelectedSpeedLimitKbps = kbps;
                this.DialogResult = DialogResult.OK;
                this.Hide();
                this.Close();
            };

            btnCancel.Click += (s, e) =>
            {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };

            this.AcceptButton = btnApply;
            this.CancelButton = btnCancel;

            card.Controls.AddRange(new Control[]
            {
                lblTitle, lblSub,
                boxVal, rbKb, rbMb,
                lblHint, lblErr,
                btnUnlimited, btnApply, btnCancel
            });
        }
    }

    public class ExtensionGuideDialog : Form
    {
        private PictureBox _picLogo;

        public static string ResolveExtensionFolder()
        {
            string[] candidates = new string[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? "", "extension"),
                Path.Combine(Path.GetDirectoryName(Application.ExecutablePath) ?? "", "extension"),
                Path.Combine(Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory ?? ".") != null ? Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory).FullName : ".", "extension"),
                Path.Combine(StorageManager.BaseAppDir, "extension")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    if (!string.IsNullOrEmpty(candidates[i]) && File.Exists(Path.Combine(candidates[i], "manifest.json")))
                        return Path.GetFullPath(candidates[i]);
                }
                catch { }
            }
            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    if (!string.IsNullOrEmpty(candidates[i]) && Directory.Exists(candidates[i]))
                        return Path.GetFullPath(candidates[i]);
                }
                catch { }
            }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? StorageManager.BaseAppDir, "extension");
        }

        public ExtensionGuideDialog(Func<string> onRegisterHost)
        {
            this.Text = "Install Google Chrome Extension - Hyperfetch";
            this.Size = new Size(640, 520);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            string extDir = ResolveExtensionFolder();
            bool hasManifest = false;
            try { hasManifest = File.Exists(Path.Combine(extDir, "manifest.json")); } catch { }

            RoundedCardPanel card = new RoundedCardPanel();
            card.Dock = DockStyle.Fill;
            card.CornerRadius = 12;
            card.FillColor = DarkTheme.BgSurface;
            card.StrokeColor = DarkTheme.BorderSubtle;
            this.Controls.Add(card);

            PictureBox picLogo = new PictureBox
            {
                Location = new Point(20, 18),
                Size = new Size(34, 34),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = DarkTheme.BgSurface,
                Image = IconFactory.RenderLogoBitmap(34, DarkTheme.BgSurface, DarkTheme.AccentCyan)
            };
            _picLogo = picLogo;

            BufferedLabel lblTitle = new BufferedLabel
            {
                Text = "Install Google Chrome Extension",
                Location = new Point(62, 16),
                Size = new Size(510, 22),
                Font = DarkTheme.Display(11.5F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            BufferedLabel lblSub = new BufferedLabel
            {
                Text = "Load the unpacked companion extension once in Chrome / Edge / Brave / Firefox.",
                Location = new Point(62, 39),
                Size = new Size(518, 18),
                Font = DarkTheme.Ui(8.5F, FontStyle.Regular),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            RoundedCardPanel infoBox = new RoundedCardPanel
            {
                Location = new Point(20, 68),
                Size = new Size(560, 96),
                CornerRadius = 10,
                FillColor = DarkTheme.BgCanvas,
                StrokeColor = DarkTheme.BorderSubtle
            };

            BufferedLabel lblFolderK = new BufferedLabel
            {
                Text = "Extension Folder",
                Location = new Point(14, 12),
                Size = new Size(120, 18),
                Font = DarkTheme.Ui(8.75F, FontStyle.Bold),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgCanvas
            };

            BufferedLabel lblFolderV = new BufferedLabel
            {
                Text = extDir,
                Location = new Point(140, 12),
                Size = new Size(406, 18),
                Font = DarkTheme.Mono(8.5F, FontStyle.Regular),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgCanvas
            };

            BufferedLabel lblManifestK = new BufferedLabel
            {
                Text = "Manifest Check",
                Location = new Point(14, 39),
                Size = new Size(120, 18),
                Font = DarkTheme.Ui(8.75F, FontStyle.Bold),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgCanvas
            };

            BufferedLabel lblManifestV = new BufferedLabel
            {
                Text = hasManifest ? "Ready (manifest.json verified)" : "Missing manifest.json in folder",
                Location = new Point(140, 39),
                Size = new Size(406, 18),
                Font = DarkTheme.Ui(8.75F, FontStyle.Bold),
                ForeColor = hasManifest ? DarkTheme.AccentSuccess : DarkTheme.AccentDanger,
                BackColor = DarkTheme.BgCanvas
            };

            BufferedLabel lblIdK = new BufferedLabel
            {
                Text = "Extension ID",
                Location = new Point(14, 65),
                Size = new Size(120, 18),
                Font = DarkTheme.Ui(8.75F, FontStyle.Bold),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgCanvas
            };

            BufferedLabel lblIdV = new BufferedLabel
            {
                Text = "ehccogpojikjgjnghicfgamaikkcnkpo",
                Location = new Point(140, 65),
                Size = new Size(406, 18),
                Font = DarkTheme.Mono(8.5F, FontStyle.Regular),
                ForeColor = DarkTheme.AccentOnSurface,
                BackColor = DarkTheme.BgCanvas
            };

            infoBox.Controls.AddRange(new Control[]
            {
                lblFolderK, lblFolderV,
                lblManifestK, lblManifestV,
                lblIdK, lblIdV
            });

            BufferedLabel lblStepsTitle = new BufferedLabel
            {
                Text = "Chrome Setup Steps",
                Location = new Point(20, 176),
                Size = new Size(260, 20),
                Font = DarkTheme.Display(9.5F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            BufferedLabel lblSteps = new BufferedLabel
            {
                Location = new Point(20, 200),
                Size = new Size(560, 130),
                Font = DarkTheme.Ui(9F, FontStyle.Regular),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface,
                Text =
                    "1. Open Google Chrome (or Edge / Brave) and navigate to chrome://extensions\r\n" +
                    "2. Turn ON \"Developer mode\" at the top-right corner of the Extensions page.\r\n" +
                    "3. Click \"Load unpacked\" and select the Extension Folder path shown above.\r\n" +
                    "4. Click \"Register Browser Host\" below so native messaging & port 10014 stay linked.\r\n" +
                    "5. Pin Hyperfetch in Chrome's toolbar. Captured file downloads pop up automatically."
            };

            BufferedLabel lblFeedback = new BufferedLabel
            {
                Text = "",
                Location = new Point(20, 336),
                Size = new Size(560, 22),
                Font = DarkTheme.Ui(8.75F, FontStyle.Bold),
                ForeColor = DarkTheme.AccentSuccess,
                BackColor = DarkTheme.BgSurface
            };

            Font btnFont = DarkTheme.Ui(8.75F, FontStyle.Regular);
            Font btnBold = DarkTheme.Display(9F, FontStyle.Bold);

            RoundedButton btnCopyUrl = DarkTheme.CreateRoundedActionButton("Copy chrome://extensions", 20, 366, 182, 34, DarkTheme.BgElevated, btnFont);
            btnCopyUrl.IconName = "copy";
            btnCopyUrl.CornerRadius = 17;
            btnCopyUrl.ShowBorder = true;

            RoundedButton btnOpenDir = DarkTheme.CreateRoundedActionButton("Open Folder", 210, 366, 128, 34, DarkTheme.BgElevated, btnFont);
            btnOpenDir.IconName = "folder";
            btnOpenDir.CornerRadius = 17;
            btnOpenDir.ShowBorder = true;

            RoundedButton btnCopyDir = DarkTheme.CreateRoundedActionButton("Copy Path", 346, 366, 114, 34, DarkTheme.BgElevated, btnFont);
            btnCopyDir.IconName = "copy";
            btnCopyDir.CornerRadius = 17;
            btnCopyDir.ShowBorder = true;

            RoundedButton btnRegHost = DarkTheme.CreateRoundedActionButton("Register Browser Host", 20, 410, 210, 36, DarkTheme.AccentPrimary, btnBold);
            btnRegHost.IconName = "chrome";
            btnRegHost.CornerRadius = 18;

            RoundedButton btnClose = DarkTheme.CreateRoundedActionButton("Close", 472, 410, 108, 36, DarkTheme.BgElevated, btnFont);
            btnClose.CornerRadius = 18;
            btnClose.ShowBorder = true;

            btnCopyUrl.Click += (s, e) =>
            {
                try { Clipboard.SetText("chrome://extensions"); } catch { }
                lblFeedback.ForeColor = DarkTheme.AccentSuccess;
                lblFeedback.Text = "Copied chrome://extensions to clipboard — paste it into Chrome's address bar.";
            };

            btnCopyDir.Click += (s, e) =>
            {
                try { Clipboard.SetText(extDir); } catch { }
                lblFeedback.ForeColor = DarkTheme.AccentSuccess;
                lblFeedback.Text = "Copied extension folder path to clipboard.";
            };

            btnOpenDir.Click += (s, e) =>
            {
                try
                {
                    if (!Directory.Exists(extDir))
                    {
                        lblFeedback.ForeColor = DarkTheme.AccentDanger;
                        lblFeedback.Text = "Extension folder was not found at: " + extDir;
                        return;
                    }
                    try { IconFactory.EnsureExtensionIcons(Path.Combine(extDir, "icons")); } catch { }
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + extDir + "\"") { UseShellExecute = true });
                    lblFeedback.ForeColor = DarkTheme.AccentSuccess;
                    lblFeedback.Text = "Opened extension\\ folder in Windows Explorer.";
                }
                catch (Exception ex)
                {
                    lblFeedback.ForeColor = DarkTheme.AccentDanger;
                    lblFeedback.Text = "Could not open folder: " + ex.Message;
                }
            };

            btnRegHost.Click += (s, e) =>
            {
                if (onRegisterHost == null) return;
                Cursor prevCursor = this.Cursor;
                this.Cursor = Cursors.WaitCursor;
                try
                {
                    string res = onRegisterHost();
                    lblFeedback.ForeColor = DarkTheme.AccentSuccess;
                    lblFeedback.Text = string.IsNullOrEmpty(res) ? "Chrome extension and native messaging host registered." : res;
                }
                catch (Exception ex)
                {
                    lblFeedback.ForeColor = DarkTheme.AccentDanger;
                    lblFeedback.Text = "Registration failed: " + ex.Message;
                }
                finally
                {
                    this.Cursor = prevCursor;
                }
            };

            btnClose.Click += (s, e) => this.Close();
            this.CancelButton = btnClose;

            card.Controls.AddRange(new Control[]
            {
                picLogo, lblTitle, lblSub,
                infoBox, lblStepsTitle, lblSteps, lblFeedback,
                btnCopyUrl, btnOpenDir, btnCopyDir, btnRegHost, btnClose
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _picLogo != null)
            {
                Image img = _picLogo.Image;
                _picLogo.Image = null;
                if (img != null) img.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    public class CaptureConfirmDialog : Form
    {
        public CapturePayload ResultPayload { get; private set; }
        public string SaveDirectory { get; private set; }
        public int SelectedConnections { get; private set; }
        public bool AutoStartNextTime { get; private set; }

        public Point DialogCenter
        {
            get { return new Point(this.Left + (this.Width / 2), this.Top + (this.Height / 2)); }
        }

        public CaptureConfirmDialog(
            CapturePayload payload,
            string defaultDir,
            int defaultConnections,
            Action<CaptureConfirmDialog, CapturePayload, string, int, bool, bool> onDecision)
        {
            CapturePayload src = payload ?? new CapturePayload();
            string rawUrl = src.url ?? "";
            string fileName = !string.IsNullOrWhiteSpace(src.fileName)
                ? FormatUtils.SanitizeFileName(src.fileName)
                : GuessFileNameFromUrl(rawUrl);
            string category = FormatUtils.GetCategory(fileName);
            string folder = !string.IsNullOrWhiteSpace(defaultDir)
                ? defaultDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "HyperFetch");
            string subDir = Path.Combine(folder, category);

            SelectedConnections = Math.Max(1, Math.Min(32, defaultConnections));
            SaveDirectory = subDir;

            this.Text = "New Download - Hyperfetch";
            this.Size = new Size(592, 404);
            this.StartPosition = FormStartPosition.Manual;
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            this.Location = new Point(
                wa.X + Math.Max(0, (wa.Width - this.Width) / 2),
                wa.Y + Math.Max(0, (wa.Height - this.Height) / 2));
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.TopMost = true;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel();
            card.Dock = DockStyle.Fill;
            card.CornerRadius = 12;
            card.FillColor = DarkTheme.BgSurface;
            card.StrokeColor = DarkTheme.BorderSubtle;
            this.Controls.Add(card);

            Color catColor = DarkTheme.GetCategoryAccentColor(category);

            BufferedLabel lblHeader = new BufferedLabel
            {
                Text = "Download File Info",
                Location = new Point(18, 16),
                Size = new Size(280, 22),
                Font = DarkTheme.Display(11F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            RoundedCardPanel badgeCat = new RoundedCardPanel
            {
                Location = new Point(416, 14),
                Size = new Size(122, 26),
                CornerRadius = 13,
                FillColor = DarkTheme.BgElevated,
                StrokeColor = catColor
            };

            BufferedLabel lblCatBadge = new BufferedLabel
            {
                Text = category,
                Location = new Point(8, 3),
                Size = new Size(106, 20),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = DarkTheme.Ui(8.5F, FontStyle.Bold),
                ForeColor = catColor,
                BackColor = DarkTheme.BgElevated
            };
            badgeCat.Controls.Add(lblCatBadge);

            Label lUrl = DarkTheme.CreateKeyLabel("URL", 18, 54, 78);
            TextBox txtUrl;
            RoundedCardPanel boxUrl = DarkTheme.CreateRoundedTextBox(100, 48, 438, 32, false, out txtUrl);
            txtUrl.Text = rawUrl;

            Label lName = DarkTheme.CreateKeyLabel("File name", 18, 94, 78);
            TextBox txtName;
            RoundedCardPanel boxName = DarkTheme.CreateRoundedTextBox(100, 88, 438, 32, false, out txtName);
            txtName.Text = fileName;

            txtName.TextChanged += (s, e) =>
            {
                string nextCat = FormatUtils.GetCategory(txtName.Text.Trim());
                Color nextCol = DarkTheme.GetCategoryAccentColor(nextCat);
                lblCatBadge.Text = nextCat;
                lblCatBadge.ForeColor = nextCol;
                badgeCat.StrokeColor = nextCol;
                badgeCat.Invalidate();
            };

            Label lFolder = new BufferedLabel
            {
                Text = "Save to",
                Location = new Point(18, 130),
                Size = new Size(240, 18),
                Font = DarkTheme.Ui(8.5F, FontStyle.Bold),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            TextBox txtFolder;
            RoundedCardPanel boxFolder = DarkTheme.CreateRoundedTextBox(18, 150, 236, 32, false, out txtFolder);
            txtFolder.Text = subDir;

            RoundedButton btnBrowse = DarkTheme.CreateRoundedActionButton("...", 260, 150, 36, 32, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Bold));
            btnBrowse.CornerRadius = 8;
            btnBrowse.ShowBorder = true;

            Label lRef = new BufferedLabel
            {
                Text = "Referer (optional)",
                Location = new Point(310, 130),
                Size = new Size(228, 18),
                Font = DarkTheme.Ui(8.5F, FontStyle.Bold),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            TextBox txtReferer;
            RoundedCardPanel boxReferer = DarkTheme.CreateRoundedTextBox(310, 150, 228, 32, false, out txtReferer);
            txtReferer.Text = src.referer ?? "";

            btnBrowse.Click += (s, e) =>
            {
                bool prevTopMost = this.TopMost;
                try
                {
                    this.TopMost = false;
                    using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                    {
                        fbd.SelectedPath = Directory.Exists(txtFolder.Text) ? txtFolder.Text : folder;
                        if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                        {
                            txtFolder.Text = fbd.SelectedPath;
                        }
                    }
                }
                catch { }
                finally
                {
                    this.TopMost = prevTopMost;
                }
            };

            Label lConn = DarkTheme.CreateKeyLabel("Connections", 18, 244, 84);
            NumericUpDown numConn = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 32,
                Value = SelectedConnections,
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxConn = DarkTheme.CreateRoundedInputContainer(numConn, 106, 238, 82, 32, 8);

            Label lHash = DarkTheme.CreateKeyLabel("Checksum", 18, 200, 78);
            TextBox txtHash;
            RoundedCardPanel boxHash = DarkTheme.CreateRoundedTextBox(100, 194, 438, 32, false, out txtHash);
            txtHash.Text = src.hash ?? "";

            CheckBox chkAutoStartNext = new CheckBox
            {
                Text = "Auto-start browser downloads next time",
                Checked = false,
                Location = new Point(214, 242),
                Size = new Size(326, 24),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            Font btnFont = DarkTheme.Ui(9F, FontStyle.Regular);
            Font btnBold = DarkTheme.Display(9.25F, FontStyle.Bold);

            RoundedButton btnDownload = DarkTheme.CreateRoundedActionButton("Download", 18, 286, 148, 38, DarkTheme.AccentPrimary, btnBold);
            btnDownload.IconName = "cloud-down";
            btnDownload.CornerRadius = 19;

            RoundedButton btnQueue = DarkTheme.CreateRoundedActionButton("Add to Queue", 176, 286, 134, 38, DarkTheme.BgElevated, btnFont);
            btnQueue.CornerRadius = 19;
            btnQueue.ShowBorder = true;

            RoundedButton btnCancel = DarkTheme.CreateRoundedActionButton("Cancel", 428, 286, 110, 38, DarkTheme.BgElevated, btnFont);
            btnCancel.CornerRadius = 19;
            btnCancel.ShowBorder = true;

            Action<bool> decide = startNow =>
            {
                string finalUrl = txtUrl.Text.Trim();
                if (string.IsNullOrEmpty(finalUrl)) return;
                CapturePayload updated = new CapturePayload
                {
                    url = finalUrl,
                    fileName = FormatUtils.SanitizeFileName(txtName.Text.Trim()),
                    referer = txtReferer.Text.Trim(),
                    cookies = src.cookies,
                    userAgent = src.userAgent,
                    fileSize = src.fileSize,
                    headers = src.headers != null ? new System.Collections.Generic.Dictionary<string, string>(src.headers, StringComparer.OrdinalIgnoreCase) : null,
                    hash = txtHash.Text.Trim()
                };
                SaveDirectory = txtFolder.Text.Trim();
                SelectedConnections = (int)numConn.Value;
                AutoStartNextTime = chkAutoStartNext.Checked;
                ResultPayload = updated;

                if (onDecision != null)
                {
                    this.Hide();
                    onDecision(this, updated, SaveDirectory, SelectedConnections, startNow, AutoStartNextTime);
                }
                else
                {
                    this.DialogResult = DialogResult.OK;
                }
                this.Close();
            };

            btnDownload.Click += (s, e) => decide(true);
            btnQueue.Click += (s, e) => decide(false);
            btnCancel.Click += (s, e) =>
            {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };

            this.AcceptButton = btnDownload;
            this.CancelButton = btnCancel;

            card.Controls.AddRange(new Control[]
            {
                lblHeader, badgeCat,
                lUrl, boxUrl,
                lName, boxName,
                lFolder, boxFolder, btnBrowse, lRef, boxReferer,
                lHash, boxHash,
                lConn, boxConn, chkAutoStartNext,
                btnDownload, btnQueue, btnCancel
            });
        }

        private static string GuessFileNameFromUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "download.bin";
            Uri u;
            if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out u))
            {
                string last = Path.GetFileName(u.LocalPath);
                if (!string.IsNullOrWhiteSpace(last))
                    return FormatUtils.SanitizeFileName(Uri.UnescapeDataString(last));
            }
            return "download.bin";
        }
    }
}
