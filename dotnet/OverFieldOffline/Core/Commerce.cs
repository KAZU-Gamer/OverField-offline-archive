using Google.Protobuf;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>Gacha, shop and pseudo purchase (no real payment) for generated accounts.</summary>
public static class Commerce
{
    // ------------------------------------------------------------ server clock (banner period switch)
    /// <summary>
    /// Two clocks (2.21):
    ///   * Offset: what this server's own logic runs on (gacha list, pass, wish tree, events). A period the user picked
    ///     (ClockOffsetMs ≠ 0) wins over the date of an open channel's event decoration (ChannelClockOffsetMs): before 2.20
    ///     the channel date won, so in channel 10 (2025-08-15) the picked 2025-12-18 banner never showed (investigation
    ///     2026-12-05).
    ///   * ClientOffset: the clock sent to the game (PlayerTimeOffset), which picks the ロータ stage, season and decor.
    ///     In an open channel with an event date that date wins, so changing channels changes the look even while a
    ///     period is picked (2.20 sent the picked date and every channel looked the same, 不具合 2026-12-05).
    /// </summary>
    public static long Offset(PlayerSave s) => s.ClockOffsetMs != 0 ? s.ClockOffsetMs : s.ChannelClockOffsetMs ?? 0;
    public static long ClientOffset(PlayerSave s) => s.ChannelClockOffsetMs ?? s.ClockOffsetMs;
    /// <summary>The date the game itself sees (stage, season, decor).</summary>
    public static DateTime ClientNow(PlayerSave s) => DateTime.Now.AddMilliseconds(ClientOffset(s));
    public static long NowMs(PlayerSave s) => RealNowMs + Offset(s);
    public static long RealNowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    /// <summary>Virtual clock offset as the client receives it (PlayerTimeOffset, seconds).</summary>
    public static long OffsetSeconds(PlayerSave s) => ClientOffset(s) / 1000;
    /// <summary>Server "now" as the client sees it (local wall-clock, JST on this PC).</summary>
    public static DateTime Now(PlayerSave s) => DateTime.Now.AddMilliseconds(Offset(s));

    /// <summary>
    /// What is open at the in-game date (GUI, 2.32). The game decides from ONE clock which banners, pass, wish trees and
    /// event NPCs it shows (GachaData::CheckState compares its clock with the table), so picking any period moves them
    /// all (不具合 2026-12-09: 「ガチャを選ぶと引きずられて色々変わる」). The GUI shows the whole picture.
    /// </summary>
    public static List<string> PeriodSummary(PlayerSave s)
    {
        var now = Now(s);
        static string Join(IEnumerable<string> xs) { var l = xs.ToList(); return l.Count == 0 ? "なし" : string.Join("、", l); }
        var gachas = GameData.LimitedGachas.Where(g => g.ID < 900000 && IsOpen(new(GameData.ParseTime(g.OpeningTime), GameData.ParseTime(g.ClosingTime)), now))
            .Select(g => $"[{g.ID}]" + (g.CharacterID1 != 0 ? " " + GameData.ItemName(g.CharacterID1) : ""));
        var pass = BattlePass.Seasons.Value.Where(x => x.Open <= now && now <= x.Close).Select(x => x.Label);
        var trees = Bless.Trees.Value.Where(x => x.Open <= now && now <= x.Close).Select(x => $"[{x.Id}]");
        var events = EventField.Events.Value.Where(x => x.Open <= now && now <= x.Close).Select(x => $"[{x.Npc}] ダンジョン {x.Dungeon}");
        return new()
        {
            $"ゲーム内の日時: {now:yyyy-MM-dd HH:mm}{(s.ClockOffsetMs == 0 ? "（現在）" : "")}　※ 期間はゲーム全体で 1 つ。最後に選んだ期間が、ガチャ・通行証・祈願の木・イベントのすべてに効きます",
            $"この日時で開催中 → 限定ガチャ: {Join(gachas)}　通行証: {Join(pass)}　祈願の木: {Join(trees)}　イベント: {Join(events)}",
        };
    }

    /// <summary>Shift the server clock so the given banner is open (0 = real time).</summary>
    public static void SetBannerPeriod(PlayerSave s, int gachaId)
    {
        if (gachaId == 0 || !GameData.Gachas.TryGetValue(gachaId, out var g) || GameData.ParseTime(g.OpeningTime) is not DateTime open)
        {
            s.ClockOffsetMs = 0;
            return;
        }
        var target = open.AddHours(12);
        s.ClockOffsetMs = (long)(target - DateTime.Now).TotalMilliseconds;
    }

    static bool IsOpen(GachaInfoConfigureView g, DateTime now) =>
        (g.Open == null || now >= g.Open) && (g.Close == null || now <= g.Close);

    readonly record struct GachaInfoConfigureView(DateTime? Open, DateTime? Close);

    // ------------------------------------------------------------ gacha
    public static GachaListRsp GachaList(PlayerSave s)
    {
        var rsp = new GachaListRsp { Status = StatusCode.Ok };
        var now = Now(s);
        foreach (var g in GameData.Gachas.Values.OrderBy(x => x.Index))
        {
            if (!IsOpen(new(GameData.ParseTime(g.OpeningTime), GameData.ParseTime(g.ClosingTime)), now)) continue;
            rsp.Gachas.Add(Info(s, g));
        }
        return rsp;
    }

    static int SsrPity(global::Protocol.GachaInfoConfigure g) => g.MaxTimes > 0 ? g.MaxTimes : (g.NewUIGachaType == 1 ? 50 : 70);

    /// <summary>
    /// The ★4 pity is shared by the banners of one kind (NewUIGachaType): recording 2026-12-03, the limited banners
    /// 3017 / 103007 / 903017 all showed guarantee 63 while only 903017 had pulls. Older saves kept it per banner.
    /// </summary>
    static uint PityKey(global::Protocol.GachaInfoConfigure g) => g.NewUIGachaType > 0 ? 0x80000000u | (uint)g.NewUIGachaType : (uint)g.ID;

    static uint Pity(PlayerSave s, global::Protocol.GachaInfoConfigure g)
    {
        if (s.GachaPity.TryGetValue(PityKey(g), out var v)) return v;
        return GameData.Gachas.Values.Where(x => x.ID == g.ID || (g.NewUIGachaType > 0 && x.NewUIGachaType == g.NewUIGachaType))
            .Select(x => s.GachaPity.GetValueOrDefault((uint)x.ID)).DefaultIfEmpty(0u).Max();
    }

