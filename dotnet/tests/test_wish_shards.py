"""祈りの欠片 (item 124): drops from play (WishShards), the 祈願奇跡, and the wish moons coming back every day.
Runs against dist/OverFieldOffline.exe with OF_SHARDS_ALWAYS=1 (every roll pays out).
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
    def call(self, msg, wait=1.0):
        self.pid += 1; self.s.sendall(P.encode(msg, packet_id=self.pid, seq_id=self.pid))
        got = []; end = time.time() + wait; self.s.settimeout(0.3)
        while time.time() < end:
            try: data = self.s.recv(1 << 20)
            except socket.timeout:
                if got: break
                continue
            if not data: break
            got += self.fr.feed(data)
        out = {"_all": {}}
        for pk, _ in got:
            m = pk.decode(); out.setdefault(pk.name, m); out["_all"].setdefault(pk.name, []).append(m)
        out["_order"] = [pk.name for pk, _ in got]
        return out
    def close(self): self.s.close()

home = tempfile.mkdtemp(prefix="ofshard_")
env = dict(os.environ, OF_SHARDS_ALWAYS="1", OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
json.dump({"GameDir": home}, open(os.path.join(home, "config.json"), "w"))
run = lambda *a: subprocess.run([EXE, *a], env=env, capture_output=True)
SAVE = os.path.join(home, "data", "save.json")
save = lambda: json.load(open(SAVE, encoding="utf-8"))
def write(s): json.dump(s, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)

def start():
    p = subprocess.Popen([EXE, "run"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL); wait_port(11001); return p
def login(c):
    c.call(P.new("VerifyLoginTokenReq")); c.call(P.new("PlayerLoginReq"))
    return c.call(P.new("PlayerMainDataReq"), wait=1.5)


def pack124(r):
    return sum(i.mainItem.baseItem.num for n in r["_all"].get("PackNotice", []) for i in n.items if i.mainItem.itemId == 124)

def big(c):  # a 祈願奇跡 of today: the first moon of the first field marked on the world map
    if not hasattr(big, "id"):
        f = c.call(P.new("GenericGameBReq", generic_msg_id=6))["GenericGameBRsp"].params[0].int_value
        big.id = c.call(P.new("GetCollectMoonInfoReq", sceneId=f))["GetCollectMoonInfoRsp"].emotionMoons[0].moonId
    return big.id

run("status")
# ---------------- in the tutorial nothing: the notice would open the wish guide before the tutorial ends
sv = save(); sv["TutorialDone"] = False; write(sv)
p = start()
try:
    c = Client(); login(c)
    r = c.call(P.new("GatherReq", gatherItem={"Index": 7, "Reward": 200000101, "isLucky": False}), wait=1.5)
    check("tutorial: a gather gives no shards and no MoonQuestGamePlayRewardNotice", "MoonQuestGamePlayRewardNotice" not in r["_all"] and pack124(r) == 0, r["_order"])
    c.close()
finally:
    p.terminate(); p.wait()
sv = save(); sv["TutorialDone"] = True; write(sv)  # the rest is past the tutorial
p = start()
try:
    c = Client(); login(c)
    # ---------------- gathering may give shards (tutorial page 3); OF_SHARDS_ALWAYS makes every roll pay
    r = c.call(P.new("GatherReq", gatherItem={"Index": 7, "Reward": 200000101, "isLucky": False}), wait=1.5)
    mq = r["_all"].get("MoonQuestGamePlayRewardNotice", [])
    check("gather -> MoonQuestGamePlayRewardNotice with 祈りの欠片 ×5", len(mq) == 1 and mq[0].rewards[0].mainItem.itemId == 124 and mq[0].rewards[0].mainItem.baseItem.num == 5, (mq, r["_order"]))
    check("... its id is 1100 + the MoonQuest row (20010006..11 = gather tools -> 1105..1110)", len(mq) == 1 and 1105 <= mq[0].id <= 1110, mq[0].id if mq else None)
    check("... and the bag gets them (PackNotice 124)", pack124(r) > 0, r["_order"])
    od = r["_order"]
    check("... the notice comes first, then GatherRsp and the PackNotice, as live (0.5.2.1: last, no gain shown)", od.index("MoonQuestGamePlayRewardNotice") < od.index("GatherRsp") < len(od) - 1 - od[::-1].index("PackNotice"), od)
    # ---------------- 祈願奇跡 (tutorial page 2): once a day
    r = c.call(P.new("EmotionMoonInteractReq", emotionMoonId=big(c)))
    check("祈願奇跡: interacted, shards given", r["EmotionMoonInteractRsp"].status == 1 and pack124(r) > 0, r["_order"])
    r = c.call(P.new("EmotionMoonInteractReq", emotionMoonId=big(c)))
    check("... the same one again the same day gives nothing", "PackNotice" not in r, r["_order"])
    # ---------------- moons: once a day
    r = c.call(P.new("CollectMoonReq", moonId=11001001))
    check("moon 11001001 collected (×5)", r["CollectMoonRsp"].status == 1, r["CollectMoonRsp"].status)
    r = c.call(P.new("CollectMoonReq", moonId=11001001))
    check("... again the same day -> BAD_REQ", r["CollectMoonRsp"].status == 3)
    c.close()
finally:
    p.terminate(); p.wait()

sv = save()
check("save: today's moons and the day are kept", 11001001 in sv["Field"]["Moons"] and sv["Ext"]["MoonDay"] != "", (sv["Field"]["Moons"], sv["Ext"].get("MoonDay")))
sv["Ext"]["MoonDay"] = "20000101"  # a later day (05:00 passed)
write(sv)
p = start()
try:
    c = Client(); login(c)
    r = c.call(P.new("GetCollectMoonInfoReq", sceneId=1))
    check("next day: the moons are back (none collected)", list(r["GetCollectMoonInfoRsp"].collectedMoonIds) == [], list(r["GetCollectMoonInfoRsp"].collectedMoonIds))
    r = c.call(P.new("CollectMoonReq", moonId=11001001))
    check("... moon 11001001 can be collected again", r["CollectMoonRsp"].status == 1 and pack124(r) + sum(x.mainItem.baseItem.num for x in r["CollectMoonRsp"].rewards) >= 5, r["_order"])
    r = c.call(P.new("EmotionMoonInteractReq", emotionMoonId=big(c)))
    check("... and the 祈願奇跡 gives shards again", pack124(r) > 0, r["_order"])
    c.close()
finally:
    p.terminate(); p.wait()

# ---------------- 祈願石: converted by the server when the shards reach the cost, received with the moon button
# (recording 2026-12-03: 60 -> DailyTaskUpdateNotice {todayConverted 1, exchangeTimesLeft +1}, PackNotice 124 = 0; 不具合 2026-12-19)
sv = save(); sv["Items"]["124"] = 55; sv["Items"]["125"] = 0
sv["Ext"].update(DailyConverted=0, DailyPending=2, DailyDay="20000101"); write(sv)  # two left over from an earlier day
p = start()
try:
    c = Client(); m = login(c)["PlayerMainDataRsp"].daily_task
    check("login: the stones left over are still waiting, today's conversions are 0", m.exchange_times_left == 2 and m.today_converted == 0, m)
    r = c.call(P.new("GatherReq", gatherItem={"Index": 8, "Reward": 200000101, "isLucky": False}), wait=1.5)
    u = r.get("DailyTaskUpdateNotice")
    check("55 + 5 shards -> DailyTaskUpdateNotice (converted 1, waiting 3)", u is not None and u.today_converted == 1 and u.exchange_times_left == 3 and len(u.tasks) == 4, r["_order"])
    last = [i.mainItem.baseItem.num for n in r["_all"]["PackNotice"] for i in n.items if i.mainItem.itemId == 124]
    check("... the shards: 60, then 0 after the notice", last == [60, 0] and r["_order"].index("DailyTaskUpdateNotice") < len(r["_order"]) - 1 - r["_order"][::-1].index("PackNotice"), (last, r["_order"]))
    r = c.call(P.new("DailyTaskExchangeReq", exchange_all=True)); x = r["DailyTaskExchangeRsp"]
    check("the moon button gives all three, none waiting", x.status == 1 and x.rewards[0].mainItem.baseItem.num == 3 and x.exchange_times_left == 0 and save()["Items"]["125"] == 3, x)
    check("... and does not touch the shards", not [i for n in r["_all"]["PackNotice"] for i in n.items if i.mainItem.itemId == 124], r["_order"])
    c.close()
finally:
    p.terminate(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
