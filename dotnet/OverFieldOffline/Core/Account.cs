using System.Reflection;
using System.Text.Json;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// Account state rules for a locally generated account: new-player setup (same as the live game:
/// Fei 101001 only, tutorial scene 100 "瓶詰めの小道"), item granting, protobuf builders.
/// </summary>
public static class Account
{
    public const uint TutorialScene = 100;   // 瓶詰めの小道 (SceneGuide)
    public const uint HomeScene = 9999;      // ガーデン・ロータ
    public const uint StarterCharacter = 101001;
    public const uint CoinItem = 101, VitalityItem = 10; // コイン・スタミナ
    /// <summary>Quests a fresh account owns on its first login (tutorial mechanism trackers).</summary>
    public static readonly uint[] InitialQuests = { 910121, 910122, 910131, 910111, 900111, 900112, 900113, 910112 };
    /// <summary>First main-story quest, given when the tutorial ends.</summary>
    public const uint FirstMainQuest = 100011;
    /// <summary>Tutorial step that finishes the opening and grants its reward.</summary>
    public const uint TutorialFinishId = 9;
    public const int TutorialRewardPool = 600;
    /// <summary>Item 1 = 経験値 (player exp), not a bag item.</summary>
    public const uint ExpItem = 1;
    public static readonly uint[] TutorialUnlockFunctions = { 100000009, 100000003, 100000006, 100000021 };

