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
                                Dictionary<uint, int> QuestExp, Dictionary<uint, QuestKind> QuestKinds)
    {
        public string Label => $"{Open:yyyy年M月}の通行証";
        public int MaxLevel => Levels.Count == 0 ? 1 : Levels.Max(l => l.Lv);
    }

    public enum QuestKind { Day, Week, Season }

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
            var kinds = new Dictionary<uint, QuestKind>();
            foreach (var (gid, kind) in new[] { (p.DayQuestID, QuestKind.Day), (p.WeekQuestID, QuestKind.Week), (p.SeasonQuestID, QuestKind.Season) })
                if (questGroups.TryGetValue(gid, out var items))
                    foreach (var it in items) { qexp[(uint)it.AchieveID] = it.Exp; kinds[(uint)it.AchieveID] = kind; }
            list.Add(new Season((uint)a.ID, (uint)p.ID, (uint)p.ShopID, open, close, levels, qexp, kinds));
        }
        return list.OrderBy(s => s.Open).ToList();
    });

    /// <summary>Accepts Activity.ID (what the client is given) or BattlePass.ID.</summary>
    public static Season? Find(uint id) => Seasons.Value.FirstOrDefault(s => s.ActivityId == id) ?? Seasons.Value.FirstOrDefault(s => s.PassId == id);
    public static Season? ByShop(uint shopId) => Seasons.Value.FirstOrDefault(s => s.ShopId == shopId);
    /// <summary>The pass the client has open: PassActive (login / pass tool), else the one of the server clock.</summary>
    public static Season? Current(PlayerSave s) => (s.PassActive != 0 ? Find(s.PassActive) : null) ?? ByClock(s);

    static Season? ByClock(PlayerSave s)
    {
        var now = Commerce.Now(s);
        return Seasons.Value.FirstOrDefault(x => x.Open <= now && now <= x.Close);
    }

    /// <summary>Login: the client takes the pass of the clock it is given now.</summary>
    public static void OnLogin(PlayerSave s) => s.PassActive = ByClock(s)?.ActivityId ?? 0;

    /// <summary>Move the server clock into a season (day 2, noon) so its pass is open. 0 = real time.</summary>
    public static void SetPeriod(PlayerSave s, uint id)
    {
        var season = id == 0 ? null : Find(id);
        s.ClockOffsetMs = season == null ? 0 : (long)(season.Open.AddDays(1).AddHours(12) - DateTime.Now).TotalMilliseconds;
        s.PassActive = season?.ActivityId ?? ByClock(s)?.ActivityId ?? 0;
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
        Reset(s, season);
        pb.DailyAchieveRewardLst.AddRange(st.DailyClaimed);
        pb.WeeklyAchieveRewardLst.AddRange(st.WeeklyClaimed);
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
        // at the top level nothing can be bought: ≤ 0.5.2 took the 晶石 and the level stayed (不具合 2026-12-14)
        long cap = season.Levels.Where(l => l.Lv < season.MaxLevel).Sum(l => (long)l.Exp);
        if (State(s, season).TotalExp >= cap)
            return Fail(new ActivityBattlePassBuyExpRsp { Status = StatusCode.Fail, ActivityBattlePassId = req.ActivityBattlePassId });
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
        Reset(s, season);
        var claimed = Claimed(st, season.QuestKinds.GetValueOrDefault(req.AchieveId));
        // only a quest whose condition is met, once per day / week / season (2026-12-06: any quest could be claimed before)
        if (claimed.Contains(req.AchieveId) || st.QuestProgress.GetValueOrDefault(req.AchieveId) < Goal(req.AchieveId))
            return Fail(new GetActivityBattlePassQuestRewardRsp { Status = StatusCode.Fail });
        claimed.Add(req.AchieveId);
        var (lv, cur) = AddExp(s, season, (uint)exp);
        return new()
        {
            new GetActivityBattlePassQuestRewardRsp { Status = StatusCode.Ok, AddExp = (uint)exp, CurrentLv = lv, CurrentWeekExp = st.WeekExp, CurrentTotalExp = st.TotalExp, CurrentExp = cur },
        };
    }

    // ------------------------------------------------------------ pass quests (daily / weekly / season missions)
    // The live server sends them as quests without a quest ID: activityId = the season, one condition = the achievement
    // (recording 2026-12-04: PlayerMainDataRsp / QuestNotice, InProgress -> Completed at the goal). Claimed ones are listed
    // in ActivityBattlePassInfoNotice (daily / weekly / season lists); the daily ones clear at 05:00, the weekly on Monday.
    // Before 2026-12-06 the tool sent none of them, so no mission advanced.

    static List<uint> Claimed(PassSave st, QuestKind k) => k switch { QuestKind.Day => st.DailyClaimed, QuestKind.Week => st.WeeklyClaimed, _ => st.QuestClaimed };
    static long Goal(uint achieveId) => GameData.Achieves.TryGetValue((int)achieveId, out var a) ? Math.Max(1, a.CountParam) : 1;

    static DateTime GameDay(PlayerSave s) => Commerce.Now(s).AddHours(-5).Date; // the day turns at 05:00
    static string DayKey(PlayerSave s) => GameDay(s).ToString("yyyyMMdd");
    static string WeekKey(PlayerSave s) { var d = GameDay(s); return d.AddDays(-(((int)d.DayOfWeek + 6) % 7)).ToString("yyyyMMdd"); }

    /// <summary>Day / week turned: clear those missions and their claims. True when something was reset.</summary>
    static bool Reset(PlayerSave s, Season season)
    {
        var st = State(s, season);
        bool changed = false;
        var day = DayKey(s);
        if (st.DayKey != day)
        {
            if (st.DayKey == "") st.QuestClaimed.RemoveAll(id => season.QuestKinds.GetValueOrDefault(id) != QuestKind.Season); // claims of older versions
            st.DayKey = day; st.DailyClaimed.Clear(); changed = true;
            foreach (var id in season.QuestKinds.Where(k => k.Value == QuestKind.Day).Select(k => k.Key)) { st.QuestProgress.Remove(id); st.Pending.Add(id); }
            // 毎日ログインする: being here is the login of the day
            foreach (var id in season.QuestKinds.Keys.Where(id => GameData.Achieves.TryGetValue((int)id, out var a) && a.NewAchieveCondition == (int)EAchieveCondition.LoginDays))
                if (season.QuestKinds[id] == QuestKind.Day || st.LoginDay != day) { st.QuestProgress[id] = st.QuestProgress.GetValueOrDefault(id) + 1; st.Pending.Add(id); }
            st.LoginDay = day;
        }
        var week = WeekKey(s);
        if (st.WeekKey != week)
        {
            st.WeekKey = week; st.WeeklyClaimed.Clear(); st.WeekExp = 0; changed = true;
            foreach (var id in season.QuestKinds.Where(k => k.Value == QuestKind.Week).Select(k => k.Key)) { st.QuestProgress.Remove(id); st.Pending.Add(id); }
        }
        return changed;
    }

    /// <summary>
    /// An event of the player (Account.Progress): the missions of that condition go up in the open pass only (Current).
    /// Each pass keeps its own progress and claims (ユーザー指定 2026-12-07: 通行証 A の課題は A でのみ進行・受け取り).
    /// The 2026-12-06 report (progress in 10001, claims for 26031970) came from the server clock being moved while the
    /// client kept the pass of its login; PassActive now keeps the pass the client has open.
    /// </summary>
    public static void OnEvent(PlayerSave s, EAchieveCondition type, uint param, uint amount)
    {
        if (amount == 0 || Current(s) is not { } season) return;
        var ids = season.QuestKinds.Keys.Where(id => GameData.Achieves.TryGetValue((int)id, out var a) && a.NewAchieveCondition == (int)type
            && (a.Param.Count == 0 || a.Param.Contains((int)param))).ToList();
        if (ids.Count == 0) return;
        Reset(s, season);
        var st = State(s, season);
        // a mission stops at its goal: counting on re-sent it as Completed after every action
        // (不具合 2026-12-11: 4/3, 5/3 ... after 「採取を3回」 was done)
        foreach (var id in ids)
        {
            var before = st.QuestProgress.GetValueOrDefault(id);
            var goal = Goal(id);
            if (before >= goal) continue;
            st.QuestProgress[id] = Math.Min(goal, before + amount);
            st.Pending.Add(id);
        }
    }

    static Pb.Quest QuestPb(Season season, PassSave st, uint id)
    {
        var v = st.QuestProgress.GetValueOrDefault(id);
        var status = v >= Goal(id) ? QuestStatus.Completed : QuestStatus.InProgress;
        var q = new Pb.Quest { Status = status, BonusTimes = 1, ActivityId = season.ActivityId };
        q.Conditions.Add(new Condition { ConditionId = id, Progress = (uint)Math.Min(uint.MaxValue, v), Status = status });
        return q;
    }

    /// <summary>The open season's missions, for PlayerMainDataRsp.</summary>
    public static IEnumerable<Pb.Quest> Quests(PlayerSave s)
    {
        if (Current(s) is not { } season) yield break;
        Reset(s, season);
        var st = State(s, season);
        st.Pending.Clear();
        foreach (var id in season.QuestKinds.Keys.OrderBy(x => x)) yield return QuestPb(season, st, id);
    }

    /// <summary>After every request: missions that changed (QuestNotice), and the pass state when the day / week turned.</summary>
    public static IEnumerable<IMessage> Changes(AppConfig cfg, PlayerSave s)
    {
        if (Current(s) is not { } season) yield break;
        var reset = Reset(s, season);
        var st = State(s, season);
        if (st.Pending.Count > 0)
        {
            var n = new QuestNotice { Status = StatusCode.Ok };
            foreach (var id in st.Pending.OrderBy(x => x)) n.Quests.Add(QuestPb(season, st, id));
            st.Pending.Clear();
            yield return n;
        }
        if (reset) yield return InfoNotice(cfg, s);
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
    /// <summary>Season missions claimed (and, before 2026-12-06, any mission).</summary>
    public List<uint> QuestClaimed { get; set; } = new();
    public List<uint> DailyClaimed { get; set; } = new();
    public List<uint> WeeklyClaimed { get; set; } = new();
    /// <summary>Mission progress: Achieve.ID -> count (daily / weekly ones cleared when the day / week turns).</summary>
    public Dictionary<uint, long> QuestProgress { get; set; } = new();
    public string DayKey { get; set; } = "";
    public string WeekKey { get; set; } = "";
    public string LoginDay { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<uint> Pending { get; set; } = new();
}
