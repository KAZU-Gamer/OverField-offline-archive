using System.Text;
using Protocol;

namespace OverFieldOffline.Core;

public sealed class CollectedEntry
{
    public uint Id {get;set;}
    public string Kind {get;set;}="";
    public string Title {get;set;}="";
    public string Text {get;set;}="";
    public string Transcript {get;set;}="";
    public uint Scene => Field.SceneOfCollection(Id);
    public override string ToString()=>$"{FieldMapData.KindName(Kind)}｜{Title} [{Id}]";
}

/// <summary>
/// Texts of the collectibles (資料・書籍・ファイル・テープ・収集品), read from the Japanese tables of the installed game. The tool
/// ships none of them.
/// </summary>
public static class CollectedLibrary
{
    const string Tables = "assets_development_excel_scripts_pbstaticconfigure_resbundle_pbstaticconfigure.bundle";
    static readonly object Gate = new();
    static (string Path, List<CollectedEntry> Entries)? _read;

    public static List<CollectedEntry> Entries
    {
        get
        {
            lock (Gate)
            {
                var game = new GameBundles(AppConfig.Load().GameDir);
                var path = game.Need(game.Find(Tables));
                if (_read?.Path != path) _read = (path, Read(path));
                return _read.Value.Entries;
            }
        }
    }

    public static List<CollectedEntry> Acquired(PlayerSave save)
    {
        var all = Entries;
        lock (save) return all.Where(e => save.Field.Collected.ContainsKey(e.Id)).OrderBy(e => e.Scene).ThenBy(e => e.Kind).ThenBy(e => e.Id).ToList();
    }

    static List<CollectedEntry> Read(string path)
    {
        using var bundle = new BundleFile(path);
        byte[]? strings = null, voices = null;
        foreach (var node in bundle.Nodes.Where(n => !n.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase)))
        {
            var file = new AssetFile(bundle, node);
            foreach (var id in file.Order.Where(id => file.Class(id) == AssetFile.TextAsset))
            {
                var asset = file.Read(id); var name = Encoding.UTF8.GetString((byte[])asset["m_Name"]);
                if (name == "String_Japanese") strings = (byte[])asset["m_Script"];
                if (name == "Voice_Japanese") voices = (byte[])asset["m_Script"];
            }
        }
        if (strings == null || voices == null) throw new InvalidDataException("ゲームのデータに日本語の文章が見つかりません。");
        var text = CollectTexts.Parser.ParseFrom(strings);
        static Dictionary<int, IList<string>> Rows(CollectTextRows r) => r.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => (IList<string>)g.Last().Text);
        var names = Rows(text.ItemName);
        var tapes = CollectVoices.Parser.ParseFrom(voices).Tape.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.Last());
        var table = GameData.LoadTable<AllCollectionItemDatas>("CollectionItem");
        var items = table.CollectionItem.Datas.ToDictionary(x => x.ID);
        var o = new List<CollectedEntry>();
        void Add(string kind, CollectTextRows rows, IEnumerable<(int Id, int Text, int Sound)> list)
        {
            var bodies = Rows(rows);
            foreach (var (id, textId, sound) in list)
            {
                if (!items.TryGetValue(id, out var item)) continue;
                var body = string.Join("\n\n", (bodies.GetValueOrDefault(textId) ?? Array.Empty<string>()).Where(t => t.Length > 0));
                var first = body.Split('\n').Select(t => t.Trim()).FirstOrDefault(t => t.Length > 0) ?? "";
                var name = new[] { item.ItemID, item.ID }.Select(i => names.GetValueOrDefault(i)?.FirstOrDefault()).FirstOrDefault(n => n != null);
                // 書籍 and 資料 share a few item names: their first line tells them apart
                var title = kind is "book" or "data" && first.Length > 0 ? Cut(first, 80) : name ?? (first.Length > 0 ? Cut(first, 50) : id.ToString());
                o.Add(new() { Id = (uint)id, Kind = kind, Title = title, Text = body, Transcript = tapes.TryGetValue(sound, out var v) ? Transcript(v) : "" });
            }
        }
        Add("file", text.File, table.CollectionItemFile.Datas.Select(r => (r.ID, r.TextID, 0)));
        Add("book", text.Book, table.CollectionItemBook.Datas.Select(r => (r.ID, r.TextID, 0)));
        Add("data", text.Data, table.CollectionItemData.Datas.Select(r => (r.ID, r.TextID, 0)));
        Add("tape", text.Tape, table.CollectionItemTape.Datas.Select(r => (r.ID, r.TextID, r.Sound)));
        Add("collectible", text.Item, table.CollectionItemItem.Datas.Select(r => (r.ID, r.TextID, 0)));
        return o;
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];

    static string Transcript(CollectVoiceRow v) => string.Join("\n\n", v.TextContent.Select((t, i) => (t, i)).Where(x => x.t.Length > 0).Select(x =>
        (x.i < v.TextStartTime.Count ? FormattableString.Invariant($"[{v.TextStartTime[x.i]:F1}秒] ") : "")
        + (x.i < v.TextSpeaker.Count && v.TextSpeaker[x.i].Length > 0 ? v.TextSpeaker[x.i] + "：" : "") + x.t));
}
