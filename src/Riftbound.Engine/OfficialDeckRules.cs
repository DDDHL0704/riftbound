using Riftbound.CardCatalog;

namespace Riftbound.Engine;

public sealed record OfficialDecklist(
    string LegendCardNo,
    string ChampionCardNo,
    IReadOnlyList<string> MainDeck,
    IReadOnlyList<string> RuneDeck,
    IReadOnlyList<string> Battlefields,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? AdditionalLegendCardNos = null);

public sealed record OfficialDeckValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors)
{
    public static OfficialDeckValidationResult Valid { get; } = new(true, []);
}

public static partial class OfficialDeckValidator
{
    public const int MinimumMainDeckCount = 40;
    public const int RuneDeckCount = 12;
    public const int BattlefieldCount = 3;
    public const int OpeningHandCount = 4;
    public const int MaximumMulliganCount = 2;
    public const int DefaultMaxCopiesByName = 3;
    public const int MaximumExclusiveCardsForLegend = 3;

    private static readonly HashSet<string> MainDeckCategories = new(StringComparer.Ordinal)
    {
        "单位",
        "英雄单位",
        "装备",
        "法术",
        "专属单位",
        "专属装备",
        "专属法术"
    };

    private static bool HasMainDeckCategories(OfficialCard card) =>
        card.CardCategoryNameList.Count > 0 && card.CardCategoryNameList.All(MainDeckCategories.Contains);

    public static OfficialDeckValidationResult Validate(
        OfficialDecklist decklist,
        OfficialCardCatalog catalog,
        OfficialDeckFormat format = OfficialDeckFormat.CoreRules,
        SealedDeckValidationContext? sealedContext = null)
    {
        ArgumentNullException.ThrowIfNull(decklist);
        ArgumentNullException.ThrowIfNull(catalog);

        if (format == OfficialDeckFormat.Sealed)
            return ValidateSealed(decklist, catalog, sealedContext);

        var errors = new List<string>();
        var cardsByNo = catalog.Cards
            .Where(card => !string.IsNullOrWhiteSpace(card.CardNo))
            .ToDictionary(card => card.CardNo, StringComparer.Ordinal);

        var legendCardNo = Normalize(decklist.LegendCardNo);
        var championCardNo = Normalize(decklist.ChampionCardNo);
        var mainDeck = NormalizeList(decklist.MainDeck);
        var runeDeck = NormalizeList(decklist.RuneDeck);
        var battlefields = NormalizeList(decklist.Battlefields);
        var additionalLegends = NormalizeList(decklist.AdditionalLegendCardNos);

        foreach (var cardNo in mainDeck.Concat(runeDeck).Concat(battlefields)
            .Concat(additionalLegends)
            .Append(legendCardNo).Append(championCardNo).Distinct(StringComparer.Ordinal))
        {
            if (cardsByNo.TryGetValue(cardNo, out var card) && !ChinaStandardBanList.IsAllowed(card, format))
            {
                var name = OfficialCardSourceIdentityGroups.DisplayName(card);
                errors.Add($"《{name}》为中国区标准赛制禁卡（2026-07-24 生效）。");
            }
        }

        var legend = RequireCard(cardsByNo, legendCardNo, "legendCardNo", errors);
        var champion = RequireCard(cardsByNo, championCardNo, "championCardNo", errors);
        ValidateAdditionalLegends(cardsByNo, mainDeck, additionalLegends, legend, errors);

        if (legend is not null && !string.Equals(legend.CardCategoryName, "传奇", StringComparison.Ordinal))
        {
            errors.Add("传奇牌编号必须指向一张传奇牌。");
        }

        if (champion is not null && !string.Equals(champion.CardCategoryName, "英雄单位", StringComparison.Ordinal))
        {
            errors.Add("英雄牌编号必须指向一张英雄单位牌。");
        }

        if (legend is not null
            && champion is not null
            && !string.Equals(legend.Hero, champion.Hero, StringComparison.Ordinal))
        {
            errors.Add("英雄牌的英雄标签必须与所选传奇一致。");
        }

        if (mainDeck.Count < MinimumMainDeckCount)
        {
            errors.Add($"主牌堆至少需要 {MinimumMainDeckCount} 张牌。");
        }

        if (!mainDeck.Contains(championCardNo, StringComparer.Ordinal))
        {
            errors.Add("主牌堆必须包含 1 张所选英雄牌；该牌开局进入英雄区。");
        }

        if (runeDeck.Count != RuneDeckCount)
        {
            errors.Add($"符文牌堆必须正好包含 {RuneDeckCount} 张符文牌。");
        }

        if (battlefields.Count != BattlefieldCount)
        {
            errors.Add($"战场牌组必须正好包含 {BattlefieldCount} 张战场牌。");
        }

        ValidateMainDeck(cardsByNo, mainDeck, legend, errors);
        ValidateRuneDeck(cardsByNo, runeDeck, legend, errors);
        ValidateBattlefields(cardsByNo, battlefields, legend, errors);

        return errors.Count == 0
            ? OfficialDeckValidationResult.Valid
            : new OfficialDeckValidationResult(false, errors.Distinct(StringComparer.Ordinal).ToArray());
    }

