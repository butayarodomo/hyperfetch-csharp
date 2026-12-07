(function () {
  window.addEventListener(
    "click",
    (e) => {
      if (!e || !e.altKey) return;
      const anchor = e.target && e.target.closest ? e.target.closest("a[href]") : null;
      if (!anchor || !anchor.href) return;
      try {
        chrome.runtime.sendMessage({ action: "bypassNext", url: anchor.href });
      } catch {}
    },
    true
  );
})();
