namespace Riftbound.Engine;

public sealed record P6TokenFactoryDefinition(
    string CardNo,
    string CardName,
    string TokenFamilyName,
    string CategoryName,
    int DefaultPower,
    IReadOnlyList<string> Tags,
    bool RequiresCopySource,
    string Reason)
{
    public CardObjectState CreateObject(
        string objectId,
        string ownerId,
        string controllerId,
        bool isExhausted = false)
    {
        return new CardObjectState(
            objectId,
            power: DefaultPower,
            isExhausted: isExhausted,
            tags: Tags,
            cardNo: CardNo,
            ownerId: ownerId,
            controllerId: controllerId) { TokenFactoryCardNo = CardNo };
    }
}

public sealed record P6DeferredTokenRuleSurface(
    string SurfaceId,
    string SourceCardNo,
    string DisplayName,
    string OfficialTextAnchor,
    string SurfaceKind,
    bool IsActivatedCommandSurface,
    int TargetCount,
    string Reason);

public sealed record P6ImplementedTokenRuleSurface(
    string SurfaceId,
    string SourceCardNo,
    string DisplayName,
    string OfficialTextAnchor,
    string SurfaceKind,
    bool IsActivatedCommandSurface,
    int TargetCount,
    string Reason);

public static class P6TokenFactoryCatalog
{
    public const string BaronNestTokenCardNo = "UNL·T01";
    public const string BaronNestMoveStaticSurfaceId = "TOKEN_DEFERRED_BARON_NEST_MOVE_STATIC";
    public const string WarhawkTokenCardNo = "UNL·T02";
    public const string ImageTokenCardNo = "UNL·T06";
    public const string ImageCopySurfaceId = "TOKEN_DEFERRED_IMAGE_COPY_SOURCE_REQUIRED";
    public const string BrushBattlefieldTokenCardNo = "UNL·T03";
    public const string BrushReplacementSurfaceId = "TOKEN_DEFERRED_BRUSH_BATTLEFIELD_REPLACEMENT";
    public const string FaerieTokenCardNo = "UNL·T07";
    public const string ShadowCloneTokenCardNo = "VEN·T05";
    public const string BombTokenCardNo = "RAD·T02";
    public const string SandSoldierTokenCardNo = "SFD·T02";
    public const string ZaunMinionTokenCardNo = "OGN·273/298";
    // LGC 171 names the token but supplies no collector number. Use a factory key only.
    internal const string IonianSoldier = "TOKEN:IONIAN_SOLDIER";
    internal const string ScrapT06 = "LGC·T06", ScrapT07 = "LGC·T07";
    internal static bool IsScrapPrint(string? no) => no is ScrapT06 or ScrapT07;
    public const string BattlefieldCardTag = "CARD_TYPE:BATTLEFIELD";
    public const string CopySourceRequiredTag = "COPY_SOURCE_REQUIRED";
    public const string ActivatedResourceSurfaceKind = "activated-resource";
    public const string CopyTokenSurfaceKind = "copy-token";
    public const string BattlefieldReplacementSurfaceKind = "battlefield-replacement";
    public const string BattlefieldStaticSurfaceKind = "battlefield-static";

    private static readonly P6TokenFactoryDefinition[] Definitions =
    [
        Battlefield(BaronNestTokenCardNo, "男爵巢穴", "男爵巢穴"),
        Unit(WarhawkTokenCardNo, "战鹰", "战鹰", 1, CardObjectTags.Spellshield, "鸟类"),
        Battlefield(BrushBattlefieldTokenCardNo, "草丛", "草丛"),
        Equipment("UNL·T05", "金币", "金币", "反应"),
        Equipment(BombTokenCardNo, "炸弹", "炸弹", CardEquipmentKeywordNames.Deploy),
        Unit(ImageTokenCardNo, "映像", "映像", 0, true, CopySourceRequiredTag),
        Unit(ShadowCloneTokenCardNo, "影分身", "影分身", 0),
        Unit(FaerieTokenCardNo, "精灵", "精灵", 3, CardObjectTags.Ephemeral, "仙灵"),
        Unit("SFD·T01", "机器人", "机器人", 3, "机械"),
        Unit(SandSoldierTokenCardNo, "黄沙士兵", "黄沙士兵", 2, CardObjectTags.SandSoldier, "恕瑞玛"),
        Equipment("SFD·T03", "金币", "金币", "反应"),
        Unit("OGN·271/298", "随从（德玛西亚）", "随从", 1, CardObjectTags.MinionTokenFamily, "随从"),
        Unit("OGN·272/298", "随从（诺克萨斯）", "随从", 1, CardObjectTags.MinionTokenFamily, "随从"),
        Unit(ZaunMinionTokenCardNo, "随从（祖安）", "随从", 1, CardObjectTags.MinionTokenFamily, "随从"),
        Unit("OGN·274/298", "精灵", "精灵", 3, CardObjectTags.Ephemeral, "仙灵"),
        Equipment("VEN·T02", "金币", "金币", "反应"),
        // CN187.4 defines the Mech tag; the older VEN gallery says Robot.
        Unit("VEN·T03", "机器人", "机器人", 3, "机械"),
        Unit("VEN·T04", "随从", "随从", 1, CardObjectTags.MinionTokenFamily, "随从"),
        Unit("VEN·T06", "触手", "触手", 1, "比尔吉沃特")
    ];

    private static readonly P6DeferredTokenRuleSurface[] DeferredRuleSurfaces = [];

