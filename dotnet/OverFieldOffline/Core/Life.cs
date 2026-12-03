using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Energy (item 11, エネルギー) and fishing (2026-12-03 retest).
///
/// Energy: a new character started with 0, so the very first cast failed. GlobalConfig Player_Energy_Max_Count
/// (600) is the cap; the live server's refill rule is not in the client data, so the offline server tops it up
/// to the cap once a day at 05:00 (also on the first login). Items above the cap (potions, buying) stay.
/// PlayerEnergyInfoReq / PlayerEnergyBuyReq follow Player_Energy_Buy_Times ("102:30:200" = 30 × item 102 for
/// 200 energy, one entry per purchase of the day).
///
/// Fishing (FishingReq was answered with an empty OK, the client then sat in an error loop): like the reference
/// server of-ps, FishingRsp comes at once with random events and the wait time (3–20 s); after the wait,
/// unless cancelled, the level row's cost (FishingLevel NeedItemID × NeedItemCount = energy × 1) is taken, a fish
/// (50 %, FishingInfo IsShow, NeedLevel ≤ fishing level, length MinSize–MaxSize) is given and
/// FishingResultNotice + PackNotice are pushed. Without the energy the request is refused with EnergyNotEnough.
/// </summary>
public static class Life
{
    public const uint Energy = 11;

