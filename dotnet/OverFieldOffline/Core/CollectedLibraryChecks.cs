using System.Text.Json;
namespace OverFieldOffline.Core;
public static class CollectedLibraryChecks
{
    internal static bool GameFound()=>Directory.Exists(Path.Combine(AppConfig.Load().GameDir,"launcher_Data"));
    public static int Run()
    {
        if(!GameFound()){Console.WriteLine("SKIP: the game is not installed, its texts cannot be read");return 0;}
        int count=0;void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);count++;}
        var entries=CollectedLibrary.Entries;var save=new PlayerSave{SceneId=1,UserId=7123};save.Items[101]=17;
        Check(entries.Count==1167&&entries.Select(e=>e.Id).Distinct().Count()==entries.Count,"1167 uniquely identified original reading entries");
        Check(entries.Count(e=>e.Kind=="tape"&&e.Transcript.Length>0)>=200,"tape transcripts are read");
        Check(entries.All(e=>e.Title.Length>0)&&entries.Count(e=>e.Text.Length>0)>900,"every entry has a title, and the texts are read");
        Check(CollectedLibrary.Acquired(save).Count==0,"unacquired contents are not listed");
        var tape=entries.First(e=>e.Kind=="tape");var book=entries.First(e=>e.Kind=="book");
        save.Field.Collected[tape.Id]=1;save.Field.Collected[book.Id]=0;var snapshot=JsonSerializer.Serialize(save);
        var visible=CollectedLibrary.Acquired(save);Check(visible.Count==2&&visible.Any(e=>e.Id==book.Id),"acquired contents remain available even when collection reward is unclaimed");
        Check(JsonSerializer.Serialize(save)==snapshot,"reading does not alter save, rewards, currency, or scene");
        Check(entries.Where(e=>e.Scene==1002).Any(),"DLC collection IDs map to their actual field");
        var original=entries.First(e=>e.Id==10601001);save.Field.Collected[original.Id]=1;save.SceneId=1;
        Check(CollectionReader.Unavailable(save,original.Id)==null,"original screen opens for acquired contents in the matching field");
        save.SceneId=2;Check(CollectionReader.Unavailable(save,original.Id)!=null,"original screen refused in a different current field");
        var types=new Dictionary<string,uint>{["file"]=1,["collectible"]=2,["book"]=3,["tape"]=4,["data"]=6};
        Check(entries.All(e=>Field.CollectionType(e.Id)==types[e.Kind]),"every entry has the collection type of its kind, so the game has a screen or playback for it");
        save.SceneId=4;Check(entries.Where(e=>e.Scene==4).All(e=>{save.Field.Collected[e.Id]=1;return CollectionReader.Unavailable(save,e.Id)==null;}),"ベハイム・逆 (no mini-map) opens every entry");
        Console.WriteLine($"{count} library checks passed; no packets sent.");return 0;
    }
}