    private static readonly P6ImplementedTokenRuleSurface[] ImplementedRuleSurfaces =
    [
        new(
            ImageCopySurfaceId,
            ImageTokenCardNo,
            "Image copy-token entry replacement",
            "当我被打出时，变为某张卡牌的复制体",
            CopyTokenSurfaceKind,
            IsActivatedCommandSurface: false,
            TargetCount: 1,
            "P6.11 retired this deferred representative after the token factory domain implemented Image copy-token CardNo, power, tags, and copy audit metadata."),
        new(
            BaronNestMoveStaticSurfaceId,
            BaronNestTokenCardNo,
            "Baron Nest movement static token",
            "单位可从任意位置移动到此处",
            BattlefieldStaticSurfaceKind,
            IsActivatedCommandSurface: false,
            TargetCount: 0,
            "P6.11 retired this deferred representative after the battlefield movement domain implemented Baron Nest destination-specific movement."),
        new(
            BrushReplacementSurfaceId,
            BrushBattlefieldTokenCardNo,
            "Brush battlefield replacement token",
            "当你在此处得分时，你可以选择使用被此牌替代的战场来替代此牌",
            BattlefieldReplacementSurfaceKind,
            IsActivatedCommandSurface: false,
            TargetCount: 0,
            "CN 438 replacement retains battlefield identity and state, stores the original card in exile, and confirms optional return only after actual battlefield scoring.")
    ];

    public static IReadOnlyList<P6TokenFactoryDefinition> GetAll()
    {
        return Definitions;
    }

    public static IReadOnlyList<P6DeferredTokenRuleSurface> GetDeferredRuleSurfaces()
    {
        return DeferredRuleSurfaces;
    }

    public static IReadOnlyList<P6ImplementedTokenRuleSurface> GetImplementedRuleSurfaces()
    {
        return ImplementedRuleSurfaces;
    }

    public static bool TryGetByCardNo(
        string cardNo,
        out P6TokenFactoryDefinition definition)
    {
        if (cardNo == IonianSoldier && TokenCreationScope.UsesFactory(cardNo))
        {
            definition = Unit(cardNo, "艾欧尼亚士兵", "艾欧尼亚士兵", 1);
            return true;
        }
        // T06 and T07 share their text, but keep the exact print on the object.
        if (IsScrapPrint(cardNo) && TokenCreationScope.ScrapPrints.Contains(cardNo))
        {
            definition = Equipment(cardNo, "Scrap", "Scrap", "反应");
            return true;
        }
        definition = Definitions.FirstOrDefault(candidate => string.Equals(
            candidate.CardNo,
            cardNo,
            StringComparison.Ordinal))!;
        return definition is not null;
    }

    public static bool IsUnitTokenFactory(string? cardNo)
    {
        return !string.IsNullOrWhiteSpace(cardNo)
            && TryGetByCardNo(cardNo.Trim(), out var definition)
            && string.Equals(definition.CategoryName, "指示物单位", StringComparison.Ordinal);
    }

    public static bool IsTokenFactory(string? cardNo)
    {
        return !string.IsNullOrWhiteSpace(cardNo)
            && TryGetByCardNo(cardNo.Trim(), out _);
    }

    public static bool IsBombTokenFactory(string? cardNo)
    {
        return string.Equals(cardNo?.Trim(), BombTokenCardNo, StringComparison.Ordinal);
    }

    public static bool IsBaronNestBattlefieldToken(string? cardNo)
    {
        return IsBattlefieldToken(cardNo, BaronNestTokenCardNo);
    }

    public static bool IsBrushBattlefieldToken(string? cardNo)
    {
        return IsBattlefieldToken(cardNo, BrushBattlefieldTokenCardNo);
    }

    private static bool IsBattlefieldToken(string? cardNo, string tokenCardNo)
    {
        return !string.IsNullOrWhiteSpace(cardNo)
            && TryGetByCardNo(cardNo.Trim(), out var definition)
            && string.Equals(definition.CardNo, tokenCardNo, StringComparison.Ordinal)
            && definition.Tags.Contains(BattlefieldCardTag, StringComparer.Ordinal);
    }

    private static P6TokenFactoryDefinition Unit(
        string cardNo,
        string cardName,
        string tokenFamilyName,
        int power,
        params string[] tags)
    {
        return Unit(cardNo, cardName, tokenFamilyName, power, requiresCopySource: false, tags);
    }

    private static P6TokenFactoryDefinition Unit(
        string cardNo,
        string cardName,
        string tokenFamilyName,
        int power,
        bool requiresCopySource,
        params string[] tags)
    {
        return new P6TokenFactoryDefinition(
            cardNo,
            cardName,
            tokenFamilyName,
            "指示物单位",
            power,
            DistinctTags([CardObjectTags.UnitCard, .. tags]),
            requiresCopySource,
            "P6.11 binds this official unit token identity to the object factory domain; effect-specific creation timing remains owned by the source card behavior.");
    }

    private static P6TokenFactoryDefinition Equipment(
        string cardNo,
        string cardName,
        string tokenFamilyName,
        params string[] tags)
    {
        return new P6TokenFactoryDefinition(
            cardNo,
            cardName,
            tokenFamilyName,
            "指示物装备",
            0,
            DistinctTags([CardObjectTags.EquipmentCard, .. tags]),
            RequiresCopySource: false,
            "P6.11 binds this official equipment token identity to the object factory domain; activated resource timing remains separately deferred unless a source behavior implements it.");
    }

    private static P6TokenFactoryDefinition Battlefield(
        string cardNo,
        string cardName,
        string tokenFamilyName)
    {
        return new P6TokenFactoryDefinition(
            cardNo,
            cardName,
            tokenFamilyName,
            "指示物战场",
            0,
            [BattlefieldCardTag],
            RequiresCopySource: false,
            "P6.11 binds this official battlefield token identity to the object factory domain; battlefield replacement and location effects remain in the P6.10 domain.");
    }

    private static IReadOnlyList<string> DistinctTags(IReadOnlyList<string> tags)
    {
        return tags
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
