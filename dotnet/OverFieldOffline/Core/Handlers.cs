using Google.Protobuf;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// Request handlers. Two account sources:
///   * captured account (data/replay.json present): login data is replayed from the capture
///   * generated account (no capture): full local state in save.json (new player = live-game flow)
/// Returning null falls back to capture replay / generic OK.
/// </summary>
public static class Handlers
{
    public delegate List<OutMsg>? Handler(GateSession s, Packet p, IMessage req);

    public static readonly Dictionary<string, Handler> Map = new()
    {
        ["VerifyLoginTokenReq"] = VerifyLogin,
        ["PlayerLoginReq"] = PlayerLogin,
        ["PlayerMainDataReq"] = MainData,
        ["PlayerPingReq"] = Ping,
        ["PlayerOfflineReq"] = (s, p, r) => Out(new PlayerOfflineRsp { Status = StatusCode.Ok }),
        ["ChangeNickNameReq"] = ChangeName,
        ["ChangeSignReq"] = ChangeSign,
        ["ChangeHeadReq"] = Gen((s, p, r) => Out(Profile.ChangeHead(s.Save, (ChangeHeadReq)r))),
        ["UnlockHeadListReq"] = Gen((s, p, r) => Out(Profile.UnlockHeadList(s.Save))),
        ["UpdatePlayerAppearanceReq"] = Gen((s, p, r) => Out(Profile.UpdatePlayerAppearance(s.Save, (UpdatePlayerAppearanceReq)r))),
        ["ChangePhoneBackgroundReq"] = Gen((s, p, r) => Out(Profile.ChangePhoneBackground(s.Save, (ChangePhoneBackgroundReq)r))),
        ["ChangePhoneCaseReq"] = Gen((s, p, r) => Out(Profile.ChangePhoneCase(s.Save, (ChangePhoneCaseReq)r))),
        ["ChangeSceneChannelReq"] = ChangeScene,
        ["PlayerSceneRecordReq"] = SceneRecord,
        ["GenericSceneBReq"] = GenericSceneB,
        ["UpdateTeamReq"] = Gen(UpdateTeam),
        ["TutorialReq"] = Gen(Tutorial),
        ["NpcTalkReq"] = Gen(NpcTalk),
        ["AcceptQuestReq"] = Gen(AcceptQuest),
        ["ClaimQuestRewardReq"] = Gen(ClaimQuest),
        // スタンプ（絵文字）と動作（写真 1041 など）: 通行証のミッション「スタンプを送信する」「写真を撮る」
        ["PopEmojiReq"] = Gen((s, p, r) => { Account.Progress(s.Save, EAchieveCondition.Emotion, ((PopEmojiReq)r).EmojiId); return Out(new PopEmojiRsp { Status = StatusCode.Ok }); }),
        // チャットのスタンプ (ChatSystem.SendEmtion -> SendChatMsgReq.expression): アルバイト「スタンプ使用」など
        // (Achieve condition Emotion). Before the fix it answered with the generic OK only and counted nothing (不具合 2026-12-11).
        ["SendChatMsgReq"] = Gen((s, p, r) =>
        {
            var q = (SendChatMsgReq)r;
            if (q.Expression != 0) Account.Progress(s.Save, EAchieveCondition.Emotion, q.Expression);
            return Out(new SendChatMsgRsp { Status = StatusCode.Ok, Text = q.Text });
        }),
        ["SendActionReq"] = Gen((s, p, r) => { var id = ((SendActionReq)r).ActionId; s.Companions?.OnUserAction(id); return SendAction(s.Save, id); }),
        // 2 人の動作: the player joins the companion (Companion.cs)
        ["MultipleActionAcceptReq"] = Gen((s, p, r) => Out(new MultipleActionAcceptRsp { Status = s.Companions?.OnAccept((MultipleActionAcceptReq)r) == true ? StatusCode.Ok : StatusCode.Fail })),
        ["OtherPlayerInfoReq"] = Gen((s, p, r) => s.Companions?.Info((OtherPlayerInfoReq)r) is { } info ? Out(info) : null),
        ["GachaListReq"] = Gen((s, p, r) => Out(Commerce.GachaList(s.Save))),
        ["GachaReq"] = Gen((s, p, r) => Out(Commerce.Gacha(s.Save, (GachaReq)r))),
        // answers that depend on the request: the recorded answer to the same list type / character, else empty
        ["FriendReq"] = FriendList,
        ["GetCharacterAchievementListReq"] = CharacterAchievementList,
        ["OptionalUpPoolItemReq"] = Gen((s, p, r) => Commerce.OptionalUpPoolItem(s.Save, (OptionalUpPoolItemReq)r).Select(OutMsg.Of).ToList()),
        ["GachaFullPickReq"] = Gen((s, p, r) => Out(Activities.GachaFullPick(s.Save, (GachaFullPickReq)r))),
        // 2.31 (Activities.cs): スタミナ、マンスリーパス、パック、ガチャマシン、プレイヤーレベル報酬、染色枠の解放
        ["PlayerVitalityReq"] = Gen((s, p, r) => Out(Activities.VitalityInfo(s.Save))),
        ["PlayerVitalityBuyReq"] = Gen((s, p, r) => Out(Activities.VitalityBuy(s.Save))),
        ["MonthCardRewardReq"] = Gen((s, p, r) => Out(Activities.MonthCardReward(s.Save))),
        ["ActivityGiftRewardReq"] = Gen((s, p, r) => Out(Activities.GiftReward(s.Save, (ActivityGiftRewardReq)r))),
        ["ActivityTurntableDrawReq"] = Gen((s, p, r) => Out(Activities.TurnDraw(s.Save, (ActivityTurntableDrawReq)r))),
        ["ActivityTurntableRecordReq"] = Gen((s, p, r) => Out(Activities.TurnRecord(s.Save, (ActivityTurntableRecordReq)r))),
        ["PlayerLevelRewardReq"] = Gen((s, p, r) => Out(Activities.LevelReward(s.Save, (PlayerLevelRewardReq)r))),
        ["OutfitDyeUnlockIndexReq"] = Gen((s, p, r) => Out(Extras.DyeUnlockIndex(s.Save, (OutfitDyeUnlockIndexReq)r))),
        ["GachaRecordReq"] = Gen((s, p, r) => Out(Commerce.GachaRecord(s.Save, (GachaRecordReq)r))),
        ["ShopInfoReq"] = Gen((s, p, r) => Out(Commerce.ShopInfo(s.Save, ((ShopInfoReq)r).ShopId))),
        ["ShopBuyReq"] = Gen((s, p, r) => Out(Commerce.ShopBuy(s.Save, (ShopBuyReq)r))),
        ["CreatePayOrderReq"] = Gen((s, p, r) =>
        {
            var o = Commerce.CreatePayOrder(s.Save, (CreatePayOrderReq)r);
            var ok = o.OfType<CreatePayOrderRsp>().FirstOrDefault()?.Status == StatusCode.Ok;
            if (!ok) return Out(o);
            var shop = ((CreatePayOrderReq)r).ShopId;
            var extra = new List<IMessage>();
            // マンスリーパス (item 118) bought: activated at once, 30 days a card (UIStaticText「マンスリーパス」についての説明)
            var cards = s.Save.Items.GetValueOrDefault(Activities.MoonCardItem);
            if (cards > 0 && Activities.UseMoonCard(s.Save, Activities.MoonCardDays * cards) == StatusCode.Ok)
            {
                var used = new List<ItemDetail>();
                Account.Consume(s.Save, Activities.MoonCardItem, cards, used);
                var pn = new PackNotice { Status = StatusCode.Ok }; pn.Items.AddRange(used); extra.Add(pn);
                extra.AddRange(Activities.LoginNotices(s.Save));
            }
            extra.AddRange(Activities.OnPurchased(s.Save, shop));
            return Out(o.Concat(BattlePass.OnPurchased(s.Cfg, s.Save, shop)).Concat(extra));
        }),
        ["GetActivityBattlePassLevelRewardReq"] = Gen((s, p, r) => Out(BattlePass.LevelReward(s.Cfg, s.Save, (GetActivityBattlePassLevelRewardReq)r))),
        ["ActivityBattlePassBuyExpReq"] = Gen((s, p, r) => Out(BattlePass.BuyExp(s.Cfg, s.Save, (ActivityBattlePassBuyExpReq)r))),
        ["GetActivityBattlePassQuestRewardReq"] = Gen((s, p, r) => Out(BattlePass.QuestReward(s.Cfg, s.Save, (GetActivityBattlePassQuestRewardReq)r))),
        ["GetGardenInfoReq"] = Gen((s, p, r) => Out(new GetGardenInfoRsp { Status = StatusCode.Ok, GardenInfo = Garden.BaseInfo(s.Cfg, s.Save) })),
        ["HandingFurnitureReq"] = Gen((s, p, r) => Out(Garden.Handing(s.Save, (HandingFurnitureReq)r))),
        ["PlaceFurnitureReq"] = Gen((s, p, r) => { var o = Garden.Place(s.Cfg, s.Save, (PlaceFurnitureReq)r); if (o.FirstOrDefault() is PlaceFurnitureRsp { Status: StatusCode.Ok }) Account.Progress(s.Save, EAchieveCondition.PlacingFurniture0, 0); return Out(o); }),
        ["TakeOutFurnitureReq"] = Gen((s, p, r) => Out(Garden.TakeOut(s.Save, (TakeOutFurnitureReq)r))),
        ["TakeOutHandingFurnitureReq"] = Gen((s, p, r) => Out(new TakeOutHandingFurnitureRsp { Status = StatusCode.Ok, FurnitureId = ((TakeOutHandingFurnitureReq)r).FurnitureId })),
        ["GardenFurnitureRemoveAllReq"] = Gen((s, p, r) => Out(Garden.RemoveAll(s.Save))),
        ["SetRoomDecorReq"] = Gen((s, p, r) => Out(Garden.SetRoomDecor(s.Cfg, s.Save, (SetRoomDecorReq)r))),
        // field acquisition (one-time state, Field.cs)
        ["AreaUnlockReq"] = Gen((s, p, r) => Out(Field.AreaUnlock(s.Save, (AreaUnlockReq)r))),
        ["AreaCloseReq"] = Gen((s, p, r) => Out(Field.AreaClose(s.Save, (AreaCloseReq)r))),
        ["AreaLevelUpReq"] = Gen((s, p, r) => Out(Field.AreaLevelUp(s.Save, (AreaLevelUpReq)r))),
        ["AreaAchieveListReq"] = Gen((s, p, r) => Out(Field.AreaAchieveList(s.Save, (AreaAchieveListReq)r))),
        ["CollectingReq"] = Gen((s, p, r) => Out(Field.Collecting(s.Save, (CollectingReq)r))),
        ["CollectionRewardReq"] = Gen((s, p, r) => Out(Field.CollectionReward(s.Save, (CollectionRewardReq)r))),
        ["GetCollectItemIdsReq"] = Gen((s, p, r) => Out(Field.CollectItemIds(s.Save))),
        ["CollectVoiceRegionReq"] = Gen((s, p, r) => Out(Field.CollectVoice(s.Save, (CollectVoiceRegionReq)r))),
        ["TreasureBoxOpenReq"] = Gen((s, p, r) =>
        {
            var q = (TreasureBoxOpenReq)r;
            var o = Field.TreasureBoxOpen(s.Save, q);
            if (q.LocType == TreasureBoxLocType.Dungeon && o[0] is TreasureBoxOpenRsp { Status: StatusCode.Ok }) o.AddRange(Dungeons.OnBox(s.Save, q.TreasureBoxIndex));
            return Out(o);
        }),
        ["TreasureBoxPickupReq"] = Gen((s, p, r) => Out(Pickup(s.Save, () => Field.TreasureBoxPickup(s.Save, (TreasureBoxPickupReq)r)))),
        ["ManualListReq"] = Gen((s, p, r) => Out(Field.ManualList(s.Save))),
        ["ManualFlagUnlockReq"] = Gen((s, p, r) => Out(Field.ManualFlagUnlock(s.Save, (ManualFlagUnlockReq)r))),
        ["ManualFlagRewardReq"] = Gen((s, p, r) => Out(Field.ManualFlagReward(s.Save, (ManualFlagRewardReq)r))),
        ["GatherReq"] = Gen((s, p, r) => Out(Pickup(s.Save, () => Field.Gather(s.Save, (GatherReq)r)))),
        ["MonsterDeadReq"] = Gen((s, p, r) => Out(Field.MonsterDead(s.Save, (MonsterDeadReq)r).Concat(Dungeons.OnKill(s.Save, (MonsterDeadReq)r)))),
        ["PickupReq"] = Gen((s, p, r) => Out(Pickup(s.Save, () => Field.Pickup(s.Save, (PickupReq)r)))),
        ["RiddleStateUpdateReq"] = Gen((s, p, r) => Out(Field.RiddleState(s.Save, (RiddleStateUpdateReq)r))),
        ["ChallengeStateUpdateReq"] = Gen((s, p, r) => Out(Field.ChallengeState(s.Save, (ChallengeStateUpdateReq)r))),
        ["GamePlayRewardReq"] = Gen((s, p, r) => Out(Field.GamePlayReward(s.Save, (GamePlayRewardReq)r))),
        // story-side field content (World.cs)
        ["FlagBattleStateUpdateReq"] = Gen((s, p, r) => Out(World.FlagBattle(s.Save, (FlagBattleStateUpdateReq)r))),
        ["BattleEncounterInfoReq"] = Gen((s, p, r) => Out(World.EncounterInfo(s.Save, (BattleEncounterInfoReq)r))),
        ["BattleEncounterStateUpdateReq"] = Gen((s, p, r) => Out(World.EncounterState(s.Save, (BattleEncounterStateUpdateReq)r))),
        ["DungeonEnterReq"] = Gen((s, p, r) => Out(World.DungeonEnter(s.Save, (DungeonEnterReq)r))),
        ["DungeonOperateReq"] = Gen((s, p, r) => Out(World.DungeonOperate(s.Save, (DungeonOperateReq)r))),
        ["DungeonFinishReq"] = Gen((s, p, r) => Out(World.DungeonFinish(s.Save))),
        ["DungeonExitReq"] = Gen(DungeonExit),
        // dungeon views, tasks, coins, sweep; abyss; boss rush (Dungeons.cs)
        ["DungeonViewReq"] = Gen((s, p, r) => Out(Dungeons.View(s.Save, (DungeonViewReq)r))),
        ["CollectCoinReq"] = Gen((s, p, r) => Out(Dungeons.CollectCoin(s.Save, (CollectCoinReq)r))),
        ["DungeonTaskFinishRewardReq"] = Gen((s, p, r) => Out(Dungeons.TaskFinishReward(s.Save, (DungeonTaskFinishRewardReq)r))),
        ["DungeonStarRewardReq"] = Gen((s, p, r) => Out(Dungeons.StarReward(s.Save, (DungeonStarRewardReq)r))),
        ["DungeonSweepReq"] = Gen((s, p, r) => Out(Dungeons.Sweep(s.Save, (DungeonSweepReq)r))),
        ["DungeonRepeatEnterReq"] = Gen((s, p, r) => Out(Dungeons.RepeatEnter(s.Save, (DungeonRepeatEnterReq)r))),
        ["AbyssInfoReq"] = Gen((s, p, r) => Out(Dungeons.AbyssInfo(s.Save))),
        ["AbyssTeamUpdateReq"] = Gen((s, p, r) => Out(Dungeons.TeamUpdate(s.Save, (AbyssTeamUpdateReq)r))),
        ["AbyssTeamSwitchReq"] = Gen((s, p, r) => Out(Dungeons.TeamSwitch(s.Save, (AbyssTeamSwitchReq)r))),
        ["AbyssQuestRewardReq"] = Gen((s, p, r) => Out(Dungeons.AbyssQuestReward(s.Save, (AbyssQuestRewardReq)r))),
        ["AbyssAllServerRankReq"] = Gen((s, p, r) => Out(Dungeons.AllServerRank(s.Save, (AbyssAllServerRankReq)r))),
        ["AbyssFriendRankReq"] = Gen((s, p, r) => Out(Dungeons.FriendRank(s.Save, (AbyssFriendRankReq)r))),
        ["BossRushInfoReq"] = Gen((s, p, r) => Out(Dungeons.BossRushInfo(s.Save, (BossRushInfoReq)r))),
        ["BossRushStartChallengeReq"] = Gen((s, p, r) => Out(Dungeons.BossRushStartChallenge(s.Save, (BossRushStartChallengeReq)r))),
        ["BossRushEnterStageReq"] = Gen((s, p, r) => Out(Dungeons.BossRushEnterStage(s.Save, (BossRushEnterStageReq)r))),
        ["BossRushStartBattleReq"] = Gen((s, p, r) => Out(Dungeons.BossRushStartBattle(s.Save, (BossRushStartBattleReq)r))),
        ["BossRushLeaveStageReq"] = Gen((s, p, r) => Out(Dungeons.BossRushLeaveStage(s.Save, (BossRushLeaveStageReq)r))),
        ["BossRushTerminateChallengeReq"] = Gen((s, p, r) => Out(Dungeons.BossRushTerminate(s.Save, (BossRushTerminateChallengeReq)r))),
        ["BossRushFriendRankReq"] = Gen((s, p, r) => Out(Dungeons.BossRushFriendRank(s.Save, (BossRushFriendRankReq)r))),
        ["BossRushFriendDetailReq"] = Gen((s, p, r) => Out(Dungeons.BossRushFriendDetail(s.Save, (BossRushFriendDetailReq)r))),
        ["BossRushQuestRewardReq"] = Gen((s, p, r) => Out(Dungeons.BossRushQuestReward(s.Save, (BossRushQuestRewardReq)r))),
        ["ChallengeFriendRankReq"] = Gen((s, p, r) => Out(Dungeons.ChallengeFriendRank(s.Save))),
        // the live server echoes the seat (recorded SceneSitChairRsp of other players)
        ["SceneSitChairReq"] = Gen((s, p, r) => { var q = (SceneSitChairReq)r; s.Companions?.OnUserSit(q); return Out(new SceneSitChairRsp { Status = StatusCode.Ok, PlayerId = (uint)s.Save.UserId, ChairId = q.ChairId, SeatId = q.SeatId, IsSit = q.IsSit }); }),
        // the same for a seat of a vehicle: VehicleEntity.UpdateSceneSitVehicleRspCallback seats the player from the answer
        ["SceneSitVehicleReq"] = Gen((s, p, r) => { var q = (SceneSitVehicleReq)r; s.Companions?.OnUserRide(q); return Out(new SceneSitVehicleRsp { Status = StatusCode.Ok, PlayerId = (uint)s.Save.UserId, ChairId = q.ChairId, SeatId = q.SeatId, IsSit = q.IsSit }); }),
        // 楽譜の演奏: MusicalInstrumentSystem.OnPlayMusicNoteRsp starts the score of the answer at start_time (note 0 = stop). The
        // client compares it with TimeTool.GetSystemMillTimeStamp: the PC's clock in ms, without the period offset.
        ["PlayMusicNoteReq"] = Gen((s, p, r) => { var q = (PlayMusicNoteReq)r; return Out(new PlayMusicNoteRsp { Status = StatusCode.Ok, PlayerId = s.Save.UserId, MusicNoteId = q.MusicNoteId, StartTime = q.MusicNoteId == 0 ? 0 : Commerce.RealNowMs }); }),
        // ハイタッチなどの 2 人の動作: waits for a partner (ClapResultNotice), the companion when there is one
        ["ClapReq"] = Gen((s, p, r) => { var q = (ClapReq)r; s.Companions?.OnClap(q); return Out(new ClapRsp { Status = StatusCode.Ok, MovementId = q.MovementId, IsCancel = q.IsCancel }); }),
        ["SwitchGardenStatusReq"] = Gen((s, p, r) => Out(Garden.SwitchStatus(s.Save, (SwitchGardenStatusReq)r))),
        ["OutfitHideSwitchReq"] = Gen((s, p, r) => Out(Account.OutfitHide(s.Save, NameOf(s, null), (OutfitHideSwitchReq)r))),
        ["PlayerAbilityListReq"] = Gen((s, p, r) =>
        {
            var rsp = new PlayerAbilityListRsp { Status = StatusCode.Ok };
            foreach (var (id, lv) in s.Save.Abilities.OrderBy(x => x.Key)) rsp.AbilityList.Add(new PlayerAbility { AbilityId = id, Level = lv });
            return Out(rsp);
        }),
        ["SPOperateReq"] = Gen((s, p, r) => Out(Dungeons.SpOperate(s.Save, (SPOperateReq)r))),
        ["CharacterDeadReq"] = Gen((s, p, r) => Out(new CharacterDeadRsp { Status = StatusCode.Ok })),
        ["CharacterReviveReq"] = Gen((s, p, r) => Out(new CharacterReviveRsp { Status = StatusCode.Ok })),
        ["CollapseFailReq"] = Gen((s, p, r) => Out(new CollapseFailRsp { Status = StatusCode.Ok })),
        ["OutfitPresetUpdateReq"] = Gen((s, p, r) => Out(Wearing(s.Save, Account.OutfitUpdate(s.Save, NameOf(s, null), (OutfitPresetUpdateReq)r)))),
        ["OutfitPresetSwitchReq"] = Gen((s, p, r) => Out(Wearing(s.Save, Account.OutfitSwitch(s.Save, NameOf(s, null), (OutfitPresetSwitchReq)r)))),
        // energy and fishing (Life.cs)
        ["PlayerEnergyInfoReq"] = Gen((s, p, r) => Out(Life.EnergyInfo(s.Save))),
        ["PlayerEnergyBuyReq"] = Gen((s, p, r) => Out(Life.EnergyBuy(s.Save))),
        ["FishingReq"] = Gen((s, p, r) => Out(Life.Fishing(s, s.Save, (FishingReq)r,
            async l => { foreach (var m in l) await s.SendAsync(m, 0); }, () => s.Store.Persist()))),
        ["CookingFoodReq"] = Gen((s, p, r) => Out(World.Cooking(s.Save, (CookingFoodReq)r))),
        ["SceneProcessListReq"] = Gen((s, p, r) => Out(World.SceneProcessList(s.Save))),
        ["GenericGameBReq"] = Gen((s, p, r) => r is GenericGameBReq { GenericMsgId: World.MiracleFieldsMsgId } q ? Out(World.MiracleFields(s.Save, q)) : null),
        ["CollectMoonReq"] = Gen((s, p, r) => Out(World.CollectMoon(s.Save, (CollectMoonReq)r))),
        ["GetCollectMoonInfoReq"] = Gen((s, p, r) => Out(World.CollectMoonInfo(s.Save, (GetCollectMoonInfoReq)r))),
        ["EmotionMoonInteractReq"] = Gen((s, p, r) => Out(World.EmotionMoon(s.Save, (EmotionMoonInteractReq)r))),
        ["SetArchiveInfoReq"] = Gen((s, p, r) => Out(World.SetArchive(s.Save, (SetArchiveInfoReq)r))),
        ["GetArchiveInfoReq"] = Gen((s, p, r) => Out(World.GetArchive(s.Save, (GetArchiveInfoReq)r))),
        ["SupplyBoxInfoReq"] = Gen((s, p, r) => Out(World.SupplyBoxInfo(s.Save))),
        ["SupplyBoxRewardReq"] = Gen((s, p, r) => Out(World.SupplyBoxReward(s.Save))),
        // growth, story rewards, list screens (Growth.cs)
        ["CharacterLevelUpReq"] = Gen((s, p, r) => Out(Growth.LevelUp(s.Save, (CharacterLevelUpReq)r))),
        ["CharacterLevelBreakReq"] = Gen((s, p, r) => Out(Growth.LevelBreak(s.Save, (CharacterLevelBreakReq)r))),
        ["CharacterStarUpReq"] = Gen((s, p, r) => Out(Growth.StarUp(s.Save, (CharacterStarUpReq)r))),
        ["CharacterSkillLevelUpReq"] = Gen((s, p, r) => Out(Growth.SkillUp(s.Save, (CharacterSkillLevelUpReq)r))),
        ["WeaponStrengthReq"] = Gen((s, p, r) => Out(Growth.WeaponStrength(s.Save, (WeaponStrengthReq)r))),
        ["PosterIllustrationListReq"] = Gen((s, p, r) => Out(Extras.PosterIllustrations(s.Save))),
        // equipment, bag lists, tools, armour / poster / inscription / pet (Equipment.cs)
        ["CharacterEquipUpdateReq"] = Gen((s, p, r) => Out(Equipment.EquipUpdate(s.Save, (CharacterEquipUpdateReq)r))),
        ["CharacterEquipPresetSwitchReq"] = Gen((s, p, r) => Out(Equipment.PresetSwitch(s.Save, (CharacterEquipPresetSwitchReq)r))),
        ["UpdateCharacterAppearanceReq"] = Gen((s, p, r) => Out(Equipment.UpdateAppearance(s.Save, (UpdateCharacterAppearanceReq)r))),
        ["CharacterGatherWeaponUpdateReq"] = Gen((s, p, r) => { var q = (CharacterGatherWeaponUpdateReq)r; s.Companions?.OnUserTool(q); return Out(Equipment.GatherWeaponUpdate(s.Save, q)); }),
        ["LockEquipReq"] = Gen((s, p, r) => Out(Equipment.Lock(s.Save, (LockEquipReq)r))),
        ["GetWeaponReq"] = Gen((s, p, r) => Out(Equipment.GetWeapons(s.Save, (GetWeaponReq)r))),
        ["GetArmorReq"] = Gen((s, p, r) => Out(Equipment.GetArmors(s.Save, (GetArmorReq)r))),
        ["GetPosterReq"] = Gen((s, p, r) => Out(Equipment.GetPosters(s.Save, (GetPosterReq)r))),
        ["GetPetReq"] = Gen((s, p, r) => Out(Equipment.GetPets(s.Save, (GetPetReq)r))),
        ["GetAllCharacterEquipReq"] = Gen((s, p, r) => Out(Equipment.AllCharacterEquip(s.Save))),
        ["ArmorStrengthReq"] = Gen((s, p, r) => Out(Equipment.ArmorStrength(s.Save, (ArmorStrengthReq)r))),
        ["PosterStarUpReq"] = Gen((s, p, r) => Out(Equipment.PosterStarUp(s.Save, (PosterStarUpReq)r))),
        ["WeaponInscriptionInlaidReq"] = Gen((s, p, r) => Out(Equipment.InscriptionInlaid(s.Save, (WeaponInscriptionInlaidReq)r))),
        ["WeaponInscriptionRemoveReq"] = Gen((s, p, r) => Out(Equipment.InscriptionRemove(s.Save, (WeaponInscriptionRemoveReq)r))),
        ["PetCaptureReq"] = Gen((s, p, r) => Out(Equipment.PetCapture(s.Save, (PetCaptureReq)r))),
        ["ChangePetReq"] = Gen((s, p, r) => Out(Equipment.ChangePet(s.Save, (ChangePetReq)r))),
        ["PetRenameReq"] = Gen((s, p, r) => Out(Equipment.PetRename(s.Save, (PetRenameReq)r))),
        ["PetDecomposeReq"] = Gen((s, p, r) => Out(Equipment.PetDecompose(s.Save, (PetDecomposeReq)r))),
        ["ChangeMusicalItemReq"] = Gen((s, p, r) => Out(Equipment.ChangeMusicalItem(s.Save, (ChangeMusicalItemReq)r))),
        ["SceneInterActionPlayStatusReq"] = Gen((s, p, r) => Out(Equipment.SceneInterActionPlayStatus(s.Save, (SceneInterActionPlayStatusReq)r))),
        // life skills and achievements (Achievements.cs)
        ["GetLifeInfoReq"] = Gen((s, p, r) => Out(Achievements.LifeInfo(s.Save, (GetLifeInfoReq)r))),
        ["GetLifeSkillReq"] = Gen((s, p, r) => Out(Achievements.GetLifeSkill(s.Save, (GetLifeSkillReq)r))),
        ["GetLifeAchieveReq"] = Gen((s, p, r) => Out(Achievements.GetLifeAchieve(s.Save, (GetLifeAchieveReq)r))),
        ["LifeLeveUpReq"] = Gen((s, p, r) => Out(Achievements.LifeLevelUp(s.Save, (LifeLeveUpReq)r))),
        ["LifeSkillLevelUpReq"] = Gen((s, p, r) => Out(Achievements.LifeSkillLevelUp(s.Save, (LifeSkillLevelUpReq)r))),
        ["GetLifeAchievementRewardReq"] = Gen((s, p, r) => Out(Achievements.LifeAchieveReward(s.Save, (GetLifeAchievementRewardReq)r))),
        ["GetOneTypeLifePictorialBookCountReq"] = Gen((s, p, r) => Out(Achievements.PictorialBookCount(s.Save, (GetOneTypeLifePictorialBookCountReq)r))),
        ["GetAchieveGroupListReq"] = Gen((s, p, r) => Out(Achievements.GroupList(s.Save))),
        ["GetAchieveOneGroupReq"] = Gen((s, p, r) => Out(Achievements.OneGroup(s.Save, (GetAchieveOneGroupReq)r))),
        ["GetOneAchieveAwardReq"] = Gen((s, p, r) => Out(Achievements.OneAward(s.Save, (GetOneAchieveAwardReq)r))),
        ["GetAchieveGroupAwardReq"] = Gen((s, p, r) => Out(Achievements.GroupAward(s.Save, (GetAchieveGroupAwardReq)r))),
        // 2.19 (Extras.cs): crafting, disassembly, item use, character achievements, 図鑑, world level
        ["MakePropReq"] = Gen((s, p, r) => Out(Extras.MakeProp(s.Save, (MakePropReq)r))),
        ["HandicraftReq"] = Gen((s, p, r) => Out(Extras.Handicraft(s.Save, (HandicraftReq)r))),
        ["SewingReq"] = Gen((s, p, r) => Out(Extras.Sewing(s.Save, (SewingReq)r))),
        ["EquipDisassembleReq"] = Gen((s, p, r) => Out(Extras.Disassemble(s.Save, (EquipDisassembleReq)r))),
        ["ItemUseReq"] = Gen((s, p, r) => Out(Extras.ItemUse(s.Save, (ItemUseReq)r))),
        ["DoLikesReq"] = Gen((s, p, r) => Out(Garden.DoLikes(s.Save))),
        ["GetCharacterAchievementBadgeAwardReq"] = Gen((s, p, r) => Out(Extras.CharBadgeAward(s.Save, (GetCharacterAchievementBadgeAwardReq)r))),
        ["GetCharacterAchievementAwardReq"] = Gen((s, p, r) => Out(Extras.CharAward(s.Save, (GetCharacterAchievementAwardReq)r))),
        ["GetCharacterAchievementUnlockPaymentReq"] = Gen((s, p, r) => Out(Extras.CharPaymentUnlock(s.Save, (GetCharacterAchievementUnlockPaymentReq)r))),
        ["PosterIllustrationRewardReq"] = Gen((s, p, r) => Out(Extras.PosterReward(s.Save, (PosterIllustrationRewardReq)r))),
        ["WorldLevelAchieveListReq"] = Gen((s, p, r) => Out(Extras.WorldLevelList(s.Save))),
        ["UnlockWorldLevelReq"] = Gen((s, p, r) => Out(Extras.UnlockWorldLevel(s.Save, (UnlockWorldLevelReq)r))),
        ["ChangeWorldLevelReq"] = Gen((s, p, r) => Out(Extras.ChangeWorldLevel(s.Save, (ChangeWorldLevelReq)r))),
        // events, daily exchange, dispatch
        ["ActivitySignInReq"] = Gen((s, p, r) => Out(Extras.SignIn(s.Store, (ActivitySignInReq)r))),
        ["ActivityRegularRewardReq"] = Gen((s, p, r) => Out(Extras.RegularReward(s.Store, (ActivityRegularRewardReq)r))),
        ["ActivityQuestRewardReq"] = Gen((s, p, r) => Out(Extras.QuestReward(s.Store, (ActivityQuestRewardReq)r))),
        ["DailyTaskExchangeReq"] = Gen((s, p, r) => Out(Extras.DailyExchange(s.Save, (DailyTaskExchangeReq)r))),
        ["ExploreInitReq"] = Gen((s, p, r) => Out(Extras.ExploreInit(s.Store))),
        ["ExploreReq"] = Gen((s, p, r) => Out(Extras.ExploreStart(s.Store, (ExploreReq)r))),
        ["ExploreCancelReq"] = Gen((s, p, r) => Out(Extras.ExploreCancel(s.Store, (ExploreCancelReq)r))),
        ["ExploreQuickFinishReq"] = Gen((s, p, r) => Out(Extras.ExploreQuick(s.Store, (ExploreQuickFinishReq)r))),
        ["ItemSweepReq"] = Gen((s, p, r) => Out(ItemSweep.Sweep(s.Save, (ItemSweepReq)r))),
        ["SelfIntervalInitReq"] = Gen((s, p, r) => Out(Intervals.Init(s.Save, NameOf(s, null)))),
        ["IntervalStartReq"] = Gen((s, p, r) => Out(Intervals.Start(s.Save))),
        ["IntervalQuickReq"] = Gen((s, p, r) => Out(Intervals.Quick(s.Save))),
        ["IntervalRewardReq"] = Gen((s, p, r) => Out(Intervals.Reward(s.Save, (IntervalRewardReq)r))),
        ["ExploreRewardReq"] = Gen((s, p, r) => Out(Extras.ExploreReward(s.Store, ((ExploreRewardReq)r).ExploreId, false))),
        ["ExploreCollectRewardReq"] = Gen((s, p, r) => Out(Extras.ExploreReward(s.Store, ((ExploreCollectRewardReq)r).ExploreId, true))),
        // mail, garden layouts / placed characters / camp fires, dyeing
        ["GetMailsReq"] = Gen((s, p, r) => Out(Extras.GetMails(s.Store))),
        ["OperateMailsReq"] = Gen((s, p, r) => Out(Extras.OperateMails(s.Store, (OperateMailsReq)r))),
        ["GardenFurnitureSchemeReq"] = Gen((s, p, r) => Out(Extras.SchemeList(s.Store))),
        ["GardenFurnitureSaveReq"] = Gen((s, p, r) => Out(Extras.SchemeSaveCurrent(s.Store, (GardenFurnitureSaveReq)r))),
        ["GardenSchemeFurnitureListReq"] = Gen((s, p, r) => Out(Extras.SchemeFurniture(s.Store, (GardenSchemeFurnitureListReq)r))),
        ["GardenFurnitureApplySchemeReq"] = Gen((s, p, r) => Out(Extras.SchemeApply(s.Store, (GardenFurnitureApplySchemeReq)r))),
        ["GardenFurnitureSchemeSetNameReq"] = Gen((s, p, r) => Out(Extras.SchemeName(s.Store, (GardenFurnitureSchemeSetNameReq)r))),
        ["GardenPlaceCharacterReq"] = Gen((s, p, r) => Out(Extras.PlaceCharacter(s.Store, (GardenPlaceCharacterReq)r))),
        ["PlaceCampFireReq"] = Gen((s, p, r) => Out(Extras.PlaceCampFire(s.Save, (PlaceCampFireReq)r))),
        ["RemoveCampFireReq"] = Gen((s, p, r) => Out(Extras.RemoveCampFire(s.Save, (RemoveCampFireReq)r))),
        ["OutfitColorantSelectReq"] = Gen((s, p, r) => Out(Extras.ColorantSelect(s.Save, (OutfitColorantSelectReq)r))),
        ["OutfitDyeReq"] = Gen((s, p, r) => Out(Extras.Dye(s.Save, (OutfitDyeReq)r))),
        // GenericGameAReq 7 [outfit id]: ランダム染色剤のリセット (UIFashionSystem.OnRefresh); the client then sends
        // OutfitColorantSelectReq again and draws the new swatches. 5 [outfit id]: カラープランの購入
        // (OnColoringPlanButton). 2 [dungeon, ×N]: 訓練項目の倍率 (UIMissionCardSystem.OnSelectDungeon). Other ids: the generic answer.
        ["GenericGameAReq"] = Gen((s, p, r) => r switch
        {
            GenericGameAReq { GenericMsgId: Extras.DyeRefreshMsgId } q => Out(Extras.DyeRefresh(s.Save, q)),
            GenericGameAReq { GenericMsgId: Extras.DyeUnlockFreeMsgId } q => Out(Extras.DyeUnlockFree(s.Save, q)),
            GenericGameAReq { GenericMsgId: Dungeons.MultiplierMsgId } q => Out(Dungeons.SetMultiplier(s.Save, q)),
            _ => null,
        }),
        ["OutFitDyeSaveReq"] = Gen((s, p, r) => Out(Extras.DyeSave(s.Save, (OutFitDyeSaveReq)r, NameOf(s, null)))),
        // ラプラスツリー, abilities, 探索バッグ (Laplace.cs)
        ["BlessTreeReq"] = Gen((s, p, r) => Out(Bless.Info(s.Save, (BlessTreeReq)r))),
        ["BlessTreeUnlockReq"] = Gen((s, p, r) => Out(Bless.Unlock(s.Save, (BlessTreeUnlockReq)r))),
        ["AbilityBadgeListReq"] = Gen((s, p, r) => Out(Laplace.List(s.Save, (AbilityBadgeListReq)r))),
        ["AbilityBadgePageBoxActiveReq"] = Gen((s, p, r) => Out(Laplace.BoxActive(s.Save, (AbilityBadgePageBoxActiveReq)r))),
        ["AbilityBadgePageRewardReq"] = Gen((s, p, r) => Out(Laplace.PageReward(s.Save, (AbilityBadgePageRewardReq)r))),
        ["AbilityBadgeAchieveRewardReq"] = Gen((s, p, r) => Out(Laplace.AchieveReward(s.Save, (AbilityBadgeAchieveRewardReq)r))),
        ["PlayerAbilityLevelUpReq"] = Gen((s, p, r) => Out(Laplace.AbilityLevelUp(s.Save, (PlayerAbilityLevelUpReq)r))),
        ["TempPackItemDropReq"] = Gen((s, p, r) => Out(Laplace.TempDrop(s.Save, (TempPackItemDropReq)r))),
        ["TempPackSortReq"] = Gen((s, p, r) => Out(Laplace.TempSort(s.Save))),
        ["TempPackItemStoreReq"] = Gen((s, p, r) => Out(Laplace.TempStore(s.Save))),
    };

