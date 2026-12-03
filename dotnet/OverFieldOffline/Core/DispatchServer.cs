using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OverFieldOffline.Core;

/// <summary>
/// Dispatch server (port 18881) that is also a small HTTP proxy.
///
///  * direct     : origin-form requests to this port (tests / tools; the hosts method was removed in 0.3).
///  * proxy mode : the game is launched with UNITY_PROXYSERVER / http_proxy pointing here, so every
///                 request arrives as absolute-form ("GET http://host/path") or CONNECT host:443.
///
/// Dispatch requests are answered locally (offline) or forwarded and recorded (capture).
/// Other hosts are relayed unchanged; HTTPS (CONNECT) is tunnelled unchanged.
/// </summary>
public sealed class DispatchServer
{
    /// <summary>Client built-in HTTPDNS used for the fallback login server.</summary>
    public const string HttpDnsIp = "8.134.240.36";

    readonly AppConfig _cfg;
    readonly bool _capture;
    readonly string? _captureDir;
    readonly string _version;
    readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false, AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    }) { Timeout = TimeSpan.FromSeconds(30) };
    readonly object _recLock = new();
    TcpListener? _listener;

    /// <summary>Real gate/log endpoints learnt from region_info (capture mode).</summary>
    public readonly Dictionary<int, IPEndPoint> Upstream = new();
    /// <summary>Local control API (/offline/...) for scripts; set by ServerHost in offline mode. Returns a JSON-able object.</summary>
    public Func<string, Dictionary<string, string>, object>? Control;

    public DispatchServer(AppConfig cfg, bool capture, string? captureDir)
    {
        _cfg = cfg; _capture = capture; _captureDir = captureDir;
        _version = $"{SystemOps.ProgramVersion(cfg.GameDir)}_{SystemOps.PatchVersion(cfg.GameDir)}";
    }

    public void Start(CancellationToken ct)
    {
        _listener = new TcpListener(IPAddress.Parse(_cfg.BindHost), _cfg.DispatchPort);
        _listener.Start();
        Log.Info($"ディスパッチ/プロキシ HTTP 待受 {_cfg.BindHost}:{_cfg.DispatchPort} ({(_capture ? "キャプチャ" : "オフライン")}, version {_version})");
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var c = await _listener.AcceptTcpClientAsync(ct);
                    _ = Task.Run(() => Serve(c, ct), ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }, ct);
    }

    public void Stop() { try { _listener?.Stop(); } catch { } }

    static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    async Task Serve(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        var stream = client.GetStream();
        var buf = new List<byte>();
        var tmp = new byte[16384];
        try
        {
            while (true)
            {
                int headerEnd;
                while ((headerEnd = IndexOf(buf, "\r\n\r\n"u8)) < 0)
                {
                    int n = await stream.ReadAsync(tmp, ct);
                    if (n <= 0) return;
                    buf.AddRange(tmp.AsSpan(0, n).ToArray());
                }
                var headText = Encoding.ASCII.GetString(buf.GetRange(0, headerEnd).ToArray());
                var lines = headText.Split("\r\n");
                var parts = lines[0].Split(' ');
                if (parts.Length < 2) return;
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in lines.Skip(1))
                {
                    int i = l.IndexOf(':');
                    if (i > 0) headers[l[..i].Trim()] = l[(i + 1)..].Trim();
                }

                if (parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = buf.Skip(headerEnd + 4).ToArray();
                    await Tunnel(stream, parts[1], rest, ct);
                    return;
                }

                int clen = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var v) ? v : 0;
                while (buf.Count < headerEnd + 4 + clen)
                {
                    int n = await stream.ReadAsync(tmp, ct);
                    if (n <= 0) return;
                    buf.AddRange(tmp.AsSpan(0, n).ToArray());
                }
                var body = buf.GetRange(headerEnd + 4, clen).ToArray();
                buf.RemoveRange(0, headerEnd + 4 + clen);

                var (code, data, ctype) = await Handle(parts[0], parts[1], headers, body);
                var keep = !(headers.TryGetValue("Connection", out var conn) && conn.Equals("close", StringComparison.OrdinalIgnoreCase))
                           && !(headers.TryGetValue("Proxy-Connection", out var pc) && pc.Equals("close", StringComparison.OrdinalIgnoreCase));
                var resp = $"HTTP/1.1 {code} {(code == 200 ? "OK" : "Error")}\r\nContent-Type: {ctype}\r\nContent-Length: {data.Length}\r\nConnection: {(keep ? "keep-alive" : "close")}\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(resp), ct);
                await stream.WriteAsync(data, ct);
                if (!keep) return;
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException) { }
        catch (Exception e) { Log.Error($"HTTP: {e.Message}"); }
    }

    /// <summary>HTTPS through the proxy: plain TCP tunnel to the real host (nothing is decrypted).</summary>
    async Task Tunnel(NetworkStream client, string authority, byte[] pending, CancellationToken ct)
    {
        var idx = authority.LastIndexOf(':');
        var host = idx > 0 ? authority[..idx] : authority;
        var port = idx > 0 && int.TryParse(authority[(idx + 1)..], out var p) ? p : 443;
        using var up = new TcpClient();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            await up.ConnectAsync(host, port, cts.Token);
        }
        catch
        {
            Log.Info($"CONNECT {authority} -> 接続不可");
            await client.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), ct);
            return;
        }
        await client.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), ct);
        var us = up.GetStream();
        if (pending.Length > 0) await us.WriteAsync(pending, ct);
        await Task.WhenAny(client.CopyToAsync(us, ct), us.CopyToAsync(client, ct));
    }

    static int IndexOf(List<byte> b, ReadOnlySpan<byte> pat)
    {
        for (int i = 0; i + pat.Length <= b.Count; i++)
        {
            bool ok = true;
            for (int j = 0; j < pat.Length; j++) if (b[i + j] != pat[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    const string Json = "application/json; charset=utf-8";
    static byte[] J(object o) => JsonSerializer.SerializeToUtf8Bytes(o);

    bool IsLocalHost(Uri u) =>
        u.Host.Equals(_cfg.DispatchDomain, StringComparison.OrdinalIgnoreCase) ||
        ((u.Host == "127.0.0.1" || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) && u.Port == _cfg.DispatchPort);

    async Task<(int, byte[], string)> Handle(string method, string target, Dictionary<string, string> headers, byte[] body)
    {
        bool absolute = target.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        Uri? uri = absolute && Uri.TryCreate(target, UriKind.Absolute, out var u) ? u : null;
        var path = uri?.AbsolutePath ?? target.Split('?')[0];
        var pathAndQuery = uri?.PathAndQuery ?? target;

        // ---- proxied request to some other host
        if (uri != null && !IsLocalHost(uri))
        {
            if (uri.Host == HttpDnsIp && !_capture)
            {
                Log.Info($"HTTPDNS {path} -> 拒否（ローカルのディスパッチを使わせる）");
                return (503, Array.Empty<byte>(), "text/plain");
            }
            return await Forward(method, target, null, headers, body, record: _capture);
        }

        // ---- dispatch
        if (_capture)
        {
            return uri != null
                ? await Forward(method, target, null, headers, body, record: true)  // proxy mode: real DNS
                : await Forward(method, $"http://{_cfg.UpstreamDispatchIp}:{_cfg.UpstreamDispatchPort}{target}",
                                $"{_cfg.DispatchDomain}:{_cfg.DispatchPort}", headers, body, record: true); // direct request (origin-form, e.g. tests)
        }
        if (uri == null && Control != null && path.StartsWith("/offline/"))
        {
            var q = target.Contains('?') ? target[(target.IndexOf('?') + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(kv => kv.Split('=', 2)).ToDictionary(kv => Uri.UnescapeDataString(kv[0]), kv => kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "")
                : new Dictionary<string, string>();
            try { return (200, J(Control(path, q)), Json); }
            catch (Exception e) { return (400, J(new { status = false, message = e.Message }), Json); }
        }
        if (path.StartsWith("/Resources/", StringComparison.OrdinalIgnoreCase))
        {
            var f = SystemOps.FindResource(_cfg.GameDir, path);
            f ??= PayPatch.Original(_cfg.GameDir, Path.GetFileName(path));
            if (f != null) { Log.Info($"リソース {path} -> ローカル"); return (200, await File.ReadAllBytesAsync(f), "application/octet-stream"); }
            Log.Warn($"リソース {path} はローカルにありません");
            return (404, Array.Empty<byte>(), "text/plain");
        }
        Log.Info($"HTTP {method} {path}");
        var local = $"http://127.0.0.1:{_cfg.DispatchPort}";
        if (path.EndsWith("/dispatch/get_login_url_list")) return (200, Array.Empty<byte>(), Json);
        if (path.EndsWith("/dispatch/client_hot_update"))
            return (200, J(new Dictionary<string, object>
            {
                ["status"] = true, ["message"] = "success", ["hotOssUrl"] = local + "/Resources", ["currentVersion"] = _version,
                ["server"] = "local_offline", ["ssAppId"] = "", ["ssServerUrl"] = local + "/ta", ["open_gm"] = false,
                ["open_error_log"] = false, ["open_netConnecting_log"] = false, ["ipAddress"] = "127.0.0.1",
                ["payUrl"] = local + "/pay", ["isTestServer"] = false, ["error_log_level"] = 2, ["server_id"] = _cfg.ServerId,
                ["open_cs"] = false, ["serverTime"] = NowMs,
            }), Json);
        // QuickSDK (PC) asks for a payment page after CreatePayOrderRsp. The goods are already delivered by the
        // local server; without "status":true the SDK only logs and opens no Steam overlay page.
        if (path.EndsWith("/openCenter/getPayUrl"))
        {
            Log.Info("決済ページ要求（オフラインでは不要: 商品は注文時に付与済み）");
            return (200, J(new { status = false, message = "offline: goods are delivered by the local server" }), Json);
        }
        if (path.EndsWith("/dispatch/region_info"))
            return (200, J(new Dictionary<string, object>
            {
                ["status"] = true, ["message"] = "success", ["gate_tcp_ip"] = "127.0.0.1", ["gate_tcp_port"] = _cfg.GatePort,
                ["is_server_open"] = true, ["text"] = "", ["client_log_tcp_ip"] = "127.0.0.1", ["client_log_tcp_port"] = _cfg.LogPort,
                ["currentVersion"] = _version, ["photo_share_cdn_url"] = local + "/photo",
            }), Json);
        if (path.Contains("notice", StringComparison.OrdinalIgnoreCase))
            return path.Contains("image", StringComparison.OrdinalIgnoreCase)
                ? (200, J(new { data = Array.Empty<object>() }), Json)
                : (200, J(new { data = Array.Empty<object>(), serverTime = NowMs }), Json);
        return (200, J(new { status = true, message = "success" }), Json);
    }

    static readonly HashSet<string> HopHeaders = new(StringComparer.OrdinalIgnoreCase)
        { "Host", "Content-Length", "Connection", "Proxy-Connection", "Keep-Alive", "Accept-Encoding", "Content-Type", "Transfer-Encoding", "Proxy-Authorization" };

    async Task<(int, byte[], string)> Forward(string method, string url, string? hostHeader, Dictionary<string, string> headers, byte[] body, bool record)
    {
        var path = new Uri(url).AbsolutePath;
        var req = new HttpRequestMessage(new HttpMethod(method), url);
        if (hostHeader != null) req.Headers.Host = hostHeader;
        foreach (var (k, v) in headers)
            if (!HopHeaders.Contains(k)) req.Headers.TryAddWithoutValidation(k, v);
        if (body.Length > 0)
        {
            req.Content = new ByteArrayContent(body);
            if (headers.TryGetValue("Content-Type", out var ctIn)) req.Content.Headers.TryAddWithoutValidation("Content-Type", ctIn);
        }
        int code; byte[] data; string ctype;
        try
        {
            using var r = await _http.SendAsync(req);
            code = (int)r.StatusCode;
            data = await r.Content.ReadAsByteArrayAsync();
            ctype = r.Content.Headers.ContentType?.ToString() ?? Json;
        }
        catch (Exception e)
        {
            Log.Warn($"転送失敗 {url.Split('?')[0]}: {e.Message}");
            return (502, Array.Empty<byte>(), "text/plain");
        }
        var isDispatch = path.StartsWith("/dispatch/");
        if (isDispatch && path.EndsWith("/dispatch/region_info"))
        {
            try
            {
                var j = JsonNode.Parse(Encoding.UTF8.GetString(data))!.AsObject();
                var gateIp = (await Dns.GetHostAddressesAsync(j["gate_tcp_ip"]!.GetValue<string>())).First(a => a.AddressFamily == AddressFamily.InterNetwork);
                Upstream[_cfg.GatePort] = new IPEndPoint(gateIp, j["gate_tcp_port"]!.GetValue<int>());
                if (j["client_log_tcp_ip"] is JsonNode lip && !string.IsNullOrEmpty(lip.GetValue<string>()))
                {
                    var logIp = (await Dns.GetHostAddressesAsync(lip.GetValue<string>())).First(a => a.AddressFamily == AddressFamily.InterNetwork);
                    Upstream[_cfg.LogPort] = new IPEndPoint(logIp, j["client_log_tcp_port"]!.GetValue<int>());
                }
                j["gate_tcp_ip"] = "127.0.0.1"; j["gate_tcp_port"] = _cfg.GatePort;
                j["client_log_tcp_ip"] = "127.0.0.1"; j["client_log_tcp_port"] = _cfg.LogPort;
                data = Encoding.UTF8.GetBytes(j.ToJsonString());
                Log.Info($"region_info: 実ゲート {Upstream.GetValueOrDefault(_cfg.GatePort)} をローカル中継に差し替え");
            }
            catch (Exception e) { Log.Error($"region_info 書換失敗: {e.Message}"); }
        }
        if (record && _captureDir != null && (isDispatch || ctype.Contains("json")))
        {
            var rec = JsonSerializer.Serialize(new { t = NowMs / 1000.0, method, url, req = Encoding.UTF8.GetString(body), status = code, rsp = Encoding.UTF8.GetString(data) });
            lock (_recLock) File.AppendAllText(Path.Combine(_captureDir, "http.jsonl"), rec + "\n");
        }
        Log.Info($"HTTP {method} {url.Split('?')[0]} -> {code} ({data.Length} bytes)");
        return (code, data, ctype);
    }
}
