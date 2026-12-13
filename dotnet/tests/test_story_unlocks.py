"""不具合 2026-12-13: spin-offs (外伝 / 断章), the 火鍋 field and field (area) levels. Runs against dist/OverFieldOffline.exe.

  * the first quest of each spin-off (Story.ExtraChapter.ExtraQuest.QuestID) is listed InProgress once its gate quest
    (QuestUnlock) is done, like the live server; 印象的な火鍋 (200001) opens the 火鍋 field (Scene 1002, FinishQuest 200001)
  * a gate not yet done keeps its spin-off away (220011 / 230011 need 101132)
  * finishing a gate quest during play offers the spin-off at once (QuestNotice)
  * area missions: 景勝地 (EAchieveCondition Scenic) counts the area's scenic spots done (10111 for area 1001)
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

home = tempfile.mkdtemp(prefix="ofstory_")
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

run("status")
p = start()  # the first login sets the new account up; the save is edited after it
try:
    c = Client(); login(c); c.close()
finally:
    p.terminate(); p.wait()
sv = save()
check("new account: no spin-off before 第一章 (gate 101097)", not any(q["Id"] in (200001, 200011) for q in sv["Quests"]))
# 第一章 done up to 101097 (the gate of 外伝 1001); 101132 (gate of 2001 / 3001) not yet
sv["Quests"].append({"Id": 101097, "Status": 3, "Conds": []})
write(sv)

p = start()
try:
    c = Client()
    md = login(c)
    m = md["PlayerMainDataRsp"]
    qs = {q.questId: q.status for q in m.quest_detail.quests}
    check("login: 外伝クエスト function 100000042 open (gate 101097 done)", 100000042 in list(m.unlockFunctions))
    check("login: 印象的な火鍋 200001 listed InProgress (opens the 火鍋 field when finished)", qs.get(200001) == 1, qs.get(200001))
    check("login: サンタクロースはどこ 200011 (same gate) listed InProgress", qs.get(200011) == 1, qs.get(200011))
    check("login: 4001 spin-offs without a gate (240011, 240021) listed", qs.get(240011) == 1 and qs.get(240021) == 1, (qs.get(240011), qs.get(240021)))
    check("login: 月の島 220011 / 230011 (gate 101132 not done) not listed", 220011 not in qs and 230011 not in qs)
    check("login: 学園 chain head 200131 (gate 101097; its end 200133 opens field 1003) listed", qs.get(200131) == 1, qs.get(200131))
    check("login: 200121 (gate 102141 not done; opens field 5) not listed", 200121 not in qs)
    check("login: no second chain step offered (200002 only after 200001)", 200002 not in qs)
    c.close()
finally:
    p.terminate(); p.wait()

sv = save()
check("save: the spin-off heads are kept", {200001, 200011} <= {q["Id"] for q in sv["Quests"]})

# ---------------- a save that finished the later gate 101132 gets 月の島 / フェイの初探検 at the next login
sv["Quests"].append({"Id": 101132, "Status": 3, "Conds": []})
sv["Quests"].append({"Id": 102141, "Status": 3, "Conds": []})
write(sv)
p = start()
try:
    c = Client()
    md = login(c)
    qs = {q.questId: q.status for q in md["PlayerMainDataRsp"].quest_detail.quests}
    check("gate 101132 finished -> 220011 and 230011 offered", qs.get(220011) == 1 and qs.get(230011) == 1, (qs.get(220011), qs.get(230011)))
    check("gate 102141 finished -> 200121 (opens field 5, needed by 第七章) offered", qs.get(200121) == 1, qs.get(200121))
    check("... 200001 still listed once", sum(1 for q in md["PlayerMainDataRsp"].quest_detail.quests if q.questId == 200001) == 1)

    # ---------------- field level: 景勝地 1004 is area 1001's (AreaRelationData), mission 10111 = 景勝地 ×1
    r = c.call(P.new("AreaAchieveListReq", areaId=1001))
    before = {a.achieveId: a.count for a in r["AreaAchieveListRsp"].achieves}
    check("area 1001 level 1 lists 景勝地 mission 10111 at 0", before.get(10111, 0) == 0 and 10111 in before, before)
    r = c.call(P.new("FlagBattleStateUpdateReq", battle_id=1004, battle_state=0, mission_type=1), wait=1.5)
    check("scenic spot 1004 finished", r.get("FlagBattleStateUpdateRsp") is not None and r["FlagBattleStateUpdateRsp"].status == 1, r["_order"])
    r = c.call(P.new("AreaAchieveListReq", areaId=1001))
    after = {a.achieveId: a.count for a in r["AreaAchieveListRsp"].achieves}
    check("... 10111 now counts 1 (the client can offer the level up)", after.get(10111) == 1, after)
    r = c.call(P.new("AreaAchieveListReq", areaId=1002))
    other = {a.achieveId: a.count for a in r["AreaAchieveListRsp"].achieves}
    check("... another area's 景勝地 mission (10211) stays 0", other.get(10211, 0) == 0, other)
    c.close()
finally:
    p.terminate(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
