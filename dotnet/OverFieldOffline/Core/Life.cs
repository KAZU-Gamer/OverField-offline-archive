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

    public static long ConfigInt(string key, long def) =>
        Config.Value.TryGetValue(key, out var v) && v.Count > 0 && long.TryParse(v[0], out var n) ? n : def;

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

    /// <summary>PlayerEnergyInfoRsp.energyItem: the official answer tags item 11 EBagItemTag_Energy.</summary>
    static ItemDetail EnergyDetail(PlayerSave s)
    {
        var d = Account.BaseDetail(Energy, s.Items.GetValueOrDefault(Energy));
        d.MainItem.ItemTag = EBagItemTag.Energy;
        return d;
    }

    public static List<IMessage> EnergyInfo(PlayerSave s)
    {
        DailyRefill(s);
        return new() { new PlayerEnergyInfoRsp { Status = StatusCode.Ok, EnergyBuyNum = BuyNum(s), EnergyItem = EnergyDetail(s) } };
    }

    public static List<IMessage> EnergyBuy(PlayerSave s)
    {
        DailyRefill(s);
        var n = BuyNum(s);
        var tiers = BuyTiers;
        if (n >= tiers.Count) return new() { new PlayerEnergyBuyRsp { Status = StatusCode.EnergyBuyTimesLimit, EnergyBuyNum = n } };
        var (item, cost, gain) = tiers[(int)n];
        if (Account.Payable(s, item) < cost) return new() { new PlayerEnergyBuyRsp { Status = StatusCode.ItemNotEnough, EnergyBuyNum = n } };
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

    /// <summary>A life skill the player can use: learned (Lv ≥ 1) and its first study finished (a higher level in study keeps the lower one).</summary>
    public static bool HasSkill(PlayerSave s, LifeType type, uint skillId)
    {
        if (s.Life.GetValueOrDefault((int)type) is not { } l || !l.Skills.TryGetValue(skillId, out var k) || k.Lv == 0) return false;
        return k.Lv > 1 || k.Until == 0 || DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= k.Until;
    }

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
        // 釣り竿（公式は weaponId、テストは instance）: 耐久 0 で自動釣りが終わったあと、もう一度始めると最大に戻る（仕様 2026-12-07）
        var rod = FindRod(s, req.FishingRodId);
        var pre = new List<IMessage>();
        if (rod != null && RodDurability(rod) == 0)
        {
            rod.Durability = RodMax(rod);
            Log.Info($"釣り竿 {GameData.ItemName((int)rod.WeaponId)} の耐久を {rod.Durability} に回復");
            var pn = new PackNotice { Status = StatusCode.Ok }; pn.Items.Add(Account.WeaponDetail(rod)); pre.Add(pn);
        }
        // 釣り餌（餌箱 fishing_box_id）: 1 回で 1 つ（釣れても釣れなくても）。なければ始められない
        var bait = req.FishingBoxId;
        if (bait != 0 && s.Items.GetValueOrDefault(bait) < 1)
        {
            Log.Info($"釣り: 餌 {GameData.ItemName((int)bait)} がない");
            return new() { new FishingRsp { Status = StatusCode.ItemNotEnough } };
        }
        if (Account.Payable(s, costItem) < cost)
        {
            Log.Info($"釣り: {GameData.ItemName((int)costItem)} が不足（{s.Items.GetValueOrDefault(costItem)}/{cost}）");
            return new() { new FishingRsp { Status = costItem == Energy ? StatusCode.EnergyNotEnough : StatusCode.ItemNotEnough } };
        }
        var rnd = Random.Shared;
        // 釣りスキル（仕様 2026-12-07）: 釣りの達人＝待ち時間の短縮、リコ＝掛かる確率、モリー＝もう 1 匹、小型・中型・大型魚の達人＝その大きさの魚が出やすい
        float Sk(ELifeSpellEffectType e) => Achievements.SkillEffect(s, (int)LifeType.Fishing, e).P1;
        var waitSec = fixedWait ?? (int)Math.Max(3, Math.Round(rnd.Next(3, 21) * (1 - Math.Min(0.9f, Sk(ELifeSpellEffectType.ReduceFishingTime)))));
        var result = new FishingEventResult { CostTime = (uint)waitSec };
        // events whose items can happen: a skill event (NewFishEventType 4 = ActiveSpell1, Param1 = the skill: 210/220/230 ->
        // 30400/30500/30600) only when the player has learned that fishing skill (2026-12-06 report: skills never learned
        // showed up in the fishing log)
        var events = Fish.Value.FishingEvent.Datas
            .Select(e => (e.ID, Items: e.FishingEventItems.Where(i => i.NewFishEventType != 4 || HasSkill(s, LifeType.Fishing, (uint)i.Param1)).ToList()))
            .Where(e => e.Items.Count > 0).ToList();
        for (int t = (int)result.CostTime; t > 1 && events.Count > 0; t -= 5)
        {
            var e = events[rnd.Next(events.Count)];
            result.FishingEventList.Add(new FishingEventMsg { ID = (uint)e.ID, Index = (uint)e.Items[rnd.Next(e.Items.Count)].Index });
        }
        M.FishingInfoConfigure? fish = null;
        if (rnd.NextDouble() < 0.5 + Sk(ELifeSpellEffectType.FishingSuccessRateAdd))
        {
            var all = Fish.Value.FishingInfo.Datas;
            var cand = all.Where(f => f.IsShow && f.NeedLevel <= level).ToList();
            if (cand.Count == 0) cand = all.ToList();
            if (cand.Count > 0)
            {
                // 大きさの達人: その大きさ（NewSizeType 1 小 / 2 中 / 3 大）の魚の重みを 1 + 効果値に
                var w = cand.Select(f => 1.0 + f.NewSizeType switch { 1 => Sk(ELifeSpellEffectType.FishingSmallRateAdd), 2 => Sk(ELifeSpellEffectType.FishingMediumRateAdd), 3 => Sk(ELifeSpellEffectType.FishingLargeRateAdd), _ => 0 }).ToList();
                // 「品質が高い餌箱ほど、高レベルの魚を釣り上げる確率が高くなります」; each fish names its grade (「N級の餌箱を使うとより入手しやすく
                // なる」 = needed level 1-2 → 1 … 9-10 → 5; the four pieces of junk name none). How much is not in the data: ×3 (estimate)
                if (bait is >= 5021001 and <= 5021005)
                    for (int i = 0; i < cand.Count; i++)
                        if (cand[i].ID is not (>= 5022001 and <= 5022004) && (cand[i].NeedLevel + 1) / 2 == bait - 5021000) w[i] *= 3;
                var pick = rnd.NextDouble() * w.Sum();
                fish = cand[^1];
                for (int i = 0; i < cand.Count; i++) { if (pick < w[i]) { fish = cand[i]; break; } pick -= w[i]; }
                var min = fish.MinSize > 0 ? fish.MinSize : 1f; var max = Math.Max(min, fish.MaxSize > 0 ? fish.MaxSize : 200f);
                result.FishInfos.Add(new FishData { ID = (uint)fish.ID, Length = (float)Math.Round(min + rnd.NextDouble() * (max - min), 1) });
            }
        }
        // 竿の耐久: 釣れたら 1、「耐久-5」のイベント（NewFishEventType 0, Param1 -5）ごとに 5（仕様 2026-12-07）。
        // costEndurance は公式でもエネルギーとは別の値（記録 2026-12-03: 30 / 10、エネルギーは 1 ずつ）なので、竿の消費を入れる
        uint wear = fish != null ? 1u : 0u;
        foreach (var ev in result.FishingEventList)
        {
            var item = Fish.Value.FishingEvent.Datas.FirstOrDefault(e => e.ID == ev.ID)?.FishingEventItems.FirstOrDefault(i => i.Index == ev.Index);
            if (item is { NewFishEventType: 0, Param1: < 0 }) wear += (uint)Math.Round(-item.Param1);
        }
        result.CostEndurance = wear;
        var extra = fish != null && Extras.Roll(Sk(ELifeSpellEffectType.FishingAddGains));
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
                    var before = sess?.Store.Snapshot();
                    try
                    {
                        outList = Finish(s, costItem, cost, fish, rod, bait, wear, extra ? 2 : 1).Select(OutMsg.Of).ToList();
                        Handlers.Flush(s, outList);
                    }
                    catch (Exception e) // nothing half done: no bait / energy taken without the result (不具合 2026-12-14)
                    {
                        Log.Error($"釣りの結果の処理に失敗したため、変更を取り消しました: {e}");
                        if (before != null) Store.Rollback(s, before);
                        return;
                    }
                    persist?.Invoke();
                }
                try { await push(outList); } catch (Exception e) { Log.Warn("釣りの結果を送れません: " + e.Message); }
            });
        }
        pre.Insert(0, rsp);
        return pre;
    }

    /// <summary>The rod of FishingReq.fishing_rod_id: an instance ID, or (live client) the weapon ID — then the one worn.</summary>
    static WeaponSave? FindRod(PlayerSave s, uint id) => id == 0 ? null
        : s.Weapons.FirstOrDefault(w => w.Instance == id)
          ?? s.Weapons.Where(w => w.WeaponId == id).OrderByDescending(w => s.Characters.Any(c => c.Appearance.FishingRod == w.Instance)).FirstOrDefault();

    static uint RodMax(WeaponSave w)
    {
        var cfg = GameData.Weapons.TryGetValue((int)w.WeaponId, out var c) ? (uint)Math.Max(0, c.Durability) : 0u;
        var raw = Account.FromB64<WeaponInstance>(w.Raw)?.Durability ?? 0u;
        return Math.Max(cfg, raw);
    }

    static uint RodDurability(WeaponSave w) => w.Durability ?? RodMax(w);

    /// <summary>The catch: cost taken, fish given, counts for quests / achievements / proficiency.</summary>
    public static List<IMessage> Finish(PlayerSave s, uint costItem, long cost, M.FishingInfoConfigure? fish, WeaponSave? rod = null, uint bait = 0, uint wear = 0, int count = 1)
    {
        var g = new Field.Grants();
        if (Account.Payable(s, costItem) < cost)
            return new() { new FishingResultNotice { Status = costItem == Energy ? StatusCode.EnergyNotEnough : StatusCode.ItemNotEnough } };
        // the bait is checked again when the catch is decided: ≤ 0.5.2 ignored a failed bait payment and still took the
        // energy and gave the fish (不具合 2026-12-14)
        if (bait != 0 && Account.Have(s, bait) < 1)
            return new() { new FishingResultNotice { Status = StatusCode.ItemNotEnough } };
        if (bait != 0) Account.Consume(s, bait, 1, g.Pack);
        Account.Consume(s, costItem, cost, g.Pack);
        // the live notice lists the bait and the energy left, then the catch (recording 2026-12-03: 5021004 6774, 11 799,
        // fish 1). The client takes the bait count shown while fishing from it: ≤ 2.29 listed only the catch, so after a
        // miss the bait shown did not go down (不具合 2026-12-08)
        var spent = g.Pack.ToList();
        if (rod != null && wear > 0)
        {
            var d = RodDurability(rod);
            rod.Durability = d > wear ? d - wear : 0;
            g.Pack.Add(Account.WeaponDetail(rod));
            Log.Info($"釣り竿の耐久 {d} → {rod.Durability}{(rod.Durability == 0 ? "（自動釣りは終了）" : "")}");
        }
        var quests = new List<QuestSave>();
        if (costItem == Energy) quests.AddRange(Account.Progress(s, EAchieveCondition.UseEnergy, 0, (uint)cost));
        var notice = new FishingResultNotice { Status = StatusCode.Ok };
        notice.Items.AddRange(spent);
        // 「昼間に / 夜に釣りを1回する」 (Param 1 / 2, game time): also without a catch
        quests.AddRange(Account.Progress(s, EAchieveCondition.FishingWhereTimesNum12, GardenEnv.IsDay(s) ? 1u : 2u));
        if (fish != null)
        {
            Field.Give(s, (uint)(fish.ItemID != 0 ? fish.ItemID : fish.ID), count, g);
            notice.Items.AddRange(g.Shown);
            quests.AddRange(Account.Progress(s, EAchieveCondition.FishingSuccess1, (uint)fish.ID));
            // 釣り依頼 401401..401464: 「〇〇を N 匹釣る」 (FishingSpecialTimesNum12, Param = the fish item). ≤ 0.5.2 never
            // counted it, so none of the 64 requests could be finished (不具合 2026-12-14)
            quests.AddRange(Account.Progress(s, EAchieveCondition.FishingSpecialTimesNum12, (uint)(fish.ItemID != 0 ? fish.ItemID : fish.ID), (uint)count, requireParam: true));
            // 「小型 / 中型の魚を1回釣る」 (Param = the size)
            if (fish.NewSizeType > 0) quests.AddRange(Account.Progress(s, EAchieveCondition.FishingSizeTypeTimesNum12, (uint)fish.NewSizeType));
            Log.Info($"釣り結果: {GameData.ItemName(fish.ItemID != 0 ? fish.ItemID : fish.ID)}");
        }
        else
        {
            quests.AddRange(Account.Progress(s, EAchieveCondition.FishingFail1, 0));
            Log.Info("釣り結果: 何も釣れなかった");
        }
        return Field.WithPack(notice, g, s, quests); // the proficiency and the task counts follow in Handlers.Flush
    }
}