    /// <summary>
    /// Outfit banners (EUIGachaType_Fashion) let the player pick one item (OptionalUpPoolItemReq). Recording
    /// 2026-12-03, banner 4000: optionalValue starts at 5 and grows by 5 with every 10-pull; the pull that gave the
    /// picked item reset it to 5 and cleared the pick. Read here as "the chance in % that the pull's ★4 is the pick".
    /// </summary>
    const int FashionType = 5, OptionalBase = 5, OptionalStep = 5;
    static bool HasOptional(global::Protocol.GachaInfoConfigure g) => g.NewUIGachaType == FashionType;

    static GachaInfo Info(PlayerSave s, global::Protocol.GachaInfoConfigure g)
    {
        var id = (uint)g.ID;
        var i = new GachaInfo
        {
            GachaId = id,
            GachaTimes = s.GachaTimes.GetValueOrDefault(id),
            IsFree = g.IsFree,
            HasFullPick = s.GachaFullPick.Contains(id),
            OptionalUpItem = s.GachaOptionalItem.GetValueOrDefault(id),
            OptionalValue = s.GachaOptionalValue.TryGetValue(id, out var ov) ? ov : HasOptional(g) ? OptionalBase : 0u,
        };
        // banners without a ★4 pity (outfits) show none (recording: banner 4000 had no guarantee)
        if (!HasOptional(g)) i.Guarantee = (uint)Math.Max(0, SsrPity(g) - (int)Pity(s, g));
        return i;
    }

    /// <summary>Pick the item of an outfit banner (OptionalUpPoolItemReq: gacha_id, poo_id, item_id).</summary>
    public static List<IMessage> OptionalUpPoolItem(PlayerSave s, OptionalUpPoolItemReq req)
    {
        if (!GameData.Gachas.TryGetValue((int)req.GachaId, out var g))
            return new() { new OptionalUpPoolItemRsp { Status = StatusCode.Fail } };
        if (req.ItemId != 0 && !WishOpen(s, req.ItemId))
            return new() { new OptionalUpPoolItemRsp { Status = StatusCode.Fail, Info = Info(s, g) } };
        s.GachaOptionalItem[req.GachaId] = req.ItemId;
        if (!s.GachaOptionalValue.ContainsKey(req.GachaId)) s.GachaOptionalValue[req.GachaId] = OptionalBase;
        return new() { new OptionalUpPoolItemRsp { Status = StatusCode.Ok, Info = Info(s, g) } };
    }

    /// <summary>Copy the recorded banner counters (GachaListRsp / GachaRsp / OptionalUpPoolItemRsp info).</summary>
    public static void SeedGacha(PlayerSave s, GachaInfo i)
    {
        if (!GameData.Gachas.TryGetValue((int)i.GachaId, out var g)) return;
        if (i.GachaTimes != 0) s.GachaTimes[i.GachaId] = i.GachaTimes;
        if (i.HasFullPick) s.GachaFullPick.Add(i.GachaId);
        if (i.OptionalValue != 0) s.GachaOptionalValue[i.GachaId] = i.OptionalValue;
        if (i.OptionalUpItem != 0) s.GachaOptionalItem[i.GachaId] = i.OptionalUpItem; else s.GachaOptionalItem.Remove(i.GachaId);
        if (i.Guarantee != 0) s.GachaPity[PityKey(g)] = (uint)Math.Max(0, SsrPity(g) - (int)i.Guarantee);
    }

    /// <summary>The kind of a banner (records are shown per kind: 3017 and 103007 both list the pulls on 903017).</summary>
    static int KindOf(uint gachaId) => GameData.Gachas.TryGetValue((int)gachaId, out var g) && g.NewUIGachaType > 0 ? g.NewUIGachaType : -(int)gachaId;

    sealed class Pools
    {
        public List<int> SsrChar = new(), SrChar = new(), SsrOther = new(), SrOther = new(), Up = new(), Low = new();
    }

    static Pools Classify(global::Protocol.GachaInfoConfigure g)
    {
        var p = new Pools();
        var poolId = GameData.GachaPools.ContainsKey(g.Method1ID) ? g.Method1ID : g.ID;
        foreach (var rp in GameData.GachaPools.GetValueOrDefault(poolId) ?? new())
        {
            if (!GameData.GachaRewardPools.TryGetValue(rp, out var pool)) continue;
            var items = pool.Items.Select(i => i.ItemID).ToList();
            if (items.Count == 0) continue;
            bool chars = items.All(i => GameData.Tag(i) == (int)EBagItemTag.Card);
            int q = items.Max(GameData.Quality);
            if (chars && pool.Items.Count <= 2 && (g.CharacterID1 != 0 && items.Contains(g.CharacterID1))) p.Up.AddRange(items);
            else if (chars && q >= 4 && IsLimited(g) && rp == g.BigGuaranteePoolID) p.Up.AddRange(items);
            else if (chars && q >= 4) p.SsrChar.AddRange(items);
            else if (chars) p.SrChar.AddRange(items);
            else if (q >= 4) p.SsrOther.AddRange(items);
            else if (q == 3) p.SrOther.AddRange(items);
            else p.Low.AddRange(items);
        }
        return p;
    }

    static int Pick(List<int> l) => l[Random.Shared.Next(l.Count)];

    /// <summary>Rates per 10000 (based on the published OverField rates: ★4 1%, ★3 6%, 50/50 pick-up).</summary>
    /// <summary>
    /// First single pull on the beginner banner 2000 gives 詩歌愛瑠 (102001): the story right after the tutorial
    /// recruitment expects her (reference server of-ps: same rule). Counts as the banner's ★4.
    /// </summary>
    const int FirstPullBanner = 2000, FirstPullCharacter = 102001;