    // ------------------------------------------------------------ spawn points (ScenesConfigAsset Born[0])
    sealed class Born { public int[] pos { get; set; } = new int[3]; public int[] rot { get; set; } = new int[3]; }
    static readonly Lazy<Dictionary<string, Born>> Borns = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("newplayer_seed.json")!;
        var doc = JsonDocument.Parse(s);
        return JsonSerializer.Deserialize<Dictionary<string, Born>>(doc.RootElement.GetProperty("born").GetRawText())!;
    });

    /// <summary>Dungeon spawn points (ScenesConfigAsset Dungeons[].Born, x100): pos xyz + rot xyz per point.</summary>
    static readonly Lazy<Dictionary<string, int[][]>> DungeonBorns = new(() =>
    {
        using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("dungeon_born.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, int[][]>>(st)!;
    });

    /// <summary>
    /// DungeonEnterRsp.team: the live server puts slot i on the dungeon's spawn point Born[i]
    /// (recording 2026-12-03: 120301 / 99030009 / 21111 all match). Without a team the client spawns no character
    /// (2026-12-05 video); with the field position the characters fell under the dungeon floor (2026-12-04 video).
    /// </summary>
    public static SceneTeam DungeonTeam(PlayerSave s, uint dungeonId, uint[] chars)
    {
        DungeonBorns.Value.TryGetValue(dungeonId.ToString(), out var borns);
        SceneCharacter? At(int i)
        {
            var c = SceneChar(s, chars.ElementAtOrDefault(i));
            if (c == null) return null;
            if (borns is { Length: > 0 })
            {
                var b = borns[Math.Min(i, borns.Length - 1)];
                c.Pos = new Vector3 { X = b[0], Y = b[1], Z = b[2] };
                c.Rot = new Vector3 { X = b[3], Y = b[4], Z = b[5] };
            }
            return c;
        }
        return new SceneTeam { Char1 = At(0), Char2 = At(1), Char3 = At(2) };
    }

    public static void SetBorn(PlayerSave s, uint sceneId)
    {
        if (Borns.Value.TryGetValue(sceneId.ToString(), out var b))
        {
            s.Pos = new Vec3 { X = b.pos[0], Y = b.pos[1], Z = b.pos[2] };
            s.Rot = new Vec3 { X = b.rot[0], Y = b.rot[1], Z = b.rot[2] };
        }
        else { s.Pos = null; s.Rot = null; }
    }

    // ------------------------------------------------------------ new player
    public static void EnsureInitialized(PlayerSave s)
    {
        if (s.Characters.Count > 0) return;
        var tmp = new List<ItemDetail>();
        AddCharacter(s, StarterCharacter, tmp);
        s.Team = new[] { StarterCharacter, 0u, 0u };
        s.SceneId = TutorialScene;
        s.ChannelId = 1;
        s.TutorialDone = false;
        foreach (var q in InitialQuests) AddQuest(s, q);
        SetBorn(s, TutorialScene);
    }

    // ------------------------------------------------------------ items
    public static CharSave? AddCharacter(PlayerSave s, uint id, List<ItemDetail> changes)
    {
        if (s.Characters.Any(c => c.Id == id)) return null;
        if (!GameData.Characters.TryGetValue((int)id, out var cfg)) return null;
        var c = new CharSave
        {
            Id = id, Hat = (uint)cfg.HatID, Hair = (uint)cfg.HairID, Cloth = (uint)cfg.ClothID,
            Spells = cfg.SpellIDs.Select(x => (uint)x).ToList(),
        };
        if (cfg.DefaultWeaponID != 0)
        {
            var w = NewWeapon(s, (uint)cfg.DefaultWeaponID);
            w.Wearer = id;
            c.WeaponId = w.WeaponId; c.WeaponInstance = w.Instance;
            changes.Add(WeaponDetail(w));
        }
        foreach (var f in new[] { c.Hat, c.Hair, c.Cloth }.Concat(DefaultOrnaments(id)).Where(x => x != 0))
            if (!s.Outfits.Contains(f)) { s.Outfits.Add(f); changes.Add(OutfitDetail(f)); }
        // gathering tools are shared by the whole team (official saves: the same tool IDs on every character)
        var donor = s.Characters.FirstOrDefault(x => x.Appearance.FishingRod != 0 || x.Appearance.CollectionGloves != 0);
        if (donor != null)
        {
            var d = donor.Appearance; var ap = c.Appearance;
            ap.InsectNet = d.InsectNet; ap.LoggingAxe = d.LoggingAxe; ap.WaterBottle = d.WaterBottle; ap.MiningHammer = d.MiningHammer;
            ap.CollectionGloves = d.CollectionGloves; ap.FishingRod = d.FishingRod; ap.Shovel = d.Shovel;
        }
        s.Characters.Add(c);
        changes.Add(CharacterDetail(c, s));
        return c;
    }

    /// <summary>Owned tools go into the empty slots of every character (saves from before 2.11).</summary>
    public static void FillToolSlots(PlayerSave s)
    {
        foreach (var w in s.Weapons.OrderBy(w => s.Characters.Any(c => Uses(c.Appearance, w.Instance)) ? 0 : 1).ThenBy(w => w.Instance).ToList())
            AutoEquipTool(s, w, s.PendingPack);
        static bool Uses(AppearanceSave a, uint id) => id != 0 && (a.InsectNet == id || a.LoggingAxe == id || a.WaterBottle == id ||
            a.MiningHammer == id || a.CollectionGloves == id || a.FishingRod == id || a.Shovel == id);
    }

    /// <summary>Appearance slot of a gathering tool by Weapon.NewWeaponType (EWeaponType), or null.</summary>
    public static (Func<AppearanceSave, uint> Get, Action<AppearanceSave, uint> Set)? ToolSlot(int weaponType) => (EWeaponType)weaponType switch
    {
        EWeaponType.CollectionGloves => (a => a.CollectionGloves, (a, v) => a.CollectionGloves = v),
        EWeaponType.LoggingAxe => (a => a.LoggingAxe, (a, v) => a.LoggingAxe = v),
        EWeaponType.MiningHammer => (a => a.MiningHammer, (a, v) => a.MiningHammer = v),
        EWeaponType.InsectNet => (a => a.InsectNet, (a, v) => a.InsectNet = v),
        EWeaponType.WaterBottle => (a => a.WaterBottle, (a, v) => a.WaterBottle = v),
        EWeaponType.FishingRod => (a => a.FishingRod, (a, v) => a.FishingRod = v),
        EWeaponType.Shovel => (a => a.Shovel, (a, v) => a.Shovel = v),
        _ => null,
    };

    /// <summary>
    /// 2026-12-03 retest (「釣り竿購入後、エモートから装備できず購入が必要と案内される」): the client's tool check
    /// (GatherItemUtil.OnCheckGatherWeapon) only looks at the character's appearance slot, so a bought rod has to be
    /// put there. A new tool fills the empty slot of every character, like the live server.
    /// </summary>
    public static void AutoEquipTool(PlayerSave s, WeaponSave w, List<ItemDetail> changes)
    {
        if (!GameData.Weapons.TryGetValue((int)w.WeaponId, out var cfg) || ToolSlot(cfg.NewWeaponType) is not { } slot) return;
        var filled = s.Characters.Where(c => slot.Get(c.Appearance) == 0).ToList();
        foreach (var c in filled)
        {
            slot.Set(c.Appearance, w.Instance);
            var d = CharacterDetail(c, s);
            EquipUpdates.AddOrUpdate(d, true);
            changes.Add(d);
        }
        // The client does not take the tool slots from the characters in PackNotice: after buying a rod in the shop the
        // emote still said to buy one, until the rod was put on by hand (不具合・ログ 2026-12-08). The appearance
        // notice updates the playing character's appearance (PlayerModel -> CharacterModel, see 53.4); it carries the
        // whole appearance, so it is the leader's (or the first filled character's) with the new tool.
        if (filled.Count == 0) return;
        var lead = filled.FirstOrDefault(c => c.Id == s.Team.ElementAtOrDefault(0)) ?? filled[0];
        s.PendingNotices.RemoveAll(n => n is CharacterAppearanceUpdateNotice);
        s.PendingNotices.Add(new CharacterAppearanceUpdateNotice { Status = StatusCode.Ok, Appearance = AppearancePb(lead.Appearance) });
    }

    /// <summary>
    /// Character updates made by AutoEquipTool. They go in PackNotice (the slot changed) but are not obtained: shown in a
    /// reward list the client handled them as new cards (調査報告 2026-12-05: ラプラスツリー 1-1 「伐採斧」 came with the
    /// cards 101001 / 102001) and they counted for GetItem conditions.
    /// </summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ItemDetail, object> EquipUpdates = new();
    public static bool IsEquipUpdate(ItemDetail d) => EquipUpdates.TryGetValue(d, out _);
    /// <summary>The entries of a grant to show as obtained (without the characters only updated).</summary>
    public static IEnumerable<ItemDetail> Shown(IEnumerable<ItemDetail> l) => l.Where(d => !IsEquipUpdate(d));

    /// <summary>
    /// The rewards to show (a response's items): the amount gained of each item, not the new total the PackNotice entries
    /// carry. `had` is s.Items before the grant. Before the fix the totals were shown, e.g. for アルバイト rewards (不具合 2026-12-11).
    /// </summary>
    public static List<ItemDetail> Shown(IEnumerable<ItemDetail> got, IReadOnlyDictionary<uint, long> had)
    {
        var res = new List<ItemDetail>();
        var at = new Dictionary<uint, int>();
        foreach (var d in Shown(got))
        {
            var c = d.Clone();
            if (c.MainItem?.BaseItem is { } b)
            {
                var id = c.MainItem.ItemId;
                b.Num = Math.Max(0, b.Num - had.GetValueOrDefault(id));
                if (at.TryGetValue(id, out var k)) { res[k] = c; continue; } // the later entry carries the later total
                at[id] = res.Count;
            }
            res.Add(c);
        }
        return res.Where(x => x.MainItem?.BaseItem is not { Num: <= 0 }).ToList();
    }

    static WeaponSave NewWeapon(PlayerSave s, uint weaponId)
    {
        var w = new WeaponSave { Instance = s.NextInstanceId++, WeaponId = weaponId };
        ApplyRolled(w);
        s.Weapons.Add(w);
        return w;
    }

    /// <summary>The rolled instance of the chest / drop item being granted (DropRoll), used by the next weapon / module made.</summary>
    [ThreadStatic] public static string? Rolled;

    public static void ApplyRolled(WeaponSave w)
    {
        if (Rolled == null || FromB64<WeaponInstance>(Rolled) is not { } wi || wi.WeaponId != w.WeaponId) return;
        w.Raw = Rolled; w.Level = Math.Max(1, wi.Level); Rolled = null;
    }

    public static void ApplyRolled(ArmorSave a)
    {
        if (Rolled == null || FromB64<ArmorInstance>(Rolled) is not { } ai || ai.ArmorId != a.ArmorId) return;
        a.Raw = Rolled; a.Level = Math.Max(1, ai.Level); Rolled = null;
    }

    /// <summary>Saves made before function items were kept in the bag: put each opened function item there (×1).</summary>
    public static void MigrateUnlockItems(PlayerSave s)
    {
        foreach (var id in s.UnlockFunctions)
            if (s.Items.GetValueOrDefault(id) < 1 && GameData.UnlockFunctionIds.Contains((int)id)) s.Items[id] = 1;
    }

    /// <summary>Count for ItemNum conditions: a function unlock item (PlayerUnlock, e.g. 101000000 二段ジャンプ) counts 1 once opened.</summary>
    public static long Have(PlayerSave s, uint itemId) => s.UnlockFunctions.Contains(itemId) ? Math.Max(1, s.Items.GetValueOrDefault(itemId)) : s.Items.GetValueOrDefault(itemId);

    /// <summary>Give an item; appends the resulting ItemDetails (for PackNotice / responses).</summary>
    public static void Grant(PlayerSave s, uint itemId, long count, List<ItemDetail> changes)
    {
        if (count <= 0) return;
        if (itemId == ExpItem) { AddPlayerExp(s, count, changes); return; }
        if (GameData.UnlockFunctionIds.Contains((int)itemId))
        {
            // PlayerUnlock items (e.g. 100000007 ガチャ in quest 100012's reward) open a function
            if (!s.UnlockFunctions.Contains(itemId)) { s.UnlockFunctions.Add(itemId); s.PendingUnlocks.Add(itemId); Log.Info($"機能 {itemId} を解放"); }
            // the live server also keeps it in the bag (EBagItemTag_UnlockItem ×1, recording 2026-12-03); the client reads
            // some unlocks from the bag count, e.g. the Laplace tree lists a region only with UnlockItemID 100000008 in the bag
            if (s.Items.GetValueOrDefault(itemId) < 1) { s.Items[itemId] = 1; changes.Add(BaseDetail(itemId, 1)); }
            return;
        }
        s.ObtainedIds.Add(itemId);
        count = Laplace.PutTemp(s, itemId, count, changes); // a pickup in the field: 探索バッグ
        if (count <= 0) return;
        switch ((EBagItemTag)GameData.Tag((int)itemId))
        {
            case EBagItemTag.Card:
                for (long i = 0; i < count; i++)
                {
                    if (AddCharacter(s, itemId, changes) != null) continue;
                    var own = s.Characters.FirstOrDefault(c => c.Id == itemId);
                    if (own == null) continue;
                    changes.Add(CharacterDetail(own, s)); // the drawn character (the gacha result shows it, then the conversion)
                    DuplicateCharacter(s, own, changes);
                }
                return;
            case EBagItemTag.Weapon when GameData.Weapons.ContainsKey((int)itemId):
                for (long i = 0; i < count; i++)
                {
                    var w = NewWeapon(s, itemId);
                    changes.Add(WeaponDetail(w));
                    AutoEquipTool(s, w, changes);
                }
                return;
            case EBagItemTag.Armor when Equipment.ArmorConfig(itemId) != null:
                for (long i = 0; i < count; i++)
                {
                    var a = new ArmorSave { Instance = s.NextInstanceId++, ArmorId = itemId };
                    ApplyRolled(a);
                    s.Armors.Add(a);
                    changes.Add(Obtained(ArmorDetail(a)));
                }
                return;
            case EBagItemTag.Inscription:
                {
                    // one per kind (the bag shows inscriptions by ID with their level). A chip already owned raises
                    // its level by one per copy, up to the last InscriptionGroupInfo row: the client has no level-up
                    // request and shows 「チップレベルアップ」 when an owned chip comes back with another level
                    // (InscriptionModel.UpdateInscription). ≤ 0.5.2 kept it at Lv1 (不具合 2026-12-15).
                    var ins = s.Inscriptions.FirstOrDefault(x => x.Id == itemId);
                    if (ins == null) { s.Inscriptions.Add(ins = new InscriptionSave { Id = itemId, Level = 1 }); count--; }
                    var max = Equipment.InscriptionMaxLevel(itemId);
                    if (count > 0 && ins.Level < max)
                    {
                        var to = (uint)Math.Min(max, ins.Level + count);
                        Log.Info($"チップ {GameData.ItemName((int)itemId)} Lv{ins.Level} → Lv{to}（重複）");
                        ins.Level = to;
                    }
                    changes.Add(InscriptionDetail(ins));
                    return;
                }
            case EBagItemTag.Pet:
                for (long i = 0; i < count; i++) changes.Add(PetDetail(Equipment.NewPet(s, itemId, 0, 0)));
                return;
            case EBagItemTag.Poster:
                // the client reads mainItem.poster (PosterInstance); a plain item breaks the poster screens
                for (long i = 0; i < count; i++)
                {
                    bool dup = s.Posters.Any(x => x.PosterId == itemId);
                    var p = new PosterSave { Instance = s.NextInstanceId++, PosterId = itemId, Star = 1 };
                    s.Posters.Add(p);
                    changes.Add(Obtained(PosterDetail(p)));
                    // 「重複フラグメント獲得時、SSRフラグメントは【星屑】x20、SRフラグメントは【星砂】x15」 (Gacha_Poster_Quality*_Reward)
                    if (dup) ConvertDup(s, GameData.ConfigItem($"Gacha_Poster_Quality{Math.Clamp(GameData.Quality((int)itemId), 0, 4)}_Reward", 112, 1), changes);
                }
                return;
            case EBagItemTag.Fashion:
                for (long i = 0; i < count; i++)
                {
                    if (!s.Outfits.Contains(itemId)) { s.Outfits.Add(itemId); changes.Add(OutfitDetail(itemId, s)); continue; }
                    // duplicate: one more dye slot (locked until bought), and 衣装チケット ×10 (recording 2026-12-03)
                    Extras.AddDyeSlot(s, itemId);
                    changes.Add(OutfitDetail(itemId, s));
                    ConvertDup(s, (107, OutfitDuplicateTickets), changes);
                }
                return;
            default:
                s.Items[itemId] = s.Items.GetValueOrDefault(itemId) + count;
                changes.Add(BaseDetail(itemId, s.Items[itemId]));
                Laplace.OnItem(s, itemId); // ability unlock items open their ability
                return;
        }
    }

    // ------------------------------------------------------------ duplicates (重複サルベージャー・フラグメント・衣装)
    public const long OutfitDuplicateTickets = 10;

    /// <summary>
    /// What the last grants converted (duplicate compensation), as amounts given; the gacha shows them as
    /// transformedItem. Reset by the caller.
    /// </summary>
    [ThreadStatic] static List<ItemInfo>? conversions;
    public static List<ItemInfo> Conversions => conversions ??= new();

    static void ConvertDup(PlayerSave s, (uint Item, long Num) c, List<ItemDetail> changes)
    {
        if (c.Item == 0 || c.Num <= 0) return;
        Grant(s, c.Item, c.Num, changes);
        Conversions.Add(BaseDetail(c.Item, c.Num).MainItem);
    }

    /// <summary>Highest star of a character (Character.CharacterStar, ★5).</summary>
    public static uint MaxStar(uint charId) =>
        (uint)(CharStars.Value.TryGetValue((int)charId, out var m) ? m : 5);
    static readonly Lazy<Dictionary<int, int>> CharStars = new(() =>
        GameData.LoadTable<global::Protocol.AllCharacterDatas>("Character").CharacterStar.Datas
            .ToDictionary(x => x.ID, x => x.StarInfo.Count == 0 ? 5 : x.StarInfo.Max(i => i.Star)));

    /// <summary>
    /// A character already owned (recruitment, shop, presents): the recruitment rules「〓重複サルベージャー獲得時〓」—
    /// below ★5 the character's 昇進証明書 ×3 and 星屑 (SSR ×16, SR ×3: Gacha_Character_Quality*_Reward); at ★5 星屑 only
    /// (SSR ×40, SR ×12: Gacha_Character_FullStarQuality*_Reward). ≤ 2.30 gave one certificate.
    /// </summary>
    static void DuplicateCharacter(PlayerSave s, CharSave c, List<ItemDetail> changes)
    {
        var q = Math.Clamp(GameData.Quality((int)c.Id), 0, 4);
        bool full = c.Star >= MaxStar(c.Id);
        if (!full && GameData.Characters.TryGetValue((int)c.Id, out var cfg) && cfg.RepeatItemID != 0)
            ConvertDup(s, ((uint)cfg.RepeatItemID, 3), changes);
        ConvertDup(s, GameData.ConfigItem(full ? $"Gacha_Character_FullStarQuality{q}_Reward" : $"Gacha_Character_Quality{q}_Reward",
            q >= 3 ? 111u : 112u, full ? (q >= 4 ? 40 : q == 3 ? 12 : 1) : (q >= 4 ? 16 : q == 3 ? 3 : 1)), changes);
    }

    // ------------------------------------------------------------ player level
    static readonly Lazy<Dictionary<int, (int Need, int Reward)>> PlayerLevels = new(() =>
        GameData.LoadTable<global::Protocol.AllLevelDatas>("Level").PlayerLevel.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => (g.First().NeedExp, g.First().RewardID)));

    /// <summary>Player exp (item 1): levels up with Level.PlayerLevel NeedExp (exp is within the current level).</summary>
    public static void AddPlayerExp(PlayerSave s, long amount, List<ItemDetail> changes)
    {
        if (amount <= 0) return;
        long exp = s.Exp + amount;
        var lv = (int)Math.Max(1, s.Level);
        while (PlayerLevels.Value.TryGetValue(lv, out var row) && row.Need > 0 && exp >= row.Need && PlayerLevels.Value.ContainsKey(lv + 1))
        {
            exp -= row.Need; lv++;
            if (PlayerLevels.Value.TryGetValue(lv, out var next) && next.Reward != 0 && next.Reward != 999999999 && s.Ext.RewardLevels.Add((uint)lv)) GrantRewardPool(s, next.Reward, changes);
            Log.Info($"プレイヤーレベル {lv} に上昇");
        }
        if (!PlayerLevels.Value.ContainsKey(lv + 1) && PlayerLevels.Value.TryGetValue(lv, out var top) && top.Need > 0) exp = Math.Min(exp, top.Need);
        var levelBefore = s.Level;
        s.Level = (uint)lv; s.Exp = (uint)Math.Min(uint.MaxValue, exp);
        s.LevelDirty = true;
        if (s.Level != levelBefore) Extras.GrantChallengeQuests(s); // 究極チャレンジ: its quest (and entrance) at the level (Lv25: 900101 → 15401)
    }

    public const uint FreeCrystal = 102, PaidCrystal = 108;

    /// <summary>
    /// What a cost can be paid with: 無償晶石 (102) may be made up with 有償晶石 (108) 1:1. The client asks first
    /// (ItemUtils.OnCheckStarItem, Tips_NotDiamond_UseItem「{0}が不足しています。{1}{2}を消費して交換しますか？」) and then
    /// sends the ordinary request (ShopBuyReq, GachaReq ...) — there is no exchange request, the server pays the shortfall
    /// (2.31; ≤ 2.30 answered「アイテムが足りません」, 不具合 2026-12-08).
    /// </summary>
    public static long Payable(PlayerSave s, uint itemId) =>
        s.Items.GetValueOrDefault(itemId) + (itemId == FreeCrystal ? s.Items.GetValueOrDefault(PaidCrystal) : 0);

    public static bool Pay(PlayerSave s, uint itemId, long count, List<ItemDetail> changes) => Consume(s, itemId, count, changes);

    public static bool Consume(PlayerSave s, uint itemId, long count, List<ItemDetail> changes)
    {
        if (count <= 0) return true;
        if (s.Items.GetValueOrDefault(itemId) < count)
        {
            if (itemId != FreeCrystal || Payable(s, itemId) < count) return false;
            var free = s.Items.GetValueOrDefault(FreeCrystal);
            var paid = count - free;
            s.Items[FreeCrystal] = 0;
            s.Items[PaidCrystal] -= paid;
            changes.Add(BaseDetail(FreeCrystal, 0));
            changes.Add(BaseDetail(PaidCrystal, s.Items[PaidCrystal]));
            Log.Info($"無償晶石の不足 {paid} を有償晶石で支払い（残り {s.Items[PaidCrystal]}）");
            return true;
        }
        s.Items[itemId] -= count;
        changes.Add(BaseDetail(itemId, s.Items[itemId]));
        // コインの消費・スタミナの消費（通行証・日課のミッション）
        if (itemId == CoinItem) Progress(s, EAchieveCondition.UseGoldNum, 0, (uint)Math.Min(uint.MaxValue, count));
        else if (itemId == VitalityItem) Progress(s, EAchieveCondition.UseVitality, 0, (uint)Math.Min(uint.MaxValue, count));
        return true;
    }

    /// <summary>Roll a RewardPool (RewardPool -> groups -> RewardItemPool items with min/max counts).</summary>
    public static void GrantRewardPool(PlayerSave s, int poolId, List<ItemDetail> changes)
    {
        foreach (var (id, n) in RollRewardPool(s, poolId)) Grant(s, id, n, changes);
    }

    /// <summary>What a RewardPool gives, without giving it (attachments of a mail).</summary>
    public static IEnumerable<(uint Id, long Num)> RollRewardPool(PlayerSave s, int poolId)
    {
        if (!GameData.RewardPools.TryGetValue(poolId, out var pool)) yield break;
        foreach (var g in pool.RewardPoolGroup)
        {
            if (!GameData.RewardItemPools.TryGetValue(g.RewardPoolGroupID, out var ip)) continue;
            foreach (var it in ip.RewardItemPoolGroup)
            {
                if (it.MinLevelLimit > 0 && s.Level < it.MinLevelLimit) continue;
                if (it.MaxLevelLimit > 0 && s.Level > it.MaxLevelLimit) continue;
                var n = Random.Shared.Next(Math.Max(1, it.ItemMinCount), Math.Max(it.ItemMinCount, it.ItemMaxCount) + 1);
                yield return ((uint)it.ItemID, n);
            }
        }
    }

    static uint Q(uint id) => (uint)GameData.Quality((int)id);

    public static ItemDetail BaseDetail(uint id, long num) => new()
    {
        ExtraQuality = Q(id),
        MainItem = new ItemInfo { ItemId = id, ItemTag = (EBagItemTag)GameData.Tag((int)id), BaseItem = new BaseItem { ItemId = id, Num = num } },
    };

    /// <summary>Decode a base64 protobuf kept in the save (captured data); null when absent or broken.</summary>
    public static T? FromB64<T>(string? b) where T : class, Google.Protobuf.IMessage<T>, new()
    {
        if (string.IsNullOrEmpty(b)) return null;
        try { var m = new T(); m.MergeFrom(new Google.Protobuf.CodedInputStream(Convert.FromBase64String(b))); return m; } catch { return null; }
    }
    public static string ToB64(Google.Protobuf.IMessage m) => Convert.ToBase64String(Google.Protobuf.MessageExtensions.ToByteArray(m));

    public static WeaponInstance WeaponPb(WeaponSave w)
    {
        var wi = FromB64<WeaponInstance>(w.Raw) ?? new WeaponInstance
        {
            Star = 1, PropertyIndex = 1, Attack = 1, DamageBalance = 1, CriticalRatio = 1,
            Durability = GameData.Weapons.TryGetValue((int)w.WeaponId, out var cfg) ? (uint)Math.Max(0, cfg.Durability) : 0,
        };
        wi.WeaponId = w.WeaponId; wi.InstanceId = w.Instance; wi.WearerId = w.Wearer;
        wi.Level = Math.Max(1, w.Level); wi.StrengthLevel = w.StrengthLevel; wi.IsLock = w.Lock; wi.Inscription1 = w.Inscription;
        if (w.Durability is { } d) wi.Durability = d;
        return wi;
    }

    public static ItemDetail WeaponDetail(WeaponSave w) => new()
    {
        ExtraQuality = Q(w.WeaponId),
        MainItem = new ItemInfo { ItemId = w.WeaponId, ItemTag = EBagItemTag.Weapon, Weapon = WeaponPb(w) },
    };

    public static ArmorInstance ArmorPb(ArmorSave a)
    {
        var ai = FromB64<ArmorInstance>(a.Raw) ?? new ArmorInstance { PropertyIndex = 1 };
        ai.ArmorId = a.ArmorId; ai.InstanceId = a.Instance; ai.WearerId = a.Wearer;
        ai.Level = Math.Max(1, a.Level); ai.StrengthLevel = a.StrengthLevel; ai.IsLock = a.Lock;
        return ai;
    }

    /// <summary>Armour (モジュール). Like the live server, ItemInfo.itemId carries the instance ID.</summary>
    public static ItemDetail ArmorDetail(ArmorSave a) => new()
    {
        ExtraQuality = Q(a.ArmorId),
        MainItem = new ItemInfo { ItemId = a.Instance, ItemTag = EBagItemTag.Armor, Armor = ArmorPb(a) },
    };

    public static PosterInstance PosterPb(PosterSave p) => new() { PosterId = p.PosterId, InstanceId = p.Instance, WearerId = p.Wearer, Star = p.Star };

    /// <summary>A newly obtained armour / poster: the live server puts the item ID (not the instance ID) in ItemInfo.itemId
    /// (recordings: GachaRsp, PackNotice, MonsterDeadRsp, mails). The gacha animation looks the item up by it.</summary>
    public static ItemDetail Obtained(ItemDetail d)
    {
        if (d.MainItem.Poster != null) d.MainItem.ItemId = d.MainItem.Poster.PosterId;
        else if (d.MainItem.Armor != null) d.MainItem.ItemId = d.MainItem.Armor.ArmorId;
        return d;
    }

    /// <summary>Poster. Like the live server's lists, ItemInfo.itemId carries the instance ID.</summary>
    public static ItemDetail PosterDetail(PosterSave p) => new()
    {
        ExtraQuality = Q(p.PosterId),
        MainItem = new ItemInfo { ItemId = p.Instance, ItemTag = EBagItemTag.Poster, Poster = PosterPb(p) },
    };

    public static ItemDetail InscriptionDetail(InscriptionSave i) => new()
    {
        ExtraQuality = Q(i.Id),
        MainItem = new ItemInfo { ItemId = i.Id, ItemTag = EBagItemTag.Inscription, Inscription = new Inscription { InscriptionId = i.Id, Level = Math.Max(1, i.Level), WeaponInstanceId = i.Weapon } },
    };

    public static PetInstance PetPb(PetSave p)
    {
        var pi = FromB64<PetInstance>(p.Raw) ?? new PetInstance { Level = 1, Star = 1 };
        pi.ItemId = p.ItemId; pi.InstanceId = p.Instance; pi.Name = p.Name ?? "";
        return pi;
    }

    public static ItemDetail PetDetail(PetSave p) => new()
    {
        ExtraQuality = Q(p.ItemId),
        MainItem = new ItemInfo { ItemId = p.ItemId, ItemTag = EBagItemTag.Pet, Pet = PetPb(p) },
    };

    /// <summary>
    /// An outfit with its dye schemes (染色スロット). 2.31: slot 0 is always open; every duplicate adds a slot (up to
    /// Fashion_ColoringPlan_Count 5) that is listed locked and opened free (GenericGameAReq 5). The client shows
    /// Fashion_ColoringPlan_Count slots; the ones not listed are bought (OutfitDyeUnlockIndexReq,
    /// Fashion_ColoringPlan_Price 102:100). Recording 2026-12-03 (banner 4000): a new outfit listed [0]; duplicates listed
    /// 2..4 schemes with only 0 open. Slots dyed before 2.31 count as open.
    /// </summary>
    public static ItemDetail OutfitDetail(uint id, PlayerSave? s = null)
    {
        var o = new Outfit { OutfitId = id };
        var n = s == null ? 1u : Extras.DyeSlotCount(s, id);
        for (uint i = 0; i < n; i++) o.DyeSchemes.Add(DyeScheme(s, id, i));
        return new ItemDetail { ExtraQuality = Q(id), MainItem = new ItemInfo { ItemId = id, ItemTag = EBagItemTag.Fashion, Outfit = o } };
    }

    /// <summary>A dye scheme with the colours saved for it (OutFitDyeSaveReq).</summary>
    static OutfitDyeScheme DyeScheme(PlayerSave? s, uint outfit, uint idx)
    {
        var d = new OutfitDyeScheme { SchemeIndex = idx, IsUnLock = s == null || Extras.DyeSlotOpen(s, outfit, idx) };
        if (s != null) d.Colors.AddRange(Extras.DyeColors(s, outfit, idx));
        return d;
    }

    public static ItemDetail CharacterDetail(CharSave c, PlayerSave? s = null) => new()
    {
        ExtraQuality = Q(c.Id),
        MainItem = new ItemInfo { ItemId = c.Id, ItemTag = EBagItemTag.Card, Character = CharacterPb(c, s) },
    };

    public static List<ItemDetail> AllItems(PlayerSave s)
    {
        var l = new List<ItemDetail>();
        foreach (var (id, n) in s.Items) if (n > 0) l.Add(BaseDetail(id, n));
        foreach (var w in s.Weapons) l.Add(WeaponDetail(w));
        foreach (var o in s.Outfits) l.Add(OutfitDetail(o, s));
        foreach (var p in s.Posters) l.Add(PosterDetail(p));
        foreach (var a in s.Armors) l.Add(ArmorDetail(a));
        foreach (var i in s.Inscriptions) l.Add(InscriptionDetail(i));
        foreach (var p in s.Pets) l.Add(PetDetail(p));
        return l;
    }

    /// <summary>Preset of a character (created on first use); the in-use preset's weapon is CharSave.WeaponInstance.</summary>
    public static PresetSave Preset(CharSave c, uint index)
    {
        var p = c.Presets.FirstOrDefault(x => x.Index == index);
        if (p == null)
        {
            c.Presets.Add(p = new PresetSave { Index = index });
            c.Presets.Sort((a, b) => a.Index.CompareTo(b.Index));
        }
        if (index == c.InUsePreset) p.Weapon = c.WeaponInstance;
        return p;
    }

    public static EquipmentPreset PresetPb(CharSave c, uint index)
    {
        var p = Preset(c, index);
        var e = new EquipmentPreset { PresetIndex = index, Weapon = p.Weapon };
        for (int t = 0; t < 4; t++) e.Armors.Add(new ArmorInfo { EquipType = (EEquipType)t, ArmorId = p.Armors.GetValueOrDefault(t) });
        for (int i = 0; i < 3; i++) e.Posters.Add(new PosterInfo { PosterIndex = (PosterInfo.Types.PosterIndex)i, PosterId = p.Posters.GetValueOrDefault(i) });
        return e;
    }

    public static CharacterAppearance AppearancePb(AppearanceSave a) => new()
    {
        Badge = a.Badge, UmbrellaId = a.Umbrella, InsectNetInstanceId = a.InsectNet, LoggingAxeInstanceId = a.LoggingAxe,
        WaterBottleInstanceId = a.WaterBottle, MiningHammerInstanceId = a.MiningHammer, CollectionGlovesInstanceId = a.CollectionGloves,
        FishingRodInstanceId = a.FishingRod, VehicleInstanceId = a.Vehicle, ShovelInstanceId = a.Shovel,
    };

    public static Character CharacterPb(CharSave c, PlayerSave? s = null)
    {
        // start from the captured character (dye schemes, character achievements ...) and overwrite what is modelled
        var ch = FromB64<Character>(c.Raw) ?? new Character();
        ch.CharacterId = c.Id; ch.Level = c.Level; ch.MaxLevel = c.MaxLevel; ch.Star = c.Star; ch.Exp = c.Exp;
        ch.InUseEquipmentPresetIndex = c.InUsePreset;
        ch.GatherWeapon = c.GatherWeapon;
        ch.CharacterAppearance = AppearancePb(c.Appearance);
        ch.EquipmentPresets.Clear();
        for (uint i = 0; i < 3; i++) ch.EquipmentPresets.Add(PresetPb(c, i));
        if (ch.OutfitPresets.Count == 0)
            for (uint i = 0; i < 3; i++)
                ch.OutfitPresets.Add(DefaultPreset(c, i));
        // presets edited offline (OutfitPresetUpdateReq / SwitchReq) replace the recorded ones
        foreach (var (i, b) in c.OutfitPresets)
            if (FromB64<OutfitPreset>(b) is { } op)
            {
                op.PresetIndex = i;
                var at = ch.OutfitPresets.ToList().FindIndex(o => o.PresetIndex == i);
                if (at >= 0) ch.OutfitPresets[at] = op; else ch.OutfitPresets.Add(op);
            }
        if (c.InUseOutfit is { } use) ch.InUseOutfitPresetIndex = use;
        if (ch.OutfitPresets.FirstOrDefault(o => o.PresetIndex == ch.InUseOutfitPresetIndex) is { } inUse)
        { inUse.Hat = c.Hat; inUse.Hair = c.Hair; inUse.Clothes = c.Cloth; }
        ch.CharacterSkillList.Clear();
        foreach (var sp in c.Spells) ch.CharacterSkillList.Add(new CharacterSkill { SkillId = sp, SkillLevel = c.SkillLevels.GetValueOrDefault(sp, 1u) });
        if (s != null) Extras.FillCharAch(s, ch);
        return ch;
    }

    // ------------------------------------------------------------ quests
    public static QuestSave? AddQuest(PlayerSave s, uint questId)
    {
        if (s.Quests.Any(q => q.Id == questId)) return null;
        if (!GameData.Quests.TryGetValue((int)questId, out var cfg)) return null;
        var q = new QuestSave { Id = questId, Status = (int)QuestStatus.InProgress };
        if (GameData.QuestConditions.TryGetValue(cfg.ConditionSetGroupID, out var conds))
            foreach (var c in conds) q.Conds.Add(new CondSave { Id = (uint)c });
        s.Quests.Add(q);
        s.PendingQuests.Add(q.Id);
        World.OnQuestAdded(s, q);
        Field.SyncQuest(s, q); // counts already reached (landmarks, items, warp points) before the quest was taken
        if (q.Status == (int)QuestStatus.Completed) Complete(s, q, null);
        return q;
    }

    /// <summary>
    /// All conditions met. Main-story quests are IsImmedReward: the server grants the reward at once (no
    /// ClaimQuestRewardReq) and the quest is Finish; others wait as Completed for the claim. Either way the next
    /// quest of the same QuestGroup starts.
    /// </summary>
    public static void Complete(PlayerSave s, QuestSave q, List<QuestSave>? changed)
    {
        foreach (var c in q.Conds) c.Status = (int)QuestStatus.Finish;
        q.Status = (int)QuestStatus.Completed;
        s.PendingQuests.Add(q.Id);
        World.OnQuestFinished(s, q);
        // サブクエストの完了（祈願クエスト「〇〇のサブを完了する」, Achieve.Param = field）
        if (Laplace.SideQuestScene(q.Id) is var sideField and > 0) Progress(s, EAchieveCondition.SideQuest12, sideField);
        if (GameData.Quests.TryGetValue((int)q.Id, out var cfg) && cfg.IsImmedReward)
        {
            q.Status = (int)QuestStatus.Finish;
            int before = s.PendingPack.Count;
            if (cfg.Reward != 0) GrantRewardPool(s, cfg.Reward, s.PendingPack);
            if (cfg.FirstReward != 0) GrantRewardPool(s, cfg.FirstReward, s.PendingPack);
            Unlocks.OnQuestFinished(s, q, s.PendingPack);
            Log.Info($"クエスト {q.Id} 達成" + (s.PendingPack.Count > before ? "：報酬 " + string.Join("、", s.PendingPack.Skip(before).Select(d => GameData.ItemName((int)d.MainItem.ItemId))) : ""));
        }
        else Log.Info($"クエスト {q.Id} の条件を達成（報酬は受取待ち）");
        AddNext(s, q, changed);
    }

    public static void AddNext(PlayerSave s, QuestSave q, List<QuestSave>? changed)
    {
        if (!GameData.NextQuest.TryGetValue((int)q.Id, out var next)) return;
        var nq = AddQuest(s, (uint)next);
        if (nq == null) return;
        Log.Info($"次のクエスト {nq.Id} を開始");
        changed?.Add(nq);
    }

    /// <summary>
    /// The quest's conditions are met: every condition of one of its QuestConditionSets. Only 100053 (プロローグ05
    /// 危険はつきもの) has two sets, 灰物変異体を排除 (mission 110210) and 研究員の採取を手伝う; the live server finished it
    /// with the second at progress 0 (recording 2026-12-02), so the sets are alternatives. Requiring both left the
    /// quest stuck after the battle (不具合 2026-12-06).
    /// </summary>
    public static bool Done(QuestSave q)
    {
        if (q.Conds.Count == 0) return false;
        bool Fin(int id) => q.Conds.FirstOrDefault(c => c.Id == (uint)id) is { Status: (int)QuestStatus.Finish };
        if (GameData.Quests.TryGetValue((int)q.Id, out var cfg) && GameData.QuestConditionSets.TryGetValue(cfg.ConditionSetGroupID, out var sets) && sets.Count > 1)
            return sets.Any(set => set.Count > 0 && set.All(Fin));
        return q.Conds.All(c => c.Status == (int)QuestStatus.Finish);
    }

    /// <summary>Quests left in progress although their conditions are met (saves stuck by the rule above).</summary>
    public static void RecheckQuests(PlayerSave s)
    {
        foreach (var q in s.Quests.Where(q => q.Status == (int)QuestStatus.InProgress && Done(q)).ToList())
        {
            Log.Info($"クエスト {q.Id} は条件を満たしているため完了にします");
            Complete(s, q, null);
        }
    }

    public static Pb.Quest QuestPb(QuestSave q)
    {
        var p = new Pb.Quest { QuestId = q.Id, Status = (QuestStatus)q.Status, BonusTimes = Math.Max(1, q.Bonus) };
        // 公式（記録 2026-12-03, 500111・521005）: 条件を満たし報酬が受取待ちのクエストは、条件も Completed。
        // 条件の Finish は受け取った後だけ。Finish のまま送ると NPC 依頼の画面が「完了」になり受け取れない（不具合 2026-12-07）。
        bool waiting = q.Status == (int)QuestStatus.Completed;
        foreach (var c in q.Conds)
            p.Conditions.Add(new Condition { ConditionId = c.Id, Progress = c.Progress, Status = waiting && c.Status == (int)QuestStatus.Finish ? QuestStatus.Completed : (QuestStatus)c.Status });
        return p;
    }

    /// <summary>
    /// Advance quest conditions of the given achieve type whose Param contains <paramref name="param"/>.
    /// Returns the quests that changed (for QuestNotice).
    /// </summary>
    /// <summary>
    /// A battle won (encounter, mission, 異変フィールド, challenge). Character.CharacterAchieve: 「一緒に100回バトルしよう」
    /// (CharacterVictory 88) counts for every member of the team, 「チーフとして10回バトルしよう」 (CaptainVictory 89) for
    /// the leader. Inside a dungeon the team is the one it was entered with. Before 2.32 only 88 was counted, for the leader
    /// alone (不具合 2026-12-09: バトル数が数えられない).
    /// </summary>
    public static List<QuestSave> Victory(PlayerSave s)
    {
        var team = s.DungeonId != 0 && s.Field.Dungeons.TryGetValue(s.DungeonId, out var d) && d.Chars is { Length: > 0 } dc && dc.Any(c => c != 0)
            ? dc : s.Team;
        var o = new List<QuestSave>();
        foreach (var c in team.Where(c => c != 0).Distinct()) o.AddRange(Progress(s, EAchieveCondition.CharacterVictory, c));
        if (team.FirstOrDefault(c => c != 0) is var chief and not 0) o.AddRange(Progress(s, EAchieveCondition.CaptainVictory, chief));
        return o;
    }

    public static List<QuestSave> Progress(PlayerSave s, EAchieveCondition type, uint param, uint amount = 1, bool requireParam = false)
    {
        Achievements.Track(s, type, param, amount); // achievements / life tasks of the same condition
        Laplace.OnEvent(s, type, amount, param); // ラプラスツリーの収集実績（フィールドごと）
        BattlePass.OnEvent(s, type, param, amount); // 通行証のミッション
        WishShards.OnEvent(s, type, amount); // 祈りの欠片（行動ごとの確率ドロップ）
        var changed = Advance(s, type, param, requireParam, c => c + amount);
        // the same action also counts for the "any" conditions (補給箱を開ける, 任意のステージをクリア)
        if (type == EAchieveCondition.OpenBox) changed.AddRange(Progress(s, EAchieveCondition.OpenBox0, 0, amount));
        if (type == EAchieveCondition.DungeonPass) changed.AddRange(Progress(s, EAchieveCondition.FinishDungeon0, 0, amount));
        return changed;
    }

    /// <summary>Like Progress but sets the progress to an absolute value (counts such as ItemNum / AreaUlockNum).</summary>
    public static List<QuestSave> ProgressSet(PlayerSave s, EAchieveCondition type, uint param, uint value)
    {
        Achievements.TrackSet(s, type, param, value);
        return Advance(s, type, param, false, c => Math.Max(c, value));
    }

    /// <summary>
    /// Advance the condition whose ID is <paramref name="conditionId"/> (NpcTalkReq sends the condition ID itself,
    /// e.g. 11000111 for quest 100011, which is not in Achieve.Param).
    /// </summary>
    public static List<QuestSave> ProgressCondition(PlayerSave s, uint conditionId, uint amount = 1)
    {
        if (!GameData.Achieves.TryGetValue((int)conditionId, out var a)) return new();
        return Advance(s, (EAchieveCondition)a.NewAchieveCondition, 0, false, c => c + amount, conditionId);
    }

    static List<QuestSave> Advance(PlayerSave s, EAchieveCondition type, uint param, bool requireParam, Func<uint, uint> next, uint onlyCondition = 0)
    {
        var changed = new List<QuestSave>();
        foreach (var q in s.Quests.Where(q => q.Status == (int)QuestStatus.InProgress).ToList())
        {
            bool touched = false;
            foreach (var c in q.Conds.Where(c => c.Status == (int)QuestStatus.InProgress))
            {
                if (onlyCondition != 0 && c.Id != onlyCondition) continue;
                if (!GameData.Achieves.TryGetValue((int)c.Id, out var a) || a.NewAchieveCondition != (int)type) continue;
                if (requireParam && (a.Param.Count == 0 || !a.Param.Contains((int)param))) continue;
                if (a.Param.Count > 0 && param != 0 && !a.Param.Contains((int)param)) continue;
                var before = c.Progress;
                c.Progress = next(c.Progress);
                if (c.Progress == before) continue;
                if (c.Progress >= Math.Max(1, a.CountParam)) { c.Progress = (uint)Math.Max(1, a.CountParam); c.Status = (int)QuestStatus.Finish; }
                touched = true;
            }
            if (!touched) continue;
            changed.Add(q);
            s.PendingQuests.Add(q.Id);
            if (Done(q)) Complete(s, q, changed);
        }
        return changed;
    }

    // ------------------------------------------------------------ scene
    public static Vector3? ToPb(Vec3? v) => v == null ? null : V(v);
    static Vector3 V(Vec3? v) => v == null ? new Vector3() : new Vector3 { X = v.X, Y = v.Y, Z = v.Z, DecimalPlaces = v.Dp };
    public static Vec3? FromPb(Vector3? v) => v == null ? null : new Vec3 { X = v.X, Y = v.Y, Z = v.Z, Dp = v.DecimalPlaces };

    /// <summary>What the character wears in the scene: the preset in use (accessories, hidden parts, dye schemes).</summary>
    public static SceneCharacterOutfitPreset SceneOutfitOf(PlayerSave s, CharSave c) => SceneOutfit(c, s);

    static SceneCharacterOutfitPreset SceneOutfit(CharSave c, PlayerSave? s = null)
    {
        return SceneOutfitOf(WornPreset(c), s);
    }

    /// <summary>What the character wears now: the preset in use with the worn hat, hair and clothes.</summary>
    public static OutfitPreset WornPreset(CharSave c)
    {
        var p = OutfitPresetOf(c, InUseOutfitIndex(c));
        p.Hat = c.Hat; p.Hair = c.Hair; p.Clothes = c.Cloth;
        return p;
    }

    /// <summary>What the character comes with (Character.HatID / HairID / ClothID / OrnID).</summary>
    public static OutfitPreset InitialPreset(uint charId) =>
        GameData.Characters.TryGetValue((int)charId, out var cfg)
            ? DefaultPreset(new CharSave { Id = charId, Hat = (uint)cfg.HatID, Hair = (uint)cfg.HairID, Cloth = (uint)cfg.ClothID }, 0)
            : new OutfitPreset { OutfitHideInfo = new OutfitHideInfo() };

    /// <summary>An outfit for the scene; without a save the original colours.</summary>
    public static SceneCharacterOutfitPreset SceneOutfitOf(OutfitPreset p, PlayerSave? s)
    {
        OutfitDyeScheme? D(uint item, uint idx) => item != 0 ? DyeScheme(s, item, idx) : null;
        return new SceneCharacterOutfitPreset
        {
            Hat = p.Hat, Hair = p.Hair, Clothes = p.Clothes, Ornament = p.Ornament, HideInfo = p.OutfitHideInfo?.Clone() ?? new OutfitHideInfo(),
            HatDyeScheme = D(p.Hat, p.HatDyeSchemeIndex), HairDyeScheme = D(p.Hair, p.HairDyeSchemeIndex), ClothDyeScheme = D(p.Clothes, p.ClothesDyeSchemeIndex),
            OrnDyeScheme = D(p.Ornament, p.OrnamentDyeSchemeIndex),
            PendTop = p.PendTop, PendChest = p.PendChest, PendPelvis = p.PendPelvis, PendUpFace = p.PendUpFace, PendDownFace = p.PendDownFace,
            PendLeftHand = p.PendLeftHand, PendRightHand = p.PendRightHand, PendLeftFoot = p.PendLeftFoot, PendRightFoot = p.PendRightFoot,
            PendTopDyeScheme = D(p.PendTop, p.PendTopDyeSchemeIndex), PendChestDyeScheme = D(p.PendChest, p.PendChestDyeSchemeIndex),
            PendPelvisDyeScheme = D(p.PendPelvis, p.PendPelvisDyeSchemeIndex), PendUpFaceDyeScheme = D(p.PendUpFace, p.PendUpFaceDyeSchemeIndex),
            PendDownFaceDyeScheme = D(p.PendDownFace, p.PendDownFaceDyeSchemeIndex), PendLeftHandDyeScheme = D(p.PendLeftHand, p.PendLeftHandDyeSchemeIndex),
            PendRightHandDyeScheme = D(p.PendRightHand, p.PendRightHandDyeSchemeIndex), PendLeftFootDyeScheme = D(p.PendLeftFoot, p.PendLeftFootDyeSchemeIndex),
            PendRightFootDyeScheme = D(p.PendRightFoot, p.PendRightFootDyeSchemeIndex),
        };
    }

    public static SceneCharacter? SceneChar(PlayerSave s, uint id)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == id);
        if (c == null) return null;
        var oh = new OutfitDyeScheme { SchemeIndex = 0, IsUnLock = true };
        var sc = new SceneCharacter
        {
            CharId = c.Id, CharLv = c.Level, CharStar = c.Star, CharBreakLv = c.MaxLevel, WeaponId = c.WeaponId, WeaponStar = 1,
            Pos = V(s.Pos), Rot = V(s.Rot),
            // gathering needs the tools and the gather weapon (live SceneCharacter carries both)
            GatherWeapon = c.GatherWeapon,
            CharacterAppearance = AppearancePb(c.Appearance),
            OutfitPreset = SceneOutfit(c, s),
        };
        var pr = Preset(c, c.InUsePreset);
        foreach (var inst in pr.Armors.OrderBy(x => x.Key).Select(x => x.Value).Where(x => x != 0))
            if (s.Armors.FirstOrDefault(a => a.Instance == inst) is { } a) sc.Armors.Add(new BaseArmor { ArmorId = a.ArmorId });
        foreach (var inst in pr.Posters.OrderBy(x => x.Key).Select(x => x.Value).Where(x => x != 0))
            if (s.Posters.FirstOrDefault(p => p.Instance == inst) is { } p) sc.Posters.Add(new BasePoster { PosterId = p.PosterId, PosterStar = p.Star });
        if (s.Weapons.FirstOrDefault(w => w.Instance == c.WeaponInstance) is { Inscription: not 0 } wi)
        { sc.InscriptionId = wi.Inscription; sc.InscriptionLv = s.Inscriptions.FirstOrDefault(i => i.Id == wi.Inscription)?.Level ?? 1; }
        return sc;
    }

    // ------------------------------------------------------------ outfit presets
    /// <summary>The preset with this index: edited offline, else recorded, else built from the worn outfit.</summary>
    public static OutfitPreset OutfitPresetOf(CharSave c, uint index)
    {
        if (c.OutfitPresets.TryGetValue(index, out var b) && FromB64<OutfitPreset>(b) is { } op) { op.PresetIndex = index; return op; }
        var rec = FromB64<Character>(c.Raw)?.OutfitPresets.FirstOrDefault(o => o.PresetIndex == index);
        return rec?.Clone() ?? DefaultPreset(c, index);
    }

    static readonly Lazy<Dictionary<int, int>> FashionTypes = new(() =>
        GameData.LoadTable<global::Protocol.AllFashionDatas>("Fashion").FashionInfo.Datas.GroupBy(x => x.ID).ToDictionary(g => g.Key, g => g.First().NewFashionType));

    /// <summary>
    /// Default accessories of a character (Character.OrnID): 四喜 4041054 神算サングラス, 101004 4011044, 102001 4012014,
    /// 103002 4013024. The live server gives them with the character and wears them in every preset, in the slot of their
    /// Fashion.NewFashionType (recording 2026-12-02: 102001 pendChest 4012014, 103002 pendUpFace 4013024). Before 2.32 the
    /// tool gave only hat / hair / clothes (不具合 2026-12-10).
    /// </summary>
    public static IEnumerable<uint> DefaultOrnaments(uint charId) =>
        GameData.Characters.TryGetValue((int)charId, out var cfg) ? cfg.OrnID.Where(x => x != 0).Select(x => (uint)x) : Enumerable.Empty<uint>();

    static OutfitPreset DefaultPreset(CharSave c, uint index)
    {
        var p = new OutfitPreset { PresetIndex = index, Hat = c.Hat, Hair = c.Hair, Clothes = c.Cloth, OutfitHideInfo = new OutfitHideInfo() };
        foreach (var o in DefaultOrnaments(c.Id))
            switch ((EFashionType)FashionTypes.Value.GetValueOrDefault((int)o, (int)EFashionType.Orn))
            {
                case EFashionType.PendTop: p.PendTop = o; break;
                case EFashionType.PendChest: p.PendChest = o; break;
                case EFashionType.PendPelvis: p.PendPelvis = o; break;
                case EFashionType.PendUpFace: p.PendUpFace = o; break;
                case EFashionType.PendDownFace: p.PendDownFace = o; break;
                case EFashionType.PendLeftHand: p.PendLeftHand = o; break;
                case EFashionType.PendRightHand: p.PendRightHand = o; break;
                case EFashionType.PendLeftFoot: p.PendLeftFoot = o; break;
                case EFashionType.PendRightFoot: p.PendRightFoot = o; break;
                default: p.Ornament = o; break;
            }
        return p;
    }

    /// <summary>Once per login: default accessories of the characters owned (saves from before 2.32 lack them).</summary>
    public static void GrantDefaultOrnaments(PlayerSave s, List<ItemDetail>? changes = null)
    {
        foreach (var c in s.Characters)
            foreach (var o in DefaultOrnaments(c.Id))
                if (!s.Outfits.Contains(o)) { s.Outfits.Add(o); changes?.Add(OutfitDetail(o)); Log.Info($"{GameData.ItemName((int)c.Id)} の初期の装飾 {GameData.ItemName((int)o)} を付与"); }
    }

    static uint InUseOutfitIndex(CharSave c) => c.InUseOutfit ?? FromB64<Character>(c.Raw)?.InUseOutfitPresetIndex ?? 0;

    /// <summary>
    /// OutfitPresetUpdateReq / OutfitPresetSwitchReq (recording 2026-12-03): the answer echoes the preset / index;
    /// the server then pushes ServerSceneSyncDataNotice UPDATE_FASHION with the player's team. Editing the preset in
    /// use changes what the character wears.
    /// </summary>
    public static List<Google.Protobuf.IMessage> OutfitUpdate(PlayerSave s, string name, OutfitPresetUpdateReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null || req.Preset == null) return new() { new OutfitPresetUpdateRsp { Status = StatusCode.CfgNotFound, CharId = req.CharId } };
        var p = req.Preset.Clone();
        c.OutfitPresets[p.PresetIndex] = ToB64(p);
        if (p.PresetIndex == InUseOutfitIndex(c)) Wear(c, p);
        return new() { new OutfitPresetUpdateRsp { Status = StatusCode.Ok, CharId = req.CharId, Preset = req.Preset }, FashionNotice(s, name) };
    }

    public static List<Google.Protobuf.IMessage> OutfitSwitch(PlayerSave s, string name, OutfitPresetSwitchReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null || req.UsePresetIndex > 2) return new() { new OutfitPresetSwitchRsp { Status = StatusCode.CfgNotFound, CharId = req.CharId } };
        // keep what is worn in the preset being left (presets never edited are built from the worn outfit)
        var cur = OutfitPresetOf(c, InUseOutfitIndex(c));
        cur.Hat = c.Hat; cur.Hair = c.Hair; cur.Clothes = c.Cloth;
        c.OutfitPresets[cur.PresetIndex] = ToB64(cur);
        c.InUseOutfit = req.UsePresetIndex;
        Wear(c, OutfitPresetOf(c, req.UsePresetIndex));
        return new() { new OutfitPresetSwitchRsp { Status = StatusCode.Ok, CharId = req.CharId, UsePresetIndex = req.UsePresetIndex }, FashionNotice(s, name) };
    }

    /// <summary>OutfitHideSwitchReq: hide the hair ornament / braid of the preset in use (OnOutfitHideSwitchRsp sets the look from the answer's hideInfo).</summary>
    public static List<Google.Protobuf.IMessage> OutfitHide(PlayerSave s, string name, OutfitHideSwitchReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null) return new() { new OutfitHideSwitchRsp { Status = StatusCode.CfgNotFound, CharId = req.CharId, HideInfo = new OutfitHideInfo() } };
        var hide = req.HideInfo?.Clone() ?? new OutfitHideInfo();
        var p = OutfitPresetOf(c, InUseOutfitIndex(c));
        p.Hat = c.Hat; p.Hair = c.Hair; p.Clothes = c.Cloth;
        p.OutfitHideInfo = hide;
        c.OutfitPresets[p.PresetIndex] = ToB64(p);
        return new() { new OutfitHideSwitchRsp { Status = StatusCode.Ok, CharId = req.CharId, HideInfo = hide.Clone() }, FashionNotice(s, name) };
    }

    static void Wear(CharSave c, OutfitPreset p) { c.Hat = p.Hat; c.Hair = p.Hair; c.Cloth = p.Clothes; }

    public static ServerSceneSyncDataNotice FashionNoticeOf(PlayerSave s, string name) => FashionNotice(s, name);

    /// <summary>A character of the save wears the outfit (worn parts or accessories of the preset in use).</summary>
    public static bool Wears(PlayerSave s, uint outfit) => s.Characters.Any(c =>
    {
        if (c.Hat == outfit || c.Hair == outfit || c.Cloth == outfit) return true;
        var p = OutfitPresetOf(c, InUseOutfitIndex(c));
        return new[] { p.Ornament, p.PendTop, p.PendChest, p.PendPelvis, p.PendUpFace, p.PendDownFace, p.PendLeftHand, p.PendRightHand, p.PendLeftFoot, p.PendRightFoot }.Contains(outfit);
    });

    static ServerSceneSyncDataNotice FashionNotice(PlayerSave s, string name)
    {
        var n = new ServerSceneSyncDataNotice { Status = StatusCode.Ok };
        var d = new ServerSceneSyncData { PlayerId = s.UserId };
        d.ServerData.Add(new SceneServerData { ActionType = SceneActionType.UpdateFashion, Player = ScenePlayerOf(s, name) });
        n.Data.Add(d);
        return n;
    }

    public static ScenePlayer ScenePlayerOf(PlayerSave s, string name) => new()
    {
        PlayerId = s.UserId,
        PlayerName = name,
        Team = new SceneTeam
        {
            Char1 = SceneChar(s, s.Team.ElementAtOrDefault(0)),
            Char2 = SceneChar(s, s.Team.ElementAtOrDefault(1)),
            Char3 = SceneChar(s, s.Team.ElementAtOrDefault(2)),
        },
        Status = new ScenePlayerActionStatus(),
        AvatarFrame = s.AvatarFrame,
        PhoneCase = s.PhoneCase,
    };

    public static FurnitureDetailsInfo FurniturePb(FurnitureSave f) => new()
    {
        FurnitureId = f.Id, FurnitureItemId = f.ItemId, Pos = V(f.Pos), Rotation = V(f.Rot), LayerNum = f.Layer,
    };
}
