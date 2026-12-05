using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// ガーデン・ロータの時間帯と天気。From the live recording of 2026-12-02 (SceneDataNotice / ServerSceneSyncDataNotice
/// TOD_UPDATE / GenericSceneB 4):
///   * tod_time = game seconds of the day (0 … 86400), running ×48 (one game day = 30 real minutes): 79776 = 22:09 and
///     the forecast asked at that moment starts at hour 22. (≤ 2.19 counted 61 s per game hour and wrapped at 70272.)
///   * GenericSceneBReq{generic_msg_id 4} (weather forecast) -> GenericSceneBRsp with 12 params, one per game hour from
///     the current one: intValue = hour (0 … 23), stringValue = WeatherType ("0" sunny, "1" rainy). The recording:
///     22–2 sunny, 3–9 rainy. Answering without params left the forecast panel empty (investigation 2026-12-05).
///   * SceneData.weatherType and SceneWeatherChangeNotice carry the current weather; here they come from the same
///     schedule as the forecast so the sky and the forecast agree.
/// The schedule itself (which hours rain) is not in the client data: blocks of 6 game hours, 30 % of them rainy (estimate).
/// The season follows the server date (the period / date chosen in the GUI, PlayerTimeOffsetNotice).
/// The GUI can set the hour and force sunny / rainy while the game runs (TOD_UPDATE / SceneWeatherChangeNotice).
/// </summary>
public static class GardenEnv
{
    static readonly DateTime Started = DateTime.UtcNow;
    public const int DaySeconds = 86400, Speed = 48;

    /// <summary>Game seconds since the server started (morning 08:00 at start) plus the hour set in the GUI.</summary>
    static long Total(PlayerSave? s) => (long)((DateTime.UtcNow - Started).TotalSeconds * Speed) + 8 * 3600 + (s?.TodOffsetSec ?? 0);

    public static uint Tod(PlayerSave? s) => (uint)(((Total(s) % DaySeconds) + DaySeconds) % DaySeconds);
    public static int Hour(PlayerSave? s) => (int)(Tod(s) / 3600);

    /// <summary>Move the in-game clock to the given hour (keeps running from there).</summary>
    public static void SetHour(PlayerSave s, int hour)
    {
        var cur = Tod(s);
        long want = Math.Clamp(hour, 0, 23) * 3600L;
        s.TodOffsetSec += (want - cur + DaySeconds) % DaySeconds;
    }

    static WeatherType Auto(long gameHour)
    {
        var block = Math.Floor(gameHour / 6.0);
        ulong h = (ulong)(long)block * 0x9E3779B97F4A7C15UL;
        h ^= h >> 29; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 32;
        return h % 100 < 30 ? WeatherType.Rainy : WeatherType.Sunny;
    }

    static WeatherType At(PlayerSave? s, long gameHour) => (s?.WeatherMode ?? 0) switch
    {
        1 => WeatherType.Sunny,
        2 => WeatherType.Rainy,
        _ => Auto(gameHour),
    };

    static long GameHour(PlayerSave? s) => (long)Math.Floor(Total(s) / 3600.0);

    public static WeatherType Weather(PlayerSave? s) => At(s, GameHour(s));

    public static GenericSceneBRsp Forecast(PlayerSave s)
    {
        var rsp = new GenericSceneBRsp { Status = StatusCode.Ok, GenericMsgId = 4 };
        var n = GameHour(s);
        for (int i = 0; i < 12; i++)
            rsp.Params.Add(new CommonParam { IntValue = (int)(((n + i) % 24 + 24) % 24), StringValue = ((int)At(s, n + i)).ToString() });
        return rsp;
    }

    // ---- 採取の時間区分 (MainCityGather.GatherRewardGroupWithTime.Time, investigation 2026-12-05 of GameAssembly):
    // GatheringSystem.get_TimePeriodDictionary numbers (season Spring..Winter, Day/Night, isRain false/true) 1..16 in
    // that nesting order; GetDayType counts 6:00 ≤ hour < 18:00 as day; the season comes from Weather.bytes by the
    // weekday of the server time, the day turning at 05:00 (月火 spring, 水木 summer, 金 autumn, 土日 winter). The client picks the reward id
    // itself (GetMainCityRewardID) from its own season / hour / weather, i.e. from what this server sends.
    public static readonly string[] SeasonNames = { "春", "夏", "秋", "冬" };

    public static int Season(PlayerSave s) => Commerce.ClientNow(s).AddHours(-5).DayOfWeek switch // the day turns at 05:00 like the daily reset
    {
        DayOfWeek.Monday or DayOfWeek.Tuesday => 0,
        DayOfWeek.Wednesday or DayOfWeek.Thursday => 1,
        DayOfWeek.Friday => 2,
        _ => 3,
    };

    public static bool IsDay(PlayerSave? s) => Hour(s) is >= 6 and < 18;

    /// <summary>Time 1…16 of MainCityGather for the current state.</summary>
    public static int Period(PlayerSave s) => Season(s) * 4 + (IsDay(s) ? 0 : 2) + (Weather(s) == WeatherType.Rainy ? 1 : 0) + 1;

    public static string Describe(PlayerSave s) =>
        $"{SeasonNames[Season(s)]}・{(IsDay(s) ? "昼" : "夜")}・{(Weather(s) == WeatherType.Rainy ? "雨" : "晴れ")}（{Hour(s)}時、採取の区分 {Period(s)}）";

    public static ServerSceneSyncDataNotice TodNotice(PlayerSave s)
    {
        var n = new ServerSceneSyncDataNotice { Status = StatusCode.Ok };
        var d = new ServerSceneSyncData();
        d.ServerData.Add(new SceneServerData { ActionType = SceneActionType.TodUpdate, TodTime = Tod(s) });
        n.Data.Add(d);
        return n;
    }

    public static SceneWeatherChangeNotice WeatherNotice(PlayerSave s) => new() { Status = StatusCode.Ok, WeatherType = Weather(s) };

    /// <summary>The weather turned since the last answer to this session: push it (called on the frequent scene sync).</summary>
    public static SceneWeatherChangeNotice? Changed(PlayerSave s, ref WeatherType? last)
    {
        var w = Weather(s);
        if (last == w) return null;
        bool first = last == null;
        last = w;
        return first ? null : new SceneWeatherChangeNotice { Status = StatusCode.Ok, WeatherType = w };
    }
}