    /// <summary>
    /// Character banners, by the in-game recruitment rules (String_Japanese「〓募集ルール〓」「〓出現確率〓」, 2.31):
    ///   * rates: SSR character 1.00 %, SR character 6.00 %, SSR fragment 0.80 %, SR fragment 92.20 %;
    ///   * 「10連募集ごとにSRサルベージャーを1名以上確定」: the 10th pull without an SR-or-better character gives an SR
    ///     character (single pulls count too);
    ///   * standard banners: an SSR character at the latest at the 50th (新人応援) / 70th (通常) pull, reset by any SSR;
    ///   * limited banners (NewUIGachaType 3): an SSR is the limited character with 50 %; the 70th pull gives the limited
    ///     character (Gacha.BigGuaranteePoolID); only the limited character resets the count, which all limited banners
    ///     share and which is apart from the standard one.
    /// ≤ 2.30 took the SR tier for 7 % with 70 % of it SSR fragments, so 10-pulls often had no character (不具合
    /// 2026-12-08), and the limited pity gave the standard SSR with 50 % (不具合: no limited character at the pity).
    /// </summary>
    const int RateSsrChar = 100, RateSrChar = 600, RateSsrFrag = 80; // per 10000; the rest (9220) SR fragments
    const int LimitedGachaType = 3;
    static bool IsLimited(global::Protocol.GachaInfoConfigure g) => g.NewUIGachaType == LimitedGachaType;

    /// <summary>Pulls since the last SR-or-better character (per banner kind, like the ★4 pity).</summary>
    static uint SrKey(global::Protocol.GachaInfoConfigure g) => PityKey(g) ^ 0xC0000000u;

    /// <summary>The limited character of a banner: Gacha.BigGuaranteePoolID, else the pick-up pool.</summary>
    static List<int> LimitedItems(global::Protocol.GachaInfoConfigure g, Pools p) =>
        g.BigGuaranteePoolID != 0 && GameData.GachaRewardPools.TryGetValue(g.BigGuaranteePoolID, out var bp) && bp.Items.Count > 0
            && bp.Items.All(i => GameData.Tag(i.ItemID) == (int)EBagItemTag.Card)
            ? bp.Items.Select(i => i.ItemID).ToList() : p.Up;

    static int RollOne(PlayerSave s, global::Protocol.GachaInfoConfigure g, Pools p, ref bool gotSsr, bool single = false)
    {
        var id = (uint)g.ID;
        if (single && g.ID == FirstPullBanner && s.GachaTimes.GetValueOrDefault(id) == 0 && GameData.Characters.ContainsKey(FirstPullCharacter))
        {
            s.GachaTimes[id] = 1;
            s.GachaPity[PityKey(g)] = 0;
            s.GachaPity[SrKey(g)] = 0;
            gotSsr = true;
            return FirstPullCharacter;
        }
        var pity = Pity(s, g) + 1;
        var srCount = s.GachaPity.GetValueOrDefault(SrKey(g)) + 1;
        int r = Random.Shared.Next(10000);
        bool limited = IsLimited(g);
        var lim = limited ? LimitedItems(g, p) : new List<int>();
        int item;
        bool ssr = pity >= SsrPity(g) || r < RateSsrChar;
        if (ssr && (p.SsrChar.Count > 0 || lim.Count > 0))
        {
            bool getLimited = lim.Count > 0 && (pity >= SsrPity(g) || p.SsrChar.Count == 0 || Random.Shared.Next(2) == 0);
            item = getLimited ? Pick(lim) : Pick(p.SsrChar);
            // limited banners: only the limited character resets the count; standard: any SSR
            s.GachaPity[PityKey(g)] = !limited || getLimited ? 0 : pity;
            s.GachaPity[SrKey(g)] = 0;
            gotSsr = true;
        }
        else
        {
            s.GachaPity[PityKey(g)] = pity;
            bool srChar = r >= RateSsrChar && r < RateSsrChar + RateSrChar;
            if (!srChar && srCount >= 10) srChar = true; // 10-pull guarantee
            if (srChar && p.SrChar.Count > 0) { item = Pick(p.SrChar); s.GachaPity[SrKey(g)] = 0; }
            else
            {
                bool ssrFrag = r >= RateSsrChar + RateSrChar && r < RateSsrChar + RateSrChar + RateSsrFrag;
                item = ssrFrag && p.SsrOther.Count > 0 ? Pick(p.SsrOther) : Pick(p.SrOther.Count > 0 ? p.SrOther : p.Low.Count > 0 ? p.Low : p.SrChar);
                s.GachaPity[SrKey(g)] = srCount;
            }
        }
        s.GachaTimes[id] = s.GachaTimes.GetValueOrDefault(id) + 1;
        return item;
    }

    // ------------------------------------------------------------ 衣装ガチャ（ストアロータ、4000）
    // 2.29: ゲーム内の「募集説明」の基礎確率（ユーザー提供の画面 2026-12-07）: コスチューム 2 %・家具 50 %・
    // ブキ（金）4 %・ブキ（紫）35 %・カラーリング剤 9 %。段の中は均等。
    // 「ウィッシュリストに追加可能なアイテムには期限設定あり。期間終了後も一定確率にて入手可能」: 期間つきの品も
    // 期間に関係なく出る（公式の記録 2026-12-03 でも期間外の 4200072 が出ている）。期間はウィッシュリストの選択だけに使う。
    // 公式の記録（10 連×8 = 80 回）: 染色剤 8・家具 32・★3 武器 26・★4 武器 6・衣装 8。
    public const int OutfitGachaType = 5;
    /// <summary>Base rates (%) of the pools of banner 4000, by reward pool ID.</summary>
    public static readonly Dictionary<int, double> OutfitPoolPercent = new()
    {
        [40000] = 9,   // カラーリング剤
        [40001] = 50,  // 家具
        [40002] = 35,  // ブキ（紫）
        [40003] = 4,   // ブキ（金）
        [40004] = 2,   // コスチューム
    };

    static int RollOutfit(PlayerSave s, global::Protocol.GachaInfoConfigure g, ref bool gotSsr)
    {
        var poolId = GameData.GachaPools.ContainsKey(g.Method1ID) ? g.Method1ID : g.ID;
        var pools = (GameData.GachaPools.GetValueOrDefault(poolId) ?? new())
            .Where(id => GameData.GachaRewardPools.ContainsKey(id))
            .Select(id => (Id: id, Items: GameData.GachaRewardPools[id].Items.Select(i => i.ItemID).ToList()))
            .Where(p => p.Items.Count > 0).ToList();
        s.GachaTimes[(uint)g.ID] = s.GachaTimes.GetValueOrDefault((uint)g.ID) + 1;
        if (pools.Count == 0) return 0;
        // pools not in the table (another outfit banner) share what is left equally
        var known = pools.Where(p => OutfitPoolPercent.ContainsKey(p.Id)).Sum(p => OutfitPoolPercent[p.Id]);
        var unknown = pools.Count(p => !OutfitPoolPercent.ContainsKey(p.Id));
        var weights = pools.Select(p => OutfitPoolPercent.TryGetValue(p.Id, out var w) ? w : Math.Max(0, 100 - known) / Math.Max(1, unknown)).ToList();
        if (weights.Sum() <= 0) weights = pools.Select(_ => 1.0).ToList();
        var r = Random.Shared.NextDouble() * weights.Sum();
        var pick = pools[^1].Items;
        for (int i = 0; i < pools.Count; i++) { if (r < weights[i]) { pick = pools[i].Items; break; } r -= weights[i]; }
        var item = Pick(pick);
        if (Tier(g, item) >= 4) gotSsr = true;
        return item;
    }

