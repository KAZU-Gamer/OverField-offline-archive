namespace OverFieldOffline.Core;

/// <summary>
/// Several accounts (セーブデータ) side by side. The one in use stays in data/ (save.json, replay.json) so every other
/// part of the tool is unchanged; the others wait in saves/&lt;name&gt;/. Switching (only while the server is stopped)
/// moves the current files into saves/&lt;current&gt;/ and the chosen slot's files into data/. An empty slot starts a new
/// account. The name of the slot in use is kept in saves/active.txt (default 既定).
/// </summary>
public static class SaveSlots
{
    public const string Default = "既定";
    static readonly string[] Files = { "save.json", "replay.json" };

    public static string Dir => Path.Combine(AppConfig.BaseDir, "saves");
    static string ActiveFile => Path.Combine(Dir, "active.txt");

    public static string Active
    {
        get { try { var t = File.Exists(ActiveFile) ? File.ReadAllText(ActiveFile).Trim() : ""; return t.Length > 0 ? t : Default; } catch { return Default; } }
        private set { Directory.CreateDirectory(Dir); File.WriteAllText(ActiveFile, value); }
    }

    /// <summary>All slot names, the one in use first.</summary>
    public static List<string> List()
    {
        var l = new List<string> { Active };
        if (Directory.Exists(Dir))
            l.AddRange(Directory.GetDirectories(Dir).Select(Path.GetFileName).Where(n => n != null && n != Active).Select(n => n!).OrderBy(n => n));
        return l;
    }

    public static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 40 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name != "." && name != "..";

    /// <summary>Short description of a slot: player name, level, UID (from its save.json).</summary>
    public static string Describe(string name)
    {
        var dir = name == Active ? AppConfig.DataDir : Path.Combine(Dir, name);
        var path = Path.Combine(dir, "save.json");
        if (!File.Exists(path)) return Path.Exists(Path.Combine(dir, "replay.json")) ? "記録アカウント" : "空（新規アカウント）";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind != System.Text.Json.JsonValueKind.Null ? v.ToString() : "";
            var pn = S("Name");
            var uid = S("PlayerLabel") is { Length: > 0 } l && l != "0" ? l : S("UserId");
            return $"{(pn.Length > 0 ? pn : "（設定の名前）")} Lv{S("Level")} UID {uid}";
        }
        catch { return "読み込めない save.json"; }
    }

    /// <summary>Use another slot (created empty when it does not exist). The server must be stopped.</summary>
    public static void Switch(string name)
    {
        if (!ValidName(name)) throw new ArgumentException($"スロット名「{name}」は使えません");
        var cur = Active;
        if (name == cur) return;
        Directory.CreateDirectory(AppConfig.DataDir);
        var curDir = Path.Combine(Dir, cur);
        Directory.CreateDirectory(curDir);
        foreach (var f in Files)
        {
            var src = Path.Combine(AppConfig.DataDir, f);
            var dst = Path.Combine(curDir, f);
            if (File.Exists(dst)) File.Delete(dst);
            if (File.Exists(src)) File.Move(src, dst);
        }
        var next = Path.Combine(Dir, name);
        if (Directory.Exists(next))
        {
            foreach (var f in Files)
            {
                var src = Path.Combine(next, f);
                if (File.Exists(src)) File.Move(src, Path.Combine(AppConfig.DataDir, f));
            }
            if (!Directory.EnumerateFileSystemEntries(next).Any()) Directory.Delete(next);
        }
        Active = name;
        Log.Info($"セーブデータを「{cur}」から「{name}」に切り替えました（{Describe(name)}）");
    }

    /// <summary>Copy the slot in use under a new name (the copy is not used until switched to).</summary>
    public static void CopyCurrent(string name)
    {
        if (!ValidName(name) || name == Active || Directory.Exists(Path.Combine(Dir, name))) throw new ArgumentException($"スロット名「{name}」は使えないか、既にあります");
        var dst = Path.Combine(Dir, name);
        Directory.CreateDirectory(dst);
        foreach (var f in Files)
        {
            var src = Path.Combine(AppConfig.DataDir, f);
            if (File.Exists(src)) File.Copy(src, Path.Combine(dst, f));
        }
        Log.Info($"セーブデータ「{Active}」を「{name}」として複製しました");
    }

    /// <summary>Delete a slot that is not in use (its folder goes to the recycle bin when possible).</summary>
    public static void Delete(string name)
    {
        if (name == Active) throw new ArgumentException("使用中のセーブデータは削除できません。先に別のスロットへ切り替えてください");
        var dir = Path.Combine(Dir, name);
        if (!Directory.Exists(dir)) return;
        // to the recycle bin only (never a permanent delete): on failure the folder stays
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        Log.Info($"セーブデータ「{name}」を削除しました（ごみ箱へ）");
    }
}
