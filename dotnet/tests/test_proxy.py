"""Proxy-mode tests (no hosts edit, no game file change).

 1. absolute-form proxy request for dsp-global-of.inutan.com is answered locally (offline)
 2. HTTPDNS (8.134.240.36) is refused in offline mode
 3. CONNECT is tunnelled unchanged
 4. capture mode in proxy form: dispatch is forwarded to the "real" host from the URL,
    region_info is rewritten and the gate is relayed
 5. login responder: a mock launcher.exe hosting \\\\.\\pipe\\quickpc<pid> starts PCSDKUI.exe;
    the tool closes it and sends init + loginSuccess itself
"""
import json, os, socket, subprocess, sys, tempfile, time

HERE = os.path.dirname(os.path.abspath(__file__))
PYTOOL = os.path.abspath(os.path.join(HERE, "..", ".."))
EXE = os.path.abspath(os.path.join(HERE, "..", "dist", "OverFieldOffline.exe"))
sys.path.insert(0, PYTOOL)
from ofserver import protocol as P  # noqa: E402

results = []


def check(name, cond, detail=""):
    results.append(bool(cond))
    print(("PASS " if cond else "FAIL ") + name + (f"  [{detail}]" if detail else ""))


def wait_port(port, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        try:
            socket.create_connection(("127.0.0.1", port), 0.5).close(); return True
        except OSError:
            time.sleep(0.3)
    return False


def raw_http(port, request: bytes, timeout=10):
    s = socket.create_connection(("127.0.0.1", port), timeout=timeout)
    s.sendall(request)
    data = b""
    try:
        while True:
            chunk = s.recv(65536)
            if not chunk: break
            data += chunk
            head, _, body = data.partition(b"\r\n\r\n")
            if b"Content-Length:" in head:
                n = int(head.split(b"Content-Length:")[1].split(b"\r\n")[0])
                if len(body) >= n: break
    except socket.timeout:
        pass
    s.close()
    head, _, body = data.partition(b"\r\n\r\n")
    return int(head.split(b" ")[1]) if head else 0, body


def proxied_get(url, port=18881):
    host = url.split("/")[2]
    return raw_http(port, f"GET {url} HTTP/1.1\r\nHost: {host}\r\nProxy-Connection: close\r\nConnection: close\r\n\r\n".encode())


def start_exe(mode, home, cfg):
    env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
    json.dump(cfg, open(os.path.join(home, "config.json"), "w"))
    return subprocess.Popen([EXE, mode], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL), env


# ---------------------------------------------------------------- offline proxy
home = tempfile.mkdtemp(prefix="ofproxy_")
# a mock game folder for the login responder test
mock_out = os.path.join(home, "mockbuild")
subprocess.run(["dotnet", "publish", os.path.join(HERE, "mock_launcher", "mock.csproj"), "-c", "Release", "-o", mock_out],
               capture_output=True, check=True)
game = os.path.join(home, "game")
sdkdir = os.path.join(game, "launcher_Data", "Plugins", "Win", "PCSDK_release")
os.makedirs(sdkdir)
for f in os.listdir(mock_out):
    if f.startswith("launcher"):
        import shutil; shutil.copy(os.path.join(mock_out, f), game)
import shutil
shutil.copy(r"C:\Windows\System32\PING.EXE", os.path.join(sdkdir, "PCSDKUI.exe"))

p, env = start_exe("run", home, {"GameDir": game, "Uid": "777", "UseHosts": False})
try:
    wait_port(18881); wait_port(11001)
    code, body = proxied_get("http://dsp-global-of.inutan.com:18881/dispatch/region_info?version=1")
    j = json.loads(body) if code == 200 else {}
    check("proxy-form dispatch answered locally", code == 200 and j.get("gate_tcp_ip") == "127.0.0.1", code)
    code, body = proxied_get("http://8.134.240.36/resolve?domain=dsp-global-of.inutan.com")
    check("HTTPDNS refused offline", code == 503, code)

    # CONNECT tunnel to a local echo-ish target: tunnel to our own gate and run a ping through it
    s = socket.create_connection(("127.0.0.1", 18881), timeout=5)
    s.sendall(b"CONNECT 127.0.0.1:11001 HTTP/1.1\r\nHost: 127.0.0.1:11001\r\n\r\n")
    resp = s.recv(1024)
    s.sendall(P.encode(P.new("PlayerPingReq", client_time_ms=42), packet_id=1))
    s.settimeout(3)
    pk = P.FrameReader().feed(s.recv(65536))
    s.close()
    check("CONNECT tunnel", resp.startswith(b"HTTP/1.1 200") and pk and pk[0][0].decode().client_time_ms == 42)

    # login responder
    r = subprocess.run([os.path.join(game, "launcher.exe")], capture_output=True, text=True, timeout=60)
    out = r.stdout
    check("responder closed real PCSDKUI.exe", "SDK_KILLED=True" in out, out.strip().splitlines()[:1])
    check("responder sent init + loginSuccess", '"action":"init"' in out and '"loginSuccess"' in out and '"uid":"777"' in out
          and "RESULT=OK" in out, [l[:60] for l in out.splitlines()])
finally:
    p.kill(); p.wait()

# ---------------------------------------------------------------- capture through proxy form
home2 = tempfile.mkdtemp(prefix="ofproxycap_")
upcfg = os.path.join(home2, "up.json")
json.dump({"dispatch_port": 28881, "gate_port": 31001, "log_port": 41001, "player_name": "RealPlayer"}, open(upcfg, "w"))
up = subprocess.Popen([sys.executable, os.path.join(PYTOOL, "ofctl.py"), "run"], env=dict(os.environ, OF_CONFIG=upcfg),
                      cwd=home2, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
p, env = start_exe("capture", home2, {"UseHosts": False})
try:
    wait_port(28881); wait_port(18881)
    # the "real" dispatch lives at 127.0.0.1:28881 -> URL host differs from ours, so it is forwarded as-is
    code, body = proxied_get("http://127.0.0.1:28881/dispatch/region_info?v=1")
    j = json.loads(body)
    check("capture: region_info forwarded + rewritten", code == 200 and j["gate_tcp_port"] == 11001, j.get("gate_tcp_port"))
    s = socket.create_connection(("127.0.0.1", 11001), timeout=5)
    s.sendall(P.encode(P.new("PlayerMainDataReq"), packet_id=1))
    s.settimeout(3)
    pk = P.FrameReader().feed(s.recv(1 << 20))
    s.close()
    check("capture: gate relayed to real server", pk and pk[0][0].decode().player_name == "RealPlayer")
finally:
    p.kill(); p.wait(); up.kill(); up.wait()
caps = os.listdir(os.path.join(home2, "captures"))
recorded = open(os.path.join(home2, "captures", caps[0], "http.jsonl"), encoding="utf-8").read() if caps else ""
check("capture: http exchange recorded", "region_info" in recorded)

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
