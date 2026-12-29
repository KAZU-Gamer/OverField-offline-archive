namespace OverFieldOffline.Core;

public enum ServerMode { Offline, Capture }

/// <summary>Starts/stops all listeners for one mode.</summary>
public sealed class ServerHost
{
    CancellationTokenSource? _cts;
    string? _gameDir;
    DispatchServer? _dispatch;
    readonly List<Action> _stops = new();
    PacketLog? _plog;
    public bool Running => _cts != null;
    public ServerMode Mode { get; private set; }
    public string? CaptureDir { get; private set; }
    public Store? Store { get; private set; }
    public GateServer? Gate { get; private set; }
    public CaptureChecklist? Checklist { get; private set; }

    public void Start(AppConfig cfg, ServerMode mode)
    {
        if (Running) return;
        Mode = mode;
        _gameDir = cfg.GameDir;
        Handlers.Config = cfg;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Directory.CreateDirectory(AppConfig.LogDir);
        try
        {
            if (mode == ServerMode.Offline)
            {
                Store = new Store { AutoRetry = true };
                try { Log.Info(PayPatch.Apply(cfg.GameDir)); }
                catch (Exception e) { Log.Warn("課金の一時停止を解除できません（「setup offline」を管理者で実行すると解除されます）: " + e.Message); }
                try { Log.Info(FireworksPatch.Apply(cfg.GameDir)); }
                catch (Exception e) { Log.Warn("花火大会の表を変更できません（花火は通常の演出だけです）: " + e.Message); }
                try { Log.Info(FireworksPatch.ApplyStory(cfg.GameDir)); }
                catch (Exception e) { Log.Warn("物語の表を変更できません（過去の期間を選んでいる間、その日時より後の章・外伝は開きません）: " + e.Message); }
                Log.Info(Store.HasCapture
                    ? $"キャプチャデータ: 記録アカウント（ローカル化済み）。未実装の {Store.Replay.Sequences.Count} 種類の要求は記録を再生します"
                    : "キャプチャデータなし: ゲームデータから新規アカウントを生成します");
                _plog = cfg.LogPackets ? new PacketLog(Path.Combine(AppConfig.LogDir, "packets_offline.jsonl")) : null;
                _dispatch = new DispatchServer(cfg, false, null);
                var g1 = new GateServer(cfg, Store, cfg.GatePort, _plog);
                _dispatch.Control = (path, q) => OfflineControl(cfg, path, q);
                _dispatch.Start(ct); _stops.Add(_dispatch.Stop);
                g1.Start(ct); _stops.Add(g1.Stop);
                Gate = g1;
                g1.Companions = new Companions(g1); g1.Companions.Start(ct);
                var g2 = new GateServer(cfg, Store, cfg.LogPort, _plog); g2.Start(ct); _stops.Add(g2.Stop);
                new PipeLoginResponder(cfg).Start(ct);
                Log.Info("オフラインサーバー起動完了。ゲームを起動してください。");
            }
            else
            {
                // Never talk to the official servers with the purchase pause removed (real payments).
                try { if (PayPatch.Restore(cfg.GameDir)) Log.Info("コードパッチを公式のものに戻しました"); }
                catch (Exception e) { Log.Warn("コードパッチを公式に戻せません。キャプチャ中は有償商品を購入しないでください: " + e.Message); }
                CaptureDir = Path.Combine(AppConfig.CaptureDir, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(CaptureDir);
                Log.OpenFile(Path.Combine(CaptureDir, "capture.log"));
                Log.Warn("キャプチャにはログイントークン等が含まれます。外部に共有しないでください。");
                _plog = new PacketLog(Path.Combine(CaptureDir, "packets.jsonl"));
                _dispatch = new DispatchServer(cfg, true, CaptureDir);
                _dispatch.Start(ct); _stops.Add(_dispatch.Stop);
                var d = _dispatch;
                Checklist = new CaptureChecklist();
                Checklist.LoadPrevious(new Store().Replay);
                var cl = Checklist;
                var r1 = new CaptureRelay(cfg, cfg.GatePort, () => d.Upstream.GetValueOrDefault(cfg.GatePort), _plog) { OnClientPacket = cl.Observe, OnServerPacket = cl.ObserveServer }; r1.Start(ct); _stops.Add(r1.Stop);
                var r2 = new CaptureRelay(cfg, cfg.LogPort, () => d.Upstream.GetValueOrDefault(cfg.LogPort), _plog); r2.Start(ct); _stops.Add(r2.Stop);
                Log.Info($"キャプチャ開始: {CaptureDir}");
                Log.Info("ゲームを起動して普段どおりログインし、各メニューを一通り開いてください。");
            }
        }
        catch (Exception e)
        {
            Log.Error($"起動失敗: {e.Message}（ポートが使用中の可能性があります）");
            Stop();
            throw;
        }
    }

    /// <summary>The save of the one game in play on this offline server; null otherwise (not for the recorded account).</summary>
    public PlayerSave? PlayingSave
    {
        get
        {
            if (!Running || Mode != ServerMode.Offline || Gate is not { } gate || Store is not { ReplayOnly: false, SaveLocked: false } store) return null;
            lock (gate.Sessions) return gate.Sessions.Count(x => x.InGame) == 1 ? store.Save : null;
        }
    }

    PlayerSave NeedPlaying() => PlayingSave ?? throw new InvalidOperationException("「オフラインで遊ぶ」からゲームを起動し、ログインしてから使ってください。");

    /// <summary>Travel to a field without a normal way in (FieldTravel.Destinations; point: one of FieldTravel.Points), or back (0).</summary>
    public async Task TravelAsync(uint scene, FieldMapMarker? point = null)
    {
        var sv = NeedPlaying();
        List<OutMsg> m;
        lock (sv) m = FieldTravel.Prepare(sv, scene, Store!.Snapshot(), point);
        await Gate!.PushAsync(m);
    }

    /// <summary>Open the original screen of a collectible in the running game (CollectionReader).</summary>
    public async Task OpenCollectionAsync(uint id) => await Gate!.PushAsync(CollectionReader.Open(NeedPlaying(), id));

    /// <summary>
    /// GET http://127.0.0.1:&lt;dispatch&gt;/offline/period?gacha=ID | pass=ID | bless=ID | event=NPC/ダンジョンID | at=yyyy-MM-ddTHH:mm | reset
    /// Same as the GUI period buttons: moves the server clock and pushes it to the running game.
    /// </summary>
    object OfflineControl(AppConfig cfg, string path, Dictionary<string, string> q)
    {
        // /offline/travel?scene=4 | 1000 | 0 (back) | 4&point=<ワープストップ / ランドマーク / 異変フィールド ID>, /offline/collection?id=...: same as the GUI buttons
        if (path == "/offline/travel") { TravelAsync(uint.Parse(q["scene"]), q.TryGetValue("point", out var pt) ? FieldTravel.Points.First(x => x.Id == uint.Parse(pt)) : null).GetAwaiter().GetResult(); return new { status = true }; }
        if (path == "/offline/collection") { OpenCollectionAsync(uint.Parse(q["id"])).GetAwaiter().GetResult(); return new { status = true }; }
        // /offline/companion?do=summon&char=ID | dismiss | follow | stay | come | move&deg=0&cm=200 | turn&deg=90 | emote&id= | invite&id=[&with=] | auto&on=1 | state,
        // steer&f=1&t=-1&run=1 | sit[&near=ID, 0 = the player] | ride[&with=ID, else the player] | drive&id=VEHICLE, 0 = get off | stop | dismissall; who=ID names the companion (else the one brought out last): same as the GUI buttons
        if (path == "/offline/companion")
        {
            NeedPlaying();
            var g1 = Gate!.Companions!;
            uint N(string k) => uint.Parse(q[k]);
            uint who = q.ContainsKey("who") ? N("who") : 0;
            Companion C() => g1.Get(who);
            switch (q.GetValueOrDefault("do", "state"))
            {
                case "summon": who = g1.Summon(N("char")); break;
                case "dismiss": g1.Dismiss(who); break;
                case "dismissall": g1.DismissAll(); break;
                case "follow": C().SetFollow(true); break;
                case "stay": C().SetFollow(false); break;
                case "come": C().Come(); break;
                case "move": C().Move(N("deg"), N("cm")); break;
                case "turn": C().Turn(N("deg")); break;
                case "emote": C().Emote(N("id")); break;
                case "invite": C().Invite(N("id"), q.ContainsKey("with") ? g1.Get(N("with")) : null); break;
                case "steer": C().Steer(int.Parse(q["f"]), int.Parse(q["t"]), q.GetValueOrDefault("run") == "1"); break;
                case "sit": g1.Sit(who, q.ContainsKey("near") ? N("near") : null); break;
                case "ride": g1.Ride(who, q.ContainsKey("with") ? N("with") : 0); break;
                case "drive": g1.Drive(who, N("id")); break;
                case "stop": C().Stop(); break;
                // the clothes: look&char= | initial&char=&on=1 | reload&char= | wear&char=&part=hat&id=&dye=0 | hide&char=&orn=1&braid=0
                case "look": break;
                case "initial": g1.Dress(N("char"), s => CompanionLook.SetDefault(s, N("char"), N("on") != 0)); break;
                case "reload": g1.Dress(N("char"), s => CompanionLook.Reload(s, N("char"))); break;
                case "wear": g1.Dress(N("char"), s => CompanionLook.Wear(s, N("char"), q["part"], N("id"), N("dye"))); break;
                case "hide": g1.Dress(N("char"), s => CompanionLook.Hide(s, N("char"), N("orn") != 0, N("braid") != 0)); break;
                case "auto": g1.AutoJoin = N("on") != 0; break;
            }
            if (q.ContainsKey("char") && q["do"] != "summon") lock (Gate.Store.Save) return CompanionLook.Describe(Gate.Store.Save, N("char"));
            return g1.Describe(who);
        }
        if (path is not ("/offline/period" or "/offline/fireworks") || Store == null || Gate == null) throw new ArgumentException("unknown: " + path);
        if (Store.ReplayOnly) throw new InvalidOperationException("記録アカウントでは使えません");
        var sv = Store.Save;
        if (path == "/offline/fireworks")
        {
            // 花火大会 (0.5.1): the same as the GUI button (id 10000 通常 / 10005 クリスマス / 10006 午年)
            List<OutMsg> fw;
            lock (sv) { fw = Fireworks.Start(sv, q.TryGetValue("id", out var fid) ? uint.Parse(fid) : FireworksPatch.Normal, Gate.PushAsync); Store.Persist(); }
            _ = Gate.PushAsync(fw);
            return new { status = true, fireworks = Fireworks.Current(sv)?.FireworksId ?? 0 };
        }
        string what;
        lock (sv)
        {
            if (q.TryGetValue("gacha", out var g)) { Commerce.SetBannerPeriod(sv, int.Parse(g)); what = $"ガチャ {g}"; }
            else if (q.TryGetValue("at", out var at))
            {
                var t = DateTime.Parse(at, System.Globalization.CultureInfo.InvariantCulture); // server-local time (JST)
                sv.ClockOffsetMs = (long)(t - DateTime.Now).TotalMilliseconds; what = $"日時 {t:yyyy-MM-dd HH:mm}";
            }
            else if (q.TryGetValue("pass", out var p)) { BattlePass.SetPeriod(sv, uint.Parse(p)); what = $"通行証 {p}"; }
            else if (q.TryGetValue("bless", out var b)) { Bless.SetPeriod(sv, uint.Parse(b)); what = $"祈願の木 {b}"; }
            else if (q.TryGetValue("event", out var ev)) { EventField.SetPeriod(sv, uint.Parse(ev)); what = $"イベント {ev}"; }
            else { sv.ClockOffsetMs = 0; what = "現在"; }
            Store.Persist();
        }
        _ = Gate.PushAsync(new List<OutMsg> { Handlers.ClockUpdate(sv), OutMsg.Of(BattlePass.InfoNotice(cfg, sv)) });
        Log.Info($"期間切替（制御API）: {what} -> オフセット {Commerce.OffsetSeconds(sv)} 秒");
        return new { status = true, period = what, offsetSeconds = Commerce.OffsetSeconds(sv) };
    }

    /// <summary>Progress that could not be written when the server stopped (Store.Close), for the GUI.</summary>
    public string? UnsavedMessage { get; private set; }

    public void Stop()
    {
        UnsavedMessage = null;
        if (_cts == null) return;
        _cts.Cancel();
        foreach (var s in _stops) s();
        _stops.Clear();
        if (Mode == ServerMode.Offline) UnsavedMessage = Store?.Close();
        _plog?.Dispose(); _plog = null;
        _cts = null;
        // never leave the official client with the purchase pause removed (real payments on the official servers)
        if (Mode == ServerMode.Offline && _gameDir != null)
        {
            try { if (PayPatch.Restore(_gameDir)) Log.Info("コードパッチ・ゲームデータの表を公式のものに戻しました"); }
            catch (Exception e) { Log.Warn("コードパッチを公式に戻せません。ゲームを終了してから「元に戻す」を押してください: " + e.Message); }
        }
        if (Mode == ServerMode.Capture) Log.OpenFile(Path.Combine(AppConfig.LogDir, "server.log"));
        Log.Info("サーバー停止");
    }
}
