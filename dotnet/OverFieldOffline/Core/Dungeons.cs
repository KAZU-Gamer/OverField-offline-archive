using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

public sealed class AbyssDungeonSave
{
    public List<uint[]> Teams { get; set; } = new();
    /// <summary>Best (smallest) total consumeTime of a finished run, ms (AbyssDungeonInfo.finishTime).</summary>
    public uint FinishTime { get; set; }
    public uint Star { get; set; }
}

public sealed class AbyssSeasonSave
{
    /// <summary>By AbyssRankType: 0 BONUS_100 (dungeonInfo), 1 BONUS_50 (dungeonInfo_50), 2 BONUS_0 (dungeonInfo_0).</summary>
    public Dictionary<uint, AbyssDungeonSave> Dungeons { get; set; } = new();
    public Dictionary<uint, AbyssDungeonSave> Dungeons50 { get; set; } = new();
    public Dictionary<uint, AbyssDungeonSave> Dungeons0 { get; set; } = new();
}

public sealed class BossRushStageSave
{
    public ulong BestScore { get; set; }
    public bool Passed { get; set; }
    public ulong TotalDamage { get; set; }
    public long TotalConsumeMs { get; set; }
    public List<uint[]> Teams { get; set; } = new();
}

public sealed class BossRushSave
{
    public Dictionary<int, BossRushStageSave> Stages { get; set; } = new();
    public HashSet<uint> Rewarded { get; set; } = new();
}

/// <summary>
/// Dungeon side tasks, coins and rewards; the abyss (深淵); boss rush; small battle requests (recording 2026-12-03).
///  * Dungeon tasks (Dungeon.DengeonQuestID -> DungeonQuest groups): GetDungeonCoin (34) = coins collected,
///    DungeonKillMonest (42) = kills of Param[1], DungeonKillMonestType (41) = kills of Monster.NewTag Param[1],
///    OpenDungeonSpecialTypeTreasureBox (167) = dungeon chests opened. Each change is sent as AchieveNotice.
///    allTaskFinished = every Active group reached its CountParam; DungeonTaskFinishReward gives Dungeon.RewardID once.
///  * Abyss: seasons from Abyss.bytes (9000001 is permanent, the others by date). finishTime is the run's total
///    consumeTime (both halves of a double-team stage). The season achievements are id-0 quests (QuestNotice)
///    whose reward is taken with AbyssQuestRewardReq: DungeonPass (6), AbyssStar (58, stars of the season),
///    AbyssStageClear (59, stages cleared), AbyssTime (60, all stages cleared within Param ms in total).
/// </summary>
public static class Dungeons
{
    public const uint PermanentAbyss = 9000001;

