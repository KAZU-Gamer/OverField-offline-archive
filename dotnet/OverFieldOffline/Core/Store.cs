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
    /// <summary>
    /// Request body -> its direct answer, per request name (latest recording wins, distinct request bodies only).
    /// Lets answers that depend on the request (friend list type, character, archive key, gacha page) be copied.
    /// </summary>
    [JsonPropertyName("pairs")] public Dictionary<string, List<ReplayPair>> Pairs { get; set; } = new();
}

public sealed class ReplayPair
{
    [JsonPropertyName("req")] public string Req { get; set; } = "";
    [JsonPropertyName("rsp")] public string Rsp { get; set; } = "";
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
    /// <summary>Outfit presets changed locally: index -> pb.OutfitPreset (base64), and the one in use.</summary>
    public Dictionary<uint, string> OutfitPresets { get; set; } = new();
    public uint? InUseOutfit { get; set; }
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
    /// <summary>Durability changed by play (釣り竿); null = the one of Raw / Weapon.bytes.</summary>
    public uint? Durability { get; set; }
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
    /// <summary>アルバイト (DailyQuest): the reward multiplier given with the quest (Quest.bonusTimes, ×20 / ×10 / ×5); 0 = 1.</summary>
    public uint Bonus { get; set; }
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
    /// <summary>A rolled weapon / module (pb.WeaponInstance / ArmorInstance, base64) waiting in a chest or drop (DropRoll).</summary>
    public string? Raw { get; set; }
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
    /// <summary>Key of the field / dungeon chest opened last (Boxes key). A pickup naming another chest takes this one's contents.</summary>
    public string LastOpenedBox { get; set; } = "";
    /// <summary>Battle missions / scenic spots on map flags by battle ID (World.cs).</summary>
    public Dictionary<uint, MissionSave> Missions { get; set; } = new();
    /// <summary>Encounter battles by ID -> pb.BattleState.</summary>
    public Dictionary<uint, int> Encounters { get; set; } = new();
    public Dictionary<uint, DungeonSave> Dungeons { get; set; } = new();
    /// <summary>Wish moons collected today (World.DailyMoons clears them and the 祈願奇跡 at 05:00).</summary>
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
    /// <summary>フィールドLv 0..5 = Level.WorldLevel.Level (not its ID 1..6). ≤ 0.5.2.2 beta started at 1.</summary>
    public uint WorldLevel { get; set; }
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
    /// <summary>When an achievement of the achievement screen was reached (Achieve.ID -> Unix seconds on the game's clock).</summary>
    public Dictionary<uint, long> AchieveFinished { get; set; } = new();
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
    /// <summary>Banners whose full pick was used (GachaInfo.hasFullPick, from the recording).</summary>
    public HashSet<uint> GachaFullPick { get; set; } = new();
    /// <summary>Outfit banners: picked item and its chance in % (GachaInfo.optionalUpItem / optionalValue).</summary>
    public Dictionary<uint, uint> GachaOptionalItem { get; set; } = new();
    public Dictionary<uint, uint> GachaOptionalValue { get; set; } = new();
    /// <summary>Garden counters of the recording (GardenBaseInfo likesNum / accessNum).</summary>
    public long GardenLikes { get; set; }
    public long GardenAccess { get; set; }
    /// <summary>Recorded exploration per scene (SceneProcessListRsp); shown when higher than the local count.</summary>
    public Dictionary<uint, uint> SceneProcessRecorded { get; set; } = new();
    /// <summary>Recorded landmark mission counts (AreaAchieveListRsp, achieve ID -> count).</summary>
    public Dictionary<uint, ulong> AreaAchieveRecorded { get; set; } = new();
    /// <summary>Server clock offset (used to open past limited banners).</summary>
    public long ClockOffsetMs { get; set; }
    /// <summary>ガーデン・ロータ: game seconds added to the time of day, weather 0 = auto / 1 = sunny / 2 = rainy (GardenEnv).</summary>
    public long TodOffsetSec { get; set; }
    public int WeatherMode { get; set; }
    /// <summary>Clock offset forced by the current open channel's event stage (not saved).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long? ChannelClockOffsetMs { get; set; }
    /// <summary>通行証 per season (Activity.ID).</summary>
    public Dictionary<uint, PassSave> Passes { get; set; } = new();
    /// <summary>通行証 the client has open (Activity.ID): set at login from the clock and by the pass tool. Missions count
    /// only here; another clock change while running (ガチャ期間 …) does not move it. 0 = by the clock.</summary>
    public uint PassActive { get; set; }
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
    /// <summary>Last dungeon entered (DungeonRepeatEnterReq after leaving).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public uint LastDungeonId { get; set; }
    /// <summary>Abyss: half of a double-team stage (0/1) and the bonus type of the run.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int AbyssHalf { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public Pb.AbyssRankType AbyssBonus { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public int BossRushStage { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public uint[]? BossRushTeam { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public long BossRushStartMs { get; set; }
    /// <summary>Abyss records by season (Dungeons.cs).</summary>
    public Dictionary<uint, AbyssSeasonSave> Abyss { get; set; } = new();
    /// <summary>Boss rush records by season.</summary>
    public Dictionary<uint, BossRushSave> BossRush { get; set; } = new();
    /// <summary>Second password (SPOperateReq), null = off.</summary>
    public string? SpPassword { get; set; }
    /// <summary>Player abilities (PlayerAbilityListRsp): id -> level, seeded from the recording.</summary>
    public Dictionary<uint, uint> Abilities { get; set; } = new();
    /// <summary>State of the requests added in 2.19 (Extras.cs): events, mail, dispatch, crafting achievements, dyes ...</summary>
    public ExtraSave Ext { get; set; } = new();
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
    /// <summary>Other notices caused by a side effect (PlayerAbilityUnlockNotice ...); sent by the dispatcher.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<Google.Protobuf.IMessage> PendingNotices { get; set; } = new();
    /// <summary>Set while a field pickup is handled: materials / equipment go into the 探索バッグ (Laplace.PutTemp).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool TempPickup { get; set; }
    /// <summary>Quests changed or added; sent as QuestNotice unless the handler already did.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<uint> PendingQuests { get; set; } = new();
    /// <summary>Life skills: changed level tasks / life achievements (Achieve.ID) and life types with new proficiency (Achievements.LifeNotices).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<uint> PendingLifeTasks { get; set; } = new();
    /// <summary>The clock (PlayerTimeOffset) the times of running studies and buffs were last sent on.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long? SentClock { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<uint> PendingLifeAchieves { get; set; } = new();
    /// <summary>Counts of the achievement screen and the characters that changed, those just reached, and the フィールドLv conditions as last sent (Achievements.LifeNotices).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<uint> PendingAchieves { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<uint> PendingAchieveFinish { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public Dictionary<uint, ulong>? SentWorldAchieves { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<int> PendingLifeTypes { get; set; } = new();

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

