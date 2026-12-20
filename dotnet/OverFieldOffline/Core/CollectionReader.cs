using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// Opens the game's own reader for a collectible that was already picked up (資料・書類・文献・コレクション), or plays its
/// tape, without the mini-map (ベハイムの世界・逆 has none). The client opens that screen from two places: the mini-map list
/// and the pick-up answer. Its handler of CollectingRsp (SceneCollectionsSystem.OnCollectedItemCallback) is called by
/// message id, checks no pending request, and every collectible of the loaded scene keeps its entity when collected. So
/// the answer to "pick up again" sent unasked opens the screen: it has no items, and nothing in the save changes.
/// The item must belong to the scene the player is in (the client looks it up there).
/// </summary>
public static class CollectionReader
{
    /// <summary>ベハイムの世界・逆, ステージ and ガーデン・ロータ have no mini-map; the M key does nothing useful there.</summary>
    public static bool HasMiniMap(uint scene) => scene is 1 or 2 or 3 or 5 or 1001 or 1002 or 1003;

    /// <summary>Collection types with a reader screen (1 書類, 2 コレクション, 3 文献, 6 資料) or playback (4 テープ).</summary>
    static bool Readable(uint type) => type is 1 or 2 or 3 or 4 or 6;

    /// <summary>Why the original cannot be opened now; null = it can.</summary>
    public static string? Unavailable(PlayerSave s, uint id)
    {
        lock (s)
        {
            if (!s.Field.Collected.ContainsKey(id)) return "取得済みの内容だけ開けます。";
            if (!Readable(Field.CollectionType(id))) return "この収集物には閲覧画面がありません。";
            if (s.DungeonId != 0) return "ダンジョンを出て、フィールドの通常画面に戻ってから開いてください。";
            if (s.SceneId != Field.SceneOfCollection(id)) return $"ゲーム内で「{FieldMapData.SceneName(Field.SceneOfCollection(id))}」へ移動してから開いてください。";
            return null;
        }
    }

    public static List<OutMsg> Open(PlayerSave s, uint id)
    {
        lock (s)
        {
            if (Unavailable(s, id) is { } why) throw new InvalidOperationException(why);
            Log.Info($"収集物 {id} {GameData.ItemName((int)id)} の原本をゲーム内で開きます");
            return Field.Collecting(s, new CollectingReq { ItemId = id }).Select(OutMsg.Of).ToList();
        }
    }
}
