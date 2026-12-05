using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// 祈願の木 (BlessingTree). Everything is in the client table BlessingTree: each tree (defId) has an opening period and a
/// node list (BlessingTreeInfo: BoxID, RelateBoxID = the node that must be open first, ItemID × ItemCount to pay,
/// RewardItemID × RewardItemCount). Recording 2026-12-03:
///   * login: BlessTreeNotice { tress: defId -> { treeIds } } with every tree the player has touched
///   * BlessTreeUnlockReq { defId, treeId } -> BlessTreeUnlockRsp { defId, treeId, rewards } then BlessTreeNotice (all trees)
/// The client only shows the trees open at the server time; the GUI / "bless" command move the clock into a tree's period
/// (like the gacha banners), so past trees and their outfits can be obtained.
/// </summary>
public static class Bless
{
    static readonly Lazy<M.AllBlessingTreeDatas> Table = new(() => GameData.LoadTable<M.AllBlessingTreeDatas>("BlessingTree"));

    public sealed record Tree(uint Id, DateTime Open, DateTime Close, M.BlessingTreeInfoConfigure? Info)
    {
        public string Label
        {
            get
            {
                var best = Info?.BlessingTreeInfoGroupInfo.Where(n => GameData.Tag(n.RewardItemID) == (int)EBagItemTag.Fashion).Select(n => GameData.ItemName(n.RewardItemID)).FirstOrDefault();
                return $"[{Id}] {Open:yyyy-MM-dd} ～ {Close:MM-dd}{(best != null ? "  " + best : "")}";
            }
        }
    }

    public static readonly Lazy<List<Tree>> Trees = new(() =>
    {
        var infos = Table.Value.BlessingTreeInfo.Datas.ToDictionary(x => x.ID);
        return Table.Value.BlessingTree.Datas
            .Where(t => GameData.ParseTime(t.OpeningTime) != null && GameData.ParseTime(t.ClosingTime) != null)
            .Select(t => new Tree((uint)t.ID, GameData.ParseTime(t.OpeningTime)!.Value, GameData.ParseTime(t.ClosingTime)!.Value, infos.GetValueOrDefault(t.BlessingTreeInfoID)))
            .OrderBy(t => t.Open).ThenBy(t => t.Id).ToList();
    });

    public static Tree? Find(uint id) => Trees.Value.FirstOrDefault(t => t.Id == id);

    /// <summary>Move the server clock to 12 hours after the tree opens (0 = real time).</summary>
    public static void SetPeriod(PlayerSave s, uint id)
    {
        var t = id == 0 ? null : Find(id);
        s.ClockOffsetMs = t == null ? 0 : (long)(t.Open.AddHours(12) - DateTime.Now).TotalMilliseconds;
    }

    /// <summary>Trees opened by the captured account: login BlessTreeNotice and the later unlocks.</summary>
    public static void Seed(PlayerSave s, Store store)
    {
        foreach (var e in store.SequenceFor("PlayerMainDataReq") ?? new())
        {
            if (e.Name != nameof(BlessTreeNotice)) continue;
            var n = BlessTreeNotice.Parser.ParseFrom(e.Body);
            foreach (var (def, info) in n.Tress) Nodes(s, def).UnionWith(info.TreeIds);
        }
        foreach (var (q, r) in CaptureSeed.PairsOf<BlessTreeUnlockReq, BlessTreeUnlockRsp>(store.Replay, "BlessTreeUnlockReq"))
            if (r.Status == StatusCode.Ok) Nodes(s, q.DefId).Add(q.TreeId);
    }

    static HashSet<uint> Nodes(PlayerSave s, uint def)
    {
        if (!s.Ext.Bless.TryGetValue(def, out var l)) s.Ext.Bless[def] = l = new();
        return l;
    }

    public static BlessTreeNotice Notice(PlayerSave s)
    {
        var n = new BlessTreeNotice { Status = StatusCode.Ok };
        foreach (var (def, nodes) in s.Ext.Bless.OrderBy(x => x.Key))
        {
            var i = new PlayerBlessTreeInfo();
            i.TreeIds.AddRange(nodes.OrderBy(x => x));
            n.Tress[def] = i;
        }
        return n;
    }

    public static List<IMessage> Info(PlayerSave s, BlessTreeReq q)
    {
        var i = new PlayerBlessTreeInfo();
        if (s.Ext.Bless.TryGetValue(q.DefId, out var nodes)) i.TreeIds.AddRange(nodes.OrderBy(x => x));
        return new() { new BlessTreeRsp { Status = Find(q.DefId) == null ? StatusCode.CfgNotFound : StatusCode.Ok, DefId = q.DefId, Tress = i } };
    }

    public static List<IMessage> Unlock(PlayerSave s, BlessTreeUnlockReq q)
    {
        BlessTreeUnlockRsp Fail(StatusCode c) => new() { Status = c, DefId = q.DefId, TreeId = q.TreeId };
        var t = Find(q.DefId);
        var node = t?.Info?.BlessingTreeInfoGroupInfo.FirstOrDefault(n => n.BoxID == q.TreeId);
        if (t == null || node == null) return new() { Fail(StatusCode.CfgNotFound) };
        var now = Commerce.Now(s);
        if (now < t.Open || now > t.Close) { Log.Warn($"祈願の木 {t.Id} は現在の期間外です（ツールで期間を切り替えてください）"); return new() { Fail(StatusCode.BadReq) }; }
        var nodes = Nodes(s, q.DefId);
        if (nodes.Contains(q.TreeId)) return new() { Fail(StatusCode.BadReq) };
        if (node.RelateBoxID != 0 && !nodes.Contains((uint)node.RelateBoxID)) return new() { Fail(StatusCode.BadReq) };
        var used = new List<ItemDetail>();
        if (node.ItemID != 0 && node.ItemCount > 0 && !Account.Consume(s, (uint)node.ItemID, node.ItemCount, used)) return new() { Fail(StatusCode.ItemNotEnough) };
        nodes.Add(q.TreeId);
        var g = new Field.Grants();
        if (node.RewardItemID != 0) Field.Give(s, (uint)node.RewardItemID, Math.Max(1, node.RewardItemCount), g);
        foreach (var c in used) g.Pack.Insert(0, c);
        var rsp = new BlessTreeUnlockRsp { Status = StatusCode.Ok, DefId = q.DefId, TreeId = q.TreeId };
        rsp.Rewards.AddRange(g.Shown);
        Log.Info($"祈願の木 {t.Id}: {q.TreeId} を解放（{GameData.ItemName(node.RewardItemID)} x{node.RewardItemCount}）");
        var o = Field.WithPack(rsp, g, s, new List<QuestSave>());
        o.Add(Notice(s));
        return o;
    }
}
