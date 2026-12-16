const NATIVE_HOST_NAME = "com.hyperfetch.host";
const LOCAL_HTTP_ENDPOINT = "http://127.0.0.1:10014";
const SYNC_INTERVAL_MS = 30000;
const MAX_HEADER_CACHE_SIZE = 400;
const HEADER_CACHE_TTL_MS = 90000;
const MAX_CAPTURED_IDS = 250;

const DEFAULT_EXTENSIONS = [
  "00*", "3gp", "7z", "aac", "ace", "aif", "apk", "arj", "asf", "avi", "bin",
  "bz2", "dat", "dmg", "doc", "docx", "exe", "flac", "flv", "gz", "gzip", "img",
  "iso", "lzh", "m4a", "m4v", "mkv", "mov", "mp3", "mp4", "mpa", "mpe",
  "mpeg", "mpg", "msi", "msu", "ogg", "ogv", "pdf", "plj", "pps", "ppt",
  "pptx", "qt", "r0*", "r1*", "ra", "rar", "rm", "rmvb", "sea", "sit",
  "sitx", "tar", "tgz", "tif", "tiff", "wav", "webm", "wma", "wmv",
  "xls", "xlsx", "xz", "z", "zip", "zst"
];

const DEFAULT_EXCLUDED_HOSTS = [
  "web.telegram.org",
  "webk.telegram.org",
  "webz.telegram.org",
  "web.whatsapp.com"
];

const MIME_EXT_MAP = {
  "application/zip": "zip",
  "application/x-zip-compressed": "zip",
  "application/x-rar": "rar",
  "application/x-rar-compressed": "rar",
  "application/vnd.rar": "rar",
  "application/x-compressed": "rar",
  "application/x-7z-compressed": "7z",
  "application/pdf": "pdf",
  "application/x-msdownload": "exe",
  "application/x-ms-dos-executable": "exe",
  "application/x-dosexec": "exe",
  "application/vnd.microsoft.portable-executable": "exe",
  "application/x-msi": "msi",
  "application/vnd.android.package-archive": "apk",
  "application/x-iso9660-image": "iso",
  "application/gzip": "gz",
  "application/x-gzip": "gz",
  "application/x-tar": "tar",
  "application/x-bzip2": "bz2",
  "application/x-xz": "xz",
  "application/zstd": "zst",
  "video/mp4": "mp4",
  "video/x-matroska": "mkv",
  "video/webm": "webm",
  "video/x-msvideo": "avi",
  "audio/mpeg": "mp3",
  "audio/flac": "flac",
  "audio/mp4": "m4a"
};

const NON_BINARY_WEB_EXTENSIONS = new Set([
  "html", "htm", "xhtml", "txt", "csv", "json", "xml", "js", "css",
  "png", "jpg", "jpeg", "gif", "webp", "svg", "ico", "bmp"
]);

const CAPTURED_HEADER_NAMES = new Set([
  "referer",
  "cookie",
  "user-agent",
  "authorization",
  "accept",
  "origin",
  "accept-language"
]);

const requestHeaderCache = new Map();
const capturedDownloadIds = new Set();
const bypassUrls = new Map();
const tabMediaMap = new Map();
const MAX_BYPASS_URLS = 32;
const BYPASS_TTL_MS = 10000;
const MAX_MEDIA_PER_TAB = 50;
const MAX_MEDIA_TABS = 60;
let cachedAuthToken = "";
let lastHeaderCleanupAt = 0;
let lastSyncAttemptAt = 0;
let lastSyncError = null;
let inFlightSyncPromise = null;

function rememberBypassUrl(url) {
  if (!url) return;
  const now = Date.now();
  for (const [k, ts] of bypassUrls.entries()) {
    if (now - ts > BYPASS_TTL_MS) bypassUrls.delete(k);
  }
  bypassUrls.set(url, now);
  while (bypassUrls.size > MAX_BYPASS_URLS) {
    const oldest = bypassUrls.keys().next().value;
    bypassUrls.delete(oldest);
  }
}

function isBypassedUrl(url, altUrl) {
  const now = Date.now();
  for (const cand of [url, altUrl]) {
    if (!cand) continue;
    const ts = bypassUrls.get(cand);
    if (ts && now - ts <= BYPASS_TTL_MS) {
      bypassUrls.delete(cand);
      return true;
    }
  }
  return false;
}

function persistTabMediaSession() {
  try {
    if (!chrome.storage || !chrome.storage.session) return;
    const obj = {};
    for (const [k, v] of tabMediaMap.entries()) {
      obj[String(k)] = v;
    }
    chrome.storage.session.set({ hfTabMediaMap: obj }, () => {
      void chrome.runtime.lastError;
    });
  } catch {}
}

function restoreTabMediaSession() {
  try {
    if (!chrome.storage || !chrome.storage.session) return;
    chrome.storage.session.get({ hfTabMediaMap: null }, (res) => {
      void chrome.runtime.lastError;
      if (!res || !res.hfTabMediaMap || typeof res.hfTabMediaMap !== "object") return;
      for (const [k, list] of Object.entries(res.hfTabMediaMap)) {
        const tabId = Number(k);
        if (!Number.isNaN(tabId) && tabId >= 0 && Array.isArray(list) && !tabMediaMap.has(tabId)) {
          tabMediaMap.set(tabId, list);
        }
      }
    });
  } catch {}
}

restoreTabMediaSession();

