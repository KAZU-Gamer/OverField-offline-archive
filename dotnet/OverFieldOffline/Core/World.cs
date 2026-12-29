using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Story-side field content for generated accounts (2026-12-02 survey):
///  * battle missions / scenic spots on map flags (FlagBattleStateUpdateReq) — 95 main-story quests wait for
///    EAchieveCondition.FinishMission whose Param is the battle ID (= Flag.FlagGroupInfo.RelationID)
///  * encounter battles, dungeons (DungeonPass), cooking (CookingNum), scene exploration (SceneExplore)
///  * map flags that a quest opens (FlagUnlockAddNotice) and that a finished battle removes (FlagUnLockRemoveNotice)
///  * wish moons (CollectMoonReq, one-time), client key/value archive, supply box
/// Facts from the reference server of-ps (its notes on official captures) are marked "of-ps".
/// </summary>
public static class World
{
    // ------------------------------------------------------------ master data
    sealed class FlagRel { public uint Id; public int Icon; public List<uint> Relations = new(); }
    static readonly Lazy<List<FlagRel>> FlagRels = new(() =>
        GameData.LoadTable<M.AllFlagDatas>("Flag").Flag.Datas.Select(x => new FlagRel
        {
            Id = (uint)x.ID, Icon = x.IconID, Relations = x.FlagGroupInfo.Select(g => (uint)g.RelationID).Where(r => r != 0).ToList(),
        }).ToList());
    static readonly Lazy<Dictionary<uint, List<uint>>> FlagsByRelation = new(() =>
    {
        var d = new Dictionary<uint, List<uint>>();
        foreach (var f in FlagRels.Value)
            foreach (var r in f.Relations) { if (!d.TryGetValue(r, out var l)) d[r] = l = new(); if (!l.Contains(f.Id)) l.Add(f.Id); }
        return d;
    });
    static readonly Lazy<Dictionary<uint, M.ScenicConfigure>> Scenics = new(() =>
        GameData.LoadTable<M.AllScenicDatas>("Scenic").Scenic.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));
    static readonly Lazy<Dictionary<uint, M.DungeonConfigure>> Dungeons = new(() =>
        GameData.LoadTable<M.AllDungeonDatas>("Dungeon").Dungeon.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));
    static readonly Lazy<Dictionary<uint, M.CookFoodConfigure>> Foods = new(() =>
        GameData.LoadTable<M.AllCookingDatas>("Cooking").CookFood.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));
    static readonly Lazy<HashSet<uint>> CollectionIds = new(() =>
        GameData.LoadTable<M.AllCollectionItemDatas>("CollectionItem").CollectionItem.Datas.Select(x => (uint)x.ID).ToHashSet());

    /// <summary>Box the live server drops after a battle mission (TreasureBox.EncounterTreasureBox, of-ps).</summary>
    public const uint MissionBoxId = 300000;
    /// <summary>Wish moon reward: 祈りの欠片(124) ×5 (of-ps: every official sample).</summary>
    const uint MoonItem = 124; const long MoonNum = 5;
    const uint Energy = 11;

    // ------------------------------------------------------------ map flags opened by quests
    /// <summary>Flags a quest opens: rows whose RelationID is a Param of one of its conditions.</summary>
    static IEnumerable<uint> QuestFlagIds(QuestSave q)
    {
        foreach (var c in q.Conds)
        {
            if (!GameData.Achieves.TryGetValue((int)c.Id, out var a)) continue;
            foreach (var p in a.Param)
                if (FlagsByRelation.Value.TryGetValue((uint)p, out var l))
                    foreach (var f in l) yield return f;
        }
    }

    /// <summary>Flags visible because a running quest needs them (finished battles excluded).</summary>
    public static IEnumerable<uint> ActiveQuestFlags(PlayerSave s) =>
        s.Quests.Where(q => q.Status == (int)QuestStatus.InProgress).SelectMany(QuestFlagIds).Where(f => !s.Field.RemovedFlags.Contains(f)).Distinct();

    /// <summary>A quest offered again (サブクエスト): its map flags removed by the last run come back.</summary>
    public static void OnQuestRestarted(PlayerSave s, QuestSave q)
    {
        var ids = QuestFlagIds(q).ToHashSet();
        s.Field.RemovedFlags.RemoveWhere(ids.Contains);
        s.PendingFlagRemove.RemoveAll(ids.Contains);
        OnQuestAdded(s, q);
    }

    public static void OnQuestAdded(PlayerSave s, QuestSave q)
    {
        foreach (var f in QuestFlagIds(q).Distinct())
            if (!s.Field.RemovedFlags.Contains(f) && !s.PendingFlagAdd.Contains(f)) s.PendingFlagAdd.Add(f);
    }

    /// <summary>A finished quest takes its temporary battle entrances away (icon 1, of-ps).</summary>
    public static void OnQuestFinished(PlayerSave s, QuestSave q)
    {
        // 究極チャレンジ (900101..): the entrance (icon 7) leaves with the quest as well (live: not listed once cleared)
        var challenge = Extras.IsChallengeQuest(q.Id);
        foreach (var f in QuestFlagIds(q).Distinct())
            if (challenge || FlagRels.Value.FirstOrDefault(x => x.Id == f)?.Icon == 1) RemoveFlag(s, f);
    }

    static void RemoveFlag(PlayerSave s, uint f)
    {
        if (!s.Field.RemovedFlags.Add(f)) return;
        s.PendingFlagAdd.Remove(f);
        if (!s.PendingFlagRemove.Contains(f)) s.PendingFlagRemove.Add(f);
    }

    // ------------------------------------------------------------ battle missions / scenic spots
    public static List<IMessage> FlagBattle(PlayerSave s, FlagBattleStateUpdateReq req)
    {
        var id = req.BattleId;
        if (!s.Field.Missions.TryGetValue(id, out var m)) m = new MissionSave { Type = (int)req.MissionType };
        var data = new FlagBattleData { BattleId = id, Type = req.MissionType, State = req.BattleState };
        var rsp = new FlagBattleStateUpdateRsp { Status = StatusCode.Ok, BattleData = data };
        var g = new Field.Grants();
        var quests = new List<QuestSave>();
        bool first = m.FinishTimes == 0;
        if (req.MissionType == EMissionType.ScenicSpot)
        {
            // a scenic spot sends one request without Finish; the server completes it and gives the photo reward
            if (!Scenics.Value.TryGetValue(id, out var sc)) return new() { new FlagBattleStateUpdateRsp { Status = StatusCode.CfgNotFound } };
            data.State = BattleState.Finish;
            data.VoiceId = (uint)sc.GuideVoice;
            // FirstRewardID is a Reward.WorldLevelPool (1001 -> 201010 -> pool 201011 = 写真 10701001..4). The photos open
            // the 文献 collectibles (CollectionItem 103xxxxx: ItemID = its 写真, CollectionModel.CheckIsUnlocked needs it in
            // the bag). Before the fix it rolled 201010 as a plain pool, which does not exist, so no photo came and no 文献 was placed
            // (不具合 2026-12-11)
            if (first && sc.FirstRewardID != 0)
            {
                foreach (var (i, n) in Field.Roll(s, Field.ByWorldLevel(s, sc.FirstRewardID))) Field.Give(s, i, n, g);
                Log.Info($"景勝地 {id} の報酬: {string.Join("、", g.Shown.Select(d => GameData.ItemName((int)d.MainItem.ItemId)))}");
            }
        }
        else if (req.BattleState == BattleState.Fail) data.State = BattleState.Fail;
        bool finished = data.State == BattleState.Finish;
        if (finished)
        {
            if (req.MissionType != EMissionType.ScenicSpot) quests.AddRange(Account.Victory(s));
            m.FinishTimes++;
            m.State = (int)BattleState.Finish;
            // every win counts for the quests running on it (a サブクエスト offered again needs the same mission again)
            quests.AddRange(Account.Progress(s, EAchieveCondition.FinishMission, id));
            if (!first && req.MissionType != EMissionType.ScenicSpot && FlagsByRelation.Value.TryGetValue(id, out var again)) foreach (var f in again) RemoveFlag(s, f);
            if (first)
            {
                // a battle mission's entrance goes away; a scenic spot's marker stays for later visits (its photo and first
                // reward come once). ≤ 0.5.2 removed it too, so a found scenic spot could not be found again (不具合 2026-12-14)
                if (req.MissionType != EMissionType.ScenicSpot && FlagsByRelation.Value.TryGetValue(id, out var fl)) foreach (var f in fl) RemoveFlag(s, f);
                if (req.MissionType != EMissionType.ScenicSpot)
                    rsp.DynamicTreasureBoxBaseInfo = Field.NewDynamicBox(s, MissionBoxId, Field.MissionContents(s));
                Log.Info($"任務 {id}（{req.MissionType}）を初めて達成");
            }
        }
        else if (data.State != BattleState.Start || m.FinishTimes == 0) m.State = (int)data.State;
        m.Type = (int)req.MissionType;
        s.Field.Missions[id] = m;
        return Field.WithPack(rsp, g, s, quests);
    }


    /// <summary>Login: scenic spot markers removed by ≤ 0.5.2 come back. Returns how many.</summary>
    public static int RestoreScenicFlags(PlayerSave s)
    {
        var n = 0;
        foreach (var f in GameData.LoadTable<M.AllFlagDatas>("Flag").Flag.Datas)
            if (f.FlagGroupInfo.Any(g => g.NewMissionType == (int)EMissionType.ScenicSpot && Scenics.Value.ContainsKey((uint)g.RelationID))
                && s.Field.RemovedFlags.Remove((uint)f.ID)) n++;
        if (n > 0) Log.Info($"景勝地のマーカー {n} 個を戻しました");
        return n;
    }

    /// <summary>
    /// Login: the 写真 (107xxxxx) of scenic spots finished before this fix, when their reward did not come (see FlagBattle).
    /// Only the photos are given again; the rest of the first reward is not repeated. Returns the photos given.
    /// </summary>
    public static List<uint> CatchUpScenicPhotos(PlayerSave s)
    {
        var given = new List<uint>();
        foreach (var (id, m) in s.Field.Missions)
        {
            if (m.Type != (int)EMissionType.ScenicSpot || m.FinishTimes == 0) continue;
            if (!Scenics.Value.TryGetValue(id, out var sc) || sc.FirstRewardID == 0) continue;
            foreach (var (i, _) in Field.Roll(s, Field.ByWorldLevel(s, sc.FirstRewardID)))
                if (i / 100000 == 107 && s.Items.GetValueOrDefault(i) < 1) { Account.Grant(s, i, 1, new()); given.Add(i); }
        }
        if (given.Count > 0) Log.Info($"終わった景勝地の写真を渡す: {string.Join(", ", given)}");
        return given;
    }

    // ------------------------------------------------------------ encounter battles
    public static List<IMessage> EncounterInfo(PlayerSave s, BattleEncounterInfoReq req)
    {
        var rsp = new BattleEncounterInfoRsp { Status = StatusCode.Ok };
        foreach (var id in req.EncounterIds)
            // an encounter the player has no state for is reported closed (recording 2026-12-03: 1031, 1014, 1015 = Close)
            rsp.Encounters.Add(new BattleEncounterData { BattleId = id, State = s.Field.Encounters.TryGetValue(id, out var st) ? (BattleState)st : BattleState.Close });
        return new() { rsp };
    }

    public static List<IMessage> EncounterState(PlayerSave s, BattleEncounterStateUpdateReq req)
    {
        var state = req.BattleState == BattleState.Fail ? BattleState.Close : req.BattleState; // of-ps: a failed encounter closes
        var before = (BattleState)s.Field.Encounters.GetValueOrDefault(req.EncounterId);
        s.Field.Encounters[req.EncounterId] = (int)state;
        var quests = new List<QuestSave>();
        if (state == BattleState.Finish && before != BattleState.Finish)
        {
            quests.AddRange(Account.Progress(s, EAchieveCondition.FinishTheEncounter, req.EncounterId, requireParam: true));
            quests.AddRange(Account.Progress(s, EAchieveCondition.FinishEncounter, s.SceneId));
            quests.AddRange(Account.Victory(s));
        }
        var rsp = new BattleEncounterStateUpdateRsp { Status = StatusCode.Ok, Encounter = new BattleEncounterData { BattleId = req.EncounterId, State = state } };
        var o = Field.WithPack(rsp, new Field.Grants(), s, quests);
        if (state == BattleState.Finish && before != BattleState.Finish && Growth.EncounterExp(s) is { } exp) o.Add(exp);
        return o;
    }

    // ------------------------------------------------------------ dungeons
    public static List<IMessage> DungeonEnter(PlayerSave s, DungeonEnterReq req)
    {
        if (!Dungeons.Value.TryGetValue(req.DungeonId, out _)) return new() { new DungeonEnterRsp { Status = StatusCode.CfgNotFound } };
        var paid = new List<ItemDetail>();
        if (!GatherFields.Pay(s, req.DungeonId, paid) || !EventField.PayTicket(s, req.DungeonId, paid)) return new() { new DungeonEnterRsp { Status = StatusCode.ItemNotEnough } };
        if (!s.Field.Dungeons.TryGetValue(req.DungeonId, out var d)) s.Field.Dungeons[req.DungeonId] = d = new DungeonSave();
        Core.Dungeons.TakeMultiplier(s, req.DungeonId);
        Field.ResetPaidChests(s, req.DungeonId, paid); // 訓練項目: the chest / 異変フィールド: the boss chest closes again at every entry (2.32)
        d.Enter++;
        d.LastEnterMs = Commerce.RealNowMs;
        d.OperateStartMs = 0; d.LastConsumeMs = 0; d.AccumMs = 0;
        s.LastDungeonId = req.DungeonId; s.AbyssHalf = 0; s.AbyssBonus = AbyssRankType.Bonus100;
        d.Chars = new[] { req.Char1, req.Char2, req.Char3 };
        d.Pos = Account.FromPb(req.Pos); d.Rot = Account.FromPb(req.Rot);
        s.DungeonId = req.DungeonId;
        var chars = new[] { req.Char1, req.Char2, req.Char3 };
        // team on the dungeon's spawn points (Account.DungeonTeam): no team = no character, field position = under the floor.
        var rsp = new DungeonEnterRsp
        {
            Status = StatusCode.Ok,
            Team = Account.DungeonTeam(s, req.DungeonId, chars),
            DungeonData = DungeonPb(req.DungeonId, d),
        };
        rsp.DungeonData.Char1 = chars[0]; rsp.DungeonData.Char2 = chars[1]; rsp.DungeonData.Char3 = chars[2];
        if (req.Pos != null) rsp.DungeonData.Pos = req.Pos;
        if (req.Rot != null) rsp.DungeonData.Rot = req.Rot;
        rsp.UpdateItem.AddRange(paid);
        rsp.TreasureBoxes.AddRange(Field.DungeonBoxList(s, req.DungeonId));
        if (GatherFields.Is(req.DungeonId))
        {
            rsp.CurrentGatherGroupId = GatherFields.Group(s);
            for (uint t = 0; t <= 5; t++) rsp.GatherLimits.Add(new GatherLimit { GatherType = t, GatherLimitNum = s.Ext.FieldGathers.GetValueOrDefault(t) });
        }
        Log.Info($"ダンジョン {req.DungeonId} に入場");
        return new() { rsp };
    }

    public static int DungeonMissionType(uint id) => Dungeons.Value.TryGetValue(id, out var d) ? d.NewMissionType : 0;
    public static int DungeonWorld(uint id) => Dungeons.Value.TryGetValue(id, out var d) ? d.WorldID : 0;

    /// <summary>
    /// START / END of the timed part. Recording 2026-12-03: END answers consumeTime (ms since START) and, for
    /// dungeons with StarTimer columns (99030009: 300 / 240 / 180 s), the stars (65.9 s and 127.9 s -> 3).
    /// </summary>
    public static List<IMessage> DungeonOperate(PlayerSave s, DungeonOperateReq req)
    {
        if (s.DungeonId == 0 || !s.Field.Dungeons.TryGetValue(s.DungeonId, out var d)) return new() { new DungeonOperateRsp { Status = StatusCode.PlayerNotInDungeon } };
        var now = Commerce.RealNowMs;
        s.AbyssBonus = req.BonusType;
        if (req.OperateType == DungeonOperateReq.Types.DungeonOperateType.Start)
        {
            d.OperateStartMs = now;
            return new() { new DungeonOperateRsp { Status = StatusCode.Ok } };
        }
        // the second half of a double-team abyss stage continues the clock (recording: 65919 then 127879 ms)
        var start = d.OperateStartMs != 0 ? d.OperateStartMs : d.LastEnterMs;
        d.AccumMs += Math.Max(0, now - start);
        d.OperateStartMs = 0;
        d.LastConsumeMs = d.AccumMs;
        var rsp = new DungeonOperateRsp { Status = StatusCode.Ok, ConsumeTime = (ulong)d.LastConsumeMs };
        if (Dungeons.Value.TryGetValue(s.DungeonId, out var cfg))
        {
            rsp.Star = Field.Stars(cfg.StarTimer1, cfg.StarTimer2, cfg.StarTimer3, (ulong)d.LastConsumeMs);
            d.Star = Math.Max(d.Star, rsp.Star);
        }
        return new() { rsp };
    }

    public static List<IMessage> DungeonFinish(PlayerSave s)
    {
        if (s.DungeonId == 0 || !s.Field.Dungeons.TryGetValue(s.DungeonId, out var d))
            return new() { new DungeonFinishRsp { Status = StatusCode.PlayerNotInDungeon } };
        var quests = new List<QuestSave>();
        var g = new Field.Grants();
        if (d.FinishedRun != d.Enter)
        {
            EventField.ClearReward(s, s.DungeonId, g);
            d.FinishedRun = d.Enter;
            d.Finish++;
            d.LastFinishMs = Commerce.RealNowMs;
            quests.AddRange(Account.Progress(s, EAchieveCondition.DungeonPass, s.DungeonId, requireParam: true));
            quests.AddRange(Account.Victory(s));
            quests.AddRange(OverFieldOffline.Core.Dungeons.OnFinish(s, s.DungeonId, d));
            Log.Info($"ダンジョン {s.DungeonId} をクリア（{d.Finish} 回目）");
        }
        var rsp = new DungeonFinishRsp { Status = StatusCode.Ok, SceneId = s.SceneId, DungeonData = DungeonPb(s.DungeonId, d) };
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s, quests);
    }

    /// <summary>Leaving: DungeonExitRsp, then the field scene again (the caller adds ChangeSceneChannelRsp + SceneDataNotice).</summary>
    public static DungeonExitRsp DungeonExit(PlayerSave s)
    {
        if (s.DungeonId != 0 && s.Field.Dungeons.TryGetValue(s.DungeonId, out var d))
        {
            d.Exit++;
            // back on the field where the dungeon was entered (positions inside the dungeon are its own coordinates)
            if (d.Pos != null && (d.Pos.X != 0 || d.Pos.Z != 0)) { s.Pos = d.Pos; s.Rot = d.Rot; }
        }
        s.DungeonId = 0;
        return new DungeonExitRsp { Status = StatusCode.Ok, SceneId = s.SceneId };
    }

    /// <summary>The live server's lastFinishTime is the run's consumeTime (ms), not a clock time (recording 2026-12-03).</summary>
    internal static DungeonData DungeonPb(uint id, DungeonSave d)
    {
        var o = new DungeonData
        {
            DungeonId = id, EnterTimes = d.Enter, ExitTimes = d.Exit, FinishTimes = d.Finish,
            LastFinishTime = d.LastConsumeMs > 0 ? d.LastConsumeMs : d.LastFinishMs / 1000, LastEnterTime = d.LastEnterMs / 1000,
            Pos = Account.ToPb(d.Pos), Rot = Account.ToPb(d.Rot),
        };
        if (d.Chars is { Length: 3 }) { o.Char1 = d.Chars[0]; o.Char2 = d.Chars[1]; o.Char3 = d.Chars[2]; }
        o.Coins.AddRange(d.Coins); o.Monsters.AddRange(d.Monsters); o.IsOpenSecretBox = OverFieldOffline.Core.Dungeons.SecretOpened(id, d);
        // the field survey (フィールド調査) list reads these from SceneData.dungeons: without them it shows 探索度 0/n
        // and an open task reward (official SceneData carries allTaskFinished and taskFinishReward Reward)
        o.AllTaskFinished = OverFieldOffline.Core.Dungeons.AllTasksDone(id, d);
        if (d.TaskRewarded) o.TaskFinishReward = RewardStatus.Reward;
        if (d.StarRewarded) o.StarReward = RewardStatus.Reward;
        return o;
    }

    // ------------------------------------------------------------ cooking
    const uint DarkDish = 5013000;
    public static List<IMessage> Cooking(PlayerSave s, CookingFoodReq req)
    {
        CookingFoodRsp Rsp(StatusCode c) => new() { Status = c, LifeCommonResult = new LifeCommonResult { LifeType = LifeType.Cooking } };
        if (!Foods.Value.TryGetValue(req.FoodId, out var food)) return new() { Rsp(StatusCode.CfgNotFound) };
        var needs = new Dictionary<uint, long>();
        void Need(int id, int n) { if (id != 0 && n > 0) needs[(uint)id] = needs.GetValueOrDefault((uint)id) + n; }
        Need(food.NeedItemID, food.NeedItemCount);
        float Fx(ELifeSpellEffectType e) => Achievements.SkillEffect(s, 1, e).P1;
        bool ingredient = food.NewCookPageType == (int)ECookPageType.FoodIngredients; // 加工
        var reduce = ingredient ? 0 : Fx(ELifeSpellEffectType.CookReduceMaterials);
        foreach (var i in food.CookFoodItems) Need(i.FoodItemID, (int)Extras.Reduced(i.FoodItemCount, reduce));
        Life.DailyRefill(s); // energy (11) is tracked since 2.11: a new account starts with the daily 600
        if (needs.TryGetValue(Energy, out var en) && s.Items.GetValueOrDefault(Energy) < en) return new() { Rsp(StatusCode.EnergyNotEnough) };
        if (needs.Any(n => Account.Payable(s, n.Key) < n.Value)) return new() { Rsp(StatusCode.ItemNotEnough) };
        // 料理スキル（クライアントの表示 GetExtSuccessRate と同じ）: 加工（ページ 1）は加工の達人だけ、料理は料理の達人＋焚き火の近くなら
        // 焚き火の達人。節約家＝必要な食材の数が減る、幸運児＝もう 1 つできる確率
        var rsp = Rsp(StatusCode.Ok);
        var changes = new List<ItemDetail>();
        foreach (var (id, n) in needs) Account.Consume(s, id, n, changes);
        var used = needs.GetValueOrDefault(Energy);
        var g = new Field.Grants();
        var rate = food.SuccessfulProbability + (ingredient ? Fx(ELifeSpellEffectType.FoodIngredientsRateAdd)
            : Fx(ELifeSpellEffectType.CookingSuccessRateAdd) + (Extras.NearCampFire(s) ? Fx(ELifeSpellEffectType.BonfireRateAdd) : 0));
        bool ok = food.SuccessfulProbability <= 0 || Random.Shared.NextDouble() < rate;
        rsp.LifeCommonResult.IsSuccess = ok;
        var quests = new List<QuestSave>();
        if (ok)
        {
            var made = Extras.Roll(Fx(ELifeSpellEffectType.FoodAddGains)) ? 2 : 1;
            Field.Give(s, (uint)food.GetItemID, made, g);
            rsp.LifeCommonResult.ResultItems.AddRange(g.Shown);
            quests.AddRange(Account.Progress(s, EAchieveCondition.CookingNum, 0));
            quests.AddRange(Account.Progress(s, EAchieveCondition.CookingNum01, (uint)food.GetItemID, requireParam: true));
            quests.AddRange(Account.Progress(s, EAchieveCondition.CookingSuccessNum0, 0));
            // 「まな板 / グリル / 鍋で料理を1回作る」 (Param = the tool)
            if (food.NewCookToolType > 0) quests.AddRange(Account.Progress(s, EAchieveCondition.UseTypeCookingNum01, (uint)food.NewCookToolType));
        }
        else
        {
            // 「料理失敗！入手：」 (Text_Production_Cooking_FailGet): 暗黒料理. No recipe makes it, yet
            // the request 401612 「暗黒料理を作ろう」 asks for 10 (condition 14010612 「料理[暗黒料理]」). ≤ 0.5.2.3 gave nothing
            Field.Give(s, DarkDish, 1, g);
            rsp.LifeCommonResult.ResultItems.AddRange(g.Shown);
            quests.AddRange(Account.Progress(s, EAchieveCondition.CookingNum01, DarkDish, requireParam: true));
            quests.AddRange(Account.Progress(s, EAchieveCondition.CookingFailNum0, 0));
        }
        if (used > 0) quests.AddRange(Account.Progress(s, EAchieveCondition.UseEnergy, 0, (uint)used));
        foreach (var c in changes) g.Pack.Insert(0, c);
        Log.Info($"料理 {GameData.ItemName((int)food.GetItemID)}: {(ok ? "成功" : "失敗")}");
        return Field.WithPack(rsp, g, s, quests);
    }

    // ------------------------------------------------------------ exploration
    /// <summary>SceneExplore (113): exploration of a scene in 1/10000 (quest 100093: scene 1 at 10%).</summary>
    public static void SyncExploration(PlayerSave s)
    {
        foreach (var q in s.Quests.Where(q => q.Status == (int)QuestStatus.InProgress).ToList())
            foreach (var c in q.Conds.Where(c => c.Status == (int)QuestStatus.InProgress).ToList())
            {
                if (!GameData.Achieves.TryGetValue((int)c.Id, out var a) || a.NewAchieveCondition != (int)EAchieveCondition.SceneExplore) continue;
                var scene = a.Param.Count > 0 ? (uint)a.Param[0] : s.SceneId;
                var (done, total) = Field.Exploration(s, scene);
                var v = total == 0 ? 0u : (uint)(done * 10000L / total);
                if (v > c.Progress) Account.ProgressSet(s, EAchieveCondition.SceneExplore, scene, v);
            }
    }

    /// <summary>Completed exploration points per scene (of-ps: the count, not a ratio).</summary>
    public static List<IMessage> SceneProcessList(PlayerSave s)
    {
        var rsp = new SceneProcessListRsp { Status = StatusCode.Ok };
        // the recorded value counts what the official server tracked (more than the points known here)
        foreach (var scene in Field.ExploredScenes(s).Union(s.SceneProcessRecorded.Keys).Distinct())
        {
            var (done, _) = Field.Exploration(s, scene);
            var v = Math.Max((uint)Math.Max(0, done), s.SceneProcessRecorded.GetValueOrDefault(scene));
            if (v > 0) rsp.SceneProcessList.Add(new SceneProcess { SceneId = scene, Process = v });
        }
        return new() { rsp };
    }

    // ------------------------------------------------------------ wish moons
    /// <summary>
    /// The moons and 祈願奇跡 come back every day at 05:00 (GlobalConfig CollectionMoonProgress 65/40/15/0 with
    /// Text_MoonImage_0..3_Tips 「祈願石の欠片の信号はまだ強烈」..「消えてしまった」: the share collected today). ≤ 0.5.2 kept
    /// them collected for good.
    /// </summary>
    static void DailyMoons(PlayerSave s)
    {
        if (s.Ext.MoonDay == Extras.Today) return;
        s.Ext.MoonDay = Extras.Today;
        s.Field.Moons.Clear();
        s.Field.EmotionMoons.Clear();
    }

    /// <summary>
    /// 祈願奇跡: the big moons of today. Live 2026-12-02..04 (GenericGameBRsp 6 at log-in = the fields marked on the world
    /// map, UIWorldPageSystem.IsShowBig): {1, 3}, {2, 5}, {3}. The field listed had six in GetCollectMoonInfoRsp (2:
    /// 11102001..3 and 11202015..17), a field not listed none. So: two of the five fields a day, the three 111xx moons of
    /// the field and three neighbouring 112xx ones. How the live server draws them is not known; here the day decides, so
    /// nothing has to be saved. ≤ 0.5.2 listed only the ones already taken: none ever appeared (不具合 2026-12-16).
    /// </summary>
    public const uint MiracleFieldsMsgId = 6;

    static List<uint> MiracleScenes()
    {
        var rnd = new Random(int.Parse(Extras.Today));
        // not 4 (ベハイム・逆): Scene.NewSceneUnlockType UnlockQuest Para1 9001 / ShowPara1 999, the unreleased mark, and
        // never in the live lists. 0.5.2.2 beta drew it too, so some days only one field could be reached (不具合 2026-12-18).
        return new uint[] { 1, 2, 3, 5 }.OrderBy(_ => rnd.Next()).Take(2).OrderBy(x => x).ToList();
    }

    static List<uint> MiracleMoons(uint scene)
    {
        if (!MiracleScenes().Contains(scene)) return new();
        List<uint> Of(uint prefix) => CollectionIds.Value.Where(x => x / 1000 == prefix + scene).OrderBy(x => x).ToList();
        var random = Of(11200);
        var first = new Random(int.Parse(Extras.Today) + (int)scene).Next(Math.Max(1, random.Count - 2));
        return Of(11100).Concat(random.Skip(first).Take(3)).ToList();
    }

    /// <summary>Fields with a 祈願奇跡 left today (GenericGameBReq 6).</summary>
    public static List<IMessage> MiracleFields(PlayerSave s, GenericGameBReq q)
    {
        DailyMoons(s);
        var rsp = new GenericGameBRsp { Status = StatusCode.Ok, GenericMsgId = q.GenericMsgId };
        foreach (var x in MiracleScenes().Where(x => MiracleMoons(x).Any(id => !s.Field.EmotionMoons.Contains(id)))) rsp.Params.Add(new CommonParam { IntValue = x });
        return new() { rsp };
    }

    /// <summary>祈願奇跡 (tutorial page 2: 「大量の祈願石の欠片」). The live amount was not recorded; 50 is a guess.</summary>
    const long MiracleNum = 50;

    public static List<IMessage> CollectMoon(PlayerSave s, CollectMoonReq req)
    {
        DailyMoons(s);
        // of-ps: a known moon once -> 124 ×5; again or unknown -> BAD_REQ with only the id
        if (!CollectionIds.Value.Contains(req.MoonId) || !s.Field.Moons.Add(req.MoonId))
            return new() { new CollectMoonRsp { Status = StatusCode.BadReq, MoonId = req.MoonId } };
        var g = new Field.Grants();
        Field.Give(s, MoonItem, MoonNum, g);
        var rsp = new CollectMoonRsp { Status = StatusCode.Ok, MoonId = req.MoonId };
        rsp.Rewards.AddRange(g.Shown);
        Log.Info($"祈願の月 {req.MoonId} を収集");
        return Field.WithPack(rsp, g, s);
    }

    public static List<IMessage> CollectMoonInfo(PlayerSave s, GetCollectMoonInfoReq req)
    {
        DailyMoons(s);
        var rsp = new GetCollectMoonInfoRsp { Status = StatusCode.Ok, SceneId = req.SceneId };
        rsp.CollectedMoonIds.AddRange(s.Field.Moons.Where(id => id / 1000 == 11000 + req.SceneId).OrderBy(x => x)); // 11001001: 11000 + scene
        // the client shows a big moon only when it is listed here as not interacted (SceneCollectionsSystem.CheckUpdateMoon)
        foreach (var id in MiracleMoons(req.SceneId)) rsp.EmotionMoons.Add(new EmotionMoonInfo { MoonId = id, Interacted = s.Field.EmotionMoons.Contains(id) });
        return new() { rsp };
    }

    public static List<IMessage> EmotionMoon(PlayerSave s, EmotionMoonInteractReq req)
    {
        DailyMoons(s);
        if (!MiracleScenes().Any(x => MiracleMoons(x).Contains(req.EmotionMoonId)))
            return new() { new EmotionMoonInteractRsp { Status = StatusCode.BadReq, Info = new EmotionMoonInfo { MoonId = req.EmotionMoonId } } };
        if (s.Field.EmotionMoons.Add(req.EmotionMoonId)) WishShards.Pay(s, null, MiracleNum); // no MoonQuest id for it: PackNotice only
        return new() { new EmotionMoonInteractRsp { Status = StatusCode.Ok, Info = new EmotionMoonInfo { MoonId = req.EmotionMoonId, Interacted = true } } };
    }

    // ------------------------------------------------------------ client archive (key/value the client stores on the server)
    public static List<IMessage> SetArchive(PlayerSave s, SetArchiveInfoReq req)
    {
        s.Archive[req.Key] = req.Value;
        return new() { new SetArchiveInfoRsp { Status = StatusCode.Ok, Key = req.Key, Value = req.Value } };
    }

    /// <summary>
    /// Guide pictures reported as already shown (the client skips a guide whose key has a value). 不完全空间引导一 is shown
    /// when quest 102141 unlocks 深淵フィールド: a picture with a fixed ring where 訓練項目 should be. Here the ring falls on
    /// another HUD button (the pet button) and the guide cannot be passed (不具合 2026-12-10). The pages 二–五 still
    /// appear when 訓練項目 is opened (UIManualSystem).
    /// </summary>
    static readonly HashSet<string> SkippedGuides = new() { "引导图片_引导界面-不完全空间引导一" };

    public static List<IMessage> GetArchive(PlayerSave s, GetArchiveInfoReq req) =>
        new() { new GetArchiveInfoRsp { Status = StatusCode.Ok, Value = s.Archive.GetValueOrDefault(req.Key) ?? (SkippedGuides.Contains(req.Key) ? "已显示" : "") } }; // the live server sends the value only

    // ------------------------------------------------------------ supply box
    /// <summary>
    /// The box hanging from the phone. GlobalConfig SupplyBox_Random_Time = 10-30 min until the next one. Its contents are
    /// server-side config. Live 2026-12-03, three boxes: 101 / 109 = 134 / 447, 145 / 484, 211 / 149, the last one also
    /// 102 ×1 — so コイン and にゃんコイン in about these ranges, 無償晶石 one time in three.
    /// ≤ 0.5.2: 1000 コイン, the reference server's placeholder, and no にゃんコイン (不具合 2026-12-16).
    /// </summary>
    public static List<IMessage> SupplyBoxInfo(PlayerSave s) => new() { new SupplyBoxInfoRsp { Status = StatusCode.Ok, NextRewardTime = SupplySent(s) } };

    /// <summary>
    /// The time is kept in real seconds and sent on the game's clock (+ the clock offset, as Intervals): the client compares it
    /// with its own clock. 0.5.2.1 sent real seconds, so with a shifted clock (another day, a night channel) the box either
    /// never came or came early and was refused (不具合 2026-12-17).
    /// </summary>
    static long SupplySent(PlayerSave s) => s.SupplyBoxNext == 0 ? 0 : s.SupplyBoxNext + Commerce.OffsetSeconds(s);

    public static List<IMessage> SupplyBoxReward(PlayerSave s)
    {
        var now = Commerce.RealNowMs / 1000;
        if (now < s.SupplyBoxNext) return new() { new SupplyBoxRewardRsp { Status = StatusCode.Fail, NextRewardTime = SupplySent(s) } };
        var g = new Field.Grants();
        Field.Give(s, 101, Random.Shared.Next(130, 221), g);
        if (Random.Shared.Next(3) == 0) Field.Give(s, 102, 1, g);
        Field.Give(s, 109, Random.Shared.Next(140, 501), g);
        s.SupplyBoxNext = now + Random.Shared.Next(10, 31) * 60;
        var rsp = new SupplyBoxRewardRsp { Status = StatusCode.Ok, NextRewardTime = SupplySent(s) };
        rsp.Items.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ scene data
    /// <summary>Field of a battle mission / scenic spot: the scene of the flag that leads to it (Flag.FlagGroupInfo.RelationID).</summary>
    static readonly Lazy<Dictionary<uint, uint>> MissionScenes = new(() =>
    {
        var d = new Dictionary<uint, uint>();
        foreach (var f in GameData.LoadTable<M.AllFlagDatas>("Flag").Flag.Datas)
            foreach (var g in f.FlagGroupInfo)
                if (g.RelationID != 0 && f.SceneID != 0) d.TryAdd((uint)g.RelationID, (uint)f.SceneID);
        return d;
    });

    /// <summary>
    /// The live server lists only the missions of the field entered (recording 2026-12-03: scene 1 -> 1xxxxx and scenic
    /// 1xxx, scene 2 -> 2xxxxx / 2xxx). ≤ 0.5.2 listed those of every field, so the client counted the scenic spots of all
    /// fields in its message (18/6 in 火鍋) (不具合 2026-12-14). Missions without a known field stay listed.
    /// </summary>
    public static void FillScene(PlayerSave s, SceneData d)
    {
        foreach (var (id, m) in s.Field.Missions.OrderBy(x => x.Key))
            if (!MissionScenes.Value.TryGetValue(id, out var ms) || ms == s.SceneId)
            d.Flags.Add(new FlagBattleData { BattleId = id, State = (BattleState)m.State, Type = (EMissionType)m.Type, FinishTimes = m.FinishTimes });
        foreach (var (id, st) in s.Field.Encounters.OrderBy(x => x.Key))
            d.EncounterData.Add(new BattleEncounterData { BattleId = id, State = (BattleState)st });
        foreach (var (id, dg) in s.Field.Dungeons.OrderBy(x => x.Key)) d.Dungeons.Add(DungeonPb(id, dg));
    }
}

