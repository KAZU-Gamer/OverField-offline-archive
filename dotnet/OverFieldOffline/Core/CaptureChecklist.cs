using Google.Protobuf;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>
/// What to do while recording, and automatic completion from the requests the game sends.
/// Requests the client sends automatically at login (GachaListReq, GetMailsReq, ...) are not used as triggers.
/// </summary>
public sealed class CaptureChecklist
{
    public sealed class Item
    {
        public required string Id { get; init; }
        public required string Title { get; init; }
        public required string Hint { get; init; }
        public required string[] Triggers { get; init; }
        public Func<IMessage, bool>? When { get; init; }
        /// <summary>Distinct values needed (e.g. 3 different shops).</summary>
        public int Need { get; init; } = 1;
        /// <summary>Needs other players, a paid item, an event or a special state: not counted in the progress.</summary>
        public bool Optional { get; init; }
        public Func<IMessage, string>? Key { get; init; }
        public HashSet<string> Seen { get; } = new();
        public bool Done { get; set; }
        public bool DoneBefore { get; set; }
        public DateTime? DoneAt { get; set; }
        public string Progress => Need > 1 ? $" ({Math.Min(Seen.Count, Need)}/{Need})" : "";
    }

    public List<Item> Items { get; } = new()
    {
        new() { Id = "login", Title = "ゲームにログインする", Hint = "ログインしてフィールドに入るまで待つ", Triggers = new[] { "PlayerMainDataReq" } },
        new() { Id = "chara", Title = "キャラクター画面を開く", Hint = "メニュー → キャラクター（装備・スキル・衣装を各キャラ表示）", Triggers = new[] { "GetAllCharacterEquipReq", "GetCharacterAchievementListReq" } },
        new() { Id = "weapon", Title = "バッグで武器を表示", Hint = "バッグ → 武器タブ", Triggers = new[] { "GetWeaponReq" } },
        new() { Id = "armor", Title = "バッグで防具を表示", Hint = "バッグ → 防具タブ", Triggers = new[] { "GetArmorReq" } },
        new() { Id = "poster", Title = "映像（ポスター）一覧を開く", Hint = "バッグ → 映像タブ", Triggers = new[] { "GetPosterReq" } },
        new() { Id = "pet", Title = "ペット一覧を開く", Hint = "画面右上のペット", Triggers = new[] { "GetPetReq" } },
        new() { Id = "gacha", Title = "ガチャ画面で履歴を開く", Hint = "ガチャ → 各ガチャの「履歴」", Triggers = new[] { "GachaRecordReq" } },
        new() { Id = "shop", Title = "ショップを8種類以上開く", Hint = "メニューのショップの全タブ（交換所・家具・課金・通貨交換など）と、NPC の店を順に開く", Triggers = new[] { "ShopInfoReq" }, Need = 8, Key = m => ((ShopInfoReq)m).ShopId.ToString() },
        new() { Id = "shopbuy", Title = "ショップで 1 つ買う", Hint = "安い品（コインの品など）を 1 つ購入（購入回数・在庫表示の確認用）", Triggers = new[] { "ShopBuyReq" } },
        new() { Id = "life", Title = "生活スキル画面を開く", Hint = "料理・釣り・採集などのスキル画面", Triggers = new[] { "GetLifeInfoReq", "GetLifeSkillReq", "GetLifeAchieveReq" } },
        new() { Id = "lifeall", Title = "生活スキルを 6 種類すべて表示", Hint = "料理・釣り・制作・手芸・裁縫・採集の各画面を順に開く", Triggers = new[] { "GetLifeInfoReq" }, Need = 6, Key = m => ((GetLifeInfoReq)m).LifeType.ToString() },
        new() { Id = "gather", Title = "採集する（3 回以上）", Hint = "花・木・石などの採集物を道具で採る。採集の前後でフィールドを移動すると、残り回数の表示も記録できます", Triggers = new[] { "GatherReq" }, Need = 3, Key = m => ((GatherReq)m).GatherItem?.Index.ToString() ?? "" },
        new() { Id = "tool", Title = "採集道具を付け替える", Hint = "キャラクター → 道具（手袋・斧・ハンマー・網・釣り竿など）を別のものに変更", Triggers = new[] { "UpdateCharacterAppearanceReq" } },
        new() { Id = "cook", Title = "料理を作る", Hint = "料理画面で 1 品作る", Triggers = new[] { "CookingFoodReq" } },
        new() { Id = "fish", Title = "釣りをする", Hint = "釣り竿を装備して 1 回釣る（成功・失敗どちらでも可）", Triggers = new[] { "FishingReq" } },
        new() { Id = "make", Title = "制作する", Hint = "制作（道具・アイテムの作成）を 1 回", Triggers = new[] { "MakePropReq" } },
        new() { Id = "handicraft", Title = "手芸をする", Hint = "手芸を 1 回", Triggers = new[] { "HandicraftReq" } },
        new() { Id = "sewing", Title = "裁縫をする", Hint = "裁縫を 1 回", Triggers = new[] { "SewingReq" } },
        new() { Id = "lifeup", Title = "生活スキルの技能を習得・レベルアップする", Hint = "生活スキル画面で技能の習得、または生活レベルを上げる（できるものがあれば）", Triggers = new[] { "LifeSkillLevelUpReq", "LifeLeveUpReq", "GetLifeAchievementRewardReq" } },
        new() { Id = "equip", Title = "装備を付け替える", Hint = "キャラクター → 武器・モジュール・映像のどれかを付け替え", Triggers = new[] { "CharacterEquipUpdateReq", "CharacterEquipPresetSwitchReq" } },
        new() { Id = "grow", Title = "キャラまたは武器を強化する", Hint = "キャラのレベル上げ・突破・スキル、武器の強化のどれか 1 つ", Triggers = new[] { "CharacterLevelUpReq", "CharacterLevelBreakReq", "CharacterSkillLevelUpReq", "WeaponStrengthReq" } },
        new() { Id = "armorup", Title = "モジュール・映像・刻印を強化する", Hint = "モジュール強化、映像の星上げ、武器の刻印のどれか 1 つ（素材があれば）", Triggers = new[] { "ArmorStrengthReq", "PosterStarUpReq", "WeaponInscriptionInlaidReq" } },
        new() { Id = "achieve", Title = "アチーブメント画面を開いて報酬を受け取る", Hint = "アチーブメント → 各グループを開き、受け取れる報酬があれば受取", Triggers = new[] { "GetAchieveOneGroupReq", "GetOneAchieveAwardReq" }, Need = 2, Key = m => m.Descriptor.Name },
        new() { Id = "head", Title = "アイコンを変更する", Hint = "プロフィール → アイコンの一覧を開き、別のアイコンに変更", Triggers = new[] { "UnlockHeadListReq", "ChangeHeadReq" }, Need = 2, Key = m => m.Descriptor.Name },
        new() { Id = "frame", Title = "アイコン枠・アイコン飾りを変更する", Hint = "プロフィール → アイコン枠／飾りを別のものに変更", Triggers = new[] { "UpdatePlayerAppearanceReq" } },
        new() { Id = "phone", Title = "スマホの壁紙・ケースを変更する", Hint = "スマホ画面の壁紙またはケースを変更", Triggers = new[] { "ChangePhoneBackgroundReq", "ChangePhoneCaseReq" } },
        new() { Id = "storyaccept", Title = "ストーリーのクエストを受注する", Hint = "ストーリー画面で次の章／話を受注（受注できるものがあれば）", Triggers = new[] { "AcceptQuestReq" } },
        new() { Id = "storyreward", Title = "ストーリーの報酬を受け取る", Hint = "ストーリー画面で受け取れる報酬があれば受取", Triggers = new[] { "ClaimQuestRewardReq" } },
        new() { Id = "petcap", Title = "ペットを捕まえる・切り替える", Hint = "ペットの捕獲、または連れ歩くペットの変更", Triggers = new[] { "PetCaptureReq", "ChangePetReq" } },
        new() { Id = "explore", Title = "探索（派遣）画面を開く", Hint = "探索／派遣メニュー", Triggers = new[] { "ExploreInitReq" } },
        // opening the dungeon list / bless tree / wish list sends nothing (client tables, BlessTreeNotice and the login-time
        // WishListByFriendIdReq), so these items wait for the operation instead (2.12)
        new() { Id = "dungeon", Title = "秘境（ダンジョン）に入る", Hint = "秘境・ダンジョンを選んで入場する（一覧を開くだけでは通信がない）", Triggers = new[] { "DungeonEnterReq", "DungeonViewReq" } },
        new() { Id = "abyss", Title = "深淵／ボスラッシュを開く", Hint = "チャレンジ系コンテンツの画面", Triggers = new[] { "AbyssInfoReq", "BossRushInfoReq" } },
        new() { Id = "bless", Title = "祈願の木で解放する", Hint = "祈願の木で枝を 1 つ解放する（開くだけでは通信がない。できなければ飛ばす）", Triggers = new[] { "BlessTreeUnlockReq", "BlessTreeReq" } },
        new() { Id = "energy", Title = "体力・活力の画面を開く", Hint = "スタミナ／活力の回復画面", Triggers = new[] { "PlayerEnergyInfoReq", "PlayerVitalityReq" } },
        new() { Id = "area", Title = "エリアの探索度を開く", Hint = "マップ → エリア達成", Triggers = new[] { "AreaAchieveListReq" } },
        new() { Id = "garden", Title = "マイチャンネルの家具・プランを開く", Hint = "ガーデン・ロータのマイチャンネルで家具／プラン画面", Triggers = new[] { "GetGardenInfoReq", "GardenFurnitureSchemeReq", "GardenSchemeFurnitureListReq" } },
        new() { Id = "channel", Title = "チャンネルを切り替える", Hint = "チャンネル番号（例: 自分のUID・1・2）を指定して移動", Triggers = new[] { "ChangeSceneChannelReq" }, When = m => ((ChangeSceneChannelReq)m).ChannelLabel != 0 },
        new() { Id = "travel", Title = "別のフィールドへ移動する", Hint = "ガーデン・ロータ以外のフィールドへテレポート", Triggers = new[] { "ChangeSceneChannelReq" }, When = m => ((ChangeSceneChannelReq)m).SceneId is not 0 and not 9999 },
        new() { Id = "friend", Title = "フレンドのプロフィールを見る", Hint = "フレンド一覧から誰かを選ぶ", Triggers = new[] { "OtherPlayerInfoReq", "FriendIntervalInitReq" } },
        new() { Id = "photo", Title = "フォトウォールを開く", Hint = "写真共有の画面", Triggers = new[] { "PhotoShareSearchReq" } },
        new() { Id = "wish", Title = "ほしい物リストに登録・解除する", Hint = "ショップの品をほしい物リストに 1 つ登録し、解除する（開くだけでは通信がない）", Triggers = new[] { "WishListOperateReq", "WishListByShopIdReq" } },
        new() { Id = "mail", Title = "メールを開いて受け取る", Hint = "メール → 一括受取（受取済みでも開くだけで可）", Triggers = new[] { "OperateMailsReq" } },
        new() { Id = "quest", Title = "クエストを進める", Hint = "NPC と話す・任務の戦闘を終えるなどでクエストを 1 つ進める", Triggers = new[] { "NpcTalkReq", "FlagBattleStateUpdateReq" } },
        new() { Id = "battle", Title = "戦闘後の報酬箱を開けて拾う", Hint = "敵を倒した後に出る宝箱を開け、中身を拾う", Triggers = new[] { "TreasureBoxPickupReq" } },
        new() { Id = "collect", Title = "フィールドの収集物・宝箱を取る", Hint = "収集物を拾う／宝箱を開ける", Triggers = new[] { "CollectingReq", "TreasureBoxOpenReq" } },
        new() { Id = "pass", Title = "通行証の報酬を受け取る", Hint = "通行証 → レベル報酬またはミッション報酬の受取", Triggers = new[] { "GetActivityBattlePassLevelRewardReq", "GetActivityBattlePassQuestRewardReq" } },
        // ---- 2.12: everything the local server does not implement yet (see investigation_20261202/未実装一覧_20261203.md)
        // items / player
        Op("itemuse", "アイテムを使う", "バッグ → 消耗品（エネルギー薬・ギフト箱・経験値の箱など）を 1 つ使用", "ItemUseReq"),
        Op("disassemble", "装備を分解する", "バッグ → 不要な武器・モジュールを 1 つ分解（あれば）", "EquipDisassembleReq"),
        Op("buycoin", "コインを購入（交換）する", "ショップ／通貨交換でコインを 1 回購入", "BuyGameCoinReq"),
        Op("collectcoin", "フィールドのコインを拾う", "フィールドに落ちているコイン（あれば）を拾う", "CollectCoinReq"),
        Op("energybuy", "エネルギーを購入する", "エネルギー画面の「＋」から 1 回購入（アイテムで交換）", "PlayerEnergyBuyReq"),
        Op("vitalitybuy", "活力を購入する", "活力の回復画面から 1 回購入（あれば）", "PlayerVitalityBuyReq"),
        Op("levelreward", "プレイヤーレベルの報酬を受け取る", "プロフィール（冒険者レベル）→ レベル報酬を受取", "PlayerLevelRewardReq"),
        Op("ability", "プレイヤーの能力画面を開く", "能力（才能・アビリティ）画面", "PlayerAbilityListReq"),
        Op("abilityup", "プレイヤーの能力を上げる", "能力画面で 1 つレベルアップ（できれば）", "PlayerAbilityLevelUpReq"),
        Op("badge", "ラプラスツリーの画面を開く", "ラプラスツリー（能力バッジ）画面", "AbilityBadgeListReq"),
        Op("badgereward", "ラプラスツリーのマスを開く・報酬を受け取る", "マスを開く・収集実績の報酬・ページの報酬のどれか 1 つ", "AbilityBadgeAchieveRewardReq", "AbilityBadgePageRewardReq", "AbilityBadgePageBoxActiveReq"),
        Op("worldlv", "世界レベルの画面を開く", "世界レベル（ワールドランク）の達成一覧", "WorldLevelAchieveListReq"),
        Op("worldlvset", "世界レベルを解放・変更する", "世界レベルの解放、または変更（できれば。元に戻してよい）", "UnlockWorldLevelReq", "ChangeWorldLevelReq"),
        Op("hide", "表示設定を変える", "設定 → 誕生日の非表示、またはプロフィールの公開範囲を切り替える（元に戻してよい）", "ChangeIsHideBirthdayReq", "ChangeHideTypeReq"),
        // characters / outfits
        Op("charach", "キャラの実績の報酬を受け取る", "キャラクター → 実績（キャラの記録）→ 報酬・バッジを受取", "GetCharacterAchievementAwardReq", "GetCharacterAchievementBadgeAwardReq"),
        Op("intimacy", "贈り物で好感度を上げる", "キャラに好感度アイテム（贈り物）を渡す", "UseItemFriendIntimacyReq"),
        Op("dead", "キャラが倒れる・復活する", "戦闘でキャラが倒れる、または倒れたキャラを復活させる", "CharacterDeadReq", "CharacterReviveReq"),
        Op("dye", "衣装を染色する", "衣装 → 染色で色を選んで保存（ランダム・染料の選択も可）", "OutfitDyeReq", "OutFitDyeSaveReq", "OutfitColorantSelectReq", "OutfitRandomColorReq"),
        Op("dyeunlock", "染色の枠を解放する", "衣装 → 染色の新しい枠（スキーム）を解放（できれば）", "OutfitDyeUnlockIndexReq"),
        Op("outfitpreset", "コーデのプリセットを保存・切替", "衣装 → プリセットに保存し、別のプリセットに切り替える", "OutfitPresetUpdateReq", "OutfitPresetSwitchReq"),
        Op("outfithide", "衣装の表示・非表示を切り替える", "衣装 → 帽子などの表示を切り替える（元に戻してよい）", "OutfitHideSwitchReq"),
        // life / field
        Op("lifebook", "生活図鑑を開く", "生活スキル → 図鑑（魚・料理など）", "GetOneTypeLifePictorialBookCountReq"),
        Op("campfire", "たき火を置く・片付ける", "フィールドでたき火を設置し、片付ける", "PlaceCampFireReq", "RemoveCampFireReq"),
        Op("moonspot", "月見スポットを置く", "月見スポット（あれば）を設置", "PlaceMoonSpotReq"),
        Op("treasuredig", "宝探しで掘る", "宝の地図・宝探しで地面を掘る", "TreasureDigReq"),
        Op("treasurebook", "宝探しの図鑑を開く", "宝探し → 図鑑", "TreasureIllustrationInfoReq"),
        Op("treasurereward", "宝探しの報酬を受け取る", "宝探しの図鑑報酬・達成報酬（あれば）", "TreasureIllustrationRewardReq", "GetTreasureAchieveRewardReq"),
        Op("posterbook", "映像（ポスター）図鑑の報酬を受け取る", "映像の図鑑 → 報酬を受取（あれば）", "PosterIllustrationRewardReq"),
        Op("music", "楽器を演奏する", "楽器を持ち替えて演奏する", "PlayMusicNoteReq", "ChangeMusicalItemReq", "SceneInterActionPlayStatusReq"),
        Op("emote", "エモート・絵文字を使う、椅子に座る", "エモートや絵文字を出す、椅子・乗り物に座る", "PopEmojiReq", "SendActionReq", "SceneSitChairReq", "SceneSitVehicleReq"),
        // content
        Op("dungeonclear", "秘境（ダンジョン）をクリアする", "秘境に入ってクリアし、退出する", "DungeonFinishReq"),
        Op("dungeonstar", "秘境の星報酬を受け取る", "秘境の一覧 → 星の報酬を受取（あれば）", "DungeonStarRewardReq", "DungeonTaskFinishRewardReq"),
        Op("dungeonsweep", "秘境を掃討する", "クリア済みの秘境で「掃討」（あれば）", "DungeonSweepReq", "ItemSweepReq"),
        Op("dungeonrepeat", "秘境に再挑戦する", "クリア後に「もう一度」、または秘境内の操作", "DungeonRepeatEnterReq", "DungeonOperateReq"),
        Op("exploreplay", "探索（派遣）に出す", "探索画面でキャラを派遣する", "ExploreReq"),
        Op("explorereward", "探索の報酬を受け取る", "探索の完了報酬を受取（即完了・まとめて受取でも可）", "ExploreRewardReq", "ExploreCollectRewardReq", "ExploreQuickFinishReq"),
        Op("explorecancel", "探索を中止する", "派遣中の探索を 1 つ中止する", "ExploreCancelReq"),
        Op("abyssplay", "深淵の編成を変えて挑戦する", "深淵の画面で編成を変更・切替して挑戦", "AbyssTeamUpdateReq", "AbyssTeamSwitchReq"),
        Op("abyssreward", "深淵の報酬を受け取る", "深淵の任務報酬（あれば）", "AbyssQuestRewardReq"),
        Op("abyssrank", "深淵の順位を開く", "深淵 → 全サーバー／フレンドの順位", "AbyssAllServerRankReq", "AbyssFriendRankReq"),
        Op("bossrush", "ボスラッシュに挑戦する", "ボスラッシュでステージに入り、挑戦・戦闘を始める", "BossRushEnterStageReq", "BossRushStartChallengeReq", "BossRushStartBattleReq"),
        Op("bossrushend", "ボスラッシュを終える・中断する", "挑戦の終了・中断、ステージから退出", "BossRushLeaveStageReq", "BossRushTerminateChallengeReq"),
        Op("bossrushreward", "ボスラッシュの報酬を受け取る", "ボスラッシュの任務報酬（あれば）", "BossRushQuestRewardReq"),
        Op("rank", "ボスラッシュ・挑戦の順位を開く", "ボスラッシュ／挑戦のフレンド順位・詳細", "BossRushFriendRankReq", "BossRushFriendDetailReq", "ChallengeFriendRankReq"),
        Op("interval", "Interval（区間）コンテンツを遊ぶ", "Interval 系の画面を開いて開始（名称が不明なため、該当しそうなコンテンツがあれば）", "SelfIntervalInitReq", "IntervalStartReq", "IntervalJoinReq", "IntervalQuickReq"),
        Op("intervalreward", "Interval（区間）の報酬を受け取る", "Interval 系の報酬（あれば）", "IntervalRewardReq"),
        Op("restaurant", "レストランのミニゲームを開く", "レストラン（経営）ミニゲームの画面", "RestaurantGameInfoReq"),
        Op("restaurantplay", "レストランのミニゲームを遊ぶ", "調理・提供・食べるなどの操作を 1 回", "RestaurantGameOperateReq", "RestaurantGameEatReq"),
        Op("restaurantreward", "レストランの任務報酬を受け取る", "レストランの任務報酬（あれば）", "RestaurantGameQuestRewardReq"),
        Op("gomoku", "五目並べ（一人用）の報酬を受け取る", "五目並べを一人で遊び、報酬を受取", "GomokuSinglePlayerRewardReq"),
        // daily / events / shop
        Op("signin", "ログインボーナスを受け取る", "イベント → ログインボーナス（サインイン）を受取", "ActivitySignInReq"),
        Op("daily", "日課の交換・報酬を受け取る", "日課（デイリー任務）の報酬・交換", "DailyTaskExchangeReq"),
        Op("activity", "イベントの報酬を受け取る", "イベント画面の任務報酬・常設報酬・ギフトのどれか 1 つ", "ActivityQuestRewardReq", "ActivityRegularRewardReq", "ActivityGiftRewardReq"),
        Op("choosegacha", "選択型ガチャ・PU の選択をする", "ガチャで PU キャラ／武器を選ぶ（選択型のガチャがあれば）", "ChooseGachaReq", "OptionalUpPoolItemReq"),
        // garden / mail
        Op("gardenscheme", "家具のプランを保存・適用する", "マイチャンネルの家具プランを保存・名前変更・適用", "GardenFurnitureSaveReq", "GardenFurnitureApplySchemeReq", "GardenFurnitureSchemeSetNameReq"),
        Op("gardenchar", "ガーデンにキャラを配置する", "マイチャンネルでキャラを置く", "GardenPlaceCharacterReq"),
        Op("gardenstatus", "ガーデンの公開状態を切り替える", "マイチャンネルの公開／非公開を切り替える（元に戻してよい）", "SwitchGardenStatusReq"),
        Op("gardenlike", "ガーデンのいいね記録を開く", "マイチャンネルのいいねの記録", "GardenLikeRecordReq"),
        // optional: special state, paid items, events, other players
        Opt("monthcard", "月パスの毎日の報酬を受け取る", "月パスを持っている場合のみ", "MonthCardRewardReq"),
        Opt("vitality", "活力の画面を開く", "活力（体力とは別）の画面がある場合", "PlayerVitalityReq"),
        Opt("redeem", "引換コードを使う", "有効な引換コードがある場合のみ", "UseRedemptionCodeReq"),
        Opt("codes", "招待コード・復帰コードを使う", "使えるコードがある場合のみ", "InviteCodeUseReq", "RecallCodeUseReq"),
        Opt("temppack", "探索バッグを操作する", "フィールドで拾った品が入る探索バッグから受取・整理・装備・破棄", "TempPackItemStoreReq", "TempPackSortReq", "TempPackWearEquipReq", "TempPackItemDropReq"),
        Opt("actionstudy", "他の人のアクションを覚える", "他のプレイヤー（または NPC）のアクションを習得", "ActionStudyReq"),
        Opt("sex", "プレイヤーの性別を変える", "注意：公式アカウントの性別が変わる。回数制限や費用がある場合は行わない", "ChangePlayerSexReq"),
        Opt("charachpay", "キャラの実績を有償で解放する", "注意：有償通貨を使う場合がある", "GetCharacterAchievementUnlockPaymentReq"),
        Opt("collapse", "崩落に失敗する", "崩落系のギミックで失敗したとき（自然に起きた場合のみ）", "CollapseFailReq"),
        Opt("eventgame", "イベントのミニゲームを遊ぶ", "サンドバッグ・サイコロ・汎用ミニゲーム（開催中のイベントがあれば）", "ActivitySandbagHitReq", "ActivitySandbagRewardReq", "ThrowDiceReq", "GenericGameAReq", "GenericGameBReq", "GenericSceneAReq", "GenericSceneBReq"),
        Opt("turntable", "ルーレットを回す・履歴を見る", "ルーレットのイベントが開催中の場合", "ActivityTurntableDrawReq", "ActivityTurntableRecordReq"),
        Opt("koi", "鯉・願いごとのイベント", "開催中の場合：鯉にアイテムを使う、願いごとを投稿", "ActivityKoiUseItemReq", "ActivityUploadWishTxtReq"),
        Opt("invitereward", "招待・復帰の報酬を受け取る", "招待・復帰イベントの報酬がある場合", "ActivityInviteRewardClaimReq", "ActivityRecallRewardClaimReq"),
        Opt("gachafull", "ガチャをまとめて引く（全取得）", "全取得型のガチャがある場合（ガチャの通貨を使う）", "GachaFullPickReq"),
        Opt("wishbuy", "ほしい物リストから購入する", "注意：有償商品は記録中は実際に課金される。無償の商品のみ", "WishListBuyReq"),
        Opt("friendlist", "フレンド一覧・検索を開く", "フレンド → 一覧、プレイヤー検索", "FriendReq", "FriendSearchReq"),
        Opt("friendadd", "フレンド申請・承認・メモ", "フレンド申請、申請の承認、フレンドのメモ設定", "FriendAddReq", "FriendHandleReq", "SetFriendExtInfoReq"),
        Opt("frienddel", "フレンド削除・ブロック", "注意：相手との関係が変わる。不要なら行わない", "FriendDelReq", "FriendBlackReq"),
        Opt("visit", "フレンドの所へ移動する", "フレンドのワールド・ガーデンへ移動", "TransmitSceneReq", "SceneTransmitReq"),
        Opt("like", "いいね・拍手をする", "他のプレイヤーやガーデンにいいね／拍手", "DoLikesReq", "ClapReq"),
        Opt("wishfriend", "フレンドのほしい物リストを見る", "フレンドのプロフィールから", "WishListByFriendIdReq"),
        Opt("chat", "チャットを使う", "チャットのチャンネル切替・発言・個人チャットの履歴", "SendChatMsgReq", "ChangeChatChannelReq", "PrivateChatMsgRecordReq"),
        Opt("multiaction", "相乗り・二人アクションに応じる", "他のプレイヤーからのアクションを受ける", "MultipleActionAcceptReq"),
        Opt("mpteam", "マルチプレイのチームを作る・参加する", "チームの作成・情報・名前・モード・招待・参加・追放・脱退・解散のどれか", "MPTeamCreateReq", "MPTeamInfoReq", "MPTeamRenameReq", "MPTeamGameModeChangeReq", "MPTeamInviteReq", "MPTeamJoinReq", "MPTeamKickMemberReq", "MPTeamQuitReq", "MPTeamDismissReq"),
        Opt("mpplay", "マルチプレイで遊ぶ", "準備・開始・キャラ交代・ビーコン・退出・報酬", "MPGameStartReq", "MPPlayRoomReadyReq", "MPPlayRoomEventReq", "MPPlayRoomExitReq", "MPPlayRoomRewardInfoReq", "MPSwapCharacterReq", "MPBeaconActionReq", "MPBeaconPlayerReadyReq"),
        Opt("gomokuonline", "五目並べで対戦する", "他のプレイヤーと対戦・観戦", "GetGomokuOnlineChessboardReq", "GomokuOnlinePlayerReadyReq", "GomokuOnlinePlayerStartPlayReq", "GomokuOnlinePlayerPlaceStoneReq", "GomokuOnlinePlayerWatchReq", "GomokuOnlinePlayerLeaveReq"),
        Opt("photoshare", "写真を共有する・見る", "フォトウォールで写真の詳細・投稿・題名・コーデのコピー・操作", "PhotoShareDetailReq", "UploadPhotoShareReq", "ChangePhotoShareTitleReq", "PhotoShareCopyFashionDyeReq", "OperatePhotoShareReq"),
        Opt("photopay", "写真の投稿枠を増やす", "注意：通貨を使う場合がある", "PhotoSharePaymentAddUploadGridReq"),
        Opt("express", "景品の送付先を開く", "送付先の画面を開くだけ（住所は入力しない）", "GetExpressAddressReq"),
        new() { Id = "logout", Title = "ゲームを終了する", Hint = "最後にゲームを終了し、ツールで「サーバー停止」", Triggers = new[] { "PlayerOfflineReq" } },
    };

