using Google.Protobuf;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// ガーデン・ロータ (scene 9999) channels:
///   * channel = own UID           -> マイチャンネル: own furniture up to the limit + own room decor
///   * channel 100000+n (n = 1..OpenChannelCount) -> オープンチャンネル n: an official decoration, each player may put
///     one furniture. Since 2.25 (v0.4.5) the open channels are numbered 100001.. (channelId = channelLabel = 100000+n):
///     the client's hot fix shows the scene's event furniture (「活动家具」, the Halloween decoration that stays all year)
///     only while PlayerModel.ChannelId <= 100000 (IFix patch 2026-11-25, SceneBaseController.OnSceneStart), so it no
///     longer appears. Asking for 1..OpenChannelCount (older saves, typed numbers) goes to 100000+n.
///   * other large numbers (another UID) -> reserved for the future room server; falls back to open channel 1
/// </summary>
public static class Garden
{
    public static bool IsHome(uint sceneId) => sceneId == Account.HomeScene;

    public static uint ResolveChannel(AppConfig cfg, PlayerSave s, uint sceneId, uint requested)
    {
        if (!IsHome(sceneId)) return requested == 0 ? 1 : requested;
        if (requested == s.Label || requested == s.UserId) return s.UserId; // asked by the shown UID (label)
        if (requested >= 1 && requested <= cfg.OpenChannelCount) return NoFurnitureBase + requested; // old numbering
        if (IsNoFurnitureChannel(cfg, requested)) return requested;
        if (requested == 0 && s.ChannelId != 0) return ResolveChannel(cfg, s, sceneId, s.ChannelId);
        if (requested != 0) Log.Info($"チャンネル {requested} は他プレイヤーのマイチャンネル（交流サーバー未対応のためオープンチャンネル {NoFurnitureBase + 1} へ）");
        return NoFurnitureBase + 1;
    }

    /// <summary>
    /// A player's channel: channelId = playerId, channelLabel = the shown UID (recording 2026-12-03: own garden
    /// channel_id = player id / channel_label = shown UID, other gardens alike). Open channels: id = label.
    /// </summary>
    public static bool IsMyChannel(PlayerSave s, uint channel) => channel == s.UserId;

    /// <summary>Open channel n is numbered this + n (2.25; before: n, which showed the event furniture).</summary>
    public const uint NoFurnitureBase = 100000;

    public static bool IsNoFurnitureChannel(AppConfig cfg, uint channel) =>
        channel > NoFurnitureBase && channel <= NoFurnitureBase + cfg.OpenChannelCount;

    /// <summary>The open channel whose stage and decor a channel uses (100000+n -> n).</summary>
    public static uint BaseChannel(AppConfig cfg, uint channel) => IsNoFurnitureChannel(cfg, channel) ? channel - NoFurnitureBase : channel;

    public static uint LabelOf(PlayerSave s, uint channel) => channel == s.UserId ? s.Label : channel;

    /// <summary>Event stage shown in open channel n (config OpenChannelTheme; default channel 1 = the current date (official schedule), 2.. = each event stage, then the plain stage).</summary>
    static List<GameData.HomeTheme>? _available;