    /// <summary>Only for generated accounts; captured accounts keep replay behaviour.</summary>
    static Handler Gen(Handler h) => (s, p, r) =>
    {
        if (s.Store.ReplayOnly) return null;
        lock (s.Save) // delayed pushes (fishing results) and the GUI change the save from other threads
        {
            Extras.Ensure(s.Store); // the recorded starting state of the 2.19 features, once
            // スタミナ: 1 per 600 s also while playing (2.31 regenerated only at log-in and on the stamina screen,
            // 不具合 2026-12-09). Sent before the response, which may itself change item 10 afterwards.
            var regen = new List<ItemDetail>();
            if (s.InGame) Activities.RegenVitality(s.Save, regen);
            var o = h(s, p, r);
            if (o != null && regen.Count > 0) { var n = new PackNotice { Status = StatusCode.Ok }; n.Items.AddRange(regen); o.Insert(0, OutMsg.Of(n)); }
            if (o != null) Flush(s.Save, o);
            s.Store.Persist();
            return o;
        }
    };

    /// <summary>Field pickups (chests, drops, gathering): materials / equipment go into the 探索バッグ.</summary>
    static List<IMessage> Pickup(PlayerSave s, Func<List<IMessage>> f)
    {
        s.TempPickup = true;
        try { return f(); }
        finally { s.TempPickup = false; }
    }