    /// <summary>Whether an item of an outfit banner may be put on the wishlist now (dated items: only in their period).</summary>
    static bool WishOpen(PlayerSave s, uint itemId)
    {
        var dated = GameData.GachaRewardPools.Values.SelectMany(p => p.Items).Where(i => i.ItemID == (int)itemId && GameData.ParseTime(i.OpeningTime) != null).ToList();
        return dated.Count == 0 || dated.Any(i => IsOpen(new(GameData.ParseTime(i.OpeningTime), GameData.ParseTime(i.ClosingTime)), Now(s)));
    }

    /// <summary>Periods of the dated items of the outfit banners (期間限定の衣装など): (open, close, items), oldest first.</summary>
    public static List<(DateTime Open, DateTime Close, List<int> Items)> OutfitPeriods() =>
        GameData.Gachas.Values.Where(g => g.NewUIGachaType == OutfitGachaType)
            .SelectMany(g => GameData.GachaPools.GetValueOrDefault(GameData.GachaPools.ContainsKey(g.Method1ID) ? g.Method1ID : g.ID) ?? new())
            .Distinct()
            .SelectMany(id => GameData.GachaRewardPools.TryGetValue(id, out var p) ? p.Items : Enumerable.Empty<global::Protocol.GachaRewardPoolItem>())
            .Where(i => GameData.ParseTime(i.OpeningTime) != null && GameData.ParseTime(i.ClosingTime) != null)
            .GroupBy(i => (GameData.ParseTime(i.OpeningTime)!.Value, GameData.ParseTime(i.ClosingTime)!.Value))
            .OrderBy(x => x.Key.Item1)
            .Select(x => (x.Key.Item1, x.Key.Item2, x.Select(i => i.ItemID).Distinct().ToList())).ToList();

    /// <summary>Shift the server clock into a dated outfit period (day 1, noon).</summary>
    public static void SetClockTo(PlayerSave s, DateTime open) => s.ClockOffsetMs = (long)(open.AddHours(12) - DateTime.Now).TotalMilliseconds;

    public static List<IMessage> Gacha(PlayerSave s, GachaReq req)
    {
        if (!GameData.Gachas.TryGetValue((int)req.GachaId, out var g))
            return new() { new GachaRsp { Status = StatusCode.Fail } };
        if (!IsOpen(new(GameData.ParseTime(g.OpeningTime), GameData.ParseTime(g.ClosingTime)), Now(s)))
        {
            Log.Warn($"ガチャ {g.ID} は現在の期間外です（ツールで期間を切り替えてください）");
            return new() { new GachaRsp { Status = StatusCode.GachaTypeNotExist } };
        }
        int times = req.IsSingle ? 1 : 10;
        // 新人応援募集 (MaxTimes 50):「50回募集を行うと、本募集は終了します」
        if (g.MaxTimes > 0 && g.NewUIGachaType != LimitedGachaType && s.GachaTimes.GetValueOrDefault((uint)g.ID) + times > g.MaxTimes)
            return new() { new GachaRsp { Status = StatusCode.GachaNumMax, Info = Info(s, g) } };
        var changes = new List<ItemDetail>();
        uint costId = (uint)g.ConsumeItem1ID;
        long cost = (long)Math.Max(0, g.ConsumeItem1Num) * times;
        if (!req.IsSingle && g.ConsumeItem2ID != 0 && g.ConsumeItem2Num > 0) { costId = (uint)g.ConsumeItem2ID; cost = g.ConsumeItem2Num; }
        if (costId != 0 && !Account.Consume(s, costId, cost, changes))
            return new() { new GachaRsp { Status = StatusCode.ItemNotEnough, Info = Info(s, g) } };
        var pools = Classify(g);
        var rsp = new GachaRsp { Status = StatusCode.Ok };
        bool ssr = false;
        bool outfitBanner = g.NewUIGachaType == OutfitGachaType;
        var rolled = new List<int>();
        for (int i = 0; i < times; i++) rolled.Add(outfitBanner ? RollOutfit(s, g, ref ssr) : RollOne(s, g, pools, ref ssr, req.IsSingle));
        // 衣装募集「本募集では10連ごとに、必ず1着のコスチュームを入手可能」: a 10-pull without an outfit turns its last
        // non-outfit pull into one (2.31)
        if (outfitBanner && times == 10 && !rolled.Any(x => GameData.Tag(x) == (int)EBagItemTag.Fashion) && OutfitPool(g) is { Count: > 0 } op)
            rolled[^1] = Pick(op);
        foreach (var item in rolled)
        {
            var isNew = !Owned(s, (uint)item);
            var got = new List<ItemDetail>();
            Account.Conversions.Clear();
            Account.Grant(s, (uint)item, 1, got);
            var converted = Account.Conversions.ToList();
            Account.Conversions.Clear();
            // the drawn item (for a duplicate character: the character), then the conversions (duplicate compensation:
            // 昇進証明書・星屑・星砂・衣装チケット) as transformedItem — ≤ 2.30 showed the certificate in place of the
            // character and listed a new character's starting weapon and outfits there (investigation 2026-12-08)
            var main = got.FirstOrDefault(d => d.MainItem.ItemId == (uint)item) ?? got.FirstOrDefault();
            if (main != null)
            {
                var shown = main.Clone();
                shown.TransformedItem.AddRange(converted);
                if (shown.MainItem?.BaseItem != null && shown.MainItem.ItemId == (uint)item) shown.MainItem.BaseItem.Num = 1;
                // the card's rank (frame and animation): the pool's tier, like the recording (outfit banner 4000: dye 1,
                // furniture 2, ★3 weapons 3, ★4 weapons and outfits 4); character banners: the item's quality
                shown.ExtraQuality = Tier(g, item);
                if (isNew && shown.MainItem != null) shown.MainItem.IsNew = true;
                // 「〓追記事項〓 募集時に追加で【衣装チケット】」: SSR character 1500, SR character 500, SSR fragment 500,
                // SR fragment 50 (character banners)
                if (!outfitBanner && RecruitTickets(item) is > 0 and var tickets)
                {
                    Account.Grant(s, CostumeTicket, tickets, got);
                    shown.Extras.Add(Account.BaseDetail(CostumeTicket, tickets).MainItem);
                }
                rsp.Items.Add(shown);
            }
            changes.AddRange(got);
            s.GachaRecords.Add(new GachaRecSave { GachaId = g.ID == 0 ? 0 : (uint)g.ID, ItemId = (uint)item, Time = NowMs(s) / 1000 });
        }
        if (HasOptional(g)) OptionalAfterPull(s, g, rsp, changes);
        if (s.GachaRecords.Count > 2000) s.GachaRecords.RemoveRange(0, s.GachaRecords.Count - 2000);
        rsp.Info = Info(s, g);
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.AddRange(changes);
        Account.Progress(s, EAchieveCondition.Gacha, (uint)g.ID, (uint)times);
        Log.Info($"ガチャ {g.ID} x{times}: {string.Join(", ", rsp.Items.Select(d => GameData.ItemName((int)d.MainItem.ItemId)))}");
        return new() { rsp, pack };
    }

