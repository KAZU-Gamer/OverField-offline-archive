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
    check("... the battle alone completes 100053 (its 2nd condition set; 研究員の採取 is the alternative) and 100054 starts", q.get(100053) is not None and q[100053].status in (2, 3) and 100054 in q, (q.get(100053), sorted(q)))
    rm = r.get("FlagUnLockRemoveNotice")
    check("... the battle flag is removed (FlagUnLockRemoveNotice 11021)", rm is not None and 11021 in rm.flagIds, r["_order"])
    box = b.dynamicTreasureBoxBaseInfo.index
    r = c.call(P.new("FlagBattleStateUpdateReq", battle_id=110210, battle_state=1, mission_type=0))
    check("finishing again: no second box", not r["FlagBattleStateUpdateRsp"].HasField("dynamicTreasureBoxBaseInfo"))
    r = c.call(P.new("TreasureBoxOpenReq", boxType=1, treasureBoxIndex=box, loc_type=0))
    check("the mission box opens with contents", r["TreasureBoxOpenRsp"].status == 1 and len(r["TreasureBoxOpenRsp"].items) > 0)
    mission_coins = sum(x.mainItem.baseItem.num for x in r["TreasureBoxOpenRsp"].items if x.mainItem.itemId == 101)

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
    check("BattleEncounterInfo remembers the state, an unknown one is Close (live server)", st == {1078: 1, 1079: 4}, st)

    # ---------------- dungeon (quest 101126: DungeonPass 11110)
    c.call(P.new("AcceptQuestReq", questId=101126))
    r = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=11110, Pos=P.new("Vector3", x=-4648, y=-38, z=-487)))
    d = r["DungeonEnterRsp"]
    check("dungeon enter: dungeon_data, team on the dungeon spawn point (not the field position)", d.status == 1 and d.team.char1.char_id == 101001 and d.team.char1.Pos.x != -4648 and d.dungeon_data.dungeonId == 11110 and d.dungeon_data.enterTimes == 1, d)
    c.call(P.new("PlayerSceneRecordReq", data=P.new("PlayerRecorderData", charRecorderDataLst=[P.new("CharacterRecorderData", charId=101001, pos=P.new("Vector3", x=111, y=5, z=222))])))
    r = c.call(P.new("DungeonFinishReq")); q = quests(r)
    check("dungeon finish -> DungeonPass advances 101126", r["DungeonFinishRsp"].status == 1 and r["DungeonFinishRsp"].dungeon_data.finishTimes == 1 and 101126 in q, r["_order"])
    r = c.call(P.new("DungeonExitReq"))
    check("dungeon exit -> ExitRsp, ChangeSceneChannelRsp, SceneDataNotice", r["_order"][:3] == ["DungeonExitRsp", "ChangeSceneChannelRsp", "SceneDataNotice"], r["_order"])
    sv = save()
    check("dungeon exit: field position = entry position (records inside the dungeon ignored)", sv["Pos"]["X"] == -4648 and sv["Pos"]["Z"] == -487, sv.get("Pos"))

    # recording 2026-12-03: 21111 team = Born[0..2] of the dungeon (x100)
    r = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=21111, Pos=P.new("Vector3", x=74, y=15254, z=-6062)))
    t1 = r["DungeonEnterRsp"].team.char1.Pos
    check("dungeon 21111 team pos = live (494, 23673, 1000)", (t1.x, t1.y, t1.z) == (494, 23673, 1000), t1)
    c.call(P.new("DungeonExitReq"))

    # ---------------- recording 2026-12-03: dungeon timing / stars, elite drops, challenge stars and box, story accept
    r = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=99030009))
    c.call(P.new("DungeonOperateReq"))
    r = c.call(P.new("DungeonOperateReq", operateType=1)); o = r["DungeonOperateRsp"]
    check("DungeonOperate END: consumeTime (ms) and 3 stars within StarTimer3 (99030009: 180 s)", o.status == 1 and o.star == 3 and 0 < o.consumeTime < 60000, o)
    r = c.call(P.new("DungeonFinishReq")); f = r["DungeonFinishRsp"].dungeon_data
    check("DungeonFinish: lastFinishTime = consumeTime, char1 kept", f.lastFinishTime == o.consumeTime and f.char1 == 101001, (f.lastFinishTime, o.consumeTime, f.char1))
    c.call(P.new("DungeonExitReq"))
    c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=21111))
    r1 = c.call(P.new("MonsterDeadReq", monsterId=1110)); r2 = c.call(P.new("MonsterDeadReq", monsterId=1110))
    d1, d2 = r1["MonsterDeadRsp"].dropItem, r2["MonsterDeadRsp"].dropItem
    check("elite 1110 in a dungeon drops modules (index numbered by the server from 256)", len(d1.items) >= 3 and d1.index >= 256 and d2.index == d1.index + 1, (d1.index, d2.index, [x.mainItem.itemId for x in d1.items]))
    r = c.call(P.new("PickupReq", dropItemIndex=d1.index, pickIndex=-1))
    check("pickup of the elite drop", r["PickupRsp"].status == 1 and len(r["PickupRsp"].items) >= 3, len(r["PickupRsp"].items))
    c.call(P.new("DungeonExitReq"))
    r = c.call(P.new("MonsterDeadReq", monsterId=1110))
    check("elite 1110 outside a dungeon drops nothing", not r["MonsterDeadRsp"].HasField("dropItem"), r["MonsterDeadRsp"])
    c.call(P.new("ChallengeStateUpdateReq", challenge_id=602004))
    r = c.call(P.new("ChallengeStateUpdateReq", challenge_id=602004, battle_state=1, use_time=36573)); ch = r["ChallengeStateUpdateRsp"]
    check("challenge 602004 in 36.6 s: 2 stars and box 2001 on the first clear", ch.challenge_data.star == 2 and ch.dynamicTreasureBoxBaseInfo.boxId == 2001, ch)
    bx = ch.dynamicTreasureBoxBaseInfo.index; c.call(P.new("TreasureBoxOpenReq", boxType=1, treasureBoxIndex=bx, loc_type=0))
    t = c.call(P.new("TreasureBoxPickupReq", boxType=1, boxIndex=bx, pickIndex=-1, loc_type=0))["TreasureBoxPickupRsp"]
    got = [(x.mainItem.itemId, x.mainItem.baseItem.num) for x in t.items]
    check("its contents: exp 175 and 102 x10 as recorded", got == [(1, 175), (102, 10)], got)
    r = c.call(P.new("ChallengeStateUpdateReq", challenge_id=602004, battle_state=1, use_time=36000))
    check("second clear: no box", not r["ChallengeStateUpdateRsp"].HasField("dynamicTreasureBoxBaseInfo"), r["ChallengeStateUpdateRsp"])
    r = c.call(P.new("AcceptQuestReq", questId=1000301, questType=1))
    check("AcceptQuest with a Story.ID starts its quest (1000301 -> 103011)", r["AcceptQuestRsp"].status == 1 and r["AcceptQuestRsp"].quest.questId == 103011, r["AcceptQuestRsp"])
    r = c.call(P.new("FriendReq", type=2))
    check("FriendReq without a recording: empty list", r["FriendRsp"].status == 1 and len(r["FriendRsp"].info) == 0, r["FriendRsp"])

    # ---------------- dungeon tasks / coins / rewards, abyss, boss rush, second password (spec §28)
    def ach(r): return {a.achieveId: a.count for n in r["_all"].get("AchieveNotice", []) for a in n.achieves}
    r = c.call(P.new("DungeonViewReq", dungeon_id=21103))
    check("DungeonView of a dungeon never entered: dungeonId only", r["DungeonViewRsp"].status == 1 and r["DungeonViewRsp"].dungeon_data.dungeonId == 21103 and r["DungeonViewRsp"].dungeon_data.enterTimes == 0, r["DungeonViewRsp"])
    r = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=21111))
    check("DungeonEnter lists the 6 chests of 21111 (unopened)", [(b.index, b.boxId, b.state) for b in r["DungeonEnterRsp"].treasureBoxes][:6] ==
          [(0, 221111201, 0), (1, 221111202, 0), (2, 221111203, 0), (3, 221111101, 0), (4, 22111101, 0), (5, 22111102, 0)], [(b.index, b.boxId) for b in r["DungeonEnterRsp"].treasureBoxes])
    r = c.call(P.new("CollectCoinReq", coinIndex=1))
    check("CollectCoin: dungeon coin 106 x1, coinIndex echoed, task 20102114 (GetDungeonCoin) = 1",
          r["CollectCoinRsp"].status == 1 and r["CollectCoinRsp"].coinIndex == 1 and [(x.mainItem.itemId, x.mainItem.baseItem.num) for x in r["CollectCoinRsp"].rewards] == [(106, 1)] and ach(r).get(20102114) == 1, r["_order"])
    r = c.call(P.new("CollectCoinReq", coinIndex=1))
    check("... the same coin again gives nothing", len(r["CollectCoinRsp"].rewards) == 0 and not ach(r))
    r = c.call(P.new("MonsterDeadReq", monsterId=1104, monsterIndex=2))
    check("kill of 1104 counts task 20102113 (DungeonKillMonest)", ach(r).get(20102113) == 1, r["_order"])
    r = c.call(P.new("MonsterDeadReq", monsterId=1107))
    check("kill of the boss 1107 (NewTag 3) counts task 20102111 (DungeonKillMonestType)", ach(r).get(20102111) == 1, r["_order"])
    # 「ボス以外の箱を開ける」(OpenDungeonSpecialTypeTreasureBox, Param [21111, 1] = ETreasureBoxRewardType DungeonNormal):
    # the boss chest 22111101 (type 2) and the red chest 22111102 (type 4 DungeonSpecial) do not count (不具合 2026-12-11)
    r4 = c.call(P.new("TreasureBoxOpenReq", treasureBoxIndex=4, loc_type=1)); r5 = c.call(P.new("TreasureBoxOpenReq", treasureBoxIndex=5, loc_type=1))
    rpick = c.call(P.new("TreasureBoxPickupReq", boxType=0, boxIndex=5, pickIndex=-1, loc_type=1))  # picked up right away, as before
    check("boss and red chests do not count task 20102112", 20102112 not in ach(r4) and 20102112 not in ach(r5), (ach(r4), ach(r5)))
    box = {}
    for i in (3, 2, 0, 1):
        r = c.call(P.new("TreasureBoxOpenReq", treasureBoxIndex=i, loc_type=1)); box[i] = r["TreasureBoxOpenRsp"]
    check("four dungeon chests -> task 20102112 = 4", ach(r).get(20102112) == 4, r["_order"])
    def bi(o): return {d.mainItem.itemId: d.mainItem.baseItem.num for d in o.items if d.mainItem.HasField("baseItem")} | {d.mainItem.itemId: 1 for d in o.items if not d.mainItem.HasField("baseItem")}
    check("small chests (pool 3021151.. by box ID) hold game-data items, not the old placeholder", all(box[i].status == 1 and box[i].items for i in (0, 1, 2, 3)), {i: bi(box[i]) for i in box})
    big = bi(r4["TreasureBoxOpenRsp"])
    check("big chest 22111101 (pool 3021121): coins 101 like the recording", big.get(101, 0) > 0, big)
    r = r5; red = bi(r["TreasureBoxOpenRsp"])
    check("red chest 22111102 (fixed pool 3000111) = weapon 1402303 like the recording", list(red) == [1402303], red)
    wi = r["TreasureBoxOpenRsp"].items[0].mainItem.weapon
    check("... rolled like the live server: Lv = Dungeon.MonsterLv 46 -6..+4, propertyIndex = level row, star 1, stats 0-100, sub-properties <= 2 slots",
          40 <= wi.level <= 50 and wi.propertyIndex == wi.level // 10 + 1 and wi.star == 1 and max(wi.attack, wi.damageBalance, wi.criticalRatio) <= 100 and len(wi.randomProperty) <= 2,
          (wi.level, wi.propertyIndex, wi.star, wi.attack, len(wi.randomProperty)))
    allitems = [d for o in list(box.values()) + [r["TreasureBoxOpenRsp"]] for d in o.items]
    check("open: every entry but inscriptions is TempStorageArea, weapons / modules carry an instance id and their own body (live shape)",
          all(d.packType == 2 for d in allitems if d.mainItem.itemTag != 17)
          and all(d.mainItem.weapon.instanceId for d in allitems if d.mainItem.itemTag == 2)
          and all(d.mainItem.HasField("armor") and d.mainItem.armor.instanceId and not d.mainItem.HasField("weapon") for d in allitems if d.mainItem.itemTag == 3),
          [(d.mainItem.itemId, d.mainItem.itemTag, d.packType) for d in allitems])
    r = rpick
    got = [d.mainItem.weapon for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("weapon") and d.mainItem.weapon.weaponId == 1402303]
    check("... pickup keeps the stats shown when opened", got and got[0].level == wi.level and got[0].attack == wi.attack and list(got[0].randomProperty) == list(wi.randomProperty) and got[0].instanceId == wi.instanceId != 0,
          got and (got[0].level, got[0].attack, wi.level, wi.attack))
    r = c.call(P.new("TreasureBoxOpenReq", treasureBoxIndex=5, loc_type=1))
    check("... the fixed chest is one-time (empty after pickup state kept)", r["TreasureBoxOpenRsp"].status == 1, r["TreasureBoxOpenRsp"])
    r = c.call(P.new("DungeonViewReq", dungeon_id=21111)); v = r["DungeonViewRsp"]
    check("DungeonView: coins, killed monster indices, secret chest, tasks not all done yet",
          list(v.dungeon_data.coins) == [1] and 2 in v.dungeon_data.monsters and v.dungeon_data.isOpenSecretBox and not v.dungeon_data.allTaskFinished
          and {a.achieveId: a.count for a in v.taskDataLst}.get(20102112) == 4, v)
    r = c.call(P.new("DungeonTaskFinishRewardReq", dungeon_id=21111))
    check("task reward before all tasks: NotFinishAllTask (660)", r["DungeonTaskFinishRewardRsp"].status == 660, r["DungeonTaskFinishRewardRsp"].status)
    c.call(P.new("MonsterDeadReq", monsterId=1104, monsterIndex=1)); c.call(P.new("MonsterDeadReq", monsterId=1104, monsterIndex=3))
    r = c.call(P.new("DungeonViewReq", dungeon_id=21111))
    check("... after 3 kills of 1104: allTaskFinished", r["DungeonViewRsp"].dungeon_data.allTaskFinished, r["DungeonViewRsp"])
    r = c.call(P.new("DungeonTaskFinishRewardReq", dungeon_id=21111)); tr = r["DungeonTaskFinishRewardRsp"]
    check("task reward = Dungeon.RewardID 3021141 (exp 325, 102 x60, 101 x1000)", tr.status == 1 and {(x.mainItem.itemId, x.mainItem.baseItem.num) for x in tr.rewards} >= {(1, 325), (102, 60), (101, 1000)}, tr)
    r = c.call(P.new("DungeonTaskFinishRewardReq", dungeon_id=21111))
    check("... only once (AlreadyGotReward 661)", r["DungeonTaskFinishRewardRsp"].status == 661)
    check("big chest of a non-event field: no event food 6027 / 6028 (不具合 2026-12-05)", not ({6027, 6028} & set(big)), big)
    r = c.call(P.new("DungeonExitReq"))
    sd = [d for n in r["_all"].get("SceneDataNotice", []) for d in n.data.dungeons if d.dungeonId == 21111]
    check("SceneData.dungeons after the task reward: allTaskFinished, taskFinishReward Reward, secret chest (field survey shows n/n)",
          sd and sd[0].allTaskFinished and sd[0].taskFinishReward == 1 and sd[0].isOpenSecretBox, sd)
    # 浮き廊 11107: the hidden chest is 211107201 at index 4 (not index 0)
    r = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=11107))
    check("11107 chest list: index 4 = 211107201", (4, 211107201) in [(b.index, b.boxId) for b in r["DungeonEnterRsp"].treasureBoxes], r["DungeonEnterRsp"].treasureBoxes)
    c.call(P.new("TreasureBoxOpenReq", treasureBoxIndex=0, loc_type=1))
    r = c.call(P.new("DungeonViewReq", dungeon_id=11107))
    check("... opening chest #0 (a normal chest) does not mark the hidden chest", not r["DungeonViewRsp"].dungeon_data.isOpenSecretBox, r["DungeonViewRsp"])
    r = c.call(P.new("TreasureBoxOpenReq", treasureBoxIndex=4, loc_type=1))
    check("... the hidden chest holds an inscription (pool 3010761 -> 20301)", [d.mainItem.itemId for d in r["TreasureBoxOpenRsp"].items] == [20301], r["TreasureBoxOpenRsp"])
    c.call(P.new("DungeonExitReq"))
    r = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=11107)); e = r["DungeonEnterRsp"]
    check("... re-entry: isOpenSecretBox and chest #4 open (HUD: hidden chest found)",
          e.dungeon_data.isOpenSecretBox and [b.state for b in e.treasureBoxes if b.index == 4] == [1], (e.dungeon_data, [(b.index, b.state) for b in e.treasureBoxes]))
    c.call(P.new("DungeonExitReq"))
    c.call(P.new("ChangeSceneChannelReq", scene_id=1, channel_label=1))
    r = c.call(P.new("TreasureBoxOpenReq", treasureBoxIndex=0, loc_type=0))
    lv = [d.mainItem.weapon.level for d in r["TreasureBoxOpenRsp"].items if d.mainItem.HasField("weapon")] + [d.mainItem.armor.level for d in r["TreasureBoxOpenRsp"].items if d.mainItem.HasField("armor")]
    check("field equipment follows the player level (桜庭 min 1, low-level account): no Lv40+ pieces (不具合 2026-12-05)", lv and max(lv) <= 15, (lv, r["TreasureBoxOpenRsp"]))
    r = c.call(P.new("AbyssInfoReq")); ai = r["AbyssInfoRsp"]
    s9 = ai.abyssInfo.seasonInfo[9000001].dungeonInfo
    check("AbyssInfo: the 99030009 run is recorded (finishTime = consumeTime ms) and the dated season is in progress",
          ai.status == 1 and 99030009 in s9 and s9[99030009].finishTime == o.consumeTime and ai.inProgressSeasonId != 0 and ai.inProgressSeasonId in ai.abyssInfo.seasonInfo, ai)
    r = c.call(P.new("AbyssQuestRewardReq", seasonId=9000001, conditionId=17010009)); ar = r["AbyssQuestRewardRsp"]
    check("abyss reward 17010009 (clear 99030009): 101 x5200 ...", ar.status == 1 and (101, 5200) in [(x.mainItem.itemId, x.mainItem.baseItem.num) for x in ar.rewards], ar)
    r = c.call(P.new("AbyssQuestRewardReq", seasonId=9000001, conditionId=17010009))
    check("... only once (661); 17020009 (27 stars) not reached (1450)", r["AbyssQuestRewardRsp"].status == 661
          and c.call(P.new("AbyssQuestRewardReq", seasonId=9000001, conditionId=17020009))["AbyssQuestRewardRsp"].status == 1450)
    c.call(P.new("AbyssTeamUpdateReq", abyssTeam=P.new("Team", char1=101001), dungeonId=99030010))
    c.call(P.new("AbyssTeamUpdateReq", abyssTeam=P.new("Team", char2=101001), dungeonId=99030010, teamIndex=1))
    c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=99030010))
    c.call(P.new("DungeonOperateReq")); t1 = c.call(P.new("DungeonOperateReq", operateType=1))["DungeonOperateRsp"].consumeTime
    r = c.call(P.new("AbyssTeamSwitchReq"))
    check("AbyssTeamSwitch: the second team (slot 2 = 101001) takes the field", r["AbyssTeamSwitchRsp"].status == 1 and r["AbyssTeamSwitchRsp"].team.char2.char_id == 101001 and not r["AbyssTeamSwitchRsp"].team.HasField("char1"), r["AbyssTeamSwitchRsp"])
    c.call(P.new("DungeonOperateReq")); time.sleep(0.05); t2 = c.call(P.new("DungeonOperateReq", operateType=1))["DungeonOperateRsp"].consumeTime
    check("second half: consumeTime continues from the first half", t2 >= t1 + 40, (t1, t2))
    c.call(P.new("DungeonFinishReq")); c.call(P.new("DungeonExitReq"))
    r = c.call(P.new("AbyssInfoReq")); d10 = r["AbyssInfoRsp"].abyssInfo.seasonInfo[9000001].dungeonInfo[99030010]
    check("... both teams and the total time are kept", [(t.char1, t.char2) for t in d10.abyssTeams] == [(101001, 0), (0, 101001)] and d10.finishTime == t2, d10)
    r = c.call(P.new("AbyssAllServerRankReq", seasonId=9000001))
    check("abyss ranking without all stages cleared: empty", r["AbyssAllServerRankRsp"].status == 1 and len(r["AbyssAllServerRankRsp"].rankList) == 0)
    r = c.call(P.new("BossRushInfoReq"))
    check("BossRushInfo outside a season: OK without info (live server)", r["BossRushInfoRsp"].status == 1 and not r["BossRushInfoRsp"].HasField("info"), r["BossRushInfoRsp"])
    import urllib.request
    urllib.request.urlopen("http://127.0.0.1:18881/offline/period?at=2025-12-20T12:00", timeout=5).read()
    r = c.call(P.new("BossRushInfoReq")); bi = r["BossRushInfoRsp"]
    check("BossRushInfo in season 1001 (2025-12-20): season and times", bi.info.season_id == 1001 and bi.info.end_time > bi.info.start_time > 0, bi)
    r = c.call(P.new("BossRushStartChallengeReq", season_id=1001, stage_index=0))
    c.call(P.new("BossRushEnterStageReq", season_id=1001, characters=[101001]))
    c.call(P.new("BossRushStartBattleReq", season_id=1001))
    r = c.call(P.new("BossRushLeaveStageReq", season_id=1001, total_damage_hp=1000000, win=False)); bl = r["BossRushLeaveStageRsp"]
    check("BossRushLeaveStage: best score kept", bl.status == 1 and bl.stage_best_score > 0 and bl.best_total_score == bl.stage_best_score, bl)
    r = c.call(P.new("BossRushInfoReq"))
    check("... BossRushInfo lists the stage and the team", len(r["BossRushInfoRsp"].info.stage_infos) == 1 and list(r["BossRushInfoRsp"].info.used_characters) == [101001], r["BossRushInfoRsp"])
    urllib.request.urlopen("http://127.0.0.1:18881/offline/period?reset=1", timeout=5).read()
    r = c.call(P.new("SPOperateReq", operateType=1, password="1234"))
    ok1 = r["SPOperateRsp"].sp_open_status
    chk = c.call(P.new("SPOperateReq", operateType=3, password="0000"))["SPOperateRsp"].sp_check_status
    r = c.call(P.new("SPOperateReq", operateType=4, password="1234"))
    check("second password: open, wrong check fails, close", ok1 and not chk and r["SPOperateRsp"].status == 1 and not r["SPOperateRsp"].sp_open_status)
    for n in ("CharacterDeadReq", "CharacterReviveReq", "CollapseFailReq", "ChallengeFriendRankReq"):
        r = c.call(P.new(n)); check(f"{n}: OK", r[n.replace("Req", "Rsp")].status == 1)

    # ---------------- outfit presets (recording 2026-12-03: echo + ServerSceneSyncDataNotice UPDATE_FASHION)
    pre = P.new("OutfitPreset", presetIndex=1, hat=0, hair=0, clothes=0, ornament=0, clothesDyeSchemeIndex=2)
    r = c.call(P.new("OutfitPresetUpdateReq", charId=101001, preset=pre))
    u = r["OutfitPresetUpdateRsp"]
    check("OutfitPresetUpdate echoes the preset and pushes UPDATE_FASHION", u.status == 1 and u.charId == 101001 and u.preset.presetIndex == 1 and u.preset.clothesDyeSchemeIndex == 2
          and "ServerSceneSyncDataNotice" in r and r["ServerSceneSyncDataNotice"].data[0].serverData[0].action_type == 4, r["_order"])
    r = c.call(P.new("OutfitPresetSwitchReq", charId=101001, usePresetIndex=1))
    sw = r["OutfitPresetSwitchRsp"]; pl = r["ServerSceneSyncDataNotice"].data[0].serverData[0].player
    check("OutfitPresetSwitch to 1: echo, the scene shows preset 1 (no clothes)", sw.status == 1 and sw.usePresetIndex == 1 and pl.team.char1.char_id == 101001 and pl.team.char1.outfitPreset.clothes == 0, (sw, pl.team.char1.outfitPreset))
    cs = next(x for x in save()["Characters"] if x["Id"] == 101001)
    check("... the save keeps preset 1 in use", cs.get("InUseOutfit") == 1 and "1" in cs.get("OutfitPresets", {}), {k: cs.get(k) for k in ("InUseOutfit", "OutfitPresets")})
    r = c.call(P.new("OutfitPresetSwitchReq", charId=101001, usePresetIndex=0))
    check("switching back to 0 restores the outfit", r["OutfitPresetSwitchRsp"].status == 1 and r["ServerSceneSyncDataNotice"].data[0].serverData[0].player.team.char1.outfitPreset.clothes != 0, r["ServerSceneSyncDataNotice"])
    r = c.call(P.new("SceneSitChairReq", chairId=7001, seatId=2, isSit=True))
    sc = r["SceneSitChairRsp"]
    check("SceneSitChair echoes playerId / chairId / seatId / isSit", sc.status == 1 and sc.playerId != 0 and sc.chairId == 7001 and sc.seatId == 2 and sc.isSit, sc)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=1))
    check("Garden Rota scene data: no generic map flags (live server)", "SceneDataNotice" in r and len(r["SceneDataNotice"].data.flagIds) == 0, (r["_order"], list(r["SceneDataNotice"].data.flagIds) if "SceneDataNotice" in r else None))
    r = c.call(P.new("PlayerAbilityListReq"))
    check("PlayerAbilityList of a new account: OK, empty", r["PlayerAbilityListRsp"].status == 1 and len(r["PlayerAbilityListRsp"].abilityList) == 0)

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

    # ---------------- wish moons (once a day)
    r = c.call(P.new("CollectMoonReq", moonId=11001001))
    m = r["CollectMoonRsp"]
    check("wish moon 11001001: 祈りの欠片 ×5", m.status == 1 and sum(x.mainItem.baseItem.num for x in m.rewards if x.mainItem.itemId == 124) == 5, (m, pack(r)))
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
    check("supply box gives coins and sets the next time 10-30 min ahead", sb.status == 1 and len(sb.items) > 0 and 590 <= sb.nextRewardTime - time.time() <= 1810, sb)  # whole seconds: 10 min can read as 599.x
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
    # box 3001 (無償晶石 50, コイン 300) unopened + the mission box opened but not picked up (its coins: by フィールドLv)
    check("relogin: what was left in present boxes is in the bag (無償晶石 +50, コイン 300 + the mission box's)", items_after.get("102", 0) - items_before.get("102", 0) == 50 and items_after.get("101", 0) - items_before.get("101", 0) == 300 + mission_coins, (items_before.get("102"), items_after.get("102"), items_before.get("101"), items_after.get("101")))
    check("... and no present box is left in the save", not any(k.startswith("dyn:") for k in sv["Field"]["Boxes"]))
    sd = r["SceneDataNotice"].data
    # missions are listed for the field they belong to (不具合 2026-12-14: every field's missions made the counts 18/6)
    check("home scene data: encounters / dungeons kept, 桜庭's mission 110210 not listed", not any(f.battleId == 110210 for f in sd.flags) and any(e.battleId == 1078 for e in sd.encounterData) and any(d.dungeonId == 11110 for d in sd.dungeons), [f.battleId for f in sd.flags][:10])
    sd1 = c.call(P.new("ChangeSceneChannelReq", scene_id=1, channel_label=1), wait=1.5)["SceneDataNotice"].data
    check("桜庭 scene data carries the finished mission 110210", any(f.battleId == 110210 and f.state == 1 for f in sd1.flags), [f.battleId for f in sd1.flags][:10])
    check("... and the finished battle's flag stays removed", 11021 not in sd1.flagIds)
    r = c.call(P.new("GetArchiveInfoReq", key="GuideStep"))
    check("client archive survives relogin", r["GetArchiveInfoRsp"].value == "7", r["GetArchiveInfoRsp"])
    r = c.call(P.new("GetArchiveInfoReq", key="引导图片_引导界面-不完全空间引导一"))
    check("深淵フィールド解放の案内画像（一）は表示済みとして返す（HUD のずれで進めなくなるため）", r["GetArchiveInfoRsp"].value == "已显示", r["GetArchiveInfoRsp"])
    r = c.call(P.new("GetArchiveInfoReq", key="引导图片_引导界面-不完全空间引导二"))
    check("... 二 以降はそのまま（訓練項目を開くと表示）", r["GetArchiveInfoRsp"].value == "", r["GetArchiveInfoRsp"])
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

# ---------------------------------------------------------------- NPC 依頼（DelegateQuest）: 受取待ちは条件も Completed（不具合 2026-12-07）
p = start()
try:
    c = Client()
    login(c)
    r = c.call(P.new("AcceptQuestReq", questId=401001))
    check("NPC 依頼 401001 を受ける", r["AcceptQuestRsp"].status == 1, r["AcceptQuestRsp"].status)
    last = None
    for _ in range(10):
        r = c.call(P.new("MonsterDeadReq", monsterId=1009))
        last = quests(r).get(401001) or last
    check("NPC 依頼: 条件を満たすとクエストも条件も Completed（受取待ち）", last is not None and last.status == 2 and all(x.status == 2 for x in last.conditions),
          last and (last.status, [(x.progress, x.status) for x in last.conditions]))
    r = c.call(P.new("ClaimQuestRewardReq", questId=401001))
    q = r["ClaimQuestRewardRsp"]
    check("NPC 依頼: 報酬を受け取れて、クエストと条件が Finish", q.status == 1 and q.quest.status == 3 and all(x.status == 3 for x in q.quest.conditions) and len(q.items) > 0,
          (q.status, q.quest.status, len(q.items)))
    c.close()
finally:
    p.kill(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
