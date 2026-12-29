using Google.Protobuf;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// 祈願クエスト (2026-12-06): the four daily quests of the 日課 screen. They are the quests of EQuestType RandomEventQuest
/// (Quest.NewType 7, 520001..524008, reward pool 2000600 = 祈りの欠片). The live server hands out four of them every day at
/// 05:00 in PlayerMainDataRsp.dailyTask.tasks (slot 1..4 -> quest ID) and DailyTaskUpdateNotice (recordings 2026-12-02 and
/// 2026-12-04: 521007/522006/524001/522005 and 521004/523015/523018/522003). How the live server picks them is not known:
/// here four are drawn at random from the 521..524 groups (520xxx, the larger amounts, were never handed out in the
/// recordings), leaving out what cannot be done offline and the fields the player has not reached yet.
/// </summary>
public static class WishQuests
{
    public const int Slots = 4;

    /// <summary>Not doable offline (or no request is known that counts them).</summary>
    static readonly HashSet<uint> NotOffline = new()
    {
        522003, // 他人の庭園に「いいね」(GardenLike)
        522004, // 新しい友達を作る (AddFriend)
        // チャンネルを1回切り替え: its condition is the one of 522001 (Emotion 74, a stamp) instead of ChangeChannelNum 156, so
        // a channel change cannot have completed it on the live server; not known from there either. No longer drawn.
        522002,
        524008, // 家具加工1回 (MakeProcess1): none of the 704 Make recipes is a processing one, so it cannot be done at all
    };

    /// <summary>Condition of 522002: a channel change counts for a set drawn before it was left out (Handlers.ChangeScene).</summary>
    public const uint ChannelCondition = 15220021;
    /// <summary>Conditions of 524008 and 500118 (家具加工): making furniture counts (Extras.Craft), nothing else could.</summary>
    public static readonly uint[] FurnitureConditions = { 15240081, 15001181 };

    /// <summary>The pool: quest ID and, for the 523xxx field quests, the field of the condition (Achieve.Param).</summary>
    static readonly Lazy<List<(uint Id, uint Field)>> Pool = new(() => GameData.Quests.Values
        .Where(q => q.NewType == (int)EQuestType.RandomEventQuest && q.ID / 1000 != 520 && !NotOffline.Contains((uint)q.ID))
        .Select(q =>
        {
            uint field = 0;
            if (GameData.QuestConditions.TryGetValue(q.ConditionSetGroupID, out var conds))
                foreach (var c in conds)
                    if (GameData.Achieves.TryGetValue(c, out var a) && a.Param.Count > 0 && q.ID / 1000 == 523) field = (uint)a.Param[0];
            return ((uint)q.ID, field);
        })
        .OrderBy(x => x.Item1).ToList());

    public static bool IsWish(uint questId) =>
        GameData.Quests.TryGetValue((int)questId, out var c) && c.NewType == (int)EQuestType.RandomEventQuest;

    /// <summary>Fields the player has reached: landmarks found there, and the field the player is in.</summary>
    static HashSet<uint> Fields(PlayerSave s)
    {
        var f = s.Field.Areas.Values.Where(a => a.State >= 1).Select(a => a.SceneId).ToHashSet();
        f.Add(s.SceneId);
        return f;
    }

    /// <summary>
    /// A new day (05:00): drop yesterday's wish quests and draw four new ones (Account.AddQuest: they go to PendingQuests).
    /// Returns true when a new set was drawn.
    /// </summary>
    public static bool Refresh(PlayerSave s)
    {
        var x = s.Ext;
        if (!s.TutorialDone || (x.WishDay == Extras.Today && x.WishTasks.Count > 0)) return false;
        MailUnclaimed(s);
        s.Quests.RemoveAll(q => IsWish(q.Id));
        var fields = Fields(s);
        var pick = Pool.Value.Where(p => p.Field == 0 || fields.Contains(p.Field)).OrderBy(_ => Random.Shared.Next()).Take(Slots).ToList();
        x.WishTasks.Clear();
        uint slot = 1;
        foreach (var (id, _) in pick)
            if (Account.AddQuest(s, id) != null) x.WishTasks[slot++] = id;
        x.WishDay = Extras.Today;
        Log.Info("祈願クエスト（日課）を更新：" + string.Join("、", x.WishTasks.Values));
        return true;
    }

    /// <summary>
    /// Yesterday's wish quests done but not claimed: their rewards come by mail. GlobalConfig DailyTaskRewardMailId (3202) =
    /// Mail 20 「祈願クエスト報酬」「あなたは昨日の祈願報酬を受け取るのを忘れていたようで…」. ≤ 0.5.2.3 dropped them.
    /// </summary>
    static void MailUnclaimed(PlayerSave s)
    {
        var items = new Dictionary<uint, long>();
        var done = s.Quests.Where(q => IsWish(q.Id) && q.Status != (int)QuestStatus.Finish && (q.Status == (int)QuestStatus.Completed || Account.Done(q))).ToList();
        foreach (var q in done)
            foreach (var pool in new[] { GameData.Quests[(int)q.Id].Reward, GameData.Quests[(int)q.Id].FirstReward })
                if (pool != 0) foreach (var (id, n) in Account.RollRewardPool(s, pool)) items[id] = items.GetValueOrDefault(id) + n;
        if (items.Count == 0) return;
        Extras.SendMail(s, (uint)Life.ConfigInt("DailyTaskRewardMailId", 20), items.Select(i => new BaseItem { ItemId = i.Key, Num = i.Value }));
        Log.Info($"受け取っていない祈願クエスト {done.Count} 件の報酬をメールで送りました");
    }

    /// <summary>PlayerMainDataRsp.dailyTask: the slots, today's conversions and the 祈願石 waiting.</summary>
    public static PlayerDailyTask Pb(PlayerSave s)
    {
        var (done, left) = Extras.DailyExchangeState(s);
        var d = new PlayerDailyTask { TodayConverted = done, ExchangeTimesLeft = left };
        foreach (var (k, v) in s.Ext.WishTasks) d.Tasks[k] = v;
        return d;
    }

    /// <summary>
    /// Online over 05:00: the new set (DailyTaskUpdateNotice; the quests themselves go out as a QuestNotice by Flush). Also
    /// when the shards reached the cost of a 祈願石 (Extras.ConvertShards): the same notice, then the shards left.
    /// </summary>
    public static IEnumerable<IMessage> Changes(PlayerSave s)
    {
        var mails = s.Ext.Mails.Count;
        var fresh = Refresh(s);
        foreach (var m in s.Ext.Mails.Skip(mails).ToList())
            if (Account.FromB64<MailBriefData>(m.Raw) is { } mail) yield return new ReceiveMailNotice { Status = StatusCode.Ok, Mail = mail };
        var converted = Extras.ConvertShards(s);
        if (!fresh && !converted) yield break;
        var (done, left) = Extras.DailyExchangeState(s);
        var n = new DailyTaskUpdateNotice { Status = StatusCode.Ok, TodayConverted = done, ExchangeTimesLeft = left };
        foreach (var (k, v) in s.Ext.WishTasks) n.Tasks[k] = v;
        yield return n;
        if (!converted) yield break;
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.Add(Account.BaseDetail(WishShards.Shard, s.Items.GetValueOrDefault(WishShards.Shard)));
        yield return pack;
    }
}
