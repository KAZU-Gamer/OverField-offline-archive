using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// ラプラスツリー (ability badges, 仕様書 §32) and the 探索バッグ (temporary bag).
///   * tree: one page per field (MoonStone.StoneAreaData: scene -> StoneUnlockData page). A box costs the field's moon
///     stones (ItemID × ItemCount) and gives the items in Resources/laplace_rewards.json (cross-checked list, see
///     analysis/export_laplace.py). A page is complete when UnlockCount boxes are open (reward: 限定募集券 ×10, from the
///     page's description). The field's collection achievements (StoneRewardQuestData) give one moon stone each.
///   * abilities: an ability unlock item (tag 24, Ability.NeedItemID) opens the ability at level 0 (recording); level-up
///     follows the flow of OpenField (only an opened ability since 2.26), CostItemID × CostCount for the next level, the previous
///     level's stat item swapped for the new one, PlayerAbilityUnlockNotice then the response.
///   * 探索バッグ: in the fields, materials / weapons / modules picked up (boxes, drops, gathering) go into the temporary
///     bag (recording: packType TempPack with tempPackIndex). Size 30 + the bag items owned (「探索バッグの容量増加+N」).
///     Back in ガーデン・ロータ everything moves into the bag (PackNotice isClearTempPack, as recorded).
/// </summary>
public static class Laplace
{
    // ------------------------------------------------------------ data
    sealed class RewardData
    {
        public Dictionary<string, Dictionary<string, List<long[]>>> rewards { get; set; } = new();
        public Dictionary<string, int> bag { get; set; } = new();
        public int bagBase { get; set; } = 30;
    }

    static readonly Lazy<RewardData> Data = new(() =>
    {
        using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("laplace_rewards.json")!;
        return JsonSerializer.Deserialize<RewardData>(st) ?? new RewardData();
    });
    static readonly Lazy<M.AllMoonStoneDatas> Stones = new(() => GameData.LoadTable<M.AllMoonStoneDatas>("MoonStone"));
    static readonly Lazy<List<M.AbilityConfigure>> Abilities = new(() => GameData.LoadTable<M.AllAbilityDatas>("Ability").Ability.Datas.ToList());

    static M.StoneAreaDataConfigure? Area(uint scene) => Stones.Value.StoneAreaData.Datas.FirstOrDefault(a => a.SceneID == scene);
    static IEnumerable<M.StoneUnlockDataGroupInfo> Boxes(M.StoneAreaDataConfigure a) =>
        Stones.Value.StoneUnlockData.Datas.FirstOrDefault(u => u.ID == a.UnlockID)?.StoneUnlockDataGroupInfo ?? Enumerable.Empty<M.StoneUnlockDataGroupInfo>();
    static IEnumerable<uint> AchieveIds(M.StoneAreaDataConfigure a) =>
        Stones.Value.StoneRewardQuestData.Datas.FirstOrDefault(q => q.ID == a.RewardQuestID)?.StoneRewardQuestDataGroupInfo.Select(g => (uint)g.AchieveConditionID) ?? Enumerable.Empty<uint>();

    static List<(uint Item, long Num)> BoxRewards(uint scene, uint box) =>
        Data.Value.rewards.TryGetValue(scene.ToString(), out var p) && p.TryGetValue(box.ToString(), out var l)
            ? l.Select(x => ((uint)x[0], x[1])).ToList() : new();

    public const uint PageRewardItem = 110, PageRewardNum = 10; // 「[限定募集券]x10を入手」 (StringMoonStoneText 1001)

    static BadgePageSave Page(PlayerSave s, uint scene)
    {
        if (!s.Ext.Badge.TryGetValue(scene, out var p)) s.Ext.Badge[scene] = p = new BadgePageSave();
        return p;
    }

    /// <summary>The recorded tree (open boxes, page rewards, achievement counts and rewards), once.</summary>
    public static void Seed(PlayerSave s, ReplayData r)
    {
        foreach (var (_, a) in CaptureSeed.PairsOf<AbilityBadgeListReq, AbilityBadgeListRsp>(r, "AbilityBadgeListReq"))
        {
            if (a.Status != StatusCode.Ok) continue;
            foreach (var p in a.AbilityBadgePages)
            {
                var pg = Page(s, p.Page);
                pg.Boxes.UnionWith(p.ActiveBoxIds);
                pg.Rewarded |= p.IsReward;
            }
            foreach (var c in a.AbilityBadgeAchieves) s.Ext.BadgeCounts[c.AchieveId] = Math.Max(s.Ext.BadgeCounts.GetValueOrDefault(c.AchieveId), (long)c.Count);
            s.Ext.BadgeAchRewardedOld.UnionWith(a.AbilityBadgeRewardAchieveIds); // official claims: not on the tool's counts
        }
        foreach (var (q, a) in CaptureSeed.PairsOf<AbilityBadgePageBoxActiveReq, AbilityBadgePageBoxActiveRsp>(r, "AbilityBadgePageBoxActiveReq"))
            if (a.Status == StatusCode.Ok) Page(s, q.Page).Boxes.Add(q.BoxId);
    }

