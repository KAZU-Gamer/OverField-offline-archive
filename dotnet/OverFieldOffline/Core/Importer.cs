using System.Text.Json;

namespace OverFieldOffline.Core;

/// <summary>Convert capture packet logs (packets*.jsonl) into data/replay.json.</summary>
public static class Importer
{
    /// <summary>
    /// The packet log may still be open for writing (the capture writer uses FileShare.ReadWrite); File.ReadLines asks
    /// for FileShare.Read only and failed with "being used by another process", so nothing was imported (2.12).
    /// </summary>
    static IEnumerable<string> ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, System.Text.Encoding.UTF8);
        string? line;
        while ((line = r.ReadLine()) != null) yield return line;
    }

    static readonly HashSet<string> Skip = new() { "PlayerPingReq", "PlayerPingRsp", "PlayerSceneRecordReq", "PlayerSceneRecordRsp" };
    /// <summary>Answers kept in full (ReplayData.All): one per life type / achievement group / bag page.</summary>
    static readonly HashSet<string> KeepAll = new() { "GetLifeInfoRsp", "GetAchieveOneGroupRsp", "GetWeaponRsp", "GetArmorRsp", "GetPosterRsp", "GetPetRsp", "GetAllCharacterEquipRsp", "ShopInfoRsp" };

    /// <summary>
    /// Pushed notices kept in full: SceneDataNotice comes once per scene visited, and the sequences keep only the
    /// last one of a request (investigation 2026-12-03: areas and collectibles of the other scenes were lost).
    /// </summary>
    static readonly HashSet<string> KeepAllNotices = new() { "SceneDataNotice" };

    /// <summary>Distinct request bodies kept per request name (the latest ones).</summary>
    const int MaxPairs = 300;
    /// <summary>
    /// replay.json layout: 2 = request/answer pairs and every SceneDataNotice are kept (2.15/2.17). An older
    /// replay.json is imported again from the kept captures when the server starts (Store.Reload).
    /// </summary>
    public const int Format = 2;

    public sealed record Result(int Packets, int Requests, int Responses, string? PlayerName, uint UserId);

    /// <summary>
    /// The gate port of a recording: the configured one when the file has named packets on it, otherwise the port that
    /// carried the login (PlayerMainDataRsp / VerifyLoginTokenReq), so a recording made before a port change still imports.
    /// </summary>
    static int RecordedGatePort(string file, int gatePort)
    {
        var named = new Dictionary<int, int>();
        int? login = null;
        foreach (var line in ReadShared(file))
        {
            JsonElement r;
            try { r = JsonDocument.Parse(line).RootElement; } catch { continue; }
            if (!r.TryGetProperty("port", out var pe) || !r.TryGetProperty("name", out var nm) || nm.ValueKind != JsonValueKind.String) continue;
            var port = pe.GetInt32();
            if (port == gatePort) return gatePort;
            named[port] = named.GetValueOrDefault(port) + 1;
            var name = nm.GetString();
            if (login == null && (name == "PlayerMainDataRsp" || name == "VerifyLoginTokenReq" || name == "PlayerLoginReq")) login = port;
        }
        return login ?? gatePort;
    }

    public static Result Import(IEnumerable<string> captureDirs, int gatePort)
    {
        var files = captureDirs.SelectMany(d => Directory.Exists(d) ? Directory.GetFiles(d, "packets*.jsonl") : Array.Empty<string>()).OrderBy(f => f).ToList();
        if (files.Count == 0) throw new FileNotFoundException("キャプチャ (packets.jsonl) が見つかりません");
        var replay = File.Exists(Store.ReplayPath)
            ? JsonSerializer.Deserialize<ReplayData>(File.ReadAllText(Store.ReplayPath)) ?? new()
            : new ReplayData();
        int n = 0; string? playerName = null; uint userId = 0;
        var all = new Dictionary<string, List<string>>();
        foreach (var fp in files)
        {
            var conns = new Dictionary<int, List<JsonElement>>();
            var port = RecordedGatePort(fp, gatePort);
            if (port != gatePort) Log.Warn($"{Path.GetFileName(Path.GetDirectoryName(fp))}: 記録時のゲートポート {port} で取り込みます（設定は {gatePort}）");
            foreach (var line in ReadShared(fp))
            {
                JsonElement r;
                try { r = JsonDocument.Parse(line).RootElement; } catch { continue; }
                if (r.GetProperty("port").GetInt32() != port) continue;
                if (!r.TryGetProperty("name", out var nm) || nm.ValueKind != JsonValueKind.String) continue;
                var c = r.GetProperty("conn").GetInt32();
                if (!conns.TryGetValue(c, out var l)) conns[c] = l = new();
                l.Add(r);
            }
            foreach (var recs in conns.Values)
            {
                string? current = null;
                var open = new Dictionary<string, List<ReplayEntry>>();
                var reqBody = new Dictionary<string, string>();
                foreach (var r in recs)
                {
                    var name = r.GetProperty("name").GetString()!;
                    if (Skip.Contains(name)) continue;
                    n++;
                    if (r.GetProperty("dir").GetString() == "C2S")
                    {
                        current = name;
                        open[name] = new();
                        reqBody[name] = r.GetProperty("body").GetString()!;
                        replay.Sequences[name] = open[name];
                        continue;
                    }
                    var entry = new ReplayEntry { Name = name, Body = r.GetProperty("body").GetString()! };
                    if (r.TryGetProperty("json", out var js))
                    {
                        if (name == "PlayerMainDataRsp" && (js.TryGetProperty("playerName", out var pn) || js.TryGetProperty("player_name", out pn))) playerName = pn.GetString();
                        if (name == "VerifyLoginTokenRsp" && (js.TryGetProperty("userId", out var uid) || js.TryGetProperty("user_id", out uid))) userId = uid.GetUInt32();
                    }
                    if (KeepAllNotices.Contains(name))
                    {
                        if (!all.TryGetValue(name, out var keepN)) all[name] = keepN = new();
                        if (!keepN.Contains(entry.Body)) keepN.Add(entry.Body);
                    }
                    if (name.EndsWith("Rsp"))
                    {
                        replay.Rsp[name] = entry.Body;
                        if (KeepAll.Contains(name))
                        {
                            if (!all.TryGetValue(name, out var keep)) all[name] = keep = new();
                            if (!keep.Contains(entry.Body)) keep.Add(entry.Body);
                        }
                        if (open.TryGetValue(name[..^3] + "Req", out var target))
                        {
                            if (!target.Any(e => e.Name == name) && reqBody.TryGetValue(name[..^3] + "Req", out var rq))
                            {
                                if (!replay.Pairs.TryGetValue(name[..^3] + "Req", out var pl)) replay.Pairs[name[..^3] + "Req"] = pl = new();
                                pl.RemoveAll(x => x.Req == rq);
                                pl.Add(new ReplayPair { Req = rq, Rsp = entry.Body });
                                if (pl.Count > MaxPairs) pl.RemoveRange(0, pl.Count - MaxPairs);
                            }
                            if (!target.Any(e => e.Name == name)) target.Insert(0, entry);
                            continue;
                        }
                    }
                    if (current != null) open[current].Add(entry);
                }
            }
        }
        // nothing of the game's traffic: stop before anything is written. ≤ 0.5.2 wrote an empty replay.json and reported
        // success (不具合 2026-12-14: the gate port had been changed after the recording)
        if (n == 0) throw new InvalidDataException("記録からゲームの通信を 1 件も取り込めませんでした（既存のデータは変更していません）");
        foreach (var (k, v) in all) replay.All[k] = v; // the latest recording's answers replace older ones
        replay.Meta["format"] = JsonSerializer.SerializeToElement(Format);
        if (playerName != null) replay.Meta["player_name"] = JsonSerializer.SerializeToElement(playerName);
        if (userId != 0) replay.Meta["user_id"] = JsonSerializer.SerializeToElement(userId);
        Directory.CreateDirectory(AppConfig.DataDir);
        // was the save already built from an earlier recording? (checked before the new replay makes Store seed it)
        bool seededBefore = false;
        try { if (File.Exists(Store.SavePath)) seededBefore = JsonSerializer.Deserialize<PlayerSave>(File.ReadAllText(Store.SavePath))?.CaptureSeeded == true; }
        catch { }
        File.WriteAllText(Store.ReplayPath, JsonSerializer.Serialize(replay));
        if (userId != 0)
        {
            var store = new Store();
            // a new recording replaces the local copy of the captured account
            if (seededBefore)
            {
                // keep what was done locally: back up, rebuild from the new recording, merge the local progress
                var backup = Path.Combine(AppConfig.DataDir, $"save_backup_{DateTime.Now:yyyyMMdd_HHmmss}.json");
                if (File.Exists(Store.SavePath)) File.Copy(Store.SavePath, backup, true);
                Log.Warn($"新しい記録を取り込みます。取り込み前の save.json を {Path.GetFileName(backup)} に保存し、ローカルでの進行を統合します");
                var old = store.Save;
                var fresh = new PlayerSave();
                CaptureSeed.Apply(fresh, store.Replay);
                CaptureSeed.Merge(fresh, old);
                store.Save = fresh;
            }
            store.Save.UserId = userId;
            store.Persist();
        }
        return new Result(n, replay.Sequences.Count, replay.Rsp.Count, playerName, userId);
    }
}
