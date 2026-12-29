"""2.19 (仕様書 §31): requests added from the client tables and the recording of 2026-12-03.

  * crafting (MakePropReq / HandicraftReq): energy and materials used, product on success, CfgNotFound / ItemNotEnough
  * EquipDisassembleReq: weapon removed, disassemble items given; equipped weapons refused
  * ItemUseReq: energy drink (170 -> +50 energy), gift box opened, unusable items refused
  * character achievements: badge after the level condition, reward by badge count, no second time
  * world level: unlock needs player level and the dungeon, change only to unlocked levels
  * daily exchange (124 -> 125), dispatch start / quick finish / reward, garden layouts, placed character,
    camp fire, dyeing (colour saved into the outfit)
  * a recorded account (OF_TEST_CAPTURE): mails, events and character achievements taken from the recording
Runs against dist/OverFieldOffline.exe.
"""
import glob, json, os, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(HERE, "test_world.py"), encoding="utf-8").read()
exec(src[:src.index("def quests(r):")])  # helpers: check, Client, make_home, start, login, run, save

def stop(p):
    p.terminate()
    try: p.wait(5)
    except Exception: p.kill()

def items_of(r):
    return {d.mainItem.itemId: d.mainItem.baseItem.num for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("baseItem")}

def edit_save(fn, h=None):
    path = os.path.join(h or home, "data", "save.json")
    d = json.load(open(path, encoding="utf-8")); fn(d)
    json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)

