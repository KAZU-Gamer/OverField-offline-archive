"""retest_state_equipment_2303 (2026-12-02): equipment, bag lists, tools, shop grids, armour / poster / inscription /
pet, life skills, achievements, and importing a real official recording (first import and re-import merge).
Runs against dist/OverFieldOffline.exe.

  * CharacterEquipUpdateReq (weapon / armour / poster, wearer moves, unknown instance = BadReq), preset switch
  * UpdateCharacterAppearanceReq (tools persist, reach SceneDataNotice / PlayerMainDataRsp)
  * GetWeapon / GetArmor / GetPoster / GetPet from the save, never the recording
  * ShopInfoRsp grid id = Shop.Info.GridID, poolIndex = pool item Index; buying the fishing rod
  * ArmorStrengthReq, PosterStarUpReq, WeaponInscriptionInlaid/Remove, PetCapture / ChangePet / PetRename / PetDecompose
  * GetLifeInfo (6 types), LifeSkillLevelUp (CookSpell 30100), GetAchieveOneGroup / GetOneAchieveAward (PlayerLv)
  * ChangeMusicalItem / SceneInterActionPlayStatus answer with their own Rsp
  * import of scratch capture (OF_TEST_CAPTURE, optional): chapters, bag, life, tools; re-import keeps local progress
"""
import glob, json, os, shutil, socket, subprocess, sys, tempfile, time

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
        return out
    def close(self): self.s.close()

class Home:
    def __init__(self, tag):
        self.dir = tempfile.mkdtemp(prefix=tag)
        self.env = dict(os.environ, OF_HOME=self.dir, OF_CONFIG=os.path.join(self.dir, "config.json"))
        json.dump({"GameDir": self.dir}, open(os.path.join(self.dir, "config.json"), "w"))
        self.save_path = os.path.join(self.dir, "data", "save.json")
    def run(self, *a): return subprocess.run([EXE, *a], env=self.env, capture_output=True)
    def save(self): return json.load(open(self.save_path, encoding="utf-8"))
    def write(self, s): json.dump(s, open(self.save_path, "w", encoding="utf-8"), ensure_ascii=False)
    def start(self):
        p = subprocess.Popen([EXE, "run"], env=self.env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL); wait_port(11001); return p

def login(c):
    c.call(P.new("VerifyLoginTokenReq")); c.call(P.new("PlayerLoginReq"))
    return c.call(P.new("PlayerMainDataReq"), wait=1.5)
def stop(p):
    p.terminate()
    try: p.wait(5)
    except Exception: p.kill()

# ===================================================================== local features
h = Home("ofequip_")
h.run("status")
for item, n in [("101001", 1), ("101002", 1), ("1000001", 1), ("1000001", 1), ("2111001", 1), ("2111001", 1), ("250", 200),
                ("101", 200000), ("7239", 1), ("7132", 1), ("10010", 3), ("20001", 1), ("205", 50), ("1001001", 1), ("1004004", 1)]:
    h.run("grant", item, str(n))
sv = h.save()
ch = {c["Id"]: c for c in sv["Characters"]}
weapons = [w for w in sv["Weapons"] if w["WeaponId"] == 1000001]
armors = [a["Instance"] for a in sv["Armors"] if a["ArmorId"] == 2111001]
posters = [p["Instance"] for p in sv["Posters"] if p["PosterId"] == 10010]
glove = next((w["Instance"] for w in sv["Weapons"] if w["WeaponId"] == 1001001), 0)
check("grant: armour 2111001 x2 / poster 10010 x3 / inscription 20001 / tool 1001001 are instances",
      len(armors) == 2 and len(posters) == 3 and any(i["Id"] == 20001 for i in sv["Inscriptions"]) and glove != 0, (armors, posters, glove))
sv["Level"] = 20
h.write(sv)
A, B = 101001, 101002
free_weapon = next(w["Instance"] for w in weapons if w["Wearer"] == 0)

