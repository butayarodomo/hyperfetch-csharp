import io

p = 'src/CustomControls.cs'
s = io.open(p, encoding='utf-8').read()

# ---- list view metrics: exposed for tests, denser rows
s = s.replace("""        private const int HeaderHeight = 32;
        private const int RowHeight = 36;""",
"""        public const int HeaderHeightPx = 28;
        public const int RowHeightPx = 30;

        private const int HeaderHeight = HeaderHeightPx;
        private const int RowHeight = RowHeightPx;""", 1)

# ---- constructor font
s = s.replace("""            this.Font = new Font("Segoe UI", 9F, FontStyle.Regular);
            _tip.InitialDelay = 600;""",
"""            this.Font = DarkTheme.PaintFontRow;
            _tip.InitialDelay = 600;""", 1)

old_header = """            int colX = 0;
            using (SolidBrush pillBg = new SolidBrush(DarkTheme.BgHeader))
            using (Font hdrFont = new Font("Segoe UI Semibold", 8.5F, FontStyle.Bold))
            {
                for (int c = 0; c < Columns.Count; c++)
                {
                    int cw = Columns[c].RenderWidth;
                    RectangleF hdrBox = new RectangleF(colX + 2, 2, Math.Max(4, cw - 4), HeaderHeight - 5);
                    using (GraphicsPath hdrPath = DarkTheme.CreateRoundRect(hdrBox, 8f))
                    {
                        g.FillPath(pillBg, hdrPath);
                    }
                    Rectangle textRect = new Rectangle(colX + 12, 0, Math.Max(0, cw - 16), HeaderHeight - 2);
                    TextRenderer.DrawText(g, Columns[c].Text, hdrFont, textRect, DarkTheme.TextMuted,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    colX += cw;
                }
            }"""
assert old_header in s
new_header = """            int colX = 0;
            for (int c = 0; c < Columns.Count; c++)
            {
                int cw = Columns[c].RenderWidth;
                Rectangle textRect = new Rectangle(colX + 10, 0, Math.Max(0, cw - 14), HeaderHeight);
                TextRenderer.DrawText(g, Columns[c].Text.ToUpperInvariant(), DarkTheme.PaintFontHeader, textRect,
                    DarkTheme.TextMuted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                colX += cw;
            }
            using (Pen hairline = new Pen(DarkTheme.BorderSubtle, 1f))
            {
                g.DrawLine(hairline, 0, HeaderHeight - 1, this.ClientSize.Width, HeaderHeight - 1);
            }"""
s = s.replace(old_header, new_header, 1)

old_row = """                RectangleF rowPill = new RectangleF(3, rowY + 2, Math.Max(12, totalRowWidth - 6), RowHeight - 4);
                if (isSel)
                {
                    using (GraphicsPath selPath = DarkTheme.CreateRoundRect(rowPill, 10f))
                    using (SolidBrush selBrush = new SolidBrush(DarkTheme.BgSelected))
                    using (Pen selBorder = new Pen(focused ? DarkTheme.AccentActive : Color.FromArgb(110, DarkTheme.AccentActive), focused ? 1.5f : 1f))
                    {
                        g.FillPath(selBrush, selPath);
                        g.DrawPath(selBorder, selPath);
                    }
                }
                else if (isHov)
                {
                    Color hovFill = DarkTheme.IsLightMode ? Color.FromArgb(234, 241, 251) : Color.FromArgb(24, 34, 54);
                    using (GraphicsPath hovPath = DarkTheme.CreateRoundRect(rowPill, 10f))
                    using (SolidBrush hovBrush = new SolidBrush(hovFill))
                    {
                        g.FillPath(hovBrush, hovPath);
                    }
                }
                else if (r % 2 == 1)
                {
                    using (GraphicsPath altPath = DarkTheme.CreateRoundRect(rowPill, 10f))
                    using (SolidBrush altBrush = new SolidBrush(DarkTheme.BgRowAlt))
                    {
                        g.FillPath(altBrush, altPath);
                    }
                }"""
assert old_row in s
new_row = """                Rectangle rowRect = new Rectangle(0, rowY, Math.Max(12, totalRowWidth), RowHeight);
                if (isSel)
                {
                    using (SolidBrush selBrush = new SolidBrush(DarkTheme.BgSelected))
                    {
                        g.FillRectangle(selBrush, rowRect);
                    }
                    // A 2px rule marks the row the keyboard is on: state, not decoration.
                    using (SolidBrush ruleBrush = new SolidBrush(DarkTheme.AccentPrimary))
                    {
                        g.FillRectangle(ruleBrush, 0, rowY + 3, 2, RowHeight - 6);
                    }
                }
                else if (isHov)
                {
                    using (SolidBrush hovBrush = new SolidBrush(DarkTheme.HoverWash))
                    {
                        g.FillRectangle(hovBrush, rowRect);
                    }
                }"""