    static readonly Lazy<Dictionary<string, List<string>>> Config = new(() =>
        GameData.LoadTable<M.AllGlobalConfigDatas>("GlobalConfig").Config.Datas
            .GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First().Values.ToList()));

    public static long EnergyMax =>
        Config.Value.TryGetValue("Player_Energy_Max_Count", out var v) && v.Count > 0 && long.TryParse(v[0], out var n) ? n : 600;

    /// <summary>Player_Energy_Buy_Times: (cost item, cost count, energy) per purchase of the day.</summary>
    static List<(uint Item, long Cost, long Gain)> BuyTiers => Config.Value.GetValueOrDefault("Player_Energy_Buy_Times", new())
        .Select(x => x.Split(':')).Where(p => p.Length == 3)
        .Select(p => (uint.Parse(p[0]), long.Parse(p[1]), long.Parse(p[2]))).ToList();

    static string Today => DateTime.Now.AddHours(-5).ToString("yyyyMMdd"); // daily reset 05:00

    /// <summary>Tops energy up to the cap once a day. Changes go to PendingPack (sent after the handler).</summary>
    public static void DailyRefill(PlayerSave s)
    {
        if (s.EnergyDay == Today) return;
        s.EnergyDay = Today;
        var have = s.Items.GetValueOrDefault(Energy);
        if (have >= EnergyMax) return;
        s.Items[Energy] = EnergyMax;
        s.PendingPack.Add(Account.BaseDetail(Energy, EnergyMax));
        Log.Info($"エネルギーを {have} -> {EnergyMax} に回復（毎日 5:00）");
    }

    static uint BuyNum(PlayerSave s) => s.EnergyBuyDay == Today ? s.EnergyBuyNum : 0;

    public static List<IMessage> EnergyInfo(PlayerSave s)
    {
        DailyRefill(s);
        return new() { new PlayerEnergyInfoRsp { Status = StatusCode.Ok, EnergyBuyNum = BuyNum(s), EnergyItem = Account.BaseDetail(Energy, s.Items.GetValueOrDefault(Energy)) } };
    }

    public static List<IMessage> EnergyBuy(PlayerSave s)
    {
        DailyRefill(s);
        var n = BuyNum(s);
        var tiers = BuyTiers;
        if (n >= tiers.Count) return new() { new PlayerEnergyBuyRsp { Status = StatusCode.EnergyBuyTimesLimit, EnergyBuyNum = n } };
        var (item, cost, gain) = tiers[(int)n];
        if (s.Items.GetValueOrDefault(item) < cost) return new() { new PlayerEnergyBuyRsp { Status = StatusCode.ItemNotEnough, EnergyBuyNum = n } };
        var changes = new List<ItemDetail>();
        Account.Consume(s, item, cost, changes);
        Account.Grant(s, Energy, gain, changes);
        s.EnergyBuyDay = Today; s.EnergyBuyNum = n + 1;
        var quests = Account.Progress(s, EAchieveCondition.SupplementEnergyNum, 0);
        var rsp = new PlayerEnergyBuyRsp { Status = StatusCode.Ok, EnergyBuyNum = s.EnergyBuyNum };
        rsp.Items.AddRange(changes);
        Log.Info($"エネルギー購入 {s.EnergyBuyNum} 回目: {GameData.ItemName((int)item)}×{cost} -> +{gain}");
        var g = new Field.Grants(); g.Pack.AddRange(changes);
        return Field.WithPack(rsp, g, s, quests);
    }

    // ------------------------------------------------------------------ fishing
    static readonly Lazy<M.AllFishingDatas> Fish = new(() => GameData.LoadTable<M.AllFishingDatas>("Fishing"));
    static readonly Dictionary<GateSession, CancellationTokenSource> Pending = new();

    public static uint FishingLevel(PlayerSave s) => Math.Max(1, s.Life.GetValueOrDefault((int)LifeType.Fishing)?.Level ?? 1);

    static (uint Item, long Count) CastCost(uint level)
    {
        var rows = Fish.Value.FishingLevel.Datas;
        var row = rows.FirstOrDefault(x => x.ID == level) ?? rows.OrderBy(x => x.ID).FirstOrDefault();
        return row == null || row.NeedItemID == 0 ? (Energy, 1) : ((uint)row.NeedItemID, Math.Max(1, row.NeedItemCount));
    }

    /// <summary>
    /// The result is pushed after <c>costTime</c> seconds; <paramref name="push"/> sends it (null in tests that
    /// only check the response). Returns the immediate FishingRsp.
    /// </summary>
    public static List<IMessage> Fishing(GateSession? sess, PlayerSave s, FishingReq req, Func<List<OutMsg>, Task>? push, Action? persist, int? fixedWait = null)
    {
        lock (Pending)
            if (sess != null && Pending.Remove(sess, out var old)) old.Cancel();
        if (req.IsCancel)
        {
            Log.Info("釣りを中止");
            return new() { new FishingRsp { Status = StatusCode.Ok, IsCancel = true } };
        }
        DailyRefill(s);
        var level = FishingLevel(s);
        var (costItem, cost) = CastCost(level);
        if (s.Items.GetValueOrDefault(costItem) < cost)
        {
            Log.Info($"釣り: {GameData.ItemName((int)costItem)} が不足（{s.Items.GetValueOrDefault(costItem)}/{cost}）");
            return new() { new FishingRsp { Status = costItem == Energy ? StatusCode.EnergyNotEnough : StatusCode.ItemNotEnough } };
        }
        var rnd = Random.Shared;
        var result = new FishingEventResult { CostEndurance = (uint)cost, CostTime = (uint)(fixedWait ?? rnd.Next(3, 21)) };
        var events = Fish.Value.FishingEvent.Datas.Where(e => e.FishingEventItems.Count > 0).ToList();
        for (int t = (int)result.CostTime; t > 1 && events.Count > 0; t -= 5)
        {
            var e = events[rnd.Next(events.Count)];
            result.FishingEventList.Add(new FishingEventMsg { ID = (uint)e.ID, Index = (uint)e.FishingEventItems[rnd.Next(e.FishingEventItems.Count)].Index });
        }
        M.FishingInfoConfigure? fish = null;
        if (rnd.Next(2) == 1)
        {
            var all = Fish.Value.FishingInfo.Datas;
            var cand = all.Where(f => f.IsShow && f.NeedLevel <= level).ToList();
            if (cand.Count == 0) cand = all.ToList();
            if (cand.Count > 0)
            {
                fish = cand[rnd.Next(cand.Count)];
                var min = fish.MinSize > 0 ? fish.MinSize : 1f; var max = Math.Max(min, fish.MaxSize > 0 ? fish.MaxSize : 200f);
                result.FishInfos.Add(new FishData { ID = (uint)fish.ID, Length = (float)Math.Round(min + rnd.NextDouble() * (max - min), 1) });
            }
        }
        var rsp = new FishingRsp { Status = StatusCode.Ok, FishingEventResult = result };
        Log.Info($"釣り開始: {result.CostTime} 秒, {(fish != null ? GameData.ItemName(fish.ItemID != 0 ? fish.ItemID : fish.ID) : "空振り")}");

        if (push != null)
        {
            var cts = new CancellationTokenSource();
            if (sess != null) lock (Pending) Pending[sess] = cts;
            var wait = TimeSpan.FromSeconds(result.CostTime);
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(wait, cts.Token); } catch (OperationCanceledException) { return; }
                List<OutMsg> outList;
                lock (s)
                {
                    if (cts.IsCancellationRequested) return;
                    if (sess != null) lock (Pending) if (Pending.TryGetValue(sess, out var cur) && cur == cts) Pending.Remove(sess);
                    outList = Finish(s, costItem, cost, fish).Select(OutMsg.Of).ToList();
                    Handlers.Flush(s, outList);
                    persist?.Invoke();
                }
                try { await push(outList); } catch (Exception e) { Log.Warn("釣りの結果を送れません: " + e.Message); }
            });
        }
        return new() { rsp };
    }

    /// <summary>The catch: cost taken, fish given, counts for quests / achievements / proficiency.</summary>
    public static List<IMessage> Finish(PlayerSave s, uint costItem, long cost, M.FishingInfoConfigure? fish)
    {
        var g = new Field.Grants();
        if (s.Items.GetValueOrDefault(costItem) < cost)
            return new() { new FishingResultNotice { Status = costItem == Energy ? StatusCode.EnergyNotEnough : StatusCode.ItemNotEnough } };
        Account.Consume(s, costItem, cost, g.Pack);
        var quests = new List<QuestSave>();
        if (costItem == Energy) quests.AddRange(Account.Progress(s, EAchieveCondition.UseEnergy, 0, (uint)cost));
        var notice = new FishingResultNotice { Status = StatusCode.Ok };
        var before = s.Life.GetValueOrDefault((int)LifeType.Fishing)?.Proficiency ?? 0;
        if (fish != null)
        {
            Field.Give(s, (uint)(fish.ItemID != 0 ? fish.ItemID : fish.ID), 1, g);
            notice.Items.AddRange(g.Shown);
            quests.AddRange(Account.Progress(s, EAchieveCondition.FishingSuccess1, (uint)fish.ID));
            Log.Info($"釣り結果: {GameData.ItemName(fish.ItemID != 0 ? fish.ItemID : fish.ID)}");
        }
        else
        {
            quests.AddRange(Account.Progress(s, EAchieveCondition.FishingFail1, 0));
            Log.Info("釣り結果: 何も釣れなかった");
        }
        var o = Field.WithPack(notice, g, s, quests);
        var life = s.Life.GetValueOrDefault((int)LifeType.Fishing);
        if (life != null && life.Proficiency != before)
            o.Add(new LifeProficiencyNotice { Status = StatusCode.Ok, LifeProficiency = new LifeProficiency { LifeType = LifeType.Fishing, ProficiencyValue = life.Proficiency } });
        return o;
    }
}
