import io

p = 'src/CustomControls.cs'
s = io.open(p, encoding='utf-8').read()

s = s.replace("""    public class BufferedCategoryList : Control
    {
        private const int RowHeight = 36;
        private readonly List<string> _items = new List<string>();
        private int _selectedIndex = 0;
        private int _hoveredIndex = -1;

        public event EventHandler SelectedIndexChanged;""",
"""    public class BufferedCategoryList : Control
    {
        private const int RowHeight = 30;
        private readonly List<string> _items = new List<string>();
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int _selectedIndex = 0;
        private int _hoveredIndex = -1;

        public event EventHandler SelectedIndexChanged;

        /// <summary>
        /// Queue sizes shown at the right edge of each row. A rail that only lists names makes
        /// the user open every queue to find out where the work is; the count is the reason to
        /// click.
        /// </summary>
        public void SetCounts(IDictionary<string, int> counts)
        {
            _counts.Clear();
            if (counts != null)
            {
                foreach (KeyValuePair<string, int> kv in counts) _counts[kv.Key] = kv.Value;
            }
            this.Invalidate();
        }""", 1)

start = s.index("        protected override void OnPaint(PaintEventArgs e)\n        {\n            Graphics g = e.Graphics;\n            g.SmoothingMode = SmoothingMode.AntiAlias;\n            g.PixelOffsetMode = PixelOffsetMode.HighQuality;\n\n            using (SolidBrush bgClear")
end = s.index("    /// <summary>\n    /// Three button weights")
new_paint = """        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using (SolidBrush bgClear = new SolidBrush(DarkTheme.BgSurface))
            {
                g.FillRectangle(bgClear, this.ClientRectangle);
            }

            for (int i = 0; i < _items.Count; i++)
            {
                Rectangle bounds = new Rectangle(0, i * RowHeight, this.ClientSize.Width, RowHeight);
                bool selected = (i == _selectedIndex);
                bool hovered = !selected && (i == _hoveredIndex);
                Color fg = selected ? DarkTheme.TextPrimary : (hovered ? DarkTheme.TextPrimary : DarkTheme.TextSecondary);

                if (selected)
                {
                    using (SolidBrush selBrush = new SolidBrush(DarkTheme.BgSelected))
                    {
                        g.FillRectangle(selBrush, bounds);
                    }
                    using (SolidBrush ruleBrush = new SolidBrush(DarkTheme.AccentPrimary))
                    {
                        g.FillRectangle(ruleBrush, 0, bounds.Y + 4, 2, RowHeight - 8);
                    }
                }
                else if (hovered)
                {
                    using (SolidBrush hoverBrush = new SolidBrush(DarkTheme.HoverWash))
                    {
                        g.FillRectangle(hoverBrush, bounds);
                    }
                }

                int count;
                _counts.TryGetValue(_items[i], out count);

                Rectangle textRect = new Rectangle(bounds.X + 16, bounds.Y, Math.Max(0, bounds.Width - 60), RowHeight);
                TextRenderer.DrawText(g, _items[i], DarkTheme.PaintFontRow, textRect, fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                Rectangle countRect = new Rectangle(bounds.Right - 42, bounds.Y, 30, RowHeight);
                TextRenderer.DrawText(g, count > 0 ? count.ToString() : "-", DarkTheme.PaintFontMetricSmall, countRect,
                    selected ? DarkTheme.AccentPrimary : DarkTheme.TextMuted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
            }
        }
    }

"""
s = s[:start] + new_paint + s[end:]

io.open(p, 'w', encoding='utf-8', newline='').write(s)
print("category list patched")