function updateTabBadge(tabId) {
  if (typeof tabId !== "number" || tabId < 0) return;
  try {
    const list = tabMediaMap.get(tabId);
    const count = list ? list.length : 0;
    chrome.action.setBadgeText({ tabId, text: count > 0 ? String(count) : "" }, () => {
      void chrome.runtime.lastError;
    });
    if (count > 0) {
      chrome.action.setBadgeBackgroundColor({ tabId, color: "#7c72f6" }, () => {
        void chrome.runtime.lastError;
      });
    }
  } catch {}
}

chrome.tabs.onRemoved.addListener((tabId) => {
  if (tabMediaMap.delete(tabId)) persistTabMediaSession();
});

chrome.tabs.onUpdated.addListener((tabId, changeInfo) => {
  if (changeInfo && changeInfo.url) {
    if (tabMediaMap.delete(tabId)) persistTabMediaSession();
    updateTabBadge(tabId);
  }
});

const MEDIA_MIME_PREFIXES = ["video/", "audio/"];
const MEDIA_MIME_EXACT = new Set([
  "application/vnd.apple.mpegurl",
  "application/x-mpegurl",
  "application/dash+xml"
]);

chrome.webRequest.onResponseStarted.addListener(
  (details) => {
    if (!details || details.tabId < 0 || !details.url) return;
    const url = details.url;
    if (!url.startsWith("http://") && !url.startsWith("https://")) return;
    if (url.startsWith("http://127.0.0.1") || url.startsWith("http://localhost")) return;

    let mime = "";
    let size = 0;
    if (Array.isArray(details.responseHeaders)) {
      for (const h of details.responseHeaders) {
        if (!h.name) continue;
        const n = h.name.toLowerCase();
        if (n === "content-type" && h.value) mime = h.value.split(";")[0].trim().toLowerCase();
        else if (n === "content-length" && h.value) size = Number(h.value) || 0;
      }
    }

    const cleanPath = url.split("?")[0].split("#")[0].toLowerCase();
    const isPlaylist = cleanPath.endsWith(".m3u8") || cleanPath.endsWith(".mpd");
    const isMediaMime = MEDIA_MIME_EXACT.has(mime) || MEDIA_MIME_PREFIXES.some((p) => mime.startsWith(p));
    if (!isPlaylist && !isMediaMime) return;
    if (!isPlaylist && size > 0 && size < 128 * 1024) return;

    let list = tabMediaMap.get(details.tabId);
    if (!list) {
      while (tabMediaMap.size >= MAX_MEDIA_TABS) {
        const oldestTab = tabMediaMap.keys().next().value;
        tabMediaMap.delete(oldestTab);
      }
      list = [];
      tabMediaMap.set(details.tabId, list);
    }
    if (list.some((item) => item.url === url)) return;
    if (list.length >= MAX_MEDIA_PER_TAB) list.shift();
    list.push({
      url,
      mime: mime || (isPlaylist ? "application/x-mpegurl" : "video/mp4"),
      size,
      ts: Date.now()
    });
    persistTabMediaSession();
    updateTabBadge(details.tabId);
  },
  { urls: ["<all_urls>"] },
  ["responseHeaders"]
);

function rememberCapturedDownloadId(id) {
  if (capturedDownloadIds.has(id)) {
    capturedDownloadIds.delete(id);
  }
  capturedDownloadIds.add(id);
  while (capturedDownloadIds.size > MAX_CAPTURED_IDS) {
    const oldest = capturedDownloadIds.values().next().value;
    capturedDownloadIds.delete(oldest);
  }
}

function cleanupHeaderCache(now) {
  if (now - lastHeaderCleanupAt >= 15000) {
    lastHeaderCleanupAt = now;
    const cutoff = now - HEADER_CACHE_TTL_MS;
    for (const [k, v] of requestHeaderCache.entries()) {
      if (v.ts < cutoff) requestHeaderCache.delete(k);
    }
  }
  while (requestHeaderCache.size > MAX_HEADER_CACHE_SIZE) {
    const oldestKey = requestHeaderCache.keys().next().value;
    requestHeaderCache.delete(oldestKey);
  }
}

const SEND_HEADER_OPTS = (
  chrome.webRequest &&
  chrome.webRequest.OnBeforeSendHeadersOptions &&
  chrome.webRequest.OnBeforeSendHeadersOptions.EXTRA_HEADERS
)
  ? ["requestHeaders", "extraHeaders"]
  : ["requestHeaders"];

chrome.webRequest.onBeforeSendHeaders.addListener(
  (details) => {
    if (!details || !details.url || !details.requestHeaders) return;
    const url = details.url;
    if (
      (!url.startsWith("http://") && !url.startsWith("https://")) ||
      url.startsWith("http://127.0.0.1") ||
      url.startsWith("http://localhost")
    ) {
      return;
    }

    const map = {};
    let hasHeader = false;
    for (const h of details.requestHeaders) {
      if (!h.name || !h.value) continue;
      if (CAPTURED_HEADER_NAMES.has(h.name.toLowerCase())) {
        map[h.name] = h.value;
        hasHeader = true;
      }
    }
    if (!hasHeader) return;

    const now = Date.now();
    if (requestHeaderCache.has(url)) {
      requestHeaderCache.delete(url);
    }
    requestHeaderCache.set(url, { headers: map, ts: now });
    if (requestHeaderCache.size > MAX_HEADER_CACHE_SIZE) {
      cleanupHeaderCache(now);
    }
  },
  { urls: ["<all_urls>"] },
  SEND_HEADER_OPTS
);

