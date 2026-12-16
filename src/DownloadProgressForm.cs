using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace HyperFetch
{
    public class DownloadProgressForm : Form
    {
        private readonly DownloadItem _item;
        private readonly Action<DownloadItem> _onTogglePauseResume;
        private readonly Point? _initialAnchorCenter;
        private bool _hasPositioned;
        private bool _preserveOffscreen;
        private System.Windows.Forms.Timer _uiTimer;
        private bool _isCompletedMode;
        private bool _manualDetailsMode;
        private bool _partInfoExpanded = true;

        // In-progress view
        private Panel _pnlInProgress;
        private Label _lblUrl;
        private Label _lblStatus;
        private Label _lblServer;
        private Label _lblLatencyBadge;
        private Label _lblSize;
        private Label _lblDownloaded;
        private Label _lblSpeed;
        private Label _lblEta;
        private Label _lblResume;
        private Label _lblNotice;
        private VerifyingNoticeBanner _verifyBanner;
        private Label _lblPartsBadge;
        private Label _lblHeroPercent;
        private Label _lblHeroFile;
        private MeterRule _meter;
        private SegmentVisualizerPanel _segBar;
        private BufferedListView _lvSegments;
        private RoundedCardPanel _segmentsCard;
        private RoundedButton _btnTabInfo;
        private RoundedButton _btnPartInfoToggle;
        private RoundedButton _btnPauseResume;
        private RoundedButton _btnOpenFolder;
        private RoundedButton _btnOpenFile;
        private RoundedButton _btnReturnSummary;

        // Completed view
        private Panel _pnlCompleted;
        private Label _lblCompTitle;
        private RoundedCardPanel _compCatPill;
        private Label _lblCompCategory;
        private Label _lblCompFileName;
        private Label _lblCompSize;
        private Label _lblCompServer;
        private Label _lblCompLatency;
        private Label _lblCompSavePath;
        private Label _lblCompDuration;
        private Label _lblCompSpeed;
        private Label _lblCompSha;
        private RoundedButton _btnCompCopySha;
        private Label _lblCompNotice;
        private RoundedButton _btnCompOpenFile;
        private RoundedButton _btnCompOpenFolder;
        private RoundedButton _btnCompClose;
        private RoundedButton _btnCompDetails;
        private ToolTip _tip;
        private readonly Stopwatch _existsClock = Stopwatch.StartNew();
        private string _lastCheckedExistsPath;
        private bool _lastCheckedExistsValue;
        private long _lastCheckedExistsTickMs = -10000;
        private string _lastTipFileName;
        private string _lastTipSavePath;
        private string _lastTipSize;
        private string _lastTipSha;

        public bool IsCompletedView { get { return _isCompletedMode; } }

        public DownloadProgressForm(DownloadItem item, Action<DownloadItem> onTogglePauseResume)
            : this(item, onTogglePauseResume, null)
        {
        }

        public DownloadProgressForm(DownloadItem item, Action<DownloadItem> onTogglePauseResume, Point? anchorCenter)
        {
            _item = item;
            _onTogglePauseResume = onTogglePauseResume;
            _initialAnchorCenter = anchorCenter;
            CloseAfterOpenAction = true;
            _tip = new ToolTip();
            _tip.InitialDelay = 500;
            _tip.ReshowDelay = 200;

            InitializeLayout();

            if (_item.Status == "Completed")
            {
                SwitchToCompletedMode();
            }
            else
            {
                RefreshStats();
            }

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 250;
            _uiTimer.Tick += (s, e) => RefreshStats();
            _uiTimer.Start();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!_hasPositioned)
            {
                _hasPositioned = true;
                if (this.StartPosition == FormStartPosition.Manual &&
                    (this.Location.X <= -1000 || this.Location.Y <= -1000))
                {
                    _preserveOffscreen = true;
                }
                else
                {
                    Point anchor = _initialAnchorCenter.HasValue
                        ? _initialAnchorCenter.Value
                        : GetDefaultScreenCenter();
                    CenterAroundPoint(anchor, this.Width, this.Height);
                }
            }
        }

        private static Point GetDefaultScreenCenter()
        {
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            return new Point(wa.X + (wa.Width / 2), wa.Y + (wa.Height / 2));
        }

        private void CenterAroundPoint(Point center, int w, int h)
        {
            Rectangle wa = Screen.FromPoint(center).WorkingArea;
            int targetX = center.X - (w / 2);
            int targetY = center.Y - (h / 2);
            int maxX = Math.Max(wa.X, wa.Right - w);
            int maxY = Math.Max(wa.Y, wa.Bottom - h);
            int clampedX = Math.Max(wa.X, Math.Min(targetX, maxX));
            int clampedY = Math.Max(wa.Y, Math.Min(targetY, maxY));
            this.StartPosition = FormStartPosition.Manual;
            this.SetBounds(clampedX, clampedY, w, h);
        }

        private sealed class VerifyingNoticeBanner : Control
        {
            private string _messageText = "";

            public string MessageText
            {
                get { return _messageText; }
                set
                {
                    string safe = value ?? "";
                    if (_messageText == safe) return;
                    _messageText = safe;
                    this.Invalidate();
                }
            }

            public VerifyingNoticeBanner()
            {
                this.SetStyle(
                    ControlStyles.UserPaint |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw,
                    true);
                this.DoubleBuffered = true;
            }

            protected override void OnPaintBackground(PaintEventArgs pevent)
            {
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

                using (SolidBrush clear = new SolidBrush(DarkTheme.BgSurface))
                {
                    g.FillRectangle(clear, this.ClientRectangle);
                }

                RectangleF rect = new RectangleF(0.5f, 0.5f, Math.Max(4f, this.Width - 1.5f), Math.Max(4f, this.Height - 1.5f));
                using (System.Drawing.Drawing2D.GraphicsPath path = DarkTheme.CreateRoundRect(rect, 6f))
                using (SolidBrush fill = new SolidBrush(DarkTheme.AccentSoft))
                using (Pen border = new Pen(DarkTheme.AccentPurple, 1f))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(border, path);
                }

                if (!string.IsNullOrEmpty(_messageText))
                {
                    Rectangle textRect = new Rectangle(10, 0, Math.Max(0, this.Width - 20), this.Height);
                    TextRenderer.DrawText(
                        g,
                        _messageText,
                        DarkTheme.Ui(8.5F, FontStyle.Regular),
                        textRect,
                        DarkTheme.AccentOnSurface,
                        DarkTheme.AccentSoft,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                }
            }
        }

        private string FormatProgressTitle()
        {
            if (string.Equals(_item.Status, "Verifying", StringComparison.OrdinalIgnoreCase))
                return "Verifying - " + _item.FileName;
            return string.Format("{0:0.0}% - {1}", _item.ProgressPercent, _item.FileName);
        }

        private void InitializeLayout()
        {
            this.Text = FormatProgressTitle();
            this.Size = new Size(680, 542);
            this.MinimumSize = new Size(660, 498);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);
            this.Padding = new Padding(14);
            DarkTheme.ApplyDarkWindowChrome(this);

            InitializeProgressLayout();
            InitializeCompletedLayout();
        }

        private void InitializeProgressLayout()
        {
            _pnlInProgress = new BufferedPanel();
            _pnlInProgress.Dock = DockStyle.Fill;
            _pnlInProgress.BackColor = DarkTheme.BgCanvas;

            // -----------------------------------------------------------------
            // 1. TOP INFO CARD (Tab Header + Key-Value Rows)
            // -----------------------------------------------------------------
            RoundedCardPanel statsCard = new RoundedCardPanel();
            statsCard.Size = new Size(636, 228);
            statsCard.Dock = DockStyle.Top;
            statsCard.Height = 228;
            statsCard.CornerRadius = 10;
            statsCard.FillColor = DarkTheme.BgSurface;
            statsCard.StrokeColor = DarkTheme.BorderSubtle;
            statsCard.Padding = new Padding(4, 4, 4, 2);

            RoundedCardPanel tabHeader = new RoundedCardPanel();
            tabHeader.Dock = DockStyle.Top;
            tabHeader.Height = 38;
            tabHeader.Padding = new Padding(6, 3, 8, 3);
            tabHeader.CornerRadius = 8;
            tabHeader.FillColor = DarkTheme.BgHeader;
            tabHeader.StrokeColor = DarkTheme.BorderSubtle;

            _btnTabInfo = new RoundedButton();
            _btnTabInfo.Text = "Info";
            _btnTabInfo.IconName = "info";
            _btnTabInfo.Font = DarkTheme.Ui(9F, FontStyle.Bold);
            _btnTabInfo.Location = new Point(6, 4);
            _btnTabInfo.Size = new Size(88, 30);
            _btnTabInfo.CornerRadius = 7;
            _btnTabInfo.Variant = ButtonVariant.Ghost;
            _btnTabInfo.BaseColor = DarkTheme.BgSurface;
            _btnTabInfo.ForeColor = DarkTheme.TextPrimary;
            tabHeader.Controls.Add(_btnTabInfo);

            _lblHeroPercent = new BufferedLabel();
            _lblHeroPercent.Text = "0.0%";
            _lblHeroPercent.Dock = DockStyle.Right;
            _lblHeroPercent.Width = 76;
            _lblHeroPercent.Padding = new Padding(0, 0, 6, 0);
            _lblHeroPercent.TextAlign = ContentAlignment.MiddleRight;
            _lblHeroPercent.Font = DarkTheme.Mono(10.5F, FontStyle.Bold);
            _lblHeroPercent.ForeColor = DarkTheme.AccentOnSurface;
            _lblHeroPercent.BackColor = DarkTheme.BgHeader;
            tabHeader.Controls.Add(_lblHeroPercent);

            _lblPartsBadge = new BufferedLabel();
            _lblPartsBadge.Text = "0/0 parts";
            _lblPartsBadge.Dock = DockStyle.Right;
            _lblPartsBadge.Width = 106;
            _lblPartsBadge.Padding = new Padding(0, 0, 6, 0);
            _lblPartsBadge.TextAlign = ContentAlignment.MiddleRight;
            _lblPartsBadge.Font = DarkTheme.Mono(8.5F, FontStyle.Regular);
            _lblPartsBadge.ForeColor = DarkTheme.TextMuted;
            _lblPartsBadge.BackColor = DarkTheme.BgHeader;
            tabHeader.Controls.Add(_lblPartsBadge);

            statsCard.Controls.Add(tabHeader);

            int keyX = 18;
            int valX = 114;
            int valFullW = statsCard.Width - valX - 18;
            int valSplitW = statsCard.Width - valX - 182;

            statsCard.Controls.Add(MakeKeyLabel(keyX, 46, "Name:"));
            _lblHeroFile = MakeValueLabel(valX, 46, valFullW, _item.FileName);
            _lblHeroFile.Font = DarkTheme.Ui(9.25F, FontStyle.Bold);
            statsCard.Controls.Add(_lblHeroFile);

            statsCard.Controls.Add(MakeKeyLabel(keyX, 70, "URL:"));
            _lblUrl = MakeValueLabel(valX, 70, valFullW, _item.Url);
            _lblUrl.Font = DarkTheme.Ui(8.5F, FontStyle.Regular);
            _lblUrl.ForeColor = DarkTheme.TextMuted;
            statsCard.Controls.Add(_lblUrl);

            statsCard.Controls.Add(MakeKeyLabel(keyX, 94, "Status:"));
            _lblStatus = MakeValueLabel(valX, 94, valSplitW, _item.Status);
            _lblStatus.Font = DarkTheme.Ui(9.25F, FontStyle.Bold);
            statsCard.Controls.Add(_lblStatus);

            _lblResume = MakeRightBadgeLabel(statsCard.Width - 172, 94, 154, "Resume: Yes", DarkTheme.TextAccentSuccess);
            statsCard.Controls.Add(_lblResume);

            statsCard.Controls.Add(MakeKeyLabel(keyX, 118, "Server:"));
            _lblServer = MakeValueLabel(valX, 118, valSplitW, ProbeDisplay.ServerLocationLabel(_item));
            _lblServer.Font = DarkTheme.Ui(9F, FontStyle.Regular);
            statsCard.Controls.Add(_lblServer);

            _lblLatencyBadge = MakeRightBadgeLabel(statsCard.Width - 172, 118, 154, "Latency: -", DarkTheme.TextMuted);
            statsCard.Controls.Add(_lblLatencyBadge);

            statsCard.Controls.Add(MakeKeyLabel(keyX, 142, "Transfer:"));
            _lblDownloaded = MakeValueLabel(valX, 142, valSplitW, "-");
            _lblDownloaded.Font = DarkTheme.Ui(9F, FontStyle.Regular);
            statsCard.Controls.Add(_lblDownloaded);

            _lblSize = MakeRightBadgeLabel(statsCard.Width - 172, 142, 154, "Size: -", DarkTheme.TextSecondary);
            statsCard.Controls.Add(_lblSize);

            statsCard.Controls.Add(MakeKeyLabel(keyX, 166, "Speed:"));
            _lblSpeed = MakeValueLabel(valX, 166, valSplitW, "-");
            _lblSpeed.Font = DarkTheme.Ui(9.25F, FontStyle.Bold);
            statsCard.Controls.Add(_lblSpeed);

            _lblEta = MakeRightBadgeLabel(statsCard.Width - 216, 166, 198, "ETA: -", DarkTheme.TextSecondary);
            statsCard.Controls.Add(_lblEta);

            _lblNotice = new BufferedLabel();
            _lblNotice.Location = new Point(keyX, 194);
            _lblNotice.Size = new Size(statsCard.Width - (keyX * 2), 20);
            _lblNotice.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _lblNotice.Font = DarkTheme.Ui(8.5F, FontStyle.Regular);
            _lblNotice.ForeColor = DarkTheme.TextAccentWarn;
            _lblNotice.BackColor = DarkTheme.BgSurface;
            _lblNotice.AutoEllipsis = true;
            _lblNotice.Visible = false;
            statsCard.Controls.Add(_lblNotice);

            _verifyBanner = new VerifyingNoticeBanner();
            _verifyBanner.Location = new Point(keyX, 192);
            _verifyBanner.Size = new Size(statsCard.Width - (keyX * 2), 28);
            _verifyBanner.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _verifyBanner.Visible = false;
            statsCard.Controls.Add(_verifyBanner);

            Action layoutStatsRows = () =>
            {
                int cw = Math.Max(420, statsCard.ClientSize.Width);
                int rMargin = 16;
                int badgeW = 148;
                int badgeX = cw - rMargin - badgeW;
                int etaW = 192;
                int etaX = cw - rMargin - etaW;
                int fW = Math.Max(120, cw - rMargin - valX);
                int sW = Math.Max(100, badgeX - 10 - valX);
                int spW = Math.Max(100, etaX - 10 - valX);

                _lblHeroFile.SetBounds(valX, 46, fW, 20);
                _lblUrl.SetBounds(valX, 70, fW, 20);
                _lblStatus.SetBounds(valX, 94, sW, 20);
                _lblResume.SetBounds(badgeX, 94, badgeW, 20);
                _lblServer.SetBounds(valX, 118, sW, 20);
                _lblLatencyBadge.SetBounds(badgeX, 118, badgeW, 20);
                _lblDownloaded.SetBounds(valX, 142, sW, 20);
                _lblSize.SetBounds(badgeX, 142, badgeW, 20);
                _lblSpeed.SetBounds(valX, 166, spW, 20);
                _lblEta.SetBounds(etaX, 166, etaW, 20);
                _lblNotice.SetBounds(keyX, 194, Math.Max(120, cw - (keyX * 2)), 20);
                _verifyBanner.SetBounds(keyX, 192, Math.Max(120, cw - (keyX * 2)), 28);
            };
            statsCard.Layout += (s, e) => layoutStatsRows();
            layoutStatsRows();

            // -----------------------------------------------------------------
            // 2. FULL-WIDTH PILL GRADIENT PROGRESS BAR
            // -----------------------------------------------------------------
            BufferedPanel meterHost = new BufferedPanel();
            meterHost.Dock = DockStyle.Top;
            meterHost.Height = 30;
            meterHost.Padding = new Padding(0, 8, 0, 6);
            meterHost.BackColor = DarkTheme.BgCanvas;

            _meter = new MeterRule();
            _meter.Dock = DockStyle.Fill;
            _meter.BackColor = DarkTheme.BgCanvas;
            meterHost.Controls.Add(_meter);

            // -----------------------------------------------------------------
            // 3. MIDDLE ACTION BAR (^ Part Info  ...  Open file | Open folder | Pause | Close)
            // -----------------------------------------------------------------
            BufferedPanel midActions = new BufferedPanel();
            midActions.Dock = DockStyle.Top;
            midActions.Height = 44;
            midActions.BackColor = DarkTheme.BgCanvas;

            _btnPartInfoToggle = MakeActionButton("^  Part Info", 0, 5, 110, DarkTheme.BgHeader);
            _btnPartInfoToggle.Click += (s, e) => TogglePartInfoSection();
            midActions.Controls.Add(_btnPartInfoToggle);

            FlowLayoutPanel rightBtns = new FlowLayoutPanel();
            rightBtns.Dock = DockStyle.Right;
            rightBtns.FlowDirection = FlowDirection.RightToLeft;
            rightBtns.WrapContents = false;
            rightBtns.AutoSize = true;
            rightBtns.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            rightBtns.Padding = new Padding(0, 5, 0, 0);
            rightBtns.BackColor = DarkTheme.BgCanvas;

            RoundedButton btnClose = MakeActionButton("Close", 0, 0, 82, DarkTheme.BgHeader);
            btnClose.Margin = new Padding(4, 0, 0, 0);
            btnClose.Click += (s, e) => this.Close();
            rightBtns.Controls.Add(btnClose);

            _btnPauseResume = MakeActionButton("Pause", 0, 0, 98, DarkTheme.BgHeader);
            _btnPauseResume.IconName = "pause";
            _btnPauseResume.Margin = new Padding(4, 0, 0, 0);
            _btnPauseResume.Click += (s, e) =>
            {
                if (_onTogglePauseResume != null) _onTogglePauseResume(_item);
                RefreshStats();
            };
            rightBtns.Controls.Add(_btnPauseResume);

            _btnOpenFolder = MakeActionButton("Open folder", 0, 0, 108, DarkTheme.BgElevated);
            _btnOpenFolder.Margin = new Padding(4, 0, 0, 0);
            _btnOpenFolder.Click += (s, e) => PerformOpenFolderAction();
            rightBtns.Controls.Add(_btnOpenFolder);

            _btnOpenFile = MakeActionButton("Open file", 0, 0, 98, DarkTheme.AccentPrimary);
            _btnOpenFile.Margin = new Padding(4, 0, 0, 0);
            _btnOpenFile.Click += (s, e) => PerformOpenFileAction();
            rightBtns.Controls.Add(_btnOpenFile);

            _btnReturnSummary = MakeActionButton("Summary", 0, 0, 94, DarkTheme.BgElevated);
            _btnReturnSummary.Margin = new Padding(4, 0, 0, 0);
            _btnReturnSummary.Visible = false;
            _btnReturnSummary.Click += (s, e) =>
            {
                _manualDetailsMode = false;
                SwitchToCompletedMode();
            };
            rightBtns.Controls.Add(_btnReturnSummary);

            midActions.Controls.Add(rightBtns);

            // -----------------------------------------------------------------
            // 4. BOTTOM PART INFO CARD (Green Segment Strip + Part Table)
            // -----------------------------------------------------------------
            _segmentsCard = new RoundedCardPanel();
            _segmentsCard.Dock = DockStyle.Fill;
            _segmentsCard.CornerRadius = 10;
            _segmentsCard.FillColor = DarkTheme.BgSurface;
            _segmentsCard.StrokeColor = DarkTheme.BorderSubtle;
            _segmentsCard.Padding = new Padding(8, 8, 8, 8);

            BufferedPanel segLegend = new BufferedPanel();
            segLegend.Dock = DockStyle.Top;
            segLegend.Height = 20;
            segLegend.BackColor = DarkTheme.BgSurface;
            segLegend.Paint += (s, e) => PaintSegmentLegend(e.Graphics, segLegend.ClientRectangle);

            BufferedPanel segBarHost = new BufferedPanel();
            segBarHost.Dock = DockStyle.Top;
            segBarHost.Height = 20;
            segBarHost.Padding = new Padding(0, 2, 0, 5);
            segBarHost.BackColor = DarkTheme.BgSurface;

            _segBar = new SegmentVisualizerPanel();
            _segBar.Dock = DockStyle.Fill;
            segBarHost.Controls.Add(_segBar);

            _lvSegments = new BufferedListView();
            _lvSegments.Dock = DockStyle.Fill;
            _lvSegments.EmptyStateText = "Preparing connections...";
            _lvSegments.Columns.Add("#", 42);
            _lvSegments.Columns.Add("Status", 160);
            _lvSegments.Columns.Add("Downloaded", 136);
            _lvSegments.Columns.Add("Total", 136);
            _lvSegments.Columns.Add("Rate", 110);
            DarkTheme.ConfigureDarkListView(_lvSegments, -1);

            _segmentsCard.Controls.Add(_lvSegments);
            _segmentsCard.Controls.Add(segBarHost);
            _segmentsCard.Controls.Add(segLegend);

            _pnlInProgress.Controls.Add(_segmentsCard);
            _pnlInProgress.Controls.Add(midActions);
            _pnlInProgress.Controls.Add(meterHost);
            _pnlInProgress.Controls.Add(statsCard);

            this.Controls.Add(_pnlInProgress);
        }

        private static void PaintSegmentLegend(Graphics g, Rectangle bounds)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            TextRenderer.DrawText(g, "Segment Map", DarkTheme.PaintFontMetricSmall,
                new Rectangle(bounds.X + 2, bounds.Y, 140, bounds.Height), DarkTheme.TextMuted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

            DrawLegendDot(g, bounds.Right - 216, bounds.Y + 6, DarkTheme.AccentSuccess, "Done");
            DrawLegendDot(g, bounds.Right - 148, bounds.Y + 6, DarkTheme.AccentCyan, "Receiving");
            DrawLegendDot(g, bounds.Right - 68, bounds.Y + 6, DarkTheme.AccentWarn, "Active Tip");
        }

        private static void DrawLegendDot(Graphics g, int x, int y, Color col, string label)
        {
            using (SolidBrush b = new SolidBrush(col))
            {
                g.FillEllipse(b, x, y, 7, 7);
            }
            TextRenderer.DrawText(g, label, DarkTheme.PaintFontMetricSmall,
                new Rectangle(x + 10, y - 5, 62, 18), DarkTheme.TextMuted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        private void TogglePartInfoSection()
        {
            _partInfoExpanded = !_partInfoExpanded;
            _segmentsCard.Visible = _partInfoExpanded;
            _btnPartInfoToggle.Text = _partInfoExpanded ? "^  Part Info" : "v  Part Info";
            if (!_isCompletedMode)
            {
                int curW = Math.Max(660, this.Width);
                if (_partInfoExpanded)
                {
                    this.MinimumSize = new Size(660, 498);
                    this.MaximumSize = Size.Empty;
                    this.Size = new Size(curW, 542);
                }
                else
                {
                    this.MinimumSize = new Size(660, 374);
                    this.MaximumSize = new Size(1600, 396);
                    this.Size = new Size(curW, 378);
                }
            }
        }

        private void InitializeCompletedLayout()
        {
            _pnlCompleted = new BufferedPanel();
            _pnlCompleted.Dock = DockStyle.Fill;
            _pnlCompleted.BackColor = DarkTheme.BgCanvas;
            _pnlCompleted.Visible = false;

            RoundedCardPanel card = new RoundedCardPanel();
            card.Size = new Size(572, 286);
            card.Dock = DockStyle.Fill;
            card.CornerRadius = 12;
            card.FillColor = DarkTheme.BgSurface;
            card.StrokeColor = DarkTheme.BorderSubtle;
            card.Padding = new Padding(18, 14, 18, 14);

            BufferedPanel checkIconHost = new BufferedPanel
            {
                Location = new Point(18, 16),
                Size = new Size(22, 22),
                BackColor = DarkTheme.BgSurface
            };
            checkIconHost.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                IconFactory.DrawVectorIcon(e.Graphics, "finished", new RectangleF(1f, 1f, 20f, 20f), DarkTheme.AccentSuccess);
            };
            card.Controls.Add(checkIconHost);

            _lblCompTitle = new BufferedLabel();
            _lblCompTitle.Text = "Download complete";
            _lblCompTitle.Location = new Point(46, 14);
            _lblCompTitle.Size = new Size(370, 26);
            _lblCompTitle.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _lblCompTitle.Font = DarkTheme.Display(12.5F, FontStyle.Bold);
            _lblCompTitle.ForeColor = DarkTheme.TextAccentSuccess;
            _lblCompTitle.BackColor = DarkTheme.BgSurface;
            card.Controls.Add(_lblCompTitle);

            string cat = _item.Category ?? "General";
            Color catCol = DarkTheme.GetCategoryAccentColor(cat);
            _compCatPill = new RoundedCardPanel();
            _compCatPill.Location = new Point(card.Width - 132, 16);
            _compCatPill.Size = new Size(114, 22);
            _compCatPill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _compCatPill.CornerRadius = 11;
            _compCatPill.FillColor = DarkTheme.BgElevated;
            _compCatPill.StrokeColor = catCol;

            _lblCompCategory = new BufferedLabel();
            _lblCompCategory.Text = cat;
            _lblCompCategory.Location = new Point(8, 2);
            _lblCompCategory.Size = new Size(98, 18);
            _lblCompCategory.TextAlign = ContentAlignment.MiddleCenter;
            _lblCompCategory.Font = DarkTheme.Ui(8.25F, FontStyle.Bold);
            _lblCompCategory.ForeColor = catCol;
            _lblCompCategory.BackColor = DarkTheme.BgElevated;
            _compCatPill.Controls.Add(_lblCompCategory);
            card.Controls.Add(_compCatPill);

            _lblCompFileName = new BufferedLabel();
            _lblCompFileName.Text = _item.FileName;
            _lblCompFileName.Location = new Point(18, 44);
            _lblCompFileName.Size = new Size(card.Width - 36, 22);
            _lblCompFileName.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _lblCompFileName.Font = DarkTheme.Display(10.5F, FontStyle.Bold);
            _lblCompFileName.ForeColor = DarkTheme.TextPrimary;
            _lblCompFileName.BackColor = DarkTheme.BgSurface;
            _lblCompFileName.AutoEllipsis = true;
            card.Controls.Add(_lblCompFileName);

            RoundedCardPanel metricsCard = new RoundedCardPanel();
            metricsCard.Location = new Point(18, 72);
            metricsCard.Size = new Size(card.Width - 36, 134);
            metricsCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            metricsCard.CornerRadius = 10;
            metricsCard.FillColor = DarkTheme.BgCanvas;
            metricsCard.StrokeColor = DarkTheme.BorderSubtle;
            card.Controls.Add(metricsCard);

            Label lblKSize = MakeCompKeyLabel(14, 10, 82, "File size");
            lblKSize.BackColor = DarkTheme.BgCanvas;
            _lblCompSize = MakeCompValLabel(98, 10, 158, "-");
            _lblCompSize.BackColor = DarkTheme.BgCanvas;
            metricsCard.Controls.Add(lblKSize);
            metricsCard.Controls.Add(_lblCompSize);

            Label lblKDuration = MakeCompKeyLabel(268, 10, 92, "Transfer time");
            lblKDuration.BackColor = DarkTheme.BgCanvas;
            _lblCompDuration = MakeCompValLabel(364, 10, 158, "-");
            _lblCompDuration.BackColor = DarkTheme.BgCanvas;
            metricsCard.Controls.Add(lblKDuration);
            metricsCard.Controls.Add(_lblCompDuration);

            Label lblKSpeed = MakeCompKeyLabel(14, 34, 82, "Avg speed");
            lblKSpeed.BackColor = DarkTheme.BgCanvas;
            _lblCompSpeed = MakeCompValLabel(98, 34, 158, "-");
            _lblCompSpeed.BackColor = DarkTheme.BgCanvas;
            metricsCard.Controls.Add(lblKSpeed);
            metricsCard.Controls.Add(_lblCompSpeed);

            Label lblKLatency = MakeCompKeyLabel(268, 34, 92, "Latency");
            lblKLatency.BackColor = DarkTheme.BgCanvas;
            _lblCompLatency = MakeCompValLabel(364, 34, 158, ProbeDisplay.LatencyLabel(_item));
            _lblCompLatency.Font = DarkTheme.Mono(8.75F, FontStyle.Bold);
            _lblCompLatency.BackColor = DarkTheme.BgCanvas;
            metricsCard.Controls.Add(lblKLatency);
            metricsCard.Controls.Add(_lblCompLatency);

            Label lblKServer = MakeCompKeyLabel(14, 58, 82, "Server");
            lblKServer.BackColor = DarkTheme.BgCanvas;
            _lblCompServer = MakeCompValLabel(98, 58, 424, ProbeDisplay.ServerLocationLabel(_item));
            _lblCompServer.AutoEllipsis = true;
            _lblCompServer.BackColor = DarkTheme.BgCanvas;
            metricsCard.Controls.Add(lblKServer);
            metricsCard.Controls.Add(_lblCompServer);

            Label lblKPath = MakeCompKeyLabel(14, 82, 82, "Saved to");
            lblKPath.BackColor = DarkTheme.BgCanvas;
            _lblCompSavePath = MakeCompValLabel(98, 82, 424, _item.SavePath ?? "-");
            _lblCompSavePath.AutoEllipsis = true;
            _lblCompSavePath.BackColor = DarkTheme.BgCanvas;
            metricsCard.Controls.Add(lblKPath);
            metricsCard.Controls.Add(_lblCompSavePath);

            Label lblKSha = MakeCompKeyLabel(14, 106, 82, "SHA-256");
            lblKSha.BackColor = DarkTheme.BgCanvas;
            _lblCompSha = MakeCompValLabel(98, 106, 338, FormatShortSha(_item.Sha256));
            _lblCompSha.Font = DarkTheme.Mono(8.25F, FontStyle.Regular);
            _lblCompSha.AutoEllipsis = true;
            _lblCompSha.BackColor = DarkTheme.BgCanvas;
            metricsCard.Controls.Add(lblKSha);
            metricsCard.Controls.Add(_lblCompSha);

            _btnCompCopySha = DarkTheme.CreateRoundedActionButton("Copy", 448, 104, 72, 24, DarkTheme.BgElevated, DarkTheme.Ui(8F, FontStyle.Bold));
            _btnCompCopySha.CornerRadius = 8;
            _btnCompCopySha.ShowBorder = true;
            _btnCompCopySha.Enabled = !string.IsNullOrEmpty(_item.Sha256);
            _btnCompCopySha.Click += (s, e) =>
            {
                try
                {
                    if (!string.IsNullOrEmpty(_item.Sha256))
                    {
                        Clipboard.SetText(_item.Sha256);
                        DarkTheme.SetControlText(_btnCompCopySha, "Copied");
                    }
                }
                catch { }
            };
            metricsCard.Controls.Add(_btnCompCopySha);

            Action layoutMetrics = () =>
            {
                int mcw = Math.Max(360, metricsCard.ClientSize.Width);
                int col2X = Math.Max(248, (mcw / 2) + 2);
                int col1W = Math.Max(80, col2X - 10 - 98);
                int col2ValX = col2X + 94;
                int col2W = Math.Max(60, mcw - 14 - col2ValX);
                int fullValW = Math.Max(120, mcw - 14 - 98);

                _lblCompSize.SetBounds(98, 10, col1W, 20);
                lblKDuration.SetBounds(col2X, 10, 90, 20);
                _lblCompDuration.SetBounds(col2ValX, 10, col2W, 20);
                _lblCompSpeed.SetBounds(98, 34, col1W, 20);
                lblKLatency.SetBounds(col2X, 34, 90, 20);
                _lblCompLatency.SetBounds(col2ValX, 34, col2W, 20);
                _lblCompServer.SetBounds(98, 58, fullValW, 20);
                _lblCompSavePath.SetBounds(98, 82, fullValW, 20);
                _btnCompCopySha.SetBounds(mcw - 86, 104, 72, 24);
                _lblCompSha.SetBounds(98, 106, Math.Max(60, mcw - 86 - 8 - 98), 20);
            };
            metricsCard.Layout += (s, e) => layoutMetrics();
            layoutMetrics();

            _lblCompNotice = new BufferedLabel();
            _lblCompNotice.Location = new Point(18, 210);
            _lblCompNotice.Size = new Size(card.Width - 36, 18);
            _lblCompNotice.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _lblCompNotice.Font = DarkTheme.Ui(8.5F, FontStyle.Italic);
            _lblCompNotice.ForeColor = DarkTheme.TextAccentWarn;
            _lblCompNotice.BackColor = DarkTheme.BgSurface;
            _lblCompNotice.Text = "";
            _lblCompNotice.Visible = false;
            card.Controls.Add(_lblCompNotice);

            _btnCompOpenFile = DarkTheme.CreateRoundedActionButton(
                "Open file",
                18,
                232,
                116,
                34,
                DarkTheme.AccentPrimary,
                DarkTheme.Display(9F, FontStyle.Bold));
            _btnCompOpenFile.CornerRadius = 17;
            _btnCompOpenFile.Click += (s, e) => PerformOpenFileAction();
            card.Controls.Add(_btnCompOpenFile);

            _btnCompOpenFolder = DarkTheme.CreateRoundedActionButton(
                "Open folder",
                142,
                232,
                122,
                34,
                DarkTheme.BgElevated,
                DarkTheme.Ui(9F, FontStyle.Bold));
            _btnCompOpenFolder.CornerRadius = 17;
            _btnCompOpenFolder.ShowBorder = true;
            _btnCompOpenFolder.Click += (s, e) => PerformOpenFolderAction();
            card.Controls.Add(_btnCompOpenFolder);

            _btnCompClose = DarkTheme.CreateRoundedActionButton(
                "Close",
                272,
                232,
                88,
                34,
                DarkTheme.BgElevated,
                DarkTheme.Ui(9F, FontStyle.Bold));
            _btnCompClose.CornerRadius = 17;
            _btnCompClose.ShowBorder = true;
            _btnCompClose.Click += (s, e) => this.Close();
            card.Controls.Add(_btnCompClose);

            _btnCompDetails = DarkTheme.CreateRoundedActionButton(
                "Details >>",
                card.Width - 114,
                232,
                96,
                34,
                DarkTheme.BgElevated,
                DarkTheme.Ui(8.5F, FontStyle.Regular));
            _btnCompDetails.CornerRadius = 17;
            _btnCompDetails.ShowBorder = true;
            _btnCompDetails.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnCompDetails.Click += (s, e) =>
            {
                _manualDetailsMode = true;
                SwitchToProgressMode();
            };
            card.Controls.Add(_btnCompDetails);

            _pnlCompleted.Controls.Add(card);
            this.Controls.Add(_pnlCompleted);
        }

        private Label MakeCompKeyLabel(int x, int y, int w, string text)
        {
            Label lbl = new BufferedLabel();
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(w, 20);
            lbl.Text = text;
            lbl.ForeColor = DarkTheme.TextMuted;
            lbl.BackColor = DarkTheme.BgSurface;
            return lbl;
        }

        private Label MakeCompValLabel(int x, int y, int w, string text)
        {
            Label lbl = new BufferedLabel();
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(w, 20);
            lbl.Text = text;
            lbl.ForeColor = DarkTheme.TextPrimary;
            lbl.BackColor = DarkTheme.BgSurface;
            return lbl;
        }

        private Label MakeKeyLabel(int x, int y, string text)
        {
            Label lbl = new BufferedLabel();
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(90, 20);
            lbl.Text = text;
            lbl.ForeColor = DarkTheme.TextMuted;
            lbl.BackColor = DarkTheme.BgSurface;
            return lbl;
        }

        private Label MakeRightBadgeLabel(int x, int y, int w, string text, Color fg)
        {
            Label lbl = new BufferedLabel();
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(w, 20);
            lbl.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            lbl.TextAlign = ContentAlignment.MiddleRight;
            lbl.Text = text;
            lbl.Font = DarkTheme.Mono(8.5F, FontStyle.Bold);
            lbl.ForeColor = fg;
            lbl.BackColor = DarkTheme.BgSurface;
            return lbl;
        }

        private Label MakeValueLabel(int x, int y, int w, string text)
        {
            Label lbl = new BufferedLabel();
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(w, 20);
            lbl.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            lbl.Text = text;
            lbl.AutoEllipsis = true;
            lbl.ForeColor = DarkTheme.TextPrimary;
            lbl.BackColor = DarkTheme.BgSurface;
            return lbl;
        }

        private RoundedButton MakeActionButton(string text, int x, int y, int w, Color bg)
        {
            RoundedButton b = DarkTheme.CreateRoundedActionButton(
                text,
                x,
                y,
                w,
                34,
                bg,
                DarkTheme.Ui(8.75F, FontStyle.Regular));
            b.CornerRadius = 17;
            if (bg != DarkTheme.AccentPrimary) b.ShowBorder = true;
            return b;
        }

        private Point CaptureCurrentCenter()
        {
            return new Point(this.Left + (this.Width / 2), this.Top + (this.Height / 2));
        }

        private void ApplyModeBounds(int targetW, int targetH, Point centerBeforeResize)
        {
            if (!this.Visible && !this.IsHandleCreated)
            {
                this.Size = new Size(targetW, targetH);
            }
            else if (this.WindowState == FormWindowState.Normal)
            {
                if (_preserveOffscreen || this.Location.X <= -1000 || this.Location.Y <= -1000)
                {
                    this.Size = new Size(targetW, targetH);
                }
                else
                {
                    CenterAroundPoint(centerBeforeResize, targetW, targetH);
                }
            }
            else if (this.WindowState == FormWindowState.Minimized)
            {
                this.WindowState = FormWindowState.Normal;
                if (!_preserveOffscreen && this.Location.X > -1000 && this.Location.Y > -1000)
                {
                    CenterAroundPoint(GetDefaultScreenCenter(), targetW, targetH);
                }
                else
                {
                    this.Size = new Size(targetW, targetH);
                }
            }
        }

        public void SwitchToCompletedMode()
        {
            if (_isCompletedMode && _pnlCompleted.Visible) return;
            // Capture center before MaximumSize/MinimumSize clamps Height while Top stays anchored.
            Point centerBeforeResize = CaptureCurrentCenter();
            _isCompletedMode = true;

            _pnlInProgress.Visible = false;
            _pnlCompleted.Visible = true;
            _pnlCompleted.BringToFront();

            this.Text = "Download Completed - " + _item.FileName;
            this.MinimumSize = new Size(560, 340);
            this.MaximumSize = new Size(860, 410);
            ApplyModeBounds(616, 350, centerBeforeResize);

            UpdateCompletedStats();
            DarkTheme.ApplyThemeToControlTree(_pnlCompleted);
            if (_meter != null) _meter.IsVerifying = false;
            if (_uiTimer != null) _uiTimer.Interval = 1000;
            this.BringToFront();
            this.Activate();
            if (_btnCompOpenFolder != null && _btnCompOpenFolder.Enabled)
            {
                _btnCompOpenFolder.Focus();
            }
        }

        public void SwitchToProgressMode()
        {
            // Capture center before MinimumSize/MaximumSize resizes Height while Top stays anchored.
            Point centerBeforeResize = CaptureCurrentCenter();
            _isCompletedMode = false;

            _pnlCompleted.Visible = false;
            _pnlInProgress.Visible = true;
            _pnlInProgress.BringToFront();

            if (_partInfoExpanded)
            {
                this.MinimumSize = new Size(660, 498);
                this.MaximumSize = Size.Empty;
                ApplyModeBounds(680, 542, centerBeforeResize);
            }
            else
            {
                this.MinimumSize = new Size(660, 374);
                this.MaximumSize = new Size(1600, 396);
                ApplyModeBounds(680, 378, centerBeforeResize);
            }

            this.Text = FormatProgressTitle();
            if (_uiTimer != null) _uiTimer.Interval = 250;
            RefreshStats();
        }

        public Action<string> OpenFileHandler { get; set; }
        public Action<string> OpenFolderHandler { get; set; }
        public bool CloseAfterOpenAction { get; set; }

        public void PerformOpenFileAction()
        {
            string path = _item != null ? _item.SavePath : null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            try
            {
                if (OpenFileHandler != null)
                {
                    OpenFileHandler(path);
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = path,
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Failed to open file:\r\n" + ex.Message, "Hyperfetch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            CloseAfterOpenActionIfFinished();
        }

        public void PerformOpenFolderAction()
        {
            string path = _item != null ? _item.SavePath : null;

            try
            {
                if (OpenFolderHandler != null)
                {
                    OpenFolderHandler(path);
                }
                else if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                }
                else
                {
                    string dir = string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        Process.Start("explorer.exe", "\"" + dir + "\"");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Failed to open folder:\r\n" + ex.Message, "Hyperfetch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            CloseAfterOpenActionIfFinished();
        }

        private void CloseAfterOpenActionIfFinished()
        {
            if (!CloseAfterOpenAction) return;
            if (!_isCompletedMode) return;
            if (this.IsDisposed) return;
            this.Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                this.Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private bool CheckSavePathExists(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            long nowMs = _existsClock.ElapsedMilliseconds;
            if (string.Equals(_lastCheckedExistsPath, path, StringComparison.OrdinalIgnoreCase) &&
                (nowMs - _lastCheckedExistsTickMs) < 1500)
            {
                return _lastCheckedExistsValue;
            }
            bool exists = false;
            try { exists = File.Exists(path); } catch { }
            _lastCheckedExistsPath = path;
            _lastCheckedExistsValue = exists;
            _lastCheckedExistsTickMs = nowMs;
            return exists;
        }

        private static string FormatShortSha(string sha)
        {
            if (string.IsNullOrEmpty(sha)) return "Computing...";
            if (sha.Length <= 38) return sha;
            return sha.Substring(0, 18) + "..." + sha.Substring(sha.Length - 16);
        }

        private void SetToolTipIfChanged(Control ctrl, string text, ref string cached)
        {
            if (_tip == null || ctrl == null) return;
            string safe = text ?? "";
            if (cached == safe) return;
            cached = safe;
            _tip.SetToolTip(ctrl, safe);
        }

        private void UpdateCompletedStats()
        {
            if (this.IsDisposed || _pnlCompleted == null) return;

            DarkTheme.SetControlText(this, "Download Completed - " + _item.FileName);
            DarkTheme.SetControlText(_lblCompTitle,
                string.IsNullOrEmpty(_item.ExpectedHash) ? "Download complete" : "Download complete (checksum verified)");
            string cat = _item.Category ?? "General";
            Color catCol = DarkTheme.GetCategoryAccentColor(cat);
            DarkTheme.SetControlText(_lblCompCategory, cat);
            if (_lblCompCategory != null && _lblCompCategory.ForeColor != catCol) _lblCompCategory.ForeColor = catCol;
            if (_compCatPill != null && _compCatPill.StrokeColor != catCol)
            {
                _compCatPill.StrokeColor = catCol;
                _compCatPill.Invalidate();
            }
            DarkTheme.SetControlText(_lblCompFileName, _item.FileName);

            long total = _item.TotalBytes > 0 ? _item.TotalBytes : _item.DownloadedBytes;
            DarkTheme.SetControlText(_lblCompSize, FormatUtils.FormatBytes(total));
            DarkTheme.SetControlText(_lblCompServer, ProbeDisplay.ServerLocationLabel(_item));
            string compLat = _item.LatencyMs.HasValue && _item.LatencyMs.Value > 0
                ? (_item.LatencyMs.Value + " ms")
                : "-";
            Color compLatCol = _item.LatencyMs.HasValue && _item.LatencyMs.Value > 0
                ? DarkTheme.GetLatencyColor(_item.LatencyMs.Value)
                : DarkTheme.TextMuted;
            DarkTheme.SetControlText(_lblCompLatency, compLat);
            if (_lblCompLatency != null && _lblCompLatency.ForeColor != compLatCol)
                _lblCompLatency.ForeColor = compLatCol;
            DarkTheme.SetControlText(_lblCompSavePath, _item.SavePath ?? "-");
            if (_lblCompSha != null)
            {
                DarkTheme.SetControlText(_lblCompSha, FormatShortSha(_item.Sha256));
            }
            if (_btnCompCopySha != null)
            {
                bool hasSha = !string.IsNullOrEmpty(_item.Sha256);
                if (_btnCompCopySha.Enabled != hasSha) _btnCompCopySha.Enabled = hasSha;
            }

            if (_tip != null)
            {
                SetToolTipIfChanged(_lblCompFileName, _item.FileName + "\r\nURL: " + _item.Url, ref _lastTipFileName);
                SetToolTipIfChanged(_lblCompSavePath, _item.SavePath, ref _lastTipSavePath);
                if (!string.IsNullOrEmpty(_item.Sha256))
                {
                    SetToolTipIfChanged(_lblCompSize, "SHA-256: " + _item.Sha256, ref _lastTipSize);
                    SetToolTipIfChanged(_lblCompSha, "SHA-256: " + _item.Sha256, ref _lastTipSha);
                }
            }

            if (_item.ActiveSeconds > 0.5)
            {
                string durStr = FormatUtils.FormatEta((long)_item.ActiveSeconds, 1);
                double avgSpeed = total / _item.ActiveSeconds;
                DarkTheme.SetControlText(_lblCompDuration, durStr);
                DarkTheme.SetControlText(_lblCompSpeed, FormatUtils.FormatSpeed(avgSpeed));
            }
            else if (!string.IsNullOrEmpty(_item.CompletedAt))
            {
                DarkTheme.SetControlText(_lblCompDuration, _item.CompletedAt);
                DarkTheme.SetControlText(_lblCompSpeed, "-");
            }
            else
            {
                DarkTheme.SetControlText(_lblCompDuration, "Completed");
                DarkTheme.SetControlText(_lblCompSpeed, "-");
            }

            bool exists = CheckSavePathExists(_item.SavePath);
            if (_btnCompOpenFile.Enabled != exists) _btnCompOpenFile.Enabled = exists;
            if (!exists)
            {
                if (_lblCompNotice.ForeColor != DarkTheme.TextAccentWarn) _lblCompNotice.ForeColor = DarkTheme.TextAccentWarn;
                DarkTheme.SetControlText(_lblCompNotice, "File not found at destination folder.");
                if (!_lblCompNotice.Visible) _lblCompNotice.Visible = true;
            }
            else if (!string.IsNullOrEmpty(_item.PostActionStatus))
            {
                bool warnPost = _item.PostActionStatus.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                _item.PostActionStatus.IndexOf("threat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                _item.PostActionStatus.IndexOf("warn", StringComparison.OrdinalIgnoreCase) >= 0;
                Color postCol = warnPost ? DarkTheme.TextAccentWarn : DarkTheme.TextAccentSuccess;
                if (_lblCompNotice.ForeColor != postCol) _lblCompNotice.ForeColor = postCol;
                DarkTheme.SetControlText(_lblCompNotice, _item.PostActionStatus);
                if (!_lblCompNotice.Visible) _lblCompNotice.Visible = true;
            }
            else
            {
                DarkTheme.SetControlText(_lblCompNotice, "");
                if (_lblCompNotice.Visible) _lblCompNotice.Visible = false;
            }
        }

        public void RefreshStats()
        {
            if (this.IsDisposed) return;

            if (_item.Status == "Completed")
            {
                if (!_manualDetailsMode && !_isCompletedMode)
                {
                    SwitchToCompletedMode();
                    return;
                }
                if (_isCompletedMode)
                {
                    UpdateCompletedStats();
                    return;
                }
            }
            else
            {
                if (_isCompletedMode)
                {
                    _isCompletedMode = false;
                    _manualDetailsMode = false;
                    SwitchToProgressMode();
                    return;
                }
            }

            if (_btnReturnSummary != null)
            {
                bool wantRet = (_item.Status == "Completed");
                if (_btnReturnSummary.Visible != wantRet) _btnReturnSummary.Visible = wantRet;
            }

            bool verifying = string.Equals(_item.Status, "Verifying", StringComparison.OrdinalIgnoreCase);
            if (_uiTimer != null)
            {
                int targetInterval = verifying ? 100 : 250;
                if (_uiTimer.Interval != targetInterval) _uiTimer.Interval = targetInterval;
            }

            DarkTheme.SetControlText(this, FormatProgressTitle());
            DarkTheme.SetControlText(_lblUrl, _item.Url);
            DarkTheme.SetControlText(_lblHeroFile, _item.FileName);
            double displayPct = verifying ? 100.0 : _item.ProgressPercent;
            DarkTheme.SetControlText(_lblHeroPercent, string.Format("{0:0.0}%", displayPct));
            Color heroCol;
            if (_item.Status == DownloadStatus.Error)
                heroCol = DarkTheme.TextAccentDanger;
            else if (verifying)
                heroCol = DarkTheme.TextAccentPurple;
            else if (_item.Status == DownloadStatus.Paused)
                heroCol = DarkTheme.TextAccentWarn;
            else if (_item.Status == DownloadStatus.Completed || _item.ProgressPercent >= 99.9)
                heroCol = DarkTheme.TextAccentSuccess;
            else
                heroCol = DarkTheme.AccentOnSurface;
            if (_lblHeroPercent.ForeColor != heroCol) _lblHeroPercent.ForeColor = heroCol;

            List<SegmentState> segs = DarkTheme.SnapshotSegments(_item);
            int totalParts = segs.Count;
            int activeParts = 0;
            for (int sIdx = 0; sIdx < totalParts; sIdx++)
            {
                string st = segs[sIdx].Status;
                if (st == "Receiving" || st == "Connecting") activeParts++;
            }
            DarkTheme.SetControlText(_lblPartsBadge, totalParts > 0 ? string.Format("{0}/{1} parts", activeParts, totalParts) : "Single stream");

            if (_meter != null)
            {
                _meter.IsVerifying = verifying;
                _meter.Value = displayPct;
            }
            string statusText = verifying
                ? ("Verifying file integrity" + VerifyingAnimation.GetDots())
                : (_item.Status ?? "");
            DarkTheme.SetControlText(_lblStatus, statusText);
            Color stCol = DarkTheme.GetStatusAccentColor(_item.Status);
            if (_lblStatus.ForeColor != stCol) _lblStatus.ForeColor = stCol;

            if (!string.IsNullOrEmpty(_item.ErrorMessage))
            {
                if (_verifyBanner != null && _verifyBanner.Visible) _verifyBanner.Visible = false;
                if (_lblNotice != null)
                {
                    if (_lblNotice.ForeColor != DarkTheme.TextAccentDanger) _lblNotice.ForeColor = DarkTheme.TextAccentDanger;
                    DarkTheme.SetControlText(_lblNotice, "Error: " + _item.ErrorMessage);
                    if (!_lblNotice.Visible) _lblNotice.Visible = true;
                }
            }
            else if (verifying)
            {
                if (_lblNotice != null && _lblNotice.Visible) _lblNotice.Visible = false;
                if (_verifyBanner != null)
                {
                    string verifyMsg = !string.IsNullOrWhiteSpace(_item.ExpectedHash)
                        ? "Download reached 100%. Flushing to disk and verifying checksum..."
                        : "Download reached 100%. Flushing to disk and verifying file integrity (SHA-256)...";
                    _verifyBanner.MessageText = verifyMsg;
                    if (!_verifyBanner.Visible) _verifyBanner.Visible = true;
                }
            }
            else if (!string.IsNullOrEmpty(_item.RestartReason))
            {
                if (_verifyBanner != null && _verifyBanner.Visible) _verifyBanner.Visible = false;
                if (_lblNotice != null)
                {
                    if (_lblNotice.ForeColor != DarkTheme.TextAccentWarn) _lblNotice.ForeColor = DarkTheme.TextAccentWarn;
                    DarkTheme.SetControlText(_lblNotice, "Notice: " + _item.RestartReason);
                    if (!_lblNotice.Visible) _lblNotice.Visible = true;
                }
            }
            else
            {
                if (_verifyBanner != null && _verifyBanner.Visible) _verifyBanner.Visible = false;
                if (_lblNotice != null && _lblNotice.Visible) _lblNotice.Visible = false;
            }

            DarkTheme.SetControlText(_lblServer, ProbeDisplay.ServerLocationLabel(_item));
            if (_lblLatencyBadge != null)
            {
                string latText = _item.LatencyMs.HasValue && _item.LatencyMs.Value > 0
                    ? ("Latency: " + _item.LatencyMs.Value + " ms")
                    : "Latency: -";
                Color latCol = _item.LatencyMs.HasValue && _item.LatencyMs.Value > 0
                    ? DarkTheme.GetLatencyColor(_item.LatencyMs.Value)
                    : DarkTheme.TextMuted;
                DarkTheme.SetControlText(_lblLatencyBadge, latText);
                if (_lblLatencyBadge.ForeColor != latCol) _lblLatencyBadge.ForeColor = latCol;
            }

            DarkTheme.SetControlText(_lblSize, "Size: " + FormatUtils.FormatBytes(_item.TotalBytes));
            DarkTheme.SetControlText(_lblDownloaded, string.Format("{0}  ({1:0.0}%)", FormatUtils.FormatBytes(_item.DownloadedBytes), displayPct));
            if (verifying)
            {
                DarkTheme.SetControlText(_lblSpeed, "Checking integrity...");
                if (_lblSpeed.ForeColor != DarkTheme.TextAccentPurple) _lblSpeed.ForeColor = DarkTheme.TextAccentPurple;
                DarkTheme.SetControlText(_lblEta, "");
                if (_lblEta.Visible) _lblEta.Visible = false;
            }
            else
            {
                if (!_lblEta.Visible) _lblEta.Visible = true;
                DarkTheme.SetControlText(_lblSpeed, FormatUtils.FormatSpeed(_item.SpeedBps));
                Color spdCol = _item.SpeedBps > 0 ? DarkTheme.TextAccentCyan : DarkTheme.TextMuted;
                if (_lblSpeed.ForeColor != spdCol) _lblSpeed.ForeColor = spdCol;

                long rem = Math.Max(0L, _item.TotalBytes - _item.DownloadedBytes);
                string etaFmt = FormatUtils.FormatEta(rem, _item.SpeedBps);
                string etaDisp = _item.Status == DownloadStatus.Completed
                    ? "ETA: Done"
                    : (etaFmt == "--" ? "ETA: --" : ("ETA: " + etaFmt + " left"));
                DarkTheme.SetControlText(_lblEta, etaDisp);
            }
            DarkTheme.SetControlText(_lblResume, "Resume: " + (_item.SupportsRange ? "Yes" : "No"));
            Color resCol = _item.SupportsRange ? DarkTheme.TextAccentSuccess : DarkTheme.TextAccentWarn;
            if (_lblResume.ForeColor != resCol) _lblResume.ForeColor = resCol;

            bool canPause = _item.Status != "Completed" && !verifying;
            if (_btnPauseResume.Enabled != canPause) _btnPauseResume.Enabled = canPause;
            bool isRunning = (_item.Status == "Downloading" || _item.Status == "Connecting" || _item.Status == "Verifying");
            string prText = isRunning ? "Pause" : "Resume";
            _btnPauseResume.IconName = isRunning ? "pause" : "play";
            DarkTheme.SetControlText(_btnPauseResume, prText);

            bool canOpen = _item.Status == "Completed" && CheckSavePathExists(_item.SavePath);
            if (_btnOpenFile.Enabled != canOpen) _btnOpenFile.Enabled = canOpen;

            _segBar.SetItem(_item);

            if (totalParts > 0 || _lvSegments.Items.Count > 0)
            {
                _lvSegments.BeginUpdate();
                while (_lvSegments.Items.Count < segs.Count)
                {
                    LVItem lvi = new LVItem("");
                    LVSubItemHelper.AddSubItem(lvi, "");
                    LVSubItemHelper.AddSubItem(lvi, "");
                    LVSubItemHelper.AddSubItem(lvi, "");
                    LVSubItemHelper.AddSubItem(lvi, "");
                    _lvSegments.Items.Add(lvi);
                }
                while (_lvSegments.Items.Count > segs.Count)
                {
                    _lvSegments.Items.RemoveAt(_lvSegments.Items.Count - 1);
                }

                for (int i = 0; i < segs.Count; i++)
                {
                    SegmentState s = segs[i];
                    LVItem row = _lvSegments.Items[i];
                    string stDisp = s.Status == "Receiving" ? "Receiving Data" : s.Status;
                    Set(row, 0, s.Id.ToString());
                    Set(row, 1, stDisp);
                    Set(row, 2, FormatUtils.FormatBytes(s.DownloadedBytes));
                    Set(row, 3, FormatUtils.FormatBytes(s.TotalBytes));
                    Set(row, 4, FormatUtils.FormatSpeed(s.SpeedBps));
                }
                _lvSegments.EndUpdate();
            }
        }

        private static void Set(LVItem row, int idx, string text)
        {
            string safe = text ?? "";
            if (row.SubItems[idx].Text != safe) row.SubItems[idx].Text = safe;
        }

        private void CleanupResources()
        {
            if (_uiTimer != null)
            {
                _uiTimer.Stop();
                _uiTimer.Dispose();
                _uiTimer = null;
            }
            if (_tip != null)
            {
                _tip.Dispose();
                _tip = null;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_uiTimer != null)
            {
                _uiTimer.Stop();
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            CleanupResources();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) CleanupResources();
            base.Dispose(disposing);
        }
    }
}
