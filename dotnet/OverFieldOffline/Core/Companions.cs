using System.Reflection;
using System.Text.Json;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// 同行キャラ: all the characters brought out (Companion), as many as wanted. One lock, one queue and one loop for all of them;
/// everything is sent from the loop, so that answers to the client always go out first.
/// </summary>
public sealed class Companions
{
    const uint BaseId = 900000001;
    public const int TickMs = 250;
    /// <summary>A seat: the chair and the place on it, where the character's feet are (cm) and where it looks. Owner: whose vehicle (Vehicle;
    /// Chair is then the owner's ID) or worn cushion it belongs to, 0 = a chair that stands there. Down: where one gets off a vehicle or a cushion.</summary>
    internal sealed record Seat(long Chair, int Index, Companion.P At, double Yaw, uint Owner = 0, bool Vehicle = false, Companion.P Down = default);

    readonly GateServer _gate;
    readonly List<Companion> _all = new();
    Companion? _last;      // brought out last: meant when none is named
    (long, int)? _userSeat;
    (uint Owner, int Index)? _userRide;               // the player sits in a companion's vehicle
    readonly Dictionary<uint, uint> _userTools = new(); // character → vehicle in use, as told by the client since it logged in
    uint _userChar;
    GateSession? _session;
    uint _groundScene;
    internal readonly object Lock = new();
    internal readonly Queue<OutMsg> Out = new();
    internal Ground? Ground { get; private set; }

    public Companions(GateServer gate) => _gate = gate;

    internal PlayerSave Save => _gate.Store.Save;
    /// <summary>The companions join the two-player actions the player starts.</summary>
    public bool AutoJoin { get; set; } = true;

    public List<Companion> All { get { lock (Lock) return _all.ToList(); } }
    internal int SlotOf(Companion c) => Math.Max(0, _all.IndexOf(c));

    /// <summary>The companion with this ID; 0: the one brought out last.</summary>
    public Companion Get(uint id = 0)
    {
        lock (Lock)
            return (id == 0 ? _last ?? _all.LastOrDefault() : _all.FirstOrDefault(c => c.Id == id))
                ?? throw new InvalidOperationException("先にキャラクターを呼び出してください。");
    }

    public object Describe(uint id = 0)
    {
        lock (Lock)
        {
            var c = id == 0 ? _last ?? _all.LastOrDefault() : _all.FirstOrDefault(x => x.Id == id);
            return new
            {
                active = c != null, id = c?.Id ?? 0, present = c?.Present ?? false, character = c?.CharId ?? 0, follow = c?.Following ?? true, auto = AutoJoin, sitting = c?.Sitting ?? false, vehicle = c?.Vehicle ?? 0, riding = c is { Sitting: true, Seat: { Vehicle: true } r } ? r.Owner : 0,
                state = c?.Status ?? "出ていません", x = c?.At.X ?? 0, y = c?.At.Y ?? 0, z = c?.At.Z ?? 0, yaw = c?.Yaw ?? 0, all = _all.Select(x => x.Id).ToArray(),
            };
        }
    }

    // ------------------------------------------------------------ from the tool
    /// <summary>Bring out one of the player's characters, dressed as chosen (CompanionLook), beside those already there.</summary>
    public uint Summon(uint charId)
    {
        var s = Save;
        lock (s)
        {
            if (s.DungeonId != 0) throw new InvalidOperationException("ダンジョンの中では呼び出せません。");
            var c = Account.SceneChar(s, charId) ?? throw new InvalidOperationException("持っていないキャラクターです。");
            c.GatherWeapon = 0; // the save has the instance of the player's own tool; for others it is the item in the hand
            c.OutfitPreset = CompanionLook.Scene(s, charId);
            lock (Lock)
            {
                uint id = BaseId;
                while (id == s.UserId || _all.Any(x => x.Id == id)) id++;
                var n = new Companion(this, id, charId, new ScenePlayer
                {
                    PlayerId = id, PlayerName = GameData.ItemName((int)charId), Team = new SceneTeam { Char1 = c },
                    Status = new ScenePlayerActionStatus(), AvatarFrame = s.AvatarFrame, PhoneCase = s.PhoneCase,
                });
                _all.Add(n); _last = n;
                n.Appear();
                Log.Info($"同行キャラ {n.Name} を呼び出しました（{_all.Count} 人）");
                return id;
            }
        }
    }

