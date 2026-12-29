using System.Text.Json;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// What the companion wears: 初期 (the outfit the character comes with, undyed) or ユーザー設定 (what the character wears in the
/// save right now, or that with parts and dye schemes chosen in the tool). Only reads the save; the choices are kept in
/// data/companion_looks.json. What may be worn follows the outfit screen of the game (UIFashionSystem.OnSelectItemButtonClick):
/// owned, of the character's sex (or none) unless 女装の魂 / 薔薇の心 is active, and not made for another character.
/// </summary>
public static class CompanionLook
{
    /// <summary>One place of the outfit; the names are those of the game's outfit screen (texts 22700-22712).</summary>
    public sealed record Part(string Key, string Name, EFashionType Type, Func<OutfitPreset, (uint Id, uint Dye)> Get, Action<OutfitPreset, uint, uint> Set)
    { public bool Required => Type is EFashionType.Hair or EFashionType.Cloth; }

    public static readonly Part[] Parts =
    {
        new("hair", "髪", EFashionType.Hair, p => (p.Hair, p.HairDyeSchemeIndex), (p, i, d) => { p.Hair = i; p.HairDyeSchemeIndex = d; }),
        new("clothes", "衣装", EFashionType.Cloth, p => (p.Clothes, p.ClothesDyeSchemeIndex), (p, i, d) => { p.Clothes = i; p.ClothesDyeSchemeIndex = d; }),
        new("hat", "帽子", EFashionType.Hat, p => (p.Hat, p.HatDyeSchemeIndex), (p, i, d) => { p.Hat = i; p.HatDyeSchemeIndex = d; }),
        new("ornament", "アクセサリー", EFashionType.Orn, p => (p.Ornament, p.OrnamentDyeSchemeIndex), (p, i, d) => { p.Ornament = i; p.OrnamentDyeSchemeIndex = d; }),
        new("top", "上部", EFashionType.PendTop, p => (p.PendTop, p.PendTopDyeSchemeIndex), (p, i, d) => { p.PendTop = i; p.PendTopDyeSchemeIndex = d; }),
        new("chest", "背中", EFashionType.PendChest, p => (p.PendChest, p.PendChestDyeSchemeIndex), (p, i, d) => { p.PendChest = i; p.PendChestDyeSchemeIndex = d; }),
        new("pelvis", "お尻", EFashionType.PendPelvis, p => (p.PendPelvis, p.PendPelvisDyeSchemeIndex), (p, i, d) => { p.PendPelvis = i; p.PendPelvisDyeSchemeIndex = d; }),
        new("upface", "顔(上)", EFashionType.PendUpFace, p => (p.PendUpFace, p.PendUpFaceDyeSchemeIndex), (p, i, d) => { p.PendUpFace = i; p.PendUpFaceDyeSchemeIndex = d; }),
        new("downface", "顔(下)", EFashionType.PendDownFace, p => (p.PendDownFace, p.PendDownFaceDyeSchemeIndex), (p, i, d) => { p.PendDownFace = i; p.PendDownFaceDyeSchemeIndex = d; }),
        new("lefthand", "左手", EFashionType.PendLeftHand, p => (p.PendLeftHand, p.PendLeftHandDyeSchemeIndex), (p, i, d) => { p.PendLeftHand = i; p.PendLeftHandDyeSchemeIndex = d; }),
        new("righthand", "右手", EFashionType.PendRightHand, p => (p.PendRightHand, p.PendRightHandDyeSchemeIndex), (p, i, d) => { p.PendRightHand = i; p.PendRightHandDyeSchemeIndex = d; }),
        new("leftfoot", "左足", EFashionType.PendLeftFoot, p => (p.PendLeftFoot, p.PendLeftFootDyeSchemeIndex), (p, i, d) => { p.PendLeftFoot = i; p.PendLeftFootDyeSchemeIndex = d; }),
        new("rightfoot", "右足", EFashionType.PendRightFoot, p => (p.PendRightFoot, p.PendRightFootDyeSchemeIndex), (p, i, d) => { p.PendRightFoot = i; p.PendRightFootDyeSchemeIndex = d; }),
    };

