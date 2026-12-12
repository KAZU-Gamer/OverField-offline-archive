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
/// FireworksPartyMono.OnDisable stops the music (5 s fade), so the music ends at 900 s. The duration here is 960 s
/// (only the client's check whether to play at all; it does not stop the show).
/// Here the GUI starts it at any time: the in-game clock goes to night first (Fireworks_Party_StartGameTime 20:00).
/// </summary>
public static class Fireworks
{
    public const uint Scene = 9999;
    public const uint Duration = 960;

    /// <summary>For the log / GUI: fireworks about 10 min (0..570 s + the last piece), music to 900 s.</summary>
    public const string Length = "花火は約 10 分、BGM は約 15 分";

    /// <summary>The shows offered in the GUI (10005 / 10006 need the rewritten table, FireworksPatch).</summary>
    public static readonly (uint Id, string Label)[] Shows =
    {
        (FireworksPatch.Normal, "通常"), (FireworksPatch.Christmas, "クリスマス"), (FireworksPatch.HorseYear, "午年"),
    };

    static FireworksInfo? _active;

    static long NowSec(PlayerSave s) => new DateTimeOffset(Commerce.Now(s)).ToUnixTimeSeconds();

    static int NightHour => (int)GameData.ConfigInt("Fireworks_Party_StartGameTime", 20);

    /// <summary>The show in progress (for SceneData), or null.</summary>
    public static FireworksInfo? Current(PlayerSave s) =>
        _active is { } a && NowSec(s) < a.FireworksStartTime + a.FireworksDurationTime ? a : null;

    /// <summary>GUI: night in ロータ, then the show (sent at once when the player is in ロータ).</summary>
    public static List<OutMsg> Start(PlayerSave s, uint id)
    {
        var label = Shows.FirstOrDefault(x => x.Id == id).Label ?? id.ToString();
        if (id != FireworksPatch.Normal && !FireworksPatch.Applied)
            Log.Warn($"花火大会：{label} の演出は表を追加できていないため、通常の演出になります");
        GardenEnv.SetHour(s, NightHour);
        _active = new FireworksInfo { FireworksId = id, FireworksDurationTime = Duration, FireworksStartTime = NowSec(s) };
        var o = new List<OutMsg> { OutMsg.Of(GardenEnv.TodNotice(s)) };
        if (s.SceneId == Scene)
        {
            o.Add(OutMsg.Of(new FireworksStartNotice { Status = StatusCode.Ok, FireworksInfo = _active }));
            Log.Info($"花火大会（{label}）を始めました。ゲーム内を {NightHour}:00 にしました（{Length}）");
        }
        else Log.Info($"花火大会（{label}）を始めました。ガーデン・ロータに入ると見られます（{Length}）。ゲーム内を {NightHour}:00 にしました");
        return o;
    }
}
