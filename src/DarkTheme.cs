using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HyperFetch
{
    public static class DarkTheme
    {
        public static bool IsLightMode { get; private set; }

        // ---------------------------------------------------------------------------------
        // Palette: Hyperfetch dark slate & clean light mode with cyan-to-purple gradient
        // accents, warm amber pause state, and green active/done indicators.
        // ---------------------------------------------------------------------------------
        public static Color BgCanvas { get { return IsLightMode ? Color.FromArgb(234, 234, 237) : Color.FromArgb(19, 20, 26); } }
        public static Color BgSurface { get { return IsLightMode ? Color.FromArgb(243, 243, 246) : Color.FromArgb(25, 27, 34); } }
        public static Color BgHeader { get { return IsLightMode ? Color.FromArgb(223, 223, 228) : Color.FromArgb(33, 35, 44); } }
        public static Color BgElevated { get { return IsLightMode ? Color.FromArgb(216, 217, 223) : Color.FromArgb(38, 41, 52); } }
        public static Color BgSelected { get { return IsLightMode ? Color.FromArgb(208, 210, 222) : Color.FromArgb(44, 48, 62); } }
        public static Color BgRowAlt { get { return IsLightMode ? Color.FromArgb(238, 238, 242) : Color.FromArgb(22, 24, 31); } }
        public static Color BorderSubtle { get { return IsLightMode ? Color.FromArgb(204, 205, 212) : Color.FromArgb(46, 50, 62); } }
        public static Color BorderStrong { get { return IsLightMode ? Color.FromArgb(176, 178, 188) : Color.FromArgb(68, 74, 92); } }

        public static Color TextPrimary { get { return IsLightMode ? Color.FromArgb(28, 30, 36) : Color.FromArgb(238, 240, 246); } }
        public static Color TextSecondary { get { return IsLightMode ? Color.FromArgb(78, 82, 94) : Color.FromArgb(176, 182, 196); } }
        public static Color TextMuted { get { return IsLightMode ? Color.FromArgb(120, 125, 138) : Color.FromArgb(118, 124, 140); } }

        // Hyperfetch cyan-to-purple gradient endpoints & status accents
        public static readonly Color AccentCyan = Color.FromArgb(86, 168, 245);     // #56A8F5
        public static readonly Color AccentPurple = Color.FromArgb(163, 103, 247);  // #A367F7
        public static readonly Color AccentPrimary = Color.FromArgb(124, 114, 246); // #7C72F6
        public static readonly Color AccentActive = Color.FromArgb(96, 158, 246);   // #609EF6
        public static readonly Color AccentPaused = Color.FromArgb(245, 158, 11);   // #F59E0B amber pause bar
        public static readonly Color AccentWarn = Color.FromArgb(245, 158, 11);     // #F59E0B
        public static readonly Color AccentDanger = Color.FromArgb(239, 83, 80);    // #EF5350
        public static readonly Color AccentSuccess = Color.FromArgb(52, 199, 89);   // #34C759 green
        public static readonly Color AccentInk = Color.FromArgb(250, 251, 255);     // white text on purple/cyan

        // High-contrast text accent tokens: identical to Accent* in Dark Mode, WCAG-AA readable in Light Mode
        public static Color TextAccentCyan { get { return IsLightMode ? Color.FromArgb(18, 108, 198) : AccentCyan; } }
        public static Color TextAccentPurple { get { return IsLightMode ? Color.FromArgb(116, 54, 204) : AccentPurple; } }
        public static Color TextAccentWarn { get { return IsLightMode ? Color.FromArgb(180, 98, 4) : AccentWarn; } }
        public static Color TextAccentDanger { get { return IsLightMode ? Color.FromArgb(198, 40, 40) : AccentDanger; } }
        public static Color TextAccentSuccess { get { return IsLightMode ? Color.FromArgb(20, 134, 62) : AccentSuccess; } }

        public static Color GetCategoryAccentColor(string category)
        {
            if (string.Equals(category, "Programs", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(104, 168, 255);
            if (string.Equals(category, "Music", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(242, 139, 107);
            if (string.Equals(category, "Video", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(228, 107, 242);
            if (string.Equals(category, "Documents", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(92, 214, 184);
            if (string.Equals(category, "Compressed", StringComparison.OrdinalIgnoreCase))
                return Color.FromArgb(245, 183, 79);
            if (string.Equals(category, "Unfinished", StringComparison.OrdinalIgnoreCase))
                return AccentWarn;
            if (string.Equals(category, "Finished", StringComparison.OrdinalIgnoreCase))
                return AccentSuccess;
            if (string.Equals(category, "All Downloads", StringComparison.OrdinalIgnoreCase))
                return AccentCyan;
            return Color.FromArgb(141, 162, 200);
        }

        public static string GetCategoryShortSubtitle(string category)
        {
            if (string.IsNullOrWhiteSpace(category)) return "Other";
            if (string.Equals(category, "Programs", StringComparison.OrdinalIgnoreCase)) return "Apps";
            if (string.Equals(category, "Music", StringComparison.OrdinalIgnoreCase)) return "Music";
            if (string.Equals(category, "Video", StringComparison.OrdinalIgnoreCase)) return "Video";
            if (string.Equals(category, "Documents", StringComparison.OrdinalIgnoreCase)) return "Document";
            if (string.Equals(category, "Compressed", StringComparison.OrdinalIgnoreCase)) return "Compressed";
            if (string.Equals(category, "General", StringComparison.OrdinalIgnoreCase)) return "Other";
            if (string.Equals(category, "Other", StringComparison.OrdinalIgnoreCase)) return "Other";
            return category.Trim();
        }

        public static Color GetLatencyColor(int latencyMs)
        {
            if (latencyMs <= 80) return TextAccentSuccess;
            if (latencyMs <= 200) return TextAccentWarn;
            return TextAccentDanger;
        }

        public static Color AccentOnSurface
        {
            get { return IsLightMode ? Color.FromArgb(94, 78, 214) : Color.FromArgb(136, 152, 252); }
        }

        public static Color AccentSoft
        {
            get { return IsLightMode ? Color.FromArgb(222, 220, 248) : Color.FromArgb(42, 40, 74); }
        }

        public static Color HoverWash
        {
            get { return IsLightMode ? Color.FromArgb(226, 227, 234) : Color.FromArgb(34, 37, 47); }
        }

        // ---------------------------------------------------------------------------------
        // Typography. Segoe UI Variable (Win11) with Segoe UI as the fallback; numbers use a
        // tabular mono so columns line up. Cached paint fonts avoid per-frame GDI churn.
        // ---------------------------------------------------------------------------------
        private static readonly string _uiFamily = PickFamily(new string[] { "Segoe UI Variable Text", "Segoe UI" });
        private static readonly string _displayFamily = PickFamily(new string[] { "Segoe UI Variable Display", "Segoe UI Semibold", "Segoe UI" });
        private static readonly string _monoFamily = PickFamily(new string[] { "Cascadia Mono", "Consolas", "Courier New" });

        public static string UiFamily { get { return _uiFamily; } }
        public static string DisplayFamily { get { return _displayFamily; } }
        public static string MonoFamily { get { return _monoFamily; } }

        public static readonly Font PaintFontHeader = new Font(_uiFamily, 8.5F, FontStyle.Regular);
        public static readonly Font PaintFontRow = new Font(_uiFamily, 9.25F, FontStyle.Regular);
        public static readonly Font PaintFontRowStrong = new Font(_displayFamily, 9.25F, FontStyle.Bold);
        public static readonly Font PaintFontSub = new Font(_uiFamily, 7.75F, FontStyle.Regular);
        public static readonly Font PaintFontMetric = new Font(_uiFamily, 9F, FontStyle.Regular);
        public static readonly Font PaintFontMetricSmall = new Font(_uiFamily, 8.25F, FontStyle.Regular);
        public static readonly Font PaintFontCaption = new Font(_uiFamily, 8F, FontStyle.Regular);

        private static readonly object _fontCacheLock = new object();
        private static readonly Dictionary<string, Font> _fontCache = new Dictionary<string, Font>(StringComparer.Ordinal);

        private static Font GetCachedFont(string family, float size, FontStyle style)
        {
            string key = string.Concat(
                family,
                "|",
                size.ToString("R", CultureInfo.InvariantCulture),
                "|",
                ((int)style).ToString(CultureInfo.InvariantCulture));
            lock (_fontCacheLock)
            {
                Font f;
                if (!_fontCache.TryGetValue(key, out f))
                {
                    f = new Font(family, size, style);
                    _fontCache[key] = f;
                }
                return f;
            }
        }

        public static Font Ui(float size, FontStyle style)
        {
            return GetCachedFont(_uiFamily, size, style);
        }

        public static Font Display(float size, FontStyle style)
        {
            return GetCachedFont(_displayFamily, size, style);
        }

        public static Font Mono(float size, FontStyle style)
        {
            return GetCachedFont(_monoFamily, size, style);
        }

        /// <summary>
        /// Takes a thread-safe defensive deep snapshot of an item's Segments list under item.SyncRoot.
        /// </summary>
        public static List<SegmentState> SnapshotSegments(DownloadItem item)
        {
            List<SegmentState> result = new List<SegmentState>();
            if (item == null) return result;
            lock (item.SyncRoot)
            {
                List<SegmentState> src = item.Segments;
                if (src == null || src.Count == 0) return result;
                result.Capacity = src.Count;
                for (int i = 0; i < src.Count; i++)
                {
                    SegmentState seg = src[i];
                    if (seg != null) result.Add(seg.Clone());
                }
            }
            return result;
        }

        private static string PickFamily(string[] candidates)
        {
            try
            {
                using (System.Drawing.Text.InstalledFontCollection installed = new System.Drawing.Text.InstalledFontCollection())
                {
                    foreach (string candidate in candidates)
                    {
                        foreach (FontFamily family in installed.Families)
                        {
                            if (string.Equals(family.Name, candidate, StringComparison.OrdinalIgnoreCase))
                                return family.Name;
                        }
                    }
                }
            }
            catch { }
            return candidates[candidates.Length - 1];
        }

        public static void SetTheme(string mode)
        {
            IsLightMode = !string.IsNullOrEmpty(mode) &&
                (mode.Equals("Light", StringComparison.OrdinalIgnoreCase) ||
                 mode.Equals("White", StringComparison.OrdinalIgnoreCase));
        }

        public static Color GetStatusAccentColor(string status)
        {
            if (string.IsNullOrEmpty(status)) return TextPrimary;
            string trimmed = status.Trim();
            if (trimmed.StartsWith("Completed", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("Finished", StringComparison.OrdinalIgnoreCase)) return TextAccentSuccess;
            if (trimmed.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("Connecting", StringComparison.OrdinalIgnoreCase)) return AccentOnSurface;
            if (trimmed.StartsWith("Verifying", StringComparison.OrdinalIgnoreCase)) return TextAccentPurple;
            if (trimmed.StartsWith("Paused", StringComparison.OrdinalIgnoreCase)) return TextAccentWarn;
            if (trimmed.StartsWith("Error", StringComparison.OrdinalIgnoreCase)) return TextAccentDanger;
            return TextPrimary;
        }

        public static void SetControlText(Control ctrl, string text)
        {
            if (ctrl == null) return;
            string safe = text ?? "";
            if (ctrl.Text != safe) ctrl.Text = safe;
        }

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("uxtheme.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string pszSubAppName, string pszSubIdList);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private const int EM_SETCUEBANNER = 0x1501;

        public static void SetCueBanner(TextBox textBox, string placeholder)
        {
            if (textBox == null || string.IsNullOrEmpty(placeholder)) return;
            Action apply = () =>
            {
                if (!textBox.IsDisposed && textBox.IsHandleCreated)
                {
                    try { SendMessage(textBox.Handle, EM_SETCUEBANNER, (IntPtr)1, placeholder); } catch { }
                }
            };
            textBox.HandleCreated += (s, e) => apply();
            if (textBox.IsHandleCreated) apply();
        }

        public static string BrowseForFolder(IWin32Window owner, string initialPath, string description = null)
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                if (!string.IsNullOrEmpty(description)) fbd.Description = description;
                if (!string.IsNullOrWhiteSpace(initialPath)) fbd.SelectedPath = initialPath;
                if (fbd.ShowDialog(owner) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                    return fbd.SelectedPath;
            }
            return null;
        }

        private sealed class ChromeHookState
        {
            public bool Hooked;
            public bool HasApplied;
            public IntPtr LastAppliedHandle;
            public bool LastAppliedLightMode;
        }

        private static readonly ConditionalWeakTable<Form, ChromeHookState> _chromeHookedForms =
            new ConditionalWeakTable<Form, ChromeHookState>();

        private static readonly ConditionalWeakTable<Control, object> _scrollbarHookedControls =
            new ConditionalWeakTable<Control, object>();

        public static GraphicsPath CreateRoundRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(rect.Width, Math.Min(rect.Height, radius * 2f));
            if (d <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public static LinearGradientBrush CreateAccentGradientBrush(RectangleF rect)
        {
            RectangleF safe = new RectangleF(rect.X, rect.Y, Math.Max(2f, rect.Width), Math.Max(2f, rect.Height));
            return new LinearGradientBrush(
                new PointF(safe.Left, safe.Top),
                new PointF(safe.Right, safe.Top),
                AccentCyan,
                AccentPurple);
        }

        public static Color Brighten(Color c, float amount)
        {
            int r = Math.Min(255, (int)(c.R + (255 - c.R) * amount));
            int g = Math.Min(255, (int)(c.G + (255 - c.G) * amount));
            int b = Math.Min(255, (int)(c.B + (255 - c.B) * amount));
            return Color.FromArgb(c.A, r, g, b);
        }

        public static Color Darken(Color c, float amount)
        {
            int r = Math.Max(0, (int)(c.R * (1f - amount)));
            int g = Math.Max(0, (int)(c.G * (1f - amount)));
            int b = Math.Max(0, (int)(c.B * (1f - amount)));
            return Color.FromArgb(c.A, r, g, b);
        }

        public static RoundedButton CreateRoundedActionButton(string text, int x, int y, int width, int height, Color bg, Font font)
        {
            RoundedButton btn = new RoundedButton();
            btn.Text = text;
            btn.Location = new Point(x, y);
            btn.Size = new Size(width, height);
            btn.CornerRadius = Math.Min(18, height / 2);

            if (bg == AccentPrimary || bg == AccentActive)
            {
                btn.Variant = ButtonVariant.Primary;
                btn.BaseColor = AccentPrimary;
                btn.HoverColor = Brighten(AccentPrimary, 0.12f);
                btn.ForeColor = AccentInk;
            }
            else if (bg == AccentDanger)
            {
                btn.Variant = ButtonVariant.Danger;
                btn.ShowBorder = true;
                btn.BaseColor = IsLightMode ? Color.FromArgb(253, 238, 238) : Color.FromArgb(44, 22, 26);
                btn.BorderColor = IsLightMode ? Color.FromArgb(224, 132, 132) : Color.FromArgb(136, 52, 58);
                btn.HoverColor = IsLightMode ? Color.FromArgb(248, 220, 220) : Color.FromArgb(62, 28, 34);
                btn.ForeColor = TextAccentDanger;
            }
            else
            {
                btn.Variant = ButtonVariant.Ghost;
                btn.BaseColor = BgHeader;
                btn.HoverColor = HoverWash;
                btn.ForeColor = TextPrimary;
            }

            btn.Font = font ?? DarkTheme.Ui(9F, FontStyle.Regular);
            return btn;
        }

        public static RoundedCardPanel CreateRoundedInputContainer(Control innerControl, int x, int y, int width, int height, int cornerRadius)
        {
            RoundedCardPanel box = new RoundedCardPanel();
            box.Location = new Point(x, y);
            box.Size = new Size(width, height);
            box.CornerRadius = cornerRadius;
            box.IsInputBox = true;
            box.FillColor = BgCanvas;
            box.StrokeColor = BorderSubtle;

            int ctrlH = innerControl.PreferredSize.Height > 0 ? innerControl.PreferredSize.Height : innerControl.Height;
            innerControl.Location = new Point(12, Math.Max(4, (height - ctrlH) / 2));
            innerControl.Width = Math.Max(20, width - 24);
            if (innerControl is TextBox)
            {
                TextBox tb = (TextBox)innerControl;
                if (tb.Multiline)
                {
                    tb.Location = new Point(12, 8);
                    tb.Height = Math.Max(16, height - 16);
                }
            }
            else if (innerControl is NumericUpDown)
            {
                NumericUpDown nud = (NumericUpDown)innerControl;
                nud.Visible = false;

                TextBox numTb = new TextBox();
                numTb.BorderStyle = BorderStyle.None;
                numTb.BackColor = BgCanvas;
                numTb.ForeColor = TextPrimary;
                numTb.Font = nud.Font ?? Ui(9F, FontStyle.Regular);
                numTb.Text = nud.Value.ToString();
                int tbH = numTb.PreferredSize.Height > 0 ? numTb.PreferredSize.Height : 18;
                numTb.Location = new Point(12, Math.Max(4, (height - tbH) / 2));
                numTb.Width = Math.Max(20, width - 40);

                bool syncing = false;
                nud.ValueChanged += (s, e) =>
                {
                    if (syncing) return;
                    syncing = true;
                    numTb.Text = nud.Value.ToString();
                    syncing = false;
                };
                numTb.TextChanged += (s, e) =>
                {
                    if (syncing) return;
                    decimal parsed;
                    if (decimal.TryParse(numTb.Text.Trim(), out parsed))
                    {
                        syncing = true;
                        decimal clamped = Math.Max(nud.Minimum, Math.Min(nud.Maximum, parsed));
                        if (nud.Value != clamped) nud.Value = clamped;
                        syncing = false;
                    }
                };
                numTb.Leave += (s, e) =>
                {
                    numTb.Text = nud.Value.ToString();
                };
                numTb.KeyDown += (s, e) =>
                {
                    if (e.KeyCode == Keys.Up) { nud.UpButton(); e.Handled = true; }
                    else if (e.KeyCode == Keys.Down) { nud.DownButton(); e.Handled = true; }
                };
                numTb.GotFocus += (s, e) => { box.HasFocusHighlight = true; box.Invalidate(); };
                numTb.LostFocus += (s, e) => { box.HasFocusHighlight = false; box.Invalidate(); };

                NumericStepperButtons stepper = new NumericStepperButtons(nud);
                stepper.Location = new Point(width - 24, 5);
                stepper.Size = new Size(19, Math.Max(16, height - 10));

                box.Controls.Add(numTb);
                box.Controls.Add(stepper);
            }

            innerControl.GotFocus += (s, e) =>
            {
                box.HasFocusHighlight = true;
                box.Invalidate();
            };
            innerControl.LostFocus += (s, e) =>
            {
                box.HasFocusHighlight = false;
                box.Invalidate();
            };

            box.Controls.Add(innerControl);
            return box;
        }

        public static RoundedCardPanel CreateRoundedTextBox(int x, int y, int w, int h, bool multiline, out TextBox tb)
        {
            tb = new TextBox();
            tb.Multiline = multiline;
            tb.BackColor = BgCanvas;
            tb.ForeColor = TextPrimary;
            tb.BorderStyle = BorderStyle.None;
            ApplyDarkScrollbars(tb);
            return CreateRoundedInputContainer(tb, x, y, w, h, 8);
        }

        public static Label CreateKeyLabel(string text, int x, int y, int width = 128)
        {
            Label lbl = new BufferedLabel();
            lbl.Text = text;
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(width, 20);
            lbl.ForeColor = TextMuted;
            lbl.BackColor = BgSurface;
            return lbl;
        }

        public static Label CreateValueLabel(string text, int x, int y, int width)
        {
            Label lbl = new BufferedLabel();
            lbl.Text = text;
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(width, 20);
            lbl.AutoEllipsis = true;
            lbl.ForeColor = TextPrimary;
            lbl.BackColor = BgSurface;
            return lbl;
        }

        private static bool Is(Color c, int r, int g, int b)
        {
            return c.A == 255 && c.R == r && c.G == g && c.B == b;
        }

        public static Color MapTextToken(Color c)
        {
            if (Is(c, 238, 240, 246) || Is(c, 28, 30, 36) || Is(c, 248, 250, 252) || Is(c, 244, 241, 234) || Is(c, 15, 23, 42) || Is(c, 22, 24, 27)) return TextPrimary;
            if (Is(c, 176, 182, 196) || Is(c, 78, 82, 94) || Is(c, 203, 213, 225) || Is(c, 184, 187, 192) || Is(c, 51, 65, 85) || Is(c, 74, 78, 84)) return TextSecondary;
            if (Is(c, 118, 124, 140) || Is(c, 120, 125, 138) || Is(c, 148, 163, 184) || Is(c, 124, 128, 135) || Is(c, 100, 116, 139) || Is(c, 123, 127, 134)) return TextMuted;
            if (Is(c, 124, 114, 246) || Is(c, 136, 152, 252) || Is(c, 94, 78, 214) || Is(c, 16, 185, 129) || Is(c, 233, 161, 59) || Is(c, 14, 165, 233)) return AccentOnSurface;
            if (Is(c, 86, 168, 245) || Is(c, 18, 108, 198)) return TextAccentCyan;
            if (Is(c, 163, 103, 247) || Is(c, 116, 54, 204)) return TextAccentPurple;
            if (Is(c, 245, 158, 11) || Is(c, 180, 98, 4)) return TextAccentWarn;
            if (Is(c, 239, 83, 80) || Is(c, 239, 68, 68) || Is(c, 217, 105, 95) || Is(c, 198, 40, 40)) return TextAccentDanger;
            if (Is(c, 52, 199, 89) || Is(c, 52, 211, 153) || Is(c, 116, 181, 140) || Is(c, 4, 120, 87) || Is(c, 20, 134, 62)) return TextAccentSuccess;
            return c;
        }

        public static Color MapBorderToken(Color c)
        {
            if (c == Color.Empty || c == Color.Transparent) return BorderSubtle;
            if (Is(c, 46, 50, 62) || Is(c, 204, 205, 212)) return BorderSubtle;
            if (Is(c, 68, 74, 92) || Is(c, 176, 178, 188)) return BorderStrong;
            return c;
        }

        public static Color MapSurfaceToken(Color c)
        {
            if (Is(c, 25, 27, 34) || Is(c, 243, 243, 246) || Is(c, 255, 255, 255) || Is(c, 252, 251, 248) || Is(c, 17, 24, 39) || Is(c, 21, 23, 26)) return BgSurface;
            if (Is(c, 19, 20, 26) || Is(c, 234, 234, 237) || Is(c, 241, 245, 249) || Is(c, 242, 241, 237) || Is(c, 10, 14, 22) || Is(c, 13, 14, 16)) return BgCanvas;
            if (Is(c, 38, 41, 52) || Is(c, 216, 217, 223) || Is(c, 226, 232, 240) || Is(c, 231, 228, 220) || Is(c, 27, 37, 56) || Is(c, 34, 38, 43)) return BgElevated;
            if (Is(c, 33, 35, 44) || Is(c, 223, 223, 228) || Is(c, 20, 29, 47) || Is(c, 240, 238, 232) || Is(c, 27, 30, 34)) return BgHeader;
            return c;
        }

        public static void ApplyDwmWindowChrome(Form form)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            try
            {
                IntPtr hwnd = form.Handle;
                int useDark = IsLightMode ? 0 : 1;
                int hr = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                if (hr != 0)
                {
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useDark, sizeof(int));
                }
                int roundPref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref roundPref, sizeof(int));

                ChromeHookState state = _chromeHookedForms.GetOrCreateValue(form);
                state.LastAppliedHandle = hwnd;
                state.LastAppliedLightMode = IsLightMode;
                state.HasApplied = true;

                if (form.Visible)
                {
                    SetWindowPos(
                        hwnd,
                        IntPtr.Zero,
                        0,
                        0,
                        0,
                        0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                }
            }
            catch { }
        }

        public static bool HasAppliedChromeToCurrentHandle(Form form, out bool appliedLightMode)
        {
            appliedLightMode = false;
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return false;
            ChromeHookState state;
            if (!_chromeHookedForms.TryGetValue(form, out state) || !state.HasApplied) return false;
            if (state.LastAppliedHandle != form.Handle) return false;
            appliedLightMode = state.LastAppliedLightMode;
            return true;
        }

        public static bool TryQueryDwmDarkMode(Form form, out bool isDark)
        {
            isDark = false;
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return false;
            try
            {
                int val = 0;
                int hr = DwmGetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, out val, sizeof(int));
                if (hr != 0)
                {
                    hr = DwmGetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, out val, sizeof(int));
                }
                if (hr == 0)
                {
                    isDark = (val != 0);
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static void ApplyDarkWindowChrome(Form form)
        {
            if (form == null || form.IsDisposed) return;
            form.BackColor = BgCanvas;
            form.ForeColor = TextPrimary;
            IconFactory.ApplyWindowIcons(form, false);

            ChromeHookState state = _chromeHookedForms.GetOrCreateValue(form);
            if (!state.Hooked)
            {
                state.Hooked = true;
                // Keep handlers attached across handle recreations (e.g. ShowInTaskbar changes on tray restore).
                form.HandleCreated += (s, e) => ApplyDwmWindowChrome(form);
                form.Shown += (s, e) => ApplyDwmWindowChrome(form);
                form.VisibleChanged += (s, e) =>
                {
                    if (form.Visible && !form.IsDisposed && form.IsHandleCreated)
                    {
                        ApplyDwmWindowChrome(form);
                    }
                };
            }

            if (form.IsHandleCreated)
            {
                ApplyDwmWindowChrome(form);
            }
        }

        private static void ApplyScrollbarsThemeHandle(Control ctrl)
        {
            if (ctrl == null || ctrl.IsDisposed || !ctrl.IsHandleCreated) return;
            try
            {
                SetWindowTheme(ctrl.Handle, IsLightMode ? "Explorer" : "DarkMode_Explorer", null);
            }
            catch { }
        }

        public static void ApplyDarkScrollbars(Control ctrl)
        {
            if (ctrl == null || ctrl.IsDisposed) return;

            object existing;
            if (!_scrollbarHookedControls.TryGetValue(ctrl, out existing))
            {
                _scrollbarHookedControls.Add(ctrl, new object());
                ctrl.HandleCreated += (s, e) => ApplyScrollbarsThemeHandle(ctrl);
            }

            if (ctrl.IsHandleCreated)
            {
                ApplyScrollbarsThemeHandle(ctrl);
            }
        }

        public static void ApplyThemeToControlTree(Control root)
        {
            if (root == null || root.IsDisposed) return;
            ApplyThemeToControlNode(root);
            root.Invalidate(true);
        }

        private static void ApplyThemeToControlNode(Control node)
        {
            if (node == null || node.IsDisposed) return;

            Form f = node as Form;
            if (f != null)
            {
                f.BackColor = BgCanvas;
                f.ForeColor = TextPrimary;
                ApplyDwmWindowChrome(f);
            }
            else if (node is RoundedCardPanel)
            {
                RoundedCardPanel rcp = (RoundedCardPanel)node;
                rcp.BackColor = rcp.IsInputBox ? BgCanvas : MapSurfaceToken(rcp.BackColor);
                rcp.StrokeColor = MapBorderToken(rcp.StrokeColor);
            }
            else if (node is BufferedListView)
            {
                BufferedListView lv = (BufferedListView)node;
                lv.BackColor = lv.ProgressColumnIndex >= 0 ? BgCanvas : BgSurface;
                lv.ForeColor = TextPrimary;
            }
            else if (node is BufferedCategoryList || node is SegmentVisualizerPanel)
            {
                node.BackColor = BgSurface;
                node.ForeColor = TextPrimary;
            }
            else if (node is TextBox || node is NumericUpDown || node is ComboBox || node is ListBox)
            {
                node.BackColor = BgCanvas;
                node.ForeColor = TextPrimary;
                ApplyDarkScrollbars(node);
            }
            else if (node is ThemedComboBox)
            {
                node.BackColor = BgCanvas;
                node.ForeColor = TextPrimary;
            }
            else if (node is RoundedButton)
            {
                RoundedButton rb = (RoundedButton)node;
                if (rb.Variant == ButtonVariant.Primary)
                {
                    rb.BaseColor = AccentPrimary;
                    rb.HoverColor = Brighten(AccentPrimary, 0.12f);
                    rb.ForeColor = AccentInk;
                }
                else if (rb.Variant == ButtonVariant.Danger)
                {
                    rb.ShowBorder = true;
                    rb.BaseColor = IsLightMode ? Color.FromArgb(253, 238, 238) : Color.FromArgb(44, 22, 26);
                    rb.BorderColor = IsLightMode ? Color.FromArgb(224, 132, 132) : Color.FromArgb(136, 52, 58);
                    rb.HoverColor = IsLightMode ? Color.FromArgb(248, 220, 220) : Color.FromArgb(62, 28, 34);
                    rb.ForeColor = TextAccentDanger;
                }
                else
                {
                    if (rb.BaseColor != Color.Transparent)
                    {
                        rb.BaseColor = MapSurfaceToken(rb.BaseColor);
                    }
                    rb.HoverColor = HoverWash;
                    rb.BorderColor = MapBorderToken(rb.BorderColor);
                    rb.ForeColor = MapTextToken(rb.ForeColor);
                }
                if (rb.IconColor != Color.Empty)
                {
                    rb.IconColor = MapTextToken(rb.IconColor);
                }
            }
            else if (node is Label || node is CheckBox || node is RadioButton)
            {
                if (node.BackColor != Color.Transparent)
                {
                    node.BackColor = MapSurfaceToken(node.BackColor);
                }
                node.ForeColor = MapTextToken(node.ForeColor);
            }
            else if (node is Panel && !(node is RoundedCardPanel))
            {
                node.BackColor = MapSurfaceToken(node.BackColor);
            }

            foreach (Control child in node.Controls)
            {
                ApplyThemeToControlNode(child);
            }
        }

        public static void ConfigureDarkListView(BufferedListView lv, int progressColumnIndex)
        {
            lv.ProgressColumnIndex = progressColumnIndex;
            lv.BackColor = progressColumnIndex >= 0 ? BgCanvas : BgSurface;
            lv.ForeColor = TextPrimary;
            lv.RecalculateColumnWidths();
            lv.Invalidate();
        }

        private sealed class ThemedMenuColorTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return BgSurface; } }
            public override Color ImageMarginGradientBegin { get { return BgSurface; } }
            public override Color ImageMarginGradientMiddle { get { return BgSurface; } }
            public override Color ImageMarginGradientEnd { get { return BgSurface; } }
            public override Color MenuBorder { get { return BorderStrong; } }
            public override Color MenuItemBorder { get { return BorderSubtle; } }
            public override Color MenuItemSelected { get { return BgSelected; } }
            public override Color MenuItemSelectedGradientBegin { get { return BgSelected; } }
            public override Color MenuItemSelectedGradientEnd { get { return BgSelected; } }
            public override Color MenuItemPressedGradientBegin { get { return BgElevated; } }
            public override Color MenuItemPressedGradientEnd { get { return BgElevated; } }
            public override Color SeparatorDark { get { return BorderSubtle; } }
            public override Color SeparatorLight { get { return Color.Transparent; } }
            public override Color CheckBackground { get { return AccentSoft; } }
            public override Color CheckSelectedBackground { get { return AccentSoft; } }
            public override Color CheckPressedBackground { get { return AccentSoft; } }
        }

        public sealed class DarkToolStripRenderer : ToolStripProfessionalRenderer
        {
            public DarkToolStripRenderer() : base(new ThemedMenuColorTable())
            {
                this.RoundedEdges = false;
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                if (e.Item != null)
                {
                    e.TextColor = !e.Item.Enabled
                        ? TextMuted
                        : (e.Item.Selected ? TextPrimary : MapTextToken(e.Item.ForeColor));
                }
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = (e.Item != null && !e.Item.Enabled) ? TextMuted : TextSecondary;
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.HighQuality;
                Rectangle r = e.ImageRectangle;
                RectangleF box = new RectangleF(r.X + 1f, r.Y + 1f, Math.Max(12f, r.Width - 2f), Math.Max(12f, r.Height - 2f));
                using (GraphicsPath gp = CreateRoundRect(box, 3.5f))
                using (SolidBrush sb = new SolidBrush(AccentPrimary))
                using (Pen checkPen = new Pen(Color.White, 1.7f))
                {
                    g.FillPath(sb, gp);
                    checkPen.StartCap = LineCap.Round;
                    checkPen.EndCap = LineCap.Round;
                    g.DrawLine(checkPen, box.X + 3.2f, box.Y + box.Height * 0.52f, box.X + box.Width * 0.44f, box.Bottom - 3.6f);
                    g.DrawLine(checkPen, box.X + box.Width * 0.44f, box.Bottom - 3.6f, box.Right - 2.8f, box.Y + 3.4f);
                }
            }
        }

        private static readonly DarkToolStripRenderer SharedMenuRenderer = new DarkToolStripRenderer();

        public static void ApplyContextMenuTheme(ContextMenuStrip menu)
        {
            if (menu == null || menu.IsDisposed) return;
            menu.Renderer = SharedMenuRenderer;
            menu.BackColor = BgSurface;
            menu.ForeColor = TextPrimary;
            menu.Font = Ui(9F, FontStyle.Regular);
            ApplyToolStripItemsTheme(menu.Items);
        }

        private static void ApplyToolStripItemsTheme(ToolStripItemCollection items)
        {
            if (items == null) return;
            for (int i = 0; i < items.Count; i++)
            {
                ToolStripItem it = items[i];
                if (it == null) continue;
                it.BackColor = BgSurface;
                it.ForeColor = it.ForeColor == AccentDanger || it.ForeColor == TextAccentDanger
                    ? TextAccentDanger
                    : TextPrimary;
                ToolStripMenuItem mi = it as ToolStripMenuItem;
                if (mi != null && mi.HasDropDownItems)
                {
                    if (mi.DropDown != null)
                    {
                        mi.DropDown.Renderer = SharedMenuRenderer;
                        mi.DropDown.BackColor = BgSurface;
                        mi.DropDown.ForeColor = TextPrimary;
                    }
                    ApplyToolStripItemsTheme(mi.DropDownItems);
                }
            }
        }
    }
}
