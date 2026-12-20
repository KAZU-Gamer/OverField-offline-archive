"""通行証 (battle pass) on generated accounts, against OverFieldOffline.exe.

unlock after tutorial -> info notice (16 seasons, by Activity.ID) -> free Lv1 -> paid lane locked
-> pseudo purchase of the season shop (BuyNotice) -> paid Lv1 outfit -> no double claim
-> exp purchase (currency 102) -> tool: period + level (CLI pass) -> Lv45 paid outfit -> season switch by clock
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
    def call(self, msg, wait=1.2):
        self.pid += 1; self.s.sendall(P.encode(msg, packet_id=self.pid, seq_id=self.pid))
        got = []; end = time.time() + wait; self.s.settimeout(0.3)
        while time.time() < end:
            try: data = self.s.recv(1 << 20)
            except socket.timeout:
                if got: break
                continue
            if not data: break
            got += self.fr.feed(data)
        out = {}; allm = {}
        for pk, _ in got: m = pk.decode(); out.setdefault(pk.name, m); allm.setdefault(pk.name, []).append(m)
        out["_order"] = [pk.name for pk, _ in got]; out["_all"] = allm
        return out
    def close(self): self.s.close()

DEC = 260628075  # 2026-12 season (Activity.ID); BattlePass.ID 10130, ShopID 100130
NOV25 = 10000

home = tempfile.mkdtemp(prefix="ofbp_")
env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
json.dump({"GameDir": home}, open(os.path.join(home, "config.json"), "w"))
save = lambda: json.load(open(os.path.join(home, "data", "save.json"), encoding="utf-8"))
run = lambda *a: subprocess.run([EXE, *a], env=env, capture_output=True)
run("status")

def start():
    p = subprocess.Popen([EXE, "run"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL); wait_port(11001); return p

def season(notice, aid):
    return next((x for x in notice.info if x.activityId == aid), None)

def login(c):
    c.call(P.new("VerifyLoginTokenReq")); c.call(P.new("PlayerLoginReq"))
    return c.call(P.new("PlayerMainDataReq"))

lst = run("pass").stdout.decode("utf-8", "replace").strip().splitlines()
check("CLI pass lists 16 seasons", len(lst) == 16, len(lst))

p = start()
try:
    c = Client()
    r = login(c)
    n = r.get("ActivityBattlePassInfoNotice")
    check("login sends ActivityBattlePassInfoNotice with 16 seasons", n is not None and len(n.info) == 16, n and len(n.info))
    check("pass menu still locked during the tutorial", 100000039 not in r["PlayerMainDataRsp"].unlockFunctions)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999))
    un = r.get("PlayerUnlockFunctionNotice")
    check("leaving the tutorial unlocks the pass menu (100000039)", un is not None and 100000039 in un.unlockFunctions, r["_order"])
    s = season(n, DEC)
    check("season ids are Activity.ID with JST open/close in ms",
          s is not None and time.strftime("%Y-%m-%d", time.gmtime(s.openTime / 1000 + 9 * 3600)) == "2026-12-01", s and s.openTime)
    check("new season: Lv1, not bought", s.level == 1 and not s.hasBuy, (s.level, s.hasBuy))

    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=1, isGetFreeReward=True))
    rw = r["GetActivityBattlePassLevelRewardRsp"]
    check("free Lv1 reward (コイン 1500)", rw.status == 1 and any(d.mainItem.itemId == 101 for d in rw.rewards), r["_order"])
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=1, isGetFreeReward=True))
    check("free Lv1 cannot be claimed twice", r["GetActivityBattlePassLevelRewardRsp"].status != 1)
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=1, isGetFreeReward=False))
    check("paid lane locked before purchase", r["GetActivityBattlePassLevelRewardRsp"].status != 1)
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=2, isGetFreeReward=True))
    check("Lv2 not reached yet", r["GetActivityBattlePassLevelRewardRsp"].status != 1)

    r = c.call(P.new("CreatePayOrderReq", shopId=100130, gridId=1))
    bn = r.get("ActivityBattlePassBuyNotice")
    check("pseudo purchase of shop 100130 -> ActivityBattlePassBuyNotice", bn is not None and bn.activityBattlePassId == DEC, r["_order"])
    s = season(r["ActivityBattlePassInfoNotice"], DEC)
    check("info notice: hasBuy, free Lv1 claimed", s.hasBuy and list(s.freeLvRewardLst) == [1], (s.hasBuy, list(s.freeLvRewardLst)))
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=10130, level=1, isGetFreeReward=False))
    rw = r["GetActivityBattlePassLevelRewardRsp"]
    check("paid Lv1 outfit 4200992 (accepts BattlePass.ID too)", rw.status == 1 and any(d.mainItem.itemId == 4200992 for d in rw.rewards), [d.mainItem.itemId for d in rw.rewards])

    # 2.31: a 無償晶石 shortfall is paid with 有償晶石 (108) 1:1; with neither it fails
    sv0 = save(); free, paid = sv0["Items"].get("102", 0), sv0["Items"].get("108", 0)
    r = c.call(P.new("ActivityBattlePassBuyExpReq", activityBattlePassId=DEC))
    st = r["ActivityBattlePassBuyExpRsp"].status
    sv1 = save(); spent = (free - sv1["Items"].get("102", 0)) + (paid - sv1["Items"].get("108", 0))
    check("exp purchase: without 無償晶石 → 有償晶石 pays, or it fails when both are short",
          (st == 1 and free == 0 and spent > 0) or (st != 1 and spent == 0), (st, free, paid, spent))
    c.close()
finally:
    p.kill(); p.wait()

run("grant", "102", "100")
run("pass", str(DEC), "44")
p = start()
try:
    c = Client()
    r = login(c)
    s = season(r["ActivityBattlePassInfoNotice"], DEC)
    check("CLI pass <id> 44 -> Lv44 kept with purchase", s.level == 44 and s.hasBuy, (s.level, s.hasBuy))
    r = c.call(P.new("ActivityBattlePassBuyExpReq", activityBattlePassId=DEC))
    be = r["ActivityBattlePassBuyExpRsp"]
    check("exp purchase (50 無償晶石 -> 1000 exp) reaches Lv45", be.status == 1 and be.battlePassLv == 45, (be.status, be.battlePassLv))
    r = c.call(P.new("GetActivityBattlePassLevelRewardReq", activityBattlePassId=DEC, level=0, isGetFreeReward=False))
    rw = r["GetActivityBattlePassLevelRewardRsp"]
    ids = [d.mainItem.itemId for d in rw.rewards]
    check("claim-all (level 0) includes the Lv45 paid outfit 4200993", rw.status == 1 and 4200993 in ids, len(ids))
    s = season(r["ActivityBattlePassInfoNotice"], DEC)
    check("claimed lists cover Lv1..45 on both lanes", sorted(s.freeLvRewardLst) == list(range(1, 46)) and sorted(s.paymentLvRewardLst) == list(range(1, 46)))
    import urllib.request
    resp = json.load(urllib.request.urlopen("http://127.0.0.1:18881/offline/period?pass=10001", timeout=5))
    got = c.call(P.new("PlayerPingReq", client_time_ms=int(time.time() * 1000)))
    tn = got.get("PlayerTimeOffsetNotice")
    check("control API /offline/period pushes PlayerTimeOffsetNotice to the running game",
          resp["status"] and tn is not None and time.strftime("%Y-%m", time.localtime(time.time() + tn.player_time_offset)) == "2025-12", (resp, got["_order"]))
    check("... and a fresh pass info notice", "ActivityBattlePassInfoNotice" in got["_order"])
    check("outfits saved", {4200992, 4200993} <= set(json.load(open(os.path.join(home, "data", "save.json"), encoding="utf-8"))["Outfits"]))
    c.close()
finally:
    p.kill(); p.wait()

run("pass", str(NOV25))
p = start()
try:
    c = Client()
    md = login(c)["PlayerMainDataRsp"]
    ts = time.strftime("%Y-%m", time.localtime(time.time() + md.player_time_offset))
    check("CLI pass 10000 moves the client clock into 2025-11", ts == "2025-11", ts)
    c.close()
finally:
    p.kill(); p.wait()

# ---------------------------------------------------------------- missions (2026-12-06: none was sent / counted before)
def missions(quests):
    return {q.conditions[0].conditionId: (q.conditions[0].progress, q.status) for q in quests if q.activityId == DEC and len(q.conditions)}

run("pass", str(DEC))
p = start()
try:
    c = Client()
    r = login(c)
    ms = missions(r["PlayerMainDataRsp"].quest_detail.quests)
    check("missions: PlayerMainDataRsp has the season's 22 missions (activityId, one condition each)", len(ms) == 22, len(ms))
    check("missions: 毎日ログインする (80200100) is done at login", ms.get(80200100) == (1, 2), ms.get(80200100))  # QuestStatus_Completed = 2
    q = c.call(P.new("GetActivityBattlePassQuestRewardReq", activityBattlePassId=DEC, achieveId=80200101)).get("GetActivityBattlePassQuestRewardRsp")
    check("missions: an unfinished mission cannot be claimed", q and q.status != 1, q and q.status)
    q = c.call(P.new("GetActivityBattlePassQuestRewardReq", activityBattlePassId=DEC, achieveId=80200100)).get("GetActivityBattlePassQuestRewardRsp")
    check("missions: the login mission gives 200 exp", q and q.status == 1 and q.addExp == 200, q and (q.status, q.addExp))
    q = c.call(P.new("GetActivityBattlePassQuestRewardReq", activityBattlePassId=DEC, achieveId=80200100)).get("GetActivityBattlePassQuestRewardRsp")
    check("missions: ... only once a day", q and q.status != 1, q and q.status)
    r = c.call(P.new("PopEmojiReq", emojiId=1))
    n = missions([x for m in r["_all"].get("QuestNotice", []) for x in m.quests])
    check("missions: a stamp (PopEmojiReq) -> 80200203 1/3 in QuestNotice", n.get(80200203) == (1, 1), (r["_order"], n))
    # チャットのスタンプ (SendChatMsgReq.expression, ChatSystem.SendEmtion) also counts (不具合 2026-12-11)
    r = c.call(P.new("SendChatMsgReq", expression=3))
    n = missions([x for m in r["_all"].get("QuestNotice", []) for x in m.quests])
    cr = r.get("SendChatMsgRsp")
    check("missions: a chat stamp (SendChatMsgReq expression) -> 80200203 2/3, answer OK", cr and cr.status == 1 and n.get(80200203) == (2, 1), (r["_order"], n))
    r = c.call(P.new("SendChatMsgReq", text="hello"))
    n = missions([x for m in r["_all"].get("QuestNotice", []) for x in m.quests])
    check("missions: a chat text without a stamp does not count", 80200203 not in n and r.get("SendChatMsgRsp") and r.get("SendChatMsgRsp").text == "hello", (r["_order"], n))
    r = c.call(P.new("SendActionReq", actionId=1041))
    n = missions([x for m in r["_all"].get("QuestNotice", []) for x in m.quests])
    check("missions: a photo (SendActionReq 1041) -> 80200102 done", n.get(80200102) == (1, 2), (r["_order"], n))
    r = c.call(P.new("SendActionReq", actionId=1010))
    n = missions([x for m in r["_all"].get("QuestNotice", []) for x in m.quests])
    check("missions: another action (1010) does not count", 80200102 not in n, n)
    r = c.call(P.new("GatherReq", gatherItem={"Index": 7, "Reward": 200000101, "isLucky": False}))  # wood (斧)
    n = missions([x for m in r["_all"].get("QuestNotice", []) for x in m.quests])
    check("missions: any gather (wood) -> 採取を3回行う 80200103 1/3, 伐採 80200507 +1 (not twice)", n.get(80200103) == (1, 1) and n.get(80200507) == (1, 1), (r["_order"], n))  # 伐採 80200507: once per gather
    c.close()
finally:
    p.kill(); p.wait()
p = start()
try:
    c = Client()
    r = login(c)
    ms = missions(r["PlayerMainDataRsp"].quest_detail.quests)
    s = season(r["ActivityBattlePassInfoNotice"], DEC)
    check("missions: progress and the daily claim are kept (dailyAchieveRewardLst)", ms.get(80200203) == (2, 1) and 80200100 in s.dailyAchieveRewardLst,
          (ms.get(80200203), list(s.dailyAchieveRewardLst)))
    # a mission stops at its goal and is not sent again (不具合 2026-12-11: re-sent as done after every action)
    r = c.call(P.new("PopEmojiReq", emojiId=1))
    n = missions([x for m in r["_all"].get("QuestNotice", []) for x in m.quests])
    check("missions: the 3rd stamp completes 80200203 (3/3)", n.get(80200203, (0, 0))[0] == 3, (r["_order"], n))
    r = c.call(P.new("PopEmojiReq", emojiId=1))
    n = missions([x for m in r["_all"].get("QuestNotice", []) for x in m.quests])
    check("missions: a 4th stamp sends no QuestNotice for the done mission", 80200203 not in n, (r["_order"], n))
    c.close()
finally:
    p.kill(); p.wait()

# ---------------------------------------------------------------- 祈願クエスト (日課の 4 つ, 2026-12-06: none was handed out before)
SAVE = os.path.join(home, "data", "save.json")
WISH_OK = set(range(521001, 521009)) | set(range(522001, 522008)) | set(range(523001, 523019)) | set(range(524001, 524009))
WISH_NO = {522002, 522003, 522004, 524008}
p = start()
try:
    c = Client()
    md = login(c)["PlayerMainDataRsp"]
    tasks = dict(md.daily_task.tasks)
    qs = {q.questId: q.status for q in md.quest_detail.quests}
    check("wish: dailyTask has 4 slots of 祈願クエスト (521xxx..524xxx, nothing not doable offline)",
          sorted(tasks) == [1, 2, 3, 4] and set(tasks.values()) <= WISH_OK - WISH_NO, tasks)
    check("wish: the 4 quests are in the quest list (in progress, or done by a stamp sent earlier)", all(qs.get(v) in (1, 2) for v in tasks.values()), {v: qs.get(v) for v in tasks.values()})
    c.close()
finally:
    p.kill(); p.wait()

# a known set for today (the draw is random): スタンプ / インタラクティブアイテム / 潮干狩り / コスチューム
run("grant", "2070", "2")  # 紙飛行機
sv = json.load(open(SAVE, encoding="utf-8"))
today = time.strftime("%Y%m%d", time.localtime(time.time() - 5 * 3600))
fixed = {"1": 522001, "2": 522007, "3": 524004, "4": 522006}
sv["Ext"]["WishDay"] = today; sv["Ext"]["WishTasks"] = fixed
sv["Quests"] = [q for q in sv["Quests"] if not 520000 <= q["Id"] < 530000] + [
    {"Id": v, "Status": 1, "Conds": [{"Id": int("15" + str(v)[1:] + "1"), "Progress": 0, "Status": 1}]} for v in fixed.values()]
json.dump(sv, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client()
    md = login(c)["PlayerMainDataRsp"]
    check("wish: the set of the day is kept over a restart", {str(k): v for k, v in md.daily_task.tasks.items()} == fixed, dict(md.daily_task.tasks))
    def notice(r):
        return {q.questId: q.status for m in r["_all"].get("QuestNotice", []) for q in m.quests if q.questId}
    r = c.call(P.new("PopEmojiReq", emojiId=1))
    check("wish: a stamp completes 522001 (スタンプを1回送信する)", notice(r).get(522001) == 2, (r["_order"], notice(r)))
    r = c.call(P.new("OutfitPresetSwitchReq", charId=md.team.char1, usePresetIndex=1))
    check("wish: an outfit change completes 522006 (コスチュームを1回装着する)", notice(r).get(522006) == 2, (r["_order"], notice(r)))
    r = c.call(P.new("SendActionReq", actionId=1070))
    pk = [(d.mainItem.itemId, d.mainItem.baseItem.num) for m in r["_all"].get("PackNotice", []) for d in m.items]
    check("wish: a paper plane (SendActionReq 1070) uses one 紙飛行機 and completes 522007 (インタラクティブアイテム)",
          notice(r).get(522007) == 2 and (2070, 1) in pk, (r["_order"], notice(r), pk))
    r = c.call(P.new("GatherReq", gatherItem={"Index": 9, "Reward": 600000001, "isLucky": False}))
    check("wish: a shovel gather (ロータの貝, 600000001) completes 524004 (潮干狩り)", notice(r).get(524004) == 2, (r["_order"], notice(r)))
    before = json.load(open(SAVE, encoding="utf-8"))["Items"]
    r = c.call(P.new("ClaimQuestRewardReq", questId=522001))
    cr = r.get("ClaimQuestRewardRsp")
    after = json.load(open(SAVE, encoding="utf-8"))["Items"]
    shown = {d.mainItem.itemId: d.mainItem.baseItem.num for d in cr.items if d.mainItem.HasField("baseItem")} if cr else {}
    gained = {int(k): v - before.get(k, 0) for k, v in after.items() if v != before.get(k, 0)}
    # the shown rewards are the amounts gained, not the new totals (不具合 2026-12-11)
    check("wish: the claim shows the amounts gained (not the totals)", shown and shown == gained, (shown, gained))
    bp = missions([x for m in r["_all"].get("QuestNotice", []) for x in m.quests])
    check("wish: claiming it gives its reward and counts 祈願クエストを2回完了する (80200105 1/2)",
          cr and cr.status == 1 and len(cr.items) > 0 and bp.get(80200105) == (1, 1), (r["_order"], cr and len(cr.items), bp))
    c.close()
finally:
    p.kill(); p.wait()

# a set drawn before 2026-12-16 may hold チャンネルを1回切り替え / 家具加工1回: both can be finished
make = (5042901, [20200002, 5052018, 11])  # a level 1 recipe and its materials
sv = json.load(open(SAVE, encoding="utf-8"))
old = {"1": 522001, "2": 522002, "3": 524008, "4": 524001}
sv["Ext"]["WishTasks"] = old
sv["Quests"] = [q for q in sv["Quests"] if not 520000 <= q["Id"] < 530000] + [
    {"Id": v, "Status": 1, "Conds": [{"Id": int("15" + str(v)[1:] + "1"), "Progress": 0, "Status": 1}]} for v in old.values()]
for i in make[1] + [11]: sv["Items"][str(i)] = 9999
sv["SceneId"] = 9999
json.dump(sv, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client(); login(c)
    at = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=2))["ChangeSceneChannelRsp"].channel_id
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=3))
    sv = json.load(open(SAVE, encoding="utf-8")); st = {q["Id"]: q["Status"] for q in sv["Quests"]}
    check("wish: another channel in ガーデン・ロータ completes 522002, not the stamp one (<= 0.5.2: nothing)", st.get(522002) == 2 and st.get(522001) == 1, (at, {k: v for k, v in st.items() if k // 1000 in (522, 524)}))
    for _ in range(20):
        r = c.call(P.new("MakePropReq", make_id=make[0]))
        if r["MakePropRsp"].lifeCommonResult.isSuccess: break
    check("wish: making furniture completes 524008 (<= 0.5.2: impossible)", notice(r).get(524008) == 2, (r["MakePropRsp"].status, r["_order"], notice(r)))
    c.close()
finally:
    p.kill(); p.wait()

# the next day (05:00): a new set, yesterday's quests gone
sv = json.load(open(SAVE, encoding="utf-8"))
sv["Ext"]["WishDay"] = "20000101"
json.dump(sv, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client()
    md = login(c)["PlayerMainDataRsp"]
    tasks = dict(md.daily_task.tasks)
    wish_in_list = [q.questId for q in md.quest_detail.quests if 520000 <= q.questId < 530000]
    check("wish: a new day draws 4 new ones and drops yesterday's",
          len(tasks) == 4 and sorted(wish_in_list) == sorted(tasks.values()) and json.load(open(SAVE, encoding="utf-8"))["Ext"]["WishDay"] == today,
          (tasks, wish_in_list))
    c.close()
finally:
    p.kill(); p.wait()

# ---------------------------------------------------------------- each pass keeps its own missions (仕様 2026-12-07)
APR = 26031970
p = start()
try:
    c = Client()
    login(c)
    c.call(P.new("PopEmojiReq", emojiId=1)); c.call(P.new("PopEmojiReq", emojiId=1))
    q = c.call(P.new("GetActivityBattlePassQuestRewardReq", activityBattlePassId=APR, achieveId=80200203)).get("GetActivityBattlePassQuestRewardRsp")
    check("pass: stamps counted in the open 2026-12 pass cannot be claimed in 2026-04", q and q.status != 1, q and q.status)
    q = c.call(P.new("GetActivityBattlePassQuestRewardReq", activityBattlePassId=DEC, achieveId=80200203)).get("GetActivityBattlePassQuestRewardRsp")
    check("pass: ... but in 2026-12, where they were counted", q and q.status == 1 and q.addExp > 0, q and (q.status, q.addExp))
    c.close()
finally:
    p.kill(); p.wait()
sv = json.load(open(SAVE, encoding="utf-8"))
check("pass: the open pass is kept in the save (PassActive)", sv.get("PassActive") == DEC, sv.get("PassActive"))

# ---------------------------------------------------------------- プロローグ05 stuck in an old save (2026-12-06 不具合ログ)
sv = json.load(open(SAVE, encoding="utf-8"))
sv["Quests"] = [q for q in sv["Quests"] if q["Id"] not in (100053, 100054)] + [
    {"Id": 100053, "Status": 1, "Conds": [{"Id": 11000531, "Progress": 1, "Status": 3}, {"Id": 11000532, "Progress": 0, "Status": 1}]}]
json.dump(sv, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client()
    md = login(c)["PlayerMainDataRsp"]
    qs = {q.questId: q.status for q in md.quest_detail.quests}
    check("prologue 05: a save stuck with the battle done completes 100053 at login and starts 100054", qs.get(100053) in (2, 3) and 100054 in qs, (qs.get(100053), qs.get(100054)))
    c.close()
finally:
    p.kill(); p.wait()

# プロローグ05 by the other way: the researcher's gather point (Event1000532_采集物 sends NpcTalkReq Mechanism 1000532)
sv = json.load(open(SAVE, encoding="utf-8"))
sv["Quests"] = [q for q in sv["Quests"] if q["Id"] not in (100053, 100054)] + [
    {"Id": 100053, "Status": 1, "Conds": [{"Id": 11000531, "Progress": 0, "Status": 1}, {"Id": 11000532, "Progress": 0, "Status": 1}]}]
json.dump(sv, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client()
    login(c)
    r = c.call(P.new("NpcTalkReq", talkType=1, id=1000532))
    qs = {q.questId: q.status for m in r["_all"].get("QuestNotice", []) for q in m.quests if q.questId}
    check("prologue 05: the gather (NpcTalk Mechanism 1000532) alone completes 100053 and starts 100054", qs.get(100053) in (2, 3) and 100054 in qs, (r["_order"], qs))
    c.close()
finally:
    p.kill(); p.wait()

# feature unlocks that follow finished story quests (不具合 2026-12-11): a save that finished 101097 / 101132 without
# the functions gets 100000042 外伝クエスト (no reward pool; Story.ExtraChapter gates on 101097) and 100000030
# アルバイト (101132's reward) at login, in the bag too
sv = json.load(open(SAVE, encoding="utf-8"))
FN = (100000030, 100000042)
sv["UnlockFunctions"] = [u for u in sv["UnlockFunctions"] if u not in FN]
for k in map(str, FN): sv["Items"].pop(k, None)
sv["Quests"] = [q for q in sv["Quests"] if q["Id"] not in (101097, 101132)] + [
    {"Id": 101097, "Status": 3, "Conds": []}, {"Id": 101132, "Status": 3, "Conds": []}]
json.dump(sv, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client()
    r = login(c)
    uf = set(r["PlayerMainDataRsp"].unlockFunctions)
    check("unlocks: login opens 外伝クエスト and アルバイト for finished 101097 / 101132", all(f in uf for f in FN), sorted(f for f in uf if f >= 100000028))
    after = json.load(open(SAVE, encoding="utf-8"))
    check("unlocks: ... kept in the save and the bag", all(f in after["UnlockFunctions"] and after["Items"].get(str(f)) == 1 for f in FN),
          [(f, f in after["UnlockFunctions"], after["Items"].get(str(f))) for f in FN])
    c.close()
finally:
    p.kill(); p.wait()

# a quest finishing 101097 opens 外伝クエスト at once (PlayerUnlockFunctionNotice)
sv = json.load(open(SAVE, encoding="utf-8"))
sv["UnlockFunctions"] = [u for u in sv["UnlockFunctions"] if u != 100000042]
sv["Items"].pop("100000042", None)
sv["Quests"] = [q for q in sv["Quests"] if q["Id"] != 101097] + [{"Id": 101097, "Status": 1, "Conds": [{"Id": 11010971, "Progress": 0, "Status": 1}]}]
json.dump(sv, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client()
    r = login(c)
    check("unlocks: 外伝クエスト stays closed while 101097 is in progress", 100000042 not in r["PlayerMainDataRsp"].unlockFunctions)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999))  # 101097: GoSomeScene 9999
    un = [f for m in r["_all"].get("PlayerUnlockFunctionNotice", []) for f in m.unlockFunctions]
    qs = {q.questId: q.status for m in r["_all"].get("QuestNotice", []) for q in m.quests if q.questId}
    check("unlocks: finishing 101097 opens 外伝クエスト at once (PlayerUnlockFunctionNotice)", qs.get(101097) == 3 and 100000042 in un, (r["_order"], qs.get(101097), un))
    c.close()
finally:
    p.kill(); p.wait()

# ---------------------------------------------------------------- アルバイト (EQuestType DailyQuest 4, 不具合 2026-12-11:
# never handed out). With 100000030 open: five a day, bonuses ×20 / ×10 / ×5 from the week (DayFiveQuestBonus1..3 =
# [20,3,1] [10,5,2] [5,10,5]); claiming gives the reward × the multiplier and uses one of the week's bonuses
sv = json.load(open(SAVE, encoding="utf-8"))
sv["Quests"] = [q for q in sv["Quests"] if not 500100 < q["Id"] < 500200]
sv["Ext"]["PartTimeDay"] = ""; sv["Ext"]["PartTimeBonusUsed"] = {}
if 100000030 not in sv["UnlockFunctions"]: sv["UnlockFunctions"].append(100000030)
json.dump(sv, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client()
    md = login(c)["PlayerMainDataRsp"]
    pt = sorted(((q.questId, q.bonusTimes, q.status) for q in md.quest_detail.quests if 500100 < q.questId < 500200), key=lambda x: -x[1])
    wl = md.quest_detail.dailyQuestBonusWeekLeft
    check("アルバイト: five handed out at login, bonuses ×20 ×10 ×10 ×5 ×5, in progress", [b for _, b, _ in pt] == [20, 10, 10, 5, 5] and all(st == 1 for *_, st in pt), pt)
    check("アルバイト: 今週の残り 3 / 5 / 10 (week and day left)", (wl.bonus1Left, wl.bonus2Left, wl.bonus3Left) == (3, 5, 10) and md.quest_detail.dailyQuestBonusDayLeft.bonus1Left == 3, (wl, md.quest_detail.dailyQuestBonusDayLeft))
    c.close()
finally:
    p.kill(); p.wait()

# a ×20 スタンプ使用 (500107: Emotion ×1, 150 にゃんコイン): 3000 coins, ×20 left 2
sv = json.load(open(SAVE, encoding="utf-8"))
sv["Quests"] = [q for q in sv["Quests"] if not 500100 < q["Id"] < 500200] + [{"Id": 500107, "Status": 1, "Bonus": 20, "Conds": [{"Id": c, "Progress": 0, "Status": 1} for c in [15001071]]}]
json.dump(sv, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client()
    login(c)
    r = c.call(P.new("PopEmojiReq", emojiId=1))
    qs = {q.questId: q.status for m in r["_all"].get("QuestNotice", []) for q in m.quests if q.questId}
    check("アルバイト: a stamp completes 500107", qs.get(500107) == 2, (r["_order"], qs))
    infos = [m.dailyQuestDayBonusInfo.bonus1Left for m in r["_all"].get("QuestNotice", []) if m.HasField("dailyQuestDayBonusInfo")]
    check("アルバイト: every QuestNotice carries 今週の残り (dailyQuestDayBonusInfo, like the live server)", infos and len(infos) == len(r["_all"]["QuestNotice"]) and infos[-1] == 3, infos)
    before = json.load(open(SAVE, encoding="utf-8"))["Items"].get("109", 0)
    r = c.call(P.new("ClaimQuestRewardReq", questId=500107))
    cr = r.get("ClaimQuestRewardRsp")
    gained = json.load(open(SAVE, encoding="utf-8"))["Items"].get("109", 0) - before
    shown = {d.mainItem.itemId: d.mainItem.baseItem.num for d in cr.items} if cr else {}
    left = [m.dailyQuestDayBonusInfo for m in r["_all"].get("QuestNotice", []) if m.HasField("dailyQuestDayBonusInfo")]
    check("アルバイト: claiming the ×20 one gives 150 × 20 = 3000 にゃんコイン (shown and gained)", cr and cr.status == 1 and gained == 3000 and shown.get(109) == 3000, (gained, shown))
    check("アルバイト: ... and 今週の残り ×20 goes 3 -> 2 (QuestNotice.dailyQuestDayBonusInfo)", left and left[-1].bonus1Left == 2 and left[-1].bonus2Left == 5, left)
    c.close()
finally:
    p.kill(); p.wait()

# claiming brings the next at once, without end: the day's ×20 ×1, ×10 ×2, ×5 ×5, then ×1 (recording 2026-12-03:
# 500111 ×20 claimed -> 500114 ×5 in progress; DayFiveQuestMaxNum 5, MaxAdd 99999; 不具合 2026-12-20: five a day only)
part = lambda d: [q for q in d["Quests"] if 500100 < q["Id"] < 500200]
def edit(f):
    d = json.load(open(SAVE, encoding="utf-8")); f(d); json.dump(d, open(SAVE, "w", encoding="utf-8"), ensure_ascii=False)
def fresh(d):
    d["Quests"] = [q for q in d["Quests"] if not 500100 < q["Id"] < 500200]
    d["Ext"].update(PartTimeDay="", PartTimeBonusUsed={}, PartTimeGiven={})
def done(d):
    for q in part(d):
        if q["Status"] == 1:
            q["Status"] = 2
            for k in q["Conds"]: k["Status"] = 2
given = []; first = None; ok = True; seen = set()
edit(fresh)
for round_ in range(7):
    p = start()
    try:
        c = Client(); md = login(c)["PlayerMainDataRsp"]
        now = {q.questId: q.bonusTimes for q in md.quest_detail.quests if 500100 < q.questId < 500200 and q.status in (1, 2)}
        if first is None: first = sorted(now.values(), reverse=True); seen |= set(now)
        for i in [q.questId for q in md.quest_detail.quests if 500100 < q.questId < 500200 and q.status == 2]:
            r = c.call(P.new("ClaimQuestRewardReq", questId=i))
            new = [q for m in r["_all"].get("QuestNotice", []) for q in m.quests if 500100 < q.questId < 500200 and q.status in (1, 2)]
            ok &= r["ClaimQuestRewardRsp"].status == 1 and len(new) == 1 and new[0].questId != i
            given += [q.bonusTimes for q in new]; seen |= {q.questId for q in new}
            ok &= sum(q["Status"] in (1, 2) for q in part(json.load(open(SAVE, encoding="utf-8")))) == 5
        c.close()
    finally:
        p.kill(); p.wait()
    edit(done)
check("アルバイト: each of 30 claims brings exactly one new, never the same again, always five open", ok and len(given) == 30, (ok, len(given)))
check("アルバイト: bonuses of the day: ×20 ×10 ×10 ×5 ×5, then ×5 ×5 ×5, then only ×1", first == [20, 10, 10, 5, 5] and given == [5, 5, 5] + [1] * 27, (first, given))
LEFT_OUT = {500115, 500118, 500120}  # 家具の製作, 家具加工, リクルート
check("アルバイト: all 19 come before any comes again, 家具 and リクルート never", len(seen) == 19 and not seen & LEFT_OUT, sorted(seen))
used = json.load(open(SAVE, encoding="utf-8"))["Ext"]["PartTimeBonusUsed"]
check("アルバイト: the week's bonuses used: ×20 1, ×10 2, ×5 5", sorted((int(k.split(":")[1]), v) for k, v in used.items()) == [(5, 5), (10, 2), (20, 1)], used)

# the next day: those done but not claimed are gone, their bonuses are not used, five new ones with the same bonuses
def yesterday(d): fresh(d); d["Quests"] += [{"Id": 500107, "Status": 2, "Bonus": 20, "Conds": [{"Id": 15001071, "Progress": 1, "Status": 2}]}]; d["Ext"].update(PartTimeDay="20000101", PartTimeGiven={"20": 1})
edit(yesterday); coins = json.load(open(SAVE, encoding="utf-8"))["Items"].get("109", 0)
p = start()
try:
    c = Client(); d = login(c)["PlayerMainDataRsp"].quest_detail
    pt = [(q.questId, q.bonusTimes, q.status) for q in d.quests if 500100 < q.questId < 500200]
    check("アルバイト: the next day the one not claimed is ended without its reward, five new ones come",
          sorted((b for _, b, _ in pt), reverse=True) == [20, 10, 10, 5, 5] and all(st == 1 for *_, st in pt) and json.load(open(SAVE, encoding="utf-8"))["Items"].get("109", 0) == coins, pt)
    check("アルバイト: ... and its ×20 is still there this week (3)", d.dailyQuestBonusWeekLeft.bonus1Left == 3, d.dailyQuestBonusWeekLeft)
    c.close()
finally:
    p.kill(); p.wait()

# 家具 / リクルート of an earlier version: one in progress is replaced (its bonus goes on), a done one can still be claimed
def left(d):
    for q, i, st in zip([q for q in part(d) if q["Status"] == 1], (500118, 500120), (1, 2)):
        q.update(Id=i, Status=st, Conds=[{"Id": 15000001 + (i - 500000) * 10, "Progress": st - 1, "Status": st}])
edit(left); had = sorted(q["Bonus"] for q in part(json.load(open(SAVE, encoding="utf-8"))))
p = start()
try:
    c = Client(); d = login(c)["PlayerMainDataRsp"].quest_detail
    pt = {q.questId: (q.bonusTimes, q.status) for q in d.quests if 500100 < q.questId < 500200}
    check("アルバイト: 家具 in progress is replaced with the same bonuses, リクルート already done stays", 500118 not in pt and pt.get(500120, (0, 0))[1] == 2 and sorted(b for b, _ in pt.values()) == had, (had, pt))
    r = c.call(P.new("ClaimQuestRewardReq", questId=500120))
    check("アルバイト: ... and can be claimed", r["ClaimQuestRewardRsp"].status == 1, r["_order"])
    c.close()
finally:
    p.kill(); p.wait()

# a set handed out today by an earlier version (five, two claimed, no counts): filled up to five at login
def older(d):
    done(d); d["Ext"].update(PartTimeGiven={})
    for q in sorted(part(d), key=lambda q: -q["Bonus"])[:2]: q["Status"] = 3
edit(older)
p = start()
try:
    c = Client(); d = login(c)["PlayerMainDataRsp"].quest_detail
    pt = sorted((q.bonusTimes for q in d.quests if 500100 < q.questId < 500200 and q.status in (1, 2)), reverse=True)
    check("アルバイト: a set of an earlier version is filled up to five, the day's bonuses counted", pt == [10, 5, 5, 5, 5], pt)
    c.close()
finally:
    p.kill(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