    /// <summary>Change the clothes (CompanionLook); the companions of this character show it at once (UPDATE_FASHION, as recorded for other players).</summary>
    public void Dress(uint charId, Action<PlayerSave> change)
    {
        var s = Save;
        lock (s)
        {
            change(s);
            var look = CompanionLook.Scene(s, charId);
            lock (Lock) foreach (var c in _all) if (c.CharId == charId) c.Wear(look);
        }
    }

    public void Dismiss(uint id = 0) { lock (Lock) (id == 0 ? _last ?? _all.LastOrDefault() : _all.FirstOrDefault(c => c.Id == id))?.Leave(); }
    public void DismissAll() { lock (Lock) foreach (var c in _all.ToList()) c.Leave(); }
    internal void Remove(Companion c)
    {
        _all.Remove(c);
        if (_last == c) _last = _all.LastOrDefault();
        if (_all.Count == 0) { Ground = null; _groundScene = 0; }
    }

    /// <summary>Sit down on the free seat nearest to the companion, or (near) to another companion or the player.</summary>
    public void Sit(uint id, uint? near = null)
    {
        var s = Save;
        lock (s)
        {
            var seats = Seats(s);
            lock (Lock)
            {
                var c = Get(id);
                seats.AddRange(Cushions(c));
                var from = near is not { } n ? c.At : n == s.UserId || n == 0 ? c.User : Get(n).At;
                var seat = seats.Where(x => !Taken(x, c) && x.At.To(from) <= SeatRange).OrderBy(x => x.At.To(from)).FirstOrDefault()
                    ?? throw new InvalidOperationException(near == null ? "近く（10 m 以内）に、空いている椅子がありません。" : "相手の近く（10 m 以内）に、空いている椅子がありません。");
                c.Sit(seat);
            }
        }
    }
    const double SeatRange = 1000;
    bool Taken(Seat x, Companion? but) => (x.Vehicle ? _userRide == (x.Owner, x.Index) : _userSeat == (x.Chair, x.Index))
        || _all.Any(c => c != but && c.Seat is { } o && (o.Chair, o.Index, o.Vehicle) == (x.Chair, x.Index, x.Vehicle));

    // ------------------------------------------------------------ vehicles and worn cushions
    // A vehicle belongs to the player who has it in the hand (weapon type 21). The client makes its seats (VehicleSystem.AddVehicle);
    // the seat is named by the owner's ID and its number in Car.ChairControllers, and who sits there is moved along with the vehicle.
    // A cushion (FashionChair) is an ordinary chair with the ID 100000000000 + wearer × 1000 + 22 (its place among the avatar parts);
    // once seated the client makes the sitter a child of the chair (ChairSystem.SitDownShow, at the end of the tween), so
    // the wearer carries them along like a vehicle does.
    sealed class Car { /** <summary>cm a second: 450 × (1 + 加速倍率).</summary> */ public int speed { get; set; } /** <summary>[x, y, z, heading, x and z of the place to get off] from the vehicle's origin.</summary> */ public int[][] seats { get; set; } = Array.Empty<int[]>(); }
    static readonly Lazy<Dictionary<uint, Car>> Cars = new(() =>
    {
        using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("vehicles.json")!;
        return JsonSerializer.Deserialize<Dictionary<uint, Car>>(st)!;
    });
    internal static double SpeedOf(uint vehicle) => Cars.Value.TryGetValue(vehicle, out var c) ? c.speed : 450;
    /// <summary>Seats for others.</summary>
    public static int SeatsOf(uint vehicle) => Cars.Value.TryGetValue(vehicle, out var c) ? c.seats.Length : 0;
    const long CushionBase = 100000000000; const int CushionPart = 22;

    /// <summary>The vehicles the player has.</summary>
    public static List<uint> Vehicles(PlayerSave s) { lock (s) return s.Weapons.Select(w => w.WeaponId).Where(Cars.Value.ContainsKey).Distinct().OrderBy(x => x).ToList(); }