    /// <summary>In-game time of day (game seconds 0 … 86400, ×48; GardenEnv).</summary>
    public static uint TodTime => GardenEnv.Tod(null);

    /// <summary>The running server's settings (time zone of the pass notices).</summary>
    public static AppConfig? Config;

    /// <summary>Side-effect notices (quest rewards, unlocks, level, quest changes) after a handler.</summary>
    public static void Flush(PlayerSave sv, List<OutMsg> o)
    {
        if (sv.PendingPack.Count > 0)
        {
            var pack = new PackNotice { Status = StatusCode.Ok };
            pack.Items.AddRange(sv.PendingPack);
            o.Add(OutMsg.Of(pack));
            sv.PendingPack.Clear();
        }
        if (sv.PendingUnlocks.Count > 0)
        {
            var un = new PlayerUnlockFunctionNotice { Status = StatusCode.Ok };
            un.UnlockFunctions.AddRange(sv.PendingUnlocks);
            o.Add(OutMsg.Of(un));
            sv.PendingUnlocks.Clear();
        }
        if (sv.PendingNotices.Count > 0)
        {
            // 祈りの欠片 (MoonQuestGamePlayRewardNotice) goes first, before the response and the PackNotice that adds the
            // shards, as the live server sends it (recording 2026-12-03: notice, CookingFoodRsp, PackNotice). The client
            // plays the gain from the count it still has; after the PackNotice there was nothing to show (不具合 2026-12-17).
            int first = 0;
            foreach (var n in sv.PendingNotices.OfType<MoonQuestGamePlayRewardNotice>()) o.Insert(first++, OutMsg.Of(n));
            foreach (var n in sv.PendingNotices.Where(n => n is not MoonQuestGamePlayRewardNotice)) o.Add(OutMsg.Of(n));
            sv.PendingNotices.Clear();
        }
        if (sv.LevelDirty)
        {
            sv.LevelDirty = false;
            o.Add(OutMsg.Of(new PlayerLevelExpNotice { Status = StatusCode.Ok, Level = sv.Level, Exp = sv.Exp }));
        }
        if (sv.PendingFlagAdd.Count > 0)
        {
            var n = new FlagUnlockAddNotice { Status = StatusCode.Ok };
            n.FlagIds.AddRange(sv.PendingFlagAdd);
            o.Add(OutMsg.Of(n));
            sv.PendingFlagAdd.Clear();
        }
        if (sv.PendingFlagRemove.Count > 0)
        {
            var n = new FlagUnLockRemoveNotice { Status = StatusCode.Ok };
            n.FlagIds.AddRange(sv.PendingFlagRemove);
            o.Add(OutMsg.Of(n));
            sv.PendingFlagRemove.Clear();
        }
        World.SyncExploration(sv);
        // level, star, items owned: not while only positions come in
        if (o.Any(m => m.Name is not (nameof(PlayerSceneRecordRsp) or nameof(PlayerPingRsp) or nameof(PlayerSceneSyncDataNotice)))) Achievements.Refresh(sv);
        var (lifeFirst, lifeLast) = Achievements.LifeNotices(sv); // 生活スキル: 熟練度・図鑑の達成・レベルのミッションの回数
        o.InsertRange(0, lifeFirst.Select(OutMsg.Of));
        o.AddRange(lifeLast.Select(OutMsg.Of));
        if (Extras.CampFireChanges(sv) is { } fire) o.Add(OutMsg.Of(fire)); // 燃え尽きた焚き火
        if (Laplace.Changes(sv) is { } badge) o.Add(OutMsg.Of(badge));
        foreach (var m in WishQuests.Changes(sv)) o.Add(OutMsg.Of(m)); // 祈願クエスト: 05:00 を越えたら新しい 4 つ・祈願石への変換
        if (PartTime.Changes(sv) is { } jobs) o.Add(OutMsg.Of(jobs)); // アルバイト: 受け取ったら次の 1 つ、05:00 を越えたら・解放されたら新しい 5 つ
        if (Config != null) foreach (var m in BattlePass.Changes(Config, sv)) o.Add(OutMsg.Of(m)); // 通行証のミッション
        if (sv.PendingQuests.Count > 0)
        {
            // quests the handler already reported (with their final state) are not sent twice
            var sent = new HashSet<uint>();
            foreach (var m in o.Where(m => m.Name == nameof(QuestNotice)))
                foreach (var q in Pb.QuestNotice.Parser.ParseFrom(m.Body).Quests) sent.Add(q.QuestId);
            var rest = sv.Quests.Where(q => sv.PendingQuests.Contains(q.Id) && !sent.Contains(q.Id)).ToList();
            if (rest.Count > 0) o.Add(QuestNotice(rest));
            sv.PendingQuests.Clear();
        }
        // 公式（記録 2026-12-03）: every QuestNotice carries the アルバイト bonuses left (dailyQuestDayBonusInfo, 2/5/9 → 1/5/9
        // after a ×20 claim); the client shows 今週の残り from them
        for (int i = 0; i < o.Count; i++)
        {
            if (o[i].Name != nameof(QuestNotice)) continue;
            var qn = Pb.QuestNotice.Parser.ParseFrom(o[i].Body);
            if (qn.DailyQuestDayBonusInfo != null) continue;
            qn.DailyQuestDayBonusInfo = PartTime.BonusLeft(sv);
            qn.RandomQuestBonusInfo ??= new RandomQuestBonus();
            o[i] = OutMsg.Of(qn);
        }
    }

