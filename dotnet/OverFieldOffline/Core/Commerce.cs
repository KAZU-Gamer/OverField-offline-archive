using Google.Protobuf;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>Gacha, shop and pseudo purchase (no real payment) for generated accounts.</summary>
public static class Commerce
{
    // ------------------------------------------------------------ server clock (banner period switch)
    public static long Offset(PlayerSave s) => s.ChannelClockOffsetMs ?? s.ClockOffsetMs;
    public static long NowMs(PlayerSave s) => RealNowMs + Offset(s);
    public static long RealNowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    /// <summary>Virtual clock offset as the client receives it (PlayerTimeOffset, seconds).</summary>
    public static long OffsetSeconds(PlayerSave s) => Offset(s) / 1000;
    /// <summary>Server "now" as the client sees it (local wall-clock, JST on this PC).</summary>
    public static DateTime Now(PlayerSave s) => DateTime.Now.AddMilliseconds(Offset(s));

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

    static GachaInfo Info(PlayerSave s, global::Protocol.GachaInfoConfigure g) => new()
    {
        GachaId = (uint)g.ID,
        GachaTimes = s.GachaTimes.GetValueOrDefault((uint)g.ID),
        IsFree = g.IsFree,
        Guarantee = (uint)Math.Max(0, SsrPity(g) - (int)s.GachaPity.GetValueOrDefault((uint)g.ID)),
    };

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

