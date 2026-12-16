using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Equipment and bag (retest 2026-12-02 23:03): presets, gathering tools, bag lists built from the save,
/// armour upgrade, poster stars, inscriptions, pets, and two scene-sync requests.
/// Instance IDs: weapons, armour, posters and pets each have their own numbering on the live server (armour 1 and
/// poster 1 can both exist), so every lookup is per kind.
/// </summary>
public static class Equipment
{
    static readonly Lazy<M.AllArmorDatas> ArmorTables = new(() => GameData.LoadTable<M.AllArmorDatas>("Armor"));
    static readonly Lazy<M.AllPosterDatas> PosterTables = new(() => GameData.LoadTable<M.AllPosterDatas>("Poster"));
    static readonly Lazy<M.AllInscriptionDatas> InscriptionTables = new(() => GameData.LoadTable<M.AllInscriptionDatas>("Inscription"));

    /// <summary>Highest level of a chip (刻印): its last InscriptionGroupInfo row (1 when unknown).</summary>
    internal static uint InscriptionMaxLevel(uint id) =>
        (uint)Math.Max(1, InscriptionTables.Value.Inscription.Datas.FirstOrDefault(x => x.ID == id || x.ItemID == id)?.InscriptionGroupInfo.Max(g => g.Level) ?? 1);
    static readonly Lazy<M.AllPetDatas> PetTables = new(() => GameData.LoadTable<M.AllPetDatas>("Pet"));
    static readonly Lazy<Dictionary<int, M.ArmorConfigure>> Armors = new(() =>
    {
        var d = new Dictionary<int, M.ArmorConfigure>();
        foreach (var a in ArmorTables.Value.Armor.Datas) { d.TryAdd(a.ID, a); d.TryAdd(a.ItemID, a); }
        return d;
    });

    public static M.ArmorConfigure? ArmorConfig(uint id) => Armors.Value.GetValueOrDefault((int)id);

    static List<IMessage> WithPack(IMessage rsp, IEnumerable<ItemDetail> changes)
    {
        var o = new List<IMessage> { rsp };
        var l = changes.ToList();
        if (l.Count > 0) { var p = new PackNotice { Status = StatusCode.Ok }; p.Items.AddRange(l); o.Add(p); }
        return o;
    }

    static bool Pay(PlayerSave s, IEnumerable<(uint Id, long Num)> costs, List<ItemDetail> changes)
    {
        var need = costs.Where(c => c.Id != 0 && c.Num > 0).GroupBy(c => c.Id).Select(g => (Id: g.Key, Num: g.Sum(x => x.Num))).ToList();
        if (need.Any(c => Account.Payable(s, c.Id) < c.Num)) return false;
        foreach (var c in need) Account.Consume(s, c.Id, c.Num, changes);
        return true;
    }

    // ------------------------------------------------------------ equipment presets
    /// <summary>
    /// CharacterEquipUpdateReq{charId, equipmentPreset}: the whole preset (weapon, 4 armour slots, 3 poster slots,
    /// instance IDs; 0 = empty). Only the in-use preset changes wearers; an item worn by another character moves
    /// (the other character gets this character's old weapon so it is never left without one).
    /// </summary>
    public static List<IMessage> EquipUpdate(PlayerSave s, CharacterEquipUpdateReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null) return new() { new CharacterEquipUpdateRsp { Status = StatusCode.CharNotExist } };
        var np = req.EquipmentPreset ?? new EquipmentPreset();
        if (np.PresetIndex > 2) return new() { new CharacterEquipUpdateRsp { Status = StatusCode.BadReq } };
        var armors = np.Armors.Where(a => a.ArmorId != 0).ToList();
        var posters = np.Posters.Where(p => p.PosterId != 0).ToList();
        bool bad = (np.Weapon != 0 && s.Weapons.All(w => w.Instance != np.Weapon))
            || armors.Any(a => s.Armors.All(x => x.Instance != a.ArmorId))
            || posters.Any(p => s.Posters.All(x => x.Instance != p.PosterId))
            || armors.Select(a => a.ArmorId).Distinct().Count() != armors.Count
            || posters.Select(p => p.PosterId).Distinct().Count() != posters.Count;
        if (bad)
        {
            Log.Warn($"装備変更: 所持していない装備が指定されました（キャラ {req.CharId}）");
            return new() { new CharacterEquipUpdateRsp { Status = StatusCode.BadReq } };
        }

