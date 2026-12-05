using Google.Protobuf;
using Pb;
using M = Protocol;

namespace OverFieldOffline.Core;

/// <summary>
/// Player card (2026-12-03 retest): icon, avatar frame, pendant, phone wallpaper / case, and the notices the live
/// server pushes after PlayerMainDataRsp.
/// </summary>
public static class Profile
{
    static readonly Lazy<List<M.HeadConfigure>> Heads = new(() => GameData.LoadTable<M.AllHeadDatas>("Head").Head.Datas.ToList());

    /// <summary>
    /// Head.AchieveConditionID: 0 = always, GetItem (2) = the head item owned, CharacterLv (35) = the character at
    /// CountParam level. UnlockHeadListReq was not answered before, so the icon screen showed nothing to pick.
    /// </summary>
    public static IEnumerable<uint> UnlockedHeads(PlayerSave s)
    {
        foreach (var h in Heads.Value)
        {
            var id = (uint)(h.HeadID != 0 ? h.HeadID : h.ID);
            if (h.AchieveConditionID == 0) { yield return id; continue; }
            if (!GameData.Achieves.TryGetValue(h.AchieveConditionID, out var a)) continue;
            bool ok = a.NewAchieveCondition switch
            {
                (int)EAchieveCondition.GetItem => a.Param.Any(p => s.Items.GetValueOrDefault((uint)p) > 0) || s.Items.GetValueOrDefault(id) > 0,
                (int)EAchieveCondition.CharacterLv => s.Characters.Any(c => a.Param.Contains((int)c.Id) && c.Level >= Math.Max(1, a.CountParam)),
                _ => s.AchieveCounts.GetValueOrDefault((uint)a.ID) >= Math.Max(1, a.CountParam),
            };
            if (ok) yield return id;
        }
        if (s.Head is uint cur && cur != 0) yield return cur; // the icon in use stays selectable
    }

    public static List<IMessage> UnlockHeadList(PlayerSave s)
    {
        var rsp = new UnlockHeadListRsp { Status = StatusCode.Ok };
        rsp.Heads.AddRange(UnlockedHeads(s).Distinct().OrderBy(x => x));
        return new() { rsp };
    }

    public static List<IMessage> ChangeHead(PlayerSave s, ChangeHeadReq req)
    {
        if (req.Head != 0 && !UnlockedHeads(s).Contains(req.Head))
            return new() { new ChangeHeadRsp { Status = StatusCode.BadReq, Head = s.Head ?? 0 } };
        s.Head = req.Head;
        return new() { new ChangeHeadRsp { Status = StatusCode.Ok, Head = req.Head } };
    }

    /// <summary>An item the player may show (0 = none, otherwise owned).</summary>
    static bool Owned(PlayerSave s, uint id) => id == 0 || s.Items.GetValueOrDefault(id) > 0;

    /// <summary>UpdatePlayerAppearanceReq{avatar_frame, pendant}: アイコン枠 (tag 44) and アイコン飾り (tag 43).</summary>
    public static List<IMessage> UpdatePlayerAppearance(PlayerSave s, UpdatePlayerAppearanceReq req)
    {
        var a = req.Appearance ?? new PlayerAppearance();
        if (!Owned(s, a.AvatarFrame) || !Owned(s, a.Pendant))
            return new() { new UpdatePlayerAppearanceRsp { Status = StatusCode.ItemNotEnough, Appearance = AppearancePb(s) } };
        s.AvatarFrame = a.AvatarFrame; s.Pendant = a.Pendant;
        Log.Info($"アイコン枠 {a.AvatarFrame}・アイコン飾り {a.Pendant} に変更");
        return new() { new UpdatePlayerAppearanceRsp { Status = StatusCode.Ok, Appearance = AppearancePb(s) } };
    }

    public static PlayerAppearance AppearancePb(PlayerSave s) => new() { AvatarFrame = s.AvatarFrame, Pendant = s.Pendant };

    public static List<IMessage> ChangePhoneBackground(PlayerSave s, ChangePhoneBackgroundReq req)
    {
        if (!Owned(s, req.PhoneBackground)) return new() { new ChangePhoneBackgroundRsp { Status = StatusCode.ItemNotEnough, PhoneBackground = s.PhoneBackground } };
        s.PhoneBackground = req.PhoneBackground;
        return new() { new ChangePhoneBackgroundRsp { Status = StatusCode.Ok, PhoneBackground = s.PhoneBackground } };
    }

    public static List<IMessage> ChangePhoneCase(PlayerSave s, ChangePhoneCaseReq req)
    {
        if (!Owned(s, req.PhoneCase)) return new() { new ChangePhoneCaseRsp { Status = StatusCode.ItemNotEnough, PhoneCase = s.PhoneCase } };
        s.PhoneCase = req.PhoneCase;
        return new() { new ChangePhoneCaseRsp { Status = StatusCode.Ok, PhoneCase = s.PhoneCase } };
    }

    /// <summary>
    /// Notices the live server pushes right after PackNotice at login (capture 2026-12-02 22:57). The account state
    /// ones (expressions, actions, bless trees, events, pet storage) are taken from the recording when there is one;
    /// the rest are empty OK notices. ShopInitNotice was missing before; the shop screens wait for it.
    /// Chat history and recommended channels are online-only and left out.
    /// </summary>
    static readonly string[] Recorded =
    {
        "ChatUnLockExpressionNotice", "AchieveActionUnLockNotice", "ActivitySignInDataNotice", "ActivityTurntableDataNotice",
        "ActivityQuestDataNotice", "ActivityRegularDataNotice", "BlessTreeNotice", "PetWarehouseLimitNotice",
    };

    public static IEnumerable<OutMsg> LoginNotices(Store store)
    {
        yield return OutMsg.Of(new ShopInitNotice { Status = StatusCode.Ok });
        var seq = store.HasCapture ? store.SequenceFor("PlayerMainDataReq") ?? new() : new();
        foreach (var name in Recorded)
        {
            // the events' progress lives in the save from 2.19 (Extras.cs: log-in bonus, missions, daily rewards)
            if (!store.ReplayOnly && Extras.ActivityNotice(store, name) is { } own) { yield return OutMsg.Of(own); continue; }
            var e = seq.FirstOrDefault(x => x.Name == name); // OutMsg is a struct: no match = default (Name null)
            if (e.Name != null) yield return e;
            else if (name == "PetWarehouseLimitNotice") yield return OutMsg.Of(new PetWarehouseLimitNotice { Status = StatusCode.Ok, WarehouseLimit = 100 });
        }
        yield return OutMsg.Of(new ActivitySandbagNotice { Status = StatusCode.Ok });
        yield return OutMsg.Of(new ActivityRecallNotice { Status = StatusCode.Ok });
        yield return OutMsg.Of(new ActivityKoiNotice { Status = StatusCode.Ok });
        yield return OutMsg.Of(new IntimacyGiftDayCountNotice { Status = StatusCode.Ok });
        yield return OutMsg.Of(new AbyssServerRankNotice { Status = StatusCode.Ok });
        yield return OutMsg.Of(new ModuleCloseNotice { Status = StatusCode.Ok });
    }
}
