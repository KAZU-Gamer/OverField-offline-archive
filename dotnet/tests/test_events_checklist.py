"""Event stages per open channel (server clock) + recording checklist auto-completion."""
import json, os, re, socket, subprocess, sys, tempfile, time

HERE = os.path.dirname(os.path.abspath(__file__))
PYTOOL = os.path.abspath(os.path.join(HERE, "..", ".."))
EXE = os.path.abspath(os.path.join(HERE, "..", "dist", "OverFieldOffline.exe"))
sys.path.insert(0, PYTOOL)
from ofserver import protocol as P  # noqa: E402

results = []
def check(name, cond, detail=""):
    results.append(bool(cond)); print(("PASS " if cond else "FAIL ") + name + (f"  [{detail}]" if detail != "" else ""))

def wait_port(port, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        try: socket.create_connection(("127.0.0.1", port), 0.5).close(); return True
        except OSError: time.sleep(0.3)
    return False

class Client:
    def __init__(self):
        self.s = socket.create_connection(("127.0.0.1", 11001), timeout=5); self.fr = P.FrameReader(); self.pid = 0
    def call(self, msg, wait=1.2):
        self.pid += 1; self.s.sendall(P.encode(msg, packet_id=self.pid, seq_id=self.pid))
        got = []; end = time.time() + wait; self.s.settimeout(0.3)
        while time.time() < end:
            try: data = self.s.recv(1 << 20)
            except socket.timeout:
                if got: break
                continue
            if not data: break
            got += self.fr.feed(data)
        return [(pk.name, pk.head.packet_id, pk.decode()) for pk, _ in got]
    def close(self): self.s.close()

ts = lambda ms: time.strftime("%Y-%m-%d", time.localtime(ms / 1000))
# client clock after PlayerTimeOffsetNotice = device now + player_time_offset (s) (AccountSystem.OnPlayerTimeOffsetNotice)
cts = lambda n: ts((time.time() + n.player_time_offset) * 1000)

# ---------------------------------------------------------------- event stages
home = tempfile.mkdtemp(prefix="ofev_")
env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
json.dump({"GameDir": home}, open(os.path.join(home, "config.json"), "w"))
subprocess.run([EXE, "status"], env=env, capture_output=True)
save_p = os.path.join(home, "data", "save.json")
p = subprocess.Popen([EXE, "run"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL); wait_port(11001)
try:
    c = Client()
    c.call(P.new("VerifyLoginTokenReq")); c.call(P.new("PlayerLoginReq")); c.call(P.new("PlayerMainDataReq"))
    ping = c.call(P.new("PlayerPingReq", client_time_ms=int(time.time() * 1000)))
    pr = [d for n, _, d in ping if n == "PlayerPingRsp"][0]
    check("ping answers the real clock (offset travels separately)", abs(pr.server_time_ms / 1000 - time.time()) < 60, pr.server_time_ms)
    c.call(P.new("ChangeSceneChannelReq", scene_id=9999))  # leave tutorial -> channel 1 (normal stage)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=2))
    names = [n for n, _, _ in r]
    check("channel 2: PlayerTimeOffsetNotice (re-selects the stage) pushed before the scene change", names[:2] == ["PlayerTimeOffsetNotice", "ChangeSceneChannelRsp"], names)
    pr = r[0][2]; rsp_pid = r[1][1]
    check("ChangeSceneChannelRsp keeps the request packet_id, clock push uses 0", rsp_pid == c.pid and r[0][1] == 0, (r[0][1], rsp_pid))
    check("notice carries the real time + offset in seconds", abs(pr.server_real_time / 1000 - time.time()) < 60 and pr.player_time_offset != 0, (pr.server_real_time, pr.player_time_offset))
    check("channel 2 runs on an event date (past/future)", cts(pr) != time.strftime("%Y-%m-%d"), cts(pr))
    dates = {}
    for ch in range(2, 31):
        r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=ch))
        push = [d for n, _, d in r if n == "PlayerTimeOffsetNotice"]
        if push: dates[ch] = cts(push[0])
    check("different open channels -> different event dates", len(set(dates.values())) >= 4, dates)
    c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=2))
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=1))
    push = [d for n, _, d in r if n == "PlayerTimeOffsetNotice"]
    check("back to channel 1 -> offset 0 (real date)", push and push[0].player_time_offset == 0, push and push[0].player_time_offset)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=100023))
    push = [d for n, _, d in r if n == "PlayerTimeOffsetNotice"]; cr = [d for n, _, d in r if n == "ChangeSceneChannelRsp"]
    sd = [d for n, _, d in r if n == "SceneDataNotice"]
    check("open channel 23 is numbered 100023 (> 100000: the hot fix hides 活动家具, 2.25); same stage date as asking for 23",
          cr and cr[0].channel_id == 100023 and sd and sd[0].data.channelId == 100023 and sd[0].data.channel_label == 100023 and cts(push[0]) == dates.get(23) if push else dates.get(23) is None,
          (cr and cr[0].channel_id, sd and (sd[0].data.channelId, sd[0].data.channel_label), push and cts(push[0]), dates.get(23)))
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=7))
    cr = [d for n, _, d in r if n == "ChangeSceneChannelRsp"]
    check("asking for open channel 7 (old numbering) goes to 100007", cr and cr[0].channel_id == 100007, cr and cr[0].channel_id)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=100031))
    cr = [d for n, _, d in r if n == "ChangeSceneChannelRsp"]
    check("... 100031 (beyond the open channel count) falls back to open channel 100001", cr and cr[0].channel_id == 100001, cr and cr[0].channel_id)
    c.close()
finally:
    p.kill(); p.wait()
