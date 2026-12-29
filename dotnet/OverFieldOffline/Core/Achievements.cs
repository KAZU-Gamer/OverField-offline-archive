using Google.Protobuf;
using Google.Protobuf.Reflection;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

public sealed class LifeSkillSave
{
    public uint Lv { get; set; }
    /// <summary>Unix seconds the current level's study started / ends (0 = done).</summary>
    public long Start { get; set; }
    public long Until { get; set; }
}

public sealed class LifeSave
{
    public uint Level { get; set; } = 1;
    public uint Proficiency { get; set; }
    public Dictionary<uint, LifeSkillSave> Skills { get; set; } = new();
    /// <summary>Level task (XxxLevelQuest) completions already turned into proficiency: Achieve.ID -> times.</summary>
    public Dictionary<uint, uint> TaskDone { get; set; } = new();
    /// <summary>Steps towards the next completion of a task whose CountParam is above 1: Achieve.ID -> count.</summary>
    public Dictionary<uint, uint> TaskPart { get; set; } = new();
    /// <summary>Life achievements whose reward was taken.</summary>
    public HashSet<uint> Rewarded { get; set; } = new();
}

/// <summary>
/// Achievements and life skills (retest 2026-12-02).
///  * Counting: every Account.Progress / ProgressSet also counts the achievements of the same condition type
///    (AchieveQuest groups, life level tasks, life achievements). Absolute ones (player level, character level /
///    ascension / star, items owned) are recomputed by <see cref="Refresh"/>.
///  * Life proficiency: a life level task (CookLevelQuest etc. of the current level: AchieveConditionID,
///    Proficiency, CompleteLimit) adds its proficiency each time its count reaches CountParam, up to CompleteLimit.
///    The tasks of a level start at 0 when the level is reached. The client shows 「(0/20)」 from Quest.completeCount
///    of a quest without ID whose condition is the task (recordings 2026-12-02..04): all tasks up to the current level
///    are in PlayerMainDataRsp.questDetail (<see cref="TaskQuests"/>), and each completion sends LifeProficiencyNotice
///    (before the response), AchieveNotice (life achievements) and QuestNotice (<see cref="LifeNotices"/>). ≤ 0.5.2.2
///    sent neither, so every task stayed at 0 on the screen (不具合 2026-12-20).
///    LifeLeveUpReq needs UpgradeLevelByProficiency and the level row's item cost.
///  * Rewards: AchieveQuestGroup.RewardID per achievement, AchieveQuest.RewardID per group, the life tables'
///    XxxAchieveRewards per life achievement.
/// Life types: 1 料理 Cooking, 2 釣り Fishing, 3 制作 Make, 4 手芸 Handicraft, 5 裁縫 Spin, 6 採集 LifeGather.
/// </summary>
public static class Achievements
{
    sealed record LifeDef(int Type, IList<IMessage> Levels, IList<IMessage> Spells, Dictionary<uint, int> Rewards);

    static IList<IMessage> Sheet(IMessage all, string name)
    {
        var f = all.Descriptor.FindFieldByName(name);
        if (f?.Accessor.GetValue(all) is not IMessage sub) return Array.Empty<IMessage>();
        var d = sub.Descriptor.FindFieldByName("datas");
        return d?.Accessor.GetValue(sub) is System.Collections.IList l ? l.Cast<IMessage>().ToList() : Array.Empty<IMessage>();
    }
    static long Int(IMessage m, string name) => m.Descriptor.FindFieldByName(name)?.Accessor.GetValue(m) is { } v ? Convert.ToInt64(v) : 0;
    static long IntLike(IMessage m, Func<string, bool> pred) =>
        m.Descriptor.Fields.InDeclarationOrder().FirstOrDefault(f => f.FieldType != FieldType.Message && pred(f.Name)) is { } f ? Convert.ToInt64(f.Accessor.GetValue(m)) : 0;
    static IEnumerable<IMessage> Rep(IMessage m, Func<string, bool> pred) =>
        m.Descriptor.Fields.InDeclarationOrder().FirstOrDefault(f => f.IsRepeated && f.FieldType == FieldType.Message && pred(f.Name)) is { } f
            ? ((System.Collections.IList)f.Accessor.GetValue(m)).Cast<IMessage>() : Enumerable.Empty<IMessage>();

    static readonly Lazy<Dictionary<int, LifeDef>> Lifes = new(() =>
    {
        var d = new Dictionary<int, LifeDef>();
        void Add(int type, IMessage all, string level, string spell, string items)
        {
            var rewards = new Dictionary<uint, int>();
            foreach (var row in Sheet(all, items))
                foreach (var r in Rep(row, n => n.EndsWith("AchieveRewards") || n.EndsWith("QuestRewards")))
                    rewards.TryAdd((uint)Int(r, "AchieveConditionID"), (int)Int(r, "RewardID"));
            d[type] = new LifeDef(type, Sheet(all, level), Sheet(all, spell), rewards);
        }
        Add(1, GameData.LoadTable<M.AllCookingDatas>("Cooking"), "CookLevel", "CookSpell", "CookFood");
        Add(2, GameData.LoadTable<M.AllFishingDatas>("Fishing"), "FishingLevel", "FishingSpell", "FishingInfo");
        Add(3, GameData.LoadTable<M.AllMakeDatas>("Make"), "MakeLevel", "MakeSpell", "MakeItem");
        Add(4, GameData.LoadTable<M.AllHandicraftDatas>("Handicraft"), "HandicraftLevel", "HandicraftSpell", "HandicraftItem");
        Add(5, GameData.LoadTable<M.AllSpinDatas>("Spin"), "SpinLevel", "SpinSpell", "SpinItem");
        Add(6, GameData.LoadTable<M.AllLifeGatherDatas>("LifeGather"), "LifeGather", "LifeGatherSpell", "LifeGatherItem");
        return d;
    });

    static IEnumerable<(uint Id, uint Proficiency, uint Limit)> Tasks(IMessage levelRow) =>
        Rep(levelRow, n => n.EndsWith("LevelQuest") || n.EndsWith("LevelAchieve"))
            .Select(t => ((uint)Int(t, "AchieveConditionID"), (uint)Int(t, "Proficiency"), (uint)Int(t, "CompleteLimit")));

