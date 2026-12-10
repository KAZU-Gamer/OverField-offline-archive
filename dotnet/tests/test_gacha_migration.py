"""2.32: one-time fix of recruitment pulls made with v0.4.9 and before (records in milliseconds).

  * 衣装チケット (107) per pull on character banners: SSR character 1500, SR fragment 50
  * duplicate character: 昇進証明書 +2 (×1 was given) and 星屑 (SSR ×16)
  * duplicate SR fragment: 星砂 ×15 (Gacha_Poster_Quality3_Reward)
  * duplicate outfit: a dye slot and 107 ×10 (outfit banner: no recruitment tickets)
  * records in seconds (live server / 2.31+) are not counted; the fix runs once
Runs against dist/OverFieldOffline.exe.
"""
import json, os, sys

HERE = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(HERE, "test_world.py"), encoding="utf-8").read()
exec(src[:src.index("def quests(r):")])  # helpers: check, Client, start, login, save, home

def stop(p):
    p.terminate()
    try: p.wait(5)
    except Exception: p.kill()

def session():
    p = start()
    try:
        c = Client(); login(c); c.close()
    finally:
        stop(p)

session()
path = os.path.join(home, "data", "save.json")
d = json.load(open(path, encoding="utf-8"))
ms = 1_790_000_000_000
LEMON, CERT, DUST = 403004, 34304, 111
POSTER, OUTFIT = 10030, 4200071
d["Characters"].append({**d["Characters"][0], "Id": LEMON})   # owned (the first pull of v0.4.9 made it)
d["Outfits"].append(OUTFIT)
d["GachaRecords"] = [
    {"GachaId": 3014, "ItemId": LEMON, "Time": ms + 1000},      # new: 107 ×1500
    {"GachaId": 3014, "ItemId": LEMON, "Time": ms + 2000},      # duplicate: 107 ×1500, cert +2, 星屑 ×16
    {"GachaId": 2000, "ItemId": POSTER, "Time": ms + 3000},     # new SR fragment: 107 ×50
    {"GachaId": 2000, "ItemId": POSTER, "Time": ms + 4000},     # duplicate: 107 ×50, 星砂 ×15
    {"GachaId": 4000, "ItemId": OUTFIT, "Time": ms + 5000},     # new outfit: nothing
    {"GachaId": 4000, "ItemId": OUTFIT, "Time": ms + 6000},     # duplicate: dye slot, 107 ×10
    {"GachaId": 3014, "ItemId": LEMON, "Time": 1_790_000_100},  # live server record (seconds): not counted
]
d["Ext"]["GachaDupMigrated"] = False
before = {int(k): v for k, v in d["Items"].items()}
json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)

session()
sv = save(); after = {int(k): v for k, v in sv["Items"].items()}
diff = {k: after.get(k, 0) - before.get(k, 0) for k in set(after) | set(before) if after.get(k, 0) != before.get(k, 0)}
check("衣装チケット 107: 1500×2 + 50×2 + 重複衣装 10 = 3110", diff.get(107) == 3110, diff)
check("重複キャラ: 昇進証明書 +2・星屑 ×16", diff.get(CERT) == 2 and diff.get(DUST) == 16, diff)
others = {k: v for k, v in diff.items() if k not in (107, CERT, DUST)}
check("重複の SR フラグメント: 星砂 ×15", list(others.values()) == [15], others)
slots = sv["Ext"].get("DyeSlots", {}).get(str(OUTFIT))
check("重複衣装: 染色スロットが 1 つ増える", slots is not None and slots >= 2, slots)
check("補填済みの印", sv["Ext"]["GachaDupMigrated"], sv["Ext"].get("GachaDupMigrated"))

session()
again = {int(k): v for k, v in save()["Items"].items()}
check("補填は 1 回だけ", again.get(107) == after.get(107) and again.get(CERT) == after.get(CERT), (after.get(107), again.get(107)))

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