    /// <summary>
    /// インタラクティブアイテム: the expressions that use up an item (Expression.ExpressionGroupInfo NeedItemID ×1), by action ID.
    /// ダイス 1004, 紙飛行機 1070, 回転花火 1190, 手持ち花火 1191, 噴出花火 1192, 線香花火 1210, 孔明灯 1170. The 焚き火 ones
    /// (1050..1052) are left out: the campfire has its own requests (Extras, campfire).
    /// </summary>
    static readonly Dictionary<uint, uint> InteractiveActions = new()
    {
        [1004] = 2020, [1070] = 2070, [1190] = 2072, [1191] = 2074, [1192] = 2073, [1210] = 2071, [1170] = 2080,
    };

    /// <summary>SendActionReq: an action / expression (写真 1041 = 通行証のミッション; インタラクティブアイテムは 1 つ使う).</summary>
    static List<OutMsg> SendAction(PlayerSave s, uint actionId)
    {
        Account.Progress(s, EAchieveCondition.Action01, actionId);
        if (InteractiveActions.TryGetValue(actionId, out var item))
        {
            Account.Consume(s, item, 1, s.PendingPack); // PackNotice by Flush
            Account.Progress(s, EAchieveCondition.UseInteractiveItemNum, item); // 祈願クエスト 522007
            Log.Info($"インタラクティブアイテム {GameData.ItemName((int)item)} を使用");
        }
        return Out(new SendActionRsp { Status = StatusCode.Ok });
    }

