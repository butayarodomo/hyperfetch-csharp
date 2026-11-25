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
  const msg = document.getElementById("msg");

  async function sendCheckStatusWithRetry(maxAttempts = 3, delayMs = 150) {
    let lastErr = null;
    for (let attempt = 0; attempt < maxAttempts; attempt++) {
      const result = await new Promise((resolve) => {
        try {
          chrome.runtime.sendMessage({ action: "checkStatus" }, (resp) => {
            const err = chrome.runtime.lastError;
            resolve({ res: resp || null, err: err ? (err.message || "runtime error") : null });
          });
        } catch (e) {
          resolve({ res: null, err: e && e.message ? e.message : String(e || "sendMessage error") });
        }
      });
      if (result.res) {
        return { res: result.res, swError: null };
      }
      lastErr = result.err || "no response";
      if (attempt < maxAttempts - 1) {
        await new Promise((r) => setTimeout(r, delayMs));
      }
    }
    return { res: null, swError: lastErr };
  }

  async function getConfiguredServerUrl() {
    return new Promise((resolve) => {
      try {
        chrome.storage.local.get({ serverUrl: "http://127.0.0.1:10014" }, (items) => {
          resolve((items && items.serverUrl) || "http://127.0.0.1:10014");
        });
      } catch {
        resolve("http://127.0.0.1:10014");
      }
    });
  }

  async function probeDirectHttpPing() {
    const baseUrl = await getConfiguredServerUrl();
    const ctrl = new AbortController();
    const timer = setTimeout(() => ctrl.abort(), 2000);
    try {
      const resp = await fetch(`${baseUrl}/api/ping`, {
        cache: "no-store",
        signal: ctrl.signal
      });
      clearTimeout(timer);
      if (!resp.ok) {
        return { ok: false, error: `direct HTTP ${resp.status}` };
      }
      const data = await resp.json();
      return data && data.ok ? { ok: true, error: null } : { ok: false, error: "direct invalid JSON" };
    } catch (e) {
      clearTimeout(timer);
      const errMsg = e && e.name === "AbortError"
        ? "direct timeout (>2000ms)"
        : (e && e.message ? e.message : String(e || "direct fetch failed"));
      return { ok: false, error: errMsg };
    }
  }

  (async () => {
    const { res, swError } = await sendCheckStatusWithRetry(3, 150);
    if (res) {
      chkEnabled.checked = Boolean(res.enabled);
      if (Array.isArray(res.extensions)) txtExts.value = res.extensions.join(" ");
      if (Array.isArray(res.excludedHosts)) {
        txtExcluded.value = res.excludedHosts.join(" ");
      } else if (res.remoteExcludedHosts) {
        txtExcluded.value = res.remoteExcludedHosts;
      }
    }

    let directPing = { ok: false, error: null };
    if (!res || (!res.httpAlive && !res.pingAlive)) {
      directPing = await probeDirectHttpPing();
    }

    const diagEl = typeof msg !== "undefined" ? msg : document.getElementById("msg");
    statusDot.classList.remove("online", "offline");

    if ((res && (res.httpAlive || res.pingAlive)) || directPing.ok) {
      statusDot.classList.add("online");
      statusText.textContent = "connected";
      if (diagEl && diagEl.dataset && diagEl.dataset.diag) {
        diagEl.textContent = "";
        delete diagEl.dataset.diag;
      }
    } else if (res && res.nativeAlive) {
      statusDot.classList.add("online");
      statusText.textContent = "host ready";
      if (diagEl && diagEl.dataset && diagEl.dataset.diag) {
        diagEl.textContent = "";
        delete diagEl.dataset.diag;
      }
    } else {
      statusDot.classList.add("offline");
      statusText.textContent = res ? "HyperFetch closed" : "no response";
      if (diagEl) {
        const parts = [];
        if (swError) parts.push(`SW: ${swError}`);
        if (res && res.httpError) parts.push(`HTTP: ${res.httpError}`);
        if (directPing.error) parts.push(`Direct: ${directPing.error}`);
        if (res && res.nativeError) parts.push(`Host: ${res.nativeError}`);
        if (parts.length > 0) {
          diagEl.textContent = parts.join(" | ");
          diagEl.dataset.diag = "1";
        }
      }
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
    chrome.tabs.query({ active: true, currentWindow: true }, (tabs) => {
      void chrome.runtime.lastError;
      const activeTab = Array.isArray(tabs) && tabs.length > 0 ? tabs[0] : null;
      chrome.runtime.sendMessage(
        {
          action: "manualDownload",
          url,
          tabId: activeTab && typeof activeTab.id === "number" ? activeTab.id : -1,
          tabUrl: activeTab && activeTab.url ? activeTab.url : ""
        },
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
          } else {
            msg.textContent = (res && res.error) ? res.error : "Failed. Start HyperFetch.exe and try again.";
          }
        }
      );
    });
  }

  btnSend.addEventListener("click", dispatchManualUrl);
  txtUrl.addEventListener("keydown", (e) => {
    if (e.key === "Enter") {
      e.preventDefault();
      dispatchManualUrl();
    }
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
