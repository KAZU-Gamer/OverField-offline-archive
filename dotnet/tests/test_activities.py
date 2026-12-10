"""2.31 (report 2026-12-08): features taken from the game's own data.

  * gacha: 衣装チケット (107) per draw on character banners, records in seconds
  * month card (item 118): +30 days, the daily 無償晶石 102 ×90, MainData monthCardOverDueTime in seconds
  * stamina (item 10): PlayerVitalityReq / BuyReq (102 ×50 -> +60, buy count)
  * ガチャマシン (ActivityTurntable): login notice, the discounted first single draw (108 ×6), 10-draw with coins (126), records
  * 有償晶石 (108) pays a 無償晶石 (102) shortfall
  * name change: the second name costs 102 ×10
Runs against dist/OverFieldOffline.exe.
"""
import json, os, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(HERE, "test_world.py"), encoding="utf-8").read()
exec(src[:src.index("def quests(r):")])  # helpers: check, Client, make_home, start, login, run, save

def stop(p):
    p.terminate()
    try: p.wait(5)
    except Exception: p.kill()

def items_of(r):
    return {d.mainItem.itemId: d.mainItem.baseItem.num for n in r["_all"].get("PackNotice", []) for d in n.items if d.mainItem.HasField("baseItem")}

def num(i): return save()["Items"].get(str(i), 0)

run("grant", "102", "3000"); run("grant", "104", "10")
run("grant", "118", "7"); run("grant", "127", "1")
run("grant", "126", "10")
run("grant", "108", "30")
p = start()
try:
    c = Client(); r = login(c)
    m = r.get("PlayerMainDataRsp")
    check("MainData: マンスリーパスなし (monthCardOverDueTime 0)", m and m.monthCardOverDueTime == 0, m and m.monthCardOverDueTime)
    tn = r["_all"].get("ActivityTurntableDataNotice", [])
    acts = [a for n in tn for a in n.activities]
    check("ログイン時に開催中のガチャマシンを通知（時刻は ms）", acts and all(a.closeTime > 10**12 and len(a.items) > 0 for a in acts),
          [(a.activityId, a.closeTime, len(a.items)) for a in acts])

    # ------------------------------------------------------------ gacha
    g = c.call(P.new("GachaReq", gachaId=2000, isSingle=False), wait=2.0)
    gr = g.get("GachaRsp")
    check("通常募集 10 連: 成功", gr and gr.status == 1 and len(gr.items) == 10, gr and gr.status)
    t107 = num(107)
    check("衣装チケット (107) が 1 回ごとに付く（10 連で 500 以上）", t107 >= 500, t107)
    rec = c.call(P.new("GachaRecordReq", gachaId=2000, page=1)).get("GachaRecordRsp")
    now = time.time()
    check("募集履歴の時刻は秒", rec and rec.records and all(abs(x.gachaTime - now) < 3 * 86400 for x in rec.records), rec and [x.gachaTime for x in rec.records[:2]])

    # ------------------------------------------------------------ month card
    before102 = num(102)
    r = c.call(P.new("ItemUseReq", itemId=118, num=7), wait=1.5)
    u = r.get("ItemUseRsp"); mc = r.get("MonthCardNotice")
    days = (mc.over_due_time - now) / 86400 if mc else 0
    check("マンスリーパス(1日) ×7 を使うと 7 日（期限は秒）", u and u.status == 1 and mc and 6.9 <= days <= 7.1, (u and u.status, mc and mc.over_due_time, days))
    check("その日の 102 ×90 が付く", mc and num(102) - before102 == 90 and mc.isRewardToday, (num(102) - before102, mc and mc.isRewardToday))
    check("アイテム 118 は消費される", num(118) == 0, num(118))
    r = c.call(P.new("ItemUseReq", itemId=127, num=1), wait=1.5)
    mc = r.get("MonthCardNotice"); days = (mc.over_due_time - now) / 86400 if mc else 0
    check("アクティベートカード (127) で +30 日、同じ日の報酬は重ねない", mc and 36.9 <= days <= 37.1 and num(102) - before102 == 90 and num(127) == 0, (mc and days, num(102) - before102))

    # ------------------------------------------------------------ stamina
    v = c.call(P.new("PlayerVitalityReq")).get("PlayerVitalityRsp")
    v0 = v.items[0].mainItem.baseItem.num if v and v.items else -1
    check("PlayerVitalityRsp: スタミナと購入 0 回", v and v.status == 1 and v.vitalityBuyNum == 0 and v0 >= 0, v and (v.status, v0))
    b102 = num(102)
    b = c.call(P.new("PlayerVitalityBuyReq")).get("PlayerVitalityBuyRsp")
    check("スタミナ購入: 102 ×50 → +60、購入 1 回", b and b.status == 1 and b.vitalityBuyNum == 1 and b.items[0].mainItem.baseItem.num == v0 + 60 and b102 - num(102) == 50,
          b and (b.status, b.vitalityBuyNum, b.items[0].mainItem.baseItem.num if b.items else None, b102 - num(102)))

    # ------------------------------------------------------------ turntable
    if acts:
        aid = acts[0].activityId
        p108, p126 = num(108), num(126)
        d = c.call(P.new("ActivityTurntableDrawReq", activity_id=aid, draw_times=1), wait=1.5)
        dr = d.get("ActivityTurntableDrawRsp")
        check("ガチャマシン: 初回の単発は 有償晶石 ×6（コインは減らない）", dr and dr.status == 1 and len(dr.rewardIndexes) == 1 and p108 - num(108) == 6 and num(126) == p126,
              dr and (dr.status, p108 - num(108), p126 - num(126)))
        nt = d.get("ActivityTurntableDataNotice")
        a2 = next((a for a in nt.activities if a.activityId == aid), None) if nt else None
        check("... 通知で singleDiscount が使用済みになる", a2 is not None and a2.singleDiscount, a2 and a2.singleDiscount)
        d = c.call(P.new("ActivityTurntableDrawReq", activity_id=aid, draw_times=10), wait=1.5)
        dr = d.get("ActivityTurntableDrawRsp")
        check("ガチャマシン 10 回: コイン 126 ×10", dr and dr.status == 1 and len(dr.rewardIndexes) == 10 and num(126) == p126 - 10,
              dr and (dr.status, len(dr.rewardIndexes), p126 - num(126)))
        rr = c.call(P.new("ActivityTurntableRecordReq", activity_id=aid, page=1)).get("ActivityTurntableRecordRsp")
        check("ガチャマシンの履歴（11 件・1 ページ 10 件）", rr and rr.totalPage == 2 and len(rr.records) == 10, rr and (rr.totalPage, len(rr.records)))

    # ------------------------------------------------------------ paid crystal fallback
    edit = json.load(open(os.path.join(home, "data", "save.json"), encoding="utf-8"))
    c.close()
