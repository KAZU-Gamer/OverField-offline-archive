"""Tutorial battle rewards (present box) and the first main-story chain, against OverFieldOffline.exe.

investigation_20261202 (戦闘ドロップと本編クエスト進行):
  * MonsterDeadRsp had an empty dropItem; GamePlayRewardRsp had no dynamicTreasureBoxInfo -> no present box
  * NpcTalkReq{id: 11000111} (the condition ID) did not advance quest 100011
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

home = tempfile.mkdtemp(prefix="ofquest_")
env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
json.dump({"GameDir": home}, open(os.path.join(home, "config.json"), "w"))
run = lambda *a: subprocess.run([EXE, *a], env=env, capture_output=True)
run("status")
save = lambda: json.load(open(os.path.join(home, "data", "save.json"), encoding="utf-8"))

def start():
    p = subprocess.Popen([EXE, "run"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL); wait_port(11001); return p

def login(c):
    c.call(P.new("VerifyLoginTokenReq")); c.call(P.new("PlayerLoginReq"))
    return c.call(P.new("PlayerMainDataReq"), wait=1.5)

def ids(items): return [(d.mainItem.itemId, d.mainItem.baseItem.num) for d in items]
def quests(r):
    d = {}
    for n in r["_all"].get("QuestNotice", []):
        for q in n.quests: d[q.questId] = q
    return d

p = start()
try:
    c = Client()
    login(c)
    # ---------------- tutorial battle (scene 100)
    r = c.call(P.new("MonsterDeadReq", monsterId=1206, monsterIndex=0))
    md = r["MonsterDeadRsp"]
    check("normal enemy without drops: dropItem is left out (no empty drop)", md.status == 1 and not md.HasField("dropItem"), md)

    r = c.call(P.new("GamePlayRewardReq", rewardId=1001, num=1))
    g = r["GamePlayRewardRsp"]
    box = g.dynamicTreasureBoxInfo
    check("battle reward 1001 -> present box 3001 (dynamicTreasureBoxInfo)", g.status == 1 and g.HasField("dynamicTreasureBoxInfo") and box.boxId == 3001 and box.index >= 1 and box.maxQuality >= 1, g)
    check("... nothing granted before the box is opened", len(g.items) == 0 and "PackNotice" not in r, r["_order"])
    r = c.call(P.new("TreasureBoxOpenReq", boxType=1, treasureBoxIndex=box.index, loc_type=0))
    o = r["TreasureBoxOpenRsp"]
    check("opening the present box shows RewardPool 1001 (経験値300, 無償晶石50, コイン300)", o.status == 1 and sorted(ids(o.items)) == [(1, 300), (101, 300), (102, 50)], ids(o.items))
    r = c.call(P.new("TreasureBoxPickupReq", boxType=1, boxIndex=box.index, pickIndex=-1, loc_type=0))
    pk = r["TreasureBoxPickupRsp"]
    pack = {d.mainItem.itemId: d.mainItem.baseItem.num for d in r["PackNotice"].items} if "PackNotice" in r else {}
    check("picking up grants it (bag: 無償晶石 50, コイン 300; exp -> level)", pk.status == 1 and pack.get(102) == 50 and pack.get(101) == 300 and "PlayerLevelExpNotice" in r, (ids(pk.items), pack, r["_order"]))
    r = c.call(P.new("TreasureBoxPickupReq", boxType=1, boxIndex=box.index, pickIndex=-1, loc_type=0))
    check("the present box cannot be emptied twice", "PackNotice" not in r and len(r["TreasureBoxPickupRsp"].items) == 0)
    r = c.call(P.new("GamePlayRewardReq", rewardId=1002, num=1))
    b2 = r["GamePlayRewardRsp"].dynamicTreasureBoxInfo
    check("boss reward 1002 -> box 3002 with a new index", b2.boxId == 3002 and b2.index == box.index + 1, b2)
    r = c.call(P.new("TreasureBoxOpenReq", boxType=1, treasureBoxIndex=b2.index, loc_type=0))
    check("boss box holds 経験値 175", ids(r["TreasureBoxOpenRsp"].items) == [(1, 175)], ids(r["TreasureBoxOpenRsp"].items))
    r = c.call(P.new("TreasureBoxOpenReq", boxType=1, treasureBoxIndex=99, loc_type=0))
    check("unknown present box -> TREASURE_BOX_NOT_EXIST", r["TreasureBoxOpenRsp"].status == 841)
    # story reward 1003 (exp 300, no box): the client asks again at every login in the garden -> once only
    r = c.call(P.new("GamePlayRewardReq", rewardId=1003, num=1)); g1 = r["GamePlayRewardRsp"]
    check("story reward 1003 gives exp 300 directly", g1.status == 1 and ids(g1.items) == [(1, 300)] and "PlayerLevelExpNotice" in r, (ids(g1.items), r["_order"]))
    r = c.call(P.new("GamePlayRewardReq", rewardId=1003, num=1)); g2 = r["GamePlayRewardRsp"]
    check("story reward 1003 asked again (next login) -> OK, nothing given", g2.status == 1 and len(g2.items) == 0 and "PlayerLevelExpNotice" not in r, (ids(g2.items), r["_order"]))

    # ---------------- end of tutorial -> main quest 100011
    r = c.call(P.new("TutorialReq", tutorial_id=9))
    check("tutorial 9 gives main quest 100011", 100011 in quests(r), r["_order"])
    c.call(P.new("ChangeSceneChannelReq", scene_id=9999), wait=1.5)
    r = c.call(P.new("NpcTalkReq", id=1000111, talkType=1))
    check("mechanism talk 1000111 does not complete 100011", 100011 not in quests(r) or quests(r)[100011].status == 1)
    r = c.call(P.new("NpcTalkReq", id=11000111, talkType=0))
    q = quests(r)
    check("NpcTalkReq{id: 11000111} (condition ID) completes 100011 (immediate reward -> Finish)", 100011 in q and q[100011].status == 3, r["_order"])
    check("... and starts 100012 (next in QuestGroup 100011)", 100012 in q and q[100012].status == 1, list(q))
    r = c.call(P.new("NpcTalkReq", id=11000111, talkType=0))
    check("talking again changes nothing", "QuestNotice" not in r)
    r = c.call(P.new("NpcTalkReq", id=11000121, talkType=0))
    q = quests(r)
    un = r.get("PlayerUnlockFunctionNotice")
    check("100012 completes and its reward unlocks ガチャ (100000007)", 100012 in q and q[100012].status == 3 and un is not None and 100000007 in un.unlockFunctions, r["_order"])
    pack = {d.mainItem.itemId: d.mainItem.baseItem.num for d in r["PackNotice"].items} if "PackNotice" in r else {}
    check("... reward item 104 in the bag, the unlock item too (×1, live: EBagItemTag_UnlockItem)", pack.get(104) == 1 and pack.get(100000007) == 1, pack)
    check("... 100013 (draw a gacha) started", 100013 in q and q[100013].status == 1, list(q))
    r = c.call(P.new("GachaReq", gachaId=1000, isSingle=True), wait=1.5)
    q = quests(r)
    check("one gacha pull completes 100013", r["GachaRsp"].status == 1 and 100013 in q and q[100013].status == 3, (r["GachaRsp"].status, r["_order"]))
    c.close()
finally:
    p.kill(); p.wait()

sv = save()
qs = {q["Id"]: q["Status"] for q in sv["Quests"]}
check("save: 100011-100013 finished, ガチャ unlocked", qs.get(100011) == 3 and qs.get(100012) == 3 and qs.get(100013) == 3 and 100000007 in sv["UnlockFunctions"], (qs, sv["UnlockFunctions"]))

p = start()
try:
    c = Client()
    md = login(c)["PlayerMainDataRsp"]
    check("relogin: ガチャ stays unlocked", 100000007 in md.unlockFunctions)
    r = c.call(P.new("AcceptQuestReq", questId=100021))
    check("next chapter quest can be accepted", r["AcceptQuestRsp"].status == 1)
    c.close()
finally:
    p.kill(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
