document.addEventListener("DOMContentLoaded", () => {
  const statusDot = document.getElementById("statusDot");
  const statusText = document.getElementById("statusText");
  const chkEnabled = document.getElementById("chkEnabled");
  const txtUrl = document.getElementById("txtUrl");
  const btnSend = document.getElementById("btnSend");
  const txtExts = document.getElementById("txtExts");
  const btnSaveExts = document.getElementById("btnSaveExts");
  const txtExcluded = document.getElementById("txtExcluded");
  const btnSaveExcluded = document.getElementById("btnSaveExcluded");
  const liveList = document.getElementById("liveList");
  const mediaList = document.getElementById("mediaList");
  const tabMediaBtn = document.getElementById("tabMediaBtn");
  const txtLinkFilter = document.getElementById("txtLinkFilter");
  const linkList = document.getElementById("linkList");
  const btnScanLinks = document.getElementById("btnScanLinks");
  const btnSendBatch = document.getElementById("btnSendBatch");
  const msg = document.getElementById("msg");

  let currentTabId = -1;
  let currentTabUrl = "";
  let scannedLinks = [];

  document.querySelectorAll(".tab-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      const target = btn.getAttribute("data-tab");
      document.querySelectorAll(".tab-btn").forEach((b) => b.classList.remove("active"));
      document.querySelectorAll(".tab-panel").forEach((p) => p.classList.remove("active"));
      btn.classList.add("active");
      const panel = document.getElementById("panel-" + target);
      if (panel) panel.classList.add("active");
    });
  });

  function sendMsg(payload) {
    return new Promise((resolve) => {
      try {
        chrome.runtime.sendMessage(payload, (resp) => {
          const err = chrome.runtime.lastError;
          resolve({ res: resp || null, err: err ? (err.message || "runtime error") : null });
        });
      } catch (e) {
        resolve({ res: null, err: e && e.message ? e.message : String(e || "sendMessage error") });
      }
    });
  }

  async function sendCheckStatusWithRetry(maxAttempts = 3, delayMs = 150) {
    let lastErr = null;
    for (let attempt = 0; attempt < maxAttempts; attempt++) {
      const result = await sendMsg({ action: "checkStatus" });
      if (result.res) return { res: result.res, swError: null };
      lastErr = result.err || "no response";
      if (attempt < maxAttempts - 1) await new Promise((r) => setTimeout(r, delayMs));
    }
    return { res: null, swError: lastErr };
  }

  function getStoredServerUrl() {
    return new Promise((resolve) => {
      try {
        chrome.storage.local.get({ serverUrl: "http://127.0.0.1:10014" }, (items) => {
          void chrome.runtime.lastError;
          resolve((items && items.serverUrl) ? items.serverUrl : "http://127.0.0.1:10014");
        });
      } catch {
        resolve("http://127.0.0.1:10014");
      }
    });
  }

  async function probeDirectHttpPing() {
    try {
      const baseUrl = await getStoredServerUrl();
      const controller = new AbortController();
      const timer = setTimeout(() => controller.abort(), 1400);
      const r = await fetch(`${baseUrl}/api/ping`, {
        method: "GET",
        cache: "no-store",
        signal: controller.signal
      });
      clearTimeout(timer);
      if (!r.ok) return { ok: false, error: `HTTP ${r.status}` };
      const j = await r.json().catch(() => null);
      return { ok: Boolean(j && j.ok), error: null };
    } catch (e) {
      return { ok: false, error: e && e.message ? e.message : "network error" };
    }
  }

  function renderLive(downloads) {
    if (!Array.isArray(downloads) || downloads.length === 0) {
      liveList.innerHTML = `<div style="color:var(--text-muted);font-size:11px">Queue empty.</div>`;
      return;
    }
    liveList.innerHTML = "";
    for (const d of downloads.slice(0, 6)) {
      const row = document.createElement("div");
      row.className = "list-item";
      const name = document.createElement("span");
      name.className = "list-name";
      name.textContent = `${d.FileName || "file"} (${Number(d.ProgressPercent || 0).toFixed(0)}% · ${d.Status || ""})`;
      row.appendChild(name);
      if (d.Status !== "Completed" && d.Status !== "Verifying") {
        const btn = document.createElement("button");
        btn.className = "mini-btn";
        btn.textContent = d.Status === "Downloading" || d.Status === "Connecting" ? "Pause" : "Resume";
        btn.addEventListener("click", async () => {
          await sendMsg({ action: "remoteAction", id: d.Id, act: "toggle" });
          void loadLive();
        });
        row.appendChild(btn);
      }
      liveList.appendChild(row);
    }
  }

  async function loadLive() {
    const { res } = await sendMsg({ action: "getLiveDownloads" });
    if (res && res.ok) renderLive(res.downloads);
  }

  function renderMedia(items) {
    tabMediaBtn.textContent = `Media (${items.length})`;
    if (!items || items.length === 0) {
      mediaList.innerHTML = `<div style="color:var(--text-muted);font-size:11px">No media streams detected yet on this tab.</div>`;
      return;
    }
    mediaList.innerHTML = "";
    for (const m of items) {
      const row = document.createElement("div");
      row.className = "list-item";
      const label = document.createElement("span");
      label.className = "list-name";
      label.title = m.url;
      label.textContent = `${m.mime} · ${m.url.split("/").pop().split("?")[0] || m.url}`;
      const btn = document.createElement("button");
      btn.className = "mini-btn";
      btn.textContent = "Fetch";
      btn.addEventListener("click", async () => {
        btn.disabled = true;
        const { res } = await sendMsg({ action: "manualDownload", url: m.url, referer: currentTabUrl, tabId: currentTabId, tabUrl: currentTabUrl });
        msg.textContent = res && res.ok ? "Media stream queued." : (res && res.error ? res.error : "Failed.");
        btn.disabled = false;
      });
      row.appendChild(label);
      row.appendChild(btn);
      mediaList.appendChild(row);
    }
  }

  function renderScannedLinks() {
    const q = (txtLinkFilter.value || "").trim().toLowerCase();
    const filtered = scannedLinks.filter((l) => !q || l.url.toLowerCase().includes(q) || l.text.toLowerCase().includes(q));
    if (filtered.length === 0) {
      linkList.innerHTML = `<div style="color:var(--text-muted);font-size:11px">No matching links.</div>`;
      return;
    }
    linkList.innerHTML = "";
    for (const item of filtered.slice(0, 80)) {
      const row = document.createElement("label");
      row.className = "list-item";
      row.style.cursor = "pointer";
      const cb = document.createElement("input");
      cb.type = "checkbox";
      cb.checked = true;
      cb.dataset.url = item.url;
      const span = document.createElement("span");
      span.className = "list-name";
      span.title = item.url;
      span.textContent = item.url.split("/").pop().split("?")[0] || item.url;
      row.appendChild(cb);
      row.appendChild(span);
      linkList.appendChild(row);
    }
  }

  (async () => {
    chrome.tabs.query({ active: true, currentWindow: true }, async (tabs) => {
      void chrome.runtime.lastError;
      const t = Array.isArray(tabs) && tabs.length > 0 ? tabs[0] : null;
      if (t) {
        currentTabId = typeof t.id === "number" ? t.id : -1;
        currentTabUrl = t.url || "";
        const mRes = await sendMsg({ action: "getTabMedia", tabId: currentTabId });
        if (mRes.res && Array.isArray(mRes.res.items)) renderMedia(mRes.res.items);
      }
    });

    const { res, swError } = await sendCheckStatusWithRetry(3, 150);
    if (res) {
      chkEnabled.checked = Boolean(res.enabled);
      if (Array.isArray(res.extensions)) txtExts.value = res.extensions.join(" ");
      if (Array.isArray(res.excludedHosts)) txtExcluded.value = res.excludedHosts.join(" ");
      else if (res.remoteExcludedHosts) txtExcluded.value = res.remoteExcludedHosts;
    }

    let directPing = null;
    if (!res || (!res.httpAlive && !res.pingAlive)) {
      directPing = await probeDirectHttpPing();
    }

    statusDot.classList.remove("online", "offline");
    if ((res && (res.httpAlive || res.pingAlive)) || (directPing && directPing.ok)) {
      statusDot.classList.add("online");
      statusText.textContent = "connected";
      void loadLive();
    } else if (res && res.nativeAlive) {
      statusDot.classList.add("online");
      statusText.textContent = "host ready";
    } else {
      statusDot.classList.add("offline");
      statusText.textContent = res ? "Hyperfetch closed" : "no response";
      if (swError) msg.textContent = swError;
    }
  })();

  chkEnabled.addEventListener("change", () => {
    chrome.storage.local.set({ enabled: chkEnabled.checked }, () => {
      msg.textContent = chrome.runtime.lastError
        ? ("Error: " + chrome.runtime.lastError.message)
        : (chkEnabled.checked ? "Capture enabled." : "Capture paused.");
    });
  });

  function dispatchManualUrl() {
    const url = txtUrl.value.trim();
    if (!url) return;
    if (!/^https?:\/\//i.test(url)) {
      msg.textContent = "Enter an http:// or https:// URL.";
      return;
    }
    btnSend.disabled = true;
    msg.textContent = "Dispatching...";
    chrome.runtime.sendMessage(
      { action: "manualDownload", url, tabId: currentTabId, tabUrl: currentTabUrl },
      (res) => {
        btnSend.disabled = false;
        const err = chrome.runtime.lastError;
        if (err) {
          msg.textContent = "Extension error: " + (err.message || "sendMessage failed");
          return;
        }
        if (res && res.ok) {
          msg.textContent = "Queued via " + res.transport + ".";
          txtUrl.value = "";
          void loadLive();
        } else {
          msg.textContent = (res && res.error) ? res.error : "Failed. Start Hyperfetch and try again.";
        }
      }
    );
  }

  btnSend.addEventListener("click", dispatchManualUrl);
  txtUrl.addEventListener("keydown", (e) => {
    if (e.key === "Enter") {
      e.preventDefault();
      dispatchManualUrl();
    }
  });

  btnScanLinks.addEventListener("click", async () => {
    if (currentTabId < 0) return;
    msg.textContent = "Scanning page links...";
    const { res } = await sendMsg({ action: "scanPageLinks", tabId: currentTabId });
    if (res && res.ok) {
      scannedLinks = res.links || [];
      renderScannedLinks();
      msg.textContent = `Found ${scannedLinks.length} links.`;
    } else {
      msg.textContent = (res && res.error) ? res.error : "Could not scan page.";
    }
  });

  txtLinkFilter.addEventListener("input", renderScannedLinks);

  btnSendBatch.addEventListener("click", async () => {
    const urls = Array.from(linkList.querySelectorAll("input[type='checkbox']:checked"))
      .map((c) => c.dataset.url)
      .filter(Boolean);
    if (urls.length === 0) {
      msg.textContent = "Select at least one link.";
      return;
    }
    btnSendBatch.disabled = true;
    const { res } = await sendMsg({ action: "batchDownload", urls, referer: currentTabUrl });
    btnSendBatch.disabled = false;
    msg.textContent = res && res.ok ? `Queued ${urls.length} link(s).` : "Batch queue failed.";
  });

  btnSaveExts.addEventListener("click", () => {
    const seen = new Set();
    const list = [];
    for (const raw of txtExts.value.split(/[\s,;]+/)) {
      const item = raw.trim().toLowerCase().replace(/^\.+/, "");
      if (item && !seen.has(item)) {
        seen.add(item);
        list.push(item);
      }
    }
    chrome.storage.local.set({ extensions: list }, () => {
      msg.textContent = chrome.runtime.lastError
        ? ("Error: " + chrome.runtime.lastError.message)
        : ("Saved " + list.length + " file types.");
    });
  });

  btnSaveExcluded.addEventListener("click", () => {
    const seen = new Set();
    const list = [];
    for (const raw of txtExcluded.value.split(/[\s,;]+/)) {
      const item = raw.trim().toLowerCase();
      if (item && !seen.has(item)) {
        seen.add(item);
        list.push(item);
      }
    }
    chrome.storage.local.set({ excludedHosts: list }, () => {
      msg.textContent = chrome.runtime.lastError
        ? ("Error: " + chrome.runtime.lastError.message)
        : ("Saved " + list.length + " excluded domains.");
    });
  });
});
