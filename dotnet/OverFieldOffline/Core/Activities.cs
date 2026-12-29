using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Features added in 2.31 from the game's own data (仕様書 §55; investigation 2026-12-08, no recording needed):
///   * スタミナ (item 10): natural recovery and purchases (GlobalConfig Player_Vitality_*, PlayerVitalityReq / BuyReq)
///   * マンスリーパス: activation, daily 無償晶石 (MoonCard_*, MonthCardNotice / MonthCardRewardReq)
///   * パック (ActivityGift): rewards by log-in days after the purchase (ActivityGiftRewardReq)
///   * ガチャマシン (ActivityTurntable): draws from a limited stock (ActivityTurntableDrawReq / RecordReq)
///   * 通常募集の 300 回の自選 (GachaFullPickReq), player level rewards (PlayerLevelRewardReq)
///   * 名前の変更の代金 (Player_NameChange_CostCurrency)
/// Nothing is taken over from other server projects.
/// </summary>
public static class Activities
{
    static string Today => DateTime.Now.AddHours(-5).ToString("yyyyMMdd"); // daily reset 05:00
    static long NowSec => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    static long Ms(string t) => GameData.ParseTime(t) is { } d ? new DateTimeOffset(d).ToUnixTimeMilliseconds() : 0;

    static readonly Lazy<List<M.ActivityConfigure>> Rows = new(() => GameData.LoadTable<M.AllActivityDatas>("Activity").Activity.Datas.ToList());
    static M.ActivityConfigure? Row(uint id) => Rows.Value.FirstOrDefault(a => (uint)a.ID == id);
    static int CfgId(M.ActivityConfigure a) => a.ActivityID != 0 ? a.ActivityID : a.ID;
    static bool OpenNow(PlayerSave s, M.ActivityConfigure a)
    {
        var now = Commerce.Now(s);
        if (GameData.ParseTime(a.OpeningTime) is { } o && now < o) return false;
        if (GameData.ParseTime(a.ClosingTime) is { } c && now > c) return false;
        return true;
    }

    /// <summary>At log-in (main data): stamina recovery, month card, pack log-in days, level rewards of older saves.</summary>
    public static void OnLogin(PlayerSave s)
    {
        RegenVitality(s);
        var x = s.Ext;
        foreach (var (_, gs) in x.Gifts) gs.LoginDays.Add(Today);
        if (!x.LevelRewardsMigrated)
        {
            // ≤ 2.30 gave the level rewards on level-up: those levels count as received
            for (uint lv = 2; lv <= s.Level; lv++) x.RewardLevels.Add(lv);
            x.LevelRewardsMigrated = true;
        }
    }

    /// <summary>Notices after log-in that this file keeps (null: not ours).</summary>
    public static IEnumerable<IMessage> LoginNotices(PlayerSave s)
    {
        if (MonthCardDaily(s) is { } mc) foreach (var m in mc) yield return m;
    }

    // ------------------------------------------------------------ スタミナ (item 10)
    public const uint Vitality = Account.VitalityItem;
    public static long VitalityMax => GameData.ConfigInt("Player_Vitality_Max_Count", 100);
    static long VitalitySeconds => Math.Max(1, GameData.ConfigInt("Player_Recover_Vitality_Second", 600));

    /// <summary>1 per Player_Recover_Vitality_Second (600 s) up to Player_Vitality_Max_Count (100); more (items, purchases) is kept.</summary>
    public static void RegenVitality(PlayerSave s, List<ItemDetail>? changes = null)
    {
        var x = s.Ext; var now = NowSec;
        var have = s.Items.GetValueOrDefault(Vitality);
        if (x.VitalityTime == 0 || have >= VitalityMax) { x.VitalityTime = now; return; }
        var n = (now - x.VitalityTime) / VitalitySeconds;
        if (n <= 0) return;
        var add = Math.Min(n, VitalityMax - have);
        s.Items[Vitality] = have + add;
        x.VitalityTime = have + add >= VitalityMax ? now : x.VitalityTime + n * VitalitySeconds;
        changes?.Add(Account.BaseDetail(Vitality, s.Items[Vitality]));
    }

