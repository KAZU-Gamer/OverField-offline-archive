"""通行証 (battle pass) on generated accounts, against OverFieldOffline.exe.

unlock after tutorial -> info notice (16 seasons, by Activity.ID) -> free Lv1 -> paid lane locked
-> pseudo purchase of the season shop (BuyNotice) -> paid Lv1 outfit -> no double claim
-> exp purchase (currency 102) -> tool: period + level (CLI pass) -> Lv45 paid outfit -> season switch by clock
"""
import json, os, socket, subprocess, sys, tempfile, time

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
        out = {}
        for pk, _ in got: out.setdefault(pk.name, pk.decode())
        out["_order"] = [pk.name for pk, _ in got]
        return out
    def close(self): self.s.close()

DEC = 260628075  # 2026-12 season (Activity.ID); BattlePass.ID 10130, ShopID 100130
NOV25 = 10000

home = tempfile.mkdtemp(prefix="ofbp_")
env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
json.dump({"GameDir": home}, open(os.path.join(home, "config.json"), "w"))
run = lambda *a: subprocess.run([EXE, *a], env=env, capture_output=True)
run("status")

def start():
    p = subprocess.Popen([EXE, "run"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL); wait_port(11001); return p

def season(notice, aid):
    return next((x for x in notice.info if x.activityId == aid), None)

def login(c):
    c.call(P.new("VerifyLoginTokenReq")); c.call(P.new("PlayerLoginReq"))
    return c.call(P.new("PlayerMainDataReq"))

lst = run("pass").stdout.decode("utf-8", "replace").strip().splitlines()
check("CLI pass lists 16 seasons", len(lst) == 16, len(lst))

p = start()
try:
    c = Client()
    r = login(c)
    n = r.get("ActivityBattlePassInfoNotice")
    check("login sends ActivityBattlePassInfoNotice with 16 seasons", n is not None and len(n.info) == 16, n and len(n.info))
    check("pass menu still locked during the tutorial", 100000039 not in r["PlayerMainDataRsp"].unlockFunctions)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999))
    un = r.get("PlayerUnlockFunctionNotice")
    check("leaving the tutorial unlocks the pass menu (100000039)", un is not None and 100000039 in un.unlockFunctions, r["_order"])
    s = season(n, DEC)
    check("season ids are Activity.ID with JST open/close in ms",
          s is not None and time.strftime("%Y-%m-%d", time.gmtime(s.openTime / 1000 + 9 * 3600)) == "2026-12-01", s and s.openTime)
    check("new season: Lv1, not bought", s.level == 1 and not s.hasBuy, (s.level, s.hasBuy))

    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=1, isGetFreeReward=True))
    rw = r["GetActivityBattlePassLevelRewardRsp"]
    check("free Lv1 reward (コイン 1500)", rw.status == 1 and any(d.mainItem.itemId == 101 for d in rw.rewards), r["_order"])
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=1, isGetFreeReward=True))
    check("free Lv1 cannot be claimed twice", r["GetActivityBattlePassLevelRewardRsp"].status != 1)
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=1, isGetFreeReward=False))
    check("paid lane locked before purchase", r["GetActivityBattlePassLevelRewardRsp"].status != 1)
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=2, isGetFreeReward=True))
    check("Lv2 not reached yet", r["GetActivityBattlePassLevelRewardRsp"].status != 1)

    r = c.call(P.new("CreatePayOrderReq", shopId=100130, gridId=1))
    bn = r.get("ActivityBattlePassBuyNotice")
    check("pseudo purchase of shop 100130 -> ActivityBattlePassBuyNotice", bn is not None and bn.activityBattlePassId == DEC, r["_order"])
    s = season(r["ActivityBattlePassInfoNotice"], DEC)
    check("info notice: hasBuy, free Lv1 claimed", s.hasBuy and list(s.freeLvRewardLst) == [1], (s.hasBuy, list(s.freeLvRewardLst)))
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=10130, level=1, isGetFreeReward=False))
    rw = r["GetActivityBattlePassLevelRewardRsp"]
    check("paid Lv1 outfit 4200992 (accepts BattlePass.ID too)", rw.status == 1 and any(d.mainItem.itemId == 4200992 for d in rw.rewards), [d.mainItem.itemId for d in rw.rewards])

    r = c.call(P.new("ActivityBattlePassBuyExpReq", activityBattlePassId=DEC))
    check("exp purchase without 無償晶石 fails", r["ActivityBattlePassBuyExpRsp"].status != 1)
    c.close()
finally:
    p.kill(); p.wait()

run("grant", "102", "100")
run("pass", str(DEC), "44")
p = start()
try:
    c = Client()
    r = login(c)
    s = season(r["ActivityBattlePassInfoNotice"], DEC)
    check("CLI pass <id> 44 -> Lv44 kept with purchase", s.level == 44 and s.hasBuy, (s.level, s.hasBuy))
    r = c.call(P.new("ActivityBattlePassBuyExpReq", activityBattlePassId=DEC))
    be = r["ActivityBattlePassBuyExpRsp"]
    check("exp purchase (50 無償晶石 -> 1000 exp) reaches Lv45", be.status == 1 and be.battlePassLv == 45, (be.status, be.battlePassLv))
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=0, isGetFreeReward=False))
    rw = r["GetActivityBattlePassLevelRewardRsp"]
    ids = [d.mainItem.itemId for d in rw.rewards]
    check("claim-all (level 0) includes the Lv45 paid outfit 4200993", rw.status == 1 and 4200993 in ids, len(ids))
    s = season(r["ActivityBattlePassInfoNotice"], DEC)
    check("claimed lists cover Lv1..45 on both lanes", sorted(s.freeLvRewardLst) == list(range(1, 46)) and sorted(s.paymentLvRewardLst) == list(range(1, 46)))
    import urllib.request
    resp = json.load(urllib.request.urlopen("http://127.0.0.1:18881/offline/period?pass=10001", timeout=5))
    got = c.call(P.new("PlayerPingReq", client_time_ms=int(time.time() * 1000)))
    tn = got.get("PlayerTimeOffsetNotice")
    check("control API /offline/period pushes PlayerTimeOffsetNotice to the running game",
          resp["status"] and tn is not None and time.strftime("%Y-%m", time.localtime(time.time() + tn.player_time_offset)) == "2025-12", (resp, got["_order"]))
    check("... and a fresh pass info notice", "ActivityBattlePassInfoNotice" in got["_order"])
    check("outfits saved", {4200992, 4200993} <= set(json.load(open(os.path.join(home, "data", "save.json"), encoding="utf-8"))["Outfits"]))
    c.close()
finally:
    p.kill(); p.wait()

run("pass", str(NOV25))
p = start()
try:
    c = Client()
    md = login(c)["PlayerMainDataRsp"]
    ts = time.strftime("%Y-%m", time.localtime(time.time() + md.player_time_offset))
    check("CLI pass 10000 moves the client clock into 2025-11", ts == "2025-11", ts)
    c.close()
finally:
    p.kill(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
