using System.Text.Json;
using System.Text.Json.Serialization;

namespace OverFieldOffline.Core;

public sealed class ReplayEntry
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("body")] public string Body { get; set; } = "";
}

/// <summary>Templates built from captures: per request the messages the real server answered.</summary>
public sealed class ReplayData
{
    [JsonPropertyName("sequences")] public Dictionary<string, List<ReplayEntry>> Sequences { get; set; } = new();
    [JsonPropertyName("rsp")] public Dictionary<string, string> Rsp { get; set; } = new();
    [JsonPropertyName("meta")] public Dictionary<string, JsonElement> Meta { get; set; } = new();
    /// <summary>
    /// Every answer of the requests a screen sends several times (life types, achievement groups, paged bag
    /// lists): rsp name -> bodies of the latest recording. Used to copy the captured account (CaptureSeed).
    /// </summary>
    [JsonPropertyName("all")] public Dictionary<string, List<string>> All { get; set; } = new();
}

public sealed class Vec3
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Z { get; set; }
    public uint Dp { get; set; }
}

public sealed class CharSave
{
    public uint Id { get; set; }
    public uint Level { get; set; } = 1;
    public uint MaxLevel { get; set; } = 20;
    /// <summary>Exp within the current level (CharacterLevelUpReq).</summary>
    public uint Exp { get; set; }
    /// <summary>Skill levels (absent = 1).</summary>
    public Dictionary<uint, uint> SkillLevels { get; set; } = new();
    public uint Star { get; set; }
    public uint WeaponId { get; set; }
    public uint WeaponInstance { get; set; }
    public uint Hat { get; set; }
    public uint Hair { get; set; }
    public uint Cloth { get; set; }
    public List<uint> Spells { get; set; } = new();
    /// <summary>Equipment presets 0-2 (weapon / armour / poster instance IDs); the in-use one mirrors WeaponInstance.</summary>
    public List<PresetSave> Presets { get; set; } = new();
    public uint InUsePreset { get; set; }
    /// <summary>Badge, umbrella and gathering tools (tool fields hold weapon instance IDs).</summary>
    public AppearanceSave Appearance { get; set; } = new();
    public uint GatherWeapon { get; set; }
    /// <summary>The captured pb.Character (base64): fields not modelled here (dyes, achievements) come from it.</summary>
    public string? Raw { get; set; }
    /// <summary>Equipment or tools changed locally (kept when a new recording is imported).</summary>
    public bool LocalEquip { get; set; }
}

public sealed class PresetSave
{
    public uint Index { get; set; }
    public uint Weapon { get; set; }
    /// <summary>pb.EEquipType (0 head, 1 chest, 2 hand, 3 shoes) -> armour instance.</summary>
    public Dictionary<int, uint> Armors { get; set; } = new();
    /// <summary>pb.PosterInfo.PosterIndex (0-2) -> poster instance.</summary>
    public Dictionary<int, uint> Posters { get; set; } = new();
}

public sealed class AppearanceSave
{
    public uint Badge { get; set; }
    public uint Umbrella { get; set; }
    public uint InsectNet { get; set; }
    public uint LoggingAxe { get; set; }
    public uint WaterBottle { get; set; }
    public uint MiningHammer { get; set; }
    public uint CollectionGloves { get; set; }
    public uint FishingRod { get; set; }
    public uint Vehicle { get; set; }
    public uint Shovel { get; set; }
}

public sealed class ArmorSave
{
    public uint Instance { get; set; }
    public uint ArmorId { get; set; }
    public uint Wearer { get; set; }
    public uint Level { get; set; } = 1;
    public uint StrengthLevel { get; set; }
    public bool Lock { get; set; }
    /// <summary>The captured pb.ArmorInstance (base64): random properties etc.</summary>
    public string? Raw { get; set; }
}

public sealed class InscriptionSave
{
    public uint Id { get; set; }
    public uint Level { get; set; } = 1;
    public uint Weapon { get; set; }
}

