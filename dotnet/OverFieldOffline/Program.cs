using System.Runtime.InteropServices;
using OverFieldOffline.Core;

namespace OverFieldOffline;

static class Program
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    /// <summary>
    /// GUI by default. Command line (for scripts / elevated helper):
    ///   setup offline|capture   hosts redirect (+ fake login SDK)        [admin]
    ///   restore                 undo hosts + SDK                          [admin]
    ///   run | capture           headless server (Ctrl+C / kill to stop)
    ///   import [dir...]         captures -> data/replay.json
    ///   status
    /// </summary>
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new UI.MainForm());
            return 0;
        }
        AttachConsole(-1);
        Log.Line += Console.WriteLine;
        Log.OpenFile(Path.Combine(AppConfig.LogDir, "server.log"));
        var cfg = AppConfig.Load();
        try
        {
            switch (args[0])
            {
                case "setup": return Setup(cfg, args.Length > 1 ? args[1] : "offline");
                case "restore": return Restore(cfg);
                case "paypatch":
                {
                    var op = args.Length > 1 ? args[1] : "status";
                    if (op == "apply") Log.Info(PayPatch.Apply(cfg.GameDir));
                    else if (op == "restore") Log.Info(PayPatch.Restore(cfg.GameDir) ? "復元しました" : "変更なし");
                    Console.WriteLine("コードパッチ: " + PayPatch.State(cfg.GameDir));
                    return 0;
                }
                case "status": Console.WriteLine(Status(cfg)); return 0;
                case "launch": GameLauncher.Launch(cfg, viaProxy: !cfg.UseHosts); return 0;
                case "channels":
                    for (uint ch = 1; ch <= cfg.OpenChannelCount; ch++)
                    {
                        var th = Garden.ThemeFor(cfg, ch);
                        Console.WriteLine($"{ch}\t{(th == null ? "現在の日付（公式の予定どおり）" : th.Label)}\t{th?.At:yyyy-MM-dd HH:mm}");
                    }
                    return 0;
                case "grant":
                {
                    var st = new Store();
                    Handlers.GrantFromTool(st.Save, uint.Parse(args[1]), args.Length > 2 ? long.Parse(args[2]) : 1);
                    st.Persist();
                    Log.Info($"付与: {GameData.ItemName(int.Parse(args[1]))} x{(args.Length > 2 ? args[2] : "1")}");
                    return 0;
                }
                case "banner":
                {
                    var st = new Store();
                    Commerce.SetBannerPeriod(st.Save, args.Length > 1 ? int.Parse(args[1]) : 0);
                    st.Persist();
                    Log.Info($"ガチャ期間: {(args.Length > 1 ? args[1] : "現在")} (offset {st.Save.ClockOffsetMs} ms)");
                    return 0;
                }
                case "pass":
                {
                    // pass                -> list seasons
                    // pass <id> [level]   -> move the clock into that season (and set the level)
                    if (args.Length == 1)
                    {
                        foreach (var p in BattlePass.Seasons.Value)
                            Console.WriteLine($"{p.ActivityId}	{p.PassId}	{p.ShopId}	{p.Open:yyyy-MM-dd}～{p.Close:yyyy-MM-dd}	Lv1有償 {GameData.ItemName((int)p.Levels[0].PaidItem)}");
                        return 0;
                    }
                    var st = new Store();
                    var season = BattlePass.Find(uint.Parse(args[1])) ?? throw new ArgumentException("通行証が見つかりません: " + args[1]);
                    BattlePass.SetPeriod(st.Save, season.ActivityId);
                    if (args.Length > 2) BattlePass.SetLevel(cfg, st.Save, season, int.Parse(args[2]));
                    st.Persist();
                    Log.Info($"通行証: {season.Label}（Activity {season.ActivityId}）の期間にしました{(args.Length > 2 ? $"／Lv{args[2]}" : "")}");
                    return 0;
                }
                case "import":
                {
                    var dirs = args.Length > 1 ? args[1..] : Directory.Exists(AppConfig.CaptureDir) ? Directory.GetDirectories(AppConfig.CaptureDir) : Array.Empty<string>();
                    var r = Importer.Import(dirs, cfg.GatePort);
                    Log.Info($"取り込み完了: packets={r.Packets} requests={r.Requests} responses={r.Responses} player={r.PlayerName}");
                    return 0;
                }
                case "run":
                case "capture":
                {
                    var host = new ServerHost();
                    host.Start(cfg, args[0] == "run" ? ServerMode.Offline : ServerMode.Capture);
                    var done = new ManualResetEventSlim();
                    Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.Set(); };
                    done.Wait();
                    host.Stop();
                    if (args[0] == "capture" && host.CaptureDir != null)
                    {
                        var r = Importer.Import(new[] { host.CaptureDir }, cfg.GatePort);
                        Log.Info($"取り込み完了: requests={r.Requests}");
                    }
                    return 0;
                }
                default:
                    Console.WriteLine("usage: OverFieldOffline.exe [run|capture|launch|import|status|paypatch [apply|restore]|grant|banner|pass|channels|setup offline|setup capture|restore]");
                    return 2;
            }
        }
        catch (Exception e)
        {
            Log.Error(e.Message);
            return 1;
        }
    }

    /// <summary>Executed elevated. Exit code 0 = ok.</summary>
    public static int Setup(AppConfig cfg, string mode)
    {
        if (!SystemOps.IsAdmin()) { Log.Error("管理者権限が必要です"); return 3; }
        var real = SystemOps.ResolveReal(cfg.DispatchDomain);
        if (real != null) { cfg.UpstreamDispatchIp = real; cfg.Save(); Log.Info($"実ディスパッチ IP: {real}"); }
        SystemOps.HostsAdd(new[] { cfg.DispatchDomain });
        Log.Info($"hosts: {cfg.DispatchDomain} -> 127.0.0.1");
        if (mode == "offline")
        {
            SystemOps.SdkInstallFake(cfg.GameDir, cfg.Uid, cfg.Username);
            Log.Info("PCSDKUI.exe を自動ログイン版に差し替え（元ファイルは PCSDKUI.exe.orig）");
            try { Log.Info(PayPatch.Apply(cfg.GameDir)); } catch (Exception e) { Log.Warn("課金の一時停止を解除できません: " + e.Message); }
        }
        else
        {
            if (SystemOps.SdkRestore(cfg.GameDir)) Log.Info("PCSDKUI.exe を元に戻しました");
            if (PayPatch.Restore(cfg.GameDir)) Log.Info("コードパッチを公式のものに戻しました");
        }
        return 0;
    }

    public static int Restore(AppConfig cfg)
    {
        if (!SystemOps.IsAdmin()) { Log.Error("管理者権限が必要です"); return 3; }
        Log.Info("hosts: " + (SystemOps.HostsRemove() ? "削除しました" : "変更なし"));
        Log.Info("PCSDKUI.exe: " + (SystemOps.SdkRestore(cfg.GameDir) ? "復元しました" : "変更なし"));
        Log.Info("コードパッチ: " + (PayPatch.Restore(cfg.GameDir) ? "復元しました" : "変更なし"));
        return 0;
    }

    public static string Status(AppConfig cfg)
    {
        var st = new Store();
        return string.Join(Environment.NewLine,
            $"ゲームフォルダ : {cfg.GameDir} {(Directory.Exists(cfg.GameDir) ? "(OK)" : "(見つかりません)")}",
            $"バージョン     : {SystemOps.ProgramVersion(cfg.GameDir)} / {SystemOps.PatchVersion(cfg.GameDir)}",
            $"hosts 転送     : {(SystemOps.HostsInstalled() ? "有効" : "無効")}",
            $"ログインSDK    : {SystemOps.SdkState(cfg.GameDir)}",
            $"コードパッチ   : {PayPatch.State(cfg.GameDir)}",
            $"キャプチャ     : {(st.HasCapture ? $"{st.Replay.Sequences.Count} 種類のリクエスト" : "なし（新規アカウント生成）")}",
            $"データ保存先   : {AppConfig.BaseDir}");
    }
}
