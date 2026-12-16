"""2.32: 訓練項目・模擬フィールド and character achievements (不具合 2026-12-09).

  * Dungeon NewConsumptionMode 2 (OpenTreasureConsumption): entering is free, the chest costs スタミナ ItemNum (斬撃特訓 20)
  * the chest holds the items of the dungeon screen (Manual.ManualShowReward), not the placeholder コイン / 無償晶石
  * the chest is closed again at the next entry; without enough stamina it does not open
  * a battle won counts 「一緒に100回バトルしよう」 for every member and 「チーフとして10回バトルしよう」 for the chief
Runs against dist/OverFieldOffline.exe.
"""
import json, os, sys

HERE = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(HERE, "test_world.py"), encoding="utf-8").read()
exec(src[:src.index("def quests(r):")])  # helpers: check, Client, start, login, run, save

def stop(p):
    p.terminate()
    try: p.wait(5)
    except Exception: p.kill()

DUNGEON = 120301            # 斬撃特訓[I]: スタミナ 20, ShowRewardID 2001101 = 経験値 200 + 初級斬撃マニュアル (1000)
CHIEF, MATE = 101001, 102001

p = start()
try:
    c = Client(); login(c); c.close()
finally:
    stop(p)

path = os.path.join(home, "data", "save.json")
d = json.load(open(path, encoding="utf-8"))
d["Items"]["10"] = 25
d["Team"] = [CHIEF, MATE, 0]
if not any(x["Id"] == MATE for x in d["Characters"]):
    mate = dict(next(x for x in d["Characters"] if x["Id"] == CHIEF)); mate["Id"] = MATE; d["Characters"].append(mate)
json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)

def items(rsp): return {x.mainItem.itemId: (x.mainItem.baseItem.num if x.mainItem.HasField("baseItem") else 1) for x in rsp.items}
def stamina(): return save()["Items"].get("10", 0)

p = start()
try:
    c = Client(); login(c)
    e = c.call(P.new("DungeonEnterReq", char1=CHIEF, char2=MATE, dungeon_id=DUNGEON)).get("DungeonEnterRsp")
    check("入場：成功、スタミナは減らない", e and e.status == 1 and stamina() == 25, (e and e.status, stamina()))
    r = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=0, loc_type=1))
    o = r.get("TreasureBoxOpenRsp"); got = items(o) if o else {}
    check("報酬箱を開ける：スタミナ 25 → 5", o and o.status == 1 and stamina() == 5, (o and o.status, stamina()))
    check("中身は画面の報酬（経験値 200 の 2 倍で 400・初級斬撃マニュアル）", got.get(1) == 400 and got.get(1000, 0) >= 1, got)
    check("仮の中身（コイン・無償晶石）ではない", 101 not in got and 102 not in got, got)
    c.call(P.new("TreasureBoxPickupReq", boxType=0, boxIndex=0, pickIndex=-1, loc_type=1))
    c.call(P.new("DungeonFinishReq"))
    fin = save()
    counts = fin.get("AchieveCounts", {})
    check("勝利：「一緒に100回バトルしよう」がチーフとメンバーの両方に 1", counts.get("41010016") == 1 and counts.get("41020016") == 1, {k: v for k, v in counts.items() if k.startswith("410")})
    check("メンバーには「チーフとして」は数えない", counts.get("41020017", 0) == 0, counts.get("41020017"))
    check("勝利：「チーフとして10回バトルしよう」がチーフに 1", counts.get("41010017") == 1, counts.get("41010017"))
    c.call(P.new("DungeonExitReq"))
    e = c.call(P.new("DungeonEnterReq", char1=CHIEF, char2=MATE, dungeon_id=DUNGEON)).get("DungeonEnterRsp")
    box = [b for b in e.treasureBoxes if b.index == 0] if e else []
    check("再入場：箱は閉じた状態に戻る", box and box[0].state != 1, [(b.index, b.state) for b in box])
    r = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=0, loc_type=1)).get("TreasureBoxOpenRsp")
    check("スタミナ 5 では開かない（ItemNotEnough）", r and r.status == 13 and stamina() == 5, (r and r.status, stamina()))
    c.close()
finally:
    stop(p)

# ---- 模擬フィールド: the dungeon screen's list decides (requested 2026-12-10). Rows with NeedItems are 「?」 until the same
# weapon (any rarity: digit 4 of the id) is obtained and only those are held back; rows shown from the start always drop.
SIM = 220401   # 分光模擬フィールド (list 300201): 3 weapons shown from the start, 45 hidden in 15 families
OPEN = {1101402, 1101302, 1101202}
FAMILIES = [1101003, 1101006, 1102002, 1102003, 1103003, 1103004, 1302002, 1302007, 1104005, 1201004, 1303002, 1401004, 1402003, 1402004, 1202002]
fam = lambda i: i - (i // 100 % 10) * 100            # 1101403 -> 1101003
HIDDEN = {f + r * 100 for f in FAMILIES for r in (2, 3, 4)}
RUNS = 40
GEAR = []   # weapons / modules per opened chest (8 since ユーザー指定 2026-12-15)

def runs(c):
    seen = set()
    for _ in range(RUNS):
        c.call(P.new("DungeonEnterReq", char1=CHIEF, dungeon_id=SIM), wait=0.4)
        o = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=0, loc_type=1), wait=0.4).get("TreasureBoxOpenRsp")
        if o: seen |= set(items(o)); GEAR.append(sum(1 for x in o.items if x.mainItem.itemId >= 1000000))
        c.call(P.new("DungeonExitReq"), wait=0.3)
    return seen

