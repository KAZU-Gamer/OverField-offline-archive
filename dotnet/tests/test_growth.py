"""client_server_gap_audit_2107 (2026-12-02): character growth, weapon upgrade, story rewards, first recruitment,
posters as instances and the list screens. Runs against dist/OverFieldOffline.exe.

  * CharacterLevelUpReq (exp drinks 190/191/192), CharacterLevelBreakReq, CharacterStarUpReq, CharacterSkillLevelUpReq
  * WeaponStrengthReq (WeaponStrengthen: 270 ×2/×3/×4, max +3)
  * ClaimQuestRewardReq{questId = Story.ID 1000001} after quest 100011, once; chapters in PlayerMainDataRsp
  * banner 2000: the first single pull is 102001
  * posters are PosterInstance; GetAllCharacterEquip / PosterIllustrationList / GetLifeInfo / GetAchieveOneGroup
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

home = tempfile.mkdtemp(prefix="ofgrowth_")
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
def pack(r): return {d.mainItem.itemId: d.mainItem.baseItem.num for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("baseItem")}

run("status")
for item, n in [("101001", 1), ("101002", 1), ("1000001", 1), ("190", 3), ("192", 40), ("1000", 2), ("101", 100000),
                ("31101", 1), ("1101", 5), ("270", 20), ("104", 10), ("105", 10)]:
    run("grant", item, str(n))
sv = save()
# an old save stored posters as plain items: the next login turns them into instances
sv["Items"]["10010"] = 1
sv["Quests"].append({"Id": 100011, "Status": 3, "Conds": []})
for ch in sv["Characters"]:
    if ch["Id"] == 101002: ch["Level"] = 20; ch["MaxLevel"] = 20
write(sv)
weapon = next(w["Instance"] for w in sv["Weapons"] if w["WeaponId"] == 1000001)
shards = sv["Items"].get("31101", 0)  # a duplicate character also turns into 31101 (×3 from 2.31)
STAR = 1 if shards - 1 < 3 else 2  # with ×3 the second star-up (31101 ×3) is affordable

p = start()
try:
    c = Client()
    md = login(c)
    posters = [d.mainItem for n in md["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("poster") and d.mainItem.poster.posterId == 10010]
    check("login: an old plain poster item comes as PosterInstance", len(posters) == 1 and posters[0].HasField("poster") and posters[0].poster.posterId == 10010 and posters[0].poster.instanceId != 0, posters)

    # ---------------- character level (190 = 1000 exp; Lv1 -> 2 needs 1000)
    r = c.call(P.new("CharacterLevelUpReq", charId=101001, nums=[1, 0, 0]))
    l = r["CharacterLevelUpRsp"]
    check("190 ×1 -> Lv2, exp 0", l.status == 1 and l.level == 2 and l.exp == 0, l)
    check("... 190 consumed (PackNotice 190 = 2)", pack(r).get(190) == 2, pack(r))
    r = c.call(P.new("CharacterLevelUpReq", charId=101001, nums=[5, 0, 0]))
    check("more drinks than owned -> ITEM_NOT_ENOUGH (13), nothing taken", r["CharacterLevelUpRsp"].status == 13 and "PackNotice" not in r, r["_order"])
    r = c.call(P.new("CharacterLevelUpReq", charId=101001, nums=[0, 0, 40]))
    l = r["CharacterLevelUpRsp"]
    check("192 ×40 stops at the cap Lv20 (max level), exp 0", l.status == 1 and l.level == 20 and l.exp == 0, l)
    r = c.call(P.new("CharacterLevelUpReq", charId=999999, nums=[1, 0, 0]))
    check("unknown character -> CharNotExist (430)", r["CharacterLevelUpRsp"].status == 430)

    # ---------------- ascension (Lv20 -> max 40: 1000 ×2 + coins 2000)
    r = c.call(P.new("CharacterLevelBreakReq", charId=101002))
    b = r["CharacterLevelBreakRsp"]
    check("ascension: max level 20 -> 40", b.status == 1 and b.maxLevel == 40 and b.level == 20, b)
    check("... 1000 ×2 and 2000 coins taken", pack(r).get(1000) == 0 and pack(r).get(101) is not None, pack(r))
    r = c.call(P.new("CharacterLevelBreakReq", charId=101002))
    check("ascension again below the cap fails", r["CharacterLevelBreakRsp"].status != 1)

    # ---------------- star (31101 ×1)
    r = c.call(P.new("CharacterStarUpReq", charId=101001))
    s = r["CharacterStarUpRsp"]
    check("star up with 31101 -> star 1", s.status == 1 and s.star == 1 and pack(r).get(31101) == shards - 1, (s, pack(r)))
    r = c.call(P.new("CharacterStarUpReq", charId=101001))
    check("star 2 needs 31101 ×3 -> ITEM_NOT_ENOUGH", r["CharacterStarUpRsp"].status == (13 if shards - 1 < 3 else 1))

    # ---------------- skill (1010700: Lv1 -> 2 = 1101 ×1 + coins 1250)
    r = c.call(P.new("CharacterSkillLevelUpReq", char_id=101001, skill_id=1010700))
    k = r["CharacterSkillLevelUpRsp"]
    check("skill 1010700 -> Lv2, 1101 taken", k.status == 1 and k.skill.skillId == 1010700 and k.skill.skillLevel == 2 and pack(r).get(1101) == 4, (k, pack(r)))

    # ---------------- weapon upgrade (270 ×2, ×3, ×4; +3 is the end)
    lv = []
    for _ in range(4):
        r = c.call(P.new("WeaponStrengthReq", weaponInstanceId=weapon)); w = r["WeaponStrengthRsp"]; lv.append((w.status, w.strengthLevel))
        if w.status == 1 and lv[-1][1] == 1:
            wd = [d.mainItem.weapon for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("weapon")]
            check("... the PackNotice carries the upgraded weapon", wd and wd[0].strengthLevel == 1, wd)
    check("weapon +1/+2/+3, then WEAPON_MAX_STRENGTH_LEVEL (1480)", lv == [(1, 1), (1, 2), (1, 3), (1480, 3)], lv)

    # ---------------- story reward (Story 1000001: quest 100011, pool 2010101)
    r = c.call(P.new("ClaimQuestRewardReq", questId=1000001))
    q = r["ClaimQuestRewardRsp"]
    check("story 1000001 reward after quest 100011", q.status == 1 and len(q.items) > 0 and q.quest.questId == 100011, (q.status, r["_order"]))
    r = c.call(P.new("ClaimQuestRewardReq", questId=1000001))
    check("... second claim -> REPEAT_GET_REWARD (207)", r["ClaimQuestRewardRsp"].status == 207)
    r = c.call(P.new("ClaimQuestRewardReq", questId=1000002))
    check("story 1000002 before its quest 100021 -> refused", r["ClaimQuestRewardRsp"].status not in (0, 1))

    # ---------------- first recruitment on banner 2000
    r = c.call(P.new("GachaReq", gachaId=2000, isSingle=True), wait=1.5)
    g = r["GachaRsp"]
    got = [d.mainItem.itemId for d in g.items] if g.status == 1 else []
    check("banner 2000 first single pull = 102001 (詩歌愛瑠)", 102001 in got, (g.status, got))

    # ---------------- list screens
    r = c.call(P.new("GetLifeInfoReq", life_type=1))
    li = r["GetLifeInfoRsp"]
    check("GetLifeInfo: level 1 of the requested type", li.status == 1 and li.lifeBaseInfo.level == 1 and li.lifeBaseInfo.lifeType == 1, li)
    r = c.call(P.new("GetAchieveOneGroupReq", groupId=3))
    a = r["GetAchieveOneGroupRsp"]
    check("GetAchieveOneGroup echoes the group", a.status == 1 and a.currentGroupAchieveInfo.groupId == 3, a)
    r = c.call(P.new("GetAllCharacterEquipReq"))
    e = r["GetAllCharacterEquipRsp"]
    check("GetAllCharacterEquip answers OK", e.status == 1, e)
    r = c.call(P.new("PosterIllustrationListRsp".replace("Rsp", "Req")))
    il = r["PosterIllustrationListRsp"]
    check("PosterIllustrationList: owned poster 10010 registered", il.status == 1 and any(x.posterIllustrationId == 10010 for x in il.posterIllustrations), il)
    c.close()
finally:
    p.kill(); p.wait()

sv = save()
ch = {x["Id"]: x for x in sv["Characters"]}
check("save: level / exp / star / skills kept", ch[101001]["Level"] == 20 and ch[101001]["Star"] == STAR and ch[101001]["SkillLevels"].get("1010700") == 2 and ch[101002]["MaxLevel"] == 40, ch[101001])
check("save: weapon +3, poster instance, story 1000001", next(w for w in sv["Weapons"] if w["Instance"] == weapon)["StrengthLevel"] == 3
      and any(x["PosterId"] == 10010 for x in sv["Posters"]) and "10010" not in sv["Items"] and 1000001 in sv["RewardedStories"], (sv["Posters"], sv["RewardedStories"]))

p = start()
try:
    c = Client()
    md = login(c)["PlayerMainDataRsp"]
    chs = [x for x in md.quest_detail.chapters if 1000001 in x.rewardedStoryIds]
    check("relogin: chapter 10000 lists story 1000001 as received", len(chs) == 1 and chs[0].chapterId == 10000, list(md.quest_detail.chapters))
    me = next(x for x in md.characters if x.characterId == 101001)
    sk = {s.skillId: s.skillLevel for s in me.characterSkillList}
    check("relogin: character Lv20 / star (1, or 2 with the ×3 duplicate) / skill Lv2", me.level == 20 and me.star == STAR and sk.get(1010700) == 2, (me.level, me.star, sk))
    r = c.call(P.new("GachaReq", gachaId=2000, isSingle=True), wait=1.5)
    check("banner 2000 second pull is a normal roll (not forced again)", r["GachaRsp"].status == 1, r["GachaRsp"].status)
    c.close()
finally:
    p.kill(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