    /// <summary>Default: 初期. Preset: the parts chosen in the tool (pb.OutfitPreset, base64); null = as worn in the save.</summary>
    public sealed class Choice { public bool Default { get; set; } public string? Preset { get; set; } }

    static readonly object L = new();
    static Dictionary<string, Choice>? _all;
    static string FilePath => Path.Combine(AppConfig.DataDir, "companion_looks.json");

    static Dictionary<string, Choice> All()
    {
        if (_all != null) return _all;
        try { if (File.Exists(FilePath)) _all = JsonSerializer.Deserialize<Dictionary<string, Choice>>(File.ReadAllText(FilePath)); }
        catch (Exception e) { Log.Warn($"同行キャラの服装の設定を読み込めません: {e.Message}"); }
        return _all ??= new();
    }

    static Choice Of(PlayerSave s, uint charId) { lock (L) return All().GetValueOrDefault($"{s.UserId}:{charId}") ?? new(); }

    static void Put(PlayerSave s, uint charId, Choice c)
    {
        lock (L)
        {
            All()[$"{s.UserId}:{charId}"] = c;
            try { Directory.CreateDirectory(AppConfig.DataDir); File.WriteAllText(FilePath, JsonSerializer.Serialize(All())); }
            catch (Exception e) { Log.Warn($"同行キャラの服装の設定を保存できません: {e.Message}"); }
        }
    }

    static CharSave Char(PlayerSave s, uint id) => s.Characters.FirstOrDefault(c => c.Id == id) ?? throw new InvalidOperationException("持っていないキャラクターです。");

    // ------------------------------------------------------------ choosing (the caller holds the save's lock)
    public static bool IsDefault(PlayerSave s, uint charId) => Of(s, charId).Default;
    /// <summary>Parts were chosen in the tool (else the look follows the save).</summary>
    public static bool IsEdited(PlayerSave s, uint charId) => Of(s, charId).Preset != null;

    public static void SetDefault(PlayerSave s, uint charId, bool on) { Char(s, charId); Put(s, charId, new() { Default = on, Preset = Of(s, charId).Preset }); }

    /// <summary>Back to what the character wears in the save.</summary>
    public static void Reload(PlayerSave s, uint charId) { Char(s, charId); Put(s, charId, new()); }

    /// <summary>Wear an item (0 = nothing) with one of its opened dye schemes (0-4).</summary>
    public static void Wear(PlayerSave s, uint charId, string part, uint id, uint dye)
    {
        var x = Parts.FirstOrDefault(p => p.Key == part) ?? throw new InvalidOperationException("その部位はありません。");
        if (id == 0 && x.Required) throw new InvalidOperationException($"{x.Name}は外せません。");
        if (id != 0 && !Items(s, charId, x).Contains(id)) throw new InvalidOperationException("このキャラクターが着られない物か、持っていない物です。");
        if (id == 0) dye = 0;
        else if (dye >= Extras.DyeSlotMax || !Extras.DyeSlotOpen(s, id, dye)) throw new InvalidOperationException("開放していない染色番号です。");
        var look = User(s, charId);
        x.Set(look, id, dye);
        Put(s, charId, new() { Preset = Account.ToB64(look) });
    }

    public static void Hide(PlayerSave s, uint charId, bool ornament, bool braid)
    {
        var look = User(s, charId);
        look.OutfitHideInfo = new OutfitHideInfo { HideOrn = ornament, HideBraid = braid };
        Put(s, charId, new() { Preset = Account.ToB64(look) });
    }

    // ------------------------------------------------------------ reading
    /// <summary>The parts as they are shown.</summary>
    public static OutfitPreset Current(PlayerSave s, uint charId) => IsDefault(s, charId) ? Account.InitialPreset(charId) : User(s, charId);

