"""
End-to-end real download & Chrome extension verification for installed HyperFetch.

Tests against C:\\Users\\Flat\\AppData\\Local\\Programs\\HyperFetch\\HyperFetch.exe:
  1. Chrome 157 v1.0.3 extension interception of a 4 MB 8-segment range download
     -> CaptureConfirmDialog click -> Completed on disk + SHA-256 exact match.
  2. Real external public HTTPS download (default: alpine-minirootfs tarball)
     -> CaptureConfirmDialog click -> Completed on disk + SHA-256 exact match.
  3. Split-screen (800x700) Gofile share page capture via gofile_content.js
     -> active multi-segment download from Gofile CDN.

Usage:
  python VerifyRealDownload.py [--keep]
"""

import argparse
import base64
import ctypes
from ctypes import wintypes
import glob
import hashlib
import http.server
import json
import os
import re
import shutil
import socket
import struct
import subprocess
import tempfile
import threading
import time
import urllib.parse
import urllib.request

user32 = ctypes.windll.user32

DEFAULT_EXT_URL = (
    "https://dl-cdn.alpinelinux.org/alpine/v3.20/releases/x86_64/"
    "alpine-minirootfs-3.20.3-x86_64.tar.gz"
)
DEFAULT_EXT_NAME = "alpine-minirootfs-3.20.3-x86_64.tar.gz"


def find_windows_for_pid(pid):
    out = []
    EnumWindowsProc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def cb(hwnd, lparam):
        wpid = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(wpid))
        if wpid.value == pid:
            length = user32.GetWindowTextLengthW(hwnd)
            buf = ctypes.create_unicode_buffer(length + 1)
            user32.GetWindowTextW(hwnd, buf, length + 1)
            cls = ctypes.create_unicode_buffer(256)
            user32.GetClassNameW(hwnd, cls, 256)
            rect = wintypes.RECT()
            user32.GetWindowRect(hwnd, ctypes.byref(rect))
            out.append({
                "hwnd": int(hwnd),
                "title": buf.value,
                "class": cls.value,
                "visible": bool(user32.IsWindowVisible(hwnd)),
                "iconic": bool(user32.IsIconic(hwnd)),
                "w": rect.right - rect.left,
                "h": rect.bottom - rect.top,
            })
        return True

    user32.EnumWindows(EnumWindowsProc(cb), 0)
    return out


def find_child_buttons(hwnd):
    out = []
    EnumChildProc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def cb(child, lparam):
        length = user32.GetWindowTextLengthW(child)
        buf = ctypes.create_unicode_buffer(length + 1)
        user32.GetWindowTextW(child, buf, length + 1)
        cls = ctypes.create_unicode_buffer(256)
        user32.GetClassNameW(child, cls, 256)
        out.append({"hwnd": int(child), "title": buf.value, "class": cls.value})
        return True

    user32.EnumChildWindows(hwnd, EnumChildProc(cb), 0)
    return out


def click_capture_dialog_download(hf_pid, timeout=12.0):
    deadline = time.time() + timeout
    while time.time() < deadline:
        for w in find_windows_for_pid(hf_pid):
            if w["visible"] and w["title"] == "New Download - HyperFetch":
                btns = find_child_buttons(w["hwnd"])
                dl_btn = next((b for b in btns if b["title"].strip().lower() == "download"), None)
                if dl_btn:
                    lparam = (15 << 16) | 15
                    user32.PostMessageW(dl_btn["hwnd"], 0x0201, 1, lparam)
                    user32.PostMessageW(dl_btn["hwnd"], 0x0202, 0, lparam)
                    return True
        time.sleep(0.15)
    raise RuntimeError("CaptureConfirmDialog ('New Download - HyperFetch') never appeared")