    /// <summary>Level row of a life type (LifeGather has a single row for every level).</summary>
    static IMessage? LevelRow(LifeDef d, uint level) =>
        d.Levels.Count == 1 ? d.Levels[0] : d.Levels.FirstOrDefault(r => Int(r, "ID") == level);
    static uint MaxLevel(LifeDef d) => d.Levels.Count <= 1 ? 10u : (uint)d.Levels.Max(r => Int(r, "ID"));

    // ------------------------------------------------------------ index
    sealed class Index
    {
        public readonly Dictionary<int, List<M.AchieveConfigure>> ByType = new();
        public readonly Dictionary<uint, (uint Group, int Reward)> Group = new();
        public readonly Dictionary<uint, List<uint>> GroupMembers = new();
        public readonly HashSet<uint> Character = new();
        public readonly Dictionary<uint, (int Life, uint Proficiency, uint Limit, uint Level)> LifeTask = new();
        public readonly Dictionary<uint, int> LifeReward = new(); // achieve -> life type
        public readonly Dictionary<int, HashSet<uint>> LifeAchieves = new();
    }

    static readonly Lazy<M.AllAchieveQuestDatas> AchieveQuest = new(() => GameData.LoadTable<M.AllAchieveQuestDatas>("AchieveQuest"));

    static readonly Lazy<Index> Idx = new(() =>
    {
        var ix = new Index();
        var tracked = new HashSet<uint>();
        foreach (var g in AchieveQuest.Value.AchieveQuestGroup.Datas)
        {
            var members = ix.GroupMembers[(uint)g.ID] = new();
            foreach (var i in g.AchieveQuestGroupInfo)
            {
                ix.Group.TryAdd((uint)i.AchieveConditionID, ((uint)g.ID, i.RewardID));
                members.Add((uint)i.AchieveConditionID); tracked.Add((uint)i.AchieveConditionID);
            }
        }
        foreach (var d in Lifes.Value.Values)
        {
            var set = ix.LifeAchieves[d.Type] = new();
            foreach (var row in d.Levels)
                foreach (var (id, prof, limit) in Tasks(row))
                {
                    ix.LifeTask.TryAdd(id, (d.Type, prof, limit, (uint)Int(row, "ID")));
                    set.Add(id); tracked.Add(id);
                }
            foreach (var id in d.Rewards.Keys) { ix.LifeReward.TryAdd(id, d.Type); set.Add(id); tracked.Add(id); }
        }
        // character achievements (Character.CharacterAchieve: level, star, ascension, battles with / as chief); before 2.32
        // they were not tracked, so 「一緒に100回バトルしよう」 stayed at 0 (不具合 2026-12-09)
        foreach (var row in GameData.LoadTable<M.AllCharacterDatas>("Character").CharacterAchieve.Datas)
            foreach (var i in row.AchieveInfo) { tracked.Add((uint)i.AchieveID); ix.Character.Add((uint)i.AchieveID); }
        foreach (var id in tracked)
            if (GameData.Achieves.TryGetValue((int)id, out var a))
            {
                if (!ix.ByType.TryGetValue(a.NewAchieveCondition, out var l)) ix.ByType[a.NewAchieveCondition] = l = new();
                l.Add(a);
            }
        return ix;
    });

    // ------------------------------------------------------------ counting
    public static void Track(PlayerSave s, EAchieveCondition type, uint param, uint amount = 1) => Apply(s, type, param, c => c + amount);
    public static void TrackSet(PlayerSave s, EAchieveCondition type, uint param, long value) => Apply(s, type, param, c => Math.Max(c, value));

    static void Apply(PlayerSave s, EAchieveCondition type, uint param, Func<long, long> next)
    {
        if (!Idx.Value.ByType.TryGetValue((int)type, out var list)) return;
        foreach (var a in list)
        {
            if (a.Param.Count > 0 && !a.Param.Contains((int)param)) continue;
            var id = (uint)a.ID;
            var before = s.AchieveCounts.GetValueOrDefault(id);
            var after = next(before);
            if (after == before) continue;
            s.AchieveCounts[id] = after;
            if (Idx.Value.LifeTask.TryGetValue(id, out var t)) LifeTaskProgress(s, a, t, after - before);
            var goal = Math.Max(1, a.CountParam);
            if (before >= goal) continue; // the live server stops counting there
            if (Idx.Value.LifeReward.ContainsKey(id)) s.PendingLifeAchieves.Add(id);
            bool screen = Idx.Value.Group.ContainsKey(id);
            if (screen || Idx.Value.Character.Contains(id)) s.PendingAchieves.Add(id);
            if (screen && after >= goal && s.AchieveFinished.TryAdd(id, RealSec + Commerce.OffsetSeconds(s))) s.PendingAchieveFinish.Add(id);
        }
    }

    static LifeSave Life(PlayerSave s, int type)
    {
        if (!s.Life.TryGetValue(type, out var l)) s.Life[type] = l = new LifeSave();
        return l;
    }

    static void LifeTaskProgress(PlayerSave s, M.AchieveConfigure a, (int Life, uint Proficiency, uint Limit, uint Level) t, long amount)
    {
        var life = Life(s, t.Life);
        if (Lifes.Value[t.Life].Levels.Count > 1 && t.Level != life.Level) return; // a task of another level
        var id = (uint)a.ID; var limit = t.Limit == 0 ? uint.MaxValue : t.Limit;
        var before = life.TaskDone.GetValueOrDefault(id);
        if (before >= limit || amount <= 0) return;
        var target = Math.Max(1, a.CountParam);
        var steps = life.TaskPart.GetValueOrDefault(id) + amount;
        var done = (uint)Math.Min(limit, before + steps / target);
        if (target > 1) life.TaskPart[id] = done >= limit ? 0 : (uint)(steps % target);
        s.PendingLifeTasks.Add(id);
        if (done == before) return;
        life.TaskDone[id] = done;
        life.Proficiency += (done - before) * t.Proficiency;
        s.PendingLifeTypes.Add(t.Life);
        Log.Info($"生活スキル {t.Life} の熟練度 +{(done - before) * t.Proficiency}（{life.Proficiency}）");
    }

