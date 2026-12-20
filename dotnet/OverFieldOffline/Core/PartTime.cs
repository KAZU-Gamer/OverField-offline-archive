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
/// Five are open at once (DayFiveQuestMaxNum). Claiming one brings the next at once (three claims there: 500111 ×20 ->
/// 500114 ×5, 500101 ×5 -> 500105 ×5, 500114 ×5 -> 500104 ×5), without end (DayFiveQuestMaxAdd 99999): the day's
/// ×20 ×1, ×10 ×2, ×5 ×5 first, then ×1. At 05:00 the five are ended and five new ones come; the week's bonuses of
/// those not claimed are not used (2026-12-04: 1 / 5 / 7 as the evening before, again ×20 ×10 ×10 ×5 ×5). One done but
/// not claimed was not recorded; it is ended too. ≤ 0.5.2.2 beta4 gave five a day and kept the done ones (不具合
/// 2026-12-20). Claiming gives the reward × the multiplier.
/// </summary>
public static class PartTime
{
    public const uint UnlockFunction = 100000030;
    static readonly int AtOnce = (int)GameData.ConfigInt("DayFiveQuestMaxNum", 5);

    public sealed record Tier(uint Mult, int PerWeek, int PerDayMax);

    /// <summary>GlobalConfig DayFiveQuestBonus1..3 (multiplier, per week, per day).</summary>
    public static readonly Lazy<List<Tier>> Tiers = new(() => Enumerable.Range(1, 3).Select(i =>
        new Tier((uint)GameData.ConfigInt($"DayFiveQuestBonus{i}", i switch { 1 => 20, 2 => 10, _ => 5 }, 0),
                 (int)GameData.ConfigInt($"DayFiveQuestBonus{i}", i switch { 1 => 3, 2 => 5, _ => 10 }, 1),
                 (int)GameData.ConfigInt($"DayFiveQuestBonus{i}", i switch { 1 => 1, 2 => 2, _ => 5 }, 2))).ToList());

    /// <summary>Not handed out (仕様 2026-12-20; none of them is in the recordings): 家具の製作 500115, 家具加工 500118, リクルート 500120.</summary>
    static readonly HashSet<uint> LeftOut = new() { 500115, 500118, 500120 };

    static readonly Lazy<List<uint>> Pool = new(() => GameData.Quests.Values
        .Where(q => q.NewType == (int)EQuestType.DailyQuest && !LeftOut.Contains((uint)q.ID)).Select(q => (uint)q.ID).OrderBy(x => x).ToList());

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

    static bool Active(QuestSave q) => IsPartTime(q.Id) && q.Status != (int)QuestStatus.Finish;

    /// <summary>The multiplier of the next one: the highest with some left for the day and (less those in hand) for the week; else 1.</summary>
    static uint NextBonus(PlayerSave s)
    {
        foreach (var t in Tiers.Value)
            if (s.Ext.PartTimeGiven.GetValueOrDefault(t.Mult) < t.PerDayMax && WeekLeft(s, t) > s.Quests.Count(q => Active(q) && q.Bonus == t.Mult)) return t.Mult;
        return 1;
    }

    /// <summary>
    /// Keep the set as it should be: a new day (05:00) ends all of yesterday's, also one done but not claimed (its bonus
    /// is not used), and the free places are filled. Returns yesterday's ended ones and the new ones; null = no change.
    /// </summary>
    static (List<QuestSave> Ended, List<QuestSave> New)? Update(PlayerSave s)
    {
        var x = s.Ext;
        if (!s.UnlockFunctions.Contains(UnlockFunction)) return null;
        var ended = new List<QuestSave>();
        if (x.PartTimeDay != Extras.Today)
        {
            ended = s.Quests.Where(Active).ToList();
            s.Quests.RemoveAll(q => IsPartTime(q.Id));
            x.PartTimeDay = Extras.Today; x.PartTimeGiven.Clear(); x.PartTimeLast = 0;
        }
        else if (x.PartTimeGiven.Count == 0) // a set of ≤ 0.5.2.2 beta4: no counts yet
            foreach (var g in s.Quests.Where(q => IsPartTime(q.Id)).GroupBy(q => Math.Max(1, q.Bonus))) x.PartTimeGiven[g.Key] = g.Count();
        // one of LeftOut still in progress is replaced, its bonus goes to the next; a done one can be claimed
        foreach (var q in s.Quests.Where(q => LeftOut.Contains(q.Id) && q.Status == (int)QuestStatus.InProgress).ToList())
        {
            s.Quests.Remove(q); ended.Add(q);
            var b = Math.Max(1, q.Bonus);
            if (x.PartTimeGiven.GetValueOrDefault(b) > 0) x.PartTimeGiven[b]--;
        }
        var added = new List<QuestSave>();
        for (int n = s.Quests.Count(Active); n < AtOnce; n++)
        {
            // one not seen today while there is any, then those done today again, not the last one
            var have = s.Quests.Where(q => IsPartTime(q.Id)).ToDictionary(q => q.Id);
            var pick = Pool.Value.Where(id => !have.ContainsKey(id)).ToList();
            if (pick.Count == 0) pick = have.Values.Where(q => !Active(q) && !LeftOut.Contains(q.Id) && q.Id != x.PartTimeLast).Select(q => q.Id).ToList();
            if (pick.Count == 0) break;
            var id = pick[Random.Shared.Next(pick.Count)];
            var bonus = NextBonus(s);
            s.Quests.RemoveAll(q => q.Id == id);
            if (Account.AddQuest(s, id) is not { } quest) break;
            quest.Bonus = bonus;
            x.PartTimeGiven[bonus] = x.PartTimeGiven.GetValueOrDefault(bonus) + 1;
            added.Add(quest);
        }
        if (added.Count == 0 && ended.Count == 0) return null;
        Log.Info("アルバイトを追加：" + string.Join("、", added.Select(q => $"{q.Id}×{q.Bonus}")));
        return (ended, added);
    }

    /// <summary>Login: the main data carries the quests.</summary>
    public static bool Refresh(PlayerSave s) => Update(s) != null;

    /// <summary>Online: one QuestNotice with yesterday's as Finish, then the new ones (recording 2026-12-03 / 04).</summary>
    public static QuestNotice? Changes(PlayerSave s)
    {
        if (Update(s) is not { } c) return null;
        var n = new QuestNotice { Status = StatusCode.Ok };
        foreach (var q in c.Ended) { var p = Account.QuestPb(q); p.Status = QuestStatus.Finish; n.Quests.Add(p); }
        n.Quests.AddRange(c.New.Select(Account.QuestPb));
        foreach (var q in c.Ended.Concat(c.New)) s.PendingQuests.Remove(q.Id);
        return n;
    }

    /// <summary>Claim: how many times the reward is given; the bonus is used (counted for the week).</summary>
    public static int Claim(PlayerSave s, QuestSave q)
    {
        var mult = Math.Max(1u, q.Bonus);
        s.Ext.PartTimeLast = q.Id;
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
