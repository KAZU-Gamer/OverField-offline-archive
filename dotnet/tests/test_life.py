"""2026-12-03 retest (2.11): energy, fishing, gathering tools on every character, paid purchases.

  * a new account starts with 600 energy (Player_Energy_Max_Count) and PlayerEnergyInfoReq reports it
  * FishingReq: immediate FishingRsp (events, wait), FishingResultNotice after the wait, energy -1
  * cancel: no result; energy 0: EnergyNotEnough every time (no stuck state)
  * PlayerEnergyBuyReq: 30 x item 102 -> +200 energy, then the next tier
  * a bought rod / gloves are put on every character (emote check reads the character's slot)
  * /pay/openCenter/getPayUrl answers without a payment page
  * `paypatch apply/restore` on a copy of the cached code patch bundle (skipped without the game)
Runs against dist/OverFieldOffline.exe.
"""
import glob, json, os, shutil, subprocess, sys, time, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(HERE, "test_world.py"), encoding="utf-8").read()
exec(src[:src.index("def quests(r):")])  # helpers: check, Client, make_home, start, login, run, save

ROD, GLOVES = 1006001, 1001001
ENERGY = 11

def stop(p):
    p.terminate()
    try: p.wait(5)
    except Exception: p.kill()

def listen(c, secs):
    """Collect every packet for secs seconds (pushes such as FishingResultNotice)."""
    got = []; end = time.time() + secs; c.s.settimeout(0.3)
    while time.time() < end:
        try: data = c.s.recv(1 << 20)
        except Exception: continue
        if not data: break
        got += c.fr.feed(data)
    out = {"_all": {}}
    for pk, _ in got:
        m = pk.decode(); out.setdefault(pk.name, m); out["_all"].setdefault(pk.name, []).append(m)
    out["_order"] = [pk.name for pk, _ in got]
    return out

def items_of(r):
    return {d.mainItem.itemId: d.mainItem.baseItem.num for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("baseItem")}

def edit_save(fn):
    path = os.path.join(home, "data", "save.json")
    d = json.load(open(path, encoding="utf-8")); fn(d)
    json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)

# ---------------------------------------------------------------- energy at start, rod on every character
run("grant", str(ROD))
p = start()
try:
    c = Client(); r = login(c)
    m = r.get("PlayerMainDataRsp")
    chars = list(m.characters) if m else []
    check("新規キャラの開始エネルギーは 600", save()["Items"].get(str(ENERGY)) == 600, save()["Items"].get(str(ENERGY)))
    check("購入済みの釣り竿が全キャラに装備される", chars and all(ch.characterAppearance.fishingRodInstanceId != 0 for ch in chars),
          [ch.characterAppearance.fishingRodInstanceId for ch in chars])
    e = c.call(P.new("PlayerEnergyInfoReq")).get("PlayerEnergyInfoRsp")
    check("PlayerEnergyInfoRsp: エネルギー 600・購入 0 回", e and e.status == 1 and e.energyItem.mainItem.baseItem.num == 600 and e.energyBuyNum == 0,
          e and (e.status, e.energyItem.mainItem.baseItem.num, e.energyBuyNum))

    # ------------------------------------------------------------ fishing
    rodInst = chars[0].characterAppearance.fishingRodInstanceId if chars else 0
    r = c.call(P.new("FishingReq", fishing_rod_id=rodInst, fishing_pond_id=1))
    f = r.get("FishingRsp")
    wait = f.fishingEventResult.costTime if f else 0
    check("FishingRsp: 成功・待ち時間 3〜20 秒・イベントあり", f and f.status == 1 and 3 <= wait <= 20 and len(f.fishingEventResult.fishingEventList) > 0,
          f and (f.status, wait, len(f.fishingEventResult.fishingEventList)))
    check("FishingRsp: costEndurance は竿の耐久の消費（釣れたら 1 + 耐久-5 のイベントごとに 5。エネルギーではない）", f and f.fishingEventResult.costEndurance == (1 if len(f.fishingEventResult.fishInfos) else 0) + 5 * sum(1 for e in f.fishingEventResult.fishingEventList if e.ID in (100, 300) and e.index == 1), f and f.fishingEventResult.costEndurance)
    got = listen(c, wait + 3)
    res = got.get("FishingResultNotice")
    check("待ち時間後に FishingResultNotice が届く", res is not None and res.status == 1, got["_order"])
    check("釣りの結果でエネルギーが 599 になる", items_of(got).get(ENERGY) == 599, items_of(got))
    fished = bool(f and len(f.fishingEventResult.fishInfos))
    fishItems = [d.mainItem.itemId for d in res.items if d.mainItem.itemTag != 3 and d.mainItem.itemId != ENERGY and not str(d.mainItem.itemId).startswith("50210")] if res else []  # the notice also lists the bait and energy left (公式どおり)
    check("魚が掛かった場合は魚を入手（空振りなら入手なし）", (len(fishItems) > 0) == fished, (fished, fishItems))

    # cancel
    r = c.call(P.new("FishingReq", fishing_rod_id=rodInst, fishing_pond_id=1))
    w2 = r.get("FishingRsp").fishingEventResult.costTime
    rr = c.call(P.new("FishingReq", is_cancel=True)); rc = rr.get("FishingRsp")
    check("中止: FishingRsp isCancel", rc and rc.status == 1 and rc.isCancel, rr["_order"])
    got = listen(c, w2 + 2)
    check("中止後は結果もエネルギー消費もない", "FishingResultNotice" not in got["_order"] and save()["Items"].get(str(ENERGY)) == 599, (got["_order"], save()["Items"].get(str(ENERGY))))
    ids = set()
    for _ in range(25):
        f = c.call(P.new("FishingReq", fishing_rod_id=rodInst, fishing_pond_id=1)).get("FishingRsp")
        ids |= {e.ID for e in f.fishingEventResult.fishingEventList} if f else set()
        c.call(P.new("FishingReq", is_cancel=True))
    check("未習得の釣りスキルのイベント（210/220/230）は出ない", ids and not ids & {210, 220, 230}, sorted(ids))
    c.close()
