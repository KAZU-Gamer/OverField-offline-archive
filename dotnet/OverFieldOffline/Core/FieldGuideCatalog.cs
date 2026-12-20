using System.Text.Json;

namespace OverFieldOffline.Core;

public sealed class FieldGuidePoint
{
    public string Kind {get;set;}="";
    public uint Id {get;set;}
    public uint Dungeon {get;set;}
    public uint Scene {get;set;}
    public string SceneName {get;set;}="";
    public string Name {get;set;}="";
    public double X {get;set;}
    public double Y {get;set;}
    public double Z {get;set;}
    public override string ToString()=>$"{SceneName}｜{Name} [{Id}]";
}
public static class FieldGuideCatalog
{
    public static readonly Lazy<List<FieldGuidePoint>> Entrances=new(()=>
    {
        using var stream=FieldMapData.Open("travel_catalog.json");
        return JsonSerializer.Deserialize<List<FieldGuidePoint>>(stream)??new();
    });
    public static readonly Lazy<Dictionary<string,string>> AreaNames=new(()=>
    {
        using var stream=FieldMapData.Open("map_names.json");
        return JsonSerializer.Deserialize<Dictionary<string,string>>(stream)??new();
    });
}
