using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// 祈りの欠片 (item 124) from play: the in-game tutorial 「祈願石欠片の獲得」 (pages 3..5) says that battles, gathering,
/// fishing, supply boxes, cooking, weaving and crafting, and placing garden decorations may give some. The conditions are
/// the Achieve rows of EFunctionOfAchievement MoonQuest (20010001..20010023, e.g. 20010002 KillMonsterNum ×1,
/// 20010004 UseVitality ×30). The live server sent MoonQuestGamePlayRewardNotice {id, rewards} when one paid out, with
/// id = 1100 + the row's index (1101 = 20010002, 1103 = 20010004, 1119 = 20010020 Gacha; recording 2026-12-03, 1.5 h:
/// 61 notices, 124 ×5 each, ×20 for 30 stamina). The chances below are what that recording shows (kills 3 of 46,
/// supply boxes 5 of 23, every gacha pull, every 30 stamina, about half of the crafts), not a published rate.
/// ≤ 0.5.2 gave shards only for the moons and the wish quests.
/// </summary>
public static class WishShards
{
    public const uint Shard = 124;
    const uint FirstRow = 20010001, FirstNoticeId = 1100;

    static readonly Lazy<List<(uint Cond, EAchieveCondition Type, uint Count)>> Rows = new(() => GameData.Achieves.Values
        .Where(a => a.NewFunctionOfAchievement == (int)EFunctionOfAchievement.MoonQuest)
        .OrderBy(a => a.ID)
        .Select(a => ((uint)a.ID, (EAchieveCondition)a.NewAchieveCondition, (uint)Math.Max(1, a.CountParam)))
        .ToList());

    /// <summary>Chance and amount per condition (default 30 %, ×5).</summary>
    static readonly Dictionary<EAchieveCondition, (double P, long N)> Rates = new()
    {
        [EAchieveCondition.KillMonsterNum] = (0.1, 5),
        [EAchieveCondition.UseVitality] = (1.0, 20),
        [EAchieveCondition.Gacha] = (1.0, 5),
        [EAchieveCondition.OpenBox0] = (0.2, 5),
        [EAchieveCondition.CookingSuccessNum0] = (0.5, 5),
        [EAchieveCondition.HandicraftSuccess1] = (0.5, 5), [EAchieveCondition.MakeSuccess1] = (0.5, 5), [EAchieveCondition.SpinSuccess1] = (0.5, 5),
        [EAchieveCondition.HandicraftProcess1] = (0.5, 5), [EAchieveCondition.MakeProcess1] = (0.5, 5), [EAchieveCondition.SpinProcess1] = (0.5, 5),
        [EAchieveCondition.FinishSideQuestEventNum] = (0.5, 5),
        [EAchieveCondition.IdleSecondsInMoonSpot] = (1.0, 5),
        [EAchieveCondition.GardenLikedByOthers] = (1.0, 5),
    };

    /// <summary>For tests: every roll pays out (OF_SHARDS_ALWAYS=1).</summary>
    static readonly bool Always = Environment.GetEnvironmentVariable("OF_SHARDS_ALWAYS") == "1";

    /// <summary>Called by Account.Progress for every counted action.</summary>
    public static void OnEvent(PlayerSave s, EAchieveCondition type, uint amount)
    {
        // not in the tutorial: the reward notice opens the client's wish guide over it. 0.5.2.1 paid there too, e.g. for
        // the first battles and chests before the exit windmill (不具合 2026-12-17). Same rule as WishQuests.
        if (amount == 0 || !s.TutorialDone) return;
        foreach (var (cond, t, count) in Rows.Value)
        {
            if (t != type) continue;
            var have = (ulong)s.Ext.MoonQuest.GetValueOrDefault(cond) + amount;
            var (p, n) = Rates.TryGetValue(type, out var r) ? r : (0.3, 5L);
            for (; have >= count; have -= count)
                if (Always || Random.Shared.NextDouble() < p) Pay(s, FirstNoticeId + (cond - FirstRow), n);
            s.Ext.MoonQuest[cond] = (uint)have;
        }
    }

    /// <summary>Give n shards: PackNotice, and MoonQuestGamePlayRewardNotice when there is a MoonQuest id.</summary>
    public static void Pay(PlayerSave s, uint? noticeId, long n)
    {
        var changes = new List<ItemDetail>();
        Account.Grant(s, Shard, n, changes);
        s.PendingPack.AddRange(changes);
        if (noticeId is uint id)
        {
            var notice = new MoonQuestGamePlayRewardNotice { Status = StatusCode.Ok, Id = id };
            notice.Rewards.Add(Account.BaseDetail(Shard, n));
            s.PendingNotices.Add(notice);
        }
        Log.Info($"祈りの欠片 ×{n} を入手");
    }
}