finally:
    stop(p)

# ---------------------------------------------------------------- rod durability and bait (ユーザー指定 2026-12-07)
BAIT = 5021004
run("grant", str(BAIT), "2")
def rods(r):
    return [d.mainItem.weapon.durability for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("weapon") and d.mainItem.weapon.weaponId == ROD]
def rod_save():
    return next(w for w in save()["Weapons"] if w["WeaponId"] == ROD)
edit_save(lambda d: [w.update(Durability=0) for w in d["Weapons"] if w["WeaponId"] == ROD])
p = start()
try:
    c = Client(); login(c)
    # the live client sends the rod's weapon ID and the bait box (recording 2026-12-03: fishingRodId 1006010, fishingBoxId 5021004)
    r = c.call(P.new("FishingReq", fishing_box_id=BAIT, fishing_rod_id=ROD, fishing_pond_id=1001))
    f = r.get("FishingRsp")
    full = rods(r)
    check("耐久 0 の竿で釣りを始めると耐久が最大に戻る（PackNotice の武器）", f and f.status == 1 and full and full[0] > 0, (r["_order"], full))
    wear = f.fishingEventResult.costEndurance if f else 0
    ev = [e.ID for e in f.fishingEventResult.fishingEventList] if f else []
    expect = (1 if f and len(f.fishingEventResult.fishInfos) else 0) + 5 * sum(1 for e in f.fishingEventResult.fishingEventList if e.ID in (100, 300) and e.index == 1)
    check("costEndurance = 釣れたら 1 + 「耐久-5」のイベントごとに 5", wear == expect, (wear, expect, ev))
    got = listen(c, f.fishingEventResult.costTime + 2)
    check("結果で餌が 1 つ減る（釣れても釣れなくても）", save()["Items"].get(str(BAIT)) == 1, save()["Items"].get(str(BAIT)))
    rn = [n for n in got if type(n).__name__ == "FishingResultNotice"] if isinstance(got, list) else got.get("_all", {}).get("FishingResultNotice", [])
    ids = [(d.mainItem.itemId, d.mainItem.baseItem.num) for n in rn for d in n.items]
    check("結果の通知に餌と活力の残りが入る（公式どおり。釣れなくても）", ids[:1] == [(BAIT, 1)] and len(ids) >= 2, ids)
    check("結果で竿の耐久が costEndurance だけ減る", rod_save().get("Durability") == full[0] - wear, (rod_save().get("Durability"), full, wear))
    c.close()
finally:
    stop(p)
edit_save(lambda d: d["Items"].update({str(BAIT): 0}))
p = start()
try:
    c = Client(); login(c)
    f = c.call(P.new("FishingReq", fishing_box_id=BAIT, fishing_rod_id=ROD, fishing_pond_id=1001)).get("FishingRsp")
    check("餌がなければ釣りを始められない", f and f.status != 1, f and f.status)
    c.close()
finally:
    stop(p)

# ---------------------------------------------------------------- energy 0, energy buy, gloves on every character
today = time.strftime("%Y%m%d", time.localtime(time.time() - 5 * 3600))
edit_save(lambda d: (d["Items"].__setitem__(str(ENERGY), 0), d.__setitem__("EnergyDay", today), d["Items"].__setitem__("102", 100)))
run("grant", str(GLOVES))
sv = save()
gl = [w["Instance"] for w in sv["Weapons"] if w["WeaponId"] == GLOVES]
check("採集手袋の入手で空き枠の全キャラに装備", gl and all(ch["Appearance"]["CollectionGloves"] == gl[0] for ch in sv["Characters"]),
      [ch["Appearance"]["CollectionGloves"] for ch in sv["Characters"]])
