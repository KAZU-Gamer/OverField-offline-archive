using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// Captured account -> local state (audit 2026-12-02 P0, retest 23:03). The recorded login state is copied into
/// save.json once, and from then on the account is handled like a generated one.
///
/// Copied: player level / exp / world level; characters with equipment presets, tools (characterAppearance),
/// gather weapon and everything else of pb.Character (kept raw); team; the bag from the full lists
/// (GetWeaponRsp / GetArmorRsp / GetPosterRsp / GetPetRsp, paged answers merged) plus the login PackNotice
/// (base items, outfits, inscriptions); wearers from GetAllCharacterEquipRsp; unlocked functions, quests,
/// story rewards received (questDetail.chapters); life skills (GetLifeInfoRsp ×6); achievements
/// (GetAchieveOneGroupRsp, GetAchieveGroupListRsp); field state of the recorded scenes, warp points, 図鑑.
/// Not copied: gacha counters, 通行証, furniture layout, mail, friends.
///
/// Re-import (<see cref="Merge"/>): a new recording rebuilds the official part and keeps what was gained locally
/// (items as "official + local change since the last import", local instances, rewards, quest progress, field
/// progress, furniture, equipment changed locally). save.json is backed up first.
/// </summary>
public static class CaptureSeed
{
    static T? Parse<T>(string b64) where T : class, Google.Protobuf.IMessage<T>, new() => Account.FromB64<T>(b64);

    /// <summary>The recorded "UID" shown in game (PlayerMainDataRsp.playerLabel), or null.</summary>
    public static uint? RecordedLabel(ReplayData replay)
        => replay.Rsp.TryGetValue("PlayerMainDataRsp", out var b) ? Parse<PlayerMainDataRsp>(b)?.PlayerLabel : null;