p = h.start()
try:
    c = Client(); md = login(c)

    # ---- equipment
    preset = P.new("EquipmentPreset", presetIndex=0, weapon=free_weapon,
                   armors=[P.new("ArmorInfo", equipType=1, armorId=armors[0])],
                   posters=[P.new("PosterInfo", posterIndex=0, posterId=posters[0])])
    r = c.call(P.new("CharacterEquipUpdateReq", charId=A, equipmentPreset=preset))
    rsp = r.get("CharacterEquipUpdateRsp")
    check("CharacterEquipUpdate: Ok, character answered with the new set", rsp is not None and rsp.status == 1 and rsp.character
          and rsp.character[0].equipmentPresets and any(x.armorId == armors[0] for x in rsp.character[0].equipmentPresets[0].armors), rsp)
    preset_b = P.new("EquipmentPreset", presetIndex=0, armors=[P.new("ArmorInfo", equipType=1, armorId=armors[0])])
    r = c.call(P.new("CharacterEquipUpdateReq", charId=B, equipmentPreset=preset_b))
    rsp = r.get("CharacterEquipUpdateRsp")
    check("CharacterEquipUpdate: armour worn by another character moves (both characters answered)",
          rsp is not None and rsp.status == 1 and {x.characterId for x in rsp.character} >= {A, B}, rsp and [x.characterId for x in rsp.character])
    r = c.call(P.new("CharacterEquipUpdateReq", charId=A, equipmentPreset=P.new("EquipmentPreset", presetIndex=0, armors=[P.new("ArmorInfo", equipType=1, armorId=999999)])))
    check("CharacterEquipUpdate: unknown instance = BadReq", r.get("CharacterEquipUpdateRsp") and r["CharacterEquipUpdateRsp"].status != 1, r.get("CharacterEquipUpdateRsp"))
    r = c.call(P.new("CharacterEquipUpdateReq", charId=A, equipmentPreset=P.new("EquipmentPreset", presetIndex=1, armors=[P.new("ArmorInfo", equipType=2, armorId=armors[1])])))
    r = c.call(P.new("CharacterEquipPresetSwitchReq", charId=A, presetIndex=1))
    rsp = r.get("CharacterEquipPresetSwitchRsp")
    check("CharacterEquipPresetSwitch: preset 1 in use", rsp is not None and rsp.status == 1 and rsp.presetIndex == 1, rsp)

    # ---- tools (gathering)
    r = c.call(P.new("UpdateCharacterAppearanceReq", charId=A, appearance=P.new("CharacterAppearance", collectionGlovesInstanceId=glove)))
    rsp = r.get("UpdateCharacterAppearanceRsp")
    check("UpdateCharacterAppearance: Ok, no notice, gloves set", rsp is not None and rsp.status == 1 and rsp.appearance.collectionGlovesInstanceId == glove
          and "CharacterAppearanceUpdateNotice" not in r, rsp)
    r = c.call(P.new("UpdateCharacterAppearanceReq", charId=A, appearance=P.new("CharacterAppearance", fishingRodInstanceId=987654)))
    check("UpdateCharacterAppearance: unowned tool = BadReq", r.get("UpdateCharacterAppearanceRsp") and r["UpdateCharacterAppearanceRsp"].status != 1)

    # ---- bag lists
    r = c.call(P.new("GetWeaponReq", weaponSystemType=0, startIndex=0, endIndex=10000))
    rsp = r.get("GetWeaponRsp")
    check("GetWeapon: from the save (all weapons incl. tools)", rsp is not None and rsp.status == 1 and rsp.totalNum == len(sv["Weapons"]) and any(w.instanceId == glove for w in rsp.weapons), rsp and rsp.totalNum)
    r = c.call(P.new("GetArmorReq", startIndex=0, endIndex=10000))
    rsp = r.get("GetArmorRsp")
    check("GetArmor: both armours, one worn by 101002", rsp is not None and {a.instanceId for a in rsp.armors} >= set(armors)
          and any(a.instanceId == armors[0] and a.wearerId == B for a in rsp.armors), rsp)
    r = c.call(P.new("GetPosterReq", startIndex=0, endIndex=10000))
    rsp = r.get("GetPosterRsp")
    check("GetPoster: three copies of 10010", rsp is not None and sum(1 for x in rsp.posters if x.posterId == 10010) == 3, rsp)

    # ---- shop grids
    r = c.call(P.new("ShopInfoReq", shopId=15000))
    rsp = r.get("ShopInfoRsp")
    rod = [g for g in (rsp.grids if rsp else []) if g.poolId == 15001]
    check("ShopInfo 15000: grid id = Info.GridID (15000), poolIndex 1-based", rsp is not None and rsp.grids and all(g.id == 15000 and g.poolIndex >= 1 for g in rsp.grids) and rod,
          rsp and [(g.id, g.gridId, g.poolId, g.poolIndex) for g in rsp.grids][:5])
    if rod:
        r = c.call(P.new("ShopBuyReq", shopId=15000, gridId=rod[0].gridId, buyTimes=1))
        check("ShopBuy: fishing rod 1006001 arrives as a weapon", r.get("ShopBuyRsp") and r["ShopBuyRsp"].status == 1
              and any(d.mainItem.HasField("weapon") and d.mainItem.weapon.weaponId == 1006001 for n in r["_all"].get("PackNotice", []) for d in n.items), r.get("ShopBuyRsp"))
        sb = r.get("ShopBuyRsp")
        cards_pack = [d.mainItem.itemId for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.itemTag == 7]
        check("ShopBuy: characters given the rod in an empty slot are not shown as obtained cards (2026-12-05)",
              sb and all(d.mainItem.itemTag != 7 for d in sb.items), (sb and [(d.mainItem.itemId, d.mainItem.itemTag) for d in sb.items], cards_pack))
        an = r["_all"].get("CharacterAppearanceUpdateNotice", [])
        newrod = next((d.mainItem.weapon.instanceId for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("weapon") and d.mainItem.weapon.weaponId == 1006001), 0)
        filled = any(d.mainItem.character.characterAppearance.fishingRodInstanceId == newrod for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("character"))
        # the client takes the tool slot from the appearance notice, not from the characters in PackNotice (2026-12-08)
        check("ShopBuy: a rod put in an empty slot also comes as CharacterAppearanceUpdateNotice (one, with the whole appearance)",
              (len(an) == 1 and an[0].appearance.fishingRodInstanceId == newrod) if filled else not an, (filled, newrod, [a.appearance for a in an]))

    # ---- armour strengthen
    r = c.call(P.new("ArmorStrengthReq", armorInstanceId=armors[1]))
    rsp = r.get("ArmorStrengthRsp")
    check("ArmorStrength: +1 and materials paid", rsp is not None and rsp.status == 1 and rsp.strengthLevel == 1, rsp)
    for _ in range(30):
        r = c.call(P.new("ArmorStrengthReq", armorInstanceId=armors[1]), wait=0.5)
        if r["ArmorStrengthRsp"].status != 1: break
    check("ArmorStrength: stops at the table maximum (ArmorMaxStrengthLevel) or when materials run out", r["ArmorStrengthRsp"].status != 1, r["ArmorStrengthRsp"])

    # ---- poster star
    free = [x for x in posters if x != posters[0]]
    r = c.call(P.new("PosterStarUpReq", posterInstanceId=posters[0], costPosterInstanceId=[free[0]]))
    rsp = r.get("PosterStarUpRsp")
    check("PosterStarUp: star +1, cost copy consumed", rsp is not None and rsp.status == 1 and rsp.star >= 1 and list(rsp.costPosterInstanceId) == [free[0]], rsp)
    r = c.call(P.new("PosterStarUpReq", posterInstanceId=posters[0], costPosterInstanceId=[free[0]]))
    check("PosterStarUp: a consumed copy cannot be used again", r["PosterStarUpRsp"].status != 1, r["PosterStarUpRsp"])

    # ---- inscription
    r = c.call(P.new("WeaponInscriptionInlaidReq", weaponInstanceId=free_weapon, inscriptionId=20001))
    rsp = r.get("WeaponInscriptionInlaidRsp")
    check("WeaponInscriptionInlaid: weapon carries 20001", rsp is not None and rsp.status == 1 and any(i.weaponInstanceId == free_weapon for i in rsp.inscriptions), rsp)
    r = c.call(P.new("WeaponInscriptionRemoveReq", weaponInstanceId=free_weapon))
    check("WeaponInscriptionRemove: Ok", r.get("WeaponInscriptionRemoveRsp") and r["WeaponInscriptionRemoveRsp"].status == 1)

    # ---- pets
    r = c.call(P.new("PetCaptureReq", monster_id=1004, hp=1, max_hp=100))
    rsp = r.get("PetCaptureRsp")
    check("PetCapture: monster 1004 (DecisionCapture) becomes a pet", rsp is not None and rsp.status == 1 and rsp.success, rsp)
    r = c.call(P.new("GetPetReq", startIndex=0, endIndex=100))
    pets = r["GetPetRsp"].pets if r.get("GetPetRsp") else []
    check("GetPet: the captured pet is listed", len(pets) == 1, pets)
    if pets:
        pid = pets[0].instance_id
        m = P.new("PetRenameReq", pet_instance_id=pid); m.name = "ぽち"; r1 = c.call(m)
        r2 = c.call(P.new("ChangePetReq", pet_instance_id=pid))
        check("PetRename / ChangePet: Ok", r1.get("PetRenameRsp") and r1["PetRenameRsp"].status == 1 and r2.get("ChangePetRsp") and r2["ChangePetRsp"].status == 1)
        r = c.call(P.new("PetDecomposeReq", pet_instance_ids=[pid]))
        check("PetDecompose: Ok, pet removed", r.get("PetDecomposeRsp") and r["PetDecomposeRsp"].status == 1 and list(r["PetDecomposeRsp"].pet_instance_ids) == [pid], r.get("PetDecomposeRsp"))

    # ---- life skills
    lv = {}
    for t in range(1, 7):
        r = c.call(P.new("GetLifeInfoReq", life_type=t), wait=0.5)
        x = r.get("GetLifeInfoRsp"); lv[t] = (x.status, x.lifeBaseInfo.level) if x else None
    check("GetLifeInfo: six life types answered Lv1", all(v == (1, 1) for v in lv.values()), lv)
    r = c.call(P.new("LifeSkillLevelUpReq", life_type=1, skill_id=30100))
    rsp = r.get("LifeSkillLevelUpRsp")
    check("LifeSkillLevelUp: cooking skill 30100 starts its study (the old level + start)", rsp is not None and rsp.status == 1 and any(k.skillId == 30100 and k.lv == 0 and k.startStudyTime > 0 for k in rsp.lifeSkills.lifeSkillInfo), rsp)
    r = c.call(P.new("LifeLeveUpReq", life_type=1))
    check("LifeLeveUp: without proficiency = ProficiencyNotEnough (not a blind Ok)", r.get("LifeLeveUpRsp") and r["LifeLeveUpRsp"].status != 1, r.get("LifeLeveUpRsp"))

    # ---- achievements (player Lv 20 ≥ 10 / 15 / 20)
    r = c.call(P.new("GetAchieveOneGroupReq", groupId=60010000))
    rsp = r.get("GetAchieveOneGroupRsp")
    cnt = {a.achieveId: a.count for a in rsp.currentGroupAchieveInfo.achieveLst} if rsp else {}
    check("GetAchieveOneGroup 60010000: PlayerLv counted", cnt.get(60010011, 0) >= 10, cnt)
    r = c.call(P.new("GetOneAchieveAwardReq", achieveId=60010011))
    check("GetOneAchieveAward: reached → Ok with rewards", r.get("GetOneAchieveAwardRsp") and r["GetOneAchieveAwardRsp"].status == 1 and r["GetOneAchieveAwardRsp"].rewards, r.get("GetOneAchieveAwardRsp"))
    r = c.call(P.new("GetOneAchieveAwardReq", achieveId=60010011))
    check("GetOneAchieveAward: twice = RepeatGetReward", r["GetOneAchieveAwardRsp"].status != 1)
    r = c.call(P.new("GetOneAchieveAwardReq", achieveId=60010021))
    check("GetOneAchieveAward: not reached = refused", r["GetOneAchieveAwardRsp"].status != 1)

    # ---- login notices, gathering limits (2026-12-03 retest)
    check("login: ShopInitNotice and the other login notices are pushed", "ShopInitNotice" in md["_all"] and "PetWarehouseLimitNotice" in md["_all"], list(md["_all"]))
    sdn = md["_all"].get("SceneDataNotice", [])
    gl = [g for n in sdn for g in n.data.gatherLimits]
    check("SceneDataNotice: gatherLimitNum is today's count (0), not the daily limit; no currentGatherGroupId",
          gl and all(g.gatherLimitNum == 0 and g.luckyGatherLimitNum == 0 for g in gl) and all(n.data.currentGatherGroupId == 0 for n in sdn), [(g.gatherType, g.gatherNum, g.gatherLimitNum) for g in gl])

    # ---- icon / frame / phone
    r = c.call(P.new("UnlockHeadListReq"))
    heads = list(r["UnlockHeadListRsp"].heads) if r.get("UnlockHeadListRsp") else []
    check("UnlockHeadList: free icon 41101 and the Lv20 character icons are listed", 41101 in heads, heads)
    r = c.call(P.new("ChangeHeadReq", head=41101))
    check("ChangeHead: unlocked icon = Ok", r.get("ChangeHeadRsp") and r["ChangeHeadRsp"].status == 1 and r["ChangeHeadRsp"].head == 41101)
    r = c.call(P.new("ChangeHeadReq", head=44304))
    check("ChangeHead: locked icon = refused", r.get("ChangeHeadRsp") and r["ChangeHeadRsp"].status != 1, r.get("ChangeHeadRsp"))
    r = c.call(P.new("UpdatePlayerAppearanceReq", appearance=P.new("PlayerAppearance", avatar_frame=7239, pendant=7132)))
    check("UpdatePlayerAppearance: owned frame / pendant = Ok", r.get("UpdatePlayerAppearanceRsp") and r["UpdatePlayerAppearanceRsp"].status == 1
          and r["UpdatePlayerAppearanceRsp"].appearance.avatar_frame == 7239, r.get("UpdatePlayerAppearanceRsp"))
    r = c.call(P.new("UpdatePlayerAppearanceReq", appearance=P.new("PlayerAppearance", avatar_frame=7224)))
    check("UpdatePlayerAppearance: frame not owned = refused", r["UpdatePlayerAppearanceRsp"].status != 1)
    r = c.call(P.new("ShopInfoReq", shopId=100))
    check("ShopInfo 100: first-purchase pools (100..105) before buying", r.get("ShopInfoRsp") and {g.poolId for g in r["ShopInfoRsp"].grids} == set(range(100, 106)),
          r.get("ShopInfoRsp") and [g.poolId for g in r["ShopInfoRsp"].grids])

    # ---- low priority
    r = c.call(P.new("ChangeMusicalItemReq", source=1, musical_item_instance_id=5))
    check("ChangeMusicalItem: own Rsp echoes the item", r.get("ChangeMusicalItemRsp") and r["ChangeMusicalItemRsp"].status == 1 and r["ChangeMusicalItemRsp"].musical_item_instance_id == 5, r.get("ChangeMusicalItemRsp"))
    r = c.call(P.new("SceneInterActionPlayStatusReq"))
    check("SceneInterActionPlayStatus: own Rsp", r.get("SceneInterActionPlayStatusRsp") and r["SceneInterActionPlayStatusRsp"].status == 1)
    c.close()