finally:
    stop(p)

# 102 = 0, 108 = 100: the stamina purchase takes 有償晶石 for the shortfall
path = os.path.join(home, "data", "save.json")
d = json.load(open(path, encoding="utf-8")); d["Items"]["102"] = 20; d["Items"]["108"] = 100
json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client(); login(c)
    b = c.call(P.new("PlayerVitalityBuyReq")).get("PlayerVitalityBuyRsp")
    # 2nd purchase of the day: 102 ×100 (20 free + 80 paid)
    check("無償晶石の不足分を有償晶石で払う", b and b.status == 1 and num(102) == 0 and num(108) == 20, b and (b.status, num(102), num(108)))
    d = json.load(open(path, encoding="utf-8")); d["Items"]["102"] = 15; d["Items"]["108"] = 0
    c.close()
finally:
    stop(p)
json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)

# name change: the first is free, then 102 ×10
p = start()
try:
    c = Client(); login(c)
    a = c.call(P.new("ChangeNickNameReq", nickName="テストA")).get("ChangeNickNameRsp")
    n1 = num(102)
    b = c.call(P.new("ChangeNickNameReq", nickName="テストB")).get("ChangeNickNameRsp")
    check("名前の変更: 2 回目から 102 ×10", a and a.status == 1 and b and b.status == 1 and n1 - num(102) == 10, (a and a.status, b and b.status, n1, num(102)))
    x = c.call(P.new("ChangeNickNameReq", nickName="テストC")).get("ChangeNickNameRsp")
    check("... 足りなければ変更できない", x and x.status != 1 and save()["Name"] == "テストB", (x and x.status, save().get("Name")))
    c.close()
finally:
    stop(p)

# crystals (collection type 8): one クリスタル (103) per pick-up; photo items (type 9): 102 ×10 on pick-up
p = start()
try:
    c = Client(); login(c)
    c103 = num(103)
    r = c.call(P.new("CollectingReq", itemId=10800001), wait=1.5)
    cr = r.get("CollectingRsp")
    shown = [(d.mainItem.itemId, d.mainItem.baseItem.num) for d in cr.items] if cr else None
    check("クリスタルを拾うと 103 ×1（入手表示も 103 ×1）", cr and cr.status == 1 and shown == [(103, 1)] and num(103) == c103 + 1 and items_of(r).get(103) == c103 + 1,
          (cr and cr.status, shown, num(103), items_of(r)))
    r = c.call(P.new("CollectingReq", itemId=10800001), wait=1.0)
    check("... 同じクリスタルは二度付かない", num(103) == c103 + 1 and "PackNotice" not in r["_order"], (num(103), r["_order"]))
    p102 = num(102)
    r = c.call(P.new("CollectingReq", itemId=10901001), wait=1.5)
    cr = r.get("CollectingRsp")
    check("写真の収集物 (種類 9) は拾うと 102 ×10", cr and cr.status == 1 and (102, 10) in [(d.mainItem.itemId, d.mainItem.baseItem.num) for d in cr.items] and num(102) == p102 + 10,
          (cr and [(d.mainItem.itemId, d.mainItem.baseItem.num) for d in cr.items], num(102) - p102))
    c.close()
finally:
    stop(p)

# a save of ≤ 2.31: 3 crystals picked up without 103 -> 103 ×3 at the next log-in, once
d = json.load(open(path, encoding="utf-8"))
for k in ("10800002", "10801001", "10801002"): d["Field"]["Collected"][k] = 1
d["Ext"]["CrystalsMigrated"] = False
before = d["Items"].get("103", 0)
json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False)
p = start()
try:
    c = Client(); login(c); c.close()
    # 4 = the three added + 10800001 (the flag was cleared by hand; a real save is migrated at its first 2.32 log-in)
    check("以前のセーブ: 拾ったクリスタル 4 個分の 103 を補填", num(103) == before + 4, (before, num(103)))
finally:
    stop(p)
p = start()
try:
    c = Client(); login(c); c.close()
    check("... 補填は 1 回だけ", num(103) == before + 4 and save()["Ext"]["CrystalsMigrated"], num(103))
finally:
    stop(p)

print(f"\n{sum(results)}/{len(results)} passed")
sys.exit(0 if all(results) else 1)
