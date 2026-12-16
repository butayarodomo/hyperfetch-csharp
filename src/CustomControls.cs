using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HyperFetch
{
    public class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            this.SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            this.DoubleBuffered = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color bg = this.BackColor;
            if (bg == Color.Transparent || bg.A < 255)
            {
                bg = this.Parent != null ? this.Parent.BackColor : DarkTheme.BgCanvas;
            }
            using (SolidBrush b = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(b, this.ClientRectangle);
            }
            base.OnPaint(e);
        }
    }

    public class BufferedLabel : Label
    {
        public BufferedLabel()
        {
            this.SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            this.DoubleBuffered = true;
            this.AutoSize = false;
        }

        public override string Text
        {
            get { return base.Text; }
            set
            {
                string safe = value ?? "";
                if (base.Text == safe) return;
                base.Text = safe;
                this.Invalidate();
            }
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            // Handled atomically inside OnPaint to prevent erase-background flicker.
        }

        private Color ResolveSolidBackColor()
        {
            Control cur = this;
            while (cur != null)
            {
                RoundedCardPanel rcp = cur as RoundedCardPanel;
                if (rcp != null)
                {
                    return rcp.FillColor;
                }
                if (cur.BackColor != Color.Transparent && cur.BackColor.A == 255)
                {
                    return cur.BackColor;
                }
                cur = cur.Parent;
            }
            return DarkTheme.BgSurface;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color bg = ResolveSolidBackColor();
            using (SolidBrush clear = new SolidBrush(bg))
            {
                g.FillRectangle(clear, this.ClientRectangle);
            }

            string txt = this.Text;
            if (string.IsNullOrEmpty(txt)) return;

            Padding pad = this.Padding;
            Rectangle rect = new Rectangle(
                pad.Left,
                pad.Top,
                Math.Max(0, this.ClientSize.Width - pad.Horizontal),
                Math.Max(0, this.ClientSize.Height - pad.Vertical));

            bool multiLine = txt.IndexOf('\n') >= 0;
            TextFormatFlags flags = TextFormatFlags.NoPrefix | (multiLine ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine);
            if (this.AutoEllipsis) flags |= TextFormatFlags.EndEllipsis;

            switch (this.TextAlign)
            {
                case ContentAlignment.TopLeft:
                    flags |= TextFormatFlags.Top | TextFormatFlags.Left;
                    break;
                case ContentAlignment.TopCenter:
                    flags |= TextFormatFlags.Top | TextFormatFlags.HorizontalCenter;
                    break;
                case ContentAlignment.TopRight:
                    flags |= TextFormatFlags.Top | TextFormatFlags.Right;
                    break;
                case ContentAlignment.MiddleLeft:
                    flags |= TextFormatFlags.VerticalCenter | TextFormatFlags.Left;
                    break;
                case ContentAlignment.MiddleCenter:
                    flags |= TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter;
                    break;
                case ContentAlignment.MiddleRight:
                    flags |= TextFormatFlags.VerticalCenter | TextFormatFlags.Right;
                    break;
                case ContentAlignment.BottomLeft:
                    flags |= TextFormatFlags.Bottom | TextFormatFlags.Left;
                    break;
                case ContentAlignment.BottomCenter:
                    flags |= TextFormatFlags.Bottom | TextFormatFlags.HorizontalCenter;
                    break;
                case ContentAlignment.BottomRight:
                    flags |= TextFormatFlags.Bottom | TextFormatFlags.Right;
                    break;
            }

            TextRenderer.DrawText(g, txt, this.Font, rect, this.ForeColor, bg, flags);
        }
    }

    /// <summary>
    /// Sleek custom dark/light numeric stepper button pair replacing Win32 NumericUpDown's white buttons.
    /// </summary>
    public class NumericStepperButtons : Control
    {
        private readonly NumericUpDown _target;
        private int _hoverZone; // 0 = none, 1 = up, 2 = down
        private bool _pressed;

        public NumericStepperButtons(NumericUpDown target)
        {
            _target = target;
            this.SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            this.DoubleBuffered = true;
            this.Cursor = Cursors.Hand;
            this.TabStop = false;
        }

        protected override void OnPaintBackground(PaintEventArgs pevent) { }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int zone = e.Y < this.Height / 2 ? 1 : 2;
            if (zone != _hoverZone)
            {
                _hoverZone = zone;
                this.Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverZone != 0 || _pressed)
            {
                _hoverZone = 0;
                _pressed = false;
                this.Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _target == null) return;
            _pressed = true;
            if (e.Y < this.Height / 2) _target.UpButton();
            else _target.DownButton();
            this.Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _pressed = false;
            this.Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using (SolidBrush clear = new SolidBrush(DarkTheme.BgCanvas))
            {
                g.FillRectangle(clear, this.ClientRectangle);
            }

            int halfH = this.Height / 2;
            RectangleF upRect = new RectangleF(1f, 1f, this.Width - 2f, halfH - 1.5f);
            RectangleF dnRect = new RectangleF(1f, halfH + 0.5f, this.Width - 2f, this.Height - halfH - 1.5f);

            Color upBg = _hoverZone == 1 ? (_pressed ? DarkTheme.BgSelected : DarkTheme.BgElevated) : DarkTheme.BgHeader;
            Color dnBg = _hoverZone == 2 ? (_pressed ? DarkTheme.BgSelected : DarkTheme.BgElevated) : DarkTheme.BgHeader;

            using (GraphicsPath upPath = DarkTheme.CreateRoundRect(upRect, 3.5f))
            using (SolidBrush ub = new SolidBrush(upBg))
            {
                g.FillPath(ub, upPath);
            }

            using (GraphicsPath dnPath = DarkTheme.CreateRoundRect(dnRect, 3.5f))
            using (SolidBrush db = new SolidBrush(dnBg))
            {
                g.FillPath(db, dnPath);
            }

            float cx = this.Width * 0.5f;
            float ucy = upRect.Y + upRect.Height * 0.5f;
            float dcy = dnRect.Y + dnRect.Height * 0.5f;

            using (Pen pUp = new Pen(_hoverZone == 1 ? DarkTheme.TextPrimary : DarkTheme.TextSecondary, 1.5f))
            using (Pen pDn = new Pen(_hoverZone == 2 ? DarkTheme.TextPrimary : DarkTheme.TextSecondary, 1.5f))
            {
                pUp.StartCap = LineCap.Round;
                pUp.EndCap = LineCap.Round;
                pDn.StartCap = LineCap.Round;
                pDn.EndCap = LineCap.Round;

                g.DrawLine(pUp, cx - 3.2f, ucy + 1.4f, cx, ucy - 1.8f);
                g.DrawLine(pUp, cx, ucy - 1.8f, cx + 3.2f, ucy + 1.4f);

                g.DrawLine(pDn, cx - 3.2f, dcy - 1.4f, cx, dcy + 1.8f);
                g.DrawLine(pDn, cx, dcy + 1.8f, cx + 3.2f, dcy - 1.4f);
            }
        }
    }

    /// <summary>
    /// Shared animation helper for the Verifying phase (matching Rust widgets::verifying_dots / verifying_meter).
    /// </summary>
    public static class VerifyingAnimation
    {
        public const int FrameIntervalMs = 40;
        private static readonly Stopwatch _clock = Stopwatch.StartNew();
        private static readonly List<Control> _subscribers = new List<Control>();
        private static System.Windows.Forms.Timer _sharedTimer;

        public static double ElapsedSeconds
        {
            get { return _clock.Elapsed.TotalSeconds; }
        }

        public static void SetActive(Control ctrl, bool active)
        {
            if (ctrl == null) return;
            if (active && !ctrl.IsDisposed && ctrl.Visible)
            {
                if (!_subscribers.Contains(ctrl))
                    _subscribers.Add(ctrl);
                if (_sharedTimer == null)
                {
                    _sharedTimer = new System.Windows.Forms.Timer();
                    _sharedTimer.Interval = FrameIntervalMs;
                    _sharedTimer.Tick += OnSharedTimerTick;
                }
                if (!_sharedTimer.Enabled)
                    _sharedTimer.Start();
            }
            else
            {
                _subscribers.Remove(ctrl);
                if (_subscribers.Count == 0 && _sharedTimer != null && _sharedTimer.Enabled)
                {
                    _sharedTimer.Stop();
                }
            }
        }

        private static void OnSharedTimerTick(object sender, EventArgs e)
        {
            for (int i = _subscribers.Count - 1; i >= 0; i--)
            {
                Control c = _subscribers[i];
                if (c == null || c.IsDisposed || !c.Visible)
                {
                    _subscribers.RemoveAt(i);
                    continue;
                }
                c.Invalidate();
            }
            if (_subscribers.Count == 0 && _sharedTimer != null && _sharedTimer.Enabled)
            {
                _sharedTimer.Stop();
            }
        }

        public static string GetDots()
        {
            return GetDots(ElapsedSeconds);
        }

        public static string GetDots(double timeSecs)
        {
            double t = timeSecs > 0.0 ? timeSecs : 0.0;
            int step = ((int)(t * 2.5)) % 3;
            if (step == 0) return ".";
            if (step == 1) return "..";
            return "...";
        }

        public static float ComputePhase(double timeSecs)
        {
            double scaled = (timeSecs > 0.0 ? timeSecs : 0.0) * 0.85;
            return (float)(scaled - Math.Floor(scaled));
        }

        public static void PaintShimmerOverlay(Graphics g, RectangleF rect, float radius, double timeSecs)
        {
            if (rect.Width <= 4f || rect.Height <= 2f) return;

            float phase = ComputePhase(timeSecs);
            float bandW = Math.Max(18f, rect.Width * 0.28f);
            float bandX = rect.X - bandW + phase * (rect.Width + bandW);
            RectangleF bandRect = new RectangleF(bandX, rect.Y, bandW, rect.Height);

            float innerW = bandW * 0.45f;
            RectangleF innerRect = new RectangleF(bandX + (bandW - innerW) * 0.5f, rect.Y, innerW, rect.Height);

            using (GraphicsPath bandPath = DarkTheme.CreateRoundRect(bandRect, radius))
            using (SolidBrush bandBrush = new SolidBrush(Color.FromArgb(55, 255, 255, 255)))
            {
                g.FillPath(bandBrush, bandPath);
            }

            using (GraphicsPath innerPath = DarkTheme.CreateRoundRect(innerRect, radius))
            using (SolidBrush innerBrush = new SolidBrush(Color.FromArgb(100, 255, 255, 255)))
            {
                g.FillPath(innerBrush, innerPath);
            }
        }

        public static void PaintVerifyingMeter(Graphics g, RectangleF rect, double timeSecs, Color? borderColor)
        {
            if (rect.Width <= 1f || rect.Height <= 1f) return;

            float radius = rect.Height * 0.5f;
            using (GraphicsPath trackPath = DarkTheme.CreateRoundRect(rect, radius))
            {
                using (LinearGradientBrush grad = DarkTheme.CreateAccentGradientBrush(rect))
                {
                    g.FillPath(grad, trackPath);
                }

                GraphicsState saved = g.Save();
                try
                {
                    g.SetClip(trackPath, CombineMode.Intersect);
                    PaintShimmerOverlay(g, rect, radius, timeSecs);
                }
                finally
                {
                    g.Restore(saved);
                }

                if (borderColor.HasValue)
                {
                    using (Pen borderPen = new Pen(borderColor.Value, 1f))
                    {
                        g.DrawPath(borderPen, trackPath);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Pill progress bar with cyan-to-purple gradient fill and 8-bit anti-aliased caps.
    /// </summary>
    public class MeterRule : Control
    {
        private double _value;
        private bool _isVerifying;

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

        public bool IsVerifying
        {
            get { return _isVerifying; }
            set
            {
                if (_isVerifying == value) return;
                _isVerifying = value;
                UpdateAnimTimer();
                this.Invalidate();
            }
        }

        public MeterRule()
        {
            this.SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                          ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.DoubleBuffered = true;
            this.Height = 14;
            this.BackColor = DarkTheme.BgCanvas;
        }

        private void UpdateAnimTimer()
        {
            VerifyingAnimation.SetActive(this, _isVerifying && this.Visible && !this.IsDisposed);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            UpdateAnimTimer();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                VerifyingAnimation.SetActive(this, false);
            }
            base.Dispose(disposing);
        }

        protected override void OnPaintBackground(PaintEventArgs pevent) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            Color parentBg = this.Parent != null ? this.Parent.BackColor : DarkTheme.BgCanvas;
            using (SolidBrush clear = new SolidBrush(parentBg))
            {
                g.FillRectangle(clear, this.ClientRectangle);
            }

            float h = Math.Max(4f, this.ClientSize.Height - 2f);
            float w = Math.Max(8f, this.ClientSize.Width - 2f);
            float radius = h * 0.5f;
            RectangleF bar = new RectangleF(1f, 1f, w, h);

            if (_isVerifying)
            {
                VerifyingAnimation.PaintVerifyingMeter(g, bar, VerifyingAnimation.ElapsedSeconds, DarkTheme.BorderSubtle);
                return;
            }

            using (GraphicsPath trackPath = DarkTheme.CreateRoundRect(bar, radius))
            using (SolidBrush trackBrush = new SolidBrush(DarkTheme.BgElevated))
            {
                g.FillPath(trackBrush, trackPath);

                float fillW = (float)(w * _value / 100.0);
                if (fillW >= 2f)
                {
                    float clampedW = Math.Max(h, Math.Min(w, fillW));
                    RectangleF fillRect = new RectangleF(bar.X, bar.Y, clampedW, bar.Height);
                    using (GraphicsPath fillPath = DarkTheme.CreateRoundRect(fillRect, radius))
                    {
                        if (_value >= 99.9)
                        {
                            using (SolidBrush doneBrush = new SolidBrush(DarkTheme.AccentSuccess))
                            {
                                g.FillPath(doneBrush, fillPath);
                            }
                        }
                        else
                        {
                            using (LinearGradientBrush grad = DarkTheme.CreateAccentGradientBrush(bar))
                            {
                                g.FillPath(grad, fillPath);
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Part Info segment strip: dark rounded track with emerald green completed/downloaded
    /// blocks and lime-amber active receiving tips.
    /// Uses TextureBrush + FillPath for 100% anti-aliased pill corners (zero SetClip staircase aliasing).
    /// </summary>
    public class SegmentVisualizerPanel : Panel
    {
        private DownloadItem _item;
        private string _lastStatus;
        private long _lastBucket = -1;
        private int _lastSegCount = -1;
        private int _lastActiveCount = -1;

        private Bitmap _cachedStripBmp;
        private int _cachedStripW;
        private int _cachedStripH;
        private bool _cachedStripLight;
        private string _cachedStripStatus;
        private long _cachedStripBucket = -1;
        private int _cachedStripSegCount = -1;
        private int _cachedStripActiveCount = -1;
        private DownloadItem _cachedStripItem;

        public SegmentVisualizerPanel()
        {
            this.SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            this.DoubleBuffered = true;
            this.ResizeRedraw = true;
            this.BackColor = DarkTheme.BgSurface;
        }

        private bool IsItemVerifying()
        {
            return _item != null && string.Equals(_item.Status, "Verifying", StringComparison.OrdinalIgnoreCase);
        }

        private void UpdateAnimTimer()
        {
            VerifyingAnimation.SetActive(this, IsItemVerifying() && this.Visible && !this.IsDisposed);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            UpdateAnimTimer();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                VerifyingAnimation.SetActive(this, false);
                if (_cachedStripBmp != null)
                {
                    _cachedStripBmp.Dispose();
                    _cachedStripBmp = null;
                }
            }
            base.Dispose(disposing);
        }

        private static void ExtractState(DownloadItem item, out string status, out long bucket, out int segCount, out int activeCount)
        {
            if (item == null)
            {
                status = null;
                bucket = -1;
                segCount = -1;
                activeCount = -1;
                return;
            }
            status = item.Status ?? "";
            bucket = item.TotalBytes > 0 ? (item.DownloadedBytes * 1000L / item.TotalBytes) : item.DownloadedBytes;
            List<SegmentState> snap = DarkTheme.SnapshotSegments(item);
            segCount = snap.Count;
            activeCount = 0;
            for (int i = 0; i < snap.Count; i++)
            {
                string st = snap[i].Status;
                if (st == "Receiving" || st == "Connecting") activeCount++;
            }
        }

        public void SetItem(DownloadItem item)
        {
            string status;
            long bucket;
            int segCount;
            int activeCount;
            ExtractState(item, out status, out bucket, out segCount, out activeCount);

            bool sameRef = object.ReferenceEquals(_item, item);
            _item = item;
            UpdateAnimTimer();
            if (sameRef &&
                status == _lastStatus &&
                bucket == _lastBucket &&
                segCount == _lastSegCount &&
                activeCount == _lastActiveCount)
            {
                return;
            }
            _lastStatus = status;
            _lastBucket = bucket;
            _lastSegCount = segCount;
            _lastActiveCount = activeCount;
            this.Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        private Bitmap EnsureStripBitmap(int bw, int bh)
        {
            string curStatus;
            long curBucket;
            int curSegCount;
            int curActiveCount;
            ExtractState(_item, out curStatus, out curBucket, out curSegCount, out curActiveCount);
            bool light = DarkTheme.IsLightMode;
            bool isVerifying = IsItemVerifying();

            if (!isVerifying &&
                _cachedStripBmp != null &&
                _cachedStripW == bw &&
                _cachedStripH == bh &&
                _cachedStripLight == light &&
                object.ReferenceEquals(_cachedStripItem, _item) &&
                _cachedStripStatus == curStatus &&
                _cachedStripBucket == curBucket &&
                _cachedStripSegCount == curSegCount &&
                _cachedStripActiveCount == curActiveCount)
            {
                return _cachedStripBmp;
            }

            if (_cachedStripBmp != null && (_cachedStripW != bw || _cachedStripH != bh))
            {
                _cachedStripBmp.Dispose();
                _cachedStripBmp = null;
            }
            if (_cachedStripBmp == null)
            {
                _cachedStripBmp = new Bitmap(bw, bh);
            }

            if (isVerifying)
            {
                using (Graphics sg = Graphics.FromImage(_cachedStripBmp))
                {
                    sg.SmoothingMode = SmoothingMode.HighQuality;
                    sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    RectangleF fullRect = new RectangleF(0f, 0f, bw, bh);
                    using (LinearGradientBrush grad = DarkTheme.CreateAccentGradientBrush(fullRect))
                    {
                        sg.FillRectangle(grad, fullRect);
                    }
                    VerifyingAnimation.PaintShimmerOverlay(sg, fullRect, bh * 0.5f, VerifyingAnimation.ElapsedSeconds);

                    List<SegmentState> snapshot = DarkTheme.SnapshotSegments(_item);
                    int parts = Math.Max(snapshot.Count, Math.Max(1, _item.MaxConnections));
                    using (Pen splitPen = new Pen(DarkTheme.BgCanvas, 1f))
                    {
                        for (int i = 1; i < parts; i++)
                        {
                            float x = bw * ((float)i / (float)parts);
                            sg.DrawLine(splitPen, x, 1f, x, Math.Max(1f, bh - 1f));
                        }
                    }
                }

                _cachedStripW = bw;
                _cachedStripH = bh;
                _cachedStripLight = light;
                _cachedStripItem = _item;
                _cachedStripStatus = null;
                return _cachedStripBmp;
            }

            using (Graphics sg = Graphics.FromImage(_cachedStripBmp))
            {
                sg.Clear(DarkTheme.BgElevated);
                Color completedSeg = Color.FromArgb(40, 198, 74);
                Color receivingSeg = DarkTheme.AccentCyan;
                Color activeTipSeg = Color.FromArgb(245, 183, 49);

                List<SegmentState> snapshot = DarkTheme.SnapshotSegments(_item);
                if (_item != null && _item.TotalBytes > 0 && snapshot.Count > 0)
                {
                    long total = _item.TotalBytes;
                    using (SolidBrush completedBrush = new SolidBrush(completedSeg))
                    using (SolidBrush receivingBrush = new SolidBrush(receivingSeg))
                    using (SolidBrush activeTipBrush = new SolidBrush(activeTipSeg))
                    using (Pen splitPen = new Pen(DarkTheme.BgCanvas, 1.5f))
                    {
                        for (int i = 0; i < snapshot.Count; i++)
                        {
                            SegmentState seg = snapshot[i];
                            float xStart = (float)((double)seg.StartByte / total * bw);
                            float xCur = (float)((double)Math.Min(seg.CurrentByte, seg.EndByte + 1) / total * bw);
                            float w = Math.Max(0f, xCur - xStart);
                            if (w >= 0.5f)
                            {
                                bool segDone = seg.Status == SegmentStatus.Completed || seg.CurrentByte > seg.EndByte;
                                SolidBrush bodyBrush = segDone ? completedBrush : receivingBrush;
                                sg.FillRectangle(bodyBrush, xStart, 0f, w, bh);
                                if (!segDone && seg.Status == SegmentStatus.Receiving)
                                {
                                    float tipW = Math.Min(5f, w);
                                    sg.FillRectangle(activeTipBrush, Math.Max(xStart, xCur - tipW), 0f, tipW, bh);
                                }
                            }
                            if (seg.StartByte > 0)
                            {
                                sg.DrawLine(splitPen, xStart, 0f, xStart, bh);
                            }
                        }
                    }
                }
                else if (_item != null && _item.Status == DownloadStatus.Completed)
                {
                    using (SolidBrush fillBrush = new SolidBrush(completedSeg))
                    {
                        sg.FillRectangle(fillBrush, 0, 0, bw, bh);
                    }
                }
            }

            _cachedStripW = bw;
            _cachedStripH = bh;
            _cachedStripLight = light;
            _cachedStripItem = _item;
            _cachedStripStatus = curStatus;
            _cachedStripBucket = curBucket;
            _cachedStripSegCount = curSegCount;
            _cachedStripActiveCount = curActiveCount;
            return _cachedStripBmp;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            UpdateAnimTimer();
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            Color parentBg = this.Parent != null ? this.Parent.BackColor : DarkTheme.BgSurface;
            using (SolidBrush clear = new SolidBrush(parentBg))
            {
                g.FillRectangle(clear, this.ClientRectangle);
            }

            int bw = Math.Max(8, this.Width);
            int bh = Math.Max(6, this.Height);
            RectangleF outer = new RectangleF(1f, 1f, Math.Max(6f, bw - 2f), Math.Max(4f, bh - 2f));
            float radius = outer.Height * 0.5f;

            Bitmap stripBmp = EnsureStripBitmap(bw, bh);
            using (GraphicsPath trackPath = DarkTheme.CreateRoundRect(outer, radius))
            using (TextureBrush texBrush = new TextureBrush(stripBmp, WrapMode.Clamp))
            using (Pen borderPen = new Pen(DarkTheme.BorderSubtle, 1f))
            {
                g.FillPath(texBrush, trackPath);
                g.DrawPath(borderPen, trackPath);
            }
        }
    }

    public class LVSubItem
    {
        private string _text = "";
        internal BufferedListView Owner;

        public string Text
        {
            get { return _text; }
            set
            {
                string safe = value ?? "";
                if (_text == safe) return;
                _text = safe;
                if (Owner != null) Owner.RequestRepaint();
            }
        }

        public LVSubItem() { }
        public LVSubItem(string text) { _text = text ?? ""; }
    }

    public class LVItem
    {
        private bool _selected;
        internal BufferedListView Owner;
        public object Tag { get; set; }
        public List<LVSubItem> SubItems { get; private set; }

        public bool Selected
        {
            get { return _selected; }
            set
            {
                if (_selected == value) return;
                _selected = value;
                if (Owner != null) Owner.OnItemSelectionChanged(this, value);
            }
        }

        public LVItem(string text)
        {
            SubItems = new List<LVSubItem>();
            SubItems.Add(new LVSubItem(text));
        }

        internal void AttachOwner(BufferedListView owner)
        {
            Owner = owner;
            foreach (LVSubItem sub in SubItems) sub.Owner = owner;
        }
    }

    public static class LVSubItemHelper
    {
        public static void AddSubItem(LVItem item, string text)
        {
            LVSubItem sub = new LVSubItem(text);
            sub.Owner = item.Owner;
            item.SubItems.Add(sub);
        }
    }

    public class LVColumn
    {
        public string Text { get; set; }
        public int BaseWidth { get; set; }
        public int RenderWidth { get; set; }

        public LVColumn(string text, int width)
        {
            Text = text ?? "";
            BaseWidth = width;
            RenderWidth = width;
        }
    }

    public class LVColumnCollection
    {
        private readonly BufferedListView _owner;
        private readonly List<LVColumn> _cols = new List<LVColumn>();

        public LVColumnCollection(BufferedListView owner) { _owner = owner; }
        public int Count { get { return _cols.Count; } }
        public LVColumn this[int index] { get { return _cols[index]; } }

        public void Add(string text, int width)
        {
            _cols.Add(new LVColumn(text, width));
            _owner.RecalculateColumnWidths();
            _owner.RequestRepaint();
        }
    }

    public class LVItemCollection
    {
        private readonly BufferedListView _owner;
        private readonly List<LVItem> _items = new List<LVItem>();

        public LVItemCollection(BufferedListView owner) { _owner = owner; }
        public int Count { get { return _items.Count; } }
        public LVItem this[int index] { get { return _items[index]; } }

        public void Add(LVItem item)
        {
            item.AttachOwner(_owner);
            _items.Add(item);
            _owner.ClampScroll();
            _owner.RequestRepaint();
        }

        public void RemoveAt(int index)
        {
            if (index < 0 || index >= _items.Count) return;
            _items[index].AttachOwner(null);
            _items.RemoveAt(index);
            _owner.ClampScroll();
            _owner.RequestRepaint();
        }

        public void Clear()
        {
            foreach (LVItem it in _items) it.AttachOwner(null);
            _items.Clear();
            _owner.ClampScroll();
            _owner.RequestRepaint();
        }
    }

    public class BufferedListView : Control
    {
        public const int HeaderHeightPx = 36;
        public const int RowHeightPx = 44;
        private const int ScrollbarGutterPx = 12;

        private int HeaderHeight { get { return ProgressColumnIndex == -1 ? 32 : HeaderHeightPx; } }
        private int RowHeight { get { return ProgressColumnIndex == -1 ? 30 : RowHeightPx; } }

        private int _updateDepth;
        private bool _pendingRepaint;
        private int _hoveredRow = -1;
        private int _scrollOffset;
        private bool _draggingScrollbar;
        private int _dragStartY;
        private int _dragStartOffset;
        private int _lastClickRow = -1;
        private long _lastClickTickMs = -10000;
        private readonly Stopwatch _clickClock = Stopwatch.StartNew();
        private readonly ToolTip _tip = new ToolTip();
        private int _selectionAnchor = -1;
        private string _tipText = "";
        private int _tipMeasRow = -1;
        private int _tipMeasCol = -1;
        private int _tipMeasWidth = -1;
        private string _tipMeasText = "";
        private string _tipMeasResult = "";

        public LVColumnCollection Columns { get; private set; }
        public LVItemCollection Items { get; private set; }
        public int ProgressColumnIndex { get; set; }
        public string EmptyStateText { get; set; }
        public bool MultiSelect { get; set; }
        public int SortColumn { get; set; }
        public bool SortAscending { get; set; }

        public event EventHandler<int> ColumnHeaderClicked;

        public int ScrollOffset
        {
            get { return _scrollOffset; }
            set
            {
                _scrollOffset = value;
                ClampScroll();
                this.Invalidate();
            }
        }

        public event EventHandler SelectedIndexChanged;
        public event EventHandler RowActivated;

        public List<LVItem> SelectedItems
        {
            get
            {
                List<LVItem> sel = new List<LVItem>();
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].Selected) sel.Add(Items[i]);
                }
                return sel;
            }
        }

        public BufferedListView()
        {
            this.SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable |
                ControlStyles.StandardClick |
                ControlStyles.StandardDoubleClick,
                true);
            this.DoubleBuffered = true;
            this.TabStop = true;
            this.ProgressColumnIndex = -1;
            this.SortColumn = -1;
            this.SortAscending = true;
            this.Columns = new LVColumnCollection(this);
            this.Items = new LVItemCollection(this);
            this.BackColor = DarkTheme.BgCanvas;
            this.ForeColor = DarkTheme.TextPrimary;
            this.Font = DarkTheme.PaintFontRow;
            _tip.InitialDelay = 600;
            _tip.ReshowDelay = 200;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                VerifyingAnimation.SetActive(this, false);
                _tip.Dispose();
            }
            base.Dispose(disposing);
        }

        private static bool IsRowVerifying(LVItem item)
        {
            if (item == null) return false;
            DownloadItem d = item.Tag as DownloadItem;
            if (d != null) return string.Equals(d.Status, "Verifying", StringComparison.OrdinalIgnoreCase);
            return item.SubItems.Count > 2 &&
                (item.SubItems[2].Text ?? "").Trim().StartsWith("Verifying", StringComparison.OrdinalIgnoreCase);
        }

        private bool HasVerifyingRow()
        {
            if (ProgressColumnIndex < 0) return false;
            for (int i = 0; i < Items.Count; i++)
            {
                if (IsRowVerifying(Items[i])) return true;
            }
            return false;
        }

        private void SyncVerifyingTimer(bool anyVerifying)
        {
            VerifyingAnimation.SetActive(this, anyVerifying && this.Visible && !this.IsDisposed);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            SyncVerifyingTimer(this.Visible && HasVerifyingRow());
        }

        public void BeginUpdate()
        {
            _updateDepth++;
        }

        public void EndUpdate()
        {
            if (_updateDepth > 0) _updateDepth--;
            if (_updateDepth == 0 && _pendingRepaint)
            {
                _pendingRepaint = false;
                this.Invalidate();
            }
        }

        internal void RequestRepaint()
        {
            if (_updateDepth > 0)
            {
                _pendingRepaint = true;
                return;
            }
            this.Invalidate();
        }

        internal void OnItemSelectionChanged(LVItem changed, bool isSelected)
        {
            if (isSelected && !MultiSelect)
            {
                for (int i = 0; i < Items.Count; i++)
                {
                    if (!object.ReferenceEquals(Items[i], changed) && Items[i].Selected)
                        Items[i].Selected = false;
                }
            }
            RequestRepaint();
        }

        internal void RecalculateColumnWidths()
        {
            if (Columns.Count == 0) return;
            int stretchIdx = ProgressColumnIndex == -1 ? (Columns.Count > 1 ? 1 : 0) : 0;
            int minStretch = ProgressColumnIndex == -1 ? 96 : 130;
            int fixedSum = 0;
            for (int i = 0; i < Columns.Count; i++)
            {
                Columns[i].RenderWidth = Columns[i].BaseWidth;
                if (i != stretchIdx) fixedSum += Columns[i].BaseWidth;
            }
            if (this.ClientSize.Width <= 40) return;
            int totalAvail = this.ClientSize.Width - (NeedsScrollbar() ? ScrollbarGutterPx : 4);
            int stretchAvail = totalAvail - fixedSum;
            if (stretchAvail >= minStretch)
            {
                Columns[stretchIdx].RenderWidth = stretchAvail;
            }
            else if (totalAvail > 200 && fixedSum + minStretch > totalAvail)
            {
                Columns[stretchIdx].RenderWidth = minStretch;
                double scale = (double)(totalAvail - minStretch) / Math.Max(1, fixedSum);
                for (int i = 0; i < Columns.Count; i++)
                {
                    if (i != stretchIdx)
                    {
                        Columns[i].RenderWidth = Math.Max(42, (int)Math.Round(Columns[i].BaseWidth * scale));
                    }
                }
            }
        }

        private bool NeedsScrollbar()
        {
            int viewH = Math.Max(0, this.ClientSize.Height - HeaderHeight);
            return Items.Count * RowHeight > viewH;
        }

        internal void ClampScroll()
        {
            int viewH = Math.Max(0, this.ClientSize.Height - HeaderHeight);
            int visibleRows = Math.Max(1, viewH / RowHeight);
            int maxTopRow = Math.Max(0, Items.Count - visibleRows);
            int maxScroll = maxTopRow * RowHeight;
            if (_scrollOffset < 0) _scrollOffset = 0;
            if (_scrollOffset > maxScroll) _scrollOffset = maxScroll;
            int snappedRow = (_scrollOffset + (RowHeight / 2)) / RowHeight;
            if (snappedRow < 0) snappedRow = 0;
            if (snappedRow > maxTopRow) snappedRow = maxTopRow;
            _scrollOffset = snappedRow * RowHeight;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RecalculateColumnWidths();
            ClampScroll();
        }

        private int HitTestRow(Point pt)
        {
            if (pt.Y < HeaderHeight) return -1;
            if (NeedsScrollbar() && pt.X >= this.ClientSize.Width - ScrollbarGutterPx) return -1;
            int idx = (pt.Y - HeaderHeight + _scrollOffset) / RowHeight;
            return (idx >= 0 && idx < Items.Count) ? idx : -1;
        }

        private int HitTestColumn(int x)
        {
            int cx = 0;
            for (int c = 0; c < Columns.Count; c++)
            {
                cx += Columns[c].RenderWidth;
                if (x < cx) return c;
            }
            return -1;
        }

        private void SelectRowByIndex(int rowIdx, bool raiseEvent)
        {
            bool changed = false;
            for (int i = 0; i < Items.Count; i++)
            {
                bool want = (i == rowIdx);
                if (Items[i].Selected != want)
                {
                    Items[i].Selected = want;
                    changed = true;
                }
            }
            _selectionAnchor = rowIdx;
            if (!changed) return;
            this.Invalidate();
            if (raiseEvent && SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
        }

        public void SelectAll()
        {
            if (!MultiSelect || Items.Count == 0) return;
            bool changed = false;
            for (int i = 0; i < Items.Count; i++)
            {
                if (!Items[i].Selected)
                {
                    Items[i].Selected = true;
                    changed = true;
                }
            }
            if (!changed) return;
            this.Invalidate();
            if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
        }

        public void ClearSelection()
        {
            bool changed = false;
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].Selected)
                {
                    Items[i].Selected = false;
                    changed = true;
                }
            }
            if (!changed) return;
            this.Invalidate();
            if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
        }

        private void ToggleRowSelection(int rowIdx)
        {
            if (rowIdx < 0 || rowIdx >= Items.Count) return;
            Items[rowIdx].Selected = !Items[rowIdx].Selected;
            _selectionAnchor = rowIdx;
            this.Invalidate();
            if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
        }

        private void SelectRangeTo(int rowIdx)
        {
            if (rowIdx < 0 || rowIdx >= Items.Count) return;
            int anchor = _selectionAnchor >= 0 && _selectionAnchor < Items.Count ? _selectionAnchor : 0;
            int lo = Math.Min(anchor, rowIdx);
            int hi = Math.Max(anchor, rowIdx);
            bool changed = false;
            for (int i = 0; i < Items.Count; i++)
            {
                bool want = (i >= lo && i <= hi);
                if (Items[i].Selected != want)
                {
                    Items[i].Selected = want;
                    changed = true;
                }
            }
            if (!changed) return;
            this.Invalidate();
            if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
        }

        private int GetMaxScrollOffset()
        {
            int viewH = Math.Max(0, this.ClientSize.Height - HeaderHeight);
            int visibleRows = Math.Max(1, viewH / RowHeight);
            int maxTopRow = Math.Max(0, Items.Count - visibleRows);
            return maxTopRow * RowHeight;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_draggingScrollbar && NeedsScrollbar())
            {
                int viewH = Math.Max(1, this.ClientSize.Height - HeaderHeight);
                int contentH = Math.Max(1, Items.Count * RowHeight);
                int thumbH = Math.Max(24, (int)((double)viewH * viewH / contentH));
                int trackRange = Math.Max(1, viewH - thumbH);
                int maxScroll = Math.Max(1, GetMaxScrollOffset());
                int dy = e.Y - _dragStartY;
                _scrollOffset = _dragStartOffset + (int)Math.Round((double)dy / trackRange * maxScroll);
                ClampScroll();
                this.Invalidate();
                return;
            }

            int row = HitTestRow(e.Location);
            if (row != _hoveredRow)
            {
                _hoveredRow = row;
                this.Cursor = row >= 0 ? Cursors.Hand : Cursors.Default;
                this.Invalidate();
            }

            string tipWanted = "";
            if (row >= 0)
            {
                int col = HitTestColumn(e.X);
                if (col >= 0 && col != ProgressColumnIndex && col < Items[row].SubItems.Count)
                {
                    string t = Items[row].SubItems[col].Text;
                    int avail = Columns[col].RenderWidth - (col == 0 && ProgressColumnIndex >= 0 ? 68 : 16);
                    if (_tipMeasRow == row && _tipMeasCol == col && _tipMeasWidth == avail && _tipMeasText == t)
                    {
                        tipWanted = _tipMeasResult;
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(t) && TextRenderer.MeasureText(t, this.Font).Width > avail)
                            tipWanted = t;
                        _tipMeasRow = row;
                        _tipMeasCol = col;
                        _tipMeasWidth = avail;
                        _tipMeasText = t;
                        _tipMeasResult = tipWanted;
                    }
                }
            }
            if (tipWanted != _tipText)
            {
                _tipText = tipWanted;
                if (tipWanted.Length == 0)
                {
                    _tip.Hide(this);
                    _tip.SetToolTip(this, null);
                }
                else
                {
                    _tip.SetToolTip(this, tipWanted);
                }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoveredRow != -1)
            {
                _hoveredRow = -1;
                this.Cursor = Cursors.Default;
                this.Invalidate();
            }
            if (_tipText.Length > 0)
            {
                _tipText = "";
                _tip.SetToolTip(this, null);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!this.Focused) this.Focus();

            if (e.Button == MouseButtons.Left && NeedsScrollbar() && e.X >= this.ClientSize.Width - ScrollbarGutterPx && e.Y >= HeaderHeight)
            {
                int viewH = Math.Max(1, this.ClientSize.Height - HeaderHeight);
                int contentH = Math.Max(1, Items.Count * RowHeight);
                int thumbH = Math.Max(24, (int)((double)viewH * viewH / contentH));
                int maxScroll = Math.Max(1, GetMaxScrollOffset());
                int thumbY = HeaderHeight + (int)((double)_scrollOffset / maxScroll * (viewH - thumbH));

                if (e.Y < thumbY || e.Y > thumbY + thumbH)
                {
                    int trackRange = Math.Max(1, viewH - thumbH);
                    double ratio = (double)(e.Y - HeaderHeight - thumbH / 2) / trackRange;
                    _scrollOffset = (int)Math.Round(ratio * maxScroll);
                    ClampScroll();
                }

                _draggingScrollbar = true;
                _dragStartY = e.Y;
                _dragStartOffset = _scrollOffset;
                this.Invalidate();
                return;
            }

            if (e.Button == MouseButtons.Left && e.Y < HeaderHeight)
            {
                if (ProgressColumnIndex >= 0 && MultiSelect && e.X >= 10 && e.X <= 32)
                {
                    if (SelectedItems.Count == Items.Count && Items.Count > 0) ClearSelection();
                    else SelectAll();
                    return;
                }
                int hCol = HitTestColumn(e.X);
                if (hCol >= 0 && ColumnHeaderClicked != null)
                {
                    ColumnHeaderClicked(this, hCol);
                }
                return;
            }

            int row = HitTestRow(e.Location);
            if (row < 0) return;

            if (MultiSelect && e.Button == MouseButtons.Right && Items[row].Selected)
            {
                return;
            }

            if (MultiSelect && e.Button == MouseButtons.Left)
            {
                Keys mods = Control.ModifierKeys;
                if ((mods & Keys.Shift) == Keys.Shift)
                {
                    SelectRangeTo(row);
                    return;
                }
                if ((mods & Keys.Control) == Keys.Control || (ProgressColumnIndex >= 0 && e.X >= 10 && e.X <= 32))
                {
                    ToggleRowSelection(row);
                    return;
                }
            }

            SelectRowByIndex(row, true);
            if (e.Button != MouseButtons.Left) return;

            long nowMs = _clickClock.ElapsedMilliseconds;
            bool isDouble = e.Clicks >= 2 ||
                (_lastClickRow == row && (nowMs - _lastClickTickMs) <= SystemInformation.DoubleClickTime);
            if (isDouble)
            {
                _lastClickRow = -1;
                _lastClickTickMs = -10000;
                if (RowActivated != null) RowActivated(this, EventArgs.Empty);
            }
            else
            {
                _lastClickRow = row;
                _lastClickTickMs = nowMs;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_draggingScrollbar)
            {
                _draggingScrollbar = false;
                this.Invalidate();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!NeedsScrollbar()) return;
            int notches = e.Delta / 120;
            if (notches == 0) notches = e.Delta > 0 ? 1 : (e.Delta < 0 ? -1 : 0);
            _scrollOffset -= notches * RowHeight;
            ClampScroll();
            this.Invalidate();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            this.Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            this.Invalidate();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Enter ||
                keyData == Keys.Home || keyData == Keys.End || keyData == Keys.PageUp || keyData == Keys.PageDown)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Items.Count == 0) return;

            if (MultiSelect && e.Control && e.KeyCode == Keys.A)
            {
                SelectAll();
                e.Handled = true;
                return;
            }

            int cur = -1;
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].Selected) { cur = i; break; }
            }

            int pageRows = Math.Max(1, (this.ClientSize.Height - HeaderHeight) / RowHeight);
            int target = -2;
            if (e.KeyCode == Keys.Down) target = Math.Min(Items.Count - 1, cur + 1);
            else if (e.KeyCode == Keys.Up) target = Math.Max(0, cur <= 0 ? 0 : cur - 1);
            else if (e.KeyCode == Keys.PageDown) target = Math.Min(Items.Count - 1, Math.Max(0, cur) + pageRows);
            else if (e.KeyCode == Keys.PageUp) target = Math.Max(0, (cur < 0 ? 0 : cur) - pageRows);
            else if (e.KeyCode == Keys.Home) target = 0;
            else if (e.KeyCode == Keys.End) target = Items.Count - 1;
            else if (e.KeyCode == Keys.Enter && cur >= 0)
            {
                if (RowActivated != null) RowActivated(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }

            if (target >= 0)
            {
                SelectRowByIndex(target, true);
                EnsureVisible(target);
                e.Handled = true;
            }
        }

        private void EnsureVisible(int rowIdx)
        {
            int top = rowIdx * RowHeight;
            int bottom = top + RowHeight;
            int viewH = Math.Max(RowHeight, this.ClientSize.Height - HeaderHeight);
            if (top < _scrollOffset) _scrollOffset = top;
            else if (bottom > _scrollOffset + viewH) _scrollOffset = bottom - viewH;
            ClampScroll();
            this.Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            bool isMainTable = ProgressColumnIndex >= 0;
            double timeSecs = VerifyingAnimation.ElapsedSeconds;
            bool anyVerifying = false;
            Color bgCol = isMainTable ? DarkTheme.BgCanvas : DarkTheme.BgSurface;
            using (SolidBrush bg = new SolidBrush(bgCol))
            {
                g.FillRectangle(bg, this.ClientRectangle);
            }

            RecalculateColumnWidths();

            bool hasScroll = NeedsScrollbar();
            int availW = Math.Max(40, this.ClientSize.Width - (hasScroll ? ScrollbarGutterPx : 2));
            int colWidthSum = 0;
            for (int c = 0; c < Columns.Count; c++) colWidthSum += Columns[c].RenderWidth;
            int totalRowWidth = Math.Min(Math.Max(colWidthSum, 20), availW);

            // 1. Paint table body rows first inside a strict body clip rectangle.
            //    Every TextRenderer.DrawText call includes PreserveGraphicsClipping + SingleLine
            //    and each cell sets its own intersected clip rectangle so text can never overlap
            //    adjacent columns or bleed into the header when scrolling.
            if (Items.Count == 0)
            {
                if (!string.IsNullOrEmpty(EmptyStateText))
                {
                    Rectangle emptyRect = new Rectangle(20, HeaderHeight + 12, Math.Max(100, this.ClientSize.Width - 40), Math.Max(48, this.ClientSize.Height - HeaderHeight - 24));
                    TextRenderer.DrawText(g, EmptyStateText, this.Font, emptyRect, DarkTheme.TextMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                }
            }
            else
            {
                using (Region prevClip = g.Clip)
                {
                    Rectangle bodyClip = new Rectangle(0, HeaderHeight, availW, Math.Max(0, this.ClientSize.Height - HeaderHeight));
                    g.SetClip(bodyClip);

                    int statusCol = ProgressColumnIndex == -1 ? 1 : 2;

                    for (int r = 0; r < Items.Count; r++)
                    {
                        int rowY = HeaderHeight + (r * RowHeight) - _scrollOffset;
                        if (rowY + RowHeight <= HeaderHeight || rowY >= this.ClientSize.Height) continue;

                        LVItem item = Items[r];
                        if (isMainTable && IsRowVerifying(item)) anyVerifying = true;
                        bool isSel = item.Selected;
                        bool isHov = !isSel && (r == _hoveredRow);

                        g.SetClip(bodyClip);
                        RectangleF rowPill = new RectangleF(1f, rowY + 2f, Math.Max(12f, totalRowWidth - 2f), RowHeight - 4f);
                        if (isSel)
                        {
                            using (GraphicsPath selPath = DarkTheme.CreateRoundRect(rowPill, 9f))
                            using (LinearGradientBrush selBrush = new LinearGradientBrush(
                                new PointF(rowPill.Left, rowPill.Top),
                                new PointF(rowPill.Right, rowPill.Top),
                                DarkTheme.BgSelected,
                                DarkTheme.Brighten(DarkTheme.BgSelected, 0.05f)))
                            using (Pen selBorder = new Pen(DarkTheme.BorderStrong, 1f))
                            {
                                g.FillPath(selBrush, selPath);
                                g.DrawPath(selBorder, selPath);
                            }
                        }
                        else if (isHov)
                        {
                            using (GraphicsPath hovPath = DarkTheme.CreateRoundRect(rowPill, 9f))
                            using (SolidBrush hovBrush = new SolidBrush(DarkTheme.HoverWash))
                            {
                                g.FillPath(hovBrush, hovPath);
                            }
                        }

                        int cx = 0;
                        for (int c = 0; c < Columns.Count; c++)
                        {
                            int cw = Columns[c].RenderWidth;
                            string cellText = c < item.SubItems.Count ? item.SubItems[c].Text : "";
                            Rectangle cell = new Rectangle(cx, rowY, cw, RowHeight);
                            Rectangle cellClip = Rectangle.Intersect(bodyClip, cell);
                            if (cellClip.Width <= 0 || cellClip.Height <= 0)
                            {
                                cx += cw;
                                continue;
                            }
                            g.SetClip(cellClip);

                            if (c == 0 && isMainTable)
                            {
                                PaintFileNameCell(g, cell, item, cellText, isSel);
                            }
                            else if (c == ProgressColumnIndex)
                            {
                                PaintProgressCell(g, cell, item, cellText, timeSecs);
                            }
                            else if (c == statusCol)
                            {
                                PaintStatusCell(g, cell, item, cellText, timeSecs);
                            }
                            else
                            {
                                Color fg = c == 0
                                    ? DarkTheme.TextPrimary
                                    : (isMainTable && c == 4 && !string.IsNullOrEmpty(cellText) && cellText != "-"
                                        ? DarkTheme.TextAccentCyan
                                        : (isMainTable && c == 5 && (IsRowVerifying(item) || string.Equals(cellText, "Checking...", StringComparison.OrdinalIgnoreCase))
                                            ? DarkTheme.TextAccentPurple
                                            : ((c == 7 || cellText == "-") ? DarkTheme.TextMuted : DarkTheme.TextSecondary)));
                                Font cellFont = c == 0 ? DarkTheme.PaintFontRow : DarkTheme.PaintFontMetric;
                                Rectangle textBounds = new Rectangle(cell.X + 10, cell.Y, Math.Max(0, cell.Width - 14), cell.Height);
                                TextRenderer.DrawText(g, cellText, cellFont, textBounds, fg,
                                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
                            }
                            cx += cw;
                        }
                    }

                    g.Clip = prevClip;
                }
            }

            // 2. Clear header strip and paint rounded pill header bar ON TOP of rows
            //    so partially scrolled rows can never bleed into the column headers.
            using (SolidBrush hdrMask = new SolidBrush(bgCol))
            {
                g.FillRectangle(hdrMask, 0, 0, this.ClientSize.Width, HeaderHeight);
            }

            RectangleF hdrBar = new RectangleF(1f, 1f, availW - 2f, HeaderHeight - 4f);
            using (GraphicsPath hdrPath = DarkTheme.CreateRoundRect(hdrBar, 8f))
            using (SolidBrush hdrFill = new SolidBrush(DarkTheme.BgHeader))
            using (Pen hdrBorder = new Pen(DarkTheme.BorderSubtle, 1f))
            {
                g.FillPath(hdrFill, hdrPath);
                g.DrawPath(hdrBorder, hdrPath);
            }

            if (isMainTable)
            {
                RectangleF chkHdr = new RectangleF(14f, (HeaderHeight - 4f) * 0.5f - 6.5f, 13f, 13f);
                int selCount = 0;
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].Selected) selCount++;
                }
                bool allSelected = Items.Count > 0 && selCount == Items.Count;
                bool someSelected = selCount > 0 && !allSelected;
                using (GraphicsPath cp = DarkTheme.CreateRoundRect(chkHdr, 3f))
                {
                    if (allSelected || someSelected)
                    {
                        using (SolidBrush b = new SolidBrush(DarkTheme.AccentPrimary))
                        {
                            g.FillPath(b, cp);
                        }
                        using (Pen markPen = new Pen(Color.White, 1.6f))
                        {
                            markPen.StartCap = LineCap.Round;
                            markPen.EndCap = LineCap.Round;
                            if (allSelected)
                            {
                                g.DrawLine(markPen, chkHdr.X + 3.0f, chkHdr.Y + 6.8f, chkHdr.X + 5.6f, chkHdr.Y + 9.4f);
                                g.DrawLine(markPen, chkHdr.X + 5.6f, chkHdr.Y + 9.4f, chkHdr.X + 10.0f, chkHdr.Y + 4.0f);
                            }
                            else
                            {
                                g.DrawLine(markPen, chkHdr.X + 3.2f, chkHdr.Y + 6.5f, chkHdr.Right - 3.2f, chkHdr.Y + 6.5f);
                            }
                        }
                    }
                    else
                    {
                        using (Pen cpPen = new Pen(DarkTheme.TextMuted, 1.2f))
                        {
                            g.DrawPath(cpPen, cp);
                        }
                    }
                }
            }

            int colX = 0;
            using (Pen sepPen = new Pen(DarkTheme.BorderSubtle, 1f))
            {
                for (int c = 0; c < Columns.Count; c++)
                {
                    int cw = Columns[c].RenderWidth;
                    int leftPad = (c == 0 && isMainTable) ? 38 : 10;
                    bool activeSort = isMainTable && (SortColumn == c);

                    if (c > 0)
                    {
                        g.DrawLine(sepPen, colX, 9, colX, HeaderHeight - 12);
                    }

                    // Draw dual sort arrows on wide columns, or a compact active sort arrow on narrow columns
                    if (isMainTable && cw >= 96)
                    {
                        float ax = colX + leftPad;
                        float ay = (HeaderHeight - 3f) * 0.5f;
                        Color upCol = activeSort && SortAscending ? DarkTheme.TextAccentCyan : DarkTheme.TextMuted;
                        Color dnCol = activeSort && !SortAscending ? DarkTheme.TextAccentCyan : DarkTheme.TextMuted;
                        using (Pen upPen = new Pen(upCol, activeSort && SortAscending ? 1.6f : 1.2f))
                        using (Pen dnPen = new Pen(dnCol, activeSort && !SortAscending ? 1.6f : 1.2f))
                        {
                            g.DrawLine(upPen, ax, ay - 2f, ax + 2.5f, ay - 4.5f);
                            g.DrawLine(upPen, ax + 2.5f, ay - 4.5f, ax + 5f, ay - 2f);
                            g.DrawLine(dnPen, ax, ay + 2f, ax + 2.5f, ay + 4.5f);
                            g.DrawLine(dnPen, ax + 2.5f, ay + 4.5f, ax + 5f, ay + 2f);
                        }
                        leftPad += 9;
                    }
                    else if (activeSort && cw >= 48)
                    {
                        float ax = colX + 6f;
                        float ay = (HeaderHeight - 3f) * 0.5f;
                        using (Pen actPen = new Pen(DarkTheme.TextAccentCyan, 1.6f))
                        {
                            if (SortAscending)
                            {
                                g.DrawLine(actPen, ax, ay + 1.5f, ax + 2.5f, ay - 1.5f);
                                g.DrawLine(actPen, ax + 2.5f, ay - 1.5f, ax + 5f, ay + 1.5f);
                            }
                            else
                            {
                                g.DrawLine(actPen, ax, ay - 1.5f, ax + 2.5f, ay + 1.5f);
                                g.DrawLine(actPen, ax + 2.5f, ay + 1.5f, ax + 5f, ay - 1.5f);
                            }
                        }
                        leftPad = 14;
                    }

                    Rectangle textRect = new Rectangle(colX + leftPad, 0, Math.Max(0, cw - leftPad - 4), HeaderHeight - 3);
                    TextRenderer.DrawText(g, Columns[c].Text, DarkTheme.PaintFontHeader, textRect,
                        activeSort ? DarkTheme.AccentOnSurface : DarkTheme.TextMuted,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
                    colX += cw;
                }
            }

            if (hasScroll)
            {
                int viewH = Math.Max(1, this.ClientSize.Height - HeaderHeight);
                int contentH = Math.Max(1, Items.Count * RowHeight);
                int thumbH = Math.Max(24, (int)((double)viewH * viewH / contentH));
                int maxScroll = Math.Max(1, GetMaxScrollOffset());
                int thumbY = HeaderHeight + (int)((double)_scrollOffset / maxScroll * (viewH - thumbH));
                RectangleF thumbRect = new RectangleF(this.ClientSize.Width - 8, thumbY, 6, thumbH);
                using (GraphicsPath tp = DarkTheme.CreateRoundRect(thumbRect, 3f))
                using (SolidBrush tb = new SolidBrush(_draggingScrollbar ? DarkTheme.AccentPrimary : DarkTheme.BorderStrong))
                {
                    g.FillPath(tb, tp);
                }
            }

            SyncVerifyingTimer(anyVerifying);
        }

        private static void PaintFileNameCell(Graphics g, Rectangle cell, LVItem item, string fileName, bool isSel)
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            // 1. Checkbox (checked purple pill when row is selected, outline otherwise)
            RectangleF chkRect = new RectangleF(cell.X + 14f, cell.Y + (cell.Height - 14f) * 0.5f, 14f, 14f);
            using (GraphicsPath chkPath = DarkTheme.CreateRoundRect(chkRect, 3.5f))
            {
                if (isSel)
                {
                    using (SolidBrush b = new SolidBrush(DarkTheme.AccentPrimary))
                    {
                        g.FillPath(b, chkPath);
                    }
                    using (Pen checkPen = new Pen(Color.White, 1.6f))
                    {
                        checkPen.StartCap = LineCap.Round;
                        checkPen.EndCap = LineCap.Round;
                        g.DrawLine(checkPen, chkRect.X + 3.2f, chkRect.Y + 7.2f, chkRect.X + 6.0f, chkRect.Y + 10.0f);
                        g.DrawLine(checkPen, chkRect.X + 6.0f, chkRect.Y + 10.0f, chkRect.X + 10.8f, chkRect.Y + 4.4f);
                    }
                }
                else
                {
                    using (Pen p = new Pen(DarkTheme.TextMuted, 1.2f))
                    {
                        g.DrawPath(p, chkPath);
                    }
                }
            }

            // 2. Category icon badge (22x22 rounded pill with semantic category tint)
            DownloadItem d = item.Tag as DownloadItem;
            string cat = (d != null && !string.IsNullOrWhiteSpace(d.Category))
                ? d.Category
                : FormatUtils.GetCategory(fileName);
            RectangleF badgeRect = new RectangleF(cell.X + 35f, cell.Y + (cell.Height - 22f) * 0.5f, 22f, 22f);
            using (GraphicsPath bp = DarkTheme.CreateRoundRect(badgeRect, 6f))
            using (SolidBrush bb = new SolidBrush(DarkTheme.BgElevated))
            {
                g.FillPath(bb, bp);
            }
            RectangleF iconRect = new RectangleF(badgeRect.X + 4f, badgeRect.Y + 4f, 14f, 14f);
            IconFactory.DrawVectorIcon(g, cat, iconRect, DarkTheme.GetCategoryAccentColor(cat));

            // 3. Two-line File Name + Category subtitle with non-overlapping vertical bands
            int textX = cell.X + 64;
            int textW = Math.Max(0, cell.Width - 70);
            if (d != null)
            {
                Rectangle nameRect = new Rectangle(textX, cell.Y + 4, textW, 19);
                Rectangle subRect = new Rectangle(textX, cell.Y + 24, textW, 16);
                TextRenderer.DrawText(g, fileName, DarkTheme.PaintFontRow, nameRect, DarkTheme.TextPrimary,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
                TextRenderer.DrawText(g, DarkTheme.GetCategoryShortSubtitle(cat), DarkTheme.PaintFontSub, subRect, DarkTheme.TextMuted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
            }
            else
            {
                Rectangle nameRect = new Rectangle(textX, cell.Y, textW, cell.Height);
                TextRenderer.DrawText(g, fileName, DarkTheme.PaintFontRow, nameRect, DarkTheme.TextPrimary,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
            }
        }

        private static void PaintProgressCell(Graphics g, Rectangle cell, LVItem item, string cellText, double timeSecs)
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            double pct = 0;
            string status = "";
            DownloadItem tagItem = item.Tag as DownloadItem;
            if (tagItem != null)
            {
                pct = tagItem.ProgressPercent;
                status = tagItem.Status ?? "";
            }
            else
            {
                string raw = (cellText ?? "").Replace("%", "").Replace(',', '.').Trim();
                double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pct);
                if (item.SubItems.Count > 2) status = item.SubItems[2].Text;
            }
            pct = Math.Max(0.0, Math.Min(100.0, pct));

            bool isVerifying = status.Trim().StartsWith("Verifying", StringComparison.OrdinalIgnoreCase);
            bool isDone = !isVerifying && (status.StartsWith("Completed", StringComparison.OrdinalIgnoreCase) || pct >= 99.9);
            bool isPaused = !isVerifying && status.StartsWith("Paused", StringComparison.OrdinalIgnoreCase);

            string labelText = string.Format("{0:0.0}%", pct);
            if (isVerifying) labelText = "100.0%";
            else if (isDone) labelText = "100%";
            else if (isPaused) labelText = string.Format("{0:0.0}% Paused", pct);

            Rectangle textRect = new Rectangle(cell.X + 10, cell.Y + 4, Math.Max(0, cell.Width - 20), 19);
            TextRenderer.DrawText(g, labelText, DarkTheme.PaintFontMetricSmall, textRect,
                isDone ? DarkTheme.TextAccentSuccess : (isPaused ? DarkTheme.TextAccentWarn : DarkTheme.TextPrimary),
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);

            RectangleF track = new RectangleF(cell.X + 10f, cell.Y + cell.Height - 13f, Math.Max(16f, cell.Width - 22f), 6f);
            if (isVerifying)
            {
                VerifyingAnimation.PaintVerifyingMeter(g, track, timeSecs, null);
                return;
            }

            using (GraphicsPath trackPath = DarkTheme.CreateRoundRect(track, 3f))
            using (SolidBrush trackBrush = new SolidBrush(DarkTheme.BgElevated))
            {
                g.FillPath(trackBrush, trackPath);

                float fillW = (float)(track.Width * pct / 100.0);
                if (fillW >= 2f)
                {
                    float clampedW = Math.Max(6f, Math.Min(track.Width, fillW));
                    RectangleF fillRect = new RectangleF(track.X, track.Y, clampedW, track.Height);
                    using (GraphicsPath fillPath = DarkTheme.CreateRoundRect(fillRect, 3f))
                    {
                        if (isDone)
                        {
                            using (SolidBrush b = new SolidBrush(DarkTheme.AccentSuccess))
                            {
                                g.FillPath(b, fillPath);
                            }
                        }
                        else if (isPaused)
                        {
                            using (SolidBrush b = new SolidBrush(DarkTheme.AccentPaused))
                            {
                                g.FillPath(b, fillPath);
                            }
                        }
                        else
                        {
                            using (LinearGradientBrush grad = DarkTheme.CreateAccentGradientBrush(track))
                            {
                                g.FillPath(grad, fillPath);
                            }
                        }
                    }
                }
            }
        }

        private static void PaintStatusCell(Graphics g, Rectangle cell, LVItem item, string st, double timeSecs)
        {
            string safe = st ?? "";
            bool isVerifying = IsRowVerifying(item) || safe.Trim().StartsWith("Verifying", StringComparison.OrdinalIgnoreCase);
            string display = isVerifying
                ? ("Verifying" + VerifyingAnimation.GetDots(timeSecs))
                : (safe.Equals("Completed", StringComparison.OrdinalIgnoreCase) ? "Finished" : safe);
            Color state = DarkTheme.TextSecondary;

            if (isVerifying) state = DarkTheme.TextAccentPurple;
            else if (safe.StartsWith("Completed", StringComparison.OrdinalIgnoreCase) || safe.StartsWith("Finished", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.TextSecondary;
            else if (safe.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase) || safe.StartsWith("Receiving", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentOnSurface;
            else if (safe.StartsWith("Connecting", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentOnSurface;
            else if (safe.StartsWith("Paused", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.TextAccentWarn;
            else if (safe.StartsWith("Error", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.TextAccentDanger;

            Rectangle textRect = new Rectangle(cell.X + 10, cell.Y, Math.Max(0, cell.Width - 14), cell.Height);
            TextRenderer.DrawText(g, display, DarkTheme.PaintFontRow, textRect, state,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
        }
    }

    public class BufferedCategoryList : Control
    {
        public const int DividerGapPx = 10;
        private const int HeaderHeight = 20;
        private const int RowHeight = 30;
        private const int DividerBlockHeight = (DividerGapPx * 2) + 1;

        private struct RailSlot
        {
            public bool IsHeader;
            public bool IsDivider;
            public bool IsChild;
            public string Key;
            public string Label;
            public int ItemIndex;
            public Rectangle Bounds;
            public Rectangle ChevronHitRect;
        }

        private static readonly string[] ChildCategories = new string[] { "Programs", "Music", "Video", "Documents", "Compressed", "General" };
        private static readonly string[] StatusCategories = new string[] { "Unfinished", "Finished" };

        private readonly List<string> _items = new List<string>();
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int _selectedIndex = 0;
        private int _hoveredSlot = -1;
        private bool _categoriesExpanded = true;
        private List<RailSlot> _cachedSlots;
        private int _cachedSlotsWidth = -1;
        private bool _cachedSlotsExpanded = true;

        public event EventHandler SelectedIndexChanged;

        public void SetCounts(IDictionary<string, int> counts)
        {
            bool changed = false;
            if (counts == null)
            {
                changed = _counts.Count > 0;
                _counts.Clear();
            }
            else
            {
                if (_counts.Count != counts.Count) changed = true;
                foreach (KeyValuePair<string, int> kv in counts)
                {
                    int oldVal;
                    if (!_counts.TryGetValue(kv.Key, out oldVal) || oldVal != kv.Value)
                    {
                        changed = true;
                        break;
                    }
                }
                if (changed)
                {
                    _counts.Clear();
                    foreach (KeyValuePair<string, int> kv in counts) _counts[kv.Key] = kv.Value;
                }
            }
            if (changed) this.Invalidate();
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (value < -1 || value >= _items.Count || _selectedIndex == value) return;
                _selectedIndex = value;
                this.Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public string SelectedItem
        {
            get { return (_selectedIndex >= 0 && _selectedIndex < _items.Count) ? _items[_selectedIndex] : null; }
        }

        public bool CategoriesExpanded
        {
            get { return _categoriesExpanded; }
            set
            {
                if (_categoriesExpanded == value) return;
                _categoriesExpanded = value;
                this.Invalidate();
            }
        }

        public BufferedCategoryList()
        {
            this.SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);
            this.DoubleBuffered = true;
            this.TabStop = true;
            this.BackColor = DarkTheme.BgSurface;
            this.ForeColor = DarkTheme.TextPrimary;
        }

        public void SetCategories(string[] categories)
        {
            _items.Clear();
            if (categories != null) _items.AddRange(categories);
            if (_selectedIndex >= _items.Count) _selectedIndex = 0;
            _cachedSlots = null;
            this.Invalidate();
        }

        private List<RailSlot> BuildSlots()
        {
            int w = Math.Max(40, this.ClientSize.Width);
            if (_cachedSlots != null && _cachedSlotsWidth == w && _cachedSlotsExpanded == _categoriesExpanded)
                return _cachedSlots;

            List<RailSlot> slots = new List<RailSlot>();
            int y = 4;

            slots.Add(new RailSlot
            {
                IsHeader = true,
                Label = "CATEGORIES",
                ItemIndex = -1,
                Bounds = new Rectangle(12, y, w - 24, HeaderHeight)
            });
            y += HeaderHeight + 2;

            int allIdx = FindIndex("All Downloads");
            if (allIdx >= 0)
            {
                Rectangle r = new Rectangle(6, y, w - 12, RowHeight);
                slots.Add(new RailSlot
                {
                    Key = "All Downloads",
                    Label = "All Downloads",
                    ItemIndex = allIdx,
                    Bounds = r,
                    ChevronHitRect = new Rectangle(r.X + 4, r.Y, 22, r.Height)
                });
                y += RowHeight + 1;
            }

            if (_categoriesExpanded)
            {
                for (int c = 0; c < ChildCategories.Length; c++)
                {
                    int idx = FindIndex(ChildCategories[c]);
                    if (idx < 0) continue;
                    Rectangle r = new Rectangle(6, y, w - 12, RowHeight - 2);
                    slots.Add(new RailSlot
                    {
                        IsChild = true,
                        Key = ChildCategories[c],
                        Label = ChildCategories[c],
                        ItemIndex = idx,
                        Bounds = r
                    });
                    y += RowHeight - 1;
                }
            }

            slots.Add(new RailSlot
            {
                IsDivider = true,
                ItemIndex = -1,
                Bounds = new Rectangle(12, y + DividerGapPx, Math.Max(16, w - 24), 1)
            });
            y += DividerBlockHeight;

            slots.Add(new RailSlot
            {
                IsHeader = true,
                Label = "STATUS",
                ItemIndex = -1,
                Bounds = new Rectangle(12, y, w - 24, HeaderHeight)
            });
            y += HeaderHeight + 2;

            for (int s = 0; s < StatusCategories.Length; s++)
            {
                int idx = FindIndex(StatusCategories[s]);
                if (idx < 0) continue;
                Rectangle r = new Rectangle(6, y, w - 12, RowHeight);
                slots.Add(new RailSlot
                {
                    Key = StatusCategories[s],
                    Label = StatusCategories[s],
                    ItemIndex = idx,
                    Bounds = r
                });
                y += RowHeight + 1;
            }

            _cachedSlots = slots;
            _cachedSlotsWidth = w;
            _cachedSlotsExpanded = _categoriesExpanded;
            return slots;
        }

        private int FindIndex(string key)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (string.Equals(_items[i], key, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            List<RailSlot> slots = BuildSlots();
            int hit = -1;
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i].ItemIndex >= 0 && slots[i].Bounds.Contains(e.Location))
                {
                    hit = i;
                    break;
                }
            }
            if (hit == _hoveredSlot) return;
            _hoveredSlot = hit;
            this.Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
            this.Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoveredSlot == -1) return;
            _hoveredSlot = -1;
            this.Cursor = Cursors.Default;
            this.Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!this.Focused) this.Focus();
            List<RailSlot> slots = BuildSlots();
            for (int i = 0; i < slots.Count; i++)
            {
                RailSlot sl = slots[i];
                if (sl.ItemIndex < 0) continue;
                if (!sl.Bounds.Contains(e.Location)) continue;

                if (string.Equals(sl.Key, "All Downloads", StringComparison.OrdinalIgnoreCase) &&
                    sl.ChevronHitRect.Contains(e.Location))
                {
                    _categoriesExpanded = !_categoriesExpanded;
                    if (!_categoriesExpanded)
                    {
                        string cur = this.SelectedItem ?? "";
                        if (!string.Equals(cur, "All Downloads", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(cur, "Unfinished", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(cur, "Finished", StringComparison.OrdinalIgnoreCase))
                        {
                            this.SelectedIndex = sl.ItemIndex;
                            return;
                        }
                    }
                    this.Invalidate();
                    return;
                }

                this.SelectedIndex = sl.ItemIndex;
                return;
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); this.Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); this.Invalidate(); }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Up || keyData == Keys.Down) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            List<RailSlot> slots = BuildSlots();
            List<int> navIndices = new List<int>();
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i].ItemIndex >= 0) navIndices.Add(slots[i].ItemIndex);
            }
            if (navIndices.Count == 0) return;

            int pos = navIndices.IndexOf(_selectedIndex);
            if (e.KeyCode == Keys.Down)
            {
                int nextPos = pos < 0 ? 0 : Math.Min(navIndices.Count - 1, pos + 1);
                this.SelectedIndex = navIndices[nextPos];
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Up)
            {
                int prevPos = pos < 0 ? 0 : Math.Max(0, pos - 1);
                this.SelectedIndex = navIndices[prevPos];
                e.Handled = true;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        private static string GetIconName(string key)
        {
            if (key.Equals("All Downloads", StringComparison.OrdinalIgnoreCase)) return "all-downloads";
            if (key.Equals("Unfinished", StringComparison.OrdinalIgnoreCase)) return "unfinished";
            if (key.Equals("Finished", StringComparison.OrdinalIgnoreCase)) return "finished";
            return key;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using (SolidBrush bgClear = new SolidBrush(DarkTheme.BgSurface))
            {
                g.FillRectangle(bgClear, this.ClientRectangle);
            }

            List<RailSlot> slots = BuildSlots();
            for (int i = 0; i < slots.Count; i++)
            {
                RailSlot sl = slots[i];
                if (sl.IsHeader)
                {
                    TextRenderer.DrawText(g, sl.Label, DarkTheme.PaintFontMetricSmall, sl.Bounds, DarkTheme.TextMuted,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    continue;
                }

                if (sl.IsDivider)
                {
                    using (Pen divPen = new Pen(DarkTheme.BorderSubtle, 1f))
                    {
                        g.DrawLine(divPen, sl.Bounds.Left, sl.Bounds.Top, sl.Bounds.Right, sl.Bounds.Top);
                    }
                    continue;
                }

                Rectangle bounds = sl.Bounds;
                bool selected = (sl.ItemIndex == _selectedIndex);
                bool hovered = !selected && (i == _hoveredSlot);
                bool isAll = string.Equals(sl.Key, "All Downloads", StringComparison.OrdinalIgnoreCase);

                Color fg = selected
                    ? DarkTheme.TextPrimary
                    : (hovered ? DarkTheme.TextPrimary : (sl.IsChild ? DarkTheme.TextSecondary : DarkTheme.TextPrimary));

                if (selected)
                {
                    using (GraphicsPath selPath = DarkTheme.CreateRoundRect(bounds, 8f))
                    using (SolidBrush selBrush = new SolidBrush(DarkTheme.BgSelected))
                    {
                        g.FillPath(selBrush, selPath);
                    }
                    using (SolidBrush ruleBrush = new SolidBrush(DarkTheme.AccentPrimary))
                    {
                        g.FillRectangle(ruleBrush, bounds.X + 2, bounds.Y + 6, 3, bounds.Height - 12);
                    }
                }
                else if (hovered)
                {
                    using (GraphicsPath hovPath = DarkTheme.CreateRoundRect(bounds, 8f))
                    using (SolidBrush hoverBrush = new SolidBrush(DarkTheme.HoverWash))
                    {
                        g.FillPath(hoverBrush, hovPath);
                    }
                }

                int iconX = sl.IsChild ? bounds.X + 28 : (isAll ? bounds.X + 24 : bounds.X + 12);
                if (isAll)
                {
                    RectangleF chevRect = new RectangleF(bounds.X + 8f, bounds.Y + (bounds.Height - 10f) * 0.5f, 10f, 10f);
                    IconFactory.DrawVectorIcon(g, _categoriesExpanded ? "chevron-down" : "chevron-right", chevRect, DarkTheme.TextMuted);
                }

                RectangleF iconRect = new RectangleF(iconX, bounds.Y + (bounds.Height - 15f) * 0.5f, 15f, 15f);
                Color iconTint = DarkTheme.GetCategoryAccentColor(sl.Key);
                IconFactory.DrawVectorIcon(g, GetIconName(sl.Key), iconRect, iconTint);

                int count;
                _counts.TryGetValue(sl.Key, out count);

                Font rowFont = !sl.IsChild ? DarkTheme.PaintFontRowStrong : DarkTheme.PaintFontRow;
                int textX = iconX + 21;
                Rectangle textRect = new Rectangle(textX, bounds.Y, Math.Max(0, bounds.Right - textX - 38), bounds.Height);
                TextRenderer.DrawText(g, sl.Label, rowFont, textRect, fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

                Rectangle countRect = new Rectangle(bounds.Right - 36, bounds.Y, 28, bounds.Height);
                TextRenderer.DrawText(g, count.ToString(), DarkTheme.PaintFontMetricSmall, countRect,
                    selected ? DarkTheme.AccentOnSurface : DarkTheme.TextMuted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }
    }

    public enum ButtonVariant
    {
        Primary,
        Ghost,
        Danger
    }

    public class RoundedButton : Button
    {
        public ButtonVariant Variant { get; set; }
        public int CornerRadius { get; set; }
        public Color BaseColor { get; set; }
        public Color HoverColor { get; set; }
        public Color BorderColor { get; set; }
        public bool ShowBorder { get; set; }
        public bool IsSecondary { get; set; }
        public string IconName { get; set; }
        public Color IconColor { get; set; }
        public bool IconAboveText { get; set; }
        public bool HasAddUrlBadge { get; set; }

        private bool _hovered;
        private bool _pressed;
        private bool _focused;

        public RoundedButton()
        {
            this.SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            this.DoubleBuffered = true;
            this.FlatStyle = FlatStyle.Flat;
            this.FlatAppearance.BorderSize = 0;
            this.CornerRadius = 8;
            this.Variant = ButtonVariant.Ghost;
            this.BaseColor = DarkTheme.BgElevated;
            this.HoverColor = DarkTheme.HoverWash;
            this.BorderColor = DarkTheme.BorderSubtle;
            this.ForeColor = DarkTheme.TextPrimary;
            this.Cursor = Cursors.Hand;
        }

        protected override void OnPaintBackground(PaintEventArgs pevent) { }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovered = true;
            this.Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            _pressed = false;
            this.Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            _pressed = true;
            this.Invalidate();
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            _pressed = false;
            this.Invalidate();
            base.OnMouseUp(mevent);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            _focused = true;
            this.Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            _focused = false;
            this.Invalidate();
            base.OnLostFocus(e);
        }

        private Color ResolveParentBackColor()
        {
            Control cur = this.Parent;
            while (cur != null)
            {
                RoundedCardPanel rcp = cur as RoundedCardPanel;
                if (rcp != null) return rcp.FillColor;
                if (cur.BackColor != Color.Transparent && cur.BackColor.A == 255) return cur.BackColor;
                cur = cur.Parent;
            }
            return DarkTheme.BgSurface;
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            Color parentBg = ResolveParentBackColor();
            using (SolidBrush clearBrush = new SolidBrush(parentBg))
            {
                g.FillRectangle(clearBrush, this.ClientRectangle);
            }

            RectangleF rect = new RectangleF(1f, 1f, Math.Max(4f, this.Width - 2.5f), Math.Max(4f, this.Height - 2.5f));

            // 1. "Add URL" pill button with right-side gradient icon badge
            if (HasAddUrlBadge)
            {
                Color pillFill = _pressed
                    ? DarkTheme.Darken(DarkTheme.BgElevated, 0.08f)
                    : (_hovered ? DarkTheme.Brighten(DarkTheme.BgElevated, 0.05f) : DarkTheme.BgElevated);

                using (GraphicsPath gp = DarkTheme.CreateRoundRect(rect, rect.Height * 0.48f))
                using (SolidBrush sb = new SolidBrush(pillFill))
                using (Pen bp = new Pen(_hovered ? DarkTheme.AccentCyan : DarkTheme.BorderStrong, 1f))
                {
                    g.FillPath(sb, gp);
                    g.DrawPath(bp, gp);
                }

                RectangleF linkRect = new RectangleF(12f, (this.Height - 16f) * 0.5f, 16f, 16f);
                IconFactory.DrawVectorIcon(g, "link", linkRect, DarkTheme.AccentCyan);

                float badgeSize = Math.Max(20f, this.Height - 10f);
                RectangleF badgeRect = new RectangleF(this.Width - badgeSize - 6f, (this.Height - badgeSize) * 0.5f, badgeSize, badgeSize);
                using (GraphicsPath badgePath = DarkTheme.CreateRoundRect(badgeRect, 8f))
                using (LinearGradientBrush badgeGrad = DarkTheme.CreateAccentGradientBrush(badgeRect))
                {
                    g.FillPath(badgeGrad, badgePath);
                }
                RectangleF cloudRect = new RectangleF(badgeRect.X + 4f, badgeRect.Y + 4f, badgeRect.Width - 8f, badgeRect.Height - 8f);
                IconFactory.DrawVectorIcon(g, "cloud-down", cloudRect, Color.White);

                Rectangle textBounds = new Rectangle(30, 0, Math.Max(20, (int)badgeRect.X - 32), this.Height);
                TextRenderer.DrawText(g, this.Text, this.Font, textBounds, DarkTheme.TextPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                return;
            }

            // 2. Vertical Icon-over-Text toolbar button
            if (IconAboveText && !string.IsNullOrEmpty(IconName))
            {
                if (_hovered || _pressed)
                {
                    Color fillWash = _pressed ? DarkTheme.Darken(DarkTheme.HoverWash, 0.08f) : DarkTheme.HoverWash;
                    using (GraphicsPath gp = DarkTheme.CreateRoundRect(rect, CornerRadius))
                    using (SolidBrush gb = new SolidBrush(fillWash))
                    {
                        g.FillPath(gb, gp);
                    }
                }

                Color capCol = !this.Enabled ? DarkTheme.TextMuted : (_hovered ? DarkTheme.TextPrimary : DarkTheme.TextSecondary);
                Color iconCol = !this.Enabled
                    ? DarkTheme.TextMuted
                    : (IconColor != Color.Empty ? (_hovered ? DarkTheme.Brighten(IconColor, 0.08f) : IconColor) : capCol);
                RectangleF iconBox = new RectangleF((this.Width - 18f) * 0.5f, 5f, 18f, 18f);
                IconFactory.DrawVectorIcon(g, IconName, iconBox, iconCol);

                Rectangle captionBox = new Rectangle(2, 23, this.Width - 4, this.Height - 24);
                TextRenderer.DrawText(g, this.Text, this.Font, captionBox, capCol,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                return;
            }

            bool ghost = Variant == ButtonVariant.Ghost || IsSecondary;

            if (ghost || Variant == ButtonVariant.Danger)
            {
                Color wash = Variant == ButtonVariant.Danger
                    ? (DarkTheme.IsLightMode ? Color.FromArgb(250, 232, 232) : Color.FromArgb(52, 28, 32))
                    : DarkTheme.HoverWash;

                Color fillGhost = !this.Enabled
                    ? parentBg
                    : (_pressed ? DarkTheme.Darken(wash, 0.08f) : (_hovered ? wash : (BaseColor != Color.Transparent && BaseColor != parentBg ? BaseColor : parentBg)));

                if (fillGhost != parentBg || ShowBorder)
                {
                    Color stroke = _hovered ? DarkTheme.BorderStrong : (BorderColor != Color.Empty && BorderColor != Color.Transparent ? BorderColor : DarkTheme.BorderSubtle);
                    using (GraphicsPath gp = DarkTheme.CreateRoundRect(rect, CornerRadius))
                    using (SolidBrush gb = new SolidBrush(fillGhost))
                    using (Pen borderPen = new Pen(stroke, 1f))
                    {
                        g.FillPath(gb, gp);
                        g.DrawPath(borderPen, gp);
                    }
                }

                if (_focused)
                {
                    using (GraphicsPath gp = DarkTheme.CreateRoundRect(rect, CornerRadius))
                    using (Pen fp = new Pen(DarkTheme.BorderStrong, 1.3f))
                    {
                        g.DrawPath(fp, gp);
                    }
                }

                Color ghostText = !this.Enabled
                    ? DarkTheme.TextMuted
                    : (Variant == ButtonVariant.Danger ? DarkTheme.TextAccentDanger
                        : (_hovered ? DarkTheme.TextPrimary : this.ForeColor));

                DrawButtonContent(g, ghostText);
                return;
            }

            // 3. Primary Button — cyan-to-purple gradient fill & luminous border
            using (GraphicsPath path = DarkTheme.CreateRoundRect(rect, CornerRadius))
            {
                if (!this.Enabled)
                {
                    using (SolidBrush disB = new SolidBrush(DarkTheme.BgElevated))
                    using (Pen disP = new Pen(DarkTheme.BorderSubtle, 1f))
                    {
                        g.FillPath(disB, path);
                        g.DrawPath(disP, path);
                    }
                }
                else if (DarkTheme.IsLightMode)
                {
                    Color cLeft = _pressed
                        ? DarkTheme.Darken(DarkTheme.AccentCyan, 0.22f)
                        : (_hovered ? DarkTheme.Darken(DarkTheme.AccentCyan, 0.04f) : DarkTheme.Darken(DarkTheme.AccentCyan, 0.10f));
                    Color cRight = _pressed
                        ? DarkTheme.Darken(DarkTheme.AccentPurple, 0.22f)
                        : (_hovered ? DarkTheme.Darken(DarkTheme.AccentPurple, 0.03f) : DarkTheme.Darken(DarkTheme.AccentPurple, 0.08f));

                    using (LinearGradientBrush fillGrad = new LinearGradientBrush(
                        new PointF(rect.Left, rect.Top),
                        new PointF(rect.Right, rect.Top),
                        cLeft,
                        cRight))
                    using (Pen rimPen = new Pen(DarkTheme.Darken(cRight, 0.12f), 1.2f))
                    {
                        g.FillPath(fillGrad, path);
                        g.DrawPath(rimPen, path);
                    }
                }
                else
                {
                    Color cLeft = _pressed ? DarkTheme.Darken(DarkTheme.AccentCyan, 0.16f) : (_hovered ? DarkTheme.Brighten(DarkTheme.AccentCyan, 0.10f) : DarkTheme.AccentCyan);
                    Color cRight = _pressed ? DarkTheme.Darken(DarkTheme.AccentPurple, 0.16f) : (_hovered ? DarkTheme.Brighten(DarkTheme.AccentPurple, 0.10f) : DarkTheme.AccentPurple);

                    Color fillLeft = Color.FromArgb(88, cLeft);
                    Color fillRight = Color.FromArgb(88, cRight);

                    using (SolidBrush baseBg = new SolidBrush(DarkTheme.BgHeader))
                    {
                        g.FillPath(baseBg, path);
                    }
                    using (LinearGradientBrush fillGrad = new LinearGradientBrush(
                        new PointF(rect.Left, rect.Top),
                        new PointF(rect.Right, rect.Top),
                        fillLeft,
                        fillRight))
                    using (LinearGradientBrush borderGrad = new LinearGradientBrush(
                        new PointF(rect.Left, rect.Top),
                        new PointF(rect.Right, rect.Top),
                        cLeft,
                        cRight))
                    using (Pen rimPen = new Pen(borderGrad, 1.5f))
                    {
                        g.FillPath(fillGrad, path);
                        g.DrawPath(rimPen, path);
                    }
                }
            }

            Color textCol = !this.Enabled ? DarkTheme.TextMuted : DarkTheme.AccentInk;
            DrawButtonContent(g, textCol);
        }

        private void DrawButtonContent(Graphics g, Color textCol)
        {
            Color resolvedIconCol = !this.Enabled ? textCol : (IconColor != Color.Empty ? IconColor : textCol);
            if (!string.IsNullOrEmpty(IconName))
            {
                if (string.IsNullOrEmpty(this.Text))
                {
                    float s = Math.Min(16f, Math.Min(this.Width, this.Height) * 0.48f);
                    RectangleF ir = new RectangleF((this.Width - s) * 0.5f, (this.Height - s) * 0.5f, s, s);
                    IconFactory.DrawVectorIcon(g, IconName, ir, resolvedIconCol);
                }
                else
                {
                    RectangleF ir = new RectangleF(12f, (this.Height - 15f) * 0.5f, 15f, 15f);
                    IconFactory.DrawVectorIcon(g, IconName, ir, resolvedIconCol);
                    Rectangle tr = new Rectangle(30, 0, Math.Max(10, this.Width - 36), this.Height);
                    TextRenderer.DrawText(g, this.Text, this.Font, tr, textCol,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                }
            }
            else
            {
                TextRenderer.DrawText(
                    g,
                    this.Text,
                    this.Font,
                    this.ClientRectangle,
                    textCol,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }
    }

    public class RoundedCardPanel : Panel
    {
        private Color _fillColor;
        public int CornerRadius { get; set; }
        public Color StrokeColor { get; set; }
        public bool IsInputBox { get; set; }
        public bool HasFocusHighlight { get; set; }

        public Color FillColor
        {
            get { return IsInputBox ? DarkTheme.BgCanvas : DarkTheme.MapSurfaceToken(_fillColor); }
            set
            {
                _fillColor = value;
                this.BackColor = value;
                this.Invalidate();
            }
        }

        public RoundedCardPanel()
        {
            this.SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            this.DoubleBuffered = true;
            this.ResizeRedraw = true;
            this.CornerRadius = 12;
            _fillColor = DarkTheme.BgSurface;
            this.BackColor = DarkTheme.BgSurface;
            this.StrokeColor = DarkTheme.BorderSubtle;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // All rendering performed atomically in OnPaint to eliminate erase-background flicker.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            Color actualFill = IsInputBox ? DarkTheme.BgCanvas : DarkTheme.MapSurfaceToken(_fillColor);
            Color parentBg = this.Parent != null ? this.Parent.BackColor : DarkTheme.BgCanvas;
            if (parentBg == Color.Transparent || parentBg.A < 255) parentBg = DarkTheme.BgCanvas;

            using (SolidBrush clear = new SolidBrush(parentBg))
            {
                g.FillRectangle(clear, this.ClientRectangle);
            }

            Color stroke = HasFocusHighlight ? DarkTheme.AccentPrimary : DarkTheme.MapBorderToken(this.StrokeColor);
            RectangleF rect = new RectangleF(0.5f, 0.5f, Math.Max(4f, this.Width - 1.5f), Math.Max(4f, this.Height - 1.5f));
            using (GraphicsPath path = DarkTheme.CreateRoundRect(rect, CornerRadius))
            using (SolidBrush fill = new SolidBrush(actualFill))
            using (Pen pen = new Pen(stroke, HasFocusHighlight ? 1.5f : 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            base.OnPaint(e);
        }
    }

    /// <summary>
    /// Custom double-buffered dark/light dropdown selector that eliminates Win32 ComboBox white borders and popup chrome.
    /// </summary>
    public class ThemedComboBox : Control
    {
        private readonly List<object> _items = new List<object>();
        private int _selectedIndex = -1;
        private bool _hovered;
        private ContextMenuStrip _dropMenu;

        public event EventHandler SelectedIndexChanged;

        public List<object> Items
        {
            get { return _items; }
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                int clamped = (_items.Count == 0 || value < 0) ? -1 : Math.Min(value, _items.Count - 1);
                if (_selectedIndex == clamped) return;
                _selectedIndex = clamped;
                this.Invalidate();
                EventHandler handler = SelectedIndexChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        public object SelectedItem
        {
            get { return (_selectedIndex >= 0 && _selectedIndex < _items.Count) ? _items[_selectedIndex] : null; }
        }

        public ThemedComboBox()
        {
            this.SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);
            this.DoubleBuffered = true;
            this.TabStop = true;
            this.Cursor = Cursors.Hand;
            this.Size = new Size(180, 30);
            this.BackColor = DarkTheme.BgCanvas;
            this.ForeColor = DarkTheme.TextPrimary;
            this.Font = DarkTheme.Ui(9F, FontStyle.Regular);
        }

        public int FindStringExact(string s)
        {
            if (s == null) return -1;
            for (int i = 0; i < _items.Count; i++)
            {
                string itemText = Convert.ToString(_items[i]) ?? "";
                if (string.Equals(itemText, s, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hovered = true;
            this.Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = false;
            this.Invalidate();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            this.Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            this.Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!this.Enabled || e.Button != MouseButtons.Left) return;
            this.Focus();
            ShowDropDownMenu();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Up || keyData == Keys.Down)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!this.Enabled || _items.Count == 0) return;
            if (e.KeyCode == Keys.Down)
            {
                if (e.Alt) ShowDropDownMenu();
                else if (_selectedIndex + 1 < _items.Count) SelectedIndex = _selectedIndex + 1;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Up)
            {
                if (_selectedIndex > 0) SelectedIndex = _selectedIndex - 1;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.F4)
            {
                ShowDropDownMenu();
                e.Handled = true;
            }
        }

        private void ShowDropDownMenu()
        {
            if (_items.Count == 0 || this.IsDisposed) return;
            if (_dropMenu != null)
            {
                _dropMenu.Dispose();
                _dropMenu = null;
            }
            _dropMenu = new ContextMenuStrip();
            _dropMenu.MinimumSize = new Size(this.Width, 0);
            for (int i = 0; i < _items.Count; i++)
            {
                int idx = i;
                string label = Convert.ToString(_items[i]) ?? "";
                ToolStripMenuItem mi = new ToolStripMenuItem(label, null, (s, e) => { SelectedIndex = idx; });
                mi.Checked = (i == _selectedIndex);
                _dropMenu.Items.Add(mi);
            }
            DarkTheme.ApplyContextMenuTheme(_dropMenu);
            _dropMenu.Show(this, new Point(0, this.Height + 2));
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = SmoothingMode.HighQuality == g.SmoothingMode ? PixelOffsetMode.HighQuality : PixelOffsetMode.Default;

            Color parentBg = this.Parent != null ? this.Parent.BackColor : DarkTheme.BgSurface;
            using (SolidBrush clear = new SolidBrush(parentBg))
            {
                g.FillRectangle(clear, this.ClientRectangle);
            }

            Color bg = DarkTheme.BgCanvas;
            Color border = this.Focused
                ? DarkTheme.AccentPrimary
                : (_hovered ? DarkTheme.BorderStrong : DarkTheme.BorderSubtle);

            RectangleF outer = new RectangleF(0.5f, 0.5f, Math.Max(4f, this.Width - 1.5f), Math.Max(4f, this.Height - 1.5f));
            using (GraphicsPath gp = DarkTheme.CreateRoundRect(outer, 8f))
            using (SolidBrush fill = new SolidBrush(bg))
            using (Pen bp = new Pen(border, this.Focused ? 1.4f : 1f))
            {
                g.FillPath(fill, gp);
                g.DrawPath(bp, gp);
            }

            string text = (_selectedIndex >= 0 && _selectedIndex < _items.Count)
                ? (Convert.ToString(_items[_selectedIndex]) ?? "")
                : "";
            Rectangle textRect = new Rectangle(10, 0, Math.Max(12, this.Width - 34), this.Height);
            TextRenderer.DrawText(g, text, this.Font, textRect,
                this.Enabled ? DarkTheme.TextPrimary : DarkTheme.TextMuted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

            RectangleF chev = new RectangleF(this.Width - 22f, (this.Height - 11f) * 0.5f, 11f, 11f);
            IconFactory.DrawVectorIcon(g, "chevron-down", chev, this.Enabled ? DarkTheme.TextSecondary : DarkTheme.TextMuted);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _dropMenu != null)
            {
                _dropMenu.Dispose();
                _dropMenu = null;
            }
            base.Dispose(disposing);
        }
    }
}