function parsePatternList(value, fallback) {
  let parts = [];
  if (Array.isArray(value)) {
    parts = value;
  } else if (typeof value === "string") {
    parts = value.split(/[\s,;]+/);
  }
  const seen = new Set();
  const out = [];
  for (const raw of parts) {
    if (typeof raw !== "string") continue;
    const item = raw.trim().toLowerCase().replace(/^\.+/, "");
    if (!item || seen.has(item)) continue;
    seen.add(item);
    out.push(item);
  }
  if (out.length === 0 && Array.isArray(fallback)) return [...fallback];
  return out;
}

function getSettings() {
  return new Promise((resolve) => {
    chrome.storage.local.get(
      {
        enabled: true,
        extensions: DEFAULT_EXTENSIONS,
        excludedHosts: DEFAULT_EXCLUDED_HOSTS,
        serverUrl: LOCAL_HTTP_ENDPOINT,
        authToken: "",
        lastRemoteExtensionsRaw: "",
        lastRemoteExcludedHostsRaw: ""
      },
      (items) => {
        if (items && items.authToken) cachedAuthToken = items.authToken;
        resolve(items);
      }
    );
  });
}

function buildAuthHeaders(extra, token) {
  const h = Object.assign({}, extra || {});
  const t = token || cachedAuthToken;
  if (t) h["X-Hyperfetch-Token"] = t;
  return h;
}

async function refreshTokenFromNativeHost() {
  return new Promise((resolve) => {
    try {
      chrome.runtime.sendNativeMessage(NATIVE_HOST_NAME, { type: "ping" }, (resp) => {
        if (chrome.runtime.lastError || !resp || !resp.ok) {
          resolve(null);
          return;
        }
        const updates = {};
        if (resp.token) {
          cachedAuthToken = String(resp.token);
          updates.authToken = cachedAuthToken;
        }
        if (resp.port && Number(resp.port) > 0) {
          updates.serverUrl = "http://127.0.0.1:" + Number(resp.port);
        }
        if (Object.keys(updates).length > 0) {
          chrome.storage.local.set(updates, () => {
            void chrome.runtime.lastError;
            resolve(updates);
          });
        } else {
          resolve(null);
        }
      });
    } catch {
      resolve(null);
    }
  });
}

async function syncServerSettings(force = false) {
  const now = Date.now();
  if (inFlightSyncPromise) {
    return inFlightSyncPromise;
  }
  if (!force && now - lastSyncAttemptAt < SYNC_INTERVAL_MS) return null;
  lastSyncAttemptAt = now;
  lastSyncError = null;

  inFlightSyncPromise = (async () => {
    const settings = await getSettings();
    const serverUrl = settings.serverUrl || LOCAL_HTTP_ENDPOINT;
    const ctrl = new AbortController();
    const timer = setTimeout(() => ctrl.abort(), 2000);
    try {
      let resp = await fetch(`${serverUrl}/api/status`, {
        cache: "no-store",
        headers: buildAuthHeaders({}, settings.authToken),
        signal: ctrl.signal
      });
      if (resp.status === 401) {
        const refreshed = await refreshTokenFromNativeHost();
        if (refreshed && refreshed.authToken) {
          const nextUrl = refreshed.serverUrl || serverUrl;
          resp = await fetch(`${nextUrl}/api/status`, {
            cache: "no-store",
            headers: buildAuthHeaders({}, refreshed.authToken),
            signal: ctrl.signal
          });
        }
      }
      if (!resp.ok) {
        lastSyncError = `HTTP ${resp.status}`;
        return null;
      }
      const data = await resp.json();
      if (!data) {
        lastSyncError = "empty JSON";
        return null;
      }

      const updates = {};
      if (typeof data.capturedExtensions === "string") {
        const rawExt = data.capturedExtensions.trim();
        if (rawExt && rawExt !== settings.lastRemoteExtensionsRaw) {
          updates.extensions = parsePatternList(rawExt, DEFAULT_EXTENSIONS);
          updates.lastRemoteExtensionsRaw = rawExt;
        }
      }
      if (typeof data.excludedHosts === "string") {
        const rawExcl = data.excludedHosts.trim();
        if (rawExcl !== settings.lastRemoteExcludedHostsRaw) {
          updates.excludedHosts = parsePatternList(rawExcl, []);
          updates.lastRemoteExcludedHostsRaw = rawExcl;
        }
      }
      if (Object.keys(updates).length > 0) {
        await new Promise((res) => chrome.storage.local.set(updates, () => {
          void chrome.runtime.lastError;
          res();
        }));
      }
      return data;
    } catch (err) {
      lastSyncError = err && err.name === "AbortError"
        ? "timeout (>2000ms)"
        : (err && err.message ? err.message : String(err || "fetch failed"));
      return null;
    } finally {
      clearTimeout(timer);
      inFlightSyncPromise = null;
    }
  })();

  return inFlightSyncPromise;
}

async function probeLocalPing(serverUrl) {
  const baseUrl = serverUrl || LOCAL_HTTP_ENDPOINT;
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), 2000);
  try {
    const resp = await fetch(`${baseUrl}/api/ping`, {
      cache: "no-store",
      signal: ctrl.signal
    });
    clearTimeout(timer);
    if (!resp.ok) {
      return { ok: false, error: `ping HTTP ${resp.status}` };
    }
    const data = await resp.json();
    if (data && data.ok) {
      return { ok: true, error: null };
    }
    return { ok: false, error: "ping invalid payload" };
  } catch (err) {
    clearTimeout(timer);
    const errMsg = err && err.name === "AbortError"
      ? "ping timeout (>2000ms)"
      : (err && err.message ? err.message : String(err || "ping failed"));
    return { ok: false, error: errMsg };
  }
}