public sealed class PetSave
{
    public uint Instance { get; set; }
    public uint ItemId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>The captured / generated pb.PetInstance (base64).</summary>
    public string? Raw { get; set; }
}

/// <summary>The captured account's own state at the last import (to tell local changes apart on re-import).</summary>
public sealed class SeedBaseline
{
    public Dictionary<uint, long> Items { get; set; } = new();
    /// <summary>"w:26", "a:1", "p:15", "pet:3" for instances that came from the recording.</summary>
    public HashSet<string> Instances { get; set; } = new();
}

public sealed class WeaponSave
{
    public uint Instance { get; set; }
    public uint WeaponId { get; set; }
    public uint Wearer { get; set; }
    /// <summary>Weapon level (WeaponProperty group) and upgrade level (WeaponStrengthReq).</summary>
    public uint Level { get; set; } = 1;
    public uint StrengthLevel { get; set; }
    public bool Lock { get; set; }
    /// <summary>Inscription (刻印) inlaid (Inscription.ID).</summary>
    public uint Inscription { get; set; }
    /// <summary>The captured pb.WeaponInstance (base64): attack, random properties, durability.</summary>
    public string? Raw { get; set; }
}

public sealed class CondSave
{
    public uint Id { get; set; }
    public uint Progress { get; set; }
    public int Status { get; set; } = 1; // pb.QuestStatus
}

public sealed class QuestSave
{
    public uint Id { get; set; }
    public int Status { get; set; } = 1;
    public List<CondSave> Conds { get; set; } = new();
}

public sealed class FurnitureSave
{
    public long Id { get; set; }
    public uint ItemId { get; set; }
    public Vec3? Pos { get; set; }
    public Vec3? Rot { get; set; }
    public uint Layer { get; set; }
}

public sealed class DecorSave
{
    public uint DecorId { get; set; }
    public uint PosId { get; set; }
    public uint ItemId { get; set; }
}

public sealed class GachaRecSave
{
    public uint GachaId { get; set; }
    public uint ItemId { get; set; }
    public long Time { get; set; }
}

public sealed class AreaSave
{
    public uint SceneId { get; set; }
    public int State { get; set; } = 1; // pb.AreaData.AreaState (Unlock = 1)
    public uint Level { get; set; } = 1;
    public bool Rewarded { get; set; }
}

public sealed class ItemCount
{
    public uint Id { get; set; }
    public long Num { get; set; }
}

public sealed class BoxSave
{
    public uint BoxId { get; set; }
    public bool Opened { get; set; }
    /// <summary>Unix ms when a refreshing chest closes again (0 = never).</summary>
    public long NextRefreshMs { get; set; }
    /// <summary>Contents not picked up yet.</summary>
    public List<ItemCount> Rewards { get; set; } = new();
    /// <summary>Scene of a dynamic (present) box.</summary>
    public uint Scene { get; set; }
}

public sealed class ShopBuySave
{
    public uint Times { get; set; }
    /// <summary>Refresh period the count belongs to ("" = never resets).</summary>
    public string Period { get; set; } = "";
}

public sealed class StageSave
{
    public int State { get; set; }   // pb.BattleState
    public bool Win { get; set; }
    public uint UseTime { get; set; }
    public uint Star { get; set; }
    public bool Rewarded { get; set; }
}

