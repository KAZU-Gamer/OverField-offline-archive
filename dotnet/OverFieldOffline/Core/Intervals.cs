using Google.Protobuf;
using Pb;
using M = global::Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// すきま (Interval; the second page of the 探索 screen). One is offered for 48 hours (ExploreInterval.RetentionTime), opened
/// with スタミナ (CaptainCount), done after 4 / 6 / 8 hours (Time) or at once for 晶石 (QuickNeedItemCount per minute left,
/// UIExploreSystem.OnIntervalFinish). Live 2026-12-03: SelfIntervalInitRsp {102, endTime} before, {isStart, interval with
/// the player as first member} after; opening 102 took 25 スタミナ. Other players joining is not possible offline.
/// Rewards: RewardPool 3011 / 3021 / 3031 (and 3012 / 3022 / 3032 for a member). No table refers to them, but their exp is
/// ten times the スタミナ of 101 / 102 / 103 (200 / 250 / 300, members 100 / 120 / 150), and they hold the にゃんコイン known
/// from すきま: exp, にゃんコイン, コイン, 通常募集券, one of the four garden keys 711..714.
/// Not recorded: how often the ticket and the key come (30 % and 60 % here), and when the next すきま appears (here as soon
/// as the last one is claimed or has expired).
/// ≤ 0.5.2 had no handler: it could not be opened (不具合 2026-12-16).
/// </summary>
public static class Intervals
{
    static readonly Lazy<Dictionary<uint, M.ExploreIntervalConfigure>> Rows = new(() =>
        GameData.LoadTable<M.AllExploreDatas>("Explore").ExploreInterval.Datas.ToDictionary(x => (uint)x.ID));

    /// <summary>
    /// Saved in real time and sent in the time the game sees: picking a banner period or an open channel moves the game's
    /// date by months, which must neither finish a running one nor make it last until then.
    /// </summary>
    static long Sent(PlayerSave s, long real) => real + Commerce.ClientOffset(s);

    /// <summary>The one offered or running; a new one when there is none or the offer has expired.</summary>
    static IntervalSave Current(PlayerSave s)
    {
        var now = Commerce.RealNowMs;
        var i = s.Ext.Interval;
        if (i != null && Rows.Value.TryGetValue(i.Id, out _)
            && (i.Start != 0 || now < i.End)) return i;
        var pick = Rows.Value.Values.ElementAt(Random.Shared.Next(Rows.Value.Count));
        return s.Ext.Interval = new IntervalSave { Id = (uint)pick.ID, End = now + pick.RetentionTime * 1000L };
    }

    public static List<IMessage> Init(PlayerSave s, string? name)
    {
        var i = Current(s);
        if (i.Start == 0) return new() { new SelfIntervalInitRsp { Status = StatusCode.Ok, IntervalId = i.Id, EndTime = Sent(s, i.End) } };
        var info = new IntervalInfo { IntervalId = i.Id, FinishTime = Sent(s, i.Finish), PlayerId = s.UserId, CreateTime = Sent(s, i.Start) };
        info.Member.Add(new FriendIntervalInfo { PlayerId = s.UserId, NickName = name ?? "", Head = s.Head ?? 0, JoinTime = Sent(s, i.Start) });
        return new() { new SelfIntervalInitRsp { Status = StatusCode.Ok, IsStart = true, Interval = info } };
    }

    public static List<IMessage> Start(PlayerSave s)
    {
        var i = Current(s); var row = Rows.Value[i.Id];
        if (i.Start != 0) return new() { new IntervalStartRsp { Status = StatusCode.ExploreNumLimit, ExploreId = i.Id, FinishTime = Sent(s, i.Finish) } };
        var g = new Field.Grants();
        Activities.RegenVitality(s, g.Pack);
        if (!Account.Consume(s, (uint)row.NeedItemID, row.CaptainCount, g.Pack)) return new() { new IntervalStartRsp { Status = StatusCode.ItemNotEnough } };
        i.Start = Commerce.RealNowMs; i.Finish = i.Start + row.Time * 1000L;
        Log.Info($"すきま {i.Id} を開始（{row.Time / 3600} 時間）");
        return Field.WithPack(new IntervalStartRsp { Status = StatusCode.Ok, ExploreId = i.Id, FinishTime = Sent(s, i.Finish) }, g, s);
    }

    /// <summary>Finish now: the price the client shows, QuickNeedItemCount for each minute left (begun ones count).</summary>
    public static List<IMessage> Quick(PlayerSave s)
    {
        var i = Current(s); var row = Rows.Value[i.Id];
        if (i.Start == 0) return new() { new IntervalQuickRsp { Status = StatusCode.BadReq } };
        var now = Commerce.RealNowMs;
        var g = new Field.Grants();
        long minutes = i.Finish <= now ? 0 : (i.Finish - now) / 1000 / 60 + ((i.Finish - now) / 1000 % 60 > 0 ? 1 : 0);
        if (minutes > 0)
        {
            if (!Account.Consume(s, (uint)row.QuickNeedItem, minutes * row.QuickNeedItemCount, g.Pack)) return new() { new IntervalQuickRsp { Status = StatusCode.ItemNotEnough } };
            i.Finish = now;
        }
        return Field.WithPack(new IntervalQuickRsp { Status = StatusCode.Ok, ExploreId = i.Id, FinishTime = Sent(s, i.Finish) }, g, s);
    }

    public static List<IMessage> Reward(PlayerSave s, IntervalRewardReq q)
    {
        var i = Current(s);
        if ((q.FriendId != 0 && q.FriendId != s.UserId) || i.Start == 0 || Commerce.RealNowMs < i.Finish)
            return new() { new IntervalRewardRsp { Status = StatusCode.BadReq, FriendId = q.FriendId } };
        var g = new Field.Grants();
        foreach (var group in GameData.RewardPools[3001 + ((int)i.Id - 100) * 10].RewardPoolGroup)
        {
            var items = GameData.RewardItemPools[group.RewardPoolGroupID].RewardItemPoolGroup;
            int chance = items.Count > 1 ? 60 : items[0].ItemID == 104 ? 30 : 100;
            if (Random.Shared.Next(100) >= chance) continue;
            var x = items[Random.Shared.Next(items.Count)];
            Field.Give(s, (uint)x.ItemID, Random.Shared.Next(x.ItemMinCount, x.ItemMaxCount + 1), g);
        }
        s.Ext.Interval = null;
        Log.Info($"すきま {i.Id} の報酬を受取");
        var rsp = new IntervalRewardRsp { Status = StatusCode.Ok, FriendId = q.FriendId, ExploreId = i.Id };
        rsp.Rewards.AddRange(g.Shown);
        return Field.WithPack(rsp, g, s);
    }
}

public sealed class IntervalSave
{
    public uint Id { get; set; }
    /// <summary>The offer ends (Unix ms); only before it is opened.</summary>
    public long End { get; set; }
    /// <summary>Opened (Unix ms), 0 = only offered.</summary>
    public long Start { get; set; }
    public long Finish { get; set; }
}
