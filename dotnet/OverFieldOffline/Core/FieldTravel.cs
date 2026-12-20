using System.Runtime.CompilerServices;
using System.Text.Json;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// Travel to fields that the game ships but offers no way into. PlayerNotInSceneChannelNotice makes the client enter its
/// channel again (ChangeSceneChannelReq with NotInScene); the pending destination replaces the scene of that request.
/// The save is backed up first, and the next login is always in a normal field.
/// ベハイムの世界・逆 has no mini-map, hence no warp list: its unlocked ワープストップ / ランドマーク / 異変フィールド are
/// destinations too (Points).
/// The client skips a switch to the scene it already shows, so a travel inside one scene passes through another one
/// (Pending.Via): enter it, wait for a position report from there, then ask for the second entry.
/// </summary>
public static class FieldTravel
{
    public sealed record Destination(uint Scene, string Name, Vec3 Position, Vec3 Rotation)
    {
        public override string ToString() => Name;
    }

    /// <summary>Where the player was before leaving the normal fields (field_travel_return.json).</summary>
    public sealed class ReturnPoint
    {
        public uint UserId { get; set; }
        public string Slot { get; set; } = "";
        public uint Scene { get; set; }
        public uint Channel { get; set; }
        public Vec3? Position { get; set; }
        public Vec3? Rotation { get; set; }
    }

    enum Step { WaitEntry, AtVia, WaitSecondEntry, Arriving }
    sealed class Pending(ReturnPoint point, ReturnPoint? via)
    {
        public readonly ReturnPoint Point = point;
        public readonly ReturnPoint? Via = via;
        public Step Step;
        public readonly DateTime Until = DateTime.UtcNow.AddSeconds(WaitSeconds);
    }
    sealed class State { public Pending? Request; }

    const int WaitSeconds = 90, NearCm = 1500, KeepBackups = 10;

    public static readonly Destination[] Destinations =
    {
        new(4, "ベハイムの世界・逆", new() { X = 5847, Y = 42729, Z = 628 }, new() { Y = 32763 }),
        new(1000, "舞台・音楽祭ステージ", new() { X = 605, Y = 1387, Z = 2765 }, new() { Y = 18000 }),
    };

    static readonly ConditionalWeakTable<PlayerSave, State> States = new();
    static string ReturnPath => Path.Combine(AppConfig.DataDir, "field_travel_return.json");
    static string BackupDir => Path.Combine(AppConfig.DataDir, "field_travel_backups");

    static Vec3? Copy(Vec3? p) => p == null ? null : new() { X = p.X, Y = p.Y, Z = p.Z, Dp = p.Dp };
    static Vector3? ToPb(Vec3? p) => p == null ? null : new() { X = p.X, Y = p.Y, Z = p.Z };

    /// <summary>A field reached only through this feature.</summary>
    public static bool IsHidden(uint scene) => Destinations.Any(d => d.Scene == scene);

    /// <summary>The field whose points this tool travels to (the game has no warp list there).</summary>
    public const uint PointScene = 4;

    static bool IsPoint(string kind) => kind is "spawn" or "portal" or "landmark" or "dungeon";

    /// <summary>The points of ベハイムの世界・逆 one can travel to: start, ワープストップ, ランドマーク, 異変フィールド entrances.</summary>
    public static IEnumerable<FieldMapMarker> Points => FieldMapData.ForScene(PointScene).Markers
        .Where(m => IsPoint(m.Kind))
        .OrderBy(m => m.Kind switch { "spawn" => 0, "portal" => 1, "landmark" => 2, _ => 3 }).ThenBy(m => m.Number);

    /// <summary>Why this point cannot be chosen; null = it can. All but the start work after they were unlocked, as in the game.</summary>
    public static string? PointUnavailable(PlayerSave s, FieldMapMarker p)
    {
        if (p.Scene != PointScene || !IsPoint(p.Kind)) return "移動できるのは、開始地点と、解放済みのワープストップ・ランドマーク・異変フィールドです。";
        lock (s)
            return p.Kind == "spawn" || FieldMapData.Unlocked(s, p) ? null
                : $"この{FieldMapData.KindName(p.Kind)}は未解放です。ゲーム内でその場所まで行って解放すると、移動できるようになります。";
    }

