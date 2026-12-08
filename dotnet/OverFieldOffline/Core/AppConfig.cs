using System.Text.Json;
using System.Text.Json.Serialization;

namespace OverFieldOffline.Core;

public sealed class AppConfig
{
    public string GameDir { get; set; } = @"C:\Program Files (x86)\Steam\steamapps\common\OverField";
    public string BindHost { get; set; } = "127.0.0.1";
    public int DispatchPort { get; set; } = 18881;
    public int GatePort { get; set; } = 11001;
    public int LogPort { get; set; } = 21001;
    public string DispatchDomain { get; set; } = "dsp-global-of.inutan.com";
    /// <summary>Real dispatch IP (resolved before hosts redirect; fallback seen in client log).</summary>
    public string UpstreamDispatchIp { get; set; } = "150.5.132.155";
    public int UpstreamDispatchPort { get; set; } = 18881;
    public string Uid { get; set; } = "10000001";
    public string Username { get; set; } = "offline@local";
    public string PlayerName { get; set; } = "旅人";
    public string ServerId { get; set; } = "31000";
    public uint ServerTimeZone { get; set; } = 32400; // seconds (JST)
    public bool LogPackets { get; set; } = false;
    /// <summary>Ask GitHub at start whether a newer release exists (UpdateCheck).</summary>
    public bool CheckUpdate { get; set; } = true;
    /// <summary>ガーデン・ロータ: channels 1..N are open channels with official decorations.</summary>
    public uint OpenChannelCount { get; set; } = 30;
    /// <summary>Open channel -> RoomDecor ids (official decorations). Empty = n-th official decoration on channel n.</summary>
    public Dictionary<string, List<int>> OpenChannelDecor { get; set; } = new();
    /// <summary>Open channel -> SceneTheme config id (event stage). Empty = channel 2.. get every event stage in turn.</summary>
    public Dictionary<string, int> OpenChannelTheme { get; set; } = new();
    /// <summary>マイチャンネルの家具上限.</summary>
    /// <summary>Not used since 0.3 (the limit is in points: <see cref="FurniturePointLimit"/>).</summary>
    public uint FurnitureLimit { get; set; } = 100;
    /// <summary>Not used since 0.4.9: the limit is GlobalConfig HomeItemPointMax (50000) + 収納の達人 (see <see cref="FurniturePointOverride"/>).</summary>
    public uint FurniturePointLimit { get; set; } = 60000;
    /// <summary>Furniture points allowed in the my-channel garden; 0 = as the live server (50000 + skill 収納の達人).</summary>
    public uint FurniturePointOverride { get; set; }

    [JsonIgnore] public static string BaseDir { get; } = ResolveBaseDir();
    [JsonIgnore] public static string DataDir => Path.Combine(BaseDir, "data");
    [JsonIgnore] public static string LogDir => Path.Combine(BaseDir, "logs");
    [JsonIgnore] public static string CaptureDir => Path.Combine(BaseDir, "captures");
    [JsonIgnore] public static string ConfigPath => Environment.GetEnvironmentVariable("OF_CONFIG") ?? Path.Combine(BaseDir, "config.json");

    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true };

    static string ResolveBaseDir()
    {
        var env = Environment.GetEnvironmentVariable("OF_HOME");
        var dir = !string.IsNullOrEmpty(env) ? env : Path.Combine(AppContext.BaseDirectory, "OverFieldOffline_data");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath)) ?? new AppConfig();
        }
        catch (Exception e) { Log.Warn($"config.json 読込失敗: {e.Message}"); }
        var c = new AppConfig();
        c.Save();
        return c;
    }

    public void Save() => File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, Opt));
}