    /// <summary>ユーザー設定: what was chosen; parts no longer owned fall back to what is worn in the save.</summary>
    static OutfitPreset User(PlayerSave s, uint charId)
    {
        var worn = Account.WornPreset(Char(s, charId));
        if (Account.FromB64<OutfitPreset>(Of(s, charId).Preset) is not { } look) return worn;
        foreach (var x in Parts)
        {
            var (id, dye) = x.Get(look);
            if (id == 0) continue;
            if (!s.Outfits.Contains(id)) { var (i, d) = x.Get(worn); x.Set(look, i, d); }
            else if (!Extras.DyeSlotOpen(s, id, dye)) x.Set(look, id, 0);
        }
        return look;
    }

    /// <summary>For the scene. 初期 has no dyes: the first scheme of an outfit may have been dyed over in the game.</summary>
    public static SceneCharacterOutfitPreset Scene(PlayerSave s, uint charId) =>
        IsDefault(s, charId) ? Account.SceneOutfitOf(Account.InitialPreset(charId), null) : Account.SceneOutfitOf(User(s, charId), s);

    static readonly Lazy<Dictionary<uint, global::Protocol.FashionInfoConfigure>> Table = new(() =>
        GameData.LoadTable<global::Protocol.AllFashionDatas>("Fashion").FashionInfo.Datas.GroupBy(x => x.ID).ToDictionary(g => (uint)g.Key, g => g.First()));

    /// <summary>友情の重み, サンドクッキークッション: others can sit on it (FashionInfo.IsCanSit).</summary>
    public static bool CanSit(uint item) => Table.Value.TryGetValue(item, out var f) && f.IsCanSit != 0;

    /// <summary>What the character can wear in this place, their own first.</summary>
    public static List<uint> Items(PlayerSave s, uint charId, Part part)
    {
        int sex = GameData.Characters.TryGetValue((int)charId, out var cfg) ? cfg.NewSexType : 0;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool Buff(uint id) => s.Ext.GlobalBuffs.TryGetValue(id, out var end) && end > now;
        bool female = Buff(481), male = Buff(491); // 女装の魂, 薔薇の心
        uint worn = part.Get(Account.WornPreset(Char(s, charId))).Id;
        return s.Outfits.Distinct().Where(o => Table.Value.TryGetValue(o, out var f) && f.NewFashionType == (int)part.Type
                && (o == worn || ((f.OnlyCharacterID == 0 || f.OnlyCharacterID == charId)
                    && (f.NewSexType == 0 || sex == 0 || f.NewSexType == sex || (f.NewSexType == 2 ? female : male)))))
            .OrderByDescending(o => Table.Value[o].OnlyCharacterID == charId).ThenBy(o => o).ToList();
    }

    /// <summary>The opened dye schemes of an outfit with their colours (none = the original colours).</summary>
    public static List<(uint Index, List<PosColor> Colors)> Dyes(PlayerSave s, uint outfit) =>
        Enumerable.Range(0, (int)Extras.DyeSlotMax).Select(i => (uint)i).Where(i => Extras.DyeSlotOpen(s, outfit, i)).Select(i => (i, Extras.DyeColors(s, outfit, i).ToList())).ToList();

    public static object Describe(PlayerSave s, uint charId)
    {
        var p = Current(s, charId);
        return new
        {
            character = charId, initial = IsDefault(s, charId), edited = IsEdited(s, charId), hideOrn = p.OutfitHideInfo?.HideOrn ?? false, hideBraid = p.OutfitHideInfo?.HideBraid ?? false,
            parts = Parts.ToDictionary(x => x.Key, x => { var (id, dye) = x.Get(p); return new { id, dye, items = Items(s, charId, x), dyes = id == 0 ? new() : Dyes(s, id).Select(d => d.Index).ToList() }; }),
        };
    }
}
