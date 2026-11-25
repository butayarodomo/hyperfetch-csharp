import io

p = 'src/MainForm.cs'
s = io.open(p, encoding='utf-8').read()

start = s.index("        private void InitializeUi()")
end = s.index("        private RoundedButton CreateToolbarButton(")

new_ui = '''        private void InitializeUi()
        {
            this.Text = "HyperFetch";
            this.Size = new Size(1180, 700);
            this.MinimumSize = new Size(980, 560);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Icon = IconFactory.CreateAppIcon(false);
            this.Padding = new Padding(0);
            this.BackColor = DarkTheme.BgCanvas;
            DarkTheme.ApplyDarkWindowChrome(this);

            Font ghostFont = DarkTheme.Ui(9F, FontStyle.Regular);

            // ------------------------------------------------ header
            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 64;
            header.BackColor = DarkTheme.BgCanvas;

            Panel headerRule = new Panel();
            headerRule.Dock = DockStyle.Bottom;
            headerRule.Height = 1;
            headerRule.BackColor = DarkTheme.BorderSubtle;
            header.Controls.Add(headerRule);

            PictureBox brandMark = new PictureBox();
            using (Icon appIcon = IconFactory.CreateAppIcon(false)) brandMark.Image = appIcon.ToBitmap();
            brandMark.SizeMode = PictureBoxSizeMode.Zoom;
            brandMark.Location = new Point(20, 18);
            brandMark.Size = new Size(26, 26);
            brandMark.BackColor = DarkTheme.BgCanvas;
            header.Controls.Add(brandMark);

            BufferedLabel lblBrand = new BufferedLabel();
            lblBrand.Text = "HyperFetch";
            lblBrand.Font = DarkTheme.Display(12.5F, FontStyle.Bold);
            lblBrand.ForeColor = DarkTheme.TextPrimary;
            lblBrand.BackColor = DarkTheme.BgCanvas;
            lblBrand.Location = new Point(56, 9);
            lblBrand.Size = new Size(176, 24);
            header.Controls.Add(lblBrand);

            BufferedLabel lblBrandSub = new BufferedLabel();
            lblBrandSub.Text = "v" + AppConstants.Version + "  ·  segmented transfer";
            lblBrandSub.Font = DarkTheme.Ui(8F, FontStyle.Regular);
            lblBrandSub.ForeColor = DarkTheme.TextMuted;
            lblBrandSub.BackColor = DarkTheme.BgCanvas;
            lblBrandSub.Location = new Point(57, 33);
            lblBrandSub.Size = new Size(220, 16);
            header.Controls.Add(lblBrandSub);

            // Primary action first, then quiet text actions. One filled button on the screen.
            int hx = 248;
            RoundedButton btnNew = DarkTheme.CreateRoundedActionButton(
                "New download", hx, 16, 132, 32, DarkTheme.AccentPrimary, DarkTheme.Display(9F, FontStyle.Bold));
            btnNew.Click += (s, e) => ShowAddUrlDialog();
            header.Controls.Add(btnNew);
            hx += 144;

            header.Controls.Add(CreateToolbarButton("Resume", ref hx, DarkTheme.BgElevated, (s, e) => ResumeSelected()));
            header.Controls.Add(CreateToolbarButton("Pause", ref hx, DarkTheme.BgElevated, (s, e) => PauseSelected()));
            header.Controls.Add(CreateToolbarButton("Remove", ref hx, DarkTheme.BgElevated, (s, e) => DeleteSelected()));
            header.Controls.Add(CreateToolbarButton("Open folder", ref hx, DarkTheme.BgElevated, (s, e) => OpenSelectedFolder()));
            header.Controls.Add(CreateToolbarButton("Extension", ref hx, DarkTheme.BgElevated, (s, e) => InstallExtensionWithFeedback()));

            _speedMenu = BuildSpeedPresetMenu();

            FlowLayoutPanel utilities = new FlowLayoutPanel();
            utilities.Dock = DockStyle.Right;
            utilities.FlowDirection = FlowDirection.RightToLeft;
            utilities.WrapContents = false;
            utilities.AutoSize = true;
            utilities.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            utilities.Padding = new Padding(0, 17, 16, 0);
            utilities.BackColor = DarkTheme.BgCanvas;
            header.Controls.Add(utilities);

            _btnThemeToggle = DarkTheme.CreateRoundedActionButton(
                DarkTheme.IsLightMode ? "Theme: Light" : "Theme: Dark", 0, 0, 104, 30, DarkTheme.BgElevated, ghostFont);
            _btnThemeToggle.Margin = new Padding(4, 0, 0, 0);
            _btnThemeToggle.Click += (s, e) => ApplyThemeMode(DarkTheme.IsLightMode ? "Dark" : "Light");
            utilities.Controls.Add(_btnThemeToggle);

            _btnSpeedLimit = DarkTheme.CreateRoundedActionButton(
                FormatUtils.FormatSpeedButtonLabel(_config.SpeedLimitKbps), 0, 0, 150, 30, DarkTheme.BgElevated, ghostFont);
            _btnSpeedLimit.Margin = new Padding(4, 0, 0, 0);
            _btnSpeedLimit.Click += (s, e) =>
            {
                _speedMenu.Show(_btnSpeedLimit, new Point(0, _btnSpeedLimit.Height + 4));
            };
            utilities.Controls.Add(_btnSpeedLimit);

            // ------------------------------------------------ left rail: queues
            Panel rail = new Panel();
            rail.Dock = DockStyle.Left;
            rail.Width = 220;
            rail.BackColor = DarkTheme.BgCanvas;

            Panel railRule = new Panel();
            railRule.Dock = DockStyle.Right;
            railRule.Width = 1;
            railRule.BackColor = DarkTheme.BorderSubtle;
            rail.Controls.Add(railRule);

            BufferedLabel lblQueues = new BufferedLabel();
            lblQueues.Text = "QUEUES";
            lblQueues.Font = DarkTheme.PaintFontHeader;
            lblQueues.ForeColor = DarkTheme.TextMuted;
            lblQueues.BackColor = DarkTheme.BgCanvas;
            lblQueues.Location = new Point(20, 18);
            lblQueues.Size = new Size(160, 16);
            rail.Controls.Add(lblQueues);

            Panel railListHost = new Panel();
            railListHost.Dock = DockStyle.Fill;
            railListHost.Padding = new Padding(8, 40, 8, 6);
            railListHost.BackColor = DarkTheme.BgCanvas;

            _lstCategories = new BufferedCategoryList();
            _lstCategories.Dock = DockStyle.Fill;
            _lstCategories.SetCategories(new string[]
            {
                "All Downloads",
                "Unfinished",
                "Finished",
                "Compressed",
                "Programs",
                "Video",
                "Music",
                "Documents",
                "General"
            });
            _lstCategories.SelectedIndex = 0;
            _lstCategories.SelectedIndexChanged += (s, e) =>
            {
                _selectedCategory = _lstCategories.SelectedItem != null ? _lstCategories.SelectedItem : "All Downloads";
                RefreshDownloadTable();
            };
            railListHost.Controls.Add(_lstCategories);
            rail.Controls.Add(railListHost);

            _lblServerStatus = new BufferedLabel();
            _lblServerStatus.Dock = DockStyle.Bottom;
            _lblServerStatus.Height = 54;
            _lblServerStatus.Padding = new Padding(12, 6, 12, 0);
            _lblServerStatus.ForeColor = DarkTheme.TextMuted;
            _lblServerStatus.BackColor = DarkTheme.BgCanvas;
            _lblServerStatus.Font = DarkTheme.Mono(7.5F, FontStyle.Regular);
            _lblServerStatus.Text = "bridge 127.0.0.1:" + _config.ServerPort;
            rail.Controls.Add(_lblServerStatus);
            _lblServerStatus.BringToFront();

            // ------------------------------------------------ inspector (footer)
            Panel footer = new Panel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = 92;
            footer.BackColor = DarkTheme.BgCanvas;

            BufferedLabel lblInspectorCaption = new BufferedLabel();
            lblInspectorCaption.Text = "SEGMENT MAP";
            lblInspectorCaption.Font = DarkTheme.PaintFontHeader;
            lblInspectorCaption.ForeColor = DarkTheme.TextMuted;
            lblInspectorCaption.BackColor = DarkTheme.BgCanvas;
            lblInspectorCaption.Location = new Point(20, 10);
            lblInspectorCaption.Size = new Size(120, 14);
            footer.Controls.Add(lblInspectorCaption);

            _lblBottomInfo = new BufferedLabel();
            _lblBottomInfo.Location = new Point(20, 26);
            _lblBottomInfo.Size = new Size(footer.Width - 40, 18);
            _lblBottomInfo.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            _lblBottomInfo.ForeColor = DarkTheme.TextSecondary;
            _lblBottomInfo.BackColor = DarkTheme.BgCanvas;
            _lblBottomInfo.Font = DarkTheme.Ui(8.75F, FontStyle.Regular);
            _lblBottomInfo.Text = "Select a row to inspect its live byte-range map.";
            footer.Controls.Add(_lblBottomInfo);

            _bottomSegBar = new SegmentVisualizerPanel();
            _bottomSegBar.Location = new Point(20, 48);
            _bottomSegBar.Size = new Size(footer.Width - 40, 30);
            _bottomSegBar.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            footer.Controls.Add(_bottomSegBar);

            // ------------------------------------------------ table
            Panel contentHost = new Panel();
            contentHost.Dock = DockStyle.Fill;
            contentHost.Padding = new Padding(12, 10, 16, 8);
            contentHost.BackColor = DarkTheme.BgCanvas;

            RoundedCardPanel tableCard = new RoundedCardPanel();
            tableCard.Dock = DockStyle.Fill;
            tableCard.CornerRadius = 12;
            tableCard.FillColor = DarkTheme.BgSurface;
            tableCard.StrokeColor = DarkTheme.BorderSubtle;
            tableCard.Padding = new Padding(1);

            Panel cardHeader = new Panel();
            cardHeader.Dock = DockStyle.Top;
            cardHeader.Height = 40;
            cardHeader.BackColor = DarkTheme.BgSurface;

            BufferedLabel lblTableTitle = new BufferedLabel();
            lblTableTitle.Text = "Downloads";
            lblTableTitle.Font = DarkTheme.Display(10F, FontStyle.Bold);
            lblTableTitle.ForeColor = DarkTheme.TextPrimary;
            lblTableTitle.BackColor = DarkTheme.BgSurface;
            lblTableTitle.Location = new Point(16, 11);
            lblTableTitle.Size = new Size(200, 20);
            cardHeader.Controls.Add(lblTableTitle);

            _lblActiveCount = new BufferedLabel();
            _lblActiveCount.Dock = DockStyle.Right;
            _lblActiveCount.Width = 420;
            _lblActiveCount.TextAlign = ContentAlignment.MiddleRight;
            _lblActiveCount.Padding = new Padding(0, 0, 16, 0);
            _lblActiveCount.ForeColor = DarkTheme.TextMuted;
            _lblActiveCount.BackColor = DarkTheme.BgSurface;
            _lblActiveCount.Font = DarkTheme.Mono(8.25F, FontStyle.Regular);
            _lblActiveCount.Text = "idle";
            cardHeader.Controls.Add(_lblActiveCount);

            Panel listHost = new Panel();
            listHost.Dock = DockStyle.Fill;
            listHost.Padding = new Padding(8, 0, 8, 8);
            listHost.BackColor = DarkTheme.BgSurface;

            _lvDownloads = new BufferedListView();
            _lvDownloads.Dock = DockStyle.Fill;
            _lvDownloads.EmptyStateText = "Queue is empty.\\r\\nUse \\"New download\\" or click a link in your browser to start.";
            _lvDownloads.Columns.Add("File name", 250);
            _lvDownloads.Columns.Add("Size", 150);
            _lvDownloads.Columns.Add("Status", 108);
            _lvDownloads.Columns.Add("Progress", 140);
            _lvDownloads.Columns.Add("Rate", 84);
            _lvDownloads.Columns.Add("Left", 78);
            _lvDownloads.Columns.Add("Segs", 56);
            _lvDownloads.Columns.Add("Queue", 80);
            DarkTheme.ConfigureDarkListView(_lvDownloads, 3);
            _lvDownloads.SelectedIndexChanged += (s, e) => UpdateBottomInspector();
            _lvDownloads.RowActivated += (s, e) =>
            {
                DownloadItem sel = GetSelectedDownload();
                if (sel != null) ShowDownloadProgressWindow(sel);
            };

            _rowMenu = new ContextMenuStrip();
            IntPtr forceRowMenuHandle = _rowMenu.Handle;
            ToolStripItem openProgItem = _rowMenu.Items.Add("Open progress window", null, (s, e) =>
            {
                DownloadItem sel = GetSelectedDownload();
                if (sel != null) ShowDownloadProgressWindow(sel);
            });
            openProgItem.Font = DarkTheme.Ui(9F, FontStyle.Bold);
            _rowMenu.Items.Add(new ToolStripSeparator());
            _rowMenu.Items.Add("Resume", null, (s, e) => ResumeSelected());
            _rowMenu.Items.Add("Pause", null, (s, e) => PauseSelected());
            _rowMenu.Items.Add("Open folder", null, (s, e) => OpenSelectedFolder());
            _rowMenu.Items.Add("Remove", null, (s, e) => DeleteSelected());
            _lvDownloads.ContextMenuStrip = _rowMenu;

            listHost.Controls.Add(_lvDownloads);
            tableCard.Controls.Add(listHost);
            tableCard.Controls.Add(cardHeader);
            contentHost.Controls.Add(tableCard);

            this.Controls.Add(contentHost);
            this.Controls.Add(footer);
            this.Controls.Add(rail);
            this.Controls.Add(header);
        }

'''