log = open(os.path.join(home, "logs", "server.log"), encoding="utf-8").read()
labels = re.findall(r"イベント装飾「(.+?)」", log)
check("stage labels logged (桜/観覧車/クリスマス ...)", any("桜" in l for l in labels) and any("観覧車" in l for l in labels), sorted(set(labels)))

# ---------------------------------------------------------------- a picked gacha period wins over the channel decoration date (2.20)
home3 = tempfile.mkdtemp(prefix="ofgp_")
env3 = dict(os.environ, OF_HOME=home3, OF_CONFIG=os.path.join(home3, "config.json"))
json.dump({"GameDir": home3}, open(os.path.join(home3, "config.json"), "w"))
subprocess.run([EXE, "status"], env=env3, capture_output=True)
subprocess.run([EXE, "banner", "3003"], env=env3, capture_output=True)
p = subprocess.Popen([EXE, "run"], env=env3, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL); wait_port(11001)
try:
    c = Client()
    c.call(P.new("VerifyLoginTokenReq")); c.call(P.new("PlayerLoginReq")); c.call(P.new("PlayerMainDataReq"))
    c.call(P.new("ChangeSceneChannelReq", scene_id=9999))
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=10))
    push = [d for n, _, d in r if n == "PlayerTimeOffsetNotice"]
    check("picked banner 3003: channel 10 still shows its own decoration date (2025-08) to the game", push and cts(push[0]).startswith("2025-08"), push and cts(push[0]))
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=12))
    push = [d for n, _, d in r if n == "PlayerTimeOffsetNotice"]
    check("... and channel 12 its own (2025-12-18 クリスマス 2.0), so the look changes with the channel", push and cts(push[0]).startswith("2025-12"), push and cts(push[0]))
    c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=10))
    g = [d for n, _, d in c.call(P.new("GachaListReq")) if n == "GachaListRsp"]
    check("... and the gacha list in channel 10 has banner 3003", g and 3003 in [x.gachaId for x in g[0].gachas], g and [x.gachaId for x in g[0].gachas])
    c.close()
finally:
    p.kill(); p.wait()

# ---------------------------------------------------------------- checklist (capture through a fake real server)
home2 = tempfile.mkdtemp(prefix="ofchk_")
upcfg = os.path.join(home2, "up.json")
json.dump({"dispatch_port": 28881, "gate_port": 31001, "log_port": 41001}, open(upcfg, "w"))
up = subprocess.Popen([sys.executable, os.path.join(PYTOOL, "ofctl.py"), "run"], env=dict(os.environ, OF_CONFIG=upcfg), cwd=home2,
                      stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
env2 = dict(os.environ, OF_HOME=home2, OF_CONFIG=os.path.join(home2, "config.json"))
json.dump({"UseHosts": False}, open(os.path.join(home2, "config.json"), "w"))
cap = subprocess.Popen([EXE, "capture"], env=env2, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
try:
    wait_port(28881); wait_port(18881)
    s = socket.create_connection(("127.0.0.1", 18881), timeout=5)
    s.sendall(b"GET http://127.0.0.1:28881/dispatch/region_info HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n"); s.recv(65536); s.close()
    c = Client()
    for m in [P.new("PlayerMainDataReq"), P.new("GachaListReq"), P.new("GetWeaponReq"),
              P.new("ShopInfoReq", shopId=300), P.new("ShopInfoReq", shopId=300), P.new("ShopInfoReq", shopId=400),
              P.new("ShopInfoReq", shopId=500), P.new("ShopInfoReq", shopId=100), P.new("ShopInfoReq", shopId=200), P.new("ShopInfoReq", shopId=600),
              P.new("ShopInfoReq", shopId=800), P.new("ShopInfoReq", shopId=900), P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=5),
              P.new("ItemUseReq"), P.new("FriendReq"), P.new("WishListOperateReq"), P.new("BlessTreeUnlockReq")]:
        c.call(m, wait=0.6)
    c.close(); time.sleep(0.5)
finally:
    cap.kill(); cap.wait(); up.kill(); up.wait()
caplog = open([os.path.join(r, f) for r, _, fs in os.walk(os.path.join(home2, "captures")) for f in fs if f == "capture.log"][0], encoding="utf-8").read()
done = re.findall(r"記録チェック完了: (.+)", caplog)
check("login / weapon / shop(8 kinds) / channel auto-completed",
      {"ゲームにログインする", "バッグで武器を表示", "ショップを8種類以上開く", "チャンネルを切り替える"} <= set(done), done)
check("login-time auto request (GachaListReq) does not complete anything", "ガチャ画面で履歴を開く" not in done)
check("2.12: unimplemented requests are on the checklist (item use, optional friend list)",
      {"アイテムを使う", "フレンド一覧・検索を開く"} <= set(done), done)
check("2.12: wish list / bless tree complete on the operation (opening the screen sends nothing)",
      {"ほしい物リストに登録・解除する", "祈願の木で解放する"} <= set(done), done)

# import while the packet log is still open for writing (GUI import during / right after a capture)
capdir = [r for r, _, fs in os.walk(os.path.join(home2, "captures")) if "packets.jsonl" in fs][0]
holder = open(os.path.join(capdir, "packets.jsonl"), "a", encoding="utf-8")
try:
    imp = subprocess.run([EXE, "import", capdir], env=env2, capture_output=True, timeout=60)
finally:
    holder.close()
txt = (imp.stdout + imp.stderr).decode("cp932", "replace").replace("Fffd", "?")
check("2.12: import works while packets.jsonl is open (no 'used by another process')",
      imp.returncode == 0 and "another process" not in txt and os.path.exists(os.path.join(home2, "data", "replay.json")), txt[-300:])

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
