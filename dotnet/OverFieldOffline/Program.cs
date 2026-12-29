using System.Runtime.InteropServices;
using OverFieldOffline.Core;

namespace OverFieldOffline;

static class Program
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    /// <summary>
    /// GUI by default. Command line (for scripts / elevated helper):
    ///   restore                 remove leftovers of the old hosts method (hosts entry, swapped SDK, code patch) [admin]
    ///   run | capture           headless server (Ctrl+C / kill to stop)
    ///   import [dir...]         captures -> data/replay.json
    ///   status
    ///   env                     ロータ season / day-night / weather and the gathering period (Time 1…16)
    ///   slot [name | copy name | delete name]   list / switch / copy / delete save slots (server stopped)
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
                case "restore": return Restore(cfg);
                case "collected-library-check": return CollectedLibraryChecks.Run();
                case "field-map-check": return FieldMapChecks.Run();
                case "companion-check": return Companion.Check(); // heights of the ground against the starting points of the fields
                case "companion": // companion [serve]: the window of the companion alone; serve: with the server
                    ApplicationConfiguration.Initialize();
                    var companionHost = new ServerHost();
                    if (args.Length > 1 && args[1] == "serve") companionHost.Start(cfg, ServerMode.Offline);
                    Application.Run(new UI.CompanionForm(companionHost));
                    companionHost.Stop();
                    return 0;
                case "field-map": // field-map [scene]: the 3D map alone
                    ApplicationConfiguration.Initialize();
                    Application.Run(new UI.FieldMap3DForm(new ServerHost(), scene: args.Length > 1 ? uint.Parse(args[1]) : 4));
                    return 0;
                case "paypatch":
                {
                    var op = args.Length > 1 ? args[1] : "status";
                    if (op == "apply") Log.Info(PayPatch.Apply(cfg.GameDir));
                    else if (op == "restore") Log.Info(PayPatch.Restore(cfg.GameDir) ? "復元しました" : "変更なし");
                    Console.WriteLine("コードパッチ: " + PayPatch.State(cfg.GameDir));
                    return 0;
                }
                case "status": Console.WriteLine(Status(cfg)); return 0;
                case "update": // 新しい版の確認（GitHub のリリース）
                {
                    var r = UpdateCheck.NewerAsync().GetAwaiter().GetResult();
                    Console.WriteLine(r == null ? $"v{UpdateCheck.Label} は最新です（または確認できませんでした）" : $"新しいバージョン {r.Tag} があります: {r.Url}");
                    return 0;
                }
                case "launch": GameLauncher.Launch(cfg, viaProxy: true); return 0;
                case "channels":
                    for (uint ch = 1; ch <= cfg.OpenChannelCount; ch++)
                    {
                        var th = Garden.ThemeFor(cfg, ch);
                        Console.WriteLine($"{Garden.NoFurnitureBase + ch}\t{(th == null ? "現在の日付（公式の予定どおり）" : th.Label)}\t{th?.At:yyyy-MM-dd HH:mm}");
                    }
                    Console.WriteLine($"（1～{cfg.OpenChannelCount} を指定しても {Garden.NoFurnitureBase + 1}～{Garden.NoFurnitureBase + cfg.OpenChannelCount} へ。ロータの常設のイベント家具は出ない）");
                    return 0;
                case "grant":
                {
                    var st = new Store();
                    Handlers.GrantFromTool(st.Save, uint.Parse(args[1]), args.Length > 2 ? long.Parse(args[2]) : 1);
                    st.Persist();
                    Log.Info($"付与: {GameData.ItemName(int.Parse(args[1]))} x{(args.Length > 2 ? args[2] : "1")}");
                    return 0;
                }
                case "pool": // pool <boxId|poolId>: reward pool of a chest and its groups (debug)
                {
                    var sv = new Store().Save;
                    var id = uint.Parse(args[1]);
                    var pool = Field.BoxPool(id) is var bp && bp != 0 ? bp : (int)id;
                    var wl = Field.ByWorldLevel(sv, pool);
                    Console.WriteLine($"box {id} -> pool {pool} -> WL{sv.WorldLevel} {wl}");
                    if (GameData.RewardItemPools.TryGetValue((int)id, out var one))
                        foreach (var i in one.RewardItemPoolGroup) Console.WriteLine($"  {i.ItemID} {GameData.ItemName(i.ItemID)} Lv{i.MinLevelLimit}-{i.MaxLevelLimit}");
                    if (GameData.RewardPools.TryGetValue(wl, out var rp))
                        foreach (var g in rp.RewardPoolGroup)
                            if (GameData.RewardItemPools.TryGetValue(g.RewardPoolGroupID, out var ip))
                                Console.WriteLine($"  {g.RewardPoolGroupID}: " + string.Join(", ", ip.RewardItemPoolGroup.Select(i => $"{i.ItemID} {GameData.ItemName(i.ItemID)}")));
                    return 0;
                }
                case "laplace": // ラプラスツリーの収集実績と条件・現在値（調査用）
                {
                    var sv = new Store().Save;
                    foreach (var id in Laplace.AllAchieveIds())
                        if (GameData.Achieves.TryGetValue((int)id, out var a))
                            Console.WriteLine($"{id}	{(Pb.EAchieveCondition)a.NewAchieveCondition}	[{string.Join(",", a.Param)}]	x{a.CountParam}	now {Laplace.Count(sv, id)}");
                    return 0;
                }
                case "env": Console.WriteLine("ロータ: " + GardenEnv.Describe(new Store().Save)); return 0;
                case "slot":
                {
                    if (args.Length == 2) SaveSlots.Switch(args[1]);
                    else if (args.Length == 3 && args[1] == "copy") SaveSlots.CopyCurrent(args[2]);
                    else if (args.Length == 3 && args[1] == "delete") SaveSlots.Delete(args[2]);
                    foreach (var n in SaveSlots.List())
                        Console.WriteLine($"{(n == SaveSlots.Active ? "*" : " ")} {n}	{SaveSlots.Describe(n)}");
                    return 0;
                }
                case "banner":
                {
                    var st = new Store();
                    Commerce.SetBannerPeriod(st.Save, args.Length > 1 ? int.Parse(args[1]) : 0);
                    st.Persist();
                    Log.Info($"ガチャ期間: {(args.Length > 1 ? args[1] : "現在")} (offset {st.Save.ClockOffsetMs} ms)");
                    foreach (var line in Commerce.PeriodSummary(st.Save)) Log.Info(line);
                    return 0;
                }
                case "bless":
                {
                    // bless        -> list the wish trees
                    // bless <id>   -> move the clock into that tree's period (0 = real time)
                    if (args.Length == 1)
                    {
                        foreach (var t in Bless.Trees.Value) Console.WriteLine(t.Label);
                        return 0;
                    }
                    var st = new Store();
                    Bless.SetPeriod(st.Save, uint.Parse(args[1]));
                    st.Persist();
                    Log.Info($"祈願の木: {Bless.Find(uint.Parse(args[1]))?.Label ?? "現在"} の期間にしました (offset {st.Save.ClockOffsetMs} ms)");
                    foreach (var line in Commerce.PeriodSummary(st.Save)) Log.Info(line);
                    return 0;
                }
                case "event":
                {
                    // event              -> list the event fields
                    // event <npc|dungeon> -> move the clock into that event's period (0 = real time)
                    if (args.Length == 1)
                    {
                        foreach (var e in EventField.Events.Value) Console.WriteLine(e.Label);
                        return 0;
                    }
                    var st = new Store();
                    EventField.SetPeriod(st.Save, uint.Parse(args[1]));
                    st.Persist();
                    Log.Info($"イベント: {EventField.Find(uint.Parse(args[1]))?.Label ?? "現在"} の期間にしました (offset {st.Save.ClockOffsetMs} ms)");
                    foreach (var line in Commerce.PeriodSummary(st.Save)) Log.Info(line);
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
                    foreach (var line in Commerce.PeriodSummary(st.Save)) Log.Info(line);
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
                    // Ctrl+C, or the file data/stop (lets scripts stop the server cleanly)
                    var stopFile = Path.Combine(AppConfig.DataDir, "stop");
                    try { File.Delete(stopFile); } catch { }
                    while (!done.Wait(1000))
                        if (File.Exists(stopFile)) { try { File.Delete(stopFile); } catch { } break; }
                    host.Stop();
                    if (args[0] == "capture" && host.CaptureDir != null)
                    {
                        var r = Importer.Import(new[] { host.CaptureDir }, cfg.GatePort);
                        Log.Info($"取り込み完了: requests={r.Requests}");
                    }
                    return 0;
                }
                default:
                    Console.WriteLine("usage: OverFieldOffline.exe [run|capture|launch|import|status|paypatch [apply|restore]|grant|banner|pass|channels|restore]");
                    return 2;
            }
        }
        catch (Exception e)
        {
            Log.Error(e.Message);
            return 1;
        }
    }

    /// <summary>Executed elevated. Removes what the old hosts method (removed in 0.3) left behind. Exit code 0 = ok.</summary>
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
            $"旧 hosts 設定  : {(SystemOps.HostsInstalled() ? "残っています（restore で削除）" : "なし")}",
            $"ログインSDK    : {SystemOps.SdkState(cfg.GameDir)}",
            $"コードパッチ   : {PayPatch.State(cfg.GameDir)}",
            $"キャプチャ     : {(st.HasCapture ? $"{st.Replay.Sequences.Count} 種類のリクエスト" : "なし（新規アカウント生成）")}",
            $"データ保存先   : {AppConfig.BaseDir}");
    }
}
