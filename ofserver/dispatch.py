"""Dispatch HTTP server (port 18881): offline responses or capture-mode forwarding."""
import json
import logging
import os
import threading
import time
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from . import system

log = logging.getLogger("dispatch")


def now_ms():
    return int(time.time() * 1000)


class DispatchState:
    def __init__(self, cfg, capture_dir=None):
        self.cfg = cfg
        self.capture_dir = capture_dir
        self.upstream = {}  # port -> (ip, port) learnt from real region_info
        gd = cfg["game_dir"]
        self.version = f"{system.program_version(gd)}_{system.patch_version(gd)}"
        self.lock = threading.Lock()

    def record(self, rec):
        if not self.capture_dir:
            return
        with self.lock, open(os.path.join(self.capture_dir, "http.jsonl"), "a", encoding="utf-8") as f:
            f.write(json.dumps(rec, ensure_ascii=False) + "\n")

    # offline responses -------------------------------------------------------
    def offline_response(self, path):
        cfg = self.cfg
        local = f"http://127.0.0.1:{cfg['dispatch_port']}"
        p = path.split("?", 1)[0]
        if p.endswith("/dispatch/get_login_url_list"):
            return 200, ""
        if p.endswith("/dispatch/client_hot_update"):
            return 200, {
                "status": True, "message": "success",
                "hotOssUrl": f"{local}/Resources",
                "currentVersion": self.version,
                "server": "local_offline", "ssAppId": "", "ssServerUrl": f"{local}/ta",
                "open_gm": False, "open_error_log": False, "open_netConnecting_log": False,
                "ipAddress": "127.0.0.1", "payUrl": f"{local}/pay", "isTestServer": False,
                "error_log_level": 2, "server_id": cfg["server_id"], "open_cs": False,
                "serverTime": now_ms()}
        if p.endswith("/dispatch/region_info"):
            return 200, {
                "status": True, "message": "success",
                "gate_tcp_ip": "127.0.0.1", "gate_tcp_port": cfg["gate_port"],
                "is_server_open": True, "text": "",
                "client_log_tcp_ip": "127.0.0.1", "client_log_tcp_port": cfg["log_port"],
                "currentVersion": self.version,
                "photo_share_cdn_url": f"{local}/photo"}
        if "notice" in p:
            if "image" in p.lower():
                return 200, {"data": []}
            return 200, {"data": [], "serverTime": now_ms()}
        return 200, {"status": True, "message": "success"}


def make_handler(state, capture):
    cfg = state.cfg

    class H(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, fmt, *args):
            pass

        def _body(self):
            n = int(self.headers.get("Content-Length") or 0)
            return self.rfile.read(n) if n else b""

        def _send(self, code, payload, ctype="application/json; charset=utf-8"):
            if isinstance(payload, (dict, list)):
                data = json.dumps(payload, ensure_ascii=False).encode()
            elif isinstance(payload, str):
                data = payload.encode()
            else:
                data = payload
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def _resource(self):
            path = system.find_resource(cfg["game_dir"], self.path.split("?", 1)[0])
            if path and os.path.isfile(path):
                with open(path, "rb") as f:
                    self._send(200, f.read(), "application/octet-stream")
                log.info("resource %s -> local", self.path)
            else:
                log.warning("resource %s not found locally", self.path)
                self._send(404, b"", "text/plain")

        def _handle(self):
            body = self._body()
            if not capture:
                if self.path.startswith("/Resources/"):
                    return self._resource()
                code, payload = state.offline_response(self.path)
                log.info("%s %s -> offline", self.command, self.path.split("?", 1)[0])
                return self._send(code, payload)
            # capture: forward to real dispatch
            url = f"http://{cfg['upstream_dispatch_ip']}:{cfg.get('upstream_dispatch_port', 18881)}{self.path}"
            hdrs = {k: v for k, v in self.headers.items() if k.lower() not in ("host", "content-length", "connection", "accept-encoding")}
            hdrs["Host"] = f"{cfg['dispatch_domain']}:{cfg['dispatch_port']}"
            req = urllib.request.Request(url, data=body or None, method=self.command, headers=hdrs)
            try:
                with urllib.request.urlopen(req, timeout=20) as r:
                    code, data, ctype = r.status, r.read(), r.headers.get("Content-Type", "application/json")
            except urllib.error.HTTPError as e:
                code, data, ctype = e.code, e.read(), e.headers.get("Content-Type", "text/plain")
            except Exception as e:
                log.error("forward %s failed: %s", self.path, e)
                return self._send(502, b"", "text/plain")
            text = data.decode("utf-8", errors="replace")
            rec = {"t": time.time(), "method": self.command, "path": self.path,
                   "req": body.decode("utf-8", errors="replace"), "status": code, "rsp": text}
            if self.path.split("?", 1)[0].endswith("/dispatch/region_info"):
                try:
                    j = json.loads(text)
                    state.upstream[cfg["gate_port"]] = (j["gate_tcp_ip"], int(j["gate_tcp_port"]))
                    if j.get("client_log_tcp_ip"):
                        state.upstream[cfg["log_port"]] = (j["client_log_tcp_ip"], int(j["client_log_tcp_port"]))
                    j["gate_tcp_ip"] = "127.0.0.1"
                    j["gate_tcp_port"] = cfg["gate_port"]
                    j["client_log_tcp_ip"] = "127.0.0.1"
                    j["client_log_tcp_port"] = cfg["log_port"]
                    data = json.dumps(j, ensure_ascii=False).encode()
                    log.info("region_info: real gate %s, log %s -> redirected to local relay",
                             state.upstream.get(cfg["gate_port"]), state.upstream.get(cfg["log_port"]))
                except Exception as e:
                    log.error("region_info rewrite failed: %s", e)
            state.record(rec)
            log.info("%s %s -> upstream %d (%d bytes)", self.command, self.path.split("?", 1)[0], code, len(data))
            self._send(code, data, ctype)

        do_GET = _handle
        do_POST = _handle
        do_PUT = _handle

    return H


def start(state, capture=False):
    srv = ThreadingHTTPServer((state.cfg["bind_host"], state.cfg["dispatch_port"]), make_handler(state, capture))
    t = threading.Thread(target=srv.serve_forever, daemon=True)
    t.start()
    log.info("dispatch HTTP listening on %s:%d (%s)", state.cfg["bind_host"], state.cfg["dispatch_port"], "capture" if capture else "offline")
    return srv
