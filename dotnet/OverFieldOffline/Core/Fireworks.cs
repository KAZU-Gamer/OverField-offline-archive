using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// ロータの花火大会 (0.5.0.1). The live server started it at real 20:00 (GlobalConfig Fireworks_Party_StartRealTime 20,
/// Text Firework_Info_Tips 「リアル時間の今夜{0}時 ガーデン・ロータが夜になってから」) with FireworksStartNotice
/// {fireworksId, fireworksDurationTime (s), fireworksStartTime (unix s)}; SceneData.fireworksInfo carries it for a
/// player entering ガーデン・ロータ (scene 9999) later.
/// The client (FireworksPartySystem.OnGetFireworksInfo) plays it while now (its server clock, with the player offset)
/// is on the same day as the start and before start + duration, and starts the timeline at now − start (a late joiner
/// skips the slots already past and starts the next one at once). Each show is a timeline of 31 slots 30 s apart
/// (0..900 s, FireworksPartyTimeline asset): fireworks in slots 0..19 (0..570 s, the last one the show's special piece:
/// 樱花 / 圣诞 / 新年), slots 20..30 empty. FireworksPartyMono.PlayIndexEffect → FireworkEvent.OnFireworksPlay plays the
/// FireworkBGM entry whose id equals the slot index (ids 0..29, a new song at 0 / 150 / 300 / 480 / 630 s; the same
/// song again keeps its position). After the last slot (900 s) the timeline destroys the show object, and
/// FireworksPartyMono.OnDisable stops the music (5 s fade), so the music ends at 900 s. The duration sent is that 900 s
/// (the client only uses it to decide whether to play at all; a player entering later gets nothing).
/// Here the GUI starts it at any time: the in-game clock goes to night first (Fireworks_Party_StartGameTime 20:00) and
/// stays there for the whole show. The client runs its clock itself (×48) and takes a server TOD_UPDATE that is behind
/// it by more than 1 real second (PlayerSystem.OnServerSceneSyncDataCallback: (server − local) × Tod_Diurnal_Cycle /
/// 86400 &lt; −1 → SetTimeLineByServer), so the night is held by sending 20:00 again every few seconds. At 900 s (the
/// music stops) the show ends here too: the hold is released and the clock runs on from 20:00.
/// </summary>
public static class Fireworks
{
    public const uint Scene = 9999;
    public const uint Duration = 900;

    /// <summary>How often the night is sent again during the show (the client drifts 4 game minutes in 5 s).</summary>
    public static TimeSpan HoldEvery = TimeSpan.FromSeconds(5);

    /// <summary>For the log / GUI: fireworks about 10 min (0..570 s + the last piece), music to 900 s.</summary>
    public const string Length = "花火は約 10 分、BGM は約 15 分";

    /// <summary>The shows offered in the GUI (10005 / 10006 need the rewritten table, FireworksPatch).</summary>
    public static readonly (uint Id, string Label)[] Shows =
    {
        (FireworksPatch.Normal, "通常"), (FireworksPatch.Christmas, "クリスマス"), (FireworksPatch.HorseYear, "午年"),
    };

    static FireworksInfo? _active;
    static CancellationTokenSource? _hold;

    /// <summary>The clock the client plays the show by (server time + the offset sent to it, PlayerTimeOffset).</summary>
    static long NowSec(PlayerSave s) => (Commerce.RealNowMs + Commerce.ClientOffset(s)) / 1000;

    /// <summary>The start is set a little ahead: the client waits for it (HandleFireworksTimeline WaitUntil), then skips
    /// every slot whose time is below the whole seconds already past. Starting at "now" (rounded down, plus the delay
    /// of the notice) made it skip slot 0: the first firework was missing and 99-08 started 30 s late in the timeline,
    /// so it was cut at 2:00 instead of 2:30.</summary>
    const int Lead = 3;

    static int NightHour => (int)GameData.ConfigInt("Fireworks_Party_StartGameTime", 20);

    /// <summary>The show in progress (for SceneData), or null.</summary>
    public static FireworksInfo? Current(PlayerSave s) =>
        _active is { } a && NowSec(s) < a.FireworksStartTime + a.FireworksDurationTime ? a : null;

    /// <summary>GUI: night in ロータ, then the show (sent at once when the player is in ロータ). With push (the server
    /// is running), the night is held until the end of the show, then the show ends.</summary>
    public static List<OutMsg> Start(PlayerSave s, uint id, Func<List<OutMsg>, Task>? push = null)
    {
        var label = Shows.FirstOrDefault(x => x.Id == id).Label ?? id.ToString();
        if (id != FireworksPatch.Normal && !FireworksPatch.Applied)
            Log.Warn($"花火大会：{label} の演出は表を追加できていないため、通常の演出になります");
        GardenEnv.SetHour(s, NightHour);
        _active = new FireworksInfo { FireworksId = id, FireworksDurationTime = Duration, FireworksStartTime = NowSec(s) + Lead };
        _hold?.Cancel();
        _hold = null;
        if (push != null) Hold(s, _active, push, (_hold = new CancellationTokenSource()).Token);
        var o = new List<OutMsg> { OutMsg.Of(GardenEnv.TodNotice(s)) };
        if (s.SceneId == Scene)
        {
            o.Add(OutMsg.Of(new FireworksStartNotice { Status = StatusCode.Ok, FireworksInfo = _active }));
            Log.Info($"花火大会（{label}）を始めました。ゲーム内を {NightHour}:00 にし、終わるまで夜のままにします（{Length}）");
        }
        else Log.Info($"花火大会（{label}）を始めました。ガーデン・ロータに入ると見られます（{Length}）。ゲーム内を {NightHour}:00 にし、終わるまで夜のままにします");
        return o;
    }

    /// <summary>During the show: 20:00 again every HoldEvery (pushed when in ロータ); at the end, clear the show.</summary>
    static void Hold(PlayerSave s, FireworksInfo show, Func<List<OutMsg>, Task> push, CancellationToken ct) => Task.Run(async () =>
    {
        var end = show.FireworksStartTime + show.FireworksDurationTime;
        while (true)
        {
            long left;
            lock (s) left = end - NowSec(s);
            var wait = left <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(left, HoldEvery.TotalSeconds));
            try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { return; }
            List<OutMsg> o = new();
            lock (s)
            {
                if (ct.IsCancellationRequested || _active != show) return;
                if (NowSec(s) >= end)
                {
                    _active = null;
                    Log.Info($"花火大会が終わりました（BGM が止まる時刻）。ゲーム内の時刻は {NightHour}:00 から進みます");
                    return;
                }
                GardenEnv.SetHour(s, NightHour);
                if (s.SceneId == Scene) o.Add(OutMsg.Of(GardenEnv.TodNotice(s)));
            }
            if (o.Count > 0) try { await push(o); } catch (Exception e) { Log.Warn("花火大会の夜を送れません: " + e.Message); }
        }
    }, ct);
}
