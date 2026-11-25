import io

p = 'src/MainForm.cs'
s = io.open(p, encoding='utf-8').read()

old = """            _lvDownloads.EndUpdate();
            UpdateBottomInspector();
        }"""
assert old in s
new = """            _lvDownloads.EndUpdate();

            if (_lstCategories != null)
                _lstCategories.SetCounts(BuildQueueCounts());

            UpdateBottomInspector();
        }

        /// <summary>
        /// Queue sizes for the rail. Every row carries its own count so the rail answers
        /// "where is the work" without a click.
        /// </summary>
        private Dictionary<string, int> BuildQueueCounts()
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string category in AppConstants.QueueCategories) counts[category] = 0;

            foreach (DownloadItem item in _items)
            {
                counts["All Downloads"] = counts["All Downloads"] + 1;
                if (item.Status == "Completed") counts["Finished"] = counts["Finished"] + 1;
                else counts["Unfinished"] = counts["Unfinished"] + 1;

                if (!string.IsNullOrEmpty(item.Category) && counts.ContainsKey(item.Category))
                    counts[item.Category] = counts[item.Category] + 1;
            }

            return counts;
        }"""
s = s.replace(old, new, 1)

old_meta = """            if (_lblActiveCount != null)
            {
                string actStr = activeCount > 0
                    ? string.Format("{0} active connection set(s) | aggregate {1}", activeCount, FormatUtils.FormatSpeed(totalSpeed))
                    : "Bridge idle - waiting for browser capture";
                if (_lblActiveCount.Text != actStr) _lblActiveCount.Text = actStr;
                Color actCol = activeCount > 0 ? DarkTheme.AccentActive : DarkTheme.TextMuted;
                if (_lblActiveCount.ForeColor != actCol) _lblActiveCount.ForeColor = actCol;
            }"""
assert old_meta in s
new_meta = """            if (_lblActiveCount != null)
            {
                string actStr = activeCount > 0
                    ? string.Format("{0} items  ·  {1} active  ·  {2}", _items.Count, activeCount, FormatUtils.FormatSpeed(totalSpeed))
                    : string.Format("{0} items  ·  idle", _items.Count);
                if (_lblActiveCount.Text != actStr) _lblActiveCount.Text = actStr;
                Color actCol = activeCount > 0 ? DarkTheme.AccentPrimary : DarkTheme.TextMuted;
                if (_lblActiveCount.ForeColor != actCol) _lblActiveCount.ForeColor = actCol;
            }"""
s = s.replace(old_meta, new_meta, 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)

# ---- test geometry now follows the control's own metrics
p = 'tests/TestSuite.cs'
s = io.open(p, encoding='utf-8').read()
old = """                        int rowY = 32 + 36 + 10;"""
assert old in s
new = """                        int rowY = ProbeListView.HeaderHeightPx + ProbeListView.RowHeightPx + ProbeListView.RowHeightPx / 2;"""
s = s.replace(old, new, 1)
io.open(p, 'w', encoding='utf-8', newline='').write(s)
print("counts + meta + test geometry patched")