    // ------------------------------------------------------------ tree
    /// <summary>Every collection achievement of the tree's pages (StoneRewardQuestData). Param[0] = the field (scene).</summary>
    public static IEnumerable<uint> AllAchieveIds() =>
        Stones.Value.StoneAreaData.Datas.SelectMany(AchieveIds).Distinct();

    static readonly Lazy<List<M.AchieveConfigure>> AllAchieves = new(() =>
        AllAchieveIds().Select(id => GameData.Achieves.TryGetValue((int)id, out var a) ? a : null).Where(a => a != null).Select(a => a!).ToList());

    /// <summary>
    /// Collection types counted from the field's collected items (checked against the recording 2026-12-03, field 1:
    /// File 2 = type 1, Item 5 = type 2, Tape 12 = type 4, Data 7 = type 6, Crystal 210 = type 8).
    /// </summary>
    static readonly Dictionary<int, uint> CollectTypes = new()
    {
        [(int)EAchieveCondition.CollectFile12] = 1, [(int)EAchieveCondition.CollectItem12] = 2, [(int)EAchieveCondition.CollectBook12] = 3,
        [(int)EAchieveCondition.CollectTape12] = 4, [(int)EAchieveCondition.CollectPortal12] = 5, [(int)EAchieveCondition.CollectData12] = 6,
        [(int)EAchieveCondition.CollectCrystal12] = 8,
    };

    /// <summary>Events counted per field (the field the player is in; inside a dungeon that is still the field).</summary>
    static readonly Dictionary<EAchieveCondition, EAchieveCondition> EventTypes = new()
    {
        [EAchieveCondition.OpenBox] = EAchieveCondition.OpenBox,
        [EAchieveCondition.KillMonest] = EAchieveCondition.Monster12,
        [EAchieveCondition.FinishEncounter] = EAchieveCondition.BattleEncounter12,
        [EAchieveCondition.DungeonPass] = EAchieveCondition.Dungeon12,
    };

    /// <summary>異変フィールド (Dungeon table) -> the field it belongs to (WorldID: 1 桜庭・昼, 2 ベハイム・正 …; 0 = none).</summary>
    static readonly Lazy<Dictionary<uint, uint>> DungeonWorld = new(() =>
        GameData.LoadTable<M.AllDungeonDatas>("Dungeon").Dungeon.Datas.GroupBy(x => (uint)x.ID).ToDictionary(g => g.Key, g => (uint)g.First().WorldID));

    /// <summary>
    /// An event of the player (Account.Progress): the tree's achievements of that kind for the current field go up.
    /// Before 2026-12-05 nothing counted them, so the progress stayed 0 (不具合: supply boxes and tapes).
    /// </summary>
    public static void OnEvent(PlayerSave s, EAchieveCondition type, uint amount, uint param = 0)
    {
        if (!EventTypes.TryGetValue(type, out var t)) return;
        // a 異変フィールド clear counts for the field it belongs to (also a sweep from the garden), 2026-12-06
        var scene = type == EAchieveCondition.DungeonPass ? DungeonWorld.Value.GetValueOrDefault(param) : s.SceneId;
        if (scene == 0) return;
        foreach (var a in AllAchieves.Value)
            if (a.NewAchieveCondition == (int)t && a.Param.Count > 0 && a.Param[0] == scene)
                s.Ext.BadgeTool[(uint)a.ID] = s.Ext.BadgeTool.GetValueOrDefault((uint)a.ID) + amount;
    }

    /// <summary>Gather achievements -> EGatherType (Field.GatherTotal "scene:type"; matches the recording 2026-12-03).</summary>
    static readonly Dictionary<EAchieveCondition, uint> GatherTypes = new()
    {
        [EAchieveCondition.CollectionGloves12] = 0, [EAchieveCondition.LoggingAxe12] = 1, [EAchieveCondition.MiningHammer12] = 2,
        [EAchieveCondition.InsectNet12] = 3, [EAchieveCondition.WaterBottle12] = 4,
    };

    /// <summary>Field of a side quest (EQuestType SideQuest): 301xxx..305xxx = field 1..5, 351xxx/352xxx = 1001/1002 (ID ranges).</summary>
    internal static uint SideQuestScene(uint id)
    {
        var g = id / 1000;
        return g is > 300 and < 350 ? g - 300 : g is > 350 and < 400 ? 1000 + (g - 350) : 0;
    }