    /// <summary>
    /// Requests deliberately left out: automatic or operator-only, or they change the official account in a way that
    /// should not be done just for a recording (account unbinding, data inheritance, reports, a real postal address,
    /// the secondary password).
    /// </summary>
    public static readonly string[] NotListed =
    {
        "ClientLogAuthReq", "ClientLogMessageReq", "UploadFGBytesReq", "GmCodeReq", "UnfreezePlayerActionReq",
        "AccountNameBindingCancelReq", "InheritCodeUseReq", "ReportReq", "UploadExpressAddressReq", "SPOperateReq",
        "GetMailsReq", // sent automatically at login
    };

    static Item Op(string id, string title, string hint, params string[] triggers) => new() { Id = id, Title = title, Hint = hint, Triggers = triggers };
    static Item Opt(string id, string title, string hint, params string[] triggers) => new() { Id = id, Title = title, Hint = hint, Triggers = triggers, Optional = true };

    public event Action? Changed;

    /// <summary>Mark items already covered by earlier recordings (data/replay.json).</summary>
    public void LoadPrevious(ReplayData replay)
    {
        foreach (var it in Items.Where(i => i.Triggers.Any(replay.Sequences.ContainsKey) && i.When == null && i.Need == 1))
            it.DoneBefore = true;
    }

