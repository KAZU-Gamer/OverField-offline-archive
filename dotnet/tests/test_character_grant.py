"""2.32: characters given from the tool (GUI / `grant` command), 不具合報告 2026-12-09.

  * レモン (403004, Character.IsShow false but in banner 3014 and a ガチャマシン) can be given
  * a character not in the game (ウィル 102003: no banner, no model) is refused
  * a character already owned turns into its 昇進証明書 ×3 + 星屑 (SSR ×16), like a duplicate from the gacha
Runs against dist/OverFieldOffline.exe (no server needed).
"""
import json, os, sys

HERE = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(HERE, "test_world.py"), encoding="utf-8").read()
exec(src[:src.index("def quests(r):")])  # helpers: check, run, save, home

def chars(): return {c["Id"]: c for c in save()["Characters"]}
def items(): return {int(k): v for k, v in save()["Items"].items()}

p = start()
try:
    c = Client(); login(c); c.close()
finally:
    p.terminate(); p.wait(5)

run("grant", "403004")
check("レモン (403004) を付与できる", 403004 in chars(), sorted(chars()))
before = items()
run("grant", "403004")
after = items()
diff = {k: after.get(k, 0) - before.get(k, 0) for k in set(after) | set(before) if after.get(k, 0) != before.get(k, 0)}
check("所持済みのレモンは 昇進証明書 ×3 と 星屑 ×16 に変換（キャラは 1 人のまま）",
      sorted(diff.values()) == [3, 16] and sum(1 for x in save()["Characters"] if x["Id"] == 403004) == 1, diff)
run("grant", "102003")
check("未実装のキャラ (ウィル 102003) は付与しない", 102003 not in chars(), sorted(chars()))

# ---- default accessories (Character.OrnID): 四喜 401005 -> 4041054 神算サングラス (pendUpFace), 不具合 2026-12-10
run("grant", "401005")
check("四喜を付与すると 神算サングラス (4041054) も持ち物に入る", 4041054 in save()["Outfits"], 4041054 in save()["Outfits"])
p = start()
try:
    c = Client(); md = login(c).get("PlayerMainDataRsp"); c.close()
finally:
    p.terminate(); p.wait(5)
sj = next((x for x in md.characters if x.characterId == 401005), None) if md else None
check("四喜の衣装プリセット 3 つすべてで 神算サングラスを顔（上）に着ける", sj is not None and len(sj.outfitPresets) == 3 and all(o.pendUpFace == 4041054 for o in sj.outfitPresets),
      [(o.presetIndex, o.pendUpFace) for o in sj.outfitPresets] if sj else None)
# a save from before 2.32: the character without the accessory -> given at the next login
path = os.path.join(home, "data", "save.json")
d = json.load(open(path, encoding="utf-8")); d["Outfits"] = [x for x in d["Outfits"] if x != 4041054]; json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client(); login(c); c.close()
finally:
    p.terminate(); p.wait(5)
check("以前のセーブ：ログインすると 神算サングラスが入る", 4041054 in save()["Outfits"], None)

# ---- 訓練項目 > フィールド調査: ManualListRsp.dungeonTaskFinishNum (不具合 2026-12-10)
d = json.load(open(path, encoding="utf-8"))
d["Field"]["Flags"]["25005"] = 2; d["Field"]["Flags"]["15101"] = 2
d["Field"]["Dungeons"]["21105"] = {"Enter": 1, "Exit": 1, "Finish": 1, "Tasks": {"20102051": 1, "20102052": 3, "20102053": 2, "20102054": 3}}
json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client(); login(c); r = c.call(P.new("ManualListReq")).get("ManualListRsp"); c.close()
finally:
    p.terminate(); p.wait(5)
fl = {f.flagId: f for f in r.flags} if r else {}
check("異変フィールド 21105 の地点 25005：dungeonTaskFinishNum 4", 25005 in fl and fl[25005].HasField("dungeonTaskFinishNum") and fl[25005].dungeonTaskFinishNum == 4, fl.get(25005))
check("訓練の地点 15101：dungeonTaskFinishNum 0（公式どおり）", 15101 in fl and fl[15101].HasField("dungeonTaskFinishNum") and fl[15101].dungeonTaskFinishNum == 0, fl.get(15101))

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
