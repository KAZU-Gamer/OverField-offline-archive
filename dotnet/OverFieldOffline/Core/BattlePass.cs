using Google.Protobuf;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// 期間限定「通行証」(Activity.NewActivityType = 3, 16 seasons, 70 levels each).
///   * ActivityBattlePassInfoNotice tells the client every season's state (ActivitySystem.OnBattlePassInfo looks it up by Activity.ID)
///   * the paid lane opens with the pseudo purchase of the season's ShopID (ActivityBattlePassBuyNotice)
///   * level rewards: reward[0] = free lane, reward[1] = paid lane (GetActivityBattlePassLevelRewardReq.isGetFreeReward)
/// Which season is open follows the server clock, like limited banners (tool: 「通行証の期間」).
/// </summary>
public static class BattlePass
{
    public const uint UnlockFunctionId = 100000039; // EUnlockFunctionType_BattlePass
    const uint BuyExpCurrency = 102;                 // GlobalConfig BattlePass_BuyExp_Currency "102:50:1000"
    const long BuyExpPrice = 50;
    const uint BuyExpAmount = 1000;

    public sealed record Level(int Lv, int Exp, uint FreeItem, long FreeNum, uint PaidItem, long PaidNum);
    public sealed record Season(uint ActivityId, uint PassId, uint ShopId, DateTime Open, DateTime Close, List<Level> Levels,
                                Dictionary<uint, int> QuestExp)
    {
        public string Label => $"{Open:yyyy年M月}の通行証";
        public int MaxLevel => Levels.Count == 0 ? 1 : Levels.Max(l => l.Lv);
    }

    public static readonly Lazy<List<Season>> Seasons = new(() =>
    {
        var acts = GameData.LoadTable<global::Protocol.AllActivityDatas>("Activity").Activity.Datas.Where(a => a.NewActivityType == 3);
        var bp = GameData.LoadTable<global::Protocol.AllBattlePassDatas>("BattlePass");
        var passes = bp.BattlePass.Datas.ToDictionary(p => p.ID);
        var questGroups = bp.BattlePassQueset.Datas.ToDictionary(q => q.ID, q => q.BattlePassQuesetItem.ToList());
        var list = new List<Season>();
        foreach (var a in acts)
        {
            if (!passes.TryGetValue(a.ActivityID, out var p) || GameData.ParseTime(a.OpeningTime) is not DateTime open || GameData.ParseTime(a.ClosingTime) is not DateTime close)
                continue;
            var levels = p.BattlePassLevelUps.OrderBy(l => l.Level).Select(l => new Level(l.Level, l.Exp,
                (uint)(l.BattlePassReward.ElementAtOrDefault(0)?.ItemID ?? 0), l.BattlePassReward.ElementAtOrDefault(0)?.ItemNum ?? 0,
                (uint)(l.BattlePassReward.ElementAtOrDefault(1)?.ItemID ?? 0), l.BattlePassReward.ElementAtOrDefault(1)?.ItemNum ?? 0)).ToList();
            var qexp = new Dictionary<uint, int>();
            foreach (var gid in new[] { p.DayQuestID, p.WeekQuestID, p.SeasonQuestID })
                if (questGroups.TryGetValue(gid, out var items))
                    foreach (var it in items) qexp[(uint)it.AchieveID] = it.Exp;
            list.Add(new Season((uint)a.ID, (uint)p.ID, (uint)p.ShopID, open, close, levels, qexp));
        }
        return list.OrderBy(s => s.Open).ToList();
    });

    /// <summary>Accepts Activity.ID (what the client is given) or BattlePass.ID.</summary>
    public static Season? Find(uint id) => Seasons.Value.FirstOrDefault(s => s.ActivityId == id) ?? Seasons.Value.FirstOrDefault(s => s.PassId == id);
    public static Season? ByShop(uint shopId) => Seasons.Value.FirstOrDefault(s => s.ShopId == shopId);
    public static Season? Current(PlayerSave s)
    {
        var now = Commerce.Now(s);
        return Seasons.Value.FirstOrDefault(x => x.Open <= now && now <= x.Close);
    }

    /// <summary>Move the server clock into a season (day 2, noon) so its pass is open. 0 = real time.</summary>
    public static void SetPeriod(PlayerSave s, uint id)
    {
        var season = id == 0 ? null : Find(id);
        s.ClockOffsetMs = season == null ? 0 : (long)(season.Open.AddDays(1).AddHours(12) - DateTime.Now).TotalMilliseconds;
    }

    static PassSave State(PlayerSave s, Season season)
    {
        if (!s.Passes.TryGetValue(season.ActivityId, out var st)) s.Passes[season.ActivityId] = st = new PassSave();
        return st;
    }