s = s.replace(old_row, new_row, 1)

old_cell = """                    else
                    {
                        Color fg = c == 0 ? DarkTheme.TextPrimary : DarkTheme.TextSecondary;
                        Rectangle textBounds = new Rectangle(cell.X + 12, cell.Y, Math.Max(0, cell.Width - 16), cell.Height);
                        TextRenderer.DrawText(g, cellText, this.Font, textBounds, fg,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }"""
assert old_cell in s
new_cell = """                    else
                    {
                        Color fg = c == 0 ? DarkTheme.TextPrimary : (c == 7 ? DarkTheme.TextMuted : DarkTheme.TextSecondary);
                        Font cellFont = c == 0 ? DarkTheme.PaintFontRow : DarkTheme.PaintFontMetric;
                        Rectangle textBounds = new Rectangle(cell.X + 10, cell.Y, Math.Max(0, cell.Width - 14), cell.Height);
                        TextRenderer.DrawText(g, cellText, cellFont, textBounds, fg,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }"""
s = s.replace(old_cell, new_cell, 1)

start = s.index("        private static void PaintProgressCell")
end = s.index("        private static void PaintStatusCell")
new_prog = """        private static void PaintProgressCell(Graphics g, Rectangle cell, LVItem item, string cellText)
        {
            double pct = 0;
            DownloadItem tagItem = item.Tag as DownloadItem;
            if (tagItem != null)
            {
                pct = tagItem.ProgressPercent;
            }
            else
            {
                string raw = (cellText ?? "").Replace("%", "").Replace(',', '.').Trim();
                double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pct);
            }
            pct = Math.Max(0.0, Math.Min(100.0, pct));

            Rectangle textRect = new Rectangle(cell.X + 10, cell.Y, Math.Max(0, cell.Width - 20), cell.Height - 8);
            TextRenderer.DrawText(g, cellText, DarkTheme.PaintFontMetricSmall, textRect,
                pct >= 99.9 ? DarkTheme.AccentSuccess : DarkTheme.TextPrimary,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            RectangleF track = new RectangleF(cell.X + 10, cell.Y + cell.Height - 7, Math.Max(12, cell.Width - 20), 3f);
            using (SolidBrush trackBrush = new SolidBrush(DarkTheme.BgElevated))
            {
                g.FillRectangle(trackBrush, track);
            }
            float fillW = (float)(track.Width * pct / 100.0);
            if (fillW >= 1f)
            {
                using (SolidBrush fillBrush = new SolidBrush(pct >= 99.9 ? DarkTheme.AccentSuccess : DarkTheme.AccentPrimary))
                {
                    g.FillRectangle(fillBrush, track.X, track.Y, fillW, track.Height);
                }
            }
        }

"""
s = s[:start] + new_prog + s[end:]

start = s.index("        private static void PaintStatusCell")
end = s.index("    public class BufferedCategoryList")
new_status = """        private static void PaintStatusCell(Graphics g, Rectangle cell, string st)
        {
            string safe = st ?? "";
            Color state = DarkTheme.TextSecondary;

            if (safe.StartsWith("Completed", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentSuccess;
            else if (safe.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase) || safe.StartsWith("Receiving", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentPrimary;
            else if (safe.StartsWith("Connecting", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentPrimary;
            else if (safe.StartsWith("Paused", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.TextMuted;
            else if (safe.StartsWith("Error", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentDanger;

            float dotX = cell.X + 11;
            float dotY = cell.Y + cell.Height / 2f - 2.5f;
            using (SolidBrush dotBrush = new SolidBrush(state))
            {
                g.FillEllipse(dotBrush, dotX, dotY, 5f, 5f);
            }

            Rectangle textRect = new Rectangle(cell.X + 22, cell.Y, Math.Max(0, cell.Width - 26), cell.Height);
            TextRenderer.DrawText(g, safe, DarkTheme.PaintFontRow, textRect, state,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

"""
s = s[:start] + new_status + s[end:]

io.open(p, 'w', encoding='utf-8', newline='').write(s)
print("listview patched")
