"""Feature tests for generated accounts (simulated game client against OverFieldOffline.exe).

new player (live-game flow) -> tutorial scene 100 -> mechanism quest -> TutorialReq 9 -> home 9999
-> open/my channels + decorations + furniture -> pseudo purchase -> gacha -> banner period switch -> relogin
"""
import json, os, socket, subprocess, sys, tempfile, time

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

    def call(self, msg, wait=1.5):
        self.pid += 1
        self.s.sendall(P.encode(msg, packet_id=self.pid, seq_id=self.pid))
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
        allm = {}
        for pk, _ in got: allm.setdefault(pk.name, []).append(pk.decode())
        return {pk.name: pk.decode() for pk, _ in got} | {"_order": [pk.name for pk, _ in got], "_all": allm}

    def close(self): self.s.close()


home = tempfile.mkdtemp(prefix="offeat_")
env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
json.dump({"GameDir": home}, open(os.path.join(home, "config.json"), "w"))  # no launcher needed
run = lambda *a: subprocess.run([EXE, *a], env=env, capture_output=True)
run("status")  # creates save.json (UID)
run("grant", "110", "20")  # gacha tickets for the gacha test

def start():
    p = subprocess.Popen([EXE, "run"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    wait_port(11001); return p

p = start()
try:
    c = Client()
    r = c.call(P.new("VerifyLoginTokenReq", account_type=16666, sdkUid="1", login_token="t"))
    uid = r["VerifyLoginTokenRsp"].user_id
    check("UID is 9 digits", 100_000_000 <= uid <= 999_999_999, uid)
    r = c.call(P.new("PlayerLoginReq"))
    lg = r["PlayerLoginRsp"]
    check("new player starts in tutorial scene 100 with initial name", lg.scene_id == 100 and lg.player_name == "旅人", f"{lg.scene_id} '{lg.player_name}'")
    r = c.call(P.new("PlayerMainDataReq"))
    md = r["PlayerMainDataRsp"]
    check("only Fei (101001), team (101001,0,0)", [x.characterId for x in md.characters] == [101001] and md.team.char1 == 101001 and md.team.char2 == 0)
    check("player_id == player_label == UID", md.player_id == uid and md.player_label == uid)
    qids = sorted(q.questId for q in md.quest_detail.quests if q.questId)  # pass missions (questId 0) excluded
    check("8 initial tutorial quests", len(qids) == 8 and 910121 in qids, qids)
    pack = r["PackNotice"]
    outfits = [d for d in pack.items if d.mainItem.HasField("outfit")]
    check("outfits carry an unlocked dye scheme", outfits and all(len(d.mainItem.outfit.dyeSchemes) == 1 for d in outfits), len(outfits))
    sd = r["SceneDataNotice"].data
    sc = sd.players[0].team.char1
    check("scene 100 player with outfit + dye + born pos", sd.sceneId == 100 and sc.char_id == 101001 and sc.outfitPreset.HasField("clothDyeScheme") and sc.Pos.x != 0)

    r = c.call(P.new("NpcTalkReq", id=9101211, talkType=1))
    qn = r.get("QuestNotice")
    check("mechanism interaction completes quest 910121 (immediate-reward quest -> Finish)", qn and qn.quests[0].questId == 910121 and qn.quests[0].status == 3)
    r = c.call(P.new("TutorialReq", tutorial_id=9, tutorial_name="end"))
    check("TutorialReq 9 -> reward + unlocks + main quest 100011",
          "TutorialRsp" in r and "PlayerUnlockFunctionNotice" in r and r.get("QuestNotice") and r["QuestNotice"].quests[0].questId == 100011, r["_order"])
    un = [f for m in r["_all"].get("PlayerUnlockFunctionNotice", []) for f in m.unlockFunctions]
    # 祈願の樹 has no unlock source in the tables; it opens with the tutorial (不具合 2026-12-11). 外伝 / アルバイト wait
    # for their story quests (101097 / 101132)
    check("new player: the tutorial end opens 祈願の樹 (100000045), not yet 外伝 / アルバイト",
          100000045 in un and 100000042 not in un and 100000030 not in un, un)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999))
    cr = r["ChangeSceneChannelRsp"]; sd = r["SceneDataNotice"].data
    check("leave tutorial -> 9999 open channel 1 (numbered 100001, 2.25)", cr.scene_id == 9999 and cr.channel_id == 100001 and sd.channelId == 100001, (cr.channel_id, sd.channelId))
    decor1 = sorted({d.decor_id for d in sd.roomDecorList})
    check("open channel 1 (real date, no 火锅 event): no room decoration, like the live server (2.20)", decor1 == [], decor1)
    # a scenic spot gives its 写真 (FirstRewardID 201010 is a WorldLevelPool -> 201011 = 10701001..4); they open the 文献
    # collectibles (CollectionItem 10301001.. ItemID). ≤ 2.32 gave nothing (不具合 2026-12-11)
    r = c.call(P.new("FlagBattleStateUpdateReq", battle_id=1001, battle_state=0, mission_type=1))
    pk = {d.mainItem.itemId for m in r["_all"].get("PackNotice", []) for d in m.items}
    check("new player: scenic spot 1001 gives 写真 10701001..10701004 (the 文献 collectibles need them)",
          {10701001, 10701002, 10701003, 10701004} <= pk, (r["_order"], sorted(pk)))
    # GatherRsp.itemLevel = the n-th gather of the item within its ItemLevel rows (1..3), then 0: the client plays Fei's
    # line item × 100 + level (主城采集-向日葵-浅-第1次..3). Always 1 before the fix: the 1st line every time (不具合 2026-12-11)
    lv = []
    for i in range(4):
        r = c.call(P.new("GatherReq", gatherItem={"Index": 700 + i, "Reward": 100100009, "isLucky": False}))
        g = r.get("GatherRsp"); lv.append((g.status, [d.mainItem.itemId for d in g.items], g.itemLevel) if g else None)
    check("new player: sunflower gathers send itemLevel 1, 2, 3, then 0 (Fei's 1st / 2nd / 3rd line once each)",
          [x[2] for x in lv if x] == [1, 2, 3, 0] and all(x[1] == [20100009] for x in lv if x), lv)
    r = c.call(P.new("ChangeNickNameReq", nickName="テスト旅人"))
    check("name set", r["ChangeNickNameRsp"].nickName == "テスト旅人")

    # 花火大会 (0.5.0.1): the control API / GUI start the show in ロータ after turning the in-game clock to night (20:00):
    # ServerSceneSyncDataNotice (tod) then FireworksStartNotice {id, 900 s, start = the client's server clock}; a player
    # entering ロータ during the show gets it in SceneData.fireworksInfo (the client plays from now - start)
    import urllib.request
    resp = json.load(urllib.request.urlopen("http://127.0.0.1:18881/offline/fireworks?id=10005", timeout=5))
    got = c.call(P.new("PlayerPingReq", client_time_ms=int(time.time() * 1000)))
    fs = got.get("FireworksStartNotice")
    tods = [m for m in got["_all"].get("ServerSceneSyncDataNotice", [])]
    order = got["_order"]
    check("fireworks: control API sends night (tod 20:00..20:59) then FireworksStartNotice 10005, 900 s, start = now + 3 s (slot 0 is not skipped)",
          resp["status"] and fs is not None and fs.fireworksInfo.fireworksId == 10005 and fs.fireworksInfo.fireworksDurationTime == 900
          and 0 < fs.fireworksInfo.fireworksStartTime - time.time() <= 4 and "ServerSceneSyncDataNotice" in order
          and order.index("ServerSceneSyncDataNotice") < order.index("FireworksStartNotice"), (resp, order, fs))
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999))
    fi = r["SceneDataNotice"].data.fireworksInfo
    check("fireworks: entering ロータ during the show -> SceneData.fireworksInfo (same show)", fi.fireworksId == 10005 and fi.fireworksDurationTime == 900, fi)
    # the night is held for the whole show: 20:00 is sent again every 5 s (the client takes a server time behind its own)
    time.sleep(6)
    got = c.call(P.new("PlayerPingReq", client_time_ms=int(time.time() * 1000)))
    tods = [d.tod_time for m in got["_all"].get("ServerSceneSyncDataNotice", []) for x in m.data for d in x.serverData if d.tod_time]
    check("fireworks: the night is sent again during the show (tod back to 20:00)", tods and all(72000 <= t < 72000 + 48 * 3 for t in tods), (got["_order"], tods))

    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=2))
    d2 = sorted({d.decor_id for d in r["SceneDataNotice"].data.roomDecorList})
    check("open channel 2: the 火锅 furniture only if its event date is on (else none)", d2 in ([], [5050998]), d2)
    r = c.call(P.new("PlaceFurnitureReq", furnitureItemId=5044121, pos=P.new("Vector3", x=100), furnitureId=111))
    r = c.call(P.new("PlaceFurnitureReq", furnitureItemId=5045001, pos=P.new("Vector3", x=200), furnitureId=222))
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=2))
    og = r["SceneDataNotice"].data.sceneGardenData
    check("open channel keeps only one of my furniture", list(og.otherPlayerFurnitureInfoMap.keys()) == [222], list(og.otherPlayerFurnitureInfoMap.keys()))

    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=uid))
    d = r["SceneDataNotice"].data
    check("my channel = UID, no official decor", r["ChangeSceneChannelRsp"].channel_id == uid and len(d.roomDecorList) == 0)
    for i in range(3):
        c.call(P.new("PlaceFurnitureReq", furnitureItemId=5044121 + (i % 2), pos=P.new("Vector3", x=i * 50), furnitureId=1000 + i))
    r = c.call(P.new("SetRoomDecorReq", decor_list=[P.new("RoomDecorData", decor_id=5050998, pos_id=1, item_id=5050998)]))
    check("my channel room decor saved", r.get("RoomDecorNotice") and r["RoomDecorNotice"].decor_list[0].decor_id == 5050998)
    r = c.call(P.new("ChangeSceneChannelReq", scene_id=9999, channel_label=uid))
    g = r["SceneDataNotice"].data.sceneGardenData
    check("my channel furniture persisted", len(g.gardenFurnitureInfoMap) == 3, len(g.gardenFurnitureInfoMap))

    r = c.call(P.new("ShopInfoReq", shopId=100))
    check("recharge shop grids", len(r["ShopInfoRsp"].grids) >= 1, len(r["ShopInfoRsp"].grids))
    r = c.call(P.new("CreatePayOrderReq", shopId=100, gridId=1))
    psn = r.get("PaySendGoodsNotice")
    got = {d.mainItem.itemId: d.mainItem.baseItem.num for d in psn.items} if psn else {}
    check("pseudo purchase delivers goods (no payment)", r["CreatePayOrderRsp"].status == 1 and got.get(108, 0) >= 60 and "PackNotice" in r, got)
    rota = [d.mainItem.baseItem.num for d in r["PackNotice"].items if d.mainItem.itemId == 119] if "PackNotice" in r else []
    check("charge also gives ROTAポイント 119 = price × 10 (6.00 -> 6000), in the bag only (not in the purchase result)", rota == [6000] and 119 not in got, (rota, got))

    r = c.call(P.new("GachaListReq"))
    ids = [g.gachaId for g in r["GachaListRsp"].gachas]
    check("gacha list: permanent banners + current limited", 1000 in ids and 2000 in ids and any(3000 <= i < 4000 or 103000 <= i < 104000 for i in ids), ids)
    lim = next(i for i in ids if 3000 <= i < 4000 or 103000 <= i < 104000)
    r = c.call(P.new("GachaReq", gachaId=lim, isSingle=False))
    gr = r["GachaRsp"]
    check("10-pull with tickets", gr.status == 1 and len(gr.items) == 10 and "PackNotice" in r, [d.mainItem.itemId for d in gr.items])
    check("gacha cards: item ID (not instance) for posters, rank 3-4 (recording)", all(d.extraQuality >= 3 and (not d.mainItem.HasField("poster") or d.mainItem.itemId == d.mainItem.poster.posterId) for d in gr.items),
          [(d.mainItem.itemId, d.extraQuality) for d in gr.items])
    r = c.call(P.new("GachaRecordReq", gachaId=lim, page=1))
    check("gacha history", len(r["GachaRecordRsp"].records) == 5 and r["GachaRecordRsp"].totalPage == 2)
    c.close()