    /// <summary>Level reached with totalExp: level n needs the Exp of levels 1..n-1 (starts at Lv1).</summary>
    public static (uint level, uint current) LevelOf(Season season, uint totalExp)
    {
        uint lv = 1; long rest = totalExp;
        foreach (var l in season.Levels)
        {
            if (l.Lv >= season.MaxLevel || rest < l.Exp) break;
            rest -= l.Exp; lv = (uint)l.Lv + 1;
        }
        return (lv, (uint)rest);
    }

    static long ServerMs(AppConfig cfg, DateTime serverLocal) =>
        new DateTimeOffset(serverLocal, TimeSpan.FromSeconds(cfg.ServerTimeZone)).ToUnixTimeMilliseconds();

    static PlayerActivityBattlePass Pb(AppConfig cfg, PlayerSave s, Season season)
    {
        var st = State(s, season);
        var (lv, cur) = LevelOf(season, st.TotalExp);
        var pb = new PlayerActivityBattlePass
        {
            ActivityId = season.ActivityId, OpenTime = ServerMs(cfg, season.Open), CloseTime = ServerMs(cfg, season.Close),
            Level = lv, TotalExp = st.TotalExp, WeekExp = st.WeekExp, CurrentExp = cur, HasBuy = st.HasBuy,
        };
        pb.FreeLvRewardLst.AddRange(st.FreeClaimed);
        pb.PaymentLvRewardLst.AddRange(st.PaidClaimed);
        pb.SeasonAchieveRewardLst.AddRange(st.QuestClaimed);
        return pb;
    }

    public static ActivityBattlePassInfoNotice InfoNotice(AppConfig cfg, PlayerSave s)
    {
        var n = new ActivityBattlePassInfoNotice { Status = StatusCode.Ok };
        foreach (var season in Seasons.Value) n.Info.Add(Pb(cfg, s, season));
        return n;
    }

    /// <summary>Unlock the pass menu once the tutorial is over (the offline server has no story-quest unlock).</summary>
    public static PlayerUnlockFunctionNotice? EnsureUnlocked(PlayerSave s)
    {
        if (!s.TutorialDone || s.UnlockFunctions.Contains(UnlockFunctionId)) return null;
        s.UnlockFunctions.Add(UnlockFunctionId);
        s.Items[UnlockFunctionId] = 1;
        var n = new PlayerUnlockFunctionNotice { Status = StatusCode.Ok };
        n.UnlockFunctions.Add(UnlockFunctionId);
        return n;
    }

    static List<IMessage> Fail<T>(T rsp) where T : IMessage => new() { rsp };

    // ------------------------------------------------------------ requests
    public static List<IMessage> LevelReward(AppConfig cfg, PlayerSave s, GetActivityBattlePassLevelRewardReq req)
    {
        var season = Find(req.ActivityBattlePassId);
        if (season == null) return Fail(new GetActivityBattlePassLevelRewardRsp { Status = StatusCode.Fail });
        var st = State(s, season);
        var (lv, _) = LevelOf(season, st.TotalExp);
        // level 0 = claim everything available (one-tap receive)
        var targets = season.Levels.Where(l => l.Lv <= lv && (req.Level == 0 || l.Lv == req.Level)).ToList();
        var got = new List<ItemDetail>();
        var shown = new List<ItemDetail>(); // reward popup: granted amounts (PackNotice carries bag totals)
        var claimed = new List<string>();
        void Give(uint item, long num)
        {
            int before = got.Count;
            Account.Grant(s, item, Math.Max(1, num), got);
            foreach (var d in got.Skip(before))
            {
                var c = d.Clone();
                if (c.MainItem?.BaseItem != null) c.MainItem.BaseItem.Num = Math.Max(1, num);
                shown.Add(c);
            }
        }
        foreach (var l in targets)
        {
            bool free = req.IsGetFreeReward || req.Level == 0;
            bool paid = (!req.IsGetFreeReward || req.Level == 0) && st.HasBuy;
            if (free && l.FreeItem != 0 && !st.FreeClaimed.Contains((uint)l.Lv))
            {
                st.FreeClaimed.Add((uint)l.Lv); Give(l.FreeItem, l.FreeNum);
                claimed.Add($"Lv{l.Lv}無料 {GameData.ItemName((int)l.FreeItem)}");
            }
            if (paid && l.PaidItem != 0 && !st.PaidClaimed.Contains((uint)l.Lv))
            {
                st.PaidClaimed.Add((uint)l.Lv); Give(l.PaidItem, l.PaidNum);
                claimed.Add($"Lv{l.Lv}有償 {GameData.ItemName((int)l.PaidItem)}");
            }
        }
        if (got.Count == 0)
            return Fail(new GetActivityBattlePassLevelRewardRsp { Status = StatusCode.Fail });
        Log.Info($"通行証 {season.Label}: 受取 {string.Join(", ", claimed)}");
        var rsp = new GetActivityBattlePassLevelRewardRsp { Status = StatusCode.Ok };
        rsp.Rewards.AddRange(shown);
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.AddRange(got);
        return new() { rsp, pack, InfoNotice(cfg, s) };
    }

