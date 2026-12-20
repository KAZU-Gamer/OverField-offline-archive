"""Travel to ベハイムの世界・逆 / ステージ, the original reader screen without the mini-map, and the map data.

Simulated game client against OverFieldOffline.exe; the GUI buttons use the same server functions as the control API.
"""
import json, os, socket, subprocess, sys, tempfile, time, urllib.error, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
PYTOOL = os.path.abspath(os.path.join(HERE, "..", ".."))
EXE = os.path.abspath(os.path.join(HERE, "..", "dist", "OverFieldOffline.exe"))
sys.path.insert(0, PYTOOL)
from ofserver import protocol as P  # noqa: E402

results = []


def check(name, cond, detail=""):
    results.append(bool(cond))
    print(("PASS " if cond else "FAIL ") + name + (f"  [{detail}]" if detail != "" else ""))


def wait_port(port, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        try:
            socket.create_connection(("127.0.0.1", port), 0.5).close(); return True
        except OSError:
            time.sleep(0.3)
    return False


class Client:
    def __init__(self):
        self.s = socket.create_connection(("127.0.0.1", 11001), timeout=5)
        self.fr = P.FrameReader(); self.pid = 0

    def read(self, wait=1.5):
        got = []; end = time.time() + wait
        self.s.settimeout(0.3)
        while time.time() < end:
            try:
                data = self.s.recv(1 << 20)
            except socket.timeout:
                if got: break
                continue
            if not data: break
            got += self.fr.feed(data)
        return [(pk.name, pk.head.packet_id, pk.decode()) for pk, _ in got]

    def call(self, msg):
        self.pid += 1
        self.s.sendall(P.encode(msg, packet_id=self.pid, seq_id=self.pid))
        return {n: m for n, _, m in self.read()}

    def at(self, x, y, z):
        """Position report, as the client sends it while standing in a field; returns the notices that follow."""
        rec = P.new("CharacterRecorderData", pos=P.new("Vector3", x=x, y=y, z=z))
        return self.call(P.new("PlayerSceneRecordReq", data=P.new("PlayerRecorderData", charRecorderDataLst=[rec])))

    def login(self):
        self.call(P.new("VerifyLoginTokenReq", account_type=16666, sdkUid="1", login_token="t"))
        r = self.call(P.new("PlayerLoginReq"))
        self.call(P.new("PlayerMainDataReq"))
        return r["PlayerLoginRsp"]

    def close(self): self.s.close()


def api(path):
    """(status, message): 200 or the refusal of the control API."""
    try:
        with urllib.request.urlopen("http://127.0.0.1:18881" + path, timeout=5) as r: return r.status, r.read().decode()
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode()


home = tempfile.mkdtemp(prefix="oftravel_")
env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
json.dump({"GameDir": home}, open(os.path.join(home, "config.json"), "w"))
MAPS = os.path.join(HERE, "..", "OverFieldOffline", "Resources", "fieldmap")
check("the tool ships neither terrain nor texts of the game (read from the installed game instead)",
      all(f.endswith(".json") for f in os.listdir(MAPS)) and not any('"Text"' in open(os.path.join(MAPS, f), encoding="utf-8").read() for f in os.listdir(MAPS)), os.listdir(MAPS))
# without the game (skips what needs it), and with the installed one (default folder), which is only read
real = dict(env, OF_CONFIG=os.path.join(home, "none.json"))
for what, e in (("without the game", env), ("installed game", real)):
    for cmd in ("field-map-check", "collected-library-check"):
        r = subprocess.run([EXE, cmd], env=e, capture_output=True)
        out = r.stdout.decode("utf-8", "replace")
        check(f"{cmd} passes ({what})", r.returncode == 0 and "FAIL" not in out and (e is real or "SKIP" in out), out.strip().splitlines()[-1] if out else "")

srv = subprocess.Popen([EXE, "run"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
save_files = lambda: [os.path.join(d, f) for d, _, fs in os.walk(home) for f in fs if f == "save.json"]


def save():
    time.sleep(0.5)
    return json.load(open(save_files()[0], encoding="utf-8"))


try:
    assert wait_port(11001)
    code, _ = api("/offline/travel?scene=4")
    check("travel without a logged-in game is refused", code != 200, code)
    c = Client(); c.login()
    code, _ = api("/offline/travel?scene=4")
    check("travel during the tutorial is refused", code != 200, code)
    c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=1))
    c.call(P.new("ChangeSceneChannelReq", scene_id=1, channel_label=1, pos=P.new("Vector3", x=638, y=98, z=4822)))
    for old in (20101, 20105, 999):
        code, _ = api(f"/offline/travel?scene={old}")
        check(f"scene {old} is not a destination", code != 200 and not c.read(0.6), code)

    code, _ = api("/offline/travel?scene=4")
    got = c.read()
    check("travel to 4 sends PlayerNotInSceneChannelNotice", code == 200 and [n for n, _, _ in got] == ["PlayerNotInSceneChannelNotice"], (code, got))
    code, _ = api("/offline/travel?scene=1000")
    check("a second travel waits for the first", code != 200, code)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=1, channel_label=1, not_in_scene=True))
    check("the re-entry of the client goes to ベハイム・逆", r["ChangeSceneChannelRsp"].scene_id == 4 and r["SceneDataNotice"].data.sceneId == 4, r["ChangeSceneChannelRsp"])
    sv = save()
    check("the player stands at the start of ベハイム・逆", sv["SceneId"] == 4 and sv["Pos"]["Y"] == 42729, sv["Pos"])

    c.at(638, 98, 4822)
    check("a late position report of the old field is ignored", save()["Pos"]["Y"] == 42729)
    c.at(5850, 42740, 630)

    # ワープストップ / ランドマーク of ベハイム・逆: through ガーデン・ロータ, since the client skips the scene it is in
    fm = json.load(open(os.path.join(HERE, "..", "OverFieldOffline", "Resources", "fieldmap", "behaim_reverse.json"), encoding="utf-8"))
    portal = [m for m in fm["Markers"] if m["Kind"] == "portal"][5]; area = next(m for m in fm["Markers"] if m["Kind"] == "landmark")

    def hop(point):
        code, msg = api(f"/offline/travel?scene=4&point={point['Id']}"); first = [n for n, _, _ in c.read()]
        a = c.call(P.new("ChangeSceneChannelReq", scene_id=4, channel_label=1, not_in_scene=True))
        stale = c.at(5850, 42740, 630)
        second = c.at(2415, 0, 960)
        b = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=1, not_in_scene=True))
        return code, first, a, stale, second, b

    gate = next(m for m in json.load(open(os.path.join(HERE, "..", "OverFieldOffline", "Resources", "fieldmap", "travel_catalog.json"), encoding="utf-8")) if m["Scene"] == 4)
    for what, p in (("ワープストップ", portal), ("異変フィールド", gate)):
        code, msg = api(f"/offline/travel?scene=4&point={p['Id']}")
        check(f"a locked {what} is refused", code != 200 and not c.read(0.6), msg)
    c.call(P.new("CollectingReq", itemId=portal["Id"]))
    c.call(P.new("ManualFlagUnlockReq", flagId=gate["Id"]))
    quests0 = json.dumps(save()["Quests"], sort_keys=True)
    code, first, a, stale, second, b = hop(portal)
    sv = save(); want = [round(portal[k] * 100) + (100 if k == "Y" else 0) for k in "XYZ"]
    check("point: the first entry passes ガーデン・ロータ", code == 200 and first == ["PlayerNotInSceneChannelNotice"] and a["ChangeSceneChannelRsp"].scene_id == 9999, (code, first))
    check("point: only a position from there asks for the second entry", "PlayerNotInSceneChannelNotice" not in stale and "PlayerNotInSceneChannelNotice" in second, (list(stale), list(second)))
    check("point: the second entry arrives at the ワープストップ", b["ChangeSceneChannelRsp"].scene_id == 4 and [sv["Pos"][k] for k in "XYZ"] == want, (sv["Pos"], want))
    check("point: passing through advances no quest and sends no QuestNotice", "QuestNotice" not in a and json.dumps(sv["Quests"], sort_keys=True) == quests0, list(a))
    code, _ = api(f"/offline/travel?scene=4&point={portal['Id']}")
    check("point: the next travel waits for the arrival", code != 200, code)
    c.at(*want)
    code, msg = api(f"/offline/travel?scene=4&point={area['Id']}")
    check("a landmark that is not unlocked is refused", code != 200 and not c.read(0.6), msg)
    r = c.call(P.new("AreaUnlockReq", areaId=area["Id"]))
    code, first, a, stale, second, b = hop(area)
    check("an unlocked landmark is reached", code == 200 and b["ChangeSceneChannelRsp"].scene_id == 4 and abs(save()["Pos"]["X"] - area["X"] * 100) <= 1, (code, r))
    c.at(*[round(area[k] * 100) + (100 if k == "Y" else 0) for k in "XYZ"])

    code, first, a, stale, second, b = hop(gate)
    check("an unlocked 異変フィールド entrance is reached", code == 200 and b["ChangeSceneChannelRsp"].scene_id == 4 and abs(save()["Pos"]["X"] - gate["X"] * 100) <= 1, code)
    c.at(*[round(gate[k] * 100) + (100 if k == "Y" else 0) for k in "XYZ"])
    check("an entrance of another field is no point", api("/offline/travel?scene=4&point=15001")[0] != 200 and not c.read(0.6))

    # the original reader: 10404001.. belong to scene 4 (type 4 etc. from CollectionItem)
    placed = lambda f: json.load(open(os.path.join(MAPS, f), encoding="utf-8"))["Markers"]
    kinds = ("file", "collectible", "book", "tape", "data")
    by_kind = {k: next(m["Id"] for m in placed("behaim_reverse.json") if m["Kind"] == k) for k in kinds}
    other = next(m["Id"] for m in placed("scene_1.json") if m["Kind"] in kinds)
    code, _ = api(f"/offline/collection?id={by_kind['file']}")
    check("a collectible that was not picked up is not opened", code != 200 and not c.read(0.6), code)
    for i in by_kind.values(): c.call(P.new("CollectingReq", itemId=i))
    c.call(P.new("CollectingReq", itemId=other))
    before = save()
    for kind, i in by_kind.items():
        code, _ = api(f"/offline/collection?id={i}")
        got = c.read()
        ok = code == 200 and len(got) == 1 and got[0][0] == "CollectingRsp" and got[0][1] == 0
        m = got[0][2] if ok else None
        check(f"ベハイム・逆: {kind} {i} is pushed as CollectingRsp without items (opens the original screen)",
              ok and m.status == 1 and not m.items and [list(x.itemMap) for x in m.collections] == [[i]], (code, got))
    after = save()
    check("opening changes neither the bag nor the collection state", before["Items"] == after["Items"] and before["Field"]["Collected"] == after["Field"]["Collected"])
    code, _ = api(f"/offline/collection?id={other}")
    check("a collectible of another field is refused (the client looks it up in the loaded scene)", code != 200 and not c.read(0.6), code)

    code, _ = api("/offline/travel?scene=0")
    c.read()
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=4, channel_label=1, not_in_scene=True))
    sv = save()
    check("back: the field and position before the travel", code == 200 and r["ChangeSceneChannelRsp"].scene_id == 1 and (sv["Pos"]["X"], sv["Pos"]["Z"]) == (638, 4822), (code, sv["Pos"]))
    c.at(638, 98, 4822)
    code, _ = api("/offline/travel?scene=0")
    check("back from a normal field is refused", code != 200, code)

    api("/offline/travel?scene=1000"); c.read()
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=1, channel_label=1, not_in_scene=True))
    check("travel to the stage (1000)", r["ChangeSceneChannelRsp"].scene_id == 1000, r["ChangeSceneChannelRsp"])
    c.close(); time.sleep(1)
    c = Client(); l = c.login()
    check("the next login is in the normal field", l.scene_id == 1 and save()["SceneId"] == 1, l.scene_id)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=2, channel_label=1))
    check("normal scene changes are not affected", r["ChangeSceneChannelRsp"].scene_id == 2, r["ChangeSceneChannelRsp"])
    baks = [f for d, _, fs in os.walk(home) if d.endswith("field_travel_backups") for f in fs]
    check("the save was backed up before each travel", len(baks) == 6, baks)
    c.close()
finally:
    srv.terminate(); srv.wait(10)

print(f"{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