    public const uint CostumeTicket = 107;

    /// <summary>
    /// One-time fix of saves of ≤ 2.30 (v0.4.9 and before) from the recruitment records they kept. Those versions, per pull:
    ///   * gave no 衣装チケット on character banners (SSR character 1500, SR character 500, SSR fragment 500, SR 50);
    ///   * turned a duplicate character into 昇進証明書 ×1 only (now ×3 and 星屑: SSR ×16, SR ×3);
    ///   * gave nothing for a duplicate fragment (now 星屑 ×20 / 星砂 ×15) or a duplicate outfit (now a dye slot and 107 ×10).
    /// The tool's records of those versions are the ones in milliseconds (the live server's and ours since 2.31 are in
    /// seconds). A pull is a duplicate when the item was owned before: the starter character, what the recording owned
    /// (<paramref name="ownedBefore"/>), a live-server record earlier, or an earlier pull. ★5 at the time is not known:
    /// a duplicate character takes the below-★5 amount. Only the last 2,000 records were kept.
    /// </summary>
    public static Dictionary<uint, long> MigrateGachaDuplicates(PlayerSave s, ICollection<uint> ownedBefore, List<ItemDetail>? changes = null)
    {
        var add = new Dictionary<uint, long>();
        if (s.Ext.GachaDupMigrated) return add;
        s.Ext.GachaDupMigrated = true;
        if (!s.GachaRecords.Any(r => r.Time > 100_000_000_000L)) return add;
        var seen = new HashSet<uint>(ownedBefore) { Account.StarterCharacter };
        int dupChars = 0, dupFrags = 0, dupOutfits = 0, pulls = 0;
        void Add(uint id, long n) { if (id != 0 && n > 0) add[id] = add.GetValueOrDefault(id) + n; }
        foreach (var r in s.GachaRecords.OrderBy(r => RecSeconds(r.Time)).ToList())
        {
            if (r.Time <= 100_000_000_000L) { seen.Add(r.ItemId); continue; } // live server (or 2.31+): already right
            pulls++;
            var item = (int)r.ItemId;
            bool outfitBanner = GameData.Gachas.TryGetValue((int)r.GachaId, out var g) && g.NewUIGachaType == OutfitGachaType;
            if (!outfitBanner) Add(CostumeTicket, RecruitTickets(item));
            if (seen.Add(r.ItemId)) continue;
            var q = Math.Clamp(GameData.Quality(item), 0, 4);
            switch ((EBagItemTag)GameData.Tag(item))
            {
                case EBagItemTag.Card:
                    dupChars++;
                    if (GameData.Characters.TryGetValue(item, out var cfg) && cfg.RepeatItemID != 0) Add((uint)cfg.RepeatItemID, 2); // ×1 was given
                    var (dust, dn) = GameData.ConfigItem($"Gacha_Character_Quality{q}_Reward", q >= 3 ? 111u : 112u, q >= 4 ? 16 : q == 3 ? 3 : 1);
                    Add(dust, dn);
                    break;
                case EBagItemTag.Poster:
                    dupFrags++;
                    var (pi, pn) = GameData.ConfigItem($"Gacha_Poster_Quality{q}_Reward", 112, 1);
                    Add(pi, pn);
                    break;
                case EBagItemTag.Fashion:
                    dupOutfits++;
                    Extras.AddDyeSlot(s, r.ItemId);
                    Add(CostumeTicket, Account.OutfitDuplicateTickets);
                    break;
            }
        }
        var tmp = changes ?? new List<ItemDetail>();
        foreach (var (id, n) in add) Account.Grant(s, id, n, tmp);
        if (pulls > 0)
            Log.Info($"v0.4.9 以前の募集 {pulls} 回分の補填（1 回限り）: 重複キャラ {dupChars}・重複フラグメント {dupFrags}・重複衣装 {dupOutfits}"
                + (add.Count > 0 ? "、" + string.Join("、", add.Select(x => $"{GameData.ItemName((int)x.Key)}×{x.Value}")) : ""));
        return add;
    }

    /// <summary>衣装チケット given with a recruitment pull (character banners).</summary>
    static long RecruitTickets(int item)
    {
        bool card = GameData.Tag(item) == (int)EBagItemTag.Card;
        bool poster = GameData.Tag(item) == (int)EBagItemTag.Poster;
        int q = GameData.Quality(item);
        if (card) return q >= 4 ? 1500 : 500;
        if (poster) return q >= 4 ? 500 : 50;
        return 0;
    }

    /// <summary>The outfits of an outfit banner (the pools holding costumes).</summary>
    static List<int> OutfitPool(global::Protocol.GachaInfoConfigure g)
    {
        var poolId = GameData.GachaPools.ContainsKey(g.Method1ID) ? g.Method1ID : g.ID;
        return (GameData.GachaPools.GetValueOrDefault(poolId) ?? new())
            .SelectMany(id => GameData.GachaRewardPools.TryGetValue(id, out var p) ? p.Items.Select(i => i.ItemID) : Enumerable.Empty<int>())
            .Where(i => GameData.Tag(i) == (int)EBagItemTag.Fashion).Distinct().ToList();
    }

