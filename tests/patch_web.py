import io

p = 'src/ExtensionBridge.cs'
s = io.open(p, encoding='utf-8').read()

start = s.index("  :root {")
end = s.index("  .act-group { display: flex; gap: 6px; }\n") + len("  .act-group { display: flex; gap: 6px; }\n")

new_css = '''  :root {
    --bg-canvas: #0d0e10;
    --bg-surface: #15171a;
    --bg-header: #1b1e22;
    --bg-elevated: #22262b;
    --border: #2a2e34;
    --text-main: #f4f1ea;
    --text-sec: #b8bbc0;
    --text-muted: #7c8087;
    --accent: #e9a13b;
    --accent-ink: #1a140a;
    --success: #74b58c;
    --warn: #9aa0a6;
    --danger: #d9695f;
  }
  [data-theme=""light""] {
    --bg-canvas: #f2f1ed;
    --bg-surface: #fcfbf8;
    --bg-header: #f0eee8;
    --bg-elevated: #e7e4dc;
    --border: #dad6cc;
    --text-main: #16181b;
    --text-sec: #4a4e54;
    --text-muted: #7b7f86;
  }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    padding: 20px 22px;
    background: var(--bg-canvas);
    color: var(--text-main);
    font-family: ""Segoe UI Variable Text"", ""Segoe UI"", system-ui, -apple-system, sans-serif;
    font-size: 13px;
  }
  .shell {
    max-width: 1240px;
    margin: 0 auto;
    display: flex;
    flex-direction: column;
    gap: 12px;
  }
  header.card-bar {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
    padding: 14px 18px;
    background: var(--bg-surface);
    border: 1px solid var(--border);
    border-radius: 12px;
  }
  .brand {
    display: flex;
    align-items: center;
    gap: 12px;
    font-size: 15px;
    font-weight: 700;
  }
  .brand-icon { width: 28px; height: 28px; flex-shrink: 0; }
  .stats-pill {
    padding: 0;
    color: var(--text-muted);
    font-size: 12px;
    font-family: ""Cascadia Mono"", Consolas, monospace;
  }
  .bar-add {
    display: flex;
    gap: 10px;
    padding: 12px 16px;
    background: var(--bg-surface);
    border: 1px solid var(--border);
    border-radius: 12px;
  }
  input[type=""text""] {
    flex: 1;
    background: var(--bg-canvas);
    border: 1px solid var(--border);
    color: var(--text-main);
    padding: 10px 12px;
    border-radius: 8px;
    font-size: 13px;
    font-family: inherit;
  }
  input[type=""text""]:focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 1px;
    border-color: var(--accent);
  }
  button {
    background: var(--accent);
    color: var(--accent-ink);
    border: 0;
    border-radius: 8px;
    padding: 9px 16px;
    font-weight: 700;
    font-size: 13px;
    font-family: inherit;
    cursor: pointer;
    transition: filter 0.15s ease;
  }
  button:hover { filter: brightness(1.06); }
  button:focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 2px;
  }
  button.sec {
    background: transparent;
    border: 1px solid var(--border);
    color: var(--text-sec);
  }
  button.sec:hover { background: var(--bg-elevated); color: var(--text-main); }
  button.danger {
    background: transparent;
    border: 1px solid var(--border);
    color: var(--danger);
  }
  button.danger:hover { background: rgba(217, 105, 95, 0.14); }
  .table-card {
    background: var(--bg-surface);
    border: 1px solid var(--border);
    border-radius: 12px;
    padding: 4px 12px 12px;
    overflow-x: auto;
  }
  table {
    width: 100%;
    border-collapse: collapse;
  }
  th, td {
    padding: 10px 12px;
    text-align: left;
    vertical-align: middle;
  }
  th {
    color: var(--text-muted);
    font-size: 10.5px;
    font-weight: 700;
    letter-spacing: 0.06em;
    text-transform: uppercase;
    border-bottom: 1px solid var(--border);
  }
  tbody tr + tr td { border-top: 1px solid var(--border); }
  tbody tr:hover td { background: var(--bg-elevated); }
  td:nth-child(2), td:nth-child(5), td:nth-child(6) {
    font-family: ""Cascadia Mono"", Consolas, monospace;
    font-size: 12px;
    color: var(--text-sec);
  }
  select.ctrl-sel {
    background: var(--bg-elevated);
    border: 1px solid var(--border);
    color: var(--text-sec);
    border-radius: 8px;
    padding: 7px 10px;
    font-size: 12px;
    font-family: inherit;
    cursor: pointer;
  }
  .hdr-controls { display: flex; align-items: center; gap: 8px; }
  .status-pill {
    display: inline-flex;
    align-items: center;
    gap: 7px;
    padding: 0;
    background: none;
    font-size: 12px;
    font-weight: 600;
    color: var(--text-sec);
  }
  .status-pill::before {
    content: """";
    width: 6px;
    height: 6px;
    border-radius: 50%;
    background: currentColor;
  }
  .status-pill.done { color: var(--success); }
  .status-pill.active { color: var(--accent); }
  .status-pill.paused { color: var(--warn); }
  .prog-track {
    position: relative;
    width: 100%;
    height: 18px;
    background: transparent;
    border: 0;
    border-radius: 0;
  }
  .prog-track::before {
    content: """";
    position: absolute;
    left: 0;
    right: 0;
    bottom: 0;
    height: 4px;
    background: var(--bg-elevated);
    border-radius: 2px;
  }
  .prog-fill {
    position: absolute;
    left: 0;
    bottom: 0;
    height: 4px;
    background: var(--accent);
    border-radius: 2px;
  }
  .prog-fill.done { background: var(--success); }
  .prog-label {
    position: absolute;
    left: 0;
    top: -2px;
    font-family: ""Cascadia Mono"", Consolas, monospace;
    font-size: 11px;
    color: var(--text-sec);
  }
  .seg-map {
    position: relative;
    height: 4px;
    background: var(--bg-elevated);
    border: 0;
    border-radius: 2px;
    margin-top: 7px;
    overflow: hidden;
  }
  .act-group { display: flex; gap: 6px; }
'''

s = s[:start] + new_css + s[end:]

# Logo: graphite badge, amber mark, warm white cradle
s = s.replace('fill=""#16233b"" stroke=""#10b981""', 'fill=""#1b1e22"" stroke=""#e9a13b""', 1)
s = s.replace('fill=""#38bdf8"" fill-opacity=""0.72""', 'fill=""#e9a13b"" fill-opacity=""0.55""')
s = s.replace('stop-color=""#38bdf8""', 'stop-color=""#f7c474""', 1)
s = s.replace('stop-color=""#10b981""', 'stop-color=""#e9a13b""', 1)
s = s.replace('fill=""#f8fafc""', 'fill=""#f4f1ea""', 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)

# Test 4 asserts the old canvas token; the design changed, so assert the new one.
p = 'tests/TestSuite.cs'
t = io.open(p, encoding='utf-8').read()
t = t.replace('html.IndexOf("#0b0f17", StringComparison.Ordinal) < 0', 'html.IndexOf("#0d0e10", StringComparison.Ordinal) < 0', 1)
io.open(p, 'w', encoding='utf-8', newline='').write(t)
print("dashboard restyled")
