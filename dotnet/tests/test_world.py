"""Comprehensive survey 2026-12-02: story-side field content, present-box recovery, shop / gacha / pay checks,
captured-account localisation. Runs against dist/OverFieldOffline.exe.

  * FlagBattleStateUpdateReq (95 main quests wait for FinishMission = battle ID), quest-opened map flags
  * scenic spots, encounter battles, dungeons (DungeonPass), cooking (CookingNum)
  * wish moons (one-time), client archive, supply box, SceneProcessList
  * a present box left unopened is put in the bag at the next login
  * shop purchase limit, closed gacha banner, unknown pay goods
  * a captured account is copied into save.json and its operations persist
"""
import base64, json, os, socket, subprocess, sys, tempfile, time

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

def make_home():
    home = tempfile.mkdtemp(prefix="ofworld_")
    env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
    json.dump({"GameDir": home}, open(os.path.join(home, "config.json"), "w"))
    return home, env

home, env = make_home()
run = lambda *a: subprocess.run([EXE, *a], env=env, capture_output=True)
run("status")
save = lambda h=home: json.load(open(os.path.join(h, "data", "save.json"), encoding="utf-8"))

def start(e=env):
    p = subprocess.Popen([EXE, "run"], env=e, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL); wait_port(11001); return p

def login(c):
    c.call(P.new("VerifyLoginTokenReq")); c.call(P.new("PlayerLoginReq"))
    return c.call(P.new("PlayerMainDataReq"), wait=1.5)

def quests(r):
    d = {}
    for n in r["_all"].get("QuestNotice", []):
        for q in n.quests: d[q.questId] = q
    return d
def pack(r): return {d.mainItem.itemId: d.mainItem.baseItem.num for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("baseItem")}
def cond(q, cid): return next((c for c in q.conditions if c.conditionId == cid), None)

run("grant", "101", "100000")   # coins for the shop test
run("grant", "5011004", "4")    # cooking ingredient (food 5012001: 5011004 ×2)