public sealed class FieldSave
{
    /// <summary>Landmarks (エリア) by area ID.</summary>
    public Dictionary<uint, AreaSave> Areas { get; set; } = new();
    /// <summary>Collectibles by CollectionItem ID -> pb.RewardStatus (0 = not claimed, 1 = claimed).</summary>
    public Dictionary<uint, int> Collected { get; set; } = new();
    /// <summary>Static chests by "scene:index" (dungeon chests "d:scene:index").</summary>
    public Dictionary<string, BoxSave> Boxes { get; set; } = new();
    /// <summary>Warp points / map flags (Manual) by flag ID -> pb.RewardStatus.</summary>
    public Dictionary<uint, int> Flags { get; set; } = new();
    public Dictionary<uint, StageSave> Riddles { get; set; } = new();
    public Dictionary<uint, StageSave> Challenges { get; set; } = new();
    public HashSet<uint> Voices { get; set; } = new();
    /// <summary>Daily gather counts: "yyyyMMdd:gatherType" -> count.</summary>
    public Dictionary<string, uint> GatherDaily { get; set; } = new();
    /// <summary>Gathers ever made per scene: "scene:gatherType" -> count (GatherLimit.gatherNum, as the live server).</summary>
    public Dictionary<string, uint> GatherTotal { get; set; } = new();
    /// <summary>Last index given to a dynamic (present) box.</summary>
    public uint NextDynamicIndex { get; set; }
    /// <summary>Battle missions / scenic spots on map flags by battle ID (World.cs).</summary>
    public Dictionary<uint, MissionSave> Missions { get; set; } = new();
    /// <summary>Encounter battles by ID -> pb.BattleState.</summary>
    public Dictionary<uint, int> Encounters { get; set; } = new();
    public Dictionary<uint, DungeonSave> Dungeons { get; set; } = new();
    /// <summary>Wish moons collected (one-time).</summary>
    public HashSet<uint> Moons { get; set; } = new();
    public HashSet<uint> EmotionMoons { get; set; } = new();
    /// <summary>Map flags removed for good (finished battle missions, finished quests' battle entrances).</summary>
    public HashSet<uint> RemovedFlags { get; set; } = new();
}

