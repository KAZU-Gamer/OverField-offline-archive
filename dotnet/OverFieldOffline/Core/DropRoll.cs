using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Weapons and modules (Armor) that come out of chests and monster drops are rolled like the live server did
/// (recording 2026-12-03: 36 modules / 11 weapons from chests and drops, 55 modules / 70 weapons in the inventory):
///   * level: the monster level of the place −6 … +4. Field: Level.WorldLevel.MonsterLevel of the world level
///     (WL3 = 75 -> drops Lv 70–79). Dungeon: Dungeon.MonsterLv (21111 = 46 -> Lv 40–50), unless DynamicLevel.
///   * propertyIndex: the WeaponProperty / ArmorProperty row (1-based) whose MinLevel..MaxLevel holds the level.
///   * sub-properties (randomProperty): one per RandomPropertyNID slot of that row, its type picked from
///     Weapon/ArmorRandomProperty (repeats allowed, as in the recording); the last slot stays empty sometimes
///     (recording: modules 13 / 46, weapons 21 / 51). Values 0–100 = position between the table's Min and Max.
///   * weapon attack / damageBalance / criticalRatio and module mainPropertyVal: 0–100 the same way; star 1.
///   * module main property: not in the client data. From the recording: equip type 0 mostly ExtHp, otherwise one of
///     攻撃% / HP% / 会心ダメージ% / 防御% / 回復% (and 会心率 for types 1 and 2).
/// The rarity (Quality) of the item itself comes from the reward pool: rarer entries are only allowed from player
/// level 10 / 20 / 30 (RewardItemPool MinLevelLimit), so higher levels see rare drops more often.
/// </summary>
public static class DropRoll
{
    static readonly Lazy<M.AllWeaponDatas> WeaponTables = new(() => GameData.LoadTable<M.AllWeaponDatas>("Weapon"));
    static readonly Lazy<M.AllArmorDatas> ArmorTables = new(() => GameData.LoadTable<M.AllArmorDatas>("Armor"));
    static readonly Lazy<List<M.WorldLevelConfigure>> WorldLevels = new(() => GameData.LoadTable<M.AllLevelDatas>("Level").WorldLevel.Datas.ToList());
    static readonly Lazy<Dictionary<int, M.DungeonConfigure>> Dungeons = new(() =>
        GameData.LoadTable<M.AllDungeonDatas>("Dungeon").Dungeon.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First()));

    const int EmptyLastSlotArmor = 28, EmptyLastSlotWeapon = 41; // % (recording)

    static readonly Lazy<Dictionary<int, int>> PlayerMonsterLevels = new(() =>
        GameData.LoadTable<M.AllLevelDatas>("Level").PlayerLevel.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().MonsterLevel));

    static readonly Lazy<Dictionary<int, int>> SceneMinLevels = new(() =>
        GameData.LoadTable<M.AllSceneDatas>("Scene").Scene.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().SceneMonsterMinLevel));

    /// <summary>
    /// Monster level the drops follow. Fixed-level dungeons use their MonsterLv. In the field, the client's own rule
    /// (BattleEncounterEntity.CreateMonsterController): min(max(Level.PlayerLevel.MonsterLevel of the player level,
    /// the scene's SceneMonsterMinLevel), the world level's MonsterLevel via PlayerModel.GetMonsterLevel). PlayerLevel
    /// MonsterLevel runs ahead of the player level (Lv25 40, Lv30 50, Lv40 75, Lv50 100), so a Lv50 at フィールドLv3
    /// meets 75 (recording 2026-12-03: drops Lv 70–79). ≤ 0.5.2.2 beta used the player level itself: no drop above 54
    /// (不具合 2026-12-18). Before 2026-12-05 the world-level cap alone was used (Lv5 found Lv43-53).
    /// </summary>
    public static int PlaceLevel(PlayerSave s)
    {
        var dungeon = sweeping != 0 ? sweeping : s.DungeonId;
        if (dungeon != 0 && Dungeons.Value.TryGetValue((int)dungeon, out var d) && !d.DynamicLevel && d.MonsterLv > 0) return d.MonsterLv;
        var row = WorldLevels.Value.FirstOrDefault(w => w.Level == s.WorldLevel);
        var cap = row?.MonsterLevel ?? 39;
        var min = SceneMinLevels.Value.GetValueOrDefault((int)s.SceneId);
        var mine = PlayerMonsterLevels.Value.GetValueOrDefault((int)s.Level, (int)s.Level);
        return Math.Clamp(Math.Max(mine, min), 1, Math.Max(1, cap));
    }

    /// <summary>
    /// A sweep (Dungeons.Sweep) is done from the field: its drops follow the swept dungeon's MonsterLv, as a run of it
    /// would (特訓 220103: 50 -> Lv 44–54). ≤ 0.5.2.2 beta used the field's level there (不具合 2026-12-18).
    /// </summary>
    [ThreadStatic] static uint sweeping;
    public static IDisposable Sweeping(uint dungeon) { var prev = sweeping; sweeping = dungeon; return new Restore(prev); }
    sealed class Restore(uint prev) : IDisposable { public void Dispose() => sweeping = prev; }

    static uint RollLevel(PlayerSave s) => (uint)Math.Clamp(PlaceLevel(s) + Random.Shared.Next(-6, 5), 1, 100);
    static uint P100() => (uint)Random.Shared.Next(0, 101);

    /// <summary>Roll every weapon / module of a drop or chest (one entry per piece). Others are left as they are.</summary>
    public static List<ItemCount> Apply(PlayerSave s, List<ItemCount> items)
    {
        var o = new List<ItemCount>();
        foreach (var it in items)
        {
            var tag = (EBagItemTag)GameData.Tag((int)it.Id);
            bool w = tag == EBagItemTag.Weapon && GameData.Weapons.ContainsKey((int)it.Id);
            bool a = tag == EBagItemTag.Armor && Equipment.ArmorConfig(it.Id) != null;
            if ((!w && !a) || it.Raw != null) { o.Add(it); continue; }
            for (long i = 0; i < Math.Max(1, it.Num); i++)
                o.Add(new ItemCount { Id = it.Id, Num = 1, Raw = Account.ToB64(w ? (Google.Protobuf.IMessage)Weapon(s, it.Id) : Armor(s, it.Id)) });
        }
        return o;
    }

    public static WeaponInstance Weapon(PlayerSave s, uint id)
    {
        var lv = RollLevel(s);
        var wi = new WeaponInstance { WeaponId = id, Level = lv, Star = 1, Attack = P100(), DamageBalance = P100(), CriticalRatio = P100() };
        if (GameData.Weapons.TryGetValue((int)id, out var cfg))
        {
            wi.Durability = (uint)Math.Max(0, cfg.Durability);
            var rows = WeaponTables.Value.WeaponProperty.Datas.FirstOrDefault(x => x.ID == cfg.WeaponPropertyID)?.WeaponPropertyGroupInfo;
            if (rows != null && rows.Count > 0)
            {
                int k = Row(rows.Select(r => (r.MinLevel, r.MaxLevel)).ToList(), lv);
                wi.PropertyIndex = (uint)(k + 1);
                var g = rows[k];
                foreach (var t in Slots(new[] { g.RandomProperty1ID, g.RandomProperty2ID, g.RandomProperty3ID, g.RandomProperty4ID }, EmptyLastSlotWeapon,
                             rid => WeaponTables.Value.WeaponRandomProperty.Datas.FirstOrDefault(x => x.ID == rid)?.WeaponRandomPropertyGroupInfo.Select(x => x.NewPropertyType).ToList()))
                    wi.RandomProperty.Add(new RandomProperty { PropertyType = (EPropertyType)t, Value = P100() });
            }
        }
        if (wi.PropertyIndex == 0) wi.PropertyIndex = 1;
        return wi;
    }

    static readonly EPropertyType[] MainCommon =
        { EPropertyType.AttackPercent, EPropertyType.MaxHppercent, EPropertyType.CriticalDamagePercent, EPropertyType.DefensePercent, EPropertyType.RecoverPercent };

    public static ArmorInstance Armor(PlayerSave s, uint id)
    {
        var lv = RollLevel(s);
        var cfg = Equipment.ArmorConfig(id);
        var ai = new ArmorInstance { ArmorId = id, Level = lv, MainPropertyVal = P100() };
        if (cfg?.NewEquipType == 0 && Random.Shared.Next(2) == 0) ai.MainPropertyType = EPropertyType.ExtHp;
        else
        {
            var pool = cfg?.NewEquipType is 1 or 2 ? MainCommon.Append(EPropertyType.CriticalRatio).ToArray() : MainCommon;
            ai.MainPropertyType = pool[Random.Shared.Next(pool.Length)];
        }
        var rows = cfg == null ? null : ArmorTables.Value.ArmorProperty.Datas.FirstOrDefault(x => x.ID == cfg.ArmorPropertyID)?.ArmorPropertyGroupInfo;
        if (rows != null && rows.Count > 0)
        {
            int k = Row(rows.Select(r => (r.MinLevel, r.MaxLevel)).ToList(), lv);
            ai.PropertyIndex = (uint)(k + 1);
            var g = rows[k];
            foreach (var t in Slots(new[] { g.RandomProperty1ID, g.RandomProperty2ID, g.RandomProperty3ID, g.RandomProperty4ID }, EmptyLastSlotArmor,
                         rid => ArmorTables.Value.ArmorRandomProperty.Datas.FirstOrDefault(x => x.ID == rid)?.ArmorRandomPropertyGroupInfo.Select(x => x.NewPropertyType).ToList()))
                ai.RandomProperty.Add(new RandomProperty { PropertyType = (EPropertyType)t, Value = P100() });
        }
        if (ai.PropertyIndex == 0) ai.PropertyIndex = 1;
        return ai;
    }

    static int Row(List<(int Min, int Max)> rows, uint lv)
    {
        for (int i = 0; i < rows.Count; i++) if (rows[i].Min <= lv && lv <= rows[i].Max) return i;
        return lv < rows[0].Min ? 0 : rows.Count - 1;
    }

    /// <summary>The sub-property types: one per filled slot, the last one left empty with the given chance.</summary>
    static IEnumerable<int> Slots(int[] ids, int emptyLast, Func<int, List<int>?> candidates)
    {
        var used = ids.Where(x => x != 0).ToList();
        if (used.Count > 0 && Random.Shared.Next(100) < emptyLast) used.RemoveAt(used.Count - 1);
        foreach (var rid in used)
            if (candidates(rid) is { Count: > 0 } c) yield return c[Random.Shared.Next(c.Count)];
    }
}
