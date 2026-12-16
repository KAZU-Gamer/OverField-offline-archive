using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Character growth, weapon upgrade, story rewards and the list screens the client initialises from the server
/// (client_server_gap_audit_2107, 2026-12-02). All costs and curves come from the master tables:
///  * level: exp items 190/191/192 (Item.RelateID = exp 1000/5000/20000), curve Character.Level[GrowthLevelID]
///  * ascension: Character.LevelRule[RuleID] row whose TopLevel = current max level -> TopMaxLevel, RuleNeedItem
///  * star: Character.CharacterStar[character] StarInfo(star+1) ItemID × ItemNum
///  * skills: Spell.SpellLevelUpInfo 10000+level (normal) / 30000+level (EX) — row choice estimated from the items
///  * weapon: Weapon.WeaponProperty group for the weapon level -> StrengthenID -> WeaponStrengthen level+1
///  * story: ClaimQuestRewardReq{questId = Story.ID}: Story.Reward once, after Story.QuestID is done
/// </summary>
public static class Growth
{
    static readonly Lazy<M.AllCharacterDatas> CharTables = new(() => GameData.LoadTable<M.AllCharacterDatas>("Character"));
    static readonly Lazy<M.AllWeaponDatas> WeaponTables = new(() => GameData.LoadTable<M.AllWeaponDatas>("Weapon"));
    static readonly Lazy<M.AllSpellDatas> SpellTables = new(() => GameData.LoadTable<M.AllSpellDatas>("Spell"));
    static readonly Lazy<M.AllStoryDatas> StoryTables = new(() => GameData.LoadTable<M.AllStoryDatas>("Story"));
    static readonly Lazy<M.AllPosterDatas> PosterTables = new(() => GameData.LoadTable<M.AllPosterDatas>("Poster"));
    static readonly Lazy<Dictionary<int, M.ItemConfigure>> ItemRows = new(() =>
        GameData.LoadTable<M.AllItemDatas>("Item").Item.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First()));

    /// <summary>Exp drinks in the order of CharacterLevelUpReq.nums.</summary>
    static readonly uint[] ExpItems = { 190, 191, 192 };

    static List<IMessage> WithPack(IMessage rsp, List<ItemDetail> changes)
    {
        var o = new List<IMessage> { rsp };
        if (changes.Count > 0) { var p = new PackNotice { Status = StatusCode.Ok }; p.Items.AddRange(changes); o.Add(p); }
        return o;
    }

    /// <summary>Take all costs or nothing.</summary>
    static bool Pay(PlayerSave s, IEnumerable<(uint Id, long Num)> costs, List<ItemDetail> changes)
    {
        var need = costs.Where(c => c.Id != 0 && c.Num > 0).GroupBy(c => c.Id).Select(g => (Id: g.Key, Num: g.Sum(x => x.Num))).ToList();
        if (need.Any(c => Account.Payable(s, c.Id) < c.Num)) return false;
        foreach (var c in need) Account.Consume(s, c.Id, c.Num, changes);
        return true;
    }

    // ------------------------------------------------------------ character level
    public static List<IMessage> LevelUp(PlayerSave s, CharacterLevelUpReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null) return new() { new CharacterLevelUpRsp { Status = StatusCode.CharNotExist, CharId = req.CharId } };
        var costs = new List<(uint, long)>();
        long exp = 0;
        for (int i = 0; i < ExpItems.Length && i < req.Nums.Count; i++)
        {
            if (req.Nums[i] <= 0) continue;
            costs.Add((ExpItems[i], req.Nums[i]));
            exp += req.Nums[i] * (ItemRows.Value.TryGetValue((int)ExpItems[i], out var it) ? it.RelateID : 0);
        }
        // nothing to raise at the level cap (ascension needed): refuse before paying. ≤ 0.5.2 took the drinks at Lv20/20
        // and nothing changed (不具合 2026-12-14). Below the cap exp held back by the player level is kept.
        if (exp <= 0 || c.Level >= c.MaxLevel) return new() { new CharacterLevelUpRsp { Status = StatusCode.Fail, CharId = req.CharId, Level = c.Level, Exp = c.Exp } };
        var changes = new List<ItemDetail>();
        if (!Pay(s, costs, changes)) return new() { new CharacterLevelUpRsp { Status = StatusCode.ItemNotEnough, CharId = req.CharId } };
        AddExp(s, c, exp);
        Log.Info($"{GameData.ItemName((int)c.Id)} Lv{c.Level}（経験値 {c.Exp}）");
        return WithPack(new CharacterLevelUpRsp { Status = StatusCode.Ok, CharId = c.Id, Level = c.Level, Exp = c.Exp }, changes);
    }

    /// <summary>Character exp along its curve (Character.Level[GrowthLevelID]), up to the level cap and the player level each level needs.</summary>
    static void AddExp(PlayerSave s, CharSave c, long exp)
    {
        var growth = GameData.Characters.TryGetValue((int)c.Id, out var cfg) ? cfg.GrowthLevelID : 1;
        var curve = CharTables.Value.Level.Datas.FirstOrDefault(x => x.ID == growth) ?? CharTables.Value.Level.Datas.First();
        long cur = c.Exp + exp;
        while (c.Level < c.MaxLevel)
        {
            var row = curve.LevelInfo.FirstOrDefault(x => x.Level == c.Level);
            if (row == null || row.NeedExp <= 0 || cur < row.NeedExp || row.NeedPlayerLevel > s.Level) break;
            cur -= row.NeedExp; c.Level++;
        }
        if (c.Level >= c.MaxLevel) cur = 0; // the bar is full at the cap (ascension needed)
        c.Exp = (uint)Math.Min(uint.MaxValue, cur);
    }

    static readonly Lazy<Dictionary<uint, int>> SceneMinLevels = new(() =>
        GameData.LoadTable<M.AllSceneDatas>("Scene").Scene.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First().SceneMonsterMinLevel));

    /// <summary>
    /// Exp of an encounter won, for every member of the field team: the live server answers the encounter's Finish with
    /// TeamCharExpUpdateNotice {charLevels: the 3 members} (recordings 2026-12-02 / 12-03, all at Lv100, so the amount is
    /// not seen). Estimate: 500 + 100 × the field's SceneMonsterMinLevel (桜庭・昼 600, 夜桜 2000, ベハイム・DLC 2500), about an
    /// エナジードリンクS (1000) or two. ≤ 0.5.2 gave none (不具合 2026-12-14).
    /// </summary>
    public static TeamCharExpUpdateNotice? EncounterExp(PlayerSave s)
    {
        var team = s.Team.Where(x => x != 0).Distinct().Select(id => s.Characters.FirstOrDefault(c => c.Id == id)).Where(c => c != null).ToList();
        if (team.Count == 0) return null;
        long exp = 500 + 100L * Math.Max(0, SceneMinLevels.Value.GetValueOrDefault(s.SceneId));
        var n = new TeamCharExpUpdateNotice { Status = StatusCode.Ok };
        foreach (var c in team)
        {
            AddExp(s, c!, exp);
            n.CharLevels.Add(new CharacterLevelInfo { CharacterId = c!.Id, Level = c.Level, Exp = c.Exp });
        }
        Log.Info($"エンカウント勝利：キャラ経験値 +{exp}（{string.Join("、", team.Select(c => $"{GameData.ItemName((int)c!.Id)} Lv{c.Level}"))}）");
        return n;
    }

    public static List<IMessage> LevelBreak(PlayerSave s, CharacterLevelBreakReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null) return new() { new CharacterLevelBreakRsp { Status = StatusCode.CharNotExist, CharId = req.CharId } };
        var ruleId = GameData.Characters.TryGetValue((int)c.Id, out var cfg) ? cfg.RuleID : (int)c.Id;
        var rule = CharTables.Value.LevelRule.Datas.FirstOrDefault(x => x.ID == ruleId)?.LevelRuleInfo.FirstOrDefault(x => x.TopLevel == c.MaxLevel);
        CharacterLevelBreakRsp Rsp(StatusCode st) => new() { Status = st, CharId = c.Id, Level = c.Level, Exp = c.Exp, MaxLevel = c.MaxLevel };
        if (rule == null) return new() { Rsp(StatusCode.CharacterSkillLvIsMax) };
        if (c.Level < rule.TopLevel) return new() { Rsp(StatusCode.Fail) }; // reach the cap first
        var changes = new List<ItemDetail>();
        if (!Pay(s, rule.RuleNeedItem.Select(n => ((uint)n.NeedItemID, (long)n.NeedItemCount)), changes)) return new() { Rsp(StatusCode.ItemNotEnough) };
        c.MaxLevel = (uint)rule.TopMaxLevel;
        Log.Info($"{GameData.ItemName((int)c.Id)} 突破：上限 Lv{c.MaxLevel}");
        return WithPack(Rsp(StatusCode.Ok), changes);
    }

    public static List<IMessage> StarUp(PlayerSave s, CharacterStarUpReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null) return new() { new CharacterStarUpRsp { Status = StatusCode.CharNotExist, CharId = req.CharId } };
        var info = CharTables.Value.CharacterStar.Datas.FirstOrDefault(x => x.ID == c.Id)?.StarInfo.FirstOrDefault(x => x.Star == c.Star + 1);
        if (info == null || info.ItemID == 0) return new() { new CharacterStarUpRsp { Status = StatusCode.Fail, CharId = c.Id, Star = c.Star } };
        var changes = new List<ItemDetail>();
        if (!Pay(s, new[] { ((uint)info.ItemID, (long)Math.Max(1, info.ItemNum)) }, changes))
            return new() { new CharacterStarUpRsp { Status = StatusCode.ItemNotEnough, CharId = c.Id, Star = c.Star } };
        c.Star++;
        Log.Info($"{GameData.ItemName((int)c.Id)} 凸 {c.Star}");
        return WithPack(new CharacterStarUpRsp { Status = StatusCode.Ok, CharId = c.Id, Star = c.Star }, changes);
    }

    public static List<IMessage> SkillUp(PlayerSave s, CharacterSkillLevelUpReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null) return new() { new CharacterSkillLevelUpRsp { Status = StatusCode.CharNotExist, CharId = req.CharId } };
        var lv = c.SkillLevels.GetValueOrDefault(req.SkillId, 1u);
        var spell = SpellTables.Value.SpellInfo.Datas.FirstOrDefault(x => x.ID == req.SkillId);
        var max = spell?.SpellConfigureItems.Count ?? 10;
        CharacterSkillLevelUpRsp Rsp(StatusCode st) => new() { Status = st, CharId = c.Id, Skill = new CharacterSkill { SkillId = req.SkillId, SkillLevel = c.SkillLevels.GetValueOrDefault(req.SkillId, 1u) } };
        if (lv >= max) return new() { Rsp(StatusCode.CharacterSkillLvIsMax) };
        bool ex = GameData.Characters.TryGetValue((int)c.Id, out var cfg) && cfg.ExSpellIDs.Contains((int)req.SkillId);
        var row = SpellTables.Value.SpellLevelUpInfo.Datas.FirstOrDefault(x => x.ID == (ex ? 30000 : 10000) + (int)lv)?.SpellLevelUpInfoItem.FirstOrDefault();
        var costs = row == null ? new List<(uint, long)>() : row.ItemID.Zip(row.Num, (i, n) => ((uint)i, (long)n)).ToList();
        var changes = new List<ItemDetail>();
        if (spell == null) return new() { Rsp(StatusCode.CfgNotFound) };
        if (!Pay(s, costs, changes)) return new() { Rsp(StatusCode.ItemNotEnough) };
        // the skill joins the list only once the raise is paid: ≤ 0.5.2 added it before, also on a refused raise (不具合 2026-12-14)
        if (!c.Spells.Contains(req.SkillId)) c.Spells.Add(req.SkillId);
        c.SkillLevels[req.SkillId] = lv + 1;
        var rsp = Rsp(StatusCode.Ok);
        Log.Info($"{GameData.ItemName((int)c.Id)} スキル {req.SkillId} Lv{lv + 1}");
        return WithPack(rsp, changes);
    }

    // ------------------------------------------------------------ weapon upgrade
    public static List<IMessage> WeaponStrength(PlayerSave s, WeaponStrengthReq req)
    {
        var w = s.Weapons.FirstOrDefault(x => x.Instance == req.WeaponInstanceId);
        if (w == null) return new() { new WeaponStrengthRsp { Status = StatusCode.BadReq, WeaponInstanceId = req.WeaponInstanceId } };
        WeaponStrengthRsp Rsp(StatusCode st) => new() { Status = st, WeaponInstanceId = w.Instance, StrengthLevel = w.StrengthLevel };
        var cfg = WeaponTables.Value.Weapon.Datas.FirstOrDefault(x => x.ID == w.WeaponId || x.ItemID == w.WeaponId);
        var prop = cfg == null ? null : WeaponTables.Value.WeaponProperty.Datas.FirstOrDefault(x => x.ID == cfg.WeaponPropertyID);
        var group = prop?.WeaponPropertyGroupInfo.FirstOrDefault(g => g.MinLevel <= w.Level && w.Level <= g.MaxLevel) ?? prop?.WeaponPropertyGroupInfo.FirstOrDefault();
        var steps = group == null ? null : WeaponTables.Value.WeaponStrengthen.Datas.FirstOrDefault(x => x.ID == group.StrengthenID);
        if (steps == null) return new() { Rsp(StatusCode.CfgNotFound) };
        var next = steps.WeaponStrengthenGroupInfo.FirstOrDefault(x => x.Level == w.StrengthLevel + 1);
        if (next == null) return new() { Rsp(StatusCode.WeaponMaxStrengthLevel) };
        var changes = new List<ItemDetail>();
        if (!Pay(s, next.WeaponStrengthNeedItem.Select(n => ((uint)n.NeedItemID, (long)n.NeedItemCount)), changes)) return new() { Rsp(StatusCode.ItemNotEnough) };
        w.StrengthLevel++;
        changes.Add(Account.WeaponDetail(w));
        Log.Info($"武器 {GameData.ItemName((int)w.WeaponId)}（#{w.Instance}）強化 +{w.StrengthLevel}");
        return WithPack(Rsp(StatusCode.Ok), changes);
    }

    // ------------------------------------------------------------ story rewards
    public static M.StoryConfigure? Story(uint id) => StoryTables.Value.Story.Datas.FirstOrDefault(x => x.ID == id);

    /// <summary>Chapter of a story (StoryChapter.StoryList); 0 for stories outside a chapter.</summary>
    static uint ChapterOf(uint storyId) => (uint)(StoryTables.Value.StoryChapter.Datas.FirstOrDefault(c => c.StoryList.Contains((int)storyId))?.ID ?? 0);

    /// <summary>
    /// The story screen sends ClaimQuestRewardReq with the Story.ID (1000001), not a Quest.ID
    /// (StorySystem.SendReceiveRewardMessage). The reward is Story.Reward, once, after Story.QuestID is done.
    /// </summary>
    public static List<IMessage> ClaimStory(PlayerSave s, M.StoryConfigure st)
    {
        var id = (uint)st.ID;
        if (s.RewardedStories.Contains(id)) return new() { new ClaimQuestRewardRsp { Status = StatusCode.RepeatGetReward } };
        var q = s.Quests.FirstOrDefault(x => x.Id == (uint)st.QuestID);
        bool done = q != null && (q.Status == (int)QuestStatus.Finish || q.Status == (int)QuestStatus.Completed);
        if (!done) return new() { new ClaimQuestRewardRsp { Status = StatusCode.BadReq } };
        if (st.PreStoryUnlock != 0 && !s.RewardedStories.Contains((uint)st.PreStoryUnlock)) return new() { new ClaimQuestRewardRsp { Status = StatusCode.BadReq } };
        s.RewardedStories.Add(id);
        var g = new Field.Grants();
        foreach (var (i, n) in Field.Roll(s, st.Reward)) Field.Give(s, i, n, g);
        var rsp = new ClaimQuestRewardRsp { Status = StatusCode.Ok, Quest = Account.QuestPb(q!), RandomQuestBonus = new RandomQuestBonus() };
        rsp.Items.AddRange(g.Shown);
        Log.Info($"ストーリー {id} の報酬を受取：{string.Join("、", g.Shown.Select(d => $"{GameData.ItemName((int)d.MainItem.ItemId)}×{d.MainItem.BaseItem?.Num ?? 1}"))}");
        return Field.WithPack(rsp, g, s);
    }

    public static IEnumerable<Chapter> Chapters(PlayerSave s) =>
        s.RewardedStories.GroupBy(ChapterOf).OrderBy(g => g.Key).Select(g =>
        {
            var c = new Chapter { ChapterId = g.Key };
            c.RewardedStoryIds.AddRange(g.OrderBy(x => x));
            return c;
        });

    // ------------------------------------------------------------ list screens
    /// <summary>Poster book: owned posters' illustrations (Poster.IllustrationID) as registered.</summary>
    public static List<IMessage> PosterIllustrations(PlayerSave s)
    {
        var rsp = new PosterIllustrationListRsp { Status = StatusCode.Ok };
        var ill = PosterTables.Value.Poster.Datas.Where(x => x.IllustrationID != 0).GroupBy(x => (uint)x.ItemID).ToDictionary(g => g.Key, g => (uint)g.First().IllustrationID);
        foreach (var id in s.Posters.Select(p => p.PosterId).Distinct().Where(ill.ContainsKey).Select(p => ill[p]).Distinct().OrderBy(x => x))
            rsp.PosterIllustrations.Add(new PosterIllustration { PosterIllustrationId = id, Status = RewardStatus.Reward });
        return new() { rsp };
    }

    /// <summary>Posters were stored as plain items before 2.8; the client expects PosterInstance.</summary>
    public static void MigratePosters(PlayerSave s)
    {
        foreach (var (id, n) in s.Items.Where(x => x.Value > 0 && GameData.Tag((int)x.Key) == (int)EBagItemTag.Poster).ToList())
        {
            for (long i = 0; i < n; i++) s.Posters.Add(new PosterSave { Instance = s.NextInstanceId++, PosterId = id, Star = 1 });
            s.Items.Remove(id);
        }
    }
}

public sealed class PosterSave
{
    public uint Instance { get; set; }
    public uint PosterId { get; set; }
    public uint Wearer { get; set; }
    public uint Star { get; set; } = 1;
}
