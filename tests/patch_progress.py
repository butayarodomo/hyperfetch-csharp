import io

# ---------------------------------------------------------------- MeterRule control
p = 'src/CustomControls.cs'
s = io.open(p, encoding='utf-8').read()

anchor = "    public class SegmentVisualizerPanel : Panel"
assert anchor in s
meter = '''    /// <summary>
    /// A 4px progress rule. A download at 40% has to be readable at a glance without hunting
    /// for a number, so the bar is the primary signal and the percentage sits above it.
    /// </summary>
    public class MeterRule : Control
    {
        private double _value;

        public double Value
        {
            get { return _value; }
            set
            {
                double v = Math.Max(0.0, Math.Min(100.0, value));
                if (Math.Abs(v - _value) < 0.05) return;
                _value = v;
                this.Invalidate();
            }
        }

        public MeterRule()
        {
            this.SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                          ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.DoubleBuffered = true;
            this.Height = 4;
            this.BackColor = DarkTheme.BgSurface;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle bar = new Rectangle(0, 0, this.ClientSize.Width, Math.Max(3, this.Height));
            using (SolidBrush track = new SolidBrush(DarkTheme.BgElevated))
            {
                g.FillRectangle(track, bar);
            }

            int fillW = (int)Math.Round(bar.Width * _value / 100.0);
            if (fillW <= 0) return;

            using (SolidBrush fill = new SolidBrush(_value >= 99.9 ? DarkTheme.AccentSuccess : DarkTheme.AccentPrimary))
            {
                g.FillRectangle(fill, new Rectangle(bar.X, bar.Y, fillW, bar.Height));
            }
        }
    }

'''
s = s.replace(anchor, meter + anchor, 1)
io.open(p, 'w', encoding='utf-8', newline='').write(s)

# ---------------------------------------------------------------- progress form
p = 'src/DownloadProgressForm.cs'
s = io.open(p, encoding='utf-8').read()

s = s.replace('''        private Label _lblResume;
        private SegmentVisualizerPanel _segBar;''',
'''        private Label _lblResume;
        private Label _lblHeroPercent;
        private Label _lblHeroFile;
        private MeterRule _meter;
        private SegmentVisualizerPanel _segBar;''', 1)

start = s.index("        private void InitializeProgressLayout()")
end = s.index("        private void InitializeCompletedLayout()")

