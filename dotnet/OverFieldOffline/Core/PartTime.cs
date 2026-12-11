using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// アルバイト (EQuestType DailyQuest, Quest.NewType 4: 500101..500123, にゃんコイン 100..300). The client lists the
/// type-4 quests (UIPlotTasksSystem.ShowDailyTask -> GetCurrentTypeQuestDataList(4)), each with its multiplier
/// (QuestSystem.GetDailyDiameter = Quest.bonusTimes), and the week's bonuses left (QuestDetail.dailyQuestBonusWeekLeft,
/// "今週の残り" ×20 / ×10 / ×5 from GlobalConfig DayFiveQuestBonus1..3 = [multiplier, per week, per day]: [20,3,1],
/// [10,5,2], [5,10,5]).
/// The live account (recording 2026-12-03): 500105 ×20 claimed and 500122/500104 ×10, 500107/500114/500101 ×5 in
/// progress, week left 2 / 5 / 9 — so a bonus is used when its reward is claimed, not when it is handed out.
/// ≤ v0.5 never handed these quests out, so the screen stayed empty after 一章 (不具合 2026-12-11).
/// Here, once アルバイト (100000030) is open, five are drawn every day at 05:00 ("DayFive"); the bonuses go to them in
/// order (×20 up to its per-day count, then ×10, then ×5) while the week has some left, the rest are ×1. Claiming gives
/// the reward × the multiplier. The reward multiplied is an assumption (the client shows the multiplier next to it).
/// </summary>
public static class PartTime
{
    public const uint UnlockFunction = 100000030;
    public const int PerDay = 5;

    public sealed record Tier(uint Mult, int PerWeek, int PerDayMax);

    /// <summary>GlobalConfig DayFiveQuestBonus1..3 (multiplier, per week, per day).</summary>
    public static readonly Lazy<List<Tier>> Tiers = new(() => Enumerable.Range(1, 3).Select(i =>
        new Tier((uint)GameData.ConfigInt($"DayFiveQuestBonus{i}", i switch { 1 => 20, 2 => 10, _ => 5 }, 0),
                 (int)GameData.ConfigInt($"DayFiveQuestBonus{i}", i switch { 1 => 3, 2 => 5, _ => 10 }, 1),
                 (int)GameData.ConfigInt($"DayFiveQuestBonus{i}", i switch { 1 => 1, 2 => 2, _ => 5 }, 2))).ToList());

    static readonly Lazy<List<uint>> Pool = new(() => GameData.Quests.Values
        .Where(q => q.NewType == (int)EQuestType.DailyQuest).Select(q => (uint)q.ID).OrderBy(x => x).ToList());

    public static bool IsPartTime(uint questId) =>
        GameData.Quests.TryGetValue((int)questId, out var c) && c.NewType == (int)EQuestType.DailyQuest;

    static DateTime GameDay => DateTime.Now.AddHours(-5).Date;
    static string WeekKey { get { var d = GameDay; return d.AddDays(-(((int)d.DayOfWeek + 6) % 7)).ToString("yyyyMMdd"); } }

    /// <summary>Bonuses of the tier left this week (claimed ones are used).</summary>
    public static int WeekLeft(PlayerSave s, Tier t)
    {
        var week = WeekKey;
        foreach (var k in s.Ext.PartTimeBonusUsed.Keys.Where(k => !k.StartsWith(week + ":")).ToList()) s.Ext.PartTimeBonusUsed.Remove(k);
        return Math.Max(0, t.PerWeek - s.Ext.PartTimeBonusUsed.GetValueOrDefault($"{week}:{t.Mult}"));
    }

    /// <summary>QuestDetail.dailyQuestBonusWeekLeft / DayLeft (the live server sent the same values in both).</summary>
    public static DailyQuestBonus BonusLeft(PlayerSave s)
    {
        var t = Tiers.Value;
        return new DailyQuestBonus { Bonus1Left = (uint)WeekLeft(s, t[0]), Bonus2Left = (uint)WeekLeft(s, t[1]), Bonus3Left = (uint)WeekLeft(s, t[2]) };
    }

    /// <summary>A new day (05:00): drop yesterday's アルバイト (keep the ones waiting for their reward) and draw five.</summary>
    public static bool Refresh(PlayerSave s)
    {
        var x = s.Ext;
        if (!s.UnlockFunctions.Contains(UnlockFunction) || x.PartTimeDay == Extras.Today) return false;
        s.Quests.RemoveAll(q => IsPartTime(q.Id) && q.Status != (int)QuestStatus.Completed);
        var keep = s.Quests.Where(q => IsPartTime(q.Id)).Select(q => q.Id).ToHashSet();
        var pick = Pool.Value.Where(id => !keep.Contains(id)).OrderBy(_ => Random.Shared.Next()).Take(PerDay).ToList();
        // bonuses in order, within the week's and the day's counts
        var slots = new List<uint>();
        foreach (var t in Tiers.Value)
            for (int i = 0; i < Math.Min(t.PerDayMax, WeekLeft(s, t)); i++) slots.Add(t.Mult);
        int n = 0;
        foreach (var id in pick)
            if (Account.AddQuest(s, id) is { } q) q.Bonus = n < slots.Count ? slots[n++] : 1;
        x.PartTimeDay = Extras.Today;
        Log.Info("アルバイトを更新：" + string.Join("、", s.Quests.Where(q => IsPartTime(q.Id)).Select(q => $"{q.Id}×{Math.Max(1, q.Bonus)}")));
        return true;
    }

    /// <summary>Claim: how many times the reward is given; the bonus is used (counted for the week).</summary>
    public static int Claim(PlayerSave s, QuestSave q)
    {
        var mult = Math.Max(1u, q.Bonus);
        if (mult > 1 && Tiers.Value.FirstOrDefault(t => t.Mult == mult) is { } t && WeekLeft(s, t) > 0)
        {
            var k = $"{WeekKey}:{t.Mult}";
            s.Ext.PartTimeBonusUsed[k] = s.Ext.PartTimeBonusUsed.GetValueOrDefault(k) + 1;
            Log.Info($"アルバイト {q.Id} の報酬 ×{mult}（今週の残り {WeekLeft(s, t)}）");
            return (int)mult;
        }
        return 1;
    }
}