    /// <summary>Requests seen, waiting for the server's answer: Rsp name -> (item, key).</summary>
    readonly Dictionary<string, List<(Item Item, string Key)>> _waiting = new();
    readonly object _lock = new();

    /// <summary>
    /// Client request: remember it. The item is completed by <see cref="ObserveServer"/> when the matching
    /// response arrives with status OK (a request alone does not prove the operation worked).
    /// </summary>
    public void Observe(Packet p)
    {
        if (p.Name == null) return;
        foreach (var it in Items.Where(i => !i.Done && i.Triggers.Contains(p.Name)))
        {
            IMessage? m = null;
            if (it.When != null || it.Key != null)
            {
                try { m = Protocol.Parse(p.Name, p.Body); } catch { continue; }
                if (m == null || (it.When != null && !it.When(m))) continue;
            }
            var rsp = Protocol.RspNameFor(p.Name);
            var key = it.Key != null && m != null ? it.Key(m) : p.Name;
            if (rsp == null) { Complete(it, key); continue; } // notices: nothing to wait for
            lock (_lock)
            {
                if (!_waiting.TryGetValue(rsp, out var l)) _waiting[rsp] = l = new();
                l.Add((it, key));
            }
        }
    }

    /// <summary>Server message: a response with status OK completes the items waiting for it.</summary>
    public void ObserveServer(Packet p)
    {
        if (p.Name == null) return;
        List<(Item Item, string Key)>? l;
        lock (_lock) { if (!_waiting.Remove(p.Name, out l)) return; }
        if (!IsOk(p)) { Log.Warn($"記録チェック: {p.Name} が失敗応答のため未完了のままです"); return; }
        foreach (var (it, key) in l) Complete(it, key);
    }

    static bool IsOk(Packet p)
    {
        try
        {
            var m = Protocol.Parse(p.Name!, p.Body);
            var f = m?.Descriptor.FindFieldByName("status");
            if (m == null || f == null) return true;
            return Convert.ToInt32(f.Accessor.GetValue(m)) == (int)StatusCode.Ok;
        }
        catch { return true; }
    }

    void Complete(Item it, string key)
    {
        if (it.Done) return;
        it.Seen.Add(key);
        if (it.Seen.Count >= it.Need) { it.Done = true; it.DoneAt = DateTime.Now; Log.Info($"記録チェック完了: {it.Title}"); }
        Changed?.Invoke();
    }

    public void Toggle(string id)
    {
        var it = Items.FirstOrDefault(i => i.Id == id);
        if (it == null) return;
        it.Done = !it.Done;
        it.DoneAt = it.Done ? DateTime.Now : null;
        Changed?.Invoke();
    }
}