function isExcludedUrl(urlStr, userExcludedHosts) {
  if (!urlStr) return false;
  try {
    const parsed = new URL(urlStr);
    const host = parsed.hostname.toLowerCase();
    const pathname = parsed.pathname.toLowerCase();

    // Telegram Web endpoints stream decrypted chunks via internal MTProto WebWorker/ServiceWorker.
    // External HTTP download managers receive 302/HTML fallback instead of file stream.
    if (
      host === "web.telegram.org" ||
      host === "webk.telegram.org" ||
      host === "webz.telegram.org" ||
      host.endsWith(".web.telegram.org") ||
      (host.endsWith(".telegram.org") && (pathname.startsWith("/k/d/") || pathname.startsWith("/k/stream/") || pathname.startsWith("/a/stream/")))
    ) {
      return true;
    }

    if (host === "web.whatsapp.com" || host.endsWith(".web.whatsapp.com")) {
      return true;
    }

    const list = Array.isArray(userExcludedHosts) ? userExcludedHosts : DEFAULT_EXCLUDED_HOSTS;
    for (let pattern of list) {
      if (!pattern) continue;
      pattern = pattern.trim().toLowerCase();
      if (!pattern) continue;
      if (pattern.startsWith("*.")) {
        const root = pattern.slice(2);
        if (host === root || host.endsWith("." + root)) return true;
      } else {
        if (host === pattern || host.endsWith("." + pattern)) return true;
      }
    }
  } catch {}
  return false;
}

function extractExtension(fileNameOrUrl) {
  if (!fileNameOrUrl) return "";
  try {
    const clean = fileNameOrUrl.split("?")[0].split("#")[0];
    const base = clean.substring(Math.max(clean.lastIndexOf("/"), clean.lastIndexOf("\\")) + 1);
    const dot = base.lastIndexOf(".");
    if (dot <= 0 || dot === base.length - 1) return "";
    const ext = base.substring(dot + 1).toLowerCase().trim();
    return /^[a-z0-9]{1,12}$/.test(ext) ? ext : "";
  } catch {
    return "";
  }
}

function extractExtensionFromQuery(urlStr) {
  if (!urlStr) return "";
  try {
    const parsed = new URL(urlStr);
    const paramNames = ["filename", "file", "name", "download", "response-content-disposition", "rscd"];
    for (const key of paramNames) {
      const val = parsed.searchParams.get(key);
      if (!val) continue;
      const ext = extractExtension(val);
      if (ext) return ext;
    }
  } catch {}
  return "";
}

function inferCandidateExtensions(downloadItem, primaryUrl, altUrl) {
  const candidates = [];
  const add = (ext) => {
    if (ext && candidates.indexOf(ext) === -1) candidates.push(ext);
  };

  add(extractExtension(downloadItem && downloadItem.filename ? downloadItem.filename : ""));
  add(extractExtension(primaryUrl));
  add(extractExtension(altUrl));
  add(extractExtensionFromQuery(primaryUrl));
  add(extractExtensionFromQuery(altUrl));

  const rawMime = downloadItem && downloadItem.mime ? String(downloadItem.mime).split(";")[0].trim().toLowerCase() : "";
  if (rawMime && MIME_EXT_MAP[rawMime]) add(MIME_EXT_MAP[rawMime]);

  return candidates;
}

function shouldCaptureDownload(downloadItem, primaryUrl, altUrl, allowedPatterns) {
  const candidates = inferCandidateExtensions(downloadItem, primaryUrl, altUrl);
  for (const ext of candidates) {
    if (isAllowedExtension(ext, allowedPatterns)) return true;
  }

  const rawMime = downloadItem && downloadItem.mime ? String(downloadItem.mime).split(";")[0].trim().toLowerCase() : "";
  const totalBytes = downloadItem && typeof downloadItem.totalBytes === "number" ? downloadItem.totalBytes : 0;
  if (totalBytes >= 10 * 1024 * 1024 && rawMime === "application/octet-stream") {
    const hasWebExt = candidates.some((ext) => NON_BINARY_WEB_EXTENSIONS.has(ext));
    if (!hasWebExt) return true;
  }

  return false;
}

function matchesExtensionPattern(ext, pattern) {
  if (!ext || !pattern) return false;
  const normalizedExt = ext.toLowerCase();
  const normalizedPat = pattern.trim().toLowerCase().replace(/^\.+/, "");
  if (!normalizedPat) return false;
  if (normalizedPat.indexOf("*") === -1 && normalizedPat.indexOf("?") === -1) {
    return normalizedExt === normalizedPat;
  }
  const regexBody = normalizedPat
    .replace(/[.+^${}()|[\]\\]/g, "\\$&")
    .replace(/\*/g, ".*")
    .replace(/\?/g, ".");
  return new RegExp("^" + regexBody + "$").test(normalizedExt);
}

function isAllowedExtension(ext, patterns) {
  if (!ext) return false;
  const list = parsePatternList(patterns, DEFAULT_EXTENSIONS);
  for (const pat of list) {
    if (matchesExtensionPattern(ext, pat)) return true;
  }
  return false;
}