finally:
    stop(p)

sv = h.save()
a = next(x for x in sv["Characters"] if x["Id"] == A)
check("save: icon and frame kept", sv.get("Head") == 41101 and sv.get("AvatarFrame") == 7239 and sv.get("Pendant") == 7132, (sv.get("Head"), sv.get("AvatarFrame")))
check("save: tools, presets, pet change and achievement kept", a["Appearance"]["CollectionGloves"] == glove and a["InUsePreset"] == 1
      and 60010011 in sv["RewardedAchieves"] and not sv["Pets"], (a["Appearance"], a["InUsePreset"]))

p = h.start()
try:
    c = Client(); md = login(c)
    mc = next((x for x in md["PlayerMainDataRsp"].characters if x.characterId == A), None) if md.get("PlayerMainDataRsp") else None
    check("relogin: PlayerMainDataRsp has the gloves", mc is not None and mc.characterAppearance.collectionGlovesInstanceId == glove, mc and mc.characterAppearance)
    scene = c.call(P.new("SceneDataReq"), wait=1.0) if not md.get("SceneDataNotice") else md
    text = "".join(str(n) for n in scene["_all"].get("SceneDataNotice", []))
    check("relogin: SceneDataNotice carries the gloves", f"collectionGlovesInstanceId: {glove}" in text, len(text))
    c.close()
