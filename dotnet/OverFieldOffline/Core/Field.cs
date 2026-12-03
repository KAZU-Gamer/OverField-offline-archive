using System.Collections;
using System.Reflection;
using System.Text.Json;
using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Field acquisition for generated accounts. Everything here is one-time on the live server
/// (landmarks, collectibles, one-time chests, warp points), so state is saved and never granted twice.
///
/// Client facts this relies on (disassembly of the 2026-12 client):
///  * SceneAreaSystem.OnSceneAreaStateUnlockCallback reads rsp.area (and area.items) without checking the
///    status -> AreaUnlockRsp must always carry the area, also when it was already unlocked.
///  * SceneCollectionsSystem.OnCollectedItemCallback walks rsp.collections[].itemMap keys (CollectionItem ID)
///    to mark the object collected, and shows the pickup when rsp.items is not empty.
///
/// Response "items" carry the granted amount; PackNotice carries the bag totals.
/// </summary>
public static class Field
{
    // ------------------------------------------------------------ master data
    sealed class AreaInfo
    {
        public uint Scene, Area; public int UnlockPool, LevelId;
        public List<(int Level, int MissionPool)> Levels = new();
    }

    static readonly Lazy<Dictionary<uint, AreaInfo>> Areas = new(() =>
    {
        var t = GameData.LoadTable<M.AllAreaDatas>("Area");
        var lv = t.AreaLevelData.Datas.ToDictionary(x => x.ID, x => x.AreaLevelDataGroup.Select(g => (g.Level, g.MissionPoolID)).OrderBy(g => g.Level).ToList());
        var d = new Dictionary<uint, AreaInfo>();
        foreach (var sc in t.AreaData.Datas)
            foreach (var a in sc.AreaDataGroup)
                d[(uint)a.AreaID] = new AreaInfo
                {
                    Scene = (uint)sc.ID, Area = (uint)a.AreaID, UnlockPool = a.UnlockPoolID, LevelId = a.AreaLevelID,
                    Levels = lv.TryGetValue(a.AreaLevelID, out var l) ? l : new() { (1, 0) },
                };
        return d;
    });

    /// <summary>Area -> related collectibles / challenges / riddles (AreaRelationData), for area missions.</summary>
    sealed class AreaRel { public HashSet<uint> Collect = new(), Challenges = new(), Riddles = new(); public HashSet<int> Scenic = new(); }
    static readonly Lazy<Dictionary<uint, AreaRel>> AreaRels = new(() =>
    {
        var t = GameData.LoadTable<M.AllAreaDatas>("Area");
        var d = new Dictionary<uint, AreaRel>();
        foreach (var r in t.AreaRelationData.Datas)
        {
            var a = new AreaRel();
            foreach (var g in r.AreaRelationDataGroup)
            {
                foreach (var id in new[] { g.CollectFileID, g.CollectItemID, g.CollectBookID, g.CollectTapeID, g.CollectPortalID, g.CollectDataID })
                    if (id != 0) a.Collect.Add((uint)id);
                if (g.ChallengeID != 0) a.Challenges.Add((uint)g.ChallengeID);
                if (g.RiddleID != 0) a.Riddles.Add((uint)g.RiddleID);
                if (g.ScenicID != 0) a.Scenic.Add(g.ScenicID);
            }
            d[(uint)r.ID] = a;
        }
        return d;
    });

    static readonly Lazy<Dictionary<uint, uint>> CollectArea = new(() =>
    {
        var d = new Dictionary<uint, uint>();
        foreach (var (area, rel) in AreaRels.Value) foreach (var c in rel.Collect) d.TryAdd(c, area);
        return d;
    });

    static readonly Lazy<Dictionary<int, List<int>>> AreaMissions = new(() =>
        GameData.LoadTable<M.AllAreaDatas>("Area").AreaMissionData.Datas
            .ToDictionary(x => x.ID, x => x.AreaMissionDataGroup.Select(g => g.AchieveConditionID).ToList()));

