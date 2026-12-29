using System.Text.Json.Serialization;
using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Requests added in 2.19 (仕様書 §31). Every rule here comes from the client tables and the answers of the
/// official server in the recording of 2026-12-03; nothing is taken over from other server projects.
///   * crafting: MakePropReq / HandicraftReq / SewingReq (Make / Handicraft / Spin tables)
///   * EquipDisassembleReq (Weapon / Armor disassemble tables), ItemUseReq (Item.RelateID, GiftBag)
///   * character achievements (Character.CharacterAchieve / CharacterAchieveReward), 図鑑 posters, world level
///   * events: log-in bonus (ActivitySign), daily rewards (ActivityRegular), event missions (ActivityQuest),
///     the daily exchange (DailyTask)
///   * dispatch (Explore), mail, garden layouts, characters placed in the garden, camp fires, outfit dyeing
/// A recorded account takes the starting state of these from the recording the first time it is needed
/// (<see cref="Ensure"/>); a new account starts empty.
/// </summary>
public static class Extras
{
    // ------------------------------------------------------------ state
    public static ExtraSave Ensure(Store store)
    {
        var s = store.Save;
        if (!s.Ext.Seeded)
        {
            s.Ext.Seeded = true;
            if (store.HasCapture)
            {
                try { Seed(s, store.Replay); }
                catch (Exception e) { Log.Warn($"記録からの追加状態の取り込みに失敗: {e.Message}"); }
            }
        }
        if (!s.Ext.BadgeSeeded)
        {
            s.Ext.BadgeSeeded = true;
            if (store.HasCapture)
            {
                try { Laplace.Seed(s, store.Replay); }
                catch (Exception e) { Log.Warn($"記録からのラプラスツリーの取り込みに失敗: {e.Message}"); }
            }
        }
        if (!s.Ext.BlessSeeded)
        {
            s.Ext.BlessSeeded = true;
            if (store.HasCapture)
            {
                try { Bless.Seed(s, store); }
                catch (Exception e) { Log.Warn($"記録からの祈願の木の取り込みに失敗: {e.Message}"); }
            }
        }
        return s.Ext;
    }

    static T? Parse<T>(string b64) where T : class, IMessage<T>, new() => Account.FromB64<T>(b64);

    static void Seed(PlayerSave s, ReplayData r)
    {
        var x = s.Ext;
        // character achievements: the list answers, then later awards (newer)
        foreach (var (_, a) in CaptureSeed.PairsOf<GetCharacterAchievementListReq, GetCharacterAchievementListRsp>(r, "GetCharacterAchievementListReq"))
        {
            if (a.Status != StatusCode.Ok || a.CharacterId == 0) continue;
            var c = CharAch(x, a.CharacterId);
            foreach (var v in a.CharacterAchievementLst) c.Counts[v.AchieveId] = Math.Max(c.Counts.GetValueOrDefault(v.AchieveId), (long)v.Count);
            c.RewardedIndex.UnionWith(a.HasRewardedIds); c.RewardedIds.UnionWith(a.RewardedIdLst);
            c.Payment |= a.IsUnlockedPayment;
        }
        foreach (var (q, a) in CaptureSeed.PairsOf<GetCharacterAchievementAwardReq, GetCharacterAchievementAwardRsp>(r, "GetCharacterAchievementAwardReq"))
            if (a.Status == StatusCode.Ok) CharAch(x, q.CharacterId).RewardedIndex.UnionWith(a.RewardedIndexLst);
        foreach (var (q, a) in CaptureSeed.PairsOf<GetCharacterAchievementBadgeAwardReq, GetCharacterAchievementBadgeAwardRsp>(r, "GetCharacterAchievementBadgeAwardReq"))
            if (a.Status == StatusCode.Ok) CharAch(x, q.CharacterId).RewardedIds.UnionWith(a.RewardedAchievementIdLst);
        // 図鑑 posters: every recorded illustration was already rewarded
        foreach (var (_, a) in CaptureSeed.PairsOf<PosterIllustrationListReq, PosterIllustrationListRsp>(r, "PosterIllustrationListReq"))
            foreach (var p in a.PosterIllustrations) if (p.Status == RewardStatus.Reward) x.PosterRewarded.Add(p.PosterIllustrationId);
        foreach (var (q, a) in CaptureSeed.PairsOf<PosterIllustrationRewardReq, PosterIllustrationRewardRsp>(r, "PosterIllustrationRewardReq"))
            if (a.Status == StatusCode.Ok) x.PosterRewarded.Add(q.PosterIllustrationId);
        x.PosterSeeded = true;
        // world levels
        foreach (var (_, a) in CaptureSeed.PairsOf<WorldLevelAchieveListReq, WorldLevelAchieveListRsp>(r, "WorldLevelAchieveListReq"))
            foreach (var w in a.UnlockWorldLevels) if (!x.WorldLevels.Contains(w)) x.WorldLevels.Add(w);
        // events (the notices pushed after PlayerMainDataRsp), then the rewards taken later
        if (r.Sequences.TryGetValue("PlayerMainDataReq", out var seq))
            foreach (var e in seq)
            {
                if (e.Name == nameof(ActivitySignInDataNotice) && Parse<ActivitySignInDataNotice>(e.Body) is { } sn)
                    foreach (var i in sn.Info)
                        x.Sign[i.ActivityId] = new SignSave { LoginDay = i.LoginDay, Mask = i.RewardId, Open = i.OpenTime, Close = i.CloseTime, Init = i.InitTime, Day = Today };
                if (e.Name == nameof(ActivityQuestDataNotice) && Parse<ActivityQuestDataNotice>(e.Body) is { } qn)
                    foreach (var i in qn.Info)
                        x.Quest[i.ActivityId] = new ActQuestSave { Open = i.OpenTime, Close = i.CloseTime, Progress = i.ProgressReward, Rewarded = i.RewardAchieve.ToHashSet(), OpenDay = i.OpenDay };
                if (e.Name == nameof(ActivityRegularDataNotice) && Parse<ActivityRegularDataNotice>(e.Body) is { } rn)
                    foreach (var i in rn.Info)
                    {
                        var g = x.Regular[i.ActivityId] = new RegularSave { Open = i.OpenTime, Close = i.CloseTime, Day = Today };
                        foreach (var a in i.DailyAchieve.Concat(i.DailyRefreshAchieve)) if (a.IsReward) g.Daily.Add(a.AchieveId);
                        foreach (var a in i.PoolAchieve) if (a.IsReward) g.Pool.Add(a.AchieveId);
                    }
            }
        foreach (var (q, a) in CaptureSeed.PairsOf<ActivitySignInReq, ActivitySignInRsp>(r, "ActivitySignInReq"))
            if (a.Status == StatusCode.Ok && x.Sign.TryGetValue(q.ActivityId, out var sg)) sg.Mask |= a.RewardId | (1u << (int)q.Day);
        foreach (var (q, a) in CaptureSeed.PairsOf<ActivityRegularRewardReq, ActivityRegularRewardRsp>(r, "ActivityRegularRewardReq"))
            if (a.Status == StatusCode.Ok && x.Regular.TryGetValue(q.ActivityId, out var rg)) (q.PoolType == 1 ? rg.Daily : rg.Pool).Add(q.Param);
        // mail
        foreach (var (_, a) in CaptureSeed.PairsOf<GetMailsReq, GetMailsRsp>(r, "GetMailsReq"))
        {
            x.Mails.Clear();
            foreach (var m in a.Mails) x.Mails.Add(new MailSave { Raw = Account.ToB64(m), State = (int)m.MailState });
        }
        x.NextMailId = x.Mails.Select(m => MailPb(m).MailId).DefaultIfEmpty(0u).Max() + 1;
        // dispatch
        foreach (var (_, a) in CaptureSeed.PairsOf<ExploreInitReq, ExploreInitRsp>(r, "ExploreInitReq"))
        {
            x.Explores.Clear();
            foreach (var e in a.Explore) x.Explores[e.ExploreId] = ExploreSave.Of(e);
        }
        foreach (var (_, a) in CaptureSeed.PairsOf<ExploreReq, ExploreRsp>(r, "ExploreReq"))
            if (a.Status == StatusCode.Ok && a.Explore != null) x.Explores[a.Explore.ExploreId] = ExploreSave.Of(a.Explore);
        // garden: layout names, placed characters
        foreach (var (_, a) in CaptureSeed.PairsOf<GardenFurnitureSchemeReq, GardenFurnitureSchemeRsp>(r, "GardenFurnitureSchemeReq"))
            foreach (var (id, name) in a.Schemes) { if (!x.Schemes.TryGetValue(id, out var sc)) x.Schemes[id] = sc = new SchemeSave(); sc.Name = name; }
        foreach (var (q, a) in CaptureSeed.PairsOf<GardenPlaceCharacterReq, GardenPlaceCharacterRsp>(r, "GardenPlaceCharacterReq"))
        {
            if (a.Status != StatusCode.Ok) continue;
            if (q.IsRemove) x.Placed.Remove(q.CharacterId); else x.Placed[q.CharacterId] = new PlacedSave { Furniture = q.FurnitureId, Seat = q.SeatId };
        }
        Log.Info($"記録から追加の状態を取り込みました：キャラ実績 {x.CharAch.Count} 人、メール {x.Mails.Count} 通、探索派遣 {x.Explores.Count} 件、イベント {x.Sign.Count + x.Quest.Count + x.Regular.Count} 件");
    }

    internal static string Today => DateTime.Now.AddHours(-5).ToString("yyyyMMdd"); // daily reset 05:00

    /// <summary>At log-in: a new day counts one more log-in day for the log-in bonuses; daily rewards reset.</summary>
    public static void OnLogin(Store store)
    {
        var s = store.Save; var x = Ensure(store);
        var now = Commerce.NowMs(s);
        // log-in bonus events that are open now and not known yet (a new account: the permanent ones and the current ones)
        foreach (var a in SignActivities(s))
            if (!x.Sign.ContainsKey((uint)a.ID))
                x.Sign[(uint)a.ID] = new SignSave { LoginDay = 0, Open = Ms(a.OpeningTime), Close = Ms(a.ClosingTime), Init = now / 1000, Day = "" };
        foreach (var (id, sg) in x.Sign)
        {
            if (sg.Day == Today) continue;
            sg.Day = Today;
            var max = SignConfig(id)?.ActivitySignItem.Max(i => (uint)i.Days) ?? 7;
            if (sg.LoginDay < max) sg.LoginDay++;
        }
        foreach (var g in x.Regular.Values)
            if (g.Day != Today) { g.Day = Today; g.Daily.Clear(); }
        foreach (var a in RegularActivities(s))
            if (!x.Regular.ContainsKey((uint)a.ID)) x.Regular[(uint)a.ID] = new RegularSave { Open = Ms(a.OpeningTime), Close = Ms(a.ClosingTime), Day = Today };
        foreach (var a in QuestActivities(s))
            if (!x.Quest.ContainsKey((uint)a.ID)) x.Quest[(uint)a.ID] = new ActQuestSave { Open = Ms(a.OpeningTime), Close = Ms(a.ClosingTime), OpenDay = 1 };
    }

    static long Ms(string t) => GameData.ParseTime(t) is { } d ? new DateTimeOffset(d).ToUnixTimeMilliseconds() : 0;

