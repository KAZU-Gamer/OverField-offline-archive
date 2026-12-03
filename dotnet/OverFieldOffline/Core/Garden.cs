using Google.Protobuf;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// ガーデン・ロータ (scene 9999) channels:
///   * channel = own UID           -> マイチャンネル: own furniture up to the limit + own room decor
///   * channel 1..OpenChannelCount -> オープンチャンネル: an official decoration, each player may put one furniture
///   * other large numbers (another UID) -> reserved for the future room server; falls back to channel 1
/// </summary>
public static class Garden
{
    public static bool IsHome(uint sceneId) => sceneId == Account.HomeScene;

    public static uint ResolveChannel(AppConfig cfg, PlayerSave s, uint sceneId, uint requested)
    {
        if (!IsHome(sceneId)) return requested == 0 ? 1 : requested;
        if (requested == s.UserId) return s.UserId;
        if (requested >= 1 && requested <= cfg.OpenChannelCount) return requested;
        if (requested != 0) Log.Info($"チャンネル {requested} は他プレイヤーのマイチャンネル（交流サーバー未対応のためオープンチャンネル1へ）");
        return requested == 0 && s.ChannelId != 0 ? s.ChannelId : 1;
    }

    public static bool IsMyChannel(PlayerSave s, uint channel) => channel == s.UserId;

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
        var before = Commerce.Offset(s);
        var theme = IsHome(s.SceneId) && !IsMyChannel(s, s.ChannelId) ? ThemeFor(cfg, s.ChannelId) : null;
        s.ChannelClockOffsetMs = theme == null ? null : (long)(theme.At - DateTime.Now).TotalMilliseconds;
        if (theme != null) Log.Info($"チャンネル {s.ChannelId}: イベント装飾「{theme.Label}」（{theme.At:yyyy-MM-dd HH:mm} の状態）");
        return Math.Abs(Commerce.Offset(s) - before) > 60_000;
    }

    /// <summary>Official decorations assigned to open channel n (config OpenChannelDecor, default: n-th RoomDecor).</summary>
    public static IEnumerable<RoomDecorData> OfficialDecor(AppConfig cfg, uint channel)
    {
        List<int> ids;
        if (cfg.OpenChannelDecor.TryGetValue(channel.ToString(), out var conf)) ids = conf;
        else
        {
            var all = GameData.RoomDecors.Select(d => d.ID).ToList();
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

    public static IEnumerable<RoomDecorData> Decor(AppConfig cfg, PlayerSave s, uint channel) =>
        IsMyChannel(s, channel)
            ? s.MyRoomDecor.Select(d => new RoomDecorData { DecorId = d.DecorId, PosId = d.PosId, ItemId = d.ItemId })
            : OfficialDecor(cfg, channel);

    static uint Points(uint itemId) => GameData.HomeItems.TryGetValue((int)itemId, out var h) ? (uint)Math.Max(1, h.HomeItemPointNum) : 1;

    public static SceneGardenData GardenData(PlayerSave s, uint channel, string name)
    {
        var g = new SceneGardenData { GardenName = IsMyChannel(s, channel) ? name : "" };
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
            SceneId = s.SceneId, ChannelId = s.ChannelId, ChannelLabel = s.ChannelId,
            TodTime = Handlers.TodTime, SoccerPosition = new SoccerPosition(),
        };
        d.Players.Add(Account.ScenePlayerOf(s, name));
        Field.FillScene(s, d);
        if (IsHome(s.SceneId))
        {
            d.SceneGardenData = GardenData(s, s.ChannelId, name);
            d.RoomDecorList.AddRange(Decor(cfg, s, s.ChannelId));
        }
        return new SceneDataNotice { Status = StatusCode.Ok, Data = d };
    }

    public static GardenBaseInfo BaseInfo(AppConfig cfg, PlayerSave s) => new()
    {
        FurnitureNum = (uint)s.MyFurniture.Count, FurnitureLimitNum = cfg.FurnitureLimit, IsOpen = true,
    };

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
                if (s.MyFurniture.Count >= cfg.FurnitureLimit)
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