def set_save(f):
    d = json.load(open(path, encoding="utf-8")); f(d); json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)

def owned_families():
    d = json.load(open(path, encoding="utf-8"))
    ids = set(d.get("ObtainedIds", [])) | {w["WeaponId"] for w in d.get("Weapons", [])}
    return {fam(i) for i in ids}

set_save(lambda d: d["Items"].__setitem__("10", 99999))
found0 = owned_families()
p = start()
try:
    c = Client(); login(c); seen = runs(c); c.close()
finally:
    stop(p)
gear = {i for i in seen if i >= 1000000}
check(f"未発見：{RUNS} 回で、一覧で「?」の武器は出ない（発見済みの系統だけ）", gear and all(fam(i) in found0 for i in gear & HIDDEN), (sorted(found0 & set(FAMILIES)), sorted(gear & HIDDEN)))
check("最初から一覧に出ている武器は出る", gear & OPEN, sorted(gear & OPEN))
check("武器・モジュールは 1 回で合計 8 個", GEAR and all(n == 8 for n in GEAR), sorted(set(GEAR)))

# one rarity of a family found (e.g. ★1 1101103) -> the whole family (1101203 / 303 / 403) drops
set_save(lambda d: d.__setitem__("ObtainedIds", sorted(set(d.get("ObtainedIds", [])) | {f + 100 for f in FAMILIES})))
p = start()
try:
    c = Client(); login(c); seen = runs(c); c.close()
finally:
    stop(p)
check(f"発見後：同じ武器の別のレア度を拾うと、{RUNS} 回のうちに一覧の「?」だった武器が出る", seen & HIDDEN, sorted(seen & HIDDEN))

# ---- 任務（中ボスなど）の落ちてくる箱: weapons / modules / materials, better than a supply box (requested 2026-12-09)
p = start()
try:
    c = Client(); login(c)
    boxes = []
    for k in range(30):
        b = c.call(P.new("FlagBattleStateUpdateReq", battle_id=990001 + k, battle_state=1, mission_type=0), wait=0.4).get("FlagBattleStateUpdateRsp")
        if b and b.HasField("dynamicTreasureBoxBaseInfo"):
            o = c.call(P.new("TreasureBoxOpenReq", boxType=1, treasureBoxIndex=b.dynamicTreasureBoxBaseInfo.index, loc_type=0), wait=0.4).get("TreasureBoxOpenRsp")
            boxes.append([(x.mainItem.itemId, x.mainItem.itemTag) for x in o.items] if o else [])
    c.close()
finally:
    stop(p)
TAG_W, TAG_A = 2, 3
check("任務の箱：30 回すべて出る", len(boxes) == 30, len(boxes))
check("毎回モジュールか武器が 1 つ以上", all(any(t in (TAG_W, TAG_A) for _, t in b) for b in boxes), [b for b in boxes if not any(t in (TAG_W, TAG_A) for _, t in b)][:3])
check("30 回のうちに武器が出る", any(t == TAG_W for b in boxes for _, t in b), sum(t == TAG_W for b in boxes for _, t in b))
check("30 回のうちに素材（モジュール・武器・コイン以外）が出る", any(t not in (TAG_W, TAG_A) and i != 101 for b in boxes for i, t in b), None)
check("コインだけの箱はない", all(any(i != 101 for i, _ in b) for b in boxes), None)

# ---- 異変フィールド: only the boss chest (TreasureBox reward type 2) is closed again at the next entry (requested 2026-12-10)
FIELD, BOSS, NORMAL = 21105, 2, 0    # 21105: #2 = 22110501 (boss), #0 = 221105101
p = start()
try:
    c = Client(); login(c)
    c.call(P.new("DungeonEnterReq", char1=CHIEF, dungeon_id=FIELD))
    for ix in (NORMAL, BOSS):
        c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=ix, loc_type=1))
        c.call(P.new("TreasureBoxPickupReq", boxType=0, boxIndex=ix, pickIndex=-1, loc_type=1))
    c.call(P.new("DungeonExitReq"))
    e = c.call(P.new("DungeonEnterReq", char1=CHIEF, dungeon_id=FIELD)).get("DungeonEnterRsp")
    st = {b.index: b.state for b in e.treasureBoxes} if e else {}
    check("再入場：ボス宝箱 (#2) は閉じた状態", st.get(BOSS) == 0, st)
    check("再入場：普通の宝箱 (#0) は開いたまま", st.get(NORMAL) == 1, st)
    o = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=BOSS, loc_type=1)).get("TreasureBoxOpenRsp")
    check("2 回目のボス宝箱にも中身がある", o and o.status == 1 and len(o.items) > 0, (o and o.status, len(o.items) if o else 0))
    c.close()
finally:
    stop(p)

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
