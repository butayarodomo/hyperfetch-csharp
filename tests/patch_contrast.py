import io
import re

# ---------------------------------------------------------------- palette: accessible accent text
p = 'src/DarkTheme.cs'
s = io.open(p, encoding='utf-8').read()

s = s.replace('''        public static Color TextMuted { get { return IsLightMode ? Color.FromArgb(123, 127, 134) : Color.FromArgb(124, 128, 135); } }''',
'''        public static Color TextMuted { get { return IsLightMode ? Color.FromArgb(100, 105, 113) : Color.FromArgb(124, 128, 135); } }''', 1)

s = s.replace('''        public static Color AccentSoft''',
'''        /// <summary>
        /// Amber used as TEXT. The fill amber is fine on a graphite surface but only reaches
        /// 2.1:1 on the light surface, so light mode uses a darker burnt version for words and
        /// keeps the bright amber for fills (bars, the primary button).
        /// </summary>
        public static Color AccentOnSurface
        {
            get { return IsLightMode ? Color.FromArgb(138, 90, 18) : AccentPrimary; }
        }

        public static Color AccentSoft''', 1)

s = s.replace('''            if (status.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase) ||
                status.StartsWith("Connecting", StringComparison.OrdinalIgnoreCase)) return AccentPrimary;''',
'''            if (status.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase) ||
                status.StartsWith("Connecting", StringComparison.OrdinalIgnoreCase)) return AccentOnSurface;''', 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)

# ---------------------------------------------------------------- controls: accent text
p = 'src/CustomControls.cs'
s = io.open(p, encoding='utf-8').read()
s = s.replace('''            if (safe.StartsWith("Completed", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentSuccess;
            else if (safe.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase) || safe.StartsWith("Receiving", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentPrimary;
            else if (safe.StartsWith("Connecting", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentPrimary;''',
'''            if (safe.StartsWith("Completed", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentSuccess;
            else if (safe.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase) || safe.StartsWith("Receiving", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentOnSurface;
            else if (safe.StartsWith("Connecting", StringComparison.OrdinalIgnoreCase)) state = DarkTheme.AccentOnSurface;''', 1)
s = s.replace('''                    selected ? DarkTheme.AccentPrimary : DarkTheme.TextMuted,''',
'''                    selected ? DarkTheme.AccentOnSurface : DarkTheme.TextMuted,''', 1)
io.open(p, 'w', encoding='utf-8', newline='').write(s)

# ---------------------------------------------------------------- main form: meta + speed
p = 'src/MainForm.cs'
s = io.open(p, encoding='utf-8').read()
s = s.replace('Color actCol = activeCount > 0 ? DarkTheme.AccentPrimary : DarkTheme.TextMuted;',
              'Color actCol = activeCount > 0 ? DarkTheme.AccentOnSurface : DarkTheme.TextMuted;', 1)
io.open(p, 'w', encoding='utf-8', newline='').write(s)

# ---------------------------------------------------------------- progress form: speed value
p = 'src/DownloadProgressForm.cs'
s = io.open(p, encoding='utf-8').read()
s = s.replace('_lblSpeed.ForeColor = DarkTheme.AccentPrimary;', '_lblSpeed.ForeColor = DarkTheme.AccentOnSurface;', 1)
io.open(p, 'w', encoding='utf-8', newline='').write(s)

print("accent text tokens applied")