ENERGY = 11
MAKE, MAKE_MAT = 5041001, 20300002       # Make: energy 50, 20300002 ×9, 90 %
WEAPON = 1000001                          # disassemble 101: 270 ×1 (always), 205 ×1 (50 %)
GIFT = 6000010
run("grant", str(MAKE_MAT), "100")
run("grant", "170", "2"); run("grant", str(GIFT), "1"); run("grant", "124", "1000"); run("grant", "102", "50")
run("grant", str(WEAPON))
run("grant", "401", "60")  # a colourant (recording: 401)
run("grant", "405", "1")  # a fixed-colour colourant (DyeStuff 405 = 255,0,0)
edit_save(lambda d: d.update(TutorialDone=True))  # 祈願石 are converted only past the tutorial
p = start()
try:
    c = Client(); r = login(c)
    sv = save()
    check("新規アカウントでも追加状態（Ext）が作られる", "Ext" in sv and sv["Ext"].get("Seeded") is True, list(sv.get("Ext", {}))[:5])

    # ------------------------------------------------------------ crafting
    e0 = save()["Items"].get(str(ENERGY), 0)
    ok = 0; made = 0; lost = 0; mk0 = save()["Items"].get(str(MAKE), 0)
    for _ in range(3):
        r = c.call(P.new("MakePropReq", make_id=MAKE)); m = r.get("MakePropRsp")
        if m and m.status == 1:
            ok += 1; lost += not m.lifeCommonResult.isSuccess
            if m.lifeCommonResult.isSuccess: made += sum(x.mainItem.baseItem.num for x in m.lifeCommonResult.resultItems if x.mainItem.itemId == MAKE) or 1
    sv = save()
    check("制作: 3 回とも OK（成功・失敗は確率）", ok == 3, ok)
    check("制作: エネルギー 50×3 と素材 9×3 を消費（失敗した分は 6 ずつ戻る）", sv["Items"].get(str(ENERGY), 0) == e0 - 150 and sv["Items"].get(str(MAKE_MAT)) == 100 - 27 + 6 * lost,
          (lost, e0, sv["Items"].get(str(ENERGY)), sv["Items"].get(str(MAKE_MAT))))
    check("制作: 成功した分だけ品が増える", sv["Items"].get(str(MAKE), 0) - mk0 == made, (mk0, made, sv["Items"].get(str(MAKE), 0)))
    m = c.call(P.new("MakePropReq", make_id=1)).get("MakePropRsp")
    check("制作: 存在しないレシピは失敗", m and m.status != 1, m and m.status)
    m = c.call(P.new("HandicraftReq", handicraftId=5052001)).get("HandicraftRsp") if "handicraftId" in str(P.new("HandicraftReq").DESCRIPTOR.fields_by_name) else None
    if m is None:
        f = list(P.new("HandicraftReq").DESCRIPTOR.fields_by_name)[0]
        m = c.call(P.new("HandicraftReq", **{f: 5052001})).get("HandicraftRsp")
    check("手芸: 素材なしは ItemNotEnough", m and m.status not in (0, 1), m and m.status)

    # ------------------------------------------------------------ disassemble
    sv = save()
    worn = {ch["WeaponInstance"] for ch in sv["Characters"]}
    inst = next(w["Instance"] for w in sv["Weapons"] if w["WeaponId"] == WEAPON and w["Instance"] not in worn and not w["Wearer"])
    r = c.call(P.new("EquipDisassembleReq", weaponIds=[inst])); d = r.get("EquipDisassembleRsp")
    sv = save()
    check("分解: OK・武器が消える", d and d.status == 1 and list(d.weaponIds) == [inst] and all(w["Instance"] != inst for w in sv["Weapons"]),
          d and (d.status, list(d.weaponIds)))
    check("分解: 270 を 1 個入手", sv["Items"].get("270", 0) >= 1, sv["Items"].get("270"))
    if worn - {0}:
        d = c.call(P.new("EquipDisassembleReq", weaponIds=[next(iter(worn - {0}))])).get("EquipDisassembleRsp")
        check("分解: 装備中の武器は BadReq", d and d.status != 1, d and d.status)

    # ------------------------------------------------------------ item use
    e1 = save()["Items"].get(str(ENERGY), 0)
    u = c.call(P.new("ItemUseReq", itemId=170, num=1)).get("ItemUseRsp")
    sv = save()
    check("アイテム使用: エネルギー薬 170 で +50", u and u.status == 1 and sv["Items"].get(str(ENERGY)) == e1 + 50 and sv["Items"].get("170") == 1,
          (u and u.status, e1, sv["Items"].get(str(ENERGY)), sv["Items"].get("170")))
    u = c.call(P.new("ItemUseReq", itemId=GIFT, num=1)).get("ItemUseRsp")
    check("アイテム使用: ギフト箱を開けて中身を入手", u and u.status == 1 and len(u.items) > 0 and save()["Items"].get(str(GIFT), 0) == 0,
          u and (u.status, [i.mainItem.itemId for i in u.items]))
    u = c.call(P.new("ItemUseReq", itemId=101, num=1)).get("ItemUseRsp")
    check("アイテム使用: 使えない品（コイン）は失敗・消費なし", u and u.status != 1, u and u.status)

    # ------------------------------------------------------------ daily exchange
    # 124 ×1000 was converted at login as the live server does (4×60 + 5×80 + 3×120 = 12 stones, ≤ 0.5.2.2 beta3: at the button)
    w0 = save()["Ext"]["DailyPending"]; n125 = save()["Items"].get("125", 0)
    check("祈願石: 欠片は自動で変換され受け取り待ちになる", w0 >= 12 and save()["Items"].get("124", 0) < 220, (w0, save()["Items"].get("124")))
    x = c.call(P.new("DailyTaskExchangeReq", exchange_all=False)).get("DailyTaskExchangeRsp")
    check("祈願石: 1 個だけ受け取る", x and x.status == 1 and x.exchange_times_left == w0 - 1 and save()["Items"].get("125") == n125 + 1, x)
    x = c.call(P.new("DailyTaskExchangeReq", exchange_all=True)).get("DailyTaskExchangeRsp")
    check("祈願石: まとめて受け取ると待ちは 0", x and x.status == 1 and x.rewards[0].mainItem.baseItem.num == w0 - 1 and x.exchange_times_left == 0 and x.today_converted == w0
          and save()["Items"].get("125") == n125 + w0, x)
    x = c.call(P.new("DailyTaskExchangeReq", exchange_all=True)).get("DailyTaskExchangeRsp")
    check("祈願石: 待ちがなければ失敗", x and x.status != 1 and x.exchange_times_left == 0, x)

    # ------------------------------------------------------------ dispatch
    i = c.call(P.new("ExploreInitReq")).get("ExploreInitRsp")
    check("探索派遣: 新規は空の一覧", i and i.status == 1 and len(i.explore) == 0, i and len(i.explore))
    s1 = c.call(P.new("ExploreReq", exploreId=10101)).get("ExploreRsp")
    check("探索派遣: 開始", s1 and s1.status == 1 and s1.explore.exploreId == 10101 and s1.explore.startTime > 0, s1 and s1.status)
    s2 = c.call(P.new("ExploreReq", exploreId=10101)).get("ExploreRsp")
    check("探索派遣: 実行中の地域は二重に出せない", s2 and s2.status != 1, s2 and s2.status)
    rw = c.call(P.new("ExploreRewardReq", exploreId=10101)).get("ExploreRewardRsp")
    check("探索派遣: 終了前の受取は失敗", rw and rw.status != 1, rw and rw.status)
    q = c.call(P.new("ExploreQuickFinishReq", exploreId=10101)).get("ExploreQuickFinishRsp")
    check("探索派遣: 即時完了で 102 を 1 消費", q and q.status == 1 and save()["Items"].get("102") == 49, q and (q.status, save()["Items"].get("102")))
    rw = c.call(P.new("ExploreRewardReq", exploreId=10101)); rr = rw.get("ExploreRewardRsp")
    check("探索派遣: 報酬（101・109）を受取", rr and rr.status == 1 and {it.mainItem.itemId for it in rr.rewardItem} >= {101, 109},
          rr and (rr.status, [it.mainItem.itemId for it in rr.rewardItem]))

    # ------------------------------------------------------------ garden layouts, placed character
    sc = c.call(P.new("GardenFurnitureSchemeReq")).get("GardenFurnitureSchemeRsp")
    check("配置案: 一覧に 0・1", sc and sc.status == 1 and set(sc.schemes.keys()) >= {0, 1}, sc and dict(sc.schemes))
    nm = P.new("GardenFurnitureSchemeSetNameReq", scheme_id=1); nm.name = "テスト案"
    n = c.call(nm).get("GardenFurnitureSchemeSetNameRsp")
    sc = c.call(P.new("GardenFurnitureSchemeReq")).get("GardenFurnitureSchemeRsp")
    check("配置案: 名前の変更が残る", n and n.status == 1 and sc.schemes[1] == "テスト案", sc and dict(sc.schemes))
    sv_ = c.call(P.new("GardenFurnitureSaveReq", scheme_id=1)).get("GardenFurnitureSaveRsp")
    check("配置案: 保存 OK", sv_ and sv_.status == 1, sv_ and sv_.status)
    chars = [ch["Id"] for ch in save()["Characters"]]
    pc = c.call(P.new("GardenPlaceCharacterReq", character_id=chars[0], furniture_id=12345, seat_id=0)).get("GardenPlaceCharacterRsp")
    check("キャラ配置: 無い家具には座らせられない", pc and pc.status != 1, pc and pc.status)
    pc = c.call(P.new("GardenPlaceCharacterReq", character_id=chars[0], is_remove=True)).get("GardenPlaceCharacterRsp")
    check("キャラ配置: 置いていないキャラの解除は BadReq", pc and pc.status != 1, pc and pc.status)

    # ------------------------------------------------------------ camp fire
    pf = c.call(P.new("PlaceCampFireReq", pos=P.new("Vector3", x=100, y=0, z=100), actionId=1))
    check("たき火: 設置で PlaceCampFireRsp と通知", pf.get("PlaceCampFireRsp") and pf["PlaceCampFireRsp"].status == 1 and "PlaceCampFireNotice" in pf["_order"]
          and len(pf["PlaceCampFireNotice"].campFires) == 1, pf["_order"])
    fid = pf["PlaceCampFireNotice"].campFires[0].id if pf.get("PlaceCampFireNotice") else 0
    rf = c.call(P.new("RemoveCampFireReq", campFireId=fid))
    check("たき火: 片付けで RemoveCampFireNotice", rf.get("RemoveCampFireRsp") and rf["RemoveCampFireRsp"].status == 1 and "RemoveCampFireNotice" in rf["_order"], rf["_order"])

    # ------------------------------------------------------------ dyeing
    outfit = save()["Outfits"][0] if save()["Outfits"] else 0
    if outfit:
        cs = c.call(P.new("OutfitColorantSelectReq", outfitId=outfit, colorantItemId=401)).get("OutfitColorantSelectRsp")
        check("染色: 染料の選択で色の候補（64 個）", cs and cs.status == 1 and len(cs.param.params) == 64, cs and cs.status)
        # 2.31: a new outfit has scheme slot 0 only (official recording); slot 1 comes with a duplicate and is bought
        lk = c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=1, schemeIndex=1)).get("OutfitDyeRsp")
        check("染色: 解放していない配色 1 は染められない（OutfitSchemeIndexNotUnlock 1401）", lk and lk.status == 1401 and save()["Items"].get("401") == 60, lk and lk.status)
        # the slots not listed are bought (OutfitDyeUnlockIndexReq, 102 ×100); 49 is not enough
        ul = c.call(P.new("OutfitDyeUnlockIndexReq", outfitId=outfit, index=1)).get("OutfitDyeUnlockIndexRsp")
        check("染色: 晶石が足りないと枠を買えない", ul and ul.status != 1 and not save()["Ext"].get("DyeSlotOpen", {}).get(str(outfit)), ul and ul.status)
        dy = c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=1, schemeIndex=0)); dr = dy.get("OutfitDyeRsp")
        check("染色: 染料を 1 消費して色が付く", dr and dr.status == 1 and dr.posColor.pos == 1 and save()["Items"].get("401") == 59, dr and (dr.status, save()["Items"].get("401")))
        ds = c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=0, pos=1, isSaveDyeResult=True)); dsr = ds.get("OutFitDyeSaveRsp")
        saved = save()["Ext"]["Dyes"].get(f"{outfit}:0", [])
        check("染色: 保存で衣装の配色 0 に残る", dsr and dsr.status == 1 and len(saved) == 1 and saved[0]["R"] == dr.posColor.red, (dsr and dsr.status, saved))
        dy2 = c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=1, schemeIndex=0)).get("OutfitDyeRsp")
        dd = c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=0, pos=1))  # 破棄 (isSaveDyeResult false)
        ddr = dd.get("OutFitDyeSaveRsp"); saved2 = save()["Ext"]["Dyes"].get(f"{outfit}:0", [])
        check("染色: 破棄では保存色が変わらず、応答は OK のみ（衣装の PackNotice なし。公式どおり）",
              ddr and ddr.status == 1 and not ddr.HasField("posColor") and len(ddr.items) == 0 and "PackNotice" not in dd and saved2 == saved,
              (ddr and ddr.status, dd["_order"], saved2, saved))
        # palette: the client's 5 swatches for the official params at uvy 0.685 (DyeSwirl; the recording's roll gave
        # 13,254,146 = palette[2]). addRateColorIndex is the row of the client's list: row 0 is the current colour,
        # rows 1..5 the swatches, so row 2 chooses palette[1] (不具合 2026-12-11: palette[row] came instead)
        OFFICIAL = [0.05, 0.54, 0.6, 0.71, 0.48, 0.59, 0.71, 0.76, 0.18, 0.14, -0.36, 0.84, 0.25, 0.78, -0.77, 0.76, 0.29, 0.95, 0.62, 0.64, 0.37, 0.35, 0.23, 0.74, 0.67, 0.37, -0.45, 0.1, 0.95, 0.13, -0.19, 0.07, 0.96, 0.54, 0.96, 0.44, 0.57, 0.77, 0.97, 0.94, 0.03, 0.26, -0.82, 0.15, 0.38, 0.92, -0.67, 0.8, 0.19, 0.83, -0.37, 0.72, 0.04, 0.69, 0.7, 0.16, 0.93, 0.91, 0.33, 0.01, 0.73, 0.94, -0.38, 0.29]
        check("染色: 染料 401 の候補は公式の 64 値・picture 2", cs and list(cs.param.params) == OFFICIAL and cs.param.pictureId == 2, cs and list(cs.param.params)[:4])
        PAL = [(255, 223, 220), (182, 255, 242), (13, 254, 146), (181, 178, 0), (94, 89, 0)]
        rolls = []
        for _ in range(20):
            r = c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=2, schemeIndex=0, uvy=0.685, addRateColorIndex=2)).get("OutfitDyeRsp")
            rolls.append(r and (r.posColor.red, r.posColor.green, r.posColor.blue))
        c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=0, pos=2))  # 破棄
        check("染色: 色はクライアントの 5 色パレット内（uvy 0.685 → 公式の 13,254,146 を含む）、選んだ色（リストの 2 行目 = パレット 1）が最多",
              all(x in PAL for x in rolls) and rolls.count(PAL[1]) >= 6 and rolls.count(PAL[1]) == max(rolls.count(p) for p in PAL), rolls)
        # 保証: 5 random rolls, then the chosen colour for sure and the count starts again (Tips_Fashion_Color_Guarantee).
        # uvy 0.45, row 1 = palette[0] 121,254,239 (不具合 2026-12-11: the guarantee gave palette[1] 38,141,0)
        PAL45 = [(121, 254, 239), (38, 141, 0), (185, 197, 0), (169, 151, 0), (2, 0, 238)]
        seq = []
        for _ in range(7):
            r = c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=2, schemeIndex=0, uvy=0.45, addRateColorIndex=1)).get("OutfitDyeRsp")
            seq.append(r and (r.totalGuaranteeDyeNum, (r.posColor.red, r.posColor.green, r.posColor.blue)))
        c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=0, pos=2))  # 破棄
        cnt = [x[0] for x in seq if x]
        z = cnt.index(0) if 0 in cnt else -1
        check("染色: 5 回の後の 1 回は選んだ色（保証）で回数は 0 に戻る。それ以外は 1 ずつ増える",
              len(cnt) == 7 and z >= 0 and seq[z][1] == PAL45[0] and all(x[1] in PAL45 for x in seq) and (z == 0 or cnt[z - 1] == 5)
              and all(cnt[i] == cnt[i - 1] + 1 for i in range(1, 7) if i != z) and save()["Ext"].get("DyeCount", 0) == cnt[-1], seq)
        c.call(P.new("OutfitColorantSelectReq", outfitId=outfit, colorantItemId=405))
        fx = c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=2, schemeIndex=0, uvy=0.3, addRateColorIndex=1)).get("OutfitDyeRsp")
        c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=0, pos=2))
        check("染色: 固定色の染料は保証の回数に入らない", fx and fx.totalGuaranteeDyeNum == save()["Ext"].get("DyeCount", 0) == cnt[-1], fx and (fx.totalGuaranteeDyeNum, cnt[-1]))
        check("染色: 固定色の染料 405 は表の色 255,0,0", fx and fx.status == 1 and (fx.posColor.red, fx.posColor.green, fx.posColor.blue) == (255, 0, 0), fx and fx.posColor)
        c.call(P.new("OutfitColorantSelectReq", outfitId=outfit, colorantItemId=401))
        # ランダム染色剤のリセット: GenericGameAReq 7 [outfit], then the client selects again and draws new swatches
        # (不具合 2026-12-11: the select gave the same values and the swatches stayed)
        def refresh(o):
            return c.call(P.new("GenericGameAReq", generic_msg_id=7, params=[P.new("CommonParam", int_value=o)])).get("GenericGameARsp")
        rf = refresh(outfit)
        cs2 = c.call(P.new("OutfitColorantSelectReq", outfitId=outfit, colorantItemId=401)).get("OutfitColorantSelectRsp")
        cs3 = c.call(P.new("OutfitColorantSelectReq", outfitId=outfit, colorantItemId=401)).get("OutfitColorantSelectRsp")
        v2 = list(cs2.param.params) if cs2 else []
        ok_rng = len(v2) == 64 and all(0 <= v2[4 * i] <= 1 and 0 <= v2[4 * i + 1] <= 1 and -1 <= v2[4 * i + 2] <= 1 and 0 < v2[4 * i + 3] <= 1 for i in range(16))
        check("染色: リセットの応答は OK（番号 7）", rf and rf.status == 1 and rf.generic_msg_id == 7, rf)
        check("染色: リセットの後の選択で色見本の値が変わり（64 個・範囲内）、選び直しても同じ",
              v2 != OFFICIAL and ok_rng and cs3 and list(cs3.param.params) == v2 and cs2.param.pictureId == 2, v2[:8])
        sp = save()["Ext"].get("DyeParams", {}).get(str(outfit))
        check("染色: リセットした値はセーブに残る", sp is not None and [round(x, 2) for x in sp] == [round(x, 2) for x in v2], sp and sp[:4])
        rolls2 = []
        for _ in range(10):
            r = c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=2, schemeIndex=0, uvy=0.45, addRateColorIndex=1)).get("OutfitDyeRsp")
            rolls2.append(r and (r.posColor.red, r.posColor.green, r.posColor.blue))
        c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=0, pos=2))  # 破棄
        check("染色: リセットの後は新しい色見本から染まる（元の uvy 0.45 の 5 色以外も出る）", any(x not in PAL45 for x in rolls2), rolls2)
        rb = refresh(999999)
        check("染色: 持っていない衣装のリセットは失敗", rb and rb.status != 1, rb)
        worn = save()["Characters"][0].get("Hair") or 0
        if worn:
            c.call(P.new("OutfitDyeReq", outfitId=worn, pos=1))
            dw = c.call(P.new("OutFitDyeSaveReq", outfitId=worn, pos=1, isSaveDyeResult=True))
            fa = [x for x in dw.get("_all", {}).get("ServerSceneSyncDataNotice", [])]
            check("染色: 着ている衣装の保存では UPDATE_FASHION で見た目を更新",
                  fa and any(sd.action_type == 4 for d in fa for sd in d.data[0].serverData) and "ServerSceneSyncDataNotice" in dw["_order"], dw["_order"])
        # 部位 0 (pos omitted) with addRateColorIndex 3, as the client sent it (2026-12-05 13:45): part 0 is dyed, not part 3
        d0 = c.call(P.new("OutfitDyeReq", outfitId=outfit, schemeIndex=0, addRateColorIndex=3, uvy=0.806)).get("OutfitDyeRsp")
        c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=0, isSaveDyeResult=True))
        saved3 = {x.get("Pos", 0): x for x in save()["Ext"]["Dyes"].get(f"{outfit}:0", [])}
        check("染色: 部位 0（pos なし・addRateColorIndex 3）は部位 0 に付き、部位 1 の色は残る（以前は部位 3 に付いた）",
              d0 and d0.posColor.pos == 0 and 0 in saved3 and 3 not in saved3 and saved3[0]["R"] == d0.posColor.red and 1 in saved3,
              (d0 and d0.posColor.pos, sorted(saved3)))
    else:
        print("SKIP 染色（衣装なし）")
    c.close()