/// <summary>Local save: overrides on top of captured data, or the whole state of a generated account.</summary>
public sealed class PlayerSave
{
    /// <summary>3: a recorded account seeded by 2.9 or later (bag, equipment, tools, stories, life, achievements).</summary>
    public int Version { get; set; } = CurrentVersion;
    public const int CurrentVersion = 3;
    /// <summary>UID (= PlayerId). 9 digits so that offline accounts of different people rarely collide.</summary>
    public uint UserId { get; set; } = NewUid();
    /// <summary>
    /// The number the game shows as "UID" (PlayerMainDataRsp.playerLabel; also the my-channel number and what other
    /// players search for). Official accounts have a label different from playerId; 0 = same as UserId (generated accounts).
    /// </summary>
    public uint PlayerLabel { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public uint Label => PlayerLabel != 0 ? PlayerLabel : UserId;
    public string? Name { get; set; }
    public string? Sign { get; set; }
    public uint? Head { get; set; }
    /// <summary>アイコン枠 (EBagItemTag_AvatarFrame) / アイコン飾り (Pendant) / スマホ壁紙 / スマホケース item IDs.</summary>
    public uint AvatarFrame { get; set; }
    public uint Pendant { get; set; }
    public uint PhoneBackground { get; set; }
    public uint PhoneCase { get; set; }
    public string? Birthday { get; set; }
    public uint Level { get; set; } = 1;
    public uint Exp { get; set; }
    public uint WorldLevel { get; set; } = 1;
    public uint SceneId { get; set; } = 100;
    public uint ChannelId { get; set; } = 1;
    public Vec3? Pos { get; set; }
    public Vec3? Rot { get; set; }
    public long CreateTime { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public bool TutorialDone { get; set; }
    public List<uint> TutorialIds { get; set; } = new();
    public List<uint> UnlockFunctions { get; set; } = new();
    public List<CharSave> Characters { get; set; } = new();
    public uint[] Team { get; set; } = Array.Empty<uint>();
    public Dictionary<uint, long> Items { get; set; } = new();
    public List<WeaponSave> Weapons { get; set; } = new();
    public List<uint> Outfits { get; set; } = new();
    /// <summary>Posters (映像) as instances, like the live server's PosterInstance.</summary>
    public List<PosterSave> Posters { get; set; } = new();
    /// <summary>Story rewards received (Story.ID).</summary>
    public HashSet<uint> RewardedStories { get; set; } = new();
    /// <summary>Life skills by pb.LifeType.</summary>
    public Dictionary<int, LifeSave> Life { get; set; } = new();
    /// <summary>Day (05:00 reset, yyyyMMdd) of the last energy top-up; empty = never (new save: first login fills it).</summary>
    public string EnergyDay { get; set; } = "";
    public string EnergyBuyDay { get; set; } = "";
    public uint EnergyBuyNum { get; set; }
    public List<ArmorSave> Armors { get; set; } = new();
    public List<InscriptionSave> Inscriptions { get; set; } = new();
    public List<PetSave> Pets { get; set; } = new();
    public uint CurrentPet { get; set; }
    /// <summary>Achievement progress (Achieve.ID -> count) for achievements, life achievements and life level tasks.</summary>
    public Dictionary<uint, long> AchieveCounts { get; set; } = new();
    public HashSet<uint> RewardedAchieves { get; set; } = new();
    public HashSet<uint> RewardedAchieveGroups { get; set; } = new();
    public SeedBaseline? Baseline { get; set; }
    public List<QuestSave> Quests { get; set; } = new();
    public List<FurnitureSave> MyFurniture { get; set; } = new();
    public List<DecorSave> MyRoomDecor { get; set; } = new();
    /// <summary>The single furniture a player may put in an open channel (channel -> furniture).</summary>
    public Dictionary<uint, FurnitureSave> OpenChannelFurniture { get; set; } = new();
    public Dictionary<uint, uint> GachaTimes { get; set; } = new();
    public Dictionary<uint, uint> GachaPity { get; set; } = new();
    public List<GachaRecSave> GachaRecords { get; set; } = new();
    /// <summary>Server clock offset (used to open past limited banners).</summary>
    public long ClockOffsetMs { get; set; }
    /// <summary>Clock offset forced by the current open channel's event stage (not saved).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long? ChannelClockOffsetMs { get; set; }
    /// <summary>通行証 per season (Activity.ID).</summary>
    public Dictionary<uint, PassSave> Passes { get; set; } = new();
    public uint NextInstanceId { get; set; } = 10000;
    /// <summary>One-time field progress: landmarks, collectibles, chests, warp points, puzzles (see Field.cs).</summary>
    public FieldSave Field { get; set; } = new();
    /// <summary>Key/value data the client keeps on the server (SetArchiveInfoReq / GetArchiveInfoReq).</summary>
    public Dictionary<string, string> Archive { get; set; } = new();
    /// <summary>Unix seconds when the next supply box can be taken.</summary>
    public long SupplyBoxNext { get; set; }
    /// <summary>Shop purchase counters: "shop:grid" -> times bought in the current refresh period.</summary>
    public Dictionary<string, ShopBuySave> ShopBuys { get; set; } = new();
    /// <summary>A captured account whose state was copied into this save (then handled like a generated account).</summary>
    public bool CaptureSeeded { get; set; }
    /// <summary>Dungeon the player is in (not saved).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public uint DungeonId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public List<uint> PendingFlagAdd { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public List<uint> PendingFlagRemove { get; set; } = new();
    /// <summary>Every item ID ever obtained (GetCollectItemIdsRsp, 図鑑).</summary>
    public HashSet<uint> ObtainedIds { get; set; } = new();
    /// <summary>Set when player level/exp changed; the dispatcher sends PlayerLevelExpNotice.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool LevelDirty { get; set; }
    /// <summary>Items granted as a side effect (quest rewards on completion); sent as PackNotice by the dispatcher.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<Pb.ItemDetail> PendingPack { get; set; } = new();
    /// <summary>Functions unlocked as a side effect (PlayerUnlock items); sent as PlayerUnlockFunctionNotice.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<uint> PendingUnlocks { get; set; } = new();
    /// <summary>Quests changed or added; sent as QuestNotice unless the handler already did.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<uint> PendingQuests { get; set; } = new();

    static uint NewUid() => (uint)Random.Shared.Next(100_000_000, 999_999_999);
}

public sealed class Store
{
    public static string ReplayPath => Path.Combine(AppConfig.DataDir, "replay.json");
    public static string SavePath => Path.Combine(AppConfig.DataDir, "save.json");
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true };
    readonly object _lock = new();

    public ReplayData Replay { get; private set; } = new();
    public PlayerSave Save { get; set; } = new();
    public bool HasCapture => Replay.Sequences.Count > 0;
    /// <summary>
    /// Only replaying a recording (state not copied yet). A captured account is copied into save.json when it is
    /// loaded (CaptureSeed), so this is normally false; the recording stays as fallback for unimplemented requests.
    /// </summary>
    public bool ReplayOnly => HasCapture && !Save.CaptureSeeded;

    public Store() => Reload();

    public void Reload()
    {
        Directory.CreateDirectory(AppConfig.DataDir);
        try { if (File.Exists(ReplayPath)) Replay = JsonSerializer.Deserialize<ReplayData>(File.ReadAllText(ReplayPath)) ?? new(); }
        catch (Exception e) { Log.Error($"replay.json 読込失敗: {e.Message}"); Replay = new(); }
        try { if (File.Exists(SavePath)) Save = JsonSerializer.Deserialize<PlayerSave>(File.ReadAllText(SavePath)) ?? new(); }
        catch (Exception e) { Log.Error($"save.json 読込失敗: {e.Message}"); Save = new(); }
        if (HasCapture && !Save.CaptureSeeded)
        {
            CaptureSeed.Apply(Save, Replay); // captured account -> local state (once)
            Persist();
        }
        else if (HasCapture && Save.Version < PlayerSave.CurrentVersion)
        {
            // seeded by an older version: received stories, armour, posters, tools, life and achievements were not
            // copied (stories could not be accepted, gathering tools were empty). Rebuild from the recording and keep
            // the local progress, as a re-import does.
            var backup = Path.Combine(AppConfig.DataDir, $"save_backup_v{Save.Version}_{DateTime.Now:yyyyMMdd_HHmmss}.json");
            try { if (File.Exists(SavePath)) File.Copy(SavePath, backup, true); } catch (Exception e) { Log.Warn($"save.json の退避に失敗: {e.Message}"); }
            Log.Warn($"古い版で取り込んだ記録アカウントを更新します（退避: {Path.GetFileName(backup)}）");
            var fresh = new PlayerSave();
            CaptureSeed.Apply(fresh, Replay);
            CaptureSeed.Merge(fresh, Save);
            fresh.UserId = Save.UserId;
            Save = fresh;
            Persist();
        }
        if (HasCapture && Save.PlayerLabel == 0 && CaptureSeed.RecordedLabel(Replay) is uint label && label != 0)
        {
            // recorded accounts imported before 0.3: the shown UID (playerLabel) was replaced by playerId
            if (Save.ChannelId == Save.UserId) Save.ChannelId = label; // the my-channel number follows the label
            Save.PlayerLabel = label;
            Log.Info($"記録アカウントの UID を公式の表示どおり {label} にしました（内部 ID {Save.UserId}）");
            Persist();
        }
        if (Save.Version < PlayerSave.CurrentVersion) { Save.Version = PlayerSave.CurrentVersion; Persist(); }
        if (!File.Exists(SavePath)) Persist(); // fix the generated UID immediately
    }

    public void Persist()
    {
        lock (_lock)
        {
            var tmp = SavePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Save, Opt));
            File.Move(tmp, SavePath, true);
        }
    }

    public List<OutMsg>? SequenceFor(string req)
    {
        if (!Replay.Sequences.TryGetValue(req, out var seq) || seq.Count == 0) return null;
        return seq.Select(e => new OutMsg(e.Name, Convert.FromBase64String(e.Body))).ToList();
    }

    public byte[]? RspBody(string rsp) => Replay.Rsp.TryGetValue(rsp, out var b) ? Convert.FromBase64String(b) : null;
}