    /// <summary>コスチュームを装着する (WearingFashing0, 祈願クエスト 522006): an outfit change that went through.</summary>
    static List<IMessage> Wearing(PlayerSave s, List<IMessage> o)
    {
        if (o.FirstOrDefault() is OutfitPresetUpdateRsp { Status: StatusCode.Ok } or OutfitPresetSwitchRsp { Status: StatusCode.Ok })
            Account.Progress(s, EAchieveCondition.WearingFashing0, 0);
        return o;
    }

    static List<OutMsg> Out(params IMessage[] m) => m.Select(OutMsg.Of).ToList();
    static List<OutMsg> Out(IEnumerable<IMessage> m) => m.Select(OutMsg.Of).ToList();

    static T FromReplay<T>(GateSession s) where T : IMessage<T>, new()
    {
        var m = Protocol.ParseOr<T>(s.Store.RspBody(typeof(T).Name));
        Protocol.SetOk(m);
        return m;
    }

    static IEnumerable<OutMsg> Followups(GateSession s, string req, string rsp)
        => (s.Store.SequenceFor(req) ?? new()).Where(e => e.Name != rsp);

    /// <summary>
    /// Display name. The client stops after PlayerLoginRsp when the name is empty (verified on the real client),
    /// so a new account uses the configured initial name (GUI「プレイヤー名（新規時）」) until it is changed in game.
    /// </summary>
    static string NameOf(GateSession s, string? captured)
    {
        if (!string.IsNullOrEmpty(s.Store.Save.Name)) return s.Store.Save.Name!;
        if (!string.IsNullOrEmpty(captured)) return captured!;
        return string.IsNullOrWhiteSpace(s.Cfg.PlayerName) ? "旅人" : s.Cfg.PlayerName;
    }

    // ------------------------------------------------------------ recorded per-request answers
    /// <summary>Friend / block / application lists by type (recording 2026-12-03: FRIEND 136, BLACK 6, APPLY 1-6).</summary>
    static List<OutMsg>? FriendList(GateSession s, Packet p, IMessage r)
    {
        var req = (FriendReq)r;
        var hit = s.Store.Pairs<FriendReq, FriendRsp>("FriendReq").LastOrDefault(x => x.Req.Type == req.Type).Rsp;
        return Out(hit ?? new FriendRsp { Status = StatusCode.Ok });
    }

    /// <summary>The character's own achievement list; a character not opened while recording gets an empty one.</summary>
    static List<OutMsg>? CharacterAchievementList(GateSession s, Packet p, IMessage r)
    {
        var req = (GetCharacterAchievementListReq)r;
        var hit = s.Store.Pairs<GetCharacterAchievementListReq, GetCharacterAchievementListRsp>("GetCharacterAchievementListReq")
            .LastOrDefault(x => x.Req.CharacterId == req.CharacterId).Rsp;
        if (!s.Store.ReplayOnly) return Gen((s2, p2, r2) => Out(Extras.CharAchList(s2.Save, (GetCharacterAchievementListReq)r2)))(s, p, r);
        return Out(hit ?? new GetCharacterAchievementListRsp { Status = StatusCode.Ok, CharacterId = req.CharacterId });
    }

    // ------------------------------------------------------------ login
    static List<OutMsg>? VerifyLogin(GateSession s, Packet p, IMessage r)
    {
        var req = (VerifyLoginTokenReq)r;
        var rsp = FromReplay<VerifyLoginTokenRsp>(s);
        if (!s.Store.HasCapture || rsp.UserId == 0) rsp.UserId = s.Save.UserId;
        rsp.AccountType = req.AccountType;
        rsp.SdkUid = string.IsNullOrEmpty(req.SdkUid) ? s.Cfg.Uid : req.SdkUid;
        rsp.IsServerOpen = true;
        rsp.Os = req.Os;
        rsp.DeviceUuid = req.DeviceUuid;
        rsp.TimeLeft = 0; rsp.BanEndTime = 0; rsp.BanReason = ""; rsp.Text = "";
        s.UserId = rsp.UserId;
        return Out(rsp);
    }

