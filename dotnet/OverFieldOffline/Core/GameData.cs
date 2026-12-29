using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Google.Protobuf;
using Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Client master data (PBStaticConfigure tables, package "protocol") embedded in the exe.
/// Regenerate with analysis/export_gamedata.py after a game update.
/// </summary>
public static class GameData
{
    public static readonly Dictionary<int, CharacterConfigure> Characters;
    public static readonly Dictionary<int, WeaponConfigure> Weapons;
    public static readonly Dictionary<int, ItemConfigure> Items;
    public static readonly Dictionary<int, GachaInfoConfigure> Gachas;
    public static readonly Dictionary<int, List<int>> GachaPools;
    public static readonly Dictionary<int, GachaRewardPoolConfigure> GachaRewardPools;
    public static readonly Dictionary<int, QuestConfigure> Quests;
    public static readonly Dictionary<int, int> NextQuest = new();
    public static readonly Dictionary<int, List<int>> QuestConditions; // ConditionSetGroupID -> achieve condition ids
    /// <summary>ConditionSetGroupID -> its QuestConditionSets (alternatives: all conditions of one set complete the quest).</summary>
    public static readonly Dictionary<int, List<List<int>>> QuestConditionSets;
    public static readonly Dictionary<int, AchieveConfigure> Achieves;
    public static readonly Dictionary<int, RewardPoolConfigure> RewardPools;
    public static readonly Dictionary<int, RewardItemPoolConfigure> RewardItemPools;
    /// <summary>Reward.WorldLevelPool: a pool key -> (world level, RewardPool ID), e.g. 1012010 -> 1012010..1012016 for world level 0..6.</summary>
    public static readonly Dictionary<int, List<(int WorldLevel, int Pool)>> WorldLevelPools;
    public static readonly Dictionary<int, ShopInfoConfigure> ShopInfos;
    public static readonly Dictionary<int, ShopGridConfigure> ShopGrids;
    public static readonly Dictionary<int, ShopPoolConfigure> ShopPools;
    public static readonly Dictionary<int, HomeItemConfigure> HomeItems;
    public static readonly List<RoomDecorConfigure> RoomDecors;
    public static readonly List<int> UnlockFunctionIds;
    public static readonly Dictionary<int, string> ItemNames = new();
    public static readonly Dictionary<int, string> CharacterNames = new();
    /// <summary>Names of the actions (Expression table), by expression ID.</summary>
    public static readonly Dictionary<uint, string> ExpressionNames = new();

    public static T LoadTable<T>(string name) where T : IMessage<T>, new() => Load<T>(name);

    /// <summary>The bytes of a table as the client has them (PBStaticConfigure TextAsset).</summary>
    public static byte[] TableBytes(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"tables.{name}.bytes")
                      ?? throw new InvalidDataException("table missing: " + name);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>
    /// Characters the game hands out: in a gacha pool, a reward pool, a shop pool or a ガチャマシン pool (29 of 36).
    /// Character.IsShow is not it: レモン (403004, limited banner 3014 and a ガチャマシン), リコ (201002) and ミリア (302003)
    /// have IsShow false, while the 7 with no source (ウィル, パン, パルジファル, セージ, カトリーナ, リョウハク, キキ) are
    /// not in the game (no banner, several without a model). 不具合報告 2026-12-09.
    /// </summary>
    public static readonly Lazy<SortedSet<int>> ReleasedCharacters = new(() =>
    {
        var ids = GachaRewardPools.Values.SelectMany(p => p.Items.Select(i => i.ItemID))
            .Concat(RewardItemPools.Values.SelectMany(p => p.RewardItemPoolGroup.Select(i => i.ItemID)))
            .Concat(ShopPools.Values.SelectMany(p => p.Items.Select(i => i.ItemID)))
            .Concat(LoadTable<AllActivityTurntableDatas>("ActivityTurntable").TurntablePool.Datas.SelectMany(p => p.TurntablePoolItem.Select(i => i.ItemID)));
        return new SortedSet<int>(ids.Where(Characters.ContainsKey));
    });

    public static bool ReleasedCharacter(int id) => ReleasedCharacters.Value.Contains(id);

    // ------------------------------------------------------------ GlobalConfig (key -> values)
    static readonly Lazy<Dictionary<string, List<string>>> GlobalCfg = new(() =>
        Load<AllGlobalConfigDatas>("GlobalConfig").Config.Datas
            .GroupBy(x => x.Key.Trim()).ToDictionary(g => g.Key, g => g.First().Values.ToList()));