    /// <summary>
    /// Counts read from the save itself (2026-12-05, amulet audit). Checked against the recording 2026-12-03 for field 1:
    /// scenic spots 2 (missions 1001/1002), areas 8 (goals 3/6 reached), side quests 18 finished (goals 5/10/15), photos 0.
    /// </summary>
    static long? Derived(PlayerSave s, EAchieveCondition c, uint scene)
    {
        var f = s.Field;
        if (GatherTypes.TryGetValue(c, out var gt)) return f.GatherTotal.GetValueOrDefault($"{scene}:{gt}");
        return c switch
        {
            // scenic spots are battle missions of type ScenicSpot, ID = scene × 1000 + n (Scenic table: 1001.., 1001001..)
            EAchieveCondition.CollectScenic12 => f.Missions.Count(x => x.Value.Type == (int)EMissionType.ScenicSpot && x.Value.FinishTimes > 0 && x.Key / 1000 == scene),
            EAchieveCondition.CollectPhoto12 => f.Collected.Keys.Count(id => Field.CollectionType(id) == 7 && Field.SceneOfCollection(id) == scene),
            // challenges / riddles cleared on the map (the tool counts a challenge only at its first clear too).
            // recording 2026-12-03: riddles 6 (field 1) / 4 (field 2) = the map; challenges 8 / 6 against 6 / 5 on the map
            EAchieveCondition.Challenge12 => f.Challenges.Count(x => Field.Cleared(x.Value) && Field.SceneOfChallenge(x.Key) == scene),
            EAchieveCondition.Riddle12 => f.Riddles.Count(x => Field.Cleared(x.Value) && Field.SceneOfRiddle(x.Key) == scene),
            EAchieveCondition.CollectArea12 => f.Areas.Values.Count(x => x.SceneId == scene && x.State >= 1),
            EAchieveCondition.SideQuest12 => s.Quests.Count(q => (q.Status >= (int)QuestStatus.Completed || s.Ext.SideFirstClaimed.Contains(q.Id)) && SideQuestScene(q.Id) == scene), // a quest offered again still counts
            _ => null,
        };
    }

    /// <summary>
    /// Progress shown for a tree achievement: only what this tool counted, never the recording's official count
    /// (2026-12-05, user request). Collections and the save-derived kinds from the save; the event kinds from BadgeTool.
    /// </summary>
    internal static long Count(PlayerSave s, uint achieveId)
    {
        if (!GameData.Achieves.TryGetValue((int)achieveId, out var a)) return 0;
        long v;
        if (CollectTypes.TryGetValue(a.NewAchieveCondition, out var type) && a.Param.Count > 0)
        {
            var scene = (uint)a.Param[0];
            v = s.Field.Collected.Keys.Count(id => Field.CollectionType(id) == type && Field.SceneOfCollection(id) == scene);
        }
        else if (a.Param.Count > 0 && Derived(s, (EAchieveCondition)a.NewAchieveCondition, (uint)a.Param[0]) is long d) v = d;
        else v = s.Ext.BadgeTool.GetValueOrDefault(achieveId);
        return Math.Min(v, Math.Max(1, a.CountParam)); // the recording caps each at its goal
    }

    static readonly Lazy<Dictionary<uint, List<uint>>> AchievesByScene = new(() =>
        AllAchieves.Value.Where(a => a.Param.Count > 0).GroupBy(a => (uint)a.Param[0]).ToDictionary(g => g.Key, g => g.Select(a => (uint)a.ID).ToList()));

    /// <summary>
    /// Tree progress of the current field that changed since the client last saw it, as AchieveNotice (after every request).
    /// The client keeps the counts in its condition data and the tree reads them from there
    /// (MoonStoneSystem.UpdateAchievementAchieved -> IConditionSystem.TryGetConditionData, also showing 「達成」);
    /// before 2026-12-05 nothing was sent, so boxes / crystals counted only after a reconnect (不具合 12-05 23:00).
    /// </summary>
    public static AchieveNotice? Changes(PlayerSave s)
    {
        if (s.Ext.BadgeSent.Count == 0) return null;
        AchieveNotice? n = null;
        void Send(uint id, long v)
        {
            if (v == s.Ext.BadgeSent.GetValueOrDefault(id)) return;
            s.Ext.BadgeSent[id] = v;
            (n ??= new AchieveNotice { Status = StatusCode.Ok }).Achieves.Add(new Pb.Achieve { AchieveId = id, Count = (ulong)Math.Max(0, v) });
        }
        if (AchievesByScene.Value.TryGetValue(s.SceneId, out var ids))
            foreach (var id in ids) Send(id, Count(s, id));
        // the boxes' unlock conditions too (50001000 Lv5, 50001001 二段ジャンプ = item 101000000 held): before 2.32 only the
        // tree list carried them, so after opening 二段ジャンプ the boxes behind it stayed locked until a reconnect
        // (不具合 2026-12-10)
        foreach (var id in UnlockAchieveIds.Value)
            if (GameData.Achieves.TryGetValue((int)id, out var ac)) Send(id, Math.Max(0, AchieveCount(s, ac)));
        return n;
    }

    static readonly Lazy<List<uint>> UnlockAchieveIds = new(() => Stones.Value.StoneUnlockData.Datas
        .SelectMany(u => u.StoneUnlockDataGroupInfo).SelectMany(b => b.UnlockAchieveID).Select(x => (uint)x).Distinct().OrderBy(x => x).ToList());