    static bool _reimporting;
    static int ReplayFormat(ReplayData r) => r.Meta.TryGetValue("format", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt32() : 1;
    static string[] CaptureFiles() => Directory.Exists(AppConfig.CaptureDir)
        ? Directory.GetFiles(AppConfig.CaptureDir, "packets*.jsonl", SearchOption.AllDirectories) : Array.Empty<string>();

    public void Reload()
    {
        Directory.CreateDirectory(AppConfig.DataDir);
        try { if (File.Exists(ReplayPath)) Replay = JsonSerializer.Deserialize<ReplayData>(File.ReadAllText(ReplayPath)) ?? new(); }
        catch (Exception e) { Log.Error($"replay.json 読込失敗: {e.Message}"); Replay = new(); }
        if (HasCapture && !_reimporting && ReplayFormat(Replay) < Importer.Format && CaptureFiles().Length > 0)
        {
            // imported by an older version: pairs and every scene's data were not kept (explored scenes, archive
            // values, gacha counters). Import the kept captures again; the local progress is merged as on a re-import.
            _reimporting = true;
            try
            {
                Log.Warn("古い形式の記録データを、保存されている記録から取り込み直します");
                Importer.Import(Directory.GetDirectories(AppConfig.CaptureDir), AppConfig.Load().GatePort);
                Replay = JsonSerializer.Deserialize<ReplayData>(File.ReadAllText(ReplayPath)) ?? new();
            }
            catch (Exception e) { Log.Warn($"記録の取り込み直しに失敗: {e.Message}"); }
            finally { _reimporting = false; }
        }
        LoadSave();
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
            Save.PlayerLabel = label;
            Log.Info($"記録アカウントの UID を公式の表示どおり {label} にしました（内部 ID {Save.UserId}）");
            Persist();
        }
        if (Save.PlayerLabel != 0 && Save.PlayerLabel != Save.UserId && Save.ChannelId == Save.PlayerLabel)
        {
            // 0.3 builds of 2026-12-03 moved the my-channel to the label; the official channel id is the player id
            Save.ChannelId = Save.UserId;
            Persist();
        }
        if (Save.OpenChannelFurniture.Keys.Any(k => k is >= 1 and <= Garden.NoFurnitureBase))
        {
            // 2.25: open channel n is numbered 100000+n; furniture put there before keeps its channel
            Save.OpenChannelFurniture = Save.OpenChannelFurniture.ToDictionary(x => x.Key is >= 1 and <= Garden.NoFurnitureBase ? x.Key + Garden.NoFurnitureBase : x.Key, x => x.Value);
            Persist();
        }
        if (Save.Version < PlayerSave.CurrentVersion) { Save.Version = PlayerSave.CurrentVersion; Persist(); }
        if (!File.Exists(SavePath) && !SaveLocked) Persist(); // fix the generated UID immediately
    }

