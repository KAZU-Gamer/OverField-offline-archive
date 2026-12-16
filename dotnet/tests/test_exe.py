"""Integration test for OverFieldOffline.exe using a simulated game client.

1. offline mode without capture  -> generated account (characters, PackNotice, SceneDataNotice)
2. capture mode relaying to a fake "real" server (the Python reference server on other ports)
3. import + offline replay of the captured account
"""
import json, os, socket, subprocess, sys, tempfile, time, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
PYTOOL = os.path.abspath(os.path.join(HERE, "..", ".."))           # OverFieldOffline (python reference impl)
EXE = os.path.abspath(os.path.join(HERE, "..", "dist", "OverFieldOffline.exe"))
sys.path.insert(0, PYTOOL)
from ofserver import protocol as P  # noqa: E402

results = []


def check(name, cond, detail=""):
    results.append((name, bool(cond)))
    print(("PASS " if cond else "FAIL ") + name + (f"  [{detail}]" if detail else ""))


def wait_port(port, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        try:
            socket.create_connection(("127.0.0.1", port), 0.5).close()
            return True
        except OSError:
            time.sleep(0.3)
    return False


def client_session(reqs, http_port=18881):
    region = json.loads(urllib.request.urlopen(f"http://127.0.0.1:{http_port}/dispatch/region_info").read())
    s = socket.create_connection((region["gate_tcp_ip"], region["gate_tcp_port"]), timeout=5)
    fr = P.FrameReader()
    out = {}
    for i, m in enumerate(reqs, 1):
        s.sendall(P.encode(m, packet_id=i, seq_id=i))
        got = []
        end = time.time() + 2.5
        s.settimeout(0.4)
        while time.time() < end:
            try:
                data = s.recv(1 << 20)
            except socket.timeout:
                if got:
                    break
                continue
            if not data:
                break
            got += fr.feed(data)
        out[m.DESCRIPTOR.name] = [(pk.name, pk.head.packet_id, pk.decode()) for pk, _ in got]
    s.close()
    return region, out


def login_reqs():
    return [P.new("VerifyLoginTokenReq", account_type=16666, sdkUid="10000001", login_token="t"),
            P.new("PlayerLoginReq", lang="ja"),
            P.new("PlayerMainDataReq"),
            P.new("PlayerPingReq", client_time_ms=123),
            P.new("ChangeSignReq", sign="offline!"),
            P.new("GetMailsReq")]


def start_exe(mode, home, cfg):
    env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
    cfg = dict(cfg); cfg.setdefault("GameDir", home)  # never touch the installed game (2.11 rewrites its code patch cache)
    json.dump(cfg, open(os.path.join(home, "config.json"), "w"))
    p = subprocess.Popen([EXE, mode], env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    return p, env


# ---------------------------------------------------------------- 1. generated account
home = tempfile.mkdtemp(prefix="ofexe_")
p, env = start_exe("run", home, {"PlayerName": "TestHero"})
try:
    check("exe starts (dispatch+gate ports)", wait_port(18881) and wait_port(11001))
    hot = json.loads(urllib.request.urlopen("http://127.0.0.1:18881/dispatch/client_hot_update?x=1").read())
    check("hot_update version matches installed", hot["currentVersion"].count("_") == 1, hot["currentVersion"])
    region, out = client_session(login_reqs())
    check("region_info -> 127.0.0.1:11001", region["gate_tcp_ip"] == "127.0.0.1" and region["gate_tcp_port"] == 11001)
    v = out["VerifyLoginTokenReq"][0]
    check("VerifyLoginTokenRsp OK", v[0] == "VerifyLoginTokenRsp" and v[2].status == 1 and v[2].is_server_open and v[1] == 1)
    lg = out["PlayerLoginReq"][0][2]
    check("PlayerLoginRsp: new player -> tutorial scene 100 / initial name", lg.scene_id == 100 and lg.player_name == "TestHero", f"{lg.scene_id} {lg.player_name}")
    md = out["PlayerMainDataReq"]
    names = [n for n, _, _ in md]
    check("MainData + PackNotice + ShopInitNotice ... SceneDataNotice", names[:3] == ["PlayerMainDataRsp", "PackNotice", "ShopInitNotice"] and "SceneDataNotice" in names, names)
    mdr = md[0][2]
    check("starter character Fei only (live game)", [c.characterId for c in mdr.characters] == [101001] and mdr.team.char1 == 101001, [c.characterId for c in mdr.characters])
    sd = next(m for n, _, m in md if n == "SceneDataNotice")
    check("scene player spawned at tutorial born point", sd.data.sceneId == 100 and sd.data.players[0].team.char1.Pos.x != 0)
    check("Ping echo", out["PlayerPingReq"][0][2].client_time_ms == 123)
    check("generic OK for unhandled (GetMailsRsp)", out["GetMailsReq"][0][0] == "GetMailsRsp" and out["GetMailsReq"][0][2].status == 1)
finally:
    p.kill(); p.wait()
save = json.load(open(os.path.join(home, "data", "save.json"), encoding="utf-8"))
check("save.json persisted sign + characters", save.get("Sign") == "offline!" and len(save["Characters"]) == 1)

# ---------------------------------------------------------------- 2. capture via fake real server
home2 = tempfile.mkdtemp(prefix="ofexecap_")
upcfg = os.path.join(home2, "up.json")
json.dump({"dispatch_port": 28881, "gate_port": 31001, "log_port": 41001, "player_name": "RealPlayer"}, open(upcfg, "w"))
upenv = dict(os.environ, OF_CONFIG=upcfg, PYTHONIOENCODING="utf-8")
up = subprocess.Popen([sys.executable, os.path.join(PYTOOL, "ofctl.py"), "run"], env=upenv, cwd=home2,
                      stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
p, env = start_exe("capture", home2, {"UpstreamDispatchIp": "127.0.0.1", "UpstreamDispatchPort": 28881})
try:
    wait_port(28881); wait_port(18881)
    region, out = client_session(login_reqs()[:3] + [P.new("ChangeSceneChannelReq", scene_id=1001)])
    check("capture relays login through real server", out["PlayerMainDataReq"][0][2].player_name == "RealPlayer")
finally:
    p.kill(); p.wait(); up.kill(); up.wait()
r = subprocess.run([EXE, "import"], env=env, capture_output=True)
rep = json.load(open(os.path.join(home2, "data", "replay.json"), encoding="utf-8"))
check("import built replay sequences", "PlayerMainDataReq" in rep["sequences"] and "ChangeSceneChannelReq" in rep["sequences"], list(rep["sequences"]))
check("import keeps request/answer pairs (answers that depend on the request)", "PlayerMainDataReq" in rep.get("pairs", {}) and all(x["req"] is not None and x["rsp"] for x in rep["pairs"]["PlayerMainDataReq"]), list(rep.get("pairs", {}))[:5])

# ---------------------------------------------------------------- 3. replay offline
# the UID shown in game is playerLabel, not playerId (0.3). Simulate a save imported by an older version:
# no PlayerLabel, in the my channel (channel id = player id, channel label = the shown UID).
savep = os.path.join(home2, "data", "save.json")
sv = json.load(open(savep, encoding="utf-8"))
check("import keeps the shown UID (playerLabel) apart from playerId", sv.get("PlayerLabel") == sv["UserId"] + 476000, (sv.get("UserId"), sv.get("PlayerLabel")))
sv.pop("PlayerLabel", None); sv["SceneId"] = 9999; sv["ChannelId"] = sv["UserId"]  # in my channel of ガーデン・ロータ
json.dump(sv, open(savep, "w", encoding="utf-8"))
subprocess.run([EXE, "status"], env=dict(os.environ, OF_HOME=home2), capture_output=True)  # loading the save migrates it
sv2 = json.load(open(savep, encoding="utf-8"))
check("old save: UID fixed to the label, my channel stays the player id", sv2.get("PlayerLabel") == sv["UserId"] + 476000 and sv2["ChannelId"] == sv["UserId"], (sv2.get("PlayerLabel"), sv2.get("ChannelId")))
# a 0.3 build of 2026-12-03 moved the my-channel to the label; the official channel id is the player id
sv2["ChannelId"] = sv2["PlayerLabel"]; json.dump(sv2, open(savep, "w", encoding="utf-8"))
subprocess.run([EXE, "status"], env=dict(os.environ, OF_HOME=home2), capture_output=True)
sv3 = json.load(open(savep, encoding="utf-8"))
check("my channel moved to the label is moved back to the player id", sv3["ChannelId"] == sv["UserId"], sv3.get("ChannelId"))
p, env = start_exe("run", home2, {})
try:
    wait_port(11001)
    region, out = client_session(login_reqs()[:3])
    md = out["PlayerMainDataReq"][0][2]
    check("offline replay uses captured player", md.player_name == "RealPlayer")
    check("offline shows the recorded UID (playerLabel), playerId unchanged", md.player_label == sv["UserId"] + 476000 and md.player_id == sv["UserId"], (md.player_id, md.player_label))
finally:
    p.kill(); p.wait()

# --- save slots: switch to an empty slot (new account), back again; files move, nothing is lost
env2 = dict(os.environ, OF_HOME=home2)
def slot(*a):
    return subprocess.run([EXE, "slot", *a], env=env2, capture_output=True, text=True, encoding="cp932", errors="replace").stdout
data2, saves2 = os.path.join(home2, "data"), os.path.join(home2, "saves")
before = open(savep, encoding="utf-8").read()
lst = slot("サブ")
check("slot switch: the current files move to saves/既定, data/ is empty",
      os.path.exists(os.path.join(saves2, "既定", "save.json")) and os.path.exists(os.path.join(saves2, "既定", "replay.json"))
      and not os.path.exists(savep), lst)
check("slot list marks the slot in use", "* サブ" in lst and "既定" in lst, lst)
p, env = start_exe("run", home2, {})
try:
    wait_port(11001)
    region, out = client_session(login_reqs()[:3])
    md = out["PlayerMainDataReq"][0][2]
    check("an empty slot starts a new account", md.player_name != "RealPlayer", md.player_name)
finally:
    p.kill(); p.wait()
slot("copy", "サブ控え")
check("slot copy keeps the slot in use", os.path.exists(os.path.join(saves2, "サブ控え", "save.json")) and os.path.exists(savep))
lst = slot("既定")
check("switching back restores the recorded account unchanged", open(savep, encoding="utf-8").read() == before
      and os.path.exists(os.path.join(data2, "replay.json")) and os.path.exists(os.path.join(saves2, "サブ", "save.json")), lst)
check("refuses a bad slot name", not os.path.exists(os.path.join(saves2, "a")) and "既定" in slot("a/b") + slot())
slot("delete", "サブ控え")
check("slot delete removes an unused slot (to the recycle bin)", not os.path.exists(os.path.join(saves2, "サブ控え")))

# --- ロータ gathering period (MainCityGather Time 1..16 = season x day/night x rain, GameAssembly 2026-12-05)
import datetime
def env_with(weekday, hour_offset, weather):
    sv = json.load(open(savep, encoding="utf-8"))
    now = datetime.datetime.now()
    day = (now + datetime.timedelta(days=(int(weekday) - now.weekday()) % 7)).date()
    target = datetime.datetime.combine(day, datetime.time()) + datetime.timedelta(hours=(weekday - int(weekday)) * 24)
    sv["ClockOffsetMs"] = int((target - now).total_seconds() * 1000) or 1
    sv["TodOffsetSec"] = hour_offset * 3600; sv["WeatherMode"] = weather
    json.dump(sv, open(savep, "w", encoding="utf-8"))
    return subprocess.run([EXE, "env"], env=env2, capture_output=True, text=True, encoding="cp932", errors="replace").stdout
orig = open(savep, encoding="utf-8").read()
o = env_with(4.5, 12, 2)   # Friday, 08:00 + 12 h = 20:00, rain
check("env: Friday night rain = 秋・夜・雨, period 12", "秋・夜・雨" in o and "区分 12" in o, o.strip())
o = env_with(0.5, 0, 1)    # Monday 08:00 sunny
check("env: Monday day sunny = 春・昼・晴れ, period 1", "春・昼・晴れ" in o and "区分 1）" in o, o.strip())
o = env_with(6.5, 4, 2)    # Sunday 12:00 rain
check("env: Sunday day rain = 冬・昼・雨, period 14", "冬・昼・雨" in o and "区分 14" in o, o.strip())
o = env_with(5 + 4 / 24, 0, 1)   # Saturday 04:00 is still Friday (the day turns at 05:00, like the daily reset)
check("env: Saturday 04:00 is still 秋 (day turns at 05:00)", "秋・" in o, o.strip())
o = env_with(5 + 6 / 24, 0, 1)   # Saturday 06:00
check("env: Saturday 06:00 is 冬", "冬・" in o, o.strip())
open(savep, "w", encoding="utf-8").write(orig)

# ---------------------------------------------------------------- new version notice (GitHub releases/latest, faked locally)
import http.server, threading
class _Rel(http.server.BaseHTTPRequestHandler):
    tag = "v9.9.9"
    def do_GET(self):
        body = json.dumps({"tag_name": _Rel.tag, "html_url": "https://example.invalid/releases/tag/" + _Rel.tag}).encode()
        self.send_response(200); self.send_header("Content-Type", "application/json"); self.end_headers(); self.wfile.write(body)
    def log_message(self, *a): pass
srv = http.server.HTTPServer(("127.0.0.1", 0), _Rel); threading.Thread(target=srv.serve_forever, daemon=True).start()
envu = dict(os.environ, OF_HOME=home2, OF_UPDATE_URL=f"http://127.0.0.1:{srv.server_port}/latest")
def upd():
    return subprocess.run([EXE, "update"], env=envu, capture_output=True).stdout.decode("cp932", "replace")
o = upd()
check("update: a newer release on GitHub is reported with its page", "新しいバージョン v9.9.9" in o and "example.invalid" in o, o.strip())
_Rel.tag = "v0.4"
o = upd()
check("update: an older / same release is not reported", "最新" in o, o.strip())
_Rel.tag = "v0.5"
o = upd()
check("update: an older release (v0.5) is not reported for 0.5.2.1, shown as v0.5.2.1", "v0.5.2.1 は最新" in o, o.strip())
_Rel.tag = "v0.5.2.2"
o = upd()
check("update: the 4th part counts (v0.5.2.2 is newer than 0.5.2.1)", "新しいバージョン v0.5.2.2" in o, o.strip())
envu["OF_UPDATE_URL"] = "http://127.0.0.1:1/none"
o = upd()
check("update: no network -> no error, nothing reported", "最新" in o, o.strip())
srv.shutdown()

ok = all(c for _, c in results)
print(f"\n{sum(c for _, c in results)}/{len(results)} passed -> {'ALL PASS' if ok else 'FAILURES'}")
sys.exit(0 if ok else 1)
