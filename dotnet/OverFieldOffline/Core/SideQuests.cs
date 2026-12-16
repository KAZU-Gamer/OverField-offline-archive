using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// サブクエスト (日常イベント, EQuestType SideQuest, 118 quests: 桜庭・昼 / ベハイム・正 / 桜庭・夜 / セルゲイ 20 each,
/// スノードーム 10, 鍋 28). ≤ 0.5.2 never offered them: they could only be taken by a direct request.
///
///  * unlocked by function 100000031 「日常イベントを解放」 (Reward 652 of main quest 100094 「詳細探索」)
///  * the live server offers them when a field is entered, with no talk and no accept request (recording 2026-12-03:
///    ChangeSceneChannelReq 3 → FlagUnlockAddNotice [31001] → QuestNotice 303011 InProgress → ChangeSceneChannelRsp)
///  * the map flag of a quest is its QuestResource (type 1, QuestResourceID = flag, SceneID = field)
///
/// Not known: how many run at once, how they are drawn, how often they change. The live account had two running in
/// 桜庭・昼 and two in ベハイム・正, so here a field keeps up to two running; each entry tops it up from the event rows
/// (3010x1 → 3010x2 → …, one quest per row at a time): the least played row, and in it the least done quest, first.
/// Finished quests come again (ユーザー指定 2026-12-14); the first reward (FirstReward) is given only the first time
/// (ExtraSave.SideFirstClaimed), the normal reward every time.
/// </summary>
public static class SideQuests
{
    public const uint UnlockFunction = 100000031;
    public const int RunningPerField = 2;

    public sealed record Entry(uint Quest, uint Scene, uint Flag);

    /// <summary>Side quests by field, in ID order.</summary>
    static readonly Lazy<Dictionary<uint, List<Entry>>> ByScene = new(() =>
    {
        var res = GameData.LoadTable<M.AllQuestDatas>("Quest").QuestResource.Datas
            .GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First());
        var list = new List<Entry>();
        foreach (var (id, q) in GameData.Quests.Where(x => x.Value.NewType == (int)EQuestType.SideQuest).OrderBy(x => x.Key))
        {
            var r = res.TryGetValue(id, out var rr) ? rr.QuestResourceItems.FirstOrDefault(i => i.NewQuestResourceType == 1 && i.SceneID != 0) : null;
            var scene = r != null ? (uint)r.SceneID : Laplace.SideQuestScene((uint)id);
            if (scene == 0) continue;
            list.Add(new Entry((uint)id, scene, r != null ? (uint)r.QuestResourceID : 0));
        }
        return list.GroupBy(e => e.Scene).ToDictionary(g => g.Key, g => g.ToList());
    });

    public static bool IsSide(uint questId) => GameData.Quests.TryGetValue((int)questId, out var q) && q.NewType == (int)EQuestType.SideQuest;

    /// <summary>The event row of a quest (3010x1..3010x4 → 30101x): one quest of a row runs at a time.</summary>
    static uint Row(uint questId) => questId / 10;

    /// <summary>A finished side quest offered again: in progress from zero, its first reward already given.</summary>
    static QuestSave Restart(PlayerSave s, QuestSave q)
    {
        s.Ext.SideFirstClaimed.Add(q.Id); // finished before (also by ≤ 0.5.2, which gave the first reward with it)
        if (!s.Ext.SideDone.ContainsKey(q.Id)) s.Ext.SideDone[q.Id] = 1;
        q.Status = (int)QuestStatus.InProgress;
        foreach (var c in q.Conds) { c.Status = (int)QuestStatus.InProgress; c.Progress = 0; }
        s.PendingQuests.Add(q.Id);
        World.OnQuestRestarted(s, q);
        return q;
    }

    /// <summary>Entering a field: offer its side quests. Returns the map flags and the quests added.</summary>
    public static (List<uint> Flags, List<QuestSave> Quests) Offer(PlayerSave s, uint scene)
    {
        var flags = new List<uint>(); var added = new List<QuestSave>();
        if (!s.UnlockFunctions.Contains(UnlockFunction) || !ByScene.Value.TryGetValue(scene, out var entries)) return (flags, added);
        var taken = s.Quests.Where(q => IsSide(q.Id)).GroupBy(q => q.Id).ToDictionary(g => g.Key, g => g.First());
        bool Running(uint id) => taken.TryGetValue(id, out var q) && q.Status != (int)QuestStatus.Finish;
        int Done(uint id) => taken.ContainsKey(id) ? Math.Max(1, s.Ext.SideDone.GetValueOrDefault(id)) : 0;
        var busyRows = entries.Where(e => Running(e.Quest)).Select(e => Row(e.Quest)).ToHashSet();
        int running = entries.Count(e => Running(e.Quest));
        // the rows played least first, so every event row comes round in turn
        foreach (var row in entries.GroupBy(e => Row(e.Quest)).OrderBy(g => g.Sum(e => Done(e.Quest))).ThenBy(g => g.Key))
        {
            if (running >= RunningPerField) break;
            if (busyRows.Contains(row.Key)) continue;
            var next = row.OrderBy(e => Done(e.Quest)).ThenBy(e => e.Quest).First();
            QuestSave? q;
            if (taken.TryGetValue(next.Quest, out var old)) q = Restart(s, old);
            else q = Account.AddQuest(s, next.Quest);
            if (q == null) continue;
            added.Add(q); running++;
            if (next.Flag != 0) flags.Add(next.Flag);
            Log.Info($"サブクエスト {next.Quest} を配信（フィールド {scene}）");
        }
        return (flags, added);
    }
}