    public static OfficialDecklist Normalize(OfficialDecklist decklist)
    {
        ArgumentNullException.ThrowIfNull(decklist);
        return new OfficialDecklist(
            Normalize(decklist.LegendCardNo),
            Normalize(decklist.ChampionCardNo),
            NormalizeList(decklist.MainDeck),
            NormalizeList(decklist.RuneDeck),
            NormalizeList(decklist.Battlefields),
            NormalizeList(decklist.AdditionalLegendCardNos) is { Count: > 0 } choices ? choices : null);
    }

    private static void ValidateAdditionalLegends(IReadOnlyDictionary<string, OfficialCard> cardsByNo,
        IReadOnlyList<string> mainDeck, IReadOnlyList<string> choices, OfficialCard? startingLegend, List<string> errors)
    {
        var cards = mainDeck.Where(cardsByNo.ContainsKey).Select(no => cardsByNo[no]).ToArray();
        var names = cards.Select(card => card.CardName).ToHashSet(StringComparer.Ordinal);
        var maximum = cards.Select(card => AdditionalLegendSelectionParser.Parse(card.CardEffect))
            .OfType<AdditionalLegendSelectionSpec>().Where(spec => names.Contains(spec.RequiredCardName))
            .Select(spec => spec.MaximumCount).DefaultIfEmpty(0).Max();
        if (choices.Count > maximum) errors.Add($"此卡组最多可额外选择 {maximum} 名传奇。");
        var selectedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var no in choices)
        {
            var card = RequireCard(cardsByNo, no, "additionalLegendCardNos", errors);
            if (card is null) continue;
            if (card.CardCategoryName != "传奇") errors.Add($"额外传奇中的{DeckCardLabel(card)}必须是一张传奇牌。");
            var name = OfficialCardSourceIdentityGroups.DisplayName(card);
            if (!selectedNames.Add(name)) errors.Add("额外选择的传奇必须具有不同的卡牌名称。");
            if (startingLegend is not null && name == OfficialCardSourceIdentityGroups.DisplayName(startingLegend)) errors.Add("额外传奇不能与起始传奇具有相同的卡牌名称。");
        }
    }

    private static void ValidateMainDeck(
        IReadOnlyDictionary<string, OfficialCard> cardsByNo,
        IReadOnlyList<string> mainDeck,
        OfficialCard? legend,
        List<string> errors,
        bool enforceConstructionLimits = true)
    {
        var cards = new List<OfficialCard>();
        foreach (var cardNo in mainDeck)
        {
            var card = RequireCard(cardsByNo, cardNo, "mainDeck", errors);
            if (card is null)
            {
                continue;
            }

            cards.Add(card);
            if (OfficialRuleDomainBehaviorCatalog.IsTokenCard(card))
            {
                errors.Add($"主牌堆中不能使用指示物{DeckCardLabel(card)}。");
            }
            else if (!HasMainDeckCategories(card))
            {
                errors.Add($"主牌堆中的{DeckCardLabel(card)}属于{card.CardCategoryName}，不能放入主牌堆。");
            }

            if (IsExclusive(card)
                && legend is not null
                && !string.Equals(card.Hero, legend.Hero, StringComparison.Ordinal))
            {
                errors.Add($"专属牌{DeckCardLabel(card)}与所选传奇英雄标签不匹配。");
            }

            ValidateLegendTraits(card, legend, $"主牌堆中的{DeckCardLabel(card)}", errors);
        }

        if (enforceConstructionLimits) ValidateCopyLimits(cards, errors);

        if (enforceConstructionLimits && legend is not null)
        {
            var exclusiveCount = cards.Count(card => IsExclusive(card)
                && string.Equals(card.Hero, legend.Hero, StringComparison.Ordinal));
            if (exclusiveCount > MaximumExclusiveCardsForLegend)
            {
                errors.Add($"主牌堆中所选传奇的专属牌最多 {MaximumExclusiveCardsForLegend} 张。");
            }
        }
    }

    private static void ValidateRuneDeck(
        IReadOnlyDictionary<string, OfficialCard> cardsByNo,
        IReadOnlyList<string> runeDeck,
        OfficialCard? legend,
        List<string> errors)
    {
        foreach (var cardNo in runeDeck)
        {
            var card = RequireCard(cardsByNo, cardNo, "runeDeck", errors);
            if (card is null)
            {
                continue;
            }

            if (!string.Equals(card.CardCategoryName, "符文", StringComparison.Ordinal))
            {
                errors.Add($"符文牌堆中的{DeckCardLabel(card)}必须是符文牌。");
            }

            ValidateLegendTraits(card, legend, $"符文牌堆中的{DeckCardLabel(card)}", errors);
        }
    }

    private static void ValidateBattlefields(
        IReadOnlyDictionary<string, OfficialCard> cardsByNo,
        IReadOnlyList<string> battlefields,
        OfficialCard? legend,
        List<string> errors,
        bool allowDuplicates = false)
    {
        var battlefieldCards = new List<OfficialCard>();
        foreach (var cardNo in battlefields)
        {
            var card = RequireCard(cardsByNo, cardNo, "battlefields", errors);
            if (card is null)
            {
                continue;
            }

            battlefieldCards.Add(card);
            if (!string.Equals(card.CardCategoryName, "战场", StringComparison.Ordinal))
            {
                errors.Add($"战场牌组中的{DeckCardLabel(card)}必须是战场牌。");
            }

            ValidateLegendTraits(card, legend, $"战场牌组中的{DeckCardLabel(card)}", errors);
        }

        if (allowDuplicates) return;

        var duplicateBattlefields = battlefieldCards
            .GroupBy(OfficialCardSourceIdentityGroups.DisplayName, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        foreach (var duplicate in duplicateBattlefields)
        {
            errors.Add($"战场牌组不能包含重名战场：{duplicate}。");
        }
    }

    private static void ValidateCopyLimits(IReadOnlyList<OfficialCard> cards, List<string> errors)
    {
        foreach (var group in cards.GroupBy(OfficialCardSourceIdentityGroups.DisplayName, StringComparer.Ordinal))
        {
            if (group.Any(card => card.CardEffect.Contains(
                $"你的卡组中可以包含任意数量名为“{group.Key}”的卡牌", StringComparison.Ordinal))) continue;
            var maxCopies = group.Any(IsUniqueCard) ? 1 : DefaultMaxCopiesByName;
            if (group.Count() > maxCopies)
            {
                errors.Add($"主牌堆包含 {group.Count()} 张《{group.Key}》，上限为 {maxCopies} 张。");
            }
        }
    }

    private static void ValidateLegendTraits(
        OfficialCard card,
        OfficialCard? legend,
        string label,
        List<string> errors)
    {
        if (legend is null)
        {
            return;
        }

        var allowedColors = ColorSet(legend);
        var cardColors = ColorSet(card);
        var illegalColors = cardColors
            .Where(color => !RuneTrait.IsNeutral(color)
                && !allowedColors.Contains(color))
            .ToArray();
        if (illegalColors.Length > 0)
        {
            errors.Add($"{label} 包含所选传奇不支持的特性：{string.Join("、", illegalColors.Select(TraitLabel))}。");
        }
    }

    private static string DeckCardLabel(OfficialCard card) => $"《{OfficialCardSourceIdentityGroups.DisplayName(card)}》";

    private static OfficialCard? RequireCard(
        IReadOnlyDictionary<string, OfficialCard> cardsByNo,
        string cardNo,
        string field,
        List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(cardNo))
        {
            errors.Add($"{FieldLabel(field)}包含空白牌号。");
            return null;
        }

        if (cardsByNo.TryGetValue(cardNo, out var card))
        {
            return card;
        }

        errors.Add($"{FieldLabel(field)}中有未知牌号，请重新选择。");
        return null;
    }

    private static string FieldLabel(string field)
    {
        return field switch
        {
            "legendCardNo" => "传奇牌编号",
            "championCardNo" => "英雄牌编号",
            "mainDeck" => "主牌堆",
            "runeDeck" => "符文牌堆",
            "battlefields" => "战场牌组",
            "additionalLegendCardNos" => "额外传奇牌组",
            _ => "卡组字段"
        };
    }

    private static string TraitLabel(string trait)
    {
        return RuneTrait.Normalize(trait) switch
        {
            RuneTrait.Red => "红色",
            RuneTrait.Green => "绿色",
            RuneTrait.Blue => "蓝色",
            RuneTrait.Yellow => "黄色",
            RuneTrait.Orange => "橙色",
            RuneTrait.Purple => "紫色",
            _ => trait
        };
    }

    private static bool IsExclusive(OfficialCard card)
    {
        return card.CardCategoryNameList.Any(name => name.StartsWith("专属", StringComparison.Ordinal));
    }

    private static bool IsUniqueCard(OfficialCard card)
    {
        return card.CardGroupLimit == 1
            || card.CardEffect.Contains("{{唯我}}", StringComparison.Ordinal);
    }

    private static HashSet<string> ColorSet(OfficialCard card)
    {
        return card.CardColorList
            .Where(color => !string.IsNullOrWhiteSpace(color))
            .Select(color => color.Trim())
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string Normalize(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }

    private static IReadOnlyList<string> NormalizeList(IReadOnlyList<string>? values)
    {
        return (values ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .ToArray();
    }
}