    static List<OutMsg>? PlayerLogin(GateSession s, Packet p, IMessage r)
    {
        var req = (PlayerLoginReq)r;
        var rsp = FromReplay<PlayerLoginRsp>(s);
        var sv = s.Save;
        if (!s.Store.ReplayOnly)
        {
            Account.EnsureInitialized(sv);
            FieldTravel.RecoverOnLogin(sv);
            sv.ChannelId = Garden.ResolveChannel(s.Cfg, sv, sv.SceneId, sv.ChannelId);
            Garden.ApplyChannelClock(s.Cfg, sv);
        }
        // Real clock here: the client adds PlayerMainDataRsp.player_time_offset on top (DateTimeUtils bias),
        // so putting the virtual clock in server_time_ms too would apply it twice.
        rsp.ServerTimeMs = Commerce.RealNowMs;
        rsp.IsReconnect = req.IsReconnect;
        rsp.ReconnectSuccess = req.IsReconnect;
        rsp.ClientSeqId = p.Head.SeqId;
        rsp.ServerSeqId = s.ScSeq;
        rsp.PlayerName = NameOf(s, rsp.PlayerName);
        if (!s.Store.ReplayOnly)
        {
            Account.EnsureInitialized(sv);
            if (!sv.TutorialDone) { sv.SceneId = Account.TutorialScene; sv.ChannelId = 1; }
            sv.ChannelId = Garden.ResolveChannel(s.Cfg, sv, sv.SceneId, sv.ChannelId);
            s.Store.Persist();
            rsp.SceneId = sv.SceneId;
            rsp.ChannelId = sv.ChannelId;
            rsp.RegisterTime = (uint)sv.CreateTime;
            rsp.AnalysisAccountId = sv.UserId.ToString();
            Log.Info($"ログイン UID {sv.Label}{(sv.Label != sv.UserId ? $"（内部 ID {sv.UserId}）" : "")} シーン {sv.SceneId} チャンネル {sv.ChannelId}{(sv.TutorialDone ? "" : "（初回チュートリアル: 瓶詰めの小道）")}");
        }
        if (rsp.SceneId == 0) rsp.SceneId = sv.SceneId;
        if (rsp.RegisterTime == 0) rsp.RegisterTime = (uint)sv.CreateTime;
        if (string.IsNullOrEmpty(rsp.RegionName)) rsp.RegionName = "local_offline";
        if (rsp.ServerTimeZone == 0) rsp.ServerTimeZone = s.Cfg.ServerTimeZone;
        if (string.IsNullOrEmpty(rsp.ClientLogServerToken)) rsp.ClientLogServerToken = "offline";
        var outList = Out(rsp);
        outList.AddRange(Followups(s, "PlayerLoginReq", "PlayerLoginRsp"));
        return outList;
    }

    static List<OutMsg>? MainData(GateSession s, Packet p, IMessage r)
    {
        var rsp = FromReplay<PlayerMainDataRsp>(s);
        var sv = s.Save;
        s.InGame = true;
        bool generated = !s.Store.ReplayOnly;
        if (generated)
        {
            Account.EnsureInitialized(sv);
            Life.DailyRefill(sv); // a new character starts with 0 energy otherwise
            Account.FillToolSlots(sv); // tools bought earlier but never put on the characters
            sv.PendingPack.Clear(); // the main data below carries the items
            sv.PendingNotices.RemoveAll(n => n is CharacterAppearanceUpdateNotice); // and the tools put on (FillToolSlots)
            Field.RecoverDynamicBoxes(sv); // battle rewards left in boxes of an earlier session
            Achievements.Refresh(sv); // level / star / owned-item achievements reached elsewhere
            Account.RecheckQuests(sv); // quests stuck with their conditions met (プロローグ05, 2.28)
            Growth.MigratePosters(sv);
            Account.MigrateUnlockItems(sv);
            Extras.OnLogin(s.Store); // log-in days of the log-in bonuses, daily rewards reset
            Safe(() => Activities.OnLogin(sv));
            Safe(() => Field.FixAreaScenes(sv)); // 桜庭・夜 landmarks saved under scene 6 (≤ 0.5.2)
            Safe(() => Commerce.MigrateShopAddItems(sv, new List<ItemDetail>())); // ショップ購入品の付属品（≤ 0.5.2 は付かなかった）
            sv.Items.Remove(0); // ≤ 0.5.2 put an item 0 in the bag for a character MASTER purchase
            Safe(() => Extras.FixWorldLevel(sv));
            Safe(() => Extras.CatchUpCharBp(sv)); // MASTER bought with ≤ 0.5.2 but left locked
            Safe(() => Equipment.CatchUpInscriptions(sv)); // 以前の版で重複入手したチップのレベル (≤ 0.5.2 は Lv1 のまま)
            Safe(() => Extras.GrantChallengeQuests(sv)); // 究極チャレンジのクエスト（saves at the level before the quests existed）
            Safe(() => Account.GrantDefaultOrnaments(sv)); // スタミナの回復、パックのログイン日数 (2.31)
            Safe(() => Field.MigrateCrystals(sv, s.Store.HasCapture ? CaptureSeed.RecordedCollected(s.Store.Replay) : new HashSet<uint>())); // 拾ったクリスタルの 103 (2.32)
            Safe(() => Commerce.MigrateGachaDuplicates(sv, s.Store.HasCapture ? CaptureSeed.RecordedOwned(s.Store.Replay) : new HashSet<uint>())); // v0.4.9 以前の募集の補填 (2.32)
            BattlePass.OnLogin(sv); // 通行証: the client takes the pass of the clock given at login; missions count there only
            if (WishQuests.Refresh(sv)) sv.PendingQuests.RemoveWhere(WishQuests.IsWish); // 祈願クエスト（日課）: the main data below carries them
            Extras.ConvertShards(sv); // 祈りの欠片 saved up with ≤ 0.5.2.2 beta3
            if (PartTime.Refresh(sv)) sv.PendingQuests.RemoveWhere(PartTime.IsPartTime); // アルバイト: the main data below carries them
            Safe(() => Achievements.RepairLife(sv)); // 生活スキルのミッションの回数（≤ 0.5.2.2）
            s.Store.Persist();
            sv.PendingFlagAdd.Clear(); sv.PendingFlagRemove.Clear(); // the scene data below carries the current flags
            rsp.PlayerId = sv.UserId;
            rsp.PlayerLabel = sv.Label;
            rsp.Level = sv.Level;
            rsp.Exp = sv.Exp;
            rsp.WorldLevel = sv.WorldLevel;
            rsp.CreateTime = (uint)sv.CreateTime;
            rsp.SceneId = sv.SceneId;
            rsp.ChannelId = sv.ChannelId;
            rsp.ChannelLabel = Garden.LabelOf(sv, sv.ChannelId);
            rsp.Characters.Clear();
            foreach (var c in sv.Characters) rsp.Characters.Add(Account.CharacterPb(c, sv));
            rsp.Team = new Team { Char1 = sv.Team.ElementAtOrDefault(0), Char2 = sv.Team.ElementAtOrDefault(1), Char3 = sv.Team.ElementAtOrDefault(2) };
            BattlePass.EnsureUnlocked(sv); // older saves past the tutorial
            // functions the finished quests should have opened (外伝クエスト, rewards missed by older saves); they go out in
            // this answer's unlockFunctions, so no separate notice
            foreach (var id in Unlocks.CatchUp(sv)) sv.PendingUnlocks.Remove(id);
            World.RestoreScenicFlags(sv); // 景勝地のマーカー（≤ 0.5.2 は達成後に消していた）
            Achievements.RestoreAbility(sv); // 生活スキルの能力アップ（≤ 0.5.2.3 は渡していなかった）
            World.CatchUpScenicPhotos(sv); // 写真 of scenic spots finished before the fix (they open the 文献 collectibles)
            rsp.UnlockFunctions.Clear();
            rsp.UnlockFunctions.AddRange(sv.UnlockFunctions);
            // 今週の残り (アルバイトの ×20 / ×10 / ×5): the live server sent the same counts as week and day left
            rsp.QuestDetail = new QuestDetail { RandomQuestBonusLeft = new RandomQuestBonus(), DailyQuestBonusWeekLeft = PartTime.BonusLeft(sv), DailyQuestBonusDayLeft = PartTime.BonusLeft(sv) };
            foreach (var q in sv.Quests) rsp.QuestDetail.Quests.Add(Account.QuestPb(q));
            rsp.QuestDetail.Quests.AddRange(BattlePass.Quests(sv)); // 通行証のミッション（quest ID なし・activityId 付き）
            rsp.QuestDetail.Quests.AddRange(Achievements.TaskQuests(sv)); // 生活スキルのミッション（quest ID なし、回数は completeCount）
            rsp.QuestDetail.Chapters.AddRange(Growth.Chapters(sv)); // story rewards already received
            rsp.PlayerBuffs.Add(Extras.LifeBuffs(sv)); // 料理のバフ（残り時間のあるもの）
            rsp.PlayerBuffs.Add(Extras.GlobalBuffs(sv)); // 女装の魂・薔薇の心など（残り時間のあるもの）
            rsp.UnSaveOutfitDyeScheme = new UnSaveOutfitDyeScheme();
            rsp.TotalGuaranteeDyeNum = sv.Ext.DyeCount; // 染色の保証までの回数
            rsp.PlayerDropRateInfo = new PlayerDropRateInfo { KillDropRate = 100, TreasureDropRate = 100 };
            rsp.QuestionnaireInfo = new PlayerQuestionnaireInfo();
            rsp.DailyTask = WishQuests.Pb(sv); // 祈願クエスト（日課の 4 つ）と今日の交換
            rsp.Appearance = Profile.AppearancePb(sv);
            rsp.PhoneBackground = sv.PhoneBackground;
            rsp.PhoneCase = sv.PhoneCase;
            rsp.SpOpenStatus = true;
            rsp.PlacedCharacters.Clear();
            rsp.PlacedCharacters.AddRange(sv.Ext.Placed.Keys);
            Safe(() => Activities.FillMainData(sv, rsp)); // マンスリーパスの期限、受け取ったレベル報酬
        }
        rsp.PlayerName = NameOf(s, rsp.PlayerName);
        if (sv.Sign != null) rsp.Sign = sv.Sign;
        if (sv.Head != null) rsp.Head = sv.Head.Value;
        if (sv.Birthday != null) rsp.Birthday = sv.Birthday;
        rsp.IsTodayFirstLogin = false;
        rsp.PlayerTimeOffset = Commerce.OffsetSeconds(sv); // -> DateTimeUtils.SetServerTimeBiasSecond
        var outList = Out(rsp);
        if (generated)
        {
            if (Garden.IsHome(sv.SceneId)) Laplace.StoreAll(sv); // left in the 探索バッグ when the game was closed at home
            var pack = new PackNotice { Status = StatusCode.Ok, TempPackMaxSize = (uint)Laplace.TempMax(sv) };
            pack.Items.AddRange(Account.AllItems(sv));
            pack.Items.AddRange(sv.Ext.Temp.OrderBy(t => t.Index).Select(Laplace.TempDetail)); // still in the field
            outList.Add(OutMsg.Of(pack));
            outList.AddRange(Profile.LoginNotices(s.Store)); // ShopInitNotice, expressions, actions, bless trees, events
            Safe(() => outList.AddRange(Activities.LoginNotices(sv).Select(OutMsg.Of).ToList())); // マンスリーパスの毎日の報酬
            Safe(() => outList.Add(OutMsg.Of(Activities.GiftNotice(sv)))); // パック (ActivityGift)
            s.Store.Persist();
            outList.Add(OutMsg.Of(SceneNotice(s, rsp.PlayerName)));
            outList.Add(OutMsg.Of(BattlePass.InfoNotice(s.Cfg, sv)));
        }
        else outList.AddRange(Followups(s, "PlayerMainDataReq", "PlayerMainDataRsp"));
        return outList;
    }