finally:
    p.kill(); p.wait()

run("banner", "3000")
p = start()
try:
    c = Client()
    c.call(P.new("VerifyLoginTokenReq")); lg = c.call(P.new("PlayerLoginReq"))["PlayerLoginRsp"]
    check("relogin: tutorial done -> home, name kept", lg.scene_id == 9999 and lg.player_name == "テスト旅人", f"{lg.scene_id} {lg.player_name}")
    md = c.call(P.new("PlayerMainDataReq"))["PlayerMainDataRsp"]
    # client clock = UtcNow + login bias (real, ~0) overwritten by player_time_offset (DateTimeUtils.SetServerTimeBiasSecond) + ping bias (real, ~0)
    check("login server_time is the real clock (no double offset)", abs(lg.server_time_ms / 1000 - time.time()) < 60, lg.server_time_ms)
    ts = time.strftime("%Y-%m-%d", time.localtime(time.time() + md.player_time_offset))
    check("banner switch moves client clock (player_time_offset) into 2025-11 window", ts.startswith("2025-11"), ts)
    ids = [g.gachaId for g in c.call(P.new("GachaListReq"))["GachaListRsp"].gachas]
    check("past limited banner 3000 listed", 3000 in ids, ids)
    check("characters from gacha kept", len(md.characters) >= 1, [x.characterId for x in md.characters])
    c.close()
