using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HyperFetch
{
    public enum DeleteChoice
    {
        Cancel = 0,
        ListOnly = 1,
        ListAndDisk = 2
    }

    public sealed class BatchAddDialog : Form
    {
        public List<string> ExpandedUrls { get; private set; }
        public string SelectedSaveDir { get; private set; }
        public int SelectedConnections { get; private set; }
        public bool StartImmediately { get; private set; }

        public BatchAddDialog(int defaultConnections, string baseDownloadDir)
        {
            ExpandedUrls = new List<string>();
            SelectedConnections = Math.Max(1, Math.Min(32, defaultConnections));
            StartImmediately = true;

            this.Text = "Batch Add Downloads - Hyperfetch";
            this.Size = new Size(640, 446);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel
            {
                Dock = DockStyle.Fill,
                CornerRadius = 12,
                FillColor = DarkTheme.BgSurface,
                StrokeColor = DarkTheme.BorderSubtle
            };
            this.Controls.Add(card);

            BufferedLabel lblTitle = new BufferedLabel
            {
                Text = "Paste URLs (one per line) or range patterns like https://host/part[01-10].rar",
                Location = new Point(18, 14),
                Size = new Size(564, 20),
                Font = DarkTheme.Ui(9F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            TextBox txtUrls;
            RoundedCardPanel boxUrls = DarkTheme.CreateRoundedTextBox(18, 40, 564, 178, true, out txtUrls);
            txtUrls.ScrollBars = ScrollBars.Vertical;

            BufferedLabel lblCount = new BufferedLabel
            {
                Text = "0 URLs detected",
                Location = new Point(18, 224),
                Size = new Size(340, 20),
                ForeColor = DarkTheme.AccentOnSurface,
                BackColor = DarkTheme.BgSurface
            };

            RoundedButton btnLoadFile = DarkTheme.CreateRoundedActionButton("Load .txt / .ef2", 442, 222, 140, 28, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Bold));
            btnLoadFile.CornerRadius = 8;
            btnLoadFile.ShowBorder = true;

            string defFolder = !string.IsNullOrEmpty(baseDownloadDir)
                ? baseDownloadDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "HyperFetch");

            Label lDir = DarkTheme.CreateKeyLabel("Save folder", 18, 266, 92);
            TextBox txtDir;
            RoundedCardPanel boxDir = DarkTheme.CreateRoundedTextBox(114, 260, 316, 32, false, out txtDir);
            txtDir.Text = defFolder;

            RoundedButton btnBrowse = DarkTheme.CreateRoundedActionButton("...", 436, 260, 38, 32, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Bold));
            btnBrowse.CornerRadius = 8;
            btnBrowse.ShowBorder = true;

            NumericUpDown numConn = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 32,
                Value = SelectedConnections,
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxConn = DarkTheme.CreateRoundedInputContainer(numConn, 486, 260, 96, 32, 8);

            Action updatePreview = () =>
            {
                List<string> list = BatchUrlExpander.ExpandInput(txtUrls.Text, 500);
                lblCount.Text = list.Count + " URL(s) ready to queue";
            };
            txtUrls.TextChanged += (s, e) => updatePreview();

            btnLoadFile.Click += (s, e) =>
            {
                try
                {
                    using (OpenFileDialog ofd = new OpenFileDialog())
                    {
                        ofd.Filter = "URL lists (*.txt;*.ef2)|*.txt;*.ef2|All files (*.*)|*.*";
                        if (ofd.ShowDialog(this) == DialogResult.OK && File.Exists(ofd.FileName))
                        {
                            string raw = File.ReadAllText(ofd.FileName);
                            if (ofd.FileName.EndsWith(".ef2", StringComparison.OrdinalIgnoreCase))
                            {
                                List<string> parsed = BatchUrlExpander.ParseEf2(raw, 500);
                                txtUrls.Text = string.Join("\r\n", parsed.ToArray());
                            }
                            else
                            {
                                txtUrls.Text = raw;
                            }
                            updatePreview();
                        }
                    }
                }
                catch { }
            };

            btnBrowse.Click += (s, e) =>
            {
                try
                {
                    string picked = DarkTheme.BrowseForFolder(this, Directory.Exists(txtDir.Text) ? txtDir.Text : defFolder, "Select batch save folder");
                    if (!string.IsNullOrEmpty(picked))
                        txtDir.Text = picked;
                }
                catch { }
            };

            RoundedButton btnQueue = DarkTheme.CreateRoundedActionButton("Add to Queue", 18, 322, 134, 38, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Regular));
            btnQueue.CornerRadius = 19;
            btnQueue.ShowBorder = true;

            RoundedButton btnStart = DarkTheme.CreateRoundedActionButton("Download All", 162, 322, 146, 38, DarkTheme.AccentPrimary, DarkTheme.Display(9F, FontStyle.Bold));
            btnStart.CornerRadius = 19;

            RoundedButton btnCancel = DarkTheme.CreateRoundedActionButton("Cancel", 472, 322, 110, 38, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Regular));
            btnCancel.CornerRadius = 19;
            btnCancel.ShowBorder = true;

            Action<bool> submit = startNow =>
            {
                ExpandedUrls = BatchUrlExpander.ExpandInput(txtUrls.Text, 500);
                if (ExpandedUrls.Count == 0) return;
                string chosen = txtDir.Text.Trim();
                SelectedSaveDir = !string.IsNullOrEmpty(chosen) && !string.Equals(chosen, defFolder, StringComparison.OrdinalIgnoreCase)
                    ? chosen
                    : null;
                SelectedConnections = (int)numConn.Value;
                StartImmediately = startNow;
                this.DialogResult = DialogResult.OK;
                this.Close();
            };

            btnQueue.Click += (s, e) => submit(false);
            btnStart.Click += (s, e) => submit(true);
            btnCancel.Click += (s, e) => { this.DialogResult = DialogResult.Cancel; this.Close(); };

            this.CancelButton = btnCancel;

            card.Controls.AddRange(new Control[]
            {
                lblTitle, boxUrls, lblCount, btnLoadFile,
                lDir, boxDir, btnBrowse, boxConn,
                btnQueue, btnStart, btnCancel
            });
        }
    }

    public sealed class ShareFilePickerDialog : Form
    {
        public List<ShareResolvedFile> SelectedFiles { get; private set; }
        public bool CreateFolderSubdir { get; private set; }

        public ShareFilePickerDialog(ShareResolutionResult resolution)
        {
            SelectedFiles = new List<ShareResolvedFile>();
            CreateFolderSubdir = !string.IsNullOrWhiteSpace(resolution != null ? resolution.FolderName : null);

            this.Text = "Select Files - Hyperfetch";
            this.Size = new Size(620, 440);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel
            {
                Dock = DockStyle.Fill,
                CornerRadius = 12,
                FillColor = DarkTheme.BgSurface,
                StrokeColor = DarkTheme.BorderSubtle
            };
            this.Controls.Add(card);

            string title = (resolution != null ? resolution.ResolverName : "Share") + " resolved " +
                           (resolution != null ? resolution.Files.Count : 0) + " files";
            BufferedLabel lblTitle = new BufferedLabel
            {
                Text = title,
                Location = new Point(18, 14),
                Size = new Size(544, 22),
                Font = DarkTheme.Display(10.5F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            CheckedListBox chkList = new CheckedListBox
            {
                Location = new Point(18, 44),
                Size = new Size(544, 236),
                CheckOnClick = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary
            };
            DarkTheme.ApplyDarkScrollbars(chkList);
            if (resolution != null && resolution.Files != null)
            {
                for (int i = 0; i < resolution.Files.Count; i++)
                {
                    ShareResolvedFile f = resolution.Files[i];
                    string sz = f.Size > 0 ? (" (" + FormatUtils.FormatBytes(f.Size) + ")") : "";
                    chkList.Items.Add((f.Name ?? "file") + sz, true);
                }
            }

            BufferedLabel lblSummary = new BufferedLabel
            {
                Text = "",
                Location = new Point(18, 286),
                Size = new Size(340, 20),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            Action updateSummary = () =>
            {
                long total = 0;
                int cnt = 0;
                if (resolution != null)
                {
                    for (int i = 0; i < chkList.Items.Count; i++)
                    {
                        if (chkList.GetItemChecked(i))
                        {
                            cnt++;
                            total += Math.Max(0L, resolution.Files[i].Size);
                        }
                    }
                }
                lblSummary.Text = cnt + " selected · " + FormatUtils.FormatBytes(total);
            };
            updateSummary();
            chkList.ItemCheck += (s, e) =>
            {
                if (!this.IsDisposed && this.IsHandleCreated)
                {
                    try { this.BeginInvoke(updateSummary); } catch { }
                }
            };

            RoundedButton btnAll = DarkTheme.CreateRoundedActionButton("All", 412, 282, 70, 28, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Regular));
            btnAll.CornerRadius = 8;
            btnAll.ShowBorder = true;
            RoundedButton btnNone = DarkTheme.CreateRoundedActionButton("None", 492, 282, 70, 28, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Regular));
            btnNone.CornerRadius = 8;
            btnNone.ShowBorder = true;

            btnAll.Click += (s, e) =>
            {
                for (int i = 0; i < chkList.Items.Count; i++) chkList.SetItemChecked(i, true);
                updateSummary();
            };
            btnNone.Click += (s, e) =>
            {
                for (int i = 0; i < chkList.Items.Count; i++) chkList.SetItemChecked(i, false);
                updateSummary();
            };

            CheckBox chkSubdir = new CheckBox
            {
                Text = "Save inside folder: " + (string.IsNullOrWhiteSpace(resolution != null ? resolution.FolderName : null) ? "(none)" : resolution.FolderName),
                Checked = CreateFolderSubdir,
                Enabled = !string.IsNullOrWhiteSpace(resolution != null ? resolution.FolderName : null),
                Location = new Point(18, 314),
                Size = new Size(544, 22),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSurface
            };

            RoundedButton btnOk = DarkTheme.CreateRoundedActionButton("Download Selected", 18, 344, 164, 36, DarkTheme.AccentPrimary, DarkTheme.Display(9F, FontStyle.Bold));
            btnOk.CornerRadius = 18;
            RoundedButton btnCancel = DarkTheme.CreateRoundedActionButton("Cancel", 452, 344, 110, 36, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Regular));
            btnCancel.CornerRadius = 18;
            btnCancel.ShowBorder = true;

            btnOk.Click += (s, e) =>
            {
                SelectedFiles.Clear();
                if (resolution != null)
                {
                    for (int i = 0; i < chkList.Items.Count; i++)
                    {
                        if (chkList.GetItemChecked(i))
                            SelectedFiles.Add(resolution.Files[i]);
                    }
                }
                if (SelectedFiles.Count == 0) return;
                CreateFolderSubdir = chkSubdir.Checked;
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            btnCancel.Click += (s, e) => { this.DialogResult = DialogResult.Cancel; this.Close(); };

            this.AcceptButton = btnOk;
            this.CancelButton = btnCancel;

            card.Controls.AddRange(new Control[]
            {
                lblTitle, chkList, lblSummary, btnAll, btnNone, chkSubdir, btnOk, btnCancel
            });
        }
    }

    public sealed class RefreshLinkDialog : Form
    {
        public string NewUrl { get; private set; }
        public string NewReferer { get; private set; }
        public string NewCookies { get; private set; }

        public RefreshLinkDialog(DownloadItem item, AppConfig cfg)
        {
            this.Text = "Refresh Download Address - Hyperfetch";
            this.Size = new Size(600, 318);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel
            {
                Dock = DockStyle.Fill,
                CornerRadius = 12,
                FillColor = DarkTheme.BgSurface,
                StrokeColor = DarkTheme.BorderSubtle
            };
            this.Controls.Add(card);

            BufferedLabel lblInfo = new BufferedLabel
            {
                Text = "Replace expired link for " + (item != null ? item.FileName : "download") + " without losing progress:",
                Location = new Point(18, 16),
                Size = new Size(524, 20),
                Font = DarkTheme.Ui(9F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            Label lUrl = DarkTheme.CreateKeyLabel("New URL", 18, 52, 92);
            TextBox txtUrl;
            RoundedCardPanel boxUrl = DarkTheme.CreateRoundedTextBox(114, 46, 428, 32, false, out txtUrl);
            txtUrl.Text = item != null ? (item.Url ?? "") : "";

            Label lRef = DarkTheme.CreateKeyLabel("Referer", 18, 94, 92);
            TextBox txtRef;
            RoundedCardPanel boxRef = DarkTheme.CreateRoundedTextBox(114, 88, 428, 32, false, out txtRef);
            string curRef = "";
            if (item != null && item.Headers != null) item.Headers.TryGetValue("Referer", out curRef);
            txtRef.Text = curRef ?? "";

            Label lCookie = DarkTheme.CreateKeyLabel("Cookie", 18, 136, 92);
            TextBox txtCookie;
            RoundedCardPanel boxCookie = DarkTheme.CreateRoundedTextBox(114, 130, 428, 32, false, out txtCookie);
            string curCookie = "";
            if (item != null && item.Headers != null) item.Headers.TryGetValue("Cookie", out curCookie);
            txtCookie.Text = curCookie ?? "";

            BufferedLabel lblMsg = new BufferedLabel
            {
                Text = "",
                Location = new Point(18, 172),
                Size = new Size(524, 20),
                ForeColor = DarkTheme.AccentOnSurface,
                BackColor = DarkTheme.BgSurface
            };

            bool canAuto = item != null && !string.IsNullOrWhiteSpace(item.SourceUrl) && ShareResolverRegistry.IsShareUrl(item.SourceUrl);
            RoundedButton btnAuto = DarkTheme.CreateRoundedActionButton("Auto-Refresh Source", 18, 204, 166, 36, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Bold));
            btnAuto.CornerRadius = 18;
            btnAuto.ShowBorder = true;
            btnAuto.Enabled = canAuto;
            btnAuto.Click += (s, e) =>
            {
                btnAuto.Enabled = false;
                lblMsg.Text = "Re-resolving " + item.SourceUrl + "...";
                Task.Run(() =>
                {
                    try
                    {
                        ShareResolutionResult res = ShareResolverRegistry.Resolve(item.SourceUrl, cfg);
                        ShareResolvedFile match = res != null && res.Files.Count > 0 ? res.Files[0] : null;
                        if (res != null)
                        {
                            foreach (ShareResolvedFile f in res.Files)
                            {
                                if (string.Equals(FormatUtils.SanitizeFileName(f.Name), item.FileName, StringComparison.OrdinalIgnoreCase))
                                {
                                    match = f;
                                    break;
                                }
                            }
                        }
                        if (!this.IsDisposed && this.IsHandleCreated)
                        {
                            this.BeginInvoke((Action)delegate
                            {
                                if (this.IsDisposed) return;
                                btnAuto.Enabled = true;
                                if (match != null && !string.IsNullOrEmpty(match.DirectUrl))
                                {
                                    txtUrl.Text = match.DirectUrl;
                                    if (!string.IsNullOrEmpty(match.Referer)) txtRef.Text = match.Referer;
                                    if (!string.IsNullOrEmpty(match.Cookies)) txtCookie.Text = match.Cookies;
                                    lblMsg.ForeColor = DarkTheme.TextAccentSuccess;
                                    lblMsg.Text = "Fresh direct link retrieved.";
                                }
                                else
                                {
                                    lblMsg.ForeColor = DarkTheme.TextAccentDanger;
                                    lblMsg.Text = "Could not locate matching file in source share.";
                                }
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!this.IsDisposed && this.IsHandleCreated)
                        {
                            try
                            {
                                this.BeginInvoke((Action)delegate
                                {
                                    if (this.IsDisposed) return;
                                    btnAuto.Enabled = true;
                                    lblMsg.ForeColor = DarkTheme.TextAccentDanger;
                                    lblMsg.Text = ex.Message;
                                });
                            }
                            catch { }
                        }
                    }
                });
            };

            RoundedButton btnApply = DarkTheme.CreateRoundedActionButton("Apply & Resume", 282, 204, 146, 36, DarkTheme.AccentPrimary, DarkTheme.Display(9F, FontStyle.Bold));
            btnApply.CornerRadius = 18;
            RoundedButton btnCancel = DarkTheme.CreateRoundedActionButton("Cancel", 436, 204, 106, 36, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Regular));
            btnCancel.CornerRadius = 18;
            btnCancel.ShowBorder = true;

            btnApply.Click += (s, e) =>
            {
                string u = txtUrl.Text.Trim();
                if (string.IsNullOrEmpty(u)) return;
                NewUrl = u;
                NewReferer = txtRef.Text.Trim();
                NewCookies = txtCookie.Text.Trim();
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            btnCancel.Click += (s, e) => { this.DialogResult = DialogResult.Cancel; this.Close(); };

            this.AcceptButton = btnApply;
            this.CancelButton = btnCancel;

            card.Controls.AddRange(new Control[]
            {
                lblInfo, lUrl, boxUrl, lRef, boxRef, lCookie, boxCookie, lblMsg,
                btnAuto, btnApply, btnCancel
            });
        }
    }

    public sealed class DeleteConfirmDialog : Form
    {
        public DeleteChoice Choice { get; private set; }

        public DeleteConfirmDialog(int count, string firstName, bool defaultDeleteDisk)
        {
            Choice = DeleteChoice.Cancel;
            this.Text = "Remove Downloads - Hyperfetch";
            this.Size = new Size(490, 210);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel
            {
                Dock = DockStyle.Fill,
                CornerRadius = 12,
                FillColor = DarkTheme.BgSurface,
                StrokeColor = DarkTheme.BorderSubtle
            };
            this.Controls.Add(card);

            string targetLabel = count == 1 ? ("\"" + (firstName ?? "download") + "\"") : (count + " selected downloads");
            BufferedLabel lblPrompt = new BufferedLabel
            {
                Text = "Remove " + targetLabel + " from the queue?",
                Location = new Point(18, 18),
                Size = new Size(414, 22),
                Font = DarkTheme.Display(10F, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = DarkTheme.BgSurface
            };

            BufferedLabel lblSub = new BufferedLabel
            {
                Text = "Choose whether to keep files on disk or permanently delete them.",
                Location = new Point(18, 46),
                Size = new Size(414, 20),
                ForeColor = DarkTheme.TextMuted,
                BackColor = DarkTheme.BgSurface
            };

            RoundedButton btnListOnly = DarkTheme.CreateRoundedActionButton("List Only", 18, 96, 114, 36, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Bold));
            btnListOnly.CornerRadius = 18;
            btnListOnly.ShowBorder = true;

            RoundedButton btnWithFiles = DarkTheme.CreateRoundedActionButton("Delete Files Too", 142, 96, 146, 36, DarkTheme.AccentDanger, DarkTheme.Display(9F, FontStyle.Bold));
            btnWithFiles.CornerRadius = 18;

            RoundedButton btnCancel = DarkTheme.CreateRoundedActionButton("Cancel", 334, 96, 98, 36, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Regular));
            btnCancel.CornerRadius = 18;
            btnCancel.ShowBorder = true;

            btnListOnly.Click += (s, e) => { Choice = DeleteChoice.ListOnly; this.DialogResult = DialogResult.OK; this.Close(); };
            btnWithFiles.Click += (s, e) => { Choice = DeleteChoice.ListAndDisk; this.DialogResult = DialogResult.OK; this.Close(); };
            btnCancel.Click += (s, e) => { Choice = DeleteChoice.Cancel; this.DialogResult = DialogResult.Cancel; this.Close(); };

            this.AcceptButton = defaultDeleteDisk ? btnWithFiles : btnListOnly;
            this.CancelButton = btnCancel;

            card.Controls.AddRange(new Control[] { lblPrompt, lblSub, btnListOnly, btnWithFiles, btnCancel });
        }
    }

    public sealed class DownloadPropertiesDialog : Form
    {
        public int UpdatedSpeedLimitKbps { get; private set; }
        public int UpdatedPriority { get; private set; }
        public string UpdatedExpectedHash { get; private set; }

        public DownloadPropertiesDialog(DownloadItem item)
        {
            this.Text = "Properties - Hyperfetch";
            this.Size = new Size(600, 396);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel
            {
                Dock = DockStyle.Fill,
                CornerRadius = 12,
                FillColor = DarkTheme.BgSurface,
                StrokeColor = DarkTheme.BorderSubtle
            };
            this.Controls.Add(card);

            Label lName = DarkTheme.CreateKeyLabel("File name", 18, 18, 112);
            Label vName = DarkTheme.CreateValueLabel(item.FileName ?? "-", 136, 18, 406);

            Label lUrl = DarkTheme.CreateKeyLabel("URL", 18, 46, 112);
            TextBox txtUrl;
            RoundedCardPanel boxUrl = DarkTheme.CreateRoundedTextBox(136, 40, 406, 30, false, out txtUrl);
            txtUrl.Text = item.Url ?? "";
            txtUrl.ReadOnly = true;

            Label lPath = DarkTheme.CreateKeyLabel("Save path", 18, 82, 112);
            Label vPath = DarkTheme.CreateValueLabel(item.SavePath ?? "-", 136, 82, 406);

            Label lLimit = DarkTheme.CreateKeyLabel("Item limit (Mbps)", 18, 118, 112);
            TextBox txtLimit;
            RoundedCardPanel boxLimit = DarkTheme.CreateRoundedTextBox(136, 112, 118, 32, false, out txtLimit);
            DarkTheme.SetCueBanner(txtLimit, "0 = Unlimited");
            txtLimit.Text = FormatUtils.FormatSpeedLimitMbpsValue(item.SpeedLimitKbps);

            Label lPrio = DarkTheme.CreateKeyLabel("Priority", 274, 118, 64);
            NumericUpDown numPrio = new NumericUpDown
            {
                Minimum = -10,
                Maximum = 10,
                Value = Math.Max(-10, Math.Min(10, item.Priority)),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.None
            };
            RoundedCardPanel boxPrio = DarkTheme.CreateRoundedInputContainer(numPrio, 344, 112, 86, 32, 8);

            Label lExp = DarkTheme.CreateKeyLabel("Expected hash", 18, 160, 112);
            TextBox txtExp;
            RoundedCardPanel boxExp = DarkTheme.CreateRoundedTextBox(136, 154, 406, 32, false, out txtExp);
            txtExp.Text = item.ExpectedHash ?? "";

            Label lSha = DarkTheme.CreateKeyLabel("SHA-256", 18, 198, 112);
            Label vSha = DarkTheme.CreateValueLabel(string.IsNullOrEmpty(item.Sha256) ? "(not computed yet)" : item.Sha256, 136, 198, 308);
            vSha.Font = DarkTheme.Mono(8.25F, FontStyle.Regular);

            RoundedButton btnCopySha = DarkTheme.CreateRoundedActionButton("Copy", 452, 194, 90, 28, DarkTheme.BgElevated, DarkTheme.Ui(8.5F, FontStyle.Bold));
            btnCopySha.CornerRadius = 8;
            btnCopySha.ShowBorder = true;
            btnCopySha.Enabled = !string.IsNullOrEmpty(item.Sha256);
            btnCopySha.Click += (s, e) =>
            {
                try { if (!string.IsNullOrEmpty(item.Sha256)) Clipboard.SetText(item.Sha256); } catch { }
            };

            BufferedLabel lblVerifyResult = new BufferedLabel
            {
                Text = string.IsNullOrEmpty(item.PostActionStatus) ? "" : item.PostActionStatus,
                Location = new Point(18, 236),
                Size = new Size(524, 22),
                ForeColor = DarkTheme.AccentOnSurface,
                BackColor = DarkTheme.BgSurface
            };

            RoundedButton btnVerify = DarkTheme.CreateRoundedActionButton("Verify Integrity Now", 18, 282, 164, 36, DarkTheme.BgElevated, DarkTheme.Ui(8.75F, FontStyle.Bold));
            btnVerify.CornerRadius = 18;
            btnVerify.ShowBorder = true;
            btnVerify.Click += (s, e) =>
            {
                string path = File.Exists(item.SavePath) ? item.SavePath : (File.Exists(item.PartFilePath) ? item.PartFilePath : null);
                if (path == null)
                {
                    lblVerifyResult.ForeColor = DarkTheme.TextAccentDanger;
                    lblVerifyResult.Text = "File does not exist on disk yet.";
                    return;
                }
                btnVerify.Enabled = false;
                lblVerifyResult.ForeColor = DarkTheme.TextAccentPurple;
                lblVerifyResult.Text = "Computing digest...";
                HashExpectation exp = HashExpectation.Parse(txtExp.Text.Trim(), "user");
                Task.Run(() =>
                {
                    string sha, prob;
                    bool ok = FileHasher.ComputeSha256AndVerify(path, exp, out sha, out prob);
                    if (!this.IsDisposed && this.IsHandleCreated)
                    {
                        try
                        {
                            this.BeginInvoke((Action)delegate
                            {
                                if (this.IsDisposed) return;
                                btnVerify.Enabled = true;
                                if (!string.IsNullOrEmpty(sha))
                                {
                                    item.Sha256 = sha;
                                    vSha.Text = sha;
                                    btnCopySha.Enabled = true;
                                }
                                lblVerifyResult.ForeColor = ok ? DarkTheme.TextAccentSuccess : DarkTheme.TextAccentDanger;
                                lblVerifyResult.Text = ok
                                    ? (exp != null ? "Verified OK (expected hash matches)." : "SHA-256 computed cleanly.")
                                    : (prob ?? "Verification failed.");
                            });
                        }
                        catch { }
                    }
                });
            };

            RoundedButton btnSave = DarkTheme.CreateRoundedActionButton("Save", 322, 282, 104, 36, DarkTheme.AccentPrimary, DarkTheme.Display(9F, FontStyle.Bold));
            btnSave.CornerRadius = 18;
            RoundedButton btnClose = DarkTheme.CreateRoundedActionButton("Close", 436, 282, 106, 36, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Regular));
            btnClose.CornerRadius = 18;
            btnClose.ShowBorder = true;

            btnSave.Click += (s, e) =>
            {
                int parsedKbps = ProbeDisplay.ParseSpeedLimitKbps(txtLimit.Text, 2);
                if (parsedKbps < 0)
                {
                    MessageBox.Show(this, "Enter a valid non-negative speed limit in Mbps (0 = Unlimited).", "Invalid Speed Limit - Hyperfetch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                UpdatedSpeedLimitKbps = parsedKbps;
                UpdatedPriority = (int)numPrio.Value;
                UpdatedExpectedHash = txtExp.Text.Trim();
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            btnClose.Click += (s, e) => { this.DialogResult = DialogResult.Cancel; this.Close(); };

            this.AcceptButton = btnSave;
            this.CancelButton = btnClose;

            card.Controls.AddRange(new Control[]
            {
                lName, vName, lUrl, boxUrl, lPath, vPath,
                lLimit, boxLimit, lPrio, boxPrio,
                lExp, boxExp, lSha, vSha, btnCopySha,
                lblVerifyResult, btnVerify, btnSave, btnClose
            });
        }
    }

    public sealed class HostRulesDialog : Form
    {
        public List<HostRule> Rules { get; private set; }

        public HostRulesDialog(List<HostRule> initial)
        {
            Rules = new List<HostRule>();
            if (initial != null)
            {
                foreach (HostRule r in initial)
                {
                    if (r == null) continue;
                    Rules.Add(new HostRule
                    {
                        HostPattern = r.HostPattern,
                        MaxConnections = r.MaxConnections,
                        SpeedLimitKbps = r.SpeedLimitKbps,
                        ProxyUrl = r.ProxyUrl,
                        AuthHeader = r.AuthHeader
                    });
                }
            }

            this.Text = "Per-Host Rules - Hyperfetch";
            this.Size = new Size(620, 420);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel
            {
                Dock = DockStyle.Fill,
                CornerRadius = 12,
                FillColor = DarkTheme.BgSurface,
                StrokeColor = DarkTheme.BorderSubtle
            };
            this.Controls.Add(card);

            ListBox lb = new ListBox
            {
                Location = new Point(18, 16),
                Size = new Size(544, 140),
                BackColor = DarkTheme.BgCanvas,
                ForeColor = DarkTheme.TextPrimary,
                BorderStyle = BorderStyle.FixedSingle
            };
            DarkTheme.ApplyDarkScrollbars(lb);

            Action refreshList = () =>
            {
                lb.Items.Clear();
                foreach (HostRule r in Rules)
                {
                    lb.Items.Add(string.Format("{0}  |  conn={1}  |  limit={2}  |  proxy={3}",
                        r.HostPattern, r.MaxConnections, FormatUtils.FormatSpeedLimitMbps(r.SpeedLimitKbps), string.IsNullOrEmpty(r.ProxyUrl) ? "-" : r.ProxyUrl));
                }
            };
            refreshList();

            Label lHost = DarkTheme.CreateKeyLabel("Host pattern", 18, 170, 96);
            TextBox txtHost;
            RoundedCardPanel boxHost = DarkTheme.CreateRoundedTextBox(118, 164, 210, 32, false, out txtHost);

            Label lConn = DarkTheme.CreateKeyLabel("Max conn", 342, 170, 68);
            NumericUpDown numConn = new NumericUpDown { Minimum = 0, Maximum = 32, Value = 0, BackColor = DarkTheme.BgCanvas, ForeColor = DarkTheme.TextPrimary, BorderStyle = BorderStyle.None };
            RoundedCardPanel boxConn = DarkTheme.CreateRoundedInputContainer(numConn, 414, 164, 148, 32, 8);

            Label lSpeed = DarkTheme.CreateKeyLabel("Limit (Mbps)", 18, 210, 96);
            TextBox txtSpeed;
            RoundedCardPanel boxSpeed = DarkTheme.CreateRoundedTextBox(118, 204, 128, 32, false, out txtSpeed);
            DarkTheme.SetCueBanner(txtSpeed, "0 = Unlimited");
            txtSpeed.Text = "0";

            Label lProxy = DarkTheme.CreateKeyLabel("Proxy URL", 258, 210, 74);
            TextBox txtProxy;
            RoundedCardPanel boxProxy = DarkTheme.CreateRoundedTextBox(336, 204, 226, 32, false, out txtProxy);

            Label lAuth = DarkTheme.CreateKeyLabel("Auth header", 18, 250, 96);
            TextBox txtAuth;
            RoundedCardPanel boxAuth = DarkTheme.CreateRoundedTextBox(118, 244, 444, 32, false, out txtAuth);

            RoundedButton btnAdd = DarkTheme.CreateRoundedActionButton("Add Rule", 18, 294, 112, 34, DarkTheme.BgElevated, DarkTheme.Ui(8.75F, FontStyle.Bold));
            btnAdd.CornerRadius = 17;
            btnAdd.ShowBorder = true;
            btnAdd.Click += (s, e) =>
            {
                string pat = txtHost.Text.Trim();
                if (string.IsNullOrEmpty(pat)) return;
                int parsedKbps = ProbeDisplay.ParseSpeedLimitKbps(txtSpeed.Text, 2);
                if (parsedKbps < 0)
                {
                    MessageBox.Show(this, "Enter a valid non-negative speed limit in Mbps (0 = Unlimited).", "Invalid Speed Limit - Hyperfetch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                Rules.Add(new HostRule
                {
                    HostPattern = pat,
                    MaxConnections = (int)numConn.Value,
                    SpeedLimitKbps = parsedKbps,
                    ProxyUrl = txtProxy.Text.Trim(),
                    AuthHeader = txtAuth.Text.Trim()
                });
                txtHost.Text = "";
                txtSpeed.Text = "0";
                refreshList();
            };

            RoundedButton btnDel = DarkTheme.CreateRoundedActionButton("Remove Selected", 138, 294, 144, 34, DarkTheme.BgElevated, DarkTheme.Ui(8.75F, FontStyle.Regular));
            btnDel.CornerRadius = 17;
            btnDel.ShowBorder = true;
            btnDel.Click += (s, e) =>
            {
                if (lb.SelectedIndex >= 0 && lb.SelectedIndex < Rules.Count)
                {
                    Rules.RemoveAt(lb.SelectedIndex);
                    refreshList();
                }
            };

            RoundedButton btnOk = DarkTheme.CreateRoundedActionButton("Done", 452, 294, 110, 34, DarkTheme.AccentPrimary, DarkTheme.Display(9F, FontStyle.Bold));
            btnOk.CornerRadius = 17;
            btnOk.Click += (s, e) => { this.DialogResult = DialogResult.OK; this.Close(); };
            this.CancelButton = btnOk;

            card.Controls.AddRange(new Control[]
            {
                lb, lHost, boxHost, lConn, boxConn, lSpeed, boxSpeed, lProxy, boxProxy, lAuth, boxAuth,
                btnAdd, btnDel, btnOk
            });
        }
    }

    public sealed class ShutdownCountdownDialog : Form
    {
        private Timer _timer;
        private int _secondsLeft = 30;
        private BufferedLabel _lblCount;

        public ShutdownCountdownDialog(string actionName)
        {
            this.Text = "Scheduled Action - Hyperfetch";
            this.Size = new Size(480, 178);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.TopMost = true;
            this.Padding = new Padding(12);
            DarkTheme.ApplyDarkWindowChrome(this);
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);

            RoundedCardPanel card = new RoundedCardPanel
            {
                Dock = DockStyle.Fill,
                CornerRadius = 12,
                FillColor = DarkTheme.BgSurface,
                StrokeColor = DarkTheme.BorderSubtle
            };
            this.Controls.Add(card);

            _lblCount = new BufferedLabel
            {
                Text = string.Format("Queue complete. Executing '{0}' in {1}s...", actionName, _secondsLeft),
                Location = new Point(18, 24),
                Size = new Size(404, 24),
                Font = DarkTheme.Display(10F, FontStyle.Bold),
                ForeColor = DarkTheme.TextAccentWarn,
                BackColor = DarkTheme.BgSurface,
                AutoEllipsis = true
            };

            RoundedButton btnNow = DarkTheme.CreateRoundedActionButton("Execute Now", 18, 68, 134, 36, DarkTheme.AccentPrimary, DarkTheme.Display(9F, FontStyle.Bold));
            btnNow.CornerRadius = 18;
            btnNow.Click += (s, e) => { this.DialogResult = DialogResult.OK; this.Close(); };

            RoundedButton btnCancel = DarkTheme.CreateRoundedActionButton("Cancel", 312, 68, 110, 36, DarkTheme.BgElevated, DarkTheme.Ui(9F, FontStyle.Regular));
            btnCancel.CornerRadius = 18;
            btnCancel.ShowBorder = true;
            btnCancel.Click += (s, e) => { this.DialogResult = DialogResult.Cancel; this.Close(); };

            this.AcceptButton = btnNow;
            this.CancelButton = btnCancel;

            card.Controls.AddRange(new Control[] { _lblCount, btnNow, btnCancel });

            _timer = new Timer { Interval = 1000 };
            _timer.Tick += (s, e) =>
            {
                _secondsLeft--;
                if (_secondsLeft <= 0)
                {
                    if (_timer != null) _timer.Stop();
                    this.DialogResult = DialogResult.OK;
                    this.Close();
                }
                else
                {
                    _lblCount.Text = string.Format("Queue complete. Executing '{0}' in {1}s...", actionName, _secondsLeft);
                }
            };
            _timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _timer != null)
            {
                _timer.Stop();
                _timer.Dispose();
                _timer = null;
            }
            base.Dispose(disposing);
        }
    }
}
