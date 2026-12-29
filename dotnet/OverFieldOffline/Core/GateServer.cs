using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>JSONL packet log (same format as the Python tool, consumed by the importer).</summary>
public sealed class PacketLog : IDisposable
{
    readonly StreamWriter _w;
    readonly object _lock = new();
    public PacketLog(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _w = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
    }

    public void Write(string dir, Packet p, int conn, int port)
    {
        var rec = new Dictionary<string, object?>
        {
            ["t"] = Math.Round(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, 3),
            ["conn"] = conn, ["port"] = port, ["dir"] = dir, ["name"] = p.Name,
            ["head"] = new { packet_id = p.Head.PacketId, msg_id = p.Head.MsgId, flag = p.Head.Flag, body_len = p.Head.BodyLen, seq_id = p.Head.SeqId },
            ["body"] = Convert.ToBase64String(p.Body),
        };
        try
        {
            var m = Protocol.Parse(p.Name, p.Body);
            if (m != null) rec["json"] = JsonDocument.Parse(Protocol.ToJson(m)).RootElement;
        }
        catch (Exception e) { rec["decode_error"] = e.Message; }
        var line = JsonSerializer.Serialize(rec);
        lock (_lock) _w.WriteLine(line);
    }

    public void Dispose() => _w.Dispose();
}

public sealed class GateSession
{
    static int _next;
    readonly NetworkStream _stream;
    readonly GateServer _server;
    readonly SemaphoreSlim _sendLock = new(1, 1);
    public int Id { get; } = Interlocked.Increment(ref _next);
    public AppConfig Cfg => _server.Cfg;
    public Store Store => _server.Store;
    public Companions? Companions => _server.Companions;
    public PlayerSave Save => _server.Store.Save;
    public uint ScSeq { get; private set; }
    public uint UserId { get; set; }
    /// <summary>The ガーデン・ロータ weather last told to this client (GardenEnv.Changed).</summary>
    public Pb.WeatherType? LastWeather;
    /// <summary>PlayerMainDataRsp was sent on this connection (stamina regen pushes only after it).</summary>
    public bool InGame;
    /// <summary>Client device time estimated from its last ping (for unsolicited clock updates).</summary>
    bool _dirty;

    public GateSession(GateServer server, NetworkStream stream) { _server = server; _stream = stream; }

    public void MarkDirty() => _dirty = true;