finally:
    stop(p)

# ---------------------------------------------------------------- character achievements, world level
sv = save()
cid = sv["Characters"][0]["Id"]
def dye_slot_save(d):
    d["Characters"][0]["Level"] = 60; d["Level"] = 25; d["Items"]["108"] = 600
    if outfit:  # a duplicate: slot 1 listed locked; crystals for one bought slot
        d["Ext"].setdefault("DyeSlots", {})[str(outfit)] = 2; d["Items"]["102"] = d["Items"].get("102", 0) + 200
edit_save(dye_slot_save)
p = start()
try:
    c = Client(); lg = login(c); md = lg.get("PlayerMainDataRsp")
    check("染色: ログイン時に保証までの回数を送る", md and md.totalGuaranteeDyeNum == sv["Ext"].get("DyeCount", 0),
          md and (md.totalGuaranteeDyeNum, sv["Ext"].get("DyeCount")))
    if outfit:
        # 重複で増えた枠: GenericGameAReq 5 [outfit] opens it free (不具合 2026-12-13: only the generic OK, nothing kept:
        # dyeing the slot gave OUTFIT_SCHEME_INDEX_NOT_UNLOCK and it was locked again after a restart)
        def schemes(r):
            return {s.schemeIndex: s.isUnLock for n in r.get("_all", {}).get("PackNotice", []) for it in n.items
                    if it.mainItem.HasField("outfit") and it.mainItem.outfit.outfitId == outfit for s in it.mainItem.outfit.dyeSchemes}
        c102 = save()["Items"].get("102", 0)
        fr = c.call(P.new("GenericGameAReq", generic_msg_id=5, params=[P.new("CommonParam", int_value=outfit)]))
        frr = fr.get("GenericGameARsp")
        check("染色: 重複で増えた枠を解放（番号 5）、晶石は減らず、衣装の通知で枠 1 が開く",
              frr and frr.status == 1 and frr.generic_msg_id == 5 and schemes(fr) == {0: True, 1: True} and save()["Items"].get("102", 0) == c102,
              (frr, schemes(fr), save()["Items"].get("102")))
        c.call(P.new("OutfitColorantSelectReq", outfitId=outfit, colorantItemId=401))
        d1 = c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=1, schemeIndex=1)).get("OutfitDyeRsp")
        c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=1, pos=1))  # 破棄
        check("染色: 解放した枠 1 を染められる", d1 and d1.status == 1, d1 and d1.status)
        # 不具合 2026-12-14: with every listed slot open, 番号 5 is the purchase of the next plan (the client checks the
        # 晶石 and sends it after the price dialog); ≤ 0.5.2 answered OUTFIT_SCHEME_INDEX_HAS_UNLOCKED
        f2 = c.call(P.new("GenericGameAReq", generic_msg_id=5, params=[P.new("CommonParam", int_value=outfit)]))
        f2r = f2.get("GenericGameARsp")
        check("染色: 開いた枠しかなければ番号 5 で次の枠 2 を 102 ×100 で買う",
              f2r and f2r.status == 1 and save()["Items"].get("102", 0) == c102 - 100 and schemes(f2) == {0: True, 1: True, 2: True},
              (f2r and f2r.status, save()["Items"].get("102"), schemes(f2)))
        bu = c.call(P.new("OutfitDyeUnlockIndexReq", outfitId=outfit, index=3)); bur = bu.get("OutfitDyeUnlockIndexRsp")
        check("染色: 一覧に無い次の枠 3 を OutfitDyeUnlockIndexReq でも 102 ×100 で買える",
              bur and bur.status == 1 and save()["Items"].get("102", 0) == c102 - 200 and schemes(bu) == {0: True, 1: True, 2: True, 3: True},
              (bur and bur.status, save()["Items"].get("102"), schemes(bu)))
        bx = c.call(P.new("OutfitDyeUnlockIndexReq", outfitId=outfit, index=5)).get("OutfitDyeUnlockIndexRsp")
        check("染色: 上限（5 枠）を超える枠は買えない", bx and bx.status == 1401, bx and bx.status)
    al = c.call(P.new("GetCharacterAchievementListReq", characterId=cid)).get("GetCharacterAchievementListRsp")
    lv = [a for a in (al.characterAchievementLst if al else []) if a.count >= 60]
    check("キャラ実績: 一覧にキャラのレベル（60）が反映", al and al.status == 1 and len(lv) >= 1, al and [(a.achieveId, a.count) for a in al.characterAchievementLst])
    if lv:
        b = c.call(P.new("GetCharacterAchievementBadgeAwardReq", characterId=cid, achievementId=lv[0].achieveId)).get("GetCharacterAchievementBadgeAwardRsp")
        check("キャラ実績: 達成した実績のバッジを受取", b and b.status == 1 and len(b.updateItems) == 1 and lv[0].achieveId in b.rewardedAchievementIdLst, b and b.status)
        b2 = c.call(P.new("GetCharacterAchievementBadgeAwardReq", characterId=cid, achievementId=lv[0].achieveId)).get("GetCharacterAchievementBadgeAwardRsp")
        check("キャラ実績: 同じバッジは 2 回受け取れない", b2 and b2.status != 1, b2 and b2.status)
        a1 = c.call(P.new("GetCharacterAchievementAwardReq", characterId=cid, rewardIndex=1)).get("GetCharacterAchievementAwardRsp")
        check("キャラ実績: バッジ 1 個で報酬 1 を受取", a1 and a1.status == 1 and 1 in a1.rewardedIndexLst and len(a1.items) > 0, a1 and a1.status)
        a4 = c.call(P.new("GetCharacterAchievementAwardReq", characterId=cid, rewardIndex=4)).get("GetCharacterAchievementAwardRsp")
        check("キャラ実績: バッジが足りない報酬は受け取れない", a4 and a4.status != 1, a4 and a4.status)
        # paid rewards (NewRewardPriceType 1, Num 9-16): unlocked with 有償晶石 ×500 (shop 1000000 + character, 2026-12-10)
        a9 = c.call(P.new("GetCharacterAchievementAwardReq", characterId=cid, rewardIndex=9)).get("GetCharacterAchievementAwardRsp")
        check("キャラ実績: 有償の報酬は解放前は受け取れない", a9 and a9.status != 1, a9 and a9.status)
        u = c.call(P.new("GetCharacterAchievementUnlockPaymentReq", characterId=cid)).get("GetCharacterAchievementUnlockPaymentRsp")
        check("キャラ実績: 有償晶石 500 で有償の報酬を解放（600 → 100）", u and u.status == 1 and u.isUnlock and save()["Items"].get("108") == 100
              and any(d.mainItem.itemId == 108 for d in u.updateItem), (u and u.status, u and u.isUnlock, save()["Items"].get("108")))
        u2 = c.call(P.new("GetCharacterAchievementUnlockPaymentReq", characterId=cid)).get("GetCharacterAchievementUnlockPaymentRsp")
        check("キャラ実績: 解放済みなら 2 回目は払わない", u2 and u2.isUnlock and save()["Items"].get("108") == 100, (u2 and u2.status, save()["Items"].get("108")))
        al2 = c.call(P.new("GetCharacterAchievementListReq", characterId=cid)).get("GetCharacterAchievementListRsp")
        check("キャラ実績: 一覧で解放済み（isUnlockedPayment）", al2 and al2.isUnlockedPayment, al2 and al2.isUnlockedPayment)
        a9 = c.call(P.new("GetCharacterAchievementAwardReq", characterId=cid, rewardIndex=9)).get("GetCharacterAchievementAwardRsp")
        check("キャラ実績: 解放後はバッジ 1 個で有償の報酬 1 を受取", a9 and a9.status == 1 and 9 in a9.rewardedIndexLst and len(a9.items) > 0, a9 and a9.status)
    wl = c.call(P.new("WorldLevelAchieveListReq")).get("WorldLevelAchieveListRsp")
    check("フィールドLv: 新しいデータは 0、解放済みの一覧は空（実サービス: 0 は載らない。<= 0.5.2.2 beta: 1 から始まった）",
          wl and wl.status == 1 and list(wl.unlockWorldLevels) == [] and len(wl.achieves) > 0 and save().get("WorldLevel", 0) == 0, wl and (list(wl.unlockWorldLevels), save().get("WorldLevel")))
    u = c.call(P.new("UnlockWorldLevelReq", world_level=1)).get("UnlockWorldLevelRsp")
    check("フィールドLv: 950001 未クリアでは 1 を解放できない", u and u.status != 1, u and u.status)
    ch = c.call(P.new("ChangeWorldLevelReq", world_level=1)).get("ChangeWorldLevelRsp")
    check("フィールドLv: 未解放の 1 には変更できない", ch and ch.status != 1, ch and ch.status)
    c.close()