    /// <summary>
    /// Counts restart from 0 on the tool's own progress (2.27, §49), so a reward claimed on the earlier counts (the
    /// recording's) must not block the claim when the tool's count reaches the goal (不具合 2026-12-07: 50101010
    /// 宝箱 20 claimed 12-05 on the recorded 20, refused with BAD_REQ after reaching 20 again). Once per save.
    /// </summary>
    static void Recount(PlayerSave s)
    {
        if (s.Ext.BadgeRewardRecount) return;
        s.Ext.BadgeRewardRecount = true;
        s.Ext.BadgeAchRewardedOld.UnionWith(s.Ext.BadgeAchRewarded);
        s.Ext.BadgeAchRewarded.Clear();
    }

    /// <summary>
    /// Once per save (v0.4.9, user request 2026-12-07): rebuild the event counts (boxes, kills, encounters, 異変フィールド)
    /// from the tool's own logs, because before 2026-12-05 nothing counted them. Only lines of this save are used
    /// ("ログイン UID n" .. the next login / save switch). A count only goes up (max with the current one).
    ///   * server.log (always written by the GUI, appended): 「シーン N チャンネル」 = the field, 「宝箱 … を開封」 (logged only
    ///     when a box is really opened) = OpenBox of the field, 「&lt;- MonsterDeadReq」 = a kill in the field,
    ///     「ダンジョン N をクリア／を掃討」 = the dungeon's field (Dungeon.WorldID).
    ///   * packets_offline.jsonl (only with LogPackets): encounters finished (BattleEncounterStateUpdateReq Finish, the
    ///     first Finish after another state), the save from PlayerLoginRsp.analysisAccountId, the field from SceneDataNotice.
    /// </summary>
    internal static void ImportLogs(PlayerSave s, string? logDir = null)
    {
        if (s.Ext.BadgeLogImported) return;
        s.Ext.BadgeLogImported = true;
        logDir ??= AppConfig.LogDir;
        var counts = new Dictionary<(EAchieveCondition, uint), long>();
        void Add(EAchieveCondition t, uint scene) { if (scene != 0) counts[(t, scene)] = counts.GetValueOrDefault((t, scene)) + 1; }
        var uid = s.UserId.ToString(); var label = s.Label.ToString();
        try
        {
            var path = Path.Combine(logDir, "server.log");
            if (File.Exists(path))
            {
                using var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                bool mine = false; uint scene = 0;
                for (string? l; (l = r.ReadLine()) != null;)
                {
                    Match m;
                    // "ログイン UID {shown UID}[（内部 ID {UserId}）] シーン n" (the shown UID differs for recorded accounts)
                    if ((m = LoginLine.Match(l)).Success)
                    {
                        var id = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[1].Value;
                        mine = id == uid || (!m.Groups[2].Success && m.Groups[1].Value == label);
                        scene = uint.Parse(m.Groups[3].Value); continue;
                    }
                    if (l.Contains("セーブデータを「") || l.Contains(" 起動") || l.Contains("INFO  キャプチャ開始") || l.Contains("INFO  サーバー停止")) { mine = false; continue; }
                    if (!mine) continue;
                    if ((m = SceneLine.Match(l)).Success) scene = uint.Parse(m.Groups[1].Value);
                    else if (l.Contains("を開封") && BoxLine.IsMatch(l)) Add(EAchieveCondition.OpenBox, scene);
                    else if (l.EndsWith("<- MonsterDeadReq")) Add(EAchieveCondition.Monster12, scene);
                    else if ((m = DungeonLine.Match(l)).Success) Add(EAchieveCondition.Dungeon12, DungeonWorld.Value.GetValueOrDefault(uint.Parse(m.Groups[1].Value)));
                }
            }
            path = Path.Combine(logDir, "packets_offline.jsonl");
            if (File.Exists(path))
            {
                using var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                bool mine = false; uint scene = 0;
                var state = new Dictionary<uint, string>();
                for (string? l; (l = r.ReadLine()) != null;)
                {
                    if (!l.Contains("\"PlayerLoginRsp\"") && !l.Contains("\"SceneDataNotice\"") && !l.Contains("\"BattleEncounterStateUpdateReq\"")) continue;
                    try
                    {
                        using var d = JsonDocument.Parse(l);
                        var root = d.RootElement;
                        if (!root.TryGetProperty("json", out var j)) continue;
                        switch (root.GetProperty("name").GetString())
                        {
                            case "PlayerLoginRsp":
                                mine = j.TryGetProperty("analysisAccountId", out var a) && (a.GetString() == uid || a.GetString() == label); state.Clear(); break;
                            case "SceneDataNotice":
                                if (j.TryGetProperty("data", out var dd) && dd.TryGetProperty("sceneId", out var sc)) scene = sc.GetUInt32(); break;
                            case "BattleEncounterStateUpdateReq" when mine:
                                var id = j.TryGetProperty("encounterId", out var e) ? e.GetUInt32() : 0;
                                var st = j.TryGetProperty("battleState", out var b) ? b.GetString() ?? "Start" : "Start";
                                if (st == "Finish" && state.GetValueOrDefault(id) != "Finish") Add(EAchieveCondition.BattleEncounter12, scene);
                                state[id] = st == "Fail" ? "Close" : st; break;
                        }
                    }
                    catch (JsonException) { }
                }
            }
        }
        catch (Exception e) { Log.Warn($"ラプラスツリー: ログからの数え直しに失敗: {e.Message}"); return; }
        int up = 0;
        foreach (var a in AllAchieves.Value)
        {
            if (a.Param.Count == 0 || !counts.TryGetValue(((EAchieveCondition)a.NewAchieveCondition, (uint)a.Param[0]), out var n)) continue;
            var id = (uint)a.ID;
            if (n > s.Ext.BadgeTool.GetValueOrDefault(id)) { s.Ext.BadgeTool[id] = n; up++; }
        }
        if (counts.Count > 0)
            Log.Info($"ラプラスツリー: ログから数え直し（{string.Join("・", counts.OrderBy(x => x.Key.Item2).Select(x => $"シーン {x.Key.Item2} {Label(x.Key.Item1)} {x.Value}"))}）、{up} 件の実績を更新");
    }