        var old = Account.Preset(c, np.PresetIndex);
        var target = new PresetSave
        {
            Index = np.PresetIndex,
            Weapon = np.Weapon != 0 ? np.Weapon : old.Weapon,
            Armors = armors.GroupBy(a => (int)a.EquipType).ToDictionary(g => g.Key, g => g.First().ArmorId),
            Posters = posters.GroupBy(p => (int)p.PosterIndex).ToDictionary(g => g.Key, g => g.First().PosterId),
        };
        c.LocalEquip = true;
        var rsp = new CharacterEquipUpdateRsp { Status = StatusCode.Ok };
        if (np.PresetIndex != c.InUsePreset)
        {
            // a preset not in use only remembers the choice
            c.Presets.RemoveAll(p => p.Index == np.PresetIndex); c.Presets.Add(target); c.Presets.Sort((a, b) => a.Index.CompareTo(b.Index));
            rsp.Character.Add(Account.CharacterPb(c, s));
            return new() { rsp };
        }

        var changed = new Dictionary<string, ItemDetail>();
        var others = new Dictionary<uint, CharSave>();
        WearWeapon(s, c, target.Weapon, changed, others);
        WearSet(s, c, old.Armors.Values, target.Armors.Values, k => s.Armors.FirstOrDefault(a => a.Instance == k), a => a.Wearer, (a, w) => a.Wearer = w,
            p => p.Armors, a => "a:" + a.Instance, a => Account.ArmorDetail(a), changed, others);
        WearSet(s, c, old.Posters.Values, target.Posters.Values, k => s.Posters.FirstOrDefault(p => p.Instance == k), p => p.Wearer, (p, w) => p.Wearer = w,
            p => p.Posters, p => "p:" + p.Instance, p => Account.PosterDetail(p), changed, others);
        c.Presets.RemoveAll(p => p.Index == np.PresetIndex); c.Presets.Add(target); c.Presets.Sort((a, b) => a.Index.CompareTo(b.Index));
        target.Weapon = c.WeaponInstance;