    /// <summary>Record times are Unix seconds (recording 2026-12-03); ≤ 2.30 kept milliseconds.</summary>
    static long RecSeconds(long t) => t > 100_000_000_000L ? t / 1000 : t;

    static uint Tier(global::Protocol.GachaInfoConfigure g, int item)
    {
        var q = Math.Max(1, GameData.Quality(item));
        var poolId = GameData.GachaPools.ContainsKey(g.Method1ID) ? g.Method1ID : g.ID;
        var pools = GameData.GachaPools.GetValueOrDefault(poolId) ?? new();
        for (int i = 0; i < pools.Count; i++)
            if (GameData.GachaRewardPools.TryGetValue(pools[i], out var rp) && rp.Items.Any(x => x.ItemID == item))
                return (uint)Math.Max(q, Math.Min(4, i + 1));
        return (uint)q;
    }

    public static GachaRecordRsp GachaRecord(PlayerSave s, GachaRecordReq req)
    {
        int per = (int)Math.Max(1, GameData.ConfigInt("Gacha_Record_Page_Count", 5));
        var kind = KindOf(req.GachaId);
        // 2.31: times in seconds (records of ≤ 2.30 in milliseconds are converted); the screen showed placeholders
        // (類型／名字) with millisecond times (不具合 2026-12-08)
        foreach (var r in s.GachaRecords) r.Time = RecSeconds(r.Time);
        var recs = s.GachaRecords.Where(r => KindOf(r.GachaId) == kind).OrderBy(r => r.Time).Reverse().ToList();
        var rsp = new GachaRecordRsp
        {
            Status = StatusCode.Ok,
            TotalPage = (uint)Math.Max(1, (recs.Count + per - 1) / per),
        };
        int page = (int)Math.Max(1, req.Page);
        foreach (var r in recs.Skip((page - 1) * per).Take(per))
            rsp.Records.Add(new PlayerGachaRecord { GachaId = r.GachaId, ItemId = r.ItemId, GachaTime = r.Time });
        return rsp;
    }

    /// <summary>Outfit banner pick: with optionalValue % the pull's best item becomes the picked one (then reset).</summary>
    static void OptionalAfterPull(PlayerSave s, global::Protocol.GachaInfoConfigure g, GachaRsp rsp, List<ItemDetail> changes)
    {
        var id = (uint)g.ID;
        var value = s.GachaOptionalValue.TryGetValue(id, out var v) ? v : (uint)OptionalBase;
        var pick = s.GachaOptionalItem.GetValueOrDefault(id);
        if (pick != 0 && rsp.Items.Count > 0 && Random.Shared.Next(100) < value)
        {
            // replace the best item of the pull (the ★4) by the picked one
            var best = rsp.Items.OrderByDescending(d => GameData.Quality((int)d.MainItem.ItemId)).First();
            var gone = best.MainItem.ItemId;
            if (gone != pick)
            {
                Account.Consume(s, gone, 1, new List<ItemDetail>());
                var got = new List<ItemDetail>();
                Account.Grant(s, pick, 1, got);
                var shown = got.FirstOrDefault(d => d.MainItem.ItemId == pick) ?? got.FirstOrDefault();
                if (shown != null) { var x = shown.Clone(); x.ExtraQuality = Tier(g, (int)pick); rsp.Items[rsp.Items.IndexOf(best)] = x; }
                changes.AddRange(got);
                var rec = s.GachaRecords.LastOrDefault(r => r.GachaId == id && r.ItemId == gone);
                if (rec != null) rec.ItemId = pick;
            }
            s.GachaOptionalItem.Remove(id);
            s.GachaOptionalValue[id] = OptionalBase;
        }
        else s.GachaOptionalValue[id] = Math.Min(100u, value + OptionalStep);
        rsp.Info = Info(s, g);
    }

    // ------------------------------------------------------------ shop
    static IEnumerable<global::Protocol.ShopGridConfigureItem> Grids(uint shopId) =>
        GameData.ShopInfos.TryGetValue((int)shopId, out var info) && GameData.ShopGrids.TryGetValue(info.GridID, out var g)
            ? g.Items : Enumerable.Empty<global::Protocol.ShopGridConfigureItem>();

    /// <summary>Shop.Info.GridID: the live server sends it as ShopGrid.id (e.g. shop 200 -> id 200, gridId 1).</summary>
    static uint GridTableId(uint shopId) => GameData.ShopInfos.TryGetValue((int)shopId, out var info) ? (uint)info.GridID : 0;

    /// <summary>
    /// The pool item a grid shows: the first one for the player level (Pool.Items MinLevel..MaxLevel) on sale.
    /// ShopGrid.poolIndex is its Pool Index (1-based); 0 matched no item and the client showed the grid empty.
    /// </summary>
    static global::Protocol.ShopPoolConfigureItem? PoolItem(PlayerSave s, global::Protocol.ShopGridConfigureItem gi)
    {
        if (!GameData.ShopPools.TryGetValue(gi.ShopPoolID, out var pool) || pool.Items.Count == 0) return null;
        return pool.Items.FirstOrDefault(x => (x.MinLevel == 0 || s.Level >= x.MinLevel) && (x.MaxLevel == 0 || s.Level <= x.MaxLevel) && InSale(s, x.OpeningTime, x.ClosingTime))
            ?? pool.Items.First();
    }

    static ShopGrid GridPb(PlayerSave s, uint shopId, global::Protocol.ShopGridConfigureItem gi, uint buyTimes) => new()
    {
        Id = GridTableId(shopId), GridId = (uint)gi.GridID,
        // goods with a first-purchase bonus show that pool until bought (crystal shop 100: pools 100..105)
        PoolId = (uint)(gi.FirstBuyShopPoolID != 0 && buyTimes == 0 ? gi.FirstBuyShopPoolID : gi.ShopPoolID),
        PoolIndex = (uint)Math.Max(1, PoolItem(s, gi)?.Index ?? 1), BuyTimes = buyTimes,
    };

    public static ShopInfoRsp ShopInfo(PlayerSave s, uint shopId)
    {
        var rsp = new ShopInfoRsp { Status = StatusCode.Ok, ShopId = shopId };
        foreach (var gi in Grids(shopId)) rsp.Grids.Add(GridPb(s, shopId, gi, Bought(s, shopId, gi)));
        return rsp;
    }

