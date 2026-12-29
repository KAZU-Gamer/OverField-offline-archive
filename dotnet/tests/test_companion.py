"""同行キャラ (仕様書 §85): a second character beside the player, seen by the client as another player of the channel, for the
two-player actions. The messages are compared with the form of the recordings of 2026-12 (ENTER / LEAVE, position samples,
the invitation with a 60 s limit). Runs against dist/OverFieldOffline.exe; the buttons of the tool use the same functions as
the control API. The ground heights come from the installed game and are skipped without it.
"""
import json, math, os, time, urllib.error, urllib.parse, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(HERE, "test_world.py"), encoding="utf-8").read()
exec(src[:src.index("def quests(r):")])  # helpers: check, Client, make_home, start, login, run, save

def stop(p):
    p.terminate()
    try: p.wait(5)
    except Exception: p.kill()

SOFA, SID = 5042703, 777000111  # a piece of furniture with two seats back to back
CAR, HORSE, NOCAR = 1009001, 1009005, 1009002  # two seats for others, none, not owned
def edit_save(fn):
    path = os.path.join(home, "data", "save.json")
    d = json.load(open(path, encoding="utf-8")); fn(d)
    json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)

def api(**q):
    try:
        with urllib.request.urlopen("http://127.0.0.1:18881/offline/companion?" + urllib.parse.urlencode(q), timeout=5) as r: return json.loads(r.read())
    except urllib.error.HTTPError as e: return {"error": e.code, "text": e.read().decode("utf-8", "replace")}

class Game(Client):
    """Reports its position like the client (twice a second here) and keeps everything received."""
    def __init__(self): super().__init__(); self.who = 1; self.x, self.y, self.z, self.yaw = 0, 0, 0, 0; self.log = []
    def feed(self, wait):
        end = time.time() + wait; self.s.settimeout(0.05)
        while time.time() < end:
            try: data = self.s.recv(1 << 20)
            except TimeoutError: continue
            if not data: break
            self.log += [(pk.name, pk.decode()) for pk, _ in self.fr.feed(data)]
    def send(self, msg): self.pid += 1; self.s.sendall(P.encode(msg, packet_id=self.pid, seq_id=self.pid))
    def at(self, x=None, z=None, yaw=None, y=None, wait=0.0):
        self.x = self.x if x is None else x; self.z = self.z if z is None else z; self.y = self.y if y is None else y; self.yaw = self.yaw if yaw is None else yaw
        pos, rot = P.new("Vector3", x=self.x, y=self.y, z=self.z), P.new("Vector3", y=self.yaw * 100)
        f = P.new("SyncRecorderProperty", syncType=1, pos=pos, rot=rot, animeIsGrounded=True, animeInputSpeed=4.5)
        rec = P.new("CharacterRecorderData", charId=self.who, dataLst=[f], pos=pos, rot=rot)
        self.send(P.new("PlayerSceneRecordReq", data=P.new("PlayerRecorderData", charRecorderDataLst=[rec]))); self.feed(wait)
    def take(self, name, wait=4.0, ok=lambda m: True):
        """The next message of this name (older ones are dropped)."""
        end = time.time() + wait
        while True:
            for i, (n, m) in enumerate(self.log):
                if n == name and ok(m): del self.log[:i + 1]; return m
            if time.time() >= end: return None
            self.feed(0.1)
    def frames(self):
        return [f for n, m in self.log if n == "PlayerSceneSyncDataNotice" for d in m.data for r in d.data for c in r.charRecorderDataLst for f in c.dataLst]

ENTER, LEAVE, EQUIP = 1, 2, P.new("SceneServerData").DESCRIPTOR.fields_by_name["action_type"].enum_type.values_by_name["SceneActionType_UPDATE_EQUIP"].number
FASHION = 4  # SceneActionType_UPDATE_FASHION
def act(m): return m.data[0].serverData[0] if m else None
def enters(kind): return lambda m: m.data and m.data[0].serverData[0].action_type == kind
def last_look(c):
    """The clothes of the latest UPDATE_FASHION (changes in a row each send one)."""
    c.feed(0.7); return [act(m) for n, m in c.log if n == "ServerSceneSyncDataNotice" and enters(FASHION)(m)][-1].player.team.char1.outfitPreset
def dist(s, g): return math.hypot(s["x"] - g.x, s["z"] - g.z)