p = start()
try:
    c = Client(); login(c)
    codes = [c.call(P.new("FishingReq", fishing_pond_id=1)).get("FishingRsp") for _ in range(3)]
    check("エネルギー 0: 3 回とも EnergyNotEnough(827)", all(x is not None and x.status == 827 for x in codes), [x and x.status for x in codes])
    b = c.call(P.new("PlayerEnergyBuyReq"))
    br = b.get("PlayerEnergyBuyRsp")
    check("エネルギー購入: 成功・1 回目", br and br.status == 1 and br.energyBuyNum == 1, br and (br.status, br.energyBuyNum))
    check("エネルギー購入: 102 を 30 消費して +200", items_of(b).get(ENERGY) == 200 and items_of(b).get(102) == 70, items_of(b))
    e = c.call(P.new("PlayerEnergyInfoReq")).get("PlayerEnergyInfoRsp")
    check("購入後の PlayerEnergyInfoRsp", e and e.energyBuyNum == 1 and e.energyItem.mainItem.baseItem.num == 200, e and (e.energyBuyNum, e.energyItem.mainItem.baseItem.num))
    f = c.call(P.new("FishingReq", fishing_pond_id=1)).get("FishingRsp")
    check("エネルギー回復後は釣りができる", f and f.status == 1, f and f.status)
    c.call(P.new("FishingReq", is_cancel=True))
    c.close()

    # ------------------------------------------------------------ paid purchase page
    req = urllib.request.Request("http://127.0.0.1:18881/pay/openCenter/getPayUrl", data=b"goodsId=1", method="POST")
    body = urllib.request.urlopen(req, timeout=5).read().decode()
    check("getPayUrl: 決済ページを開かない応答（status:true を含まない）", '"status":true' not in body.replace(" ", ""), body)
finally:
    stop(p)

# ---------------------------------------------------------------- code patch (copy of the real cache bundle)
GAME = r"C:\Program Files (x86)\Steam\steamapps\common\OverField"
if os.path.isdir(GAME):
    fake = os.path.join(home, "fakegame")
    for fpath in glob.glob(os.path.join(GAME, r"launcher_Data\yoo\DefaultPackage\CacheFiles\*\*\__data")):
        if os.path.getsize(fpath) < 16 * 1024:
            rel = os.path.relpath(fpath, GAME)
            os.makedirs(os.path.dirname(os.path.join(fake, rel)), exist_ok=True)
            shutil.copy(fpath, os.path.join(fake, rel))
    cfgp = os.path.join(home, "config.json")
    cfg = json.load(open(cfgp)); cfg["GameDir"] = fake; json.dump(cfg, open(cfgp, "w"))
    out = lambda *a: run(*a).stdout.decode("cp932", "replace")
    st0 = out("paypatch")
    if "公式" in st0:
        before = {f: open(f, "rb").read() for f in glob.glob(os.path.join(fake, r"launcher_Data\yoo\DefaultPackage\CacheFiles\*\*\__data"))}
        st1 = out("paypatch", "apply")
        changed = [f for f, b in before.items() if open(f, "rb").read() != b]
        check("paypatch apply: 1 ファイルだけ同じサイズで書き換え", len(changed) == 1 and os.path.getsize(changed[0]) == len(before[changed[0]]), changed)
        check("paypatch apply: 状態が「解除済み」", "解除済み" in st1, st1.strip())
        st2 = out("paypatch", "restore")
        check("paypatch restore: 元のファイルに戻る", all(open(f, "rb").read() == b for f, b in before.items()) and "公式" in st2, st2.strip())
        # offline server: patched while running, put back by a clean stop (2.18)
        p2 = subprocess.Popen([EXE, "run"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            time.sleep(4)
            check("run 中: コードパッチは解除済み", any(open(f, "rb").read() != b for f, b in before.items()), "unchanged")
            open(os.path.join(home, "data", "stop"), "w").close()
            p2.wait(timeout=20)
            check("run の停止でコードパッチが元に戻る", all(open(f, "rb").read() == b for f, b in before.items()), out("paypatch").strip())
            check("停止後にバックアップが残らない", not glob.glob(os.path.join(fake, r"launcher_Data\yoo\DefaultPackage\CacheFiles\*\*\__data.offline_orig")))
        finally:
            if p2.poll() is None: p2.kill(); p2.wait()
    else:
        print("SKIP paypatch (公式のコードパッチなし: " + st0.strip() + ")")
else:
    print("SKIP paypatch (ゲーム未インストール)")

ok = sum(results)
print(f"\n{ok}/{len(results)} passed" + (" -> ALL PASS" if ok == len(results) else " -> FAILURES"))
sys.exit(0 if ok == len(results) else 1)