    /// <summary>save.json could not be read and no good copy was found: nothing is written over it.</summary>
    public bool SaveLocked { get; private set; }
    string PrevPath => SavePath + ".prev";

    /// <summary>
    /// A missing save.json starts a new account; a save.json that cannot be read does not. ≤ 0.5.2 replaced an unreadable
    /// (cut off, empty, locked) save with a new account and the next Persist wrote the Lv1 state over it (不具合 2026-12-14).
    /// Now the broken file is copied aside (save_broken_*.json), the last good copy (save.json.prev, kept at every good
    /// load) is used when it reads, and otherwise the save is locked: the server runs on a new account in memory but never
    /// writes save.json, so the original stays for repair.
    /// </summary>
    void LoadSave()
    {
        SaveLocked = false;
        if (!File.Exists(SavePath)) return;
        Exception? err = null;
        try
        {
            var text = File.ReadAllText(SavePath);
            Save = JsonSerializer.Deserialize<PlayerSave>(text) ?? throw new InvalidDataException("空のセーブ");
            try { File.WriteAllText(PrevPath, text); } catch (Exception e) { Log.Warn($"セーブの控えを書けません: {e.Message}"); }
            return;
        }
        catch (Exception e) { err = e; }
        Log.Error($"save.json を読み込めません: {err.Message}");
        var broken = Path.Combine(AppConfig.DataDir, $"save_broken_{DateTime.Now:yyyyMMdd_HHmmss}.json");
        try { File.Copy(SavePath, broken, true); Log.Warn($"読めないセーブを {Path.GetFileName(broken)} に退避しました"); }
        catch (Exception e) { Log.Warn($"読めないセーブの退避に失敗: {e.Message}"); }
        try
        {
            if (File.Exists(PrevPath) && JsonSerializer.Deserialize<PlayerSave>(File.ReadAllText(PrevPath)) is { } prev)
            {
                Save = prev;
                Log.Warn("直前に正常に読めたセーブ（save.json.prev）で続けます");
                return;
            }
        }
        catch (Exception e) { Log.Warn($"save.json.prev も読めません: {e.Message}"); }
        Save = new();
        SaveLocked = true;
        Log.Error("セーブを保護するため、このあいだの進行は保存しません。save.json を直すか退避してから起動し直してください");
    }

    /// <summary>Why save.json is not up to date (shown by the GUI), null = saved.</summary>
    public string? SaveProblem { get; private set; }
    /// <summary>A write failed (the first time) or works again. Raised on the thread that saves.</summary>
    public static event Action<Store>? SaveProblemChanged;
    /// <summary>The running server's store: failed writes are repeated in the background until they work.</summary>
    public bool AutoRetry { get; set; }
    const int RetryMs = 3000;

    /// <summary>
    /// Write save.json. Another process (GUI, anti-virus, sync software) may hold it for a moment, so it is tried a few
    /// times; when it still fails the game goes on and SaveProblem says so until a later write works. ≤ 0.5.2 only
    /// logged it: progress after the last good write was lost without a word when the tool was closed (不具合 2026-12-14).
    /// </summary>
    public bool Persist()
    {
        if (SaveLocked) return false;
        bool changed = false;
        lock (_lock)
        {
            var tmp = SavePath + ".tmp";
            int tries = SaveProblem == null ? 5 : 1; // known to fail: do not hold up every request
            for (int i = 1; ; i++)
            {
                try
                {
                    File.WriteAllText(tmp, JsonSerializer.Serialize(Save, Opt));
                    File.Move(tmp, SavePath, true);
                    if (SaveProblem != null) { SaveProblem = null; changed = true; Log.Info("セーブを書き込めるようになりました。ここまでの進行を保存しました"); }
                    break;
                }
                catch (Exception e)
                {
                    if (i < tries) { Thread.Sleep(50 * i); continue; }
                    if (SaveProblem == null)
                    {
                        changed = true;
                        SaveProblem = $"{DateTime.Now:HH:mm} からセーブを書き込めていません（{e.Message.Trim()}）";
                        Log.Error("セーブの書き込みに失敗: " + e.Message);
                    }
                    if (AutoRetry) _ = Task.Delay(RetryMs).ContinueWith(_ => Retry());
                    break;
                }
            }
        }
        if (changed) try { SaveProblemChanged?.Invoke(this); } catch { }
        return SaveProblem == null;
    }