function isGofileShareUrl(urlStr) {
  if (!urlStr) return false;
  try {
    const parsed = new URL(urlStr);
    const host = parsed.hostname.toLowerCase();
    const isGofile = host === "gofile.io" || host.endsWith(".gofile.io");
    return isGofile && parsed.pathname.toLowerCase().startsWith("/d/");
  } catch {
    return false;
  }
}

function sendGofileCaptureMessage(tabId) {
  return new Promise((resolve) => {
    try {
      chrome.tabs.sendMessage(tabId, { action: "hyperfetch_gofile_capture" }, (res) => {
        if (chrome.runtime.lastError || !res) resolve(null);
        else resolve(res);
      });
    } catch {
      resolve(null);
    }
  });
}

async function triggerGofileTabDownload(tabId) {
  if (typeof tabId !== "number" || tabId < 0) return null;

  let res = await sendGofileCaptureMessage(tabId);
  if (res) return res;

  if (chrome.scripting && typeof chrome.scripting.executeScript === "function") {
    try {
      await chrome.scripting.executeScript({
        target: { tabId },
        files: ["gofile_content.js"]
      });
      res = await sendGofileCaptureMessage(tabId);
      if (res) return res;
    } catch {}
  }

  return null;
}

async function resolveGofileTargetTabId(targetUrl, preferredTabId, preferredTabUrl) {
  const cleanTarget = String(targetUrl || "").split("#")[0].replace(/\/+$/, "");
  if (
    typeof preferredTabId === "number" &&
    preferredTabId >= 0 &&
    preferredTabUrl &&
    preferredTabUrl.split("#")[0].replace(/\/+$/, "") === cleanTarget
  ) {
    return preferredTabId;
  }
  return new Promise((resolve) => {
    try {
      chrome.tabs.query({}, (tabs) => {
        if (chrome.runtime.lastError || !Array.isArray(tabs)) {
          resolve(-1);
          return;
        }
        const match = tabs.find(
          (t) => t.url && t.url.split("#")[0].replace(/\/+$/, "") === cleanTarget
        );
        resolve(match && typeof match.id === "number" ? match.id : -1);
      });
    } catch {
      resolve(-1);
    }
  });
}

function getCookiesHeader(url) {
  return new Promise((resolve) => {
    if (!url) {
      resolve("");
      return;
    }
    try {
      chrome.cookies.getAll({ url }, (cookies) => {
        if (chrome.runtime.lastError || !Array.isArray(cookies) || cookies.length === 0) {
          resolve("");
          return;
        }
        resolve(cookies.map((c) => `${c.name}=${c.value}`).join("; "));
      });
    } catch {
      resolve("");
    }
  });
}

function sendViaNativeHost(payload) {
  return new Promise((resolve) => {
    let settled = false;
    const finish = (ok) => {
      if (settled) return;
      settled = true;
      clearTimeout(guard);
      resolve(ok);
    };
    const guard = setTimeout(() => finish(false), 5000);
    try {
      chrome.runtime.sendNativeMessage(
        NATIVE_HOST_NAME,
        { type: "download", ...payload },
        (response) => {
          if (chrome.runtime.lastError || !response || !response.ok) finish(false);
          else finish(true);
        }
      );
    } catch {
      finish(false);
    }
  });
}

async function sendViaLocalHttp(payload, serverUrl, authToken) {
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), 2000);
  try {
    let resp = await fetch(`${serverUrl}/api/downloads`, {
      method: "POST",
      cache: "no-store",
      headers: buildAuthHeaders({ "Content-Type": "application/json" }, authToken),
      body: JSON.stringify(payload),
      signal: ctrl.signal
    });
    if (resp.status === 401) {
      const refreshed = await refreshTokenFromNativeHost();
      if (refreshed && refreshed.authToken) {
        const nextUrl = refreshed.serverUrl || serverUrl;
        resp = await fetch(`${nextUrl}/api/downloads`, {
          method: "POST",
          cache: "no-store",
          headers: buildAuthHeaders({ "Content-Type": "application/json" }, refreshed.authToken),
          body: JSON.stringify(payload),
          signal: ctrl.signal
        });
      }
    }
    if (resp.status === 400) {
      const errJson = await resp.json().catch(() => null);
      if (errJson && typeof errJson.error === "string" && errJson.error.toLowerCase().includes("excluded")) {
        return { ok: false, excluded: true };
      }
    }
    if (!resp.ok) return { ok: false, excluded: false };
    const data = await resp.json();
    return { ok: Boolean(data && data.ok), excluded: false };
  } catch {
    return { ok: false, excluded: false };
  } finally {
    clearTimeout(timer);
  }
}

async function dispatchToHyperFetch(payload) {
  const settings = await getSettings();
  const httpRes = await sendViaLocalHttp(payload, settings.serverUrl || LOCAL_HTTP_ENDPOINT, settings.authToken);
  if (httpRes.ok) return { ok: true, transport: "http" };
  if (httpRes.excluded) return { ok: false, transport: "http", excluded: true, error: "Excluded domain (downloaded in browser)." };

  const nativeOk = await sendViaNativeHost(payload);
  if (nativeOk) {
    void refreshTokenFromNativeHost();
    return { ok: true, transport: "native" };
  }

  return { ok: false, transport: "none", error: "Hyperfetch daemon unreachable. Start Hyperfetch and retry." };
}