    static readonly Lazy<M.AllCollectionItemDatas> CollTables = new(() => GameData.LoadTable<M.AllCollectionItemDatas>("CollectionItem"));
    static readonly Lazy<Dictionary<uint, uint>> CollectionTypes = new(() =>
        CollTables.Value.CollectionItem.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => (uint)g.First().NewCollectionType));

    /// <summary>Claimable reward per collectible (RewardID of the type sheet).</summary>
    static readonly Lazy<Dictionary<uint, int>> CollectionRewards = new(() =>
    {
        var t = CollTables.Value; var d = new Dictionary<uint, int>();
        foreach (var x in t.CollectionItemFile.Datas) if (x.RewardID != 0) d[(uint)x.ID] = x.RewardID;
        foreach (var x in t.CollectionItemItem.Datas) if (x.RewardID != 0) d[(uint)x.ID] = x.RewardID;
        foreach (var x in t.CollectionItemBook.Datas) if (x.RewardID != 0) d[(uint)x.ID] = x.RewardID;
        foreach (var x in t.CollectionItemData.Datas) if (x.RewardID != 0) d[(uint)x.ID] = x.RewardID;
        foreach (var x in t.CollectItemPhotoItem.Datas) if (x.RewardID != 0) d[(uint)x.ID] = x.RewardID;
        return d;
    });

    /// <summary>Collection types whose reward has no separate claim (portal, crystal, photo item).</summary>
    static readonly HashSet<uint> AutoRewardTypes = new() { 5, 8, 9 };

    /// <summary>Collection level sheets (Level table) per collection type: scene -> NeedExp per level.</summary>
    static readonly Lazy<Dictionary<(uint Type, uint Scene), List<int>>> CollectionLevels = new(() =>
    {
        var all = GameData.LoadTable<M.AllLevelDatas>("Level");
        var sheets = new (uint, string)[] { (1, "FileLevel"), (2, "CollectItemLevel"), (3, "BookLevel"), (4, "TapeLevel"), (5, "PortalLevel"), (6, "DataLevel"), (7, "PhotoLevel"), (8, "CrystalLevel"), (9, "PhotoItemLevel") };
        var d = new Dictionary<(uint, uint), List<int>>();
        foreach (var (type, name) in sheets)
        {
            var f = M.AllLevelDatas.Descriptor.FindFieldByName(name);
            if (f?.Accessor.GetValue(all) is not IMessage sheet) continue;
            if (sheet.Descriptor.FindFieldByName("datas")?.Accessor.GetValue(sheet) is not IList rows) continue;
            foreach (IMessage row in rows)
            {
                var fields = row.Descriptor.Fields.InFieldNumberOrder();
                var id = Convert.ToUInt32(fields[0].Accessor.GetValue(row));
                if (fields.Count < 2 || fields[1].Accessor.GetValue(row) is not IList infos) continue;
                var need = new List<int>();
                foreach (IMessage inf in infos)
                    need.Add(Convert.ToInt32(inf.Descriptor.FindFieldByName("NeedExp")?.Accessor.GetValue(inf) ?? 0));
                d[(type, id)] = need;
            }
        }
        return d;
    });

    /// <summary>Static chests: scene -> (index, box id) from ScenesConfigAsset.CollectionTreasureInfos.</summary>
    static readonly Lazy<Dictionary<uint, Dictionary<uint, uint>>> SceneBoxes = new(() =>
    {
        using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("scene_boxes.json")!;
        var raw = JsonSerializer.Deserialize<Dictionary<string, List<uint[]>>>(st)!;
        return raw.ToDictionary(k => uint.Parse(k.Key), k => k.Value.GroupBy(x => x[0]).ToDictionary(g => g.Key, g => g.First()[1]));
    });

    static readonly Lazy<M.AllTreasureBoxDatas> BoxTables = new(() => GameData.LoadTable<M.AllTreasureBoxDatas>("TreasureBox"));
    static readonly Lazy<Dictionary<int, List<int>>> BoxRefresh = new(() =>
        BoxTables.Value.CollectionTreasureBox.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().RefreshTime.ToList()));
    static readonly Lazy<Dictionary<int, int>> BoxTypes = new(() =>
        BoxTables.Value.TreasureBox.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().NewTreasureBoxType));

    /// <summary>Default refresh of a chest without a CollectionTreasureBox row (4 h).</summary>
    const int DefaultRefreshSeconds = 14400;

    /// <summary>Fixed chest contents (tutorial / reference server).</summary>
    static readonly Dictionary<uint, (uint Item, long Num)[]> FixedBoxRewards = new()
    {
        [30001] = new[] { (101u, 10L) }, [30002] = new[] { (102u, 10L) },
        [3001] = new[] { (101u, 100L) }, [3002] = new[] { (101u, 1000L) },
    };

    sealed class ManualFlag { public uint Flag, Scene; public int UnlockReward; public bool Dungeon; }
    static readonly Lazy<Dictionary<uint, ManualFlag>> ManualFlags = new(() =>
    {
        var t = GameData.LoadTable<M.AllManualDatas>("Manual");
        var d = new Dictionary<uint, ManualFlag>();
        foreach (var m in t.Manual.Datas)
            foreach (var i in m.ManualItems)
                if (i.FlagID != 0) d.TryAdd((uint)i.FlagID, new ManualFlag { Flag = (uint)i.FlagID, Scene = (uint)i.TransferSceneID, UnlockReward = i.UnLockRewardID });
        foreach (var m in t.ManualDungeon.Datas)
            foreach (var i in m.ManualDungeonItems)
                if (i.FlagID != 0) d.TryAdd((uint)i.FlagID, new ManualFlag { Flag = (uint)i.FlagID, Scene = (uint)i.TransferSceneID, UnlockReward = i.UnLockRewardID, Dungeon = !i.IsShowUnlock });
        return d;
    });

    sealed class FlagRow { public uint Id, Scene; public int Icon; }
    static readonly Lazy<List<FlagRow>> Flags = new(() =>
        GameData.LoadTable<M.AllFlagDatas>("Flag").Flag.Datas.Select(x => new FlagRow { Id = (uint)x.ID, Scene = (uint)x.SceneID, Icon = x.IconID }).ToList());

    static readonly Lazy<M.AllGatherDatas> GatherTables = new(() => GameData.LoadTable<M.AllGatherDatas>("Gather"));
    static readonly Lazy<Dictionary<int, M.GatherRewardConfigure>> GatherRewards = new(() =>
        GatherTables.Value.GatherReward.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First()));
    /// <summary>GatherReward id -> (gather group id, weapon type).</summary>
    static readonly Lazy<Dictionary<int, (uint Group, int WeaponType)>> GatherNodes = new(() =>
    {
        var d = new Dictionary<int, (uint, int)>();
        foreach (var g in GatherTables.Value.Gather.Datas)
            foreach (var i in g.GatherGroupInfo) d.TryAdd(i.Reward, ((uint)g.ID, i.NewWeaponType));
        return d;
    });

    static readonly Lazy<Dictionary<int, int>> MonsterPools = new(() =>
        GameData.LoadTable<M.AllMonsterDatas>("Monster").MonsterCharacterData.Datas.Where(x => x.RewardPoolID != 0)
            .GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().RewardPoolID));

    static readonly Lazy<Dictionary<uint, M.RiddleConfigure>> Riddles = new(() =>
        GameData.LoadTable<M.AllRiddleDatas>("Riddle").Riddle.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));

    // ------------------------------------------------------------ helpers
    /// <summary>Granted items: Shown = amounts for the response, Pack = bag totals for PackNotice.</summary>
    public sealed class Grants
    {
        public readonly List<ItemDetail> Shown = new(), Pack = new();
        public bool Any => Shown.Count > 0;
    }

    public static void Give(PlayerSave s, uint id, long num, Grants g)
    {
        if (id == 0 || num <= 0) return;
        int before = g.Pack.Count;
        Account.Grant(s, id, num, g.Pack);
        if (id == Account.ExpItem) { g.Shown.Add(Account.BaseDetail(id, num)); return; }
        foreach (var d in g.Pack.Skip(before))
        {
            var c = d.Clone();
            if (c.MainItem?.BaseItem != null) c.MainItem.BaseItem.Num = c.MainItem.ItemId == id ? num : c.MainItem.BaseItem.Num;
            g.Shown.Add(c);
        }
    }

    /// <summary>RewardPool -> RewardItemPool items; falls back to the id as a RewardItemPool.</summary>
    public static List<(uint Item, long Num)> Roll(PlayerSave s, int poolId)
    {
        var o = new List<(uint, long)>();
        if (poolId == 0 || poolId == 999999999) return o;
        IEnumerable<int> itemPools = GameData.RewardPools.TryGetValue(poolId, out var p)
            ? p.RewardPoolGroup.Select(x => x.RewardPoolGroupID) : new[] { poolId };
        foreach (var ip in itemPools)
        {
            if (!GameData.RewardItemPools.TryGetValue(ip, out var items)) continue;
            foreach (var it in items.RewardItemPoolGroup)
            {
                if (it.ItemID == 0) continue;
                if (it.MinLevelLimit > 0 && s.Level < it.MinLevelLimit) continue;
                if (it.MaxLevelLimit > 0 && s.Level > it.MaxLevelLimit) continue;
                var lo = Math.Max(1, Math.Min(it.ItemMinCount, Math.Max(it.ItemMinCount, it.ItemMaxCount)));
                var hi = Math.Max(lo, it.ItemMaxCount);
                o.Add(((uint)it.ItemID, Random.Shared.Next(lo, hi + 1)));
            }
        }
        return o;
    }

    static void GivePool(PlayerSave s, int poolId, Grants g)
    {
        foreach (var (i, n) in Roll(s, poolId)) Give(s, i, n, g);
    }

    static ItemDetail Shown(uint id, long num)
    {
        var d = Account.BaseDetail(id, num);
        return d;
    }

    internal static List<IMessage> WithPack(IMessage rsp, Grants g, PlayerSave s, IEnumerable<QuestSave>? quests = null)
    {
        var o = new List<IMessage> { rsp };
        if (g.Pack.Count > 0) { var pack = new PackNotice { Status = StatusCode.Ok }; pack.Items.AddRange(g.Pack.Where(x => x.MainItem?.ItemId != Account.ExpItem)); if (pack.Items.Count > 0) o.Add(pack); }
        var q = (quests ?? Enumerable.Empty<QuestSave>()).Concat(ItemQuests(s, g)).DistinctBy(x => x.Id).ToList();
        if (q.Count > 0) { var n = new QuestNotice { Status = StatusCode.Ok }; foreach (var x in q) n.Quests.Add(Account.QuestPb(x)); o.Add(n); }
        return o;
    }

    /// <summary>GetItem / ItemNum conditions for what was just granted.</summary>
    static IEnumerable<QuestSave> ItemQuests(PlayerSave s, Grants g)
    {
        var changed = new List<QuestSave>();
        foreach (var d in g.Shown)
        {
            var id = d.MainItem?.ItemId ?? 0; if (id == 0) continue;
            var n = (uint)Math.Max(1, d.MainItem?.BaseItem?.Num ?? 1);
            changed.AddRange(Account.Progress(s, EAchieveCondition.GetItem, id, n, requireParam: true));
            changed.AddRange(Account.ProgressSet(s, EAchieveCondition.ItemNum, id, (uint)Math.Min(uint.MaxValue, s.Items.GetValueOrDefault(id))));
        }
        return changed;
    }

    /// <summary>Start count-type conditions of a newly added quest from the current state.</summary>
    public static void SyncQuest(PlayerSave s, QuestSave q)
    {
        foreach (var c in q.Conds)
        {
            if (!GameData.Achieves.TryGetValue((int)c.Id, out var a)) continue;
            var p = a.Param.Count > 0 ? (uint)a.Param[0] : 0;
            ulong v = (EAchieveCondition)a.NewAchieveCondition switch
            {
                EAchieveCondition.AreaUlockNum => (ulong)s.Field.Areas.Count(x => x.Value.Rewarded && (p == 0 || x.Value.SceneId == p)),
                EAchieveCondition.ItemNum => (ulong)Math.Max(0, s.Items.GetValueOrDefault(p)),
                EAchieveCondition.DeliveryPointNum => (ulong)s.Field.Flags.Count,
                EAchieveCondition.ManualIdnum => p != 0 && s.Field.Flags.ContainsKey(p) ? 1UL : 0,
                EAchieveCondition.ActivationArea => p != 0 ? (s.Field.Areas.TryGetValue(p, out var ar) && ar.Rewarded ? 1UL : 0) : (ulong)s.Field.Areas.Count(x => x.Value.Rewarded),
                _ => 0,
            };
            if (v == 0) continue;
            c.Progress = (uint)Math.Min(v, (ulong)Math.Max(1, a.CountParam));
            if (c.Progress >= Math.Max(1, a.CountParam)) c.Status = (int)QuestStatus.Finish;
        }
        if (q.Conds.Count > 0 && q.Conds.All(c => c.Status == (int)QuestStatus.Finish)) q.Status = (int)QuestStatus.Completed;
    }

    static uint SceneOfCollection(uint id)
    {
        var region = id / 1000 % 100;
        return region switch { 0 => Account.TutorialScene, 99 => Account.HomeScene, _ => region };
    }

    static uint CollectionType(uint id) => CollectionTypes.Value.GetValueOrDefault(id);

    // ------------------------------------------------------------ scene data
    public static void FillScene(PlayerSave s, SceneData d)
    {
        var f = s.Field;
        var scene = s.SceneId;
        foreach (var (id, a) in f.Areas.Where(x => x.Value.SceneId == scene).OrderBy(x => x.Key))
            d.Areas.Add(AreaPb(id, a));
        foreach (var grp in f.Collected.Where(x => SceneOfCollection(x.Key) == scene).GroupBy(x => CollectionType(x.Key)).Where(g => g.Key != 0).OrderBy(g => g.Key))
            d.Collections.Add(CollectionPb(s, grp.Key, scene, grp.Select(x => x.Key)));
        foreach (var (id, c) in f.Challenges) d.Challenges.Add(new ChallengeData { ChallengeId = id, State = (BattleState)c.State, UseTime = c.UseTime, Star = c.Star });
        foreach (var (id, r) in f.Riddles) d.Riddles.Add(new RiddleData { RiddleId = id, IsWin = r.Win, State = (BattleState)r.State });
        d.TreasureBoxes.AddRange(ScenesBoxes(s, scene));
        d.RegionVoices.AddRange(f.Voices.OrderBy(x => x));
        d.FlagIds.AddRange(VisibleFlags(s, scene));
        World.FillScene(s, d);
        // the live server leaves currentGatherGroupId at 0 (retest_state_equipment_2303 capture)
        foreach (var l in GatherLimits(s, scene)) d.GatherLimits.Add(l);
    }

    // ------------------------------------------------------------ landmarks (エリア)
    static Pb.AreaData AreaPb(uint id, AreaSave a) => new()
    {
        AreaId = id, AreaState = (Pb.AreaData.Types.AreaState)a.State, Level = Math.Max(1, a.Level),
    };

    public static List<IMessage> AreaUnlock(PlayerSave s, AreaUnlockReq req)
    {
        var g = new Grants();
        var quests = new List<QuestSave>();
        Areas.Value.TryGetValue(req.AreaId, out var info);
        if (!s.Field.Areas.TryGetValue(req.AreaId, out var a))
        {
            a = new AreaSave { SceneId = info?.Scene ?? s.SceneId, Level = 1, State = 1 };
            s.Field.Areas[req.AreaId] = a;
        }
        if (a.State != 1) a.State = 1;
        if (!a.Rewarded)
        {
            a.Rewarded = true;
            if (info != null) GivePool(s, info.UnlockPool, g);
            quests.AddRange(Account.Progress(s, EAchieveCondition.ActivationArea, req.AreaId));
            var count = (uint)s.Field.Areas.Count(x => x.Value.SceneId == a.SceneId && x.Value.Rewarded);
            quests.AddRange(Account.ProgressSet(s, EAchieveCondition.AreaUlockNum, a.SceneId, count));
            Log.Info($"ランドマーク {req.AreaId}（シーン {a.SceneId}）を有効化{(g.Any ? "：" + Describe(g) : "")}");
        }
        var pb = AreaPb(req.AreaId, a);
        foreach (var d in g.Shown) pb.Items.Add(new BaseItem { ItemId = d.MainItem.ItemId, Num = d.MainItem.BaseItem?.Num ?? 1 });
        // always OK with the area: the client callback dereferences rsp.area unconditionally
        return WithPack(new AreaUnlockRsp { Status = StatusCode.Ok, Area = pb }, g, s, quests);
    }

    public static List<IMessage> AreaClose(PlayerSave s, AreaCloseReq req)
    {
        if (s.Field.Areas.TryGetValue(req.AreaId, out var a)) a.State = 0;
        else a = new AreaSave { SceneId = s.SceneId, State = 0 };
        return new() { new AreaCloseRsp { Status = StatusCode.Ok, Area = AreaPb(req.AreaId, a) } };
    }

    /// <summary>Area missions of the current level with progress computed from the saved field state.</summary>
    static List<Achieve> AreaAchieves(PlayerSave s, uint areaId)
    {
        var o = new List<Achieve>();
        if (!Areas.Value.TryGetValue(areaId, out var info)) return o;
        var level = s.Field.Areas.TryGetValue(areaId, out var a) ? a.Level : 1;
        var lv = info.Levels.FirstOrDefault(x => x.Level == level);
        if (lv.MissionPool == 0 || !AreaMissions.Value.TryGetValue(lv.MissionPool, out var conds)) return o;
        foreach (var c in conds)
            o.Add(new Achieve { AchieveId = (uint)c, Count = AchieveCount(s, areaId, c) });
        return o;
    }

    static ulong AchieveCount(PlayerSave s, uint areaId, int achieveId)
    {
        if (!GameData.Achieves.TryGetValue(achieveId, out var cfg)) return 0;
        AreaRels.Value.TryGetValue(areaId, out var rel);
        rel ??= new AreaRel();
        var f = s.Field;
        uint collectType = (EAchieveCondition)cfg.NewAchieveCondition switch
        {
            EAchieveCondition.CollectFile => 1, EAchieveCondition.CollectItem => 2, EAchieveCondition.CollectBook => 3,
            EAchieveCondition.CollectTape => 4, EAchieveCondition.CollectPortal => 5, EAchieveCondition.CollectData => 6, _ => 0,
        };
        if (collectType != 0)
            return (ulong)rel.Collect.Count(id => f.Collected.ContainsKey(id) && CollectionType(id) == collectType);
        return (EAchieveCondition)cfg.NewAchieveCondition switch
        {
            EAchieveCondition.FinishChallenge => (ulong)rel.Challenges.Count(id => f.Challenges.TryGetValue(id, out var c) && c.State == (int)BattleState.Finish),
            EAchieveCondition.FinishRiddle => (ulong)rel.Riddles.Count(id => f.Riddles.TryGetValue(id, out var r) && (r.Win || r.State == (int)BattleState.Finish)),
            _ => 0,
        };
    }

    public static List<IMessage> AreaAchieveList(PlayerSave s, AreaAchieveListReq req)
    {
        var rsp = new AreaAchieveListRsp { Status = StatusCode.Ok, AreaId = req.AreaId };
        rsp.Achieves.AddRange(AreaAchieves(s, req.AreaId));
        return new() { rsp };
    }

    /// <summary>
    /// Level up when the current level's missions are done. Missions that the offline server cannot track
    /// (scenic spots, speed contests, kill counts) do not block, so an area can always be raised.
    /// </summary>
    public static List<IMessage> AreaLevelUp(PlayerSave s, AreaLevelUpReq req)
    {
        if (!s.Field.Areas.TryGetValue(req.AreaId, out var a) || a.State != 1)
            return new() { new AreaLevelUpRsp { Status = StatusCode.AreaNotUnlock, Area = AreaPb(req.AreaId, a ?? new AreaSave { SceneId = s.SceneId, State = 0 }) } };
        Areas.Value.TryGetValue(req.AreaId, out var info);
        var max = info?.Levels.Count > 0 ? info.Levels.Max(x => x.Level) : 1;
        if (a.Level >= max)
            return new() { new AreaLevelUpRsp { Status = StatusCode.AreaLevelLimit, Area = AreaPb(req.AreaId, a) } };
        a.Level++;
        Log.Info($"ランドマーク {req.AreaId} を Lv{a.Level} に強化");
        var quests = Account.Progress(s, EAchieveCondition.UpgradationArea, req.AreaId);
        var rsp = new AreaLevelUpRsp { Status = StatusCode.Ok, Area = AreaPb(req.AreaId, a) };
        rsp.Achieves.AddRange(AreaAchieves(s, req.AreaId));
        return WithPack(rsp, new Grants(), s, quests);
    }

    // ------------------------------------------------------------ collectibles (収集物)
    static CollectionData CollectionPb(PlayerSave s, uint type, uint scene, IEnumerable<uint> ids)
    {
        var c = new CollectionData { Type = type };
        foreach (var id in ids)
            c.ItemMap[id] = new PBCollectionRewardData { ItemId = id, Status = (RewardStatus)s.Field.Collected.GetValueOrDefault(id) };
        var n = s.Field.Collected.Keys.Count(id => CollectionType(id) == type && SceneOfCollection(id) == scene);
        (c.Level, c.Exp) = LevelOf(type, scene, n);
        return c;
    }

    static (uint Level, uint Exp) LevelOf(uint type, uint scene, int count)
    {
        uint level = 1; var exp = count;
        if (CollectionLevels.Value.TryGetValue((type, scene), out var need))
            foreach (var n in need)
            {
                if (n <= 0 || exp < n) break;
                exp -= n; level++;
            }
        return (level, (uint)exp);
    }

    public static List<IMessage> Collecting(PlayerSave s, CollectingReq req)
    {
        var id = req.ItemId;
        var type = CollectionType(id);
        var scene = SceneOfCollection(id);
        var g = new Grants();
        var quests = new List<QuestSave>();
        if (s.Field.Collected.ContainsKey(id))
        {
            // already collected: answer with the saved state so the object stays marked (nothing is granted)
            var again = new CollectingRsp { Status = StatusCode.Ok };
            if (type != 0) again.Collections.Add(CollectionPb(s, type, scene, new[] { id }));
            return new() { again };
        }
        if (type == 0)
            return new() { new CollectingRsp { Status = StatusCode.CfgNotFound } };
        s.Field.Collected[id] = AutoRewardTypes.Contains(type) ? (int)RewardStatus.Reward : (int)RewardStatus.NotReward;
        if (GameData.Items.ContainsKey((int)id)) Give(s, id, 1, g);
        else g.Shown.Add(Shown(id, 1)); // moon pieces etc. are not bag items; still show the pickup
        var cond = type switch
        {
            1 => EAchieveCondition.CollectFile, 2 => EAchieveCondition.CollectItem, 3 => EAchieveCondition.CollectBook,
            4 => EAchieveCondition.CollectTape, 5 => EAchieveCondition.CollectPortal, 6 => EAchieveCondition.CollectData, _ => (EAchieveCondition)0,
        };
        if (cond != 0)
        {
            if (CollectArea.Value.TryGetValue(id, out var area)) quests.AddRange(Account.Progress(s, cond, area));
            quests.AddRange(Account.Progress(s, cond, scene, requireParam: true));
        }
        Log.Info($"収集物 {id} {GameData.ItemName((int)id)}（種類 {type}、シーン {scene}）を取得");
        var rsp = new CollectingRsp { Status = StatusCode.Ok };
        rsp.Collections.Add(CollectionPb(s, type, scene, new[] { id }));
        rsp.Items.AddRange(g.Shown);
        return WithPack(rsp, g, s, quests);
    }

    public static List<IMessage> CollectionReward(PlayerSave s, CollectionRewardReq req)
    {
        var id = req.ItemId;
        if (!s.Field.Collected.TryGetValue(id, out var st))
            return new() { new CollectionRewardRsp { Status = StatusCode.NotCollected, CollectionRewardData = new PBCollectionRewardData { ItemId = id } } };
        if (st == (int)RewardStatus.Reward)
            return new() { new CollectionRewardRsp { Status = StatusCode.CollectionAlreadyRewarded, CollectionRewardData = new PBCollectionRewardData { ItemId = id, Status = RewardStatus.Reward } } };
        s.Field.Collected[id] = (int)RewardStatus.Reward;
        var g = new Grants();
        if (CollectionRewards.Value.TryGetValue(id, out var pool)) GivePool(s, pool, g);
        Log.Info($"収集物 {id} の報酬{(g.Any ? "：" + Describe(g) : "（なし）")}");
        var rsp = new CollectionRewardRsp { Status = StatusCode.Ok, CollectionRewardData = new PBCollectionRewardData { ItemId = id, Status = RewardStatus.Reward } };
        rsp.Items.AddRange(g.Shown);
        return WithPack(rsp, g, s);
    }

    public static List<IMessage> CollectItemIds(PlayerSave s)
    {
        var ids = new SortedSet<uint>(s.ObtainedIds);
        foreach (var (id, n) in s.Items) if (n > 0) ids.Add(id);
        foreach (var c in s.Characters) ids.Add(c.Id);
        foreach (var o in s.Outfits) ids.Add(o);
        foreach (var w in s.Weapons) ids.Add(w.WeaponId);
        ids.Remove(0); ids.Remove(Account.ExpItem);
        var rsp = new GetCollectItemIdsRsp { Status = StatusCode.Ok };
        rsp.ItemIds.AddRange(ids);
        return new() { rsp };
    }

    public static List<IMessage> CollectVoice(PlayerSave s, CollectVoiceRegionReq req)
    {
        var first = s.Field.Voices.Add(req.VoiceId);
        return new() { new CollectVoiceRegionRsp { Status = first ? StatusCode.Ok : StatusCode.RegionVoiceCollected, VoiceId = req.VoiceId } };
    }

    // ------------------------------------------------------------ chests (宝箱)
    static string BoxKey(uint scene, uint index, TreasureBoxLocType loc) => loc == TreasureBoxLocType.Dungeon ? $"d:{scene}:{index}" : $"{scene}:{index}";

    static int RefreshSeconds(uint boxId)
    {
        if (!BoxRefresh.Value.TryGetValue((int)boxId, out var r) || r.Count == 0) return DefaultRefreshSeconds;
        return r[0]; // [0] = one-time
    }

    static IEnumerable<TreasureBoxData> ScenesBoxes(PlayerSave s, uint scene)
    {
        if (!SceneBoxes.Value.TryGetValue(scene, out var boxes)) yield break;
        var now = Commerce.RealNowMs;
        foreach (var (index, boxId) in boxes.OrderBy(x => x.Key))
        {
            var key = BoxKey(scene, index, TreasureBoxLocType.Scene);
            s.Field.Boxes.TryGetValue(key, out var b);
            if (b != null && b.NextRefreshMs > 0 && b.NextRefreshMs <= now && b.Rewards.Count == 0) { s.Field.Boxes.Remove(key); b = null; }
            if (b == null)
            {
                // unopened chests are only listed in the tutorial scene (as the live server does)
                if (scene != Account.TutorialScene) continue;
                yield return new TreasureBoxData { Index = index, BoxId = boxId, Type = (ETreasureBoxType)BoxTypes.Value.GetValueOrDefault((int)boxId, 1), State = TreasureBoxState.Close };
                continue;
            }
            yield return BoxPb(index, b);
        }
    }

    static TreasureBoxData BoxPb(uint index, BoxSave b)
    {
        var d = new TreasureBoxData
        {
            Index = index, BoxId = b.BoxId, Type = (ETreasureBoxType)BoxTypes.Value.GetValueOrDefault((int)b.BoxId, 1),
            State = b.Opened ? TreasureBoxState.Open : TreasureBoxState.Close, NextRefreshTime = b.NextRefreshMs,
        };
        d.Rewards.AddRange(b.Rewards.Select(r => Shown(r.Id, r.Num)));
        return d;
    }

    /// <summary>
    /// Chest contents. Tutorial / reference chests are fixed. The live server's tables for other chests are
    /// not in the client, so: one-time chests give 100 コイン + 5 無償晶石, refreshing chests 10 コイン.
    /// </summary>
    static List<ItemCount> BoxContents(uint boxId, bool oneTime)
    {
        if (FixedBoxRewards.TryGetValue(boxId, out var f)) return f.Select(x => new ItemCount { Id = x.Item, Num = x.Num }).ToList();
        return oneTime
            ? new() { new ItemCount { Id = 101, Num = 100 }, new ItemCount { Id = 102, Num = 5 } }
            : new() { new ItemCount { Id = 101, Num = 10 } };
    }

    public static List<IMessage> TreasureBoxOpen(PlayerSave s, TreasureBoxOpenReq req)
    {
        if (req.BoxType == TreasureBoxType.Dynamic) return DynamicOpen(s, req.TreasureBoxIndex);
        var scene = s.SceneId;
        uint boxId = 0;
        if (SceneBoxes.Value.TryGetValue(scene, out var boxes)) boxes.TryGetValue(req.TreasureBoxIndex, out boxId);
        var key = BoxKey(scene, req.TreasureBoxIndex, req.LocType);
        s.Field.Boxes.TryGetValue(key, out var b);
        if (boxId == 0 && b == null && req.LocType == TreasureBoxLocType.Scene)
            return new() { new TreasureBoxOpenRsp { Status = StatusCode.TreasureBoxNotExist } };
        var now = Commerce.RealNowMs;
        if (b != null && b.NextRefreshMs > 0 && b.NextRefreshMs <= now && b.Rewards.Count == 0) b = null; // refreshed
        var quests = new List<QuestSave>();
        if (b == null)
        {
            if (boxId == 0) boxId = (uint)(req.LocType == TreasureBoxLocType.Dungeon ? 3001 : 0);
            var refresh = RefreshSeconds(boxId);
            b = new BoxSave
            {
                BoxId = boxId, Opened = true, NextRefreshMs = refresh > 0 ? now + refresh * 1000L : 0,
                Rewards = BoxContents(boxId, refresh <= 0),
            };
            s.Field.Boxes[key] = b;
            quests.AddRange(Account.Progress(s, EAchieveCondition.OpenBox, (uint)BoxTypes.Value.GetValueOrDefault((int)boxId, 1)));
            Log.Info($"宝箱 {boxId}（シーン {scene} #{req.TreasureBoxIndex}{(refresh > 0 ? $"、{refresh / 3600.0:0.#}時間で復活" : "、1回限り")}）を開封");
        }
        var rsp = new TreasureBoxOpenRsp { Status = StatusCode.Ok, NextRefreshTime = b.NextRefreshMs };
        rsp.Items.AddRange(b.Rewards.Select(r => Shown(r.Id, r.Num)));
        var o = new List<IMessage> { rsp };
        if (quests.Count > 0) { var n = new QuestNotice { Status = StatusCode.Ok }; foreach (var q in quests) n.Quests.Add(Account.QuestPb(q)); o.Add(n); }
        return o;
    }

    public static List<IMessage> TreasureBoxPickup(PlayerSave s, TreasureBoxPickupReq req)
    {
        var key = req.BoxType == TreasureBoxType.Dynamic ? DynKey(req.BoxIndex) : BoxKey(s.SceneId, req.BoxIndex, req.LocType);
        if (!s.Field.Boxes.TryGetValue(key, out var b) || !b.Opened)
            return new() { new TreasureBoxPickupRsp { Status = StatusCode.TreasureBoxNotExist } };
        var take = new List<ItemCount>();
        if (req.PickIndex < 0) { take.AddRange(b.Rewards); b.Rewards.Clear(); }
        else
        {
            var i = req.PickIndex >= 1 && req.PickIndex <= b.Rewards.Count ? req.PickIndex - 1 : req.PickIndex; // 1-based (0 tolerated)
            if (i < 0 || i >= b.Rewards.Count) return new() { new TreasureBoxPickupRsp { Status = StatusCode.Ok } };
            take.Add(b.Rewards[i]); b.Rewards.RemoveAt(i);
        }
        var g = new Grants();
        foreach (var t in take) Give(s, t.Id, t.Num, g);
        var rsp = new TreasureBoxPickupRsp { Status = StatusCode.Ok };
        rsp.Items.AddRange(g.Shown);
        return WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ dynamic chests (battle / puzzle present boxes)
    static string DynKey(uint index) => $"dyn:{index}";

    static readonly Lazy<HashSet<int>> GameBoxIds = new(() => BoxTables.Value.GameTreasureBox.Datas.Select(x => x.ID).ToHashSet());
    static readonly Lazy<HashSet<int>> RiddleBoxIds = new(() => BoxTables.Value.RiddleTreasureBox.Datas.Select(x => x.ID).ToHashSet());

    /// <summary>
    /// Put rewards into a present box that the client spawns from DynamicTreasureBoxBaseData
    /// (GamePlayRewardManager.OnGamePlayRewardMsg -> ITreasuresSystem.CreateDynamicTreasure(boxId, index, maxQuality)).
    /// The box is opened with TreasureBoxOpenReq{boxType=DYNAMIC, index} and emptied with TreasureBoxPickupReq.
    /// </summary>
    internal static DynamicTreasureBoxBaseData NewDynamicBox(PlayerSave s, uint boxId, List<ItemCount> contents)
    {
        var index = ++s.Field.NextDynamicIndex;
        s.Field.Boxes[DynKey(index)] = new BoxSave { BoxId = boxId, Opened = false, Rewards = contents, Scene = s.SceneId };
        var q = contents.Count == 0 ? 1 : contents.Max(c => GameData.Quality((int)c.Id));
        Log.Info($"報酬の宝箱 {boxId}（#{index}）が出現：{string.Join("、", contents.Select(c => $"{GameData.ItemName((int)c.Id)}×{c.Num}"))}");
        return new DynamicTreasureBoxBaseData { BoxId = boxId, Index = index, MaxQuality = (uint)Math.Max(1, q) };
    }

    static List<IMessage> DynamicOpen(PlayerSave s, uint index)
    {
        if (!s.Field.Boxes.TryGetValue(DynKey(index), out var b))
            return new() { new TreasureBoxOpenRsp { Status = StatusCode.TreasureBoxNotExist } };
        var quests = new List<QuestSave>();
        if (!b.Opened)
        {
            b.Opened = true;
            quests.AddRange(Account.Progress(s, EAchieveCondition.OpenBox, (uint)BoxTypes.Value.GetValueOrDefault((int)b.BoxId, 4)));
        }
        var rsp = new TreasureBoxOpenRsp { Status = StatusCode.Ok };
        rsp.Items.AddRange(b.Rewards.Select(r => Shown(r.Id, r.Num)));
        var o = new List<IMessage> { rsp };
        if (quests.Count > 0) { var n = new QuestNotice { Status = StatusCode.Ok }; foreach (var q in quests) n.Quests.Add(Account.QuestPb(q)); o.Add(n); }
        return o;
    }

    /// <summary>
    /// A present box disappears from the field (AutoDisappear, or logout) and the client cannot spawn it again.
    /// At login, what was left in earlier boxes is put in the bag so a battle reward is never lost.
    /// </summary>
    public static void RecoverDynamicBoxes(PlayerSave s)
    {
        var keys = s.Field.Boxes.Keys.Where(k => k.StartsWith("dyn:")).ToList();
        var g = new Grants();
        foreach (var k in keys)
        {
            var b = s.Field.Boxes[k];
            foreach (var r in b.Rewards) Give(s, r.Id, r.Num, g);
            if (b.Rewards.Count > 0) Log.Info($"未受取の報酬の宝箱 {b.BoxId}（#{k[4..]}）の中身を持ち物へ：{string.Join("、", b.Rewards.Select(r => $"{GameData.ItemName((int)r.Id)}×{r.Num}"))}");
            s.Field.Boxes.Remove(k);
        }
        if (g.Any) foreach (var q in ItemQuests(s, g)) s.PendingQuests.Add(q.Id);
    }

    // ------------------------------------------------------------ exploration (探索度, approximation)
    /// <summary>
    /// Exploration points of a scene: collectibles, landmarks, one-time chests and warp points the player has /
    /// that exist. The live formula is server-side; this counts the same kinds of objects.
    /// </summary>
    public static (int Done, int Total) Exploration(PlayerSave s, uint scene)
    {
        int done = 0, total = 0;
        foreach (var id in CollectionTypes.Value.Keys.Where(id => SceneOfCollection(id) == scene)) { total++; if (s.Field.Collected.ContainsKey(id)) done++; }
        foreach (var a in Areas.Value.Values.Where(a => a.Scene == scene)) { total++; if (s.Field.Areas.TryGetValue(a.Area, out var sa) && sa.Rewarded) done++; }
        if (SceneBoxes.Value.TryGetValue(scene, out var boxes))
            foreach (var (index, boxId) in boxes.Where(b => RefreshSeconds(b.Value) <= 0)) { total++; if (s.Field.Boxes.ContainsKey(BoxKey(scene, index, TreasureBoxLocType.Scene))) done++; }
        foreach (var m in ManualFlags.Value.Values.Where(m => m.Scene == scene && !m.Dungeon)) { total++; if (s.Field.Flags.ContainsKey(m.Flag)) done++; }
        return (done, total);
    }

    public static IEnumerable<uint> ExploredScenes(PlayerSave s) =>
        s.Field.Collected.Keys.Select(SceneOfCollection)
            .Concat(s.Field.Areas.Values.Select(a => a.SceneId))
            .Concat(s.Field.Flags.Keys.Select(f => ManualFlags.Value.TryGetValue(f, out var m) ? m.Scene : 0))
            .Where(x => x != 0).Distinct().OrderBy(x => x);

    // ------------------------------------------------------------ warp points / map flags (Manual)
    static IEnumerable<uint> VisibleFlags(PlayerSave s, uint scene)
    {
        var set = new SortedSet<uint>();
        foreach (var f in Flags.Value.Where(x => x.Scene == scene))
            if (ManualFlags.Value.TryGetValue(f.Id, out var m) ? true : f.Icon == 3 && f.Id != 10002) set.Add(f.Id);
        foreach (var id in s.Field.Flags.Keys) if (Flags.Value.Any(x => x.Id == id && x.Scene == scene)) set.Add(id);
        // battle missions / scenic spots a running quest needs (FlagGroupInfo.RelationID = condition Param)
        foreach (var id in World.ActiveQuestFlags(s)) if (Flags.Value.Any(x => x.Id == id && x.Scene == scene)) set.Add(id);
        set.ExceptWith(s.Field.RemovedFlags.Where(id => !s.Field.Flags.ContainsKey(id)));
        return set;
    }

    static Pb.ManualFlag FlagPb(uint id, int status) => new() { FlagId = id, Status = (RewardStatus)status };

    public static List<IMessage> ManualList(PlayerSave s)
    {
        var rsp = new ManualListRsp { Status = StatusCode.Ok };
        foreach (var (id, st) in s.Field.Flags.OrderBy(x => x.Key)) rsp.Flags.Add(FlagPb(id, st));
        return new() { rsp };
    }

    public static List<IMessage> ManualFlagUnlock(PlayerSave s, ManualFlagUnlockReq req)
    {
        if (s.Field.Flags.TryGetValue(req.FlagId, out var st))
            return new() { new ManualFlagUnlockRsp { Status = StatusCode.Ok, Flag = FlagPb(req.FlagId, st) } }; // idempotent
        if (!ManualFlags.Value.ContainsKey(req.FlagId) && !Flags.Value.Any(x => x.Id == req.FlagId))
            return new() { new ManualFlagUnlockRsp { Status = StatusCode.CfgNotFound } };
        s.Field.Flags[req.FlagId] = (int)RewardStatus.NotReward;
        var quests = Account.Progress(s, EAchieveCondition.ManualIdnum, req.FlagId);
        quests.AddRange(Account.ProgressSet(s, EAchieveCondition.DeliveryPointNum, 0, (uint)s.Field.Flags.Count));
        Log.Info($"ワープポイント {req.FlagId} を有効化");
        return WithPack(new ManualFlagUnlockRsp { Status = StatusCode.Ok, Flag = FlagPb(req.FlagId, (int)RewardStatus.NotReward) }, new Grants(), s, quests);
    }

    public static List<IMessage> ManualFlagReward(PlayerSave s, ManualFlagRewardReq req)
    {
        if (!s.Field.Flags.TryGetValue(req.FlagId, out var st))
            return new() { new ManualFlagRewardRsp { Status = StatusCode.ManualNotUnlock, Flag = FlagPb(req.FlagId, 0) } };
        if (st == (int)RewardStatus.Reward)
            return new() { new ManualFlagRewardRsp { Status = StatusCode.ManualRewarded, Flag = FlagPb(req.FlagId, st) } };
        s.Field.Flags[req.FlagId] = (int)RewardStatus.Reward;
        var g = new Grants();
        if (ManualFlags.Value.TryGetValue(req.FlagId, out var m)) GivePool(s, m.UnlockReward, g);
        Log.Info($"ワープポイント {req.FlagId} の報酬{(g.Any ? "：" + Describe(g) : "（なし）")}");
        var rsp = new ManualFlagRewardRsp { Status = StatusCode.Ok, Flag = FlagPb(req.FlagId, (int)RewardStatus.Reward) };
        rsp.Items.AddRange(g.Shown);
        return WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ gathering (採集)
    static string Today => DateTime.Now.AddHours(-5).ToString("yyyyMMdd"); // daily reset 05:00

    public static uint CurrentGatherGroup() => GatherRuleId();

    static uint GatherRuleId()
    {
        var rules = GatherTables.Value.GatherRule.Datas;
        if (rules.Count == 0) return 0;
        var day = (int)(DateTime.Now.AddHours(-5).Date - new DateTime(2025, 1, 1)).TotalDays;
        return (uint)rules[Math.Abs(day) % rules.Count].ID;
    }

    /// <summary>pb gather type (EGatherType) from the tool's weapon type.</summary>
    static uint GatherType(int weaponType) => weaponType switch { 4 => 0, 5 => 1, 6 => 2, 7 => 3, 8 => 4, 15 => 5, _ => 0 };

    static (uint Normal, uint Lucky) GatherLimit(uint type)
    {
        var rule = GatherTables.Value.GatherRule.Datas.FirstOrDefault(x => x.ID == GatherRuleId());
        if (rule == null) return (0, 0);
        return type switch
        {
            0 => ((uint)rule.FlowerNum, (uint)rule.LuckyFinishflowerNum),
            1 => ((uint)rule.WoodNum, (uint)rule.LuckyFinishwoodNum),
            2 => ((uint)rule.StoneNum, (uint)rule.LuckyFinishstoneNum),
            3 => ((uint)rule.ButterflyNum, (uint)rule.LuckyFinishbutterflyNum),
            4 => ((uint)rule.WaterNum, (uint)rule.LuckyFinishwaterNum),
            _ => ((uint)rule.PickNum, (uint)rule.LuckyFinishpickNum),
        };
    }

    /// <summary>
    /// GatherLimit as the live server sends it: gatherNum = gathers ever made in the scene, gatherLimitNum /
    /// luckyGatherLimitNum = today's gathers counted against the daily limit (the client knows the limit from
    /// GatherRule). Sending the limit itself here (≤ 2.9) told the client the day's gathers were used up, and no
    /// gather node appeared.
    /// </summary>
    static Pb.GatherLimit GatherLimitPb(PlayerSave s, uint scene, uint t) => new()
    {
        GatherType = t,
        GatherNum = s.Field.GatherTotal.GetValueOrDefault($"{scene}:{t}"),
        GatherLimitNum = s.Field.GatherDaily.GetValueOrDefault($"{Today}:{t}"),
        LuckyGatherLimitNum = s.Field.GatherDaily.GetValueOrDefault($"{Today}:L{t}"),
    };

    static IEnumerable<Pb.GatherLimit> GatherLimits(PlayerSave s, uint scene)
    {
        for (uint t = 0; t <= 5; t++) yield return GatherLimitPb(s, scene, t);
    }

    public static List<IMessage> Gather(PlayerSave s, GatherReq req)
    {
        var it = req.GatherItem ?? new GatherItem();
        if (!GatherRewards.Value.TryGetValue(it.Reward, out var reward))
            return new() { new GatherRsp { Status = StatusCode.Fail, Index = it.Index } };
        GatherNodes.Value.TryGetValue(it.Reward, out var node);
        var type = GatherType(node.WeaponType);
        var (limit, luckyLimit) = GatherLimit(type);
        foreach (var k in s.Field.GatherDaily.Keys.Where(k => !k.StartsWith(Today + ":")).ToList()) s.Field.GatherDaily.Remove(k);
        var key = $"{Today}:{type}";
        var count = s.Field.GatherDaily.GetValueOrDefault(key);
        var g = new Grants();
        // over the daily limit the node still breaks, but gives nothing (GATHER_LIMIT)
        if (limit > 0 && count >= limit)
            return new() { new GatherRsp { Status = StatusCode.GatherLimit, Index = it.Index, ItemLevel = 1 } };
        s.Field.GatherDaily[key] = ++count;
        if (it.IsLucky) s.Field.GatherDaily[$"{Today}:L{type}"] = s.Field.GatherDaily.GetValueOrDefault($"{Today}:L{type}") + 1;
        var tk = $"{s.SceneId}:{type}";
        s.Field.GatherTotal[tk] = s.Field.GatherTotal.GetValueOrDefault(tk) + 1;
        var entries = reward.GatherRewardGroupInfo.Where(x => x.Lucky == it.IsLucky && x.ItemID != 0).ToList();
        if (entries.Count == 0) entries = reward.GatherRewardGroupInfo.Where(x => !x.Lucky && x.ItemID != 0).ToList();
        foreach (var e in entries) Give(s, (uint)e.ItemID, Math.Max(1, e.Count), g);
        // gather count per tool (EAchieveCondition 61..66) and gains per item (67..72)
        var gq = Account.Progress(s, (EAchieveCondition)(61 + type), 0);
        foreach (var e in entries) gq.AddRange(Account.Progress(s, (EAchieveCondition)(67 + type), (uint)e.ItemID, (uint)Math.Max(1, e.Count), requireParam: true));
        var gl = GatherLimitPb(s, s.SceneId, type);
        var rsp = new GatherRsp
        {
            Status = StatusCode.Ok, Index = it.Index, ItemLevel = 1,
            GroupGatherLimit = new GroupGatherLimit { GatherGroupId = node.Group, GatherLimit = gl },
            SceneGatherLimit = new SceneGatherLimit { SceneId = s.SceneId },
        };
        rsp.SceneGatherLimit.GatherLimits.AddRange(GatherLimits(s, s.SceneId));
        rsp.Items.AddRange(g.Shown);
        return WithPack(rsp, g, s, gq);
    }

    // ------------------------------------------------------------ monsters and drops
    /// <summary>Drops waiting for PickupReq (per session; lost on logout like the live temp drops).</summary>
    static readonly Dictionary<uint, List<ItemCount>> Drops = new();

    public static List<IMessage> MonsterDead(PlayerSave s, MonsterDeadReq req)
    {
        var quests = Account.Progress(s, EAchieveCondition.KillMonest, req.MonsterId);
        var drop = new DropItem { Index = req.MonsterIndex };
        if (MonsterPools.Value.TryGetValue((int)req.MonsterId, out var pool))
        {
            var items = Roll(s, pool).Select(x => new ItemCount { Id = x.Item, Num = x.Num }).ToList();
            if (items.Count > 0)
            {
                lock (Drops) Drops[req.MonsterIndex] = items;
                drop.Items.AddRange(items.Select(x => Shown(x.Id, x.Num)));
            }
        }
        // no drop -> leave dropItem out (the client skips its drop handling when it is null; an empty one shows an empty drop)
        var o = new List<IMessage> { new MonsterDeadRsp { Status = StatusCode.Ok, MonsterIndex = req.MonsterIndex, DropItem = drop.Items.Count > 0 ? drop : null } };
        if (quests.Count > 0) { var n = new QuestNotice { Status = StatusCode.Ok }; foreach (var q in quests) n.Quests.Add(Account.QuestPb(q)); o.Add(n); }
        return o;
    }

    public static List<IMessage> Pickup(PlayerSave s, PickupReq req)
    {
        List<ItemCount>? take = null;
        lock (Drops)
        {
            if (Drops.TryGetValue(req.DropItemIndex, out var list))
            {
                if (req.PickIndex < 0 || list.Count <= 1) { take = list; Drops.Remove(req.DropItemIndex); }
                else
                {
                    var i = req.PickIndex >= 1 && req.PickIndex <= list.Count ? req.PickIndex - 1 : req.PickIndex;
                    if (i >= 0 && i < list.Count) { take = new() { list[i] }; list.RemoveAt(i); }
                    if (list.Count == 0) Drops.Remove(req.DropItemIndex);
                }
            }
        }
        var g = new Grants();
        foreach (var t in take ?? new()) Give(s, t.Id, t.Num, g);
        var rsp = new PickupRsp { Status = StatusCode.Ok };
        rsp.Items.AddRange(g.Shown);
        return WithPack(rsp, g, s);
    }

    // ------------------------------------------------------------ puzzles and challenges
    public static List<IMessage> RiddleState(PlayerSave s, RiddleStateUpdateReq req)
    {
        if (!s.Field.Riddles.TryGetValue(req.RiddleId, out var r)) s.Field.Riddles[req.RiddleId] = r = new StageSave();
        DynamicTreasureBoxBaseData? box = null;
        r.State = (int)req.BattleState;
        if (req.IsWin) r.Win = true;
        var g = new Grants();
        var quests = new List<QuestSave>();
        if ((req.IsWin || req.BattleState == BattleState.Finish) && !r.Rewarded)
        {
            r.Rewarded = true; r.Win = true; r.State = (int)BattleState.Finish;
            if (Riddles.Value.TryGetValue(req.RiddleId, out var cfg))
            {
                // every riddle has NewGainRewardType = TreasureBox: the reward comes in a RiddleTreasureBox (id = RewardPoolID)
                if (cfg.NewGainRewardType == 1 && RiddleBoxIds.Value.Contains(cfg.RewardPoolID))
                    box = NewDynamicBox(s, (uint)cfg.RewardPoolID, Roll(s, cfg.RewardPoolID).Select(x => new ItemCount { Id = x.Item, Num = x.Num }).ToList());
                else GivePool(s, cfg.RewardPoolID, g);
            }
            quests.AddRange(Account.Progress(s, EAchieveCondition.FinishRiddle, req.RiddleId));
            Log.Info($"謎解き {req.RiddleId} を達成{(g.Any ? "：" + Describe(g) : "")}");
        }
        var rsp = new RiddleStateUpdateRsp { Status = StatusCode.Ok, RiddleData = new RiddleData { RiddleId = req.RiddleId, IsWin = r.Win, State = (BattleState)r.State }, DynamicTreasureBoxBaseInfo = box };
        return WithPack(rsp, g, s, quests);
    }

    public static List<IMessage> ChallengeState(PlayerSave s, ChallengeStateUpdateReq req)
    {
        if (!s.Field.Challenges.TryGetValue(req.ChallengeId, out var c)) s.Field.Challenges[req.ChallengeId] = c = new StageSave();
        var quests = new List<QuestSave>();
        if (c.State != (int)BattleState.Finish || req.BattleState == BattleState.Finish) c.State = (int)req.BattleState;
        if (req.BattleState == BattleState.Finish)
        {
            if (c.UseTime == 0 || (req.UseTime > 0 && req.UseTime < c.UseTime)) c.UseTime = req.UseTime;
            if (!c.Rewarded) { c.Rewarded = true; quests.AddRange(Account.Progress(s, EAchieveCondition.FinishChallenge, req.ChallengeId)); }
        }
        var rsp = new ChallengeStateUpdateRsp { Status = StatusCode.Ok, ChallengeData = new ChallengeData { ChallengeId = req.ChallengeId, State = (BattleState)c.State, UseTime = c.UseTime, Star = c.Star } };
        return WithPack(rsp, new Grants(), s, quests);
    }

    /// <summary>
    /// Battle / gameplay reward (GamePlayRewardReq{rewardId}). The live server answers only with a present box
    /// (box id = rewardId + 2000, a GameTreasureBox row: 1001 -> 3001, 1002 -> 3002); the RewardPool contents
    /// are obtained by opening and picking up that box. Rewards without a box row are granted directly.
    /// </summary>
    public static List<IMessage> GamePlayReward(PlayerSave s, GamePlayRewardReq req)
    {
        var times = Math.Max(1, Math.Min(req.Num, 10));
        var contents = new List<ItemCount>();
        for (uint i = 0; i < times; i++)
            foreach (var (id, n) in Roll(s, (int)req.RewardId))
            {
                var e = contents.FirstOrDefault(c => c.Id == id);
                if (e != null) e.Num += n; else contents.Add(new ItemCount { Id = id, Num = n });
            }
        var boxId = req.RewardId + 2000;
        if (GameBoxIds.Value.Contains((int)boxId))
            return new() { new GamePlayRewardRsp { Status = StatusCode.Ok, DynamicTreasureBoxInfo = NewDynamicBox(s, boxId, contents) } };
        var g = new Grants();
        foreach (var c in contents) Give(s, c.Id, c.Num, g);
        var rsp = new GamePlayRewardRsp { Status = StatusCode.Ok };
        rsp.Items.AddRange(g.Shown);
        return WithPack(rsp, g, s);
    }

    static string Describe(Grants g) =>
        string.Join("、", g.Shown.Select(d => $"{GameData.ItemName((int)d.MainItem.ItemId)}×{d.MainItem.BaseItem?.Num ?? 1}"));
}