    bool IsUser(uint owner) => owner == Save.UserId;
    uint UserVehicle => _userTools.GetValueOrDefault(_userChar);
    uint VehicleOf(uint owner) => IsUser(owner) ? UserVehicle : _all.FirstOrDefault(c => c.Id == owner)?.Vehicle ?? 0;
    /// <summary>Wears a cushion and is on foot: who sits there stays.</summary>
    bool WearsCushion(uint owner)
    {
        if (IsUser(owner)) return UserVehicle == 0 && _userRide == null && UserCushion();
        return _all.FirstOrDefault(c => c.Id == owner) is { Present: true, Leaving: false, Vehicle: 0 } o && CompanionLook.CanSit(o.Pelvis);
    }
    /// <summary>… and does not sit: somebody can sit down there (nobody ends up carrying each other).</summary>
    bool HasCushion(uint owner) => WearsCushion(owner) && (IsUser(owner) ? _userSeat == null : !_all.First(c => c.Id == owner).Sitting);
    /// <summary>The companion that carries the player: driving the vehicle or wearing the cushion they sit on.</summary>
    Companion? Carrier()
    {
        if (_userRide is { } r) return _all.FirstOrDefault(c => c.Id == r.Owner && c.Vehicle != 0);
        return _userSeat is { } x ? _all.FirstOrDefault(c => x.Item1 == CushionBase + c.Id * 1000L + CushionPart) : null;
    }
    bool UserCushion()
    {
        uint id = _userChar != 0 && Save.Characters.Any(c => c.Id == _userChar) ? _userChar : Save.Team.FirstOrDefault();
        return Save.Characters.FirstOrDefault(c => c.Id == id) is { } ch && CompanionLook.CanSit(Account.WornPreset(ch).PendPelvis);
    }
    static Companion.P Around(Companion.P at, double yaw, double x, double y, double z)
    {
        double a = yaw * Math.PI / 180;
        return new(at.X + x * Math.Cos(a) + z * Math.Sin(a), at.Y + y, at.Z - x * Math.Sin(a) + z * Math.Cos(a));
    }
    (Companion.P At, double Yaw) Where(uint owner, Companion asks) => _all.FirstOrDefault(c => c.Id == owner) is { } o ? (o.At, o.Yaw) : (asks.User, asks.UserYaw);

    /// <summary>友情の重み and サンドクッキークッション have the seat at the same place: 32 cm up, 1.19 m behind the wearer, looking back.</summary>
    Seat Cushion(uint owner, Companion asks)
    {
        var (at, yaw) = Where(owner, asks);
        return new(CushionBase + owner * 1000L + CushionPart, 0, Around(at, yaw, 0, 32, -119), (yaw + 180) % 360, owner, false, Around(at, yaw, 0, 0, -160));
    }
    IEnumerable<Seat> Cushions(Companion asks) =>
        _all.Select(c => c.Id).Append((uint)Save.UserId).Where(o => o != asks.Id && HasCushion(o)).Select(o => Cushion(o, asks)).ToList();

    Seat? CarSeat(uint owner, int index, Companion asks)
    {
        if (!Cars.Value.TryGetValue(VehicleOf(owner), out var car) || index >= car.seats.Length) return null;
        var q = car.seats[index]; var (at, yaw) = Where(owner, asks);
        return new(owner, index, Around(at, yaw, q[0], q[1], q[2]), (yaw + q[3]) % 360, owner, true, Around(at, yaw, q[4], 0, q[5]));
    }

    /// <summary>The same seat of a vehicle or a cushion where it is now; null: gone.</summary>
    internal Seat? Now(Seat x, Companion asks) => x.Vehicle ? CarSeat(x.Owner, x.Index, asks) : WearsCushion(x.Owner) ? Cushion(x.Owner, asks) : null;

