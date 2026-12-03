"""End-to-end smoke test: offline server + simulated client (HTTP dispatch + gate login sequence)."""
import json, socket, subprocess, sys, time, urllib.request, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ofserver import protocol as P

proc = subprocess.Popen([sys.executable, "ofctl.py", "run", "--log-packets"], stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
try:
    time.sleep(3)
    base = "http://127.0.0.1:18881"
    for path in ["/dispatch/get_login_url_list?version=x", "/dispatch/client_hot_update?version=x", "/dispatch/region_info", "/dispatch/get_notice_list"]:
        r = urllib.request.urlopen(base + path).read().decode()
        print("HTTP", path, "->", r[:160])
    region = json.loads(urllib.request.urlopen(base + "/dispatch/region_info").read())
    s = socket.create_connection((region["gate_tcp_ip"], region["gate_tcp_port"]), timeout=5)
    fr = P.FrameReader(); pid = 0
    def call(msg):
        global pid
        pid += 1
        s.sendall(P.encode(msg, packet_id=pid, seq_id=pid))
        got = []
        deadline = time.time() + 2
        s.settimeout(0.3)
        while time.time() < deadline:
            try:
                data = s.recv(65536)
            except socket.timeout:
                if got: break
                continue
            got += fr.feed(data)
        return [(pk.name, pk.head.packet_id, pk.decode()) for pk, _ in got]
    seq = [P.new("VerifyLoginTokenReq", account_type=16666, sdkUid="10000001", login_token="t"),
           P.new("PlayerLoginReq", lang="ja", client_version="1.0.9"),
           P.new("PlayerMainDataReq"),
           P.new("PlayerPingReq", client_time_ms=int(time.time()*1000)),
           P.new("ChangeSignReq", sign="hello"),
           P.new("GetMailsReq"),
           P.new("ChangeSceneChannelReq", scene_id=1001)]
    ok = True
    for m in seq:
        res = call(m)
        print(m.DESCRIPTOR.name, "->", [(n, p, str(d).replace("\n", " ")[:120]) for n, p, d in res])
        if not res: ok = False
    s.close()
    print("E2E", "PASS" if ok else "FAIL")
finally:
    proc.terminate()
    out = proc.communicate(timeout=5)[0].decode("utf-8", "replace")
    print("---- server log ----"); sys.stdout.buffer.write(out[-2500:].encode("utf-8"))