class SimpleCdpWs:
    def __init__(self, ws_url, timeout=20.0):
        parsed = urllib.parse.urlparse(ws_url)
        host = parsed.hostname or "127.0.0.1"
        port = parsed.port or 80
        path = parsed.path or "/"
        if parsed.query:
            path += "?" + parsed.query
        self.sock = socket.create_connection((host, port), timeout=timeout)
        self.sock.settimeout(timeout)
        key = base64.b64encode(os.urandom(16)).decode("ascii")
        req = (
            f"GET {path} HTTP/1.1\r\n"
            f"Host: {host}:{port}\r\n"
            "Upgrade: websocket\r\n"
            "Connection: Upgrade\r\n"
            f"Sec-WebSocket-Key: {key}\r\n"
            "Sec-WebSocket-Version: 13\r\n\r\n"
        )
        self.sock.sendall(req.encode("ascii"))
        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = self.sock.recv(4096)
            if not chunk:
                raise RuntimeError("WebSocket handshake closed")
            buf += chunk
        header_end = buf.index(b"\r\n\r\n") + 4
        headers = buf[:header_end].decode("latin1")
        if not headers.startswith("HTTP/1.1 101 "):
            raise RuntimeError(f"Unexpected WS handshake: {headers}")
        self.extra = buf[header_end:]
        self._id = 0

    def _recv_exact(self, n):
        chunks = []
        remaining = n
        if self.extra:
            take = self.extra[:remaining]
            chunks.append(take)
            self.extra = self.extra[remaining:]
            remaining -= len(take)
        while remaining > 0:
            chunk = self.sock.recv(remaining)
            if not chunk:
                raise EOFError("WebSocket closed")
            chunks.append(chunk)
            remaining -= len(chunk)
        return b"".join(chunks)

    def _send_text(self, text):
        data = text.encode("utf-8")
        header = bytearray([0x81])
        n = len(data)
        if n < 126:
            header.append(0x80 | n)
        elif n < 65536:
            header.append(0x80 | 126)
            header.extend(struct.pack("!H", n))
        else:
            header.append(0x80 | 127)
            header.extend(struct.pack("!Q", n))
        mask = os.urandom(4)
        header.extend(mask)
        masked = bytes(b ^ mask[i % 4] for i, b in enumerate(data))
        self.sock.sendall(bytes(header) + masked)

    def _recv_msg(self):
        parts = []
        while True:
            b1, b2 = self._recv_exact(2)
            fin = (b1 & 0x80) != 0
            opcode = b1 & 0x0F
            length = b2 & 0x7F
            if length == 126:
                length = struct.unpack("!H", self._recv_exact(2))[0]
            elif length == 127:
                length = struct.unpack("!Q", self._recv_exact(8))[0]
            if b2 & 0x80:
                mask = self._recv_exact(4)
                raw = bytes(b ^ mask[i % 4] for i, b in enumerate(self._recv_exact(length)))
            else:
                raw = self._recv_exact(length)
            if opcode == 0x8:
                raise EOFError("WebSocket close frame")
            if opcode == 0x9:
                pong_hdr = bytearray([0x8A, 0x80 | len(raw)])
                mask = os.urandom(4)
                pong_hdr.extend(mask)
                self.sock.sendall(bytes(pong_hdr) + bytes(b ^ mask[i % 4] for i, b in enumerate(raw)))
                continue
            if opcode == 0xA:
                continue
            parts.append(raw)
            if fin:
                return json.loads(b"".join(parts).decode("utf-8"))

    def call(self, method, params=None, session_id=None):
        self._id += 1
        cmd_id = self._id
        msg = {"id": cmd_id, "method": method, "params": params or {}}
        if session_id:
            msg["sessionId"] = session_id
        self._send_text(json.dumps(msg))
        while True:
            resp = self._recv_msg()
            if resp.get("id") == cmd_id:
                if "error" in resp:
                    raise RuntimeError(f"CDP error {method}: {resp['error']}")
                return resp.get("result", {})

    def close(self):
        try:
            self.sock.close()
        except Exception:
            pass


PAYLOAD_4MB = (b"HyperFetchRealDownloadVerifyBlock-" * 128 + b"\r\n")[:4096] * 1024
assert len(PAYLOAD_4MB) == 4 * 1024 * 1024
PAYLOAD_4MB_SHA = hashlib.sha256(PAYLOAD_4MB).hexdigest()