    /// <summary>Event stages whose prefab exists in the installed client (YooAsset manifest).</summary>
    public static List<GameData.HomeTheme> AvailableThemes(AppConfig cfg)
    {
        if (_available != null) return _available;
        var all = GameData.HomeThemes.Value;
        try
        {
            var dir = Path.Combine(cfg.GameDir, @"launcher_Data\yoo\DefaultPackage\ManifestFiles");
            var latest = Directory.GetFiles(dir, "PackageManifest_DefaultPackage_*.bytes").OrderBy(f => f).LastOrDefault();
            if (latest != null)
            {
                var text = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(latest));
                var missing = all.Where(t => !text.Contains(t.Asset)).ToList();
                foreach (var m in missing) Log.Info($"イベント装飾「{m.Label}」はこのゲームのデータに含まれないため除外");
                return _available = all.Except(missing).ToList();
            }
        }
        catch (Exception e) { Log.Warn($"イベント装飾の確認に失敗: {e.Message}"); }
        return _available = all;
    }

    public static GameData.HomeTheme? ThemeFor(AppConfig cfg, uint channel)
    {
        channel = BaseChannel(cfg, channel);
        var themes = AvailableThemes(cfg);
        if (cfg.OpenChannelTheme.TryGetValue(channel.ToString(), out var id))
            return themes.FirstOrDefault(t => t.ConfigId == id);
        return channel >= 2 && channel - 2 < themes.Count ? themes[(int)channel - 2] : null;
    }

    /// <summary>
    /// The client chooses the home stage from the server clock, so an open channel with an event stage
    /// runs on that event's date. Returns true when the effective clock changed.
    /// </summary>
    public static bool ApplyChannelClock(AppConfig cfg, PlayerSave s)
    {
        var before = Commerce.ClientOffset(s);
        var theme = IsHome(s.SceneId) && !IsMyChannel(s, s.ChannelId) ? ThemeFor(cfg, s.ChannelId) : null;
        s.ChannelClockOffsetMs = theme == null ? null : (long)(theme.At - DateTime.Now).TotalMilliseconds;
        if (theme != null) Log.Info($"チャンネル {s.ChannelId}: イベント装飾「{theme.Label}」（{theme.At:yyyy-MM-dd HH:mm} の状態）");
        return Math.Abs(Commerce.ClientOffset(s) - before) > 60_000;
    }

    /// <summary>Official decorations assigned to open channel n (config OpenChannelDecor, default: n-th RoomDecor).</summary>
    public static IEnumerable<RoomDecorData> OfficialDecor(AppConfig cfg, uint channel, DateTime? now = null)
    {
        channel = BaseChannel(cfg, channel);
        List<int> ids;
        if (cfg.OpenChannelDecor.TryGetValue(channel.ToString(), out var conf)) ids = conf;
        else
        {
            // ≤ 2.19 put RoomDecor n on open channel n all year. The live server sent no roomDecorList in any garden
            // channel (recordings 2026-12-02 / 12-03), and both client rows (5050998 / 5050999) are the 火锅 event's
            // furniture: now they only appear while that event's stage (SceneTheme, same asset folder) is on.
            var all = GameData.RoomDecors.Where(d => now == null || DecorActive(d, now.Value)).Select(d => d.ID).ToList();
            ids = channel >= 1 && channel <= all.Count ? new() { all[(int)channel - 1] } : new();
        }
        foreach (var id in ids)
        {
            var d = GameData.RoomDecors.FirstOrDefault(x => x.ID == id);
            if (d == null) continue;
            foreach (var p in d.PosDecorInfo)
                yield return new RoomDecorData { DecorId = (uint)d.ID, PosId = (uint)p.PosID, ItemId = (uint)d.ID };
        }
    }

    /// <summary>Event key of an asset path: "Model/Furniture/火锅家具/…" -> 火锅, "Assets/Scenes/HomeStage/火锅/…" -> 火锅.</summary>
    static string? EventKey(string path)
    {
        var m = System.Text.RegularExpressions.Regex.Match(path, @"(?:Furniture|HomeStage)/([^/]+?)(?:家具)?/");
        return m.Success ? m.Groups[1].Value : null;
    }

    static readonly Lazy<List<(string Key, DateTime Open, DateTime Close)>> ThemePeriods = new(() =>
        GameData.LoadTable<global::Protocol.AllSceneDatas>("Scene").SceneTheme.Datas
            .Select(t => (Key: EventKey(t.AssetPath), Open: GameData.ParseTime(t.OpeningTime), Close: GameData.ParseTime(t.ClosingTime)))
            .Where(t => t.Key != null && t.Open != null && t.Close != null)
            .Select(t => (t.Key!, t.Open!.Value, t.Close!.Value)).ToList());

    /// <summary>A RoomDecor set is shown while a dated stage of the same event is on (no such stage: never by default).</summary>
    public static bool DecorActive(global::Protocol.RoomDecorConfigure d, DateTime now)
    {
        var key = d.PosDecorInfo.Select(p => EventKey(p.AssetPath)).FirstOrDefault(k => k != null);
        return key != null && ThemePeriods.Value.Any(t => t.Key == key && now >= t.Open && now <= t.Close);
    }

    public static IEnumerable<RoomDecorData> Decor(AppConfig cfg, PlayerSave s, uint channel) =>
        IsMyChannel(s, channel)
            ? s.MyRoomDecor.Select(d => new RoomDecorData { DecorId = d.DecorId, PosId = d.PosId, ItemId = d.ItemId })
            : OfficialDecor(cfg, channel, Commerce.ClientNow(s));

    static uint Points(uint itemId) => GameData.HomeItems.TryGetValue((int)itemId, out var h) ? (uint)Math.Max(1, h.HomeItemPointNum) : 1;

    /// <summary>The furniture that stands in the player's present channel (SceneGardenData).</summary>
    public static IEnumerable<FurnitureSave> PlacedHere(PlayerSave s) => !IsHome(s.SceneId) ? Array.Empty<FurnitureSave>()
        : IsMyChannel(s, s.ChannelId) ? s.MyFurniture : s.OpenChannelFurniture.TryGetValue(s.ChannelId, out var one) ? new[] { one } : Array.Empty<FurnitureSave>();

    public static SceneGardenData GardenData(PlayerSave s, uint channel, string name)
    {
        var g = new SceneGardenData { GardenName = IsMyChannel(s, channel) ? name : "", LeftLikeNum = LikesLeft(s) };
        if (!IsMyChannel(s, channel)) g.LikesNum = s.Ext.ChannelLikes.GetValueOrDefault(channel);
        if (IsMyChannel(s, channel))
        {
            foreach (var f in s.MyFurniture) g.GardenFurnitureInfoMap[f.Id] = Account.FurniturePb(f);
            g.FurnitureCurrentPointNum = (uint)s.MyFurniture.Sum(f => Points(f.ItemId));
        }
        else if (s.OpenChannelFurniture.TryGetValue(channel, out var mine))
        {
            g.OtherPlayerFurnitureInfoMap[mine.Id] = new sceneGardenOtherPlayerData { PlayerId = s.UserId, FurnitureInfo = Account.FurniturePb(mine) };
            g.FurniturePlayerMap[mine.Id] = s.UserId;
        }
        return g;
    }

    public static SceneDataNotice SceneData(AppConfig cfg, PlayerSave s, string name)
    {
        var d = new SceneData
        {
            SceneId = s.SceneId, ChannelId = s.ChannelId, ChannelLabel = LabelOf(s, s.ChannelId),
            TodTime = GardenEnv.Tod(s), WeatherType = GardenEnv.Weather(s), SoccerPosition = new SoccerPosition(),
        };
        d.Players.Add(Account.ScenePlayerOf(s, name));
        Field.FillScene(s, d);
        if (IsHome(s.SceneId))
        {
            d.SceneGardenData = GardenData(s, s.ChannelId, name);
            d.RoomDecorList.AddRange(Decor(cfg, s, s.ChannelId));
            if (IsMyChannel(s, s.ChannelId)) d.PlacedCharacters.AddRange(Extras.PlacedCharacters(s));
        }
        d.CampFires.AddRange(Extras.CampFires(s));
        if (s.SceneId == Fireworks.Scene && Fireworks.Current(s) is { } fw) d.FireworksInfo = fw; // 花火大会の最中に入ったとき（途中から再生）
        return new SceneDataNotice { Status = StatusCode.Ok, Data = d };
    }

    /// <summary>
    /// furnitureNum / furnitureLimitNum are furniture points (HomeItem.HomeItemPointNum), not pieces: the recording
    /// of 2026-12-03 showed 28177 / 60000.
    /// </summary>
    public static GardenBaseInfo BaseInfo(AppConfig cfg, PlayerSave s) => new()
    {
        LikesNum = s.GardenLikes, AccessNum = s.GardenAccess,
        FurnitureNum = (uint)Points(s.MyFurniture), FurnitureLimitNum = PointLimit(cfg, s), IsOpen = !s.Ext.GardenClosed,
        Password = s.Ext.GardenPassword, PasswordExpireTime = s.Ext.GardenClosed ? s.Ext.GardenPasswordExpire + Commerce.OffsetSeconds(s) : 0,
    };

    /// <summary>
    /// SwitchGardenStatusReq: open / close the own garden. Closed: the answer carries the password asked for and its end,
    /// GlobalConfig GardenPasswordExpireTime (259200 s) from now (recording 2026-12-03: exactly +259200); opened: neither.
    /// </summary>
    public static List<IMessage> SwitchStatus(PlayerSave s, SwitchGardenStatusReq q)
    {
        var x = s.Ext;
        x.GardenClosed = !q.IsOpen;
        x.GardenPassword = q.IsOpen ? "" : q.Password;
        x.GardenPasswordExpire = q.IsOpen ? 0 : DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Life.ConfigInt("GardenPasswordExpireTime", 259200);
        return new()
        {
            new SwitchGardenStatusRsp { Status = StatusCode.Ok, IsOpen = q.IsOpen, Password = x.GardenPassword, PasswordExpireTime = q.IsOpen ? 0 : x.GardenPasswordExpire + Commerce.OffsetSeconds(s) },
        };
    }


    /// <summary>
    /// Furniture point limit: GlobalConfig HomeItemPointMax (50000) + the making skill 収納の達人 (MakeItemMaxPointAdd,
    /// +10000 per level). The recording's 60000 was 50000 + Lv1.
    /// </summary>
    public static uint PointLimit(AppConfig cfg, PlayerSave s) => cfg.FurniturePointOverride > 0 ? cfg.FurniturePointOverride
        : (uint)(Life.ConfigInt("HomeItemPointMax", 50000) + (long)Achievements.SkillEffect(s, (int)LifeType.Making, ELifeSpellEffectType.MakeItemMaxPointAdd).P1);

    /// <summary>
    /// Likes a day: GlobalConfig HomeLikesNum (10) + the making skill パッション (MakeItemLikesAdd, +2..+17). The recording:
    /// leftLikeNum 10 in another garden, DoLikesRsp leftLikeNums 9 after one like, likeNums = that garden's total.
    /// </summary>
    public static uint LikesLeft(PlayerSave s)
    {
        var today = Commerce.ClientNow(s).ToString("yyyy-MM-dd");
        if (s.Ext.LikesDay != today) { s.Ext.LikesDay = today; s.Ext.LikesUsed = 0; }
        var max = Life.ConfigInt("HomeLikesNum", 10) + (long)Achievements.SkillEffect(s, (int)LifeType.Making, ELifeSpellEffectType.MakeItemLikesAdd).P1;
        return (uint)Math.Max(0, max - s.Ext.LikesUsed);
    }

    public static List<IMessage> DoLikes(PlayerSave s)
    {
        if (!IsHome(s.SceneId) || IsMyChannel(s, s.ChannelId)) return new() { new DoLikesRsp { Status = StatusCode.BadReq, LeftLikeNums = LikesLeft(s) } };
        if (LikesLeft(s) == 0) return new() { new DoLikesRsp { Status = StatusCode.TipsLikesNumLimit } };
        s.Ext.LikesUsed++;
        var n = s.Ext.ChannelLikes[s.ChannelId] = s.Ext.ChannelLikes.GetValueOrDefault(s.ChannelId) + 1;
        return new() { new DoLikesRsp { Status = StatusCode.Ok, LeftLikeNums = LikesLeft(s), LikeNums = n } };
    }

    static long Points(IEnumerable<FurnitureSave> l) => l.Sum(f => (long)Point(f.ItemId));
    static int Point(uint itemId) => GameData.HomeItems.TryGetValue((int)itemId, out var h) ? Math.Max(0, h.HomeItemPointNum) : 0;

    static long NextFurnitureId() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 100 + Random.Shared.Next(100);

    // ------------------------------------------------------------ requests
    public static List<IMessage> Handing(PlayerSave s, HandingFurnitureReq req) =>
        new() { new HandingFurnitureRsp { Status = StatusCode.Ok, FurnitureId = NextFurnitureId() } };

    public static List<IMessage> Place(AppConfig cfg, PlayerSave s, PlaceFurnitureReq req)
    {
        var f = new FurnitureSave
        {
            Id = req.FurnitureId != 0 ? req.FurnitureId : NextFurnitureId(), ItemId = req.FurnitureItemId,
            Pos = Account.FromPb(req.Pos), Rot = Account.FromPb(req.Rot), Layer = req.LayerNum,
        };
        if (IsMyChannel(s, s.ChannelId))
        {
            var existing = s.MyFurniture.FindIndex(x => x.Id == f.Id);
            if (existing < 0)
            {
                if (Points(s.MyFurniture) + Point(f.ItemId) > PointLimit(cfg, s))
                    return new() { new PlaceFurnitureRsp { Status = StatusCode.FurnitureNumLimit } };
                var owned = s.Items.GetValueOrDefault(f.ItemId);
                var placed = s.MyFurniture.Count(x => x.ItemId == f.ItemId);
                if (owned > 0 && placed >= owned)
                    return new() { new PlaceFurnitureRsp { Status = StatusCode.FurnitureNumLimit } };
                s.MyFurniture.Add(f);
            }
            else s.MyFurniture[existing] = f;
        }
        else if (IsHome(s.SceneId))
        {
            s.OpenChannelFurniture[s.ChannelId] = f; // one per player in an open channel (replaces the previous one)
        }
        var info = Account.FurniturePb(f);
        return new()
        {
            new PlaceFurnitureRsp { Status = StatusCode.Ok, FurnitureDetailsInfo = info },
            new SceneGardenFurnitureUpdateNotice { Status = StatusCode.Ok, FurnitureInfo = info },
        };
    }

    public static List<IMessage> TakeOut(PlayerSave s, TakeOutFurnitureReq req)
    {
        uint item = 0;
        var f = s.MyFurniture.FirstOrDefault(x => x.Id == req.FurnitureId);
        if (f != null) { item = f.ItemId; s.MyFurniture.Remove(f); }
        else if (s.OpenChannelFurniture.TryGetValue(s.ChannelId, out var o) && o.Id == req.FurnitureId) { item = o.ItemId; s.OpenChannelFurniture.Remove(s.ChannelId); }
        return new()
        {
            new TakeOutFurnitureRsp { Status = StatusCode.Ok, FurnitureId = req.FurnitureId },
            new SceneGardenFurnitureRemoveNotice { Status = StatusCode.Ok, FurnitureId = req.FurnitureId, ItemId = item },
        };
    }

    public static List<IMessage> RemoveAll(PlayerSave s)
    {
        var outList = new List<IMessage> { new GardenFurnitureRemoveAllRsp { Status = StatusCode.Ok } };
        foreach (var f in s.MyFurniture)
            outList.Add(new SceneGardenFurnitureRemoveNotice { Status = StatusCode.Ok, FurnitureId = f.Id, ItemId = f.ItemId });
        s.MyFurniture.Clear();
        return outList;
    }

    public static List<IMessage> SetRoomDecor(AppConfig cfg, PlayerSave s, SetRoomDecorReq req)
    {
        if (!IsMyChannel(s, s.ChannelId))
            return new() { new SetRoomDecorRsp { Status = StatusCode.Fail } };
        s.MyRoomDecor = req.DecorList.Select(d => new DecorSave { DecorId = d.DecorId, PosId = d.PosId, ItemId = d.ItemId }).ToList();
        var n = new RoomDecorNotice { Status = StatusCode.Ok };
        n.DecorList.AddRange(Decor(cfg, s, s.ChannelId));
        return new() { new SetRoomDecorRsp { Status = StatusCode.Ok }, n };
    }
}