    // coordinates are in cm; one metre above the object, so that the character does not start inside it
    static Vec3 PositionOf(FieldMapMarker p) => new()
    {
        X = (int)Math.Round(p.X * 100), Y = (int)Math.Round(p.Y * 100) + (p.Kind == "spawn" ? 0 : 100), Z = (int)Math.Round(p.Z * 100),
    };

    static ReturnPoint Garden(PlayerSave s) => new()
    {
        UserId = s.UserId, Slot = SaveSlots.Active, Scene = Account.HomeScene, Channel = 100001,
        Position = new() { X = 2415, Y = -1, Z = 960 }, Rotation = new() { Y = 4436 },
    };

    static ReturnPoint? ReadReturn(PlayerSave s)
    {
        try
        {
            if (!File.Exists(ReturnPath)) return null;
            var r = JsonSerializer.Deserialize<ReturnPoint>(File.ReadAllText(ReturnPath));
            return r != null && r.UserId == s.UserId && r.Slot == SaveSlots.Active && r.Scene != 0 && !IsHidden(r.Scene) ? r : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Info("戻り先を読めないため、ガーデン・ロータへ戻します: " + e.Message);
            return null;
        }
    }

    public static bool IsPending(PlayerSave s)
    {
        lock (s)
        {
            var st = States.GetOrCreateValue(s);
            if (st.Request?.Until < DateTime.UtcNow) st.Request = null;
            return st.Request != null;
        }
    }

    public static void Cancel(PlayerSave s)
    {
        lock (s) States.GetOrCreateValue(s).Request = null;
    }

    /// <summary>On the way through the other scene: entering it must not advance quests, empty the 探索バッグ etc.</summary>
    public static bool InTransit(PlayerSave s)
    {
        lock (s) return IsPending(s) && States.GetOrCreateValue(s).Request!.Step is Step.AtVia or Step.WaitSecondEntry;
    }

    /// <summary>Why travel is not possible now; null = it is. scene 0 = back to the normal field.</summary>
    public static string? Unavailable(PlayerSave s, uint scene, FieldMapMarker? point = null)
    {
        lock (s)
        {
            if (scene != 0 && !IsHidden(scene)) return "対応する移動先がありません。";
            if (!s.TutorialDone) return "チュートリアルを終えてから移動してください。";
            if (s.DungeonId != 0) return "ダンジョンを退出してから移動してください。";
            if (IsPending(s)) return "前の移動が終わるのを待ってください。";
            if (scene == 0 && !IsHidden(s.SceneId)) return "すでに通常のフィールドにいます。";
            if (point != null) return point.Scene == scene ? PointUnavailable(s, point) : "地点とフィールドが一致しません。";
            if (scene == s.SceneId) return "すでにこのフィールドにいます。";
            return null;
        }
    }

    /// <summary>Queue the travel and return the notice that makes the client enter again.</summary>
    public static List<OutMsg> Prepare(PlayerSave s, uint scene, string snapshot, FieldMapMarker? point = null)
    {
        lock (s)
        {
            if (Unavailable(s, scene, point) is { } why) throw new InvalidOperationException(why);
            ReturnPoint to;
            if (scene == 0) to = ReadReturn(s) ?? Garden(s);
            else
            {
                var d = Destinations.Single(x => x.Scene == scene);
                to = new() { UserId = s.UserId, Slot = SaveSlots.Active, Scene = d.Scene, Channel = 1, Position = point == null ? Copy(d.Position) : PositionOf(point), Rotation = Copy(d.Rotation) };
            }
            Backup(snapshot);
            if (!IsHidden(s.SceneId))
                File.WriteAllText(ReturnPath, JsonSerializer.Serialize(new ReturnPoint
                {
                    UserId = s.UserId, Slot = SaveSlots.Active, Scene = s.SceneId, Channel = s.ChannelId, Position = Copy(s.Pos), Rotation = Copy(s.Rot),
                }));
            States.GetOrCreateValue(s).Request = new(to, to.Scene == s.SceneId ? Garden(s) : null);
            Log.Info($"フィールド移動を予約: シーン {to.Scene}{(point == null ? "" : " " + point.Label)}（ゲームの再入場待ち、最大 {WaitSeconds} 秒）");
            return new() { EnterAgain };
        }
    }