    static string Label(EAchieveCondition t) => t switch
    {
        EAchieveCondition.OpenBox => "宝箱", EAchieveCondition.Monster12 => "討伐", EAchieveCondition.BattleEncounter12 => "遭遇戦", _ => "異変フィールド",
    };
    static readonly Regex LoginLine = new(@"INFO  ログイン UID (\d+)(?:（内部 ID (\d+)）)? シーン (\d+)");
    static readonly Regex SceneLine = new(@"INFO  シーン (\d+) チャンネル");
    static readonly Regex BoxLine = new(@"INFO  宝箱 \d+（シーン \d+");
    static readonly Regex DungeonLine = new(@"INFO  ダンジョン (\d+) (をクリア|を掃討)");

    public static List<IMessage> List(PlayerSave s, AbilityBadgeListReq q)
    {
        Recount(s);
        ImportLogs(s);
        var rsp = new AbilityBadgeListRsp { Status = StatusCode.Ok };
        foreach (var a in Stones.Value.StoneAreaData.Datas.OrderBy(a => a.ID))
        {
            var scene = (uint)a.SceneID;
            if (q.SceneId != 0 && q.SceneId != scene) continue;
            s.Ext.Badge.TryGetValue(scene, out var pg);
            // every field's page, also without progress (flow of OpenField): with only some pages the client kept its
            // placeholder tree (「(星符)庭院之徽」, 染色 nodes, 07) for a new character opening it in ガーデン・ロータ (2026-12-05)
            var info = new AbilityBadgePageInfo { Page = scene, IsReward = pg?.Rewarded ?? false };
            if (pg != null) info.ActiveBoxIds.AddRange(pg.Boxes.OrderBy(x => x));
            rsp.AbilityBadgePages.Add(info);
        }
        // collection achievements: only those with progress (recording: 140 entries, none at 0)
        foreach (var a in Stones.Value.StoneAreaData.Datas)
            foreach (var id in AchieveIds(a).Distinct())
                {
                    var n = Count(s, id);
                    s.Ext.BadgeSent[id] = n;
                    if (n > 0) rsp.AbilityBadgeAchieves.Add(new Pb.Achieve { AchieveId = id, Count = (ulong)n });
                }
        // the boxes' unlock conditions (50001000 Lv5, 50001001 二段ジャンプ) are listed too, even at 0: without them the
        // client cannot evaluate the tree and does not let a new character open a box (2026-12-04, new account)
        foreach (var id in UnlockAchieveIds.Value)
            if (GameData.Achieves.TryGetValue((int)id, out var ac))
            {
                var v = Math.Max(0, AchieveCount(s, ac));
                s.Ext.BadgeSent[id] = v;
                rsp.AbilityBadgeAchieves.Add(new Pb.Achieve { AchieveId = id, Count = (ulong)v });
            }
        rsp.AbilityBadgeRewardAchieveIds.AddRange(s.Ext.BadgeAchRewarded.OrderBy(x => x));
        return new() { rsp };
    }