    public async Task SendAsync(OutMsg m, uint packetId)
    {
        await _sendLock.WaitAsync();
        try
        {
            ScSeq++;
            var frame = Protocol.Encode(m.Name, m.Body, packetId, ScSeq);
            await _stream.WriteAsync(frame);
            _server.PacketLog?.Write("S2C", new Packet(new PacketHead { PacketId = packetId, MsgId = Protocol.IdByName[m.Name], BodyLen = (uint)m.Body.Length, SeqId = ScSeq }, m.Name, m.Body), Id, _server.Port);
        }
        finally { _sendLock.Release(); }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var fr = new FrameReader();
        var buf = new byte[64 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await _stream.ReadAsync(buf, ct);
                if (n <= 0) break;
                foreach (var (pkt, _) in fr.Feed(buf.AsSpan(0, n)))
                {
                    _server.PacketLog?.Write("C2S", pkt, Id, _server.Port);
                    await DispatchAsync(pkt);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (Exception e) { Log.Error($"[{Id}] {e}"); }
        finally
        {
            if (_dirty) Store.Persist();
        }
    }

    /// <summary>For tests: the handler of this request fails after it did its work (OF_TEST_THROW=ShopBuyReq).</summary>
    static readonly string? TestThrow = Environment.GetEnvironmentVariable("OF_TEST_THROW");

    /// <summary>
    /// Run a handler. When it fails, the save goes back to what it was before the request and the answer is FAIL.
    /// ≤ 0.5.2 went on to the recorded answer or an empty OK and kept the changes made so far (a price paid, nothing
    /// given; 不具合 2026-12-14). Positions and pings (several per second, nothing to undo) are only logged.
    /// </summary>
    List<OutMsg>? Handle(string name, Handlers.Handler h, Packet pkt, Google.Protobuf.IMessage req)
    {
        if (name is "PlayerSceneRecordReq" or "PlayerPingReq")
        {
            try { return h(this, pkt, req); }
            catch (Exception e) { Log.Error($"[{Id}] {name}: {e}"); return null; }
        }
        var sv = Save;
        lock (sv)
        {
            var before = Store.Snapshot();
            try
            {
                var o = h(this, pkt, req);
                if (name == TestThrow) throw new InvalidOperationException("OF_TEST_THROW");
                return o;
            }
            catch (Exception e)
            {
                Log.Error($"[{Id}] {name} の処理に失敗したため、変更を取り消して失敗を返します: {e}");
                try { Store.Rollback(sv, before); Store.Persist(); }
                catch (Exception e2) { Log.Error($"[{Id}] {name} の変更を取り消せません: {e2.Message}"); }
                return Protocol.RspNameFor(name) is { } rsp ? new() { OutMsg.Of(Protocol.FailResponse(rsp)) } : new();
            }
        }
    }

    async Task DispatchAsync(Packet pkt)
    {
        var name = pkt.Name;
        if (name == null) { Log.Warn($"[{Id}] 不明な msg_id {pkt.Head.MsgId} ({pkt.Body.Length} bytes)"); return; }
        Google.Protobuf.IMessage? req;
        try { req = Protocol.Parse(name, pkt.Body); }
        catch (Exception e) { Log.Warn($"[{Id}] {name} デコード失敗: {e.Message}"); return; }
        if (req == null) return;
        if (name != "PlayerPingReq" && name != "PlayerSceneRecordReq") Log.Info($"[{Id}] <- {name}");

        List<OutMsg>? outList = null;
        if (Handlers.Map.TryGetValue(name, out var h)) outList = Handle(name, h, pkt, req);
        // not generated: the recorded answer to this very request if there is one, else the last recorded one
        outList ??= Store.PairFor(name, pkt.Body) ?? Store.SequenceFor(name);
        if (outList == null)
        {
            var rsp = Protocol.RspNameFor(name);
            if (rsp == null) return; // notice / no response expected
            _server.NoteUnhandled(name);
            outList = new() { OutMsg.Of(Protocol.OkResponse(rsp)) };
        }
        // the direct response (XxxRsp for XxxReq) carries the request's packet_id; pushes use 0
        var rspName = Protocol.RspNameFor(name);
        int direct = outList.FindIndex(m => m.Name == rspName);
        if (direct < 0) direct = 0;
        for (int i = 0; i < outList.Count; i++)
            await SendAsync(outList[i], i == direct ? pkt.Head.PacketId : 0);
    }
}

/// <summary>Offline gate server (also used for the client-log port).</summary>
public sealed class GateServer
{
    public AppConfig Cfg { get; }
    public Store Store { get; }
    public int Port { get; }
    public PacketLog? PacketLog { get; }
    /// <summary>The second character beside the player (game port only).</summary>
    public Companions? Companions { get; set; }
    readonly HashSet<string> _unhandled = new();
    TcpListener? _listener;
    public readonly List<GateSession> Sessions = new();

    /// <summary>Push messages (e.g. items granted from the GUI) to every connected game client.</summary>
    public async Task PushAsync(List<OutMsg> msgs)
    {
        GateSession[] list;
        lock (Sessions) list = Sessions.ToArray();
        foreach (var s in list)
            foreach (var m in msgs)
                try { await s.SendAsync(m, 0); } catch { }
    }

    public GateServer(AppConfig cfg, Store store, int port, PacketLog? log) { Cfg = cfg; Store = store; Port = port; PacketLog = log; }

    public void NoteUnhandled(string name)
    {
        lock (_unhandled)
        {
            if (!_unhandled.Add(name)) return;
        }
        Log.Info($"汎用応答(OK): {name}");
        try { File.AppendAllText(Path.Combine(AppConfig.LogDir, "unhandled.txt"), name + Environment.NewLine); } catch { }
    }

    public void Start(CancellationToken ct)
    {
        _listener = new TcpListener(IPAddress.Parse(Cfg.BindHost), Port);
        _listener.Start();
        Log.Info($"ゲート TCP 待受 {Cfg.BindHost}:{Port}");
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var c = await _listener.AcceptTcpClientAsync(ct);
                    c.NoDelay = true;
                    _ = Task.Run(async () =>
                    {
                        using (c)
                        {
                            var s = new GateSession(this, c.GetStream());
                            lock (Sessions) Sessions.Add(s);
                            Log.Info($"[{s.Id}] 接続 {c.Client.RemoteEndPoint} (port {Port})");
                            try { await s.RunAsync(ct); }
                            finally { lock (Sessions) Sessions.Remove(s); }
                            Log.Info($"[{s.Id}] 切断");
                        }
                    }, ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception e) { Log.Error($"gate accept: {e.Message}"); }
        }, ct);
    }

