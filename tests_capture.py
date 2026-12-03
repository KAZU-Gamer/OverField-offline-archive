"""Capture-mode test: fake 'real' server (offline server on alt ports) <- capture relay <- simulated client; then import."""
import json, os, socket, subprocess, sys, tempfile, time, urllib.request
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ofserver import protocol as P
tmp = tempfile.mkdtemp()
up_cfg = os.path.join(tmp, "up.json"); cap_cfg = os.path.join(tmp, "cap.json")
json.dump({"dispatch_port": 28881, "gate_port": 31001, "log_port": 41001, "player_name": "RealPlayer"}, open(up_cfg, "w"))
json.dump({"upstream_dispatch_ip": "127.0.0.1", "upstream_dispatch_port": 28881}, open(cap_cfg, "w"))
env_up = dict(os.environ, OF_CONFIG=up_cfg, PYTHONIOENCODING="utf-8"); env_cap = dict(os.environ, OF_CONFIG=cap_cfg, PYTHONIOENCODING="utf-8")
up = subprocess.Popen([sys.executable, "ofctl.py", "run"], env=env_up, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
cap = subprocess.Popen([sys.executable, "ofctl.py", "capture"], env=env_cap, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
try:
    time.sleep(3)
    region = json.loads(urllib.request.urlopen("http://127.0.0.1:18881/dispatch/region_info").read())
    print("region via capture:", region["gate_tcp_ip"], region["gate_tcp_port"])
    s = socket.create_connection((region["gate_tcp_ip"], region["gate_tcp_port"]), timeout=5)
    fr = P.FrameReader()
    for i, m in enumerate([P.new("VerifyLoginTokenReq", sdkUid="u"), P.new("PlayerLoginReq"), P.new("PlayerMainDataReq"),
                           P.new("ChangeSceneChannelReq", scene_id=1234)], 1):
        s.sendall(P.encode(m, packet_id=i)); time.sleep(0.5)
        s.settimeout(1); got = fr.feed(s.recv(65536))
        print(m.DESCRIPTOR.name, "->", [pk.name for pk, _ in got])
    s.close(); time.sleep(0.5)
finally:
    cap.terminate(); up.terminate()
    out = cap.communicate(timeout=5)[0].decode("utf-8", "replace")
    sys.stdout.buffer.write(out[-1500:].encode())
r = subprocess.run([sys.executable, "ofctl.py", "import-capture"], env=dict(os.environ, PYTHONIOENCODING="utf-8"), capture_output=True)
sys.stdout.buffer.write(r.stdout + r.stderr)
rep = json.load(open("data/replay.json", encoding="utf-8"))
print("sequences:", {k: [e["name"] for e in v] for k, v in rep["sequences"].items()})