    int _retrying;
    void Retry()
    {
        // one at a time: every failed request asks for a retry
        if (!AutoRetry || SaveProblem == null || Interlocked.Exchange(ref _retrying, 1) == 1) return;
        try { lock (Save) { if (AutoRetry && SaveProblem != null) Persist(); } }
        finally { Interlocked.Exchange(ref _retrying, 0); }
    }

    /// <summary>
    /// The server stops: no more retries (another slot may be switched to now). When the last progress could not be
    /// written, one more try, then a copy beside it (save_unsaved_*.json). Returns a message for the player, or null.
    /// </summary>
    public string? Close()
    {
        AutoRetry = false;
        if (SaveProblem == null) return null;
        lock (Save)
        {
            if (Persist()) return null;
            var name = $"save_unsaved_{DateTime.Now:yyyyMMdd_HHmmss}.json";
            try { File.WriteAllText(Path.Combine(AppConfig.DataDir, name), JsonSerializer.Serialize(Save, Opt)); }
            catch (Exception e)
            {
                Log.Error($"最後の進行を保存できません: {e.Message}");
                return $"最後の進行を保存できませんでした。{SaveProblem}";
            }
            Log.Error($"save.json に書き込めないため、最後の進行を {name} に保存しました");
            return $"save.json に書き込めないため、最後の進行を data フォルダの {name} に保存しました。\n続きから遊ぶには、save.json を別の場所に移してから、このファイルの名前を save.json に変えてください。";
        }
    }

    /// <summary>The save as it is now (before a request), for Rollback.</summary>
    public string Snapshot() => JsonSerializer.Serialize(Save);

    static readonly System.Reflection.PropertyInfo[] SavedProps = typeof(PlayerSave).GetProperties()
        .Where(p => p.CanRead && p.CanWrite && !p.IsDefined(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), false)).ToArray();

    /// <summary>Put a snapshot back into the same object (it is the lock of the save). Notices not sent yet go with it.</summary>
    public static void Rollback(PlayerSave s, string snapshot)
    {
        var old = JsonSerializer.Deserialize<PlayerSave>(snapshot)!;
        foreach (var p in SavedProps) p.SetValue(s, p.GetValue(old));
        s.PendingPack.Clear(); s.PendingUnlocks.Clear(); s.PendingNotices.Clear(); s.PendingQuests.Clear();
        s.PendingLifeTasks.Clear(); s.PendingLifeAchieves.Clear(); s.PendingLifeTypes.Clear();
        s.PendingAchieves.Clear(); s.PendingAchieveFinish.Clear();
        s.PendingFlagAdd.Clear(); s.PendingFlagRemove.Clear();
        s.LevelDirty = false; s.TempPickup = false;
    }

    public List<OutMsg>? SequenceFor(string req)
    {
        if (!Replay.Sequences.TryGetValue(req, out var seq) || seq.Count == 0) return null;
        return seq.Select(e => new OutMsg(e.Name, Convert.FromBase64String(e.Body))).ToList();
    }

    /// <summary>The recorded answer to exactly this request body (and what the server pushed with it), or null.</summary>
    public List<OutMsg>? PairFor(string req, byte[] body)
    {
        if (!Replay.Pairs.TryGetValue(req, out var l)) return null;
        var b64 = Convert.ToBase64String(body);
        var hit = l.LastOrDefault(p => p.Req == b64);
        if (hit == null) return null;
        var rspName = req[..^3] + "Rsp";
        var o = new List<OutMsg> { new(rspName, Convert.FromBase64String(hit.Rsp)) };
        if (Replay.Sequences.TryGetValue(req, out var seq)) o.AddRange(seq.Where(e => e.Name != rspName).Select(e => new OutMsg(e.Name, Convert.FromBase64String(e.Body))));
        return o;
    }

    /// <summary>All recorded (request, answer) pairs of a request name.</summary>
    public IEnumerable<(TReq Req, TRsp Rsp)> Pairs<TReq, TRsp>(string req)
        where TReq : class, Google.Protobuf.IMessage<TReq>, new() where TRsp : class, Google.Protobuf.IMessage<TRsp>, new()
        => CaptureSeed.PairsOf<TReq, TRsp>(Replay, req);

    public byte[]? RspBody(string rsp) => Replay.Rsp.TryGetValue(rsp, out var b) ? Convert.FromBase64String(b) : null;
}
