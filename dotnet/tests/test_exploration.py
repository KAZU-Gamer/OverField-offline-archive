"""2.32: 世界達成率 counted like the game (Scene.SceneProgress, scene 1 = 456 points).

不具合 2026-12-09: メインストーリー09「詳細探索」(quest 100093, 「桜庭の世界達成率 10%」) did not clear while the game
showed 26 %. The tool counted moon pieces, chests and warp points too (over 1,000 points for scene 1).
  * SceneProcessListRsp: only the kinds of the table (moon pieces do not count)
  * the quest clears in the reply of the pick-up that reaches 10 % (46 / 456), without a relogin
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

CRYSTALS = [10801001 + i for i in range(46)]   # scene 1 crystals
MOON = [11001001 + i for i in range(300)]      # scene 1 moon pieces (not in the 世界達成率)

p = start()
try:
    c = Client(); login(c); c.close()
finally:
    stop(p)

path = os.path.join(home, "data", "save.json")
d = json.load(open(path, encoding="utf-8"))
for i in CRYSTALS[:45] + MOON: d["Field"]["Collected"][str(i)] = 1
d["Ext"]["CrystalsMigrated"] = True
d["Quests"] = [q for q in d["Quests"] if q["Id"] != 100093] + [
    {"Id": 100093, "Status": 1, "Conds": [{"Id": 11000931, "Progress": 0, "Status": 1}]}]
json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)

def q93(): return next(q for q in save()["Quests"] if q["Id"] == 100093)

p = start()
try:
    c = Client(); login(c)
    r = c.call(P.new("SceneProcessListReq")).get("SceneProcessListRsp")
    proc = {x.sceneId: x.process for x in r.sceneProcessList} if r else {}
    check("SceneProcessList: シーン 1 はクリスタル 45（月のかけら 300 は数えない）", proc.get(1) == 45, proc)
    q = q93()
    check("45 / 456 = 9.9 %: 詳細探索はまだ進行中（進捗 986 / 1000）", q["Status"] == 1 and q["Conds"][0]["Progress"] == 45 * 10000 // 456, q)
    r = c.call(P.new("CollectingReq", itemId=CRYSTALS[45]), wait=1.5)
    qn = [x for n in r["_all"].get("QuestNotice", []) for x in n.quests if x.questId == 100093]
    q = q93()
    check("46 / 456 = 10.1 %: 拾ったその応答で詳細探索が完了（再起動なし）", q["Status"] >= 2 and qn and qn[-1].status >= 2, (q, [(x.questId, x.status) for x in qn]))
    c.close()
finally:
    stop(p)

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