FEMALE, MALE, HAT, NOTOWNED, OTHERS, CUSHION = 4200203, 4100013, 4200021, 4200541, 4011022, 4645004  # clothes of either sex, hats, the hair of another character
def prepare(d):
    d.update(TutorialDone=True, SceneId=9999)
    d["MyFurniture"] = [dict(Id=SID, ItemId=SOFA, Pos=dict(X=8300, Y=0, Z=8000), Rot=dict(X=0, Y=9000, Z=0), Layer=0)]
    d["Outfits"] = sorted(set(d["Outfits"]) | {FEMALE, MALE, HAT, OTHERS, CUSHION})
    d["Weapons"] += [dict(Instance=990001, WeaponId=CAR), dict(Instance=990002, WeaponId=HORSE)]
    own = d["Characters"][0]["Cloth"]
    d["Ext"]["Dyes"] = {f"{FEMALE}:1": [dict(Pos=0, R=10, G=20, B=30)], f"{own}:0": [dict(Pos=0, R=1, G=2, B=3)]}
p = start(); c = Client(); login(c); save(); c.close(); stop(p)  # the first login makes the characters
edit_save(prepare)
p = start()
try:
    check("ログイン前は使えない", "error" in api(do="state"))
    c = Game(); login(c); sv = save(); uid = sv["UserId"]; ch = sv["Characters"][0]["Id"]
    c.at(1000, 2000, 90, 50, wait=0.5)
    check("呼び出す前の操作は断る", "error" in api(do="follow") and "error" in api(do="summon", char=999999))

    # ---------------- 表示
    api(do="summon", char=ch); e = c.take("ServerSceneSyncDataNotice", ok=enters(ENTER)); q = act(e)
    cid = q.player.player_id if q else 0
    c1 = q.player.team.char1 if q else None
    check("呼び出し: 別のプレイヤーとして、選んだキャラクターが今の衣装で現れる",
          q and cid not in (0, uid) and e.data[0].player_id == cid and c1.char_id == ch and c1.outfitPreset.clothes == sv["Characters"][0]["Cloth"] and q.player.player_name, q)
    check("呼び出し: 正面 1.3 m に、向かい合って立つ", c1 and (c1.Pos.x, c1.Pos.y, c1.Pos.z, c1.Rot.y) == (1130, 50, 2000, 27000), c1 and (c1.Pos, c1.Rot))
    c.log.clear(); c.feed(1.2); f = c.frames()
    check("立っている間: 動きのない標本を 1 秒に約 8 個送る", 6 <= len(f) <= 12 and all(x.isStatic and x.syncType == 1 for x in f), len(f))
    i = c.call(P.new("OtherPlayerInfoReq", playerId=cid)).get("OtherPlayerInfoRsp")
    check("相手の情報: 名前とキャラクターを返す", i and i.status == 1 and i.otherInfo.playerId == cid and i.otherInfo.characterId == ch and i.otherInfo.nickName, i)

    # ---------------- ついてくる
    c.log.clear()
    for k in range(1, 21): c.at(1000, 2000 + 50 * k, 0, wait=0.12)
    for k in range(1, 9): c.at(1000 + 50 * k, 3000, 90, wait=0.12)
    c.feed(3); s = api(); f = [x for x in c.frames() if not x.isStatic]
    pts = [(x.pos.x, x.pos.z) for x in f]; hop = max(math.dist(a, b) for a, b in zip(pts, pts[1:]))
    check("ついてくる: 歩いて近づき、1.5 m ほどで止まる", 100 <= dist(s, c) <= 240 and len(f) > 8 and hop < 130, (dist(s, c), len(f), hop))
    check("ついてくる: 走る動きで進み、最後の標本で止まる", f and f[0].animeInputSpeed > 4 and f[-1].animeInputSpeed == 0 and c.frames()[-1].isStatic, f and f[-1])
    c.log.clear(); c.at(90000, 90000, 0, 700); l = c.take("ServerSceneSyncDataNotice", ok=enters(LEAVE)); e = act(c.take("ServerSceneSyncDataNotice", ok=enters(ENTER)))
    check("離れた場所へ転送: すぐ隣に出し直す", l and e and e.player.team.char1.Pos.z == 90130 and e.player.team.char1.Pos.y == 700, e and e.player.team.char1.Pos)

    # ---------------- 移動の指示
    c.at(5000, 7000, 90, 0, wait=0.3); c.take("ServerSceneSyncDataNotice", ok=enters(ENTER))  # at (5130, 7000)
    api(do="move", deg=90, cm=300); time.sleep(1.3); s = api()  # the player looks east: to the right is south
    check("移動: 自分から見た右へ 3 m 進み、その場で待つ", abs(s["x"] - 5130) < 8 and abs(s["z"] - 6700) < 8 and not s["follow"], s)
    c.at(5000, 7900, wait=1.0); check("その場で待つ: 離れてもついてこない", api()["z"] == s["z"])
    c.at(5000, 7000, wait=0.2); api(do="come"); time.sleep(1.5); s = api()
    check("ここに来る: 1.5 m まで来て、その場で待つ", dist(s, c) <= 175 and not s["follow"], s)
    api(do="turn", deg=360); s = api(); want = math.degrees(math.atan2(5000 - s["x"], 7000 - s["z"])) % 360
    check("こちらを向く", abs(s["yaw"] - want) < 0.1, (s, want))

    # ---------------- エモート
    c.log.clear(); api(do="emote", id=3055); m = c.take("SendActionNotice")
    check("1 人のエモート: 相手の動作として届く（誘いの印なし）", m and m.actionId == 3055 and m.fromPlayerId == cid and not m.multipleNeedCount and not m.endTime, m)
    check("1 人のエモート: 表にない番号と 2 人用の番号は断る", "error" in api(do="emote", id=1) and "error" in api(do="emote", id=10000))

    loop = lambda: [x.animeIsLooping for x in c.frames()]
    def play(act, wait):
        c.log.clear(); api(do="emote", id=act); c.take("SendActionNotice"); c.log.clear(); c.feed(wait); return loop()
    l = play(3110, 6.5); check("繰り返すエモート（5 秒）: 続く間だけ繰り返しの印が付き、終わると消える", 32 <= sum(l) <= 44 and l == sorted(l, reverse=True), l)
    l = play(3275, 3); check("終わりのないエモート: 印が付いたまま", l and all(l), l)
    l = play(1120, 1); check("1 回きりのエモート: 前の繰り返しをやめ、印は付かない", l and not any(l), l)
    play(3275, 0.5); api(do="move", deg=90, cm=50); c.feed(0.3); c.log.clear(); c.feed(1); l = loop(); check("繰り返しの途中で動くと、印が消える", l and not any(l), l)
    c.log.clear(); api(do="emote", id=1030); c.feed(1.5); l = loop(); m = c.take("SendActionNotice", 3, ok=lambda m: m.actionId == 1031)
    c.log.clear(); c.feed(0.8); check("石投げ: 構えたあとに投げる", m and any(l) and not any(loop()), (m, l, loop()))
    check("動きの資料がないエモートは出さない", all("error" in api(do="emote", id=i) for i in (3305, 4520, 4525)))

    api(do="come"); c.feed(1); api(do="follow"); c.log.clear(); c.send(P.new("SendActionReq", actionId=10000))
    r = c.take("SendActionRsp"); m = c.take("SendMultipleActionCompleteNotice")
    check("自分から誘う: 応答の後に、2 人の ID で成立する（始めたのは自分）", r and m and m.status == 1 and m.actionId == 10000 and m.fromPlayerId == uid and list(m.actionPlayerIds) == [uid, cid], m)
    s = api(); check("自分から誘う: 相手は表の距離（0.82 m）に立つ", abs(dist(s, c) - 82.39) < 1, s)
    c.at(5600, 7000, wait=0.2); c.at(6000, 7000, wait=2.5); check("エモートの後、離れるとまたついてくる", dist(api(), c) < 240, api())
    c.log.clear(); c.send(P.new("SendActionReq", actionId=10010)); c.feed(0.3); c.at(6300, 7000); m = c.take("SendMultipleActionCompleteNotice", 2.5)
    check("自分から誘う: 待たずに歩き出したら成立しない", m is None, m)
    api(do="auto", on=0); c.log.clear(); c.send(P.new("SendActionReq", actionId=10000)); m = c.take("SendMultipleActionCompleteNotice", 2.5); api(do="auto", on=1)
    check("自動で参加しない設定では成立しない", m is None, m)
    c.log.clear(); c.send(P.new("ClapReq", movementId=1060)); m = c.take("ClapResultNotice")
    check("ハイタッチ: 2 人の ID で成立する", m and m.status == 1 and m.movementId == 1060 and sorted(m.matchedPlayerIdLst) == sorted([uid, cid]), m)

    c.log.clear(); api(do="invite", id=10023); m = c.take("SendActionNotice", 6)
    c.log.clear(); c.feed(1); check("相手から誘う: 待つ姿勢の間、繰り返しの印が付く", loop() and all(loop()), loop())
    check("相手から誘う: 記録と同じ形（必要 2 人、制限 60 秒）", m and m.actionId == 10023 and m.fromPlayerId == cid and m.multipleNeedCount == 2 and abs(m.endTime - time.time() - 60) < 4, m)
    c.send(P.new("MultipleActionAcceptReq", actionId=10010, fromPlayerId=cid)); r = c.take("MultipleActionAcceptRsp")
    check("相手から誘う: 違う動作では参加できない", r and r.status != 1, r)
    c.send(P.new("MultipleActionAcceptReq", actionId=10023, fromPlayerId=cid)); r = c.take("MultipleActionAcceptRsp"); m = c.take("SendMultipleActionCompleteNotice")
    c.log.clear(); c.feed(1); l = loop(); c.send(P.new("SendActionReq")); c.feed(0.4); c.log.clear(); c.feed(0.8)
    check("顔をこする II: 自分がやめるまで続く", l and all(l) and not any(loop()), (l, loop()))
    check("相手から誘う: 参加すると成立する（始めたのは相手）", r and r.status == 1 and m and m.fromPlayerId == cid and list(m.actionPlayerIds) == [cid, uid], (r, m))
    c.send(P.new("MultipleActionAcceptReq", actionId=10023, fromPlayerId=cid)); r = c.take("MultipleActionAcceptRsp")
    check("相手から誘う: 2 回は参加できない", r and r.status != 1, r)
    check("二輪舞（乗り物が必要）は誘えない", "error" in api(do="invite", id=11000))

    # ---------------- 服装・髪型
    look = api(do="look", char=ch); L = look["parts"]; hair, cloth = sv["Characters"][0]["Hair"], sv["Characters"][0]["Cloth"]
    check("服装: はじめはセーブの今の服装", not look["initial"] and not look["edited"] and L["hair"]["id"] == hair and L["clothes"]["id"] == cloth and L["clothes"]["dyes"] == [0], look)
    check("服装: 選べるのは持っている物だけで、別の性別と、ほかのキャラクターの専用品は出ない",
          FEMALE in L["clothes"]["items"] and MALE not in L["clothes"]["items"] and OTHERS not in L["hair"]["items"] and HAT in L["hat"]["items"] and NOTOWNED not in L["hat"]["items"], (L["hair"], L["clothes"], L["hat"]))
    c.log.clear(); api(do="wear", char=ch, part="clothes", id=FEMALE, dye=1); u = act(c.take("ServerSceneSyncDataNotice", ok=enters(FASHION))); o = u and u.player.team.char1.outfitPreset
    check("服装: 着替えると UPDATE_FASHION で届く（記録と同じ形: キャラクターと服装だけ）", o and u.player.team.char1.char_id == ch and o.clothes == FEMALE and not u.player.team.char1.HasField("Pos") and u.player.player_id == 0, u)
    check("服装: 選んだ染色番号の色が付く", o and o.clothDyeScheme.schemeIndex == 1 and [(x.pos, x.red, x.green, x.blue) for x in o.clothDyeScheme.colors] == [(0, 10, 20, 30)], o)
    api(do="wear", char=ch, part="hat", id=HAT, dye=0); api(do="hide", char=ch, orn=1, braid=0); c.log.clear(); api(do="wear", char=ch, part="hat", id=HAT, dye=0)
    o = last_look(c)
    check("服装: 帽子と、髪飾りを隠す設定", o.hat == HAT and o.hideInfo.hideOrn and not o.hideInfo.hideBraid and o.clothes == FEMALE, o)
    check("服装: 着られない物・持っていない物・開放していない染色番号・髪を外すのは断る", all("error" in api(do="wear", char=ch, part=a, id=b, dye=d) for a, b, d in
          [("clothes", MALE, 0), ("hair", OTHERS, 0), ("hat", NOTOWNED, 0), ("clothes", FEMALE, 2), ("hair", 0, 0), ("hat", FEMALE, 0)]))
    api(do="wear", char=ch, part="hat", id=0, dye=0); check("服装: 帽子は外せる", api(do="look", char=ch)["parts"]["hat"]["id"] == 0)
    c.log.clear(); api(do="initial", char=ch, on=1); o = last_look(c)
    check("服装: 初期は、はじめの服装を元の色で（染色 1 を塗っていても）", o.hair == hair and o.clothes == cloth and not o.clothDyeScheme.colors and not o.hideInfo.hideOrn, o)
    api(do="initial", char=ch, on=0); check("服装: ユーザー設定に戻すと、選んだ服装が残っている", api(do="look", char=ch)["parts"]["clothes"] | {"items": 0} == {"id": FEMALE, "dye": 1, "items": 0, "dyes": [0, 1]})

    # ---------------- 何人でも・キャラクター同士・椅子・直接操作
    seats = json.load(open(os.path.join(HERE, "..", "OverFieldOffline", "Resources", "chairs.json")))
    c.at(20000, 20000, 0, 0, wait=0.6); api(do="stay"); chars = [x["Id"] for x in sv["Characters"]]
    ids = [cid] + [api(do="summon", char=chars[k % len(chars)])["id"] for k in range(1, 12)]
    s = api(); check("何人でも: 12 人を別々の ID で出せる", s["all"] == ids and len(set(ids)) == 12 and uid not in ids, s); c.feed(0.6)
    spots = [(x["x"], x["z"]) for x in (api(who=i) for i in ids[1:])]
    check("何人でも: 重ならない位置に出る", min(math.dist(a, b) for i, a in enumerate(spots) for b in spots[:i]) > 50, spots)
    c.log.clear(); c.feed(1.0); per = [[d.player_id for d in m.data] for n, m in c.log if n == "PlayerSceneSyncDataNotice"]
    check("何人でも: 全員の標本を 1 つの通知にまとめる", per and all(sorted(x) == sorted(ids) for x in per), per[:2])
    c.at(20000, 21500, 0, wait=0.2); c.feed(4); far = [dist(api(who=i), c) for i in ids[1:]]
    check("何人でも: 後ろの人ほど離れて止まり、重ならない", max(far) < 1000 and max(far) - min(far) > 400, far)
    for i in ids[3:]: api(do="dismiss", who=i)
    A, B = ids[1], ids[2]; check("帰す: 選んだ人だけ", api()["all"] == ids[:3], api())

    c.log.clear(); api(do="invite", who=A, id=10000, **{"with": B}); m = c.take("SendActionNotice", 6); n = c.take("SendMultipleActionCompleteNotice", 4)
    check("キャラクター同士: 誘ってから成立する（2 人の ID）", m and m.fromPlayerId == A and m.multipleNeedCount == 2 and n and n.fromPlayerId == A and list(n.actionPlayerIds) == [A, B], (m, n))
    a, b = api(who=A), api(who=B); check("キャラクター同士: 表の距離（0.82 m）で向かい合う", abs(math.hypot(a["x"] - b["x"], a["z"] - b["z"]) - 82.39) < 1 and abs((a["yaw"] - b["yaw"]) % 360 - 180) < 1, (a, b))
    api(do="invite", who=A, id=10023, **{"with": B}); c.take("SendActionNotice", 6)
    c.send(P.new("MultipleActionAcceptReq", actionId=10023, fromPlayerId=A)); r = c.take("MultipleActionAcceptRsp", 1); check("キャラクター同士: 自分は割り込めない", r and r.status != 1, r)
    c.take("SendMultipleActionCompleteNotice", 4)
    def loops(who):
        c.log.clear(); c.feed(0.8); return [f.animeIsLooping for n, m in c.log if n == "PlayerSceneSyncDataNotice" for d in m.data if d.player_id == who for r in d.data for x in r.charRecorderDataLst for f in x.dataLst]
    l = loops(A) + loops(B); api(do="stop", who=B); c.feed(0.4); e = loops(A) + loops(B)
    check("キャラクター同士: 顔をこする II は、片方がやめると 2 人とも終わる", l and all(l) and e and not any(e), (l, e))
    check("キャラクター同士: 自分自身とはできない", "error" in api(do="invite", who=A, id=10000, **{"with": A}))

    check("椅子: 近くになければ断る", "error" in api(do="sit", who=A))
    c.log.clear(); c.send(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=uid)); c.take("SceneDataNotice"); c.at(8000, 8000, 0, 0, wait=0.6)
    want = seats["furniture"][str(SOFA)][0]  # the piece is turned by 90 degrees: x' = z, z' = -x
    at = [(8300 + q[2], q[1], 8000 - q[0], (90 + q[3]) % 360) for q in want]
    c.log.clear(); api(do="sit", who=A); m = c.take("SceneSitChairRsp", 7); s = api(who=A)
    check("椅子: 置いた家具に座る（家具の番号の負の値）", m and m.status == 1 and m.playerId == A and m.chairId == -SID and m.isSit and s["sitting"] and any(math.dist((s["x"], s["y"], s["z"], s["yaw"]), q) < 2 for q in at), (m, s, at))
    c.log.clear(); api(do="sit", who=B, near=A); m2 = c.take("SceneSitChairRsp", 7)
    check("椅子: 相手の近くに座ると、同じ椅子の空いた席になる", m2 and m2.playerId == B and m2.chairId == -SID and m2.seatId != m.seatId, (m, m2))
    c.log.clear(); c.feed(0.8); per = {d.player_id for n, x in c.log if n == "PlayerSceneSyncDataNotice" for d in x.data}
    check("椅子: 座っている間は位置を送らない", per == {cid}, per)
    check("椅子: 満席なら断る", "error" in api(do="sit", who=cid, near=A), api(who=cid))
    c.log.clear(); api(do="emote", who=A, id=1120); m = c.take("SceneSitChairRsp"); n = c.take("SendActionNotice", 3)
    check("椅子: エモートの前に立ち上がる", m and m.playerId == A and not m.isSit and n and n.fromPlayerId == A and not api(who=A)["sitting"], (m, n))
    c.log.clear(); api(do="dismiss", who=B); m = c.take("SceneSitChairRsp"); l = c.take("ServerSceneSyncDataNotice", 3, ok=enters(LEAVE))
    check("椅子: 座ったまま帰すと、立ってからいなくなる", m and not m.isSit and l and l.data[0].player_id == B, (m, l))
    c.send(P.new("SceneSitChairReq", chairId=-SID, seatId=0, isSit=True)); c.take("SceneSitChairRsp"); c.log.clear(); api(do="come", who=A); c.feed(1.5); c.log.clear(); api(do="sit", who=A); m = c.take("SceneSitChairRsp", 7)
    check("椅子: 自分が座っている席は選ばない", m and (m.chairId, m.seatId) == (-SID, 1), m)
    c.send(P.new("SceneSitChairReq", chairId=-SID, seatId=0)); api(do="stop", who=A); c.feed(1.5)

    api(do="turn", who=A, deg=360); s = api(who=A); c.log.clear()
    for _ in range(5): api(do="steer", who=A, f=1, t=0, run=1); c.feed(0.2)
    api(do="steer", who=A, f=0, t=0); c.feed(0.5); e = api(who=A); d = math.hypot(e["x"] - s["x"], e["z"] - s["z"]); h = math.radians(s["yaw"])
    ok = d > 1 and math.hypot(e["x"] - s["x"] - d * math.sin(h), e["z"] - s["z"] - d * math.cos(h)) < 5
    check("直接操作: 向いている方へダッシュし、離すと止まる", 400 < d < 900 and ok and not e["follow"] and c.frames()[-1].isStatic, (s, e, d))
    for _ in range(3): api(do="steer", who=A, f=0, t=1); c.feed(0.2)
    api(do="steer", who=A, f=0, t=0); s = api(who=A); check("直接操作: 右を向く（位置は変わらない）", 40 < (s["yaw"] - e["yaw"]) % 360 < 160 and s["x"] == e["x"], (e, s))
    api(do="steer", who=A, f=-1, t=0); c.feed(1.2); e = api(who=A); check("直接操作: 後ろは振り返って進み、合図が途切れると止まる", abs((e["yaw"] - s["yaw"]) % 360 - 180) < 1 and math.hypot(e["x"] - s["x"], e["z"] - s["z"]) < 500 and e["state"] != "操作しています", (s, e))

    # ---------------- 乗り物・衣装の椅子
    chars_of = {A: chars[1 % len(chars)]}
    who = lambda m: {d.player_id for d in m.data}
    def sent(name): return [m for n, m in c.log if n == name]
    B = api(do="summon", char=chars[2 % len(chars)])["id"]; c.at(8000, 12000, 0, 0, wait=0.4)
    for i in (cid, A, B): api(do="come", who=i)
    c.feed(4)
    check("乗り物: 自分が乗っていないと断る", "error" in api(do="ride", who=A))
    c.who = ch; tool = lambda inst: c.call(P.new("CharacterGatherWeaponUpdateReq", character_id=ch, weapon_id=inst)).get("CharacterGatherWeaponUpdateRsp")
    tool(990002); check("乗り物: ほかの人の席がない乗り物は断る", "error" in api(do="ride", who=A))
    tool(990001); c.log.clear(); api(do="ride", who=A); m = c.take("SceneSitVehicleRsp", 7); api(do="ride", who=B); n = c.take("SceneSitVehicleRsp", 7)
    check("乗り物: 自分の乗り物の空いた席に乗る（席は持ち主の ID で示す）", m and n and [(x.status, x.playerId, x.chairId, x.seatId, x.isSit) for x in (m, n)] == [(1, A, uid, 0, True), (1, B, uid, 1, True)], (m, n))
    check("乗り物: 満席なら断る", "error" in api(do="ride", who=cid), api(who=cid))
    c.log.clear()
    for k in range(1, 9): c.at(8000, 12000 + 150 * k, 0, wait=0.12)
    c.feed(0.5); s = api(who=A); ids_ = set().union(*[who(m) for m in sent("PlayerSceneSyncDataNotice")])
    check("乗り物: 走っても席にいる（位置は送らない）", s["riding"] == uid and math.dist((s["x"], s["z"]), (8050, 13200 - 114)) < 3 and not {A, B} & ids_, (s, ids_))
    c.log.clear(); api(do="stop", who=A); m = c.take("SceneSitVehicleRsp"); c.feed(1.6); s = api(who=A)
    check("乗り物: 降りると横に立つ", m and m.playerId == A and not m.isSit and not s["riding"] and math.dist((s["x"], s["z"]), (8250, 13200 - 114)) < 250, (m, s))
    c.log.clear(); c.send(P.new("CharacterGatherWeaponUpdateReq", character_id=ch)); m = c.take("SceneSitVehicleRsp"); check("乗り物: 自分が降りると、乗っていたキャラクターも降りる", m and m.playerId == B and not m.isSit and not api(who=B)["riding"], m)
    c.feed(1.5)

    check("運転: 持っていない乗り物は断る", "error" in api(do="drive", who=A, id=NOCAR) and "error" in api(do="drive", who=A, id=5))
    c.log.clear(); api(do="drive", who=A, id=CAR); e = act(c.take("ServerSceneSyncDataNotice", ok=enters(EQUIP))); u = e and e.player.team.char1
    check("運転: 記録と同じ形で乗り物を出す（UPDATE_EQUIP）", u and e.player.vehicle_item_id == CAR and u.gatherWeapon == CAR and u.char_id == chars_of[A] and u.weaponId and not u.HasField("outfitPreset") and api(who=A)["vehicle"] == CAR, e)
    api(do="turn", who=A, deg=360); s = api(who=A); c.log.clear()
    c.send(P.new("SceneSitVehicleReq", chairId=A, seatId=0, isSit=True)); r = c.take("SceneSitVehicleRsp")
    check("運転: 自分がその席に乗れる", r and (r.status, r.playerId, r.chairId, r.seatId, r.isSit) == (1, uid, A, 0, True), r)
    c.log.clear(); api(do="ride", who=B, **{"with": A}); m = c.take("SceneSitVehicleRsp", 7)
    check("運転: ほかのキャラクターは、残った席に乗る", m and (m.playerId, m.chairId, m.seatId, m.isSit) == (B, A, 1, True), m)
    c.log.clear()
    for _ in range(10): api(do="steer", who=A, f=1, t=0); c.feed(0.2)
    api(do="steer", who=A, f=0, t=0); c.feed(0.5); e = api(who=A); d = math.hypot(e["x"] - s["x"], e["z"] - s["z"]); f = [x for x in c.frames() if x.animeInputSpeed > 5.8]
    check("運転: 乗り物の速さで走る（5.85 m/秒）", 900 < d < 1500 and f and abs(f[0].animeInputSpeed - 5.85) < 0.01 and not any(enters(LEAVE)(m) and m.data[0].player_id == A for m in sent("ServerSceneSyncDataNotice")), (d, f and f[0]))
    s = api(who=B); check("運転: 乗せた人も一緒に進む", s["riding"] == A and math.dist((s["x"], s["z"]), (e["x"], e["z"])) < 130, (s, e))
    c.log.clear(); api(do="emote", who=A, id=1120); c.feed(1.2); seq = [n for n, m in c.log if n in ("SceneSitVehicleRsp", "SendActionNotice") or n == "ServerSceneSyncDataNotice" and enters(EQUIP)(m)]
    e = act(next((m for n, m in c.log if n == "ServerSceneSyncDataNotice" and enters(EQUIP)(m)), None))
    check("運転: エモートの前に、乗せた人を降ろしてから自分も降りる", seq == ["SceneSitVehicleRsp", "ServerSceneSyncDataNotice", "SendActionNotice"] and not e.player.vehicle_item_id and not e.player.team.char1.gatherWeapon and not api(who=A)["vehicle"], (seq, e))
    c.send(P.new("SceneSitVehicleReq", chairId=A, seatId=0)); c.at(8000, 16000, 0, wait=0.5)

    api(do="wear", char=chars_of[A], part="pelvis", id=CUSHION, dye=0); api(do="come", who=A); api(do="come", who=B); c.feed(9); a = api(who=A)
    c.log.clear(); api(do="sit", who=B, near=A); m = c.take("SceneSitChairRsp", 7); s = api(who=B); h = math.radians(a["yaw"])
    check("衣装の椅子: 身に着けた人の後ろに、反対を向いて座る（番号は記録と同じ形）", m and m.playerId == B and m.isSit and (m.chairId, m.seatId) == (100000000000 + A * 1000 + 22, 0)
          and math.dist((s["x"], s["y"], s["z"]), (a["x"] - 119 * math.sin(h), a["y"] + 32, a["z"] - 119 * math.cos(h))) < 3 and abs((s["yaw"] - a["yaw"]) % 360 - 180) < 1, (m, s, a))
    c.log.clear(); api(do="move", who=A, deg=0, cm=300); c.feed(2); a, was, s = api(who=A), a, api(who=B); h = math.radians(a["yaw"])
    check("衣装の椅子: 身に着けた人が歩くと、座ったまま運ばれる", math.dist((a["x"], a["z"]), (was["x"], was["z"])) > 200 and s["sitting"] and not sent("SceneSitChairRsp") and B not in set().union(*[who(m) for m in sent("PlayerSceneSyncDataNotice")])
          and math.dist((s["x"], s["z"]), (a["x"] - 119 * math.sin(h), a["z"] - 119 * math.cos(h))) < 3, (s, a, was))
    c.log.clear(); api(do="wear", char=chars_of[A], part="pelvis", id=0, dye=0); c.feed(1)
    seq = [n for n, m in c.log if n == "SceneSitChairRsp" or n == "ServerSceneSyncDataNotice" and enters(FASHION)(m) and m.data[0].player_id == A]
    check("衣装の椅子: 外す前に立たせ、外した後は座れない", seq == ["SceneSitChairRsp", "ServerSceneSyncDataNotice"] and "error" in api(do="sit", who=B, near=A), seq)

    c.call(P.new("OutfitPresetUpdateReq", charId=ch, preset=P.new("OutfitPreset", presetIndex=0, hair=hair, clothes=cloth, pendPelvis=CUSHION)))
    c.at(8000, 16000, 0, wait=0.3); api(do="come", who=B); c.feed(2); c.log.clear(); api(do="sit", who=B, near=0); m = c.take("SceneSitChairRsp", 7)
    check("衣装の椅子: 自分が身に着けた椅子に座る", m and m.playerId == B and m.isSit and m.chairId == 100000000000 + uid * 1000 + 22, m)
    c.log.clear(); 
    for k in range(1, 9): c.at(8000, 16000 + 100 * k, 0, wait=0.12)
    c.feed(0.5); s = api(who=B); check("衣装の椅子: 自分が走っても、座ったまま運ばれる", s["sitting"] and not sent("SceneSitChairRsp") and math.dist((s["x"], s["z"]), (8000, 16800 - 119)) < 3, s)
    c.log.clear(); api(do="stop", who=B); m = c.take("SceneSitChairRsp"); s = api(who=B); check("衣装の椅子: 立つと、その場所の後ろに立つ", m and m.playerId == B and not m.isSit and math.dist((s["x"], s["y"], s["z"]), (8000, 0, 16800 - 160)) < 3, (m, s))
    api(do="wear", char=chars_of[A], part="pelvis", id=CUSHION, dye=0); api(do="stay", who=A); c.feed(1.5); a = api(who=A)
    c.send(P.new("SceneSitChairReq", chairId=100000000000 + A * 1000 + 22, seatId=0, isSit=True)); c.feed(0.4); c.log.clear()
    api(do="move", who=A, deg=0, cm=300); api(do="move", who=A, deg=0, cm=300); c.feed(2.5); s = api(who=A)
    check("衣装の椅子: 自分がキャラクターの椅子に座って運ばれても、キャラクターは呼び戻されない", math.dist((a["x"], a["z"]), (s["x"], s["z"])) > 200 and not any(enters(LEAVE)(m) for m in sent("ServerSceneSyncDataNotice")), (a, s))
    c.send(P.new("SceneSitChairReq", chairId=100000000000 + A * 1000 + 22, seatId=0)); c.at(8000, 16800, 0, wait=0.4)
    c.feed(1.5); api(do="drive", who=cid, id=HORSE); api(do="dismiss", who=A); api(do="dismiss", who=B); api(do="follow")

    # ---------------- 場面の切り替え・ログインし直し
    c.log.clear(); c.send(P.new("ChangeSceneChannelReq", scene_id=1)); d = c.take("SceneDataNotice")
    ids = [x.player_id for x in d.data.players] if d else []
    check("別のフィールドへ: 一緒に移る", ids == [uid, cid] and not api()["present"], ids)
    check("別のフィールドへ: 乗り物に乗ったまま", d and d.data.players[1].vehicle_item_id == HORSE and d.data.players[1].team.char1.gatherWeapon == HORSE and not d.data.players[0].vehicle_item_id)
    c.at(5000, 5000, 0, 100, wait=0.5); check("別のフィールドへ: 位置が届いたら動き始める", api()["present"] and dist(api(), c) < 240, api())
    c.close(); time.sleep(1.0); c = Game(); d = login(c).get("SceneDataNotice")
    check("ログインし直しても残る", d and [x.player_id for x in d.data.players] == [uid, cid], d and [x.player_id for x in d.data.players])
    c.at(5000, 5000, 0, 100, wait=0.3); c.log.clear(); api(do="dismiss"); l = act(c.take("ServerSceneSyncDataNotice", ok=enters(LEAVE)))
    c.log.clear(); c.feed(0.8); check("帰す: いなくなり、何も送らない", l and not l.HasField("player") and not c.frames() and not api()["active"], l)
    after = save(); check("セーブのキャラクターは変わらない", [x["Id"] for x in after["Characters"]] == [x["Id"] for x in sv["Characters"]] and after["Team"] == sv["Team"])
    c.close()
finally:
    stop(p)

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
