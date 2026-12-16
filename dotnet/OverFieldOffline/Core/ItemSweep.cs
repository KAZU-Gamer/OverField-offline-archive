using Google.Protobuf;
using Pb;
using M = global::Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// 素材の即時入手 (ItemSweepReq): the two buttons of 入手方法 in the character screen (UICharacterSystem.QuickAccessButton =
/// スタミナ, DiamondButton = 晶石). QuickObtaining lists, for 24 items and by player level, the number one run gives and
/// its price. The client sends the number of items, a multiple of that (runs × Num).
/// Recording 2026-12-03, Lv50: 1102 ×1 = 10 スタミナ and 100 player exp, ×2 = 20 and 200; the rewards list both.
/// ≤ 0.5.2 had no handler: an empty OK, nothing taken and nothing given (不具合 2026-12-16).
/// </summary>
public static class ItemSweep
{
    const uint Vitality = 10, Crystal = 102, PlayerExp = 1;
    const long ExpPerVitality = 10;
    static readonly Lazy<Dictionary<uint, M.QuickObtainingConfigure>> Rows = new(() =>
        GameData.LoadTable<M.AllQuickObtainingDatas>("QuickObtaining").QuickObtaining.Datas.ToDictionary(x => (uint)x.ID));

    /// <summary>The row of the player's level (the last one whose PlayerLevel is reached), null = not obtainable this way.</summary>
    public static M.QuickObtainingItem? Row(PlayerSave s, uint item) =>
        Rows.Value.TryGetValue(item, out var c) ? c.QuickObtainingItem.Where(x => x.PlayerLevel <= s.Level).OrderBy(x => x.PlayerLevel).LastOrDefault() : null;

    public static List<IMessage> Sweep(PlayerSave s, ItemSweepReq q)
    {
        static List<IMessage> Fail(StatusCode c) => new() { new ItemSweepRsp { Status = c } };
        var row = Row(s, q.ItemId);
        if (row == null || row.Num <= 0) return Fail(StatusCode.CfgNotFound);
        if (q.Count == 0) return Fail(StatusCode.BadReq);
        long runs = (q.Count + row.Num - 1L) / row.Num;
        var g = new Field.Grants();
        if (q.IsSweep) Activities.RegenVitality(s, g.Pack);
        long cost = runs * (q.IsSweep ? row.NeedVitality : row.NeedSpecialcurrency);
        if (!Account.Consume(s, q.IsSweep ? Vitality : Crystal, cost, g.Pack)) return Fail(StatusCode.ItemNotEnough);
        Field.Give(s, q.ItemId, runs * row.Num, g);
        if (q.IsSweep) Field.Give(s, PlayerExp, cost * ExpPerVitality, g);
        Log.Info($"即時入手: {GameData.ItemName((int)q.ItemId)} ×{runs * row.Num}（{GameData.ItemName((int)(q.IsSweep ? Vitality : Crystal))} {cost}）");
        var rsp = new ItemSweepRsp { Status = StatusCode.Ok };
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }
}