finally:
    stop(p)
def _wl(d):
    d["Field"]["Dungeons"]["950001"] = {"Finish": 1}
    d["WorldLevel"] = 1  # as <= 0.5.2.2 beta saved it, never opened
edit_save(_wl)
p = start()
try:
    c = Client(); lg = login(c)
    md = lg.get("PlayerMainDataRsp")
    check("フィールドLv: 開けていない 1 のままの古いデータはログインで 0 に戻る", md and md.world_level == 0 and save()["WorldLevel"] == 0, md and md.world_level)
    if outfit:
        sl = {s.schemeIndex: s.isUnLock for k in ("PackNotice", "BagInfoRsp", "PlayerMainDataRsp") for n in lg.get("_all", {}).get(k, [])
              for it in getattr(n, "items", []) if it.mainItem.HasField("outfit") and it.mainItem.outfit.outfitId == outfit
              for s in it.mainItem.outfit.dyeSchemes}
        c.call(P.new("OutfitColorantSelectReq", outfitId=outfit, colorantItemId=401))
        d2 = c.call(P.new("OutfitDyeReq", outfitId=outfit, pos=1, schemeIndex=2)).get("OutfitDyeRsp")
        c.call(P.new("OutFitDyeSaveReq", outfitId=outfit, schemeIndex=2, pos=1))  # 破棄
        check("染色: 解放・購入した枠は再起動の後も開いたまま（ログインの一覧・染色）",
              d2 and d2.status == 1 and sl == {0: True, 1: True, 2: True, 3: True}, (d2 and d2.status, sl))
    u = c.call(P.new("UnlockWorldLevelReq", world_level=2)).get("UnlockWorldLevelRsp")
    check("フィールドLv: 950002 未クリアでは 2 を解放できない（<= 0.5.2.2 beta: 1 の条件で開いた）", u and u.status != 1, u and u.status)
    u = c.call(P.new("UnlockWorldLevelReq", world_level=1)).get("UnlockWorldLevelRsp")
    check("フィールドLv: Lv25＋950001 で 1 を解放", u and u.status == 1, u and u.status)
    ch = c.call(P.new("ChangeWorldLevelReq", world_level=1)).get("ChangeWorldLevelRsp")
    check("フィールドLv: 1 に変更して保存", ch and ch.status == 1 and save()["WorldLevel"] == 1, ch and (ch.status, save()["WorldLevel"]))
    ch = c.call(P.new("ChangeWorldLevelReq", world_level=0)).get("ChangeWorldLevelRsp")
    check("フィールドLv: 0 に戻せる（<= 0.5.2.2 beta: 戻せなかった）", ch and ch.status == 1 and save()["WorldLevel"] == 0, ch and (ch.status, save()["WorldLevel"]))
    wl = c.call(P.new("WorldLevelAchieveListReq")).get("WorldLevelAchieveListRsp")
    check("フィールドLv: 0 に戻しても解放済みの一覧に 1 が残る", wl and list(wl.unlockWorldLevels) == [1], wl and list(wl.unlockWorldLevels))
    c.close()
finally:
    stop(p)