    /// <summary>Player_Vitality_Buy_Times "102:50:60,…": (cost item, cost, stamina) per purchase of the day.</summary>
    static List<(uint Item, long Cost, long Gain)> VitalityTiers =>
        GameData.Config("Player_Vitality_Buy_Times").SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Select(x => x.Split(':')).Where(p => p.Length == 3 && uint.TryParse(p[0], out _))
            .Select(p => (uint.Parse(p[0]), long.Parse(p[1]), long.Parse(p[2]))).ToList();

    static uint VitalityBought(PlayerSave s) => s.Ext.VitalityBuyDay == Today ? s.Ext.VitalityBuyNum : 0;

    public static List<IMessage> VitalityInfo(PlayerSave s)
    {
        RegenVitality(s);
        var rsp = new PlayerVitalityRsp { Status = StatusCode.Ok, VitalityBuyNum = VitalityBought(s) };
        rsp.Items.Add(Account.BaseDetail(Vitality, s.Items.GetValueOrDefault(Vitality)));
        return new() { rsp };
    }

    public static List<IMessage> VitalityBuy(PlayerSave s)
    {
        RegenVitality(s);
        var n = VitalityBought(s);
        var tiers = VitalityTiers;
        if (n >= tiers.Count) return new() { new PlayerVitalityBuyRsp { Status = StatusCode.VitalityBuyNumLimit, VitalityBuyNum = n } };
        var (item, cost, gain) = tiers[(int)n];
        var g = new Field.Grants();
        if (!Account.Pay(s, item, cost, g.Pack)) return new() { new PlayerVitalityBuyRsp { Status = StatusCode.ItemNotEnough, VitalityBuyNum = n } };
        s.Ext.VitalityBuyDay = Today; s.Ext.VitalityBuyNum = n + 1;
        Account.Grant(s, Vitality, gain, g.Pack);
        var rsp = new PlayerVitalityBuyRsp { Status = StatusCode.Ok, VitalityBuyNum = s.Ext.VitalityBuyNum };
        rsp.Items.Add(Account.BaseDetail(Vitality, s.Items.GetValueOrDefault(Vitality)));
        Log.Info($"スタミナ購入 {s.Ext.VitalityBuyNum} 回目: {GameData.ItemName((int)item)}×{cost} -> +{gain}");
        return Field.WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ マンスリーパス
    /// <summary>マンスリーパス(1日) (tag MoonCard 41, RelateID 1):「獲得後1日間のマンスリーパスを有効化できる」. Sold by the
    /// paid shop (pool 20412): a purchase is 30 days (「マンスリーパスの有効期間は、購入日を含めた30日間」「1枚につき30日間延長」).</summary>
    public const uint MoonCardItem = 118;
    /// <summary>マンスリーパスアクティベートカード (tag MonthlyCard 47):「使用後、マンスリーパスの有効期間が30日増加します」.</summary>
    public const uint MoonCardActivate = 127;
    public const long MoonCardDays = 30;

    static long MonthCardLeftDays(PlayerSave s) => Math.Max(0, (s.Ext.MonthCardOverdue - NowSec + 86399) / 86400);

    /// <summary>Add days to the month card, at most MoonCard_MaxRemainingDay (180) left (MOON_CARD_DAYS_LIMIT).</summary>
    public static StatusCode UseMoonCard(PlayerSave s, long days)
    {
        var max = GameData.ConfigInt("MoonCard_MaxRemainingDay", 180);
        if (MonthCardLeftDays(s) + days > max) return StatusCode.MoonCardDaysLimit;
        var x = s.Ext;
        var start = Math.Max(NowSec, x.MonthCardOverdue);
        x.MonthCardOverdue = start + days * 86400;
        Log.Info($"マンスリーパス +{days} 日（残り {MonthCardLeftDays(s)} 日）");
        return StatusCode.Ok;
    }

    /// <summary>The month card's daily 無償晶石 (MoonCard_Rveryday_Currency 102:90), once a day while active; the client shows
    /// the reward from MonthCardNotice (ShopSystem.ShopMonthCardNotice).</summary>
    static List<IMessage>? MonthCardDaily(PlayerSave s)
    {
        var x = s.Ext;
        if (x.MonthCardOverdue <= NowSec) return null;
        if (x.MonthCardRewardDay == Today) return new() { MonthNotice(s) };
        x.MonthCardRewardDay = Today; x.MonthCardRewardDays++;
        var (item, num) = GameData.ConfigItem("MoonCard_Rveryday_Currency", 102, 90);
        var pack = new List<ItemDetail>();
        Account.Grant(s, item, num, pack);
        Log.Info($"マンスリーパスの毎日の報酬 {GameData.ItemName((int)item)}×{num}（残り {MonthCardLeftDays(s)} 日）");
        var p = new PackNotice { Status = StatusCode.Ok }; p.Items.AddRange(pack);
        return new() { MonthNotice(s), p };
    }

    /// <summary>The end on the clock the client compares it with (a past period / channel date).</summary>
    static long MonthCardSent(PlayerSave s) => s.Ext.MonthCardOverdue == 0 ? 0 : s.Ext.MonthCardOverdue + Commerce.OffsetSeconds(s);

    static MonthCardNotice MonthNotice(PlayerSave s) =>
        new() { Status = StatusCode.Ok, OverDueTime = MonthCardSent(s), IsRewardToday = s.Ext.MonthCardRewardDay == Today };

    public static List<IMessage> MonthCardReward(PlayerSave s)
    {
        if (s.Ext.MonthCardOverdue <= NowSec) return new() { new MonthCardRewardRsp { Status = StatusCode.Fail } };
        var rest = MonthCardDaily(s) ?? new();
        var o = new List<IMessage> { new MonthCardRewardRsp { Status = StatusCode.Ok, MonthCardRewardDays = s.Ext.MonthCardRewardDays } };
        o.AddRange(rest);
        return o;
    }

    /// <summary>MainData: monthCardOverDueTime (seconds: DateTimeUtils.ServerTimeStamp2DateTime) and the days rewarded.</summary>
    public static void FillMainData(PlayerSave s, PlayerMainDataRsp rsp)
    {
        rsp.MonthCardOverDueTime = MonthCardSent(s);
        rsp.MonthCardRewardDays = s.Ext.MonthCardRewardDays;
        rsp.RewardLevels.Clear();
        rsp.RewardLevels.AddRange(s.Ext.RewardLevels.OrderBy(x => x));
    }

    // ------------------------------------------------------------ player level rewards
    static readonly Lazy<Dictionary<int, int>> LevelRewards = new(() =>
        GameData.LoadTable<M.AllLevelDatas>("Level").PlayerLevel.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().RewardID));