    // ------------------------------------------------------------ life level tasks on the screen
    /// <summary>
    /// One level task as the live server sends it: no quest ID, completeCount = times done, bonusTimes 1. In progress
    /// until CompleteLimit is reached; all tasks of a lower level are Finish with the count they had.
    /// </summary>
    static Quest TaskQuest(PlayerSave s, uint id)
    {
        var t = Idx.Value.LifeTask[id]; var life = Life(s, t.Life);
        var target = (uint)Math.Max(1, GameData.Achieves.GetValueOrDefault((int)id)?.CountParam ?? 1);
        var old = t.Level < Math.Max(1, life.Level);
        // only the current level's counts are kept; a level passed shows its tasks as done
        var done = old ? t.Limit : life.TaskDone.GetValueOrDefault(id);
        var full = old || (t.Limit != 0 && done >= t.Limit);
        var st = full ? QuestStatus.Finish : QuestStatus.InProgress;
        return new Quest
        {
            Status = st, CompleteCount = done, BonusTimes = 1,
            Conditions = { new Condition { ConditionId = id, Progress = full ? target : life.TaskPart.GetValueOrDefault(id), Status = st } },
        };
    }

    /// <summary>PlayerMainDataRsp.questDetail: the tasks of every life type up to its current level.</summary>
    public static IEnumerable<Quest> TaskQuests(PlayerSave s)
    {
        s.PendingLifeTasks.Clear(); s.PendingLifeTypes.Clear(); s.PendingLifeAchieves.Clear();
        s.PendingAchieves.Clear(); s.PendingAchieveFinish.Clear(); s.SentWorldAchieves = null; // the client asks for these after logging in
        return Idx.Value.LifeTask.Where(x => x.Value.Level <= Math.Max(1, Life(s, x.Value.Life).Level)).OrderBy(x => x.Key).Select(x => TaskQuest(s, x.Key)).ToList();
    }

    /// <summary>After every request: what changed. First go before the response, Last after it (order of the recording 2026-12-03).</summary>
    public static (List<IMessage> First, List<IMessage> Last) LifeNotices(PlayerSave s)
    {
        var first = new List<IMessage>(); var last = new List<IMessage>();
        foreach (var t in s.PendingLifeTypes.OrderBy(x => x))
            first.Add(new LifeProficiencyNotice { Status = StatusCode.Ok, LifeProficiency = new LifeProficiency { LifeType = (LifeType)t, ProficiencyValue = Life(s, t).Proficiency } });
        // The client asks for the achievement groups, and for the conditions of フィールドLv, only once after logging in and
        // then counts on AchieveNotice (ConditionSystem.OnUpdateAchievement; recording 2026-12-03: 6004xxxx, 4402xxxx, …).
        // ≤ 0.5.2.3 sent the life ones only: リーダーランク stood still on both screens until the next login (不具合 2026-12-27)
        var changed = s.PendingAchieves.Concat(s.PendingLifeAchieves).Distinct().OrderBy(x => x).Select(id => AchieveOne(s, id)).Concat(Extras.WorldAchieveChanges(s)).ToList();
        if (changed.Count > 0)
        {
            var n = new AchieveNotice { Status = StatusCode.Ok };
            n.Achieves.AddRange(changed);
            last.Add(n);
        }
        // the date shown under 達成済み (ConditionSystem.OnAchieveFinishNotice)
        foreach (var id in s.PendingAchieveFinish.OrderBy(x => x))
            last.Add(new AchieveFinishNotice { Status = StatusCode.Ok, FinishInfo = new FinishAchieveInfo { AchieveId = id, FinishTime = s.AchieveFinished.GetValueOrDefault(id) } });
        s.PendingAchieves.Clear(); s.PendingAchieveFinish.Clear();
        if (s.PendingLifeTasks.Count > 0)
        {
            var n = new QuestNotice { Status = StatusCode.Ok };
            n.Quests.AddRange(s.PendingLifeTasks.OrderBy(x => x).Select(id => TaskQuest(s, id)));
            last.Add(n);
        }
        s.PendingLifeTypes.Clear(); s.PendingLifeAchieves.Clear(); s.PendingLifeTasks.Clear();
        StudyNotices(s, last);
        return (first, last);
    }

    /// <summary>The count stops at CountParam, as in the recordings.</summary>
    static Achieve AchieveOne(PlayerSave s, uint id) => new()
    {
        AchieveId = id,
        Count = (ulong)Math.Clamp(s.AchieveCounts.GetValueOrDefault(id), 0, Math.Max(1, GameData.Achieves.GetValueOrDefault((int)id)?.CountParam ?? 1)),
    };

    /// <summary>
    /// Login. ≤ 0.5.2.2 filled the tasks of a new level with what had been done before it, without proficiency, so the
    /// level could run out of tasks before the next one. Such counts are cut back to what the proficiency stands for.
    /// Task quests copied from a recording (quest ID 0) are dropped; <see cref="TaskQuests"/> sends them.
    /// </summary>
    public static void RepairLife(PlayerSave s)
    {
        s.Quests.RemoveAll(q => q.Id == 0 && q.Conds.Any(c => Idx.Value.LifeTask.ContainsKey(c.Id)));
        foreach (var (type, l) in s.Life)
        {
            var tasks = l.TaskDone.Where(x => Idx.Value.LifeTask.TryGetValue(x.Key, out var t) && t.Life == type && t.Level == l.Level).OrderBy(x => x.Key).ToList();
            if (l.Level <= 1 || tasks.Sum(x => (long)x.Value * Idx.Value.LifeTask[x.Key].Proficiency) <= l.Proficiency) continue;
            long rest = l.Proficiency;
            foreach (var (id, n) in tasks)
            {
                var each = Math.Max(1, Idx.Value.LifeTask[id].Proficiency);
                var keep = (uint)Math.Min(n, rest / each);
                l.TaskDone[id] = keep; rest -= (long)keep * each;
            }
            Log.Info($"生活スキル {type} Lv{l.Level} のミッションの回数を熟練度 {l.Proficiency} に合わせました");
        }
    }