    public static List<IMessage> BuyExp(AppConfig cfg, PlayerSave s, ActivityBattlePassBuyExpReq req)
    {
        var season = Find(req.ActivityBattlePassId);
        if (season == null) return Fail(new ActivityBattlePassBuyExpRsp { Status = StatusCode.Fail, ActivityBattlePassId = req.ActivityBattlePassId });
        var changes = new List<ItemDetail>();
        if (!Account.Consume(s, BuyExpCurrency, BuyExpPrice, changes))
            return Fail(new ActivityBattlePassBuyExpRsp { Status = StatusCode.ItemNotEnough, ActivityBattlePassId = req.ActivityBattlePassId });
        var (lv, cur) = AddExp(s, season, BuyExpAmount);
        var st = State(s, season);
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.AddRange(changes);
        return new()
        {
            new ActivityBattlePassBuyExpRsp { Status = StatusCode.Ok, ActivityBattlePassId = req.ActivityBattlePassId, BattlePassLv = lv, TotalExp = st.TotalExp, CurrentExp = cur },
            pack,
        };
    }

    public static List<IMessage> QuestReward(AppConfig cfg, PlayerSave s, GetActivityBattlePassQuestRewardReq req)
    {
        var season = Find(req.ActivityBattlePassId);
        if (season == null || !season.QuestExp.TryGetValue(req.AchieveId, out var exp))
            return Fail(new GetActivityBattlePassQuestRewardRsp { Status = StatusCode.Fail });
        var st = State(s, season);
        if (st.QuestClaimed.Contains(req.AchieveId)) return Fail(new GetActivityBattlePassQuestRewardRsp { Status = StatusCode.Fail });
        st.QuestClaimed.Add(req.AchieveId);
        var (lv, cur) = AddExp(s, season, (uint)exp);
        return new()
        {
            new GetActivityBattlePassQuestRewardRsp { Status = StatusCode.Ok, AddExp = (uint)exp, CurrentLv = lv, CurrentWeekExp = st.WeekExp, CurrentTotalExp = st.TotalExp, CurrentExp = cur },
        };
    }

    public static (uint level, uint current) AddExp(PlayerSave s, Season season, uint exp)
    {
        var st = State(s, season);
        long cap = season.Levels.Where(l => l.Lv < season.MaxLevel).Sum(l => (long)l.Exp);
        st.TotalExp = (uint)Math.Min(cap, st.TotalExp + (long)exp);
        st.WeekExp += exp;
        return LevelOf(season, st.TotalExp);
    }

    /// <summary>Tool: set a season's level directly (GUI / CLI).</summary>
    public static List<IMessage> SetLevel(AppConfig cfg, PlayerSave s, Season season, int level)
    {
        var st = State(s, season);
        st.TotalExp = (uint)season.Levels.Where(l => l.Lv < Math.Clamp(level, 1, season.MaxLevel)).Sum(l => (long)l.Exp);
        return new() { InfoNotice(cfg, s) };
    }

    /// <summary>Called from the pseudo purchase: a pass ShopID opens the paid lane.</summary>
    public static IEnumerable<IMessage> OnPurchased(AppConfig cfg, PlayerSave s, uint shopId)
    {
        var season = ByShop(shopId);
        if (season == null) yield break;
        var st = State(s, season);
        st.HasBuy = true;
        var (lv, cur) = LevelOf(season, st.TotalExp);
        Log.Info($"通行証 {season.Label}: 有償ルートを解放（実際の課金なし）");
        yield return new ActivityBattlePassBuyNotice { Status = StatusCode.Ok, ActivityBattlePassId = season.ActivityId, BattlePassLv = lv, TotalExp = st.TotalExp, CurrentExp = cur };
        yield return InfoNotice(cfg, s);
    }
}

public sealed class PassSave
{
    public bool HasBuy { get; set; }
    public uint TotalExp { get; set; }
    public uint WeekExp { get; set; }
    public List<uint> FreeClaimed { get; set; } = new();
    public List<uint> PaidClaimed { get; set; } = new();
    public List<uint> QuestClaimed { get; set; } = new();
}
