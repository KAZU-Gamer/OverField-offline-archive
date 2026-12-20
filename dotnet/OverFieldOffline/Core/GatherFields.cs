using Pb;
using M = global::Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// 採集フィールド (資源空間, NewMissionType 12): entered with a key from the bag. ItemUseRsp.dungeonId opens the entry card of
/// that field (UIBagSystem.UseItem, tag TeleportKey); the key is taken at DungeonEnterReq, so closing the card keeps it.
/// The table names no field for a key; the Chinese item texts do (711 静谧苗圃, 712 微光时境, 713 星辉秘苑, 714 浮影钟庭), in the
/// order of the dungeons. 700 opens any of them.
/// Gathering there is not counted against the day: GatherRule 0 (9999) is the group, and GatherNumber of the scene gives
/// 200 of each kind, here per entry. ≤ 0.5.2: the key was refused with BAD_REQ (不具合 2026-12-16).
/// </summary>
public static class GatherFields
{
    const uint RandomKey = 700;
    static readonly Dictionary<uint, uint> Fields = new()
    {
        [711] = 9710301, [712] = 9720301, [713] = 9730301, [714] = 9740301, [715] = 9750301, [716] = 9760301,
    };
    static readonly Lazy<Dictionary<uint, (uint Scene, uint Limit)>> Rooms = new(() =>
    {
        var limits = GameData.LoadTable<M.AllSceneDatas>("Scene").GatherNumber.Datas.ToDictionary(x => (uint)x.ID, x => (uint)x.FlowerNum);
        return GameData.LoadTable<M.AllDungeonDatas>("Dungeon").Dungeon.Datas.Where(x => x.NewMissionType == (int)EMissionType.GatherDungeon)
            .ToDictionary(x => (uint)x.ID, x => ((uint)x.SceneID, limits.GetValueOrDefault((uint)x.SceneID, 200u)));
    });

    public static bool Is(uint dungeon) => dungeon != 0 && Rooms.Value.ContainsKey(dungeon);

    /// <summary>
    /// The gather group shown in the field. The client activates only the GatherGroupRoot whose id is currentGatherGroupId
    /// (GatheringSystem.Init → GatherGroupRoot.InitRoot) and takes the group's limits from GatherRule (1..6: 50 of one kind,
    /// 15 of the others; 6 = 30 of each). 0.5.2.1 sent 0, which has no root in these fields, so nothing grew there
    /// (不具合 2026-12-17). Which group the live server chose was not recorded: one at random per entry.
    /// </summary>
    public static uint Group(PlayerSave s) => s.Ext.FieldGroup is >= 1 and <= 6 ? s.Ext.FieldGroup : s.Ext.FieldGroup = (uint)Random.Shared.Next(1, 7);
    public static uint Scene(uint dungeon) => Rooms.Value[dungeon].Scene;
    public static uint Limit(uint dungeon) => Rooms.Value[dungeon].Limit;

    /// <summary>The field a key opens, 0 = not a key.</summary>
    public static uint Use(PlayerSave s, uint item)
    {
        var field = item == RandomKey ? Fields[711 + (uint)Random.Shared.Next(4)] : Fields.GetValueOrDefault(item);
        if (field != 0) { s.Ext.FieldKey = item; s.Ext.FieldKeyDungeon = field; }
        return field;
    }

    /// <summary>Entry: takes the key used (or the field's own one, for another round); false = none.</summary>
    public static bool Pay(PlayerSave s, uint dungeon, List<ItemDetail> paid)
    {
        if (!Is(dungeon)) return true;
        var key = s.Ext.FieldKeyDungeon == dungeon && s.Ext.FieldKey != 0 ? s.Ext.FieldKey : Fields.First(x => x.Value == dungeon).Key;
        if (!Account.Consume(s, key, 1, paid)) return false;
        s.Ext.FieldKey = s.Ext.FieldKeyDungeon = 0;
        s.Ext.FieldGathers.Clear();
        s.Ext.FieldGroup = (uint)Random.Shared.Next(1, 7);
        return true;
    }
}