    static int RollOne(PlayerSave s, global::Protocol.GachaInfoConfigure g, Pools p, ref bool gotSsr, bool single = false)
    {
        var id = (uint)g.ID;
        if (single && g.ID == FirstPullBanner && s.GachaTimes.GetValueOrDefault(id) == 0 && GameData.Characters.ContainsKey(FirstPullCharacter))
        {
            s.GachaTimes[id] = 1;
            s.GachaPity[id] = 0;
            gotSsr = true;
            return FirstPullCharacter;
        }
        var pity = s.GachaPity.GetValueOrDefault(id) + 1;
        var srPity = s.GachaTimes.GetValueOrDefault(id) % 10 == 9;
        int r = Random.Shared.Next(10000);
        bool ssr = pity >= SsrPity(g) || r < 100;
        bool sr = !ssr && (srPity || r < 700);
        int item;
        if (ssr)
        {
            if (p.Up.Count > 0 && (Random.Shared.Next(2) == 0 || p.SsrChar.Count == 0)) item = Pick(p.Up);
            else if (p.SsrChar.Count > 0) item = Pick(p.SsrChar);
            else item = Pick(p.SsrOther.Count > 0 ? p.SsrOther : p.SrOther.Count > 0 ? p.SrOther : p.Low);
            s.GachaPity[id] = 0;
            gotSsr = true;
        }
        else
        {
            s.GachaPity[id] = pity;
            if (sr && p.SrChar.Count > 0 && Random.Shared.Next(10) < 3) item = Pick(p.SrChar);
            else if (sr && p.SsrOther.Count > 0) item = Pick(p.SsrOther);
            else item = Pick(p.SrOther.Count > 0 ? p.SrOther : p.Low.Count > 0 ? p.Low : p.SrChar);
        }
        s.GachaTimes[id] = s.GachaTimes.GetValueOrDefault(id) + 1;
        return item;
    }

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
        var changes = new List<ItemDetail>();
        uint costId = (uint)g.ConsumeItem1ID;
        long cost = (long)Math.Max(0, g.ConsumeItem1Num) * times;
        if (!req.IsSingle && g.ConsumeItem2ID != 0 && g.ConsumeItem2Num > 0) { costId = (uint)g.ConsumeItem2ID; cost = g.ConsumeItem2Num; }
        if (costId != 0 && !Account.Consume(s, costId, cost, changes))
            return new() { new GachaRsp { Status = StatusCode.ItemNotEnough, Info = Info(s, g) } };
        var pools = Classify(g);
        var rsp = new GachaRsp { Status = StatusCode.Ok };
        bool ssr = false;
        for (int i = 0; i < times; i++)
        {
            var item = RollOne(s, g, pools, ref ssr, req.IsSingle);
            var got = new List<ItemDetail>();
            Account.Grant(s, (uint)item, 1, got);
            // the first detail is the drawn item; conversions (duplicate character -> material) follow
            var main = got.FirstOrDefault(d => d.MainItem.ItemId == (uint)item) ?? got.FirstOrDefault();
            if (main != null)
            {
                var shown = main.Clone();
                foreach (var extra in got.Where(d => d != main)) shown.TransformedItem.Add(extra.MainItem);
                rsp.Items.Add(shown);
            }
            changes.AddRange(got);
            s.GachaRecords.Add(new GachaRecSave { GachaId = g.ID == 0 ? 0 : (uint)g.ID, ItemId = (uint)item, Time = NowMs(s) });
        }
        if (s.GachaRecords.Count > 2000) s.GachaRecords.RemoveRange(0, s.GachaRecords.Count - 2000);
        rsp.Info = Info(s, g);
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.AddRange(changes);
        Account.Progress(s, EAchieveCondition.Gacha, (uint)g.ID, (uint)times);
        Log.Info($"ガチャ {g.ID} x{times}: {string.Join(", ", rsp.Items.Select(d => GameData.ItemName((int)d.MainItem.ItemId)))}");
        return new() { rsp, pack };
    }

    public static GachaRecordRsp GachaRecord(PlayerSave s, GachaRecordReq req)
    {
        const int per = 5;
        var recs = s.GachaRecords.Where(r => r.GachaId == req.GachaId).Reverse().ToList();
        var rsp = new GachaRecordRsp
        {
            Status = StatusCode.Ok, GachaId = req.GachaId, Page = req.Page,
            TotalPage = (uint)Math.Max(1, (recs.Count + per - 1) / per),
        };
        int page = (int)Math.Max(1, req.Page);
        foreach (var r in recs.Skip((page - 1) * per).Take(per))
            rsp.Records.Add(new PlayerGachaRecord { GachaId = r.GachaId, ItemId = r.ItemId, GachaTime = r.Time });
        return rsp;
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
        if (gi.BuyMaxCount > 0 && counter.Times + times > gi.BuyMaxCount)
            return new() { Fail(counter.Times >= gi.BuyMaxCount ? StatusCode.ShopGridBuyNumLimit : StatusCode.ShopSingleBuyNumLimit) };
        if (!it.IsRepeatedInBag && Owned(s, (uint)it.ItemID)) return new() { Fail(StatusCode.ShopItemAlreadyInBag) };
        // check every currency first so a failed purchase takes nothing
        var costs = it.ShopCurrencyItem.Where(c => c.CurrencyID != 0).GroupBy(c => (uint)c.CurrencyID).Select(g => (Id: g.Key, Num: g.Sum(c => (long)c.Price) * times)).ToList();
        if (costs.Any(c => s.Items.GetValueOrDefault(c.Id) < c.Num)) return new() { Fail(StatusCode.ItemNotEnough) };
        foreach (var c in costs) Account.Consume(s, c.Id, c.Num, changes);
        var got = new List<ItemDetail>();
        Account.Grant(s, (uint)it.ItemID, (long)Math.Max(1, it.ItemNum) * times, got);
        counter.Times += times;
        var rsp = new ShopBuyRsp { Status = StatusCode.Ok, ShopId = req.ShopId, Grids = GridPb(s, req.ShopId, gi, counter.Times) };
        rsp.Items.AddRange(got);
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.AddRange(changes.Concat(got));
        return new() { rsp, pack };
    }

    /// <summary>Unique goods (IsRepeatedInBag = false): outfits, furniture-like one-offs.</summary>
    static bool Owned(PlayerSave s, uint id) => s.Items.GetValueOrDefault(id) > 0 || s.Outfits.Contains(id) || s.Characters.Any(c => c.Id == id)
        || s.Weapons.Any(w => w.WeaponId == id) || s.Armors.Any(a => a.ArmorId == id) || s.Posters.Any(p => p.PosterId == id) || s.Inscriptions.Any(i => i.Id == id);

    /// <summary>
    /// Pseudo purchase: CreatePayOrderReq is answered and the goods are delivered at once
    /// (PaySendGoodsNotice + PackNotice). The client's payment SDK call that follows is irrelevant.
    /// </summary>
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
        var got = new List<ItemDetail>();
        if (GameData.ShopPools.TryGetValue(poolId, out var pool))
            foreach (var it in pool.Items)
            {
                Account.Grant(s, (uint)it.ItemID, Math.Max(1, it.ItemNum), got);
                if (it.AddItemID != 0 && it.AddItemNum > 0) Account.Grant(s, (uint)it.AddItemID, it.AddItemNum, got);
            }
        counter.Times++;
        var n = new PaySendGoodsNotice { Status = StatusCode.Ok, ShopId = req.ShopId, OrderId = orderId, Grids = GridPb(s, req.ShopId, gi, counter.Times) };
        n.Items.AddRange(got);
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.AddRange(got);
        outList.Add(n);
        outList.Add(pack);
        Log.Info($"擬似課金: shop {req.ShopId} grid {req.GridId} -> {string.Join(", ", got.Select(d => $"{GameData.ItemName((int)d.MainItem.ItemId)}"))}（実際の課金なし）");
        return outList;
    }
}