# ---------------------------------------------------------------- ラプラスツリー, abilities, 探索バッグ
run("grant", "301", "20"); run("grant", "103", "100")
edit_save(lambda d: (d.__setitem__("SceneId", 1), d.__setitem__("TutorialDone", True), d.__setitem__("Level", 1)))
# main quest 100032 「二段ジャンプを解放する」 (ItemNum 101000000), as on the new account of 2026-12-04
edit_save(lambda d: d["Quests"].append({"Id": 100032, "Status": 1, "Conds": [{"Id": 11000321, "Progress": 0, "Status": 1}]}))
# a save of the older build: the tree function 100000008 opened, but not in the bag (the client then shows the placeholder tree)
edit_save(lambda d: (d["UnlockFunctions"].append(100000008) if 100000008 not in d["UnlockFunctions"] else None, d["Items"].pop("100000008", None)))
p = start()
try:
    c = Client(); r = login(c)
    check("ツリー: 開放済みの機能アイテム 100000008 をログイン時にバッグへ補う（クライアントはバッグの個数で地域を表示）",
          save()["Items"].get("100000008") == 1 and "100000008" in str(r["_all"].get("PlayerMainDataRsp", "")) + str(r["_all"].get("PackNotice", "")), save()["Items"].get("100000008"))
    pk = r["_all"].get("PackNotice", [])
    check("探索バッグ: ログイン時の上限は 30", pk and pk[0].tempPackMaxSize == 30, pk and pk[0].tempPackMaxSize)
    lst = c.call(P.new("AbilityBadgeListReq")).get("AbilityBadgeListRsp")
    check("ツリー: 進行がなくても全フィールドのページを返す（OpenField の流れ。ないと仮の画面になる）", lst and [pg.page for pg in lst.abilityBadgePages] == [1, 2, 3, 4, 5, 1001, 1002, 1003], lst and [pg.page for pg in lst.abilityBadgePages])
    check("ツリー: 収集実績は進行のあるものだけ（公式記録：0 のものはない）", lst and all(x.count > 0 or x.achieveId in (50001000, 50001001) for x in lst.abilityBadgeAchieves), lst and len(lst.abilityBadgeAchieves))
    lst = c.call(P.new("AbilityBadgeListReq", sceneId=1)).get("AbilityBadgeListRsp")
    check("ツリー: sceneId 指定で桜庭のページだけ", lst and lst.status == 1 and [pg.page for pg in lst.abilityBadgePages] == [1],
          lst and ([pg.page for pg in lst.abilityBadgePages], len(lst.abilityBadgeAchieves)))
    ach = {x.achieveId: x.count for x in lst.abilityBadgeAchieves} if lst else {}
    check("ツリー: マスの開放条件の実績（50001000 Lv5・50001001 二段ジャンプ）も 0 から一覧に入れる", ach.get(50001000, -1) == 1 and ach.get(50001001, -1) == 0 and 50001001 in ach,
          (ach.get(50001000), ach.get(50001001)))
    b = c.call(P.new("AbilityBadgePageBoxActiveReq", page=1, boxId=1)).get("AbilityBadgePageBoxActiveRsp")
    check("ツリー: 伐採（マス 1）はプレイヤー Lv5 未満では開けない", b and b.status != 1, b and b.status)
    b = c.call(P.new("AbilityBadgePageBoxActiveReq", page=1, boxId=31)); br = b.get("AbilityBadgePageBoxActiveRsp")
    sv = save()
    check("ツリー: 二段ジャンプ（マス 31）で月の石 1 消費・機能解放", br and br.status == 1 and sv["Items"].get("301") == 19 and 101000000 in sv["UnlockFunctions"]
          and "PlayerUnlockFunctionNotice" in b["_order"], (br and br.status, sv["Items"].get("301"), b["_order"]))
    an = b.get("AchieveNotice")
    check("ツリー: 二段ジャンプの解放の応答で 50001001 = 1 を通知（再接続なしで後ろのマスが開く、不具合 2026-12-10）",
          an is not None and any(x.achieveId == 50001001 and x.count == 1 for x in an.achieves), an and [(x.achieveId, x.count) for x in an.achieves])
    check("ツリー: 二段ジャンプの解放を結果に 1 件だけ表示し、バッグにも入る（公式: EBagItemTag_UnlockItem ×1）",
          br and [d.mainItem.itemId for d in br.items].count(101000000) == 1 and sv["Items"].get("101000000") == 1, br and ([d.mainItem.itemId for d in br.items], sv["Items"].get("101000000")))
    lst = c.call(P.new("AbilityBadgeListReq")).get("AbilityBadgeListRsp")
    ach = {x.achieveId: x.count for x in lst.abilityBadgeAchieves} if lst else {}
    check("ツリー: 開放後は 50001001 が 1", ach.get(50001001) == 1, ach.get(50001001))
    q32 = next((q for q in save()["Quests"] if q["Id"] == 100032), None)
    check("ツリー: 二段ジャンプでメインクエスト 100032 の条件を達成", q32 and q32["Conds"][0]["Progress"] == 1, q32)
    b = c.call(P.new("AbilityBadgePageBoxActiveReq", page=1, boxId=31)).get("AbilityBadgePageBoxActiveRsp")
    check("ツリー: 同じマスは 2 回開けない", b and b.status != 1, b and b.status)
    b = c.call(P.new("AbilityBadgePageBoxActiveReq", page=1, boxId=11))
    check("ツリー: HP（マス 11・二段ジャンプ解放が条件）で能力 10010 が解放（PlayerAbilityUnlockNotice）", b.get("AbilityBadgePageBoxActiveRsp") and b["AbilityBadgePageBoxActiveRsp"].status == 1
          and b.get("PlayerAbilityUnlockNotice") and b["PlayerAbilityUnlockNotice"].abilityId == 10010 and save()["Abilities"].get("10010") == 0, b["_order"])
    al = c.call(P.new("PlayerAbilityListReq")).get("PlayerAbilityListRsp")
    check("能力一覧に 10010", al and any(a.abilityId == 10010 for a in al.abilityList), al and [(a.abilityId, a.level) for a in al.abilityList])
    u = c.call(P.new("PlayerAbilityLevelUpReq", abilityId=10010)); ur = u.get("PlayerAbilityLevelUpRsp")
    sv = save()
    check("能力: 10010 を Lv1 に（103 を消費して能力値アイテムを入手）", ur and ur.status == 1 and ur.ability.level == 1 and sv["Abilities"].get("10010") == 1 and sv["Items"].get("103", 0) < 100 and len(ur.items) == 1,
          (ur and ur.status, sv["Abilities"], sv["Items"].get("103")))
    check("能力: 強化時は OpenField と同じく PlayerAbilityUnlockNotice の後に応答", u["_order"].index("PlayerAbilityUnlockNotice") < u["_order"].index("PlayerAbilityLevelUpRsp")
          if "PlayerAbilityUnlockNotice" in u["_order"] else False, u["_order"])
    b = c.call(P.new("AbilityBadgePageBoxActiveReq", page=1, boxId=38)).get("AbilityBadgePageBoxActiveRsp")
    check("ツリー: 前のマス（34）を開く前に 38 は開けない（RelateBoxIDs）", b and b.status != 1, b and b.status)
    b = c.call(P.new("AbilityBadgePageBoxActiveReq", page=4, boxId=1)).get("AbilityBadgePageBoxActiveRsp")
    check("ツリー: 報酬の定義がないページ 4（ゲームにないフィールド）は開けない（月の石を失わない）", b and b.status != 1 and save()["Items"].get("301", 0) > 0, b and b.status)
    u = c.call(P.new("PlayerAbilityLevelUpReq", abilityId=10020)).get("PlayerAbilityLevelUpRsp")
    check("能力: 未解放の能力（10020）は強化できない", u and u.status != 1 and "10020" not in save()["Abilities"], u and u.status)
    b = c.call(P.new("AbilityBadgePageBoxActiveReq", page=1, boxId=34)).get("AbilityBadgePageBoxActiveRsp")
    check("ツリー: 34 を開く", b and b.status == 1, b and b.status)
    b = c.call(P.new("AbilityBadgePageBoxActiveReq", page=1, boxId=38))
    mx = [n.tempPackMaxSize for n in b["_all"].get("PackNotice", []) if n.tempPackMaxSize]
    check("探索バッグ I（マス 38）で上限 31 の通知", mx == [31], (b["_order"], mx))
    lst = c.call(P.new("AbilityBadgeListReq")).get("AbilityBadgeListRsp")
    check("ツリー: 開いたマスが一覧に出る", lst and sorted(lst.abilityBadgePages[0].activeBoxIds) == [11, 31, 34, 38], lst and [list(pg.activeBoxIds) for pg in lst.abilityBadgePages])
    pr = c.call(P.new("AbilityBadgePageRewardReq", page=1)).get("AbilityBadgePageRewardRsp")
    check("ツリー: 全マス前のページ報酬は受け取れない", pr and pr.status != 1, pr and pr.status)

    # 探索バッグ: gathering in the field goes into the temporary bag, back in the garden it moves into the bag
    g = c.call(P.new("GatherReq", gatherItem={"Index": 5, "Reward": 100100001, "isLucky": False})); gr = g.get("GatherRsp")
    sv = save()
    pn = [d for n in g["_all"].get("PackNotice", []) for d in n.items]
    check("探索バッグ: フィールドの採取は一時バッグへ（packType TempPack、番号 1 は PackNotice で。GatherRsp は公式どおり番号なし）", gr and gr.status == 1 and len(gr.items) == 1 and gr.items[0].packType == 1 and gr.items[0].mainItem.tempPackIndex == 0
          and any(d.packType == 1 and d.mainItem.tempPackIndex == 1 for d in pn)
          and "20100001" not in sv["Items"] and len(sv["Ext"]["Temp"]) == 1, (gr and [(i.mainItem.itemId, i.packType, i.mainItem.tempPackIndex) for i in gr.items], sv["Ext"]["Temp"]))
    g = c.call(P.new("GatherReq", gatherItem={"Index": 7, "Reward": 200000101, "isLucky": True})); gw = g.get("GatherRsp")
    check("木材のラッキー採取: 普通/高級のどちらか 1 つを ×3（公式記録どおり）", gw and gw.status == 1 and len(gw.items) == 1 and gw.items[0].mainItem.itemId in (20200001, 20200002) and gw.items[0].mainItem.baseItem.num == 3,
          gw and [(i.mainItem.itemId, i.mainItem.baseItem.num) for i in gw.items])
    check("採取の sceneGatherLimit は採った種類（木 = 1）だけ（全種類を送るとクライアントが他の道具の音声も流す）", gw and [x.gatherType for x in gw.sceneGatherLimit.gatherLimits] == [1],
          gw and [x.gatherType for x in gw.sceneGatherLimit.gatherLimits])
    h = c.call(P.new("ChangeSceneChannelReq", scene_id=9999), wait=1.5)
    cl = [n for n in h["_all"].get("PackNotice", []) if n.isClearTempPack]
    sv = save()
    check("探索バッグ: ガーデン・ロータに戻ると isClearTempPack でバッグへ", cl and any(d.mainItem.itemId == 20100001 for d in cl[0].items) and sv["Items"].get("20100001") == 1 and sv["Ext"]["Temp"] == [],
          (h["_order"], sv["Items"].get("20100001")))
    g = c.call(P.new("GatherReq", gatherItem={"Index": 6, "Reward": 100100001, "isLucky": False})).get("GatherRsp")
    check("探索バッグ: ガーデンでの入手は直接バッグへ", g is None or all(i.packType == 0 for i in g.items), g and [i.packType for i in g.items])
    # 2026-12-05: supply boxes / tapes did not count on the tree; a pickup naming an earlier chest gave that chest's contents
    c.call(P.new("ChangeSceneChannelReq", scene_id=1), wait=1.5)
    def badge(): 
        l = c.call(P.new("AbilityBadgeListReq", sceneId=1)).get("AbilityBadgeListRsp")
        return {x.achieveId: x.count for x in l.abilityBadgeAchieves} if l else {}
    b0 = badge()
    r18 = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=18, loc_type=0)); o18 = r18["TreasureBoxOpenRsp"]
    an = {a.achieveId: a.count for n in r18["_all"].get("AchieveNotice", []) for a in n.achieves}
    check("ツリー: 宝箱を開けた応答に AchieveNotice（50101010 の新しい数）が付き、再接続なしで画面に出る",
          an.get(50101010) == b0.get(50101010, 0) + 1, (an, r18["_order"]))
    b1 = badge()
    check("ツリー: 桜庭の宝箱を開けると補給箱の実績 50101010 が +1", b1.get(50101010, 0) == b0.get(50101010, 0) + 1, (b0.get(50101010), b1.get(50101010)))
    r = c.call(P.new("CollectingReq", itemId=10401025))
    b2 = badge()
    check("ツリー: テープ 10401025 を拾うとテープの実績 50101040 が +1", b2.get(50101040, 0) == b0.get(50101040, 0) + 1, (b0.get(50101040), b2.get(50101040)))
    i18 = sorted(d.mainItem.itemId for d in o18.items)
    r = c.call(P.new("TreasureBoxOpenReq", boxType=0, treasureBoxIndex=81, loc_type=0))
    o81 = r["TreasureBoxOpenRsp"]; i81 = sorted(d.mainItem.itemId for d in o81.items)
    pk = r["_all"].get("PackNotice", [])
    check("宝箱: 受け取られていない #18 の中身は次の宝箱を開けたときに持ち物へ（PackNotice）",
          o81.status == 1 and pk and all(i in [d.mainItem.itemId for n in pk for d in n.items] for i in i18), (i18, r["_order"]))
    r = c.call(P.new("TreasureBoxPickupReq", boxType=0, boxIndex=18, pickIndex=-1, loc_type=0))
    got = sorted(d.mainItem.itemId for d in r["TreasureBoxPickupRsp"].items)
    check("宝箱: #81 を開けた直後に #18 の受け取りが来ても、画面に出た #81 の中身を渡す", got == i81 and len(got) > 0, (got, i81))
    r = c.call(P.new("TreasureBoxPickupReq", boxType=0, boxIndex=81, pickIndex=-1, loc_type=0))
    check("宝箱: 二重には受け取れない", len(r["TreasureBoxPickupRsp"].items) == 0, r["_order"])
    c.close()
