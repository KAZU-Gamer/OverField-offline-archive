using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace OverFieldOffline.Core;

/// <summary>
/// Starts the game so that its HTTP goes through our local server without touching hosts:
///   UNITY_PROXYSERVER  – read by UnityPlayer (UnityWebRequest / libcurl)
///   http_proxy / HTTP_PROXY – libcurl / Best.HTTP EnvironmentProxyDetector (plain-HTTP only)
///   SteamAppId / SteamGameId – make SteamAPI_RestartAppIfNecessary return false, so the game is not
///                              relaunched through Steam (which would drop these variables).
/// </summary>
public static class GameLauncher
{
    public const string SteamAppId = "3879660";

    public static Process? Launch(AppConfig cfg, bool viaProxy)
    {
        var exe = SystemOps.LauncherExe(cfg.GameDir) ?? throw new FileNotFoundException("launcher.exe が見つかりません");
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = cfg.GameDir, UseShellExecute = false };
        psi.Environment["SteamAppId"] = SteamAppId;
        psi.Environment["SteamGameId"] = SteamAppId;
        if (viaProxy)
        {
            var proxy = $"http://127.0.0.1:{cfg.DispatchPort}";
            psi.Environment["UNITY_PROXYSERVER"] = proxy;
            psi.Environment["http_proxy"] = proxy;
            psi.Environment["HTTP_PROXY"] = proxy;
            psi.Environment.Remove("https_proxy");
            psi.Environment.Remove("HTTPS_PROXY");
            psi.Environment.Remove("ALL_PROXY");
            psi.Environment.Remove("all_proxy");
        }
        var p = Process.Start(psi);
        Log.Info(viaProxy ? $"ゲームを起動しました（プロキシ {psi.Environment["UNITY_PROXYSERVER"]} 経由・hosts 変更なし）" : "ゲームを起動しました");
        return p;
    }
}

/// <summary>
/// Offline login without replacing PCSDKUI.exe:
/// when the game starts its QuickSDK login window (PCSDKUI.exe), close that window and send
/// {"action":"init"} / {"action":"loginSuccess"} to the game's named pipe "\\.\pipe\quickpc&lt;pid&gt;" ourselves.
/// </summary>
public sealed class PipeLoginResponder
{
    readonly AppConfig _cfg;
    readonly HashSet<int> _handled = new();

    public PipeLoginResponder(AppConfig cfg) => _cfg = cfg;

    public void Start(CancellationToken ct) => _ = Task.Run(() => Loop(ct), ct);

    bool InGameDir(Process p)
    {
        try { return p.MainModule?.FileName?.StartsWith(_cfg.GameDir, StringComparison.OrdinalIgnoreCase) == true; }
        catch { return true; } // access denied: assume it's ours (name already matched)
    }

    async Task Loop(CancellationToken ct)
    {
        Log.Info("ログイン応答: ゲームのログイン画面 (PCSDKUI.exe) を待機中");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var sdk in Process.GetProcessesByName("PCSDKUI"))
                {
                    using (sdk)
                    {
                        if (_handled.Contains(sdk.Id) || !InGameDir(sdk)) continue;
                        _handled.Add(sdk.Id);
                        try { sdk.Kill(entireProcessTree: true); } catch { }
                        var game = Process.GetProcessesByName("launcher").FirstOrDefault(InGameDir);
                        if (game == null) { Log.Warn("ログイン応答: launcher.exe が見つかりません"); continue; }
                        Log.Info($"ログイン応答: ログイン画面を閉じ、ゲーム (pid {game.Id}) に自動ログインを送信");
                        _ = Task.Run(() => SendLogin(game.Id, ct), ct);
                    }
                }
            }
            catch (Exception e) { Log.Warn($"ログイン応答: {e.Message}"); }
            try { await Task.Delay(150, ct); } catch (OperationCanceledException) { break; }
        }
    }

    async Task SendLogin(int pid, CancellationToken ct)
    {
        if (!await Send(pid, "{\"action\":\"init\",\"params\":{}}", ct)) return;
        await Task.Delay(500, ct);
        var login = JsonSerializer.Serialize(new
        {
            action = "loginSuccess",
            @params = new { authToken = "offline-" + _cfg.Uid, timeleft = "-1", uid = _cfg.Uid, userToken = "offline-" + _cfg.Uid, username = _cfg.Username },
        });
        if (await Send(pid, login, ct)) Log.Info("ログイン応答: loginSuccess 送信完了");
    }

    public static async Task<bool> Send(int pid, string json, CancellationToken ct)
    {
        var name = $"quickpc{pid}";
        for (int i = 0; i < 100 && !ct.IsCancellationRequested; i++)
        {
            try
            {
                using var c = new NamedPipeClientStream(".", name, PipeDirection.InOut);
                await c.ConnectAsync(1000, ct);
                var data = Encoding.UTF8.GetBytes(json);
                await c.WriteAsync(data, ct);
                await c.FlushAsync(ct);
                try { c.WaitForPipeDrain(); } catch { }
                await Task.Delay(100, ct);
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch { await Task.Delay(200, ct); }
        }
        Log.Warn($"ログイン応答: パイプ {name} に接続できませんでした");
        return false;
    }
}