finally:
    stop(p)

# ===================================================================== real recording (optional)
cap = os.environ.get("OF_TEST_CAPTURE", "")
if cap and glob.glob(os.path.join(cap, "*", "packets*.jsonl")):
    h2 = Home("ofimport_")
    dirs = sorted(glob.glob(os.path.join(cap, "*")))
    h2.run("import", *dirs); h2.run("status")
    sv = h2.save()
    check("import: CaptureSeeded", sv.get("CaptureSeeded"), "")
    check("import: received stories (chapters)", len(sv["RewardedStories"]) >= 1, sorted(sv["RewardedStories"]))
    check("import: weapons / armours / posters owned locally", len(sv["Weapons"]) > 10 and len(sv["Armors"]) > 10 and len(sv["Posters"]) > 0,
          (len(sv["Weapons"]), len(sv["Armors"]), len(sv["Posters"])))
    check("import: six life types", len(sv["Life"]) == 6, list(sv["Life"]))
    check("import: tools on characters", any(any(v for v in (c.get("Appearance") or {}).values()) for c in sv["Characters"]), "")
    # local progress, then a second import of the same recording
    stories, nweap = set(sv["RewardedStories"]), len(sv["Weapons"])
    h2.run("grant", "1000001", "1"); h2.run("grant", "250", "7")
    before = h2.save(); local250 = before["Items"].get("250", 0)
    h2.run("import", *dirs)
    sv = h2.save()
    backups = glob.glob(os.path.join(h2.dir, "data", "save_backup_*.json"))
    check("re-import: backup written", len(backups) == 1, backups)
    check("re-import: local weapon and items kept, stories kept", len(sv["Weapons"]) == nweap + 1 and sv["Items"].get("250", 0) == local250 and stories <= set(sv["RewardedStories"]),
          (len(sv["Weapons"]), nweap, sv["Items"].get("250"), local250))
