"""Field acquisition on generated accounts (landmarks, collectibles, chests, warp points, gathering), against OverFieldOffline.exe.

Everything here is one-time in the live game, so the checks are: the reply carries what the client needs,
the grant happens exactly once, and the state survives a relogin.
  tutorial scene 100: landmark 101, クルミ 10200002, chests 30001/30002
  scene 1: landmark 1001 (exp -> level), warp point 15101, gathering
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

home = tempfile.mkdtemp(prefix="offield_")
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
def pack(r): return {d.mainItem.itemId: d.mainItem.baseItem.num for d in r["PackNotice"].items} if "PackNotice" in r else {}

# ---------------------------------------------------------------- first session (tutorial scene)
p = start()
try:
    c = Client()
    r = login(c)
    sd = r["SceneDataNotice"].data
    check("tutorial scene lists its two chests closed (30001, 30002)",
          sd.sceneId == 100 and [(b.index, b.boxId, b.state) for b in sd.treasureBoxes] == [(0, 30001, 0), (1, 30002, 0)],
          [(b.index, b.boxId, b.state) for b in sd.treasureBoxes])
    check("no landmark / collectible yet", len(sd.areas) == 0 and len(sd.collections) == 0)

    # --- landmark 101 (the tutorial blocker: the client needs rsp.area)
    r = c.call(P.new("AreaUnlockReq", areaId=101))
    a = r["AreaUnlockRsp"]
    check("AreaUnlockRsp carries the area (101, Unlock, Lv1)", a.status == 1 and a.HasField("area") and a.area.areaId == 101 and a.area.areaState == 1 and a.area.level == 1, a)
    check("landmark reward from Area.UnlockPoolID 101 = 無償晶石×10", [(i.itemId, i.num) for i in a.area.items] == [(102, 10)] and pack(r).get(102) == 10, (list(a.area.items), pack(r)))
    r = c.call(P.new("AreaUnlockReq", areaId=101))
    a = r["AreaUnlockRsp"]
    check("unlocking again: still OK with the area, nothing granted", a.status == 1 and a.area.areaId == 101 and len(a.area.items) == 0 and "PackNotice" not in r, r["_order"])
    r = c.call(P.new("AreaAchieveListReq", areaId=101))
    check("AreaAchieveList answers (client asks right after unlocking)", r["AreaAchieveListRsp"].status == 1 and r["AreaAchieveListRsp"].areaId == 101)

    # --- collectible クルミ
    r = c.call(P.new("CollectingReq", itemId=10200002))
    cr = r["CollectingRsp"]
    col = cr.collections[0] if cr.collections else None
    check("CollectingRsp: collection type 2 with itemMap[10200002] (NotReward)",
          cr.status == 1 and col is not None and col.type == 2 and 10200002 in col.itemMap and col.itemMap[10200002].status == 0, cr)
    check("... and the item itself in items (pickup display) + bag", ids(cr.items) == [(10200002, 1)] and pack(r).get(10200002) == 1, (ids(cr.items), pack(r)))
    check("... level/exp from Level.CollectItemLevel", col.level >= 1, (col.level, col.exp))
    r = c.call(P.new("CollectingReq", itemId=10200002))
    cr = r["CollectingRsp"]
    check("collecting again: state only, nothing granted", cr.status == 1 and len(cr.items) == 0 and "PackNotice" not in r and 10200002 in cr.collections[0].itemMap, r["_order"])
    r = c.call(P.new("CollectionRewardReq", itemId=10200002))
    rr = r["CollectionRewardRsp"]
    check("collection reward (CollectionItemItem.RewardID 101 = 無償晶石×10)", rr.status == 1 and ids(rr.items) == [(102, 10)] and rr.collectionRewardData.status == 1 and pack(r).get(102) == 20, (ids(rr.items), pack(r)))
    r = c.call(P.new("CollectionRewardReq", itemId=10200002))
    check("collection reward cannot be claimed twice", r["CollectionRewardRsp"].status == 1442 and "PackNotice" not in r, r["CollectionRewardRsp"].status)
    r = c.call(P.new("CollectionRewardReq", itemId=10200003))
    check("reward of a collectible not picked up is refused", r["CollectionRewardRsp"].status == 1440)

    # --- chests 30001 / 30002
    # the coins are not paid in advance (a PackNotice may still carry 祈願石のかけら 124 from the chest)
    coin_pushed = lambda r: any(it.mainItem.itemId == 101 for pn in r.get("_all", {}).get("PackNotice", []) for it in pn.items)
    r = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=0, loc_type=0))
    o = r["TreasureBoxOpenRsp"]
    check("chest 30001 opens with コイン×10 (one-time: nextRefreshTime 0), not granted yet", o.status == 1 and ids(o.items) == [(101, 10)] and o.nextRefreshTime == 0 and not coin_pushed(r), (ids(o.items), o.nextRefreshTime))
    r = c.call(P.new("TreasureBoxPickupReq", boxType=0, boxIndex=0, pickIndex=-1, loc_type=0))
    pk = r["TreasureBoxPickupRsp"]
    check("pickup all grants コイン×10", pk.status == 1 and ids(pk.items) == [(101, 10)] and pack(r).get(101) == 10, (ids(pk.items), pack(r)))
    r = c.call(P.new("TreasureBoxPickupReq", boxType=0, boxIndex=0, pickIndex=-1, loc_type=0))
    check("second pickup grants nothing", len(r["TreasureBoxPickupRsp"].items) == 0 and "PackNotice" not in r)
    r = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=0, loc_type=0))
    check("opening the emptied one-time chest again gives nothing", r["TreasureBoxOpenRsp"].status == 1 and len(r["TreasureBoxOpenRsp"].items) == 0)
    r = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=1, loc_type=0))
    check("chest 30002 holds 無償晶石×10", ids(r["TreasureBoxOpenRsp"].items) == [(102, 10)])
    r = c.call(P.new("TreasureBoxPickupReq", boxType=0, boxIndex=1, pickIndex=1, loc_type=0))
    check("pickup by 1-based index", ids(r["TreasureBoxPickupRsp"].items) == [(102, 10)] and pack(r).get(102) == 30, pack(r))
    r = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=7, loc_type=0))
    check("unknown chest index -> TREASURE_BOX_NOT_EXIST", r["TreasureBoxOpenRsp"].status == 841)

    r = c.call(P.new("GetCollectItemIdsReq"))
    got = set(r["GetCollectItemIdsRsp"].itemIds)
    check("GetCollectItemIds lists obtained items (クルミ, coin, crystal)", {10200002, 101, 102} <= got, sorted(got)[:10])
    c.close()
finally:
    p.kill(); p.wait()

sv = save()
check("save: area 101, collectible rewarded, chests opened", sv["Field"]["Areas"]["101"]["Rewarded"] and sv["Field"]["Collected"]["10200002"] == 1 and sv["Field"]["Boxes"]["100:0"]["Opened"], sv["Field"])
check("bag totals: 無償晶石 30, コイン 10, クルミ 1", sv["Items"].get("102") == 30 and sv["Items"].get("101") == 10 and sv["Items"].get("10200002") == 1, sv["Items"])

# ---------------------------------------------------------------- relogin: state restored, nothing granted twice
p = start()
try:
    c = Client()
    r = login(c)
    sd = r["SceneDataNotice"].data
    check("relogin: SceneData.areas has 101 unlocked", [(a.areaId, a.areaState) for a in sd.areas] == [(101, 1)], list(sd.areas))
    cols = {x.type: x for x in sd.collections}
    check("relogin: SceneData.collections has クルミ (claimed)", 2 in cols and cols[2].itemMap[10200002].status == 1, list(sd.collections))
    bx = {b.index: b for b in sd.treasureBoxes}
    check("relogin: chest 0 open and empty, chest 1 open", bx[0].state == 1 and len(bx[0].rewards) == 0 and bx[1].state == 1, [(b.index, b.state, len(b.rewards)) for b in sd.treasureBoxes])
    r = c.call(P.new("AreaUnlockReq", areaId=101))
    check("relogin: landmark 101 not paid again", len(r["AreaUnlockRsp"].area.items) == 0 and "PackNotice" not in r)
    r = c.call(P.new("CollectingReq", itemId=10200002))
    check("relogin: クルミ not given again", len(r["CollectingRsp"].items) == 0 and "PackNotice" not in r)

    # --- leave the tutorial, scene 1
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=1), wait=1.5)
    sd = r["SceneDataNotice"].data
    check("scene 1: warp point flags listed (15101)", 15101 in sd.flagIds, list(sd.flagIds)[:10])
    check("scene 1: unopened chests are not listed", len(sd.treasureBoxes) == 0, len(sd.treasureBoxes))
    r = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=0, loc_type=0))
    rb = ids(r["TreasureBoxOpenRsp"].items)
    check("桜庭 red chest 101001 = fixed weapon マジカルロッド 1403303 (pool 1601001 = 1500000+boxId)", r["TreasureBoxOpenRsp"].status == 1 and [i for i, _ in rb] == [1403303], rb)
    lv0 = save()["Level"]
    r = c.call(P.new("AreaUnlockReq", areaId=1001))
    a = r["AreaUnlockRsp"]
    items = sorted((i.itemId, i.num) for i in a.area.items)
    check("landmark 1001 reward (経験値300, 無償晶石50, コイン300)", items == [(1, 300), (101, 300), (102, 50)], items)
    lvn = r.get("PlayerLevelExpNotice")
    check("経験値 raises the player level (PlayerLevelExpNotice)", lvn is not None and (lvn.level > lv0 or lvn.exp == 300), (lv0, lvn))
    check("経験値 is not put into the bag", 1 not in pack(r), pack(r))
    r = c.call(P.new("AcceptQuestReq", questId=100023))
    aq = r["AcceptQuestRsp"].quest
    check("quest 100023 taken afterwards already counts the landmark (AreaUlockNum)",
          aq.questId == 100023 and all(x.status == 3 for x in aq.conditions) and len(aq.conditions) > 0, aq)

    r = c.call(P.new("ManualFlagUnlockReq", flagId=15101))
    m = r["ManualFlagUnlockRsp"]
    check("warp point 15101 unlocked (NotReward)", m.status == 1 and m.flag.flagId == 15101 and m.flag.status == 0)
    r = c.call(P.new("ManualFlagUnlockReq", flagId=15101))
    check("unlocking it again is harmless", r["ManualFlagUnlockRsp"].status == 1 and r["ManualFlagUnlockRsp"].flag.flagId == 15101)
    r = c.call(P.new("ManualFlagRewardReq", flagId=15101))
    fr = r["ManualFlagRewardRsp"]
    check("warp point reward (Manual.UnLockRewardID 201)", fr.status == 1 and fr.flag.status == 1 and len(fr.items) > 0, ids(fr.items))
    r = c.call(P.new("ManualFlagRewardReq", flagId=15101))
    check("warp point reward cannot be claimed twice", r["ManualFlagRewardRsp"].status == 1462)
    r = c.call(P.new("ManualListReq"))
    check("ManualList returns the warp point as claimed", [(f.flagId, f.status) for f in r["ManualListRsp"].flags] == [(15101, 1)])

    r = c.call(P.new("GatherReq", gatherItem={"Index": 5, "Reward": 100100001, "isLucky": False}))
    g = r["GatherRsp"]
    check("gathering gives the GatherReward item and counts the daily limit", g.status == 1 and g.index == 5 and ids(g.items) == [(20100001, 1)] and g.groupGatherLimit.gatherLimit.gatherNum == 1 and g.groupGatherLimit.gatherLimit.gatherLimitNum > 0,
          (ids(g.items), g.groupGatherLimit))

    r = c.call(P.new("MonsterDeadReq", monsterId=1, monsterIndex=3))
    md = r["MonsterDeadRsp"]
    check("MonsterDeadRsp without drops leaves dropItem out", md.status == 1 and not md.HasField("dropItem"))
    r = c.call(P.new("RiddleStateUpdateReq", riddle_id=100001, battle_state=1, is_win=True))
    rr = r["RiddleStateUpdateRsp"]
    bx = rr.dynamicTreasureBoxBaseInfo
    check("riddle solved: reward comes in a RiddleTreasureBox (id = RewardPoolID 2001)", rr.status == 1 and rr.riddle_data.isWin and rr.HasField("dynamicTreasureBoxBaseInfo") and bx.boxId == 2001 and "PackNotice" not in r, rr)
    c.call(P.new("TreasureBoxOpenReq", boxType=1, treasureBoxIndex=bx.index, loc_type=0))
    r = c.call(P.new("TreasureBoxPickupReq", boxType=1, boxIndex=bx.index, pickIndex=-1, loc_type=0))
    check("riddle box pays exp 175 and 102 x10 as recorded (<= 0.5.2.3: エナジードリンクL x10)", ids(r["TreasureBoxPickupRsp"].items) == [(1, 175), (102, 10)] and "PackNotice" in r, (ids(r["TreasureBoxPickupRsp"].items), r["_order"]))
    r = c.call(P.new("RiddleStateUpdateReq", riddle_id=100001, battle_state=1, is_win=True))
    check("riddle reward not paid twice (no second box)", "PackNotice" not in r and not r["RiddleStateUpdateRsp"].HasField("dynamicTreasureBoxBaseInfo"))
    c.close()
finally:
    p.kill(); p.wait()

sv = save()
check("save: level/exp updated and 経験値 not stored as an item", "1" not in sv["Items"] and (sv["Level"] > 1 or sv["Exp"] >= 300), (sv["Level"], sv["Exp"]))
check("save: warp point and riddle kept", sv["Field"]["Flags"].get("15101") == 1 and sv["Field"]["Riddles"]["100001"]["Rewarded"])

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