async function dispatchBatchToHyperFetch(batchPayload) {
  const settings = await getSettings();
  const serverUrl = settings.serverUrl || LOCAL_HTTP_ENDPOINT;
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), 3000);
  try {
    let resp = await fetch(`${serverUrl}/api/batch`, {
      method: "POST",
      cache: "no-store",
      headers: buildAuthHeaders({ "Content-Type": "application/json" }, settings.authToken),
      body: JSON.stringify(batchPayload),
      signal: ctrl.signal
    });
    if (resp.status === 401) {
      const refreshed = await refreshTokenFromNativeHost();
      if (refreshed && refreshed.authToken) {
        const nextUrl = refreshed.serverUrl || serverUrl;
        resp = await fetch(`${nextUrl}/api/batch`, {
          method: "POST",
          cache: "no-store",
          headers: buildAuthHeaders({ "Content-Type": "application/json" }, refreshed.authToken),
          body: JSON.stringify(batchPayload),
          signal: ctrl.signal
        });
      }
    }
    clearTimeout(timer);
    if (resp.ok) {
      const d = await resp.json();
      if (d && d.ok) return { ok: true, transport: "http", queued: d.queued || 0 };
    }
  } catch {
    clearTimeout(timer);
  }

  return new Promise((resolve) => {
    try {
      chrome.runtime.sendNativeMessage(NATIVE_HOST_NAME, { type: "batch", ...batchPayload }, (resp) => {
        if (chrome.runtime.lastError || !resp || !resp.ok) resolve({ ok: false, error: "Daemon unreachable" });
        else resolve({ ok: true, transport: "native" });
      });
    } catch {
      resolve({ ok: false, error: "Daemon unreachable" });
    }
  });
}

async function buildCapturePayload(url, fileName, referrer, fileSize, altUrl) {
  const cached = requestHeaderCache.get(url) || (altUrl ? requestHeaderCache.get(altUrl) : null);
  const headers = cached ? { ...cached.headers } : {};
  let cookies = await getCookiesHeader(url);
  if (!cookies && altUrl && altUrl !== url) {
    cookies = await getCookiesHeader(altUrl);
  }

  return {
    url,
    fileName: fileName || "",
    referer: referrer || headers["Referer"] || headers["referer"] || "",
    cookies: cookies || headers["Cookie"] || headers["cookie"] || "",
    userAgent: navigator.userAgent,
    fileSize: typeof fileSize === "number" && fileSize > 0 ? fileSize : 0,
    headers
  };
}

async function handleBrowserDownloadIntercept(downloadItem, safeSuggest, clearSafetyTimer) {
  try {
    if (!downloadItem || !downloadItem.url) {
      safeSuggest();
      return;
    }
    const primaryUrl = downloadItem.finalUrl || downloadItem.url;
    const altUrl = downloadItem.finalUrl && downloadItem.url && downloadItem.finalUrl !== downloadItem.url
      ? downloadItem.url
      : "";
    if (!primaryUrl.startsWith("http://") && !primaryUrl.startsWith("https://")) {
      safeSuggest();
      return;
    }
    if (capturedDownloadIds.has(downloadItem.id)) {
      safeSuggest();
      return;
    }

    if (lastSyncAttemptAt === 0) {
      await Promise.race([
        syncServerSettings(false),
        new Promise((r) => setTimeout(r, 400))
      ]);
    } else {
      void syncServerSettings(false);
    }

    const settings = await getSettings();
    if (!settings.enabled) {
      safeSuggest();
      return;
    }

    if (isBypassedUrl(primaryUrl, altUrl)) {
      safeSuggest();
      return;
    }

    if (isExcludedUrl(primaryUrl, settings.excludedHosts)) {
      safeSuggest();
      return;
    }

    const candidateName = downloadItem.filename || "";
    if (!shouldCaptureDownload(downloadItem, primaryUrl, altUrl, settings.extensions || DEFAULT_EXTENSIONS)) {
      safeSuggest();
      return;
    }

    rememberCapturedDownloadId(downloadItem.id);
    const payload = await buildCapturePayload(
      primaryUrl,
      candidateName ? candidateName.split(/[\\/]/).pop() : "",
      downloadItem.referrer || "",
      downloadItem.totalBytes || 0,
      altUrl
    );

    const res = await dispatchToHyperFetch(payload);
    if (res.ok) {
      clearSafetyTimer();
      chrome.downloads.cancel(downloadItem.id, () => {
        if (chrome.runtime.lastError) {
          capturedDownloadIds.delete(downloadItem.id);
          safeSuggest();
          return;
        }
        chrome.downloads.erase({ id: downloadItem.id }, () => {
          void chrome.runtime.lastError;
        });
      });
    } else {
      capturedDownloadIds.delete(downloadItem.id);
      safeSuggest();
    }
  } catch {
    safeSuggest();
  }
}

if (chrome.downloads && chrome.downloads.onDeterminingFilename) {
  chrome.downloads.onDeterminingFilename.addListener((downloadItem, suggest) => {
    let suggested = false;
    let safetyTimer = null;
    function clearSafetyTimer() {
      if (safetyTimer) {
        clearTimeout(safetyTimer);
        safetyTimer = null;
      }
    }
    function safeSuggest(arg) {
      clearSafetyTimer();
      if (suggested) return;
      suggested = true;
      try {
        suggest(arg);
      } catch {}
    }

    safetyTimer = setTimeout(() => safeSuggest(), 4800);
    void handleBrowserDownloadIntercept(downloadItem, safeSuggest, clearSafetyTimer);
    return true;
  });
} else if (chrome.downloads && chrome.downloads.onCreated) {
  chrome.downloads.onCreated.addListener((downloadItem) => {
    void handleBrowserDownloadIntercept(downloadItem, () => {}, () => {});
  });
}

