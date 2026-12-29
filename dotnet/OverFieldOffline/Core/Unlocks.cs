using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// Feature unlocks (PlayerUnlock items, 1000000xx) that follow story quests.
/// Most come in a quest's reward pool (101132 -> 100000030 アルバイト, 100000041 依頼クエスト, ...), which
/// Account.Grant applies when the quest is rewarded. Two gaps (不具合 2026-12-11):
///  * 100000042 外伝クエスト (ExtraChapter) is in no reward pool: the live server opens it by itself. The spin-off
///    table (Story.ExtraChapter) gates its first chapters on quest 101097 (第一章), so it opens when that quest is done.
///  * saves that finished a quest before its reward reached the bag (older versions, imported progress) never got the
///    function; the login catches up from the finished quests.
/// </summary>
public static class Unlocks
{
    public const uint ExtraChapter = 100000042;
    /// <summary>
    /// 祈願の樹 (BlessingTree): in no reward pool and the table names no condition (PlayerUnlock.Para 0); the live account
    /// has it. Like the 通行証 (BattlePass.EnsureUnlocked) it opens with the tutorial's functions (Handlers.Tutorial; older saves at login) (不具合 2026-12-11: the tree
    /// never showed on an offline account). Which trees are shown still follows the server clock (Bless.SetPeriod).
    /// </summary>
    public const uint BlessingTree = 100000045;

    /// <summary>
    /// Functions in no reward pool that the live accounts have (recordings 2026-12-02/03, Lv50): 祈願の樹 and
    /// 100000043 ゲームセンター, 100000044 フォトウォール, 100000046 デイリークエスト, 100000047 広場コーデ保存,
    /// 100000048 連合演算. When the live server gave them was not recorded; here at the end of the tutorial
    /// (仕様 2026-12-17), older saves past it at login. ≤ 0.5.2.1 gave only 祈願の樹: without 100000046 the
    /// client skips the moon data (SceneCollectionsSystem.GetSceneMoonData checks IsUnlockFunction(DailyTask)), so no
    /// 祈願奇跡 showed (不具合 2026-12-17).
    /// </summary>
    public static readonly uint[] AfterTutorial = { BlessingTree, 100000043, 100000044, 100000046, 100000047, 100000048 };
    /// <summary>The earliest QuestUnlock of Story.ExtraChapter (spin-offs 1001 and 1001/4 need 101097; 2001/3001 need 101132).</summary>
    public const uint ExtraChapterGate = 101097;

    /// <summary>Quest -> functions that its reward pools (Reward, FirstReward) always give.</summary>
    static readonly Lazy<Dictionary<uint, List<uint>>> FromRewards = new(() =>
    {
        var fn = GameData.UnlockFunctionIds.ToHashSet();
        var map = new Dictionary<uint, List<uint>>();
        foreach (var q in GameData.Quests.Values)
            foreach (var pool in new[] { q.Reward, q.FirstReward })
            {
                if (pool == 0 || !GameData.RewardPools.TryGetValue(pool, out var rp)) continue;
                foreach (var g in rp.RewardPoolGroup)
                    if (GameData.RewardItemPools.TryGetValue(g.RewardPoolGroupID, out var ip))
                        foreach (var it in ip.RewardItemPoolGroup)
                            if (fn.Contains(it.ItemID))
                            {
                                if (!map.TryGetValue((uint)q.ID, out var l)) map[(uint)q.ID] = l = new();
                                if (!l.Contains((uint)it.ItemID)) l.Add((uint)it.ItemID);
                            }
            }
        return map;
    });

    static bool Done(QuestSave q) => q.Status == (int)QuestStatus.Finish;

    /// <summary>Functions a finished quest opens without a reward pool (called when the quest finishes).</summary>
    public static void OnQuestFinished(PlayerSave s, QuestSave q, List<Pb.ItemDetail> changes)
    {
        if (q.Id == ExtraChapterGate && Done(q)) Account.Grant(s, ExtraChapter, 1, changes);
        OfferSpinOffs(s);
    }

    // ------------------------------------------------------------ 外伝クエスト (Story.ExtraChapter)
    static readonly Lazy<List<global::Protocol.ExtraQuest>> SpinOffs = new(() =>
        GameData.LoadTable<global::Protocol.AllStoryDatas>("Story").ExtraChapter.Datas.SelectMany(c => c.ExtraQuest).Where(x => x.QuestID > 0).ToList());

    /// <summary>
    /// The first quest of each spin-off (ExtraQuest.QuestID) once its gate is met: QuestUnlock finished (or none),
    /// LvUnlock reached and TimeUnlock (UTC+8, Text_Quest_ExtraChapter_Tips) passed. The live server lists these heads
    /// as InProgress by itself (recordings 2026-12-03/04: 220011, 230011 InProgress although never accepted); the client
    /// (ExtraChapter.IsUnlocked → IQuestSystem.TryGetQuestChaimCurrent) shows a spin-off only with its quest chain in
    /// the quest list. Without them 印象的な火鍋 (200001) could not start, so the 火鍋 field (Scene 1002,
    /// ESceneUnlockType FinishQuest 200001) stayed shut and 第五章 (StoryChapter 10005: field 1002 at 3 %) with it
    /// (不具合 2026-12-13).
    /// </summary>
    public static List<uint> OfferSpinOffs(PlayerSave s)
    {
        var added = new List<uint>();
        if (!s.UnlockFunctions.Contains(ExtraChapter)) return added;
        // a past period picked for a banner does not take back what is out on the real date (不具合 2026-12-20; the client's own
        // check: FireworksPatch.ApplyStory)
        var now = Commerce.Now(s);
        var nowUtc8 = (now > DateTime.Now ? now : DateTime.Now).ToUniversalTime().AddHours(8);
        foreach (var x in SpinOffs.Value)
        {
            var id = (uint)x.QuestID;
            if (s.Quests.Any(q => q.Id == id)) continue;
            if (x.QuestUnlock != 0 && !s.Quests.Any(q => q.Id == (uint)x.QuestUnlock && Done(q))) continue;
            if (s.Level < (uint)Math.Max(0, x.LvUnlock)) continue;
            if (!string.IsNullOrEmpty(x.TimeUnlock) && DateTime.TryParse(x.TimeUnlock, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t) && nowUtc8 < t) continue;
            if (Account.AddQuest(s, id) != null) added.Add(id);
        }
        if (added.Count > 0) Log.Info($"外伝クエストを開始できるようにしました: {string.Join(", ", added)}");
        return added;
    }

    /// <summary>Login: open what the finished quests should have opened. Returns the newly opened ids.</summary>
    public static List<uint> CatchUp(PlayerSave s)
    {
        var want = new List<uint>();
        if (s.TutorialDone) want.AddRange(AfterTutorial);
        foreach (var q in s.Quests)
        {
            if (!Done(q)) continue;
            if (FromRewards.Value.TryGetValue(q.Id, out var l)) want.AddRange(l);
            if (q.Id == ExtraChapterGate) want.Add(ExtraChapter);
        }
        var opened = new List<uint>();
        var sink = new List<Pb.ItemDetail>();
        foreach (var id in want.Distinct())
        {
            if (s.UnlockFunctions.Contains(id)) continue;
            Account.Grant(s, id, 1, sink);
            opened.Add(id);
        }
        if (opened.Count > 0) Log.Info($"終わったクエストの機能を解放: {string.Join(", ", opened)}");
        OfferSpinOffs(s);
        return opened;
    }
}