finally:
    stop(p)

# ---------------------------------------------------------------- 祈願の木 (BlessingTree 101: 2025-11-06 ～ 11-19)
h3, env3 = make_home()
run3 = lambda *a: subprocess.run([EXE, *a], env=env3, capture_output=True)
run3("status"); run3("grant", "125", "200"); run3("bless", "101")
p = start(env3)
try:
    c = Client(); r = login(c)
    check("祈願の木: ログイン時に BlessTreeNotice（新規は空）", "BlessTreeNotice" in r["_order"] and len(r["BlessTreeNotice"].tress) == 0, r["_order"][:14])
    u = c.call(P.new("BlessTreeUnlockReq", defId=101, treeId=21)).get("BlessTreeUnlockRsp")
    check("祈願の木: 前の枝（11）を開く前は開けない", u and u.status != 1, u and u.status)
    u = c.call(P.new("BlessTreeUnlockReq", defId=101, treeId=11)); ur = u.get("BlessTreeUnlockRsp")
    sv = save(h3)
    check("祈願の木: 11 を開く（祈願のかけら 125×10 → 無償晶石 102×100）", ur and ur.status == 1 and [(i.mainItem.itemId) for i in ur.rewards] == [102]
          and sv["Items"].get("125") == 190 and "BlessTreeNotice" in u["_order"] and list(u["BlessTreeNotice"].tress[101].treeIds) == [11], (ur and ur.status, sv["Items"].get("125"), u["_order"]))
    u = c.call(P.new("BlessTreeUnlockReq", defId=101, treeId=21)).get("BlessTreeUnlockRsp")
    sv = save(h3)
    check("祈願の木: 21 で衣装 4200491", u and u.status == 1 and 4200491 in sv.get("Outfits", []), (u and u.status, 4200491 in sv.get("Outfits", [])))
    u = c.call(P.new("BlessTreeUnlockReq", defId=101, treeId=11)).get("BlessTreeUnlockRsp")
    check("祈願の木: 同じ枝は 2 回開けない", u and u.status != 1, u and u.status)
    u = c.call(P.new("BlessTreeUnlockReq", defId=118, treeId=11)).get("BlessTreeUnlockRsp")
    check("祈願の木: 期間外の木は開けない", u and u.status != 1, u and u.status)
    b = c.call(P.new("BlessTreeReq", defId=101)).get("BlessTreeRsp")
    check("祈願の木: BlessTreeReq で開いた枝", b and b.status == 1 and sorted(b.tress.treeIds) == [11, 21], b and list(b.tress.treeIds))
    c.close()
finally:
    stop(p)

# ---------------------------------------------------------------- イベントフィールド (NPC 10211 / 9600102: 2026-10-29 ～ 11-11)
h4, env4 = make_home()
run4 = lambda *a: subprocess.run([EXE, *a], env=env4, capture_output=True)
run4("status"); ev = run4("event")
check("イベント: 一覧（NPC の期間付き 5 件）", len([l for l in ev.stdout.splitlines() if b" 96001" in l]) == 5 and b"9600102" in ev.stdout, ev.stdout[:200])
run4("event", "10211")
off = save(h4).get("ClockOffsetMs", 0)
at = time.time() + off / 1000
check("イベント: event 10211 で開催期間（2026-10-29 15:00 の 12 時間後）へ", abs(at - time.mktime((2026, 10, 30, 3, 0, 0, 0, 0, -1))) < 120, off)
p = start(env4)
try:
    c = Client(); r = login(c)
    e = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=9600102, cost_item_id=6008)).get("DungeonEnterRsp")
    check("イベント: チケット（6008）なしでは入場できない", e and e.status != 1, e and e.status)
    c.close()
finally:
    stop(p)
