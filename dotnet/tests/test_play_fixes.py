"""不具合 2026-12-14: fields, training, dye, items, the ability tree. Runs against dist/OverFieldOffline.exe.

  * DLC collectibles (10851xxx / 10852xxx) belong to Scene 1001 / 1002 and stay collected after re-entry
  * 桜庭・夜 landmarks (3001..) are saved under scene 3 (AreaData 6 repeats them); old saves under 6 are moved back
  * training: quick clear (DungeonSweepReq) gives the chest contents; GenericGameAReq 2 [dungeon, N] multiplies a run
  * dye: GenericGameAReq 5 buys the next colour plan (102 ×100), a slot listed locked opens free
  * ability tree page 2: one open neighbour is enough (14 next to 11)
  * 女装の魂 (481): a GLOBAL buff 481 for one day; the login lists it
  * encounter won: TeamCharExpUpdateNotice, the team's exp goes up
  * DLC chests 15102.. use the pool of 15101 (no coin-only placeholder)
  * 究極チャレンジ: quest 900101 at player level 25 opens the entrance 15401 in 桜庭・昼; the clear closes it
  * scenic spot markers stay after the visit; scene data lists the missions of the field entered only
  * 不具合 2026-12-15: 生活図鑑 counts (GetOneTypeLifePictorialBookCountReq); character MASTER bought with ShopBuyReq
    is answered with GetCharacterAchievementUnlockPaymentRsp and kept in the login's character data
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

home = tempfile.mkdtemp(prefix="ofplay_")
env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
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
def scene(c, sid):
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=sid, channel_label=1), wait=1.5)
    n = r.get("SceneDataNotice")
    return n.data if n is not None and n.HasField("data") else None
def gen(c, mid, *vals):
    return c.call(P.new("GenericGameAReq", generic_msg_id=mid, params=[P.new("CommonParam", int_value=v) for v in vals]))

run("status")
p = start()
try:
    c = Client(); login(c); c.close()
finally:
    p.terminate(); p.wait()

sv = save()
OUTFIT = 4200992
sv["Level"] = 24; sv["Exp"] = 0
sv["Items"].update({"102": 300, "10": 200, "481": 2, "302": 2, "100000008": 1})
if OUTFIT not in sv["Outfits"]: sv["Outfits"].append(OUTFIT)
sv["Quests"] += [{"Id": q, "Status": 3, "Conds": []} for q in (101097, 200001, 200011)]  # DLC fields open
f = sv["Field"]
f["Dungeons"]["120301"] = {"Finish": 1}  # 斬撃特訓Ⅰ cleared
f.setdefault("Areas", {})["3002"] = {"SceneId": 6, "Level": 2, "State": 1, "Rewarded": True}  # <= 0.5.2: night landmark under scene 6
f.setdefault("RemovedFlags", [])
ext = sv.setdefault("Ext", {})
ext.setdefault("Badge", {})["2"] = {"Boxes": [11], "Rewarded": False}
ext.setdefault("DyeSlots", {})[str(OUTFIT)] = 1
TEAM = [ch["Id"] for ch in sv["Characters"][:3]]
sv["Team"] = TEAM
write(sv)

p = start()
try:
    c = Client(); md = login(c)
    m = md["PlayerMainDataRsp"]
    check("night landmark saved under scene 6 is moved back to scene 3 (level / reward kept)",
          save()["Field"]["Areas"]["3002"] == {**save()["Field"]["Areas"]["3002"], "SceneId": 3, "Level": 2, "Rewarded": True}, save()["Field"]["Areas"]["3002"])

    # ---- DLC collectibles
    d = scene(c, 1002)
    check("火鍋 (1002) entered", d is not None and d.sceneId == 1002, d and d.sceneId)
    r = c.call(P.new("CollectingReq", itemId=10852001)).get("CollectingRsp")
    check("crystal 10852001 picked up in 火鍋", r and r.status == 1, r and r.status)
    scene(c, 1)
    d = scene(c, 1002)
    ids = {i for col in (d.collections if d else []) for i in col.itemMap}
    check("re-entering 火鍋: 10852001 is listed collected (<= 0.5.2: scene 52, never listed)", 10852001 in ids, sorted(ids)[:5])
    again = c.call(P.new("CollectingReq", itemId=10852001)).get("CollectingRsp")
    check("collecting it again gives nothing more", again and again.status == 1 and save()["Items"].get("103", 0) == 1, save()["Items"].get("103"))
    d = scene(c, 1001)
    c.call(P.new("CollectingReq", itemId=10851001))
    scene(c, 1)
    ids1 = {i for col in (scene(c, 1001) or P.new("SceneData")).collections for i in col.itemMap}
    check("スノードーム (1001): 10851001 listed after re-entry, the 火鍋 one is not", 10851001 in ids1 and 10852001 not in ids1, sorted(ids1)[:5])

    # ---- DLC chests: 15102.. take the pool of 15101 (not the 10-coin placeholder)
    boxes = json.load(open(os.path.join(HERE, "..", "OverFieldOffline", "Resources", "scene_boxes.json")))["1001"]
    shared = [i for i, b in boxes if 15102 <= b <= 15109][:12]
    got = []
    for i in shared:
        o = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=i, loc_type=0)).get("TreasureBoxOpenRsp")
        if o and o.status == 1: got.append(sorted((x.mainItem.itemId, x.mainItem.baseItem.num) for x in o.items))
    coins_only = sum(1 for g in got if g == [(101, 10)])
    check("DLC chests 15102..: contents from the pool of 15101 (no coin-10 placeholder)", got and coins_only == 0, (len(got), coins_only, got[:3]))

    # ---- 桜庭・夜 landmark
    scene(c, 3)
    a = c.call(P.new("AreaUnlockReq", areaId=3001)).get("AreaUnlockRsp")
    check("桜庭・夜: landmark 3001 unlocked", a and a.status == 1, a and a.status)
    check("…saved under scene 3 (<= 0.5.2: 6)", save()["Field"]["Areas"]["3001"]["SceneId"] == 3, save()["Field"]["Areas"]["3001"])
    scene(c, 1); d = scene(c, 3)
    check("re-entering 桜庭・夜 lists 3001 and 3002", d and {3001, 3002} <= {x.areaId for x in d.areas}, d and [x.areaId for x in d.areas])

    # ---- encounter exp
    before = {ch["Id"]: (ch["Level"], ch["Exp"]) for ch in save()["Characters"] if ch["Id"] in TEAM}
    scene(c, 1)
    c.call(P.new("BattleEncounterStateUpdateReq", encounter_id=1078, battleState=0))
    r = c.call(P.new("BattleEncounterStateUpdateReq", encounter_id=1078, battleState=1))
    n = r.get("TeamCharExpUpdateNotice")
    after = {ch["Id"]: (ch["Level"], ch["Exp"]) for ch in save()["Characters"] if ch["Id"] in TEAM}
    check("encounter won: TeamCharExpUpdateNotice for the team", n and sorted(x.characterId for x in n.charLevels) == sorted(TEAM), n and [x.characterId for x in n.charLevels])
    check("…their exp goes up", all(after[k] > before[k] for k in TEAM), (before, after))
    r2 = c.call(P.new("BattleEncounterStateUpdateReq", encounter_id=1078, battleState=1))
    check("…the same Finish again gives nothing", "TeamCharExpUpdateNotice" not in r2, r2["_order"])

    # ---- 究極チャレンジ entrance at Lv25
    d = scene(c, 1)
    check("Lv24: no 究極チャレンジ entrance (15401)", d and 15401 not in d.flagIds, d and 15401 in d.flagIds)
    check("Lv24: no ワールドレベル解放 yet", 100000032 not in save()["UnlockFunctions"], sorted(save()["UnlockFunctions"]))
    c.close()
finally:
    p.terminate(); p.wait()

sv = save(); sv["Level"] = 25; write(sv)
p = start()
try:
    c = Client(); r = login(c)
    md = r.get("PlayerMainDataRsp")
    check("Lv25: ワールドレベル解放 (100000032) opened, in the login's functions and the bag (<= 0.5.2.1: never given, the screen stayed shut)",
          md is not None and 100000032 in md.unlockFunctions and save()["Items"].get("100000032") == 1, md and sorted(f for f in md.unlockFunctions if f >= 100000030))
    check("past the tutorial: デイリークエスト (needed for 祈願奇跡), ゲームセンター, フォトウォール, 広場コーデ保存, 連合演算 opened at login (<= 0.5.2.1: never given)",
          md is not None and all(f in md.unlockFunctions and save()["Items"].get(str(f)) == 1 for f in (100000043, 100000044, 100000046, 100000047, 100000048)), md and sorted(f for f in md.unlockFunctions if f >= 100000040))
    d = scene(c, 1)
    check("Lv25: entrance 15401 in 桜庭・昼 (→ 950001)", d and 15401 in d.flagIds, d and len(d.flagIds))
    qs = {q["Id"]: q["Status"] for q in save()["Quests"]}
    check("…through the quest 900101 (in progress), as the live server; 900102 (Lv30) not yet", qs.get(900101) == 1 and 900102 not in qs, (qs.get(900101), qs.get(900102)))
    e = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=950001)).get("DungeonEnterRsp")
    f = c.call(P.new("DungeonFinishReq"))
    rm = f.get("FlagUnLockRemoveNotice")
    qs = {q["Id"]: q["Status"] for q in save()["Quests"]}
    check("950001 cleared: quest 900101 done and the entrance removed (FlagUnLockRemoveNotice 15401; first fix kept it)",
          e and e.status == 1 and qs.get(900101) == 3 and rm is not None and 15401 in rm.flagIds, (e and e.status, qs.get(900101), f["_order"]))
    c.call(P.new("DungeonExitReq"))
    d = scene(c, 1)
    check("…and it stays away on re-entering 桜庭・昼", d and 15401 not in d.flagIds, d and 15401 in d.flagIds)

    # ---- scenic marker stays; missions of the field entered only
    rm0 = list(save()["Field"].get("RemovedFlags", []))
    fl = c.call(P.new("FlagBattleStateUpdateReq", battle_id=1001, battle_state=0, mission_type=1)).get("FlagBattleStateUpdateRsp")
    check("scenic spot 1001 done", fl and fl.status == 1 and fl.battle_data.state == 1, fl and fl.status)
    d = scene(c, 1)
    sc_flags = [x for x in d.flags if x.battleId == 1001] if d else []
    check("…its mission is listed in 桜庭・昼", len(sc_flags) == 1, len(sc_flags))
    rm = save()["Field"].get("RemovedFlags", [])
    check("…and its marker is not removed (<= 0.5.2 removed it)", sorted(rm) == sorted(rm0), (rm0, rm))
    d2 = scene(c, 1002)
    check("火鍋 scene data does not list 桜庭's scenic mission (<= 0.5.2: all fields, 18/6)", d2 and not any(x.battleId == 1001 for x in d2.flags), d2 and [x.battleId for x in d2.flags][:10])

    # ---- training: quick clear and multiplier
    scene(c, 1)
    s0 = save(); v0 = s0["Items"].get("10", 0)
    sw = c.call(P.new("DungeonSweepReq", dungeon_id=120301)).get("DungeonSweepRsp")
    s1 = save()
    check("quick clear 斬撃特訓Ⅰ: rewards (<= 0.5.2: none)", sw and sw.status == 1 and len(sw.rewards) > 0, sw and (sw.status, len(sw.rewards)))
    check("…stamina -20", s1["Items"].get("10", 0) == v0 - 20, (v0, s1["Items"].get("10")))
    g2 = gen(c, 2, 120301, 3).get("GenericGameARsp")
    check("multiplier ×3 (GenericGameAReq 2) accepted", g2 and g2.status == 1, g2 and g2.status)
    sw3 = c.call(P.new("DungeonSweepReq", dungeon_id=120301)).get("DungeonSweepRsp")
    s3 = save()
    one = {x.mainItem.itemId: x.mainItem.baseItem.num for x in sw.rewards}
    three = {}
    for x in sw3.rewards: three[x.mainItem.itemId] = three.get(x.mainItem.itemId, 0) + x.mainItem.baseItem.num
    check("…quick clear ×3: stamina -60", s3["Items"].get("10", 0) == s1["Items"].get("10", 0) - 60, (s1["Items"].get("10"), s3["Items"].get("10")))
    check("…exp ×3 (listed count 200 each)", three.get(1, 0) == 3 * one.get(1, 0) and one.get(1, 0) > 0, (one.get(1), three.get(1)))
    sw1 = c.call(P.new("DungeonSweepReq", dungeon_id=120301)).get("DungeonSweepRsp")
    check("…the multiplier is used once", sw1 and sw1.status == 1 and save()["Items"].get("10", 0) == s3["Items"].get("10", 0) - 20, save()["Items"].get("10"))

    # ---- dye: GenericGameAReq 5 = buy the next plan
    def schemes(r):
        return {s.schemeIndex: s.isUnLock for n in r.get("_all", {}).get("PackNotice", []) for it in n.items
                if it.mainItem.HasField("outfit") and it.mainItem.outfit.outfitId == OUTFIT for s in it.mainItem.outfit.dyeSchemes}
    c102 = save()["Items"].get("102", 0)
    b5 = gen(c, 5, OUTFIT); b5r = b5.get("GenericGameARsp")
    check("dye: GenericGameAReq 5 with every slot open buys plan 1 (102 -100; <= 0.5.2: 「重複解除」 error)",
          b5r and b5r.status == 1 and save()["Items"].get("102", 0) == c102 - 100 and schemes(b5) == {0: True, 1: True}, (b5r and b5r.status, save()["Items"].get("102"), schemes(b5)))
    sv2 = save()
    check("…kept in the save", 1 in sv2["Ext"]["DyeSlotOpen"].get(str(OUTFIT), []) and sv2["Ext"]["DyeSlots"].get(str(OUTFIT)) == 2, sv2["Ext"].get("DyeSlotOpen"))

    # ---- 女装の魂
    u = c.call(P.new("ItemUseReq", itemId=481, num=1))
    ur = u.get("ItemUseRsp"); bn = u.get("PlayerBuffNotice")
    gl = [b for pb in (bn.player_buffs if bn else []) for b in pb.buffLst if pb.systemType == 1]
    now = time.time()
    check("女装の魂（1日間）: GLOBAL buff 481 for a day", ur and ur.status == 1 and gl and gl[0].buffId == 481 and abs(gl[0].endTime - (now + 86400)) < 120,
          (ur and ur.status, [(b.buffId, b.endTime - now) for b in gl]))
    u2 = c.call(P.new("ItemUseReq", itemId=481, num=1)).get("PlayerBuffNotice")
    gl2 = [b for pb in (u2.player_buffs if u2 else []) for b in pb.buffLst if pb.systemType == 1]
    check("…used again: runs one more day", gl2 and abs(gl2[0].endTime - (now + 2 * 86400)) < 120, [(b.buffId, b.endTime - now) for b in gl2])

    # ---- ability tree page 2: 14 next to the open 11
    bx = c.call(P.new("AbilityBadgePageBoxActiveReq", page=2, boxId=14)).get("AbilityBadgePageBoxActiveRsp")
    check("tree page 2: box 14 opens with 11 open (<= 0.5.2: BAD_REQ, 15 / 18 wanted too)", bx and bx.status == 1, bx and bx.status)
    bx2 = c.call(P.new("AbilityBadgePageBoxActiveReq", page=2, boxId=19)).get("AbilityBadgePageBoxActiveRsp")
    check("…19 (neighbours 15 / 18, both closed) still refused", bx2 and bx2.status != 1, bx2 and bx2.status)
    c.close()
finally:
    p.terminate(); p.wait()

p = start()
try:
    c = Client(); md = login(c).get("PlayerMainDataRsp")
    gl = [b.buffId for pb in (md.player_buffs if md else []) if pb.systemType == 1 for b in pb.buffLst]
    check("login (main data) lists the running GLOBAL buff 481", 481 in gl, gl)
    c.close()
finally:
    p.terminate(); p.wait()

# ======================================================= 不具合 2026-12-14 (2): caps, shop extras, disassembly, save, import
DEC = 260628075
run("pass", str(DEC), "70")
sv = save()
c1 = next(ch for ch in sv["Characters"] if ch["Id"] == 101001)
c1.update({"Level": 20, "MaxLevel": 20, "Exp": 0}); c1["Spells"] = []; c1["SkillLevels"] = {}
sv["Items"].update({"190": 1, "102": 100, "119": 180000})
spare = max([w["Instance"] for w in sv["Weapons"]] + [0]) + 1
sv["Weapons"].append({"Instance": spare, "WeaponId": 1010001, "Level": 1})
write(sv)
p = start()
try:
    c = Client(); login(c)
    b = c.call(P.new("ActivityBattlePassBuyExpReq", activityBattlePassId=DEC)).get("ActivityBattlePassBuyExpRsp")
    check("pass at the top level: exp purchase refused, 晶石 kept (<= 0.5.2: 100 -> 50)", b and b.status != 1 and save()["Items"].get("102") == 100, (b and b.status, save()["Items"].get("102")))
    lv = c.call(P.new("CharacterLevelUpReq", charId=101001, nums=[1])).get("CharacterLevelUpRsp")
    check("character at Lv20/20: level-up refused, drink kept (<= 0.5.2: used up)", lv and lv.status != 1 and save()["Items"].get("190") == 1, (lv and lv.status, save()["Items"].get("190")))
    sk = c.call(P.new("CharacterSkillLevelUpReq", char_id=101001, skill_id=1010700)).get("CharacterSkillLevelUpRsp")
    c1 = next(ch for ch in save()["Characters"] if ch["Id"] == 101001)
    check("skill raise without materials: refused and the skill list unchanged", sk and sk.status != 1 and c1["Spells"] == [], (sk and sk.status, c1["Spells"]))
    e = c.call(P.new("EquipDisassembleReq")).get("EquipDisassembleRsp")
    check("disassemble with nothing chosen: refused", e and e.status != 1, e and e.status)
    e = c.call(P.new("EquipDisassembleReq", weaponIds=[spare, spare])).get("EquipDisassembleRsp")
    check("disassemble the same weapon twice: refused, the weapon kept", e and e.status != 1 and any(w["Instance"] == spare for w in save()["Weapons"]), e and e.status)
    sb = c.call(P.new("ShopBuyReq", shopId=1000, gridId=21, buyTimes=1)).get("ShopBuyRsp")
    it = save()["Items"]
    check("ROTAポイントショップ 蒼澄の月: the badge 5176 comes with it (<= 0.5.2: missing)", sb and sb.status == 1 and it.get("5176", 0) == 1 and it.get("119", 0) == 0,
          (sb and sb.status, it.get("5043902"), it.get("5176"), it.get("119")))
    c.close()
finally:
    p.terminate(); p.wait()

# a purchase made with <= 0.5.2 (goods owned, badge missing): the badge is given once at login
sv = save(); sv["Items"].pop("5176", None); sv["Ext"].pop("ShopAddItemsFixed", None); write(sv)
p = start()
try:
    c = Client(); login(c); c.close()
finally:
    p.terminate(); p.wait()
check("bought with <= 0.5.2: the missing badge is given at login", save()["Items"].get("5176") == 1 and save()["Ext"].get("ShopAddItemsFixed") is True, save()["Items"].get("5176"))
sv = save(); sv["Items"].pop("5176", None); write(sv)
p = start()
try:
    c = Client(); login(c); c.close()
finally:
    p.terminate(); p.wait()
check("... only once", "5176" not in save()["Items"], save()["Items"].get("5176"))

# ---- サブクエスト 301011 (FinishMission 110030): no reward before the mission is done
# (不具合 2026-12-15: its first-time chip 20001 is already owned at Lv1, so the claim raises it to Lv2)
sv = save(); sv["Inscriptions"] = [i for i in sv.get("Inscriptions", []) if i["Id"] != 20001] + [{"Id": 20001, "Level": 1, "Weapon": 0}]; write(sv)
p = start()
try:
    c = Client(); login(c); scene(c, 1)
    a = c.call(P.new("AcceptQuestReq", questId=301011)).get("AcceptQuestRsp")
    co0 = save()["Items"].get("101", 0)
    cl = c.call(P.new("ClaimQuestRewardReq", questId=301011)).get("ClaimQuestRewardRsp")
    check("side quest claimed right after accepting: refused, no coins (<= 0.5.2: paid)", a and a.status == 1 and cl and cl.status != 1 and save()["Items"].get("101", 0) == co0, (a and a.status, cl and cl.status))
    c.call(P.new("FlagBattleStateUpdateReq", battle_id=110030, battle_state=0, mission_type=0))
    c.call(P.new("FlagBattleStateUpdateReq", battle_id=110030, battle_state=1, mission_type=0))
    co1 = save()["Items"].get("101", 0)
    cl = c.call(P.new("ClaimQuestRewardReq", questId=301011)).get("ClaimQuestRewardRsp")
    check("... after its mission: claimed, コイン +500", cl and cl.status == 1 and save()["Items"].get("101", 0) - co1 == 500, (cl and cl.status, save()["Items"].get("101", 0) - co1))
    lv = {i["Id"]: i["Level"] for i in save().get("Inscriptions", [])}.get(20001)
    sent = [it.mainItem.inscription.level for it in (cl.items if cl else []) if it.mainItem.itemId == 20001]
    check("... duplicate chip 20001: Lv1 -> Lv2, sent with the new level (<= 0.5.2: stayed Lv1)", lv == 2 and sent == [2], (lv, sent))
    cl = c.call(P.new("ClaimQuestRewardReq", questId=301011)).get("ClaimQuestRewardRsp")
    check("... claimed again: nothing more", save()["Items"].get("101", 0) - co1 == 500, save()["Items"].get("101", 0) - co1)
    c.close()
finally:
    p.terminate(); p.wait()

# ---- サブクエスト offered on entering a field once 日常イベント (100000031) is open
p = start()
try:
    c = Client(); login(c)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=3, channel_label=1), wait=1.5)
    check("side quests locked: entering 桜庭・夜 offers none", not any(q.questId // 1000 == 303 for n in r["_all"].get("QuestNotice", []) for q in n.quests), r["_order"])
    c.close()
finally:
    p.terminate(); p.wait()
sv = save(); sv["UnlockFunctions"].append(100000031); write(sv)
p = start()
try:
    c = Client(); login(c); scene(c, 1)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=3, channel_label=1), wait=1.5)
    offered = sorted(q.questId for n in r["_all"].get("QuestNotice", []) for q in n.quests if q.questId // 1000 == 303)
    fl = [f for n in r["_all"].get("FlagUnlockAddNotice", []) for f in n.flagIds]
    order = r["_order"]
    check("entering 桜庭・夜: two side quests offered (303011, 303021), in progress", offered == [303011, 303021], offered)
    check("... with their map flags (31001 ..) before the answer, as live", 31001 in fl and order.index("FlagUnlockAddNotice") < order.index("QuestNotice") < order.index("ChangeSceneChannelRsp"), (fl, order))
    sd = r["SceneDataNotice"].data
    check("... flag 31001 is on the map", 31001 in sd.flagIds, 31001 in sd.flagIds)
    scene(c, 1)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=3, channel_label=1), wait=1.5)
    check("re-entering: nothing new while two run", not any(q.questId // 1000 == 303 for n in r["_all"].get("QuestNotice", []) for q in n.quests), r["_order"])
    c.close()
finally:
    p.terminate(); p.wait()
sv = save()
check("the offered quests are kept in the save", {303011, 303021} <= {q["Id"] for q in sv["Quests"]})
for q in sv["Quests"]:
    if q["Id"] == 303011: q["Status"] = 3
write(sv)
p = start()
try:
    c = Client(); login(c); scene(c, 1)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=3, channel_label=1), wait=1.5)
    offered = sorted(q.questId for n in r["_all"].get("QuestNotice", []) for q in n.quests if q.questId // 1000 == 303)
    check("after 303011 is done: the next row not played yet (303031) is offered", offered == [303031], offered)
    c.close()
finally:
    p.terminate(); p.wait()

# ---- finished side quests come again; the first reward (チップ) only the first time
sv = save()
for q in sv["Quests"]:
    if 301000 < q["Id"] < 302000: q["Status"] = 3
have = {q["Id"] for q in sv["Quests"]}
for row in range(1, 6):
    for k in range(1, 5):
        qid = 301000 + row * 10 + k
        if qid not in have: sv["Quests"].append({"Id": qid, "Status": 3, "Conds": []})
write(sv)
p = start()
try:
    c = Client(); login(c); scene(c, 3)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=1, channel_label=1), wait=1.5)
    offered = sorted(q.questId for n in r["_all"].get("QuestNotice", []) for q in n.quests if q.questId // 1000 == 301)
    check("all of 桜庭・昼 done: finished quests are offered again (301011, 301021)", offered == [301011, 301021], offered)
    sd = r["SceneDataNotice"].data
    check("... the mission flag of 301011 is back on the map (11003)", 11003 in sd.flagIds, 11003 in sd.flagIds)
    cl = c.call(P.new("ClaimQuestRewardReq", questId=301011)).get("ClaimQuestRewardRsp")
    check("... not claimable before its mission", cl and cl.status != 1, cl and cl.status)
    c.call(P.new("FlagBattleStateUpdateReq", battle_id=110030, battle_state=0, mission_type=0))
    c.call(P.new("FlagBattleStateUpdateReq", battle_id=110030, battle_state=1, mission_type=0))
    co1 = save()["Items"].get("101", 0); ins0 = json.dumps(save().get("Inscriptions", []))
    cl = c.call(P.new("ClaimQuestRewardReq", questId=301011)).get("ClaimQuestRewardRsp")
    got = sorted(x.mainItem.itemId for x in cl.items) if cl else []
    check("second clear: コイン +500 (normal reward)", cl and cl.status == 1 and save()["Items"].get("101", 0) - co1 == 500, (cl and cl.status, save()["Items"].get("101", 0) - co1))
    check("... and no first-time チップ (20001)", 20001 not in got and json.dumps(save().get("Inscriptions", [])) == ins0, got)
    c.close()
finally:
    p.terminate(); p.wait()

# ======================================================= 不具合 2026-12-15: 生活図鑑 counts, character MASTER
sv = save()
sv["Items"].update({"5011009": 60, "5011013": 20, "11": 600, "108": 600, "0": 1})
write(sv)
p = start()
try:
    c = Client(); login(c)
    check("login: a stray item 0 (<= 0.5.2 MASTER purchase) is removed from the bag", "0" not in save()["Items"], save()["Items"].get("0"))
    made = 0
    for _ in range(14):
        k = c.call(P.new("CookingFoodReq", food_id=5012006)).get("CookingFoodRsp")
        if k and k.status == 1 and k.lifeCommonResult.isSuccess: made += 1
        if made >= 6: break
    pb = c.call(P.new("GetOneTypeLifePictorialBookCountReq", life_type=1)).get("GetOneTypeLifePictorialBookCountRsp")
    cnt = {x.id: x.count for x in (pb.lifeAchieveCountLst if pb else [])}
    check("生活図鑑 (料理): お酢 5012006 lists the times made (<= 0.5.2: no answer, 0回)", pb and pb.status == 1 and made >= 5 and cnt.get(5012006) == made, (pb and pb.status, made, cnt))
    check("... entries never made are not listed", 5013001 not in cnt, sorted(cnt))
    pb2 = c.call(P.new("GetOneTypeLifePictorialBookCountReq", life_type=2)).get("GetOneTypeLifePictorialBookCountRsp")
    check("... 釣り has its own list (no cooking entries)", pb2 and pb2.status == 1 and 5012006 not in {x.id for x in pb2.lifeAchieveCountLst}, pb2 and pb2.status)
    co = save()["Items"].get("102", 0)
    rw = c.call(P.new("GetLifeAchievementRewardReq", achieve_id=150120061, life_type=1)).get("GetLifeAchievementRewardRsp")
    check("... 「お酢を5回加工」 reward taken", rw and rw.status == 1 and 150120061 in rw.rewarded_achieve_ids, (rw and rw.status, save()["Items"].get("102", 0) - co))
    rw = c.call(P.new("GetLifeAchievementRewardReq", achieve_id=150120062, life_type=1)).get("GetLifeAchievementRewardRsp")
    check("... 「10回加工」 not yet", rw and rw.status != 1, rw and rw.status)

    CH = 101001
    r = c.call(P.new("ShopBuyReq", shopId=1000000 + CH, gridId=1, buyTimes=1))
    sb = r.get("ShopBuyRsp"); un = r.get("GetCharacterAchievementUnlockPaymentRsp")
    check("キャラ実績 MASTER bought (ShopBuyReq): GetCharacterAchievementUnlockPaymentRsp follows (<= 0.5.2: none, stayed locked)",
          sb and sb.status == 1 and un and un.status == 1 and un.isUnlock and un.characterId == CH, r["_order"])
    check("... 有償晶石 600 -> 100, no item 0 in the bag or the result",
          save()["Items"].get("108") == 100 and "0" not in save()["Items"] and all(d.mainItem.itemId != 0 for d in sb.items), (save()["Items"].get("108"), [d.mainItem.itemId for d in sb.items]))
    c.close()
finally:
    p.terminate(); p.wait()
p = start()
try:
    c = Client(); r = login(c)
    md = r.get("PlayerMainDataRsp") if isinstance(r, dict) else None
    if md is None: md = c.call(P.new("PlayerMainDataReq")).get("PlayerMainDataRsp")
    ch = next((x for x in md.characters if x.characterId == CH), None) if md else None
    other = next((x for x in md.characters if x.characterId != CH), None) if md else None
    check("re-login: the character data says MASTER unlocked (Character.isUnlockPayment; <= 0.5.2: false)", ch is not None and ch.isUnlockPayment, ch and ch.isUnlockPayment)
    check("... not for the other characters", other is None or not other.isUnlockPayment, other and other.isUnlockPayment)
    c.close()
finally:
    p.terminate(); p.wait()
# ---- 不具合 2026-12-17: a MASTER paid before the fix (the shop counted it, the row stayed locked) is opened at login,
# not refused with 「ショップ購入数が最大値に達しました」
sv = save(); ca = sv["Ext"]["CharAch"]; k = next(k for k in ca if int(k) == CH); ca[k]["Payment"] = False; write(sv)
p = start()
try:
    c = Client(); r = login(c)
    md = r.get("PlayerMainDataRsp") if isinstance(r, dict) else None
    if md is None: md = c.call(P.new("PlayerMainDataReq")).get("PlayerMainDataRsp")
    ch = next((x for x in md.characters if x.characterId == CH), None) if md else None
    check("MASTER bought with <= 0.5.2 (counted, still locked): opened at login without paying again", ch is not None and ch.isUnlockPayment and save()["Items"].get("108") == 100, (ch and ch.isUnlockPayment, save()["Items"].get("108")))
    c.close()
finally:
    p.terminate(); p.wait()

# ---- chips received again with <= 0.5.2 (stayed Lv1): the level is made up at login from finished quests and opened chests
sv = save()
SIDE = [301011, 301012, 301013, 301014, 301021]
sv["Quests"] = [q for q in sv["Quests"] if not 301000 < q["Id"] < 302000] + [{"Id": i, "Status": 1 if i in (301013, 301014) else 3, "Conds": []} for i in SIDE]
sv["Ext"]["SideFirstClaimed"] = [i for i in sv["Ext"].get("SideFirstClaimed", []) if i not in SIDE] + [301013]   # finished once, offered again
sv["Field"]["Boxes"]["d:21103:90"] = {"BoxId": 211103201, "Opened": True, "Rewards": []}
sv["Field"]["Boxes"]["d:21111:90"] = {"BoxId": 211111201, "Opened": True, "Rewards": [{"Id": 20001, "Num": 1}]}
sv["Inscriptions"] = [{"Id": 20001, "Level": 1, "Weapon": 0}, {"Id": 20301, "Level": 7, "Weapon": 0}]   # 20301: no source finished
write(sv)
levels = lambda: {i["Id"]: i["Level"] for i in save()["Inscriptions"]}
for n in ("login", "second login"):
    p = start()
    try:
        c = Client(); r = login(c); lv = levels()
        sent = {it.mainItem.itemId: it.mainItem.inscription.level for k in r.get("_all", {}).get("PackNotice", []) for it in k.items if it.mainItem.HasField("inscription")}
        c.close()
    finally:
        p.terminate(); p.wait()
    check(f"{n}: chip 20001 of 3 side quests and 2 chests (one not picked up: given at login): Lv5; the unfinished 301014 does not count", lv.get(20001) == 5 and sent.get(20001) == 5, (lv.get(20001), sent.get(20001)))
    check("... a higher level stays (20301 Lv7), a chip missing from the bag is given (20101 Lv1)", lv.get(20301) == 7 and lv.get(20101) == 1, lv)

# ======================================================= 不具合 2026-12-14 (fixed 2026-12-16): claims, failed saves, errors
# ---- every kind of quest pays only once its conditions are met (依頼 401001, アルバイト 500107, 祈願クエスト 522001)
sv = save()
sv["Quests"] = [q for q in sv["Quests"] if q["Id"] not in (401001, 500107, 522001)]
sv["Items"]["10"] = 200
write(sv)
p = start()
try:
    c = Client(); login(c)
    def claim(q): return c.call(P.new("ClaimQuestRewardReq", questId=q)).get("ClaimQuestRewardRsp")
    quests = lambda: {q["Id"]: q["Status"] for q in save()["Quests"]}
    i0 = save()["Items"]
    for q in (401001, 500107):
        r = claim(q) if q not in quests() else None
        check(f"claim of {q}, never taken: Quest_Not_Finish, not added (<= 0.5.2: added and paid)", r is None or (r.status == 1450 and q not in quests()), r and r.status)
    c.call(P.new("AcceptQuestReq", questId=401001))
    r = claim(401001)
    check("依頼 401001 claimed right after accepting: refused, still in progress, nothing given (<= 0.5.2: paid)",
          r and r.status == 1450 and quests().get(401001) == 1 and save()["Items"] == i0, (r and r.status, quests().get(401001)))
    for _ in range(10): c.call(P.new("MonsterDeadReq", monsterId=1009), wait=0.4)
    r = claim(401001)
    check("... after its ten monsters: paid", r and r.status == 1 and quests().get(401001) == 3 and len(r.items) > 0, (r and r.status, quests().get(401001)))

    # ---- save.json cannot be written: the game goes on, and the progress is written as soon as it can be
    hold = open(SAVE, "rb")   # no delete sharing: the replace fails
    r = c.call(P.new("DungeonSweepReq", dungeon_id=120301), wait=2.0).get("DungeonSweepRsp")
    stam = json.load(hold)["Items"]["10"]
    check("save.json held by another program: the request is still answered", r and r.status == 1, r and r.status)
    hold.close()
    end = time.time() + 10
    while time.time() < end and save()["Items"]["10"] == stam: time.sleep(0.5)
    check("... released: written by itself, without another request", save()["Items"]["10"] == stam - 20, (stam, save()["Items"]["10"]))
    hold = open(SAVE, "rb")
    c.call(P.new("DungeonSweepReq", dungeon_id=120301), wait=2.0)
    c.close()
    open(os.path.join(home, "data", "stop"), "w").close()
    p.wait(timeout=20); hold.close()
    un = [f for f in os.listdir(os.path.join(home, "data")) if f.startswith("save_unsaved_")]
    kept = json.load(open(os.path.join(home, "data", un[0]), encoding="utf-8"))["Items"]["10"] if un else None
    check("... still held when the server stops: the last progress is kept in save_unsaved_*.json", kept == stam - 40 and save()["Items"]["10"] == stam - 20, (un, kept))
finally:
    if p.poll() is None: p.terminate(); p.wait()

# ---- an error in a handler (forced after it did its work): FAIL and nothing changed
env["OF_TEST_THROW"] = "DungeonSweepReq"
p = start()
try:
    c = Client(); login(c); s0 = save()
    r = c.call(P.new("DungeonSweepReq", dungeon_id=120301)); sw = r.get("DungeonSweepRsp"); s1 = save()
    check("error while handling a request: FAIL, no pack sent (<= 0.5.2: recorded answer or empty OK)", sw and sw.status == 2 and "PackNotice" not in r["_order"], (sw and sw.status, r["_order"]))
    check("... stamina, items, dungeon record are as before", s1["Items"] == s0["Items"] and s1["Field"]["Dungeons"] == s0["Field"]["Dungeons"] and s1["AchieveCounts"] == s0["AchieveCounts"])
    e = c.call(P.new("PopEmojiReq", emojiId=1)).get("PopEmojiRsp")
    check("... and the connection goes on", e and e.status == 1, e and e.status)
    c.close()
finally:
    p.terminate(); p.wait(); del env["OF_TEST_THROW"]

# ======================================================= 不具合 2026-12-16: 即時入手, すきま, 祈願奇跡 had no handler / never appeared
sv = save()
sv["Level"] = 50; sv["Items"].update({"10": 200, "102": 5000, "101": 0, "1102": 0, "190": 0}); sv["Items"].update({str(k): 1 for k in (711, 712, 713, 714)}); sv["Ext"].pop("Interval", None); sv["SupplyBoxNext"] = 0; sv["Field"]["EmotionMoons"] = []; sv["ClockOffsetMs"] = 0
write(sv)
p = start()
try:
    c = Client(); login(c)
    num = lambda i: save()["Items"].get(str(i), 0)
    given = lambda r: {x.mainItem.itemId: x.mainItem.baseItem.num for x in r.rewards}
    v0 = num(10)
    r = c.call(P.new("ItemSweepReq", item_id=1102, count=2, is_sweep=True)).get("ItemSweepRsp")
    check("即時入手 1102 ×2 at Lv50: 20 スタミナ, the items and 200 exp (as recorded; <= 0.5.2: nothing)", r and r.status == 1 and given(r) == {1102: 2, 1: 200} and num(10) == v0 - 20 and num(1102) == 2, (r and given(r), v0, num(10), num(1102)))
    r = c.call(P.new("ItemSweepReq", item_id=101, count=1602, is_sweep=False)).get("ItemSweepRsp")
    check("... with 晶石: コイン 801 × 2 runs for 12, no exp", r and r.status == 1 and given(r) == {101: 1602} and num(102) == 5000 - 12 and num(10) == v0 - 20, (r and given(r), num(102)))
    b = save()["Items"]
    r1 = c.call(P.new("ItemSweepReq", item_id=1003, count=100, is_sweep=True)).get("ItemSweepRsp")
    r2 = c.call(P.new("ItemSweepReq", item_id=101000, count=1, is_sweep=True)).get("ItemSweepRsp")
    check("... not enough スタミナ / an item not in the table: refused, nothing changes", r1.status not in (0, 1) and r2.status not in (0, 1) and save()["Items"] == b, (r1.status, r2.status))

    # 四季の鍵 711..714 -> 採集フィールド (<= 0.5.2: BAD_REQ)
    fields = {}
    for k in (711, 712, 713, 714):
        r = c.call(P.new("ItemUseReq", itemId=k, num=1)).get("ItemUseRsp")
        fields[k] = (r.status, r.dungeonId)
    check("四季の鍵: each opens its own field, the key is kept until the entry", fields == {711: (1, 9710301), 712: (1, 9720301), 713: (1, 9730301), 714: (1, 9740301)} and [num(k) for k in (711, 712, 713, 714)] == [1] * 4, fields)
    v = c.call(P.new("DungeonViewReq", dungeon_id=9720301)).get("DungeonViewRsp")
    check("... the entry card gets its data", v and v.status == 1, v and v.status)
    groups = []
    for k, (_, d) in fields.items():
        e = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=d)).get("DungeonEnterRsp")
        groups.append(e.currentGatherGroupId)
        check(f"... {d} entered for key {k}, with a character, fresh counts and a gather group 1-6 (0.5.2.1: 0, no gather node appeared)", e.status == 1 and num(k) == 0 and len(e.team.char1.SerializeToString()) > 0 and 1 <= e.currentGatherGroupId <= 6 and [(x.gatherType, x.gatherLimitNum) for x in e.gatherLimits] == [(t, 0) for t in range(6)], (e.status, num(k)))
        if k != 714: c.call(P.new("DungeonExitReq"))
    day = dict(save()["Field"].get("GatherDaily", {}))
    got = [c.call(P.new("GatherReq", gatherItem={"Index": n, "Reward": 100100003}))["GatherRsp"] for n in range(201)]
    last = got[199]
    check("... 200 flowers there, more than any day's limit; the 201st is refused", all(x.status == 1 for x in got[:200]) and got[200].status != 1 and last.sceneGatherLimit.sceneId == 40301 and last.groupGatherLimit.gatherGroupId == groups[-1] and last.groupGatherLimit.gatherLimit.gatherLimitNum == 200, ([x.status for x in got[198:]], last.sceneGatherLimit.sceneId))
    check("... in the bag, and the day's gathers are not used", save()["Field"].get("GatherDaily", {}) == day and len(got[0].items) == 1 and num(got[0].items[0].mainItem.itemId) >= 200, (day, num(got[0].items[0].mainItem.itemId)))
    x = c.call(P.new("DungeonExitReq"))["DungeonExitRsp"]
    e = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=9740301)).get("DungeonEnterRsp")
    check("... left; without a key the field is closed", x.status == 1 and x.scene_id != 40301 and e.status not in (0, 1), (x.status, e.status))

    i = c.call(P.new("SelfIntervalInitReq")).get("SelfIntervalInitRsp")
    check("すきま: one is offered for 48 hours", i.intervalId in (101, 102, 103) and not i.isStart and 47.9 * 3600 < i.endTime / 1000 - time.time() <= 48 * 3600 + 5, (i.intervalId, i.endTime))
    cost, hours = {101: (20, 4), 102: (25, 6), 103: (30, 8)}[i.intervalId]
    v0 = num(10)
    st = c.call(P.new("IntervalStartReq")).get("IntervalStartRsp")
    check("... opened: its スタミナ and hours", st.status == 1 and st.exploreId == i.intervalId and num(10) == v0 - cost and abs(st.finishTime / 1000 - time.time() - hours * 3600) < 10, (st.status, v0 - num(10)))
    i = c.call(P.new("SelfIntervalInitReq")).get("SelfIntervalInitRsp")
    check("... running, with the player as its member", i.isStart and i.interval.finishTime == st.finishTime and [m.playerId for m in i.interval.member] == [i.interval.playerId] and i.interval.playerId != 0, i.isStart)
    check("... not opened twice, no reward before the end", c.call(P.new("IntervalStartReq"))["IntervalStartRsp"].status != 1 and c.call(P.new("IntervalRewardReq", friendId=i.interval.playerId))["IntervalRewardRsp"].status != 1 and num(10) == v0 - cost)
    d0 = num(102)
    q = c.call(P.new("IntervalQuickReq")).get("IntervalQuickRsp")
    check("... finished at once: 10 晶石 per minute left", q.status == 1 and d0 - num(102) == hours * 60 * 10 and q.finishTime <= time.time() * 1000 + 1000, (q.status, d0 - num(102)))
    r = c.call(P.new("IntervalRewardReq", friendId=i.interval.playerId, intervalParam=str(i.interval.createTime))).get("IntervalRewardRsp")
    x = given(r)
    check("... reward: exp, にゃんコイン and コイン of its row, at times a 通常募集券 and a garden key", r.status == 1 and x.get(1) == cost * 10 and x.get(109) == {20: 265, 25: 330, 30: 400}[cost]
          and cost * 100 <= x.get(101, 0) <= 5600 and set(x) <= {1, 101, 104, 109, 711, 712, 713, 714} and len(set(x) & {711, 712, 713, 714}) <= 1, x)
    sv = save()["Items"].get("109", 0)
    r = c.call(P.new("SupplyBoxRewardReq")).get("SupplyBoxRewardRsp")
    x = {i.mainItem.itemId: i.mainItem.baseItem.num for i in r.items}
    check("phone box: コイン and にゃんコイン as recorded (<= 0.5.2: 1000 コイン only)", r.status == 1 and 130 <= x.get(101, 0) <= 220 and 140 <= x.get(109, 0) <= 500 and x.get(102, 1) == 1 and num(109) == sv + x[109], x)
    check("... only once, and the next one is offered", c.call(P.new("IntervalRewardReq"))["IntervalRewardRsp"].status != 1 and not c.call(P.new("SelfIntervalInitReq"))["SelfIntervalInitRsp"].isStart)

    c.close(); p.terminate(); p.wait()
    sv = save(); sv["ClockOffsetMs"] = 0; sv["Ext"]["Interval"] = {"Id": 101, "End": 0, "Start": int(time.time() * 1000) - 3600000, "Finish": int(time.time() * 1000) + 3 * 3600000}; write(sv)
    ends = []
    for off in (0, -200 * 86400000):
        sv = save(); sv["ClockOffsetMs"] = off; write(sv)
        p = start(); c = Client(); login(c)
        ends.append(c.call(P.new("SelfIntervalInitReq"))["SelfIntervalInitRsp"].interval.finishTime / 1000 - off / 1000 - time.time())
        if off == 0: c.close(); p.terminate(); p.wait()
    check("... the game's date moved 200 days back: still three hours left in the game's time", all(abs(e - 3 * 3600) < 60 for e in ends), ends)
    nb = c.call(P.new("SupplyBoxInfoReq"))["SupplyBoxInfoRsp"].nextRewardTime - (-200 * 86400) - time.time()
    check("... the phone box's next time too is on the game's clock: 10-30 min ahead there (0.5.2.1: real time, the box never came)", 0 < nb <= 1810, nb)

    fields = [x.int_value for x in c.call(P.new("GenericGameBReq", generic_msg_id=6))["GenericGameBRsp"].params]
    moons = {f: list(c.call(P.new("GetCollectMoonInfoReq", sceneId=f))["GetCollectMoonInfoRsp"].emotionMoons) for f in (1, 2, 3, 4, 5, 9999)}
    check("祈願奇跡: two fields marked on the world map, six moons in each, none elsewhere (<= 0.5.2: none at all)", len(fields) == 2 and all(len(moons[f]) == (6 if f in fields else 0) for f in moons) and not any(m.interacted for v in moons.values() for m in v), (fields, {f: [m.moonId for m in v] for f, v in moons.items()}))
    check("... never ベハイム・逆 (4, not released; 0.5.2.2 beta drew it)", 4 not in fields and not moons[4], fields)
    f = fields[0]
    for m in moons[f]: c.call(P.new("EmotionMoonInteractReq", emotionMoonId=m.moonId))
    again = c.call(P.new("GetCollectMoonInfoReq", sceneId=f))["GetCollectMoonInfoRsp"].emotionMoons
    check("... all taken: listed as taken, the field is no longer marked", len(again) == 6 and all(m.interacted for m in again) and [x.int_value for x in c.call(P.new("GenericGameBReq", generic_msg_id=6))["GenericGameBRsp"].params] == fields[1:])
    check("... a moon not of today gives nothing", c.call(P.new("EmotionMoonInteractReq", emotionMoonId=1))["EmotionMoonInteractRsp"].status != 1)
    c.close()
finally:
    p.terminate(); p.wait()

# ---- sweep of a training dungeon: its gear follows the dungeon's MonsterLv (220101: 15 -> 9..19), not the field's
sv = save(); sv["Field"]["Dungeons"]["220101"] = {"Finish": 1}
sv["ObtainedIds"] = sorted(set(sv.get("ObtainedIds", [])) | {1101405, 1102404, 1103402, 1104401, 1302403, 1201402, 1303403})
sv["Items"]["10"] = 1000; write(sv)
p = start()
try:
    c = Client(); login(c); scene(c, 1)
    lvs = []
    for _ in range(4):
        r = c.call(P.new("DungeonSweepReq", dungeon_id=220101)).get("DungeonSweepRsp")
        lvs += [x.mainItem.weapon.level if x.mainItem.HasField("weapon") else x.mainItem.armor.level for x in (r.rewards if r else []) if x.mainItem.HasField("weapon") or x.mainItem.HasField("armor")]
    check("quick clear 220101: weapons and modules at the dungeon's MonsterLv 15 ±, not the field's (<= 0.5.2.2 beta: the field's)", lvs and all(9 <= v <= 19 for v in lvs), lvs)
    c.close()
finally:
    p.terminate(); p.wait()

# ---- field gear at Lv50, フィールドLv3: the client's monster level min(PlayerLevel.MonsterLevel 100, WL 75) = 75 -> 69..79
sv = save(); sv["Level"] = 50; sv["WorldLevel"] = 3; sv.setdefault("Ext", {})["WorldLevels"] = [1, 2, 3]; write(sv)
p = start()
try:
    c = Client(); login(c); scene(c, 1)
    lvs = []
    for i in range(0, 40):
        r = c.call(P.new("TreasureBoxOpenReq", treasureBoxIndex=i, loc_type=0)).get("TreasureBoxOpenRsp")
        lvs += [x.mainItem.weapon.level if x.mainItem.HasField("weapon") else x.mainItem.armor.level for x in (r.items if r else []) if x.mainItem.HasField("weapon") or x.mainItem.HasField("armor")]
        if len(lvs) >= 3: break
    check("field chests at Lv50 / フィールドLv3: gear Lv 69-79 like the recording (<= 0.5.2.2 beta: up to 54)", lvs and all(69 <= v <= 79 for v in lvs), lvs)
    c.close()
finally:
    p.terminate(); p.wait()

# ---- a save.json that cannot be read is never overwritten
good = open(SAVE, encoding="utf-8").read()
cut = good[: len(good) // 2]
open(SAVE, "w", encoding="utf-8").write(cut)
p = start()
try:
    c = Client(); md = login(c).get("PlayerMainDataRsp"); c.close()
finally:
    p.terminate(); p.wait()
data = os.path.join(home, "data")
check("cut-off save: the last good copy (save.json.prev) is used", md and md.level == 50, md and md.level)
check("... the broken file is copied aside", any(f.startswith("save_broken_") for f in os.listdir(data)), os.listdir(data))
os.remove(os.path.join(data, "save.json.prev"))
open(SAVE, "w", encoding="utf-8").write(cut)
p = start()
try:
    c = Client(); login(c); c.call(P.new("ChangeSceneChannelReq", scene_id=1, channel_label=1)); c.close()
finally:
    p.terminate(); p.wait()
check("cut-off save and no good copy: save.json is left as it was (<= 0.5.2: a new Lv1 account over it)", open(SAVE, encoding="utf-8").read() == cut)
open(SAVE, "w", encoding="utf-8").write(good)

# ---- import: a recording with nothing on the gate port is not imported as an empty success
rec = os.path.join(home, "rec_empty"); os.makedirs(rec)
with open(os.path.join(rec, "packets.jsonl"), "w") as f:
    f.write(json.dumps({"port": 18881, "conn": 1, "dir": "C2S", "name": "X", "body": ""}) + "\n")
rp = os.path.join(data, "replay.json"); r0 = open(rp, "rb").read() if os.path.exists(rp) else None
im = run("import", rec)
check("import of a recording without game traffic: fails, replay.json unchanged (<= 0.5.2: exit 0, empty replay)",
      im.returncode != 0 and (open(rp, "rb").read() if os.path.exists(rp) else None) == r0, im.returncode)
rec2 = os.path.join(home, "rec_port"); os.makedirs(rec2)
with open(os.path.join(rec2, "packets.jsonl"), "w") as f:
    for d, n in (("C2S", "PlayerLoginReq"), ("S2C", "PlayerLoginRsp")):
        f.write(json.dumps({"port": 46010, "conn": 1, "dir": d, "name": n, "body": ""}) + "\n")
im = run("import", rec2)
check("import of a recording made on another gate port (46010): imported from that port", im.returncode == 0 and "PlayerLoginRsp" in json.dumps(json.load(open(rp))), im.returncode)

# ---- 不具合 2026-12-27: the client asks for the achievements and the フィールドLv conditions once after logging in; a level
# gained later has to be sent (AchieveNotice), and the date it was reached (AchieveFinishNotice)
os.remove(rp)  # the recording imported above would be replayed instead
sv = save(); sv["Level"], sv["Exp"] = 24, 4200  # 100 short of Lv25
sv["Quests"] = [q for q in sv["Quests"] if q["Id"] != 900101]
sv["UnlockFunctions"] = [f for f in sv["UnlockFunctions"] if f != 100000032]; sv["Items"].pop("100000032", None)
F = sv["Field"]; F["Dungeons"].pop("950001", None); F["RemovedFlags"] = [x for x in F.get("RemovedFlags", []) if x != 15401]; F["Riddles"] = {}
sv["AchieveCounts"] = {k: v for k, v in sv["AchieveCounts"].items() if not k.startswith("6007")}; sv["AchieveFinished"] = {}
write(sv)
p = start()
try:
    c = Client(); r = login(c)
    counts = lambda r: {a.achieveId: a.count for n in r["_all"].get("AchieveNotice", []) for a in n.achieves}
    g = c.call(P.new("GetAchieveOneGroupReq", groupId=60070000))["GetAchieveOneGroupRsp"].currentGroupAchieveInfo
    lst, fin = {a.achieveId: a.count for a in g.achieveLst}, {a.achieveId: a.finishTime for a in g.finishAchieveLst}
    check("探求の旅 at Lv24: counts stop at the goal, the reached ones have a date (<= 0.5.2.3: 0001/01/01)", lst.get(60070007) == 8 and lst.get(60070024) == 24 and set(fin) == {60070000 + n for n in range(1, 24)} and min(fin.values()) > 1.7e9, (lst, fin))
    w = {a.achieveId: a.count for a in c.call(P.new("WorldLevelAchieveListReq"))["WorldLevelAchieveListRsp"].achieves}
    check("フィールドLv conditions at Lv24: 24 of 25, dungeon 0", w.get(16000201) == 24 and w.get(16000202) == 0, w)
    scene(c, 1)
    bx = c.call(P.new("RiddleStateUpdateReq", riddle_id=100001, battle_state=1, is_win=True))["RiddleStateUpdateRsp"].dynamicTreasureBoxBaseInfo.index
    c.call(P.new("TreasureBoxOpenReq", boxType=1, treasureBoxIndex=bx, loc_type=0))
    r = c.call(P.new("TreasureBoxPickupReq", boxType=1, boxIndex=bx, pickIndex=-1, loc_type=0)); n = counts(r)
    done = [x.finishInfo.achieveId for x in r["_all"].get("AchieveFinishNotice", [])]
    check("Lv25 while playing: リーダーランク counted at once on the achievement screen, with its date", save()["Level"] == 25 and n.get(60070024) == 25 and [x for x in done if x // 10000 == 6007] == [60070024], (r["_order"], n, done))
    check("... and on the フィールドLv screen (<= 0.5.2.3: only after the next login)", n.get(16000201) == 25 and n.get(16000301) == 25, n)
    fl = [f for x in r["_all"].get("FlagUnlockAddNotice", []) for f in x.flagIds]; qs = [q.questId for x in r["_all"].get("QuestNotice", []) for q in x.quests]
    check("... with the quest 900101, its entrance 15401 and ワールドレベル解放", 900101 in qs and 15401 in fl and "PlayerUnlockFunctionNotice" in r, (qs, fl, r["_order"]))
    r = c.call(P.new("GetAchieveOneGroupReq", groupId=60070000)); check("nothing is sent twice", "AchieveNotice" not in r and "AchieveFinishNotice" not in r, r["_order"])
    c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=950001)); r = c.call(P.new("DungeonFinishReq"))
    check("950001 cleared: its フィールドLv condition is sent as well", counts(r).get(16000202) == 1, (r["_order"], counts(r)))
    c.call(P.new("DungeonExitReq")); u = c.call(P.new("UnlockWorldLevelReq", world_level=1)).get("UnlockWorldLevelRsp")
    check("フィールドLv 1 can be unlocked in the same session", u and u.status == 1, u)
    c.close()
finally:
    p.terminate(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