    static readonly Lazy<Dictionary<uint, M.DungeonConfigure>> Cfg = new(() =>
        GameData.LoadTable<M.AllDungeonDatas>("Dungeon").Dungeon.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));
    static readonly Lazy<Dictionary<int, List<M.DungeonQuestGroupInfo>>> Tasks = new(() =>
        GameData.LoadTable<M.AllDungeonDatas>("Dungeon").DungeonQuest.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().DungeonQuestGroupInfo.ToList()));
    static readonly Lazy<Dictionary<uint, int>> MonsterTags = new(() =>
        GameData.LoadTable<M.AllMonsterDatas>("Monster").MonsterCharacterData.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First().NewTag));

    // ------------------------------------------------------------ dungeon tasks
    static IEnumerable<(M.DungeonQuestGroupInfo G, M.AchieveConfigure A)> TaskDefs(uint dungeon)
    {
        if (!Cfg.Value.TryGetValue(dungeon, out var c) || c.DengeonQuestID == 0 || !Tasks.Value.TryGetValue(c.DengeonQuestID, out var gs)) yield break;
        foreach (var g in gs)
            if (GameData.Achieves.TryGetValue(g.AchieveConditionID, out var a)) yield return (g, a);
    }

    /// <summary>Tasks of a dungeon reached, all 4 rows (ManualListRsp.dungeonTaskFinishNum: 4 for a fully done 異変フィールド in
    /// the recordings, also where one row is not Active).</summary>
    public static uint TasksDone(uint dungeon, DungeonSave d) =>
        (uint)TaskDefs(dungeon).Count(x => d.Tasks.GetValueOrDefault((uint)x.A.ID) >= Math.Max(1, x.A.CountParam));

    public static bool AllTasksDone(uint dungeon, DungeonSave d)
    {
        var defs = TaskDefs(dungeon).Where(x => x.G.Active).ToList();
        return defs.Count > 0 && defs.All(x => d.Tasks.GetValueOrDefault((uint)x.A.ID) >= Math.Max(1, x.A.CountParam));
    }

    /// <summary>Update the task counters of the current dungeon; returns an AchieveNotice of the changed ones.</summary>
    static IEnumerable<IMessage> Track(PlayerSave s, Func<M.AchieveConfigure, uint?> value)
    {
        if (s.DungeonId == 0 || !s.Field.Dungeons.TryGetValue(s.DungeonId, out var d)) yield break;
        var n = new AchieveNotice { Status = StatusCode.Ok };
        foreach (var (_, a) in TaskDefs(s.DungeonId))
        {
            if (value(a) is not { } v) continue;
            v = Math.Min(v, (uint)Math.Max(1, a.CountParam));
            var old = d.Tasks.GetValueOrDefault((uint)a.ID);
            if (v <= old) continue;
            d.Tasks[(uint)a.ID] = v;
            n.Achieves.Add(new Achieve { AchieveId = (uint)a.ID, Count = v });
        }
        if (n.Achieves.Count > 0) yield return n;
    }

    static uint Count(PlayerSave s, M.AchieveConfigure a) => s.Field.Dungeons[s.DungeonId].Tasks.GetValueOrDefault((uint)a.ID);

    public static List<IMessage> CollectCoin(PlayerSave s, CollectCoinReq req)
    {
        if (s.DungeonId == 0 || !s.Field.Dungeons.TryGetValue(s.DungeonId, out var d))
            return new() { new CollectCoinRsp { Status = StatusCode.PlayerNotInDungeon } };
        var g = new Field.Grants();
        if (!d.Coins.Contains(req.CoinIndex))
        {
            d.Coins.Add(req.CoinIndex);
            Field.Give(s, 106, 1, g);
            Log.Info($"ダンジョン {s.DungeonId} のコイン #{req.CoinIndex} を取得（{d.Coins.Count} 枚目）");
        }
        var rsp = new CollectCoinRsp { Status = StatusCode.Ok, CoinIndex = req.CoinIndex };
        rsp.Rewards.AddRange(g.Shown);
        var o = Field.WithPack(rsp, g, s);
        o.AddRange(Track(s, a => a.NewAchieveCondition == (int)EAchieveCondition.GetDungeonCoin ? (uint)d.Coins.Count : null));
        return o;
    }

    public static IEnumerable<IMessage> OnKill(PlayerSave s, MonsterDeadReq req)
    {
        if (s.DungeonId == 0 || !s.Field.Dungeons.TryGetValue(s.DungeonId, out var d)) return Enumerable.Empty<IMessage>();
        if (!d.Monsters.Contains(req.MonsterIndex)) d.Monsters.Add(req.MonsterIndex);
        var tag = MonsterTags.Value.GetValueOrDefault(req.MonsterId);
        return Track(s, a =>
            a.NewAchieveCondition == (int)EAchieveCondition.DungeonKillMonest && a.Param.Count > 1 && a.Param[1] == req.MonsterId ? Count(s, a) + 1
            : a.NewAchieveCondition == (int)EAchieveCondition.DungeonKillMonestType && a.Param.Count > 1 && a.Param[1] == tag && tag != 0 ? Count(s, a) + 1
            : null).ToList();
    }

    /// <summary>
    /// Whether the hidden chest was opened: its chest index (Field.SecretBoxIndex) among the opened ones. Saves
    /// written before 2026-12-05 marked index 0 instead, so this is recomputed from the opened chests; a dungeon
    /// known only from a recording (no chest opened here) keeps the recorded flag.
    /// </summary>
    public static bool SecretOpened(uint dungeon, DungeonSave d) =>
        Field.SecretBoxIndex(dungeon) is { } i && d.Boxes.Count > 0 ? d.Boxes.Contains(i) : d.SecretBox;

    /// <summary>A dungeon chest was opened.</summary>
    public static IEnumerable<IMessage> OnBox(PlayerSave s, uint index)
    {
        if (s.DungeonId == 0 || !s.Field.Dungeons.TryGetValue(s.DungeonId, out var d) || !d.Boxes.Add(index)) return Enumerable.Empty<IMessage>();
        d.SecretBox = SecretOpened(s.DungeonId, d) || (Field.SecretBoxIndex(s.DungeonId) == null && index == 0);
        // 「ボス以外の箱を開ける」: Achieve.Param = [dungeon, chest reward type 1]. Type 1 = the normal and the red hidden
        // chests (11101 needs 5 = 4 normal + the hidden one; 110 of the 112 tasks equal their type-1 chests), not the boss
        // chest (type 2) or type 4. Before the fix every chest counted, the boss chest too (不具合 2026-12-11)
        uint dungeon = s.DungeonId;
        return Track(s, a => a.NewAchieveCondition == (int)EAchieveCondition.OpenDungeonSpecialTypeTreasureBox
            ? (uint)Math.Min(Math.Max(1, a.CountParam), d.Boxes.Count(i => a.Param.Count < 2 || Field.DungeonBoxRewardType(dungeon, i) == a.Param[1]))
            : null).ToList();
    }

    public static List<IMessage> View(PlayerSave s, DungeonViewReq req)
    {
        var rsp = new DungeonViewRsp { Status = StatusCode.Ok };
        if (!s.Field.Dungeons.TryGetValue(req.DungeonId, out var d)) { rsp.DungeonData = new DungeonData { DungeonId = req.DungeonId }; return new() { rsp }; }
        rsp.DungeonData = World.DungeonPb(req.DungeonId, d);
        rsp.DungeonData.AllTaskFinished = AllTasksDone(req.DungeonId, d);
        foreach (var (_, a) in TaskDefs(req.DungeonId))
            if (d.Tasks.TryGetValue((uint)a.ID, out var c) && c > 0) rsp.TaskDataLst.Add(new Achieve { AchieveId = (uint)a.ID, Count = c });
        return new() { rsp };
    }

    public static List<IMessage> TaskFinishReward(PlayerSave s, DungeonTaskFinishRewardReq req)
    {
        if (!Cfg.Value.TryGetValue(req.DungeonId, out var c)) return new() { new DungeonTaskFinishRewardRsp { Status = StatusCode.CfgNotFound } };
        if (!s.Field.Dungeons.TryGetValue(req.DungeonId, out var d) || !AllTasksDone(req.DungeonId, d))
            return new() { new DungeonTaskFinishRewardRsp { Status = StatusCode.NotFinishAllTask } };
        if (d.TaskRewarded) return new() { new DungeonTaskFinishRewardRsp { Status = StatusCode.AlreadyGotReward } };
        d.TaskRewarded = true;
        var g = new Field.Grants();
        foreach (var (id, n) in Field.Roll(s, c.RewardID)) Field.Give(s, id, n, g);
        Log.Info($"ダンジョン {req.DungeonId} の任務報酬を受取");
        var rsp = new DungeonTaskFinishRewardRsp { Status = StatusCode.Ok };
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }

    public static List<IMessage> StarReward(PlayerSave s, DungeonStarRewardReq req)
    {
        if (!Cfg.Value.TryGetValue(req.DungeonId, out var c) || c.StarRewardID == 0) return new() { new DungeonStarRewardRsp { Status = StatusCode.DungeonCantReward } };
        if (!s.Field.Dungeons.TryGetValue(req.DungeonId, out var d) || d.Star < 3) return new() { new DungeonStarRewardRsp { Status = StatusCode.DungeonCantReward } };
        if (d.StarRewarded) return new() { new DungeonStarRewardRsp { Status = StatusCode.AlreadyGotReward } };
        d.StarRewarded = true;
        var g = new Field.Grants();
        foreach (var (id, n) in Field.Roll(s, c.StarRewardID)) Field.Give(s, id, n, g);
        var rsp = new DungeonStarRewardRsp { Status = StatusCode.Ok };
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }

    public const uint MultiplierMsgId = 2;
    const uint MaxMultiplier = 10;

    /// <summary>
    /// 訓練項目の倍率 ×2 / ×3 (GenericGameAReq 2, params [dungeon, N]). The client (UIMissionCardSystem.OnSelectDungeon)
    /// checks ItemNum × N of the cost item and sends this only when N is not 1, then enters the dungeon. ≤ 0.5.2 gave the
    /// generic OK and kept nothing, so the run cost and gave one time only (不具合 2026-12-14).
    /// </summary>
    public static List<IMessage> SetMultiplier(PlayerSave s, GenericGameAReq q)
    {
        var rsp = new GenericGameARsp { Status = StatusCode.Ok, GenericMsgId = q.GenericMsgId };
        uint dungeon = q.Params.Count > 0 ? (uint)q.Params[0].IntValue : 0, n = q.Params.Count > 1 ? (uint)q.Params[1].IntValue : 1;
        if (!Cfg.Value.ContainsKey(dungeon) || n == 0) { rsp.Status = StatusCode.BadReq; return new() { rsp }; }
        s.Ext.MultDungeon = dungeon; s.Ext.MultPending = Math.Min(n, MaxMultiplier);
        Log.Info($"ダンジョン {dungeon} の倍率 ×{s.Ext.MultPending}");
        return new() { rsp };
    }

    /// <summary>Entering a dungeon: the multiplier chosen for it applies, otherwise ×1 (no request is sent for ×1).</summary>
    public static void TakeMultiplier(PlayerSave s, uint dungeon)
    {
        s.Ext.MultActive = s.Ext.MultDungeon == dungeon && s.Ext.MultPending > 1 ? s.Ext.MultPending : 1;
        s.Ext.MultPending = 0; s.Ext.MultDungeon = 0;
    }

    /// <summary>The multiplier of the run in the current dungeon (訓練項目の報酬箱).</summary>
    public static uint Multiplier(PlayerSave s) => s.DungeonId != 0 && Field.PaidChest(s.DungeonId) != null ? Math.Max(1, s.Ext.MultActive) : 1;

    /// <summary>
    /// Sweep (掃討 / クイッククリア) of a cleared IsCanSweep dungeon: pays ItemID × ItemNum and gives what a cleared run's
    /// chest gives. The 142 training rows (paid chest) show their rewards through ShowRewardID (Manual.ManualShowReward)
    /// only: as a reward pool it is unknown (112 rows) or 999999999 (30 rows, Roll gives nothing), so ≤ 0.5.2 took the
    /// stamina and gave nothing (不具合 2026-12-14). Now the chest contents (Field.TrainingContents); the cost is checked
    /// before anything changes, and a row with nothing to give fails without paying. A multiplier chosen for the dungeon
    /// (GenericGameAReq 2) applies once.
    /// </summary>
    public static List<IMessage> Sweep(PlayerSave s, DungeonSweepReq req)
    {
        if (!Cfg.Value.TryGetValue(req.DungeonId, out var c) || !c.IsCanSweep) return new() { new DungeonSweepRsp { Status = StatusCode.CfgNotFound } };
        if (!s.Field.Dungeons.TryGetValue(req.DungeonId, out var d) || d.Finish == 0) return new() { new DungeonSweepRsp { Status = StatusCode.DungeonUnlock } };
        uint mult = s.Ext.MultDungeon == req.DungeonId && s.Ext.MultPending > 1 ? s.Ext.MultPending : 1;
        var items = new List<ItemCount>();
        bool training = Field.PaidChest(req.DungeonId) != null;
        for (int i = 0; i < mult; i++)
        {
            if (training) using (DropRoll.Sweeping(req.DungeonId)) items.AddRange(DropRoll.Apply(s, Field.TrainingContents(s, c.ShowRewardID)));
            else foreach (var (id, n) in Field.Roll(s, c.ShowRewardID != 0 ? c.ShowRewardID : c.RewardID)) items.Add(new ItemCount { Id = id, Num = n });
        }
        if (items.Count == 0)
        {
            Log.Warn($"ダンジョン {req.DungeonId} の掃討：報酬の設定が見つからないため、消費せずに中止しました");
            return new() { new DungeonSweepRsp { Status = StatusCode.CfgNotFound } };
        }
        var changes = new List<ItemDetail>();
        if (c.ItemID != 0)
        {
            Activities.RegenVitality(s, changes);
            if (!Account.Consume(s, (uint)c.ItemID, Math.Max(1, c.ItemNum) * mult, changes)) return new() { new DungeonSweepRsp { Status = StatusCode.ItemNotEnough } };
        }
        if (mult > 1) { s.Ext.MultPending = 0; s.Ext.MultDungeon = 0; }
        var g = new Field.Grants();
        g.Pack.AddRange(changes);
        foreach (var it in items) Field.Give(s, it, g);
        d.Finish += mult;
        var quests = new List<QuestSave>();
        for (int i = 0; i < mult; i++) quests.AddRange(Account.Progress(s, EAchieveCondition.DungeonPass, req.DungeonId, requireParam: true));
        Log.Info($"ダンジョン {req.DungeonId} を掃討{(mult > 1 ? $"（×{mult}）" : "")}：{string.Join("、", items.Select(r => $"{GameData.ItemName((int)r.Id)}×{r.Num}"))}");
        var rsp = new DungeonSweepRsp { Status = StatusCode.Ok };
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s, quests.Distinct());
    }

    /// <summary>Play the current (or last) dungeon again without leaving.</summary>
    public static List<IMessage> RepeatEnter(PlayerSave s, DungeonRepeatEnterReq req)
    {
        var id = s.DungeonId != 0 ? s.DungeonId : s.LastDungeonId;
        if (id == 0) return new() { new DungeonRepeatEnterRsp { Status = StatusCode.PlayerNotInDungeon } };
        s.Field.Dungeons.TryGetValue(id, out var prev);
        var enter = World.DungeonEnter(s, new DungeonEnterReq { DungeonId = id, Char1 = req.Char1, Char2 = req.Char2, Char3 = req.Char3, Pos = Account.ToPb(prev?.Pos), Rot = Account.ToPb(prev?.Rot) });
        var e = (DungeonEnterRsp)enter[0];
        var rsp = new DungeonRepeatEnterRsp { Status = e.Status, Team = e.Team, DungeonData = e.DungeonData, CurrentGatherGroupId = e.CurrentGatherGroupId };
        rsp.UpdateItem.AddRange(e.UpdateItem); rsp.TreasureBoxes.AddRange(e.TreasureBoxes); rsp.GatherLimits.AddRange(e.GatherLimits);
        return new() { rsp };
    }

    /// <summary>Recorded DungeonViewRsp (state, coins, monsters, task counters) and taken task rewards.</summary>
    public static void Seed(PlayerSave s, DungeonViewRsp r, bool taskRewarded)
    {
        var dd = r.DungeonData;
        if (dd == null || dd.DungeonId == 0 || dd.EnterTimes == 0) return;
        var d = s.Field.Dungeons.TryGetValue(dd.DungeonId, out var x) ? x : s.Field.Dungeons[dd.DungeonId] = new DungeonSave();
        d.Enter = Math.Max(d.Enter, dd.EnterTimes); d.Exit = Math.Max(d.Exit, dd.ExitTimes); d.Finish = Math.Max(d.Finish, dd.FinishTimes);
        d.FinishedRun = d.Enter;
        if (dd.LastFinishTime > 0) d.LastConsumeMs = dd.LastFinishTime;
        d.LastEnterMs = Math.Max(d.LastEnterMs, dd.LastEnterTime * 1000);
        foreach (var c in dd.Coins) if (!d.Coins.Contains(c)) d.Coins.Add(c);
        foreach (var m in dd.Monsters) if (!d.Monsters.Contains(m)) d.Monsters.Add(m);
        d.SecretBox |= dd.IsOpenSecretBox;
        if (dd.Char1 != 0) d.Chars = new[] { dd.Char1, dd.Char2, dd.Char3 };
        if (dd.Pos != null) d.Pos = Account.FromPb(dd.Pos);
        if (dd.Rot != null) d.Rot = Account.FromPb(dd.Rot);
        foreach (var a in r.TaskDataLst) d.Tasks[a.AchieveId] = Math.Max(d.Tasks.GetValueOrDefault(a.AchieveId), (uint)a.Count);
        d.TaskRewarded |= taskRewarded;
        if (Cfg.Value.TryGetValue(dd.DungeonId, out var c2) && d.LastConsumeMs > 0)
            d.Star = Math.Max(d.Star, Field.Stars(c2.StarTimer1, c2.StarTimer2, c2.StarTimer3, (ulong)d.LastConsumeMs));
    }

    // ------------------------------------------------------------ abyss
    sealed record AbyssSeason(uint Id, DateTime? Start, DateTime? End, List<M.AbyssStageGroupInfo> Stages, List<M.SeasonAchieveGroupInfo> Achieves);

    static readonly Lazy<Dictionary<uint, AbyssSeason>> Seasons = new(() =>
    {
        var t = GameData.LoadTable<M.AllAbyssDatas>("Abyss");
        var st = t.AbyssStage.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().AbyssStageGroupInfo.ToList());
        var ach = t.SeasonAchieve.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().SeasonAchieveGroupInfo.ToList());
        return t.AbyssSeason.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g =>
        {
            var x = g.First();
            return new AbyssSeason((uint)x.ID, GameData.ParseTime(x.StartTime), GameData.ParseTime(x.EndTime),
                st.GetValueOrDefault(x.SeasonStage) ?? new(), ach.GetValueOrDefault(x.SeasonAchieve) ?? new());
        });
    });
    static readonly Lazy<Dictionary<uint, uint>> SeasonOfDungeon = new(() =>
    {
        var d = new Dictionary<uint, uint>();
        foreach (var se in Seasons.Value.Values) foreach (var g in se.Stages) d.TryAdd((uint)g.DungeonID, se.Id);
        return d;
    });
    static readonly Lazy<Dictionary<uint, (uint Season, int Reward)>> SeasonOfAchieve = new(() =>
    {
        var d = new Dictionary<uint, (uint, int)>();
        foreach (var se in Seasons.Value.Values) foreach (var a in se.Achieves) d.TryAdd((uint)a.AchieveID, (se.Id, a.RewardID));
        return d;
    });

    public static bool IsAbyss(uint dungeon) => SeasonOfDungeon.Value.ContainsKey(dungeon);

    /// <summary>The dated season the game clock is in (0 = none).</summary>
    public static uint CurrentSeason(PlayerSave s)
    {
        var now = Commerce.Now(s);
        return Seasons.Value.Values.Where(x => x.Start is { } a && x.End is { } b && a <= now && now < b).Select(x => x.Id).FirstOrDefault();
    }

    static Dictionary<uint, AbyssDungeonSave> Map(AbyssSeasonSave ss, AbyssRankType t) =>
        t == AbyssRankType.Bonus50 ? ss.Dungeons50 : t == AbyssRankType.Bonus0 ? ss.Dungeons0 : ss.Dungeons;

    static AbyssDungeonSave Rec(PlayerSave s, uint dungeon, AbyssRankType t)
    {
        var season = SeasonOfDungeon.Value.GetValueOrDefault(dungeon);
        if (!s.Abyss.TryGetValue(season, out var ss)) s.Abyss[season] = ss = new AbyssSeasonSave();
        var m = Map(ss, t);
        if (!m.TryGetValue(dungeon, out var r)) m[dungeon] = r = new AbyssDungeonSave();
        return r;
    }

    static Team TeamPb(uint[] t) => new() { Char1 = t.ElementAtOrDefault(0), Char2 = t.ElementAtOrDefault(1), Char3 = t.ElementAtOrDefault(2) };

    static AbyssSeasonInfo SeasonPb(uint id, AbyssSeasonSave ss)
    {
        var o = new AbyssSeasonInfo { SeasonId = id };
        void Fill(Google.Protobuf.Collections.MapField<uint, AbyssDungeonInfo> dst, Dictionary<uint, AbyssDungeonSave> src)
        {
            foreach (var (did, r) in src.Where(x => x.Value.FinishTime > 0).OrderBy(x => x.Key))
            {
                var i = new AbyssDungeonInfo { DungeonId = did, FinishTime = r.FinishTime };
                i.AbyssTeams.AddRange(r.Teams.Select(TeamPb));
                dst[did] = i;
            }
        }
        Fill(o.DungeonInfo, ss.Dungeons); Fill(o.DungeonInfo50, ss.Dungeons50); Fill(o.DungeonInfo0, ss.Dungeons0);
        return o;
    }

    public static List<IMessage> AbyssInfo(PlayerSave s)
    {
        var cur = CurrentSeason(s);
        var info = new AbyssInfo();
        foreach (var (id, ss) in s.Abyss.OrderBy(x => x.Key))
        {
            var p = SeasonPb(id, ss);
            if (p.DungeonInfo.Count + p.DungeonInfo50.Count + p.DungeonInfo0.Count > 0) info.SeasonInfo[id] = p;
        }
        if (cur != 0 && !info.SeasonInfo.ContainsKey(cur)) info.SeasonInfo[cur] = new AbyssSeasonInfo();
        var o = new List<IMessage> { new AbyssInfoRsp { Status = StatusCode.Ok, AbyssInfo = info, InProgressSeasonId = cur } };
        var changed = SyncQuests(s);
        if (changed.Count > 0) { var n = new QuestNotice { Status = StatusCode.Ok }; foreach (var q in changed) n.Quests.Add(Account.QuestPb(q)); o.Add(n); }
        return o;
    }

    public static List<IMessage> TeamUpdate(PlayerSave s, AbyssTeamUpdateReq req)
    {
        if (!IsAbyss(req.DungeonId)) return new() { new AbyssTeamUpdateRsp { Status = StatusCode.CfgNotFound } };
        var r = Rec(s, req.DungeonId, req.BonusType);
        while (r.Teams.Count <= req.TeamIndex) r.Teams.Add(new uint[3]);
        var t = req.AbyssTeam ?? new Team();
        r.Teams[(int)req.TeamIndex] = new[] { t.Char1, t.Char2, t.Char3 };
        return new() { new AbyssTeamUpdateRsp { Status = StatusCode.Ok } };
    }

    /// <summary>Second half of a double-team stage: the second saved team takes the field.</summary>
    public static List<IMessage> TeamSwitch(PlayerSave s, AbyssTeamSwitchReq req)
    {
        if (s.DungeonId == 0 || !IsAbyss(s.DungeonId)) return new() { new AbyssTeamSwitchRsp { Status = StatusCode.PlayerNotInDungeon } };
        var r = Rec(s, s.DungeonId, req.BonusType);
        s.AbyssHalf = 1;
        var t = r.Teams.ElementAtOrDefault(1) ?? new uint[3];
        return new() { new AbyssTeamSwitchRsp { Status = StatusCode.Ok, Team = new SceneTeam { Char1 = Account.SceneChar(s, t[0]), Char2 = Account.SceneChar(s, t[1]), Char3 = Account.SceneChar(s, t[2]) } } };
    }

    /// <summary>DungeonFinish of an abyss stage: best time, stars and the season quests.</summary>
    public static IEnumerable<QuestSave> OnFinish(PlayerSave s, uint dungeon, DungeonSave d)
    {
        if (!IsAbyss(dungeon) || d.LastConsumeMs <= 0) return Enumerable.Empty<QuestSave>();
        var r = Rec(s, dungeon, s.AbyssBonus);
        var t = (uint)Math.Min(uint.MaxValue, d.LastConsumeMs);
        if (r.FinishTime == 0 || t < r.FinishTime) r.FinishTime = t;
        if (r.Teams.Count == 0 && d.Chars != null) r.Teams.Add(d.Chars.ToArray());
        if (Cfg.Value.TryGetValue(dungeon, out var c)) r.Star = Math.Max(r.Star, Field.Stars(c.StarTimer1, c.StarTimer2, c.StarTimer3, t));
        Log.Info($"深淵 {dungeon} クリア：{t / 1000.0:0.0} 秒、星 {r.Star}");
        BattlePass.OnEvent(s, EAchieveCondition.AbyssStar, 0, 1); // 通行証「任意の深淵ステージをクリアする」(the abyss quests use absolute counts)
        return SyncQuests(s);
    }

    /// <summary>Season achievements of the permanent and the current season as id-0 quests; absolute progress.</summary>
    public static List<QuestSave> SyncQuests(PlayerSave s)
    {
        var changed = new List<QuestSave>();
        var seasons = new[] { PermanentAbyss, CurrentSeason(s) }.Where(x => x != 0 && Seasons.Value.ContainsKey(x)).Distinct();
        foreach (var sid in seasons)
        {
            var se = Seasons.Value[sid];
            s.Abyss.TryGetValue(sid, out var ss);
            var recs = (ss?.Dungeons ?? new()).Concat(ss?.Dungeons50 ?? new()).Concat(ss?.Dungeons0 ?? new())
                .GroupBy(x => x.Key).ToDictionary(g => g.Key, g => (Star: g.Max(x => x.Value.Star), Time: g.Where(x => x.Value.FinishTime > 0).Select(x => x.Value.FinishTime).DefaultIfEmpty(0u).Min()));
            var normal = se.Stages.Where(x => !x.IsChallengeDungeon).Select(x => (uint)x.DungeonID).ToList();
            foreach (var ag in se.Achieves)
            {
                if (!GameData.Achieves.TryGetValue(ag.AchieveID, out var a)) continue;
                var q = s.Quests.FirstOrDefault(x => x.Conds.Any(c => c.Id == (uint)a.ID));
                bool added = false;
                if (q == null)
                {
                    q = new QuestSave { Id = 0, Status = (int)QuestStatus.InProgress, Conds = { new CondSave { Id = (uint)a.ID, Status = (int)QuestStatus.InProgress } } };
                    s.Quests.Add(q); added = true;
                }
                var cond = q.Conds.First(c => c.Id == (uint)a.ID);
                if (q.Status != (int)QuestStatus.InProgress || cond.Status != (int)QuestStatus.InProgress) { if (added) changed.Add(q); continue; }
                long v = (EAchieveCondition)a.NewAchieveCondition switch
                {
                    EAchieveCondition.DungeonPass => a.Param.Count > 0 && s.Field.Dungeons.TryGetValue((uint)a.Param[0], out var dd) && dd.Finish > 0 ? 1 : 0,
                    EAchieveCondition.AbyssStar => recs.Values.Sum(x => (long)x.Star),
                    EAchieveCondition.AbyssStageClear => normal.Count(x => recs.TryGetValue(x, out var r) && r.Time > 0),
                    EAchieveCondition.AbyssTime => normal.Count > 0 && normal.All(x => recs.TryGetValue(x, out var r) && r.Time > 0)
                        && normal.Sum(x => (long)recs[x].Time) <= (a.Param.Count > 0 ? a.Param[0] : long.MaxValue) ? 1 : 0,
                    _ => cond.Progress,
                };
                var need = Math.Max(1, a.CountParam);
                var nv = (uint)Math.Min(v, need);
                if (nv != cond.Progress || added)
                {
                    cond.Progress = nv;
                    if (nv >= need) { cond.Status = (int)QuestStatus.Finish; q.Status = (int)QuestStatus.Completed; }
                    changed.Add(q);
                }
            }
        }
        return changed;
    }

    public static List<IMessage> AbyssQuestReward(PlayerSave s, AbyssQuestRewardReq req)
    {
        SyncQuests(s);
        if (!SeasonOfAchieve.Value.TryGetValue(req.ConditionId, out var sa)) return new() { new AbyssQuestRewardRsp { Status = StatusCode.CfgNotFound } };
        var q = s.Quests.FirstOrDefault(x => x.Conds.Any(c => c.Id == req.ConditionId));
        if (q == null || q.Status == (int)QuestStatus.InProgress) return new() { new AbyssQuestRewardRsp { Status = StatusCode.QuestNotFinish } };
        if (q.Status == (int)QuestStatus.Finish) return new() { new AbyssQuestRewardRsp { Status = StatusCode.AlreadyGotReward } };
        q.Status = (int)QuestStatus.Finish;
        var g = new Field.Grants();
        foreach (var (id, n) in Field.Roll(s, sa.Reward)) Field.Give(s, id, n, g);
        Log.Info($"深淵の報酬 {req.ConditionId} を受取");
        var rsp = new AbyssQuestRewardRsp { Status = StatusCode.Ok };
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }

    static PlayerBriefInfo Self(PlayerSave s) => new()
    {
        PlayerId = s.UserId, NickName = s.Name ?? "", Level = s.Level, Head = s.Head ?? 0, PlayerLabel = s.PlayerLabel != 0 ? s.PlayerLabel : s.UserId,
    };

    /// <summary>No other players offline: the ranking has the player alone (when a time exists).</summary>
    public static List<IMessage> AllServerRank(PlayerSave s, AbyssAllServerRankReq req)
    {
        var rsp = new AbyssAllServerRankRsp { Status = StatusCode.Ok };
        if (s.Abyss.TryGetValue(req.SeasonId, out var ss))
        {
            var m = Map(ss, req.BonusType);
            var st = Seasons.Value.GetValueOrDefault(req.SeasonId)?.Stages.Select(x => (uint)x.DungeonID).ToList() ?? new();
            if (st.Count > 0 && st.All(x => m.TryGetValue(x, out var r) && r.FinishTime > 0))
                rsp.RankList.Add(new AbyssAllServerRankInfo { SeasonId = req.SeasonId, TotalTime = (uint)st.Sum(x => (long)m[x].FinishTime), PlayerInfo = Self(s) });
        }
        return new() { rsp };
    }

    public static List<IMessage> FriendRank(PlayerSave s, AbyssFriendRankReq req)
    {
        var rsp = new AbyssFriendRankRsp { Status = StatusCode.Ok };
        if (s.Abyss.TryGetValue(req.SeasonId, out var ss)) rsp.RankList.Add(new AbyssFriendRankInfo { PlayerInfo = Self(s), AbyssInfo = SeasonPb(req.SeasonId, ss) });
        return new() { rsp };
    }

    public static void SeedAbyss(PlayerSave s, AbyssInfoRsp r)
    {
        if (r.AbyssInfo == null) return;
        foreach (var (sid, si) in r.AbyssInfo.SeasonInfo)
        {
            void Take(Google.Protobuf.Collections.MapField<uint, AbyssDungeonInfo> src, AbyssRankType t)
            {
                foreach (var (did, i) in src)
                {
                    if (i.FinishTime == 0) continue;
                    var rec = Rec(s, did, t);
                    if (rec.FinishTime == 0 || i.FinishTime < rec.FinishTime) rec.FinishTime = i.FinishTime;
                    if (i.AbyssTeams.Count > 0) rec.Teams = i.AbyssTeams.Select(x => new[] { x.Char1, x.Char2, x.Char3 }).ToList();
                    if (Cfg.Value.TryGetValue(did, out var c)) rec.Star = Math.Max(rec.Star, Field.Stars(c.StarTimer1, c.StarTimer2, c.StarTimer3, i.FinishTime));
                }
            }
            Take(si.DungeonInfo, AbyssRankType.Bonus100); Take(si.DungeonInfo50, AbyssRankType.Bonus50); Take(si.DungeonInfo0, AbyssRankType.Bonus0);
        }
    }

    /// <summary>Local abyss records win when faster.</summary>
    public static void MergeAbyss(PlayerSave fresh, PlayerSave old)
    {
        foreach (var (sid, oss) in old.Abyss)
        {
            if (!fresh.Abyss.TryGetValue(sid, out var fss)) { fresh.Abyss[sid] = oss; continue; }
            void M2(Dictionary<uint, AbyssDungeonSave> f, Dictionary<uint, AbyssDungeonSave> o)
            {
                foreach (var (k, v) in o)
                {
                    if (!f.TryGetValue(k, out var fv)) { f[k] = v; continue; }
                    if (v.FinishTime > 0 && (fv.FinishTime == 0 || v.FinishTime < fv.FinishTime)) { fv.FinishTime = v.FinishTime; fv.Teams = v.Teams; }
                    fv.Star = Math.Max(fv.Star, v.Star);
                }
            }
            M2(fss.Dungeons, oss.Dungeons); M2(fss.Dungeons50, oss.Dungeons50); M2(fss.Dungeons0, oss.Dungeons0);
        }
        foreach (var (k, v) in old.BossRush) fresh.BossRush.TryAdd(k, v);
        fresh.SpPassword ??= old.SpPassword;
    }

    // ------------------------------------------------------------ boss rush
    sealed record BrSeason(uint Id, DateTime? Start, DateTime? End, DateTime? ShowRank, List<M.BossRushStageGroupInfo> Stages, List<M.BossRushAchieveGroupInfo> Achieves);

    static readonly Lazy<Dictionary<uint, BrSeason>> BrSeasons = new(() =>
    {
        var t = GameData.LoadTable<M.AllBossRushDatas>("BossRush");
        var st = t.BossRushStage.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().BossRushStageGroupInfo.ToList());
        var ach = t.BossRushAchieve.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().BossRushAchieveGroupInfo.ToList());
        return t.BossRushSeason.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g =>
        {
            var x = g.First();
            return new BrSeason((uint)x.ID, GameData.ParseTime(x.StartTime), GameData.ParseTime(x.EndTime), GameData.ParseTime(x.ShowRankTime),
                st.GetValueOrDefault(x.SeasonStage) ?? new(), ach.GetValueOrDefault(x.SeasonAchieve) ?? new());
        });
    });

    static long Unix(DateTime? t) => t is { } d ? new DateTimeOffset(d).ToUnixTimeSeconds() : 0;

    static BrSeason? BrCurrent(PlayerSave s, uint want)
    {
        var now = Commerce.Now(s);
        if (want != 0) return BrSeasons.Value.TryGetValue(want, out var w) && w.Start <= now && now < w.End ? w : null;
        return BrSeasons.Value.Values.FirstOrDefault(x => x.Start <= now && now < x.End);
    }

    static BossRushSave Br(PlayerSave s, uint id) => s.BossRush.TryGetValue(id, out var b) ? b : s.BossRush[id] = new BossRushSave();

    static BossRushStageInfo StagePb(int index, BossRushStageSave st)
    {
        var o = new BossRushStageInfo { StageIndex = index, BestScore = st.BestScore, IsPassed = st.Passed, TotalScore = st.BestScore, TotalDamageHp = st.TotalDamage, TotalConsumeTime = st.TotalConsumeMs };
        o.Teams.AddRange(st.Teams.Select(t => { var x = new BossRushSeasonDetailStageTeam(); x.Characters.AddRange(t); return x; }));
        return o;
    }

    static ulong Total(BossRushSave b) => (ulong)b.Stages.Values.Sum(x => (decimal)x.BestScore);

    /// <summary>Outside a season the live server answers OK without info (recording 2026-12-03).</summary>
    public static List<IMessage> BossRushInfo(PlayerSave s, BossRushInfoReq req)
    {
        var se = BrCurrent(s, req.SeasonId);
        if (se == null) return new() { new BossRushInfoRsp { Status = StatusCode.Ok } };
        var b = Br(s, se.Id);
        var info = new BossRushInfo
        {
            SeasonId = se.Id, BestTotalScore = Total(b), StartTime = Unix(se.Start), EndTime = Unix(se.End), ShowRankTime = Unix(se.ShowRank),
            ChallengeEndTime = Unix(se.End), CurrentStageIndex = b.Stages.Count == 0 ? 0 : b.Stages.Keys.Max(),
        };
        foreach (var (i, st) in b.Stages.OrderBy(x => x.Key)) info.StageInfos.Add(StagePb(i, st));
        info.UsedCharacters.AddRange(b.Stages.Values.SelectMany(x => x.Teams).SelectMany(x => x).Where(x => x != 0).Distinct());
        return new() { new BossRushInfoRsp { Status = StatusCode.Ok, Info = info } };
    }

    public static List<IMessage> BossRushStartChallenge(PlayerSave s, BossRushStartChallengeReq req)
    {
        if (BrCurrent(s, req.SeasonId) is not { } se || req.StageIndex < 0 || req.StageIndex >= se.Stages.Count)
            return new() { new BossRushStartChallengeRsp { Status = StatusCode.CfgNotFound, SeasonId = req.SeasonId } };
        var b = Br(s, se.Id);
        if (!b.Stages.TryGetValue(req.StageIndex, out var st)) b.Stages[req.StageIndex] = st = new BossRushStageSave();
        s.BossRushStage = req.StageIndex;
        return new() { new BossRushStartChallengeRsp { Status = StatusCode.Ok, SeasonId = se.Id, StageInfo = StagePb(req.StageIndex, st) } };
    }

    public static List<IMessage> BossRushEnterStage(PlayerSave s, BossRushEnterStageReq req)
    {
        if (BrCurrent(s, req.SeasonId) is not { } se) return new() { new BossRushEnterStageRsp { Status = StatusCode.CfgNotFound, SeasonId = req.SeasonId } };
        s.BossRushTeam = req.Characters.ToArray();
        return new() { new BossRushEnterStageRsp { Status = StatusCode.Ok, SeasonId = se.Id, BattleInfo = new BossRushStageBattleInfo { StageIndex = s.BossRushStage } } };
    }

    public static List<IMessage> BossRushStartBattle(PlayerSave s, BossRushStartBattleReq req)
    {
        s.BossRushStartMs = Commerce.RealNowMs;
        return new() { new BossRushStartBattleRsp { Status = StatusCode.Ok, SeasonId = req.SeasonId, StageIndex = s.BossRushStage, BattleStartTime = s.BossRushStartMs } };
    }

    /// <summary>Score = damage dealt (capped at the stage's MaxHP) scaled to the stage Scroe when given.</summary>
    public static List<IMessage> BossRushLeaveStage(PlayerSave s, BossRushLeaveStageReq req)
    {
        if (BrCurrent(s, req.SeasonId) is not { } se) return new() { new BossRushLeaveStageRsp { Status = StatusCode.CfgNotFound } };
        var b = Br(s, se.Id);
        var idx = s.BossRushStage;
        if (!b.Stages.TryGetValue(idx, out var st)) b.Stages[idx] = st = new BossRushStageSave();
        var cfg = se.Stages.ElementAtOrDefault(idx);
        var dmg = cfg is { MaxHP: > 0 } ? Math.Min(req.TotalDamageHp, (ulong)cfg.MaxHP) : req.TotalDamageHp;
        var score = cfg is { MaxHP: > 0, Scroe: > 0 } ? (ulong)((decimal)dmg * cfg.Scroe / cfg.MaxHP) : dmg;
        var ms = s.BossRushStartMs > 0 ? Commerce.RealNowMs - s.BossRushStartMs : 0;
        if (score > st.BestScore)
        {
            st.BestScore = score; st.TotalDamage = dmg; st.TotalConsumeMs = ms;
            st.Teams = s.BossRushTeam is { Length: > 0 } t ? new() { t } : st.Teams;
        }
        st.Passed |= req.Win;
        Log.Info($"ボスラッシュ 段階 {idx}：ダメージ {dmg}、スコア {score}{(req.Win ? "（撃破）" : "")}");
        return new() { new BossRushLeaveStageRsp { Status = StatusCode.Ok, StageBestScore = st.BestScore, BestTotalScore = Total(b), TotalRankRatio = 0 } };
    }

    public static List<IMessage> BossRushTerminate(PlayerSave s, BossRushTerminateChallengeReq req)
    {
        s.BossRushStartMs = 0;
        return new() { new BossRushTerminateChallengeRsp { Status = StatusCode.Ok, SeasonId = req.SeasonId } };
    }

    public static List<IMessage> BossRushFriendRank(PlayerSave s, BossRushFriendRankReq req)
    {
        var rsp = new BossRushFriendRankRsp { Status = StatusCode.Ok, SeasonId = req.SeasonId };
        if (s.BossRush.TryGetValue(req.SeasonId, out var b) && b.Stages.Count > 0)
            rsp.RankInfo.Add(new BossRushFriendRankInfo { PlayerInfo = Self(s), RankInfo = new BossRushRankInfo { PlayerId = s.UserId, Score = Total(b) } });
        return new() { rsp };
    }

    public static List<IMessage> BossRushFriendDetail(PlayerSave s, BossRushFriendDetailReq req)
    {
        var rsp = new BossRushFriendDetailRsp { Status = StatusCode.Ok, PlayerId = req.PlayerId };
        if (req.PlayerId == s.UserId || req.PlayerId == 0)
            foreach (var (id, b) in s.BossRush.OrderBy(x => x.Key))
            {
                var d = new BossRushSeasonDetail { SeasonId = id, Score = Total(b) };
                foreach (var (i, st) in b.Stages.OrderBy(x => x.Key))
                {
                    var x = new BossRushSeasonDetailStage { StageIndex = i, BestScore = st.BestScore, IsPassed = st.Passed };
                    x.Teams.AddRange(StagePb(i, st).Teams);
                    d.Stage.Add(x);
                }
                rsp.Details.Add(d);
            }
        return new() { rsp };
    }

    /// <summary>Season achievements of boss rush: score (BossRush* conditions) checked against the best total score.</summary>
    public static List<IMessage> BossRushQuestReward(PlayerSave s, BossRushQuestRewardReq req)
    {
        var se = BrSeasons.Value.GetValueOrDefault(req.SeasonId);
        var ag = se?.Achieves.FirstOrDefault(x => x.AchieveID == req.AchieveId);
        BossRushQuestRewardRsp R(StatusCode c) => new() { Status = c, SeasonId = req.SeasonId, AchieveId = req.AchieveId };
        if (ag == null || !GameData.Achieves.TryGetValue(ag.AchieveID, out var a)) return new() { R(StatusCode.CfgNotFound) };
        var b = Br(s, req.SeasonId);
        if (b.Rewarded.Contains(req.AchieveId)) return new() { R(StatusCode.AlreadyGotReward) };
        var need = Math.Max(1, a.CountParam);
        var have = a.Param.Count > 0 && b.Stages.TryGetValue(a.Param[0] - 1, out var st) ? (st.Passed ? 1 : 0) : (long)Total(b);
        if (have < need && Total(b) < (ulong)need) return new() { R(StatusCode.QuestNotFinish) };
        b.Rewarded.Add(req.AchieveId);
        var g = new Field.Grants();
        foreach (var (id, n) in Field.Roll(s, ag.RewardID)) Field.Give(s, id, n, g);
        var rsp = R(StatusCode.Ok);
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ small requests
    public static List<IMessage> ChallengeFriendRank(PlayerSave s)
    {
        var self = new PlayerChallengeCache { PlayerId = s.UserId };
        foreach (var (id, c) in s.Field.Challenges.OrderBy(x => x.Key))
            if (c.UseTime > 0 && (c.Win || c.State == 1)) self.ChallengeInfos.Add(new PlayerChallengeInfo { ChallengeId = id, UseTime = c.UseTime });
        var rsp = new ChallengeFriendRankRsp { Status = StatusCode.Ok, SelfChallenge = self };
        return new() { rsp };
    }

    /// <summary>Second password (二次パスワード): stored locally, Check compares.</summary>
    public static List<IMessage> SpOperate(PlayerSave s, SPOperateReq req)
    {
        var rsp = new SPOperateRsp { Status = StatusCode.Ok, OperateType = req.OperateType };
        switch (req.OperateType)
        {
            case SPOperateType.Open: s.SpPassword = req.Password; break;
            case SPOperateType.Change:
                if (s.SpPassword != null && s.SpPassword != req.OldPassword) rsp.Status = StatusCode.Fail; else s.SpPassword = req.Password;
                break;
            case SPOperateType.Check: rsp.SpCheckStatus = s.SpPassword == null || s.SpPassword == req.Password; break;
            case SPOperateType.Close:
                if (s.SpPassword != null && s.SpPassword != req.Password) rsp.Status = StatusCode.Fail; else s.SpPassword = null;
                break;
        }
        rsp.SpOpenStatus = s.SpPassword != null;
        return new() { rsp };
    }
}
