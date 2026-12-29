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
                // first scene wins: AreaData 6 (SceneBattle003_V7_night, not released: Para1 9001 / ShowPara1 999) repeats
                // 3001..3008 of Scene 3 桜庭・夜. ≤ 0.5.2 let 6 overwrite 3, so night landmarks were saved under scene 6
                // and came back undiscovered on re-entry (不具合 2026-12-14)
                d.TryAdd((uint)a.AreaID, new AreaInfo
                {
                    Scene = (uint)sc.ID, Area = (uint)a.AreaID, UnlockPool = a.UnlockPoolID, LevelId = a.AreaLevelID,
                    Levels = lv.TryGetValue(a.AreaLevelID, out var l) ? l : new() { (1, 0) },
                });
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

    /// <summary>Field of a challenge / riddle through its area (AreaRelationData -> AreaData): for the tree's counts.</summary>
    static readonly Lazy<(Dictionary<uint, uint> Challenge, Dictionary<uint, uint> Riddle)> StageScenes = new(() =>
    {
        var ch = new Dictionary<uint, uint>(); var ri = new Dictionary<uint, uint>();
        foreach (var (area, rel) in AreaRels.Value)
        {
            if (!Areas.Value.TryGetValue(area, out var info)) continue;
            foreach (var c in rel.Challenges) ch.TryAdd(c, info.Scene);
            foreach (var r in rel.Riddles) ri.TryAdd(r, info.Scene);
        }
        return (ch, ri);
    });
    internal static uint SceneOfChallenge(uint id) => StageScenes.Value.Challenge.GetValueOrDefault(id);
    internal static uint SceneOfRiddle(uint id) => StageScenes.Value.Riddle.GetValueOrDefault(id);
    /// <summary>Cleared as the map shows it (recorded: Win; played here: Rewarded / Finish).</summary>
    internal static bool Cleared(StageSave x) => x.Win || x.Rewarded || x.State == (int)BattleState.Finish;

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

    /// <summary>Chests inside dungeons (異変フィールド etc.): dungeon -> (index, box id) from ScenesConfigAsset.Dungeons.</summary>
    static readonly Lazy<Dictionary<uint, Dictionary<uint, uint>>> DungeonBoxes = new(() =>
    {
        using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("dungeon_boxes.json")!;
        var raw = JsonSerializer.Deserialize<Dictionary<string, List<uint[]>>>(st)!;
        return raw.ToDictionary(k => uint.Parse(k.Key), k => k.Value.GroupBy(x => x[0]).ToDictionary(g => g.Key, g => g.First()[1]));
    });

    static readonly Lazy<M.AllTreasureBoxDatas> BoxTables = new(() => GameData.LoadTable<M.AllTreasureBoxDatas>("TreasureBox"));
    static readonly Lazy<Dictionary<int, List<int>>> BoxRefresh = new(() =>
        BoxTables.Value.CollectionTreasureBox.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().RefreshTime.ToList()));
    /// <summary>TreasureBox.NewTreasureBoxRewardType: 1 = a chest of the dungeon (normal and red hidden ones), 2 = the boss chest, 4 = ...</summary>
    static readonly Lazy<Dictionary<int, int>> BoxRewardTypes = new(() =>
        BoxTables.Value.TreasureBox.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().NewTreasureBoxRewardType));

    /// <summary>The reward type of a dungeon's chest by its index (0 when unknown).</summary>
    internal static int DungeonBoxRewardType(uint dungeon, uint index) =>
        DungeonBoxes.Value.TryGetValue(dungeon, out var boxes) && boxes.TryGetValue(index, out var id) && BoxRewardTypes.Value.TryGetValue((int)id, out var t) ? t : 0;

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
    /// <summary>ロータ: GatherReward id -> the MainCityGather periods (Time 1…16) it belongs to.</summary>
    static readonly Lazy<Dictionary<int, HashSet<int>>> MainCityPeriods = new(() =>
    {
        var d = new Dictionary<int, HashSet<int>>();
        foreach (var m in GatherTables.Value.MainCityGather.Datas)
            foreach (var t in m.GatherRewardGroupWithTime)
                (d.TryGetValue(t.GatherRewardID, out var h) ? h : d[t.GatherRewardID] = new()).Add(t.Time);
        return d;
    });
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

    /// <summary>Give a chest / drop entry: a rolled weapon / module keeps the stats shown when it was opened.</summary>
    public static void Give(PlayerSave s, ItemCount c, Grants g)
    {
        Account.Rolled = c.Raw;
        try { Give(s, c.Id, c.Num, g); } finally { Account.Rolled = null; }
    }

    public static void Give(PlayerSave s, uint id, long num, Grants g)
    {
        if (id == 0 || num <= 0) return;
        int before = g.Pack.Count;
        var had = new Dictionary<uint, long>(s.Items);
        Account.Grant(s, id, num, g.Pack);
        if (id == Account.ExpItem) { g.Shown.Add(Account.BaseDetail(id, num)); return; }
        foreach (var d in g.Pack.Skip(before))
        {
            // a character only updated (a new tool put in its empty slot) stays in PackNotice, not in the shown rewards
            if (Account.IsEquipUpdate(d)) continue;
            var c = d.Clone();
            // shown = amount given (a conversion, e.g. a duplicate character -> material, gives the difference)
            if (c.MainItem?.BaseItem != null)
                c.MainItem.BaseItem.Num = c.MainItem.ItemId == id ? num : Math.Max(0, c.MainItem.BaseItem.Num - had.GetValueOrDefault(c.MainItem.ItemId));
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
                if (items.RewardItemPoolGroup.Count > 1 && Locked(s, it.ItemID)) continue; // fixed-chest weapon not obtained yet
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

    /// <summary>A chest / drop entry as the live server shows it before pickup: rolled weapons / modules with their stats.</summary>
    static ItemDetail Shown(ItemCount c)
    {
        // decide by the item's own tag: a module's bytes also parse as a WeaponInstance (field 1 = the id), which sent
        // modules as broken weapons and the client then never picked the box up (不具合 2026-12-05)
        var tag = (EBagItemTag)GameData.Tag((int)c.Id);
        if (c.Raw != null && tag == EBagItemTag.Weapon && Account.FromB64<WeaponInstance>(c.Raw) is { WeaponId: not 0 } w && w.WeaponId == c.Id)
            return new ItemDetail { ExtraQuality = (uint)Math.Max(0, GameData.Quality((int)c.Id)), MainItem = new ItemInfo { ItemId = c.Id, ItemTag = EBagItemTag.Weapon, Weapon = w } };
        if (c.Raw != null && tag == EBagItemTag.Armor && Account.FromB64<ArmorInstance>(c.Raw) is { ArmorId: not 0 } a && a.ArmorId == c.Id)
            return new ItemDetail { ExtraQuality = (uint)Math.Max(0, GameData.Quality((int)c.Id)), MainItem = new ItemInfo { ItemId = c.Id, ItemTag = EBagItemTag.Armor, Armor = a } };
        return Shown(c.Id, c.Num);
    }

    internal static List<IMessage> WithPack(IMessage rsp, Grants g, PlayerSave s, IEnumerable<QuestSave>? quests = null)
    {
        var o = new List<IMessage> { rsp };
        if (g.Pack.Count > 0) { var pack = new PackNotice { Status = StatusCode.Ok }; pack.Items.AddRange(g.Pack.Where(x => x.MainItem?.ItemId != Account.ExpItem)); if (pack.Items.Count > 0) o.Add(pack); }
        var q = (quests ?? Enumerable.Empty<QuestSave>()).Concat(ItemQuests(s, g)).Distinct().ToList(); // by reference: abyss quests all have id 0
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
            changed.AddRange(Account.ProgressSet(s, EAchieveCondition.ItemNum, id, (uint)Math.Min(uint.MaxValue, Account.Have(s, id))));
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
                EAchieveCondition.ItemNum => (ulong)Math.Max(0, Account.Have(s, p)),
                EAchieveCondition.DeliveryPointNum => (ulong)s.Field.Flags.Count,
                EAchieveCondition.ManualIdnum => p != 0 && s.Field.Flags.ContainsKey(p) ? 1UL : 0,
                EAchieveCondition.ActivationArea => p != 0 ? (s.Field.Areas.TryGetValue(p, out var ar) && ar.Rewarded ? 1UL : 0) : (ulong)s.Field.Areas.Count(x => x.Value.Rewarded),
                _ => 0,
            };
            if (v == 0) continue;
            c.Progress = (uint)Math.Min(v, (ulong)Math.Max(1, a.CountParam));
            if (c.Progress >= Math.Max(1, a.CountParam)) c.Status = (int)QuestStatus.Finish;
        }
        if (Account.Done(q)) q.Status = (int)QuestStatus.Completed;
    }

    internal static uint SceneOfCollection(uint id)
    {
        // the DLC maps number their collectibles 51 / 52 / 53 (AreaRelationData: 10851xxx belong to the areas of
        // Scene 1001 クリスマス, 10852xxx to 1002 火鍋, 10853xxx to 1003 学園). ≤ 0.5.2 took the region as the scene,
        // so DLC pick-ups were never listed on re-entry, showed up again and the map's progress stayed put
        // (不具合 2026-12-14)
        var region = id / 1000 % 100;
        return region switch { 0 => Account.TutorialScene, 99 => Account.HomeScene, 51 => 1001, 52 => 1002, 53 => 1003, _ => region };
    }

    internal static uint CollectionType(uint id) => CollectionTypes.Value.GetValueOrDefault(id);

    /// <summary>Collection type 8 (crystal) and the item one pick-up gives (103 クリスタル).</summary>
    public const uint CrystalType = 8, CrystalItem = 103;

    /// <summary>
    /// Saves of ≤ 2.31 got no 103 for the crystals picked up in this tool: give one per such crystal, once. Crystals
    /// picked up on the live server (in the recording) are left out: their 103 is already in the recorded bag.
    /// </summary>
    public static long MigrateCrystals(PlayerSave s, ICollection<uint> recorded, List<ItemDetail>? changes = null)
    {
        if (s.Ext.CrystalsMigrated) return 0;
        s.Ext.CrystalsMigrated = true;
        long n = s.Field.Collected.Keys.Count(id => CollectionType(id) == CrystalType && !recorded.Contains(id));
        if (n > 0)
        {
            Account.Grant(s, CrystalItem, n, changes ?? new List<ItemDetail>());
            Log.Info($"拾ったクリスタル {n} 個分のクリスタル（103）を付与しました（2.31 以前のセーブの補填）");
        }
        return n;
    }

    // ------------------------------------------------------------ scene data
    public static void FillScene(PlayerSave s, SceneData d)
    {
        var f = s.Field;
        var scene = s.SceneId;
        FixAreaScenes(s);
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
    /// <summary>
    /// Landmarks saved under another scene than their own (≤ 0.5.2: 桜庭・夜 3001..3008 under scene 6) are moved back,
    /// level and reward state kept. Returns how many were moved.
    /// </summary>
    internal static int FixAreaScenes(PlayerSave s)
    {
        var n = 0;
        foreach (var (id, a) in s.Field.Areas)
            if (Areas.Value.TryGetValue(id, out var info) && info.Scene != a.SceneId) { a.SceneId = info.Scene; n++; }
        if (n > 0) Log.Info($"ランドマーク {n} か所の所属マップを修正しました");
        return n;
    }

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
            o.Add(new Achieve { AchieveId = (uint)c, Count = Math.Max(AchieveCount(s, areaId, c), s.AreaAchieveRecorded.GetValueOrDefault((uint)c)) });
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
            // 景勝地 of the area (AreaRelationData.ScenicID = the ScenicSpot mission id, finished by FlagBattleStateUpdateReq).
            // ≤ 0.5.1 counted 0, so the first mission of every area (10111 = 景勝地 1 つ) never completed and the client
            // offered no level up (不具合 2026-12-13)
            EAchieveCondition.Scenic => (ulong)rel.Scenic.Count(id => f.Missions.TryGetValue((uint)id, out var m) && m.Type == (int)EMissionType.ScenicSpot && m.FinishTimes > 0),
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
        if (type == CrystalType)
        {
            // a crystal (type 8) is one クリスタル (item 103, the ability currency): the collectible shares its name and
            // icon (Item 10800001: TextID / IconID 103) and the 2,501 crystals match the 2,569 the abilities cost. The
            // collectible stays in the bag (PackNotice), the pick-up shows 103 ×1. ≤ 2.31 gave only the collectible,
            // so 103 stayed 0 and no ability could be raised (investigation 2026-12-06)
            if (GameData.Items.ContainsKey((int)id)) Account.Grant(s, id, 1, g.Pack);
            Give(s, CrystalItem, 1, g);
        }
        else if (GameData.Items.ContainsKey((int)id)) Give(s, id, 1, g);
        else g.Shown.Add(Shown(id, 1)); // moon pieces etc. are not bag items; still show the pickup
        // types rewarded on pick-up (5, 8, 9) have no separate claim: a reward of the type sheet comes now, in
        // CollectingRsp.items. Only the 8 photo items (type 9) have one (RewardID 101 = 102 ×10); ≤ 2.30 gave none (2.31)
        if (AutoRewardTypes.Contains(type) && CollectionRewards.Value.TryGetValue(id, out var autoPool)) GivePool(s, autoPool, g);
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

    /// <summary>DungeonEnterRsp.treasureBoxes: every chest of the dungeon, opened ones as opened (live server lists them all).</summary>
    /// <summary>
    /// Index of a dungeon's hidden chest (隠し宝箱, DungeonData.isOpenSecretBox): the chest of kind 2, number 01
    /// (2 DDDDD 2 01 / 5 DDDD 2 01). Its pool holds an inscription: 221111201 -> 20002 汎用・治癒 (recording 2026-12-03,
    /// index 0 there), 211107201 -> 20301 射撃型・増傷 (index 4 in 浮き廊 11107). Before 2026-12-05 index 0 was assumed,
    /// so in 11107 the hidden chest never counted and the HUD said 隠し宝箱が見つかりませんでした (不具合 2026-12-05).
    /// null when the dungeon has no such chest.
    /// </summary>
    internal static uint? SecretBoxIndex(uint dungeon)
    {
        if (!DungeonBoxes.Value.TryGetValue(dungeon, out var boxes)) return null;
        foreach (var (index, boxId) in boxes)
        {
            var t = boxId.ToString();
            if ((t.Length == 9 && t[0] == '2' && t[6..] == "201") || (t.Length == 8 && t[0] == '5' && t[5..] == "201")) return index;
        }
        return null;
    }

    internal static IEnumerable<TreasureBoxData> DungeonBoxList(PlayerSave s, uint dungeon)
    {
        if (!DungeonBoxes.Value.TryGetValue(dungeon, out var boxes)) yield break;
        foreach (var (index, boxId) in boxes.OrderBy(x => x.Key))
        {
            if (s.Field.Boxes.TryGetValue(BoxKey(dungeon, index, TreasureBoxLocType.Dungeon), out var b)) { yield return BoxPb(index, b); continue; }
            yield return new TreasureBoxData { Index = index, BoxId = boxId, Type = (ETreasureBoxType)BoxTypes.Value.GetValueOrDefault((int)boxId, 1) };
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
    /// Reward pool of a chest. The client has no column for it, but the pool ids follow the box ids (2026-12-05,
    /// checked against all 6 chests of 異変フィールド 21111 in the recording of 2026-12-03):
    ///   * 2 DDDDD T NN (dungeon chest, T = kind)       -> 30 W DD (T+4) NN   (221111201 -> 3021161 汎用・治癒)
    ///   * 2 W 11 DD 01 (big chest of 異変フィールド DD)  -> 30 W DD 21         (22111101 -> 3021121)
    ///   * 2 W 11 DD 02 (fixed chest: map or weapon)    -> 3000 (W-1) DD      (22111102 -> 3000111 ラブレター;
    ///     even DD = the minimap items of the field, e.g. 3000002 ファイルマップ)
    ///   * 5 DDDD T NN  (world 5 dungeon chest)         -> 30 5 DD (T+4) NN
    ///   * 1 0S NNN     (one-time red chest of field S) -> 160S NNN           (101001 -> pool 1601001 = マジカルロッド 1403303)
    ///   * 1 0S NN      (refreshing field chest)        -> 10 S 2 NN 1 (or ..0)
    /// 0 = no pool known (the chest keeps the old placeholder contents).
    /// </summary>
    /// <summary>
    /// Reward.WorldLevelPool: the pool of the player's world level (the row with the highest WorldLevel not above it).
    /// Field supply boxes use it (10S2NN0 -> 10S2NN0 … 10S2NN6); the world-level pools hold the same items, only
    /// the module group ID differs. A pool without a row is used as it is.
    /// </summary>
    internal static int ByWorldLevel(PlayerSave s, int pool)
    {
        if (pool == 0 || !GameData.WorldLevelPools.TryGetValue(pool, out var rows) || rows.Count == 0) return pool;
        var pick = rows.LastOrDefault(r => r.WorldLevel <= s.WorldLevel);
        var id = pick.Pool != 0 ? pick.Pool : rows[0].Pool;
        return GameData.RewardPools.ContainsKey(id) ? id : pool;
    }

    static readonly Lazy<Dictionary<uint, uint>> BoxRelate = new(() =>
        BoxTables.Value.TreasureBox.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => (uint)g.First().RelateID));

    /// <summary>
    /// Reward pool of a chest; a chest without its own pool takes the one of its RelateID. The DLC supply boxes have
    /// pools only for 15101 (1512010) and 15201 (1522010), and 15102.. / 15202.. point there (the base fields have one
    /// pool per chest, 1012010..1012090). ≤ 0.5.2 looked for 1512020 … only, so about 80 % of the DLC chests fell back to
    /// 10 coins (不具合 2026-12-14).
    /// </summary>
    internal static int BoxPool(uint boxId)
    {
        var own = OwnBoxPool(boxId);
        return own == 0 && BoxRelate.Value.TryGetValue(boxId, out var rel) && rel != 0 && rel != boxId ? OwnBoxPool(rel) : own;
    }

    static int OwnBoxPool(uint boxId)
    {
        var s = boxId.ToString();
        int P(int id) => GameData.RewardPools.ContainsKey(id) ? id : 0;
        if (s.Length == 9 && s[0] == '2')
        {
            int d = int.Parse(s[1..6]), t = s[6] - '0', nn = int.Parse(s[7..9]);
            return P(3000000 + d / 10000 * 10000 + d % 100 * 100 + (t + 4) * 10 + nn);
        }
        if (s.Length == 8 && s[0] == '2')
        {
            int w = s[1] - '0', dd = int.Parse(s[4..6]), k = int.Parse(s[6..8]);
            return k == 1 ? P(3000000 + w * 10000 + dd * 100 + 21) : P(3000000 + (w - 1) * 100 + dd);
        }
        if (s.Length == 8 && s[0] == '5')
        {
            int d = int.Parse(s[0..5]), t = s[5] - '0', nn = int.Parse(s[6..8]);
            return P(3000000 + d / 10000 * 10000 + d % 100 * 100 + (t + 4) * 10 + nn);
        }
        if (s.Length == 6 && s[0] == '1') return P(1500000 + (int)boxId);
        if (s.Length == 5 && s[0] == '1')
        {
            int sc = int.Parse(s[1..3]), nn = int.Parse(s[3..5]);
            var b = 1000000 + sc * 10000 + 2000 + nn * 10;
            return GameData.WorldLevelPools.ContainsKey(b) ? b : P(b + 1) is var a and not 0 ? a : P(b);
        }
        return 0;
    }

    /// <summary>
    /// Weapons (and other items) that only a fixed chest gives: the red chests of the fields (160xxxx) and the fixed
    /// chests of 異変フィールド (3000xxx). Until one is obtained it never comes out of a random draw (user, 2026-12-05:
    /// 「赤い箱で入手するまではどこからもドロップしない。解放後はフィールドの箱や装備ダンジョンから入手可能」).
    /// </summary>
    static readonly Lazy<HashSet<int>> FixedChestItems = new(() =>
    {
        var o = new HashSet<int>();
        foreach (var p in GameData.RewardPools.Values.Where(p => p.ID is >= 1600000 and < 1700000 or >= 3000000 and < 3001000))
            foreach (var g in p.RewardPoolGroup)
                if (GameData.RewardItemPools.TryGetValue(g.RewardPoolGroupID, out var ip) && ip.RewardItemPoolGroup.Count == 1)
                {
                    var id = ip.RewardItemPoolGroup[0].ItemID;
                    if ((EBagItemTag)GameData.Tag(id) == EBagItemTag.Weapon) o.Add(id);
                }
        return o;
    });

    /// <summary>
    /// A weapon that must not drop yet. In a 訓練項目・模擬フィールド dungeon (paid chest) the dungeon screen's list decides
    /// (requested 2026-12-10): only its hidden rows (ManualRewardItems with NeedItems, shown as 「?」 until one of NeedItems,
    /// the same weapon in any rarity, is obtained) are held back; rows shown from the start and weapons not on the list always
    /// drop. Elsewhere: the fixed-chest weapons until obtained.
    /// </summary>
    internal static bool Locked(PlayerSave s, int itemId)
    {
        if (PaidChest(s.DungeonId) is { } pc) return ListHidden(s, pc.ShowRewardID, itemId);
        return FixedChestItems.Value.Contains(itemId) && !Obtained(s, itemId);
    }

    static bool Obtained(PlayerSave s, int itemId) => s.ObtainedIds.Contains((uint)itemId) || s.Weapons.Any(w => w.WeaponId == itemId);

    /// <summary>A row of the dungeon screen's list still shown as 「?」: it has NeedItems and none of them was obtained.</summary>
    internal static bool ListHidden(PlayerSave s, int showReward, int itemId) =>
        ShowRewards.Value.TryGetValue(showReward, out var rows)
        && rows.Any(r => r.ItemID == itemId && r.NeedItems.Count > 0 && !r.NeedItems.Any(n => Obtained(s, n)));

    /// <summary>
    /// One draw from an item pool: the entries allowed at the player level, without fixed-chest weapons not yet
    /// obtained. Tiers of the same item (コイン 10 … 90) are picked by world level (recording: world level 3 -> 70 each time).
    /// </summary>
    internal static ItemCount? DrawOne(PlayerSave s, int itemPool)
    {
        if (!GameData.RewardItemPools.TryGetValue(itemPool, out var p)) return null;
        var c = p.RewardItemPoolGroup.Where(i => i.ItemID != 0 && (i.MinLevelLimit == 0 || s.Level >= i.MinLevelLimit) && (i.MaxLevelLimit == 0 || s.Level <= i.MaxLevelLimit)).ToList();
        if (c.Count > 1) c = c.Where(i => !Locked(s, i.ItemID)).ToList();
        if (c.Count == 0) return null;
        var it = c.Select(i => i.ItemID).Distinct().Count() == 1 ? c[(int)Math.Min(c.Count - 1, s.WorldLevel)] : c[Random.Shared.Next(c.Count)];
        var lo = Math.Max(1, Math.Min(it.ItemMinCount, it.ItemMaxCount));
        return new ItemCount { Id = (uint)it.ItemID, Num = Random.Shared.Next(lo, Math.Max(lo, it.ItemMaxCount) + 1) };
    }

    /// <summary>
    /// Contents of a chest from its reward pool: one draw per group. The chance of each group is not in the client;
    /// estimated from the recording of 2026-12-03 (13 field chests, 6 chests of 21111):
    ///   field chests (10S2xxx): coins always, modules 65 % per group, materials 25 %, drinks 10 %, weapon 5 %;
    ///   other chests: every group, food (6027 / 6028) 30 % (event fields only).
    /// </summary>
    internal static bool IsEventItem(int id) => id is > 6000 and < 6100;

    static List<ItemCount> BoxRoll(PlayerSave s, int pool, bool mission = false)
    {
        var o = new List<ItemCount>();
        if (!GameData.RewardPools.TryGetValue(pool, out var p)) return o;
        bool field = pool is >= 1000000 and < 1600000;
        foreach (var g in p.RewardPoolGroup)
        {
            if (!GameData.RewardItemPools.TryGetValue(g.RewardPoolGroupID, out var ip) || ip.RewardItemPoolGroup.Count == 0) continue;
            var first = ip.RewardItemPoolGroup[0].ItemID;
            // event items (6001-6099: tickets, medals, 火鍋 ingredients 6027 / 6028 …) only in event fields: the pools of
            // ordinary chests list them, but no official chest gave one (recordings 2026-12-03; 不具合 2026-12-05:
            // 野菜の盛り合わせ from the boss chest of 浮き廊)
            if (IsEventItem(first) && !(s.DungeonId != 0 && EventField.IsEvent(s.DungeonId))) continue;
            var tag = (EBagItemTag)GameData.Tag(first);
            int chance = first is 6027 or 6028 ? 30
                : mission ? (tag == EBagItemTag.Weapon ? 30 : first is 190 or 191 ? 40 : tag == EBagItemTag.Armor || first == 101 ? 100 : 60)
                : !field || first == 101 ? 100
                : tag == EBagItemTag.Armor ? 65
                : tag == EBagItemTag.Weapon ? 5
                : first is 190 or 191 ? 10 : 25;
            if (Random.Shared.Next(100) >= chance) continue;
            if (DrawOne(s, g.RewardPoolGroupID) is { } x)
            {
                var same = o.FirstOrDefault(y => y.Id == x.Id && GameData.Tag((int)x.Id) is not ((int)EBagItemTag.Weapon or (int)EBagItemTag.Armor));
                if (same != null) same.Num += x.Num; else o.Add(x);
            }
        }
        return o;
    }

    /// <summary>Supply-box pools (10S2NN0, world-level rows) by field S.</summary>
    static readonly Lazy<Dictionary<int, List<int>>> SupplyPools = new(() =>
        GameData.WorldLevelPools.Keys.Where(k => k is >= 1010000 and < 1100000 && k / 1000 % 10 == 2 && k % 10 == 0)
            .GroupBy(k => k / 10000 % 10).ToDictionary(g => g.Key, g => g.OrderBy(x => x).ToList()));

    /// <summary>
    /// Present box of a mission (中ボスなど, EncounterTreasureBox 300000). Its contents are server-side (no column, no
    /// recording). Requested 2026-12-09: weapons, modules and materials, better than a supply box. A supply pool of the
    /// current field at the world level, with higher chances (modules every group, weapon 30 %, materials 60 %, drinks
    /// 40 %), coins doubled, and at least one module or weapon. Before 2.32: コイン 100 only.
    /// </summary>
    internal static List<ItemCount> MissionContents(PlayerSave s)
    {
        var pools = SupplyPools.Value;
        if (pools.Count == 0) return new() { new ItemCount { Id = 101, Num = 100 } };
        var list = pools.TryGetValue((int)s.SceneId, out var l) ? l : pools[pools.Keys.Min()];
        var pool = ByWorldLevel(s, list[Random.Shared.Next(list.Count)]);
        var o = BoxRoll(s, pool, mission: true);
        foreach (var c in o.Where(c => c.Id == 101)) c.Num *= 2;
        bool Gear(ItemCount c) => GameData.Tag((int)c.Id) is (int)EBagItemTag.Weapon or (int)EBagItemTag.Armor;
        for (int i = 0; i < 5 && !o.Any(Gear); i++)
            if (GameData.RewardPools.TryGetValue(pool, out var p))
                foreach (var g in p.RewardPoolGroup)
                    if (GameData.RewardItemPools.TryGetValue(g.RewardPoolGroupID, out var ip) && ip.RewardItemPoolGroup.Count > 0
                        && GameData.Tag(ip.RewardItemPoolGroup[0].ItemID) == (int)EBagItemTag.Armor && DrawOne(s, g.RewardPoolGroupID) is { } x) { o.Add(x); break; }
        return o.Count > 0 ? o : new() { new ItemCount { Id = 101, Num = 200 } };
    }

    /// <summary>
    /// Chest contents: tutorial / reference chests fixed, otherwise the chest's reward pool (BoxPool). Chests without a
    /// known pool keep the old placeholder: one-time 100 コイン + 5 無償晶石, refreshing 10 コイン.
    /// </summary>
    static List<ItemCount> BoxContents(PlayerSave s, uint boxId, bool oneTime)
    {
        if (FixedBoxRewards.TryGetValue(boxId, out var f)) return f.Select(x => new ItemCount { Id = x.Item, Num = x.Num }).ToList();
        var pool = ByWorldLevel(s, BoxPool(boxId));
        if (pool != 0 && BoxRoll(s, pool) is { Count: > 0 } r) return r;
        return oneTime
            ? new() { new ItemCount { Id = 101, Num = 100 }, new ItemCount { Id = 102, Num = 5 } }
            : new() { new ItemCount { Id = 101, Num = 10 } };
    }

    static readonly Lazy<Dictionary<uint, M.DungeonConfigure>> DungeonCfg = new(() =>
        GameData.LoadTable<M.AllDungeonDatas>("Dungeon").Dungeon.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));

    /// <summary>A dungeon whose chest is paid when opened (EConsumptionMode.OpenTreasureConsumption, the 142 training rows).</summary>
    internal static M.DungeonConfigure? PaidChest(uint dungeon) =>
        dungeon != 0 && DungeonCfg.Value.TryGetValue(dungeon, out var d) && d.NewConsumptionMode == (int)EConsumptionMode.OpenTreasureConsumption
            && d.ItemID != 0 && d.ShowRewardID != 0 ? d : null;

    static readonly Lazy<Dictionary<int, List<M.ManualRewardItems>>> ShowRewards = new(() =>
        GameData.LoadTable<M.AllManualDatas>("Manual").ManualShowReward.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().ManualRewardItems.ToList()));

    /// <summary>
    /// Contents of a training chest. The pools are server-side; the client only has the list shown on the dungeon screen
    /// (Manual.ManualShowReward[ShowRewardID]), with a count for some entries (経験値 300 / 200, コイン 1200). Estimate for
    /// the rest, everything but equipment doubled (仕様 2026-12-15): listed counts ×2; materials by quality
    /// (★1 6-10, ★2 2-6, ★3 2 in 1 of 2 runs, higher 2 in 1 of 4); equipment lists (模擬フィールド: modules / weapons):
    /// 8 pieces in all (仕様 2026-12-15; was 2), each entry once before any repeats, without the fixed-chest weapons
    /// not found yet (36 of the lists' weapons; they join the draw once obtained).
    /// </summary>
    /// <summary>Stackable items of several draws added up; weapons / modules (instances) stay one per entry.</summary>
    static List<ItemCount> Merge(List<ItemCount> items)
    {
        var o = new List<ItemCount>();
        foreach (var x in items)
        {
            var same = x.Raw == null && GameData.Tag((int)x.Id) is not ((int)EBagItemTag.Weapon or (int)EBagItemTag.Armor) ? o.FirstOrDefault(y => y.Id == x.Id && y.Raw == null) : null;
            if (same != null) same.Num += x.Num; else o.Add(x);
        }
        return o;
    }

    const int TrainingGearPieces = 8, TrainingCountScale = 2;

    internal static List<ItemCount> TrainingContents(PlayerSave s, int showReward)
    {
        var o = new List<ItemCount>();
        if (!ShowRewards.Value.TryGetValue(showReward, out var rows)) return o;
        var gear = new List<int>();
        foreach (var r in rows)
        {
            if (r.ItemID == 0) continue;
            var tag = GameData.Tag(r.ItemID);
            // weapons still shown as 「?」 on the dungeon screen do not drop until found (ListHidden, 2026-12-10)
            if (tag == (int)EBagItemTag.Weapon || tag == (int)EBagItemTag.Armor) { if (!ListHidden(s, showReward, r.ItemID)) gear.Add(r.ItemID); continue; }
            long n = r.ShowNum > 0 ? r.ShowNum : GameData.Quality(r.ItemID) switch
            {
                <= 1 => Random.Shared.Next(3, 6),
                2 => Random.Shared.Next(1, 4),
                3 => Random.Shared.Next(2) == 0 ? 1 : 0,
                _ => Random.Shared.Next(4) == 0 ? 1 : 0,
            };
            if (n > 0) o.Add(new ItemCount { Id = (uint)r.ItemID, Num = n * TrainingCountScale });
        }
        if (gear.Count > 0)
        {
            var order = new List<int>();
            while (order.Count < TrainingGearPieces) order.AddRange(gear.OrderBy(_ => Random.Shared.Next()));
            foreach (var id in order.Take(TrainingGearPieces)) o.Add(new ItemCount { Id = (uint)id, Num = 1 });
        }
        return o;
    }

    static readonly Lazy<HashSet<int>> BossBoxes = new(() =>
        BoxTables.Value.TreasureBox.Datas.Where(x => x.NewTreasureBoxRewardType == (int)ETreasureBoxRewardType.DungeonBoss).Select(x => x.ID).ToHashSet());

    /// <summary>
    /// The boss chest of a 異変フィールド: TreasureBox.NewTreasureBoxRewardType 2 (DungeonBoss), one in each of 101 fields
    /// (21105: 22110501, world 5: 5DDDD301); the 12 event fields have none.
    /// </summary>
    internal static bool IsBossChest(uint boxId) => BossBoxes.Value.Contains((int)boxId);

    /// <summary>
    /// Entering a dungeon closes some chests again (what was left in them goes to the bag):
    ///   * paid-chest dungeons (訓練項目・模擬フィールド): the chest, every entry;
    ///   * 異変フィールド (NewMissionType 5): only the boss chest (requested 2026-12-10; the other chests, the fixed
    ///     map / weapon chest and the hidden chest stay opened, so their one-time contents are not given twice).
    /// The opened indexes of the dungeon (DungeonSave.Boxes: tasks, hidden chest) are kept.
    /// </summary>
    internal static void ResetPaidChests(PlayerSave s, uint dungeon, List<ItemDetail> changes)
    {
        bool paid = PaidChest(dungeon) != null;
        bool field = !paid && DungeonCfg.Value.TryGetValue(dungeon, out var cfg) && cfg.NewMissionType == 5;
        if (!paid && !field) return;
        var g = new Grants();
        foreach (var k in s.Field.Boxes.Keys.Where(k => k.StartsWith($"d:{dungeon}:")).ToList())
        {
            if (field && !IsBossChest(s.Field.Boxes[k].BoxId)) continue;
            foreach (var r in s.Field.Boxes[k].Rewards) Give(s, r, g);
            s.Field.Boxes.Remove(k);
        }
        changes.AddRange(g.Pack);
    }

    public static List<IMessage> TreasureBoxOpen(PlayerSave s, TreasureBoxOpenReq req)
    {
        if (req.BoxType == TreasureBoxType.Dynamic) return DynamicOpen(s, req.TreasureBoxIndex);
        // dungeon chests are kept per dungeon (the field scene id stays the same while inside)
        var scene = req.LocType == TreasureBoxLocType.Dungeon && s.DungeonId != 0 ? s.DungeonId : s.SceneId;
        uint boxId = 0;
        var table = req.LocType == TreasureBoxLocType.Dungeon ? DungeonBoxes.Value : SceneBoxes.Value;
        if (table.TryGetValue(scene, out var boxes)) boxes.TryGetValue(req.TreasureBoxIndex, out boxId);
        var key = BoxKey(scene, req.TreasureBoxIndex, req.LocType);
        s.Field.Boxes.TryGetValue(key, out var b);
        if (boxId == 0 && b == null && req.LocType == TreasureBoxLocType.Scene)
            return new() { new TreasureBoxOpenRsp { Status = StatusCode.TreasureBoxNotExist } };
        var now = Commerce.RealNowMs;
        if (b != null && b.NextRefreshMs > 0 && b.NextRefreshMs <= now && b.Rewards.Count == 0) b = null; // refreshed
        var quests = new List<QuestSave>();
        var paid = new Grants();
        if (b == null && req.LocType == TreasureBoxLocType.Dungeon && PaidChest(s.DungeonId) is { } pc)
        {
            // 訓練項目・模擬フィールド (Dungeon NewConsumptionMode 2 = OpenTreasureConsumption): the chest costs ItemID ×
            // ItemNum (スタミナ 20 / 30) and holds the ShowRewardID pool; it closes again at the next entry (2.32: the
            // tool gave the placeholder 101 / 102 for free and kept the chest open for good, 不具合 2026-12-09)
            Activities.RegenVitality(s, paid.Pack);
            var mult = Dungeons.Multiplier(s); // ×2 / ×3 chosen before entering (GenericGameAReq 2): cost and contents × N
            if (!Account.Consume(s, (uint)pc.ItemID, Math.Max(1, pc.ItemNum) * mult, paid.Pack))
            {
                Log.Info($"ダンジョン {s.DungeonId} の報酬箱：{GameData.ItemName(pc.ItemID)}が {pc.ItemNum} 足りません");
                return new() { new TreasureBoxOpenRsp { Status = StatusCode.ItemNotEnough } };
            }
            var contents = new List<ItemCount>();
            for (int i = 0; i < mult; i++) contents.AddRange(DropRoll.Apply(s, TrainingContents(s, pc.ShowRewardID)));
            b = new BoxSave { BoxId = boxId != 0 ? boxId : 3001, Opened = true, Rewards = Merge(contents) };
            s.Field.Boxes[key] = b;
            quests.AddRange(Account.Progress(s, EAchieveCondition.OpenBox, s.SceneId));
            Log.Info($"ダンジョン {s.DungeonId} の報酬箱を開封（{GameData.ItemName(pc.ItemID)} ×{pc.ItemNum * mult}）：{string.Join("、", b.Rewards.Select(r => $"{GameData.ItemName((int)r.Id)}×{r.Num}"))}");
        }
        if (b == null)
        {
            if (boxId == 0) boxId = (uint)(req.LocType == TreasureBoxLocType.Dungeon ? 3001 : 0);
            var refresh = RefreshSeconds(boxId);
            b = new BoxSave
            {
                BoxId = boxId, Opened = true, NextRefreshMs = refresh > 0 ? now + refresh * 1000L : 0,
                Rewards = DropRoll.Apply(s, BoxContents(s, boxId, refresh <= 0)),
            };
            s.Field.Boxes[key] = b;
            quests.AddRange(Account.Progress(s, EAchieveCondition.OpenBox, s.SceneId) /* Achieve.Param of OpenBox = the field (桜庭・昼で補給箱を開ける: 1), not the box type */);
            Log.Info($"宝箱 {boxId}（シーン {scene} #{req.TreasureBoxIndex}{(refresh > 0 ? $"、{refresh / 3600.0:0.#}時間で復活" : "、1回限り")}）を開封");
        }
        // contents left in other chests go to the bag first (they must not be handed out by a later pickup, see TreasureBoxPickup)
        var stale = new Grants();
        FlushStaleBoxes(s, key, stale);
        s.Field.LastOpenedBox = key;
        var rsp = new TreasureBoxOpenRsp { Status = StatusCode.Ok, NextRefreshTime = b.NextRefreshMs };
        // as the live server (recordings 2026-12-02/03): every entry but inscriptions is marked TempStorageArea, and
        // weapons / modules already carry the instance id they get when picked up (here: the next ids, in order)
        var next = s.NextInstanceId;
        foreach (var d in b.Rewards.Select(Shown))
        {
            if (d.MainItem?.ItemTag != EBagItemTag.Inscription) d.PackType = ItemDetail.Types.PackType.TempStorageArea;
            if (d.MainItem?.Weapon != null) d.MainItem.Weapon.InstanceId = next++;
            else if (d.MainItem?.Armor != null) d.MainItem.Armor.InstanceId = next++;
            rsp.Items.Add(d);
        }
        stale.Pack.AddRange(paid.Pack);
        if (stale.Any || stale.Pack.Count > 0) return WithPack(rsp, stale, s, quests);
        var o = new List<IMessage> { rsp };
        if (quests.Count > 0) { var n = new QuestNotice { Status = StatusCode.Ok }; foreach (var q in quests) n.Quests.Add(Account.QuestPb(q)); o.Add(n); }
        return o;
    }

    /// <summary>
    /// Put what is left in opened field / dungeon chests (other than <paramref name="keep"/>) in the bag.
    /// 不具合 2026-12-05 (「箱を開けたら中身がなかった」): the client may answer a TreasureBoxOpenRsp with a
    /// TreasureBoxPickupReq naming an EARLIER chest that still held contents (opened #74 at 14:44 -> pickup #126 left from
    /// 13:40; opened #81 at 17:08 -> pickup #74), so the screen showed one chest and the bag got another's. Keeping only
    /// the chest just opened non-empty (and redirecting a pickup to it) makes the shown contents the ones received.
    /// </summary>
    static void FlushStaleBoxes(PlayerSave s, string keep, Grants g)
    {
        foreach (var (k, b) in s.Field.Boxes.Where(x => x.Key != keep && !x.Key.StartsWith("dyn:") && x.Value.Rewards.Count > 0).ToList())
        {
            Log.Info($"受け取られていない宝箱 {b.BoxId}（{k}）の中身を持ち物へ：{string.Join("、", b.Rewards.Select(r => $"{GameData.ItemName((int)r.Id)}×{r.Num}"))}");
            foreach (var r in b.Rewards) Give(s, r, g);
            b.Rewards.Clear();
        }
    }

    public static List<IMessage> TreasureBoxPickup(PlayerSave s, TreasureBoxPickupReq req)
    {
        var key = req.BoxType == TreasureBoxType.Dynamic ? DynKey(req.BoxIndex)
            : BoxKey(req.LocType == TreasureBoxLocType.Dungeon && s.DungeonId != 0 ? s.DungeonId : s.SceneId, req.BoxIndex, req.LocType);
        s.Field.Boxes.TryGetValue(key, out var b);
        // the client sometimes names an earlier chest (see FlushStaleBoxes): an empty chest -> the one opened last
        if (req.BoxType != TreasureBoxType.Dynamic && (b == null || b.Rewards.Count == 0) && s.Field.LastOpenedBox != key
            && s.Field.Boxes.TryGetValue(s.Field.LastOpenedBox, out var last) && last.Opened && last.Rewards.Count > 0)
        {
            Log.Info($"宝箱の受け取り：要求 {key} は空のため、直前に開けた {s.Field.LastOpenedBox} の中身を渡します");
            b = last;
        }
        if (b == null || !b.Opened)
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
        foreach (var t in take) Give(s, t, g);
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
        contents = DropRoll.Apply(s, contents);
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
            quests.AddRange(Account.Progress(s, EAchieveCondition.OpenBox, s.SceneId) /* Achieve.Param of OpenBox = the field (桜庭・昼で補給箱を開ける: 1), not the box type */);
        }
        var rsp = new TreasureBoxOpenRsp { Status = StatusCode.Ok };
        rsp.Items.AddRange(b.Rewards.Select(Shown));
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
            foreach (var r in b.Rewards) Give(s, r, g);
            if (b.Rewards.Count > 0) Log.Info($"未受取の報酬の宝箱 {b.BoxId}（#{k[4..]}）の中身を持ち物へ：{string.Join("、", b.Rewards.Select(r => $"{GameData.ItemName((int)r.Id)}×{r.Num}"))}");
            s.Field.Boxes.Remove(k);
        }
        FlushStaleBoxes(s, "", g); // field chests opened but not picked up (client did not send the pickup)
        s.Field.LastOpenedBox = "";
        if (g.Any) foreach (var q in ItemQuests(s, g)) s.PendingQuests.Add(q.Id);
    }

    // ------------------------------------------------------------ exploration (探索度, approximation)
    /// <summary>
    /// Exploration points of a scene: collectibles, landmarks, one-time chests and warp points the player has /
    /// that exist. The live formula is server-side; this counts the same kinds of objects.
    /// </summary>
    /// <summary>The points of a scene's 世界達成率 (Scene.SceneProgress: progress type -> total; scene 1 = 456).</summary>
    static readonly Lazy<Dictionary<uint, List<(int Type, int Total)>>> SceneProgress = new(() =>
        GameData.LoadTable<M.AllSceneDatas>("Scene").SceneProgress.Datas.GroupBy(x => x.ID)
            .ToDictionary(g => (uint)g.Key, g => g.First().SceneProgressInfo.Where(i => i.Total > 0).Select(i => (i.NewProgressType, i.Total)).ToList()));

    /// <summary>EUISceneProgressType of a collectible kind -> collection type (CollectItem 1 = type 2, Crystal 3 = type 8 ...).</summary>
    static readonly Dictionary<int, uint> ProgressCollection = new()
    {
        [(int)EUISceneProgressType.CollectItem] = 2, [(int)EUISceneProgressType.CollectCrystal] = 8, [(int)EUISceneProgressType.CollectPhoto] = 7,
        [(int)EUISceneProgressType.CollectData] = 6, [(int)EUISceneProgressType.CollectFile] = 1, [(int)EUISceneProgressType.CollectBook] = 3,
        [(int)EUISceneProgressType.CollectTape] = 4, [(int)EUISceneProgressType.CollectPortal] = 5, [(int)EUISceneProgressType.CollectionPhotoItem] = 9,
    };

    /// <summary>
    /// 世界達成率 of a scene as the game counts it: the kinds of Scene.SceneProgress with their totals (scene 1: landmarks 8,
    /// scenic spots 4, the eight collectible kinds 417, challenges 12, riddles 15 = 456), each capped at its total. The
    /// recorded SceneProcessListRsp (scene 1: 273) is such a count. ≤ 2.31 also counted moon pieces, chests and warp points
    /// (scene 1: over 1,000 points), so the quest 「桜庭の世界達成率 10%」 (100093) stayed open while the game showed 26 %
    /// (不具合報告 2026-12-09). Scenes not in the table keep the old count.
    /// </summary>
    public static (int Done, int Total) Exploration(PlayerSave s, uint scene)
    {
        if (SceneProgress.Value.TryGetValue(scene, out var kinds) && kinds.Count > 0)
        {
            int d = 0, t = 0;
            foreach (var (type, max) in kinds)
            {
                int n = ProgressCollection.TryGetValue(type, out var ct)
                    ? s.Field.Collected.Keys.Count(id => SceneOfCollection(id) == scene && CollectionType(id) == ct)
                    : (EUISceneProgressType)type switch
                    {
                        EUISceneProgressType.AreaSetting => s.Field.Areas.Values.Count(a => a.SceneId == scene && a.Rewarded),
                        EUISceneProgressType.ScenicSpot => MissionsDone(s, scene, EMissionType.ScenicSpot),
                        EUISceneProgressType.NormalBattle => MissionsDone(s, scene, EMissionType.NormalBattle),
                        EUISceneProgressType.GuideBattle => MissionsDone(s, scene, EMissionType.GuideBattle),
                        EUISceneProgressType.WeaponBattle => MissionsDone(s, scene, EMissionType.WeaponBattle),
                        EUISceneProgressType.Challenge => s.Field.Challenges.Count(x => Cleared(x.Value) && SceneOfChallenge(x.Key) == scene),
                        EUISceneProgressType.Riddle => s.Field.Riddles.Count(x => Cleared(x.Value) && SceneOfRiddle(x.Key) == scene),
                        _ => 0,
                    };
                d += Math.Min(n, max); t += max;
            }
            return (d, t);
        }
        return OldExploration(s, scene);
    }

    static int MissionsDone(PlayerSave s, uint scene, EMissionType type) =>
        s.Field.Missions.Count(x => x.Value.Type == (int)type && x.Value.FinishTimes > 0 && x.Key / 1000 == scene);

    static (int Done, int Total) OldExploration(PlayerSave s, uint scene)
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
        // the recorded Garden Rota scene data carries no map flags: the generic ones would show other content's guides
        if (scene != Account.HomeScene)
        foreach (var f in Flags.Value.Where(x => x.Scene == scene))
            if (ManualFlags.Value.TryGetValue(f.Id, out var m) ? true : f.Icon == 3 && f.Id != 10002) set.Add(f.Id);
        foreach (var id in s.Field.Flags.Keys) if (Flags.Value.Any(x => x.Id == id && x.Scene == scene)) set.Add(id);
        // battle missions / scenic spots a running quest needs (FlagGroupInfo.RelationID = condition Param)
        foreach (var id in World.ActiveQuestFlags(s)) if (Flags.Value.Any(x => x.Id == id && x.Scene == scene)) set.Add(id);
        set.ExceptWith(s.Field.RemovedFlags.Where(id => !s.Field.Flags.ContainsKey(id)));
        return set;
    }

    static Pb.ManualFlag FlagPb(uint id, int status) => new() { FlagId = id, Status = (RewardStatus)status };

    /// <summary>Warp points of dungeons (Flag.FlagGroupInfo NewMissionType 5 異変フィールド / 7 訓練): flag -> first dungeon.</summary>
    static readonly Lazy<Dictionary<uint, (int Type, uint Dungeon)>> FlagDungeons = new(() =>
        GameData.LoadTable<M.AllFlagDatas>("Flag").Flag.Datas
            .Select(f => (f.ID, g: f.FlagGroupInfo.FirstOrDefault(g => g.NewMissionType is 5 or 7 && g.RelationID != 0)))
            .Where(x => x.g != null).GroupBy(x => x.ID).ToDictionary(x => (uint)x.Key, x => (x.First().g!.NewMissionType, (uint)x.First().g!.RelationID)));

    /// <summary>
    /// The 訓練項目 > フィールド調査 list reads dungeonTaskFinishNum of each dungeon warp point (recordings 2026-12-02/03:
    /// 4 for a fully done 異変フィールド, 0 for the training rows). Before 2.32 it was left out, so a cleared field showed
    /// as not done in the list while its entry window said done (不具合 2026-12-10).
    /// </summary>
    public static List<IMessage> ManualList(PlayerSave s)
    {
        var rsp = new ManualListRsp { Status = StatusCode.Ok };
        foreach (var (id, st) in s.Field.Flags.OrderBy(x => x.Key))
        {
            var f = FlagPb(id, st);
            if (FlagDungeons.Value.TryGetValue(id, out var fd))
                f.DungeonTaskFinishNum = fd.Type == 5 && s.Field.Dungeons.TryGetValue(fd.Dungeon, out var d) ? Dungeons.TasksDone(fd.Dungeon, d) : 0;
            rsp.Flags.Add(f);
        }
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

    /// <summary>ItemLevel table: gathered item -> its number of levels (voice ItemLevelItem.VoiceID = item × 100 + level).</summary>
    static readonly Lazy<Dictionary<uint, int>> ItemLevels = new(() =>
        GameData.LoadTable<M.AllItemLevelDatas>("ItemLevel").ItemLevel.Datas.ToDictionary(x => (uint)x.ID, x => x.ItemLevelItem.Count));

    /// <summary>
    /// GatherRsp.itemLevel: the n-th gather of the item while n is within its ItemLevel rows (1..3), else 0.
    /// The client (ItemLevelSystem.OnUpdateItemLevel -> PlayDubbing) plays Fei's line item × 100 + level
    /// (「主城采集-向日葵-浅-第1次/第2次/第3次」); the live server sent 0 for an item gathered long before (recording
    /// 2026-12-03, 20600019). Before the fix the level was always 1, so the 1st line played on every gather
    /// (不具合 2026-12-11).
    /// </summary>
    static uint NextItemLevel(PlayerSave s, uint item)
    {
        if (!ItemLevels.Value.TryGetValue(item, out var levels)) return 0;
        var n = s.Ext.ItemGathers.GetValueOrDefault(item) + 1;
        s.Ext.ItemGathers[item] = n;
        return n <= levels ? n : 0;
    }

    public static List<IMessage> Gather(PlayerSave s, GatherReq req)
    {
        var it = req.GatherItem ?? new GatherItem();
        if (!GatherRewards.Value.TryGetValue(it.Reward, out var reward))
            return new() { new GatherRsp { Status = StatusCode.Fail, Index = it.Index } };
        GatherNodes.Value.TryGetValue(it.Reward, out var node);
        // the client chose this ロータ reward by its season / day-night / rain (GetMainCityRewardID); a mismatch with
        // this server's state means the client has not taken a change yet (nodes already spawned keep their reward)
        bool room = GatherFields.Is(s.DungeonId); // 採集フィールド: its own count, the day's is left alone
        var scene = room ? GatherFields.Scene(s.DungeonId) : s.SceneId;
        if (!room && MainCityPeriods.Value.TryGetValue(it.Reward, out var periods) && !periods.Contains(GardenEnv.Period(s)))
            Log.Info($"ロータの採取 {it.Reward}: 区分 {string.Join("/", periods.Order())} の品（サーバーの現在: {GardenEnv.Describe(s)}）");
        var type = GatherType(node.WeaponType);
        var limit = room ? GatherFields.Limit(s.DungeonId) : GatherLimit(type).Normal;
        foreach (var k in s.Field.GatherDaily.Keys.Where(k => !k.StartsWith(Today + ":")).ToList()) s.Field.GatherDaily.Remove(k);
        var key = $"{Today}:{type}";
        var count = room ? s.Ext.FieldGathers.GetValueOrDefault(type) : s.Field.GatherDaily.GetValueOrDefault(key);
        var g = new Grants();
        // over the daily limit the node still breaks, but gives nothing (GATHER_LIMIT)
        if (limit > 0 && count >= limit)
            return new() { new GatherRsp { Status = StatusCode.GatherLimit, Index = it.Index } };
        if (room) s.Ext.FieldGathers[type] = ++count;
        else s.Field.GatherDaily[key] = ++count;
        if (it.IsLucky && !room) s.Field.GatherDaily[$"{Today}:L{type}"] = s.Field.GatherDaily.GetValueOrDefault($"{Today}:L{type}") + 1;
        var tk = $"{scene}:{type}";
        s.Field.GatherTotal[tk] = s.Field.GatherTotal.GetValueOrDefault(tk) + 1;
        // 通行証の日課「採取を3回行う」(EAchieveCondition.ExploreNum): 実ゲームでは木材・岩・ロータの貝など、どの採取でも進む（2026-12-06 ユーザー確認）
        Account.Progress(s, EAchieveCondition.ExploreNum, 0);
        // 潮干狩り (CatchTheSea, 祈願クエスト 524004): シャベルでの採取（EGatherType 5、ロータの貝・ウニ・ヒトデなど）
        if (type == 5) Account.Progress(s, EAchieveCondition.CatchTheSea, 0);
        var entries = reward.GatherRewardGroupInfo.Where(x => x.Lucky == it.IsLucky && x.ItemID != 0).ToList();
        if (entries.Count == 0) entries = reward.GatherRewardGroupInfo.Where(x => !x.Lucky && x.ItemID != 0).ToList();
        // the rows are candidates: one of them per gather (official recording 2026-12-03: rock 300000101 / wood
        // 200000101 list 普通 and 高級 but each gather gave one of them, ×1, or ×3 when lucky)
        if (entries.Count > 1) entries = new() { entries[Random.Shared.Next(entries.Count)] };
        foreach (var e in entries) Give(s, (uint)e.ItemID, Math.Max(1, e.Count), g);
        // gather count per tool (EAchieveCondition 61..66) and gains per item (67..72)
        var gq = Account.Progress(s, (EAchieveCondition)(61 + type), 0);
        foreach (var e in entries) gq.AddRange(Account.Progress(s, (EAchieveCondition)(67 + type), (uint)e.ItemID, (uint)Math.Max(1, e.Count), requireParam: true));
        var gl = GatherLimitPb(s, scene, type);
        if (room) { gl.GatherLimitNum = count; gl.LuckyGatherLimitNum = 0; }
        var rsp = new GatherRsp
        {
            Status = StatusCode.Ok, Index = it.Index, ItemLevel = entries.Count > 0 ? NextItemLevel(s, (uint)entries[0].ItemID) : 0,
            GroupGatherLimit = new GroupGatherLimit { GatherGroupId = room ? GatherFields.Group(s) : node.Group, GatherLimit = gl },
            SceneGatherLimit = new SceneGatherLimit { SceneId = scene },
        };
        // only the gathered type, like the live server: the client (GatheringSystem.OnGatheringCallback) plays
        // GatheringVoice(gatherType, gatherNum) for every entry of this list, so listing all six types made a rock or
        // wood gather also play the voices of the other tools (the サンプル瓶 line of type 4, 不具合 2026-12-05)
        rsp.SceneGatherLimit.GatherLimits.Add(gl.Clone());
        // the live GatherRsp shows the gathered count without tempPackIndex (the PackNotice carries the slot)
        foreach (var d in g.Shown)
        {
            var c = d.Clone();
            if (c.PackType == ItemDetail.Types.PackType.TempPack && c.MainItem != null)
            {
                c.MainItem.TempPackIndex = 0;
                var got = entries.FirstOrDefault(e => (uint)e.ItemID == c.MainItem.ItemId);
                if (got != null && c.MainItem.BaseItem != null) c.MainItem.BaseItem.Num = Math.Max(1, got.Count);
            }
            rsp.Items.Add(c);
        }
        return WithPack(rsp, g, s, gq);
    }

    // ------------------------------------------------------------ monsters and drops
    /// <summary>Drops waiting for PickupReq (per session; lost on logout like the live temp drops).</summary>
    static readonly Dictionary<uint, List<ItemCount>> Drops = new();
    /// <summary>The live server numbers drops itself (recording 2026-12-03: 256, 257, ... whatever monsterIndex was).</summary>
    static uint _dropIndex = 255;

    /// <summary>
    /// Monsters seen dropping in the recording of 2026-12-03, by drop profile (no client column tells them apart:
    /// 1103 has the same NewTag as 1106 and never dropped). Only in dungeons of NewMissionType 5 (21111); the
    /// dungeons 120301 (type 7) and 99030009 (type 8) gave no drops.
    /// </summary>
    static readonly Dictionary<uint, int> EliteProfile = new() { [1106] = 1, [1110] = 2, [1107] = 3 };
    const int EliteDungeonType = 5;

    public static List<IMessage> MonsterDead(PlayerSave s, MonsterDeadReq req)
    {
        var quests = Account.Progress(s, EAchieveCondition.KillMonest, req.MonsterId);
        quests.AddRange(Account.Progress(s, EAchieveCondition.KillMonsterNum, 0)); // 灰物を10体撃破 (祈願クエスト 521006)
        var drop = new DropItem();
        List<ItemCount>? items = null;
        if (MonsterPools.Value.TryGetValue((int)req.MonsterId, out var pool))
            items = Roll(s, pool).Where(x => !IsEventItem((int)x.Item) || (s.DungeonId != 0 && EventField.IsEvent(s.DungeonId)))
                .Select(x => new ItemCount { Id = x.Item, Num = x.Num }).ToList();
        else if (s.DungeonId != 0 && World.DungeonMissionType(s.DungeonId) == EliteDungeonType && EliteProfile.TryGetValue(req.MonsterId, out var prof))
            items = EliteDrop(s, prof);
        if (items is { Count: > 0 })
        {
            items = DropRoll.Apply(s, items);
            lock (Drops) { drop.Index = ++_dropIndex; Drops[drop.Index] = items; }
            drop.Items.AddRange(items.Select(Shown));
            Log.Info($"ドロップ #{drop.Index}：{string.Join("、", items.Select(x => $"{GameData.ItemName((int)x.Id)}×{x.Num}"))}");
        }
        // no drop -> leave dropItem out (the client skips its drop handling when it is null; an empty one shows an empty drop)
        var o = new List<IMessage> { new MonsterDeadRsp { Status = StatusCode.Ok, MonsterIndex = req.MonsterIndex, DropItem = drop.Items.Count > 0 ? drop : null } };
        if (quests.Count > 0) { var n = new QuestNotice { Status = StatusCode.Ok }; foreach (var q in quests) n.Quests.Add(Account.QuestPb(q)); o.Add(n); }
        return o;
    }

    /// <summary>
    /// Drops of the elite monsters in dungeons (no RewardPoolID in the client; server-side). Estimated from the
    /// recording of 2026-12-03 (dungeon 21111): profile 1 (1106) left a 5032xxx material stack in 4 of 7
    /// kills; profile 2 (1110) two modules + a material, a weapon in 2 of 3; profile 3 (1107) three modules + a weapon.
    /// The items are those of reward pools 1000043/1000044 (materials), 1010101-3 (weapons), 1020xxx (modules).
    /// </summary>
    static List<ItemCount> EliteDrop(PlayerSave s, int tag)
    {
        var o = new List<ItemCount>();
        var world = World.DungeonWorld(s.DungeonId);
        void One(int pool, int lo, int hi)
        {
            if (!GameData.RewardItemPools.TryGetValue(pool, out var p)) return;
            var c = p.RewardItemPoolGroup.Where(i => i.ItemID != 0 && (i.MinLevelLimit == 0 || s.Level >= i.MinLevelLimit) && (i.MaxLevelLimit == 0 || s.Level <= i.MaxLevelLimit)).ToList();
            if (c.Count == 0) c = p.RewardItemPoolGroup.Where(i => i.ItemID != 0).ToList();
            c = c.Where(i => !Locked(s, i.ItemID)).ToList(); // fixed-chest weapons only after the chest
            if (c.Count == 0) return;
            o.Add(new ItemCount { Id = (uint)c[Random.Shared.Next(c.Count)].ItemID, Num = Random.Shared.Next(lo, hi + 1) });
        }
        int Pick(params int[] ids) => ids.Where(GameData.RewardItemPools.ContainsKey).DefaultIfEmpty(0).ElementAt(Random.Shared.Next(Math.Max(1, ids.Count(GameData.RewardItemPools.ContainsKey))));
        int material = Pick(1000043, 1000044);
        int armor = new[] { 1020000 + world * 100 + (int)Math.Min(6, Math.Max(0, s.WorldLevel)), 1020100 + (int)Math.Min(6, Math.Max(0, s.WorldLevel)), 1020050 }
            .FirstOrDefault(GameData.RewardItemPools.ContainsKey);
        int weapon = new[] { 1010100 + Math.Clamp(world, 1, 3), 1010101 }.FirstOrDefault(GameData.RewardItemPools.ContainsKey);
        switch (tag)
        {
            case 1:
                if (Random.Shared.Next(5) < 3) One(material, 1, 3);
                break;
            case 2:
                One(armor, 1, 1); One(armor, 1, 1); One(material, 1, 3);
                if (Random.Shared.Next(3) < 2) One(weapon, 1, 1);
                break;
            default:
                One(armor, 1, 1); One(armor, 1, 1); One(armor, 1, 1); One(weapon, 1, 1);
                break;
        }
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
        foreach (var t in take ?? new()) Give(s, t, g);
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
                    box = NewDynamicBox(s, (uint)cfg.RewardPoolID, StageBoxContents(s, cfg.RewardPoolID));
                else GivePool(s, cfg.RewardPoolID, g);
            }
            quests.AddRange(Account.Progress(s, EAchieveCondition.FinishRiddle, req.RiddleId));
            Log.Info($"謎解き {req.RiddleId} を達成{(g.Any ? "：" + Describe(g) : "")}");
        }
        var rsp = new RiddleStateUpdateRsp { Status = StatusCode.Ok, RiddleData = new RiddleData { RiddleId = req.RiddleId, IsWin = r.Win, State = (BattleState)r.State }, DynamicTreasureBoxBaseInfo = box };
        return WithPack(rsp, g, s, quests);
    }

    static readonly Lazy<Dictionary<uint, M.ChallengeConfigure>> ChallengeCfg = new(() =>
        GameData.LoadTable<M.AllChallengeDatas>("Challenge").Challenge.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));
    const uint ChallengeBox = 2001;

    /// <summary>Stars from the StarTimer columns (seconds; use_time is ms): within StarTimer3 = 3, StarTimer2 = 2, StarTimer1 = 1.</summary>
    public static uint Stars(int t1, int t2, int t3, ulong ms)
    {
        if (t1 <= 0 && t2 <= 0 && t3 <= 0) return 0;
        var sec = ms / 1000.0;
        if (t3 > 0 && sec <= t3) return 3;
        if (t2 > 0 && sec <= t2) return 2;
        return 1;
    }

    static uint ChallengeStar(uint id, uint useTimeMs) =>
        ChallengeCfg.Value.TryGetValue(id, out var c) ? Stars(c.StarTimer1, c.StarTimer2, c.StarTimer3, useTimeMs) : 0;

    /// <summary>
    /// Box 2001 as recorded (2026-12-03, riddles 902003 / 802001 / 802003 and challenges 602004 / 502003 alike): player exp
    /// 175 and 102 ×10. Its RewardPool is not in the client's table. ≤ 0.5.2.3 took the RewardItemPool with the same
    /// number, which is something else (エナジードリンクL ×10; 不具合 2026-12-27).
    /// </summary>
    static List<ItemCount> StageBoxContents(PlayerSave s, int pool)
    {
        var l = GameData.RewardPools.ContainsKey(pool) ? Roll(s, pool).Select(x => new ItemCount { Id = x.Item, Num = x.Num }).ToList() : new();
        return l.Count > 0 ? l : new() { new ItemCount { Id = Account.ExpItem, Num = 175 }, new ItemCount { Id = 102, Num = 10 } };
    }

    public static List<IMessage> ChallengeState(PlayerSave s, ChallengeStateUpdateReq req)
    {
        if (!s.Field.Challenges.TryGetValue(req.ChallengeId, out var c)) s.Field.Challenges[req.ChallengeId] = c = new StageSave();
        var quests = new List<QuestSave>();
        bool firstClear = false;
        if (c.State != (int)BattleState.Finish || req.BattleState == BattleState.Finish) c.State = (int)req.BattleState;
        if (req.BattleState == BattleState.Finish)
        {
            if (c.UseTime == 0 || (req.UseTime > 0 && req.UseTime < c.UseTime)) c.UseTime = req.UseTime;
            if (!c.Rewarded) { c.Rewarded = true; firstClear = true; quests.AddRange(Account.Progress(s, EAchieveCondition.FinishChallenge, req.ChallengeId)); }
            quests.AddRange(Account.Victory(s));
        }
        DynamicTreasureBoxBaseData? box = null;
        if (req.BattleState == BattleState.Finish)
        {
            c.Star = Math.Max(c.Star, ChallengeStar(req.ChallengeId, req.UseTime));
            // recording 2026-12-03: the first clear of 602004 / 502003 put box 2001 (exp 175 + 102 ×10) next to the player
            if (firstClear) box = NewDynamicBox(s, ChallengeBox, StageBoxContents(s, (int)ChallengeBox));
        }
        var rsp = new ChallengeStateUpdateRsp { Status = StatusCode.Ok, ChallengeData = new ChallengeData { ChallengeId = req.ChallengeId, State = (BattleState)c.State, UseTime = c.UseTime, Star = c.Star }, DynamicTreasureBoxBaseInfo = box };
        return WithPack(rsp, new Grants(), s, quests);
    }

    /// <summary>
    /// Battle / gameplay reward (GamePlayRewardReq{rewardId}). The live server answers only with a present box
    /// (box id = rewardId + 2000, a GameTreasureBox row: 1001 -> 3001, 1002 -> 3002); the RewardPool contents
    /// are obtained by opening and picking up that box. Rewards without a box row are granted directly, once per account.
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
        // a reward without a box comes from a story dialog (1003: exp 300 at the end of quest 100026's dialog). The client
        // asks for it again at every login in ガーデン・ロータ, so it is given once (2026-12-05: exp given at every start)
        if (!s.Ext.GamePlayRewarded.Add(req.RewardId))
        {
            Log.Info($"報酬 {req.RewardId} は受取済み（2 回目以降は渡さない）");
            return new() { new GamePlayRewardRsp { Status = StatusCode.Ok } };
        }
        var g = new Grants();
        foreach (var c in contents) Give(s, c.Id, c.Num, g);
        var rsp = new GamePlayRewardRsp { Status = StatusCode.Ok };
        rsp.Items.AddRange(g.Shown);
        return WithPack(rsp, g, s);
    }

    static string Describe(Grants g) =>
        string.Join("、", g.Shown.Select(d => $"{GameData.ItemName((int)d.MainItem.ItemId)}×{d.MainItem.BaseItem?.Num ?? 1}"));
}