    /// <summary>Old saves kept the counters in Items under a synthetic key (never a real item id).</summary>
    static uint ShopKey(uint shop, uint grid) => 0xF0000000u | (shop << 8) | grid;

    /// <summary>Refresh period of a grid's purchase limit (EShopRefreshType: 2 day / 3 week / 4 month, reset 05:00).</summary>
    static string Period(PlayerSave s, global::Protocol.ShopGridConfigureItem gi)
    {
        var t = Now(s).AddHours(-5);
        return gi.NewShopRefreshType switch
        {
            2 => t.ToString("yyyyMMdd"),
            3 => $"{System.Globalization.ISOWeek.GetYear(t)}W{System.Globalization.ISOWeek.GetWeekOfYear(t)}",
            4 => t.ToString("yyyyMM"),
            _ => "",
        };
    }

    static ShopBuySave Counter(PlayerSave s, uint shopId, global::Protocol.ShopGridConfigureItem gi)
    {
        var key = $"{shopId}:{gi.GridID}";
        var period = Period(s, gi);
        if (!s.ShopBuys.TryGetValue(key, out var c))
        {
            // migrate the old counter (Items[ShopKey]) once
            var legacy = ShopKey(shopId, (uint)gi.GridID);
            c = new ShopBuySave { Times = (uint)Math.Max(0, s.Items.GetValueOrDefault(legacy)), Period = period };
            s.Items.Remove(legacy);
            s.ShopBuys[key] = c;
        }
        if (c.Period != period) { c.Times = 0; c.Period = period; }
        return c;
    }

    static uint Bought(PlayerSave s, uint shopId, global::Protocol.ShopGridConfigureItem gi) => Counter(s, shopId, gi).Times;

    /// <summary>Purchase counts of a recorded ShopInfoRsp (capture import): counted in the current refresh period.</summary>
    public static void SeedShop(PlayerSave s, ShopInfoRsp r)
    {
        foreach (var g in r.Grids.Where(g => g.BuyTimes > 0))
        {
            var gi = Grids(r.ShopId).FirstOrDefault(x => x.GridID == g.GridId);
            if (gi == null) continue;
            var c = Counter(s, r.ShopId, gi);
            c.Times = Math.Max(c.Times, g.BuyTimes);
        }
    }

    static bool InSale(PlayerSave s, string open, string close)
    {
        var now = Now(s);
        return (GameData.ParseTime(open) is not DateTime o || now >= o) && (GameData.ParseTime(close) is not DateTime c || now <= c);
    }

    static (global::Protocol.ShopGridConfigureItem? grid, global::Protocol.ShopPoolConfigure? pool) Find(uint shopId, uint gridId)
    {
        var gi = Grids(shopId).FirstOrDefault(x => x.GridID == gridId);
        if (gi == null) return (null, null);
        GameData.ShopPools.TryGetValue(gi.ShopPoolID, out var pool);
        return (gi, pool);
    }

    public static List<IMessage> ShopBuy(PlayerSave s, ShopBuyReq req)
    {
        var (gi, pool) = Find(req.ShopId, req.GridId);
        if (gi == null || pool == null) return new() { new ShopBuyRsp { Status = StatusCode.Fail, ShopId = req.ShopId } };
        var times = Math.Max(1u, req.BuyTimes);
        var changes = new List<ItemDetail>();
        var it = (req.ItemId != 0 ? pool.Items.FirstOrDefault(x => x.ItemID == req.ItemId) : null) ?? PoolItem(s, gi) ?? pool.Items.First();
        ShopBuyRsp Fail(StatusCode c) => new() { Status = c, ShopId = req.ShopId };
        if (GameData.ShopInfos.TryGetValue((int)req.ShopId, out var shop) && !InSale(s, shop.OpeningTime, shop.ClosingTime))
            return new() { Fail(StatusCode.ModuleClose) };
        if (!InSale(s, it.OpeningTime, it.ClosingTime)) return new() { Fail(StatusCode.ModuleClose) };
        var counter = Counter(s, req.ShopId, gi);
        // a character MASTER paid with ≤ 0.5.2 counted as bought but stayed locked: open it without paying again
        // (不具合 2026-12-17: 「ショップ購入数が最大値に達しました」)
        if (shop?.NewShopType == (int)EShopType.CharacterBp && counter.Times > 0 && !Extras.CharBpOpen(s, req.ShopId))
            return new() { new ShopBuyRsp { Status = StatusCode.Ok, ShopId = req.ShopId, Grids = GridPb(s, req.ShopId, gi, counter.Times) }, Extras.OnCharBpBought(s, req.ShopId) };
        if (gi.BuyMaxCount > 0 && counter.Times + times > gi.BuyMaxCount)
            return new() { Fail(counter.Times >= gi.BuyMaxCount ? StatusCode.ShopGridBuyNumLimit : StatusCode.ShopSingleBuyNumLimit) };
        if (!it.IsRepeatedInBag && Owned(s, (uint)it.ItemID)) return new() { Fail(StatusCode.ShopItemAlreadyInBag) };
        // check every currency first so a failed purchase takes nothing
        var costs = it.ShopCurrencyItem.Where(c => c.CurrencyID != 0).GroupBy(c => (uint)c.CurrencyID).Select(g => (Id: g.Key, Num: g.Sum(c => (long)c.Price) * times)).ToList();
        if (costs.Any(c => Account.Payable(s, c.Id) < c.Num)) return new() { Fail(StatusCode.ItemNotEnough) };
        foreach (var c in costs) Account.Consume(s, c.Id, c.Num, changes);
        var got = new List<ItemDetail>();
        var had = new Dictionary<uint, long>(s.Items);
        // the character MASTER pools (1000000 + character) have no goods (ItemID 0): ≤ 0.5.2 put an item 0 in the bag
        if (it.ItemID != 0) Account.Grant(s, (uint)it.ItemID, (long)Math.Max(1, it.ItemNum) * times, got);
        // the item that comes with the goods (ShopPool AddItemID: ROTAポイントショップ 1021 蒼澄の月 + 蒼澄の月のバッジ 5176).
        // ≤ 0.5.2 gave it only for charges, not for shop purchases (不具合 2026-12-14)
        if (it.AddItemID != 0 && it.AddItemNum > 0) Account.Grant(s, (uint)it.AddItemID, (long)it.AddItemNum * times, got);
        counter.Times += times;
        var unlock = shop?.NewShopType == (int)EShopType.CharacterBp ? Extras.OnCharBpBought(s, req.ShopId) : null; // キャラ実績の有償報酬
        var rsp = new ShopBuyRsp { Status = StatusCode.Ok, ShopId = req.ShopId, Grids = GridPb(s, req.ShopId, gi, counter.Times) };
        rsp.Items.AddRange(Account.Shown(got, had));
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.AddRange(changes.Concat(got));
        var o = new List<IMessage> { rsp, pack };
        if (unlock != null) o.Add(unlock);
        return o;
    }