public sealed class MissionSave
{
    public int State { get; set; }   // pb.BattleState
    public int Type { get; set; }    // pb.EMissionType
    public uint FinishTimes { get; set; }
}

public sealed class DungeonSave
{
    public uint Enter { get; set; }
    public uint Exit { get; set; }
    public uint Finish { get; set; }
    /// <summary>Enter count of the run already finished (one DungeonPass per run).</summary>
    public uint FinishedRun { get; set; }
    public long LastEnterMs { get; set; }
    public long LastFinishMs { get; set; }
    public long OperateStartMs { get; set; }
    /// <summary>Time of the last timed part (DungeonOperate END), ms.</summary>
    public long LastConsumeMs { get; set; }
    public uint Star { get; set; }
    public uint[]? Chars { get; set; }
    public Vec3? Pos { get; set; }
    public Vec3? Rot { get; set; }
    /// <summary>Total timed play of the current run (both halves of an abyss stage), ms.</summary>
    public long AccumMs { get; set; }
    public List<uint> Coins { get; set; } = new();
    /// <summary>monsterIndex of the monsters killed (DungeonData.monsters).</summary>
    public List<uint> Monsters { get; set; } = new();
    /// <summary>Dungeon task (DungeonQuest) counters: Achieve.ID -> count.</summary>
    public Dictionary<uint, uint> Tasks { get; set; } = new();
    public HashSet<uint> Boxes { get; set; } = new();
    public bool SecretBox { get; set; }
    public bool TaskRewarded { get; set; }
    public bool StarRewarded { get; set; }
}