    static OutMsg EnterAgain => OutMsg.Of(new PlayerNotInSceneChannelNotice { Status = StatusCode.Ok });

    static void Backup(string snapshot)
    {
        Directory.CreateDirectory(BackupDir);
        File.WriteAllText(Path.Combine(BackupDir, $"save_{DateTime.Now:yyyyMMdd_HHmmss_fff}.json"), snapshot);
        foreach (var old in Directory.GetFiles(BackupDir, "save_*.json").OrderByDescending(x => x, StringComparer.Ordinal).Skip(KeepBackups))
            try { File.Delete(old); } catch (IOException) { }
    }

    /// <summary>Scene-change handler: a re-entry asked for by Prepare goes to the queued destination (once).</summary>
    public static bool ApplyPending(PlayerSave s, ChangeSceneChannelReq req)
    {
        lock (s)
        {
            if (!IsPending(s)) return false;
            var st = States.GetOrCreateValue(s);
            var rq = st.Request!;
            if (!req.NotInScene)
            {
                if (rq.Step != Step.WaitEntry) st.Request = null; // the player went elsewhere in the meantime
                return false;
            }
            if (rq.Step is Step.AtVia or Step.Arriving) return false;
            var first = rq.Step == Step.WaitEntry && rq.Via != null;
            var to = first ? rq.Via! : rq.Point;
            rq.Step = first ? Step.AtVia : Step.Arriving;
            req.SceneId = to.Scene;
            req.ChannelLabel = to.Channel;
            req.TargetPlayerLabel = 0;
            req.Pos = ToPb(to.Position);
            req.Rot = ToPb(to.Rotation);
            Log.Info($"フィールド移動: 再入場先をシーン {to.Scene} にしました");
            return true;
        }
    }

    /// <summary>
    /// A position report. Reports from before the switch are still under way when the scene changes: false = ignore it.
    /// The first one near the arrival point ends the travel, or at the passing scene asks for the second entry (next).
    /// </summary>
    public static bool Observe(PlayerSave s, Vec3 pos, out OutMsg? next)
    {
        next = null;
        lock (s)
        {
            if (!IsPending(s)) return true;
            var st = States.GetOrCreateValue(s);
            var rq = st.Request!;
            if (rq.Step == Step.WaitEntry) return true;
            if (rq.Step == Step.WaitSecondEntry) return false;
            if ((rq.Step == Step.AtVia ? rq.Via! : rq.Point).Position is { } at && (at.X != 0 || at.Y != 0 || at.Z != 0))
            {
                double dx = pos.X - at.X, dy = pos.Y - at.Y, dz = pos.Z - at.Z;
                if (dx * dx + dy * dy + dz * dz > (double)NearCm * NearCm) return false;
            }
            if (rq.Step == Step.AtVia) { rq.Step = Step.WaitSecondEntry; next = EnterAgain; }
            else { st.Request = null; Log.Info("フィールド移動: 到着しました"); }
            return true;
        }
    }

    /// <summary>Login: never start in a field that the game has no way out of.</summary>
    public static void RecoverOnLogin(PlayerSave s)
    {
        lock (s)
        {
            Cancel(s);
            if (!IsHidden(s.SceneId)) return;
            var r = ReadReturn(s) ?? Garden(s);
            (s.SceneId, s.ChannelId, s.Pos, s.Rot) = (r.Scene, r.Channel, Copy(r.Position), Copy(r.Rotation));
            Log.Info($"通常のフィールド（シーン {s.SceneId}）へ戻しました");
        }
    }
}