    /// <summary>Get into the vehicle of the player (0) or of another companion.</summary>
    public void Ride(uint id, uint owner = 0)
    {
        var s = Save;
        lock (s) lock (Lock)
        {
            var c = Get(id);
            uint o = owner == 0 || owner == s.UserId ? (uint)s.UserId : Get(owner).Id;
            if (o == c.Id) throw new InvalidOperationException("相手には、別のキャラクターか自分を選んでください。");
            uint car = VehicleOf(o);
            if (car == 0) throw new InvalidOperationException("相手が乗り物に乗っていません。");
            if (SeatsOf(car) == 0) throw new InvalidOperationException($"「{GameData.ItemName((int)car)}」には、ほかの人が乗る席がありません。");
            var seat = Enumerable.Range(0, SeatsOf(car)).Select(i => CarSeat(o, i, c)!).FirstOrDefault(x => !Taken(x, c)) ?? throw new InvalidOperationException("空いている席がありません。");
            c.Sit(seat);
        }
    }

    /// <summary>Drive one of the player's vehicles; 0: get off.</summary>
    public void Drive(uint id, uint vehicle)
    {
        if (vehicle != 0 && !Vehicles(Save).Contains(vehicle)) throw new InvalidOperationException("持っていない乗り物です。");
        lock (Lock) Get(id).Drive(vehicle);
    }

    /// <summary>The vehicle or the cushion goes away: whoever sits there gets up first.</summary>
    internal void Empty(uint owner)
    {
        if (_userRide?.Owner == owner) _userRide = null; // the client lifts the player itself
        foreach (var c in _all) if (c.Seat is { } x && x.Owner == owner) c.LoseSeat();
    }

    // ------------------------------------------------------------ chairs
    sealed class ChairFile
    {
        /// <summary>Item of the furniture → chairs → seats [x, y, z, heading], cm and degrees from the piece's own origin.</summary>
        public Dictionary<uint, int[][][]> furniture { get; set; } = new();
        /// <summary>Field → ID of the chair → seats, in the field.</summary>
        public Dictionary<uint, Dictionary<long, int[][]>> scenes { get; set; } = new();
    }
    /// <summary>ChairController of the furniture prefabs and the fields: Seats (Position + AnimationPoint turned by RotateAngle).</summary>
    static readonly Lazy<ChairFile> Chairs = new(() =>
    {
        using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("chairs.json")!;
        return JsonSerializer.Deserialize<ChairFile>(st)!;
    });

    static List<Seat> Seats(PlayerSave s)
    {
        var r = new List<Seat>();
        if (Chairs.Value.scenes.TryGetValue(s.SceneId, out var fixedOnes))
            foreach (var (id, seats) in fixedOnes)
                for (int i = 0; i < seats.Length; i++) r.Add(new(id, i, new(seats[i][0], seats[i][1], seats[i][2]), seats[i][3]));
        foreach (var f in Garden.PlacedHere(s))
        {
            if (f.Pos == null || !Chairs.Value.furniture.TryGetValue(f.ItemId, out var chairs)) continue;
            double yaw = (f.Rot?.Y ?? 0) / 100.0, a = yaw * Math.PI / 180;
            for (int k = 0; k < chairs.Length; k++)
                for (int i = 0; i < chairs[k].Length; i++)
                {
                    var q = chairs[k][i];
                    // HomeItem.RegisterChairs: the first chair is minus the ID of the piece, the others the ID × 100 + number
                    r.Add(new(k == 0 ? -f.Id : f.Id * 100 + k, i, new(f.Pos.X + q[0] * Math.Cos(a) + q[2] * Math.Sin(a), f.Pos.Y + q[1], f.Pos.Z - q[0] * Math.Sin(a) + q[2] * Math.Cos(a)), (yaw + q[3]) % 360));
                }
        }
        return r;
    }

    // ------------------------------------------------------------ from the game
    /// <summary>The player enters a scene: the companions are already there.</summary>
    public void AddTo(SceneData d, GateSession session)
    {
        lock (Lock)
        {
            _userSeat = null; _userRide = null;
            if (_session != session) { _session = session; _userTools.Clear(); _userChar = 0; }
            foreach (var c in _all.ToList()) if (c.Leaving) Remove(c); else d.Players.Add(c.Arrive());
        }
    }

    public void OnRecord(CharacterRecorderData ch) { lock (Lock) { _userChar = ch.CharId; foreach (var c in _all) c.OnRecord(ch, Carrier() != null); } }

    /// <summary>SceneSitVehicleReq: the player gets into a companion's vehicle, or out.</summary>
    public void OnUserRide(SceneSitVehicleReq q) { lock (Lock) _userRide = q.IsSit && !IsUser(q.ChairId) ? (q.ChairId, q.SeatId) : null; }