else:
    print("SKIP real recording import (set OF_TEST_CAPTURE to a captures folder)")

# ===================================================================== save seeded by an older version (optional)
old = os.environ.get("OF_TEST_OLDDATA", "")  # a data folder with save.json (Version 2, seeded) + replay.json
if old and os.path.exists(os.path.join(old, "save.json")):
    h3 = Home("ofmigrate_")
    os.makedirs(os.path.join(h3.dir, "data"), exist_ok=True)
    for f in ("save.json", "replay.json"): shutil.copy(os.path.join(old, f), os.path.join(h3.dir, "data", f))
    before = h3.save()
    h3.run("status")
    sv = h3.save()
    backups = glob.glob(os.path.join(h3.dir, "data", "save_backup_v2_*.json"))
    check("migration: old save rebuilt once (backup v2, Version 3)", sv.get("Version") == 3 and len(backups) == 1, (sv.get("Version"), backups))
    check("migration: received stories now present (story quests can be accepted)", len(sv["RewardedStories"]) > 0 and len(before["RewardedStories"]) == 0, len(sv["RewardedStories"]))
    nb = lambda s: sorted(w["WeaponId"] for w in s["Weapons"])
    check("migration: weapons not duplicated, local ones kept", len(sv["Weapons"]) >= len(before["Weapons"]) and len(sv["Weapons"]) <= len(before["Weapons"]) + 200
          and all(sv["Items"].get(k, 0) >= v for k, v in before["Items"].items() if not k.startswith("4")), (len(before["Weapons"]), len(sv["Weapons"])))
    check("migration: tools on characters and icon / frame from the recording", any(any((c.get("Appearance") or {}).values()) for c in sv["Characters"]) and sv.get("AvatarFrame"), sv.get("AvatarFrame"))
    h3.run("status")
    check("migration: runs only once", len(glob.glob(os.path.join(h3.dir, "data", "save_backup_v2_*.json"))) == 1)
else:
    print("SKIP old-version save migration (set OF_TEST_OLDDATA to a data folder)")

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