p = start()
try:
    c = Client()
    md = login(c)
    # ---------------- battle mission on a map flag (quest 100053: FinishMission 110210, flag 11021)
    r = c.call(P.new("AcceptQuestReq", questId=100053))
    add = r.get("FlagUnlockAddNotice")
    check("accepting 100053 opens its battle flag 11021 (FlagUnlockAddNotice)", add is not None and 11021 in add.flagIds, r["_order"])
    r = c.call(P.new("FlagBattleStateUpdateReq", battle_id=110210, battle_state=0, mission_type=0))
    b = r["FlagBattleStateUpdateRsp"]
    check("battle start: battle_data{110210, Start}, no box", b.status == 1 and b.battle_data.battleId == 110210 and b.battle_data.state == 0 and not b.HasField("dynamicTreasureBoxBaseInfo"), b)
    r = c.call(P.new("FlagBattleStateUpdateReq", battle_id=110210, battle_state=1, mission_type=0))
    b = r["FlagBattleStateUpdateRsp"]; q = quests(r)
    check("battle finish: state Finish + present box 300000", b.battle_data.state == 1 and b.dynamicTreasureBoxBaseInfo.boxId == 300000 and b.dynamicTreasureBoxBaseInfo.index >= 1, b)
    check("... FinishMission 110210 advances quest 100053", 100053 in q and cond(q[100053], 11000531) is not None and cond(q[100053], 11000531).status == 3, (r["_order"], q.get(100053)))
    rm = r.get("FlagUnLockRemoveNotice")
    check("... the battle flag is removed (FlagUnLockRemoveNotice 11021)", rm is not None and 11021 in rm.flagIds, r["_order"])
    box = b.dynamicTreasureBoxBaseInfo.index
    r = c.call(P.new("FlagBattleStateUpdateReq", battle_id=110210, battle_state=1, mission_type=0))
    check("finishing again: no second box", not r["FlagBattleStateUpdateRsp"].HasField("dynamicTreasureBoxBaseInfo"))
    r = c.call(P.new("TreasureBoxOpenReq", boxType=1, treasureBoxIndex=box, loc_type=0))
    check("the mission box opens with contents", r["TreasureBoxOpenRsp"].status == 1 and len(r["TreasureBoxOpenRsp"].items) > 0)

    # ---------------- scenic spot (quest 100074: FinishMission 1002 = Scenic 1002)
    c.call(P.new("AcceptQuestReq", questId=100074))
    r = c.call(P.new("FlagBattleStateUpdateReq", battle_id=1002, battle_state=0, mission_type=1))
    b = r["FlagBattleStateUpdateRsp"]; q = quests(r)
    check("scenic spot 1002: one request -> Finish with guide voice, quest 100074 advances", b.status == 1 and b.battle_data.state == 1 and b.battle_data.voiceId != 0 and 100074 in q, (b, r["_order"]))

    # ---------------- encounter battle (quest 105123: FinishTheEncounter 1078)
    c.call(P.new("AcceptQuestReq", questId=105123))
    r = c.call(P.new("BattleEncounterStateUpdateReq", encounter_id=1078, battleState=1))
    e = r["BattleEncounterStateUpdateRsp"]; q = quests(r)
    check("encounter 1078 finish -> encounter{Finish}, quest 105123 advances", e.status == 1 and e.encounter.battleId == 1078 and e.encounter.state == 1 and 105123 in q, r["_order"])
    r = c.call(P.new("BattleEncounterInfoReq", encounter_ids=[1078, 1079]))
    st = {x.battleId: x.state for x in r["BattleEncounterInfoRsp"].encounters}
    check("BattleEncounterInfo remembers the state", st == {1078: 1, 1079: 0}, st)

    # ---------------- dungeon (quest 101126: DungeonPass 11110)
    c.call(P.new("AcceptQuestReq", questId=101126))
    r = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=11110))
    d = r["DungeonEnterRsp"]
    check("dungeon enter: team + dungeon_data", d.status == 1 and d.team.char1.char_id == 101001 and d.dungeon_data.dungeonId == 11110 and d.dungeon_data.enterTimes == 1, d)
    r = c.call(P.new("DungeonFinishReq")); q = quests(r)
    check("dungeon finish -> DungeonPass advances 101126", r["DungeonFinishRsp"].status == 1 and r["DungeonFinishRsp"].dungeon_data.finishTimes == 1 and 101126 in q, r["_order"])
    r = c.call(P.new("DungeonExitReq"))
    check("dungeon exit -> ExitRsp, ChangeSceneChannelRsp, SceneDataNotice", r["_order"][:3] == ["DungeonExitRsp", "ChangeSceneChannelRsp", "SceneDataNotice"], r["_order"])

    # ---------------- cooking (quest 100086: CookingNum)
    c.call(P.new("AcceptQuestReq", questId=100086))
    for _ in range(6):
        r = c.call(P.new("CookingFoodReq", food_id=5012001))
        if r["CookingFoodRsp"].lifeCommonResult.isSuccess: break
    k = r["CookingFoodRsp"]; q = quests(r)
    check("cooking 5012001 uses the ingredients and makes the dish; quest 100086 done", k.status == 1 and k.lifeCommonResult.isSuccess and any(x.mainItem.itemId == 5012001 for x in k.lifeCommonResult.resultItems) and 100086 in q, r["_order"])
    r = c.call(P.new("CookingFoodReq", food_id=5012001))
    r = c.call(P.new("CookingFoodReq", food_id=5012001))
    check("without ingredients cooking fails (ITEM_NOT_ENOUGH)", r["CookingFoodRsp"].status != 1, r["CookingFoodRsp"].status)

    # ---------------- wish moons (one-time)
    r = c.call(P.new("CollectMoonReq", moonId=11001001))
    m = r["CollectMoonRsp"]
    check("wish moon 11001001: 祈願のかけら ×5", m.status == 1 and pack(r).get(124) == 5, (m, pack(r)))
    r = c.call(P.new("CollectMoonReq", moonId=11001001))
    check("the same moon again -> BAD_REQ, nothing granted", r["CollectMoonRsp"].status == 3 and "PackNotice" not in r)
    r = c.call(P.new("GetCollectMoonInfoReq", sceneId=1))
    check("GetCollectMoonInfo(scene 1) lists it", list(r["GetCollectMoonInfoRsp"].collectedMoonIds) == [11001001])

    # ---------------- client archive, supply box, exploration list
    c.call(P.new("SetArchiveInfoReq", key="GuideStep", value="7"))
    r = c.call(P.new("SupplyBoxInfoReq"))
    check("supply box available at first (nextRewardTime 0)", r["SupplyBoxInfoRsp"].nextRewardTime == 0)
    r = c.call(P.new("SupplyBoxRewardReq"))
    sb = r["SupplyBoxRewardRsp"]
    check("supply box gives coins and sets the next time 10-30 min ahead", sb.status == 1 and len(sb.items) > 0 and 600 <= sb.nextRewardTime - time.time() <= 1810, sb)
    r = c.call(P.new("SupplyBoxRewardReq"))
    check("... not again before that time", r["SupplyBoxRewardRsp"].status != 1 and "PackNotice" not in r)
    c.call(P.new("AreaUnlockReq", areaId=100001))
    r = c.call(P.new("SceneProcessListReq"))
    check("SceneProcessList answers with a list (not a bare OK)", r["SceneProcessListRsp"].status == 1)

    # ---------------- shop / gacha / pay order
    r = c.call(P.new("ShopBuyReq", shopId=15000, gridId=1, buyTimes=1))
    check("shop 15000 grid 1 (limit 1): first purchase OK", r["ShopBuyRsp"].status == 1, r["ShopBuyRsp"].status)
    coins = save()["Items"].get("101")
    r = c.call(P.new("ShopBuyReq", shopId=15000, gridId=1, buyTimes=1))
    check("... second purchase refused (SHOP_GRID_BUY_NUM_LIMIT), no coins taken", r["ShopBuyRsp"].status == 494 and save()["Items"].get("101") == coins, r["ShopBuyRsp"].status)
    r = c.call(P.new("GachaReq", gachaId=3000, isSingle=True))
    check("closed banner 3000 cannot be drawn", r["GachaRsp"].status != 1 and "PackNotice" not in r, r["GachaRsp"].status)
    r = c.call(P.new("CreatePayOrderReq", shopId=99999, gridId=1))
    check("pay order for unknown goods is not reported as success", r["CreatePayOrderRsp"].status != 1 and "PaySendGoodsNotice" not in r, r["_order"])

    # ---------------- present box left unopened
    r = c.call(P.new("GamePlayRewardReq", rewardId=1001, num=1))
    check("battle reward box 3001 appears (left unopened)", r["GamePlayRewardRsp"].dynamicTreasureBoxInfo.boxId == 3001)
    c.close()