new_layout = '''        private void InitializeProgressLayout()
        {
            _pnlInProgress = new Panel();
            _pnlInProgress.Dock = DockStyle.Fill;
            _pnlInProgress.BackColor = DarkTheme.BgCanvas;

            RoundedCardPanel statsCard = new RoundedCardPanel();
            statsCard.Dock = DockStyle.Top;
            statsCard.Height = 222;
            statsCard.CornerRadius = 12;
            statsCard.FillColor = DarkTheme.BgSurface;
            statsCard.StrokeColor = DarkTheme.BorderSubtle;

            // Hero row: the number the user opened this window for, plus what is transferring.
            _lblHeroPercent = new BufferedLabel();
            _lblHeroPercent.Text = "0.0%";
            _lblHeroPercent.Location = new Point(18, 10);
            _lblHeroPercent.Size = new Size(150, 40);
            _lblHeroPercent.Font = DarkTheme.Mono(23F, FontStyle.Bold);
            _lblHeroPercent.ForeColor = DarkTheme.TextPrimary;
            _lblHeroPercent.BackColor = DarkTheme.BgSurface;
            statsCard.Controls.Add(_lblHeroPercent);

            _lblHeroFile = new BufferedLabel();
            _lblHeroFile.Text = _item.FileName;
            _lblHeroFile.Location = new Point(174, 12);
            _lblHeroFile.Size = new Size(statsCard.Width - 360, 20);
            _lblHeroFile.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _lblHeroFile.Font = DarkTheme.Display(10F, FontStyle.Bold);
            _lblHeroFile.ForeColor = DarkTheme.TextPrimary;
            _lblHeroFile.BackColor = DarkTheme.BgSurface;
            _lblHeroFile.AutoEllipsis = true;
            statsCard.Controls.Add(_lblHeroFile);

            _lblUrl = new BufferedLabel();
            _lblUrl.Text = _item.Url;
            _lblUrl.Location = new Point(174, 33);
            _lblUrl.Size = new Size(statsCard.Width - 360, 16);
            _lblUrl.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _lblUrl.Font = DarkTheme.Mono(8F, FontStyle.Regular);
            _lblUrl.ForeColor = DarkTheme.TextMuted;
            _lblUrl.BackColor = DarkTheme.BgSurface;
            _lblUrl.AutoEllipsis = true;
            statsCard.Controls.Add(_lblUrl);

            _lblStatus = new BufferedLabel();
            _lblStatus.Text = _item.Status;
            _lblStatus.Location = new Point(statsCard.Width - 190, 17);
            _lblStatus.Size = new Size(172, 20);
            _lblStatus.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _lblStatus.TextAlign = ContentAlignment.MiddleRight;
            _lblStatus.Font = DarkTheme.Ui(9F, FontStyle.Bold);
            _lblStatus.ForeColor = DarkTheme.TextPrimary;
            _lblStatus.BackColor = DarkTheme.BgSurface;
            statsCard.Controls.Add(_lblStatus);

            _meter = new MeterRule();
            _meter.Location = new Point(18, 52);
            _meter.Size = new Size(statsCard.Width - 36, 4);
            _meter.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _meter.BackColor = DarkTheme.BgSurface;
            statsCard.Controls.Add(_meter);

            int keyX = 18;
            int valX = 132;
            int keyRX = 366;
            int valRX = 486;

            statsCard.Controls.Add(MakeKeyLabel(keyX, 74, "Total size"));
            _lblSize = MakeValueLabel(valX, 74, 200, "-");
            _lblSize.Font = DarkTheme.Mono(9F, FontStyle.Regular);
            statsCard.Controls.Add(_lblSize);

            statsCard.Controls.Add(MakeKeyLabel(keyRX, 74, "Transfer rate"));
            _lblSpeed = MakeValueLabel(valRX, 74, 170, "-");
            _lblSpeed.ForeColor = DarkTheme.AccentPrimary;
            _lblSpeed.Font = DarkTheme.Mono(9F, FontStyle.Bold);
            statsCard.Controls.Add(_lblSpeed);

            statsCard.Controls.Add(MakeKeyLabel(keyX, 100, "Downloaded"));
            _lblDownloaded = MakeValueLabel(valX, 100, 200, "-");
            _lblDownloaded.Font = DarkTheme.Mono(9F, FontStyle.Regular);
            statsCard.Controls.Add(_lblDownloaded);

            statsCard.Controls.Add(MakeKeyLabel(keyRX, 100, "Time left"));
            _lblEta = MakeValueLabel(valRX, 100, 170, "-");
            _lblEta.Font = DarkTheme.Mono(9F, FontStyle.Regular);
            statsCard.Controls.Add(_lblEta);

            statsCard.Controls.Add(MakeKeyLabel(keyX, 126, "Resume support"));
            _lblResume = MakeValueLabel(valX, 126, 200, "Yes");
            _lblResume.Font = DarkTheme.Ui(9F, FontStyle.Regular);
            statsCard.Controls.Add(_lblResume);

            Label lblSegTitle = MakeKeyLabel(18, 158, "BYTE-RANGE MAP");
            lblSegTitle.Width = 420;
            lblSegTitle.Font = DarkTheme.PaintFontHeader;
            lblSegTitle.ForeColor = DarkTheme.TextMuted;
            statsCard.Controls.Add(lblSegTitle);

            _segBar = new SegmentVisualizerPanel();
            _segBar.Location = new Point(18, 178);
            _segBar.Size = new Size(statsCard.Width - 36, 28);
            _segBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            statsCard.Controls.Add(_segBar);

            Panel topGap = new Panel();
            topGap.Dock = DockStyle.Top;
            topGap.Height = 10;
            topGap.BackColor = DarkTheme.BgCanvas;

            Panel bottomActions = new Panel();
            bottomActions.Dock = DockStyle.Bottom;
            bottomActions.Height = 46;
            bottomActions.BackColor = DarkTheme.BgCanvas;

            _btnPauseResume = MakeActionButton("Pause", 0, 6, 120, DarkTheme.BgElevated);
            _btnPauseResume.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnPauseResume.Click += (s, e) =>
            {
                if (_onTogglePauseResume != null) _onTogglePauseResume(_item);
                RefreshStats();
            };
            bottomActions.Controls.Add(_btnPauseResume);

            _btnOpenFile = MakeActionButton("Open file", 130, 6, 120, DarkTheme.AccentPrimary);
            _btnOpenFile.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnOpenFile.Click += (s, e) => PerformOpenFileAction();
            bottomActions.Controls.Add(_btnOpenFile);

            _btnOpenFolder = MakeActionButton("Open folder", 260, 6, 120, DarkTheme.BgElevated);
            _btnOpenFolder.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnOpenFolder.Click += (s, e) => PerformOpenFolderAction();
            bottomActions.Controls.Add(_btnOpenFolder);

            _btnReturnSummary = MakeActionButton("Summary", 390, 6, 110, DarkTheme.BgElevated);
            _btnReturnSummary.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnReturnSummary.Visible = false;
            _btnReturnSummary.Click += (s, e) =>
            {
                _manualDetailsMode = false;
                SwitchToCompletedMode();
            };
            bottomActions.Controls.Add(_btnReturnSummary);

            RoundedButton btnClose = MakeActionButton("Close", bottomActions.Width - 110, 6, 110, DarkTheme.BgElevated);
            btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnClose.Click += (s, e) => this.Close();
            bottomActions.Controls.Add(btnClose);

            Panel bottomGap = new Panel();
            bottomGap.Dock = DockStyle.Bottom;
            bottomGap.Height = 8;
            bottomGap.BackColor = DarkTheme.BgCanvas;

            RoundedCardPanel segmentsCard = new RoundedCardPanel();
            segmentsCard.Dock = DockStyle.Fill;
            segmentsCard.CornerRadius = 12;
            segmentsCard.FillColor = DarkTheme.BgSurface;
            segmentsCard.StrokeColor = DarkTheme.BorderSubtle;
            segmentsCard.Padding = new Padding(10, 8, 10, 8);

            _lvSegments = new BufferedListView();
            _lvSegments.Dock = DockStyle.Fill;
            _lvSegments.EmptyStateText = "No segment plan yet. The first probe decides how many connections this file gets.";
            _lvSegments.Columns.Add("#", 40);
            _lvSegments.Columns.Add("Range", 240);
            _lvSegments.Columns.Add("Moved", 170);
            _lvSegments.Columns.Add("Rate", 110);
            _lvSegments.Columns.Add("State", 120);
            DarkTheme.ConfigureDarkListView(_lvSegments, -1);
            segmentsCard.Controls.Add(_lvSegments);

            Panel gapBeforeSegments = new Panel();
            gapBeforeSegments.Dock = DockStyle.Top;
            gapBeforeSegments.Height = 10;
            gapBeforeSegments.BackColor = DarkTheme.BgCanvas;

            _pnlInProgress.Controls.Add(segmentsCard);
            _pnlInProgress.Controls.Add(gapBeforeSegments);
            _pnlInProgress.Controls.Add(bottomGap);
            _pnlInProgress.Controls.Add(bottomActions);
            _pnlInProgress.Controls.Add(topGap);
            _pnlInProgress.Controls.Add(statsCard);

            this.Controls.Add(_pnlInProgress);
        }

'''
s = s[:start] + new_layout + s[end:]

