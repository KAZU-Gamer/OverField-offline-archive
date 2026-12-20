using System.Text.Json;
namespace OverFieldOffline.Core;
public static class FieldMapChecks
{
    public static int Run()
    {
        int count=0;void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);count++;}
        var map=FieldMapData.Data.Value;
        Check(map.Markers.Select(m=>m.Key).Distinct().Count()==map.Markers.Count,"map identifiers remain unique");
        Check(map.Markers.Count(m=>m.Kind=="portal")==19,"19 warp stops are represented");
        Check(map.Markers.Count(m=>m.Kind=="dungeon")==20,"20 Behaim reverse anomaly entrances are represented");
        Check(FieldMapData.KindName("portal")=="ワープストップ","portal name agrees with original Japanese table");
        var save=new PlayerSave{SceneId=4,UserId=7207,Pos=new(){X=5847,Y=42729,Z=628}};
        var portal=map.Markers.First(m=>m.Kind=="portal");var area=map.Markers.First(m=>m.Kind=="landmark");
        Check(!FieldMapData.IsUnlockedDestination(save,portal)&&!FieldMapData.IsUnlockedDestination(save,area),"locked warp stops and landmarks cannot offer native transfer");
        save.Field.Collected[portal.Id]=1;save.Field.Areas[area.Id]=new(){SceneId=4,State=1};
        Check(FieldMapData.IsUnlockedDestination(save,portal)&&FieldMapData.IsUnlockedDestination(save,area),"unlocked original destinations can offer native map action");
        save.Field.Areas[area.Id].State=0;Check(!FieldMapData.IsUnlockedDestination(save,area),"landmark locked state is respected");
        var before=JsonSerializer.Serialize(save);foreach(var marker in map.Markers){FieldMapData.Collected(save,marker);FieldMapData.IsUnlockedDestination(save,marker);}
        Check(before==JsonSerializer.Serialize(save),"map queries preserve position and acquisition state");
        Check(FieldGuideCatalog.Entrances.Value.Count==100&&FieldGuideCatalog.Entrances.Value.All(e=>e.Dungeon!=0&&double.IsFinite(e.Y)),"100 original anomaly entrances with valid positions");
        Check(FieldMapData.Choices.Length==9 && FieldMapData.Choices.All(c=>c.Scene is not (20101 or 20105 or 1000)),"nine normal field maps exclude simulation and stage destinations");
        foreach(var choice in FieldMapData.Choices)
        {
            var current=FieldMapData.ForScene(choice.Scene);
            Check(current.Scene==choice.Scene && current.Markers.All(m=>m.Scene==choice.Scene),"field map marker ownership "+choice.Scene);
            if(!CollectedLibraryChecks.GameFound()){Console.WriteLine("SKIP: the game is not installed, no terrain for "+choice.Scene);continue;}
            var read=TerrainReader.Read(choice.Scene);
            Check(read.Length>=100_000*9 && read.All(float.IsFinite),$"terrain of {choice.Scene} is read from the game ({read.Length/9} triangles)");
        }
        var nightIndices=FieldMapData.ForScene(3).Markers.Where(m=>m.Kind=="chest").Select(m=>m.Index).ToHashSet();
        var firstChest=FieldMapData.ForScene(1).Markers.First(m=>m.Kind=="chest"&&nightIndices.Contains(m.Index));
        var otherChest=FieldMapData.ForScene(3).Markers.First(m=>m.Kind=="chest"&&m.Index==firstChest.Index);
        save.Field.Boxes[$"1:{firstChest.Index}"]=new(){Opened=true};
        Check(FieldMapData.Collected(save,firstChest)&&!FieldMapData.Collected(save,otherChest),"chest state is isolated between day and night fields");
        Console.WriteLine($"{count} map checks passed; no packets sent.");return 0;
    }
}