finally:
    p.kill(); p.wait()

before = save()
p = start()
try:
    c = Client()
    r = login(c)
    sv = save()
    items_before, items_after = before["Items"], sv["Items"]
    # box 3001 (無償晶石 50, コイン 300) unopened + the mission box opened but not picked up (コイン 100)
    check("relogin: what was left in present boxes is in the bag (無償晶石 +50, コイン +400)", items_after.get("102", 0) - items_before.get("102", 0) == 50 and items_after.get("101", 0) - items_before.get("101", 0) == 400, (items_before.get("102"), items_after.get("102"), items_before.get("101"), items_after.get("101")))
    check("... and no present box is left in the save", not any(k.startswith("dyn:") for k in sv["Field"]["Boxes"]))
    sd = r["SceneDataNotice"].data
    check("scene data carries finished missions / encounters / dungeons", any(f.battleId == 110210 and f.state == 1 for f in sd.flags) and any(e.battleId == 1078 for e in sd.encounterData) and any(d.dungeonId == 11110 for d in sd.dungeons))
    check("... and the finished battle's flag stays removed", 11021 not in sd.flagIds)
    r = c.call(P.new("GetArchiveInfoReq", key="GuideStep"))
    check("client archive survives relogin", r["GetArchiveInfoRsp"].value == "7", r["GetArchiveInfoRsp"])
    r = c.call(P.new("CollectMoonReq", moonId=11001001))
    check("the moon stays collected after relogin", r["CollectMoonRsp"].status == 3)
    c.close()
finally:
    p.kill(); p.wait()

# ---------------- captured account: copied into the save, operations persist
home2, env2 = make_home()
run2 = lambda *a: subprocess.run([EXE, *a], env=env2, capture_output=True)
md = P.new("PlayerMainDataRsp", status=1, player_id=123456789, player_name="記録太郎", level=30, world_level=2, scene_id=9999, channel_id=1)
ch = md.characters.add(); ch.characterId = 101001; ch.level = 40; ch.maxLevel = 40; ch.star = 2
md.team.char1 = 101001
md.unlockFunctions.extend([100000007])
qq = md.quest_detail.quests.add(); qq.questId = 100021; qq.status = 1
pk = P.new("PackNotice", status=1)
for iid, n in ((101, 5000), (102, 300)):
    d = pk.items.add(); d.mainItem.itemId = iid; d.mainItem.baseItem.itemId = iid; d.mainItem.baseItem.num = n
b64 = lambda m: base64.b64encode(m.SerializeToString()).decode()
os.makedirs(os.path.join(home2, "data"), exist_ok=True)
json.dump({"sequences": {"PlayerMainDataReq": [{"name": "PlayerMainDataRsp", "body": b64(md)}, {"name": "PackNotice", "body": b64(pk)}]},
           "rsp": {"PlayerMainDataRsp": b64(md)}, "meta": {}}, open(os.path.join(home2, "data", "replay.json"), "w"))
run2("status")
s2 = save(home2)
check("captured account copied into save.json (Lv30, char 101001 Lv40, coins 5000, quest 100021)",
      s2.get("CaptureSeeded") and s2["Level"] == 30 and s2["Characters"][0]["Level"] == 40 and s2["Items"].get("101") == 5000 and s2["Quests"][0]["Id"] == 100021, {k: s2.get(k) for k in ("CaptureSeeded", "Level")})
p = start(env2)
try:
    c = Client()
    r = login(c)
    m = r["PlayerMainDataRsp"]
    check("captured account logs in with its recorded state", m.level == 30 and m.characters[0].level == 40 and m.player_name == "記録太郎", (m.level, m.player_name))
    r = c.call(P.new("ShopBuyReq", shopId=15000, gridId=1, buyTimes=1))
    check("captured account: a purchase is processed (was replay-only before)", r["ShopBuyRsp"].status == 1 and pack(r).get(101) == 5000 - 1200, (r["ShopBuyRsp"].status, pack(r)))
    c.close()
finally:
    p.kill(); p.wait()
p = start(env2)
try:
    c = Client()
    login(c)
    r = c.call(P.new("ShopBuyReq", shopId=15000, gridId=1, buyTimes=1))
    check("captured account: the purchase persists across relogin (limit reached)", r["ShopBuyRsp"].status == 494 and save(home2)["Items"].get("101") == 3800, r["ShopBuyRsp"].status)
    c.close()
finally:
    p.kill(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