# hero values in RefreshStats
old_refresh = '''            DarkTheme.SetControlText(this, string.Format("{0:0.0}% - {1}", _item.ProgressPercent, _item.FileName));
            DarkTheme.SetControlText(_lblUrl, _item.Url);'''
assert old_refresh in s
new_refresh = '''            DarkTheme.SetControlText(this, string.Format("{0:0.0}% - {1}", _item.ProgressPercent, _item.FileName));
            DarkTheme.SetControlText(_lblUrl, _item.Url);
            DarkTheme.SetControlText(_lblHeroFile, _item.FileName);
            DarkTheme.SetControlText(_lblHeroPercent, string.Format("{0:0.0}%", _item.ProgressPercent));
            Color heroCol = _item.ProgressPercent >= 99.9 ? DarkTheme.AccentSuccess : DarkTheme.TextPrimary;
            if (_lblHeroPercent.ForeColor != heroCol) _lblHeroPercent.ForeColor = heroCol;
            if (_meter != null) _meter.Value = _item.ProgressPercent;'''
s = s.replace(old_refresh, new_refresh, 1)

# completed view copy: no emoji in UI text, sage instead of accent
s = s.replace('_lblCompTitle.Text = "✔ Download Completed";', '_lblCompTitle.Text = "Download complete";', 1)
s = s.replace('string.IsNullOrEmpty(_item.ExpectedHash) ? "✔ Download Completed" : "✔ Download Completed (checksum verified)");',
              'string.IsNullOrEmpty(_item.ExpectedHash) ? "Download complete" : "Download complete (checksum verified)");', 1)
s = s.replace('''            _lblCompTitle.Font = new Font("Segoe UI Semibold", 12F, FontStyle.Bold);
            _lblCompTitle.ForeColor = DarkTheme.AccentPrimary;''',
'''            _lblCompTitle.Font = DarkTheme.Display(13F, FontStyle.Bold);
            _lblCompTitle.ForeColor = DarkTheme.AccentSuccess;''', 1)

# completed card radius + fonts of the value labels
s = s.replace('''            card.CornerRadius = 16;
            card.FillColor = DarkTheme.BgSurface;''',
'''            card.CornerRadius = 12;
            card.FillColor = DarkTheme.BgSurface;''', 1)
s = s.replace('''            _lblCompFileName.Font = new Font("Segoe UI", 10.5F, FontStyle.Bold);''',
'''            _lblCompFileName.Font = DarkTheme.Display(11F, FontStyle.Bold);''', 1)

# window font
s = s.replace('this.Font = new Font("Segoe UI", 9F, FontStyle.Regular);',
              'this.Font = DarkTheme.Ui(9F, FontStyle.Regular);', 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)
print("progress form patched")
