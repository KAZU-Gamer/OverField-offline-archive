using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace OverFieldOffline.Core;

public sealed class FieldMapMarker
{
    public uint Scene {get;set;}
    public string Kind { get; set; } = "";
    public uint Id { get; set; }
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public string Key => FormattableString.Invariant($"{Scene}:{Kind}:{Id}:{Index}:{X:R}:{Y:R}:{Z:R}");
    public int Number { get; set; }
    public override string ToString() => $"{FieldMapData.Symbol(Kind)} {FieldMapData.KindName(Kind)} #{Number}　高さ {Y:0}";
    public string ShortLabel => $"{FieldMapData.Symbol(Kind)}{Number}";
    public string Label => $"{FieldMapData.Symbol(Kind)} {FieldMapData.KindName(Kind)} #{Number} / ID {Id}{(Kind is "landmark" or "dungeon" ? $" {Name}" : "")}";
}
public sealed class FieldMapData
{
    public uint Scene { get; set; }
    public string Name { get; set; } = "";
    public double MinX { get; set; }
    public double MaxX { get; set; }
    public double MinY { get; set; }
    public double MaxY { get; set; }
    public double MinZ { get; set; }
    public double MaxZ { get; set; }
    public List<FieldMapMarker> Markers { get; set; } = new();
    public sealed record Choice(uint Scene,string Name) {public override string ToString()=>Name;}
    public static readonly Choice[] Choices={new(1,"桜庭の世界・昼"),new(2,"ベハイムの世界・正"),new(3,"桜庭の世界・夜"),new(4,"ベハイムの世界・逆"),new(5,"セルゲイの世界"),new(1001,"スノードーム"),new(1002,"鍋の世界"),new(1003,"学園"),new(9999,"ガーデン・ロータ")};
    public static string SceneName(uint scene) => Choices.FirstOrDefault(c=>c.Scene==scene)?.Name ?? FieldTravel.Destinations.FirstOrDefault(d=>d.Scene==scene)?.Name ?? $"シーン {scene}";
    static readonly System.Collections.Concurrent.ConcurrentDictionary<uint,Lazy<FieldMapData>> Maps=new();
    public static readonly Lazy<FieldMapData> Data=new(()=>ForScene(4));
    public static FieldMapData ForScene(uint scene)
    {
        if(!Choices.Any(c=>c.Scene==scene))throw new InvalidOperationException("対応するフィールド地図がありません。");
        return Maps.GetOrAdd(scene,id=>new Lazy<FieldMapData>(()=>Load(id))).Value;
    }
    static FieldMapData Load(uint scene)
    {
        using var st=Open(scene==4?"behaim_reverse.json":$"scene_{scene}.json");
        var data=JsonSerializer.Deserialize<FieldMapData>(st) ?? throw new InvalidDataException("立体地図を読み込めません。");
        if(data.Scene!=scene)throw new InvalidDataException("地図のフィールドが一致しません。");
        if(data.MaxY<=data.MinY){data.MinY=data.Markers.Min(m=>m.Y)-20;data.MaxY=data.Markers.Max(m=>m.Y)+20;}
        foreach(var marker in data.Markers.Where(m=>m.Kind=="landmark"))if(FieldGuideCatalog.AreaNames.Value.TryGetValue(marker.Id.ToString(),out var name))marker.Name=name;
        foreach(var point in FieldGuideCatalog.Entrances.Value.Where(p=>p.Scene==data.Scene))data.Markers.Add(new(){Kind="dungeon",Id=point.Id,Index=-1,Name=point.Name,X=point.X,Y=point.Y,Z=point.Z});
        foreach(var marker in data.Markers)marker.Scene=data.Scene;
        foreach(var group in data.Markers.GroupBy(m=>m.Kind)){int i=0;foreach(var m in group.OrderBy(m=>m.Id).ThenBy(m=>m.Index).ThenBy(m=>m.X).ThenBy(m=>m.Y).ThenBy(m=>m.Z))m.Number=++i;}
        return data;
    }
    public static Stream Open(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream("fieldmap."+name)
        ?? throw new FileNotFoundException("立体地図データがありません: "+name);
    public static string Symbol(string kind) => kind switch { "portal"=>"◎", "landmark"=>"▲", "spawn"=>"★", "chest"=>"■", "crystal"=>"◆", "gather"=>"♣", "file"=>"F", "tape"=>"T", "book"=>"B", "collectible"=>"C", "data"=>"D", "dungeon"=>"⇥", _=>"●" };
    public static string KindName(string kind) => kind switch
    {
        "chest"=>"宝箱", "crystal"=>"クリスタル", "portal"=>"ワープストップ", "landmark"=>"ランドマーク",
        "gather"=>"採集", "spawn"=>"開始地点", "file"=>"ファイル", "tape"=>"テープ", "book"=>"書籍",
        "collectible"=>"収集品", "data"=>"資料", "scenic"=>"絶景", "dungeon"=>"異変フィールド", "riddle"=>"謎解き", _=>kind
    };
    public static bool Collected(PlayerSave s,FieldMapMarker m) => m.Kind switch
    {
        "chest" => s.Field.Boxes.TryGetValue($"{m.Scene}:{m.Index}",out var b) && b.Opened && (b.NextRefreshMs==0 || b.NextRefreshMs>Commerce.RealNowMs),
        "landmark" => Unlocked(s,m),
        "spawn" or "gather" => false,
        "dungeon" => Unlocked(s,m),
        _ => s.Field.Collected.ContainsKey(m.Id)
    };
    /// <summary>Unlocked in the game: warp stop touched, landmark unlocked (State 1), 異変フィールド entrance registered.</summary>
    public static bool Unlocked(PlayerSave s,FieldMapMarker m) => m.Kind switch
    {
        "portal" => s.Field.Collected.ContainsKey(m.Id),
        "landmark" => s.Field.Areas.TryGetValue(m.Id,out var area) && area.State==1,
        "dungeon" => s.Field.Flags.ContainsKey(m.Id),
        _ => false
    };
    public static bool IsUnlockedDestination(PlayerSave s,FieldMapMarker marker) => ForScene(marker.Scene).Markers.Any(m=>m.Key==marker.Key && (m.Kind is "portal" or "landmark") && Unlocked(s,m));

}

public static class FieldMapPosition
{
    sealed class Stamp { public DateTime At; }
    static readonly ConditionalWeakTable<PlayerSave,Stamp> Stamps=new();
    public static void Record(PlayerSave s) => Stamps.GetOrCreateValue(s).At=DateTime.UtcNow;
    public static void Reset(PlayerSave s) => Stamps.GetOrCreateValue(s).At=DateTime.MinValue;
    public static DateTime Last(PlayerSave s) => Stamps.TryGetValue(s,out var t)?t.At:DateTime.MinValue;
}