    public static void Apply(PlayerSave s, ReplayData replay)
    {
        T? Rsp<T>(string name) where T : class, Google.Protobuf.IMessage<T>, new()
            => replay.Rsp.TryGetValue(name, out var b) ? Parse<T>(b) : null;
        // all recorded answers of a request the screens send several times (falls back to the last one)
        IEnumerable<T> All<T>(string name) where T : class, Google.Protobuf.IMessage<T>, new()
        {
            if (replay.All.TryGetValue(name, out var l) && l.Count > 0) { foreach (var b in l) if (Parse<T>(b) is { } m) yield return m; }
            else if (Rsp<T>(name) is { } last) yield return last;
        }
        IEnumerable<T> Pushed<T>(string req) where T : class, Google.Protobuf.IMessage<T>, new()
        {
            if (!replay.Sequences.TryGetValue(req, out var seq)) yield break;
            foreach (var e in seq.Where(e => e.Name == typeof(T).Name))
                if (Parse<T>(e.Body) is { } m) yield return m;
        }

        var md = Rsp<PlayerMainDataRsp>("PlayerMainDataRsp");
        if (md == null) { Log.Warn("記録に PlayerMainDataRsp がないため、記録アカウントをローカル化できません"); return; }

        if (md.PlayerId != 0) s.UserId = (uint)md.PlayerId;
        if (md.PlayerLabel != 0) s.PlayerLabel = md.PlayerLabel; // the UID shown in game (differs from playerId)
        if (!string.IsNullOrEmpty(md.PlayerName) && string.IsNullOrEmpty(s.Name)) s.Name = md.PlayerName;
        s.Level = Math.Max(1, md.Level); s.Exp = md.Exp; s.WorldLevel = Math.Max(1, md.WorldLevel);
        if (md.SceneId != 0) { s.SceneId = md.SceneId; s.ChannelId = Math.Max(1, md.ChannelId); }
        s.TutorialDone = true; // a recorded account has played the tutorial
        if (md.CreateTime != 0) s.CreateTime = md.CreateTime;
        if (md.Head != 0) s.Head = md.Head;
        if (!string.IsNullOrEmpty(md.Sign)) s.Sign = md.Sign;
        s.AvatarFrame = md.Appearance?.AvatarFrame ?? 0; s.Pendant = md.Appearance?.Pendant ?? 0;
        s.PhoneBackground = md.PhoneBackground; s.PhoneCase = md.PhoneCase;

        // ---------------- bag
        s.Items.Clear(); s.Weapons.Clear(); s.Outfits.Clear(); s.Posters.Clear(); s.Armors.Clear(); s.Inscriptions.Clear(); s.Pets.Clear();
        uint maxInstance = 0;
        void AddWeapon(WeaponInstance w)
        {
            if (w.InstanceId == 0) return;
            s.Weapons.RemoveAll(x => x.Instance == w.InstanceId);
            s.Weapons.Add(new WeaponSave { Instance = w.InstanceId, WeaponId = w.WeaponId, Wearer = w.WearerId, Level = Math.Max(1, w.Level), StrengthLevel = w.StrengthLevel, Lock = w.IsLock, Inscription = w.Inscription1, Raw = Account.ToB64(w) });
            maxInstance = Math.Max(maxInstance, w.InstanceId);
        }
        void AddArmor(ArmorInstance a)
        {
            if (a.InstanceId == 0) return;
            s.Armors.RemoveAll(x => x.Instance == a.InstanceId);
            s.Armors.Add(new ArmorSave { Instance = a.InstanceId, ArmorId = a.ArmorId, Wearer = a.WearerId, Level = Math.Max(1, a.Level), StrengthLevel = a.StrengthLevel, Lock = a.IsLock, Raw = Account.ToB64(a) });
            maxInstance = Math.Max(maxInstance, a.InstanceId);
        }
        void AddPoster(PosterInstance p)
        {
            if (p.InstanceId == 0) return;
            s.Posters.RemoveAll(x => x.Instance == p.InstanceId);
            s.Posters.Add(new PosterSave { Instance = p.InstanceId, PosterId = p.PosterId, Wearer = p.WearerId, Star = Math.Max(1, p.Star) });
            maxInstance = Math.Max(maxInstance, p.InstanceId);
        }
        void AddPet(PetInstance p)
        {
            if (p.InstanceId == 0) return;
            s.Pets.RemoveAll(x => x.Instance == p.InstanceId);
            s.Pets.Add(new PetSave { Instance = p.InstanceId, ItemId = p.ItemId, Name = p.Name, Raw = Account.ToB64(p) });
            maxInstance = Math.Max(maxInstance, p.InstanceId);
        }
        foreach (var pack in Pushed<PackNotice>("PlayerMainDataReq").Concat(Pushed<PackNotice>("PlayerLoginReq")))
            foreach (var d in pack.Items)
            {
                var it = d.MainItem; if (it == null || it.ItemId == 0 || d.PackType == ItemDetail.Types.PackType.TempPack) continue;
                switch (it.ItemCase)
                {
                    case ItemInfo.ItemOneofCase.BaseItem: s.Items[it.ItemId] = it.BaseItem.Num; s.ObtainedIds.Add(it.ItemId); break;
                    case ItemInfo.ItemOneofCase.Weapon: AddWeapon(it.Weapon); s.ObtainedIds.Add(it.Weapon.WeaponId); break;
                    case ItemInfo.ItemOneofCase.Armor: AddArmor(it.Armor); s.ObtainedIds.Add(it.Armor.ArmorId); break;
                    case ItemInfo.ItemOneofCase.Poster: AddPoster(it.Poster); s.ObtainedIds.Add(it.Poster.PosterId); break;
                    case ItemInfo.ItemOneofCase.Pet: AddPet(it.Pet); break;
                    case ItemInfo.ItemOneofCase.Outfit: if (!s.Outfits.Contains(it.ItemId)) s.Outfits.Add(it.ItemId); s.ObtainedIds.Add(it.ItemId); break;
                    case ItemInfo.ItemOneofCase.Inscription:
                        s.Inscriptions.RemoveAll(x => x.Id == it.Inscription.InscriptionId);
                        s.Inscriptions.Add(new InscriptionSave { Id = it.Inscription.InscriptionId, Level = Math.Max(1, it.Inscription.Level), Weapon = it.Inscription.WeaponInstanceId });
                        s.ObtainedIds.Add(it.ItemId);
                        break;
                }
            }
        // the full lists (the login PackNotice only carries part of the bag)
        foreach (var r in All<GetWeaponRsp>("GetWeaponRsp")) foreach (var w in r.Weapons) AddWeapon(w);
        foreach (var r in All<GetArmorRsp>("GetArmorRsp")) foreach (var a in r.Armors) AddArmor(a);
        foreach (var r in All<GetPosterRsp>("GetPosterRsp")) foreach (var p in r.Posters) AddPoster(p);
        foreach (var r in All<GetPetRsp>("GetPetRsp")) foreach (var p in r.Pets) AddPet(p);
        foreach (var r in All<GetAllCharacterEquipRsp>("GetAllCharacterEquipRsp"))
            foreach (var d in r.Items)
                switch (d.MainItem?.ItemCase)
                {
                    case ItemInfo.ItemOneofCase.Weapon: if (s.Weapons.All(x => x.Instance != d.MainItem.Weapon.InstanceId)) AddWeapon(d.MainItem.Weapon); break;
                    case ItemInfo.ItemOneofCase.Armor: if (s.Armors.All(x => x.Instance != d.MainItem.Armor.InstanceId)) AddArmor(d.MainItem.Armor); break;
                    case ItemInfo.ItemOneofCase.Poster: if (s.Posters.All(x => x.Instance != d.MainItem.Poster.InstanceId)) AddPoster(d.MainItem.Poster); break;
                }
        s.NextInstanceId = Math.Max(s.NextInstanceId, maxInstance + 1);

        // ---------------- characters and team
        s.Characters.Clear();
        foreach (var c in md.Characters)
        {
            var of = c.OutfitPresets.FirstOrDefault(p => p.PresetIndex == c.InUseOutfitPresetIndex) ?? c.OutfitPresets.FirstOrDefault();
            var ap = c.CharacterAppearance ?? new CharacterAppearance();
            var cs = new CharSave
            {
                Id = c.CharacterId, Level = Math.Max(1, c.Level), MaxLevel = Math.Max(1, c.MaxLevel), Star = c.Star, Exp = c.Exp,
                Hat = of?.Hat ?? 0, Hair = of?.Hair ?? 0, Cloth = of?.Clothes ?? 0,
                Spells = c.CharacterSkillList.Select(x => x.SkillId).ToList(),
                SkillLevels = c.CharacterSkillList.Where(x => x.SkillLevel > 1).GroupBy(x => x.SkillId).ToDictionary(g => g.Key, g => g.First().SkillLevel),
                InUsePreset = c.InUseEquipmentPresetIndex, GatherWeapon = c.GatherWeapon,
                Appearance = new AppearanceSave
                {
                    Badge = ap.Badge, Umbrella = ap.UmbrellaId, InsectNet = ap.InsectNetInstanceId, LoggingAxe = ap.LoggingAxeInstanceId,
                    WaterBottle = ap.WaterBottleInstanceId, MiningHammer = ap.MiningHammerInstanceId, CollectionGloves = ap.CollectionGlovesInstanceId,
                    FishingRod = ap.FishingRodInstanceId, Vehicle = ap.VehicleInstanceId, Shovel = ap.ShovelInstanceId,
                },
                Raw = Account.ToB64(c),
            };
            foreach (var p in c.EquipmentPresets)
                cs.Presets.Add(new PresetSave
                {
                    Index = p.PresetIndex, Weapon = p.Weapon,
                    Armors = p.Armors.Where(a => a.ArmorId != 0).GroupBy(a => (int)a.EquipType).ToDictionary(g => g.Key, g => g.First().ArmorId),
                    Posters = p.Posters.Where(x => x.PosterId != 0).GroupBy(x => (int)x.PosterIndex).ToDictionary(g => g.Key, g => g.First().PosterId),
                });
            var eq = cs.Presets.FirstOrDefault(p => p.Index == cs.InUsePreset);
            cs.WeaponInstance = eq?.Weapon ?? 0;
            if (cs.WeaponInstance == 0) cs.WeaponInstance = s.Weapons.FirstOrDefault(w => w.Wearer == c.CharacterId && IsBattleWeapon(w.WeaponId))?.Instance ?? 0;
            cs.WeaponId = s.Weapons.FirstOrDefault(w => w.Instance == cs.WeaponInstance)?.WeaponId ?? 0;
            s.Characters.Add(cs);
            s.ObtainedIds.Add(c.CharacterId);
        }
        if (md.Team != null) s.Team = new[] { md.Team.Char1, md.Team.Char2, md.Team.Char3 };
        Equipment.SyncWearers(s);

        // ---------------- progress
        s.UnlockFunctions = md.UnlockFunctions.Distinct().ToList();
        s.Quests.Clear();
        foreach (var q in md.QuestDetail?.Quests ?? new Google.Protobuf.Collections.RepeatedField<Quest>())
            s.Quests.Add(new QuestSave
            {
                Id = q.QuestId, Status = (int)q.Status,
                Conds = q.Conditions.Select(c => new CondSave { Id = c.ConditionId, Progress = c.Progress, Status = (int)c.Status }).ToList(),
            });
        foreach (var ch in md.QuestDetail?.Chapters ?? new Google.Protobuf.Collections.RepeatedField<Chapter>())
            foreach (var id in ch.RewardedStoryIds) s.RewardedStories.Add(id);
        foreach (var r in All<GetLifeInfoRsp>("GetLifeInfoRsp")) Achievements.SeedLife(s, r);
        foreach (var r in All<ShopInfoRsp>("ShopInfoRsp")) Commerce.SeedShop(s, r);
        foreach (var r in All<GetAchieveOneGroupRsp>("GetAchieveOneGroupRsp")) Achievements.SeedGroup(s, r);
        if (Rsp<GetAchieveGroupListRsp>("GetAchieveGroupListRsp") is { } gl) foreach (var g in gl.RewardedGroupIdLst) s.RewardedAchieveGroups.Add(g);

        // ---------------- field state of the recorded scenes, warp points, 図鑑
        foreach (var n in Pushed<SceneDataNotice>("PlayerMainDataReq").Concat(Pushed<SceneDataNotice>("ChangeSceneChannelReq")))
        {
            var d = n.Data; if (d == null) continue;
            foreach (var a in d.Areas.Where(a => a.AreaState == AreaData.Types.AreaState.Unlock))
                s.Field.Areas[a.AreaId] = new AreaSave { SceneId = d.SceneId, State = 1, Level = Math.Max(1, a.Level), Rewarded = true };
            foreach (var c in d.Collections)
                foreach (var (id, r) in c.ItemMap) s.Field.Collected[id] = (int)r.Status;
            foreach (var r in d.Riddles) s.Field.Riddles[r.RiddleId] = new StageSave { State = (int)r.State, Win = r.IsWin, Rewarded = r.State == BattleState.Finish };
            foreach (var c in d.Challenges) s.Field.Challenges[c.ChallengeId] = new StageSave { State = (int)c.State, UseTime = c.UseTime, Star = c.Star, Rewarded = c.State == BattleState.Finish };
            foreach (var f in d.Flags) s.Field.Missions[f.BattleId] = new MissionSave { State = (int)f.State, Type = (int)f.Type, FinishTimes = f.FinishTimes };
            foreach (var e in d.EncounterData) s.Field.Encounters[e.BattleId] = (int)e.State;
            foreach (var v in d.RegionVoices) s.Field.Voices.Add(v);
            foreach (var g in d.GatherLimits)
            {
                var k = $"{d.SceneId}:{g.GatherType}";
                s.Field.GatherTotal[k] = Math.Max(s.Field.GatherTotal.GetValueOrDefault(k), g.GatherNum);
            }
        }
        var manual = Rsp<ManualListRsp>("ManualListRsp");
        if (manual != null) foreach (var f in manual.Flags) s.Field.Flags[f.FlagId] = (int)f.Status;
        var ids = Rsp<GetCollectItemIdsRsp>("GetCollectItemIdsRsp");
        if (ids != null) foreach (var i in ids.ItemIds) s.ObtainedIds.Add(i);

        // what came from the recording (to tell local changes apart at the next import)
        s.Baseline = new SeedBaseline
        {
            Items = new Dictionary<uint, long>(s.Items),
            Instances = s.Weapons.Select(w => "w:" + w.Instance).Concat(s.Armors.Select(a => "a:" + a.Instance))
                .Concat(s.Posters.Select(p => "p:" + p.Instance)).Concat(s.Pets.Select(p => "pet:" + p.Instance)).ToHashSet(),
        };
        s.CaptureSeeded = true;
        Log.Info($"記録アカウントをローカル状態に変換：Lv{s.Level}、キャラ {s.Characters.Count} 人、アイテム {s.Items.Count} 種、武器 {s.Weapons.Count}、モジュール {s.Armors.Count}、ポスター {s.Posters.Count}、"
            + $"衣装 {s.Outfits.Count}、クエスト {s.Quests.Count}、受取済みストーリー {s.RewardedStories.Count}、生活 {s.Life.Count} 種。以後の操作は save.json に保存されます");
    }