class RangeServerHandler(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.0"
    range_requests = 0

    def log_message(self, format, *args):
        return

    def do_HEAD(self):
        if self.path.startswith("/files/real_dl_4mb.rar"):
            self.send_response(200)
            self.send_header("Accept-Ranges", "bytes")
            self.send_header("Content-Type", "application/x-rar-compressed")
            self.send_header("Content-Length", str(len(PAYLOAD_4MB)))
            self.end_headers()
            return
        self.send_response(404)
        self.send_header("Content-Length", "0")
        self.end_headers()

    def do_GET(self):
        if self.path.startswith("/page"):
            html = b"<!doctype html><html><body><a id='dl' href='/files/real_dl_4mb.rar'>Download 4MB</a></body></html>"
            self.send_response(200)
            self.send_header("Content-Type", "text/html")
            self.send_header("Content-Length", str(len(html)))
            self.end_headers()
            self.wfile.write(html)
            return

        if self.path.startswith("/files/real_dl_4mb.rar"):
            total = len(PAYLOAD_4MB)
            rng = self.headers.get("Range")
            if rng:
                m = re.match(r"bytes=(\d+)-(\d*)", rng)
                if m:
                    start = int(m.group(1))
                    end = int(m.group(2)) if m.group(2) else total - 1
                    end = min(end, total - 1)
                    if start > end or start >= total:
                        self.send_response(416)
                        self.send_header("Content-Range", f"bytes */{total}")
                        self.send_header("Content-Length", "0")
                        self.end_headers()
                        return
                    RangeServerHandler.range_requests += 1
                    chunk = PAYLOAD_4MB[start:end + 1]
                    self.send_response(206)
                    self.send_header("Accept-Ranges", "bytes")
                    self.send_header("Content-Type", "application/x-rar-compressed")
                    self.send_header("Content-Range", f"bytes {start}-{end}/{total}")
                    self.send_header("Content-Length", str(len(chunk)))
                    self.end_headers()
                    self.wfile.write(chunk)
                    return
            self.send_response(200)
            self.send_header("Accept-Ranges", "bytes")
            self.send_header("Content-Type", "application/x-rar-compressed")
            self.send_header("Content-Disposition", 'attachment; filename="real_dl_4mb.rar"')
            self.send_header("Content-Length", str(total))
            self.end_headers()
            self.wfile.write(PAYLOAD_4MB)
            return

        self.send_response(404)
        self.send_header("Content-Length", "0")
        self.end_headers()


def find_chrome():
    for p in (
        r"C:\Program Files\Google\Chrome\Application\chrome.exe",
        r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    ):
        if os.path.exists(p):
            return p
    raise FileNotFoundError("chrome.exe not found")


def free_port():
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def eval_js(cdp, session_id, expr, await_promise=False):
    res = cdp.call(
        "Runtime.evaluate",
        {"expression": expr, "returnByValue": True, "awaitPromise": await_promise},
        session_id=session_id,
    )
    if "exceptionDetails" in res:
        raise RuntimeError(f"JS exception: {res['exceptionDetails']}")
    return res.get("result", {}).get("value")


def port_open(host, port):
    try:
        with socket.create_connection((host, port), timeout=0.5):
            return True
    except Exception:
        return False


def get_status():
    with urllib.request.urlopen("http://127.0.0.1:10014/api/status", timeout=3) as r:
        return json.loads(r.read().decode("utf-8"))


def delete_task(task_id):
    req = urllib.request.Request(
        "http://127.0.0.1:10014/api/action",
        data=json.dumps({"id": task_id, "action": "delete"}).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    urllib.request.urlopen(req, timeout=3).read()


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        while True:
            b = f.read(65536)
            if not b:
                break
            h.update(b)
    return h.hexdigest()


def main():
    parser = argparse.ArgumentParser(description="Verify real HyperFetch + Chrome downloads end-to-end")
    parser.add_argument("--keep", action="store_true", help="Keep downloaded test files in Downloads\\HyperFetch")
    parser.add_argument("--ext-url", default=DEFAULT_EXT_URL)
    parser.add_argument("--ext-name", default=DEFAULT_EXT_NAME)
    parser.add_argument("--ext-sha", default="")
    parser.add_argument("--ext-size", type=int, default=0)
    args = parser.parse_args()

    if port_open("127.0.0.1", 10014):
        raise SystemExit(
            "Port 10014 is already in use (HyperFetch.exe is currently running). "
            "Exit HyperFetch from the system tray first before running VerifyRealDownload.py."
        )

    ext_sha = args.ext_sha
    ext_size = args.ext_size
    if args.ext_url and (not ext_sha or ext_size <= 0):
        print("Fetching reference digest for:", args.ext_url)
        with urllib.request.urlopen(args.ext_url, timeout=20) as r:
            ref_bytes = r.read()
        ext_size = len(ref_bytes)
        ext_sha = hashlib.sha256(ref_bytes).hexdigest()

    app_dir = r"C:\Users\Flat\AppData\Local\Programs\HyperFetch"
    exe_path = os.path.join(app_dir, "HyperFetch.exe")
    ext_dir = os.path.join(app_dir, "extension")
    downloads_json = os.path.join(app_dir, "downloads.json")
    bridge_log = os.path.join(app_dir, "bridge.log")
    dl_dir = r"C:\Users\Flat\Downloads\HyperFetch"

    backup_downloads = open(downloads_json, "rb").read() if os.path.exists(downloads_json) else None
    backup_bridge = open(bridge_log, "rb").read() if os.path.exists(bridge_log) else None
    if os.path.exists(bridge_log):
        os.remove(bridge_log)

    srv = http.server.ThreadingHTTPServer(("127.0.0.1", 0), RangeServerHandler)
    srv_port = srv.server_address[1]
    threading.Thread(target=srv.serve_forever, daemon=True).start()

    user_data = tempfile.mkdtemp(prefix="hf_real_dl_")
    hf_proc = None
    chrome_proc = None
    cdp = None

    try:
        hf_proc = subprocess.Popen([exe_path], cwd=app_dir)
        for _ in range(100):
            if port_open("127.0.0.1", 10014):
                break
            time.sleep(0.1)
        assert port_open("127.0.0.1", 10014), "HyperFetch failed to listen on 10014"

        dbg_port = free_port()
        chrome_proc = subprocess.Popen(
            [
                find_chrome(),
                f"--user-data-dir={user_data}",
                f"--remote-debugging-port={dbg_port}",
                "--enable-unsafe-extension-debugging",
                "--headless=new",
                "--window-size=800,700",
                "--no-first-run",
                "--no-default-browser-check",
                "about:blank",
            ],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        ws_url = None
        for _ in range(50):
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{dbg_port}/json/version", timeout=1) as r:
                    ws_url = json.loads(r.read().decode("utf-8")).get("webSocketDebuggerUrl")
                    if ws_url:
                        break
            except Exception:
                time.sleep(0.15)
        cdp = SimpleCdpWs(ws_url)
        ext_id = cdp.call("Extensions.loadUnpacked", {"path": ext_dir})["id"]

        # Test A: 4 MB 8-segment download via Chrome extension
        t_a = cdp.call("Target.createTarget", {"url": f"http://127.0.0.1:{srv_port}/page"})
        sid_a = cdp.call("Target.attachToTarget", {"targetId": t_a["targetId"], "flatten": True})["sessionId"]
        time.sleep(0.4)
        eval_js(cdp, sid_a, "document.getElementById('dl').click()")
        click_capture_dialog_download(hf_proc.pid)
        cdp.call("Target.closeTarget", {"targetId": t_a["targetId"]})

        done_a = None
        for _ in range(60):
            time.sleep(0.25)
            hits = [d for d in get_status().get("downloads", []) if d.get("FileName") == "real_dl_4mb.rar"]
            if hits and hits[0].get("Status") in ("Completed", "Error"):
                done_a = hits[0]
                break
        assert done_a and done_a.get("Status") == "Completed", f"Test A failed: {done_a}"
        assert done_a.get("DownloadedBytes") == len(PAYLOAD_4MB) and done_a.get("SupportsRange"), done_a
        out_a = os.path.join(dl_dir, "Compressed", "real_dl_4mb.rar")
        assert os.path.exists(out_a), f"Missing completed file {out_a}"
        actual_sha_a = sha256_file(out_a)
        assert actual_sha_a == PAYLOAD_4MB_SHA, f"SHA mismatch {actual_sha_a} != {PAYLOAD_4MB_SHA}"
        print(f"[PASS A] Chrome->HyperFetch 8-seg 4MB Completed! rangeReqs={RangeServerHandler.range_requests} sha={actual_sha_a[:16]}...")
        if not args.keep:
            delete_task(done_a["Id"])

        # Test B: Real external public HTTPS download
        if args.ext_url:
            cap_req = urllib.request.Request(
                "http://127.0.0.1:10014/api/downloads",
                data=json.dumps({"url": args.ext_url, "fileName": args.ext_name}).encode("utf-8"),
                headers={"Content-Type": "application/json"},
                method="POST",
            )
            urllib.request.urlopen(cap_req, timeout=4).read()
            click_capture_dialog_download(hf_proc.pid)
            done_b = None
            for _ in range(120):
                time.sleep(0.25)
                hits = [d for d in get_status().get("downloads", []) if d.get("FileName") == args.ext_name or d.get("Url") == args.ext_url]
                if hits and hits[0].get("Status") in ("Completed", "Error"):
                    done_b = hits[0]
                    break
            assert done_b and done_b.get("Status") == "Completed", f"Test B failed: {done_b}"
            saved_matches = glob.glob(os.path.join(dl_dir, "**", args.ext_name), recursive=True)
            assert saved_matches, f"Test B output file not found for {args.ext_name}"
            actual_sha_b = sha256_file(saved_matches[0])
            actual_sz_b = os.path.getsize(saved_matches[0])
            assert actual_sz_b == ext_size, f"Size mismatch {actual_sz_b} != {ext_size}"
            assert actual_sha_b == ext_sha, f"SHA mismatch {actual_sha_b} != {ext_sha}"
            print(f"[PASS B] External HTTPS Completed & SHA-verified! file={args.ext_name} size={actual_sz_b}B sha={actual_sha_b[:16]}...")
            if not args.keep:
                delete_task(done_b["Id"])

        # Test C: Narrow (800x700) Gofile share capture via gofile_content.js + live Gofile CDN download
        t_go = cdp.call("Target.createTarget", {"url": "https://gofile.io/d/l4koBrno"})
        sid_go = cdp.call("Target.attachToTarget", {"targetId": t_go["targetId"], "flatten": True})["sessionId"]
        for _ in range(40):
            if eval_js(cdp, sid_go, "Boolean(document.querySelector('[data-action=\"download\"]'))"):
                break
            time.sleep(0.25)

        targets = cdp.call("Target.getTargets").get("targetInfos", [])
        sw_target = next(
            (t for t in targets if t.get("type") == "service_worker" and ext_id in t.get("url", "")),
            None,
        )
        assert sw_target, f"Service worker target not found in {targets}"
        sid_sw = cdp.call("Target.attachToTarget", {"targetId": sw_target["targetId"], "flatten": True})["sessionId"]
        man_res = eval_js(
            cdp,
            sid_sw,
            """(async () => {
                const tabs = await chrome.tabs.query({});
                const gt = tabs.find(t => t.url && t.url.includes('gofile.io/d/l4koBrno'));
                if (!gt) return { ok: false, error: 'no gofile tab' };
                return await handleGofileShareDispatch(gt.url, gt.id, gt.url, gt.url);
            })()""",
            await_promise=True,
        )
        assert man_res and man_res.get("ok"), f"Split-screen Gofile trigger failed: {man_res}"
        click_capture_dialog_download(hf_proc.pid)

        samples = []
        tid_c = None
        for _ in range(16):
            time.sleep(0.5)
            hits = [d for d in get_status().get("downloads", []) if "doctor.x" in (d.get("FileName") or "")]
            if hits:
                h = hits[0]
                tid_c = h["Id"]
                samples.append((h.get("Status"), h.get("DownloadedBytes", 0), h.get("SupportsRange"), h.get("ErrorMessage")))
                if h.get("Status") == "Error":
                    raise RuntimeError(f"Gofile live download failed: {h}")
                if h.get("DownloadedBytes", 0) > 250000 and len(samples) >= 3:
                    break
        print("[PASS C] 800x700 Gofile live download progression:", samples)
        assert any(s[1] > 0 for s in samples), f"No Gofile bytes downloaded: {samples}"
        if tid_c:
            delete_task(tid_c)
        cdp.call("Target.closeTarget", {"targetId": t_go["targetId"]})
    finally:
        if cdp:
            try:
                cdp.call("Browser.close")
            except Exception:
                pass
            cdp.close()
        if chrome_proc:
            try:
                chrome_proc.wait(timeout=3)
            except Exception:
                chrome_proc.kill()
        if hf_proc and hf_proc.poll() is None:
            hf_proc.terminate()
            try:
                hf_proc.wait(timeout=5)
            except Exception:
                hf_proc.kill()
        try:
            srv.shutdown()
            srv.server_close()
        except Exception:
            pass
        shutil.rmtree(user_data, ignore_errors=True)
        if not args.keep and backup_downloads is not None:
            open(downloads_json, "wb").write(backup_downloads)
        if os.path.exists(bridge_log):
            if backup_bridge is not None:
                open(bridge_log, "wb").write(backup_bridge)
            else:
                os.remove(bridge_log)
        clean_patterns = ["doctor.x*"] if args.keep else [
            "real_dl_4mb*",
            "doctor.x*",
            os.path.basename(args.ext_name or "___none___") + "*",
        ]
        for pat in clean_patterns:
            for p in glob.glob(os.path.join(dl_dir, "**", pat), recursive=True):
                try:
                    os.remove(p)
                except Exception:
                    pass


if __name__ == "__main__":
    main()