    /// <summary>Open a box: pay its moon stones, give its items (tools, unlocks, abilities, bag slots ...).</summary>
    public static List<IMessage> BoxActive(PlayerSave s, AbilityBadgePageBoxActiveReq q)
    {
        AbilityBadgePageBoxActiveRsp Fail(StatusCode c) => new() { Status = c, Page = q.Page, BoxId = q.BoxId };
        var area = Area(q.Page);
        var box = area == null ? null : Boxes(area).FirstOrDefault(b => b.BoxID == q.BoxId);
        if (box == null || box.ItemID == 0) return new() { Fail(StatusCode.CfgNotFound) };
        // a field without a reward list (page 4: the field is not in the game) cannot be opened: the moon stones would be lost
        if (!Data.Value.rewards.ContainsKey(q.Page.ToString())) return new() { Fail(StatusCode.CfgNotFound) };
        var pg = Page(s, q.Page);
        if (pg.Boxes.Contains(q.BoxId)) return new() { Fail(StatusCode.BadReq) };
        if (!PageOpen(s, area!)) return new() { Fail(StatusCode.BadReq) };
        // a box is opened next to an open one: StoneUnlockData.RelateBoxIDs lists the neighbours (1-2 after 1-1). ≤ 0.5.2
        // wanted all of them open, but neighbours list each other (page 2: 14 -> 11 / 15 / 18, 15 -> 12 / 14 / 18 / 19),
        // so 14, 15, 18 and 19 (会心ダメージ…) could never be opened (不具合 2026-12-14). One open neighbour is enough.
        if (box.RelateBoxIDs.Count > 0 && !box.RelateBoxIDs.Any(r => pg.Boxes.Contains((uint)r))) return new() { Fail(StatusCode.BadReq) };
        foreach (var aid in box.UnlockAchieveID)
            if (GameData.Achieves.TryGetValue(aid, out var ac) && AchieveCount(s, ac) < Math.Max(1, ac.CountParam)) return new() { Fail(StatusCode.BadReq) };
        var used = new List<ItemDetail>();
        if (!Account.Consume(s, (uint)box.ItemID, Math.Max(1, box.ItemCount), used)) return new() { Fail(StatusCode.ItemNotEnough) };
        pg.Boxes.Add(q.BoxId);
        var g = new Field.Grants();
        int before = TempMax(s);
        var quests = new List<QuestSave>();
        foreach (var (i, n) in BoxRewards(q.Page, q.BoxId))
        {
            Field.Give(s, i, n, g);
            // a function (二段ジャンプ 101000000 ...) is not a bag item: show it in the result and advance the ItemNum
            // conditions on it (main quest 100032 「二段ジャンプを解放する」)
            if (GameData.UnlockFunctionIds.Contains((int)i))
            {
                if (!g.Shown.Any(d => d.MainItem?.ItemId == i)) g.Shown.Add(Account.BaseDetail(i, 1));
                quests.AddRange(Account.ProgressSet(s, EAchieveCondition.ItemNum, i, 1));
            }
        }
        foreach (var c in used) g.Pack.Insert(0, c);
        var rsp = new AbilityBadgePageBoxActiveRsp { Status = StatusCode.Ok, Page = q.Page, BoxId = q.BoxId };
        rsp.Items.AddRange(g.Shown);
        Log.Info($"ラプラスツリー {q.Page}-{q.BoxId} を解放: {string.Join("、", g.Shown.Select(d => GameData.ItemName((int)(d.MainItem?.ItemId ?? 0))))}");
        var o = Field.WithPack(rsp, g, s, quests);
        if (TempMax(s) != before) o.Add(new PackNotice { Status = StatusCode.Ok, TempPackMaxSize = (uint)TempMax(s) });
        return o;
    }

    /// <summary>The tree is open (StoneAreaData.UnlockItemID 100000008 in the bag, like the client's own check).</summary>
    static bool PageOpen(PlayerSave s, M.StoneAreaDataConfigure a) => a.UnlockItemID == 0 || Account.Have(s, (uint)a.UnlockItemID) > 0;

    // box conditions: player level (50001000: Lv5) or a function opened by another box (50001001: 二段ジャンプ)
    static long AchieveCount(PlayerSave s, M.AchieveConfigure a) => a.NewAchieveCondition switch
    {
        (int)EAchieveCondition.PlayerLv => s.Level,
        (int)EAchieveCondition.ItemNum => a.Param.Count == 0 ? 0 : Account.Have(s, (uint)a.Param[0]),
        _ => s.AchieveCounts.GetValueOrDefault((uint)a.ID),
    };

    public static List<IMessage> PageReward(PlayerSave s, AbilityBadgePageRewardReq q)
    {
        var area = Area(q.Page);
        if (area == null) return new() { new AbilityBadgePageRewardRsp { Status = StatusCode.CfgNotFound, Page = q.Page } };
        var pg = Page(s, q.Page);
        if (pg.Rewarded || pg.Boxes.Count < area.UnlockCount || !PageOpen(s, area)) return new() { new AbilityBadgePageRewardRsp { Status = StatusCode.BadReq, Page = q.Page } };
        pg.Rewarded = true;
        var g = new Field.Grants();
        Field.Give(s, PageRewardItem, PageRewardNum, g);
        var rsp = new AbilityBadgePageRewardRsp { Status = StatusCode.Ok, Page = q.Page };
        rsp.Items.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }

