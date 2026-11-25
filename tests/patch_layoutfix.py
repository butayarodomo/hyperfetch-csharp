import io

# ------------------------------------------------------------------ MainForm fixes
p = 'src/MainForm.cs'
s = io.open(p, encoding='utf-8').read()

old = '''            Panel headerRule = new Panel();
            headerRule.Dock = DockStyle.Bottom;
            headerRule.Height = 1;
            headerRule.BackColor = DarkTheme.BorderSubtle;
            header.Controls.Add(headerRule);
'''
assert old in s
new = '''            // The hairline is painted, not docked: a docked 1px panel only spans the width
            // left over by the right-aligned utility group.
            header.Paint += (s, e) =>
            {
                using (Pen hairline = new Pen(DarkTheme.BorderSubtle, 1f))
                {
                    e.Graphics.DrawLine(hairline, 0, header.Height - 1, header.Width, header.Height - 1);
                }
            };
'''
s = s.replace(old, new, 1)

old = '''            Panel railRule = new Panel();
            railRule.Dock = DockStyle.Right;
            railRule.Width = 1;
            railRule.BackColor = DarkTheme.BorderSubtle;
            rail.Controls.Add(railRule);
'''
assert old in s
new = '''            rail.Paint += (s, e) =>
            {
                using (Pen hairline = new Pen(DarkTheme.BorderSubtle, 1f))
                {
                    e.Graphics.DrawLine(hairline, rail.Width - 1, 0, rail.Width - 1, rail.Height);
                }
            };
'''
s = s.replace(old, new, 1)

old = '''            rail.Controls.Add(_lblServerStatus);
            _lblServerStatus.BringToFront();'''
assert old in s
new = '''            rail.Controls.Add(_lblServerStatus);'''
s = s.replace(old, new, 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)

# ------------------------------------------------------------------ progress form fixes
p = 'src/DownloadProgressForm.cs'
s = io.open(p, encoding='utf-8').read()

start = s.index("            // Hero row: the number the user opened this window for, plus what is transferring.")
end = s.index("            _meter = new MeterRule();")

new_hero = '''            // Hero row: the number the user opened this window for, plus what is transferring.
            // Laid out by docking so nothing depends on the card's width at construction time.
            Panel hero = new Panel();
            hero.Dock = DockStyle.Top;
            hero.Height = 52;
            hero.Padding = new Padding(18, 6, 18, 2);
            hero.BackColor = DarkTheme.BgSurface;

            _lblStatus = new BufferedLabel();
            _lblStatus.Text = _item.Status;
            _lblStatus.Dock = DockStyle.Right;
            _lblStatus.Width = 190;
            _lblStatus.TextAlign = ContentAlignment.MiddleRight;
            _lblStatus.Font = DarkTheme.Ui(9F, FontStyle.Bold);
            _lblStatus.ForeColor = DarkTheme.TextPrimary;
            _lblStatus.BackColor = DarkTheme.BgSurface;
            hero.Controls.Add(_lblStatus);

            Panel heroText = new Panel();
            heroText.Dock = DockStyle.Fill;
            heroText.BackColor = DarkTheme.BgSurface;

            _lblHeroPercent = new BufferedLabel();
            _lblHeroPercent.Text = "0.0%";
            _lblHeroPercent.Dock = DockStyle.Left;
            _lblHeroPercent.Width = 156;
            _lblHeroPercent.TextAlign = ContentAlignment.MiddleLeft;
            _lblHeroPercent.Font = DarkTheme.Mono(22F, FontStyle.Bold);
            _lblHeroPercent.ForeColor = DarkTheme.TextPrimary;
            _lblHeroPercent.BackColor = DarkTheme.BgSurface;
            heroText.Controls.Add(_lblHeroPercent);

            _lblUrl = new BufferedLabel();
            _lblUrl.Text = _item.Url;
            _lblUrl.Dock = DockStyle.Fill;
            _lblUrl.Font = DarkTheme.Mono(8F, FontStyle.Regular);
            _lblUrl.ForeColor = DarkTheme.TextMuted;
            _lblUrl.BackColor = DarkTheme.BgSurface;
            _lblUrl.AutoEllipsis = true;
            _lblUrl.TextAlign = ContentAlignment.MiddleLeft;
            heroText.Controls.Add(_lblUrl);

            _lblHeroFile = new BufferedLabel();
            _lblHeroFile.Text = _item.FileName;
            _lblHeroFile.Dock = DockStyle.Top;
            _lblHeroFile.Height = 22;
            _lblHeroFile.Font = DarkTheme.Display(10F, FontStyle.Bold);
            _lblHeroFile.ForeColor = DarkTheme.TextPrimary;
            _lblHeroFile.BackColor = DarkTheme.BgSurface;
            _lblHeroFile.AutoEllipsis = true;
            _lblHeroFile.TextAlign = ContentAlignment.BottomLeft;
            heroText.Controls.Add(_lblHeroFile);

            hero.Controls.Add(heroText);
            heroText.BringToFront();
            statsCard.Controls.Add(hero);

'''
s = s[:start] + new_hero + s[end:]

# meter sits below the hero, inside its own host so the card padding is respected
s = s.replace('''            _meter = new MeterRule();
            _meter.Location = new Point(18, 52);
            _meter.Size = new Size(statsCard.Width - 36, 4);
            _meter.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _meter.BackColor = DarkTheme.BgSurface;
            statsCard.Controls.Add(_meter);''',
'''            Panel meterHost = new Panel();
            meterHost.Dock = DockStyle.Top;
            meterHost.Height = 12;
            meterHost.Padding = new Padding(18, 2, 18, 6);
            meterHost.BackColor = DarkTheme.BgSurface;

            _meter = new MeterRule();
            _meter.Dock = DockStyle.Fill;
            _meter.BackColor = DarkTheme.BgSurface;
            meterHost.Controls.Add(_meter);
            statsCard.Controls.Add(meterHost);''', 1)

# key labels: 108px so they end before the value column at x=132
s = s.replace('''            lbl.Size = new Size(126, 20);
            lbl.Text = text;
            lbl.ForeColor = DarkTheme.TextMuted;''',
'''            lbl.Size = new Size(108, 20);
            lbl.Text = text;
            lbl.ForeColor = DarkTheme.TextMuted;''', 1)

# completed view: title wide enough for the verified variant, fixed-width value labels
s = s.replace('''            _lblCompTitle.Size = new Size(320, 26);''',
'''            _lblCompTitle.Size = new Size(420, 26);
            _lblCompTitle.Anchor = AnchorStyles.Top | AnchorStyles.Left;''', 1)

s = s.replace('''            _lblCompDuration = MakeCompValLabel(385, 78, 170, "-");
            _lblCompDuration.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;''',
'''            _lblCompDuration = MakeCompValLabel(385, 78, 165, "-");''', 1)
s = s.replace('''            _lblCompSpeed = MakeCompValLabel(385, 104, 170, "-");
            _lblCompSpeed.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;''',
'''            _lblCompSpeed = MakeCompValLabel(385, 104, 165, "-");''', 1)
s = s.replace('''            _lblCompSavePath = MakeCompValLabel(110, 104, 160, _item.SavePath ?? "-");''',
'''            _lblCompSavePath = MakeCompValLabel(110, 104, 260, _item.SavePath ?? "-");''', 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)
print("layout fixes applied")