    /// <summary>
    /// Login, once: goods bought with ≤ 0.5.2 came without their AddItemID. For a one-time grid (BuyMaxCount 1) that was
    /// bought, whose goods are owned and whose added item is not, the added item is given. Returns how many were given.
    /// </summary>
    public static int MigrateShopAddItems(PlayerSave s, List<ItemDetail> changes)
    {
        if (s.Ext.ShopAddItemsFixed) return 0;
        s.Ext.ShopAddItemsFixed = true;
        int n = 0;
        foreach (var (key, c) in s.ShopBuys.Where(x => x.Value.Times > 0).ToList())
        {
            var parts = key.Split(':');
            if (parts.Length != 2 || !uint.TryParse(parts[0], out var shopId) || !int.TryParse(parts[1], out var gridId)) continue;
            var gi = Grids(shopId).FirstOrDefault(x => x.GridID == gridId);
            if (gi == null || gi.BuyMaxCount != 1 || !GameData.ShopPools.TryGetValue(gi.ShopPoolID, out var pool)) continue;
            foreach (var it in pool.Items.Where(x => x.AddItemID != 0 && x.AddItemNum > 0))
            {
                if (!Owned(s, (uint)it.ItemID) || Owned(s, (uint)it.AddItemID)) continue;
                Account.Grant(s, (uint)it.AddItemID, it.AddItemNum, changes);
                Log.Info($"ショップ {shopId} の購入品に付く {GameData.ItemName(it.AddItemID)} ×{it.AddItemNum} を補填しました");
                n++;
            }
        }
        return n;
    }

    /// <summary>Unique goods (IsRepeatedInBag = false): outfits, furniture-like one-offs.</summary>
    static bool Owned(PlayerSave s, uint id) => s.Items.GetValueOrDefault(id) > 0 || s.Outfits.Contains(id) || s.Characters.Any(c => c.Id == id)
        || s.Weapons.Any(w => w.WeaponId == id) || s.Armors.Any(a => a.ArmorId == id) || s.Posters.Any(p => p.PosterId == id) || s.Inscriptions.Any(i => i.Id == id);

    /// <summary>
    /// Pseudo purchase: CreatePayOrderReq is answered and the goods are delivered at once
    /// (PaySendGoodsNotice + PackNotice). The client's payment SDK call that follows is irrelevant.
    /// </summary>
    public const uint RotaPointItem = 119;

    /// <summary>ROTAポイント for one charge: the real-money price of the pool (currency 0, in hundredths) × 10.</summary>
    internal static long RotaPoints(global::Protocol.ShopPoolConfigure? pool) =>
        pool == null ? 0 : pool.Items.Sum(it => it.ShopCurrencyItem.Where(c => c.CurrencyID == 0).Sum(c => (long)c.Price)) * 10;

    public static List<IMessage> CreatePayOrder(PlayerSave s, CreatePayOrderReq req)
    {
        var orderId = $"OFF{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        var (gi, _) = Find(req.ShopId, req.GridId);
        if (gi == null)
        {
            // unknown goods: no order, nothing delivered (an OK here would look like a completed purchase)
            Log.Warn($"擬似課金: shop {req.ShopId} grid {req.GridId} が見つかりません");
            return new() { new CreatePayOrderRsp { Status = StatusCode.CfgNotFound } };
        }
        var counter = Counter(s, req.ShopId, gi);
        if (gi.BuyMaxCount > 0 && counter.Times >= gi.BuyMaxCount)
            return new() { new CreatePayOrderRsp { Status = StatusCode.ShopGridBuyNumLimit } };
        var outList = new List<IMessage> { new CreatePayOrderRsp { Status = StatusCode.Ok, OrderId = orderId, ResultStr = "success" } };
        bool first = counter.Times == 0;
        var poolId = first && gi.FirstBuyShopPoolID != 0 ? gi.FirstBuyShopPoolID : gi.ShopPoolID;
        // the purchase notice shows what was bought (amounts given); PackNotice carries the new totals
        // (investigation 2026-12-03: the notice showed the totals, e.g. 19,160 for a 6,480 pack)
        var g = new Field.Grants();
        if (GameData.ShopPools.TryGetValue(poolId, out var pool))
            foreach (var it in pool.Items)
            {
                Field.Give(s, (uint)it.ItemID, Math.Max(1, it.ItemNum), g);
                if (it.AddItemID != 0 && it.AddItemNum > 0) Field.Give(s, (uint)it.AddItemID, it.AddItemNum, g);
            }
        var got = g.Shown.ToList();
        // ROTAポイント (item 119, the currency of ROTAポイントショップ shop 1000) come with every charge (Item 119/122:
        // 「毎回のチャージで追加で獲得できるROTAポイント」). Mail 18: 1 yuan = 10 points since 5.1, and the shop's prices
        // are in hundredths like the charge price (ShopCurrencyItem.Price 600 = 6.00) -> points = price × 10 (6.00 -> 6000,
        // shown as 60). Not in the purchase result, only in the bag (PackNotice).
        var rota = RotaPoints(pool);
        if (rota > 0) { Account.Grant(s, RotaPointItem, rota, g.Pack); Log.Info($"擬似課金: ROTAポイント +{rota}"); }
        counter.Times++;
        var n = new PaySendGoodsNotice { Status = StatusCode.Ok, ShopId = req.ShopId, OrderId = orderId, Grids = GridPb(s, req.ShopId, gi, counter.Times) };
        n.Items.AddRange(got);
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.AddRange(g.Pack);
        outList.Add(n);
        outList.Add(pack);
        Log.Info($"擬似課金: shop {req.ShopId} grid {req.GridId} -> {string.Join(", ", got.Select(d => $"{GameData.ItemName((int)d.MainItem.ItemId)}"))}（実際の課金なし）");
        return outList;
    }
}