    /// <summary>A part of the log-in that must not take the whole main data down (2.31 features).</summary>
    static void Safe(Action a)
    {
        try { a(); } catch (Exception e) { Log.Warn($"ログイン時の処理を省略: {e.Message}"); }
    }

    static List<OutMsg>? Ping(GateSession s, Packet p, IMessage r)
    {
        var t = ((PlayerPingReq)r).ClientTimeMs;
        // Real clock: the ping bias is a separate term the client adds to the player time offset.
        return Out(new PlayerPingRsp { Status = StatusCode.Ok, ClientTimeMs = t, ServerTimeMs = Commerce.RealNowMs });
    }

    /// <summary>
    /// Virtual clock change while playing. AccountSystem.OnPlayerTimeOffsetNotice sets the bias
    /// (SetServerTimeBiasSecond) and, in ガーデン・ロータ, re-runs SceneHomeController.InitSceneTheme,
    /// so the event stage switches without a relog.
    /// </summary>
    public static OutMsg ClockUpdate(PlayerSave sv) =>
        OutMsg.Of(new PlayerTimeOffsetNotice { Status = StatusCode.Ok, PlayerTimeOffset = Commerce.OffsetSeconds(sv), ServerRealTime = Commerce.RealNowMs });

    // ------------------------------------------------------------ profile
    static List<OutMsg>? ChangeName(GateSession s, Packet p, IMessage r)
    {
        var req = (ChangeNickNameReq)r;
        var paid = new List<ItemDetail>();
        var st = Activities.PayRename(s.Save, paid); // Player_NameChange_CostCurrency (102:10) from the second name on
        if (st != StatusCode.Ok) return Out(new ChangeNickNameRsp { Status = st, NickName = s.Save.Name ?? "" });
        s.Save.Name = req.NickName;
        if (!string.IsNullOrEmpty(req.Birthday)) s.Save.Birthday = req.Birthday;
        s.Store.Persist();
        var o = Out(new ChangeNickNameRsp { Status = StatusCode.Ok, NickName = req.NickName });
        if (paid.Count > 0) { var pn = new PackNotice { Status = StatusCode.Ok }; pn.Items.AddRange(paid); o.Add(OutMsg.Of(pn)); }
        return o;
    }

    static List<OutMsg>? ChangeSign(GateSession s, Packet p, IMessage r)
    {
        s.Save.Sign = ((ChangeSignReq)r).Sign;
        s.Store.Persist();
        return Out(new ChangeSignRsp { Status = StatusCode.Ok, Sign = s.Save.Sign });
    }

    static List<OutMsg>? UpdateTeam(GateSession s, Packet p, IMessage r)
    {
        var req = (UpdateTeamReq)r;
        var owned = s.Save.Characters.Select(c => c.Id).ToHashSet();
        var team = new[] { req.Char1, req.Char2, req.Char3 }.Select(x => owned.Contains(x) ? x : 0).ToArray();
        if (team[0] == 0) return Out(new UpdateTeamRsp { Status = StatusCode.BadReq });
        s.Save.Team = team;
        return Out(new UpdateTeamRsp { Status = StatusCode.Ok });
    }

    /// <summary>Leaving a dungeon: DungeonExitRsp, then back to the field scene (ChangeSceneChannelRsp + SceneDataNotice, of-ps).</summary>
    static List<OutMsg>? DungeonExit(GateSession s, Packet p, IMessage r)
    {
        var sv = s.Save;
        var o = Out(World.DungeonExit(sv));
        o.Add(OutMsg.Of(new ChangeSceneChannelRsp { Status = StatusCode.Ok, SceneId = sv.SceneId, ChannelId = sv.ChannelId }));
        o.Add(OutMsg.Of(SceneNotice(s, NameOf(s, null))));
        return o;
    }

    // ------------------------------------------------------------ scene / channel
    static List<OutMsg>? ChangeScene(GateSession s, Packet p, IMessage r)
    {
        var req = (ChangeSceneChannelReq)r;
        var sv = s.Save;
        if (s.Store.ReplayOnly)
        {
            var crsp = FromReplay<ChangeSceneChannelRsp>(s);
            if (req.SceneId != 0) crsp.SceneId = req.SceneId;
            if (crsp.ChannelId == 0) crsp.ChannelId = 1;
            if (req.ChannelLabel != 0) crsp.ChannelLabel = req.ChannelLabel;
            var o = Out(crsp);
            o.AddRange(Followups(s, "ChangeSceneChannelReq", "ChangeSceneChannelRsp"));
            return o;
        }
        FieldTravel.ApplyPending(sv, req);
        var prevScene = sv.SceneId;
        var scene = req.SceneId != 0 ? req.SceneId : sv.SceneId;
        var requested = req.ChannelLabel != 0 ? req.ChannelLabel : req.TargetPlayerLabel;
        if (scene != prevScene && requested == 0) requested = 1u;
        var channel = Garden.ResolveChannel(s.Cfg, sv, scene, requested == 0 ? sv.ChannelId : requested);
        if (prevScene == Account.TutorialScene && scene != Account.TutorialScene && !sv.TutorialDone)
        {
            sv.TutorialDone = true;
            Log.Info("チュートリアル完了 → ガーデン・ロータへ移動");
        }
        bool switched = scene == prevScene && channel != sv.ChannelId;
        sv.SceneId = scene;
        sv.ChannelId = channel;
        if (scene != prevScene)
        {
            FieldMapPosition.Reset(sv);
            var pos = Account.FromPb(req.Pos);
            if (pos != null && (pos.X != 0 || pos.Y != 0 || pos.Z != 0)) { sv.Pos = pos; sv.Rot = Account.FromPb(req.Rot); }
            else Account.SetBorn(sv, scene);
        }
        bool transit = FieldTravel.InTransit(sv);
        var changed = transit ? new List<QuestSave>() : Account.Progress(sv, EAchieveCondition.GoSomeScene, scene);
        if (switched) // another channel of the same field; ≤ 0.5.2 not counted (不具合 2026-12-16)
        {
            changed.AddRange(Account.Progress(sv, EAchieveCondition.ChangeChannelNum, 0));
            changed.AddRange(Account.ProgressCondition(sv, WishQuests.ChannelCondition));
        }
        var passUnlock = transit ? null : BattlePass.EnsureUnlocked(sv);
        bool clock = !transit && Garden.ApplyChannelClock(s.Cfg, sv);
        s.Store.Persist();
        var outList = new List<OutMsg>();
        if (clock) outList.Add(ClockUpdate(sv)); // must arrive before the scene loads its stage
        // back in ガーデン・ロータ the 探索バッグ is emptied into the bag (recording: PackNotice isClearTempPack right after the request)
        if (!transit && Garden.IsHome(scene) && Laplace.ClearNotice(sv) is { } clear) outList.Add(OutMsg.Of(clear));
        // サブクエスト: offered on entering a field, before the answer (recording 2026-12-03: FlagUnlockAddNotice, QuestNotice, Rsp)
        if (!transit && SideQuests.Offer(sv, scene) is { Quests.Count: > 0 } side)
        {
            if (side.Flags.Count > 0) { var fn = new FlagUnlockAddNotice { Status = StatusCode.Ok }; fn.FlagIds.AddRange(side.Flags); outList.Add(OutMsg.Of(fn)); }
            outList.Add(QuestNotice(side.Quests));
            foreach (var q in side.Quests) sv.PendingQuests.Remove(q.Id);
            s.Store.Persist();
        }
        outList.AddRange(Out(new ChangeSceneChannelRsp { Status = StatusCode.Ok, SceneId = scene, ChannelId = channel })); // the live answer has no channel_label (SceneDataNotice carries it)
        outList.Add(OutMsg.Of(SceneNotice(s, NameOf(s, null))));
        if (changed.Count > 0) outList.Add(QuestNotice(changed));
        if (passUnlock != null) outList.Add(OutMsg.Of(passUnlock));
        Flush(sv, outList);
        s.Store.Persist();
        Log.Info($"シーン {scene} チャンネル {channel}{(Garden.IsHome(scene) ? (Garden.IsMyChannel(sv, channel) ? "（マイチャンネル）" : Garden.IsNoFurnitureChannel(s.Cfg, channel) ? $"（オープンチャンネル {Garden.BaseChannel(s.Cfg, channel)}）" : "（オープンチャンネル）") : "")}");
        return outList;
    }

    /// <summary>The scene the player enters, with the companion when one is out.</summary>
    static SceneDataNotice SceneNotice(GateSession s, string name)
    {
        var n = Garden.SceneData(s.Cfg, s.Save, name);
        s.Companions?.AddTo(n.Data, s);
        return n;
    }

    /// <summary>Remember the latest position so the next login starts where you left off.</summary>
    static List<OutMsg>? SceneRecord(GateSession s, Packet p, IMessage r)
    {
        var ch = ((PlayerSceneRecordReq)r).Data?.CharRecorderDataLst.LastOrDefault();
        OutMsg? travel = null;
        // inside a dungeon the coordinates belong to the dungeon scene: keep the field position
        if (ch?.Pos != null && (ch.Pos.X != 0 || ch.Pos.Z != 0) && s.Save.DungeonId == 0
            && FieldTravel.Observe(s.Save, Account.FromPb(ch.Pos)!, out travel))
        {
            s.Save.Pos = Account.FromPb(ch.Pos);
            FieldMapPosition.Record(s.Save);
            if (ch.Rot != null) s.Save.Rot = Account.FromPb(ch.Rot);
            s.MarkDirty();
        }
        if (ch != null && s.Save.DungeonId == 0) s.Companions?.OnRecord(ch);
        var o = Out(new PlayerSceneRecordRsp { Status = StatusCode.Ok });
        if (travel != null) o.Add(travel.Value);
        // the weather of ガーデン・ロータ turned (same schedule as the forecast): push it
        if (Garden.IsHome(s.Save.SceneId) && GardenEnv.Changed(s.Save, ref s.LastWeather) is { } w) o.Add(OutMsg.Of(w));
        return o;
    }