run4("grant", "6008", "2")
p = start(env4)
try:
    c = Client(); r = login(c)
    e = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=9600102, cost_item_id=6008)).get("DungeonEnterRsp")
    sv = save(h4)
    check("イベント: 入場でチケット 6008 を 1 枚消費（updateItem）", e and e.status == 1 and sv["Items"].get("6008") == 1 and any(d.mainItem.itemId == 6008 for d in e.updateItem),
          (e and e.status, sv["Items"].get("6008"), e and [d.mainItem.itemId for d in e.updateItem]))
    f = c.call(P.new("DungeonFinishReq")).get("DungeonFinishRsp")
    sv = save(h4)
    check("イベント: クリアで報酬 ゴーストメダル 6007 ×60", f and f.status == 1 and [i.mainItem.itemId for i in f.rewards] == [6007] and sv["Items"].get("6007") == 60,
          (f and [i.mainItem.itemId for i in f.rewards], sv["Items"].get("6007")))
    f = c.call(P.new("DungeonFinishReq")).get("DungeonFinishRsp")
    check("イベント: 同じ入場で 2 回目の報酬は出ない", f and len(f.rewards) == 0 and save(h4)["Items"].get("6007") == 60, f and len(f.rewards))
    c.call(P.new("DungeonExitReq"))
    e = c.call(P.new("DungeonEnterReq", char1=101001, dungeon_id=11110)).get("DungeonEnterRsp")
    check("イベント: 通常ダンジョンはチケットを使わない", e and e.status == 1 and len(e.updateItem) == 0 and save(h4)["Items"].get("6008") == 1, e and e.status)
    c.close()
finally:
    stop(p)

# ---------------------------------------------------------------- 伐採斧 (tree 1-1) without the characters (調査報告 2026-12-05)
run("grant", "301", "5")
edit_save(lambda d: (d.__setitem__("Level", 10), d.__setitem__("SceneId", 9999)))  # in ガーデン・ロータ (a field would put the axe in the 探索バッグ)
p = start()
try:
    c = Client(); r = login(c)
    b = c.call(P.new("AbilityBadgePageBoxActiveReq", page=1, boxId=1)); br = b.get("AbilityBadgePageBoxActiveRsp")
    shown = [(d.mainItem.itemId, d.mainItem.itemTag) for d in br.items] if br else []
    cards = [d.mainItem.itemId for n in b["_all"].get("PackNotice", []) for d in n.items if d.mainItem.itemTag == 7]  # EBagItemTag_Card
    check("ツリー 1-1: 伐採斧 1002001 と機能 100000013 だけを表示し、既存キャラのカードを入れない（装備の更新は PackNotice）",
          br and br.status == 1 and sorted(i for i, _ in shown) == [1002001, 100000013] and all(t != 7 for _, t in shown) and cards,
          (br and br.status, shown, cards))
    c.close()
finally:
    stop(p)

# ---------------------------------------------------------------- amulet audit (2026-12-05): counts read from the save
def amulet_save(d):
    f = d["Field"]
    f["Missions"].update({"1001": {"Type": 1, "State": 3, "FinishTimes": 1}, "1002": {"Type": 1, "State": 3, "FinishTimes": 1},
                          "2001": {"Type": 1, "State": 3, "FinishTimes": 1}, "1003": {"Type": 0, "State": 3, "FinishTimes": 1}})
    f["Areas"].update({str(1000 + i): {"SceneId": 1, "State": 1, "Level": 1, "Rewarded": True} for i in range(1, 5)})
    f["GatherTotal"].update({"1:0": 12, "1:1": 3, "1:2": 4, "1:3": 5, "1:4": 6, "2:1": 9})
    f["Challenges"].update({"200001": {"State": 0, "Win": True}, "200002": {"State": 3, "Rewarded": True}, "200003": {"State": 1}})
    f["Riddles"].update({"100001": {"State": 0, "Win": True}})
    d.setdefault("Ext", {})["BadgeAchRewarded"] = [50101100]; d["Ext"].pop("BadgeRewardRecount", None)  # claimed on the recorded count (before 2.27)
    f["Dungeons"]["120101"] = {"Finish": 1}; d["SceneId"] = 9999  # 戦闘演習[I] (桜庭・昼, WorldID 1), swept from the garden
    d["Quests"].extend([{"Id": 301000 + i, "Status": 3, "Conds": []} for i in range(1, 7)] +
                       [{"Id": 301100, "Status": 1, "Conds": []}, {"Id": 351001, "Status": 3, "Conds": []}])
run("grant", "10", "100")
edit_save(amulet_save)
p = start()
try:
    c = Client(); r = login(c)
    l0 = c.call(P.new("AbilityBadgeListReq")).get("AbilityBadgeListRsp")
    d0 = {x.achieveId: x.count for x in l0.abilityBadgeAchieves}.get(50101160, 0) if l0 else 0
    sw = c.call(P.new("DungeonSweepReq", dungeon_id=120101)).get("DungeonSweepRsp")
    l = c.call(P.new("AbilityBadgeListReq")).get("AbilityBadgeListRsp")
    got = {x.achieveId: x.count for x in l.abilityBadgeAchieves} if l else {}
    check("アミュレット: 異変フィールドの掃討（ガーデンから）は所属のフィールド（桜庭・昼 50101160）に +1", sw and sw.status == 1 and got.get(50101160, 0) == d0 + 1, (sw and sw.status, d0, got.get(50101160)))
    want = {50101070: 2, 50201070: 1, 50101100: 3, 50101101: 4, 50101150: 5, 50101151: 6, 55101150: 1,
            50101180: 10, 50101181: 12, 50101210: 3, 50101200: 4, 50101190: 5, 50101220: 6, 50201210: 9, 50101130: 1}
    bad = {k: (got.get(k), v) for k, v in want.items() if got.get(k) != v}
    if got.get(50101120, 0) < 2: bad[50101120] = (got.get(50101120), ">=2")  # earlier blocks may have cleared one too
    check("アミュレット: 絶景・エリア・サブクエスト・採取5種・挑戦・謎解きをセーブ（マップ）から数える（上限で止まる）", not bad, bad)
    check("アミュレット: 戦闘任務は絶景に数えない・進行中のサブクエストは数えない", got.get(50301070) is None and got.get(50101152) == 6, (got.get(50301070), got.get(50101152)))
    # 数え直し前（記録の数）で受け取った 50101100 は、ツールの数で目標（3）に達したらもう一度受け取れる（2026-12-07）
    ar = c.call(P.new("AbilityBadgeAchieveRewardReq", achieveIds=[50101100, 50101180])).get("AbilityBadgeAchieveRewardRsp")
    amu = sum(d.mainItem.baseItem.num for d in ar.items if d.mainItem.itemId == 301) if ar else 0
    check("アミュレット: 数え直し前に受け取った実績も、ツールの数で達成すれば受け取れる（301 ×2）", ar and ar.status == 1 and sorted(ar.achieveIds) == [50101100, 50101180] and amu == 2, ar and (ar.status, list(ar.achieveIds), amu))
    ar = c.call(P.new("AbilityBadgeAchieveRewardReq", achieveIds=[50101100])).get("AbilityBadgeAchieveRewardRsp")
    check("アミュレット: 同じ実績は 2 回受け取れない", ar and ar.status != 1, ar and ar.status)
    c.close()
finally:
    stop(p)

# ---------------------------------------------------------------- life skill effects (仕様 2026-12-07: 習得したスキルの効果が出る)
def learn(d, life, skill, lv):
    l = d.setdefault("Life", {}).setdefault(str(life), {"Level": 1, "Proficiency": 0})
    l.setdefault("Skills", {})[str(skill)] = {"Lv": lv, "Start": 0, "Until": 0}
edit_save(lambda d: learn(d, 3, 34500, 10))  # 制作 ワークライフバランス Lv10: エネルギーを 10 回復
p = start()
try:
    c = Client(); login(c)
    # 「制作成功後にエネルギーを10回復」: a failure costs all of it (仕様 2026-12-20)
    seen = {}
    for _ in range(12):
        e0 = save()["Items"].get(str(ENERGY), 0)
        m = c.call(P.new("MakePropReq", make_id=MAKE)).get("MakePropRsp")
        if not m or m.status != 1: break
        seen[m.lifeCommonResult.isSuccess] = e0 - save()["Items"].get(str(ENERGY), 0)
        if True in seen: break
    check("制作スキル（ワークライフバランス Lv10）: 成功するとエネルギー 50 のうち 10 が戻る", seen.get(True) == 40 and seen.get(False, 50) == 50, seen)
    c.close()
finally:
    stop(p)
edit_save(lambda d: learn(d, 3, 34500, 0))
p = start()
try:
    c = Client(); login(c)
    m = c.call(P.new("MakePropReq", make_id=MAKE)).get("MakePropRsp")
    check("制作スキル: 習得していなければ何も戻らない", m and m.status == 1 and (len(m.lifeCommonResult.skillReturnItems) == 0 or not m.lifeCommonResult.isSuccess), m and list(m.lifeCommonResult.skillReturnItems))
    c.close()
finally:
    stop(p)

