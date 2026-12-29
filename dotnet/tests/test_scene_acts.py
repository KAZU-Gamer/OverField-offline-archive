"""2026-12-23 (仕様書 §84): black as a dye colour, the mail for unclaimed 祈願クエスト, and the acts in the scene answered from the
client's own handlers: a score played, a seat of a vehicle, a two-player act, the garden closed, hidden hair parts.
Runs against dist/OverFieldOffline.exe.
"""
import json, os, time

HERE = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(HERE, "test_world.py"), encoding="utf-8").read()
exec(src[:src.index("def quests(r):")])  # helpers: check, Client, make_home, start, login, run, save

def stop(p):
    p.terminate()
    try: p.wait(5)
    except Exception: p.kill()

def edit_save(fn):
    path = os.path.join(home, "data", "save.json")
    d = json.load(open(path, encoding="utf-8")); fn(d)
    json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)

run("grant", "401", "20"); run("grant", "102", "300")
edit_save(lambda d: d.update(TutorialDone=True))
p = start()
try:
    c = Client(); login(c)
    sv = save(); uid = sv["UserId"]; ch = sv["Characters"][0]; outfit = ch.get("Hair") or ch.get("Cloth")

    # ---------------- 染色: black
    c.call(P.new("OutfitColorantSelectReq", outfitId=outfit, colorantItemId=401))
    def dye(**k): return c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=1, schemeIndex=0, uvy=0.45, **k)).get("OutfitDyeRsp")
    rgb = lambda r: (r.posColor.red, r.posColor.green, r.posColor.blue)
    have = lambda i: save()["Items"].get(str(i), 0)
    n102, n401, cnt = have(102), have(401), save()["Ext"].get("DyeCount", 0)
    b = [dye(specifyColor={"pos": 1}) for _ in range(2)]
    check("染色: 黒（0,0,0）を指定すると黒になる", all(r and r.status == 1 and rgb(r) == (0, 0, 0) for r in b), b)
    check("染色: 黒の指定も 1 回に晶石 100 と染料 1 を使い、保証の回数は増えない",
          have(102) == n102 - 200 and have(401) == n401 - 2 and save()["Ext"].get("DyeCount", 0) == cnt, (n102, have(102), n401, have(401)))
    c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=0, pos=1, isSaveDyeResult=True))
    kept = [x for x in save()["Ext"]["Dyes"][f"{outfit}:0"] if x.get("Pos") == 1]
    check("染色: 黒が保存される", kept and not (kept[0].get("R") or kept[0].get("G") or kept[0].get("B")), kept)
    n102 = have(102); r = dye()
    check("染色: 指定なしは今までどおり（晶石を使わず、保証の回数が 1 増える）", r and r.status == 1 and have(102) == n102 and r.totalGuaranteeDyeNum == cnt + 1, r)
    c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=0, pos=1))

    # ---------------- 演奏・乗り物・2 人の動作
    m = c.call(P.new("PlayMusicNoteReq", music_note_id=1)).get("PlayMusicNoteRsp")
    check("演奏: 自分の ID・楽譜・今の時刻（ミリ秒）を返す", m and m.status == 1 and m.player_id == uid and m.music_note_id == 1 and abs(m.start_time - time.time() * 1000) < 5000, m)
    m = c.call(P.new("PlayMusicNoteReq", music_note_id=0)).get("PlayMusicNoteRsp")
    check("演奏: 楽譜 0 は停止", m and m.status == 1 and m.player_id == uid and m.music_note_id == 0, m)
    v = c.call(P.new("SceneSitVehicleReq", chairId=77, seatId=1, isSit=True)).get("SceneSitVehicleRsp")
    check("乗り物: 座った席を返す", v and (v.status, v.playerId, v.chairId, v.seatId, v.isSit) == (1, uid, 77, 1, True), v)
    v = c.call(P.new("SceneSitVehicleReq", chairId=77, seatId=1)).get("SceneSitVehicleRsp")
    check("乗り物: 降りる", v and v.status == 1 and v.chairId == 77 and not v.isSit, v)
    a = c.call(P.new("ClapReq", movementId=1060)).get("ClapRsp"); b = c.call(P.new("ClapReq", movementId=1060, isCancel=True)).get("ClapRsp")
    check("2 人の動作: 開始と取り消しを返す", a and b and (a.status, a.movementId, a.isCancel) == (1, 1060, False) and b.isCancel, (a, b))

    # ---------------- 庭の公開
    g = c.call(P.new("SwitchGardenStatusReq", password="1234")).get("SwitchGardenStatusRsp")
    check("庭: 非公開（パスワード、期限は 259200 秒後）", g and g.status == 1 and not g.isOpen and g.password == "1234" and abs(g.password_expire_time - time.time() - 259200) < 10, g)

    # ---------------- 髪飾り・編み込みの表示
    h = c.call(P.new("OutfitHideSwitchReq", charId=ch["Id"], hideInfo={"hideOrn": True}))
    hr = h.get("OutfitHideSwitchRsp")
    check("衣装の表示切替: hideInfo を返し、見た目を更新", hr and hr.status == 1 and hr.charId == ch["Id"] and hr.hideInfo.hideOrn and not hr.hideInfo.hideBraid and "ServerSceneSyncDataNotice" in h["_order"], (hr, h["_order"]))

    wish = dict(save()["Ext"]["WishTasks"])
    c.close()