    /// <summary>PlayerLevelRewardReq: the reward of a reached level, once (MainData reward_levels lists the received ones).</summary>
    public static List<IMessage> LevelReward(PlayerSave s, PlayerLevelRewardReq q)
    {
        if (q.Level > s.Level || !LevelRewards.Value.TryGetValue((int)q.Level, out var pool) || pool == 0 || pool == 999999999)
            return new() { new PlayerLevelRewardRsp { Status = StatusCode.BadReq, Level = q.Level } };
        if (!s.Ext.RewardLevels.Add(q.Level)) return new() { new PlayerLevelRewardRsp { Status = StatusCode.AlreadyGotReward, Level = q.Level } };
        var g = new Field.Grants();
        foreach (var (id, n) in Field.Roll(s, pool)) Field.Give(s, id, n, g);
        var rsp = new PlayerLevelRewardRsp { Status = StatusCode.Ok, Level = q.Level };
        rsp.Items.AddRange(g.Shown);
        Log.Info($"プレイヤーレベル {q.Level} の報酬を受け取り");
        return Field.WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ パック (ActivityGift)
    static readonly Lazy<List<M.ActivityGiftConfigure>> Gifts = new(() => GameData.LoadTable<M.AllActivityGiftDatas>("ActivityGift").ActivityGift.Datas.ToList());
    static readonly Lazy<Dictionary<int, M.AchieveConfigure>> Achieves = new(() => GameData.Achieves);

    static IEnumerable<(M.ActivityConfigure Act, M.ActivityGiftConfigure Gift)> GiftActivities(PlayerSave s) =>
        Rows.Value.Where(a => a.NewActivityType == 2 && OpenNow(s, a))
            .Select(a => (a, Gifts.Value.FirstOrDefault(g => g.ID == CfgId(a))))
            .Where(t => t.Item2 != null).Select(t => (t.a, t.Item2!));

    /// <summary>A purchase (CreatePayOrderReq) of a pack's shop: the pack is bought; its rewards come by log-in days.</summary>
    public static List<IMessage> OnPurchased(PlayerSave s, uint shopId)
    {
        var o = new List<IMessage>();
        foreach (var (a, gift) in GiftActivities(s).Where(t => t.Gift.ShopID == shopId))
        {
            if (!s.Ext.Gifts.TryGetValue((uint)a.ID, out var gs)) s.Ext.Gifts[(uint)a.ID] = gs = new GiftSave();
            gs.Bought = true; gs.LoginDays.Add(Today);
            o.Add(new ActivityGiftBuyNotice { Status = StatusCode.Ok, ActivityGiftId = (uint)a.ID });
            o.Add(GiftNotice(s));
            Log.Info($"パック {(uint)a.ID} を購入（ログイン日数で報酬）");
        }
        return o;
    }

    public static ActivityGiftDataNotice GiftNotice(PlayerSave s)
    {
        var n = new ActivityGiftDataNotice { Status = StatusCode.Ok };
        foreach (var (a, gift) in GiftActivities(s))
        {
            s.Ext.Gifts.TryGetValue((uint)a.ID, out var gs);
            var i = new PlayerActivityGift { ActivityId = (uint)a.ID, OpenTime = Ms(a.OpeningTime), CloseTime = Ms(a.ClosingTime), HasBuy = gs?.Bought == true };
            if (gs != null) i.RewardedIdLst.AddRange(gs.Rewarded);
            n.Info.Add(i);
            if (gs?.Bought == true)
                foreach (var it in gift.ActivityGiftItem) n.QuestInfoLst.Add(new Achieve { AchieveId = (uint)it.AchieveID, Count = (ulong)gs.LoginDays.Count });
        }
        return n;
    }

    public static List<IMessage> GiftReward(PlayerSave s, ActivityGiftRewardReq q)
    {
        var t = GiftActivities(s).FirstOrDefault(x => x.Act.ID == q.ActivityId);
        if (t.Gift == null) return new() { new ActivityGiftRewardRsp { Status = StatusCode.CfgNotFound } };
        if (!s.Ext.Gifts.TryGetValue(q.ActivityId, out var gs) || !gs.Bought) return new() { new ActivityGiftRewardRsp { Status = StatusCode.Fail } };
        if (gs.Rewarded.Contains(q.AchieveId)) return new() { new ActivityGiftRewardRsp { Status = StatusCode.ActivityGiftRewarded } };
        var item = t.Gift.ActivityGiftItem.FirstOrDefault(i => i.AchieveID == q.AchieveId);
        if (item == null) return new() { new ActivityGiftRewardRsp { Status = StatusCode.BadReq } };
        // EAchieveCondition_LoginDays: CountParam = log-in days since the purchase
        var need = Achieves.Value.TryGetValue(item.AchieveID, out var ach) ? Math.Max(1, ach.CountParam) : 1;
        if (gs.LoginDays.Count < need) return new() { new ActivityGiftRewardRsp { Status = StatusCode.Fail } };
        gs.Rewarded.Add(q.AchieveId);
        var g = new Field.Grants();
        foreach (var r in item.AActivityGiftRewardItem) Field.Give(s, (uint)r.ItemID, r.ItemNum, g);
        var rsp = new ActivityGiftRewardRsp { Status = StatusCode.Ok };
        rsp.Rewards.AddRange(g.Shown);
        Log.Info($"パック {q.ActivityId} の報酬 {q.AchieveId} を受け取り");
        var o = Field.WithPack(rsp, g, s);
        o.Add(GiftNotice(s));
        return o;
    }

    // ------------------------------------------------------------ ガチャマシン (ActivityTurntable)
    static readonly Lazy<M.AllActivityTurntableDatas> Turn = new(() => GameData.LoadTable<M.AllActivityTurntableDatas>("ActivityTurntable"));
    static M.ActivityTurntableConfigure? TurnCfg(M.ActivityConfigure a) => Turn.Value.ActivityTurntable.Datas.FirstOrDefault(t => t.ID == CfgId(a));
    static List<M.TurntablePoolItems> TurnPool(M.ActivityTurntableConfigure c) =>
        Turn.Value.TurntablePool.Datas.FirstOrDefault(p => p.ID == c.TurntablePoolID)?.TurntablePoolItem.ToList() ?? new();

    static IEnumerable<M.ActivityConfigure> TurnActivities(PlayerSave s) =>
        Rows.Value.Where(a => a.NewActivityType == 6 && OpenNow(s, a) && TurnCfg(a) != null);

    static TurntableSave TurnState(PlayerSave s, M.ActivityConfigure a)
    {
        if (!s.Ext.Turntables.TryGetValue((uint)a.ID, out var ts)) s.Ext.Turntables[(uint)a.ID] = ts = new TurntableSave();
        foreach (var it in TurnPool(TurnCfg(a)!)) if (!ts.Remain.ContainsKey((uint)it.Index)) ts.Remain[(uint)it.Index] = it.LimitNum;
        return ts;
    }

    public static ActivityTurntableDataNotice TurnNotice(PlayerSave s)
    {
        var n = new ActivityTurntableDataNotice { Status = StatusCode.Ok };
        foreach (var a in TurnActivities(s))
        {
            var ts = TurnState(s, a);
            var p = new PlayerActivityTurntable { ActivityId = (uint)a.ID, OpenTime = Ms(a.OpeningTime), CloseTime = Ms(a.ClosingTime), SingleDiscount = ts.DiscountUsed };
            foreach (var it in TurnPool(TurnCfg(a)!))
                p.Items[(uint)it.Index] = new TurntableItem { Index = (uint)it.Index, ItemId = (uint)it.ItemID, ItemNum = (uint)it.ItemNum, RemainCount = ts.Remain.GetValueOrDefault((uint)it.Index), IsSpecial = it.IsSpecial };
            n.Activities.Add(p);
        }
        return n;
    }

    /// <summary>
    /// 「〓ガチャマシンルール〓」: one ガチャコイン (CostItemID 126) a draw, the first single draw at a discount
    /// (GlobalConfig TurntableFirstOneNeed 108,6: 有償晶石 ×6); each draw takes one of an item (LimitNum) by Weight; when
    /// every theme item (IsSpecial) is drawn the rest is given at once and the machine is finished; coins of a 10-draw
    /// not used then are not taken.
    /// </summary>
    public static List<IMessage> TurnDraw(PlayerSave s, ActivityTurntableDrawReq q)
    {
        var a = TurnActivities(s).FirstOrDefault(x => x.ID == q.ActivityId);
        if (a == null) return new() { new ActivityTurntableDrawRsp { Status = StatusCode.CfgNotFound, ActivityId = q.ActivityId } };
        var cfg = TurnCfg(a)!; var pool = TurnPool(cfg); var ts = TurnState(s, a);
        int times = (int)Math.Max(1, q.DrawTimes);
        bool Left() => pool.Any(i => ts.Remain.GetValueOrDefault((uint)i.Index) > 0) && pool.Where(i => i.IsSpecial).Any(i => ts.Remain.GetValueOrDefault((uint)i.Index) > 0);
        if (!Left()) return new() { new ActivityTurntableDrawRsp { Status = StatusCode.Fail, ActivityId = (uint)a.ID } };
        var g = new Field.Grants();
        // cost: the discounted first single draw, else coins for the draws that can still be made
        int can = Math.Min(times, pool.Sum(i => Math.Max(0, ts.Remain.GetValueOrDefault((uint)i.Index))));
        bool discount = times == 1 && !ts.DiscountUsed;
        var (dItem, dNum) = GameData.ConfigItem("TurntableFirstOneNeed", Account.PaidCrystal, Math.Max(1, cfg.FirstOneNeedItemNum));
        if (discount && Account.Payable(s, dItem) >= dNum) Account.Pay(s, dItem, dNum, g.Pack);
        else
        {
            discount = false;
            if (!Account.Pay(s, (uint)cfg.CostItemID, (long)Math.Max(1, cfg.OneNeedItemNum) * can, g.Pack))
                return new() { new ActivityTurntableDrawRsp { Status = StatusCode.ItemNotEnough, ActivityId = (uint)a.ID } };
        }
        if (times == 1) ts.DiscountUsed = true;
        var rsp = new ActivityTurntableDrawRsp { Status = StatusCode.Ok, ActivityId = (uint)a.ID };
        int drawn = 0;
        while (drawn < times && Left())
        {
            var avail = pool.Where(i => ts.Remain.GetValueOrDefault((uint)i.Index) > 0).ToList();
            var r = Random.Shared.Next(Math.Max(1, avail.Sum(i => Math.Max(1, i.Weight))));
            var pick = avail[^1];
            foreach (var i in avail) { if (r < Math.Max(1, i.Weight)) { pick = i; break; } r -= Math.Max(1, i.Weight); }
            ts.Remain[(uint)pick.Index]--;
            rsp.RewardIndexes.Add((uint)pick.Index);
            Field.Give(s, (uint)pick.ItemID, pick.ItemNum, g);
            ts.Records.Add(new TurntableRecSave { Index = (uint)pick.Index, ItemId = (uint)pick.ItemID, Num = (uint)pick.ItemNum, Time = Commerce.NowMs(s) / 1000 });
            drawn++;
        }
        // every theme item drawn: the rest of the machine as a bonus
        if (pool.Where(i => i.IsSpecial).All(i => ts.Remain.GetValueOrDefault((uint)i.Index) <= 0))
            foreach (var i in pool.Where(i => ts.Remain.GetValueOrDefault((uint)i.Index) > 0).ToList())
            {
                var left = ts.Remain[(uint)i.Index];
                Field.Give(s, (uint)i.ItemID, (long)i.ItemNum * left, g);
                ts.Remain[(uint)i.Index] = 0;
            }
        // coins of draws that could not be made come back (only when the machine ran out mid 10-draw)
        if (!discount && drawn < can) Account.Grant(s, (uint)cfg.CostItemID, (long)Math.Max(1, cfg.OneNeedItemNum) * (can - drawn), g.Pack);
        rsp.Rewards.AddRange(g.Shown);
        Log.Info($"ガチャマシン {(uint)a.ID} ×{drawn}: {string.Join(", ", g.Shown.Select(d => GameData.ItemName((int)d.MainItem.ItemId)))}");
        var o = Field.WithPack(rsp, g, s);
        o.Add(TurnNotice(s));
        return o;
    }

    public static List<IMessage> TurnRecord(PlayerSave s, ActivityTurntableRecordReq q)
    {
        const int per = 10;
        s.Ext.Turntables.TryGetValue(q.ActivityId, out var ts);
        var recs = (ts?.Records ?? new()).AsEnumerable().Reverse().ToList();
        var page = (int)Math.Max(1, q.Page);
        var rsp = new ActivityTurntableRecordRsp { Status = StatusCode.Ok, ActivityId = q.ActivityId, Page = (uint)page, TotalPage = (uint)Math.Max(1, (recs.Count + per - 1) / per) };
        foreach (var r in recs.Skip((page - 1) * per).Take(per))
            rsp.Records.Add(new TurntableDrawRecord { Index = r.Index, ItemId = r.ItemId, ItemNum = r.Num, DrawTime = r.Time });
        return new() { rsp };
    }

    // ------------------------------------------------------------ 通常募集 300 回の自選
    /// <summary>GachaFullPickReq: banner OptionalNum (300) pulls → one item of OptionalPoolID (500), once.</summary>
    public static List<IMessage> GachaFullPick(PlayerSave s, GachaFullPickReq q)
    {
        if (!GameData.Gachas.TryGetValue((int)q.GachaId, out var g) || g.OptionalNum <= 0 || g.OptionalPoolID == 0)
            return new() { new GachaFullPickRsp { Status = StatusCode.GachaFullPickNotExist } };
        if (s.GachaFullPick.Contains(q.GachaId)) return new() { new GachaFullPickRsp { Status = StatusCode.GachaAlreadyFullPick } };
        if (s.GachaTimes.GetValueOrDefault(q.GachaId) < g.OptionalNum) return new() { new GachaFullPickRsp { Status = StatusCode.GachaFullPickNotExist } };
        if (!GameData.GachaRewardPools.TryGetValue(g.OptionalPoolID, out var pool) || !pool.Items.Any(i => i.ItemID == (int)q.ItemId))
            return new() { new GachaFullPickRsp { Status = StatusCode.GachaItemNotExist } };
        s.GachaFullPick.Add(q.GachaId);
        var got = new List<ItemDetail>();
        Account.Conversions.Clear();
        Account.Grant(s, q.ItemId, 1, got);
        var conv = Account.Conversions.ToList(); Account.Conversions.Clear();
        var rsp = new GachaFullPickRsp { Status = StatusCode.Ok };
        var main = got.FirstOrDefault(d => d.MainItem.ItemId == q.ItemId);
        if (main != null) { var x = main.Clone(); x.TransformedItem.AddRange(conv); rsp.Item.Add(x); }
        var pack = new PackNotice { Status = StatusCode.Ok }; pack.Items.AddRange(got);
        Log.Info($"募集 {q.GachaId} の {g.OptionalNum} 回の自選: {GameData.ItemName((int)q.ItemId)}");
        return new() { rsp, pack };
    }

    // ------------------------------------------------------------ 名前の変更
    /// <summary>Player_NameChange_CostCurrency (102:10) for a change of an existing name; the first name is free.</summary>
    public static StatusCode PayRename(PlayerSave s, List<ItemDetail> changes)
    {
        if (string.IsNullOrEmpty(s.Name) || !s.Ext.NamedOnce) { s.Ext.NamedOnce = true; return StatusCode.Ok; }
        var (item, num) = GameData.ConfigItem("Player_NameChange_CostCurrency", 102, 10);
        return Account.Pay(s, item, num, changes) ? StatusCode.Ok : StatusCode.ItemNotEnough;
    }
}

public sealed class GiftSave
{
    public bool Bought { get; set; }
    public HashSet<string> LoginDays { get; set; } = new();
    public HashSet<uint> Rewarded { get; set; } = new();
}

public sealed class TurntableSave
{
    public Dictionary<uint, int> Remain { get; set; } = new();
    public bool DiscountUsed { get; set; }
    public List<TurntableRecSave> Records { get; set; } = new();
}

public sealed class TurntableRecSave
{
    public uint Index { get; set; }
    public uint ItemId { get; set; }
    public uint Num { get; set; }
    public long Time { get; set; }
}