    static bool IsBattleWeapon(uint weaponId) =>
        !GameData.Weapons.TryGetValue((int)weaponId, out var w) || (w.NewWeaponSystemType >= 1 && w.NewWeaponSystemType <= 5);

    /// <summary>
    /// Re-import: <paramref name="fresh"/> was just built from the new recording; carry over what the old save
    /// gained locally. Items: official now + (old local − old baseline). Instances made locally are kept (renumbered
    /// if the new recording uses the number). Sets (stories, rewards, outfits, unlocks) are united; quests and field
    /// progress keep the furthest state; locally changed equipment / tools stay.
    /// </summary>
    public static void Merge(PlayerSave fresh, PlayerSave old)
    {
        var baseItems = old.Baseline?.Items;
        foreach (var id in fresh.Items.Keys.Union(old.Items.Keys).ToList())
        {
            long now = fresh.Items.GetValueOrDefault(id), mine = old.Items.GetValueOrDefault(id);
            long v = baseItems != null ? now + (mine - baseItems.GetValueOrDefault(id)) : Math.Max(now, mine);
            if (v > 0) fresh.Items[id] = v; else fresh.Items.Remove(id);
        }
        var baseInst = old.Baseline?.Instances ?? new HashSet<string>();
        var remap = new Dictionary<string, uint>();
        uint Renumber(string kind, uint inst, Func<uint, bool> taken)
        {
            if (!taken(inst)) return inst;
            var n = fresh.NextInstanceId++;
            remap[kind + ":" + inst] = n;
            return n;
        }
        // instances made locally (not in the old recording). A save made before 2.9 has no baseline: then only the
        // copies beyond what the recording has (per weapon / armour / poster / pet ID, newest first) count as local.
        List<T> Local<T>(List<T> olds, List<T> now, Func<T, uint> inst, Func<T, uint> kindId, string kind)
        {
            if (old.Baseline != null) return olds.Where(x => !baseInst.Contains(kind + ":" + inst(x))).ToList();
            var have = now.GroupBy(kindId).ToDictionary(g => g.Key, g => g.Count());
            return olds.GroupBy(kindId).SelectMany(g => g.OrderByDescending(inst).Take(Math.Max(0, g.Count() - have.GetValueOrDefault(g.Key)))).ToList();
        }
        foreach (var w in Local(old.Weapons, fresh.Weapons, x => x.Instance, x => x.WeaponId, "w"))
        { w.Instance = Renumber("w", w.Instance, i => fresh.Weapons.Any(x => x.Instance == i)); fresh.Weapons.Add(w); }
        foreach (var a in Local(old.Armors, fresh.Armors, x => x.Instance, x => x.ArmorId, "a"))
        { a.Instance = Renumber("a", a.Instance, i => fresh.Armors.Any(x => x.Instance == i)); fresh.Armors.Add(a); }
        foreach (var p in Local(old.Posters, fresh.Posters, x => x.Instance, x => x.PosterId, "p"))
        { p.Instance = Renumber("p", p.Instance, i => fresh.Posters.Any(x => x.Instance == i)); fresh.Posters.Add(p); }
        foreach (var p in Local(old.Pets, fresh.Pets, x => x.Instance, x => x.ItemId, "pet"))
        { p.Instance = Renumber("pet", p.Instance, i => fresh.Pets.Any(x => x.Instance == i)); fresh.Pets.Add(p); }
        // upgrades done locally on recorded instances
        foreach (var w in fresh.Weapons) if (old.Weapons.FirstOrDefault(x => x.Instance == w.Instance && x.WeaponId == w.WeaponId && x != w) is { } o) { w.StrengthLevel = Math.Max(w.StrengthLevel, o.StrengthLevel); w.Level = Math.Max(w.Level, o.Level); }
        foreach (var a in fresh.Armors) if (old.Armors.FirstOrDefault(x => x.Instance == a.Instance && x.ArmorId == a.ArmorId && x != a) is { } o) { a.StrengthLevel = Math.Max(a.StrengthLevel, o.StrengthLevel); a.Level = Math.Max(a.Level, o.Level); }
        foreach (var p in fresh.Posters) if (old.Posters.FirstOrDefault(x => x.Instance == p.Instance && x.PosterId == p.PosterId && x != p) is { } o) p.Star = Math.Max(p.Star, o.Star);
        foreach (var i in old.Inscriptions) if (fresh.Inscriptions.All(x => x.Id != i.Id)) fresh.Inscriptions.Add(i);
        uint Map(string kind, uint inst) => remap.GetValueOrDefault(kind + ":" + inst, inst);

        // characters: obtained locally, levels / stars / skills, equipment changed locally
        foreach (var oc in old.Characters)
        {
            var c = fresh.Characters.FirstOrDefault(x => x.Id == oc.Id);
            bool localOnly = c == null;
            if (c == null) fresh.Characters.Add(c = oc);
            else
            {
                if (oc.MaxLevel > c.MaxLevel || (oc.MaxLevel == c.MaxLevel && oc.Level > c.Level)) { c.Level = oc.Level; c.MaxLevel = oc.MaxLevel; c.Exp = oc.Exp; }
                c.Star = Math.Max(c.Star, oc.Star);
                foreach (var (k, v) in oc.SkillLevels) c.SkillLevels[k] = Math.Max(c.SkillLevels.GetValueOrDefault(k, 1u), v);
                if (oc.LocalEquip)
                {
                    c.LocalEquip = true; c.InUsePreset = oc.InUsePreset; c.GatherWeapon = oc.GatherWeapon;
                    c.Presets = oc.Presets; c.Appearance = oc.Appearance; c.WeaponInstance = oc.WeaponInstance;
                }
            }
            if (!oc.LocalEquip && !localOnly) continue;
            c.WeaponInstance = Map("w", c.WeaponInstance);
            foreach (var p in c.Presets)
            {
                p.Weapon = Map("w", p.Weapon);
                foreach (var k in p.Armors.Keys.ToList()) p.Armors[k] = Map("a", p.Armors[k]);
                foreach (var k in p.Posters.Keys.ToList()) p.Posters[k] = Map("p", p.Posters[k]);
            }
            var ap = c.Appearance;
            ap.InsectNet = Map("w", ap.InsectNet); ap.LoggingAxe = Map("w", ap.LoggingAxe); ap.WaterBottle = Map("w", ap.WaterBottle);
            ap.MiningHammer = Map("w", ap.MiningHammer); ap.CollectionGloves = Map("w", ap.CollectionGloves); ap.FishingRod = Map("w", ap.FishingRod); ap.Shovel = Map("w", ap.Shovel);
            // drop references to instances that no longer exist
            if (fresh.Weapons.All(w => w.Instance != c.WeaponInstance)) c.WeaponInstance = fresh.Weapons.FirstOrDefault(w => w.Wearer == c.Id)?.Instance ?? 0;
            foreach (var p in c.Presets)
            {
                if (p.Index == c.InUsePreset) p.Weapon = c.WeaponInstance;
                foreach (var k in p.Armors.Where(x => fresh.Armors.All(a => a.Instance != x.Value)).Select(x => x.Key).ToList()) p.Armors.Remove(k);
                foreach (var k in p.Posters.Where(x => fresh.Posters.All(a => a.Instance != x.Value)).Select(x => x.Key).ToList()) p.Posters.Remove(k);
            }
            c.WeaponId = fresh.Weapons.FirstOrDefault(w => w.Instance == c.WeaponInstance)?.WeaponId ?? c.WeaponId;
        }
        // an item can only be worn by one character: locally changed equipment wins over the recording
        var taken = new Dictionary<string, uint>();
        foreach (var c in fresh.Characters.OrderByDescending(c => c.LocalEquip))
        {
            var p = Account.Preset(c, c.InUsePreset);
            if (c.WeaponInstance != 0 && !taken.TryAdd("w:" + c.WeaponInstance, c.Id)) { c.WeaponInstance = 0; p.Weapon = 0; }
            foreach (var k in p.Armors.Where(x => !taken.TryAdd("a:" + x.Value, c.Id)).Select(x => x.Key).ToList()) p.Armors.Remove(k);
            foreach (var k in p.Posters.Where(x => !taken.TryAdd("p:" + x.Value, c.Id)).Select(x => x.Key).ToList()) p.Posters.Remove(k);
        }
        Equipment.SyncWearers(fresh);

        if (old.Level > fresh.Level || (old.Level == fresh.Level && old.Exp > fresh.Exp)) { fresh.Level = old.Level; fresh.Exp = old.Exp; }
        fresh.WorldLevel = Math.Max(fresh.WorldLevel, old.WorldLevel);
        // name / sign / icon / frame chosen locally win over the recording
        fresh.Name = old.Name ?? fresh.Name; fresh.Sign = old.Sign ?? fresh.Sign; fresh.Head = old.Head ?? fresh.Head; fresh.Birthday = old.Birthday ?? fresh.Birthday;
        if (old.AvatarFrame != 0) fresh.AvatarFrame = old.AvatarFrame;
        if (old.Pendant != 0) fresh.Pendant = old.Pendant;
        if (old.PhoneBackground != 0) fresh.PhoneBackground = old.PhoneBackground;
        if (old.PhoneCase != 0) fresh.PhoneCase = old.PhoneCase;
        foreach (var o in old.Outfits) if (!fresh.Outfits.Contains(o)) fresh.Outfits.Add(o);
        foreach (var u in old.UnlockFunctions) if (!fresh.UnlockFunctions.Contains(u)) fresh.UnlockFunctions.Add(u);
        foreach (var t in old.TutorialIds) if (!fresh.TutorialIds.Contains(t)) fresh.TutorialIds.Add(t);
        fresh.ObtainedIds.UnionWith(old.ObtainedIds);
        fresh.RewardedStories.UnionWith(old.RewardedStories);
        fresh.RewardedAchieves.UnionWith(old.RewardedAchieves);
        fresh.RewardedAchieveGroups.UnionWith(old.RewardedAchieveGroups);
        foreach (var (k, v) in old.AchieveCounts) fresh.AchieveCounts[k] = Math.Max(fresh.AchieveCounts.GetValueOrDefault(k), v);
        foreach (var (t, ol) in old.Life)
        {
            if (!fresh.Life.TryGetValue(t, out var fl)) { fresh.Life[t] = ol; continue; }
            if (ol.Level > fl.Level || (ol.Level == fl.Level && ol.Proficiency > fl.Proficiency)) { fl.Level = ol.Level; fl.Proficiency = ol.Proficiency; fl.TaskDone = ol.TaskDone; }
            foreach (var (k, v) in ol.Skills) if (!fl.Skills.TryGetValue(k, out var fv) || fv.Lv < v.Lv) fl.Skills[k] = v;
            fl.Rewarded.UnionWith(ol.Rewarded);
        }
        // quests: the furthest state (Finish 3 > Completed 2 > InProgress 1), local-only quests kept
        foreach (var oq in old.Quests)
        {
            var q = fresh.Quests.FirstOrDefault(x => x.Id == oq.Id);
            if (q == null) { fresh.Quests.Add(oq); continue; }
            if (oq.Status > q.Status) { q.Status = oq.Status; q.Conds = oq.Conds; }
            else if (oq.Status == q.Status)
                foreach (var oc in oq.Conds) if (q.Conds.FirstOrDefault(c => c.Id == oc.Id) is { } c && oc.Progress > c.Progress) { c.Progress = oc.Progress; c.Status = oc.Status; }
        }
        // field (one-time pickups must not come back)
        var f = fresh.Field; var of = old.Field;
        foreach (var (k, v) in of.Areas) f.Areas.TryAdd(k, v);
        foreach (var (k, v) in of.Collected) f.Collected[k] = Math.Max(f.Collected.GetValueOrDefault(k), v);
        foreach (var (k, v) in of.Boxes) f.Boxes.TryAdd(k, v);
        foreach (var (k, v) in of.Flags) f.Flags[k] = Math.Max(f.Flags.GetValueOrDefault(k), v);
        foreach (var (k, v) in of.Riddles) f.Riddles.TryAdd(k, v);
        foreach (var (k, v) in of.Challenges) f.Challenges.TryAdd(k, v);
        foreach (var (k, v) in of.Missions) f.Missions.TryAdd(k, v);
        foreach (var (k, v) in of.Encounters) f.Encounters.TryAdd(k, v);
        foreach (var (k, v) in of.Dungeons) f.Dungeons.TryAdd(k, v);
        f.Voices.UnionWith(of.Voices); f.Moons.UnionWith(of.Moons); f.EmotionMoons.UnionWith(of.EmotionMoons); f.RemovedFlags.UnionWith(of.RemovedFlags);
        foreach (var (k, v) in of.GatherDaily) f.GatherDaily.TryAdd(k, v);
        foreach (var (k, v) in of.GatherTotal) f.GatherTotal[k] = Math.Max(f.GatherTotal.GetValueOrDefault(k), v);
        f.NextDynamicIndex = Math.Max(f.NextDynamicIndex, of.NextDynamicIndex);
        // purely local state
        fresh.MyFurniture = old.MyFurniture; fresh.MyRoomDecor = old.MyRoomDecor; fresh.OpenChannelFurniture = old.OpenChannelFurniture;
        fresh.GachaTimes = old.GachaTimes; fresh.GachaPity = old.GachaPity; fresh.GachaRecords = old.GachaRecords;
        fresh.Passes = old.Passes;
        foreach (var (k, v) in old.ShopBuys)
            if (!fresh.ShopBuys.TryGetValue(k, out var f2) || f2.Period != v.Period || v.Times > f2.Times) fresh.ShopBuys[k] = v; fresh.Archive = old.Archive; fresh.SupplyBoxNext = old.SupplyBoxNext;
        fresh.ClockOffsetMs = old.ClockOffsetMs; fresh.CurrentPet = old.CurrentPet;
        fresh.NextInstanceId = Math.Max(fresh.NextInstanceId, old.NextInstanceId);
        Log.Info("新しい記録に、ローカルで増えた所持品・報酬・装備・クエスト進行・取得物を統合しました");
    }
}