    public void Stop() { try { _listener?.Stop(); } catch { } }
}

/// <summary>Capture mode: relay the client to the real gate and record every frame.</summary>
public sealed class CaptureRelay
{
    readonly AppConfig _cfg;
    readonly int _port;
    readonly Func<IPEndPoint?> _upstream;
    readonly PacketLog _log;
    TcpListener? _listener;
    int _conn;

    public CaptureRelay(AppConfig cfg, int port, Func<IPEndPoint?> upstream, PacketLog log) { _cfg = cfg; _port = port; _upstream = upstream; _log = log; }

    /// <summary>Called for every client request (checklist).</summary>
    public Action<Packet>? OnClientPacket { get; set; }
    public Action<Packet>? OnServerPacket { get; set; }

    public void Start(CancellationToken ct)
    {
        _listener = new TcpListener(IPAddress.Parse(_cfg.BindHost), _port);
        _listener.Start();
        Log.Info($"キャプチャ中継 待受 {_cfg.BindHost}:{_port}");
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var c = await _listener.AcceptTcpClientAsync(ct);
                    _ = Task.Run(() => Relay(c, Interlocked.Increment(ref _conn), ct), ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }, ct);
    }

    public void Stop() { try { _listener?.Stop(); } catch { } }

    async Task Relay(TcpClient client, int id, CancellationToken ct)
    {
        using var _ = client;
        var up = _upstream();
        if (up == null) { Log.Error($"[cap {id}] 中継先不明（region_info 未取得）"); return; }
        using var server = new TcpClient();
        try { await server.ConnectAsync(up, ct); }
        catch (Exception e) { Log.Error($"[cap {id}] 実サーバー接続失敗 {up}: {e.Message}"); return; }
        Log.Info($"[cap {id}] 中継 {_port} -> {up}");
        var cs = client.GetStream(); var ss = server.GetStream();
        async Task Pump(NetworkStream src, NetworkStream dst, string dir)
        {
            var fr = new FrameReader(); var buf = new byte[64 * 1024];
            try
            {
                while (true)
                {
                    int n = await src.ReadAsync(buf, ct);
                    if (n <= 0) break;
                    // a request is observed before it is forwarded: the answer can come back before this loop resumes
                    if (dir == "S2C") await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    try
                    {
                        foreach (var (p, _) in fr.Feed(buf.AsSpan(0, n)))
                        {
                            _log.Write(dir, p, id, _port);
                            if (dir == "C2S") try { OnClientPacket?.Invoke(p); } catch { }
                            else try { OnServerPacket?.Invoke(p); } catch { }
                            if (p.Name is not null and not "PlayerPingReq" and not "PlayerPingRsp" and not "PlayerSceneRecordReq" and not "PlayerSceneRecordRsp")
                                Log.Info($"[cap {id}] {(dir == "C2S" ? "->" : "<-")} {p.Name} ({p.Body.Length} bytes)");
                        }
                    }
                    catch (Exception e) { Log.Warn($"[cap {id}] 解析エラー {dir}: {e.Message}"); fr = new FrameReader(); }
                    if (dir == "C2S") await dst.WriteAsync(buf.AsMemory(0, n), ct);
                }
            }
            catch { }
            finally { try { dst.Socket.Shutdown(SocketShutdown.Send); } catch { } }
        }
        await Task.WhenAll(Pump(cs, ss, "C2S"), Pump(ss, cs, "S2C"));
        Log.Info($"[cap {id}] 終了");
    }
}