finally:
    stop(p)

# ---------------- 前日の祈願クエスト: two done (one claimed), two not done
COMPLETED, FINISH = 2, 3  # QuestStatus
ids = [int(x) for _, x in sorted(wish.items())]
def yesterday(d):
    d["Ext"]["WishDay"] = "20000101"
    for q in d["Quests"]:
        if q["Id"] == ids[0]: q["Status"] = COMPLETED
        if q["Id"] == ids[1]: q["Status"] = FINISH
edit_save(yesterday)
p = start()
try:
    c = Client(); lg = login(c)
    g = c.call(P.new("GetGardenInfoReq")).get("GetGardenInfoRsp")
    check("庭: 再起動しても非公開のまま", g and not g.gardenInfo.isOpen and g.gardenInfo.password == "1234", g)
    o = c.call(P.new("SwitchGardenStatusReq", isOpen=True)).get("SwitchGardenStatusRsp")
    check("庭: 公開に戻す（パスワードと期限なし）", o and o.isOpen and not o.password and o.password_expire_time == 0, o)
    ml = [m for m in c.call(P.new("GetMailsReq"))["GetMailsRsp"].mails if m.model_id == 20]
    items = {i.itemId: i.num for i in ml[0].items} if ml else {}
    check("祈願クエスト: 前日の達成済み・未受取の報酬が 1 通のメール（表 20）で届く", len(ml) == 1 and items.get(125, 0) > 0 and items.get(102, 0) > 0, ml)
    n = save()["Items"].get("125", 0)
    x = c.call(P.new("OperateMailsReq", mail_id=ml[0].mail_id, operate_type=5)).get("OperateMailsRsp") if ml else None
    check("祈願クエスト: メールの報酬を受け取れる", x and x.status == 1 and save()["Items"].get("125", 0) == n + items.get(125, 0), (x, n))
    got = save()["Items"].get("125", 0); done = [q["Id"] for q in save()["Quests"] if 520000 <= q["Id"] < 530000]
    if ml: c.call(P.new("OperateMailsReq", mail_id=ml[0].mail_id, operate_type=5))
    check("祈願クエスト: 2 回目の受取では増えない・新しい 4 つに入れ替わる", save()["Items"].get("125", 0) == got and len(done) == 4, (got, done))
    c.close()
finally:
    stop(p)
p = start()
try:
    c = Client(); login(c)
    ml = [m for m in c.call(P.new("GetMailsReq"))["GetMailsRsp"].mails if m.model_id == 20]
    check("祈願クエスト: 同じ日に入り直してもメールは増えない", len(ml) == 1, len(ml))
    c.close()
finally:
    stop(p)

print(f"\n{sum(results)}/{len(results)} passed -> {'ALL PASS' if all(results) else 'FAILURES'}")
sys.exit(0 if all(results) else 1)
