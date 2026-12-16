using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HyperFetch
{
    public static class IconFactory
    {
        public const string AppUserModelId = "Hyperfetch.DownloadManager.UI";
        public const string ShortcutIconFileName = "Hyperfetch.ico";

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        private const int WM_SETICON = 0x0080;
        private static readonly IntPtr ICON_SMALL = new IntPtr(0);
        private static readonly IntPtr ICON_BIG = new IntPtr(1);

        private static readonly object _cacheLock = new object();
        private static readonly Dictionary<string, Bitmap> _vectorIconCache = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Icon> _sharedSizedIconCache = new Dictionary<string, Icon>(StringComparer.Ordinal);
        private static Icon _sharedAppIconNormal;
        private static Icon _sharedAppIconActive;
        private static Bitmap _masterLogoNormal;
        private static byte[] _icoBytesNormal;
        private static byte[] _icoBytesActive;

        public static void EnsureAppUserModelId()
        {
            try
            {
                SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
            }
            catch { }
        }

        public static void NotifyShellIconCacheRefresh()
        {
            try
            {
                // SHCNE_ASSOCCHANGED = 0x08000000, SHCNF_IDLIST = 0x0000
                SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        private static Icon GetSharedAppIcon(bool activeDownload)
        {
            lock (_cacheLock)
            {
                if (activeDownload)
                {
                    if (_sharedAppIconActive == null) _sharedAppIconActive = CreateAppIcon(true);
                    return _sharedAppIconActive;
                }
                if (_sharedAppIconNormal == null) _sharedAppIconNormal = CreateAppIcon(false);
                return _sharedAppIconNormal;
            }
        }

        private static Icon GetSharedSizedAppIcon(int size, bool activeDownload)
        {
            int cleanSize = Math.Max(16, size);
            string key = cleanSize.ToString() + (activeDownload ? "|1" : "|0");
            lock (_cacheLock)
            {
                Icon cached;
                if (!_sharedSizedIconCache.TryGetValue(key, out cached))
                {
                    if (_sharedSizedIconCache.Count >= 32)
                    {
                        foreach (Icon old in _sharedSizedIconCache.Values)
                        {
                            try { if (old != null) old.Dispose(); } catch { }
                        }
                        _sharedSizedIconCache.Clear();
                    }
                    cached = CreateSizedAppIcon(cleanSize, activeDownload);
                    _sharedSizedIconCache[key] = cached;
                }
                return cached;
            }
        }

        private static void ApplyNativeWindowIcons(Form form, bool activeDownload)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            try
            {
                Size bigSz = SystemInformation.IconSize;
                Size smallSz = SystemInformation.SmallIconSize;
                Icon bigIco = GetSharedSizedAppIcon(Math.Max(32, bigSz.Width), activeDownload);
                Icon smallIco = GetSharedSizedAppIcon(Math.Max(16, smallSz.Width), activeDownload);
                SendMessage(form.Handle, WM_SETICON, ICON_BIG, bigIco.Handle);
                SendMessage(form.Handle, WM_SETICON, ICON_SMALL, smallIco.Handle);
            }
            catch { }
        }

        private sealed class WindowIconState
        {
            public bool ActiveDownload;
            public bool Hooked;
        }

        private static readonly ConditionalWeakTable<Form, WindowIconState> _windowIconForms =
            new ConditionalWeakTable<Form, WindowIconState>();

        public static void ApplyWindowIcons(Form form, bool activeDownload = false)
        {
            if (form == null || form.IsDisposed) return;
            try
            {
                form.Icon = GetSharedAppIcon(activeDownload);
            }
            catch { }

            WindowIconState state = _windowIconForms.GetOrCreateValue(form);
            state.ActiveDownload = activeDownload;
            if (!state.Hooked)
            {
                state.Hooked = true;
                form.HandleCreated += (s, e) => ApplyNativeWindowIcons(form, state.ActiveDownload);
            }

            if (form.IsHandleCreated)
            {
                ApplyNativeWindowIcons(form, activeDownload);
            }
        }

        public static GraphicsPath CreateSquirclePath(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float w = rect.Width;
            float h = rect.Height;
            float r = Math.Min(w * 0.48f, Math.Min(h * 0.48f, radius));
            if (r <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }

            float k = r * 0.5522847f;
            float x = rect.X;
            float y = rect.Y;
            float right = rect.Right;
            float bottom = rect.Bottom;

            path.StartFigure();
            path.AddLine(x + r, y, right - r, y);
            path.AddBezier(
                new PointF(right - r, y),
                new PointF(right - r + k, y),
                new PointF(right, y + r - k),
                new PointF(right, y + r));
            path.AddLine(right, y + r, right, bottom - r);
            path.AddBezier(
                new PointF(right, bottom - r),
                new PointF(right, bottom - r + k),
                new PointF(right - r + k, bottom),
                new PointF(right - r, bottom));
            path.AddLine(right - r, bottom, x + r, bottom);
            path.AddBezier(
                new PointF(x + r, bottom),
                new PointF(x + r - k, bottom),
                new PointF(x, bottom - r + k),
                new PointF(x, bottom - r));
            path.AddLine(x, bottom - r, x, y + r);
            path.AddBezier(
                new PointF(x, y + r),
                new PointF(x, y + r - k),
                new PointF(x + r - k, y),
                new PointF(x + r, y));
            path.CloseFigure();
            return path;
        }

        private static GraphicsPath CreateFilletedPolygon(PointF[] pts, float[] cornerDistances)
        {
            GraphicsPath path = new GraphicsPath();
            int n = pts.Length;
            if (n < 3) return path;

            PointF[] starts = new PointF[n];
            PointF[] ends = new PointF[n];

            for (int i = 0; i < n; i++)
            {
                PointF prev = pts[(i - 1 + n) % n];
                PointF curr = pts[i];
                PointF next = pts[(i + 1) % n];

                float dx1 = prev.X - curr.X;
                float dy1 = prev.Y - curr.Y;
                float len1 = (float)Math.Sqrt(dx1 * dx1 + dy1 * dy1);

                float dx2 = next.X - curr.X;
                float dy2 = next.Y - curr.Y;
                float len2 = (float)Math.Sqrt(dx2 * dx2 + dy2 * dy2);

                float d = cornerDistances[i];
                float d1 = Math.Min(d, len1 * 0.46f);
                float d2 = Math.Min(d, len2 * 0.46f);

                starts[i] = len1 > 0.001f
                    ? new PointF(curr.X + (dx1 / len1) * d1, curr.Y + (dy1 / len1) * d1)
                    : curr;
                ends[i] = len2 > 0.001f
                    ? new PointF(curr.X + (dx2 / len2) * d2, curr.Y + (dy2 / len2) * d2)
                    : curr;
            }

            path.StartFigure();
            for (int i = 0; i < n; i++)
            {
                PointF curr = pts[i];
                PointF pStart = starts[i];
                PointF pEnd = ends[i];

                if (i > 0)
                {
                    path.AddLine(ends[i - 1], pStart);
                }

                PointF c1 = new PointF(pStart.X + (curr.X - pStart.X) * 0.6667f, pStart.Y + (curr.Y - pStart.Y) * 0.6667f);
                PointF c2 = new PointF(pEnd.X + (curr.X - pEnd.X) * 0.6667f, pEnd.Y + (curr.Y - pEnd.Y) * 0.6667f);
                path.AddBezier(pStart, c1, c2, pEnd);
            }
            path.CloseFigure();
            return path;
        }

        private static PointF[] BuildHexVertices(float cx, float cy, float radius)
        {
            PointF[] pts = new PointF[6];
            for (int i = 0; i < 6; i++)
            {
                double ang = (60.0 * i - 90.0) * Math.PI / 180.0;
                pts[i] = new PointF(
                    cx + (float)(Math.Cos(ang) * radius),
                    cy + (float)(Math.Sin(ang) * radius));
            }
            return pts;
        }

        private static Bitmap RenderMasterLogo256(bool activeAccent)
        {
            const int S = 256;
            Bitmap bmp = new Bitmap(S, S, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.Clear(Color.Transparent);

                float cx = S * 0.5f;
                float cy = S * 0.5f;

                // 1. Rounded hexagon badge matching DarkTheme surface/canvas palette
                PointF[] outerHexPts = BuildHexVertices(cx, cy, 114f);
                float[] outerFillets = new float[] { 20f, 20f, 20f, 20f, 20f, 20f };
                PointF[] innerHexPts = BuildHexVertices(cx, cy, 98f);
                float[] innerFillets = new float[] { 16f, 16f, 16f, 16f, 16f, 16f };

                Color cFillTop = Color.FromArgb(25, 27, 34);     // DarkTheme.BgSurface (#191B22)
                Color cFillBottom = Color.FromArgb(15, 16, 22);  // Deep canvas (#0F1016)
                Color cCyan = DarkTheme.AccentCyan;              // #56A8F5
                Color cPurple = DarkTheme.AccentPurple;          // #A367F7
                Color cInnerRing = Color.FromArgb(55, 136, 152, 252);

                using (GraphicsPath outerHex = CreateFilletedPolygon(outerHexPts, outerFillets))
                using (LinearGradientBrush hexFill = new LinearGradientBrush(
                    new PointF(14f, 14f),
                    new PointF(242f, 242f),
                    cFillTop,
                    cFillBottom))
                using (LinearGradientBrush borderGrad = new LinearGradientBrush(
                    new PointF(14f, 14f),
                    new PointF(242f, 242f),
                    cCyan,
                    cPurple))
                using (Pen borderPen = new Pen(borderGrad, 8.5f))
                {
                    borderPen.LineJoin = LineJoin.Round;
                    g.FillPath(hexFill, outerHex);
                    g.DrawPath(borderPen, outerHex);
                }

                using (GraphicsPath innerHex = CreateFilletedPolygon(innerHexPts, innerFillets))
                using (Pen innerPen = new Pen(cInnerRing, 2.2f))
                {
                    innerPen.LineJoin = LineJoin.Round;
                    g.DrawPath(innerPen, innerHex);
                }

                // 2. Stylized "H" monogram (two rounded vertical pillars + V-angled center crossbar)
                Color cInkTop = DarkTheme.AccentInk;                // #FAFBFF
                Color cInkBottom = Color.FromArgb(136, 152, 252);   // #8898FC

                using (LinearGradientBrush hBrush = new LinearGradientBrush(
                    new PointF(cx, 62f),
                    new PointF(cx, 192f),
                    cInkTop,
                    cInkBottom))
                {
                    using (GraphicsPath leftPillar = DarkTheme.CreateRoundRect(new RectangleF(76f, 64f, 26f, 126f), 10f))
                    using (GraphicsPath rightPillar = DarkTheme.CreateRoundRect(new RectangleF(154f, 64f, 26f, 126f), 10f))
                    {
                        g.FillPath(hBrush, leftPillar);
                        g.FillPath(hBrush, rightPillar);
                    }

                    PointF[] vBridgePts = new PointF[]
                    {
                        new PointF(94f, 102f),
                        new PointF(128f, 126f),
                        new PointF(162f, 102f),
                        new PointF(162f, 126f),
                        new PointF(128f, 150f),
                        new PointF(94f, 126f)
                    };
                    float[] vBridgeFillets = new float[] { 3f, 5f, 3f, 3f, 6f, 3f };
                    using (GraphicsPath bridgePath = CreateFilletedPolygon(vBridgePts, vBridgeFillets))
                    {
                        g.FillPath(hBrush, bridgePath);
                    }
                }

                // 3. Crisp pulse diamond below the V-bridge vertex
                PointF[] diamondPts = new PointF[]
                {
                    new PointF(cx, 161f),
                    new PointF(cx + 13f, 176f),
                    new PointF(cx, 191f),
                    new PointF(cx - 13f, 176f)
                };
                float[] diamondFillets = new float[] { 3.5f, 3.5f, 3.5f, 3.5f };
                Color cPulseEnd = activeAccent ? DarkTheme.AccentPurple : DarkTheme.AccentPrimary;
                using (GraphicsPath diamondPath = CreateFilletedPolygon(diamondPts, diamondFillets))
                using (LinearGradientBrush pulseBrush = new LinearGradientBrush(
                    new PointF(cx - 13f, 161f),
                    new PointF(cx + 13f, 191f),
                    cCyan,
                    cPulseEnd))
                {
                    g.FillPath(pulseBrush, diamondPath);
                }
            }
            return bmp;
        }

        private static Bitmap StepDownsample(Bitmap source, int targetW, int targetH)
        {
            int curW = source.Width;
            int curH = source.Height;
            Bitmap current = (Bitmap)source.Clone();

            while (curW / 2 >= targetW && curH / 2 >= targetH && curW > 16)
            {
                int nextW = Math.Max(targetW, curW / 2);
                int nextH = Math.Max(targetH, curH / 2);
                Bitmap half = new Bitmap(nextW, nextH, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(half))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.DrawImage(current, new Rectangle(0, 0, nextW, nextH), new Rectangle(0, 0, curW, curH), GraphicsUnit.Pixel);
                }
                current.Dispose();
                current = half;
                curW = nextW;
                curH = nextH;
            }

            if (curW != targetW || curH != targetH)
            {
                Bitmap finalBmp = new Bitmap(targetW, targetH, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(finalBmp))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.DrawImage(current, new Rectangle(0, 0, targetW, targetH), new Rectangle(0, 0, curW, curH), GraphicsUnit.Pixel);
                }
                current.Dispose();
                current = finalBmp;
            }

            return current;
        }

        /// <summary>
        /// Renders the Hyperfetch Hex Core emblem using progressive multi-step downsampling
        /// from a 256x256 master canvas for crisp edges at any DPI.
        /// </summary>
        public static Bitmap RenderLogoBitmap(int size, Color bgColor, Color boltColor)
        {
            int cleanSize = Math.Max(16, size);
            lock (_cacheLock)
            {
                if (_masterLogoNormal == null) _masterLogoNormal = RenderMasterLogo256(false);
                return StepDownsample(_masterLogoNormal, cleanSize, cleanSize);
            }
        }

        /// <summary>
        /// Draws crisp 4x-supersampled vector UI icons for the toolbar, sidebar, and download table.
        /// </summary>
        public static void DrawVectorIcon(Graphics g, string icon, RectangleF rect, Color color)
        {
            if (string.IsNullOrEmpty(icon)) return;
            int w = Math.Max(8, (int)Math.Round(rect.Width));
            int h = Math.Max(8, (int)Math.Round(rect.Height));
            string key = string.Concat(icon, "|", w.ToString(), "x", h.ToString(), "|", color.ToArgb().ToString("X8"));

            Bitmap cached;
            lock (_cacheLock)
            {
                if (!_vectorIconCache.TryGetValue(key, out cached))
                {
                    if (_vectorIconCache.Count >= 256)
                    {
                        foreach (Bitmap old in _vectorIconCache.Values)
                        {
                            try { if (old != null) old.Dispose(); } catch { }
                        }
                        _vectorIconCache.Clear();
                    }
                    using (Bitmap hiRes = RenderVectorIconMaster64(icon, color))
                    {
                        cached = StepDownsample(hiRes, w, h);
                    }
                    _vectorIconCache[key] = cached;
                }
            }

            InterpolationMode prevInterp = g.InterpolationMode;
            PixelOffsetMode prevOffset = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(cached, rect.X, rect.Y, w, h);
            g.InterpolationMode = prevInterp;
            g.PixelOffsetMode = prevOffset;
        }

        private static Bitmap RenderVectorIconMaster64(string icon, Color color)
        {
            Bitmap bmp = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.Clear(Color.Transparent);

                float cx = 32f;
                float cy = 32f;
                float stroke = 5.2f;

                using (Pen pen = new Pen(color, stroke))
                using (SolidBrush brush = new SolidBrush(color))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;

                    switch (icon)
                    {
                        case "link":
                        {
                            Matrix old = g.Transform;
                            g.TranslateTransform(cx, cy);
                            g.RotateTransform(-45f);
                            using (GraphicsPath p1 = DarkTheme.CreateRoundRect(new RectangleF(-22f, -9f, 20f, 18f), 9f))
                            using (GraphicsPath p2 = DarkTheme.CreateRoundRect(new RectangleF(2f, -9f, 20f, 18f), 9f))
                            {
                                g.DrawPath(pen, p1);
                                g.DrawPath(pen, p2);
                            }
                            g.DrawLine(pen, -7f, 0f, 7f, 0f);
                            g.Transform = old;
                            break;
                        }
                        case "cloud-down":
                        {
                            // Crisp cloud outline + downward arrow
                            using (GraphicsPath cloud = new GraphicsPath())
                            {
                                cloud.AddArc(10f, 22f, 16f, 16f, 90f, 175f);
                                cloud.AddArc(18f, 11f, 24f, 22f, 185f, 175f);
                                cloud.AddArc(36f, 20f, 18f, 18f, 265f, 185f);
                                cloud.CloseFigure();
                                g.DrawPath(pen, cloud);
                            }
                            g.DrawLine(pen, cx, 26f, cx, 53f);
                            g.DrawLine(pen, cx - 9.5f, 43.5f, cx, 53f);
                            g.DrawLine(pen, cx + 9.5f, 43.5f, cx, 53f);
                            break;
                        }
                        case "play":
                        {
                            PointF[] tri = new PointF[]
                            {
                                new PointF(17f, 11f),
                                new PointF(51f, 32f),
                                new PointF(17f, 53f)
                            };
                            using (GraphicsPath tp = CreateFilletedPolygon(tri, new float[] { 5f, 5f, 5f }))
                            {
                                g.DrawPath(pen, tp);
                            }
                            break;
                        }
                        case "stop":
                        {
                            RectangleF sq = new RectangleF(13f, 13f, 38f, 38f);
                            using (GraphicsPath sp = DarkTheme.CreateRoundRect(sq, 9f))
                            {
                                g.DrawPath(pen, sp);
                            }
                            break;
                        }
                        case "pause":
                        {
                            using (GraphicsPath b1 = DarkTheme.CreateRoundRect(new RectangleF(16f, 13f, 10f, 38f), 4.5f))
                            using (GraphicsPath b2 = DarkTheme.CreateRoundRect(new RectangleF(38f, 13f, 10f, 38f), 4.5f))
                            {
                                g.FillPath(brush, b1);
                                g.FillPath(brush, b2);
                            }
                            break;
                        }
                        case "queues":
                        {
                            RectangleF r2 = new RectangleF(18f, 10f, 34f, 34f);
                            using (GraphicsPath p2 = DarkTheme.CreateRoundRect(r2, 7f))
                            {
                                g.DrawPath(pen, p2);
                            }
                            float px = r2.X + r2.Width * 0.5f;
                            float py = r2.Y + r2.Height * 0.5f;
                            g.DrawLine(pen, px - 8f, py, px + 8f, py);
                            g.DrawLine(pen, px, py - 8f, px, py + 8f);
                            // Back card corner
                            using (GraphicsPath backL = new GraphicsPath())
                            {
                                backL.AddLine(11f, 22f, 11f, 47f);
                                backL.AddArc(11f, 41f, 12f, 12f, 180f, -90f);
                                backL.AddLine(17f, 53f, 42f, 53f);
                                g.DrawPath(pen, backL);
                            }
                            break;
                        }
                        case "settings":
                        {
                            float rOuter = 17.5f;
                            float rInner = 8.2f;
                            g.DrawEllipse(pen, cx - rOuter, cy - rOuter, rOuter * 2f, rOuter * 2f);
                            g.DrawEllipse(pen, cx - rInner, cy - rInner, rInner * 2f, rInner * 2f);
                            using (Pen toothPen = new Pen(color, 6.4f))
                            {
                                toothPen.StartCap = LineCap.Round;
                                toothPen.EndCap = LineCap.Round;
                                for (int i = 0; i < 6; i++)
                                {
                                    double ang = i * Math.PI / 3.0;
                                    float x1 = cx + (float)Math.Cos(ang) * 16.5f;
                                    float y1 = cy + (float)Math.Sin(ang) * 16.5f;
                                    float x2 = cx + (float)Math.Cos(ang) * 24.5f;
                                    float y2 = cy + (float)Math.Sin(ang) * 24.5f;
                                    g.DrawLine(toothPen, x1, y1, x2, y2);
                                }
                            }
                            break;
                        }
                        case "search":
                        {
                            float r = 16.5f;
                            float scx = 27.5f;
                            float scy = 27.5f;
                            g.DrawEllipse(pen, scx - r, scy - r, r * 2f, r * 2f);
                            g.DrawLine(pen, scx + r * 0.72f, scy + r * 0.72f, 52f, 52f);
                            break;
                        }
                        case "folder":
                        {
                            PointF[] pts = new PointF[]
                            {
                                new PointF(8f, 15f),
                                new PointF(25f, 15f),
                                new PointF(31f, 22f),
                                new PointF(56f, 22f),
                                new PointF(56f, 50f),
                                new PointF(8f, 50f)
                            };
                            using (GraphicsPath fp = CreateFilletedPolygon(pts, new float[] { 4f, 3f, 3f, 4f, 5f, 5f }))
                            {
                                g.DrawPath(pen, fp);
                            }
                            break;
                        }
                        case "cat-apps":
                        case "Programs":
                        {
                            using (GraphicsPath b1 = DarkTheme.CreateRoundRect(new RectangleF(11f, 11f, 17f, 17f), 4f))
                            using (GraphicsPath b2 = DarkTheme.CreateRoundRect(new RectangleF(11f, 36f, 17f, 17f), 4f))
                            using (GraphicsPath b3 = DarkTheme.CreateRoundRect(new RectangleF(36f, 36f, 17f, 17f), 4f))
                            {
                                g.FillPath(brush, b1);
                                g.FillPath(brush, b2);
                                g.FillPath(brush, b3);
                            }
                            float px = 44.5f;
                            float py = 19.5f;
                            g.DrawLine(pen, px - 8f, py, px + 8f, py);
                            g.DrawLine(pen, px, py - 8f, px, py + 8f);
                            break;
                        }
                        case "cat-music":
                        case "Music":
                        {
                            float lx = 23f;
                            float rx = 48f;
                            float ty = 12f;
                            float by = 46f;
                            g.DrawLine(pen, lx, by, lx, ty + 5f);
                            g.DrawLine(pen, rx, by - 4f, rx, ty);
                            g.DrawLine(pen, lx, ty + 5f, rx, ty);
                            g.DrawLine(pen, lx, ty + 14f, rx, ty + 9f);
                            g.FillEllipse(brush, lx - 12f, by - 6f, 15f, 12f);
                            g.FillEllipse(brush, rx - 12f, by - 10f, 15f, 12f);
                            break;
                        }
                        case "cat-video":
                        case "Video":
                        {
                            RectangleF cam = new RectangleF(8f, 17f, 31f, 30f);
                            using (GraphicsPath cp = DarkTheme.CreateRoundRect(cam, 6f))
                            {
                                g.DrawPath(pen, cp);
                            }
                            PointF[] lens = new PointF[]
                            {
                                new PointF(39f, 26f),
                                new PointF(55f, 18f),
                                new PointF(55f, 46f),
                                new PointF(39f, 38f)
                            };
                            using (GraphicsPath lp = CreateFilletedPolygon(lens, new float[] { 2f, 3f, 3f, 2f }))
                            {
                                g.DrawPath(pen, lp);
                            }
                            break;
                        }
                        case "cat-doc":
                        case "Documents":
                        {
                            RectangleF pg = new RectangleF(13f, 9f, 38f, 46f);
                            using (GraphicsPath pp = DarkTheme.CreateRoundRect(pg, 6f))
                            {
                                g.DrawPath(pen, pp);
                            }
                            g.DrawLine(pen, 22f, 24f, 42f, 24f);
                            g.DrawLine(pen, 22f, 34f, 42f, 34f);
                            g.DrawLine(pen, 22f, 44f, 34f, 44f);
                            break;
                        }
                        case "cat-zip":
                        case "Compressed":
                        {
                            RectangleF box = new RectangleF(12f, 10f, 40f, 44f);
                            using (GraphicsPath bp = DarkTheme.CreateRoundRect(box, 6f))
                            {
                                g.DrawPath(pen, bp);
                            }
                            g.DrawLine(pen, cx, 16f, cx, 44f);
                            g.DrawLine(pen, cx - 6f, 22f, cx + 6f, 22f);
                            g.DrawLine(pen, cx - 6f, 31f, cx + 6f, 31f);
                            g.DrawLine(pen, cx - 6f, 40f, cx + 6f, 40f);
                            break;
                        }
                        case "cat-image":
                        case "Image":
                        {
                            RectangleF img = new RectangleF(10f, 12f, 44f, 40f);
                            using (GraphicsPath ip = DarkTheme.CreateRoundRect(img, 6f))
                            {
                                g.DrawPath(pen, ip);
                            }
                            g.FillEllipse(brush, 18f, 20f, 8f, 8f);
                            PointF[] mtn = new PointF[]
                            {
                                new PointF(15f, 46f),
                                new PointF(30f, 30f),
                                new PointF(39f, 40f),
                                new PointF(45f, 33f),
                                new PointF(50f, 46f)
                            };
                            g.DrawLines(pen, mtn);
                            break;
                        }
                        case "cat-other":
                        case "General":
                        case "Other":
                        default:
                        {
                            RectangleF pg = new RectangleF(13f, 9f, 38f, 46f);
                            using (GraphicsPath pp = DarkTheme.CreateRoundRect(pg, 6f))
                            {
                                g.DrawPath(pen, pp);
                            }
                            g.DrawArc(pen, cx - 7f, 19f, 14f, 13f, 180f, 250f);
                            g.DrawLine(pen, cx, 32f, cx, 36f);
                            g.FillEllipse(brush, cx - 3.2f, 42f, 6.4f, 6.4f);
                            break;
                        }
                        case "info":
                        {
                            float r = 23f;
                            g.DrawEllipse(pen, cx - r, cy - r, r * 2f, r * 2f);
                            g.DrawLine(pen, cx, cy - 2f, cx, cy + 12f);
                            g.FillEllipse(brush, cx - 3.4f, cy - 14f, 6.8f, 6.8f);
                            break;
                        }
                        case "paste":
                        {
                            RectangleF board = new RectangleF(13f, 15f, 38f, 40f);
                            using (GraphicsPath bp = DarkTheme.CreateRoundRect(board, 6f))
                            {
                                g.DrawPath(pen, bp);
                            }
                            using (GraphicsPath clip = DarkTheme.CreateRoundRect(new RectangleF(22f, 9f, 20f, 10f), 4f))
                            {
                                g.FillPath(brush, clip);
                            }
                            g.DrawLine(pen, 22f, 31f, 42f, 31f);
                            g.DrawLine(pen, 22f, 41f, 36f, 41f);
                            break;
                        }
                        case "refresh":
                        {
                            float r = 20f;
                            g.DrawArc(pen, cx - r, cy - r, r * 2f, r * 2f, -35f, 290f);
                            PointF[] head = new PointF[]
                            {
                                new PointF(49f, 9f),
                                new PointF(54f, 24f),
                                new PointF(38f, 21f)
                            };
                            g.FillPolygon(brush, head);
                            break;
                        }
                        case "globe":
                        {
                            g.DrawEllipse(pen, 10f, 10f, 44f, 44f);
                            g.DrawEllipse(pen, 22f, 10f, 20f, 44f);
                            g.DrawLine(pen, 10f, 32f, 54f, 32f);
                            g.DrawLine(pen, 14f, 21f, 50f, 21f);
                            g.DrawLine(pen, 14f, 43f, 50f, 43f);
                            break;
                        }
                        case "speed":
                        case "gauge":
                        {
                            g.DrawArc(pen, 10f, 14f, 44f, 44f, 175f, 190f);
                            g.FillEllipse(brush, cx - 3.5f, 35.5f, 7f, 7f);
                            g.DrawLine(pen, cx, 39f, 45f, 25f);
                            break;
                        }
                        case "moon":
                        {
                            using (GraphicsPath moon = new GraphicsPath())
                            {
                                moon.AddArc(12f, 10f, 42f, 44f, -65f, -230f);
                                moon.AddArc(25f, 10f, 32f, 36f, 105f, 170f);
                                g.DrawPath(pen, moon);
                            }
                            break;
                        }
                        case "sun":
                        {
                            g.DrawEllipse(pen, 21f, 21f, 22f, 22f);
                            for (int i = 0; i < 8; i++)
                            {
                                double ang = i * (Math.PI / 4.0);
                                float x1 = cx + (float)Math.Cos(ang) * 16.5f;
                                float y1 = cy + (float)Math.Sin(ang) * 16.5f;
                                float x2 = cx + (float)Math.Cos(ang) * 23f;
                                float y2 = cy + (float)Math.Sin(ang) * 23f;
                                g.DrawLine(pen, x1, y1, x2, y2);
                            }
                            break;
                        }
                        case "chevron-down":
                        {
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(16f, 24f),
                                new PointF(32f, 40f),
                                new PointF(48f, 24f)
                            });
                            break;
                        }
                        case "chevron-right":
                        {
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(24f, 16f),
                                new PointF(40f, 32f),
                                new PointF(24f, 48f)
                            });
                            break;
                        }
                        case "chevron-up":
                        {
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(16f, 40f),
                                new PointF(32f, 24f),
                                new PointF(48f, 40f)
                            });
                            break;
                        }
                        case "list":
                        case "all-downloads":
                        {
                            g.DrawLine(pen, 14f, 18f, 50f, 18f);
                            g.DrawLine(pen, 14f, 32f, 50f, 32f);
                            g.DrawLine(pen, 14f, 46f, 50f, 46f);
                            break;
                        }
                        case "unfinished":
                        case "clock":
                        {
                            g.DrawEllipse(pen, 11f, 11f, 42f, 42f);
                            g.DrawLine(pen, 32f, 20f, 32f, 33f);
                            g.DrawLine(pen, 32f, 33f, 42f, 38f);
                            break;
                        }
                        case "finished":
                        {
                            g.DrawEllipse(pen, 11f, 11f, 42f, 42f);
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(21f, 32f),
                                new PointF(29f, 40f),
                                new PointF(44f, 24f)
                            });
                            break;
                        }
                        case "check":
                        {
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(15f, 33f),
                                new PointF(27f, 45f),
                                new PointF(50f, 19f)
                            });
                            break;
                        }
                        case "trash":
                        case "remove":
                        {
                            g.DrawLine(pen, 13f, 18f, 51f, 18f);
                            g.DrawLine(pen, 25f, 12f, 39f, 12f);
                            g.DrawPolygon(pen, new PointF[]
                            {
                                new PointF(18f, 18f),
                                new PointF(46f, 18f),
                                new PointF(43f, 52f),
                                new PointF(21f, 52f)
                            });
                            g.DrawLine(pen, 27f, 27f, 28f, 43f);
                            g.DrawLine(pen, 37f, 27f, 36f, 43f);
                            break;
                        }
                        case "chrome":
                        case "extension":
                        {
                            g.DrawEllipse(pen, 11f, 11f, 42f, 42f);
                            g.DrawEllipse(pen, 24f, 24f, 16f, 16f);
                            g.DrawLine(pen, 32f, 24f, 51f, 24f);
                            g.DrawLine(pen, 25f, 36f, 15f, 19f);
                            g.DrawLine(pen, 39f, 36f, 30f, 52f);
                            break;
                        }
                        case "copy":
                        {
                            using (GraphicsPath front = CreateSquirclePath(new RectangleF(13f, 21f, 28f, 31f), 4f))
                            {
                                g.DrawPath(pen, front);
                            }
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(23f, 21f),
                                new PointF(23f, 13f),
                                new PointF(49f, 13f),
                                new PointF(49f, 42f),
                                new PointF(41f, 42f)
                            });
                            break;
                        }
                        case "batch":
                        {
                            g.DrawLine(pen, 14f, 18f, 36f, 18f);
                            g.DrawLine(pen, 14f, 32f, 36f, 32f);
                            g.DrawLine(pen, 14f, 46f, 36f, 46f);
                            g.DrawLine(pen, 46f, 20f, 46f, 44f);
                            g.DrawLine(pen, 38f, 32f, 54f, 32f);
                            break;
                        }
                        case "shield":
                        {
                            g.DrawPolygon(pen, new PointF[]
                            {
                                new PointF(32f, 10f),
                                new PointF(50f, 18f),
                                new PointF(48f, 36f),
                                new PointF(32f, 54f),
                                new PointF(16f, 36f),
                                new PointF(14f, 18f)
                            });
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(23f, 32f),
                                new PointF(30f, 39f),
                                new PointF(42f, 25f)
                            });
                            break;
                        }
                        case "refresh-link":
                        {
                            g.DrawArc(pen, 13f, 13f, 38f, 38f, 25f, 290f);
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(44f, 14f),
                                new PointF(50f, 23f),
                                new PointF(40f, 25f)
                            });
                            break;
                        }
                        case "update":
                        {
                            g.DrawLine(pen, 32f, 48f, 32f, 16f);
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(20f, 28f),
                                new PointF(32f, 16f),
                                new PointF(44f, 28f)
                            });
                            break;
                        }
                    }
                }
            }
            return bmp;
        }

        private static byte[] EncodeBmpDibFrame(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int andStride = ((w + 31) / 32) * 4;
            int xorSize = w * h * 4;
            int andSize = andStride * h;

            using (MemoryStream ms = new MemoryStream(40 + xorSize + andSize))
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                // BITMAPINFOHEADER (40 bytes)
                bw.Write((uint)40);
                bw.Write((int)w);
                bw.Write((int)(h * 2)); // XOR + AND height
                bw.Write((ushort)1);    // planes
                bw.Write((ushort)32);   // 32-bit BGRA
                bw.Write((uint)0);      // BI_RGB
                bw.Write((uint)(xorSize + andSize));
                bw.Write((int)0);
                bw.Write((int)0);
                bw.Write((uint)0);
                bw.Write((uint)0);

                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    byte[] rowBuf = new byte[w * 4];
                    // Bottom-up rows for DIB
                    for (int y = h - 1; y >= 0; y--)
                    {
                        IntPtr rowPtr = new IntPtr(bd.Scan0.ToInt64() + y * bd.Stride);
                        Marshal.Copy(rowPtr, rowBuf, 0, rowBuf.Length);
                        bw.Write(rowBuf);
                    }

                    // 1-bit AND mask (bottom-up)
                    byte[] andRow = new byte[andStride];
                    for (int y = h - 1; y >= 0; y--)
                    {
                        Array.Clear(andRow, 0, andRow.Length);
                        IntPtr rowPtr = new IntPtr(bd.Scan0.ToInt64() + y * bd.Stride);
                        Marshal.Copy(rowPtr, rowBuf, 0, rowBuf.Length);
                        for (int x = 0; x < w; x++)
                        {
                            byte alpha = rowBuf[x * 4 + 3];
                            if (alpha < 16)
                            {
                                andRow[x >> 3] |= (byte)(0x80 >> (x & 7));
                            }
                        }
                        bw.Write(andRow);
                    }
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }

                return ms.ToArray();
            }
        }

        private static byte[] GetOrBuildMultiSizeIcoBytes(bool activeDownload)
        {
            lock (_cacheLock)
            {
                if (activeDownload && _icoBytesActive != null) return _icoBytesActive;
                if (!activeDownload && _icoBytesNormal != null) return _icoBytesNormal;

                int[] sizes = new int[] { 16, 20, 24, 32, 40, 48, 64, 256 };
                byte[][] payloads = new byte[sizes.Length][];

                Color bg = Color.FromArgb(19, 20, 26);
                Color fg = activeDownload ? Color.FromArgb(52, 199, 89) : Color.FromArgb(124, 114, 246);

                for (int i = 0; i < sizes.Length; i++)
                {
                    int sz = sizes[i];
                    using (Bitmap bmp = RenderLogoBitmap(sz, bg, fg))
                    {
                        if (sz >= 256)
                        {
                            using (MemoryStream pms = new MemoryStream())
                            {
                                bmp.Save(pms, ImageFormat.Png);
                                payloads[i] = pms.ToArray();
                            }
                        }
                        else
                        {
                            payloads[i] = EncodeBmpDibFrame(bmp);
                        }
                    }
                }

                using (MemoryStream ms = new MemoryStream())
                using (BinaryWriter bw = new BinaryWriter(ms))
                {
                    bw.Write((ushort)0);
                    bw.Write((ushort)1);
                    bw.Write((ushort)sizes.Length);

                    int offset = 6 + (16 * sizes.Length);
                    for (int i = 0; i < sizes.Length; i++)
                    {
                        int sz = sizes[i];
                        bw.Write((byte)(sz >= 256 ? 0 : sz));
                        bw.Write((byte)(sz >= 256 ? 0 : sz));
                        bw.Write((byte)0);
                        bw.Write((byte)0);
                        bw.Write((ushort)1);
                        bw.Write((ushort)32);
                        bw.Write((uint)payloads[i].Length);
                        bw.Write((uint)offset);
                        offset += payloads[i].Length;
                    }

                    for (int i = 0; i < sizes.Length; i++)
                    {
                        bw.Write(payloads[i]);
                    }

                    byte[] result = ms.ToArray();
                    if (activeDownload) _icoBytesActive = result;
                    else _icoBytesNormal = result;
                    return result;
                }
            }
        }

        public static Icon CreateSizedAppIcon(int size, bool activeDownload = false)
        {
            byte[] icoData = GetOrBuildMultiSizeIcoBytes(activeDownload);
            using (MemoryStream ms = new MemoryStream(icoData))
            {
                return new Icon(ms, new Size(size, size));
            }
        }

        public static Icon CreateAppIcon(bool activeDownload = false)
        {
            byte[] icoData = GetOrBuildMultiSizeIcoBytes(activeDownload);
            using (MemoryStream ms = new MemoryStream(icoData))
            {
                return new Icon(ms);
            }
        }

        public static void EnsureExtensionIcons(string iconsDir)
        {
            Directory.CreateDirectory(iconsDir);
            int[] sizes = new int[] { 16, 32, 48, 128 };
            foreach (int sz in sizes)
            {
                string path = Path.Combine(iconsDir, "icon" + sz + ".png");
                using (Bitmap bmp = RenderLogoBitmap(sz, Color.FromArgb(19, 20, 26), Color.FromArgb(124, 114, 246)))
                {
                    bmp.Save(path, ImageFormat.Png);
                }
            }
        }

        public static void WriteMultiSizeIco(string icoPath)
        {
            byte[] icoBytes = GetOrBuildMultiSizeIcoBytes(false);
            File.WriteAllBytes(icoPath, icoBytes);
            try
            {
                string dir = Path.GetDirectoryName(icoPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    string v2Path = Path.Combine(dir, ShortcutIconFileName);
                    if (!string.Equals(Path.GetFullPath(icoPath), Path.GetFullPath(v2Path), StringComparison.OrdinalIgnoreCase))
                    {
                        File.WriteAllBytes(v2Path, icoBytes);
                    }
                }
            }
            catch { }
        }
    }
}
