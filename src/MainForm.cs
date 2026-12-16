using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace HyperFetch
{
    public class MainForm : Form
    {
        private AppConfig _config;
        private List<DownloadItem> _items;
        private readonly ConcurrentDictionary<string, DownloadRunner> _runners = new ConcurrentDictionary<string, DownloadRunner>();
        private readonly Dictionary<string, DownloadProgressForm> _openDialogs = new Dictionary<string, DownloadProgressForm>();
        private readonly Dictionary<string, CaptureConfirmDialog> _openCaptureDialogs = new Dictionary<string, CaptureConfirmDialog>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _pendingRestarts = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _completionPopupsShown = new HashSet<string>();
        private LocalApiServer _apiServer;
        private readonly BridgeUiDispatcher _bridgeDispatcher = new BridgeUiDispatcher();
        private EventWaitHandle _showWindowEvent;
        private RegisteredWaitHandle _showWindowWait;

        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ContextMenuStrip _rowMenu;
        private BufferedCategoryList _lstCategories;
        private BufferedListView _lvDownloads;
        private SegmentVisualizerPanel _bottomSegBar;
        private BufferedLabel _lblBottomInfo;
        private BufferedLabel _lblServerStatus;
        private BufferedLabel _lblVersionFooter;
        private PictureBox _picBrand;
        private RoundedButton _btnSpeedLimit;
        private RoundedButton _btnThemeToggle;
        private RoundedButton _btnChromeExtension;
        private ContextMenuStrip _speedMenu;
        private BufferedLabel _lblActiveCount;
        private TextBox _txtSearch;
        private string _searchQuery = "";
        private System.Windows.Forms.Timer _refreshTimer;
        private bool _allowExit;
        private readonly bool _startHidden;
        private readonly bool _registerBridge;
        private bool _trayWindowShown;
        private string _selectedCategory = "All Downloads";
        private readonly Dictionary<string, int> _queueCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _tableDirty = true;
        private int _idleTickCounter;
        private bool _shutdownDone;
        private readonly Stopwatch _saveClock = Stopwatch.StartNew();
        private long _lastDownloadsSaveMs = -10000;
        private volatile bool _savePending;
        private int _asyncSaveInFlight;
        private TaskbarProgressHelper _taskbarProgress;
        private NetworkWatcher _networkWatcher;
        private bool _clipboardListenerActive;
        private string _lastClipboardUrl;
        private bool _hadActiveQueueWork;
        private bool _powerActionTriggered;
        private int _sortColumn = -1;
        private bool _sortAscending = true;
        private const int WM_CLIPBOARDUPDATE = 0x031D;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        public MainForm(string[] startupArgs) : this(startupArgs, true)
        {
        }

        public MainForm(string[] startupArgs, bool registerBridge)
        {
            _startHidden = StartupOptions.ShouldStartHidden(startupArgs);
            _registerBridge = registerBridge;
            _config = StorageManager.LoadConfig();
            NetworkProxyHelper.ActiveConfig = _config;
            DarkTheme.SetTheme(_config.ThemeMode);
            GlobalSpeedLimiter.SetLimitKbps(_config.SpeedLimitKbps);
            Gofile.GlobalOptions = GofileOptions.FromConfig(_config);
            _items = StorageManager.LoadDownloads();
            _taskbarProgress = new TaskbarProgressHelper();
            if (registerBridge)
            {
                _networkWatcher = new NetworkWatcher(() =>
                {
                    if (!this.IsDisposed && this.IsHandleCreated)
                    {
                        try
                        {
                            this.BeginInvoke(new Action(() =>
                            {
                                if (this.IsDisposed || this.Disposing) return;
                                ResumeTransientErroredItems();
                            }));
                        }
                        catch { }
                    }
                });
            }

            if (_startHidden)
            {
                this.WindowState = FormWindowState.Minimized;
                this.ShowInTaskbar = false;
            }

            InitializeUi();
            this.AllowDrop = true;
            this.KeyPreview = true;
            this.DragEnter += OnFormDragEnter;
            this.DragDrop += OnFormDragDrop;
            InitializeTray();
            if (registerBridge)
            {
                StartLocalBridgeServer();
                RegisterShowWindowWakeup();
            }
            else
            {
                _lblServerStatus.Text = "● Bridge disabled (test)";
                _lblServerStatus.ForeColor = DarkTheme.TextMuted;
            }
            RefreshDownloadTable();

            _refreshTimer = new System.Windows.Forms.Timer();
            _refreshTimer.Interval = 400;
            _refreshTimer.Tick += (s, e) => OnUiTimerTick();
            _refreshTimer.Start();

            if (startupArgs != null && startupArgs.Length > 0)
            {
                this.Shown += (s, e) => ProcessCommandLineArgs(startupArgs);
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (this.Visible && _tableDirty && !this.IsDisposed)
            {
                RefreshDownloadTable();
            }
        }

        protected override void SetVisibleCore(bool value)
        {
            if (_startHidden && !_trayWindowShown)
            {
                if (!this.IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        private void ProcessCommandLineArgs(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.IsNullOrEmpty(a)) continue;
                if ((string.Equals(a, "/d", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(a, "-d", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(a, "--url", StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Length)
                {
                    EnqueueCapturedDownloadAsync(new CapturePayload { url = args[i + 1] }, _config.ShowProgressDialogOnCapture, true, null, null, null);
                    break;
                }
                else if (a.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         a.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    EnqueueCapturedDownloadAsync(new CapturePayload { url = a }, _config.ShowProgressDialogOnCapture, true, null, null, null);
                    break;
                }
            }
        }

        private void InitializeUi()
        {
            this.Text = "Hyperfetch";
            this.Size = new Size(1180, 700);
            this.MinimumSize = new Size(1020, 560);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Padding = new Padding(0);
            this.BackColor = DarkTheme.BgCanvas;
            DarkTheme.ApplyDarkWindowChrome(this);

            _speedMenu = BuildSpeedPresetMenu();

            // -----------------------------------------------------------------
            // 1. TOP HEADER BAR (Brand Emblem + Search + Speed + Theme)
            // -----------------------------------------------------------------
            BufferedPanel topMenuBar = new BufferedPanel();
            topMenuBar.Dock = DockStyle.Top;
            topMenuBar.Height = 50;
            topMenuBar.Padding = new Padding(0, 0, 0, 1);
            topMenuBar.BackColor = DarkTheme.BgCanvas;
            topMenuBar.Paint += (s, e) =>
            {
                using (Pen hairline = new Pen(DarkTheme.BorderSubtle, 1f))
                {
                    e.Graphics.DrawLine(hairline, 0, topMenuBar.Height - 1, topMenuBar.Width, topMenuBar.Height - 1);
                }
            };

            _picBrand = new PictureBox();
            _picBrand.Location = new Point(14, 12);
            _picBrand.Size = new Size(26, 26);
            _picBrand.SizeMode = PictureBoxSizeMode.Zoom;
            _picBrand.BackColor = DarkTheme.BgCanvas;
            _picBrand.Image = IconFactory.RenderLogoBitmap(26, DarkTheme.BgCanvas, DarkTheme.AccentCyan);
            topMenuBar.Controls.Add(_picBrand);

            BufferedLabel lblBrand = new BufferedLabel();
            lblBrand.Text = "Hyperfetch";
            lblBrand.Location = new Point(46, 13);
            lblBrand.Size = new Size(160, 24);
            lblBrand.Font = DarkTheme.Display(11.5F, FontStyle.Bold);
            lblBrand.ForeColor = DarkTheme.TextPrimary;
            lblBrand.BackColor = DarkTheme.BgCanvas;
            topMenuBar.Controls.Add(lblBrand);

            BufferedPanel searchHost = new BufferedPanel();
            searchHost.Dock = DockStyle.Right;
            searchHost.Width = 276;
            searchHost.Padding = new Padding(0, 8, 14, 8);
            searchHost.BackColor = DarkTheme.BgCanvas;

            RoundedCardPanel searchPill = new RoundedCardPanel();
            searchPill.Location = new Point(8, 8);
            searchPill.Size = new Size(252, 34);
            searchPill.CornerRadius = 17;
            searchPill.IsInputBox = true;
            searchPill.FillColor = DarkTheme.BgSurface;
            searchPill.StrokeColor = DarkTheme.BorderSubtle;
            searchPill.Paint += (s, e) =>
            {
                RectangleF iconRect = new RectangleF(12f, 9f, 16f, 16f);
                IconFactory.DrawVectorIcon(e.Graphics, "search", iconRect, DarkTheme.TextMuted);
            };

            _txtSearch = new TextBox();
            _txtSearch.BorderStyle = BorderStyle.None;
            _txtSearch.Location = new Point(34, 8);
            _txtSearch.Width = 204;
            _txtSearch.Font = DarkTheme.Ui(9F, FontStyle.Regular);
            _txtSearch.BackColor = DarkTheme.BgCanvas;
            _txtSearch.ForeColor = DarkTheme.TextPrimary;
            DarkTheme.SetCueBanner(_txtSearch, "Search in the List");
            _txtSearch.GotFocus += (s, e) => { searchPill.HasFocusHighlight = true; searchPill.Invalidate(); };
            _txtSearch.LostFocus += (s, e) => { searchPill.HasFocusHighlight = false; searchPill.Invalidate(); };
            _txtSearch.TextChanged += (s, e) =>
            {
                _searchQuery = (_txtSearch.Text ?? "").Trim();
                RefreshDownloadTable();
            };
            searchPill.Controls.Add(_txtSearch);
            searchHost.Controls.Add(searchPill);

            FlowLayoutPanel utilities = new FlowLayoutPanel();
            utilities.Dock = DockStyle.Right;
            utilities.FlowDirection = FlowDirection.RightToLeft;
            utilities.WrapContents = false;
            utilities.AutoSize = true;
            utilities.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            utilities.Padding = new Padding(0, 10, 6, 0);
            utilities.BackColor = DarkTheme.BgCanvas;

            Font ghostFont = DarkTheme.Ui(8.5F, FontStyle.Bold);
            _btnThemeToggle = DarkTheme.CreateRoundedActionButton(
                DarkTheme.IsLightMode ? "White" : "Dark", 0, 0, 92, 30, DarkTheme.BgSurface, ghostFont);
            _btnThemeToggle.IconName = DarkTheme.IsLightMode ? "sun" : "moon";
            _btnThemeToggle.IconColor = DarkTheme.IsLightMode ? DarkTheme.AccentWarn : DarkTheme.AccentCyan;
            _btnThemeToggle.CornerRadius = 15;
            _btnThemeToggle.ShowBorder = true;
            _btnThemeToggle.Margin = new Padding(6, 0, 0, 0);
            _btnThemeToggle.Click += (s, e) => ApplyThemeMode(DarkTheme.IsLightMode ? "Dark" : "Light");
            utilities.Controls.Add(_btnThemeToggle);

            _btnSpeedLimit = DarkTheme.CreateRoundedActionButton(
                FormatUtils.FormatSpeedButtonLabel(_config.SpeedLimitKbps), 0, 0, 154, 30, DarkTheme.BgSurface, ghostFont);
            _btnSpeedLimit.IconName = "speed";
            _btnSpeedLimit.IconColor = DarkTheme.AccentCyan;
            _btnSpeedLimit.CornerRadius = 15;
            _btnSpeedLimit.ShowBorder = true;
            _btnSpeedLimit.Margin = new Padding(6, 0, 0, 0);
            _btnSpeedLimit.Click += (s, e) =>
            {
                if (_speedMenu != null)
                {
                    _speedMenu.Dispose();
                    _speedMenu = null;
                }
                _speedMenu = BuildSpeedPresetMenu();
                _speedMenu.Show(_btnSpeedLimit, new Point(0, _btnSpeedLimit.Height + 4));
            };
            utilities.Controls.Add(_btnSpeedLimit);

            topMenuBar.Controls.Add(utilities);
            topMenuBar.Controls.Add(searchHost);

            // -----------------------------------------------------------------
            // 2. LEFT SIDEBAR (Rounded Category & Queue Tree Card)
            // -----------------------------------------------------------------
            BufferedPanel rail = new BufferedPanel();
            rail.Dock = DockStyle.Left;
            rail.Width = 224;
            rail.Padding = new Padding(12, 10, 10, 10);
            rail.BackColor = DarkTheme.BgCanvas;
            rail.Paint += (s, e) =>
            {
                using (Pen hairline = new Pen(DarkTheme.BorderSubtle, 1f))
                {
                    e.Graphics.DrawLine(hairline, rail.Width - 1, 0, rail.Width - 1, rail.Height);
                }
            };

            RoundedCardPanel railCard = new RoundedCardPanel();
            railCard.Dock = DockStyle.Fill;
            railCard.CornerRadius = 12;
            railCard.FillColor = DarkTheme.BgSurface;
            railCard.StrokeColor = DarkTheme.BorderSubtle;
            railCard.Padding = new Padding(4, 8, 4, 6);

            _lstCategories = new BufferedCategoryList();
            _lstCategories.Dock = DockStyle.Fill;
            _lstCategories.SetCategories(new string[]
            {
                "All Downloads",
                "Programs",
                "Music",
                "Video",
                "Documents",
                "Compressed",
                "General",
                "Finished",
                "Unfinished"
            });
            _lstCategories.SelectedIndex = 0;
            _lstCategories.SelectedIndexChanged += (s, e) =>
            {
                _selectedCategory = _lstCategories.SelectedItem != null ? _lstCategories.SelectedItem : "All Downloads";
                RefreshDownloadTable();
            };

            BufferedPanel railFooter = new BufferedPanel();
            railFooter.Dock = DockStyle.Bottom;
            railFooter.Height = (BufferedCategoryList.DividerGapPx * 2) + 40;
            railFooter.BackColor = DarkTheme.BgSurface;
            railFooter.Paint += (s, e) =>
            {
                using (Pen divPen = new Pen(DarkTheme.BorderSubtle, 1f))
                {
                    int lineY = BufferedCategoryList.DividerGapPx;
                    e.Graphics.DrawLine(divPen, 8, lineY, Math.Max(16, railFooter.Width - 8), lineY);
                }
            };

            int bridgeY = (BufferedCategoryList.DividerGapPx * 2) + 1;
            _lblServerStatus = new BufferedLabel();
            _lblServerStatus.Location = new Point(6, bridgeY);
            _lblServerStatus.Size = new Size(railFooter.Width - 12, 17);
            _lblServerStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _lblServerStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblServerStatus.AutoEllipsis = true;
            _lblServerStatus.ForeColor = DarkTheme.TextMuted;
            _lblServerStatus.BackColor = DarkTheme.BgSurface;
            _lblServerStatus.Font = DarkTheme.Mono(7.25F, FontStyle.Regular);
            _lblServerStatus.Text = "● Bridge 127.0.0.1:" + _config.ServerPort;

            _lblVersionFooter = new BufferedLabel();
            _lblVersionFooter.Location = new Point(6, bridgeY + 18);
            _lblVersionFooter.Size = new Size(railFooter.Width - 12, 16);
            _lblVersionFooter.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _lblVersionFooter.TextAlign = ContentAlignment.MiddleLeft;
            _lblVersionFooter.AutoEllipsis = true;
            _lblVersionFooter.ForeColor = DarkTheme.TextMuted;
            _lblVersionFooter.BackColor = DarkTheme.BgSurface;
            _lblVersionFooter.Font = DarkTheme.Mono(7.25F, FontStyle.Regular);
            _lblVersionFooter.Text = "Version v" + AppConstants.Version;

            railFooter.Controls.Add(_lblServerStatus);
            railFooter.Controls.Add(_lblVersionFooter);

            railCard.Controls.Add(_lstCategories);
            railCard.Controls.Add(railFooter);
            rail.Controls.Add(railCard);

            // -----------------------------------------------------------------
            // 3. RIGHT WORKSPACE: ACTION TOOLBAR + DOWNLOAD TABLE + STATUS BAR
            // -----------------------------------------------------------------
            BufferedPanel workspace = new BufferedPanel();
            workspace.Dock = DockStyle.Fill;
            workspace.BackColor = DarkTheme.BgCanvas;

            // 3a. Action Toolbar (Add URL pill + semantic vector icons + Chrome Extension)
            BufferedPanel actionToolbar = new BufferedPanel();
            actionToolbar.Dock = DockStyle.Top;
            actionToolbar.Height = 56;
            actionToolbar.BackColor = DarkTheme.BgCanvas;

            int tx = 12;
            RoundedButton btnNew = new RoundedButton();
            btnNew.Text = "Add URL";
            btnNew.Font = DarkTheme.Ui(9F, FontStyle.Bold);
            btnNew.Location = new Point(tx, 9);
            btnNew.Size = new Size(132, 38);
            btnNew.HasAddUrlBadge = true;
            btnNew.Click += (s, e) => ShowAddUrlDialog();
            actionToolbar.Controls.Add(btnNew);
            tx += 140;

            int sep1X = tx;
            tx += 8;

            actionToolbar.Controls.Add(CreateIconToolbarButton("Start Queue", "play", DarkTheme.AccentSuccess, ref tx, (s, e) => StartQueueOrResumeSelected()));
            actionToolbar.Controls.Add(CreateIconToolbarButton("Stop Queue", "pause", DarkTheme.AccentWarn, ref tx, (s, e) => PauseSelected()));
            actionToolbar.Controls.Add(CreateIconToolbarButton("Stop All", "stop", DarkTheme.AccentDanger, ref tx, (s, e) => PauseAll()));
            actionToolbar.Controls.Add(CreateIconToolbarButton("Remove", "trash", DarkTheme.AccentDanger, ref tx, (s, e) => DeleteSelected()));

            int sep2X = tx + 2;
            tx += 10;

            actionToolbar.Controls.Add(CreateIconToolbarButton("Open Folder", "folder", DarkTheme.AccentCyan, ref tx, (s, e) => OpenSelectedFolder()));
            actionToolbar.Controls.Add(CreateIconToolbarButton("Settings", "settings", DarkTheme.TextSecondary, ref tx, (s, e) => ShowOptionsDialog()));

            BufferedPanel chromeExtHost = new BufferedPanel();
            chromeExtHost.Dock = DockStyle.Right;
            chromeExtHost.Width = 172;
            chromeExtHost.BackColor = DarkTheme.BgCanvas;

            _btnChromeExtension = DarkTheme.CreateRoundedActionButton(
                "Chrome Extension", 4, 11, 154, 34, DarkTheme.BgSurface, DarkTheme.Ui(8.5F, FontStyle.Bold));
            _btnChromeExtension.IconName = "chrome";
            _btnChromeExtension.IconColor = DarkTheme.AccentCyan;
            _btnChromeExtension.CornerRadius = 17;
            _btnChromeExtension.ShowBorder = true;
            _btnChromeExtension.Click += (s, e) => ShowExtensionGuideDialog();
            chromeExtHost.Controls.Add(_btnChromeExtension);
            actionToolbar.Controls.Add(chromeExtHost);

            actionToolbar.Paint += (s, e) =>
            {
                using (Pen divPen = new Pen(DarkTheme.BorderSubtle, 1f))
                {
                    e.Graphics.DrawLine(divPen, sep1X, 14, sep1X, 42);
                    e.Graphics.DrawLine(divPen, sep2X, 14, sep2X, 42);
                }
            };

            // 3b. Bottom Status Bar (footer bar with segment strip & speed counter)
            BufferedPanel footer = new BufferedPanel();
            footer.Size = new Size(940, 36);
            footer.Dock = DockStyle.Bottom;
            footer.Height = 36;
            footer.BackColor = DarkTheme.BgCanvas;
            footer.Paint += (s, e) =>
            {
                using (Pen hairline = new Pen(DarkTheme.BorderSubtle, 1f))
                {
                    e.Graphics.DrawLine(hairline, 0, 0, footer.Width, 0);
                }
            };

            _lblActiveCount = new BufferedLabel();
            _lblActiveCount.Dock = DockStyle.Right;
            _lblActiveCount.Width = 190;
            _lblActiveCount.TextAlign = ContentAlignment.MiddleRight;
            _lblActiveCount.Padding = new Padding(0, 0, 16, 0);
            _lblActiveCount.ForeColor = DarkTheme.TextSecondary;
            _lblActiveCount.BackColor = DarkTheme.BgCanvas;
            _lblActiveCount.Font = DarkTheme.Mono(8.5F, FontStyle.Regular);
            _lblActiveCount.Text = "≣ 0   ↓ 0.00 MB/s";
            footer.Controls.Add(_lblActiveCount);

            _bottomSegBar = new SegmentVisualizerPanel();
            _bottomSegBar.Location = new Point(14, 11);
            _bottomSegBar.Size = new Size(148, 14);
            _bottomSegBar.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            footer.Controls.Add(_bottomSegBar);

            _lblBottomInfo = new BufferedLabel();
            _lblBottomInfo.Location = new Point(172, 9);
            _lblBottomInfo.Size = new Size(footer.Width - 172 - 196, 18);
            _lblBottomInfo.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            _lblBottomInfo.TextAlign = ContentAlignment.MiddleLeft;
            _lblBottomInfo.ForeColor = DarkTheme.TextMuted;
            _lblBottomInfo.BackColor = DarkTheme.BgCanvas;
            _lblBottomInfo.Font = DarkTheme.Ui(8.5F, FontStyle.Regular);
            _lblBottomInfo.AutoEllipsis = true;
            _lblBottomInfo.Text = "Select a download to inspect its live segment map.";
            footer.Controls.Add(_lblBottomInfo);

            // 3c. Main Download List Table
            BufferedPanel listHost = new BufferedPanel();
            listHost.Dock = DockStyle.Fill;
            listHost.Padding = new Padding(12, 2, 14, 6);
            listHost.BackColor = DarkTheme.BgCanvas;

            _lvDownloads = new BufferedListView();
            _lvDownloads.Dock = DockStyle.Fill;
            _lvDownloads.MultiSelect = true;
            _lvDownloads.EmptyStateText = "No downloads in this list.\r\nClick \"Add URL\" or capture a download link from your browser.";
            _lvDownloads.Columns.Add("Name", 280);
            _lvDownloads.Columns.Add("Size", 116);
            _lvDownloads.Columns.Add("Status", 112);
            _lvDownloads.Columns.Add("Progress", 122);
            _lvDownloads.Columns.Add("Speed", 86);
            _lvDownloads.Columns.Add("Time Left", 88);
            _lvDownloads.Columns.Add("Parts", 52);
            _lvDownloads.Columns.Add("Date Added", 96);
            DarkTheme.ConfigureDarkListView(_lvDownloads, 3);
            _lvDownloads.SelectedIndexChanged += (s, e) => UpdateBottomInspector();
            _lvDownloads.ColumnHeaderClicked += (s, col) => OnDownloadColumnHeaderClicked(col);
            _lvDownloads.RowActivated += (s, e) =>
            {
                DownloadItem sel = GetSelectedDownload();
                if (sel != null) ShowDownloadProgressWindow(sel);
            };

            _rowMenu = new ContextMenuStrip();
            IntPtr forceRowMenuHandle = _rowMenu.Handle;
            ToolStripItem openProgItem = _rowMenu.Items.Add("Open download window", null, (s, e) =>
            {
                DownloadItem sel = GetSelectedDownload();
                if (sel != null) ShowDownloadProgressWindow(sel);
            });
            openProgItem.Font = DarkTheme.Ui(9F, FontStyle.Bold);
            _rowMenu.Items.Add(new ToolStripSeparator());
            _rowMenu.Items.Add("Resume", null, (s, e) => ResumeSelected());
            _rowMenu.Items.Add("Pause", null, (s, e) => PauseSelected());
            _rowMenu.Items.Add("Refresh download link...", null, (s, e) => RefreshSelectedLink());
            _rowMenu.Items.Add("Redownload from start", null, (s, e) => RedownloadSelected());
            _rowMenu.Items.Add("Verify integrity now", null, (s, e) => VerifySelectedIntegrity());
            _rowMenu.Items.Add(new ToolStripSeparator());
            _rowMenu.Items.Add("Copy URL", null, (s, e) => CopySelectedUrls());
            _rowMenu.Items.Add("Copy SHA-256", null, (s, e) => CopySelectedSha256());
            _rowMenu.Items.Add("Priority: Move Up", null, (s, e) => AdjustSelectedPriority(1));
            _rowMenu.Items.Add("Priority: Move Down", null, (s, e) => AdjustSelectedPriority(-1));
            _rowMenu.Items.Add("Properties & speed limit...", null, (s, e) => ShowSelectedProperties());
            _rowMenu.Items.Add(new ToolStripSeparator());
            _rowMenu.Items.Add("Open folder", null, (s, e) => OpenSelectedFolder());
            _rowMenu.Items.Add("Remove...", null, (s, e) => DeleteSelected());
            _rowMenu.Items.Add("Clear Completed", null, (s, e) => ClearByStatus(DownloadStatus.Completed));
            _rowMenu.Items.Add("Clear Failed", null, (s, e) => ClearByStatus(DownloadStatus.Error));
            DarkTheme.ApplyContextMenuTheme(_rowMenu);
            _lvDownloads.ContextMenuStrip = _rowMenu;

            listHost.Controls.Add(_lvDownloads);
            workspace.Controls.Add(listHost);
            workspace.Controls.Add(footer);
            workspace.Controls.Add(actionToolbar);

            this.Controls.Add(workspace);
            this.Controls.Add(rail);
            this.Controls.Add(topMenuBar);
        }

        private RoundedButton CreateIconToolbarButton(string text, string iconName, Color iconColor, ref int x, EventHandler onClick)
        {
            Font btnFont = DarkTheme.Ui(8F, FontStyle.Regular);
            int w = Math.Max(64, TextRenderer.MeasureText(text, btnFont).Width + 12);
            RoundedButton btn = new RoundedButton();
            btn.Text = text;
            btn.IconName = iconName;
            btn.IconColor = iconColor;
            btn.IconAboveText = true;
            btn.Font = btnFont;
            btn.Location = new Point(x, 6);
            btn.Size = new Size(w, 44);
            btn.CornerRadius = 8;
            btn.Variant = ButtonVariant.Ghost;
            btn.BaseColor = Color.Transparent;
            btn.Click += onClick;
            x += w + 2;
            return btn;
        }

        private void StartQueueOrResumeSelected()
        {
            List<DownloadItem> sels = GetSelectedDownloads();
            bool startedAny = false;
            for (int i = 0; i < sels.Count; i++)
            {
                DownloadItem sel = sels[i];
                if (sel != null && sel.Status != DownloadStatus.Completed && sel.Status != DownloadStatus.Verifying)
                {
                    QueueOrStartItem(sel);
                    startedAny = true;
                }
            }
            if (startedAny) return;

            bool anyQueued = false;
            lock (_items)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    DownloadItem it = _items[i];
                    if (it != null && (it.Status == DownloadStatus.Paused || it.Status == DownloadStatus.Error))
                    {
                        it.PausedByScheduler = false;
                        it.Status = DownloadStatus.Queued;
                        anyQueued = true;
                    }
                    else if (it != null && it.Status == DownloadStatus.Queued)
                    {
                        it.PausedByScheduler = false;
                        anyQueued = true;
                    }
                }
            }
            if (anyQueued) PumpDownloadQueue();
        }

        private ContextMenuStrip BuildSpeedPresetMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            IntPtr forceHandle = menu.Handle;
            bool isPreset = false;
            foreach (int p in AppConstants.SpeedPresetsKbps)
            {
                int captured = p;
                if (_config.SpeedLimitKbps == captured) isPreset = true;
                string label = captured == 0 ? "Unlimited (No Limit)" : ("Limit: " + FormatUtils.FormatSpeedLimitShort(captured));
                ToolStripMenuItem item = new ToolStripMenuItem(label, null, (s, e) => ApplySpeedLimit(captured));
                item.Checked = (_config.SpeedLimitKbps == captured);
                menu.Items.Add(item);
            }
            menu.Items.Add(new ToolStripSeparator());
            string customLabel = (!isPreset && _config.SpeedLimitKbps > 0)
                ? string.Format("Custom ({0})...", FormatUtils.FormatSpeedLimitShort(_config.SpeedLimitKbps))
                : "Custom...";
            ToolStripMenuItem customItem = new ToolStripMenuItem(customLabel, null, (s, e) => ShowCustomSpeedDialog());
            customItem.Checked = !isPreset && _config.SpeedLimitKbps > 0;
            menu.Items.Add(customItem);
            DarkTheme.ApplyContextMenuTheme(menu);
            return menu;
        }

        private void ShowCustomSpeedDialog()
        {
            using (CustomSpeedDialog dlg = new CustomSpeedDialog(_config.SpeedLimitKbps))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    ApplySpeedLimit(dlg.SelectedSpeedLimitKbps);
                }
            }
        }

        private void ShowExtensionGuideDialog()
        {
            using (ExtensionGuideDialog dlg = new ExtensionGuideDialog(() => ExtensionRegistrar.InstallAndRegisterAll(StorageManager.BaseAppDir)))
            {
                dlg.ShowDialog(this);
            }
        }

        public void ApplySpeedLimit(int kbps)
        {
            int clean = Math.Max(0, kbps);
            _config.SpeedLimitKbps = clean;
            GlobalSpeedLimiter.SetLimitKbps(clean);
            StorageManager.SaveConfig(_config);
            if (_btnSpeedLimit != null)
            {
                _btnSpeedLimit.Text = FormatUtils.FormatSpeedButtonLabel(clean);
                _btnSpeedLimit.Invalidate();
            }
        }

        public void ApplyThemeMode(string mode)
        {
            string normalized = (!string.IsNullOrEmpty(mode) &&
                (mode.Equals("Light", StringComparison.OrdinalIgnoreCase) ||
                 mode.Equals("White", StringComparison.OrdinalIgnoreCase)))
                ? "Light"
                : "Dark";

            _config.ThemeMode = normalized;
            DarkTheme.SetTheme(normalized);
            StorageManager.SaveConfig(_config);

            if (_btnThemeToggle != null)
            {
                _btnThemeToggle.Text = DarkTheme.IsLightMode ? "White" : "Dark";
                _btnThemeToggle.IconName = DarkTheme.IsLightMode ? "sun" : "moon";
                _btnThemeToggle.IconColor = DarkTheme.IsLightMode ? DarkTheme.AccentWarn : DarkTheme.AccentCyan;
            }
            if (_picBrand != null)
            {
                _picBrand.BackColor = DarkTheme.BgCanvas;
                Image oldLogo = _picBrand.Image;
                _picBrand.Image = IconFactory.RenderLogoBitmap(26, DarkTheme.BgCanvas, DarkTheme.AccentCyan);
                if (oldLogo != null) oldLogo.Dispose();
            }

            DarkTheme.ApplyThemeToControlTree(this);
            if (_lblVersionFooter != null)
            {
                _lblVersionFooter.BackColor = DarkTheme.BgSurface;
                _lblVersionFooter.ForeColor = DarkTheme.TextMuted;
            }
            if (_btnChromeExtension != null)
            {
                _btnChromeExtension.BaseColor = DarkTheme.BgSurface;
                _btnChromeExtension.IconColor = DarkTheme.AccentCyan;
            }
            if (_btnSpeedLimit != null)
            {
                _btnSpeedLimit.BaseColor = DarkTheme.BgSurface;
                _btnSpeedLimit.IconColor = DarkTheme.AccentCyan;
            }
            if (_btnThemeToggle != null)
            {
                _btnThemeToggle.BaseColor = DarkTheme.BgSurface;
            }
            if (_lvDownloads != null)
            {
                _lvDownloads.BackColor = DarkTheme.BgCanvas;
            }
            if (_lblServerStatus != null)
            {
                _lblServerStatus.BackColor = DarkTheme.BgSurface;
                _lblServerStatus.ForeColor = !_registerBridge
                    ? DarkTheme.TextMuted
                    : (_apiServer != null ? DarkTheme.TextAccentSuccess : DarkTheme.TextAccentDanger);
            }
            DarkTheme.ApplyContextMenuTheme(_rowMenu);
            DarkTheme.ApplyContextMenuTheme(_speedMenu);
            DarkTheme.ApplyContextMenuTheme(_trayMenu);
            foreach (KeyValuePair<string, DownloadProgressForm> kv in _openDialogs)
            {
                if (kv.Value != null && !kv.Value.IsDisposed)
                {
                    DarkTheme.ApplyThemeToControlTree(kv.Value);
                }
            }
            foreach (KeyValuePair<string, CaptureConfirmDialog> kv in _openCaptureDialogs)
            {
                if (kv.Value != null && !kv.Value.IsDisposed)
                {
                    DarkTheme.ApplyThemeToControlTree(kv.Value);
                }
            }
        }

        private void InitializeTray()
        {
            _trayMenu = new ContextMenuStrip();
            IntPtr forceHandle = _trayMenu.Handle;

            _trayMenu.Items.Add("Open Hyperfetch", null, (s, e) => RestoreFromTray());
            _trayMenu.Items.Add("Add URL Download...", null, (s, e) =>
            {
                RestoreFromTray();
                ShowAddUrlDialog();
            });
            _trayMenu.Items.Add("Pause All Downloads", null, (s, e) => PauseAll());

            ToolStripMenuItem speedTray = new ToolStripMenuItem("Speed Limiter");
            int[] presets = new int[] { 0, 512, 1024, 2048, 5120, 10240 };
            foreach (int p in presets)
            {
                int cap = p;
                speedTray.DropDownItems.Add(cap == 0 ? "Unlimited" : FormatUtils.FormatSpeedLimitShort(cap), null, (s, e) => ApplySpeedLimit(cap));
            }
            _trayMenu.Items.Add(speedTray);

            _trayMenu.Items.Add("Switch Theme (Dark / White)", null, (s, e) =>
            {
                ApplyThemeMode(DarkTheme.IsLightMode ? "Dark" : "Light");
            });

            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add("Exit Hyperfetch", null, (s, e) => ExitApplication());
            DarkTheme.ApplyContextMenuTheme(_trayMenu);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = IconFactory.CreateSizedAppIcon(Math.Max(16, SystemInformation.SmallIconSize.Width), false);
            _trayIcon.Text = ClampTrayText("Hyperfetch - Ready (port " + _config.ServerPort + ")");
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += (s, e) => RestoreFromTray();
        }

        private static string ClampTrayText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "Hyperfetch";
            return text.Length > 63 ? text.Substring(0, 63) : text;
        }

        public void RestoreFromTray()
        {
            if (this.IsDisposed || this.Disposing) return;
            _trayWindowShown = true;
            this.ShowInTaskbar = true;
            this.Show();
            if (this.WindowState == FormWindowState.Minimized)
                this.WindowState = FormWindowState.Normal;
            DarkTheme.ApplyDwmWindowChrome(this);
            this.BringToFront();
            this.Activate();
            try { SetForegroundWindow(this.Handle); } catch { }
            if (_tableDirty) RefreshDownloadTable();
        }

        public void RegisterShowWindowWakeup(string eventName = AppConstants.ShowWindowEventName)
        {
            try
            {
                _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
                _showWindowWait = ThreadPool.RegisterWaitForSingleObject(
                    _showWindowEvent,
                    (state, timedOut) =>
                    {
                        if (timedOut || this.IsDisposed || !this.IsHandleCreated) return;
                        try
                        {
                            this.BeginInvoke(new Action(() => RestoreFromTray()));
                        }
                        catch { }
                    },
                    null,
                    -1,
                    false);
            }
            catch { }
        }

        private void StartLocalBridgeServer()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ExtensionRegistrar.InstallAndRegisterAll(StorageManager.BaseAppDir, true);
                }
                catch { }
            });

            try
            {
                _apiServer = new LocalApiServer(
                    _config.ServerPort,
                    payload =>
                    {
                        if (!_bridgeDispatcher.DispatchOrQueue(this, () => HandleBridgeCapture(payload)) && !this.IsDisposed)
                        {
                            BridgeDiagnostics.Log(
                                "capture_queued_before_handle",
                                payload != null ? payload.url : "",
                                payload != null ? payload.fileName : "");
                        }
                    },
                    () =>
                    {
                        List<object> downloads = BuildStatusList();
                        return new
                        {
                            ok = true,
                            app = "Hyperfetch",
                            version = AppConstants.Version,
                            port = _config.ServerPort,
                            activeDownloads = _runners.Count,
                            totalDownloads = downloads.Count,
                            speedLimitKbps = _config.SpeedLimitKbps,
                            themeMode = _config.ThemeMode,
                            capturedExtensions = _config.CapturedExtensions,
                            excludedHosts = _config.ExcludedHosts,
                            downloads = downloads
                        };
                    },
                    (id, action) =>
                    {
                        _bridgeDispatcher.DispatchOrQueue(this, () => HandleRemoteAction(id, action));
                    },
                    _config.BridgeAuthToken,
                    batch =>
                    {
                        _bridgeDispatcher.DispatchOrQueue(this, () => HandleBridgeBatchCapture(batch));
                    },
                    () => _config.ExcludedHosts);
                _apiServer.Start();
                _lblServerStatus.Text = "● Bridge 127.0.0.1:" + _config.ServerPort;
                _lblServerStatus.ForeColor = DarkTheme.TextAccentSuccess;
            }
            catch (Exception ex)
            {
                _lblServerStatus.Text = "Bridge error: " + ex.Message;
                _lblServerStatus.ForeColor = DarkTheme.TextAccentDanger;
            }
        }

        private void SyncClipboardListener()
        {
            if (!_registerBridge || this.IsDisposed || !this.IsHandleCreated) return;
            bool want = _config != null && _config.ClipboardMonitorEnabled;
            if (want && !_clipboardListenerActive)
            {
                try { _clipboardListenerActive = AddClipboardFormatListener(this.Handle); } catch { }
            }
            else if (!want && _clipboardListenerActive)
            {
                try { RemoveClipboardFormatListener(this.Handle); } catch { }
                _clipboardListenerActive = false;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SyncClipboardListener();
            int flushed = _bridgeDispatcher.Flush(this);
            if (flushed > 0)
            {
                BridgeDiagnostics.Log("bridge_flushed", "", "count=" + flushed);
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (_clipboardListenerActive && this.IsHandleCreated)
            {
                try { RemoveClipboardFormatListener(this.Handle); } catch { }
                _clipboardListenerActive = false;
            }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CLIPBOARDUPDATE && _registerBridge && _config != null && _config.ClipboardMonitorEnabled)
            {
                HandleClipboardUpdate();
            }
            base.WndProc(ref m);
        }

        private void HandleClipboardUpdate()
        {
            try
            {
                if (!Clipboard.ContainsText()) return;
                string txt = (Clipboard.GetText() ?? "").Trim();
                if (txt.Length == 0 || txt.Length > 2048 || txt == _lastClipboardUrl) return;
                if (!txt.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !txt.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                _lastClipboardUrl = txt;
                if (AppConfig.IsExcludedHost(txt, _config.ExcludedHosts)) return;

                string ext = Path.GetExtension(txt.Split('?')[0]).TrimStart('.').ToLowerInvariant();
                bool looksDownloadable = ShareResolverRegistry.IsShareUrl(txt) || HlsPlaylistParser.IsHlsUrl(txt) ||
                    (!string.IsNullOrEmpty(ext) && (_config.CapturedExtensions ?? "").IndexOf(ext, StringComparison.OrdinalIgnoreCase) >= 0);
                if (!looksDownloadable) return;

                HandleBridgeCapture(new CapturePayload { url = txt });
            }
            catch { }
        }

        private void HandleBridgeBatchCapture(BatchCapturePayload batch)
        {
            if (this.IsDisposed || this.Disposing || batch == null || batch.urls == null) return;
            for (int i = 0; i < batch.urls.Length; i++)
            {
                string raw = batch.urls[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string clean = raw.Trim();
                if (AppConfig.IsExcludedHost(clean, _config.ExcludedHosts)) continue;
                EnqueueCapturedDownloadAsync(
                    new CapturePayload
                    {
                        url = clean,
                        referer = batch.referer,
                        cookies = batch.cookies,
                        userAgent = batch.userAgent,
                        headers = batch.headers
                    },
                    i == 0 && _config.ShowProgressDialogOnCapture,
                    _config.AutoStartDownload,
                    null,
                    null,
                    null,
                    false);
            }
        }

        private List<object> BuildStatusList()
        {
            List<object> list = new List<object>();
            List<DownloadItem> snapshot;
            lock (_items)
            {
                snapshot = new List<DownloadItem>(_items);
            }
            foreach (DownloadItem d in snapshot)
            {
                List<object> segs = new List<object>();
                List<SegmentState> segSnap = DarkTheme.SnapshotSegments(d);
                for (int i = 0; i < segSnap.Count; i++)
                {
                    SegmentState s = segSnap[i];
                    segs.Add(new
                    {
                        Id = s.Id,
                        StartByte = s.StartByte,
                        CurrentByte = s.CurrentByte,
                        EndByte = s.EndByte,
                        Status = s.Status,
                        SpeedBps = s.SpeedBps
                    });
                }
                list.Add(new
                {
                    Id = d.Id,
                    FileName = d.FileName,
                    Url = d.Url,
                    Status = d.Status,
                    Category = d.Category,
                    TotalBytes = d.TotalBytes,
                    DownloadedBytes = d.DownloadedBytes,
                    ProgressPercent = Math.Round(d.ProgressPercent, 2),
                    SpeedBps = Math.Round(d.SpeedBps, 1),
                    MaxConnections = d.MaxConnections,
                    SupportsRange = d.SupportsRange,
                    ErrorMessage = d.ErrorMessage,
                    Sha256 = d.Sha256,
                    ExpectedHash = d.ExpectedHash,
                    RestartReason = d.RestartReason,
                    AdaptiveConnections = d.AdaptiveConnections,
                    Segments = segs
                });
            }
            return list;
        }

        private List<DownloadItem> SnapshotItems()
        {
            lock (_items)
            {
                return new List<DownloadItem>(_items);
            }
        }

        private DownloadItem FindItem(Predicate<DownloadItem> match)
        {
            lock (_items)
            {
                return _items.Find(match);
            }
        }

        private void SaveDownloadsSnapshot()
        {
            _savePending = false;
            Interlocked.Exchange(ref _lastDownloadsSaveMs, _saveClock.ElapsedMilliseconds);
            StorageManager.SaveDownloads(SnapshotItems());
        }

        private void SaveDownloadsSnapshotAsync(bool immediate)
        {
            long nowMs = _saveClock.ElapsedMilliseconds;
            long lastMs = Interlocked.Read(ref _lastDownloadsSaveMs);
            if (!immediate && (nowMs - lastMs) < 3000)
            {
                _savePending = true;
                return;
            }

            _savePending = false;
            Interlocked.Exchange(ref _lastDownloadsSaveMs, nowMs);
            if (Interlocked.CompareExchange(ref _asyncSaveInFlight, 1, 0) != 0)
            {
                _savePending = true;
                return;
            }

            List<DownloadItem> snapshot = SnapshotItems();
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    StorageManager.SaveDownloads(snapshot);
                }
                finally
                {
                    Interlocked.Exchange(ref _asyncSaveInFlight, 0);
                }
            });
        }

        private void HandleRemoteAction(string id, string action)
        {
            if (this.IsDisposed || this.Disposing) return;
            if (id == "global" && !string.IsNullOrEmpty(action))
            {
                if (action.StartsWith("limit:", StringComparison.OrdinalIgnoreCase))
                {
                    int kbps;
                    if (int.TryParse(action.Substring(6).Trim(), out kbps))
                    {
                        ApplySpeedLimit(kbps);
                    }
                }
                else if (action.StartsWith("theme:", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyThemeMode(action.Substring(6).Trim());
                }
                else if (action.Equals("show", StringComparison.OrdinalIgnoreCase))
                {
                    RestoreFromTray();
                }
                else if (action.Equals("quit", StringComparison.OrdinalIgnoreCase))
                {
                    ExitApplication();
                }
                return;
            }

            DownloadItem target = FindItem(x => x.Id == id);
            if (target == null) return;
            if (action == "toggle")
            {
                TogglePauseResume(target);
            }
            else if (action == "pause")
            {
                if (target.Status != DownloadStatus.Verifying)
                {
                    target.PausedByScheduler = false;
                    DownloadRunner r;
                    if (_runners.TryGetValue(target.Id, out r))
                    {
                        r.Pause();
                    }
                    else if (target.Status != DownloadStatus.Completed)
                    {
                        target.Status = DownloadStatus.Paused;
                        target.SpeedBps = 0;
                        SaveDownloadsSnapshotAsync(true);
                    }
                }
            }
            else if (action == "resume")
            {
                if (target.Status != DownloadStatus.Completed && target.Status != DownloadStatus.Verifying)
                    QueueOrStartItem(target);
            }
            else if (action == "delete")
            {
                DeleteItems(new List<DownloadItem> { target }, false);
                return;
            }
            _tableDirty = true;
            RefreshDownloadTable();
        }

        public DownloadItem EnqueueCapturedDownload(CapturePayload payload, bool showProgressDialog, bool autoStartOverride = true)
        {
            return EnqueueCapturedDownloadWithOptions(payload, showProgressDialog, autoStartOverride, null, null, null, false);
        }

        private void EnqueueCapturedDownloadAsync(
            CapturePayload payload,
            bool showProgressDialog,
            bool autoStartOverride,
            string customSaveDir,
            int? connectionsOverride,
            Point? anchorCenter,
            bool explicitStart = false)
        {
            if (payload == null || string.IsNullOrWhiteSpace(payload.url)) return;
            string cleanUrl = payload.url.Trim();
            if (AppConfig.IsExcludedHost(cleanUrl, _config.ExcludedHosts)) return;

            if (!payload.gofileResolved && ShareResolverRegistry.IsShareUrl(cleanUrl))
            {
                ResolveAndEnqueueGofileShareAsync(payload, showProgressDialog, autoStartOverride, customSaveDir, connectionsOverride, anchorCenter, explicitStart);
                return;
            }

            EnqueueCapturedDownloadWithOptions(payload, showProgressDialog, autoStartOverride, customSaveDir, connectionsOverride, anchorCenter, explicitStart);
        }

        private void HandleBridgeCapture(CapturePayload payload)
        {
            if (this.IsDisposed || this.Disposing) return;
            if (payload == null || string.IsNullOrWhiteSpace(payload.url)) return;
            string cleanUrl = payload.url.Trim();
            if (AppConfig.IsExcludedHost(cleanUrl, _config.ExcludedHosts))
            {
                BridgeDiagnostics.Log("capture_excluded", cleanUrl, payload.fileName);
                return;
            }

            if (_config.AskBeforeCapture)
            {
                DownloadItem activeDup = FindItem(x =>
                    (string.Equals(x.Url, cleanUrl, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(x.SourceUrl, cleanUrl, StringComparison.OrdinalIgnoreCase)) &&
                    (x.Status == "Downloading" || x.Status == "Connecting" || x.Status == "Verifying" || x.Status == "Queued"));
                if (activeDup != null)
                {
                    BridgeDiagnostics.Log("capture_dup_ignored", cleanUrl, activeDup.Status);
                    if (_config.ShowProgressDialogOnCapture) ShowDownloadProgressWindow(activeDup);
                    return;
                }

                CaptureConfirmDialog openConfirm;
                if (_openCaptureDialogs.TryGetValue(cleanUrl, out openConfirm) && openConfirm != null && !openConfirm.IsDisposed)
                {
                    openConfirm.BringToFront();
                    openConfirm.Activate();
                    try { SetForegroundWindow(openConfirm.Handle); } catch { }
                    return;
                }

                BridgeDiagnostics.Log("capture_confirm_shown", cleanUrl, payload.fileName);
                CaptureConfirmDialog confirm = new CaptureConfirmDialog(
                    payload,
                    _config.BaseDownloadDir,
                    _config.DefaultConnections,
                    _config,
                    (dlg, updatedPayload, saveDir, conns, startNow, autoNextTime) =>
                    {
                        if (autoNextTime)
                        {
                            _config.AskBeforeCapture = false;
                            StorageManager.SaveConfig(_config);
                        }
                        Point? anchor = startNow ? (Point?)dlg.DialogCenter : null;
                        EnqueueCapturedDownloadAsync(
                            updatedPayload,
                            startNow && _config.ShowProgressDialogOnCapture,
                            startNow,
                            saveDir,
                            conns,
                            anchor,
                            startNow);
                    });
                _openCaptureDialogs[cleanUrl] = confirm;
                confirm.FormClosed += (s, e) =>
                {
                    CaptureConfirmDialog cur;
                    if (_openCaptureDialogs.TryGetValue(cleanUrl, out cur) && object.ReferenceEquals(cur, confirm))
                    {
                        _openCaptureDialogs.Remove(cleanUrl);
                    }
                };
                confirm.Show();
                confirm.BringToFront();
                confirm.Activate();
                try { SetForegroundWindow(confirm.Handle); } catch { }
                return;
            }

            BridgeDiagnostics.Log("capture_auto_enqueued", cleanUrl, payload.fileName);
            EnqueueCapturedDownloadAsync(payload, _config.ShowProgressDialogOnCapture, true, null, null, null, false);
        }

        private DownloadItem EnqueueCapturedDownloadWithOptions(
            CapturePayload payload,
            bool showProgressDialog,
            bool autoStartOverride,
            string customSaveDir,
            int? connectionsOverride,
            Point? anchorCenter,
            bool explicitStart = false)
        {
            if (payload == null || string.IsNullOrWhiteSpace(payload.url)) return null;

            string cleanUrl = payload.url.Trim();

            if (AppConfig.IsExcludedHost(cleanUrl, _config.ExcludedHosts))
            {
                return null;
            }

            // A share page is a web page, not a file: resolve it into its real files
            // first, then queue each one with any required headers/cookies/digests.
            if (!payload.gofileResolved && ShareResolverRegistry.IsShareUrl(cleanUrl))
            {
                return EnqueueGofileShare(payload, showProgressDialog, autoStartOverride, customSaveDir, connectionsOverride, anchorCenter, explicitStart);
            }

            DownloadItem activeDup = FindItem(x =>
                (string.Equals(x.Url, cleanUrl, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(x.SourceUrl, cleanUrl, StringComparison.OrdinalIgnoreCase)) &&
                (x.Status == "Downloading" || x.Status == "Connecting" || x.Status == "Verifying" || x.Status == "Queued"));
            if (activeDup != null)
            {
                if (showProgressDialog) ShowDownloadProgressWindow(activeDup, anchorCenter);
                return activeDup;
            }

            DownloadItem completedDup = FindItem(x =>
            {
                if (!string.Equals(x.Url, cleanUrl, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(x.SourceUrl, cleanUrl, StringComparison.OrdinalIgnoreCase)) return false;
                if (x.Status != "Completed" || string.IsNullOrEmpty(x.CompletedAt)) return false;
                DateTime dt;
                if (!DateTime.TryParse(x.CompletedAt, out dt)) return false;
                return (DateTime.Now - dt).TotalSeconds < 10.0;
            });
            if (completedDup != null)
            {
                if (showProgressDialog) ShowDownloadProgressWindow(completedDup, anchorCenter);
                return completedDup;
            }

            bool isHls = HlsPlaylistParser.IsHlsUrl(cleanUrl);
            string fileName = payload.fileName;
            if (string.IsNullOrWhiteSpace(fileName))
            {
                Uri parsedUri;
                fileName = Uri.TryCreate(cleanUrl, UriKind.Absolute, out parsedUri)
                    ? DownloadRunner.ExtractFileNameFromUri(parsedUri)
                    : "download.bin";
            }
            fileName = FormatUtils.SanitizeFileName(fileName);
            if (isHls &&
                (fileName.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
                 fileName.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase)))
            {
                string hlsStem = Path.GetFileNameWithoutExtension(fileName);
                fileName = (string.IsNullOrWhiteSpace(hlsStem) ? "stream" : hlsStem) + ".ts";
            }
            string category = FormatUtils.GetCategory(fileName, _config);
            string catFolder = !string.IsNullOrWhiteSpace(customSaveDir)
                ? customSaveDir.Trim()
                : FormatUtils.ResolveCategoryFolder(category, _config);
            Directory.CreateDirectory(catFolder);

            string savePath = Path.Combine(catFolder, fileName);
            if (IsSavePathInUse(savePath))
            {
                string stem = Path.GetFileNameWithoutExtension(fileName);
                string ext = Path.GetExtension(fileName);
                for (int i = 1; i < 1000; i++)
                {
                    string cand = Path.Combine(catFolder, string.Format("{0} ({1}){2}", stem, i, ext));
                    if (!IsSavePathInUse(cand))
                    {
                        savePath = cand;
                        fileName = Path.GetFileName(cand);
                        break;
                    }
                }
            }

            DownloadItem item = new DownloadItem
            {
                Url = cleanUrl,
                SourceUrl = string.IsNullOrWhiteSpace(payload.sourceUrl) ? null : payload.sourceUrl.Trim(),
                FileName = fileName,
                SavePath = savePath,
                Category = category,
                TotalBytes = payload.fileSize > 0 ? payload.fileSize : 0,
                MaxConnections = connectionsOverride.HasValue ? Math.Max(1, Math.Min(32, connectionsOverride.Value)) : _config.DefaultConnections,
                UsePartFile = _config.UseTempPartFile,
                IsHlsStream = isHls
            };

            if (!string.IsNullOrWhiteSpace(payload.referer))
                item.Headers["Referer"] = payload.referer;
            if (!string.IsNullOrWhiteSpace(payload.cookies))
                item.Headers["Cookie"] = payload.cookies;
            if (!string.IsNullOrWhiteSpace(payload.userAgent))
                item.Headers["User-Agent"] = payload.userAgent;

            if (!string.IsNullOrWhiteSpace(payload.hash))
            {
                HashExpectation expected = HashExpectation.Parse(payload.hash, "user");
                if (expected != null)
                {
                    item.ExpectedHash = expected.ToStorageString();
                    item.ExpectedHashSource = "user";
                }
            }

            if (payload.headers != null)
            {
                foreach (KeyValuePair<string, string> kv in payload.headers)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        item.Headers[kv.Key] = kv.Value;
                }
            }

            lock (_items)
            {
                _items.Insert(0, item);
            }
            _tableDirty = true;

            bool shouldStart = explicitStart ? autoStartOverride : (_config.AutoStartDownload && autoStartOverride);
            if (shouldStart)
            {
                item.Status = "Queued";
                PumpDownloadQueue();
            }
            else
            {
                item.Status = "Paused";
            }

            if (showProgressDialog && autoStartOverride)
                ShowDownloadProgressWindow(item, anchorCenter);

            RefreshDownloadTable();
            SaveDownloadsSnapshotAsync(true);

            return item;
        }

        private static List<CapturePayload> BuildShareChildPayloads(CapturePayload payload, string shareUrl, ShareResolutionResult resolution)
        {
            List<CapturePayload> children = new List<CapturePayload>(resolution.Files.Count);
            foreach (ShareResolvedFile file in resolution.Files)
            {
                CapturePayload child = new CapturePayload
                {
                    url = file.DirectUrl,
                    fileName = file.Name,
                    fileSize = file.Size,
                    hash = file.Hash,
                    cookies = file.Cookies,
                    referer = file.Referer,
                    userAgent = file.UserAgent,
                    gofileResolved = true,
                    sourceUrl = shareUrl
                };
                if (payload.headers != null)
                    child.headers = new Dictionary<string, string>(payload.headers, StringComparer.OrdinalIgnoreCase);
                if (file.Headers != null && file.Headers.Count > 0)
                {
                    if (child.headers == null) child.headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, string> kv in file.Headers) child.headers[kv.Key] = kv.Value;
                }
                children.Add(child);
            }
            return children;
        }

        private void ResolveAndEnqueueGofileShareAsync(
            CapturePayload payload,
            bool showProgressDialog,
            bool autoStartOverride,
            string customSaveDir,
            int? connectionsOverride,
            Point? anchorCenter,
            bool explicitStart)
        {
            string shareUrl = payload.url.Trim();
            if (_lblBottomInfo != null)
            {
                _lblBottomInfo.Text = "Resolving share link...";
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                ShareResolutionResult resolution;
                try
                {
                    resolution = ShareResolverRegistry.Resolve(shareUrl, _config);
                    if (resolution == null || resolution.Files.Count == 0)
                        throw new InvalidOperationException("No downloadable files found.");
                }
                catch (Exception ex)
                {
                    BridgeDiagnostics.Log("share_resolve_failed", shareUrl, ex.Message);
                    ShowGofileFailure(shareUrl, ex.Message);
                    return;
                }

                BridgeDiagnostics.Log(
                    "share_resolved",
                    shareUrl,
                    (resolution.ResolverName ?? "Share") + " " + resolution.Files.Count.ToString() + " file(s)");

                if (this.IsDisposed || !this.IsHandleCreated) return;
                try
                {
                    this.BeginInvoke((Action)delegate
                    {
                        if (this.IsDisposed || this.Disposing) return;
                        EnqueueResolvedShareOnUi(payload, shareUrl, resolution, showProgressDialog, autoStartOverride, customSaveDir, connectionsOverride, anchorCenter, explicitStart);
                    });
                }
                catch { }
            });
        }

        private DownloadItem EnqueueResolvedShareOnUi(
            CapturePayload payload,
            string shareUrl,
            ShareResolutionResult resolution,
            bool showProgressDialog,
            bool autoStartOverride,
            string customSaveDir,
            int? connectionsOverride,
            Point? anchorCenter,
            bool explicitStart)
        {
            List<ShareResolvedFile> chosen = resolution.Files;
            string effectiveSaveDir = customSaveDir;

            if (chosen.Count > 1 && this.Visible && this.IsHandleCreated)
            {
                using (ShareFilePickerDialog picker = new ShareFilePickerDialog(resolution))
                {
                    if (picker.ShowDialog(this) != DialogResult.OK || picker.SelectedFiles.Count == 0)
                    {
                        UpdateBottomInspector();
                        return null;
                    }
                    chosen = picker.SelectedFiles;
                    if (picker.CreateFolderSubdir && !string.IsNullOrWhiteSpace(resolution.FolderName))
                    {
                        string root = !string.IsNullOrWhiteSpace(customSaveDir) ? customSaveDir.Trim() : _config.BaseDownloadDir;
                        effectiveSaveDir = Path.Combine(root, FormatUtils.SanitizeFileName(resolution.FolderName));
                    }
                }
            }

            ShareResolutionResult filteredRes = new ShareResolutionResult
            {
                ResolverName = resolution.ResolverName,
                SourceUrl = resolution.SourceUrl,
                FolderName = resolution.FolderName,
                Files = chosen
            };
            List<CapturePayload> children = BuildShareChildPayloads(payload, shareUrl, filteredRes);
            DownloadItem first = null;
            for (int i = 0; i < children.Count; i++)
            {
                DownloadItem item = EnqueueCapturedDownloadWithOptions(
                    children[i],
                    showProgressDialog && i == 0,
                    autoStartOverride,
                    effectiveSaveDir,
                    connectionsOverride,
                    anchorCenter,
                    explicitStart);
                if (item != null) item.ResolverName = resolution.ResolverName;
                if (first == null) first = item;
            }
            return first;
        }

        /// <summary>
        /// Expands one share page into queue items synchronously (used by tests & non-interactive enqueue).
        /// </summary>
        private DownloadItem EnqueueGofileShare(
            CapturePayload payload,
            bool showProgressDialog,
            bool autoStartOverride,
            string customSaveDir,
            int? connectionsOverride,
            Point? anchorCenter,
            bool explicitStart)
        {
            string shareUrl = payload.url.Trim();
            ShareResolutionResult resolution;
            try
            {
                resolution = ShareResolverRegistry.Resolve(shareUrl, _config);
                if (resolution == null || resolution.Files.Count == 0)
                    throw new InvalidOperationException("No downloadable files found.");
            }
            catch (Exception ex)
            {
                BridgeDiagnostics.Log("share_resolve_failed", shareUrl, ex.Message);
                ShowGofileFailure(shareUrl, ex.Message);
                return null;
            }

            BridgeDiagnostics.Log(
                "share_resolved",
                shareUrl,
                (resolution.ResolverName ?? "Share") + " " + resolution.Files.Count.ToString() + " file(s)");

            return EnqueueResolvedShareOnUi(payload, shareUrl, resolution, showProgressDialog, autoStartOverride, customSaveDir, connectionsOverride, anchorCenter, explicitStart);
        }

        /// <summary>A failed resolution is a message the user must read, not a silent no-op.</summary>
        private void ShowGofileFailure(string shareUrl, string message)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                IShareResolver matched = ShareResolverRegistry.TryGetResolver(shareUrl);
                string providerName = matched != null && !string.IsNullOrEmpty(matched.Name) ? matched.Name : "Share";
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed || Disposing) return;
                    UpdateBottomInspector();
                    MessageBox.Show(
                        this,
                        message,
                        providerName + " link could not be resolved",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                });
            }
            catch { }
        }

        private bool IsSavePathInUse(string candidatePath)
        {
            if (File.Exists(candidatePath) || File.Exists(candidatePath + ".hfpart")) return true;
            List<DownloadItem> snapshot = SnapshotItems();
            foreach (DownloadItem existing in snapshot)
            {
                if (existing == null || string.IsNullOrEmpty(existing.SavePath)) continue;
                if (existing.Status != "Completed" &&
                    string.Equals(existing.SavePath, candidatePath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public void PumpDownloadQueue()
        {
            if (this.IsDisposed || this.Disposing) return;
            bool allowSched;
            int schedLimit;
            DownloadScheduler.Evaluate(_config, DateTime.Now, out allowSched, out schedLimit);
            if (!allowSched) return;

            int cap = Math.Max(1, _config.MaxConcurrentDownloads <= 0 ? 3 : _config.MaxConcurrentDownloads);
            while (_runners.Count < cap)
            {
                DownloadItem next = null;
                lock (_items)
                {
                    // Iterate from tail (oldest inserted) to head (newest at index 0) so equal-priority items run FIFO.
                    for (int i = _items.Count - 1; i >= 0; i--)
                    {
                        DownloadItem cand = _items[i];
                        if (cand == null || cand.Status != DownloadStatus.Queued || _runners.ContainsKey(cand.Id)) continue;
                        if (next == null || cand.Priority > next.Priority)
                        {
                            next = cand;
                        }
                    }
                }
                if (next == null) break;
                StartOrResumeItem(next);
            }
        }

        private void ResumeTransientErroredItems()
        {
            if (this.IsDisposed || this.Disposing) return;
            bool anyQueued = false;
            lock (_items)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    DownloadItem it = _items[i];
                    if (it != null && it.Status == "Error" && !string.IsNullOrEmpty(it.ErrorMessage) &&
                        (it.ErrorMessage.IndexOf("Connection failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         it.ErrorMessage.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        it.Status = "Queued";
                        it.ErrorMessage = null;
                        anyQueued = true;
                    }
                }
            }
            if (anyQueued) PumpDownloadQueue();
        }

        private void StartOrResumeItem(DownloadItem item)
        {
            if (item == null || item.Status == "Completed" || item.Status == "Verifying") return;
            _hadActiveQueueWork = true;
            _powerActionTriggered = false;
            DownloadRunner existing;
            if (_runners.TryGetValue(item.Id, out existing))
            {
                if (existing.IsRunning)
                {
                    if (!existing.PauseRequested)
                        return;

                    lock (_pendingRestarts)
                    {
                        if (!_pendingRestarts.Add(item.Id)) return;
                    }
                    System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            existing.WaitUntilStopped(5000);
                        }
                        finally
                        {
                            lock (_pendingRestarts) { _pendingRestarts.Remove(item.Id); }
                        }
                        if (!this.IsDisposed && !this.Disposing && this.IsHandleCreated)
                        {
                            try
                            {
                                this.BeginInvoke(new Action(() =>
                                {
                                    if (this.IsDisposed || this.Disposing) return;
                                    DownloadItem stillPresent = FindItem(x => x.Id == item.Id);
                                    if (stillPresent != null && stillPresent.Status != DownloadStatus.Completed && stillPresent.Status != DownloadStatus.Verifying)
                                    {
                                        QueueOrStartItem(stillPresent);
                                    }
                                }));
                            }
                            catch { }
                        }
                    });
                    return;
                }

                if (((ICollection<KeyValuePair<string, DownloadRunner>>)_runners).Remove(
                    new KeyValuePair<string, DownloadRunner>(item.Id, existing)))
                {
                    try { existing.Dispose(); } catch { }
                }
            }

            DownloadRunner runner = null;
            runner = new DownloadRunner(item, updated =>
            {
                bool terminalOrPaused = (updated.Status != DownloadStatus.Downloading && updated.Status != DownloadStatus.Connecting && updated.Status != DownloadStatus.Verifying);
                if (terminalOrPaused)
                {
                    if (((ICollection<KeyValuePair<string, DownloadRunner>>)_runners).Remove(
                        new KeyValuePair<string, DownloadRunner>(updated.Id, runner)))
                    {
                        try { runner.Dispose(); } catch { }
                    }
                    if (!this.IsDisposed && !this.Disposing && this.IsHandleCreated)
                    {
                        try
                        {
                            this.BeginInvoke(new Action(() =>
                            {
                                if (this.IsDisposed || this.Disposing) return;
                                PumpDownloadQueue();
                            }));
                        }
                        catch { }
                    }
                }
                if (updated.Status == DownloadStatus.Completed && !updated.PostActionsCompleted)
                {
                    updated.PostActionsCompleted = true;
                    PostDownloadRunner.RunPostDownloadAsync(updated, _config, changed =>
                    {
                        _tableDirty = true;
                        SaveDownloadsSnapshotAsync(false);
                    });

                    bool shouldShow = false;
                    lock (_completionPopupsShown)
                    {
                        if (!_completionPopupsShown.Contains(updated.Id))
                        {
                            _completionPopupsShown.Add(updated.Id);
                            shouldShow = _config.ShowCompletionPopup;
                        }
                    }

                    if (shouldShow && this.IsHandleCreated && !this.IsDisposed)
                    {
                        try
                        {
                            this.BeginInvoke(new Action(() =>
                            {
                                if (this.IsDisposed || this.Disposing) return;
                                ShowDownloadProgressWindow(updated);
                            }));
                        }
                        catch { }
                    }
                }
                _tableDirty = true;
                if (terminalOrPaused)
                {
                    SaveDownloadsSnapshotAsync(true);
                }
                else if (updated.Status == DownloadStatus.Downloading || updated.Status == DownloadStatus.Verifying)
                {
                    SaveDownloadsSnapshotAsync(false);
                }
            });

            item.PausedByScheduler = false;
            item.Status = DownloadStatus.Connecting;
            _runners[item.Id] = runner;
            runner.Start();
            _tableDirty = true;
        }

        private void QueueOrStartItem(DownloadItem item)
        {
            if (item == null || item.Status == DownloadStatus.Completed || item.Status == DownloadStatus.Verifying) return;
            item.PausedByScheduler = false;
            int cap = Math.Max(1, _config != null && _config.MaxConcurrentDownloads > 0 ? _config.MaxConcurrentDownloads : 3);
            bool allowSched = true;
            int schedLimit;
            if (_config != null) DownloadScheduler.Evaluate(_config, DateTime.Now, out allowSched, out schedLimit);
            if (!allowSched || (_runners.Count >= cap && !_runners.ContainsKey(item.Id)))
            {
                item.Status = DownloadStatus.Queued;
                item.SpeedBps = 0;
                _tableDirty = true;
                SaveDownloadsSnapshotAsync(true);
                if (allowSched) PumpDownloadQueue();
                return;
            }
            StartOrResumeItem(item);
        }

        private void TogglePauseResume(DownloadItem item)
        {
            if (item == null || item.Status == DownloadStatus.Verifying) return;
            DownloadRunner runner;
            if (_runners.TryGetValue(item.Id, out runner) && runner.IsRunning)
            {
                if (!runner.PauseRequested)
                {
                    item.PausedByScheduler = false;
                    runner.Pause();
                }
                else
                {
                    QueueOrStartItem(item);
                }
            }
            else if (item.Status == DownloadStatus.Queued)
            {
                item.PausedByScheduler = false;
                item.Status = DownloadStatus.Paused;
                item.SpeedBps = 0;
                _tableDirty = true;
                SaveDownloadsSnapshotAsync(true);
            }
            else if (item.Status != DownloadStatus.Completed)
            {
                QueueOrStartItem(item);
            }
        }

        private Point? GetPreferredPopupAnchor()
        {
            if (this.Visible && this.WindowState != FormWindowState.Minimized && this.Location.X > -1000 && this.Location.Y > -1000)
                return new Point(this.Left + (this.Width / 2), this.Top + (this.Height / 2));
            return null;
        }

        private void ShowDownloadProgressWindow(DownloadItem item)
        {
            ShowDownloadProgressWindow(item, GetPreferredPopupAnchor());
        }

        private void ShowDownloadProgressWindow(DownloadItem item, Point? anchorCenter)
        {
            if (item == null || this.IsDisposed || this.Disposing) return;
            DownloadProgressForm existing;
            if (_openDialogs.TryGetValue(item.Id, out existing) && existing != null && !existing.IsDisposed)
            {
                if (existing.WindowState == FormWindowState.Minimized)
                    existing.WindowState = FormWindowState.Normal;
                existing.Show();
                existing.BringToFront();
                existing.Activate();
                return;
            }

            DownloadProgressForm dlg = new DownloadProgressForm(item, TogglePauseResume, anchorCenter ?? GetPreferredPopupAnchor());
            _openDialogs[item.Id] = dlg;
            dlg.FormClosed += (s, e) =>
            {
                DownloadProgressForm cur;
                if (_openDialogs.TryGetValue(item.Id, out cur) && object.ReferenceEquals(cur, dlg))
                {
                    _openDialogs.Remove(item.Id);
                }
            };
            dlg.Show();
            dlg.BringToFront();
            dlg.Activate();
        }

        private bool MatchesSelectedCategory(DownloadItem item)
        {
            if (!string.IsNullOrEmpty(_searchQuery))
            {
                bool matchName = !string.IsNullOrEmpty(item.FileName) &&
                    item.FileName.IndexOf(_searchQuery, StringComparison.OrdinalIgnoreCase) >= 0;
                bool matchUrl = !string.IsNullOrEmpty(item.Url) &&
                    item.Url.IndexOf(_searchQuery, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!matchName && !matchUrl) return false;
            }

            if (_selectedCategory == "All Downloads") return true;
            if (_selectedCategory == "Unfinished") return item.Status != "Completed";
            if (_selectedCategory == "Finished") return item.Status == "Completed";
            return string.Equals(item.Category, _selectedCategory, StringComparison.OrdinalIgnoreCase);
        }

        private static string FormatRelativeAddedTime(string addedAt)
        {
            if (string.IsNullOrEmpty(addedAt)) return "Just now";
            DateTime dt;
            if (!DateTime.TryParse(addedAt, out dt)) return addedAt;
            TimeSpan diff = DateTime.Now - dt;
            if (diff.TotalSeconds < 60) return "Just now";
            if (diff.TotalMinutes < 60) return ((int)diff.TotalMinutes) + " mins ago";
            if (diff.TotalHours < 24) return ((int)diff.TotalHours) + " hours ago";
            if (diff.TotalDays < 30) return ((int)diff.TotalDays) + " days ago";
            return dt.ToString("yyyy-MM-dd");
        }

        private void OnDownloadColumnHeaderClicked(int col)
        {
            if (_sortColumn == col)
                _sortAscending = !_sortAscending;
            else
            {
                _sortColumn = col;
                _sortAscending = true;
            }
            if (_lvDownloads != null)
            {
                _lvDownloads.SortColumn = _sortColumn;
                _lvDownloads.SortAscending = _sortAscending;
            }
            RefreshDownloadTable();
        }

        private int CompareDownloadItems(DownloadItem a, DownloadItem b)
        {
            if (a == null || b == null) return 0;
            int cmp = 0;
            switch (_sortColumn)
            {
                case 0: cmp = string.Compare(a.FileName ?? "", b.FileName ?? "", StringComparison.OrdinalIgnoreCase); break;
                case 1: cmp = a.TotalBytes.CompareTo(b.TotalBytes); break;
                case 2: cmp = string.Compare(a.Status ?? "", b.Status ?? "", StringComparison.OrdinalIgnoreCase); break;
                case 3: cmp = a.ProgressPercent.CompareTo(b.ProgressPercent); break;
                case 4: cmp = a.SpeedBps.CompareTo(b.SpeedBps); break;
                case 5:
                    long remA = Math.Max(0L, a.TotalBytes - a.DownloadedBytes);
                    long remB = Math.Max(0L, b.TotalBytes - b.DownloadedBytes);
                    double etaA = a.SpeedBps > 1 ? remA / a.SpeedBps : double.MaxValue;
                    double etaB = b.SpeedBps > 1 ? remB / b.SpeedBps : double.MaxValue;
                    cmp = etaA.CompareTo(etaB);
                    break;
                case 6: cmp = a.MaxConnections.CompareTo(b.MaxConnections); break;
                case 7: cmp = string.Compare(a.AddedAt ?? "", b.AddedAt ?? "", StringComparison.OrdinalIgnoreCase); break;
            }
            return _sortAscending ? cmp : -cmp;
        }

        private void RefreshDownloadTable()
        {
            if (this.IsDisposed) return;

            List<DownloadItem> currentSels = GetSelectedDownloads();
            HashSet<string> selectedIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < currentSels.Count; i++) selectedIds.Add(currentSels[i].Id);

            List<DownloadItem> snapshot = SnapshotItems();
            List<DownloadItem> filtered = new List<DownloadItem>(snapshot.Count);
            foreach (DownloadItem it in snapshot)
            {
                if (MatchesSelectedCategory(it))
                    filtered.Add(it);
            }
            if (_sortColumn >= 0)
            {
                filtered.Sort(CompareDownloadItems);
            }

            _lvDownloads.BeginUpdate();
            while (_lvDownloads.Items.Count < filtered.Count)
            {
                LVItem lvi = new LVItem("");
                for (int c = 1; c < 8; c++) LVSubItemHelper.AddSubItem(lvi, "");
                _lvDownloads.Items.Add(lvi);
            }
            while (_lvDownloads.Items.Count > filtered.Count)
            {
                _lvDownloads.Items.RemoveAt(_lvDownloads.Items.Count - 1);
            }

            for (int i = 0; i < filtered.Count; i++)
            {
                DownloadItem d = filtered[i];
                LVItem row = _lvDownloads.Items[i];
                row.Tag = d;

                long rem = Math.Max(0L, d.TotalBytes - d.DownloadedBytes);
                string sizeStr = d.TotalBytes > 0
                    ? (d.Status == "Completed"
                        ? FormatUtils.FormatBytes(d.TotalBytes)
                        : string.Format("{0} / {1}", FormatUtils.FormatBytes(d.DownloadedBytes), FormatUtils.FormatBytes(d.TotalBytes)))
                    : FormatUtils.FormatBytes(d.DownloadedBytes);
                string speedStr = FormatUtils.FormatSpeed(d.SpeedBps);
                string etaFmt = FormatUtils.FormatEta(rem, d.SpeedBps);
                string etaStr = d.Status == DownloadStatus.Completed
                    ? ""
                    : (d.Status == DownloadStatus.Verifying
                        ? "Checking..."
                        : (d.SpeedBps > 1.0 && etaFmt != "--" ? etaFmt + " left" : ""));
                List<SegmentState> segSnap = DarkTheme.SnapshotSegments(d);
                int maxConn = Math.Max(1, d.MaxConnections);
                string segStr;
                if (segSnap.Count > 0)
                    segStr = segSnap.Count + "/" + Math.Max(segSnap.Count, maxConn);
                else if (d.Status == DownloadStatus.Completed)
                    segStr = d.SupportsRange ? (maxConn + "/" + maxConn) : "1/1";
                else if (!d.SupportsRange || d.IsHlsStream)
                    segStr = "1/1";
                else
                    segStr = "0/" + maxConn;

                SetSubItem(row, 0, d.FileName);
                SetSubItem(row, 1, sizeStr);
                SetSubItem(row, 2, d.Status);
                SetSubItem(row, 3, string.Format("{0:0.0}%", d.ProgressPercent));
                SetSubItem(row, 4, speedStr);
                SetSubItem(row, 5, etaStr);
                SetSubItem(row, 6, segStr);
                SetSubItem(row, 7, FormatRelativeAddedTime(d.AddedAt));

                bool wantSel = selectedIds.Contains(d.Id);
                if (row.Selected != wantSel)
                    row.Selected = wantSel;
            }
            _lvDownloads.EndUpdate();

            if (_lstCategories != null)
                _lstCategories.SetCounts(BuildQueueCounts(snapshot));

            _tableDirty = false;
            _idleTickCounter = 0;
            UpdateBottomInspector(snapshot);
        }

        private Dictionary<string, int> BuildQueueCounts(List<DownloadItem> snapshot)
        {
            foreach (string category in AppConstants.QueueCategories) _queueCounts[category] = 0;

            foreach (DownloadItem item in snapshot)
            {
                _queueCounts["All Downloads"] = _queueCounts["All Downloads"] + 1;
                if (item.Status == "Completed") _queueCounts["Finished"] = _queueCounts["Finished"] + 1;
                else _queueCounts["Unfinished"] = _queueCounts["Unfinished"] + 1;

                if (!string.IsNullOrEmpty(item.Category) && _queueCounts.ContainsKey(item.Category))
                    _queueCounts[item.Category] = _queueCounts[item.Category] + 1;
            }

            return _queueCounts;
        }

        private static void SetSubItem(LVItem row, int idx, string val)
        {
            string safe = val ?? "";
            if (row.SubItems[idx].Text != safe)
                row.SubItems[idx].Text = safe;
        }

        private void OnUiTimerTick()
        {
            List<DownloadItem> snapshot = SnapshotItems();
            double totalSpeed = 0;
            int activeCount = 0;
            int queuedCount = 0;
            long sumDownloaded = 0;
            long sumTotal = 0;
            foreach (DownloadItem d in snapshot)
            {
                if (d.Status == "Downloading" || d.Status == "Connecting" || d.Status == "Verifying")
                {
                    activeCount++;
                    totalSpeed += d.SpeedBps;
                    if (d.TotalBytes > 0)
                    {
                        sumDownloaded += Math.Min(d.TotalBytes, d.DownloadedBytes);
                        sumTotal += d.TotalBytes;
                    }
                }
                else if (d.Status == "Queued")
                {
                    queuedCount++;
                }
            }

            if (_registerBridge && _config != null)
            {
                bool allowSched;
                int schedCap;
                DownloadScheduler.Evaluate(_config, DateTime.Now, out allowSched, out schedCap);
                if (GlobalSpeedLimiter.LimitKbps != schedCap)
                    GlobalSpeedLimiter.SetLimitKbps(schedCap);

                if (_config.SchedulerEnabled)
                {
                    if (!allowSched && activeCount > 0)
                    {
                        PauseActiveForScheduler();
                    }
                    else if (allowSched)
                    {
                        bool wokeScheduled = false;
                        lock (_items)
                        {
                            for (int i = 0; i < _items.Count; i++)
                            {
                                DownloadItem sit = _items[i];
                                if (sit != null && sit.PausedByScheduler && sit.Status == DownloadStatus.Paused)
                                {
                                    sit.PausedByScheduler = false;
                                    sit.Status = DownloadStatus.Queued;
                                    wokeScheduled = true;
                                }
                            }
                        }
                        if (wokeScheduled || queuedCount > 0)
                        {
                            PumpDownloadQueue();
                        }
                    }
                }
            }

            if (_taskbarProgress != null && this.IsHandleCreated && this.Visible)
            {
                if (activeCount > 0 && sumTotal > 0)
                    _taskbarProgress.UpdateProgress(this.Handle, (ulong)sumDownloaded, (ulong)sumTotal, TaskbarProgressState.Normal);
                else if (activeCount > 0)
                    _taskbarProgress.UpdateProgress(this.Handle, 0, 0, TaskbarProgressState.Indeterminate);
                else
                    _taskbarProgress.UpdateProgress(this.Handle, 0, 0, TaskbarProgressState.NoProgress);
            }

            if (_hadActiveQueueWork && activeCount == 0 && queuedCount == 0 && !_powerActionTriggered)
            {
                _hadActiveQueueWork = false;
                if (_registerBridge && _config != null && !string.IsNullOrEmpty(_config.PostQueueAction) &&
                    !string.Equals(_config.PostQueueAction, "None", StringComparison.OrdinalIgnoreCase))
                {
                    _powerActionTriggered = true;
                    string powerAct = _config.PostQueueAction;
                    try
                    {
                        using (ShutdownCountdownDialog cd = new ShutdownCountdownDialog(powerAct))
                        {
                            if (cd.ShowDialog(this) == DialogResult.OK)
                                PostDownloadRunner.ExecutePowerAction(powerAct);
                        }
                    }
                    catch { }
                }
            }

            if (_apiServer != null && (activeCount > 0 || _tableDirty))
            {
                _apiServer.BroadcastStatus();
            }

            if (_trayIcon != null)
            {
                string tip = activeCount > 0
                    ? string.Format("Hyperfetch: {0} active ({1})", activeCount, FormatUtils.FormatSpeed(totalSpeed))
                    : "Hyperfetch - Ready (port " + _config.ServerPort + ")";
                string clamped = ClampTrayText(tip);
                if (_trayIcon.Text != clamped) _trayIcon.Text = clamped;
            }

            if (_savePending && (_saveClock.ElapsedMilliseconds - Interlocked.Read(ref _lastDownloadsSaveMs)) >= 3000)
            {
                SaveDownloadsSnapshotAsync(true);
            }

            if (!this.Visible || this.WindowState == FormWindowState.Minimized)
            {
                if (activeCount > 0) _tableDirty = true;
                return;
            }

            if (_tableDirty || activeCount > 0 || ++_idleTickCounter >= 75)
            {
                RefreshDownloadTable();
            }

            if (_lblActiveCount != null)
            {
                string speedDisplay = activeCount > 0 ? FormatUtils.FormatSpeed(totalSpeed) : "0.00 MB/s";
                string actStr = string.Format("≣ {0}   ↓ {1}", snapshot.Count, speedDisplay);
                if (_lblActiveCount.Text != actStr) _lblActiveCount.Text = actStr;
                Color actCol = activeCount > 0 ? DarkTheme.AccentOnSurface : DarkTheme.TextSecondary;
                if (_lblActiveCount.ForeColor != actCol) _lblActiveCount.ForeColor = actCol;
            }
        }

        private DownloadItem GetSelectedDownload()
        {
            List<LVItem> sel = _lvDownloads.SelectedItems;
            if (sel.Count == 0) return null;
            return sel[0].Tag as DownloadItem;
        }

        private List<DownloadItem> GetSelectedDownloads()
        {
            List<LVItem> sel = _lvDownloads.SelectedItems;
            List<DownloadItem> list = new List<DownloadItem>(sel.Count);
            for (int i = 0; i < sel.Count; i++)
            {
                DownloadItem d = sel[i].Tag as DownloadItem;
                if (d != null) list.Add(d);
            }
            return list;
        }

        private void UpdateBottomInspector()
        {
            UpdateBottomInspector(null);
        }

        private void UpdateBottomInspector(List<DownloadItem> snapshot)
        {
            DownloadItem sel = GetSelectedDownload();
            if (sel == null)
            {
                if (snapshot == null) snapshot = SnapshotItems();
                if (snapshot.Count > 0) sel = snapshot[0];
            }

            if (sel != null)
            {
                string info = string.Format(
                    "{0}  ·  {1:0.0}% ({2} / {3})",
                    sel.FileName,
                    sel.ProgressPercent,
                    FormatUtils.FormatBytes(sel.DownloadedBytes),
                    FormatUtils.FormatBytes(sel.TotalBytes));
                if (_lblBottomInfo.Text != info) _lblBottomInfo.Text = info;
                _bottomSegBar.SetItem(sel);
            }
            else
            {
                const string emptyMsg = "Queue empty. Click 'Add URL' or capture any link in Chrome.";
                if (_lblBottomInfo.Text != emptyMsg) _lblBottomInfo.Text = emptyMsg;
                _bottomSegBar.SetItem(null);
            }
        }

        private void ResumeSelected()
        {
            List<DownloadItem> sels = GetSelectedDownloads();
            foreach (DownloadItem sel in sels)
            {
                if (sel != null && sel.Status != DownloadStatus.Completed && sel.Status != DownloadStatus.Verifying)
                    QueueOrStartItem(sel);
            }
        }

        private void PauseSelected()
        {
            List<DownloadItem> sels = GetSelectedDownloads();
            if (sels.Count == 0) return;
            foreach (DownloadItem sel in sels)
            {
                if (sel != null && sel.Status != DownloadStatus.Completed && sel.Status != DownloadStatus.Verifying)
                {
                    sel.PausedByScheduler = false;
                    DownloadRunner runner;
                    if (_runners.TryGetValue(sel.Id, out runner))
                    {
                        runner.Pause();
                    }
                    else
                    {
                        sel.Status = DownloadStatus.Paused;
                        sel.SpeedBps = 0;
                    }
                }
            }
            SaveDownloadsSnapshot();
            RefreshDownloadTable();
        }

        private void PauseActiveForScheduler()
        {
            foreach (KeyValuePair<string, DownloadRunner> kv in _runners)
            {
                DownloadItem target = FindItem(x => x.Id == kv.Key);
                if (target != null) target.PausedByScheduler = true;
                kv.Value.Pause();
            }
            SaveDownloadsSnapshotAsync(true);
            if (!this.IsDisposed && !this.Disposing)
                RefreshDownloadTable();
        }

        private void PauseAll()
        {
            lock (_items)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    DownloadItem it = _items[i];
                    if (it == null) continue;
                    it.PausedByScheduler = false;
                    if (it.Status == DownloadStatus.Queued)
                    {
                        it.Status = DownloadStatus.Paused;
                        it.SpeedBps = 0;
                    }
                }
            }
            foreach (KeyValuePair<string, DownloadRunner> kv in _runners)
            {
                kv.Value.Pause();
            }
            SaveDownloadsSnapshot();
            if (!this.IsDisposed && !this.Disposing)
                RefreshDownloadTable();
        }

        private void DeleteItems(List<DownloadItem> targets, bool deleteFilesOnDisk)
        {
            if (targets == null || targets.Count == 0) return;
            foreach (DownloadItem target in targets)
            {
                if (target == null) continue;
                DownloadRunner removed;
                if (_runners.TryRemove(target.Id, out removed))
                {
                    removed.Pause();
                    removed.WaitUntilStopped(1500);
                    try { removed.Dispose(); } catch { }
                }

                DownloadProgressForm openForm;
                if (_openDialogs.TryGetValue(target.Id, out openForm) && openForm != null && !openForm.IsDisposed)
                {
                    try { openForm.Close(); } catch { }
                    try { openForm.Dispose(); } catch { }
                }
                _openDialogs.Remove(target.Id);

                lock (_completionPopupsShown)
                {
                    _completionPopupsShown.Remove(target.Id);
                }

                if (deleteFilesOnDisk)
                    StorageManager.DeleteDownloadFilesOnDisk(target);
                else
                    StorageManager.DeleteItemMeta(target);

                lock (_items) { _items.Remove(target); }
            }
            SaveDownloadsSnapshot();
            RefreshDownloadTable();
            PumpDownloadQueue();
        }

        private void DeleteSelected()
        {
            DeleteSelectedWithPrompt(false);
        }

        private void DeleteSelectedWithPrompt(bool defaultDeleteDisk)
        {
            List<DownloadItem> sels = GetSelectedDownloads();
            if (sels.Count == 0) return;
            if (!this.Visible || !this.IsHandleCreated)
            {
                DeleteItems(sels, defaultDeleteDisk);
                return;
            }
            using (DeleteConfirmDialog dlg = new DeleteConfirmDialog(sels.Count, sels[0].FileName, defaultDeleteDisk))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Choice != DeleteChoice.Cancel)
                {
                    DeleteItems(sels, dlg.Choice == DeleteChoice.ListAndDisk);
                }
            }
        }

        private void ClearByStatus(string status)
        {
            List<DownloadItem> matches = new List<DownloadItem>();
            lock (_items)
            {
                foreach (DownloadItem it in _items)
                {
                    if (it != null && string.Equals(it.Status, status, StringComparison.OrdinalIgnoreCase))
                        matches.Add(it);
                }
            }
            if (matches.Count > 0) DeleteItems(matches, false);
        }

        private void RefreshSelectedLink()
        {
            DownloadItem sel = GetSelectedDownload();
            if (sel == null) return;
            using (RefreshLinkDialog dlg = new RefreshLinkDialog(sel, _config))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    DownloadRunner r;
                    if (_runners.TryGetValue(sel.Id, out r) && r.IsRunning)
                    {
                        r.Pause();
                        r.WaitUntilStopped(1500);
                    }
                    sel.Url = dlg.NewUrl;
                    if (sel.Headers == null) sel.Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrEmpty(dlg.NewReferer)) sel.Headers["Referer"] = dlg.NewReferer;
                    if (!string.IsNullOrEmpty(dlg.NewCookies)) sel.Headers["Cookie"] = dlg.NewCookies;
                    sel.ErrorMessage = null;
                    sel.RestartReason = "Download address refreshed by user.";
                    StorageManager.SaveItemMeta(sel);
                    StartOrResumeItem(sel);
                    RefreshDownloadTable();
                }
            }
        }

        private void RedownloadSelected()
        {
            DownloadItem sel = GetSelectedDownload();
            if (sel == null) return;
            DownloadRunner r;
            if (_runners.TryRemove(sel.Id, out r))
            {
                r.Pause();
                r.WaitUntilStopped(1500);
                try { r.Dispose(); } catch { }
            }
            StorageManager.DeleteDownloadFilesOnDisk(sel);
            sel.Segments = new List<SegmentState>();
            sel.DownloadedBytes = 0;
            sel.Sha256 = null;
            sel.ErrorMessage = null;
            sel.RestartReason = null;
            sel.ActiveSeconds = 0;
            StartOrResumeItem(sel);
            RefreshDownloadTable();
        }

        private void VerifySelectedIntegrity()
        {
            DownloadItem sel = GetSelectedDownload();
            if (sel == null) return;
            string path = File.Exists(sel.SavePath) ? sel.SavePath : (File.Exists(sel.PartFilePath) ? sel.PartFilePath : null);
            if (path == null)
            {
                MessageBox.Show(this, "File not found on disk yet.", "Verify Integrity - Hyperfetch", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            HashExpectation exp = HashExpectation.Parse(sel.ExpectedHash, string.IsNullOrEmpty(sel.ExpectedHashSource) ? "user" : sel.ExpectedHashSource);
            System.Threading.Tasks.Task.Run(() =>
            {
                string sha, prob;
                bool ok = FileHasher.ComputeSha256AndVerify(path, exp, out sha, out prob);
                if (!string.IsNullOrEmpty(sha)) sel.Sha256 = sha;
                if (!this.IsDisposed && this.IsHandleCreated)
                {
                    try
                    {
                        this.BeginInvoke((Action)delegate
                        {
                            if (this.IsDisposed || this.Disposing) return;
                            SaveDownloadsSnapshotAsync(true);
                            MessageBox.Show(
                                this,
                                ok ? ("SHA-256: " + (sha ?? "-") + (exp != null ? "\r\nChecksum verified OK." : "")) : (prob ?? "Verification failed."),
                                "Integrity Check - Hyperfetch",
                                MessageBoxButtons.OK,
                                ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                        });
                    }
                    catch { }
                }
            });
        }

        private void CopySelectedUrls()
        {
            List<DownloadItem> sels = GetSelectedDownloads();
            if (sels.Count == 0) return;
            try { Clipboard.SetText(BatchUrlExpander.ExportListText(sels).TrimEnd()); } catch { }
        }

        private void CopySelectedSha256()
        {
            DownloadItem sel = GetSelectedDownload();
            if (sel == null || string.IsNullOrEmpty(sel.Sha256)) return;
            try { Clipboard.SetText(sel.Sha256); } catch { }
        }

        private void AdjustSelectedPriority(int delta)
        {
            List<DownloadItem> sels = GetSelectedDownloads();
            if (sels.Count == 0) return;
            foreach (DownloadItem it in sels)
            {
                it.Priority = Math.Max(-10, Math.Min(10, it.Priority + delta));
            }
            SaveDownloadsSnapshotAsync(true);
            RefreshDownloadTable();
        }

        private void ShowSelectedProperties()
        {
            DownloadItem sel = GetSelectedDownload();
            if (sel == null) return;
            using (DownloadPropertiesDialog dlg = new DownloadPropertiesDialog(sel))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    sel.SpeedLimitKbps = dlg.UpdatedSpeedLimitKbps;
                    sel.Priority = dlg.UpdatedPriority;
                    if (!string.IsNullOrWhiteSpace(dlg.UpdatedExpectedHash))
                    {
                        HashExpectation parsed = HashExpectation.Parse(dlg.UpdatedExpectedHash, "user");
                        if (parsed != null)
                        {
                            sel.ExpectedHash = parsed.ToStorageString();
                            sel.ExpectedHashSource = "user";
                        }
                    }
                    else
                    {
                        sel.ExpectedHash = null;
                        sel.ExpectedHashSource = null;
                    }
                    DownloadRunner r;
                    if (_runners.TryGetValue(sel.Id, out r))
                        r.UpdateSpeedLimitKbps(sel.SpeedLimitKbps);
                    SaveDownloadsSnapshotAsync(true);
                    RefreshDownloadTable();
                }
            }
        }

        private void ShowBatchAddDialog()
        {
            using (BatchAddDialog dlg = new BatchAddDialog(_config.DefaultConnections, _config.BaseDownloadDir))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.ExpandedUrls.Count > 0)
                {
                    for (int i = 0; i < dlg.ExpandedUrls.Count; i++)
                    {
                        EnqueueCapturedDownloadAsync(
                            new CapturePayload { url = dlg.ExpandedUrls[i] },
                            i == 0 && dlg.StartImmediately && _config.ShowProgressDialogOnCapture,
                            dlg.StartImmediately,
                            dlg.SelectedSaveDir,
                            dlg.SelectedConnections,
                            null,
                            dlg.StartImmediately);
                    }
                }
            }
        }

        private void OnFormDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data != null && (e.Data.GetDataPresent(DataFormats.Text) || e.Data.GetDataPresent(DataFormats.FileDrop)))
                e.Effect = DragDropEffects.Copy;
        }

        private void OnFormDragDrop(object sender, DragEventArgs e)
        {
            if (e.Data == null) return;
            try
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null)
                    {
                        foreach (string f in files)
                        {
                            if (!File.Exists(f)) continue;
                            if (f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ef2", StringComparison.OrdinalIgnoreCase))
                            {
                                string raw = File.ReadAllText(f);
                                List<string> urls = f.EndsWith(".ef2", StringComparison.OrdinalIgnoreCase)
                                    ? BatchUrlExpander.ParseEf2(raw, 500)
                                    : BatchUrlExpander.ExpandInput(raw, 500);
                                for (int i = 0; i < urls.Count; i++)
                                {
                                    EnqueueCapturedDownloadAsync(new CapturePayload { url = urls[i] }, i == 0 && _config.ShowProgressDialogOnCapture, _config.AutoStartDownload, null, null, null, false);
                                }
                            }
                        }
                    }
                }
                else if (e.Data.GetDataPresent(DataFormats.Text))
                {
                    string text = (e.Data.GetData(DataFormats.Text) as string) ?? "";
                    List<string> urls = BatchUrlExpander.ExpandInput(text, 200);
                    for (int i = 0; i < urls.Count; i++)
                    {
                        EnqueueCapturedDownloadAsync(new CapturePayload { url = urls[i] }, i == 0 && _config.ShowProgressDialogOnCapture, _config.AutoStartDownload, null, null, null, false);
                    }
                }
            }
            catch { }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            bool inSearch = _txtSearch != null && _txtSearch.Focused;
            if (keyData == (Keys.Control | Keys.N))
            {
                ShowAddUrlDialog();
                return true;
            }
            if (keyData == (Keys.Control | Keys.B))
            {
                ShowBatchAddDialog();
                return true;
            }
            if (keyData == (Keys.Control | Keys.F))
            {
                if (_txtSearch != null) { _txtSearch.Focus(); _txtSearch.SelectAll(); }
                return true;
            }
            if (!inSearch && keyData == (Keys.Control | Keys.V))
            {
                ShowAddUrlDialog();
                return true;
            }
            if (!inSearch && keyData == Keys.Space)
            {
                DownloadItem sel = GetSelectedDownload();
                if (sel != null) TogglePauseResume(sel);
                return true;
            }
            if (!inSearch && (keyData == Keys.Delete || keyData == (Keys.Shift | Keys.Delete)))
            {
                DeleteSelectedWithPrompt((keyData & Keys.Shift) == Keys.Shift);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OpenSelectedFolder()
        {
            DownloadItem sel = GetSelectedDownload();
            if (sel != null && File.Exists(sel.SavePath))
            {
                try { Process.Start("explorer.exe", "/select,\"" + sel.SavePath + "\""); } catch { }
            }
            else
            {
                Directory.CreateDirectory(_config.BaseDownloadDir);
                try { Process.Start("explorer.exe", "\"" + _config.BaseDownloadDir + "\""); } catch { }
            }
        }

        private void ShowAddUrlDialog()
        {
            using (AddDownloadDialog dlg = new AddDownloadDialog(_config.DefaultConnections, _config.BaseDownloadDir))
            {
                DialogResult res = dlg.ShowDialog(this);
                if (res == DialogResult.Retry && dlg.RequestedBatchDialog)
                {
                    ShowBatchAddDialog();
                    return;
                }
                if (res == DialogResult.OK && dlg.ResultPayload != null)
                {
                    Point dlgCenter = new Point(dlg.Left + (dlg.Width / 2), dlg.Top + (dlg.Height / 2));
                    EnqueueCapturedDownloadAsync(
                        dlg.ResultPayload,
                        dlg.StartImmediately,
                        dlg.StartImmediately,
                        dlg.SelectedSaveDir,
                        dlg.SelectedConnections,
                        dlgCenter,
                        dlg.StartImmediately);
                }
            }
        }

        private void ShowOptionsDialog()
        {
            using (OptionsDialog dlg = new OptionsDialog(_config))
            {
                dlg.OnQueueUpdateDownload = (setupUrl, expectedSha256) =>
                {
                    EnqueueCapturedDownloadAsync(
                        new CapturePayload
                        {
                            url = setupUrl,
                            hash = !string.IsNullOrEmpty(expectedSha256) ? ("sha256:" + expectedSha256) : null
                        },
                        true,
                        true,
                        null,
                        _config.DefaultConnections,
                        null,
                        true);
                };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    ApplySpeedLimit(dlg.NewSpeedLimitKbps);
                    ApplyThemeMode(dlg.NewThemeMode);

                    // Proxy / Gofile / HostRule / Clipboard settings take effect immediately.
                    NetworkProxyHelper.ActiveConfig = _config;
                    Gofile.GlobalOptions = GofileOptions.FromConfig(_config);
                    SyncClipboardListener();
                    PumpDownloadQueue();
                }
            }
        }

        private void InstallExtensionWithFeedback()
        {
            ShowExtensionGuideDialog();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                this.Hide();
                return;
            }
            if (!_allowExit && (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing))
            {
                ShutdownRuntime();
            }
            base.OnFormClosing(e);
        }

        public void ExitApplication()
        {
            _allowExit = true;
            ShutdownRuntime();
            Application.Exit();
        }

        public void ShutdownRuntime()
        {
            if (_shutdownDone) return;
            _shutdownDone = true;

            PauseAll();
            SaveDownloadsSnapshot();
            List<DownloadRunner> runnersSnap = new List<DownloadRunner>(_runners.Values);
            _runners.Clear();
            foreach (DownloadRunner r in runnersSnap)
            {
                try { r.WaitUntilStopped(1500); } catch { }
                try { r.Dispose(); } catch { }
            }

            List<DownloadProgressForm> progSnap = new List<DownloadProgressForm>(_openDialogs.Values);
            _openDialogs.Clear();
            foreach (DownloadProgressForm pf in progSnap)
            {
                if (pf != null && !pf.IsDisposed)
                {
                    try { pf.Close(); } catch { }
                    try { pf.Dispose(); } catch { }
                }
            }

            List<CaptureConfirmDialog> capSnap = new List<CaptureConfirmDialog>(_openCaptureDialogs.Values);
            _openCaptureDialogs.Clear();
            foreach (CaptureConfirmDialog cd in capSnap)
            {
                if (cd != null && !cd.IsDisposed)
                {
                    try { cd.Close(); } catch { }
                    try { cd.Dispose(); } catch { }
                }
            }

            lock (_completionPopupsShown) { _completionPopupsShown.Clear(); }

            if (_clipboardListenerActive && this.IsHandleCreated)
            {
                try { RemoveClipboardFormatListener(this.Handle); } catch { }
                _clipboardListenerActive = false;
            }
            if (_networkWatcher != null)
            {
                try { _networkWatcher.Dispose(); } catch { }
                _networkWatcher = null;
            }
            if (_taskbarProgress != null)
            {
                try { _taskbarProgress.Dispose(); } catch { }
                _taskbarProgress = null;
            }
            if (_registerBridge)
            {
                NetworkProxyHelper.ShutdownAllBridges();
            }
            if (_showWindowWait != null)
            {
                try { _showWindowWait.Unregister(null); } catch { }
                _showWindowWait = null;
            }
            if (_showWindowEvent != null)
            {
                try { _showWindowEvent.Dispose(); } catch { }
                _showWindowEvent = null;
            }
            if (_refreshTimer != null)
            {
                _refreshTimer.Stop();
                _refreshTimer.Dispose();
                _refreshTimer = null;
            }
            if (_apiServer != null)
            {
                _apiServer.Dispose();
                _apiServer = null;
            }
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                Icon trayIco = _trayIcon.Icon;
                _trayIcon.Icon = null;
                if (trayIco != null) trayIco.Dispose();
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_trayMenu != null) { _trayMenu.Dispose(); _trayMenu = null; }
            if (_speedMenu != null) { _speedMenu.Dispose(); _speedMenu = null; }
            if (_rowMenu != null) { _rowMenu.Dispose(); _rowMenu = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ShutdownRuntime();
                if (_picBrand != null)
                {
                    Image img = _picBrand.Image;
                    _picBrand.Image = null;
                    if (img != null) img.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}