        rsp.Character.Add(Account.CharacterPb(c, s));
        foreach (var o in others.Values) rsp.Character.Add(Account.CharacterPb(o, s));
        rsp.Items.AddRange(changed.Values);
        Log.Info($"{GameData.ItemName((int)c.Id)} の装備を変更（武器 #{c.WeaponInstance}、モジュール {target.Armors.Count}、ポスター {target.Posters.Count}）");
        return WithPack(rsp, changed.Values);
    }

    static void WearWeapon(PlayerSave s, CharSave c, uint inst, Dictionary<string, ItemDetail> changed, Dictionary<uint, CharSave> others)
    {
        if (inst == 0 || inst == c.WeaponInstance) return;
        var w = s.Weapons.First(x => x.Instance == inst);
        var mine = s.Weapons.FirstOrDefault(x => x.Instance == c.WeaponInstance);
        var holder = w.Wearer != 0 && w.Wearer != c.Id ? s.Characters.FirstOrDefault(x => x.Id == w.Wearer) : null;
        if (holder != null)
        {
            // swap: the other character takes this character's weapon
            holder.WeaponInstance = mine?.Instance ?? 0; holder.WeaponId = mine?.WeaponId ?? 0;
            Account.Preset(holder, holder.InUsePreset).Weapon = holder.WeaponInstance;
            if (mine != null) { mine.Wearer = holder.Id; }
            others[holder.Id] = holder;
        }
        else if (mine != null) mine.Wearer = 0;
        if (mine != null) changed["w:" + mine.Instance] = Account.WeaponDetail(mine);
        w.Wearer = c.Id;
        c.WeaponInstance = w.Instance; c.WeaponId = w.WeaponId;
        changed["w:" + w.Instance] = Account.WeaponDetail(w);
    }

    static void WearSet<T>(PlayerSave s, CharSave c, IEnumerable<uint> before, IEnumerable<uint> after, Func<uint, T?> find,
        Func<T, uint> wearer, Action<T, uint> setWearer, Func<PresetSave, Dictionary<int, uint>> slots, Func<T, string> key, Func<T, ItemDetail> detail,
        Dictionary<string, ItemDetail> changed, Dictionary<uint, CharSave> others) where T : class
    {
        var b = before.Where(x => x != 0).ToHashSet(); var a = after.Where(x => x != 0).ToHashSet();
        foreach (var inst in b.Except(a))
            if (find(inst) is { } it) { setWearer(it, 0); changed[key(it)] = detail(it); }
        foreach (var inst in a.Except(b))
        {
            if (find(inst) is not { } it) continue;
            var prev = wearer(it);
            if (prev != 0 && prev != c.Id && s.Characters.FirstOrDefault(x => x.Id == prev) is { } holder)
            {
                foreach (var p in holder.Presets)
                    foreach (var k in slots(p).Where(kv => kv.Value == inst).Select(kv => kv.Key).ToList()) slots(p).Remove(k);
                others[holder.Id] = holder;
            }
            setWearer(it, c.Id);
            changed[key(it)] = detail(it);
        }
    }

    /// <summary>CharacterEquipPresetSwitchReq: wear the items of another preset.</summary>
    public static List<IMessage> PresetSwitch(PlayerSave s, CharacterEquipPresetSwitchReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null) return new() { new CharacterEquipPresetSwitchRsp { Status = StatusCode.CharNotExist } };
        if (req.PresetIndex > 2) return new() { new CharacterEquipPresetSwitchRsp { Status = StatusCode.BadReq } };
        if (req.PresetIndex == c.InUsePreset) return new() { new CharacterEquipPresetSwitchRsp { Status = StatusCode.Ok, PresetIndex = c.InUsePreset } };
        var old = Account.Preset(c, c.InUsePreset);
        var next = c.Presets.FirstOrDefault(p => p.Index == req.PresetIndex) ?? new PresetSave { Index = req.PresetIndex };
        // a preset without a (still owned) weapon keeps the current one
        var weapon = next.Weapon != 0 && s.Weapons.Any(w => w.Instance == next.Weapon) ? next.Weapon : c.WeaponInstance;
        var changed = new Dictionary<string, ItemDetail>(); var others = new Dictionary<uint, CharSave>();
        c.InUsePreset = req.PresetIndex;
        c.Presets.RemoveAll(p => p.Index == next.Index); c.Presets.Add(next); c.Presets.Sort((a, b) => a.Index.CompareTo(b.Index));
        var oldWeapon = c.WeaponInstance;
        WearWeapon(s, c, weapon, changed, others);
        next.Weapon = c.WeaponInstance;
        old.Weapon = oldWeapon;
        WearSet(s, c, old.Armors.Values, next.Armors.Values, k => s.Armors.FirstOrDefault(a => a.Instance == k), a => a.Wearer, (a, w) => a.Wearer = w,
            p => p.Armors, a => "a:" + a.Instance, a => Account.ArmorDetail(a), changed, others);
        WearSet(s, c, old.Posters.Values, next.Posters.Values, k => s.Posters.FirstOrDefault(p => p.Instance == k), p => p.Wearer, (p, w) => p.Wearer = w,
            p => p.Posters, p => "p:" + p.Instance, p => Account.PosterDetail(p), changed, others);
        c.LocalEquip = true;
        var rsp = new CharacterEquipPresetSwitchRsp { Status = StatusCode.Ok, PresetIndex = c.InUsePreset };
        rsp.Items.AddRange(changed.Values);
        return WithPack(rsp, changed.Values);
    }

    // ------------------------------------------------------------ gathering tools, badge, umbrella
    /// <summary>
    /// UpdateCharacterAppearanceReq: non-zero fields replace the character's. Tool fields are weapon instance IDs
    /// (EWeaponSystemType_Life). Without this the tools never reached the scene and nothing could be gathered.
    /// </summary>
    public static List<IMessage> UpdateAppearance(PlayerSave s, UpdateCharacterAppearanceReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharId);
        if (c == null) return new() { new UpdateCharacterAppearanceRsp { Status = StatusCode.CharNotExist, CharId = req.CharId } };
        var a = req.Appearance ?? new CharacterAppearance();
        var tools = new[] { a.InsectNetInstanceId, a.LoggingAxeInstanceId, a.WaterBottleInstanceId, a.MiningHammerInstanceId, a.CollectionGlovesInstanceId, a.FishingRodInstanceId, a.ShovelInstanceId };
        if (tools.Any(t => t != 0 && s.Weapons.All(w => w.Instance != t)))
            return new() { new UpdateCharacterAppearanceRsp { Status = StatusCode.BadReq, CharId = c.Id, Appearance = Account.AppearancePb(c.Appearance) } };
        var ap = c.Appearance;
        if (a.Badge != 0) ap.Badge = a.Badge;
        if (a.UmbrellaId != 0) ap.Umbrella = a.UmbrellaId;
        if (a.InsectNetInstanceId != 0) ap.InsectNet = a.InsectNetInstanceId;
        if (a.LoggingAxeInstanceId != 0) ap.LoggingAxe = a.LoggingAxeInstanceId;
        if (a.WaterBottleInstanceId != 0) ap.WaterBottle = a.WaterBottleInstanceId;
        if (a.MiningHammerInstanceId != 0) ap.MiningHammer = a.MiningHammerInstanceId;
        if (a.CollectionGlovesInstanceId != 0) ap.CollectionGloves = a.CollectionGlovesInstanceId;
        if (a.FishingRodInstanceId != 0) ap.FishingRod = a.FishingRodInstanceId;
        if (a.VehicleInstanceId != 0) ap.Vehicle = a.VehicleInstanceId;
        if (a.ShovelInstanceId != 0) ap.Shovel = a.ShovelInstanceId;
        c.LocalEquip = true;
        Log.Info($"{GameData.ItemName((int)c.Id)} の外観・道具を変更");
        // Official (capture 2026-12-03): only the Rsp, echoing the requested fields. A full appearance plus an extra
        // CharacterAppearanceUpdateNotice made the client show the "changed" popup more than once.
        return new() { new UpdateCharacterAppearanceRsp { Status = StatusCode.Ok, CharId = c.Id, Appearance = a.Clone() } };
    }

    public static List<IMessage> GatherWeaponUpdate(PlayerSave s, CharacterGatherWeaponUpdateReq req)
    {
        var c = s.Characters.FirstOrDefault(x => x.Id == req.CharacterId);
        if (c == null) return new() { new CharacterGatherWeaponUpdateRsp { Status = StatusCode.CharNotExist } };
        c.GatherWeapon = req.WeaponId; c.LocalEquip = true;
        return new() { new CharacterGatherWeaponUpdateRsp { Status = StatusCode.Ok } };
    }

    public static List<IMessage> Lock(PlayerSave s, LockEquipReq req)
    {
        if (req.EquipType == LockEquipReq.Types.LockEquip_EquipType.Armor)
        {
            var a = s.Armors.FirstOrDefault(x => x.Instance == req.InstanceId);
            if (a == null) return new() { new LockEquipRsp { Status = StatusCode.BadReq } };
            a.Lock = !a.Lock;
            return WithPack(new LockEquipRsp { Status = StatusCode.Ok }, new[] { Account.ArmorDetail(a) });
        }
        var w = s.Weapons.FirstOrDefault(x => x.Instance == req.InstanceId);
        if (w == null) return new() { new LockEquipRsp { Status = StatusCode.BadReq } };
        w.Lock = !w.Lock;
        return WithPack(new LockEquipRsp { Status = StatusCode.Ok }, new[] { Account.WeaponDetail(w) });
    }

    // ------------------------------------------------------------ bag lists (from the save, never the recording)
    static (int Start, int End) Page(int total, uint start, uint end)
    {
        int st = (int)Math.Min(start, (uint)total);
        int en = end == 0 ? total : (int)Math.Min(end, (uint)total);
        return (st, Math.Max(st, en));
    }

    static int WeaponSystem(uint weaponId) => GameData.Weapons.TryGetValue((int)weaponId, out var w) ? w.NewWeaponSystemType : 0;

    public static List<IMessage> GetWeapons(PlayerSave s, GetWeaponReq req)
    {
        var l = s.Weapons.Where(w => req.WeaponSystemType == EWeaponSystemType.None || WeaponSystem(w.WeaponId) == (int)req.WeaponSystemType).ToList();
        var (st, en) = Page(l.Count, req.StartIndex, req.EndIndex);
        var rsp = new GetWeaponRsp { Status = StatusCode.Ok, TotalNum = (uint)l.Count, EndIndex = (uint)en };
        rsp.Weapons.AddRange(l.Skip(st).Take(en - st).Select(Account.WeaponPb));
        return new() { rsp };
    }

    public static List<IMessage> GetArmors(PlayerSave s, GetArmorReq req)
    {
        var l = s.Armors.Where(a => req.WeaponSystemType == EWeaponSystemType.None || (ArmorConfig(a.ArmorId)?.NewWeaponSystemType ?? 0) == (int)req.WeaponSystemType).ToList();
        var (st, en) = Page(l.Count, req.StartIndex, req.EndIndex);
        var rsp = new GetArmorRsp { Status = StatusCode.Ok, TotalNum = (uint)l.Count, EndIndex = (uint)en };
        rsp.Armors.AddRange(l.Skip(st).Take(en - st).Select(Account.ArmorPb));
        return new() { rsp };
    }

    public static List<IMessage> GetPosters(PlayerSave s, GetPosterReq req)
    {
        var (st, en) = Page(s.Posters.Count, req.StartIndex, req.EndIndex);
        var rsp = new GetPosterRsp { Status = StatusCode.Ok, TotalNum = (uint)s.Posters.Count, EndIndex = (uint)en };
        rsp.Posters.AddRange(s.Posters.Skip(st).Take(en - st).Select(Account.PosterPb));
        return new() { rsp };
    }

    public static List<IMessage> GetPets(PlayerSave s, GetPetReq req)
    {
        var (st, en) = Page(s.Pets.Count, req.StartIndex, req.EndIndex);
        var rsp = new GetPetRsp { Status = StatusCode.Ok, TotalNum = (uint)s.Pets.Count, EndIndex = (uint)en };
        rsp.Pets.AddRange(s.Pets.Skip(st).Take(en - st).Select(Account.PetPb));
        return new() { rsp };
    }

    /// <summary>Everything characters wear: weapons, armour, posters (the live server answers all three).</summary>
    public static List<IMessage> AllCharacterEquip(PlayerSave s)
    {
        var rsp = new GetAllCharacterEquipRsp { Status = StatusCode.Ok };
        foreach (var w in s.Weapons.Where(w => w.Wearer != 0)) rsp.Items.Add(Account.WeaponDetail(w));
        foreach (var a in s.Armors.Where(a => a.Wearer != 0)) rsp.Items.Add(Account.ArmorDetail(a));
        foreach (var p in s.Posters.Where(p => p.Wearer != 0)) rsp.Items.Add(Account.PosterDetail(p));
        return new() { rsp };
    }

    /// <summary>Wearer fields agree with the in-use presets (captured data and older saves).</summary>
    public static void SyncWearers(PlayerSave s)
    {
        var wear = new Dictionary<string, uint>();
        foreach (var c in s.Characters)
        {
            var p = Account.Preset(c, c.InUsePreset);
            if (c.WeaponInstance != 0) wear["w:" + c.WeaponInstance] = c.Id;
            foreach (var a in p.Armors.Values.Where(x => x != 0)) wear["a:" + a] = c.Id;
            foreach (var q in p.Posters.Values.Where(x => x != 0)) wear["p:" + q] = c.Id;
        }
        foreach (var w in s.Weapons) w.Wearer = wear.GetValueOrDefault("w:" + w.Instance);
        foreach (var a in s.Armors) a.Wearer = wear.GetValueOrDefault("a:" + a.Instance);
        foreach (var p in s.Posters) p.Wearer = wear.GetValueOrDefault("p:" + p.Instance);
    }

    // ------------------------------------------------------------ armour upgrade
    /// <summary>
    /// ArmorStrengthReq: Armor.ArmorPropertyID -> ArmorProperty group (propertyIndex, else the one containing the
    /// armour level) -> StrengthenID -> ArmorStrengthen level+1 materials.
    /// </summary>
    public static List<IMessage> ArmorStrength(PlayerSave s, ArmorStrengthReq req)
    {
        var a = s.Armors.FirstOrDefault(x => x.Instance == req.ArmorInstanceId);
        if (a == null) return new() { new ArmorStrengthRsp { Status = StatusCode.BadReq, ArmorInstanceId = req.ArmorInstanceId } };
        ArmorStrengthRsp Rsp(StatusCode st) => new() { Status = st, ArmorInstanceId = a.Instance, StrengthLevel = a.StrengthLevel };
        var cfg = ArmorConfig(a.ArmorId);
        var prop = cfg == null ? null : ArmorTables.Value.ArmorProperty.Datas.FirstOrDefault(x => x.ID == cfg.ArmorPropertyID);
        var groups = prop?.ArmorPropertyGroupInfo;
        var idx = (int)Account.ArmorPb(a).PropertyIndex;
        var group = groups == null ? null : (idx >= 1 && idx <= groups.Count ? groups[idx - 1] : groups.FirstOrDefault(g => g.MinLevel <= a.Level && a.Level <= g.MaxLevel) ?? groups.FirstOrDefault());
        var steps = group == null ? null : ArmorTables.Value.ArmorStrengthen.Datas.FirstOrDefault(x => x.ID == group.StrengthenID);
        if (steps == null) return new() { Rsp(StatusCode.CfgNotFound) };
        var next = steps.ArmorStrengthenGroupInfo.FirstOrDefault(x => x.Level == a.StrengthLevel + 1);
        if (next == null) return new() { Rsp(StatusCode.ArmorMaxStrengthLevel) };
        var changes = new List<ItemDetail>();
        if (!Pay(s, next.ArmorStrengthNeedItem.Select(n => ((uint)n.NeedItemID, (long)n.NeedItemCount)), changes)) return new() { Rsp(StatusCode.ItemNotEnough) };
        a.StrengthLevel++;
        changes.Add(Account.ArmorDetail(a));
        Achievements.Track(s, EAchieveCondition.StarUpArmorNum, a.ArmorId, 1);
        Log.Info($"モジュール {GameData.ItemName((int)a.ArmorId)}（#{a.Instance}）強化 +{a.StrengthLevel}");
        return WithPack(Rsp(StatusCode.Ok), changes);
    }

    // ------------------------------------------------------------ poster stars
    static int PosterMaxStar(uint posterId)
    {
        var p = PosterTables.Value.Poster.Datas.FirstOrDefault(x => x.ID == posterId || x.ItemID == posterId);
        var prop = p == null ? null : PosterTables.Value.PosterProperty.Datas.FirstOrDefault(x => x.ID == p.PropertyID);
        return prop == null || prop.PosterPropertyGroupInfo.Count == 0 ? 5 : prop.PosterPropertyGroupInfo.Max(g => g.Star);
    }

    /// <summary>PosterStarUpReq: each spare copy of the same poster (not worn) raises the star by one, up to the table maximum.</summary>
    public static List<IMessage> PosterStarUp(PlayerSave s, PosterStarUpReq req)
    {
        var p = s.Posters.FirstOrDefault(x => x.Instance == req.PosterInstanceId);
        if (p == null) return new() { new PosterStarUpRsp { Status = StatusCode.BadReq, PosterInstanceId = req.PosterInstanceId } };
        var max = PosterMaxStar(p.PosterId);
        if (p.Star >= max) return new() { new PosterStarUpRsp { Status = StatusCode.PosterMaxStar, PosterInstanceId = p.Instance, Star = p.Star } };
        var used = new List<uint>();
        foreach (var id in req.CostPosterInstanceId.Distinct())
        {
            if (p.Star + used.Count >= max) break;
            var cst = s.Posters.FirstOrDefault(x => x.Instance == id);
            if (cst == null || cst == p || cst.PosterId != p.PosterId || cst.Wearer != 0) continue;
            used.Add(id);
        }
        if (used.Count == 0) return new() { new PosterStarUpRsp { Status = StatusCode.ItemNotEnough, PosterInstanceId = p.Instance, Star = p.Star } };
        s.Posters.RemoveAll(x => used.Contains(x.Instance));
        p.Star = (uint)Math.Min(max, p.Star + used.Count);
        var rsp = new PosterStarUpRsp { Status = StatusCode.Ok, PosterInstanceId = p.Instance, Star = p.Star };
        rsp.CostPosterInstanceId.AddRange(used);
        if (p.Wearer != 0 && s.Characters.FirstOrDefault(c => c.Id == p.Wearer) is { } w) rsp.Character.Add(Account.CharacterPb(w, s));
        Achievements.Track(s, EAchieveCondition.PosterStarUpnum, p.PosterId, (uint)used.Count);
        Log.Info($"ポスター {GameData.ItemName((int)p.PosterId)}（#{p.Instance}）★{p.Star}（素材 {used.Count} 枚）");
        return WithPack(rsp, new[] { Account.PosterDetail(p) });
    }

    // ------------------------------------------------------------ inscriptions (刻印)
    /// <summary>Chips a reward pool always gives (the chip pools of the client's tables hold one chip ×1 each).</summary>
    static IEnumerable<uint> PoolChips(int poolId)
    {
        if (poolId == 0 || !GameData.RewardPools.TryGetValue(poolId, out var p)) yield break;
        foreach (var g in p.RewardPoolGroup)
            if (GameData.RewardItemPools.TryGetValue(g.RewardPoolGroupID, out var ip) && ip.RewardItemPoolGroup.Count == 1
                && GameData.Tag(ip.RewardItemPoolGroup[0].ItemID) == (int)EBagItemTag.Inscription)
                yield return (uint)ip.RewardItemPoolGroup[0].ItemID;
    }

    /// <summary>
    /// Chips received before copies raised the level (≤ 0.5.2, 不具合 2026-12-15). Every source of a chip is a one-time
    /// one that the save remembers: finished quests (Reward / FirstReward; サブクエスト also SideFirstClaimed, as they are
    /// offered again) and opened chests (BoxSave.BoxId). The level is raised to the number of copies those gave, never
    /// lowered, so it can run at every login. A chip still lying in a chest is not counted: its pickup raises the level.
    /// </summary>
    public static void CatchUpInscriptions(PlayerSave s)
    {
        var copies = new Dictionary<uint, uint>();
        void Add(int pool) { foreach (var c in PoolChips(pool)) copies[c] = copies.GetValueOrDefault(c) + 1; }
        var finished = s.Quests.Where(q => q.Status == (int)QuestStatus.Finish).Select(q => q.Id).ToHashSet();
        foreach (var id in finished.Union(s.Ext.SideFirstClaimed))
            if (GameData.Quests.TryGetValue((int)id, out var q)) { if (finished.Contains(id)) Add(q.Reward); Add(q.FirstReward); }
        foreach (var b in s.Field.Boxes.Values)
            if (b.Opened && !b.Rewards.Any(r => GameData.Tag((int)r.Id) == (int)EBagItemTag.Inscription))
                Add(Field.ByWorldLevel(s, Field.BoxPool(b.BoxId)));
        foreach (var (id, n) in copies)
        {
            var to = Math.Min(n, InscriptionMaxLevel(id));
            var ins = s.Inscriptions.FirstOrDefault(x => x.Id == id);
            if (ins != null && ins.Level >= to) continue;
            Log.Info($"チップ {GameData.ItemName((int)id)} Lv{ins?.Level ?? 0} → Lv{to}（以前の重複入手 {n} 枚分の補填）");
            if (ins == null) s.Inscriptions.Add(ins = new InscriptionSave { Id = id });
            s.ObtainedIds.Add(id);
            ins.Level = to;
        }
    }

    /// <summary>
    /// WeaponInscriptionInlaidReq{weaponInstanceId, inscriptionId}: one inscription per weapon. The inscription
    /// leaves the weapon it was on, the weapon's old inscription is freed. Cost: the inscription's current level row
    /// (NeedGoldCount coins + InscriptionNeedItem), as in the reference server (estimate).
    /// </summary>
    public static List<IMessage> InscriptionInlaid(PlayerSave s, WeaponInscriptionInlaidReq req)
    {
        var w = s.Weapons.FirstOrDefault(x => x.Instance == req.WeaponInstanceId);
        if (w == null) return new() { new WeaponInscriptionInlaidRsp { Status = StatusCode.BadReq } };
        var ins = s.Inscriptions.FirstOrDefault(x => x.Id == req.InscriptionId);
        if (ins == null) return new() { new WeaponInscriptionInlaidRsp { Status = StatusCode.ItemNotEnough } };
        if (w.Inscription == ins.Id) return new() { new WeaponInscriptionInlaidRsp { Status = StatusCode.Ok } };
        var cfg = InscriptionTables.Value.Inscription.Datas.FirstOrDefault(x => x.ID == ins.Id || x.ItemID == ins.Id);
        var row = cfg?.InscriptionGroupInfo.FirstOrDefault(g => g.Level == Math.Max(1, ins.Level)) ?? cfg?.InscriptionGroupInfo.FirstOrDefault();
        var changes = new List<ItemDetail>();
        var costs = new List<(uint, long)>();
        if (row != null)
        {
            costs.Add((101u, row.NeedGoldCount));
            costs.AddRange(row.InscriptionNeedItem.Select(n => ((uint)n.NeedItemID, (long)n.ItemCount)));
        }
        if (!Pay(s, costs, changes)) return new() { new WeaponInscriptionInlaidRsp { Status = StatusCode.ItemNotEnough } };
        var rsp = new WeaponInscriptionInlaidRsp { Status = StatusCode.Ok };
        if (w.Inscription != 0 && s.Inscriptions.FirstOrDefault(x => x.Id == w.Inscription) is { } freed)
        {
            freed.Weapon = 0;
            rsp.Inscriptions.Add(Account.InscriptionDetail(freed).MainItem.Inscription);
            changes.Add(Account.InscriptionDetail(freed));
        }
        if (ins.Weapon != 0 && ins.Weapon != w.Instance && s.Weapons.FirstOrDefault(x => x.Instance == ins.Weapon) is { } prev)
        {
            prev.Inscription = 0;
            rsp.WeaponInstances.Add(Account.WeaponPb(prev));
            changes.Add(Account.WeaponDetail(prev));
        }
        w.Inscription = ins.Id; ins.Weapon = w.Instance;
        rsp.WeaponInstances.Add(Account.WeaponPb(w));
        rsp.Inscriptions.Add(Account.InscriptionDetail(ins).MainItem.Inscription);
        changes.Add(Account.WeaponDetail(w)); changes.Add(Account.InscriptionDetail(ins));
        rsp.Items.AddRange(changes.Where(d => d.MainItem.ItemCase != ItemInfo.ItemOneofCase.BaseItem));
        Log.Info($"武器 #{w.Instance} に刻印 {GameData.ItemName((int)ins.Id)}");
        return WithPack(rsp, changes);
    }

    public static List<IMessage> InscriptionRemove(PlayerSave s, WeaponInscriptionRemoveReq req)
    {
        var w = s.Weapons.FirstOrDefault(x => x.Instance == req.WeaponInstanceId);
        if (w == null) return new() { new WeaponInscriptionRemoveRsp { Status = StatusCode.BadReq, WeaponInstanceId = req.WeaponInstanceId } };
        var changes = new List<ItemDetail>();
        if (w.Inscription != 0 && s.Inscriptions.FirstOrDefault(x => x.Id == w.Inscription) is { } ins) { ins.Weapon = 0; changes.Add(Account.InscriptionDetail(ins)); }
        w.Inscription = 0;
        changes.Add(Account.WeaponDetail(w));
        return WithPack(new WeaponInscriptionRemoveRsp { Status = StatusCode.Ok, WeaponInstanceId = w.Instance }, changes);
    }

    // ------------------------------------------------------------ pets
    public static PetSave NewPet(PlayerSave s, uint itemId, uint scene, uint area)
    {
        var p = new PetSave { Instance = s.NextInstanceId++, ItemId = itemId, Name = GameData.ItemName((int)itemId) };
        var pi = new PetInstance { ItemId = itemId, InstanceId = p.Instance, Name = p.Name, Level = 1, Star = 1, CatchSceneId = scene, CatchAreaId = area, CatchTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        p.Raw = Account.ToB64(pi);
        s.Pets.Add(p);
        return p;
    }

    /// <summary>PetCaptureReq{monster_id, hp, max_hp, catcher_id}: the Pet row of the monster; the weaker the monster, the likelier (estimate).</summary>
    public static List<IMessage> PetCapture(PlayerSave s, PetCaptureReq req)
    {
        var cfg = PetTables.Value.Pet.Datas.FirstOrDefault(x => x.MonsterID == req.MonsterId);
        if (cfg == null) return new() { new PetCaptureRsp { Status = StatusCode.CfgNotFound } };
        var changes = new List<ItemDetail>();
        if (req.CatcherId != 0 && GameData.Items.ContainsKey((int)req.CatcherId) && !Account.Consume(s, req.CatcherId, 1, changes))
            return new() { new PetCaptureRsp { Status = StatusCode.ItemNotEnough } };
        double hpRate = req.MaxHp == 0 ? 0 : Math.Clamp((double)req.Hp / req.MaxHp, 0, 1);
        bool ok = cfg.DecisionCapture || Random.Shared.NextDouble() < 1 - 0.8 * hpRate;
        var rsp = new PetCaptureRsp { Status = StatusCode.Ok, Success = ok };
        if (ok)
        {
            var p = NewPet(s, (uint)cfg.ID, s.SceneId, req.CatchAreaId);
            var d = Account.PetDetail(p);
            rsp.Items.Add(d); changes.Add(d);
            Log.Info($"ペット {p.Name} を捕獲");
        }
        return WithPack(rsp, changes);
    }

    public static List<IMessage> ChangePet(PlayerSave s, ChangePetReq req)
    {
        if (req.PetInstanceId != 0 && s.Pets.All(p => p.Instance != req.PetInstanceId)) return new() { new ChangePetRsp { Status = StatusCode.PetNotFound } };
        s.CurrentPet = req.PetInstanceId;
        return new() { new ChangePetRsp { Status = StatusCode.Ok, PetInstanceId = req.PetInstanceId } };
    }

    public static List<IMessage> PetRename(PlayerSave s, PetRenameReq req)
    {
        var p = s.Pets.FirstOrDefault(x => x.Instance == req.PetInstanceId);
        if (p == null) return new() { new PetRenameRsp { Status = StatusCode.PetNotFound } };
        p.Name = req.Name ?? "";
        return WithPack(new PetRenameRsp { Status = StatusCode.Ok, PetInstanceId = p.Instance, Name = p.Name }, new[] { Account.PetDetail(p) });
    }

    /// <summary>PetDecomposeReq: release pets for Pet.ReleaseReward (the row's item for the pet's star; estimate).</summary>
    public static List<IMessage> PetDecompose(PlayerSave s, PetDecomposeReq req)
    {
        var rsp = new PetDecomposeRsp { Status = StatusCode.Ok };
        var changes = new List<ItemDetail>();
        foreach (var id in req.PetInstanceIds.Distinct())
        {
            var p = s.Pets.FirstOrDefault(x => x.Instance == id);
            if (p == null) continue;
            var star = (int)Math.Max(1, Account.PetPb(p).Star);
            var cfg = PetTables.Value.Pet.Datas.FirstOrDefault(x => x.ID == p.ItemId);
            foreach (var rr in cfg?.ReleaseReward ?? Enumerable.Empty<int>())
            {
                var row = PetTables.Value.ReleaseReward.Datas.FirstOrDefault(x => x.ID == rr);
                if (row == null || row.ReleaseRewardItem.Count == 0) continue;
                var it = row.ReleaseRewardItem[Math.Min(star, row.ReleaseRewardItem.Count) - 1];
                var got = new List<ItemDetail>();
                var had = new Dictionary<uint, long>(s.Items);
                Account.Grant(s, (uint)it.ReleaseRewardID, Math.Max(1, it.ReleaseRewardCount), got);
                rsp.Items.AddRange(Account.Shown(got, had)); changes.AddRange(got);
            }
            s.Pets.Remove(p);
            if (s.CurrentPet == id) s.CurrentPet = 0;
            rsp.PetInstanceIds.Add(id);
        }
        if (rsp.PetInstanceIds.Count == 0) rsp.Status = StatusCode.PetNotFound;
        return WithPack(rsp, changes);
    }

    // ------------------------------------------------------------ scene sync (single player: echo)
    /// <summary>ChangeMusicalItemReq: the instrument shown on the player (echo; the item ID of a placed furniture instrument).</summary>
    public static List<IMessage> ChangeMusicalItem(PlayerSave s, ChangeMusicalItemReq req)
    {
        var rsp = new ChangeMusicalItemRsp { Status = StatusCode.Ok, Source = req.Source, MusicalItemInstanceId = req.MusicalItemInstanceId };
        if (req.MusicalItemInstanceId != 0)
            rsp.MusicalItemId = s.MyFurniture.FirstOrDefault(f => f.Id == req.MusicalItemInstanceId)?.ItemId
                ?? s.OpenChannelFurniture.Values.FirstOrDefault(f => f.Id == req.MusicalItemInstanceId)?.ItemId ?? 0;
        return new() { rsp };
    }

    /// <summary>SceneInterActionPlayStatusReq: interaction state (sitting, playing ...) echoed to the own client.</summary>
    public static List<IMessage> SceneInterActionPlayStatus(PlayerSave s, SceneInterActionPlayStatusReq req) => new()
    {
        new SceneInterActionPlayStatusRsp { Status = StatusCode.Ok },
        new SceneInterActionPlayStatusNotice { Status = StatusCode.Ok, ActionStatus = req.ActionStatus?.Clone() ?? new ScenePlayerActionStatus(), PushType = req.PushType, PlayerId = s.UserId },
    };
}