# 料理の効果時間・家具の配置上限・いいねの回数（2026-12-07）
FOOD = 5013023  # CookAffect: buff 5013023, 900 s
run("grant", str(FOOD), "2")
def food_like_save(d, skills):
    for life, skill, lv in skills: learn(d, life, skill, lv)
    d["SceneId"] = 9999; d["ChannelId"] = 2  # another garden (open channel)
    d.setdefault("Ext", {})["LikesUsed"] = 0
for skills, dur, limit, likes in (([(1, 30300, 0), (3, 34200, 0), (3, 34300, 0)], 900, 50000, 10),
                                  ([(1, 30300, 1), (3, 34200, 3), (3, 34300, 2)], 990, 80000, 13)):
    edit_save(lambda d: food_like_save(d, skills))
    p = start()
    try:
        c = Client(); r = login(c)
        lb = [b for x in r["PlayerMainDataRsp"].player_buffs if x.systemType == 2 for b in x.buffLst] if "PlayerMainDataRsp" in r else None
        t0 = int(time.time()) + r["PlayerMainDataRsp"].player_time_offset  # the client's clock (an open channel has its own date)
        u = c.call(P.new("ItemUseReq", itemId=FOOD, num=1))
        bn = u.get("PlayerBuffNotice")
        bl = [(b.buffId, b.endTime - t0) for x in bn.player_buffs for b in x.buffLst if x.systemType == 2] if bn else []
        check(f"料理: 食べると LIFE バフ 5013023 が {dur} 秒（料理の効果時間 Lv{skills[0][2]}）", u.get("ItemUseRsp") and len(bl) == 1 and bl[0][0] == FOOD and abs(bl[0][1] - dur) <= 2, (bl, u["_order"]))
        gi = c.call(P.new("GetGardenInfoReq")).get("GetGardenInfoRsp")
        check(f"家具の配置上限は {limit}（50000 + 収納の達人 Lv{skills[1][2]}）", gi and gi.gardenInfo.furnitureLimitNum == limit, gi and gi.gardenInfo.furnitureLimitNum)
        lk = c.call(P.new("DoLikesReq")).get("DoLikesRsp")
        check(f"いいね: 1 日 {likes} 回（10 + パッション Lv{skills[2][2]}）、1 回で残り {likes - 1}", lk and lk.status == 1 and lk.leftLikeNums == likes - 1 and lk.likeNums >= 1, lk and (lk.status, lk.leftLikeNums, lk.likeNums))
        c.close()
    finally:
        stop(p)
check("料理: 効果中のバフはログインで LIFE に載る（2 回目のログイン）", lb is not None and any(b.buffId == FOOD for b in lb), lb)
edit_save(lambda d: d["Ext"].__setitem__("LikesUsed", 13))
p = start()
try:
    c = Client(); login(c)
    lk = c.call(P.new("DoLikesReq")).get("DoLikesRsp")
    check("いいね: 回数を使い切ると TIPS_LIKES_NUM_LIMIT", lk and lk.status == 903, lk and lk.status)
    c.close()
finally:
    stop(p)

# ラプラスツリー: 宝箱・討伐・遭遇戦・異変フィールドの数をツールのログから 1 回だけ数え直す（v0.4.9）
h5, env5 = make_home()
subprocess.run([EXE, "status"], env=env5, capture_output=True)
uid = save(h5)["UserId"]
os.makedirs(os.path.join(h5, "logs"), exist_ok=True)
lines = ["22:00:00 INFO  OverField Offline Toolkit v0.4.8 起動",
         "22:00:01 INFO  ログイン UID 123 シーン 1 チャンネル 1",
         "22:00:02 INFO  宝箱 3001（シーン 1 #5、1回限り）を開封",          # another save: not counted
         f"22:00:03 INFO  ログイン UID {uid + 476000}（内部 ID {uid}） シーン 9999 チャンネル 1",  # the shown UID + the internal ID, as Handlers logs it
         "22:00:04 INFO  シーン 1 チャンネル 1"]
lines += [f"22:01:0{i} INFO  宝箱 3001（シーン 1 #{i}、1回限り）を開封" for i in range(5)]
lines += ["22:02:00 INFO  [1] <- MonsterDeadReq"] * 3
lines += ["22:03:00 INFO  ダンジョン 120101 をクリア（1 回目）", "22:03:30 INFO  ダンジョン 120101 を掃討",
          "22:04:00 INFO  セーブデータを「既定」から「TEST」に切り替えました（空（新規アカウント））",
          "22:04:01 INFO  [1] <- MonsterDeadReq"]                          # after the switch: not counted
open(os.path.join(h5, "logs", "server.log"), "w", encoding="utf-8").write("\n".join(lines) + "\n")
pk = [{"name": "PlayerLoginRsp", "json": {"analysisAccountId": str(uid)}},
      {"name": "SceneDataNotice", "json": {"data": {"sceneId": 1}}},
      {"name": "BattleEncounterStateUpdateReq", "json": {"encounterId": 1073}},
      {"name": "BattleEncounterStateUpdateReq", "json": {"encounterId": 1073, "battleState": "Finish"}},
      {"name": "BattleEncounterStateUpdateReq", "json": {"encounterId": 1073, "battleState": "Finish"}},  # same finish again
      {"name": "PlayerLoginRsp", "json": {"analysisAccountId": "999"}},
      {"name": "BattleEncounterStateUpdateReq", "json": {"encounterId": 1074, "battleState": "Finish"}}]
open(os.path.join(h5, "logs", "packets_offline.jsonl"), "w", encoding="utf-8").write("".join(json.dumps(x, ensure_ascii=False) + "\n" for x in pk))
edit_save(lambda d: d.setdefault("Ext", {}).setdefault("BadgeTool", {}).update({"50101010": 2, "50101170": 7}), h5)
p = start(env5)
try:
    c = Client(); login(c)
    l = c.call(P.new("AbilityBadgeListReq")).get("AbilityBadgeListRsp")
    got = {x.achieveId: x.count for x in l.abilityBadgeAchieves} if l else {}
    check("ログから数え直し: このセーブの宝箱 5・異変フィールド 2・遭遇戦 1（別のセーブ・切り替え後の行は数えない）",
          got.get(50101010) == 5 and got.get(50101160) == 2 and got.get(50101140) == 1, (got.get(50101010), got.get(50101160), got.get(50101140)))
    check("ログから数え直し: 今の数のほうが多ければそのまま（討伐 7 > ログの 3）", got.get(50101170) == 7, got.get(50101170))
    c.close()
finally:
    stop(p)
x = save(h5)["Ext"]
check("ログから数え直し: 1 回だけ（BadgeLogImported）", x.get("BadgeLogImported") is True and x["BadgeTool"].get("50101010") == 5, (x.get("BadgeLogImported"), x["BadgeTool"].get("50101010")))

# ---------------------------------------------------------------- a recorded account (optional)
cap = os.environ.get("OF_TEST_CAPTURE", "")
if cap and glob.glob(os.path.join(cap, "*", "packets*.jsonl")):
    h2, env2 = make_home()
    run2 = lambda *a: subprocess.run([EXE, *a], env=env2, capture_output=True)
    run2("import", *sorted(glob.glob(os.path.join(cap, "*")))); run2("status")
    p = start(env2)
    try:
        c = Client(); r = login(c)
        x = save(h2).get("Ext", {})
        check("記録: メール・イベント・キャラ実績を取り込む", x.get("Seeded") and len(x.get("Mails", [])) > 0 and len(x.get("Sign", {})) > 0 and len(x.get("CharAch", {})) > 0,
              (len(x.get("Mails", [])), len(x.get("Sign", {})), len(x.get("CharAch", {}))))
        check("記録: ログイン時のイベント通知は保存から作る", "ActivitySignInDataNotice" in r["_order"] and len(r["ActivitySignInDataNotice"].info) == len(x.get("Sign", {})), r["_order"][:12])
        g = c.call(P.new("GetMailsReq")).get("GetMailsRsp")
        check("記録: 祈願の木の開放状況を取り込む", len(x.get("Bless", {})) > 5 and "BlessTreeNotice" in r["_order"] and len(r["BlessTreeNotice"].tress) == len(x.get("Bless", {})), len(x.get("Bless", {})))
        check("記録: GetMailsRsp に記録のメール", g and g.status == 1 and len(g.mails) == len(x.get("Mails", [])), g and len(g.mails))
        unclaimed = [m for m in (g.mails if g else []) if m.mail_state in (0, 2) and (len(m.reward) or len(m.items))]
        o = c.call(P.new("OperateMailsReq", operate_type=4, mail_id=0)).get("OperateMailsRsp")
        check("記録: 一括受取 OK（未受取 %d 通）" % len(unclaimed), o and o.status == 1 and (len(unclaimed) == 0 or len(o.claim_result) > 0), o and (o.status, len(o.claim_result)))
        c.close()
    finally:
        stop(p)
else:
    print("SKIP 記録からの取り込み（OF_TEST_CAPTURE 未設定）")

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
