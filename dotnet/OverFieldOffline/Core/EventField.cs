using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// イベントフィールド (limited-time event dungeons 96001xx). Client tables only, no recording of a live event:
///   * NPC.Info rows with a period (OpeningTime / ClosingTime) and a function 21 whose SubMeterID is the dungeon;
///     the client shows the event NPC (and its entrance) only while the server time is inside that period.
///     Some event NPCs also carry function 25 = the event's BlessingTree (exchange of the event currency).
///   * Dungeon rows with NewConsumptionMode 3 / 4: ItemID × ItemNum is the entry ticket (6006 / 6008 / 6020 / 6025 / 6037 / 6038),
///     RewardID the clear reward (event currency such as 6007 ゴーストメダル ×60), DengeonQuestID the in-field tasks.
/// Flow used here (estimate): DungeonEnter pays the ticket (updateItem), DungeonFinish gives RewardID each clear (rewards).
/// The GUI / "event" command move the server clock into the event period like the gacha banners and wish trees.
/// </summary>
public static class EventField
{
    static readonly Lazy<Dictionary<uint, M.DungeonConfigure>> Dungeons = new(() =>
        GameData.LoadTable<M.AllDungeonDatas>("Dungeon").Dungeon.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));

    public sealed record Event(uint Npc, uint Dungeon, DateTime Open, DateTime Close, uint Ticket, uint Bless)
    {
        public string Label => $"[{Npc}] {Open:yyyy-MM-dd} ～ {Close:MM-dd}  ダンジョン {Dungeon}  チケット {GameData.ItemName((int)Ticket)}"
            + (Reward(Dungeon) is { Length: > 0 } r ? $"  報酬 {r}" : "");
    }

    public static readonly Lazy<List<Event>> Events = new(() =>
    {
        var npc = GameData.LoadTable<M.AllNPCDatas>("NPC");
        var list = new List<Event>();
        foreach (var n in npc.Info.Datas)
        {
            var open = GameData.ParseTime(n.OpeningTime); var close = GameData.ParseTime(n.ClosingTime);
            if (open == null || close == null) continue;
            var bless = (uint)(n.Funcs.FirstOrDefault(f => f.NewNPCFunction == 25)?.SubMeterID ?? 0);
            foreach (var f in n.Funcs.Where(f => f.NewNPCFunction == 21))
                if (Dungeons.Value.TryGetValue((uint)f.SubMeterID, out var d) && IsEvent(d))
                    list.Add(new Event((uint)n.ID, (uint)d.ID, open.Value, close.Value, (uint)d.ItemID, bless));
        }
        return list.OrderBy(e => e.Open).ThenBy(e => e.Npc).ToList();
    });

    static bool IsEvent(M.DungeonConfigure d) => d.ItemID != 0 && d.NewConsumptionMode is 3 or 4;
    public static bool IsEvent(uint dungeon) => Dungeons.Value.TryGetValue(dungeon, out var d) && IsEvent(d);

    static string Reward(uint dungeon) => Dungeons.Value.TryGetValue(dungeon, out var d) && d.RewardID != 0
        ? string.Join("・", Preview(d.RewardID).Select(x => $"{GameData.ItemName(x.Item)}×{x.Num}")) : "";

    /// <summary>Pool contents without rolling (minimum counts), for the selector label.</summary>
    static IEnumerable<(int Item, int Num)> Preview(int poolId)
    {
        IEnumerable<int> itemPools = GameData.RewardPools.TryGetValue(poolId, out var p) ? p.RewardPoolGroup.Select(x => x.RewardPoolGroupID) : new[] { poolId };
        foreach (var ip in itemPools)
            if (GameData.RewardItemPools.TryGetValue(ip, out var items))
                foreach (var it in items.RewardItemPoolGroup.Where(i => i.ItemID != 0)) yield return (it.ItemID, Math.Max(1, it.ItemMinCount));
    }

    public static Event? Find(uint npcOrDungeon) => Events.Value.FirstOrDefault(e => e.Npc == npcOrDungeon) ?? Events.Value.FirstOrDefault(e => e.Dungeon == npcOrDungeon);

    /// <summary>Move the server clock to 12 hours after the event opens (0 = real time).</summary>
    public static void SetPeriod(PlayerSave s, uint id)
    {
        var e = id == 0 ? null : Find(id);
        s.ClockOffsetMs = e == null ? 0 : (long)(e.Open.AddHours(12) - DateTime.Now).TotalMilliseconds;
    }

    /// <summary>Entry ticket: false = not enough (the caller answers ItemNotEnough).</summary>
    public static bool PayTicket(PlayerSave s, uint dungeon, List<ItemDetail> changes)
    {
        if (!Dungeons.Value.TryGetValue(dungeon, out var d) || !IsEvent(d)) return true;
        if (Account.Consume(s, (uint)d.ItemID, Math.Max(1, d.ItemNum), changes))
        {
            Log.Info($"イベントフィールド {dungeon}: {GameData.ItemName(d.ItemID)} ×{Math.Max(1, d.ItemNum)} を消費");
            return true;
        }
        Log.Warn($"イベントフィールド {dungeon}: 入場チケット {GameData.ItemName(d.ItemID)} が足りません（アイテム付与で追加できます）");
        return false;
    }

    /// <summary>Clear reward of an event dungeon (RewardID pool), given on every clear.</summary>
    public static void ClearReward(PlayerSave s, uint dungeon, Field.Grants g)
    {
        if (!Dungeons.Value.TryGetValue(dungeon, out var d) || !IsEvent(d) || d.RewardID == 0) return;
        var got = Field.Roll(s, d.RewardID);
        foreach (var (id, n) in got) Field.Give(s, id, n, g);
        Log.Info($"イベントフィールド {dungeon} の報酬: {string.Join("、", got.Select(x => $"{GameData.ItemName((int)x.Item)}×{x.Num}"))}");
    }
}