s = s[:start] + new_ui + s[end:]

# Toolbar buttons: quiet ghost style, 30px tall
old_toolbar = '''        private RoundedButton CreateToolbarButton(string text, ref int x, Color bg, EventHandler onClick)
        {
            Font btnFont = new Font("Segoe UI Semibold", 8.5F, FontStyle.Bold);
            int w = Math.Max(82, TextRenderer.MeasureText(text, btnFont).Width + 26);
            RoundedButton btn = DarkTheme.CreateRoundedActionButton(text, x, 12, w, 36, bg, btnFont);
            btn.CornerRadius = 10;
            btn.Click += onClick;
            x += btn.Width + 8;
            return btn;
        }'''
assert old_toolbar in s
new_toolbar = '''        private RoundedButton CreateToolbarButton(string text, ref int x, Color bg, EventHandler onClick)
        {
            Font btnFont = DarkTheme.Ui(9F, FontStyle.Regular);
            int w = Math.Max(68, TextRenderer.MeasureText(text, btnFont).Width + 24);
            RoundedButton btn = DarkTheme.CreateRoundedActionButton(text, x, 17, w, 30, bg, btnFont);
            btn.Variant = bg == DarkTheme.AccentDanger ? ButtonVariant.Danger : ButtonVariant.Ghost;
            btn.Click += onClick;
            x += btn.Width + 2;
            return btn;
        }'''
s = s.replace(old_toolbar, new_toolbar, 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)
print("mainform layout replaced")
