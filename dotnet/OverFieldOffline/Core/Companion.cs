using Pb;
using Protocol_ = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// 同行キャラ: one character beside the player (all of them: Companions), for the two-player actions (ハグ, 握手, ハイタッチ ...). To the client it is
/// another player of the channel, so nothing in the game is changed. What the messages look like was read from the recordings
/// of 2026-12 (appearing, walking, actions, the invitation to a two-player action) and from the client's handlers:
///   * ServerSceneSyncDataNotice ENTER / LEAVE: PlayerSystem.OnServerSceneSyncDataCallback.
///   * PlayerSceneSyncDataNotice: positions in cm, headings in 1/100 degree, two samples every quarter of a second; a sample
///     without movement is "static". animeInputSpeed 4.5 running, 6.3 dashing.
///   * SendActionNotice: an action of another player; endTime and multipleNeedCount 2 make it an invitation
///     (MultiplayerActionSystem.OnSendActionNotice shows the button; 60 s, GlobalConfig MultiplayerExpressionTimeout).
///   * animeIsLooping: true for as long as a repeating animation lasts (UnitAnimancerLoopState leaves it as soon as the flag is
///     false): repeating actions, the pose of an invitation, and the two-player actions that go on until the player stops.
///   * SendMultipleActionCompleteNotice: both take part. The client places the one who joins (RequesterPlayDistance) and plays
///     both animations; actionPlayerIds has to list both, the one who started included.
///   * SceneSitChairRsp with another player's ID: ChairSystem.UpdateByPushChairStateCallback seats them (and lifts them again);
///     a sitting player sends no samples.
///   * SceneSitVehicleRsp: the same for the seats of a vehicle; the client moves whoever sits there along with it.
///   * A player's own vehicle: UPDATE_EQUIP with vehicleItemId and the vehicle as gatherWeapon; without them they have got off. While
///     driving, animeInputSpeed is 4.5 × (1 + 加速倍率 of the vehicle).
/// </summary>
public sealed class Companion
{
    public sealed record Act(uint ActionId, string Name) { public override string ToString() => Name; }
    sealed record Pair(uint ActionId, string Name, double Distance, bool Repeats);
    enum Step { Join, Invite, Waiting, Held, Sit }
    /// <summary>A two-player action under way. Join: the player started it; Invite: walking up to the player first; Waiting: for the player's answer.
    /// With: the other companion instead of the player (Held: that one, standing still). Sit: on the way to a seat.</summary>
    sealed class Job { public Step Step; public uint Action; public bool Clap; public DateTime At, Until; public P User; public Companion? With; public Companions.Seat? Seat; }
    internal readonly record struct P(double X, double Y, double Z)
    {
        public double Flat(P o) => Math.Sqrt((X - o.X) * (X - o.X) + (Z - o.Z) * (Z - o.Z));
        public double To(P o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y) + (Z - o.Z) * (Z - o.Z));
    }
    readonly record struct Node(P At, bool Grounded, bool Gliding);

    const int TickMs = Companions.TickMs, KeepNodes = 4000;
    const double Near = 150, Far = 230, Apart = 3000, ApartOther = 1000, Run = 450, Dash = 630;
    /// <summary>二輪舞: both have to drive a one-wheeled vehicle; left out.</summary>
    const uint VehicleAct = 11000;

    /// <summary>
    /// The repeating actions of one character, in seconds: the opening animation (clip length / speed) plus the time after which
    /// the game ends the repetition, from the action's prefabs (ActionPlayer / ClipModule); 0 = goes on until the next move.
    /// </summary>
    static readonly Dictionary<uint, double> Loops = new()
    {
        [1030] = 0, [3055] = 5.53, [3060] = 8.67, [3065] = 6.25, [3070] = 8.07, [3080] = 5.12, [3085] = 5.97, [3090] = 6.97, [3100] = 6.32,
        [3105] = 4.80, [3110] = 5.00, [3120] = 5.61, [3125] = 4.97, [3130] = 4.94, [3135] = 6.67, [3140] = 3.62, [3145] = 4.35, [3150] = 7.20,
        [3155] = 8.27, [3160] = 5.85, [3175] = 9.70, [3185] = 5.10, [3190] = 5.92, [3195] = 5.00, [3200] = 5.47, [3205] = 4.00, [3210] = 4.80,
        [3215] = 5.90, [3255] = 0, [3275] = 0, [3280] = 0, [3285] = 0, [3290] = 0, [3295] = 0, [3300] = 0, [3310] = 0, [3315] = 0, [4500] = 0,
    };
    /// <summary>In the table, but the installed game (2026-11-25) has no animation for them: いやいや, 配信スタート, 花の舞.</summary>
    static readonly HashSet<uint> NoAnimation = new() { 3305, 4520, 4525 };
    /// <summary>石投げ: 1030 only takes aim, 1031 throws. The time between is our own.</summary>
    const uint Aim = 1030, Throw = 1031;
    const double AimSeconds = 2.5;

    static readonly Lazy<(List<Act> Solo, Dictionary<uint, Pair> Pairs)> Table = new(() =>
    {
        var t = GameData.LoadTable<Protocol_.AllExpressionDatas>("Expression");
        var multi = t.MultiplayerExpression.Datas.ToDictionary(m => m.ID, m => m);
        var solo = new List<Act>(); var pairs = new Dictionary<uint, Pair>();
        foreach (var e in t.Expression.Datas)
        {
            if (e.ExpressionGroupInfo.FirstOrDefault() is not { } g || !GameData.ExpressionNames.TryGetValue((uint)e.ID, out var name)) continue;
            if (multi.TryGetValue(g.MultiplayerID, out var d)) { if (g.ActionID != VehicleAct) pairs[(uint)g.ActionID] = new((uint)g.ActionID, name, d.RequesterPlayDistance * 100.0, d.NewMultiplayerExpressionType == 1); }
            else if (!NoAnimation.Contains((uint)g.ActionID)) solo.Add(new((uint)g.ActionID, name));
        }
        return (solo, pairs);
    });
    /// <summary>Actions of one character.</summary>
    public static IReadOnlyList<Act> Solo => Table.Value.Solo;
    /// <summary>Actions of two characters.</summary>
    public static IReadOnlyList<Act> Pairs => Table.Value.Pairs.Values.Select(x => new Act(x.ActionId, x.Name)).ToList();

    /// <summary>The next in line stops this much further from the player; after a row of ten the next row begins.</summary>
    const double Gap = 70;
    /// <summary>Getting up takes the client about a second (recorded: the first sample 0.8 to 1.4 s later).</summary>
    const double GetUpSeconds = 1.2;

    readonly Companions _g;
    readonly object _l;
    readonly Queue<OutMsg> _out;
    readonly List<Node> _trail = new(); // where the player went since the companion was last beside them
    readonly ScenePlayer _player;
    readonly uint _char;
    bool _present;   // the client is in a field and shows the companion
    P _pos, _user;
    double _yaw, _userYaw;
    bool _follow = true, _acting, _walking, _moved, _come;
    P? _goal;
    DateTime _loop, _throw, _together; // a repeating animation lasts until; the stone is thrown at; from when on a shared one ends with the player's
    bool _userLoop;                    // the player's own character is in a repeating animation
    Job? _job;
    Companion? _mate;                  // the other companion in a shared animation that goes on
    Companions.Seat? _seat; P _stood, _satBy; // sitting there; where it stood before, and where the player was
    DateTime _up; Action? _then;       // getting up until; what comes after that
    bool _leaving;
    uint _vehicle;                     // the vehicle it drives
    (int Forward, int Turn, bool Run) _steer; DateTime _steerUntil;

    internal Companion(Companions g, uint id, uint charId, ScenePlayer player) { _g = g; _l = g.Lock; _out = g.Out; Id = id; _char = charId; _player = player; }

    PlayerSave Save => _g.Save;
    Ground? _ground => _g.Ground;
    public uint Id { get; }
    static DateTime Now => DateTime.UtcNow;

    public string Name => _player.PlayerName;
    public bool Following { get { lock (_l) return _follow; } }
    public uint CharId => _char;
    public bool Sitting { get { lock (_l) return _seat != null; } }
    internal bool Present => _present;
    internal bool Leaving => _leaving;
    internal bool WithOther => _job is { With: not null } or { Step: Step.Held };
    internal P At => _pos;
    internal P User => _user;
    internal double Yaw => _yaw;
    internal double UserYaw => _userYaw;
    /// <summary>The vehicle it drives, 0 = on foot.</summary>
    public uint Vehicle => _vehicle;
    internal uint Pelvis => _player.Team.Char1.OutfitPreset?.PendPelvis ?? 0;
    /// <summary>The seat it sits on or is walking to.</summary>
    internal Companions.Seat? Seat => _seat ?? _job?.Seat;
    internal static bool IsPair(uint action) => Table.Value.Pairs.ContainsKey(action);

    public string Status { get { lock (_l) return StateText(); } }
    string StateText() => !_present ? "画面の切り替わりを待っています（ダンジョンには入れません）"
        : _job is { With: { } w } ? $"「{NameOf(_job.Action)}」を {w.Name} とします"
        : _job is { Step: Step.Held } ? "相手を待っています"
        : _job is { Step: Step.Sit } sit ? sit.Seat!.Vehicle ? "乗り物に向かっています" : "椅子に向かっています"
        : _job is { Step: Step.Waiting } j ? $"「{NameOf(j.Action)}」に誘っています。ゲーム内に出るボタンで参加します（あと {Math.Max(0, (int)(j.Until - Now).TotalSeconds)} 秒）"
        : _job != null ? $"「{NameOf(_job.Action)}」のために近づいています"
        : _seat != null ? _seat.Vehicle ? "乗り物に乗せてもらっています" : "椅子に座っています"
        : (_vehicle != 0 ? $"「{GameData.ItemName((int)_vehicle)}」を運転中: " : "") + (Now < _steerUntil ? "操作しています"
        : _walking ? "移動しています" : _follow ? "ついていきます" : "その場にいます");
    static string NameOf(uint action) => Table.Value.Pairs.TryGetValue(action, out var p) ? p.Name : action.ToString();

    // ------------------------------------------------------------ from the tool
    /// <summary>Appear beside the player.</summary>
    internal void Appear()
    {
        if (Save.Pos is { } at) _user = new(at.X, at.Y, at.Z);
        _userYaw = (Save.Rot?.Y ?? 0) / 100.0;
        Beside(); _present = true; Enter();
    }

    internal void Wear(SceneCharacterOutfitPreset look)
    {
        if (Pelvis != look.PendPelvis && _vehicle == 0) _g.Empty(Id); // somebody may sit on the cushion that goes
        _player.Team.Char1.OutfitPreset = look.Clone();
        if (_present) Queue(SceneActionType.UpdateFashion, new ScenePlayer { Team = new SceneTeam { Char1 = new SceneCharacter { CharId = _char, OutfitPreset = look.Clone() } } });
    }

    /// <summary>Go away; from a chair only after getting up, so that the seat is free again.</summary>
    internal void Leave()
    {
        if (_leaving) return;
        if (_present && (_seat != null || Now < _up)) { StandUp(); _then = null; _leaving = true; return; }
        Gone();
    }
    void Gone()
    {
        _g.Empty(Id);
        if (_present) Queue(SceneActionType.Leave);
        Reset(); _g.Remove(this);
    }

    /// <summary>on: come along; off: stay (sitting, too).</summary>
    public void SetFollow(bool on) { lock (_l) { Need(); if (on) StandUp(); _goal = null; Cancel(); _acting = false; _follow = on; } }

    /// <summary>Walk up to the player once.</summary>
    public void Come() { lock (_l) { Need(); StandUp(); _goal = null; Cancel(); _acting = false; _come = true; } }

    /// <summary>Walk straight on; the direction is seen from the player (0 ahead, 90 right, 180 back, 270 left).</summary>
    public void Move(uint degrees, uint cm)
    {
        lock (_l)
        {
            Need(); StandUp(); Cancel(); _g.LoadGround();
            _acting = false; _follow = false; _come = false;
            double a = (_userYaw + degrees) * Math.PI / 180; var from = _goal is { } g && g.Flat(_pos) < 1000 ? g : _pos;
            _goal = new(from.X + Math.Sin(a) * Math.Min(cm, 2000u), _pos.Y, from.Z + Math.Cos(a) * Math.Min(cm, 2000u));
        }
    }

    /// <summary>Turn on the spot; 360 and more: towards the player.</summary>
    public void Turn(uint degrees)
    {
        lock (_l) { Need(); if (_seat != null) return; _yaw = degrees >= 360 ? Heading(_pos, _user) : (_yaw + degrees) % 360; _moved = true; }
    }

    /// <summary>Direct control: forward 1 / back -1 (turns round), turn 1 right / -1 left. Holds for a moment, so it has to be repeated while a key is down.</summary>
    public void Steer(int forward, int turn, bool run)
    {
        lock (_l)
        {
            Need();
            if (forward == 0 && turn == 0) { _steer = default; _steerUntil = default; return; }
            bool on = Now < _steerUntil;
            StandUp(); Cancel(); _goal = null; _g.LoadGround();
            _acting = _follow = _come = false;
            if (forward < 0 && !(on && _steer.Forward < 0)) _yaw = (_yaw + 180) % 360;
            _steer = (Math.Sign(forward), Math.Sign(turn), run); _steerUntil = Now.AddMilliseconds(SteerMs);
        }
    }
    const int SteerMs = 700;
    const double TurnSpeed = 150; // degrees a second, our own

    /// <summary>Take a vehicle and drive, or (0) get off. It walks, follows and is steered as on foot, at the speed of the vehicle.</summary>
    internal void Drive(uint vehicle)
    {
        Need();
        if (vehicle == _vehicle) return;
        if (vehicle == 0) { Cancel(); _goal = null; Dismount(); return; }
        StandUp();
        void Mount()
        {
            Cancel(); _goal = null; _come = _acting = false; Repeat(null);
            _g.Empty(Id);
            _vehicle = vehicle; Equip();
        }
        if (Now < _up) _then = Mount; else Mount();
    }
    void Dismount()
    {
        if (_vehicle == 0) return;
        _g.Empty(Id);
        _vehicle = 0; Equip();
        if (_up < Now.AddSeconds(OffSeconds)) _up = Now.AddSeconds(OffSeconds);
    }
    /// <summary>From getting off a vehicle to the next thing it does; our own.</summary>
    const double OffSeconds = 0.6;

    /// <summary>What it has in the hand; the same is in the player data when it enters.</summary>
    void Equip()
    {
        var c = _player.Team.Char1;
        c.GatherWeapon = _player.VehicleItemId = _vehicle;
        if (_present) Queue(SceneActionType.UpdateEquip, new ScenePlayer { VehicleItemId = _vehicle, Team = new SceneTeam { Char1 = new SceneCharacter { CharId = _char, GatherWeapon = _vehicle, WeaponId = c.WeaponId } } });
    }

    /// <summary>The vehicle or the cushion under it goes, or it was on the way there.</summary>
    internal void LoseSeat() { if (_seat != null) StandUp(); else if (_job is { Step: Step.Sit }) { _job = null; _goal = null; } }

    /// <summary>Walk to the seat and sit down.</summary>
    internal void Sit(Companions.Seat seat)
    {
        Need();
        if (_seat != null && (_seat.Chair, _seat.Index, _seat.Vehicle) == (seat.Chair, seat.Index, seat.Vehicle)) return;
        Rise(() =>
        {
            Cancel(); _g.LoadGround();
            _come = _acting = false;
            _job = new Job { Step = Step.Sit, Seat = seat, At = Now, Until = Now.AddSeconds(5) };
            _goal = seat.At;
        });
    }

    /// <summary>End what it is doing: a repeating action, an invitation, sitting, driving.</summary>
    public void Stop() { lock (_l) { Need(); StandUp(); Dismount(); Cancel(); _goal = null; Repeat(null); } }

    void SitDown(Companions.Seat seat)
    {
        _job = null; _goal = null; Repeat(null); _walking = _moved = false; _trail.Clear();
        _seat = seat; _stood = _pos; _satBy = _user; _pos = seat.At; _yaw = seat.Yaw; _acting = true;
        Chair(seat, true);
    }
    void StandUp()
    {
        if (_seat is not { } s) return;
        Chair(s, false);
        _pos = s.Owner != 0 ? s.Down : _stood; _moved = true; _acting = false; _trail.Clear();
        _seat = null; _up = Now.AddSeconds(GetUpSeconds);
    }
    void Chair(Companions.Seat s, bool sit) => _out.Enqueue(s.Vehicle
        ? OutMsg.Of(new SceneSitVehicleRsp { Status = StatusCode.Ok, PlayerId = Id, ChairId = s.Owner, SeatId = s.Index, IsSit = sit })
        : OutMsg.Of(new SceneSitChairRsp { Status = StatusCode.Ok, PlayerId = Id, ChairId = s.Chair, SeatId = s.Index, IsSit = sit }));

    /// <summary>Do this standing on its feet: at once, or after getting up or off.</summary>
    void Rise(Action then) { StandUp(); Dismount(); if (Now < _up) _then = then; else then(); }

    public void Emote(uint action)
    {
        if (Solo.All(a => a.ActionId != action)) throw new InvalidOperationException("使えないエモートです。");
        lock (_l)
        {
            Need();
            Rise(() =>
            {
                Cancel();
                _goal = null; _come = false; _acting = true;
                Stand(); Repeat(Loops.TryGetValue(action, out var s) ? s : null);
                if (action == Aim) _throw = Now.AddSeconds(AimSeconds);
                Play(action);
            });
        }
    }

    void Play(uint action) => _out.Enqueue(OutMsg.Of(new SendActionNotice { Status = StatusCode.Ok, ActionId = action, FromPlayerId = Id, FromPlayerName = Name }));

    /// <summary>The animation from now on: seconds it repeats, 0 = until something else happens, null = it plays once.</summary>
    void Repeat(double? seconds)
    {
        _throw = _together = default;
        if (_mate is { } m) { _mate = null; if (m._mate == this) { m._mate = null; m.Repeat(null); } }
        _loop = seconds switch { null => default, 0 => DateTime.MaxValue, { } s => Now.AddSeconds(s) };
    }

    /// <summary>The companion starts a two-player action; the player joins with the button in the game, another companion by itself.</summary>
    public void Invite(uint action, Companion? with = null)
    {
        if (!Table.Value.Pairs.ContainsKey(action)) throw new InvalidOperationException("使えないエモートです。");
        lock (_l)
        {
            Need(); with?.Need();
            if (with == this) throw new InvalidOperationException("相手には、別のキャラクターを選んでください。");
            Rise(() =>
            {
                Cancel();
                _goal = null; _come = false; _acting = with != null;
                _job = new Job { Step = Step.Invite, Action = action, At = Now, Until = Now.AddSeconds(30), With = with };
                if (with == null) return;
                _g.LoadGround();
                with.StandUp(); with.Dismount(); with._then = null; with.Cancel(); with._goal = null; with._come = false; with._acting = true; with.Stand(); with.Repeat(null);
                with._job = new Job { Step = Step.Held, Until = Now.AddSeconds(30), With = null };
            });
        }
    }

    void Need()
    {
        if (_leaving) throw new InvalidOperationException("帰るところです。");
        if (!_present) throw new InvalidOperationException("ゲームの画面の切り替わりを待ってください（ダンジョンの中では使えません）。");
    }

    // ------------------------------------------------------------ from the game
    /// <summary>The player enters a scene: the companion is already there.</summary>
    internal ScenePlayer Arrive()
    {
        Reset(); _present = false; // until the first position from the new scene
        if (Save.Pos is { } at) _user = new(at.X, at.Y, at.Z);
        _userYaw = (Save.Rot?.Y ?? 0) / 100.0;
        Beside(); Place();
        return _player.Clone();
    }

    internal void OnRecord(CharacterRecorderData ch, bool carried)
    {
        _present = true;
        if (carried) return;
        if (ch.DataLst.LastOrDefault() is { } now) _userLoop = now.AnimeIsLooping;
        foreach (var q in ch.DataLst)
            if (!q.IsStatic && q.Pos is { } p && (p.X != 0 || p.Z != 0)) Saw(new(p.X, p.Y, p.Z), q.Rot?.Y, q.AnimeIsGrounded, q.AnimeIsGliding);
        if (ch.Pos is { } e && (e.X != 0 || e.Z != 0)) Saw(new(e.X, e.Y, e.Z), ch.Rot?.Y, true, false);
    }

    internal void Saw(P p, int? yaw, bool grounded, bool gliding)
    {
        _user = p;
        if (yaw is { } y) _userYaw = y / 100.0;
        if (_trail.Count > 0 && _trail[^1].At.To(p) < 20) return;
        if (_trail.Count >= KeepNodes) _trail.Clear();
        _trail.Add(new(p, grounded, gliding));
    }

    /// <summary>The player plays another action, or (0) lets go.</summary>
    internal void OnUserAction() { if (!_present) return; EndJoin(); if (_together != default) Repeat(null); }
    internal void EndJoin() { if (_job is { Step: Step.Join }) _job = null; }

    internal void Join(uint action, bool clap)
    {
        StandUp(); Dismount(); _then = null;
        _goal = null; _come = false; _acting = false;
        _job = new Job { Step = Step.Join, Action = action, Clap = clap, At = Now.AddMilliseconds(1000), Until = Now.AddSeconds(Timeout), User = _user };
    }

    /// <summary>MultipleActionAcceptReq: the player pressed the button of the invitation.</summary>
    internal bool OnAccept(MultipleActionAcceptReq q)
    {
        if (!_present || _job is not { Step: Step.Waiting, With: null } j || j.Action != q.ActionId || Now > j.Until) return false;
        Complete(j, Id);
        return true;
    }

    internal OtherPlayerInfoRsp Info() => new()
    {
        Status = StatusCode.Ok,
        OtherInfo = new PlayerBriefInfo
        {
            PlayerId = Id, PlayerLabel = Id, NickName = Name, Level = Save.Level, Head = Save.Head ?? 0, IsOnline = true,
            CharacterId = _char, AvatarFrame = _player.AvatarFrame, PhoneCase = _player.PhoneCase, LastLoginTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        },
    };

    // ------------------------------------------------------------ the loop
    internal void Vanish() { _present = false; Reset(); }

    /// <summary>The samples of this quarter of a second; none while it sits or gets up.</summary>
    internal SceneSyncData? Tick()
    {
        if (!_present) return null;
        if (_seat is { } st)
        {
            if (st.Owner != 0)
            {
                // the vehicle, or the wearer of the cushion, carries it along
                if (_g.Now(st, this) is { } now) { _seat = now; _pos = now.At; _yaw = now.Yaw; } else StandUp();
                return null;
            }
            if (_follow && _user.Flat(_satBy) > 350 && _pos.Flat(_user) > MyNear + 200) StandUp();
            return null;
        }
        if (Now < _up) return null;
        if (_leaving) { Gone(); return null; }
        if (_then is { } then) { _then = null; then(); }

        // too far to walk (a warp): appear beside the player again
        bool wants = _follow || _come || _job is { Step: Step.Join } or { Step: Step.Invite, With: null };
        if (wants && !WithOther && _goal == null && _pos.To(_user) > Apart)
        {
            _g.Empty(Id);
            Queue(SceneActionType.Leave);
            _trail.Clear(); Beside(); Enter();
        }
        if (_job != null) StepJob();
        if (_seat != null) return null;
        if (_throw != default && Now >= _throw) { Repeat(null); Play(Throw); }
        if (_together != default && Now >= _together && !_userLoop) Repeat(null);
        // after an action it stays until the player walks off
        if (_acting && _follow && _job == null && _pos.Flat(_user) > MyNear + 200) _acting = false;

        var before = _pos; double yaw = _yaw;
        var frames = new List<SyncRecorderProperty>();
        for (int i = 0; i < 2; i++) frames.Add(Advance(TickMs / 2000.0));
        var c = new CharacterRecorderData { CharId = _char };
        c.DataLst.AddRange(frames);
        if (before != _pos || yaw != _yaw || frames.Any(f => !f.IsStatic)) { c.Pos = Pb3(_pos); c.Rot = Rot(); }
        var data = new PlayerRecorderData { Ping = 60 }; data.CharRecorderDataLst.Add(c);
        var d = new SceneSyncData { PlayerId = Id }; d.Data.Add(data);
        return d;
    }

    double MyNear => Near + Gap * (_g.SlotOf(this) % 10) + (_vehicle != 0 ? 150 : 0); // a vehicle is bigger
    double RunSpeed => _vehicle != 0 ? Companions.SpeedOf(_vehicle) : Run;
    double DashSpeed => _vehicle != 0 ? RunSpeed : Dash;

    void StepJob()
    {
        var j = _job!;
        if (j.Step == Step.Held) { if (Now > j.Until) _job = null; return; }
        if (j.Step == Step.Sit)
        {
            if (j.Seat!.Owner != 0) // it may have moved
            {
                if (_g.Now(j.Seat, this) is not { } now) { _job = null; _goal = null; return; }
                j.Seat = now; if (_goal != null) _goal = now.At;
            }
            if (_goal != null && Now < j.Until && _pos.Flat(j.Seat!.At) > (j.Seat.Vehicle ? 200 : 90)) return;
            SitDown(j.Seat!); return;
        }
        if (j.With != null) { StepWith(j, j.With); return; }
        if (j.Step == Step.Waiting) { if (Now > j.Until) Cancel(); return; }
        if (Now > j.Until || (j.Step == Step.Join && j.User.Flat(_user) > 60)) { _job = null; return; } // given up, or the player walked off
        if (Now < j.At || _pos.Flat(_user) > Near + 20) return;
        Stand();
        if (j.Step == Step.Join) { Complete(j, Save.UserId); return; }
        _yaw = Heading(_pos, _user); _moved = true;
        j.Until = Now.AddSeconds(Timeout);
        SendInvite(j);
    }

    /// <summary>With another companion: walk up to it, invite, and a moment later it joins (as two players would).</summary>
    void StepWith(Job j, Companion w)
    {
        if (Now > j.Until || !w._present || w._leaving || w._job is not { Step: Step.Held }) { if (w._job is { Step: Step.Held }) w._job = null; Cancel(); return; }
        if (j.Step == Step.Waiting) { if (Now >= j.At) { w._job = null; Complete(j, Id); } return; }
        if (Now < w._up) return;
        if (_pos.To(w._pos) > ApartOther)
        {
            _g.Empty(Id);
            Queue(SceneActionType.Leave);
            _goal = null; _walking = _moved = false; _trail.Clear();
            double a = w._yaw * Math.PI / 180;
            _pos = new(w._pos.X + Math.Sin(a) * 130, w._pos.Y, w._pos.Z + Math.Cos(a) * 130); Enter();
        }
        if (_pos.Flat(w._pos) > Near + 20) { _goal = w._pos; return; }
        _goal = null; Stand();
        _yaw = Heading(_pos, w._pos); w._yaw = Heading(w._pos, _pos); _moved = w._moved = true;
        j.At = Now.AddMilliseconds(1500);
        SendInvite(j);
    }

    void SendInvite(Job j)
    {
        j.Step = Step.Waiting;
        Repeat(0);
        _out.Enqueue(OutMsg.Of(new SendActionNotice
        {
            Status = StatusCode.Ok, ActionId = j.Action, FromPlayerId = Id, FromPlayerName = Name, MultipleNeedCount = 2,
            // the client compares it with its own clock (DateTimeUtils), which follows the period chosen in the tool
            EndTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Timeout + Commerce.OffsetSeconds(Save),
        }));
    }

    /// <summary>GlobalConfig MultiplayerExpressionTimeout.</summary>
    static int Timeout => (int)Life.ConfigInt("MultiplayerExpressionTimeout", 60);

    /// <summary>Both take part: the client moves the one who joins and plays the two animations.</summary>
    void Complete(Job j, uint starter)
    {
        uint other = starter != Id ? Id : j.With?.Id ?? Save.UserId;
        if (j.Clap)
        {
            var c = new ClapResultNotice { Status = StatusCode.Ok, MovementId = j.Action };
            c.MatchedPlayerIdLst.Add(starter); c.MatchedPlayerIdLst.Add(other);
            _out.Enqueue(OutMsg.Of(c));
        }
        else
        {
            var n = new SendMultipleActionCompleteNotice { Status = StatusCode.Ok, ActionId = j.Action, FromPlayerId = starter };
            n.ActionPlayerIds.Add(starter); n.ActionPlayerIds.Add(other);
            _out.Enqueue(OutMsg.Of(n));
            // where the client puts the one who joins, when it is a companion
            if (Table.Value.Pairs.TryGetValue(j.Action, out var p)) { if (starter != Id) Join(_user, p); else j.With?.Join(_pos, p); }
        }
        _job = null; _acting = true; _moved = false; _trail.Clear();
        Repeat(null);
        // 顔をこする II, 手をつないでくるくる: until the player stops. The player's own flag comes back within a second or so
        bool on = !j.Clap && Table.Value.Pairs.TryGetValue(j.Action, out var pair) && pair.Repeats;
        if (j.With is { } w) // two companions: until one of them does something else
        {
            w._acting = true; w._moved = false; w._trail.Clear(); w.Repeat(null);
            if (on) { Repeat(0); w.Repeat(0); _mate = w; w._mate = this; }
        }
        else if (on) { Repeat(0); _together = Now.AddSeconds(2); }
        Log.Info($"2 人のエモート: {NameOf(j.Action)}");
    }

    /// <summary>Beside the one who started, face to face.</summary>
    void Join(P starter, Pair p)
    {
        double a = Heading(starter, _pos) * Math.PI / 180;
        _pos = new(starter.X + Math.Sin(a) * p.Distance, starter.Y, starter.Z + Math.Cos(a) * p.Distance);
        _yaw = Heading(_pos, starter);
    }

    /// <summary>One sample (an eighth of a second) of walking or standing.</summary>
    SyncRecorderProperty Advance(double dt)
    {
        P? target = null; bool grounded = true, gliding = false, free = false;
        double left = 0;
        if (Now < _steerUntil)
        {
            if (_steer.Turn != 0) { _yaw = (_yaw + _steer.Turn * TurnSpeed * dt + 360) % 360; _moved = true; }
            if (_steer.Forward == 0) return Rest();
            double v = _steer.Run ? DashSpeed : RunSpeed, a = _yaw * Math.PI / 180, nx = _pos.X + Math.Sin(a) * v * dt, nz = _pos.Z + Math.Cos(a) * v * dt;
            // where the ground is known, it does not walk off it
            if (_ground is { } ground) { if (ground.Height(nx, nz, _pos.Y) is not { } h) return Rest(); _pos = new(nx, h, nz); }
            else _pos = new(nx, _pos.Y, nz);
            return Walk(v, true, false);
        }
        if (_goal is { } g)
        {
            if (_pos.Flat(g) < 5) _goal = null;
            else { target = g; left = _pos.Flat(g); free = true; }
        }
        else if (!_acting && (_follow || _come || _job is { Step: Step.Join or Step.Invite }) && _job is not ({ Step: Step.Waiting or Step.Held or Step.Sit } or { With: not null }))
        {
            // in reach of a few steps: straight; else along the player's own way, which is walkable
            if (_pos.Flat(_user) < 400 && Math.Abs(_pos.Y - _user.Y) < 60) _trail.Clear();
            while (_trail.Count > 0 && _pos.To(_trail[0].At) < 10) _trail.RemoveAt(0);
            double direct = _pos.Flat(_user), near = _come || _job != null ? Near : MyNear;
            if (direct > (_walking || _come || _job != null ? near : near + Far - Near))
            {
                target = _trail.Count > 0 ? _trail[0].At : _user;
                (grounded, gliding) = _trail.Count > 0 ? (_trail[0].Grounded, _trail[0].Gliding) : (true, false);
                left = Math.Max(direct - near, 0) + 1;
            }
            else _come = false;
        }
        if (target is not { } to) return Rest();

        double speed = left > 700 ? DashSpeed : RunSpeed;
        if (left > 1500) speed = DashSpeed * 1.5;
        double step = speed * dt, flat = _pos.Flat(to);
        if (_trail.Count == 0 && !free) step = Math.Min(step, left);
        while (step > 0 && _trail.Count > 1 && !free && _pos.To(_trail[0].At) <= step) { step -= _pos.To(_trail[0].At); _pos = _trail[0].At; _trail.RemoveAt(0); to = _trail[0].At; flat = _pos.Flat(to); }
        double len = Math.Max(flat, free || _trail.Count == 0 ? 0 : _pos.To(to)), f = len < 1e-6 ? 1 : Math.Min(1, step / len);
        if (flat > 1) _yaw = Heading(_pos, to);
        double x = _pos.X + (to.X - _pos.X) * f, z = _pos.Z + (to.Z - _pos.Z) * f, y = _pos.Y + (to.Y - _pos.Y) * f;
        if (free) y = _ground?.Height(x, z, _pos.Y) ?? _pos.Y;
        _pos = new(x, y, z);
        return Walk(speed, grounded, gliding);
    }

    SyncRecorderProperty Walk(double speed, bool grounded, bool gliding)
    {
        _walking = true; _moved = false; Repeat(null);
        return new() { SyncType = 1, Pos = Pb3(_pos), Rot = Rot(), AnimeIsGrounded = grounded, AnimeIsGliding = gliding, AnimeInputSpeed = _vehicle != 0 ? (float)(RunSpeed / 100) : speed > Run ? 6.3f : 4.5f };
    }

    /// <summary>Standing: the first sample after a move still carries the position and stops the running animation.</summary>
    SyncRecorderProperty Rest()
    {
        bool loop = Now < _loop;
        if (!_walking && !_moved) return new() { SyncType = 1, IsStatic = true, Pos = new(), Rot = new(), AnimeIsGrounded = true, AnimeIsLooping = loop };
        _walking = _moved = false;
        return new() { SyncType = 1, Pos = Pb3(_pos), Rot = Rot(), AnimeIsGrounded = true, AnimeIsLooping = loop };
    }

    // ------------------------------------------------------------ helpers
    internal void Reset() { Free(); Repeat(null); _job = null; _seat = null; _up = _steerUntil = default; _then = null; _goal = null; _come = _acting = _walking = _moved = false; _trail.Clear(); }

    /// <summary>End an invitation: a step back also ends the waiting pose.</summary>
    void Cancel()
    {
        bool waiting = _job is { Step: Step.Waiting };
        Free(); _job = null; _steerUntil = default;
        if (!waiting) return;
        Repeat(null);
        double a = _yaw * Math.PI / 180;
        _goal = new(_pos.X - Math.Sin(a) * 30, _pos.Y, _pos.Z - Math.Cos(a) * 30);
    }

    /// <summary>Let go of the companion that waits for this one.</summary>
    void Free() { if (_job?.With is { _job.Step: Step.Held } w) w._job = null; }

    void Stand() { if (_walking) { _walking = false; _moved = true; } }

    /// <summary>1.3 m in front of the player, face to face; the next ones to its sides, nine in a ring.</summary>
    void Beside()
    {
        int k = _g.SlotOf(this), n = k % 9;
        double at = _userYaw + (n + 1) / 2 * 40 * (n % 2 == 1 ? 1 : -1), a = at * Math.PI / 180, d = 130 + k / 9 * 70;
        _pos = new(_user.X + Math.Sin(a) * d, _user.Y, _user.Z + Math.Cos(a) * d);
        _yaw = (at + 540) % 360;
    }

    void Place() { var c = _player.Team.Char1; c.Pos = Pb3(_pos); c.Rot = Rot(); }
    void Enter() { Place(); Queue(SceneActionType.Enter, _player.Clone()); }

    void Queue(SceneActionType type, ScenePlayer? p = null)
    {
        var d = new ServerSceneSyncData { PlayerId = Id };
        var a = new SceneServerData { ActionType = type };
        if (p != null) a.Player = p; // the recorded LEAVE carries none
        d.ServerData.Add(a);
        var n = new ServerSceneSyncDataNotice { Status = StatusCode.Ok }; n.Data.Add(d);
        _out.Enqueue(OutMsg.Of(n));
    }

    /// <summary>companion-check: the ground read from the installed game lies under the starting point of every field.</summary>
    public static int Check()
    {
        int bad = 0;
        foreach (uint scene in new uint[] { 1, 2, 3, 5, 1001, 1002, 1003, 9999 })
        {
            var at = new PlayerSave(); Account.SetBorn(at, scene);
            if (at.Pos is not { } p) { Console.WriteLine($"SKIP {scene}: 開始地点がありません"); continue; }
            float[] v;
            try { v = TerrainReader.Read(scene); }
            catch (Exception e) { Console.WriteLine($"SKIP {scene}: {e.Message}"); continue; }
            var h = new Ground(v).Height(p.X, p.Z, p.Y);
            bool ok = h is { } y && Math.Abs(y - p.Y) < 60;
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {scene}: 開始地点の高さ {p.Y} cm、地面 {h:0} cm");
        }
        return bad == 0 ? 0 : 1;
    }

    static double Heading(P from, P to) => (Math.Atan2(to.X - from.X, to.Z - from.Z) * 180 / Math.PI + 360) % 360;
    static Vector3 Pb3(P p) => new() { X = (int)Math.Round(p.X), Y = (int)Math.Round(p.Y), Z = (int)Math.Round(p.Z) };
    Vector3 Rot() => new() { Y = (int)Math.Round(_yaw * 100) % 36000 };
}