    /// <summary>GlobalConfig values of a key (empty when absent).</summary>
    public static List<string> Config(string key) => GlobalCfg.Value.GetValueOrDefault(key) ?? new();

    public static long ConfigInt(string key, long def, int index = 0) =>
        Config(key) is { } v && v.Count > index && long.TryParse(v[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : def;

    /// <summary>"item:count" (or "item,count") GlobalConfig value, e.g. Fashion_ColoringPlan_Price 102:100.</summary>
    public static (uint Item, long Num) ConfigItem(string key, uint defItem, long defNum)
    {
        var v = Config(key);
        var parts = v.Count == 1 ? v[0].Split(':', ',') : v.ToArray();
        return parts.Length >= 2 && uint.TryParse(parts[0], out var i) && long.TryParse(parts[1], out var n) ? (i, n) : (defItem, defNum);
    }

    static T Load<T>(string name) where T : IMessage<T>, new()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"tables.{name}.bytes")
                      ?? throw new InvalidDataException("table missing: " + name);
        var m = new T();
        m.MergeFrom(s);
        return m;
    }

    static GameData()
    {
        var ch = Load<AllCharacterDatas>("Character");
        Characters = ch.Character.Datas.ToDictionary(x => x.ID);
        Weapons = Load<AllWeaponDatas>("Weapon").Weapon.Datas.ToDictionary(x => x.ID);
        Items = Load<AllItemDatas>("Item").Item.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First());
        var g = Load<AllGachaDatas>("Gacha");
        Gachas = g.Info.Datas.ToDictionary(x => x.ID);
        GachaPools = g.Pool.Datas.ToDictionary(x => x.ID, x => x.Items.Select(i => i.FreeGachaPoolID).ToList());
        GachaRewardPools = g.RewardPool.Datas.ToDictionary(x => x.ID);
        var q = Load<AllQuestDatas>("Quest");
        Quests = q.Quest.Datas.ToDictionary(x => x.ID);
        // chains: the next row with the same QuestGroup (100011 -> 100012 -> 100013)
        var rows = q.Quest.Datas.ToList();
        for (int i = 0; i + 1 < rows.Count; i++)
            if (rows[i].QuestGroup != 0 && rows[i + 1].QuestGroup == rows[i].QuestGroup) NextQuest[rows[i].ID] = rows[i + 1].ID;
        QuestConditions = q.ConditionSetGroup.Datas.ToDictionary(x => x.ID, x => x.QuestConditionSet.SelectMany(c => c.AchieveConditionID).ToList());
        QuestConditionSets = q.ConditionSetGroup.Datas.ToDictionary(x => x.ID, x => x.QuestConditionSet.Select(c => c.AchieveConditionID.ToList()).ToList());
        Achieves = Load<AllAchieveDatas>("Achieve").Achieve.Datas.GroupBy(x => x.ID).ToDictionary(x => x.Key, x => x.First());
        var r = Load<AllRewardDatas>("Reward");
        RewardPools = r.RewardPool.Datas.ToDictionary(x => x.ID);
        RewardItemPools = r.RewardItemPool.Datas.ToDictionary(x => x.ID);
        WorldLevelPools = r.WorldLevelPool.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().WorldLevelPoolGroup.Select(x => (x.WorldLevel, x.PoolID)).OrderBy(x => x.WorldLevel).ToList());
        var sh = Load<AllShopDatas>("Shop");
        ShopInfos = sh.Info.Datas.ToDictionary(x => x.ID);
        ShopGrids = sh.Grid.Datas.ToDictionary(x => x.ID);
        ShopPools = sh.Pool.Datas.ToDictionary(x => x.ID);
        var h = Load<AllHomeItemDatas>("HomeItem");
        HomeItems = h.HomeItem.Datas.GroupBy(x => x.ItemID).ToDictionary(x => x.Key, x => x.First());
        RoomDecors = h.RoomDecor.Datas.ToList();
        UnlockFunctionIds = Load<AllPlayerUnlockDatas>("PlayerUnlock").PlayerUnlock.Datas.Select(x => x.ID).ToList();

        using var ns = Assembly.GetExecutingAssembly().GetManifestResourceStream("names_ja.json")!;
        var doc = JsonDocument.Parse(ns);
        foreach (var p in doc.RootElement.GetProperty("item").EnumerateObject()) ItemNames[int.Parse(p.Name)] = p.Value.GetString() ?? "";
        foreach (var p in doc.RootElement.GetProperty("character").EnumerateObject()) CharacterNames[int.Parse(p.Name)] = p.Value.GetString() ?? "";
        foreach (var p in doc.RootElement.GetProperty("expression").EnumerateObject()) ExpressionNames[uint.Parse(p.Name)] = p.Value.GetString() ?? "";
    }

    // ------------------------------------------------------------ ガーデン・ロータ event stages (SceneTheme)
    public sealed record HomeTheme(int ConfigId, string Label, string Asset, DateTime At);

    static readonly Dictionary<string, string> ThemeNames = new()
    {
        ["默认舞台"] = "通常", ["万圣节"] = "ハロウィン", ["圣诞节"] = "クリスマス", ["樱花季"] = "桜の季節",
        ["火锅"] = "火鍋", ["摩天轮"] = "観覧車", ["蛋糕"] = "ケーキ", ["乐队招募"] = "バンド募集",
        ["半周年庆"] = "ハーフアニバーサリー", ["新年"] = "春節",
    };

    /// <summary>
    /// One entry per distinct stage prefab. The client picks the stage whose Opening/ClosingTime contains the
    /// server time (SceneHomeController.InitSceneTheme), so each entry carries a moment where only it is active.
    /// </summary>
    public static readonly Lazy<List<HomeTheme>> HomeThemes = new(() =>
    {
        var all = Load<AllSceneDatas>("Scene").SceneTheme.Datas
            .Select(x => (cfg: x, open: ParseTime(x.OpeningTime), close: ParseTime(x.ClosingTime)))
            .Where(x => x.open != null && x.close != null).ToList();
        var list = new List<HomeTheme>();
        foreach (var grp in all.GroupBy(x => x.cfg.AssetPath))
        {
            foreach (var c in grp.OrderBy(x => x.open))
            {
                // first instant in the window (hourly steps) where no other stage is active
                DateTime? at = null;
                for (var t = c.open!.Value.AddMinutes(30); t <= c.close!.Value; t = t.AddHours(1))
                    if (all.Count(o => o.open <= t && t <= o.close) == 1) { at = t; break; }
                if (at == null) continue;
                var parts = c.cfg.AssetPath.Split('/');
                var folder = parts.Length > 3 ? parts[3] : "";
                var file = Path.GetFileNameWithoutExtension(parts[^1]).Trim('-');
                var day = System.Text.RegularExpressions.Regex.Match(file, @"第([\d\-]+)天");
                var label = (ThemeNames.TryGetValue(folder, out var jp) ? jp : folder)
                            + (day.Success ? $" {day.Groups[1].Value}日目" : file.EndsWith("2.0") ? " 2.0" : "");
                list.Add(new HomeTheme(c.cfg.ID, label, c.cfg.AssetPath, at.Value));
                break;
            }
        }
        list = list.OrderBy(x => x.At).ToList(); // channel 2.. in event order
        // the plain stage (SceneTheme 1, no dates) shows when no dated stage is active: pick such a moment
        var plain = Load<AllSceneDatas>("Scene").SceneTheme.Datas.FirstOrDefault(x => x.ID == 1);
        if (plain != null && all.Count > 0)
        {
            for (var t = all.Min(x => x.open!.Value).Date.AddHours(12); t < all.Max(x => x.close!.Value); t = t.AddDays(1))
                if (!all.Any(o => o.open <= t && t <= o.close)) { list.Add(new HomeTheme(plain.ID, "通常（イベントなし）", plain.AssetPath, t)); break; }
        }
        return list;
    });

    public static string ItemName(int id) =>
        CharacterNames.TryGetValue(id, out var c) ? c : ItemNames.TryGetValue(id, out var n) ? n : id.ToString();

    public static int Tag(int itemId) => Items.TryGetValue(itemId, out var it) ? it.NewBagItemTag : 0;
    public static int Quality(int itemId) => Items.TryGetValue(itemId, out var it) ? it.Quality : 0;

    public static DateTime? ParseTime(string s) =>
        DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Limited (character pick-up) banners, newest first, for the period selector.</summary>
    public static IEnumerable<GachaInfoConfigure> LimitedGachas =>
        Gachas.Values.Where(x => ParseTime(x.OpeningTime) != null).OrderBy(x => ParseTime(x.OpeningTime));
}