    /// <summary>Collection achievements of a field: one of the field's moon stones each.</summary>
    public static List<IMessage> AchieveReward(PlayerSave s, AbilityBadgeAchieveRewardReq q)
    {
        Recount(s);
        ImportLogs(s);
        var g = new Field.Grants();
        var rsp = new AbilityBadgeAchieveRewardRsp { Status = StatusCode.Ok };
        foreach (var id in q.AchieveIds.Distinct())
        {
            var area = Stones.Value.StoneAreaData.Datas.FirstOrDefault(a => AchieveIds(a).Contains(id));
            if (area == null || !PageOpen(s, area) || s.Ext.BadgeAchRewarded.Contains(id) || !GameData.Achieves.TryGetValue((int)id, out var ac) || Count(s, id) < Math.Max(1, ac.CountParam)) continue;
            s.Ext.BadgeAchRewarded.Add(id);
            rsp.AchieveIds.Add(id);
            Field.Give(s, (uint)area.ItemID, 1, g);
        }
        if (rsp.AchieveIds.Count == 0) return new() { new AbilityBadgeAchieveRewardRsp { Status = StatusCode.BadReq } };
        rsp.Items.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ abilities
    /// <summary>Called when an item is put in the bag: an ability unlock item opens its ability (level 0).</summary>
    public static void OnItem(PlayerSave s, uint itemId)
    {
        if (GameData.Tag((int)itemId) != (int)EBagItemTag.UnlockAbilityItem) return;
        foreach (var a in Abilities.Value.Where(a => a.NeedItemID == itemId))
            if (s.Abilities.TryAdd((uint)a.ID, 0))
            {
                s.PendingNotices.Add(new PlayerAbilityUnlockNotice { Status = StatusCode.Ok, AbilityId = (uint)a.ID });
                Log.Info($"能力 {a.ID} を解放");
            }
    }

    public static List<IMessage> AbilityLevelUp(PlayerSave s, PlayerAbilityLevelUpReq q)
    {
        var a = Abilities.Value.FirstOrDefault(x => x.ID == q.AbilityId);
        if (a == null) return new() { new PlayerAbilityLevelUpRsp { Status = StatusCode.CfgNotFound } };
        // only an ability opened by its unlock item (OnItem) can be raised
        if (!s.Abilities.TryGetValue(q.AbilityId, out var lv)) return new() { new PlayerAbilityLevelUpRsp { Status = StatusCode.BadReq, Ability = new PlayerAbility { AbilityId = q.AbilityId } } };
        var cur = new PlayerAbility { AbilityId = q.AbilityId, Level = lv };
        var next = a.LevelInfo.FirstOrDefault(l => l.Level == lv + 1);
        if (next == null) return new() { new PlayerAbilityLevelUpRsp { Status = StatusCode.BadReq, Ability = cur } };
        var used = new List<ItemDetail>();
        if (!Account.Consume(s, (uint)next.CostItemID, next.CostCount, used)) return new() { new PlayerAbilityLevelUpRsp { Status = StatusCode.ItemNotEnough, Ability = cur } };
        // the stat item of the previous level is replaced by the new one
        var prev = a.LevelInfo.FirstOrDefault(l => l.Level == lv);
        if (prev != null && prev.RewardItemID != 0) Account.Consume(s, (uint)prev.RewardItemID, 1, used);
        int before = TempMax(s);
        s.Abilities[q.AbilityId] = lv + 1;
        var g = new Field.Grants();
        Field.Give(s, (uint)next.RewardItemID, 1, g);
        foreach (var c in used) g.Pack.Insert(0, c);
        var rsp = new PlayerAbilityLevelUpRsp { Status = StatusCode.Ok, Ability = new PlayerAbility { AbilityId = q.AbilityId, Level = lv + 1 } };
        rsp.Items.AddRange(g.Shown);
        Log.Info($"能力 {q.AbilityId} を Lv{lv + 1} に強化");
        var o = Field.WithPack(rsp, g, s, Account.Progress(s, EAchieveCondition.AbilityPromotion, 0));
        o.Insert(0, new PlayerAbilityUnlockNotice { Status = StatusCode.Ok, AbilityId = q.AbilityId }); // the client refreshes the node
        if (TempMax(s) != before) o.Add(new PackNotice { Status = StatusCode.Ok, TempPackMaxSize = (uint)TempMax(s) });
        return o;
    }

    // ------------------------------------------------------------ 探索バッグ (temporary bag)
    /// <summary>The fields that have a ラプラスツリー page (桜庭, ベハイム, ケーキ, event fields ...).</summary>
    public static bool IsField(uint scene) => Area(scene) != null;

    public static int TempMax(PlayerSave s) =>
        Data.Value.bagBase + Data.Value.bag.Sum(b => s.Items.GetValueOrDefault(uint.Parse(b.Key)) > 0 ? b.Value : 0);

    static bool TempTag(uint itemId) => (EBagItemTag)GameData.Tag((int)itemId) is EBagItemTag.Material or EBagItemTag.Weapon or EBagItemTag.Armor;

    static uint FreeIndex(PlayerSave s)
    {
        uint i = 1;
        var used = s.Ext.Temp.Select(t => t.Index).ToHashSet();
        while (used.Contains(i)) i++;
        return i;
    }

    public static ItemDetail TempDetail(TempSlot t)
    {
        var d = t.Weapon != null ? Account.WeaponDetail(t.Weapon) : t.Armor != null ? Account.Obtained(Account.ArmorDetail(t.Armor)) : Account.BaseDetail(t.ItemId, t.Num);
        d.PackType = ItemDetail.Types.PackType.TempPack;
        d.MainItem.TempPackIndex = t.Index;
        return d;
    }

    /// <summary>
    /// A pickup in a field: materials stack in one slot, each weapon / module takes a slot. Returns how many could not be
    /// put in (the bag is full: those go straight into the bag, so nothing is lost).
    /// </summary>
    public static long PutTemp(PlayerSave s, uint itemId, long count, List<ItemDetail> changes)
    {
        if (!s.TempPickup || !IsField(s.SceneId) || s.DungeonId != 0 || !TempTag(itemId)) return count;
        var tag = (EBagItemTag)GameData.Tag((int)itemId);
        if (tag == EBagItemTag.Material)
        {
            var slot = s.Ext.Temp.FirstOrDefault(t => t.ItemId == itemId && t.Weapon == null && t.Armor == null);
            if (slot == null)
            {
                if (s.Ext.Temp.Count >= TempMax(s)) return count;
                s.Ext.Temp.Add(slot = new TempSlot { Index = FreeIndex(s), ItemId = itemId });
            }
            slot.Num += count;
            changes.Add(TempDetail(slot));
            return 0;
        }
        while (count > 0 && s.Ext.Temp.Count < TempMax(s))
        {
            var slot = new TempSlot { Index = FreeIndex(s), ItemId = itemId };
            if (tag == EBagItemTag.Weapon) Account.ApplyRolled(slot.Weapon = new WeaponSave { Instance = s.NextInstanceId++, WeaponId = itemId });
            else Account.ApplyRolled(slot.Armor = new ArmorSave { Instance = s.NextInstanceId++, ArmorId = itemId });
            s.Ext.Temp.Add(slot);
            changes.Add(TempDetail(slot));
            count--;
        }
        return count;
    }

    /// <summary>Everything in the temporary bag goes into the bag (back in ガーデン・ロータ, or 一括で収納).</summary>
    public static List<ItemDetail> StoreAll(PlayerSave s)
    {
        var o = new List<ItemDetail>();
        foreach (var t in s.Ext.Temp.OrderBy(t => t.Index))
        {
            if (t.Weapon != null) { s.Weapons.Add(t.Weapon); o.Add(Account.WeaponDetail(t.Weapon)); }
            else if (t.Armor != null) { s.Armors.Add(t.Armor); o.Add(Account.ArmorDetail(t.Armor)); }
            else
            {
                s.Items[t.ItemId] = s.Items.GetValueOrDefault(t.ItemId) + t.Num;
                o.RemoveAll(d => d.MainItem?.BaseItem != null && d.MainItem.ItemId == t.ItemId);
                o.Add(Account.BaseDetail(t.ItemId, s.Items[t.ItemId]));
            }
        }
        if (s.Ext.Temp.Count > 0) Log.Info($"探索バッグの {s.Ext.Temp.Count} 枠をバッグへ移動");
        s.Ext.Temp.Clear();
        return o;
    }

    /// <summary>PackNotice that empties the temporary bag (sent when entering ガーデン・ロータ); null when it was empty.</summary>
    public static PackNotice? ClearNotice(PlayerSave s)
    {
        if (s.Ext.Temp.Count == 0) return null;
        var n = new PackNotice { Status = StatusCode.Ok, IsClearTempPack = true };
        n.Items.AddRange(StoreAll(s));
        return n;
    }

    static TempPack TempPb(PlayerSave s)
    {
        var p = new TempPack { MaxSize = (uint)TempMax(s) };
        foreach (var t in s.Ext.Temp.OrderBy(t => t.Index)) p.ItemInfos.Add(TempDetail(t).MainItem);
        return p;
    }

    public static List<IMessage> TempDrop(PlayerSave s, TempPackItemDropReq q)
    {
        if (s.Ext.Temp.RemoveAll(t => t.Index == q.Index) == 0) return new() { new TempPackItemDropRsp { Status = StatusCode.BadReq, TempPack = TempPb(s) } };
        return new() { new TempPackItemDropRsp { Status = StatusCode.Ok, TempPack = TempPb(s) } };
    }

    public static List<IMessage> TempSort(PlayerSave s)
    {
        uint i = 1;
        foreach (var t in s.Ext.Temp.OrderBy(t => GameData.Tag((int)t.ItemId)).ThenBy(t => t.ItemId).ToList()) t.Index = i++;
        return new() { new TempPackSortRsp { Status = StatusCode.Ok, TempPack = TempPb(s) } };
    }

    public static List<IMessage> TempStore(PlayerSave s)
    {
        var items = StoreAll(s);
        var rsp = new TempPackItemStoreRsp { Status = StatusCode.Ok };
        rsp.Items.AddRange(items);
        var n = new PackNotice { Status = StatusCode.Ok, IsClearTempPack = true };
        n.Items.AddRange(items);
        return new() { rsp, n };
    }
}

public sealed class BadgePageSave
{
    public HashSet<uint> Boxes { get; set; } = new();
    public bool Rewarded { get; set; }
}

public sealed class TempSlot
{
    public uint Index { get; set; }
    public uint ItemId { get; set; }
    public long Num { get; set; }
    public WeaponSave? Weapon { get; set; }
    public ArmorSave? Armor { get; set; }
}