    /// <summary>GenericSceneBReq: 4 = weather forecast (GardenEnv). Other ids: the recorded / generic answer.</summary>
    static List<OutMsg>? GenericSceneB(GateSession s, Packet p, IMessage r)
    {
        var q = (GenericSceneBReq)r;
        if (q.GenericMsgId != 4 || s.Store.ReplayOnly) return null;
        s.LastWeather = GardenEnv.Weather(s.Save);
        return Out(GardenEnv.Forecast(s.Save));
    }

    // ------------------------------------------------------------ tutorial / quests
    static OutMsg QuestNotice(IEnumerable<QuestSave> qs)
    {
        var n = new QuestNotice { Status = StatusCode.Ok };
        foreach (var q in qs) n.Quests.Add(Account.QuestPb(q));
        return OutMsg.Of(n);
    }

    static List<OutMsg>? Tutorial(GateSession s, Packet p, IMessage r)
    {
        var req = (TutorialReq)r;
        var sv = s.Save;
        bool first = !sv.TutorialIds.Contains(req.TutorialId);
        if (first) sv.TutorialIds.Add(req.TutorialId);
        Log.Info($"チュートリアル {req.TutorialId} {req.TutorialName}");
        var outList = Out(new TutorialRsp { Status = StatusCode.Ok });
        if (first && req.TutorialId == Account.TutorialFinishId)
        {
            var got = new List<ItemDetail>();
            Account.GrantRewardPool(sv, Account.TutorialRewardPool, got);
            var unlock = Account.TutorialUnlockFunctions.Concat(Unlocks.AfterTutorial).Where(x => !sv.UnlockFunctions.Contains(x)).ToList();
            sv.UnlockFunctions.AddRange(unlock);
            foreach (var x in unlock) { sv.Items[x] = 1; got.Add(Account.BaseDetail(x, 1)); } // function items are bag items too
            if (got.Count > 0) { var pack = new PackNotice { Status = StatusCode.Ok }; pack.Items.AddRange(got); outList.Add(OutMsg.Of(pack)); }
            if (unlock.Count > 0) { var un = new PlayerUnlockFunctionNotice { Status = StatusCode.Ok }; un.UnlockFunctions.AddRange(unlock); outList.Add(OutMsg.Of(un)); }
            var q = Account.AddQuest(sv, Account.FirstMainQuest);
            if (q != null) outList.Add(QuestNotice(new[] { q }));
        }
        return outList;
    }

    static List<OutMsg>? NpcTalk(GateSession s, Packet p, IMessage r)
    {
        var req = (NpcTalkReq)r;
        var type = req.TalkType == NpcTalkReq.Types.NpcTalkType.Mechanism ? EAchieveCondition.MechanismInteraction : EAchieveCondition.QuestTalk;
        var changed = Account.Progress(s.Save, type, req.Id);
        // the quest talk sends the condition ID itself (11000111), not an Achieve.Param value
        changed.AddRange(Account.ProgressCondition(s.Save, req.Id));
        changed = changed.DistinctBy(x => x.Id).ToList();
        var outList = Out(new NpcTalkRsp { Status = StatusCode.Ok });
        if (changed.Count > 0) outList.Add(QuestNotice(changed));
        return outList;
    }

    static List<OutMsg>? AcceptQuest(GateSession s, Packet p, IMessage r)
    {
        var req = (AcceptQuestReq)r;
        var id = req.QuestId;
        // the story screen starts a chapter story by its Story.ID (recording 2026-12-03: 1000301 -> quest 103011)
        if (!GameData.Quests.ContainsKey((int)id) && Growth.Story(id) is { QuestID: > 0 } story) id = (uint)story.QuestID;
        var q = Account.AddQuest(s.Save, id) ?? s.Save.Quests.FirstOrDefault(x => x.Id == id);
        var rsp = new AcceptQuestRsp { Status = q != null ? StatusCode.Ok : StatusCode.Fail };
        if (q != null) rsp.Quest = Account.QuestPb(q);
        return Out(rsp);
    }

    static List<OutMsg>? ClaimQuest(GateSession s, Packet p, IMessage r)
    {
        var req = (ClaimQuestRewardReq)r;
        var sv = s.Save;
        // the story screen claims with a Story.ID (1000001), which is not a Quest.ID
        if (!GameData.Quests.ContainsKey((int)req.QuestId) && Growth.Story(req.QuestId) is { } story)
            return Out(Growth.ClaimStory(sv, story));
        var q = sv.Quests.FirstOrDefault(x => x.Id == req.QuestId);
        // A quest pays only once its conditions are met. Every claim in the recordings (live and local) came for a quest
        // already Completed; quests that end on a talk (main story, 外伝) are IsImmedReward and are never claimed, and the
        // server counts every condition of the others (サブクエスト, 依頼, アルバイト, 祈願クエスト). ≤ 0.5.2 accepted and
        // paid any quest claimed, also one never taken (不具合 2026-12-14; not only サブクエスト since 2026-12-16).
        if (q == null || (q.Status != (int)QuestStatus.Finish && q.Status != (int)QuestStatus.Completed && !Account.Done(q)))
        {
            Log.Info($"クエスト {req.QuestId} の報酬は受け取れません（{(q == null ? "受けていない" : "条件が未達")}）");
            return Out(new ClaimQuestRewardRsp { Status = StatusCode.QuestNotFinish, Quest = q == null ? null : Account.QuestPb(q) });
        }
        var got = new List<ItemDetail>();
        var had = new Dictionary<uint, long>(sv.Items);
        if (q.Status != (int)QuestStatus.Finish)
        {
            // アルバイト (依頼, EQuestType Delegate) / 祈願クエスト (RandomEvent): 通行証のミッションなどの回数
            if (GameData.Quests.TryGetValue((int)q.Id, out var qc) && qc.NewType is (int)EQuestType.DelegateQuest or (int)EQuestType.DailyQuest) Account.Progress(sv, EAchieveCondition.DailyQuestNum, q.Id);
            if (GameData.Quests.TryGetValue((int)q.Id, out var qw) && qw.NewType == (int)EQuestType.RandomEventQuest) Account.Progress(sv, EAchieveCondition.FinishWishQuest, q.Id);
            foreach (var c in q.Conds) { c.Status = (int)QuestStatus.Finish; c.Progress = Math.Max(1, c.Progress); }
            q.Status = (int)QuestStatus.Finish;
            if (GameData.Quests.TryGetValue((int)q.Id, out var cfg))
            {
                // アルバイト: the reward × the quest's multiplier (×20 / ×10 / ×5 while the week has some left)
                int times = PartTime.IsPartTime(q.Id) ? PartTime.Claim(sv, q) : 1;
                for (int i = 0; i < times; i++) if (cfg.Reward != 0) Account.GrantRewardPool(sv, cfg.Reward, got);
                // サブクエスト come again: their first reward is given once (SideFirstClaimed), the normal reward every time
                bool sideQ = SideQuests.IsSide(q.Id);
                if (cfg.FirstReward != 0 && (!sideQ || sv.Ext.SideFirstClaimed.Add(q.Id))) Account.GrantRewardPool(sv, cfg.FirstReward, got);
                if (sideQ) sv.Ext.SideDone[q.Id] = sv.Ext.SideDone.GetValueOrDefault(q.Id) + 1;
            }
            Account.AddNext(sv, q, null);
        }
        var rsp = new ClaimQuestRewardRsp { Status = StatusCode.Ok, Quest = Account.QuestPb(q), RandomQuestBonus = new RandomQuestBonus() };
        rsp.Items.AddRange(Account.Shown(got, had));
        var outList = Out(rsp);
        if (got.Count > 0) { var pack = new PackNotice { Status = StatusCode.Ok }; pack.Items.AddRange(got); outList.Add(OutMsg.Of(pack)); }
        if (PartTime.IsPartTime(q.Id))
        {
            // the week's bonuses left after the claim (QuestNotice.dailyQuestDayBonusInfo)
            var qn = new QuestNotice { Status = StatusCode.Ok, DailyQuestDayBonusInfo = PartTime.BonusLeft(sv) };
            qn.Quests.Add(Account.QuestPb(q));
            outList.Add(OutMsg.Of(qn));
        }
        return outList;
    }

    // ------------------------------------------------------------ live grant from the GUI
    /// <summary>Give items to the account (GUI). Returns the notices to push to a connected client.</summary>
    public static List<OutMsg> GrantFromTool(PlayerSave sv, uint itemId, long count)
    {
        var got = new List<ItemDetail>();
        Account.EnsureInitialized(sv);
        bool chara = GameData.Characters.ContainsKey((int)itemId);
        if (chara && !GameData.ReleasedCharacter((int)itemId))
        {
            // 7 characters of the table never came out (no banner, several without a model): the game cannot show them
            Log.Warn($"{GameData.ItemName((int)itemId)} ({itemId}) はゲームで未実装のキャラのため付与しません");
            return new();
        }
        bool owned = chara && sv.Characters.Any(c => c.Id == itemId);
        Account.Conversions.Clear();
        Account.Grant(sv, itemId, count, got);
        if (chara && (owned || count > 1) && Account.Conversions.Count > 0)
            // a character already owned: the same as a duplicate from the gacha (昇進証明書 ×3 + 星屑, at ★5 星屑 only)
            Log.Info($"{GameData.ItemName((int)itemId)} は所持済みのため変換: " +
                string.Join("、", Account.Conversions.GroupBy(x => x.ItemId).Select(g => $"{GameData.ItemName((int)g.Key)}×{g.Sum(x => x.BaseItem?.Num ?? 0)}")));
        Account.Conversions.Clear();
        var pack = new PackNotice { Status = StatusCode.Ok };
        pack.Items.AddRange(got);
        var o = Out(pack);
        Flush(sv, o);
        return o;
    }
}