    // ------------------------------------------------------------ tables
    static readonly Lazy<List<M.ActivityConfigure>> Activities = new(() => GameData.LoadTable<M.AllActivityDatas>("Activity").Activity.Datas.ToList());
    static readonly Lazy<Dictionary<int, M.ActivitySignConfigure>> Signs = new(() => GameData.LoadTable<M.AllActivitySignDatas>("ActivitySign").ActivitySign.Datas.ToDictionary(x => x.ID));
    static readonly Lazy<M.AllActivityRegularDatas> Regulars = new(() => GameData.LoadTable<M.AllActivityRegularDatas>("ActivityRegular"));
    static readonly Lazy<M.AllActivityQuestDatas> Quests = new(() => GameData.LoadTable<M.AllActivityQuestDatas>("ActivityQuest"));
    static readonly Lazy<List<M.DailyTaskRewardConfigure>> DailySteps = new(() => GameData.LoadTable<M.AllDailyTaskDatas>("DailyTask").DailyTaskReward.Datas.OrderBy(x => x.ID).ToList());
    static readonly Lazy<Dictionary<int, M.GiftBagConfigure>> GiftBags = new(() => GameData.LoadTable<M.AllGiftBagDatas>("GiftBag").GiftBag.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First()));
    static readonly Lazy<Dictionary<int, M.ExploreAreaConfigure>> ExploreAreas = new(() => GameData.LoadTable<M.AllExploreDatas>("Explore").ExploreArea.Datas.ToDictionary(x => x.ID));
    static readonly Lazy<M.AllCharacterDatas> CharTables = new(() => GameData.LoadTable<M.AllCharacterDatas>("Character"));
    static readonly Lazy<M.AllPosterDatas> PosterTables = new(() => GameData.LoadTable<M.AllPosterDatas>("Poster"));
    static readonly Lazy<List<M.WorldLevelConfigure>> WorldLevelRows = new(() => GameData.LoadTable<M.AllLevelDatas>("Level").WorldLevel.Datas.ToList());
    static readonly Lazy<M.AllWeaponDatas> WeaponTables = new(() => GameData.LoadTable<M.AllWeaponDatas>("Weapon"));
    static readonly Lazy<M.AllArmorDatas> ArmorTables = new(() => GameData.LoadTable<M.AllArmorDatas>("Armor"));
    static readonly Lazy<Dictionary<int, M.WeaponDisassembleConfigure>> WeaponDis = new(() => WeaponTables.Value.WeaponDisassemble.Datas.ToDictionary(x => x.ID));
    static readonly Lazy<Dictionary<int, M.ArmorDisassembleConfigure>> ArmorDis = new(() => ArmorTables.Value.ArmorDisassemble.Datas.ToDictionary(x => x.ID));

    static M.ActivityConfigure? ActivityRow(uint id) => Activities.Value.FirstOrDefault(a => a.ID == id);
    static M.ActivitySignConfigure? SignConfig(uint activityId) =>
        ActivityRow(activityId) is { } a && Signs.Value.TryGetValue(a.ActivityID != 0 ? a.ActivityID : a.ID, out var c) ? c : Signs.Value.GetValueOrDefault((int)activityId);

    static bool OpenNow(PlayerSave s, M.ActivityConfigure a)
    {
        var now = Commerce.Now(s);
        if (GameData.ParseTime(a.OpeningTime) is { } o && now < o) return false;
        if (GameData.ParseTime(a.ClosingTime) is { } c && now > c) return false;
        return true;
    }

    // permanent log-in bonuses have no times; limited ones only while open
    static IEnumerable<M.ActivityConfigure> SignActivities(PlayerSave s) =>
        Activities.Value.Where(a => a.NewActivityType == 1 && Signs.Value.ContainsKey(a.ActivityID != 0 ? a.ActivityID : a.ID) && OpenNow(s, a));
    static IEnumerable<M.ActivityConfigure> RegularActivities(PlayerSave s) =>
        Activities.Value.Where(a => a.NewActivityType == 4 && Regulars.Value.ActivityRegular.Datas.Any(r => r.ID == (a.ActivityID != 0 ? a.ActivityID : a.ID)) && OpenNow(s, a) && !string.IsNullOrEmpty(a.OpeningTime));
    static IEnumerable<M.ActivityConfigure> QuestActivities(PlayerSave s) =>
        Activities.Value.Where(a => Quests.Value.ActivityQuest.Datas.Any(q => q.ID == (a.ActivityID != 0 ? a.ActivityID : a.ID)) && OpenNow(s, a));

    // ------------------------------------------------------------ crafting
    /// <summary>One recipe row of Make / Handicraft / Spin.</summary>
    sealed record Recipe(uint Id, int Level, uint Energy, long EnergyNum, List<(uint Item, long Num)> Needs, float Rate, uint Product, bool Process);

    static readonly Lazy<Dictionary<int, Dictionary<uint, Recipe>>> Recipes = new(() =>
    {
        var d = new Dictionary<int, Dictionary<uint, Recipe>>();
        d[3] = GameData.LoadTable<M.AllMakeDatas>("Make").MakeItem.Datas.GroupBy(x => (uint)x.ID).ToDictionary(g => g.Key, g => { var x = g.First(); return new Recipe((uint)x.ID, x.MakeLevel, (uint)x.NeedItemID, x.NeedItemCount, x.MakeItems.Select(i => ((uint)i.ItemID, (long)i.ItemCount)).ToList(), x.SuccessfulProbability, (uint)x.GetItemID, x.NewMakeType == 1); });
        d[4] = GameData.LoadTable<M.AllHandicraftDatas>("Handicraft").HandicraftItem.Datas.GroupBy(x => (uint)x.ID).ToDictionary(g => g.Key, g => { var x = g.First(); return new Recipe((uint)x.ID, x.HandicraftLevel, (uint)x.NeedItemID, x.NeedItemCount, x.HandicraftItems.Select(i => ((uint)i.ItemID, (long)i.ItemCount)).ToList(), x.SuccessfulProbability, (uint)x.GetItemID, x.NewHandicraftType == 1); });
        d[5] = GameData.LoadTable<M.AllSpinDatas>("Spin").SpinItem.Datas.GroupBy(x => (uint)x.ID).ToDictionary(g => g.Key, g => { var x = g.First(); return new Recipe((uint)x.ID, x.SpinLevel, (uint)x.NeedItemID, x.NeedItemCount, x.SpinItems.Select(i => ((uint)i.ItemID, (long)i.ItemCount)).ToList(), x.SuccessfulProbability, (uint)x.GetItemID, x.NewSpinType == 1); });
        return d;
    });

    static readonly Dictionary<int, (EAchieveCondition Success, EAchieveCondition Process, EAchieveCondition Num, LifeType Type, string Label)> Kinds = new()
    {
        [3] = (EAchieveCondition.MakeSuccess1, EAchieveCondition.MakeProcess1, EAchieveCondition.MakeNum01, LifeType.Making, "制作"),
        [4] = (EAchieveCondition.HandicraftSuccess1, EAchieveCondition.HandicraftProcess1, EAchieveCondition.HandicraftNum01, LifeType.Handicraft, "手芸"),
        [5] = (EAchieveCondition.SpinSuccess1, EAchieveCondition.SpinProcess1, EAchieveCondition.SpinNum01, LifeType.Sewing, "裁縫"),
    };

    static readonly Dictionary<int, (ELifeSpellEffectType SuccessRate, ELifeSpellEffectType ProcessRate, ELifeSpellEffectType Reduce, ELifeSpellEffectType Return, ELifeSpellEffectType Restore)> SkillKinds = new()
    {
        [3] = (ELifeSpellEffectType.MakeSuccessRateAdd, ELifeSpellEffectType.MakeSuccessRateAdd, ELifeSpellEffectType.MakeReduceMaterials, ELifeSpellEffectType.None, ELifeSpellEffectType.MakeRestoreEnergy),
        [4] = (ELifeSpellEffectType.HandicraftSuccessRateAdd, ELifeSpellEffectType.HandicraftProcessRateAdd, ELifeSpellEffectType.HandicraftReduceMaterials, ELifeSpellEffectType.HandicraftReturnMaterials, ELifeSpellEffectType.HandicraftRestoreEnergy),
        [5] = (ELifeSpellEffectType.SpinSuccessRateAdd, ELifeSpellEffectType.SpinProcessingRateAdd, ELifeSpellEffectType.SpinReduceMaterials, ELifeSpellEffectType.SpinReturnMaterials, ELifeSpellEffectType.SpinRestoreEnergy),
    };
    internal static bool Roll(float p) => p > 0 && Random.Shared.NextDouble() < p;

    /// <summary>
    /// 節約マスター / 節約家 「必要な素材を X% 減少させる」: the number needed itself is smaller, ceil(count × (1 - rate)), for 制作
    /// only (not 加工), as the client shows it (ProductionListSystem.GetCanCookCount / GetCanMakeCount / …). ≤ 0.5.2.3 read
    /// the rate as the chance of using no material at all.
    /// </summary>
    internal static long Reduced(long count, float rate) => rate <= 0 ? count : Math.Max(1, (long)Math.Ceiling((1f - rate) * count));

    /// <summary>
    /// A failed 制作 / 手芸 / 裁縫 gives part of the recipe's materials back (仕様 2026-12-20), listed in skillReturnItems: recording 2026-12-03 (手芸 5052010, twice
    /// the same) 3 → 2 and 8 → 5 returned, the energy not. Two thirds, rounded down: the rule is an estimate from these.
    /// </summary>
    internal static void ReturnOnFail(PlayerSave s, IEnumerable<KeyValuePair<uint, long>> mats, LifeCommonResult res, List<ItemDetail> changes)
    {
        foreach (var (item, n) in mats)
        {
            var back = n * 2 / 3;
            if (back <= 0) continue;
            Account.Grant(s, item, back, changes);
            res.SkillReturnItems.Add(new BaseItem { ItemId = item, Num = back });
        }
    }

    /// <summary>
    /// Same flow as cooking: check level, energy (item 11) and materials, use them, roll the success rate, give the
    /// product, then count the life conditions (they raise proficiency and the life achievements).
    /// </summary>
    static (StatusCode Status, LifeCommonResult Result, Field.Grants G, List<QuestSave> Quests) Craft(PlayerSave s, int life, uint id)
    {
        var k = Kinds[life];
        var res = new LifeCommonResult { LifeType = k.Type };
        var g = new Field.Grants(); var quests = new List<QuestSave>();
        if (!Recipes.Value[life].TryGetValue(id, out var r)) return (StatusCode.CfgNotFound, res, g, quests);
        var level = s.Life.TryGetValue(life, out var ls) ? Math.Max(1u, ls.Level) : 1u;
        if (r.Level > level) return (StatusCode.BadReq, res, g, quests);
        var needs = new Dictionary<uint, long>();
        void Need(uint item, long n) { if (item != 0 && n > 0) needs[item] = needs.GetValueOrDefault(item) + n; }
        Need(r.Energy, r.EnergyNum);
        var fx = SkillKinds[life];
        float Fx(ELifeSpellEffectType e) => Achievements.SkillEffect(s, life, e).P1;
        var reduce = r.Process ? 0 : Fx(fx.Reduce);
        foreach (var (i, n) in r.Needs) Need(i, Reduced(n, reduce));
        Life.DailyRefill(s);
        if (needs.TryGetValue(11, out var en) && s.Items.GetValueOrDefault(11u) < en) return (StatusCode.EnergyNotEnough, res, g, quests);
        if (needs.Any(n => Account.Payable(s, n.Key) < n.Value)) return (StatusCode.ItemNotEnough, res, g, quests);
        // 生産スキル（仕様 2026-12-07: 習得したスキルの効果が実際に出る）: 成功率・加工の成功率・材料の節約・材料の返却・エネルギーの回復
        var used = new List<ItemDetail>();
        foreach (var (i, n) in needs) Account.Consume(s, i, n, used);
        var rateAdd = Fx(r.Process ? fx.ProcessRate : fx.SuccessRate);
        bool ok = r.Rate <= 0 || Random.Shared.NextDouble() < r.Rate + rateAdd;
        res.IsSuccess = ok;
        var energyUsed = needs.GetValueOrDefault(11u);
        // 「成功すると、エネルギーが回復する」: a failure costs all of it, and it is not in skillReturnItems (recording 2026-12-03)
        if (ok && fx.Restore != ELifeSpellEffectType.None && Fx(fx.Restore) is var back and > 0 && energyUsed > 0)
        {
            var n = Math.Min(energyUsed, (long)Math.Round(back));
            Account.Grant(s, 11, n, used);
        }
        // 倹約の達人 「制作成功時に X% の確率で N つのランダム素材を返却」: N picks of one, each its own entry (recording 2026-12-03, a 加工)
        if (ok && fx.Return != ELifeSpellEffectType.None && Achievements.SkillEffect(s, life, fx.Return) is var (rp, rn) && Roll(rp))
        {
            var mats = needs.Where(x => x.Key != 11).ToList();
            if (mats.Count > 0)
            {
                var left = mats.SelectMany(x => Enumerable.Repeat(x.Key, (int)Math.Min(x.Value, 100))).ToList();
                for (int i = Math.Max(1, (int)Math.Round(rn)); i > 0 && left.Count > 0; i--)
                {
                    int at = Random.Shared.Next(left.Count);
                    Account.Grant(s, left[at], 1, used);
                    res.SkillReturnItems.Add(new BaseItem { ItemId = left[at], Num = 1 });
                    left.RemoveAt(at);
                }
            }
        }
        // 「手芸失敗！入手：」 has a list, 「制作失敗」 / 「裁縫失敗」 have none (Text_Production_*_FailGet: 手工艺失败获得了 / 制造失败 / 纺织失败)
        // Part of the recipe's materials comes back for all three (仕様 2026-12-20; the share is from a recorded 手芸). What a failed 手芸 gives is in no table
        // (one recorded recipe gave 鉄片 ×1, itself a material of that recipe), so nothing is given (仕様 2026-12-20).
        if (!ok) ReturnOnFail(s, needs.Where(x => x.Key != 11), res, used);
        if (ok)
        {
            Field.Give(s, r.Product, 1, g);
            res.ResultItems.AddRange(g.Shown);
            quests.AddRange(Account.Progress(s, r.Process ? k.Process : k.Success, 0));
            if (k.Type == LifeType.Making) foreach (var c in WishQuests.FurnitureConditions) quests.AddRange(Account.ProgressCondition(s, c));
            quests.AddRange(Account.Progress(s, k.Num, r.Id, requireParam: true));
            if (r.Product != r.Id) quests.AddRange(Account.Progress(s, k.Num, r.Product, requireParam: true));
        }
        if (needs.TryGetValue(11, out var e2)) quests.AddRange(Account.Progress(s, EAchieveCondition.UseEnergy, 0, (uint)e2));
        foreach (var c in used) g.Pack.Insert(0, c);
        Log.Info($"{k.Label} {GameData.ItemName((int)r.Product)}: {(ok ? "成功" : "失敗")}");
        return (StatusCode.Ok, res, g, quests);
    }

    public static List<IMessage> MakeProp(PlayerSave s, MakePropReq q) { var (st, res, g, qs) = Craft(s, 3, q.MakeId); return Field.WithPack(new MakePropRsp { Status = st, LifeCommonResult = res }, g, s, qs); }
    public static List<IMessage> Handicraft(PlayerSave s, HandicraftReq q) { var (st, res, g, qs) = Craft(s, 4, q.HandicraftId); return Field.WithPack(new HandicraftRsp { Status = st, LifeCommonResult = res }, g, s, qs); }
    public static List<IMessage> Sewing(PlayerSave s, SewingReq q) { var (st, res, g, qs) = Craft(s, 5, q.SewingId); return Field.WithPack(new SewingRsp { Status = st, LifeCommonResult = res }, g, s, qs); }

    // ------------------------------------------------------------ equipment / items
    // the disassemble row hangs off the property group of the equipment's level (as the upgrade rows do)
    static int WeaponDisassembleId(WeaponSave w)
    {
        if (!GameData.Weapons.TryGetValue((int)w.WeaponId, out var cfg)) return 0;
        var prop = WeaponTables.Value.WeaponProperty.Datas.FirstOrDefault(x => x.ID == cfg.WeaponPropertyID);
        var g = prop?.WeaponPropertyGroupInfo.FirstOrDefault(x => x.MinLevel <= w.Level && w.Level <= x.MaxLevel) ?? prop?.WeaponPropertyGroupInfo.FirstOrDefault();
        return g?.DisassembleID ?? 0;
    }

    static int ArmorDisassembleId(ArmorSave a)
    {
        var cfg = Equipment.ArmorConfig(a.ArmorId);
        var prop = cfg == null ? null : ArmorTables.Value.ArmorProperty.Datas.FirstOrDefault(x => x.ID == cfg.ArmorPropertyID);
        var g = prop?.ArmorPropertyGroupInfo.FirstOrDefault(x => x.MinLevel <= a.Level && a.Level <= x.MaxLevel) ?? prop?.ArmorPropertyGroupInfo.FirstOrDefault();
        return g?.DisassembleID ?? 0;
    }

    /// <summary>Disassemble unequipped, unlocked weapons / modules: the disassemble row's items (rate, min..max).</summary>
    public static List<IMessage> Disassemble(PlayerSave s, EquipDisassembleReq q)
    {
        var rsp = new EquipDisassembleRsp { Status = StatusCode.Ok };
        // nothing chosen, or the same piece twice: refused. ≤ 0.5.2 removed a doubled weapon once but rolled and answered
        // twice, and an empty choice still counted as a disassembly (不具合 2026-12-14)
        if (q.WeaponIds.Count + q.ArmorIds.Count == 0 || q.WeaponIds.Distinct().Count() != q.WeaponIds.Count || q.ArmorIds.Distinct().Count() != q.ArmorIds.Count)
            return new() { new EquipDisassembleRsp { Status = StatusCode.BadReq } };
        var weapons = q.WeaponIds.Select(id => s.Weapons.FirstOrDefault(w => w.Instance == id)).ToList();
        var armors = q.ArmorIds.Select(id => s.Armors.FirstOrDefault(a => a.Instance == id)).ToList();
        if (weapons.Any(w => w == null || w.Wearer != 0 || w.Lock) || armors.Any(a => a == null || a.Wearer != 0 || a.Lock)
            || s.Characters.Any(c => q.WeaponIds.Contains(c.WeaponInstance)))
            return new() { new EquipDisassembleRsp { Status = StatusCode.BadReq } };
        var gains = new Dictionary<uint, long>();
        void Roll(IEnumerable<(int Item, int Min, int Max, float Rate)> rows)
        {
            foreach (var (item, min, max, rate) in rows)
            {
                if (item == 0 || (rate > 0 && rate < 1 && Random.Shared.NextDouble() >= rate)) continue;
                var n = Random.Shared.Next(Math.Max(0, min), Math.Max(min, max) + 1);
                if (n > 0) gains[(uint)item] = gains.GetValueOrDefault((uint)item) + n;
            }
        }
        foreach (var w in weapons)
        {
            var dis = WeaponDisassembleId(w!);
            if (WeaponDis.Value.TryGetValue(dis, out var row)) Roll(row.WeaponDisassembleItem.Select(i => (i.ItemID, i.ItemMinCount, i.ItemMaxCount, i.ItemRate)));
            s.Weapons.Remove(w); rsp.WeaponIds.Add(w.Instance);
        }
        foreach (var a in armors)
        {
            var dis = ArmorDisassembleId(a!);
            if (ArmorDis.Value.TryGetValue(dis, out var row)) Roll(row.ArmorDisassembleItem.Select(i => (i.ItemID, i.ItemMinCount, i.ItemMaxCount, i.ItemRate)));
            s.Armors.Remove(a); rsp.ArmorIds.Add(a.Instance);
        }
        var g = new Field.Grants();
        foreach (var (i, n) in gains) Field.Give(s, i, n, g);
        rsp.Items.AddRange(g.Shown);
        var quests = new List<QuestSave>();
        if (weapons.Count > 0) quests.AddRange(Account.Progress(s, EAchieveCondition.DisassembleWeaponNum, 0, (uint)weapons.Count));
        quests.AddRange(Account.Progress(s, EAchieveCondition.Decompose0, 0)); // 1回分解を実行する (祈願クエスト 524003)
        if (armors.Count > 0) quests.AddRange(Account.Progress(s, EAchieveCondition.DisassembleArmorNum, 0, (uint)armors.Count));
        Log.Info($"分解: 武器 {weapons.Count}・モジュール {armors.Count} → {string.Join("、", gains.Select(x => $"{GameData.ItemName((int)x.Key)}×{x.Value}"))}");
        return Field.WithPack(rsp, g, s, quests);
    }

    /// <summary>
    /// Items used from the bag. Recording: 180 (Vitality) gives RelateID (30) of item 10, 170 (Energy) gives
    /// RelateID (50) of item 11, food is used up. Gift boxes open their GiftBag reward groups (chooseItemId picks one).
    /// </summary>
    public static List<IMessage> ItemUse(PlayerSave s, ItemUseReq q)
    {
        var num = Math.Max(1u, q.Num);
        if (!GameData.Items.TryGetValue((int)q.ItemId, out var item)) return new() { new ItemUseRsp { Status = StatusCode.CfgNotFound } };
        if (s.Items.GetValueOrDefault(q.ItemId) < num) return new() { new ItemUseRsp { Status = StatusCode.ItemNotEnough } };
        var tag = (EBagItemTag)item.NewBagItemTag;
        var g = new Field.Grants();
        var used = new List<ItemDetail>();
        Buff? buff = null;
        switch (tag)
        {
            case EBagItemTag.Vitality:
                Account.Consume(s, q.ItemId, num, used);
                Field.Give(s, 10, (long)item.RelateID * num, g);
                break;
            case EBagItemTag.MoonCard:     // マンスリーパス(1日): RelateID days each
            case EBagItemTag.MonthlyCard:  // アクティベートカード: 30 days each
            {
                var days = (tag == EBagItemTag.MonthlyCard ? Core.Activities.MoonCardDays : Math.Max(1, item.RelateID)) * (long)num;
                var st = Core.Activities.UseMoonCard(s, days); // at most 180 days left
                if (st != StatusCode.Ok) return new() { new ItemUseRsp { Status = st } };
                Account.Consume(s, q.ItemId, num, used);
                var o = new List<IMessage> { new ItemUseRsp { Status = StatusCode.Ok } };
                var pn = new PackNotice { Status = StatusCode.Ok }; pn.Items.AddRange(used); o.Add(pn);
                o.AddRange(Core.Activities.LoginNotices(s));
                return o;
            }
            case EBagItemTag.TeleportKey: // 四季の鍵: the client opens the entry card of the field
                return new() { GatherFields.Use(s, q.ItemId) is > 0 and var field
                    ? new ItemUseRsp { Status = StatusCode.Ok, DungeonId = field } : new ItemUseRsp { Status = StatusCode.CfgNotFound } };
            case EBagItemTag.Energy:
                Account.Consume(s, q.ItemId, num, used);
                Field.Give(s, 11, (long)item.RelateID * num, g);
                break;
            case EBagItemTag.Gift:
            {
                if (!GiftBags.Value.TryGetValue(item.RelateID != 0 ? item.RelateID : item.ID, out var bag) && !GiftBags.Value.TryGetValue(item.ID, out bag))
                    return new() { new ItemUseRsp { Status = StatusCode.CfgNotFound } };
                if (bag.PlayerLv > 0 && s.Level < bag.PlayerLv) return new() { new ItemUseRsp { Status = StatusCode.PlayerLevelLimit } };
                if (bag.UseItemID != 0 && s.Items.GetValueOrDefault((uint)bag.UseItemID) < (long)bag.UseItemCount * num) return new() { new ItemUseRsp { Status = StatusCode.ItemNotEnough } };
                var choices = bag.GiftBagGroup.SelectMany(x => Field.Roll(s, x.RewardPoolGroupID)).ToList();
                if (q.ChooseItemId != 0 && !choices.Any(c => c.Item == q.ChooseItemId)) return new() { new ItemUseRsp { Status = StatusCode.BadReq } };
                Account.Consume(s, q.ItemId, num, used);
                if (bag.UseItemID != 0) Account.Consume(s, (uint)bag.UseItemID, (long)bag.UseItemCount * num, used);
                for (int i = 0; i < num; i++)
                {
                    var roll = i == 0 ? choices : bag.GiftBagGroup.SelectMany(x => Field.Roll(s, x.RewardPoolGroupID)).ToList();
                    foreach (var (it, n) in q.ChooseItemId != 0 ? roll.Where(c => c.Item == q.ChooseItemId).Take(1) : roll) Field.Give(s, it, n, g);
                }
                break;
            }
            case EBagItemTag.Agentia:
            {
                // 女装の魂 / 薔薇の心 / かくれんぼポーション: a GLOBAL buff (GlobalBuff 481 / 491 / 471) for the time in the
                // item's name, sent as PlayerBuffNotice like the cooking buffs. ≤ 0.5.2 only took the item (不具合 2026-12-14)
                if (AgentiaBuff(q.ItemId) is not { } ab) return new() { new ItemUseRsp { Status = StatusCode.CfgNotFound } };
                Account.Consume(s, q.ItemId, num, used);
                var gb = StartGlobalBuff(s, ab.Buff, ab.Seconds * num);
                foreach (var c in used) g.Pack.Insert(0, c);
                Log.Info($"アイテム使用 {GameData.ItemName((int)q.ItemId)}×{num}：効果は {DateTimeOffset.FromUnixTimeSeconds(gb).ToLocalTime():yyyy-MM-dd HH:mm} まで");
                var ao = Field.WithPack(new ItemUseRsp { Status = StatusCode.Ok }, g, s);
                ao.Add(new PlayerBuffNotice { Status = StatusCode.Ok, PlayerBuffs = { GlobalBuffs(s) } });
                return ao;
            }
            case EBagItemTag.Food:
                Account.Consume(s, q.ItemId, num, used); // the effect itself is applied by the client
                Account.Progress(s, EAchieveCondition.EatFood, q.ItemId, num); // 食べ物を使う（通行証のミッションなど）
                buff = FoodBuff(s, q.ItemId);
                break;
            default:
                return new() { new ItemUseRsp { Status = StatusCode.BadReq } };
        }
        foreach (var c in used) g.Pack.Insert(0, c);
        var rsp = new ItemUseRsp { Status = StatusCode.Ok };
        rsp.Items.AddRange(g.Shown);
        Log.Info($"アイテム使用 {GameData.ItemName((int)q.ItemId)}×{num}");
        var outp = Field.WithPack(rsp, g, s);
        if (buff != null) outp.Add(new PlayerBuffNotice { Status = StatusCode.Ok, PlayerBuffs = { new PlayerBuff { SystemType = PlayerBuff.Types.BuffSystemType.Life, BuffLst = { buff } } } });
        return outp;
    }

    // ------------------------------------------------------------ food buffs
    static readonly Lazy<Dictionary<uint, M.CookAffectConfigure>> CookAffects = new(() =>
        GameData.LoadTable<M.AllCookingDatas>("Cooking").CookAffect.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));

    /// <summary>
    /// Eating a dish starts its buff (CookAffect: BuffID; NewCookFoodEffectType 1 = FoodEffectTypeParam seconds), made longer
    /// by the cooking skill 料理の効果時間 (FoodTimeAdd, +10 %..+55 %). The live server sent PlayerBuffNotice (LIFE) with only
    /// that buff: 5013023 (900 s) with the skill at Lv1 ended 990 s after the use (recording 2026-12-03).
    /// </summary>
    static Buff? FoodBuff(PlayerSave s, uint item)
    {
        if (!CookAffects.Value.TryGetValue(item, out var a) || a.BuffID == 0 || a.NewCookFoodEffectType != 1 || a.FoodEffectTypeParam <= 0) return null;
        var add = Achievements.SkillEffect(s, (int)LifeType.Cooking, ELifeSpellEffectType.FoodTimeAdd).P1;
        var end = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (long)(a.FoodEffectTypeParam * (1 + (double)add) + 1e-6);
        s.Ext.FoodBuffs[(uint)a.BuffID] = end;
        return BuffPb(s, (uint)a.BuffID, end);
    }

    /// <summary>The end is kept in real time and sent on the clock the client compares it with (a past period / channel date).</summary>
    static Buff BuffPb(PlayerSave s, uint id, long end) => new() { BuffId = id, EndTime = end + Commerce.OffsetSeconds(s) };

    /// <summary>
    /// Agentia item -> GlobalBuff (NewGlobalBuffDefineType 1 FashionBecomeFemale 481 女装の魂, 2 FashionBecomeMale 491 薔薇の心,
    /// 4 471 かくれんぼ) and its time, which only the item name gives (女装の魂（1日間）/（3日間）/（7日間）/（30日間）/（15日間）,
    /// かくれんぼポーション（10分）).
    /// </summary>
    static (uint Buff, long Seconds)? AgentiaBuff(uint item)
    {
        uint buff = item / 10 * 10 + 1;
        if (buff is not (471 or 481 or 491)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(GameData.ItemName((int)item), @"[（(](\d+)\s*(日間|日|時間|分)[）)]");
        if (!m.Success) return null;
        long n = long.Parse(m.Groups[1].Value);
        return (buff, m.Groups[2].Value switch { "分" => n * 60, "時間" => n * 3600, _ => n * 86400 });
    }

    /// <summary>A global buff runs on from its current end when used again.</summary>
    static long StartGlobalBuff(PlayerSave s, uint id, long seconds)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var from = s.Ext.GlobalBuffs.TryGetValue(id, out var end) && end > now ? end : now;
        return s.Ext.GlobalBuffs[id] = from + seconds;
    }

    /// <summary>The global buffs still running (PlayerLoginRsp.playerBuffs GLOBAL, PlayerBuffNotice).</summary>
    public static PlayerBuff GlobalBuffs(PlayerSave s)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var k in s.Ext.GlobalBuffs.Where(x => x.Value <= now).Select(x => x.Key).ToList()) s.Ext.GlobalBuffs.Remove(k);
        var p = new PlayerBuff { SystemType = PlayerBuff.Types.BuffSystemType.Global };
        foreach (var (id, end) in s.Ext.GlobalBuffs.OrderBy(x => x.Key)) p.BuffLst.Add(BuffPb(s, id, end));
        return p;
    }

    /// <summary>The food buffs still running (PlayerLoginRsp.playerBuffs LIFE, as the live server lists it before GLOBAL).</summary>
    public static PlayerBuff LifeBuffs(PlayerSave s)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var k in s.Ext.FoodBuffs.Where(x => x.Value <= now).Select(x => x.Key).ToList()) s.Ext.FoodBuffs.Remove(k);
        var p = new PlayerBuff { SystemType = PlayerBuff.Types.BuffSystemType.Life };
        foreach (var (id, end) in s.Ext.FoodBuffs) p.BuffLst.Add(BuffPb(s, id, end));
        return p;
    }

    // ------------------------------------------------------------ character achievements
    static CharAchSave CharAch(ExtraSave x, uint charId)
    {
        if (!x.CharAch.TryGetValue(charId, out var c)) x.CharAch[charId] = c = new CharAchSave();
        return c;
    }

    static long CharCount(PlayerSave s, CharAchSave c, uint achieveId)
    {
        long v = Math.Max(c.Counts.GetValueOrDefault(achieveId), s.AchieveCounts.GetValueOrDefault(achieveId));
        if (GameData.Achieves.TryGetValue((int)achieveId, out var a) && a.NewAchieveCondition == (int)EAchieveCondition.CharacterLv && a.Param.Count > 0)
            v = Math.Max(v, s.Characters.FirstOrDefault(x => x.Id == (uint)a.Param[0])?.Level ?? 0);
        return v;
    }

    static List<Pb.Achieve> CharAchieves(PlayerSave s, uint charId)
    {
        var c = CharAch(s.Ext, charId);
        var row = CharTables.Value.CharacterAchieve.Datas.FirstOrDefault(x => x.ID == charId);
        return row == null ? new() : row.AchieveInfo.Select(i => new Pb.Achieve { AchieveId = (uint)i.AchieveID, Count = (ulong)Math.Max(0, CharCount(s, c, (uint)i.AchieveID)) }).ToList();
    }

    public static List<IMessage> CharAchList(PlayerSave s, GetCharacterAchievementListReq q)
    {
        var c = CharAch(s.Ext, q.CharacterId);
        var rsp = new GetCharacterAchievementListRsp { Status = StatusCode.Ok, CharacterId = q.CharacterId, IsUnlockedPayment = c.Payment };
        rsp.CharacterAchievementLst.AddRange(CharAchieves(s, q.CharacterId));
        rsp.HasRewardedIds.AddRange(c.RewardedIndex.OrderBy(x => x));
        rsp.RewardedIdLst.AddRange(c.RewardedIds.OrderBy(x => x));
        return new() { rsp };
    }

    /// <summary>A reached achievement gives its badge (CharacterAchieve: ItemID × ItemCount), once.</summary>
    public static List<IMessage> CharBadgeAward(PlayerSave s, GetCharacterAchievementBadgeAwardReq q)
    {
        var c = CharAch(s.Ext, q.CharacterId);
        var info = CharTables.Value.CharacterAchieve.Datas.FirstOrDefault(x => x.ID == q.CharacterId)?.AchieveInfo.FirstOrDefault(i => i.AchieveID == q.AchievementId);
        if (info == null || !GameData.Achieves.TryGetValue((int)q.AchievementId, out var a)) return new() { new GetCharacterAchievementBadgeAwardRsp { Status = StatusCode.CfgNotFound } };
        if (c.RewardedIds.Contains(q.AchievementId) || CharCount(s, c, q.AchievementId) < Math.Max(1, a.CountParam))
            return new() { new GetCharacterAchievementBadgeAwardRsp { Status = StatusCode.BadReq } };
        c.RewardedIds.Add(q.AchievementId);
        var g = new Field.Grants();
        Field.Give(s, (uint)info.ItemID, Math.Max(1, info.ItemCount), g);
        var rsp = new GetCharacterAchievementBadgeAwardRsp { Status = StatusCode.Ok };
        rsp.UpdateItems.AddRange(g.Shown);
        rsp.Achieves.AddRange(CharAchieves(s, q.CharacterId));
        rsp.RewardedAchievementIdLst.AddRange(c.RewardedIds.OrderBy(x => x));
        return Field.WithPack(rsp, g, s);
    }

    /// <summary>
    /// Rewards by badge count (CharacterAchieveReward: Num = index, UnlockItemID × UnlockItemCount badges needed,
    /// the badges are kept). NewRewardPriceType 1 = the paid row, only when it is unlocked.
    /// </summary>
    public static List<IMessage> CharAward(PlayerSave s, GetCharacterAchievementAwardReq q)
    {
        var c = CharAch(s.Ext, q.CharacterId);
        var row = CharTables.Value.CharacterAchieveReward.Datas.FirstOrDefault(x => x.ID == q.CharacterId)?.AchieveRewardInfo.FirstOrDefault(i => i.Num == q.RewardIndex);
        if (row == null) return new() { new GetCharacterAchievementAwardRsp { Status = StatusCode.CfgNotFound, CharacterId = q.CharacterId } };
        if (c.RewardedIndex.Contains(q.RewardIndex) || (row.NewRewardPriceType == 1 && !c.Payment)
            || s.Items.GetValueOrDefault((uint)row.UnlockItemID) < row.UnlockItemCount)
            return new() { new GetCharacterAchievementAwardRsp { Status = StatusCode.BadReq, CharacterId = q.CharacterId } };
        c.RewardedIndex.Add(q.RewardIndex);
        var g = new Field.Grants();
        Field.Give(s, (uint)row.RewardItemID, Math.Max(1, row.RewardItemCount), g);
        var rsp = new GetCharacterAchievementAwardRsp { Status = StatusCode.Ok, CharacterId = q.CharacterId };
        rsp.Items.AddRange(g.Shown);
        rsp.RewardedIndexLst.AddRange(c.RewardedIndex.OrderBy(x => x));
        return Field.WithPack(rsp, g, s);
    }

    /// <summary>
    /// The paid rewards of a character's achievements (CharacterAchieveReward rows with NewRewardPriceType 1, 8 per
    /// character). Unlocked once per character for the price of its shop (EShopType_CharacterBP 7, shop 1000000 + the
    /// character: grid 1, 有償晶石 108 ×500, BuyMaxCount 1, all 36 characters). Before 2.32 the request was not handled
    /// (generic OK) and the paid rewards could never be taken.
    /// </summary>
    public const uint CharBpShopBase = 1000000;

    public static List<IMessage> CharPaymentUnlock(PlayerSave s, GetCharacterAchievementUnlockPaymentReq q)
    {
        GetCharacterAchievementUnlockPaymentRsp R(StatusCode st) => new() { Status = st, CharacterId = q.CharacterId, IsUnlock = CharAch(s.Ext, q.CharacterId).Payment };
        if (!s.Characters.Any(c => c.Id == q.CharacterId)) return new() { R(StatusCode.BadReq) };
        if (CharAch(s.Ext, q.CharacterId).Payment) return new() { R(StatusCode.Ok) };
        var o = Commerce.ShopBuy(s, new ShopBuyReq { ShopId = CharBpShopBase + q.CharacterId, GridId = 1, BuyTimes = 1 });
        if (o[0] is not ShopBuyRsp { Status: StatusCode.Ok } b) return new() { R(o[0] is ShopBuyRsp f ? f.Status : StatusCode.Fail) };
        var rsp = R(StatusCode.Ok); // ShopBuy marked the character (OnCharBpBought)
        var pack = o.OfType<PackNotice>().FirstOrDefault();
        if (pack != null) rsp.UpdateItem.AddRange(pack.Items);
        var res = new List<IMessage> { rsp };
        if (pack != null) res.Add(pack);
        return res;
    }

    /// <summary>
    /// A character's paid-reward shop was bought (through the unlock request or ShopBuyReq). The MASTER button of the
    /// achievement page sends ShopBuyReq (UICharacterSystem.OnActiveReward → ShopSystem.Pay → ReqShopBuyMsg); the client
    /// opens the paid row only on GetCharacterAchievementUnlockPaymentRsp (PlayerSystem.OnCharacterAchievementPayToUnlock
    /// sets the model's flag and shows 「Tips_Character_Pay_Success」), so that answer goes out after the purchase.
    /// ≤ 0.5.2 sent none and the paid row stayed locked (不具合 2026-12-15).
    /// </summary>
    internal static bool CharBpOpen(PlayerSave s, uint shopId) => s.Ext.CharAch.TryGetValue(shopId - CharBpShopBase, out var c) && c.Payment;

    /// <summary>Login: a MASTER bought with ≤ 0.5.2 (the shop counted it, the row stayed locked) is opened. Returns how many.</summary>
    public static int CatchUpCharBp(PlayerSave s)
    {
        int n = 0;
        foreach (var (key, c) in s.ShopBuys.Where(x => x.Value.Times > 0).ToList())
        {
            var parts = key.Split(':');
            if (parts.Length != 2 || !uint.TryParse(parts[0], out var shopId) || !GameData.ShopInfos.TryGetValue((int)shopId, out var shop)
                || shop.NewShopType != (int)EShopType.CharacterBp || CharBpOpen(s, shopId)) continue;
            OnCharBpBought(s, shopId);
            n++;
        }
        return n;
    }

    internal static GetCharacterAchievementUnlockPaymentRsp OnCharBpBought(PlayerSave s, uint shopId)
    {
        var ch = shopId - CharBpShopBase;
        CharAch(s.Ext, ch).Payment = true;
        Log.Info($"{GameData.ItemName((int)ch)} のキャラ実績の有償報酬を解放");
        return new GetCharacterAchievementUnlockPaymentRsp { Status = StatusCode.Ok, CharacterId = ch, IsUnlock = true };
    }

    /// <summary>
    /// The character data of the login (and of every character update) carries the achievement state:
    /// CharacterModel.InitModel takes isUnlockPayment from it (the achievement list's isUnlockedPayment is not read),
    /// with the badges and rewards taken. ≤ 0.5.2 left them as recorded (false for a new account), so a MASTER bought
    /// earlier showed locked again after the next login (不具合 2026-12-15).
    /// </summary>
    internal static void FillCharAch(PlayerSave s, Character ch)
    {
        if (!s.Ext.CharAch.TryGetValue(ch.CharacterId, out var c)) return;
        ch.IsUnlockPayment = ch.IsUnlockPayment || c.Payment;
        foreach (var id in c.RewardedIds.OrderBy(x => x)) if (!ch.RewardedAchievementIdLst.Contains(id)) ch.RewardedAchievementIdLst.Add(id);
        foreach (var i in c.RewardedIndex.OrderBy(x => x)) if (!ch.RewardIndexLst.Contains(i)) ch.RewardIndexLst.Add(i);
    }

    // ------------------------------------------------------------ 図鑑 posters
    public const uint PosterRewardItem = 102, PosterRewardNum = 10; // recording: 10 × 102 per illustration

    static Dictionary<uint, uint> IllustrationOf() =>
        PosterTables.Value.Poster.Datas.Where(x => x.IllustrationID != 0).GroupBy(x => (uint)x.ItemID).ToDictionary(g => g.Key, g => (uint)g.First().IllustrationID);

    /// <summary>Illustrations of owned posters: Reward once the reward was taken, NotReward before.</summary>
    public static List<IMessage> PosterIllustrations(PlayerSave s)
    {
        var rsp = new PosterIllustrationListRsp { Status = StatusCode.Ok };
        var ill = IllustrationOf();
        bool legacy = !s.Ext.PosterSeeded; // saves from before 2.19 (no record of rewards): shown as taken, as before
        foreach (var id in s.Posters.Select(p => p.PosterId).Distinct().Where(ill.ContainsKey).Select(p => ill[p]).Distinct().OrderBy(x => x))
            rsp.PosterIllustrations.Add(new PosterIllustration { PosterIllustrationId = id, Status = legacy || s.Ext.PosterRewarded.Contains(id) ? RewardStatus.Reward : RewardStatus.NotReward });
        return new() { rsp };
    }

    public static List<IMessage> PosterReward(PlayerSave s, PosterIllustrationRewardReq q)
    {
        var owned = IllustrationOf().Where(x => s.Posters.Any(p => p.PosterId == x.Key)).Select(x => x.Value).ToHashSet();
        if (!owned.Contains(q.PosterIllustrationId) || s.Ext.PosterRewarded.Contains(q.PosterIllustrationId))
            return new() { new PosterIllustrationRewardRsp { Status = StatusCode.BadReq } };
        s.Ext.PosterRewarded.Add(q.PosterIllustrationId);
        var g = new Field.Grants();
        Field.Give(s, PosterRewardItem, PosterRewardNum, g);
        var rsp = new PosterIllustrationRewardRsp { Status = StatusCode.Ok, PosterIllustration = new PosterIllustration { PosterIllustrationId = q.PosterIllustrationId, Status = RewardStatus.Reward } };
        rsp.Items.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s, Account.Progress(s, EAchieveCondition.PosterCollectRewardsNum, 0));
    }

    // ------------------------------------------------------------ world level
    /// <summary>World level n (Level.WorldLevel row with Level n) needs its achievements: player level (36) and a dungeon cleared (6).</summary>
    static long WorldAchieveCount(PlayerSave s, uint achieveId)
    {
        if (!GameData.Achieves.TryGetValue((int)achieveId, out var a)) return 0;
        return (EAchieveCondition)a.NewAchieveCondition switch
        {
            EAchieveCondition.PlayerLv => s.Level,
            EAchieveCondition.DungeonPass => a.Param.Count > 0 && s.Field.Dungeons.TryGetValue((uint)a.Param[0], out var d) && d.Finish > 0 ? 1 : s.AchieveCounts.GetValueOrDefault(achieveId),
            _ => s.AchieveCounts.GetValueOrDefault(achieveId),
        };
    }

    /// <summary>
    /// 究極チャレンジ quests (900101..900105): per world level row, the player level of its PlayerLv condition, the dungeon
    /// of its DungeonPass condition, and the quest whose condition is that DungeonPass (19001011: 950001 …). The quest's
    /// QuestResource is the entrance flag (9001011: 15401 in scene 1, IconID 7), so the entrance is on the map while the
    /// quest runs (World.ActiveQuestFlags) and leaves when it is done.
    /// </summary>
    static readonly Lazy<List<(uint Quest, uint Level, uint Dungeon)>> ChallengeQuestRows = new(() =>
    {
        var o = new List<(uint, uint, uint)>();
        foreach (var w in WorldLevelRows.Value)
        {
            var conds = w.WorldLevelInfo.Select(i => GameData.Achieves.GetValueOrDefault(i.AchieveID)).Where(a => a != null).Select(a => a!).ToList();
            var lv = conds.Where(a => a.NewAchieveCondition == (int)EAchieveCondition.PlayerLv).Select(a => (uint)Math.Max(1, a.CountParam)).DefaultIfEmpty(1u).Max();
            foreach (var d in conds.Where(a => a.NewAchieveCondition == (int)EAchieveCondition.DungeonPass && a.Param.Count > 0).Select(a => (uint)a.Param[0]))
            {
                var quest = GameData.Quests.Values.Where(q => q.ID is >= 900000 and < 901000).FirstOrDefault(q =>
                    (GameData.QuestConditions.GetValueOrDefault(q.ConditionSetGroupID) ?? new()).Any(c =>
                        GameData.Achieves.TryGetValue(c, out var a) && a.NewAchieveCondition == (int)EAchieveCondition.DungeonPass && a.Param.Contains((int)d)));
                if (quest != null) o.Add(((uint)quest.ID, lv, d));
            }
        }
        return o;
    });

    public static bool IsChallengeQuest(uint questId) => ChallengeQuestRows.Value.Any(x => x.Quest == questId);

    /// <summary>
    /// 究極チャレンジ: the live server hands out the quest of each world level once the player level is reached (recording
    /// 2026-12-03, Lv50: 900101..900103 Finish, 900104 / 900105 InProgress) and the entrance flag comes and goes with
    /// the quest (Lv50 with 950001 cleared: 15401 not in 桜庭・昼's flags). A dungeon already cleared finishes its quest
    /// at once. ≤ 0.5.2 never listed the entrance; the first fix (不具合 2026-12-14) showed it without the quest and
    /// kept it after the clear (仕様 2026-12-15: as the live server). Called at login and on every level change.
    /// </summary>
    /// <summary>
    /// ワールドレベル解放 (100000032, EUnlockFunctionType WorldLevel: the world level screen). Its reward pool 670 is used by
    /// no quest or table, so the server hands it out itself (the live Lv50 accounts have it; when was not recorded). Given
    /// at the player level of the first world level row (Lv25, with 究極チャレンジ I), 仕様 2026-12-17.
    /// ≤ 0.5.2.1 never gave it: the screen stayed shut, so no world level could be unlocked or chosen.
    /// </summary>
    public const uint WorldLevelFunction = 100000032;

    static uint WorldLevelOpenLevel => ChallengeQuestRows.Value.Select(x => x.Level).DefaultIfEmpty(25u).Min();

    public static void GrantChallengeQuests(PlayerSave s)
    {
        if (s.Level >= WorldLevelOpenLevel && !s.UnlockFunctions.Contains(WorldLevelFunction))
        {
            var got = new List<ItemDetail>();
            Account.Grant(s, WorldLevelFunction, 1, got); // the function and its bag item (PlayerUnlockFunctionNotice on the next answer)
            s.PendingPack.AddRange(got);
        }
        foreach (var (id, lv, dungeon) in ChallengeQuestRows.Value)
        {
            if (s.Level < lv || s.Quests.Any(q => q.Id == id)) continue;
            var q = Account.AddQuest(s, id);
            if (q == null) continue;
            Log.Info($"究極チャレンジのクエスト {id} を開始（ダンジョン {dungeon}）");
            if (q.Status == (int)QuestStatus.InProgress && s.Field.Dungeons.TryGetValue(dungeon, out var d) && d.Finish > 0)
            {
                foreach (var c in q.Conds) c.Progress = 1;
                Account.Complete(s, q, null);
            }
        }
    }

    /// <summary>
    /// フィールドLv: the messages carry Level.WorldLevel.Level 0..5, not the row ID (live 2026-12-03: the dungeons of
    /// 1, 2, 3 cleared -> unlockWorldLevels 1, 2, 3 and world_level 3; the client asks ChangeWorldLevelReq 0 for Lv0).
    /// 0 is always open and not listed. ≤ 0.5.2.2 beta read them as row IDs: a new save started at 1 (enemies up to
    /// 49), Lv0 could not be chosen and each unlock checked the conditions of the level below (不具合 2026-12-18).
    /// </summary>
    static List<uint> UnlockedWorldLevels(PlayerSave s)
    {
        var l = s.Ext.WorldLevels.Where(x => x != 0).ToList();
        if (s.WorldLevel != 0 && !l.Contains(s.WorldLevel)) l.Add(s.WorldLevel);
        return l.Distinct().OrderBy(x => x).ToList();
    }

    /// <summary>Saves of ≤ 0.5.2.2 beta sat at 1 without having opened it: back to 0 (see UnlockedWorldLevels).</summary>
    public static void FixWorldLevel(PlayerSave s)
    {
        if (s.WorldLevel == 1 && !s.Ext.WorldLevels.Contains(1)) { s.WorldLevel = 0; Log.Info("フィールドLvを 0 に戻しました（未解放の 1 だったため）"); }
    }

    /// <summary>The conditions of every フィールドLv; the count stops at the goal (recording 2026-12-03, Lv50: 25, 1, 30, 1, 35 …).</summary>
    static List<Pb.Achieve> WorldAchieves(PlayerSave s) => WorldLevelRows.Value.SelectMany(w => w.WorldLevelInfo).Select(i => new Pb.Achieve
    {
        AchieveId = (uint)i.AchieveID,
        Count = (ulong)Math.Clamp(WorldAchieveCount(s, (uint)i.AchieveID), 0, Math.Max(1, GameData.Achieves.GetValueOrDefault(i.AchieveID)?.CountParam ?? 1)),
    }).ToList();

    /// <summary>Those that changed since the client asked (WorldLevelAchieveListReq, once after logging in).</summary>
    public static List<Pb.Achieve> WorldAchieveChanges(PlayerSave s)
    {
        if (s.SentWorldAchieves is not { } sent) return new();
        var l = WorldAchieves(s).Where(a => sent.GetValueOrDefault(a.AchieveId) != a.Count).ToList();
        foreach (var a in l) sent[a.AchieveId] = a.Count;
        return l;
    }

    public static List<IMessage> WorldLevelList(PlayerSave s)
    {
        var rsp = new WorldLevelAchieveListRsp { Status = StatusCode.Ok };
        rsp.Achieves.AddRange(WorldAchieves(s));
        s.SentWorldAchieves = rsp.Achieves.GroupBy(a => a.AchieveId).ToDictionary(g => g.Key, g => g.First().Count);
        rsp.UnlockWorldLevels.AddRange(UnlockedWorldLevels(s));
        return new() { rsp };
    }

    public static List<IMessage> UnlockWorldLevel(PlayerSave s, UnlockWorldLevelReq q)
    {
        var row = WorldLevelRows.Value.FirstOrDefault(w => w.Level == q.WorldLevel && w.Level != 0);
        if (row == null) return new() { new UnlockWorldLevelRsp { Status = StatusCode.CfgNotFound, WorldLevel = q.WorldLevel } };
        bool ok = row.WorldLevelInfo.All(i => GameData.Achieves.TryGetValue(i.AchieveID, out var a) && WorldAchieveCount(s, (uint)i.AchieveID) >= Math.Max(1, a.CountParam));
        if (!ok) return new() { new UnlockWorldLevelRsp { Status = StatusCode.BadReq, WorldLevel = q.WorldLevel } };
        if (!s.Ext.WorldLevels.Contains(q.WorldLevel)) s.Ext.WorldLevels.Add(q.WorldLevel);
        Log.Info($"世界レベル {q.WorldLevel} を解放");
        return new() { new UnlockWorldLevelRsp { Status = StatusCode.Ok, WorldLevel = q.WorldLevel } };
    }

    public static List<IMessage> ChangeWorldLevel(PlayerSave s, ChangeWorldLevelReq q)
    {
        if (q.WorldLevel != 0 && !UnlockedWorldLevels(s).Contains(q.WorldLevel)) return new() { new ChangeWorldLevelRsp { Status = StatusCode.BadReq, WorldLevel = s.WorldLevel } };
        s.WorldLevel = q.WorldLevel;
        Log.Info($"世界レベルを {q.WorldLevel} に変更");
        return new() { new ChangeWorldLevelRsp { Status = StatusCode.Ok, WorldLevel = q.WorldLevel } };
    }

    // ------------------------------------------------------------ events
    static List<ItemDetail> GiveAll(PlayerSave s, IEnumerable<(uint Item, long Num)> items, Field.Grants g)
    {
        foreach (var (i, n) in items) Field.Give(s, i, n, g);
        return g.Shown;
    }

    /// <summary>Log-in bonus: day d once, when d ≤ log-in days. rewardId is the bit set of days taken (recording: 254 = days 1-7).</summary>
    public static List<IMessage> SignIn(Store store, ActivitySignInReq q)
    {
        var s = store.Save; var x = Ensure(store);
        var cfg = SignConfig(q.ActivityId);
        if (cfg == null || !x.Sign.TryGetValue(q.ActivityId, out var sg)) return new() { new ActivitySignInRsp { Status = StatusCode.CfgNotFound, Day = q.Day } };
        var bit = 1u << (int)q.Day;
        var day = cfg.ActivitySignItem.FirstOrDefault(i => i.Days == q.Day);
        if (day == null || q.Day > sg.LoginDay || (sg.Mask & bit) != 0) return new() { new ActivitySignInRsp { Status = StatusCode.BadReq, Day = q.Day, RewardId = sg.Mask } };
        sg.Mask |= bit;
        var g = new Field.Grants();
        var rsp = new ActivitySignInRsp { Status = StatusCode.Ok, Day = q.Day, RewardId = sg.Mask };
        rsp.Rewards.AddRange(GiveAll(s, day.ActivitySignRewardItem.Select(i => ((uint)i.ItemID, (long)i.ItemNum)), g));
        Log.Info($"ログインボーナス {q.ActivityId} {q.Day} 日目を受取");
        return Field.WithPack(rsp, g, s);
    }

    /// <summary>Daily / pool rewards of a regular event (ActivityRegular → pool row with the achieve id).</summary>
    public static List<IMessage> RegularReward(Store store, ActivityRegularRewardReq q)
    {
        var s = store.Save; var x = Ensure(store);
        var act = ActivityRow(q.ActivityId);
        var cfg = Regulars.Value.ActivityRegular.Datas.FirstOrDefault(r => r.ID == (act?.ActivityID is > 0 ? act.ActivityID : (int)q.ActivityId));
        if (cfg == null) return new() { new ActivityRegularRewardRsp { Status = StatusCode.CfgNotFound, Param = q.Param, PoolType = q.PoolType } };
        int pool = q.PoolType switch { 1 => cfg.DailyPoolID, 2 => cfg.RandomPoolID, 3 => cfg.PoolID, 4 => cfg.DailyRefreshPoolID, _ => cfg.DailyPoolID };
        var item = Regulars.Value.ActivityRegularPool.Datas.FirstOrDefault(p => p.ID == pool)?.ActivityRegularPoolItem.FirstOrDefault(i => i.AchieveID == q.Param);
        if (!x.Regular.TryGetValue(q.ActivityId, out var st)) x.Regular[q.ActivityId] = st = new RegularSave { Day = Today };
        var taken = q.PoolType is 1 or 4 ? st.Daily : st.Pool;
        if (item == null || taken.Contains(q.Param)) return new() { new ActivityRegularRewardRsp { Status = StatusCode.BadReq, Param = q.Param, PoolType = q.PoolType } };
        taken.Add(q.Param);
        var g = new Field.Grants();
        var rsp = new ActivityRegularRewardRsp { Status = StatusCode.Ok, Param = q.Param, PoolType = q.PoolType };
        rsp.Rewards.AddRange(GiveAll(s, item.ActivityRegularPoolRewardItem.Select(i => ((uint)i.ItemID, (long)i.ItemNum)), g));
        return Field.WithPack(rsp, g, s);
    }

    static bool AchieveDone(PlayerSave s, uint achieveId)
    {
        if (!GameData.Achieves.TryGetValue((int)achieveId, out var a)) return false;
        if (s.AchieveCounts.GetValueOrDefault(achieveId) >= Math.Max(1, a.CountParam)) return true;
        return s.Quests.Any(qs => qs.Conds.Any(c => c.Id == achieveId && c.Status == (int)QuestStatus.Finish))
            || s.Quests.Any(qs => qs.Conds.Any(c => c.Id == achieveId) && qs.Status != (int)QuestStatus.InProgress);
    }

    /// <summary>
    /// Event missions (ActivityQuest). param = the day: every finished, untaken mission of that day is paid
    /// (recording: day 2 paid 80100202 only). isProgress: param = progress reward index, needs the event points.
    /// rewardId is the bit set of progress rewards taken.
    /// </summary>
    public static List<IMessage> QuestReward(Store store, ActivityQuestRewardReq q)
    {
        var s = store.Save; var x = Ensure(store);
        var act = ActivityRow(q.ActivityId);
        var cfg = Quests.Value.ActivityQuest.Datas.FirstOrDefault(r => r.ID == (act?.ActivityID is > 0 ? act.ActivityID : (int)q.ActivityId));
        if (cfg == null) return new() { new ActivityQuestRewardRsp { Status = StatusCode.CfgNotFound, Param = q.Param, IsProgress = q.IsProgress } };
        if (!x.Quest.TryGetValue(q.ActivityId, out var st)) x.Quest[q.ActivityId] = st = new ActQuestSave { OpenDay = 1 };
        var g = new Field.Grants();
        if (q.IsProgress)
        {
            var row = Quests.Value.ActivityQuestReward.Datas.FirstOrDefault(r => r.ID == cfg.ActivityQuestRewardID)?.ActivityQuestRewardItem.FirstOrDefault(i => i.Index == q.Param);
            var bit = 1u << (int)q.Param;
            if (row == null || (st.Progress & bit) != 0 || s.Items.GetValueOrDefault((uint)row.ConditionItemID) < row.ConditionItemNum)
                return new() { new ActivityQuestRewardRsp { Status = StatusCode.BadReq, Param = q.Param, IsProgress = true, RewardId = st.Progress } };
            st.Progress |= bit;
            Field.Give(s, (uint)row.RewardItemID, row.RewardItemNum, g);
        }
        else
        {
            var due = cfg.ActivityQuestAchieveItems.Where(a => a.Days == q.Param && !st.Rewarded.Contains((uint)a.AchieveID) && AchieveDone(s, (uint)a.AchieveID)).ToList();
            if (due.Count == 0) return new() { new ActivityQuestRewardRsp { Status = StatusCode.BadReq, Param = q.Param, RewardId = st.Progress } };
            foreach (var a in due)
            {
                st.Rewarded.Add((uint)a.AchieveID);
                foreach (var i in a.ActivityQuestItem) Field.Give(s, (uint)i.ItemID, i.ItemNum, g);
            }
        }
        var rsp = new ActivityQuestRewardRsp { Status = StatusCode.Ok, Param = q.Param, IsProgress = q.IsProgress, RewardId = st.Progress };
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }

    /// <summary>The event notices after log-in, built from the save (Profile.LoginNotices).</summary>
    public static IMessage? ActivityNotice(Store store, string name)
    {
        var x = Ensure(store);
        switch (name)
        {
            case nameof(ActivityTurntableDataNotice):
                try { return Core.Activities.TurnNotice(store.Save); } // ガチャマシン (2.31)
                catch (Exception e) { Log.Warn($"ガチャマシンの通知を省略: {e.Message}"); return null; }
            case nameof(BlessTreeNotice):
                return Bless.Notice(store.Save);
            case nameof(ActivitySignInDataNotice):
            {
                var n = new ActivitySignInDataNotice { Status = StatusCode.Ok };
                foreach (var (id, sg) in x.Sign) n.Info.Add(new PlayerActivitySignIn { ActivityId = id, OpenTime = sg.Open, CloseTime = sg.Close, LoginDay = sg.LoginDay, RewardId = sg.Mask, InitTime = sg.Init });
                return n;
            }
            case nameof(ActivityQuestDataNotice):
            {
                var n = new ActivityQuestDataNotice { Status = StatusCode.Ok };
                foreach (var (id, q) in x.Quest)
                {
                    var i = new PlayerActivityQuest { ActivityId = id, OpenTime = q.Open, CloseTime = q.Close, ProgressReward = q.Progress, OpenDay = q.OpenDay };
                    i.RewardAchieve.AddRange(q.Rewarded);
                    n.Info.Add(i);
                }
                return n;
            }
            case nameof(ActivityRegularDataNotice):
            {
                var n = new ActivityRegularDataNotice { Status = StatusCode.Ok };
                foreach (var (id, g) in x.Regular)
                {
                    var i = new PlayerActivityRegular { ActivityId = id, OpenTime = g.Open, CloseTime = g.Close };
                    var act = ActivityRow(id);
                    var cfg = Regulars.Value.ActivityRegular.Datas.FirstOrDefault(r => r.ID == (act?.ActivityID is > 0 ? act.ActivityID : (int)id));
                    var daily = Regulars.Value.ActivityRegularPool.Datas.FirstOrDefault(p => p.ID == cfg?.DailyPoolID)?.ActivityRegularPoolItem.Select(p => (uint)p.AchieveID) ?? g.Daily;
                    foreach (var a in daily.Union(g.Daily)) i.DailyAchieve.Add(new ActivityRegularAchieve { AchieveId = a, IsReward = g.Daily.Contains(a) });
                    foreach (var a in g.Pool) i.PoolAchieve.Add(new ActivityRegularAchieve { AchieveId = a, IsReward = true });
                    n.Info.Add(i);
                }
                return n;
            }
        }
        return null;
    }

    /// <summary>
    /// 祈願石 (125) from 祈りの欠片 (124), as the live server does it (recording 2026-12-03): as soon as the shards reach the
    /// cost of the next step (DailyTask: step = conversions done today) the server converts them by itself, with
    /// DailyTaskUpdateNotice {todayConverted + 1, exchangeTimesLeft + 1} and a PackNotice of the shards left (60 -> 0,
    /// 85 -> 25). exchangeTimesLeft is the number of stones waiting, not of exchanges left; the moon button
    /// (DailyTaskExchangeReq) hands them out, and they stay over 05:00. The client draws the shard gauge (shards / cost)
    /// only while none is waiting (UIMainSystem.UpdateRandomQuest). ≤ 0.5.2.2 beta3 converted at the button and sent the
    /// exchanges left: the button kept glowing and answered 不足, and the gauge did not move (不具合 2026-12-19).
    /// </summary>
    internal static (uint Done, uint Left) DailyExchangeState(PlayerSave s) =>
        (s.Ext.DailyDay == Today ? s.Ext.DailyConverted : 0, s.Ext.DailyPending);

    /// <summary>Convert what the shards pay for; true when something was converted.</summary>
    public static bool ConvertShards(PlayerSave s)
    {
        if (!s.TutorialDone) return false;
        var x = s.Ext;
        if (x.DailyDay != Today) { x.DailyDay = Today; x.DailyConverted = 0; }
        uint n = 0;
        while (x.DailyConverted < DailySteps.Value.Count)
        {
            var step = DailySteps.Value[(int)x.DailyConverted];
            if (!Account.Consume(s, (uint)step.CostItemID, step.CostItemNum, new List<ItemDetail>())) break;
            x.DailyConverted++; x.DailyPending++; n++;
        }
        if (n > 0) Log.Info($"祈りの欠片を祈願石 {n} 個に変換（受け取り待ち {x.DailyPending}）");
        return n > 0;
    }

    /// <summary>The moon button: receive the stones waiting (one, or all with exchangeAll).</summary>
    public static List<IMessage> DailyExchange(PlayerSave s, DailyTaskExchangeReq q)
    {
        ConvertShards(s);
        var x = s.Ext;
        var (done, _) = DailyExchangeState(s);
        if (x.DailyPending == 0) return new() { new DailyTaskExchangeRsp { Status = StatusCode.ItemNotEnough, TodayConverted = done } };
        var n = q.ExchangeAll ? x.DailyPending : 1;
        x.DailyPending -= n;
        var g = new Field.Grants();
        Field.Give(s, 125, n, g);
        var rsp = new DailyTaskExchangeRsp { Status = StatusCode.Ok, TodayConverted = done, ExchangeTimesLeft = x.DailyPending };
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ dispatch (探索派遣)
    static PlayerExploreInfo ExplorePb(ExploreSave e)
    {
        var i = new PlayerExploreInfo { ExploreId = e.Id, Times = e.Times, StartTime = e.Start, IsQuickFinish = e.Quick, CollectReward = e.CollectReward };
        i.CollectItemId.AddRange(e.Items);
        return i;
    }

    public static List<IMessage> ExploreInit(Store store)
    {
        var rsp = new ExploreInitRsp { Status = StatusCode.Ok };
        foreach (var e in Ensure(store).Explores.Values.OrderBy(e => e.Id)) rsp.Explore.Add(ExplorePb(e));
        return new() { rsp };
    }

    /// <summary>Start a dispatch: the area's level / item conditions; it lists the area's reward items.</summary>
    public static List<IMessage> ExploreStart(Store store, ExploreReq q)
    {
        var s = store.Save; var x = Ensure(store);
        if (q.IsActivity || !ExploreAreas.Value.TryGetValue((int)q.ExploreId, out var area)) return new() { new ExploreRsp { Status = StatusCode.CfgNotFound, IsActivity = q.IsActivity } };
        if (x.Explores.TryGetValue(q.ExploreId, out var cur) && cur.Start > 0) return new() { new ExploreRsp { Status = StatusCode.ExploreNumLimit } };
        if (area.NeedPlayerLevel > 0 && s.Level < area.NeedPlayerLevel) return new() { new ExploreRsp { Status = StatusCode.PlayerLevelLimit } };
        var used = new List<ItemDetail>();
        if (area.NeedItem != 0 && !Account.Consume(s, (uint)area.NeedItem, area.NeedItemCount, used)) return new() { new ExploreRsp { Status = StatusCode.ItemNotEnough } };
        var e = x.Explores[q.ExploreId] = new ExploreSave
        {
            Id = q.ExploreId, Start = Commerce.NowMs(s), Times = (cur?.Times ?? 0) + 1, CollectReward = true,
            Items = area.ExploreAreaItem.Select(i => (uint)i.RewarItemID).Where(i => i != 0).ToList(),
        };
        var g = new Field.Grants(); g.Pack.AddRange(used);
        Log.Info($"探索派遣 {q.ExploreId} を開始（{area.NeedTime / 60} 分）");
        return Field.WithPack(new ExploreRsp { Status = StatusCode.Ok, Explore = ExplorePb(e) }, g, s, Account.Progress(s, EAchieveCondition.ExploreNum, 0));
    }

    public static List<IMessage> ExploreCancel(Store store, ExploreCancelReq q)
    {
        var x = Ensure(store);
        if (!x.Explores.TryGetValue(q.ExploreId, out var e) || e.Start == 0) return new() { new ExploreCancelRsp { Status = StatusCode.BadReq, ExploreId = q.ExploreId } };
        e.Start = 0; e.Quick = false;
        return new() { new ExploreCancelRsp { Status = StatusCode.Ok, ExploreId = q.ExploreId, Explore = ExplorePb(e) } };
    }

    public static List<IMessage> ExploreQuick(Store store, ExploreQuickFinishReq q)
    {
        var s = store.Save; var x = Ensure(store);
        if (!x.Explores.TryGetValue(q.ExploreId, out var e) || e.Start == 0 || !ExploreAreas.Value.TryGetValue((int)q.ExploreId, out var area))
            return new() { new ExploreQuickFinishRsp { Status = StatusCode.BadReq } };
        var used = new List<ItemDetail>();
        if (!Finished(s, e, area) && area.QuickNeedItem != 0 && !Account.Consume(s, (uint)area.QuickNeedItem, area.QuickNeedItemCount, used))
            return new() { new ExploreQuickFinishRsp { Status = StatusCode.ItemNotEnough } };
        e.Quick = true;
        var g = new Field.Grants(); g.Pack.AddRange(used);
        return Field.WithPack(new ExploreQuickFinishRsp { Status = StatusCode.Ok, Explore = ExplorePb(e) }, g, s);
    }

    static bool Finished(PlayerSave s, ExploreSave e, M.ExploreAreaConfigure area) => e.Quick || Commerce.NowMs(s) >= e.Start + area.NeedTime * 1000L;

    /// <summary>
    /// Rewards of a finished dispatch. The tables list only which items; the amounts are not recorded yet, so
    /// each listed item gives one per 10 minutes of the area's time (an estimate, 仕様書 §31).
    /// </summary>
    public static List<IMessage> ExploreReward(Store store, uint exploreId, bool collect)
    {
        var s = store.Save; var x = Ensure(store);
        IMessage Fail(StatusCode c) => collect ? new ExploreCollectRewardRsp { Status = c, ExploreId = exploreId } : new ExploreRewardRsp { Status = c, ExploreId = exploreId };
        if (!x.Explores.TryGetValue(exploreId, out var e) || e.Start == 0 || !ExploreAreas.Value.TryGetValue((int)exploreId, out var area)) return new() { Fail(StatusCode.BadReq) };
        if (!Finished(s, e, area)) return new() { Fail(StatusCode.BadReq) };
        var g = new Field.Grants();
        var each = Math.Max(1, area.NeedTime / 600);
        foreach (var i in e.Items) Field.Give(s, i, each, g);
        e.Start = 0; e.Quick = false;
        IMessage rsp;
        if (collect) { var r = new ExploreCollectRewardRsp { Status = StatusCode.Ok, ExploreId = exploreId, Explore = ExplorePb(e) }; r.RewardItem.AddRange(g.Shown); rsp = r; }
        else { var r = new ExploreRewardRsp { Status = StatusCode.Ok, ExploreId = exploreId, Explore = ExplorePb(e) }; r.RewardItem.AddRange(g.Shown); rsp = r; }
        Log.Info($"探索派遣 {exploreId} の報酬を受取");
        return Field.WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ mail
    static MailBriefData MailPb(MailSave m)
    {
        var d = Account.FromB64<MailBriefData>(m.Raw) ?? new MailBriefData();
        d.MailState = (MailState)m.State;
        return d;
    }

    static bool HasAttachment(MailBriefData d) => d.Reward.Count > 0 || d.Items.Count > 0;

    /// <summary>A mail of the Mail table (title, sender and text come from modelId) with attachments; unread. Kept 30 days like the recorded ones.</summary>
    public static MailBriefData SendMail(PlayerSave s, uint model, IEnumerable<BaseItem> items)
    {
        var d = new MailBriefData
        {
            MailId = s.Ext.NextMailId++, ModelId = model, ContentType = MailContentType.TextId, OverdueDay = 30,
            SendTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Commerce.OffsetSeconds(s),
        };
        d.Items.AddRange(items);
        s.Ext.Mails.Add(new MailSave { Raw = Account.ToB64(d), State = (int)MailState.Unread });
        return d;
    }

    public static List<IMessage> GetMails(Store store)
    {
        var rsp = new GetMailsRsp { Status = StatusCode.Ok };
        foreach (var m in Ensure(store).Mails) rsp.Mails.Add(MailPb(m));
        return new() { rsp };
    }

    /// <summary>Read / take attachments / delete read mail. Attachments are given once (state CLAIMED).</summary>
    public static List<IMessage> OperateMails(Store store, OperateMailsReq q)
    {
        var s = store.Save; var x = Ensure(store);
        var rsp = new OperateMailsRsp { Status = StatusCode.Ok, OperateType = q.OperateType };
        var g = new Field.Grants();
        var targets = x.Mails.Where(m => q.MailId == 0 || MailPb(m).MailId == q.MailId).ToList();
        if (q.MailId != 0 && targets.Count == 0) return new() { new OperateMailsRsp { Status = StatusCode.BadReq, OperateType = q.OperateType } };
        foreach (var m in targets)
        {
            var d = MailPb(m);
            switch (q.OperateType)
            {
                case MailOperateType.Read:
                    if (m.State == (int)MailState.Unread) m.State = (int)(HasAttachment(d) ? MailState.Unclaim : MailState.Readed);
                    rsp.Mails.Add(MailPb(m));
                    break;
                case MailOperateType.Claim:
                case MailOperateType.ClaimAll:
                    if (m.State == (int)MailState.Claimed || !HasAttachment(d)) break;
                    foreach (var r in d.Reward)
                    {
                        var id = r.MainItem?.ItemId ?? 0;
                        long n = r.MainItem?.BaseItem?.Num ?? 1;
                        Field.Give(s, id, Math.Max(1, n), g);
                    }
                    foreach (var b in d.Items) Field.Give(s, b.ItemId, Math.Max(1, b.Num), g);
                    m.State = (int)MailState.Claimed;
                    rsp.Mails.Add(MailPb(m));
                    break;
                case MailOperateType.DeleteAllReaded:
                    if (m.State == (int)MailState.Readed || m.State == (int)MailState.Claimed) { x.Mails.Remove(m); rsp.DeletedMailIds.Add(d.MailId); }
                    break;
            }
        }
        rsp.ClaimResult.AddRange(g.Shown);
        if (g.Any) Log.Info($"メールの添付を受取: {g.Shown.Count} 件");
        return Field.WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ garden: layouts, placed characters, camp fires
    public static List<IMessage> SchemeList(Store store)
    {
        var x = Ensure(store);
        foreach (var id in new uint[] { 0, 1 }) if (!x.Schemes.ContainsKey(id)) x.Schemes[id] = new SchemeSave();
        var rsp = new GardenFurnitureSchemeRsp { Status = StatusCode.Ok };
        foreach (var (id, sc) in x.Schemes) rsp.Schemes[id] = sc.Name;
        return new() { rsp };
    }

    public static List<IMessage> SchemeSaveCurrent(Store store, GardenFurnitureSaveReq q)
    {
        var s = store.Save; var x = Ensure(store);
        if (!x.Schemes.TryGetValue(q.SchemeId, out var sc)) x.Schemes[q.SchemeId] = sc = new SchemeSave();
        sc.Furniture = s.MyFurniture.Select(f => new FurnitureSave { Id = f.Id, ItemId = f.ItemId, Pos = f.Pos, Rot = f.Rot, Layer = f.Layer }).ToList();
        Log.Info($"ガーデンの配置案 {q.SchemeId} を保存（家具 {sc.Furniture.Count} 個）");
        return new() { new GardenFurnitureSaveRsp { Status = StatusCode.Ok } };
    }

    public static List<IMessage> SchemeFurniture(Store store, GardenSchemeFurnitureListReq q)
    {
        var rsp = new GardenSchemeFurnitureListRsp { Status = StatusCode.Ok, SchemeId = q.SchemeId };
        if (Ensure(store).Schemes.TryGetValue(q.SchemeId, out var sc)) rsp.FurnitureItemId.AddRange(sc.Furniture.Select(f => f.ItemId));
        return new() { rsp };
    }

    /// <summary>Apply a saved layout in the own channel: the current furniture is removed, the layout's is placed (as far as owned).</summary>
    public static List<IMessage> SchemeApply(Store store, GardenFurnitureApplySchemeReq q)
    {
        var s = store.Save; var x = Ensure(store);
        if (!Garden.IsMyChannel(s, s.ChannelId) || !x.Schemes.TryGetValue(q.SchemeId, out var sc))
            return new() { new GardenFurnitureApplySchemeRsp { Status = StatusCode.BadReq, SchemeId = q.SchemeId } };
        var o = new List<IMessage> { new GardenFurnitureApplySchemeRsp { Status = StatusCode.Ok, SchemeId = q.SchemeId } };
        foreach (var f in s.MyFurniture) o.Add(new SceneGardenFurnitureRemoveNotice { Status = StatusCode.Ok, FurnitureId = f.Id, ItemId = f.ItemId });
        s.MyFurniture = new();
        foreach (var f in sc.Furniture)
        {
            var owned = s.Items.GetValueOrDefault(f.ItemId);
            if (owned > 0 && s.MyFurniture.Count(y => y.ItemId == f.ItemId) >= owned) continue;
            var nf = new FurnitureSave { Id = f.Id, ItemId = f.ItemId, Pos = f.Pos, Rot = f.Rot, Layer = f.Layer };
            s.MyFurniture.Add(nf);
            o.Add(new SceneGardenFurnitureUpdateNotice { Status = StatusCode.Ok, FurnitureInfo = Account.FurniturePb(nf) });
        }
        Log.Info($"ガーデンの配置案 {q.SchemeId} を適用（家具 {s.MyFurniture.Count} 個）");
        return o;
    }

    public static List<IMessage> SchemeName(Store store, GardenFurnitureSchemeSetNameReq q)
    {
        var x = Ensure(store);
        if (!x.Schemes.TryGetValue(q.SchemeId, out var sc)) x.Schemes[q.SchemeId] = sc = new SchemeSave();
        sc.Name = q.Name ?? "";
        return new() { new GardenFurnitureSchemeSetNameRsp { Status = StatusCode.Ok, SchemeId = q.SchemeId, Name = sc.Name } };
    }

    public static IEnumerable<ScenePlacedCharacter> PlacedCharacters(PlayerSave s)
    {
        foreach (var (id, p) in s.Ext.Placed)
        {
            var c = s.Characters.FirstOrDefault(x => x.Id == id);
            if (c == null) continue;
            yield return new ScenePlacedCharacter { CharacterId = id, FurnitureId = p.Furniture, SeatId = p.Seat, OutfitPreset = Account.SceneOutfitOf(s, c) };
        }
    }

    public static List<IMessage> PlaceCharacter(Store store, GardenPlaceCharacterReq q)
    {
        var s = store.Save; var x = Ensure(store);
        var rsp = new GardenPlaceCharacterRsp { CharacterId = q.CharacterId, FurnitureId = q.FurnitureId, SeatId = q.SeatId, IsRemove = q.IsRemove };
        if (q.IsRemove)
        {
            if (!x.Placed.Remove(q.CharacterId)) { rsp.Status = StatusCode.BadReq; return new() { rsp }; }
            rsp.Status = StatusCode.Ok;
            return new() { rsp, new GardenPlaceCharacterNotice { Status = StatusCode.Ok, RemoveCharacterId = q.CharacterId } };
        }
        var c = s.Characters.FirstOrDefault(y => y.Id == q.CharacterId);
        if (c == null || !s.MyFurniture.Any(f => f.Id == q.FurnitureId)) { rsp.Status = StatusCode.BadReq; return new() { rsp }; }
        // a seat holds one character
        foreach (var other in x.Placed.Where(p => p.Value.Furniture == q.FurnitureId && p.Value.Seat == q.SeatId && p.Key != q.CharacterId).Select(p => p.Key).ToList()) x.Placed.Remove(other);
        x.Placed[q.CharacterId] = new PlacedSave { Furniture = q.FurnitureId, Seat = q.SeatId };
        rsp.Status = StatusCode.Ok;
        var n = new GardenPlaceCharacterNotice { Status = StatusCode.Ok, Character = new ScenePlacedCharacter { CharacterId = c.Id, FurnitureId = q.FurnitureId, SeatId = q.SeatId, OutfitPreset = Account.SceneOutfitOf(s, c) } };
        return new() { n, rsp };
    }

    public const uint CampFireItem = 2050; // recording: one 2050 used per camp fire

    public static IEnumerable<CampFire> CampFires(PlayerSave s) =>
        s.Ext.CampFires.Where(f => f.Scene == s.SceneId && Burning(f)).Select(f => new CampFire { Id = f.Id, PlayerId = s.UserId, Pos = Account.ToPb(f.Pos), Rot = Account.ToPb(f.Rot), PlaceTime = f.Time + Commerce.OffsetSeconds(s), ActionId = f.Action });

    /// <summary>GlobalConfig BonfireTime: seconds a camp fire burns, by its action.</summary>
    static bool Burning(CampFireSave f) =>
        DateTimeOffset.UtcNow.ToUnixTimeSeconds() < f.Time + f.Action switch { 1051 => 300, 1052 => 480, _ => 180 };

    /// <summary>Burnt-out fires: RemoveCampFireNotice, 180 s after placing a 1050 (recording 2026-12-03). ≤ 0.5.2.3 left them.</summary>
    public static RemoveCampFireNotice? CampFireChanges(PlayerSave s)
    {
        var gone = s.Ext.CampFires.Where(f => !Burning(f)).ToList();
        if (gone.Count == 0) return null;
        s.Ext.CampFires.RemoveAll(gone.Contains);
        var n = new RemoveCampFireNotice { Status = StatusCode.Ok };
        n.CampFireId.AddRange(gone.Where(f => f.Scene == s.SceneId).Select(f => f.Id));
        return n.CampFireId.Count > 0 ? n : null;
    }

    /// <summary>「焚き火付近」: Life_Cooking_Fire_Radius 5 m from a burning fire (positions are in 1/100 m).</summary>
    public static bool NearCampFire(PlayerSave s) => s.Pos is { } p && s.Ext.CampFires.Any(f => f.Scene == s.SceneId && Burning(f) && f.Pos is { } q
        && Math.Pow(p.X - q.X, 2) + Math.Pow(p.Y - q.Y, 2) + Math.Pow(p.Z - q.Z, 2) <= 500d * 500d);

    /// <summary>One camp fire per player: a new one replaces the previous.</summary>
    public static List<IMessage> PlaceCampFire(PlayerSave s, PlaceCampFireReq q)
    {
        var x = s.Ext;
        var used = new List<ItemDetail>();
        if (s.Items.GetValueOrDefault(CampFireItem) > 0) Account.Consume(s, CampFireItem, 1, used);
        var o = new List<IMessage>();
        if (x.CampFires.Count > 0)
        {
            var rn = new RemoveCampFireNotice { Status = StatusCode.Ok };
            rn.CampFireId.AddRange(x.CampFires.Where(f => f.Scene == s.SceneId).Select(f => f.Id));
            if (rn.CampFireId.Count > 0) o.Add(rn);
            x.CampFires.Clear();
        }
        var fire = new CampFireSave { Id = ++x.NextCampFire, Scene = s.SceneId, Pos = Account.FromPb(q.Pos), Rot = Account.FromPb(q.Rot), Time = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Action = q.ActionId };
        x.CampFires.Add(fire);
        var g = new Field.Grants(); g.Pack.AddRange(used);
        var res = Field.WithPack(new PlaceCampFireRsp { Status = StatusCode.Ok }, g, s);
        var n = new PlaceCampFireNotice { Status = StatusCode.Ok };
        n.CampFires.AddRange(CampFires(s));
        res.InsertRange(1, o);
        res.Add(n);
        return res;
    }

    public static List<IMessage> RemoveCampFire(PlayerSave s, RemoveCampFireReq q)
    {
        if (s.Ext.CampFires.RemoveAll(f => f.Id == q.CampFireId) == 0) return new() { new RemoveCampFireRsp { Status = StatusCode.BadReq } };
        var n = new RemoveCampFireNotice { Status = StatusCode.Ok }; n.CampFireId.Add(q.CampFireId);
        return new() { new RemoveCampFireRsp { Status = StatusCode.Ok }, n };
    }

    // ------------------------------------------------------------ outfit dyeing
    /// <summary>Choosing a colourant shows its colour picture: pictureId 2 and the 64 swirl values the live server sent
    /// (DyeSwirl; the client draws the 5 swatches from them and the uvy slider).</summary>
    public static List<IMessage> ColorantSelect(PlayerSave s, OutfitColorantSelectReq q)
    {
        if (!s.Outfits.Contains(q.OutfitId) || s.Items.GetValueOrDefault(q.ColorantItemId) <= 0) return new() { new OutfitColorantSelectRsp { Status = StatusCode.BadReq } };
        s.Ext.Colorant[q.OutfitId] = q.ColorantItemId;
        var p = new OutfitDyeParam { PictureId = DyeSwirl.PictureId };
        p.Params.Add(DyeParams(s, q.OutfitId));
        return new() { new OutfitColorantSelectRsp { Status = StatusCode.Ok, Param = p } };
    }

    /// <summary>The swirl values of an outfit's random swatches: the live server's, until ランダム染色剤のリセット.</summary>
    static double[] DyeParams(PlayerSave s, uint outfit) =>
        s.Ext.DyeParams.TryGetValue(outfit, out var v) && v.Length == DyeSwirl.ParamCount ? v : DyeSwirl.OfficialParams;

    public const uint DyeRefreshMsgId = 7;

    /// <summary>
    /// ランダム染色剤のリセット (GenericGameAReq 7, params[0] = outfit id; Text_FashionDye_RandomRefresh_Tips
    /// 「ランダム染色剤をリセットしますか？」, no price shown): new swirl values for this outfit. On the answer the client
    /// sends OutfitColorantSelectReq again (UIFashionSystem.&lt;OnRefresh&gt;b__50_1) and draws the swatches from them.
    /// ≤ 2.32 answered with the generic OK only and the select gave the same values, so the swatches stayed (不具合 2026-12-11).
    /// The values are kept per outfit (the live server gave the same values on every select) and used by OutfitDyeReq.
    /// </summary>
    public static List<IMessage> DyeRefresh(PlayerSave s, GenericGameAReq q)
    {
        var rsp = new GenericGameARsp { Status = StatusCode.Ok, GenericMsgId = q.GenericMsgId };
        uint outfit = q.Params.Count > 0 ? (uint)q.Params[0].IntValue : 0;
        if (!s.Outfits.Contains(outfit)) { rsp.Status = StatusCode.BadReq; return new() { rsp }; }
        s.Ext.DyeParams[outfit] = DyeSwirl.RandomParams(Random.Shared);
        Log.Info($"衣装 {GameData.ItemName((int)outfit)} のランダム染色剤をリセット（色見本を作り直し）");
        return new() { rsp };
    }

    /// <summary>Dye one part: one of the chosen colourant is used and a colour is rolled (or the colour asked for).</summary>
    public static List<IMessage> Dye(PlayerSave s, OutfitDyeReq q)
    {
        var x = s.Ext;
        if (!s.Outfits.Contains(q.OutfitId) || !x.Colorant.TryGetValue(q.OutfitId, out var colorant)) return new() { new OutfitDyeRsp { Status = StatusCode.BadReq, OutfitId = q.OutfitId } };
        // a slot not opened (GenericGameAReq 5 or OutfitDyeUnlockIndexReq) cannot be dyed (2.31)
        if (!DyeSlotOpen(s, q.OutfitId, q.SchemeIndex)) return new() { new OutfitDyeRsp { Status = StatusCode.OutfitSchemeIndexNotUnlock, OutfitId = q.OutfitId } };
        // UIFashionSystem.GetFashionColor sends specifyColor only when a colour was asked for (null for a roll), so its
        // presence tells it; 0,0,0 is black. ≤ 0.5.2.3 took black for "not given" and rolled (不具合 2026-12-23).
        bool specify = q.SpecifyColor != null;
        var (cItem, cNum) = GameData.ConfigItem("Fashion_Customize_Color_Price", Account.FreeCrystal, 100);
        if (specify && Account.Payable(s, cItem) < cNum) return new() { new OutfitDyeRsp { Status = StatusCode.ItemNotEnough, OutfitId = q.OutfitId } };
        var used = new List<ItemDetail>();
        if (!Account.Consume(s, colorant, 1, used)) return new() { new OutfitDyeRsp { Status = StatusCode.ItemNotEnough, OutfitId = q.OutfitId } };
        // 色の指定: Fashion_Customize_Color_Price (102 ×100; 有償晶石で不足分を払える) besides the colourant (2.31)
        if (specify) Account.Pay(s, cItem, cNum, used);
        // pos 0 is a part like the others (the live outfits carry colours of pos 0..6, 0 the most). ≤ 2.27 took 0 for
        // "not given" and used addRateColorIndex (another field) instead: dyeing part A (pos 0) coloured another part
        // (pos 3) and A went back (investigation 2026-12-06).
        var pos = q.Pos;
        // colour: the one asked for, else the colourant's fixed colour (DyeStuff NewDyeType 1), else one of the 5
        // swatches the client shows for this uvy (DyeSwirl). addRateColorIndex is the row of the client's colour list
        // (UIFashionSystem.SetFinalColors): row 0 is the part's current colour (「当前」), rows 1..5 the swatches (「概率提升」),
        // so the chosen swatch is palette[addRateColorIndex − 1]. 2.29 to 2.32 (before this fix) took
        // palette[addRateColorIndex]: the swatch right of the chosen one came instead, also for the guarantee
        // (不具合 2026-12-11). The odds are not known, so the chosen swatch comes 60 %, the others 10 % each.
        // 保証 (Tips_Fashion_Color_Guarantee「カラーリングを5回行うと、次は選択した色が100%確実に染まります」):
        // totalGuaranteeDyeNum counts the random rolls; at 5 the next roll is the chosen swatch and the count starts
        // again. The chosen swatch coming by luck does not reset it (recording 2026-12-03: the count went 3 -> 4 on a roll).
        ColorSave c;
        if (q.SpecifyColor is { } sc) c = new ColorSave { Pos = pos, R = sc.Red, G = sc.Green, B = sc.Blue };
        else if (DyeSwirl.FixedColor(colorant) is { } f) c = new ColorSave { Pos = pos, R = f.R, G = f.G, B = f.B };
        else
        {
            int target = q.AddRateColorIndex is >= 1 and <= DyeSwirl.PaletteSize ? (int)q.AddRateColorIndex - 1 : -1;
            bool sure = x.DyeCount >= DyeGuarantee && target >= 0;
            c = RollDye(DyeParams(s, q.OutfitId), q.Uvy, target, pos, sure);
            x.DyeCount = sure ? 0 : x.DyeCount + 1;
            if (sure) Log.Info($"衣装 {GameData.ItemName((int)q.OutfitId)} の染色：{DyeGuarantee} 回の保証で選んだ色");
        }
        x.PendingDye[$"{q.OutfitId}:{q.SchemeIndex}:{pos}"] = c;
        var g = new Field.Grants(); g.Pack.AddRange(used);
        Account.Progress(s, EAchieveCondition.FashionStainNum, q.OutfitId); // カラーリングの回数（通行証のミッションなど）
        return Field.WithPack(new OutfitDyeRsp { Status = StatusCode.Ok, OutfitId = q.OutfitId, PosColor = c.Pb(), TotalGuaranteeDyeNum = x.DyeCount }, g, s);
    }

    /// <summary>Random dye rolls before the chosen colour is sure (Tips_Fashion_Color_Guarantee).</summary>
    public const uint DyeGuarantee = 5;

    /// <summary>A swatch of the palette: the target (palette index, −1 for none) when sure, else 50 % the target and 50 % any.</summary>
    static ColorSave RollDye(double[] prm, float uvy, int target, uint pos, bool sure)
    {
        var pal = DyeSwirl.Palette(prm, uvy);
        int i = target >= 0 && target < pal.Count && (sure || Random.Shared.Next(100) < 50) ? target : Random.Shared.Next(pal.Count);
        return new ColorSave { Pos = pos, R = pal[i].R, G = pal[i].G, B = pal[i].B };
    }

    /// <summary>Keep the rolled colour in the outfit's scheme (shown in the bag and on the character).</summary>
    public static List<IMessage> DyeSave(PlayerSave s, OutFitDyeSaveReq q, string? name = null)
    {
        var x = s.Ext;
        var key = $"{q.OutfitId}:{q.SchemeIndex}";
        // the rolled colour of the part named by the save (OutFitDyeSaveReq.pos), else the one rolled last for this scheme
        var pk = x.PendingDye.ContainsKey($"{key}:{q.Pos}") ? $"{key}:{q.Pos}" : x.PendingDye.Keys.LastOrDefault(k => k.StartsWith(key + ":"));
        if (pk == null || !x.PendingDye.Remove(pk, out var c)) return new() { new OutFitDyeSaveRsp { Status = StatusCode.Ok, SchemeIndex = q.SchemeIndex } };
        // 破棄 (isSaveDyeResult false): drop the rolled colour only. The live server answered OK with nothing else
        // (recording 2026-12-03); ≤ 2.19 saved it anyway and the outfit kept the discarded colour (investigation 2026-12-05).
        if (!q.IsSaveDyeResult)
        {
            Log.Info($"衣装 {GameData.ItemName((int)q.OutfitId)} の染色結果を破棄");
            return new() { new OutFitDyeSaveRsp { Status = StatusCode.Ok } };
        }
        if (!DyeSlotOpen(s, q.OutfitId, q.SchemeIndex)) return new() { new OutFitDyeSaveRsp { Status = StatusCode.OutfitSchemeIndexNotUnlock, SchemeIndex = q.SchemeIndex } };
        if (!x.Dyes.TryGetValue(key, out var l)) x.Dyes[key] = l = new();
        l.RemoveAll(y => y.Pos == c.Pos);
        l.Add(c);
        var item = Account.OutfitDetail(q.OutfitId, s);
        var rsp = new OutFitDyeSaveRsp { Status = StatusCode.Ok, SchemeIndex = q.SchemeIndex, PosColor = c.Pb(), IsSaveDyeResult = q.IsSaveDyeResult };
        rsp.Items.Add(item);
        Log.Info($"衣装 {GameData.ItemName((int)q.OutfitId)} の染色を保存");
        var o = new List<IMessage> { rsp, new PackNotice { Status = StatusCode.Ok, Items = { item } } };
        // the character in the scene shows the new colour only through UPDATE_FASHION (the live server pushes it on
        // every change of the look; without it the saved colour did not appear, 不具合 2026-12-05)
        if (name != null && Account.Wears(s, q.OutfitId)) o.Add(Account.FashionNoticeOf(s, name));
        return o;
    }

    /// <summary>Colours saved for an outfit's scheme.</summary>
    public static IEnumerable<PosColor> DyeColors(PlayerSave s, uint outfit, uint scheme) =>
        s.Ext.Dyes.TryGetValue($"{outfit}:{scheme}", out var l) ? l.OrderBy(c => c.Pos).Select(c => c.Pb()) : Enumerable.Empty<PosColor>();

    public static IEnumerable<uint> DyeSchemes(PlayerSave s, uint outfit) =>
        s.Ext.Dyes.Keys.Where(k => k.StartsWith(outfit + ":")).Select(k => uint.Parse(k[(k.IndexOf(':') + 1)..]));

    // ------------------------------------------------------------ dye slots (染色スロット, 2.31)
    public static uint DyeSlotMax => (uint)Math.Max(1, GameData.ConfigInt("Fashion_ColoringPlan_Count", 5));

    /// <summary>Slots listed for an outfit: 1 + duplicates (max 5); slots dyed, opened or bought earlier are kept.</summary>
    public static uint DyeSlotCount(PlayerSave s, uint outfit)
    {
        uint n = Math.Max(1u, s.Ext.DyeSlots.GetValueOrDefault(outfit, 1u));
        foreach (var i in DyeSchemes(s, outfit)) n = Math.Max(n, i + 1);
        if (s.Ext.DyeSlotOpen.TryGetValue(outfit, out var open) && open.Count > 0) n = Math.Max(n, open.Max() + 1);
        return n;
    }

    public static bool DyeSlotOpen(PlayerSave s, uint outfit, uint idx) =>
        idx == 0 || (s.Ext.DyeSlotOpen.TryGetValue(outfit, out var open) && open.Contains(idx)) || DyeSchemes(s, outfit).Contains(idx);

    /// <summary>A duplicate outfit: one more slot, listed locked (opened free with GenericGameAReq 5), up to the maximum.</summary>
    public static void AddDyeSlot(PlayerSave s, uint outfit)
    {
        var n = DyeSlotCount(s, outfit);
        if (n < DyeSlotMax) s.Ext.DyeSlots[outfit] = n + 1;
    }

    /// <summary>
    /// OutfitDyeUnlockIndexReq {outfit, index}. The client (UIFashionSystem.OnColoringPlanButton, unpatched) sends it
    /// for a slot listed locked (ColoringPlanState.CanUnLock: a slot gained from a duplicate) after
    /// Text_Fashion_Plan_CanUnLock, without a price: such a slot opens free. An index beyond the listed slots is
    /// bought as before (Fashion_ColoringPlan_Price).
    /// </summary>
    public static List<IMessage> DyeUnlockIndex(PlayerSave s, OutfitDyeUnlockIndexReq q)
    {
        if (!s.Outfits.Contains(q.OutfitId) || q.Index >= DyeSlotMax)
            return new() { new OutfitDyeUnlockIndexRsp { Status = StatusCode.OutfitSchemeIndexNotUnlock } };
        if (DyeSlotOpen(s, q.OutfitId, q.Index)) return new() { new OutfitDyeUnlockIndexRsp { Status = StatusCode.OutfitSchemeIndexHasUnlocked } };
        var g = new Field.Grants();
        bool listed = q.Index < DyeSlotCount(s, q.OutfitId);
        var (item, num) = GameData.ConfigItem("Fashion_ColoringPlan_Price", 102, 100);
        if (!listed && !Account.Pay(s, item, num, g.Pack)) return new() { new OutfitDyeUnlockIndexRsp { Status = StatusCode.ItemNotEnough } };
        OpenDyeSlot(s, q.OutfitId, q.Index);
        g.Pack.Add(Account.OutfitDetail(q.OutfitId, s));
        Log.Info($"衣装 {GameData.ItemName((int)q.OutfitId)} の染色スロット {q.Index} を解放（{(listed ? "重複で増えた枠" : $"{GameData.ItemName((int)item)}×{num}")}）");
        return Field.WithPack(new OutfitDyeUnlockIndexRsp { Status = StatusCode.Ok }, g, s);
    }

    static void OpenDyeSlot(PlayerSave s, uint outfit, uint idx)
    {
        if (!s.Ext.DyeSlotOpen.TryGetValue(outfit, out var open)) s.Ext.DyeSlotOpen[outfit] = open = new();
        open.Add(idx);
        if (idx + 1 > s.Ext.DyeSlots.GetValueOrDefault(outfit, 1u)) s.Ext.DyeSlots[outfit] = idx + 1;
    }

    public const uint DyeUnlockFreeMsgId = 5;

    /// <summary>
    /// カラープランの購入 (GenericGameAReq 5, params[0] = outfit id). In the client (UIFashionSystem.OnColoringPlanButton)
    /// a slot not listed (ColoringPlanState.Lock) shows Fashion_ColoringPlan_Price, checks the 晶石
    /// (ItemUtils.OnCheckEnoughStarItem) and then sends this request; the server takes the price and lists one more
    /// open slot. ≤ 0.5.2 read it as the free unlock of a duplicate slot, so with every listed slot open each purchase
    /// failed with OUTFIT_SCHEME_INDEX_HAS_UNLOCKED (「重複解除」) on every outfit (不具合 2026-12-14). A slot still listed
    /// locked (saves of ≤ 0.5.1) is opened first, without a charge.
    /// </summary>
    public static List<IMessage> DyeUnlockFree(PlayerSave s, GenericGameAReq q)
    {
        var rsp = new GenericGameARsp { Status = StatusCode.Ok, GenericMsgId = q.GenericMsgId };
        uint outfit = q.Params.Count > 0 ? (uint)q.Params[0].IntValue : 0;
        if (!s.Outfits.Contains(outfit)) { rsp.Status = StatusCode.BadReq; return new() { rsp }; }
        uint n = DyeSlotCount(s, outfit), idx = 0;
        while (idx < n && DyeSlotOpen(s, outfit, idx)) idx++;
        if (idx >= DyeSlotMax) { rsp.Status = StatusCode.OutfitSchemeIndexHasUnlocked; return new() { rsp }; }
        var g = new Field.Grants();
        var (item, num) = GameData.ConfigItem("Fashion_ColoringPlan_Price", 102, 100);
        bool buy = idx >= n;
        if (buy && !Account.Pay(s, item, num, g.Pack)) { rsp.Status = StatusCode.ItemNotEnough; return new() { rsp }; }
        OpenDyeSlot(s, outfit, idx);
        g.Pack.Add(Account.OutfitDetail(outfit, s));
        Log.Info($"衣装 {GameData.ItemName((int)outfit)} の染色スロット {idx} を{(buy ? $"購入（{GameData.ItemName((int)item)}×{num}）" : "解放（重複で増えた枠）")}");
        return Field.WithPack(rsp, g, s);
    }
}

// ------------------------------------------------------------ save types
public sealed class ExtraSave
{
    /// <summary>Set once the recorded starting state was taken (a new account: nothing to take).</summary>
    public bool Seeded { get; set; }
    public Dictionary<uint, CharAchSave> CharAch { get; set; } = new();
    public HashSet<uint> PosterRewarded { get; set; } = new();
    public bool PosterSeeded { get; set; }
    public List<uint> WorldLevels { get; set; } = new();
    public Dictionary<uint, SignSave> Sign { get; set; } = new();
    public Dictionary<uint, ActQuestSave> Quest { get; set; } = new();
    public Dictionary<uint, RegularSave> Regular { get; set; } = new();
    public string DailyDay { get; set; } = "";
    /// <summary>祈願クエスト（日課の 4 つ）: the day drawn and slot -> quest ID (WishQuests).</summary>
    public string WishDay { get; set; } = "";
    /// <summary>祈りの欠片の行動カウント (WishShards: MoonQuest condition -> count toward its CountParam).</summary>
    public Dictionary<uint, uint> MoonQuest { get; set; } = new();
    /// <summary>Day (05:00) of the wish moons and 祈願奇跡 collected (World: they come back every day).</summary>
    public string MoonDay { get; set; } = "";
    /// <summary>すきま offered or running (Intervals).</summary>
    public IntervalSave? Interval { get; set; }
    /// <summary>採集フィールド (GatherFields): the key used and the field it opens until the entry; gathers by type of this visit.</summary>
    public uint FieldKey { get; set; }
    public uint FieldKeyDungeon { get; set; }
    public Dictionary<uint, uint> FieldGathers { get; set; } = new();
    public uint FieldGroup { get; set; }
    /// <summary>訓練項目の倍率 (GenericGameAReq 2 [dungeon, ×N] before entering): pending until the entry, then active in it.</summary>
    public uint MultDungeon { get; set; }
    public uint MultPending { get; set; }
    public uint MultActive { get; set; } = 1;
    /// <summary>Shop goods bought with ≤ 0.5.2 got their AddItemID once (Commerce.MigrateShopAddItems).</summary>
    public bool ShopAddItemsFixed { get; set; }
    /// <summary>サブクエスト whose first reward (FirstReward) was given: offered again they pay the normal reward only.</summary>
    public HashSet<uint> SideFirstClaimed { get; set; } = new();
    /// <summary>サブクエスト: how many times each was finished (the row offers the least done one next).</summary>
    public Dictionary<uint, int> SideDone { get; set; } = new();
    public Dictionary<uint, uint> WishTasks { get; set; } = new();
    public uint DailyConverted { get; set; }
    /// <summary>祈願石 converted and not received yet (Extras.ConvertShards).</summary>
    public uint DailyPending { get; set; }
    public List<MailSave> Mails { get; set; } = new();
    public uint NextMailId { get; set; } = 1;
    /// <summary>The own garden is closed to others (SwitchGardenStatusReq); its password and the real time (s) that ends.</summary>
    public bool GardenClosed { get; set; }
    public string GardenPassword { get; set; } = "";
    public long GardenPasswordExpire { get; set; }
    public Dictionary<uint, ExploreSave> Explores { get; set; } = new();
    public Dictionary<uint, SchemeSave> Schemes { get; set; } = new();
    public Dictionary<uint, PlacedSave> Placed { get; set; } = new();
    /// <summary>Dye slots listed per outfit (1 + duplicates, 2.31) and the slots bought (besides 0).</summary>
    public Dictionary<uint, uint> DyeSlots { get; set; } = new();
    public Dictionary<uint, HashSet<uint>> DyeSlotOpen { get; set; } = new();
    public List<CampFireSave> CampFires { get; set; } = new();
    public uint NextCampFire { get; set; }
    /// <summary>Saved dye colours: "outfit:scheme" -> colours by part.</summary>
    public Dictionary<string, List<ColorSave>> Dyes { get; set; } = new();
    public uint DyeCount { get; set; }
    /// <summary>Likes given today (DoLikesReq; reset by day) and the likes the offline gardens got from this player.</summary>
    public string LikesDay { get; set; } = "";
    public uint LikesUsed { get; set; }
    public Dictionary<uint, long> ChannelLikes { get; set; } = new();
    /// <summary>Food buffs: buff id -> end (unix seconds).</summary>
    public Dictionary<uint, long> FoodBuffs { get; set; } = new();
    /// <summary>Global buffs (女装の魂 481 / 薔薇の心 491 / かくれんぼ 471): buff id -> end (unix seconds).</summary>
    public Dictionary<uint, long> GlobalBuffs { get; set; } = new();
    /// <summary>ラプラスツリー (Laplace.cs): pages by scene, collection achievements counted / rewarded.</summary>
    public bool BadgeSeeded { get; set; }
    public bool BlessSeeded { get; set; }
    /// <summary>祈願の木: defId -> opened nodes (BoxID).</summary>
    public Dictionary<uint, HashSet<uint>> Bless { get; set; } = new();
    /// <summary>GamePlayReward ids given directly (no box): story rewards such as 1003, once per account.</summary>
    public HashSet<uint> GamePlayRewarded { get; set; } = new();
    public Dictionary<uint, BadgePageSave> Badge { get; set; } = new();
    public Dictionary<uint, long> BadgeCounts { get; set; } = new();
    /// <summary>Tree achievements counted by this tool only (box / kill / challenge / riddle / encounter / dungeon events). BadgeCounts keeps the recording's official counts, not shown (2026-12-05).</summary>
    public Dictionary<uint, long> BadgeTool { get; set; } = new();
    /// <summary>Tree counts the client was last told (AbilityBadgeListRsp / AchieveNotice), this run only.</summary>
    [JsonIgnore] public Dictionary<uint, long> BadgeSent { get; set; } = new();
    public HashSet<uint> BadgeAchRewarded { get; set; } = new();
    /// <summary>Tree achievement rewards claimed before the counts restarted from 0 (v0.4.7) or seen in the recording: they do not block a claim on the tool's own count (2026-12-07).</summary>
    public HashSet<uint> BadgeAchRewardedOld { get; set; } = new();
    public bool BadgeRewardRecount { get; set; }
    /// <summary>The event counts were rebuilt once from the tool's logs (server.log / packets_offline.jsonl, v0.4.9).</summary>
    public bool BadgeLogImported { get; set; }
    /// <summary>探索バッグ: what was picked up in the field and not brought back yet.</summary>
    public List<TempSlot> Temp { get; set; } = new();
    /// <summary>2.31 (Activities.cs): stamina recovery / purchases, month card, packs, ガチャマシン, level rewards, renames.</summary>
    public long VitalityTime { get; set; }
    public string VitalityBuyDay { get; set; } = "";
    public uint VitalityBuyNum { get; set; }
    public long MonthCardOverdue { get; set; }
    public string MonthCardRewardDay { get; set; } = "";
    public uint MonthCardRewardDays { get; set; }
    public Dictionary<uint, GiftSave> Gifts { get; set; } = new();
    public Dictionary<uint, TurntableSave> Turntables { get; set; } = new();
    public HashSet<uint> RewardLevels { get; set; } = new();
    public bool LevelRewardsMigrated { get; set; }
    /// <summary>The 103 of the crystals picked up before 2.32 was given (Field.MigrateCrystals).</summary>
    public bool CrystalsMigrated { get; set; }
    /// <summary>The recruitment pulls of v0.4.9 and before were made up for (Commerce.MigrateGachaDuplicates).</summary>
    public bool GachaDupMigrated { get; set; }
    public bool NamedOnce { get; set; }
    /// <summary>The swirl values of each outfit's random swatches after ランダム染色剤のリセット (2.32; absent = the live server's).</summary>
    public Dictionary<uint, double[]> DyeParams { get; set; } = new();
    /// <summary>Gathers per gathered item (GatherRsp.itemLevel, Field.NextItemLevel).</summary>
    public Dictionary<uint, uint> ItemGathers { get; set; } = new();
    /// <summary>アルバイト: the day of the current set (yyyyMMdd at 05:00) and the claimed bonuses of the week ("week:×n" -> count).</summary>
    public string PartTimeDay { get; set; } = "";
    public Dictionary<string, int> PartTimeBonusUsed { get; set; } = new();
    /// <summary>アルバイト: how many of each multiplier were handed out today, and the one claimed last.</summary>
    public Dictionary<uint, int> PartTimeGiven { get; set; } = new();
    public uint PartTimeLast { get; set; }
    [JsonIgnore] public Dictionary<uint, uint> Colorant { get; set; } = new();
    [JsonIgnore] public Dictionary<string, ColorSave> PendingDye { get; set; } = new();
}

public sealed class CharAchSave
{
    public Dictionary<uint, long> Counts { get; set; } = new();
    public HashSet<uint> RewardedIds { get; set; } = new();
    public HashSet<uint> RewardedIndex { get; set; } = new();
    public bool Payment { get; set; }
}

public sealed class SignSave
{
    public uint LoginDay { get; set; }
    public uint Mask { get; set; }
    public long Open { get; set; }
    public long Close { get; set; }
    public long Init { get; set; }
    /// <summary>Day (yyyyMMdd, 05:00) of the last log-in counted.</summary>
    public string Day { get; set; } = "";
}

public sealed class ActQuestSave
{
    public long Open { get; set; }
    public long Close { get; set; }
    public uint Progress { get; set; }
    public HashSet<uint> Rewarded { get; set; } = new();
    public uint OpenDay { get; set; }
}

public sealed class RegularSave
{
    public long Open { get; set; }
    public long Close { get; set; }
    public HashSet<uint> Daily { get; set; } = new();
    public HashSet<uint> Pool { get; set; } = new();
    public string Day { get; set; } = "";
}

public sealed class MailSave
{
    /// <summary>The mail as recorded (pb.MailBriefData, base64); the state is kept apart.</summary>
    public string Raw { get; set; } = "";
    public int State { get; set; }
}

public sealed class ExploreSave
{
    public uint Id { get; set; }
    public uint Times { get; set; }
    /// <summary>Start (Unix ms); 0 = not running.</summary>
    public long Start { get; set; }
    public bool Quick { get; set; }
    public bool CollectReward { get; set; }
    public List<uint> Items { get; set; } = new();

    public static ExploreSave Of(PlayerExploreInfo e) => new()
    {
        Id = e.ExploreId, Times = e.Times, Start = e.StartTime, Quick = e.IsQuickFinish, CollectReward = e.CollectReward, Items = e.CollectItemId.ToList(),
    };
}

public sealed class SchemeSave
{
    public string Name { get; set; } = "";
    public List<FurnitureSave> Furniture { get; set; } = new();
}

public sealed class PlacedSave
{
    public long Furniture { get; set; }
    public int Seat { get; set; }
}

public sealed class CampFireSave
{
    public uint Id { get; set; }
    public uint Scene { get; set; }
    public Vec3? Pos { get; set; }
    public Vec3? Rot { get; set; }
    public long Time { get; set; }
    public uint Action { get; set; }
}

public sealed class ColorSave
{
    public uint Pos { get; set; }
    public uint R { get; set; }
    public uint G { get; set; }
    public uint B { get; set; }
    public PosColor Pb() => new() { Pos = Pos, Red = R, Green = G, Blue = B };
}