    static int LevelRuleBreaks(uint charId, uint maxLevel)
    {
        var rule = GameData.Characters.TryGetValue((int)charId, out var cfg) ? cfg.RuleID : (int)charId;
        var rows = CharRules.Value.GetValueOrDefault(rule);
        return rows?.Count(r => r.TopMaxLevel <= maxLevel) ?? 0;
    }
    static readonly Lazy<Dictionary<int, List<M.CharacterLevelRuleInfo>>> CharRules = new(() =>
        GameData.LoadTable<M.AllCharacterDatas>("Character").LevelRule.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().LevelRuleInfo.ToList()));

    /// <summary>Absolute achievements: player level, character level / ascensions / star, items owned.</summary>
    public static void Refresh(PlayerSave s)
    {
        TrackSet(s, EAchieveCondition.PlayerLv, 0, s.Level);
        foreach (var c in s.Characters)
        {
            TrackSet(s, EAchieveCondition.CharacterLv, c.Id, c.Level);
            TrackSet(s, EAchieveCondition.CharacterLvBreak, c.Id, LevelRuleBreaks(c.Id, c.MaxLevel));
            TrackSet(s, EAchieveCondition.CharacterStar, c.Id, c.Star);
        }
        if (Idx.Value.ByType.TryGetValue((int)EAchieveCondition.GetItem, out var items))
            foreach (var id in items.SelectMany(a => a.Param).Distinct())
            {
                var n = s.Items.GetValueOrDefault((uint)id) + s.Weapons.Count(w => w.WeaponId == id) + s.Armors.Count(a => a.ArmorId == id) + s.Posters.Count(p => p.PosterId == id)
                    + (s.Outfits.Contains((uint)id) || s.Characters.Any(c => c.Id == id) ? 1 : 0);
                if (n > 0) TrackSet(s, EAchieveCondition.GetItem, (uint)id, n);
            }
    }

    static bool Reached(PlayerSave s, uint id) =>
        GameData.Achieves.TryGetValue((int)id, out var a) && s.AchieveCounts.GetValueOrDefault(id) >= Math.Max(1, a.CountParam);

    /// <summary>
    /// Grants a reward pool. The reward screen shows the response's items as "what was earned", so the response
    /// carries the amounts given (Grants.Shown) and only PackNotice the new totals (investigation 2026-12-03: the
    /// screen showed 無償晶石 x613600, the total owned).
    /// </summary>
    static Field.Grants GrantPool(PlayerSave s, int pool)
    {
        var g = new Field.Grants();
        if (pool != 0) foreach (var (id, n) in Field.Roll(s, pool)) Field.Give(s, id, n, g);
        return g;
    }

    static List<IMessage> WithPack(IMessage rsp, List<ItemDetail> changes) { var g = new Field.Grants(); g.Pack.AddRange(changes); return WithPack(rsp, g); }

    static List<IMessage> WithPack(IMessage rsp, Field.Grants g)
    {
        var o = new List<IMessage> { rsp };
        var pack = g.Pack.Where(x => x.MainItem?.ItemId != Account.ExpItem).ToList();
        if (pack.Count > 0) { var p = new PackNotice { Status = StatusCode.Ok }; p.Items.AddRange(pack); o.Add(p); }
        return o;
    }

    // ------------------------------------------------------------ achievement screen
    public static List<IMessage> GroupList(PlayerSave s)
    {
        var rsp = new GetAchieveGroupListRsp { Status = StatusCode.Ok };
        rsp.RewardedGroupIdLst.AddRange(s.RewardedAchieveGroups.OrderBy(x => x));
        return new() { rsp };
    }

    public static List<IMessage> OneGroup(PlayerSave s, GetAchieveOneGroupReq req)
    {
        Refresh(s);
        var info = new OneGroupAchieveInfo { GroupId = req.GroupId };
        var members = Idx.Value.GroupMembers.GetValueOrDefault(req.GroupId) ?? new();
        info.RewardedAchieveIdLst.AddRange(members.Where(s.RewardedAchieves.Contains));
        foreach (var id in members.Where(id => s.AchieveCounts.GetValueOrDefault(id) > 0))
            info.AchieveLst.Add(AchieveOne(s, id));
        foreach (var id in members.Where(id => Reached(s, id)))
        {
            // reached with ≤ 0.5.2.3, which kept no date (the screen showed 0001/01/01): the day of the first login since
            if (!s.AchieveFinished.TryGetValue(id, out var at)) s.AchieveFinished[id] = at = RealSec + Commerce.OffsetSeconds(s);
            info.FinishAchieveLst.Add(new FinishAchieveInfo { AchieveId = id, FinishTime = at });
        }
        return new() { new GetAchieveOneGroupRsp { Status = StatusCode.Ok, CurrentGroupAchieveInfo = info, IsReward = s.RewardedAchieveGroups.Contains(req.GroupId) } };
    }

    /// <summary>GetOneAchieveAwardReq: AchieveQuestGroup.RewardID once the count reaches CountParam.</summary>
    public static List<IMessage> OneAward(PlayerSave s, GetOneAchieveAwardReq req)
    {
        Refresh(s);
        if (!Idx.Value.Group.TryGetValue(req.AchieveId, out var g)) return new() { new GetOneAchieveAwardRsp { Status = StatusCode.CfgNotFound } };
        if (s.RewardedAchieves.Contains(req.AchieveId)) return new() { new GetOneAchieveAwardRsp { Status = StatusCode.RepeatGetReward } };
        if (!Reached(s, req.AchieveId)) return new() { new GetOneAchieveAwardRsp { Status = StatusCode.BadReq } };
        s.RewardedAchieves.Add(req.AchieveId);
        var got = GrantPool(s, g.Reward);
        var rsp = new GetOneAchieveAwardRsp { Status = StatusCode.Ok };
        rsp.Rewards.AddRange(got.Shown);
        Log.Info($"アチーブメント {req.AchieveId} の報酬を受取");
        return WithPack(rsp, got);
    }

    /// <summary>GetAchieveGroupAwardReq: AchieveQuest.RewardID of the group once every achievement in it was rewarded (estimate).</summary>
    public static List<IMessage> GroupAward(PlayerSave s, GetAchieveGroupAwardReq req)
    {
        var q = AchieveQuest.Value.AchieveQuest.Datas.FirstOrDefault(x => x.AchieveGroupID == req.GroupId);
        if (q == null) return new() { new GetAchieveGroupAwardRsp { Status = StatusCode.CfgNotFound } };
        if (s.RewardedAchieveGroups.Contains(req.GroupId)) return new() { new GetAchieveGroupAwardRsp { Status = StatusCode.RepeatGetReward } };
        var members = Idx.Value.GroupMembers.GetValueOrDefault(req.GroupId) ?? new();
        if (members.Count == 0 || !members.All(s.RewardedAchieves.Contains)) return new() { new GetAchieveGroupAwardRsp { Status = StatusCode.BadReq } };
        s.RewardedAchieveGroups.Add(req.GroupId);
        var got = GrantPool(s, q.RewardID);
        var rsp = new GetAchieveGroupAwardRsp { Status = StatusCode.Ok };
        rsp.Rewards.AddRange(got.Shown);
        return WithPack(rsp, got);
    }

    // ------------------------------------------------------------ life skills
    static int TypeOf(LifeType t) => (int)t;

    static IEnumerable<SingleLifeSkillInfo> Skills(PlayerSave s, int type)
    {
        foreach (var (id, k) in Life(s, type).Skills.Where(x => x.Value.Lv > 0).OrderBy(x => x.Key)) yield return SkillPb(s, id, k);
    }

    static long RealSec => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    static bool Studying(LifeSkillSave k) => k.Until != 0 && RealSec < k.Until;

    /// <summary>
    /// A skill as the live server sends it (recording 2026-12-03, 33200): while studying the level is still the OLD one
    /// and startStudyTime is set; when finished the new level with -1. The client takes the time left from the next level's
    /// NeedTime and its own clock (ProductionMakeSpellData.get_CD = start + NeedTime - now), so the start is sent on that
    /// clock: with a past period or channel date the time left was hundreds of days (不具合 2026-12-20).
    /// </summary>
    static SingleLifeSkillInfo SkillPb(PlayerSave s, uint id, LifeSkillSave k) => Studying(k)
        ? new() { SkillId = id, Lv = k.Lv - 1, StartStudyTime = k.Start + Commerce.OffsetSeconds(s) }
        : new() { SkillId = id, Lv = k.Lv, StartStudyTime = -1 };

    // ---- 「キャラ攻撃力+5 / HP+10 / 防御力+5」 of the skill texts: one ability item per level learned. The recorded bag
    // (2026-12-03: 130100105 ×20, 130100205 ×21, 130100310 ×25) is exactly the sum of the recorded skill levels.
    const uint AbilityAttack = 130100105, AbilityDefense = 130100205, AbilityHp = 130100310;
    static readonly Dictionary<(int Life, uint Skill), uint> AbilityOf = new()
    {
        [(1, 30100)] = AbilityAttack, [(1, 30200)] = AbilityHp, [(1, 30300)] = AbilityDefense, [(1, 30400)] = AbilityDefense, [(1, 30500)] = AbilityHp, [(1, 30600)] = AbilityHp,
        [(2, 30100)] = AbilityAttack, [(2, 30200)] = AbilityHp, [(2, 30300)] = AbilityDefense, [(2, 30400)] = AbilityAttack, [(2, 30500)] = AbilityHp, [(2, 30600)] = AbilityDefense,
        [(3, 34100)] = AbilityAttack, [(3, 34200)] = AbilityHp, [(3, 34300)] = AbilityDefense, [(3, 34400)] = AbilityDefense, [(3, 34500)] = AbilityHp,
        [(4, 35100)] = AbilityAttack, [(4, 35200)] = AbilityHp, [(4, 35300)] = AbilityDefense, [(4, 35400)] = AbilityDefense, [(4, 35500)] = AbilityHp,
        [(5, 33100)] = AbilityAttack, [(5, 33200)] = AbilityHp, [(5, 33300)] = AbilityAttack, [(5, 33400)] = AbilityHp, [(5, 33500)] = AbilityDefense,
    };

    /// <summary>The study of a level is over: its ability item. Adds the shown reward and the new total.</summary>
    static void GiveAbility(PlayerSave s, int type, uint skill, ICollection<ItemDetail> shown, ICollection<ItemDetail> pack)
    {
        if (!AbilityOf.TryGetValue((type, skill), out var item)) return;
        s.ObtainedIds.Add(item);
        s.Items[item] = s.Items.GetValueOrDefault(item) + 1;
        shown.Add(Account.BaseDetail(item, 1));
        pack.Add(Account.BaseDetail(item, s.Items[item]));
    }

    /// <summary>
    /// At log-in: studies that ended while away are closed, and the ability items are brought up to the levels learned
    /// (≤ 0.5.2.3 never gave them). They come only from the skills, so the count can be compared with the levels.
    /// </summary>
    public static void RestoreAbility(PlayerSave s)
    {
        var want = new Dictionary<uint, long>();
        foreach (var (type, l) in s.Life)
            foreach (var (id, k) in l.Skills)
            {
                if (k.Until != 0 && !Studying(k)) k.Until = 0;
                long lv = k.Until != 0 ? (long)k.Lv - 1 : k.Lv;
                if (lv > 0 && AbilityOf.TryGetValue((type, id), out var item)) want[item] = want.GetValueOrDefault(item) + lv;
            }
        foreach (var (item, n) in want)
        {
            var have = s.Items.GetValueOrDefault(item);
            if (have >= n) continue;
            s.Items[item] = n; s.ObtainedIds.Add(item);
            Log.Info($"生活スキルの能力アップ {GameData.ItemName((int)item)} を {have} → {n} に補正");
        }
    }

    /// <summary>
    /// Studies that just ended: LifeSkillLevelUpNotice (new level, the ability item) then its PackNotice, as recorded.
    /// When the clock sent to the game moved, the running studies are sent again on the new clock.
    /// </summary>
    static void StudyNotices(PlayerSave s, List<IMessage> last)
    {
        var n = new LifeSkillLevelUpNotice { Status = StatusCode.Ok };
        var pack = new List<ItemDetail>();
        foreach (var (type, l) in s.Life.OrderBy(x => x.Key))
        {
            var done = l.Skills.Where(x => x.Value.Until != 0 && !Studying(x.Value)).OrderBy(x => x.Key).ToList();
            if (done.Count == 0) continue;
            var ls = new LifeSkill { LifeType = (LifeType)type };
            foreach (var (id, k) in done)
            {
                k.Until = 0;
                ls.LifeSkillInfo.Add(SkillPb(s, id, k));
                GiveAbility(s, type, id, n.Items, pack);
                Log.Info($"生活スキル {type} の技能 {id} の習得が完了（Lv{k.Lv}）");
            }
            n.LifeSkills.Add(ls);
        }
        if (n.LifeSkills.Count > 0)
        {
            last.Add(n);
            if (pack.Count > 0) { var p = new PackNotice { Status = StatusCode.Ok }; p.Items.AddRange(pack); last.Add(p); }
        }
        var clock = Commerce.OffsetSeconds(s);
        if (s.SentClock is { } was && Math.Abs(was - clock) > 1)
        {
            foreach (var (type, l) in s.Life.Where(x => x.Value.Skills.Values.Any(Studying)).OrderBy(x => x.Key))
            {
                var r = new GetLifeSkillRsp { Status = StatusCode.Ok, LifeType = (LifeType)type };
                r.SkillInfo.AddRange(Skills(s, type));
                last.Add(r);
            }
            foreach (var b in new[] { Extras.LifeBuffs(s), Extras.GlobalBuffs(s) })
                if (b.BuffLst.Count > 0) last.Add(new PlayerBuffNotice { Status = StatusCode.Ok, PlayerBuffs = { b } });
        }
        s.SentClock = clock;
    }

    static LifeAchieve AchievePb(PlayerSave s, int type)
    {
        var la = new LifeAchieve { LifeType = (LifeType)type };
        var level = Math.Max(1, Life(s, type).Level);
        foreach (var id in (Idx.Value.LifeAchieves.GetValueOrDefault(type) ?? new()).Where(id => s.AchieveCounts.GetValueOrDefault(id) > 0).OrderBy(x => x))
            if (!Idx.Value.LifeTask.TryGetValue(id, out var t) || t.Level == level) la.LifeAchieve_.Add(AchieveOne(s, id)); // level tasks: the current level only
        la.RewardedLifeAchieveIdLst.AddRange(Life(s, type).Rewarded.OrderBy(x => x));
        return la;
    }

    static LifeBaseInfo BasePb(PlayerSave s, int type)
    {
        var l = Life(s, type);
        return new LifeBaseInfo { LifeType = (LifeType)type, Level = Math.Max(1, l.Level), ProficiencyValue = l.Proficiency };
    }

    /// <summary>Life skills (料理・釣り・制作・手芸・裁縫・採集): ProductionListSystem.OnGetLifeInfoRsp builds its models from this.</summary>
    public static List<IMessage> LifeInfo(PlayerSave s, GetLifeInfoReq req)
    {
        int t = TypeOf(req.LifeType);
        var skill = new LifeSkill { LifeType = req.LifeType };
        skill.LifeSkillInfo.AddRange(Skills(s, t));
        return new() { new GetLifeInfoRsp { Status = StatusCode.Ok, LifeBaseInfo = BasePb(s, t), LifeSkill = skill, LifeAchieve = AchievePb(s, t) } };
    }

    public static List<IMessage> GetLifeSkill(PlayerSave s, GetLifeSkillReq req)
    {
        var rsp = new GetLifeSkillRsp { Status = StatusCode.Ok, LifeType = req.LifeType };
        rsp.SkillInfo.AddRange(Skills(s, TypeOf(req.LifeType)));
        return new() { rsp };
    }

    public static List<IMessage> GetLifeAchieve(PlayerSave s, GetLifeAchieveReq req) =>
        new() { new GetLifeAchieveRsp { Status = StatusCode.Ok, LifeAchieve = AchievePb(s, TypeOf(req.LifeType)) } };

    /// <summary>LifeLeveUpReq: proficiency ≥ UpgradeLevelByProficiency and the level row's item cost.</summary>
    public static List<IMessage> LifeLevelUp(PlayerSave s, LifeLeveUpReq req)
    {
        int t = TypeOf(req.LifeType);
        if (!Lifes.Value.TryGetValue(t, out var d)) return new() { new LifeLeveUpRsp { Status = StatusCode.BadReq } };
        var l = Life(s, t);
        if (l.Level >= MaxLevel(d)) return new() { new LifeLeveUpRsp { Status = StatusCode.LifeMaxLv, LifeBaseInfo = BasePb(s, t) } };
        var row = LevelRow(d, l.Level);
        if (row == null) return new() { new LifeLeveUpRsp { Status = StatusCode.CfgNotFound, LifeBaseInfo = BasePb(s, t) } };
        var need = (uint)Int(row, "UpgradeLevelByProficiency");
        if (l.Proficiency < need) return new() { new LifeLeveUpRsp { Status = StatusCode.ProficiencyNotEnough, LifeBaseInfo = BasePb(s, t) } };
        var costId = (uint)Int(row, "UpLevelNeedItemID"); var costNum = Int(row, "UpLevelNeedItemCount");
        if (costId == 0) { costId = (uint)Int(row, "NeedItemID"); costNum = Int(row, "NeedItemCount"); }
        var changes = new List<ItemDetail>();
        if (costId != 0 && costNum > 0 && !Account.Consume(s, costId, costNum, changes))
            return new() { new LifeLeveUpRsp { Status = StatusCode.ItemNotEnough, LifeBaseInfo = BasePb(s, t) } };
        // the tasks of the new level start at 0 (recording 2026-12-02: 料理 Lv2 「失敗」 2/10 after 10/10 at Lv1). The notice
        // ends the old ones and opens the new ones.
        foreach (var r in new[] { row, LevelRow(d, l.Level + 1) })
            if (r != null) foreach (var (id, _, _) in Tasks(r)) if (Idx.Value.LifeTask.ContainsKey(id)) s.PendingLifeTasks.Add(id);
        l.Level++; l.Proficiency = 0; l.TaskDone.Clear(); l.TaskPart.Clear();
        Log.Info($"生活スキル {t} が Lv{l.Level} に上昇");
        return WithPack(new LifeLeveUpRsp { Status = StatusCode.Ok, LifeBaseInfo = BasePb(s, t) }, changes);
    }

    /// <summary>
    /// The effect of a learned life skill (XxxSpell level row of the learned level; a level still in study counts as the
    /// one below): (SpellParam1, SpellParam2), or (0, 0) when no learned skill of this life type has the effect.
    /// </summary>
    public static (float P1, float P2) SkillEffect(PlayerSave s, int life, ELifeSpellEffectType effect)
    {
        if (!Lifes.Value.TryGetValue(life, out var d) || s.Life.GetValueOrDefault(life) is not { } l) return (0, 0);
        foreach (var (id, k) in l.Skills)
        {
            var lv = Studying(k) ? (long)k.Lv - 1 : k.Lv;
            if (lv <= 0) continue;
            var spell = d.Spells.FirstOrDefault(r => Int(r, "ID") == id);
            var row = spell == null ? null : Rep(spell, n => n.EndsWith("SpellItems")).FirstOrDefault(r => Int(r, "Level") == lv);
            if (row == null || Int(row, "NewLifeSpellEffectType") != (int)effect) continue;
            return (Flt(row, "SpellParam1", "Param1"), Flt(row, "SpellParam2", "Param2"));
        }
        return (0, 0);
    }
    static float Flt(IMessage m, params string[] names)
    {
        foreach (var n in names) if (m.Descriptor.FindFieldByName(n)?.Accessor.GetValue(m) is { } v) return Convert.ToSingle(v);
        return 0;
    }

    static readonly Dictionary<int, EAchieveCondition> SkillLearned = new()
    {
        [1] = EAchieveCondition.AccumulativeCookingSkill01, [2] = EAchieveCondition.AccumulativeFishingSkill, [3] = EAchieveCondition.AccumulativeMakeSkill,
        [4] = EAchieveCondition.AccumulativeHandicraftSkill, [5] = EAchieveCondition.AccumulativeSpinSkill,
    };

    /// <summary>
    /// 即時完了: ClearCDByItemConfig 「102:5」 = 無償晶石 ×5 per minute left, rounded as the client's dialog does
    /// (UILifeInfoSystem.OnMakeSkillButton: (int)(seconds / 60 × 5 + 0.5)). ≤ 0.5.2.3 took nothing.
    /// </summary>
    static long AccelerateCost(long seconds) => seconds <= 0 ? 0 : (long)(seconds / 60f * GameData.ConfigItem("ClearCDByItemConfig", 102, 5).Item2 + 0.5f);

    /// <summary>
    /// LifeSkillLevelUpReq: XxxSpell level rows (Need…Level, NeedCurrency, Xxx NeedItem, NeedTime of study). The answer
    /// carries only that skill (recording 2026-12-03); isForceStudy finishes the running study for 無償晶石.
    /// </summary>
    public static List<IMessage> LifeSkillLevelUp(PlayerSave s, LifeSkillLevelUpReq req)
    {
        int t = TypeOf(req.LifeType);
        LifeSkillLevelUpRsp Rsp(StatusCode st) => new() { Status = st, IsForceStudy = req.IsForceStudy, LifeSkills = new LifeSkill { LifeType = req.LifeType, LifeSkillInfo = { Skills(s, t).Where(x => x.SkillId == req.SkillId) } } };
        if (!Lifes.Value.TryGetValue(t, out var d)) return new() { Rsp(StatusCode.BadReq) };
        var spell = d.Spells.FirstOrDefault(r => Int(r, "ID") == req.SkillId);
        if (spell == null) return new() { Rsp(StatusCode.PlayerLifeSkillNotExist) };
        var levels = Rep(spell, n => n.EndsWith("SpellItems")).ToList();
        var l = Life(s, t);
        if (!l.Skills.TryGetValue(req.SkillId, out var k)) l.Skills[req.SkillId] = k = new LifeSkillSave();
        var now = RealSec;
        if (Studying(k))
        {
            if (!req.IsForceStudy) return new() { Rsp(StatusCode.SkillAlreadyStudy) };
            var pay = AccelerateCost(k.Until - now);
            var paid = new List<ItemDetail>();
            if (!Account.Consume(s, Account.FreeCrystal, pay, paid)) return new() { Rsp(StatusCode.ItemNotEnough) };
            return Finish(paid, pay);
        }
        List<IMessage> Finish(List<ItemDetail> pack, long pay)
        {
            k.Until = 0;
            var r = Rsp(StatusCode.Ok);
            GiveAbility(s, t, req.SkillId, r.Items, pack);
            Log.Info($"生活スキル {t} の技能 {req.SkillId} を Lv{k.Lv} に（{(pay > 0 ? $"無償晶石 ×{pay} で" : "")}習得完了）");
            return WithPack(r, pack);
        }
        if (k.Until != 0) return new() { Rsp(StatusCode.SkillAlreadyStudy) }; // just ended: the notice follows this answer
        var row = levels.FirstOrDefault(r => Int(r, "Level") == k.Lv + 1);
        if (row == null) return new() { Rsp(StatusCode.LifeSkillMaxLv) };
        if (IntLike(row, n => n.StartsWith("Need") && n.EndsWith("Level")) > l.Level) return new() { Rsp(StatusCode.LifeLvNotEnough) };
        var costs = new List<(uint Id, long Num)> { ((uint)Int(row, "NeedCurrencyID"), Int(row, "NeedCurrencyCount")) };
        costs.AddRange(Rep(row, n => n.EndsWith("NeedItem")).Select(n => ((uint)Int(n, "NeedItemID"), Int(n, "NeedItemCount"))));
        var need = costs.Where(c => c.Id != 0 && c.Num > 0).GroupBy(c => c.Id).Select(g => (Id: g.Key, Num: g.Sum(x => x.Num))).ToList();
        var time = Int(row, "NeedTime");
        var force = req.IsForceStudy ? AccelerateCost(time) : 0;
        if (need.Any(c => Account.Payable(s, c.Id) < c.Num + (c.Id == Account.FreeCrystal ? force : 0))
            || force > 0 && Account.Payable(s, Account.FreeCrystal) < force) return new() { Rsp(StatusCode.ItemNotEnough) };
        var changes = new List<ItemDetail>();
        foreach (var c in need) Account.Consume(s, c.Id, c.Num, changes);
        Account.Consume(s, Account.FreeCrystal, force, changes);
        k.Lv++;
        k.Start = now; k.Until = req.IsForceStudy || time <= 0 ? 0 : now + time;
        if (SkillLearned.TryGetValue(t, out var cond)) Account.Progress(s, cond, 0); // 「スキルを1回学習する」 (counted when the study starts: estimate)
        if (k.Until == 0) return Finish(changes, force);
        Log.Info($"生活スキル {t} の技能 {req.SkillId} の Lv{k.Lv} を習得開始（{time} 秒）");
        return WithPack(Rsp(StatusCode.Ok), changes);
    }

    /// <summary>
    /// 生活図鑑 counts, per entry (recipe / product / fish / gathered item): the entry's achievements
    /// (XxxQuestRewards / XxxAchieveRewards: CookingNum01, MakeNum01, …, Param = the entry) grouped by that Param.
    /// </summary>
    static readonly Lazy<Dictionary<int, Dictionary<uint, List<M.AchieveConfigure>>>> BookEntries = new(() =>
        Lifes.Value.ToDictionary(x => x.Key, x => x.Value.Rewards.Keys
            .Select(id => GameData.Achieves.GetValueOrDefault((int)id))
            .Where(a => a != null && a.Param.Count > 0)
            .GroupBy(a => (uint)a!.Param[0])
            .ToDictionary(g => g.Key, g => g.Select(a => a!).ToList())));

    /// <summary>
    /// GetOneTypeLifePictorialBookCountReq (opening the 生活図鑑): how many times each entry was made / caught, as
    /// LifeAchieveCount {id = the entry (CookFood.ID = its item), count}. The book shows 「制作回数」 and the progress of the
    /// entry's achievements (お酢を5回加工 0/5 …) from this, and offers their rewards once reached. Recording 2026-12-03:
    /// only entries made at least once, the count stops at the last achievement's CountParam (80). ≤ 0.5.2 did not
    /// answer, so every entry showed 0 and no reward could be taken although the counts were kept (不具合 2026-12-15).
    /// </summary>
    public static List<IMessage> PictorialBookCount(PlayerSave s, GetOneTypeLifePictorialBookCountReq req)
    {
        var rsp = new GetOneTypeLifePictorialBookCountRsp { Status = StatusCode.Ok };
        foreach (var (entry, list) in (BookEntries.Value.GetValueOrDefault(TypeOf(req.LifeType)) ?? new()).OrderBy(x => x.Key))
        {
            var n = list.Max(a => s.AchieveCounts.GetValueOrDefault((uint)a.ID));
            if (n <= 0) continue;
            rsp.LifeAchieveCountLst.Add(new LifeAchieveCount { Id = entry, Count = (ulong)Math.Min(n, list.Max(a => Math.Max(1, a.CountParam))) });
        }
        return new() { rsp };
    }

    /// <summary>GetLifeAchievementRewardReq: the life tables' XxxAchieveRewards RewardID, once the achievement is reached.</summary>
    public static List<IMessage> LifeAchieveReward(PlayerSave s, GetLifeAchievementRewardReq req)
    {
        int t = TypeOf(req.LifeType);
        var l = Life(s, t);
        GetLifeAchievementRewardRsp Rsp(StatusCode st) { var r = new GetLifeAchievementRewardRsp { Status = st }; r.RewardedAchieveIds.AddRange(l.Rewarded.OrderBy(x => x)); return r; }
        if (!Lifes.Value.TryGetValue(t, out var d) || !d.Rewards.TryGetValue(req.AchieveId, out var pool)) return new() { Rsp(StatusCode.CfgNotFound) };
        if (l.Rewarded.Contains(req.AchieveId)) return new() { Rsp(StatusCode.RepeatGetReward) };
        if (!Reached(s, req.AchieveId)) return new() { Rsp(StatusCode.BadReq) };
        l.Rewarded.Add(req.AchieveId);
        var got = GrantPool(s, pool);
        var rsp = Rsp(StatusCode.Ok);
        rsp.Items.AddRange(got.Shown);
        return WithPack(rsp, got);
    }

    /// <summary>Copy life state from a recorded GetLifeInfoRsp; tasks already counted give no proficiency again.</summary>
    public static void SeedLife(PlayerSave s, GetLifeInfoRsp r)
    {
        int t = (int)(r.LifeBaseInfo?.LifeType ?? r.LifeSkill?.LifeType ?? LifeType.None);
        if (t == 0) return;
        var l = Life(s, t);
        if (r.LifeBaseInfo != null) { l.Level = Math.Max(1, r.LifeBaseInfo.Level); l.Proficiency = r.LifeBaseInfo.ProficiencyValue; }
        foreach (var k in r.LifeSkill?.LifeSkillInfo ?? new Google.Protobuf.Collections.RepeatedField<SingleLifeSkillInfo>())
        {
            // a running study is recorded with the old level and its start
            var sk = l.Skills[k.SkillId] = new LifeSkillSave { Lv = k.Lv, Start = k.StartStudyTime > 0 ? k.StartStudyTime : 0 };
            if (sk.Start == 0 || !Lifes.Value.TryGetValue(t, out var d) || d.Spells.FirstOrDefault(x => Int(x, "ID") == k.SkillId) is not { } spell) continue;
            if (Rep(spell, n => n.EndsWith("SpellItems")).FirstOrDefault(x => Int(x, "Level") == k.Lv + 1) is not { } next) continue;
            sk.Lv++; sk.Until = sk.Start + Int(next, "NeedTime");
        }
        foreach (var a in r.LifeAchieve?.LifeAchieve_ ?? new Google.Protobuf.Collections.RepeatedField<Achieve>())
        {
            s.AchieveCounts[a.AchieveId] = Math.Max(s.AchieveCounts.GetValueOrDefault(a.AchieveId), (long)a.Count);
        }
        foreach (var id in r.LifeAchieve?.RewardedLifeAchieveIdLst ?? new Google.Protobuf.Collections.RepeatedField<uint>()) l.Rewarded.Add(id);
    }

    /// <summary>Level task counts from the recorded quests (completeCount), after the levels are known.</summary>
    public static void SeedTasks(PlayerSave s, IEnumerable<Quest> quests)
    {
        foreach (var q in quests.Where(q => q.QuestId == 0))
            foreach (var c in q.Conditions)
                if (Idx.Value.LifeTask.TryGetValue(c.ConditionId, out var t) && Life(s, t.Life) is var l && t.Level == l.Level)
                    l.TaskDone[c.ConditionId] = t.Limit == 0 ? q.CompleteCount : Math.Min(t.Limit, q.CompleteCount);
    }

    public static void SeedGroup(PlayerSave s, GetAchieveOneGroupRsp r)
    {
        var g = r.CurrentGroupAchieveInfo; if (g == null) return;
        foreach (var a in g.AchieveLst) s.AchieveCounts[a.AchieveId] = Math.Max(s.AchieveCounts.GetValueOrDefault(a.AchieveId), (long)a.Count);
        foreach (var id in g.RewardedAchieveIdLst) s.RewardedAchieves.Add(id);
        foreach (var f in g.FinishAchieveLst) s.AchieveFinished.TryAdd(f.AchieveId, f.FinishTime);
        if (r.IsReward) s.RewardedAchieveGroups.Add(g.GroupId);
    }
}