    /// <summary>CharacterGatherWeaponUpdateReq: the player takes a tool (its instance) in the hand; with a vehicle they drive.</summary>
    public void OnUserTool(CharacterGatherWeaponUpdateReq q)
    {
        uint item = Save.Weapons.FirstOrDefault(w => w.Instance == q.WeaponId)?.WeaponId ?? 0;
        lock (Lock) { _userChar = q.CharacterId; if (Cars.Value.ContainsKey(item)) _userTools[q.CharacterId] = item; else _userTools.Remove(q.CharacterId); }
    }

    public void OnUserSit(SceneSitChairReq q) { lock (Lock) _userSeat = q.IsSit ? (q.ChairId, q.SeatId) : null; }

    /// <summary>The player plays an action: a two-player one waits for a companion, any other one ends the wait.</summary>
    public void OnUserAction(uint action)
    {
        lock (Lock)
        {
            foreach (var c in _all) c.OnUserAction();
            if (AutoJoin && Companion.IsPair(action)) Nearest()?.Join(action, false);
        }
    }

    public void OnClap(ClapReq q)
    {
        lock (Lock)
        {
            foreach (var c in _all) c.EndJoin();
            if (!q.IsCancel && AutoJoin) Nearest()?.Join(q.MovementId, true);
        }
    }

    /// <summary>Who answers the player: the nearest one that is not busy with another companion.</summary>
    Companion? Nearest() => _all.Where(c => c.Present && !c.Leaving && !c.WithOther).MinBy(c => c.At.To(c.User));

    /// <summary>MultipleActionAcceptReq: the player pressed the button of the invitation.</summary>
    public bool OnAccept(MultipleActionAcceptReq q) { lock (Lock) return _all.FirstOrDefault(c => c.Id == q.FromPlayerId)?.OnAccept(q) == true; }

    public OtherPlayerInfoRsp? Info(OtherPlayerInfoReq q) { lock (Lock) return _all.FirstOrDefault(c => c.Id == q.PlayerId)?.Info(); }

    // ------------------------------------------------------------ the loop
    public void Start(CancellationToken ct) => _ = Task.Run(async () =>
    {
        using var t = new PeriodicTimer(TimeSpan.FromMilliseconds(TickMs));
        try
        {
            while (await t.WaitForNextTickAsync(ct))
            {
                var send = new List<OutMsg>();
                lock (Lock) { Tick(); while (Out.TryDequeue(out var m)) send.Add(m); }
                if (send.Count > 0) await _gate.PushAsync(send);
            }
        }
        catch (OperationCanceledException) { }
    }, ct);

    void Tick()
    {
        if (_all.Count == 0) return;
        bool inGame; lock (_gate.Sessions) inGame = _gate.Sessions.Any(x => x.InGame);
        var n = new PlayerSceneSyncDataNotice { Status = StatusCode.Ok };
        foreach (var c in _all.ToList())
        {
            if (!inGame || Save.DungeonId != 0) { if (c.Leaving) Remove(c); else c.Vanish(); continue; }
            try { if (c.Tick() is { } d) n.Data.Add(d); }
            catch (Exception e) { Log.Error($"同行キャラ: {e}"); c.Reset(); }
        }
        // the player in a companion's vehicle or on its cushion sends no positions: they are where the companion is
        if (Carrier() is { } by) foreach (var c in _all) c.Saw(by.At, (int)(by.Yaw * 100), true, false);
        else _userRide = null;
        if (n.Data.Count > 0) Out.Enqueue(OutMsg.Of(n));
    }

    /// <summary>Heights for walking off the player's own way; read once per field in the background, without it the height stays.</summary>
    internal void LoadGround()
    {
        uint scene = Save.SceneId;
        if (_groundScene == scene) return;
        _groundScene = scene; Ground = null;
        _ = Task.Run(() =>
        {
            try { var g = new Ground(TerrainReader.Read(scene)); lock (Lock) if (_groundScene == scene) Ground = g; }
            catch (Exception e) { Log.Warn($"同行キャラ: 地形を読み取れないため、高さを変えずに移動します: {e.Message}"); }
        });
    }
}