function setupContextMenus() {
  chrome.contextMenus.removeAll(() => {
    void chrome.runtime.lastError;
    chrome.contextMenus.create({
      id: "hyperfetch_download_link",
      title: "Download with Hyperfetch",
      contexts: ["link", "video", "audio", "image"]
    }, () => { void chrome.runtime.lastError; });
    chrome.contextMenus.create({
      id: "hyperfetch_download_page",
      title: "Send page URL to Hyperfetch",
      contexts: ["page"]
    }, () => { void chrome.runtime.lastError; });
    chrome.contextMenus.create({
      id: "hyperfetch_batch_links",
      title: "Download all links on page with Hyperfetch",
      contexts: ["page"]
    }, () => { void chrome.runtime.lastError; });
  });
}

chrome.runtime.onInstalled.addListener(() => {
  setupContextMenus();
  void syncServerSettings(true);
});

chrome.runtime.onStartup.addListener(() => {
  void syncServerSettings(true);
});

void syncServerSettings(false);

async function handleGofileShareDispatch(targetUrl, tabId, tabUrl, referer) {
  // The daemon resolves the share itself (guest account + website token + listing + account
  // cookie), which is the only path that works when gofile.io is blocked in the browser too.
  // The in-page Download click stays as a fallback for an unreachable daemon.
  const direct = await dispatchToHyperFetch(
    await buildCapturePayload(targetUrl, "", referer || targetUrl, 0, tabUrl || targetUrl)
  );
  if (direct && direct.ok) return direct;

  const resolvedTabId = await resolveGofileTargetTabId(targetUrl, tabId, tabUrl);
  const gofileRes = await triggerGofileTabDownload(resolvedTabId);
  if (gofileRes && gofileRes.ok) {
    if (gofileRes.directUrl) {
      const payload = await buildCapturePayload(gofileRes.directUrl, "", referer || targetUrl, 0, targetUrl);
      return dispatchToHyperFetch(payload);
    }
    return { ok: true, transport: "gofile-tab" };
  }
  if (gofileRes && gofileRes.reason === "multiple_files") {
    return { ok: false, error: "Multiple files on this Gofile page. Click the Download button next to the file you want." };
  }
  return { ok: false, error: "Hyperfetch daemon unreachable and the Gofile page click failed. Start Hyperfetch, then retry." };
}

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  try {
    if (info.menuItemId === "hyperfetch_batch_links" && tab && typeof tab.id === "number") {
      const results = await chrome.scripting.executeScript({
        target: { tabId: tab.id },
        func: () => Array.from(document.querySelectorAll("a[href]"))
          .map((a) => a.href)
          .filter((u) => /^https?:\/\//i.test(u))
      });
      const links = results && results[0] && Array.isArray(results[0].result) ? results[0].result : [];
      const settings = await getSettings();
      const allowed = settings.extensions || DEFAULT_EXTENSIONS;
      const filtered = [];
      const seen = new Set();
      for (const u of links) {
        if (seen.has(u)) continue;
        const ext = extractExtension(u);
        if (ext && isAllowedExtension(ext, allowed)) {
          seen.add(u);
          filtered.push(u);
        }
      }
      if (filtered.length > 0) {
        await dispatchBatchToHyperFetch({
          urls: filtered.slice(0, 200),
          referer: tab.url || "",
          userAgent: navigator.userAgent
        });
      }
      return;
    }

    const targetUrl = info.linkUrl || info.srcUrl || info.pageUrl || (tab && tab.url) || "";
    if (!targetUrl || (!targetUrl.startsWith("http://") && !targetUrl.startsWith("https://"))) return;

    const settings = await getSettings();
    if (isExcludedUrl(targetUrl, settings.excludedHosts)) return;

    if (isGofileShareUrl(targetUrl)) {
      await handleGofileShareDispatch(targetUrl, tab && tab.id, tab && tab.url, (tab && tab.url) || info.pageUrl || "");
      return;
    }

    const payload = await buildCapturePayload(targetUrl, "", (tab && tab.url) || info.pageUrl || "", 0, "");
    await dispatchToHyperFetch(payload);
  } catch {}
});

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (!msg) return false;

  if (msg.action === "checkStatus") {
    (async () => {
      try {
        const settings = await getSettings();
        const serverUrl = settings.serverUrl || LOCAL_HTTP_ENDPOINT;

        const httpCheck = (async () => {
          const statusData = await syncServerSettings(true);
          const httpAlive = Boolean(statusData);
          if (httpAlive) {
            return { statusData, httpAlive: true, pingAlive: true, httpError: null };
          }
          const pingRes = await probeLocalPing(serverUrl);
          if (pingRes.ok) {
            return { statusData: null, httpAlive: false, pingAlive: true, httpError: null };
          }
          const combinedErr = [lastSyncError, pingRes.error].filter(Boolean).join("; ") || "status check failed";
          return { statusData: null, httpAlive: false, pingAlive: false, httpError: combinedErr };
        })();

        const nativeCheck = new Promise((resolve) => {
          let settled = false;
          const finish = (alive, errMsg) => {
            if (settled) return;
            settled = true;
            clearTimeout(guard);
            resolve({ alive, error: errMsg || null });
          };
          const guard = setTimeout(() => finish(false, "native timeout (>2500ms)"), 2500);
          try {
            chrome.runtime.sendNativeMessage(NATIVE_HOST_NAME, { type: "ping" }, (resp) => {
              const err = chrome.runtime.lastError;
              if (err) {
                finish(false, err.message || "native error");
              } else if (!resp || !resp.ok) {
                finish(false, resp && resp.error ? String(resp.error) : "native invalid response");
              } else {
                if (resp.token) {
                  cachedAuthToken = String(resp.token);
                  chrome.storage.local.set({ authToken: cachedAuthToken }, () => { void chrome.runtime.lastError; });
                }
                finish(true, null);
              }
            });
          } catch (e) {
            finish(false, e && e.message ? e.message : String(e || "native exception"));
          }
        });

        const [httpRes, nativeRes] = await Promise.all([httpCheck, nativeCheck]);
        const latestSettings = httpRes.statusData ? await getSettings() : settings;
        const remoteExcludedHosts =
          httpRes.statusData && httpRes.statusData.excludedHosts ? httpRes.statusData.excludedHosts : null;

        sendResponse({
          ok: true,
          httpAlive: httpRes.httpAlive,
          pingAlive: httpRes.pingAlive,
          nativeAlive: nativeRes.alive,
          httpError: httpRes.httpError,
          nativeError: nativeRes.error,
          enabled: latestSettings.enabled,
          extensions: latestSettings.extensions,
          excludedHosts: latestSettings.excludedHosts || DEFAULT_EXCLUDED_HOSTS,
          remoteExcludedHosts
        });
      } catch (err) {
        sendResponse({
          ok: false,
          httpAlive: false,
          pingAlive: false,
          nativeAlive: false,
          httpError: err && err.message ? err.message : String(err || "checkStatus error"),
          nativeError: null
        });
      }
    })();
    return true;
  }

  if (msg.action === "bypassNext" && msg.url) {
    rememberBypassUrl(msg.url);
    sendResponse({ ok: true });
    return false;
  }

  if (msg.action === "getTabMedia") {
    const items = typeof msg.tabId === "number" ? (tabMediaMap.get(msg.tabId) || []) : [];
    sendResponse({ ok: true, items });
    return false;
  }

  if (msg.action === "scanPageLinks" && typeof msg.tabId === "number") {
    (async () => {
      try {
        const results = await chrome.scripting.executeScript({
          target: { tabId: msg.tabId },
          func: () => {
            const seen = new Set();
            const out = [];
            for (const a of document.querySelectorAll("a[href]")) {
              const u = a.href;
              if (!u || !/^https?:\/\//i.test(u) || seen.has(u)) continue;
              seen.add(u);
              out.push({ url: u, text: (a.textContent || "").trim().slice(0, 60) });
              if (out.length >= 300) break;
            }
            return out;
          }
        });
        sendResponse({ ok: true, links: results && results[0] && results[0].result ? results[0].result : [] });
      } catch (e) {
        sendResponse({ ok: false, links: [], error: e && e.message ? e.message : "Cannot scan page" });
      }
    })();
    return true;
  }

  if (msg.action === "batchDownload" && Array.isArray(msg.urls)) {
    (async () => {
      const res = await dispatchBatchToHyperFetch({
        urls: msg.urls,
        referer: msg.referer || "",
        userAgent: navigator.userAgent
      });
      sendResponse(res);
    })();
    return true;
  }

  if (msg.action === "getLiveDownloads") {
    (async () => {
      const data = await syncServerSettings(true);
      sendResponse({ ok: Boolean(data), downloads: data && Array.isArray(data.downloads) ? data.downloads : [] });
    })();
    return true;
  }

  if (msg.action === "remoteAction" && msg.id && msg.act) {
    (async () => {
      try {
        const settings = await getSettings();
        const serverUrl = settings.serverUrl || LOCAL_HTTP_ENDPOINT;
        let resp = await fetch(`${serverUrl}/api/action`, {
          method: "POST",
          cache: "no-store",
          headers: buildAuthHeaders({ "Content-Type": "application/json" }, settings.authToken),
          body: JSON.stringify({ id: msg.id, action: msg.act })
        });
        if (resp.status === 401) {
          const refreshed = await refreshTokenFromNativeHost();
          if (refreshed && refreshed.authToken) {
            const nextUrl = refreshed.serverUrl || serverUrl;
            resp = await fetch(`${nextUrl}/api/action`, {
              method: "POST",
              cache: "no-store",
              headers: buildAuthHeaders({ "Content-Type": "application/json" }, refreshed.authToken),
              body: JSON.stringify({ id: msg.id, action: msg.act })
            });
          }
        }
        sendResponse({ ok: resp.ok });
      } catch {
        sendResponse({ ok: false });
      }
    })();
    return true;
  }

  if (msg.action === "manualDownload" && msg.url) {
    (async () => {
      if (isGofileShareUrl(msg.url)) {
        const res = await handleGofileShareDispatch(
          msg.url,
          typeof msg.tabId === "number" ? msg.tabId : -1,
          msg.tabUrl || "",
          msg.tabUrl || msg.referer || ""
        );
        sendResponse(res);
        return;
      }
      const payload = await buildCapturePayload(msg.url, msg.fileName || "", msg.referer || "", 0, "");
      sendResponse(await dispatchToHyperFetch(payload));
    })();
    return true;
  }

  return false;
});