finally:
    p.kill(); p.wait()

# ---------------------------------------------------------------- 衣装ガチャ 4000 (募集説明の基礎確率: 衣装 2 %, 家具 50 %, 金 4 %, 紫 35 %, 染色剤 9 %)
DYE_POOL = {401}
DATED = {4200071, 4200072, 4200073}  # dated outfits of pool 40004 (2025-11): wishlist only in their period
run("banner", "0")
run("grant", "107", str(3600 * 60))
p = start()
try:
    c = Client(); c.call(P.new("VerifyLoginTokenReq")); c.call(P.new("PlayerLoginReq")); c.call(P.new("PlayerMainDataReq"))
    got = []
    w = c.call(P.new("OptionalUpPoolItemReq", gacha_id=4000, item_id=4200071)).get("OptionalUpPoolItemRsp")
    check("衣装ガチャ: 期間外の品はウィッシュリストに入れられない", w is not None and w.status != 1, w and w.status)
    for _ in range(60):
        g = c.call(P.new("GachaReq", gachaId=4000, isSingle=False)).get("GachaRsp")
        if g and g.status == 1: got += [(d.mainItem.itemId, d.extraQuality) for d in g.items]
    dye = sum(1 for i, _ in got if i in DYE_POOL)
    tiers = {q: sum(1 for _, x in got if x == q) for q in (1, 2, 3, 4)}
    print("outfit tiers", tiers, "dye", dye)
    check("衣装ガチャ: 10 連 60 回で 600 品", len(got) == 600, len(got))
    check("衣装ガチャ: 染色剤はおよそ 9 %（600 回で 25〜90 個）", 25 <= dye <= 90, (dye, tiers))
    # 金と衣装：基礎 6 % ＋ 10 連ごとに衣装 1 着の保証（2.31、募集説明）→ 60 回で衣装は 60 以上
    check("衣装ガチャ: 家具およそ 50 %・紫およそ 35 %・金と衣装は 6 % ＋ 10 連ごとの衣装保証", 240 <= tiers.get(2, 0) <= 350 and 150 <= tiers.get(3, 0) <= 260 and 60 <= tiers.get(4, 0) <= 115, tiers)
    outfits = [i for i, _ in got if 4000000 <= i < 5000000]
    check("衣装ガチャ: 10 連ごとに衣装が 1 着以上（60 回で 60 以上）", len(outfits) >= 60, len(outfits))
    c.close()
finally:
    p.kill(); p.wait()

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
