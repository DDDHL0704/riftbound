using Riftbound.CardCatalog;

namespace Riftbound.Engine;

// A real card remains identifiable outside play. Recreate its printed form so
// damage, control, attachments and temporary effects do not survive CN 124.1.
internal static class PrintedCardFactory
{
    private static readonly Lazy<IReadOnlyDictionary<string, OfficialCard>> Cards = new(() =>
    {
        // Admitted runtime prints take precedence over metadata-only reviewed
        // sources, as they do for printed resource costs. Gallery ids and
        // product metadata can differ between official snapshots.
        return OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult().Cards
            .Concat(ScopedOfficialCardSources.GetPhysicalPrints())
            .Concat(RadiantCardSources.GetReviewedPhysicalPrints())
            .Concat(ReviewedRuneCardSources.GetPhysicalPrints())
            .Concat(ReviewedResourceLegendSources.GetPhysicalPrints())
            .Append(SealedDeckRules.BlankBattlefield)
            .DistinctBy(card => card.CardNo, StringComparer.Ordinal)
            .ToDictionary(card => card.CardNo, StringComparer.Ordinal);
    });

    internal static bool TryRestoreOutsidePlay(CardObjectState previous, string owner, out CardObjectState restored)
    {
        restored = previous;
        if (string.IsNullOrWhiteSpace(previous.CardNo) || TokenObjectRules.IsToken(previous)) return false;
        if (!Cards.Value.TryGetValue(previous.CardNo, out var card))
        {
            if (PreviewCardScope.ForCard(previous.CardNo) is not { } preview) return false;
            card = preview.Print;
        }
        restored = Create(previous.ObjectId, owner, card);
        return true;
    }

    internal static bool TryCreate(string objectId, string playerId, string? cardNo, out CardObjectState card)
    {
        card = new();
        if (cardNo is null || !Cards.Value.TryGetValue(cardNo, out var definition)) return false;
        card = Create(objectId, playerId, definition);
        return true;
    }

    internal static IReadOnlyList<string> PrintedTags(string? cardNo)
        => cardNo is not null && Cards.Value.TryGetValue(cardNo, out var card) ? OfficialCardTags(card)
            : PreviewCardScope.ForCard(cardNo) is { } preview ? OfficialCardTags(preview.Print) : [];

    internal static CardObjectState Create(string objectId, string playerId, OfficialCard card)
    {
        return new CardObjectState(
            objectId,
            power: Math.Max(0, card.Power ?? 0),
            tags: OfficialCardTags(card),
            manaCost: Math.Max(0, card.Energy ?? 0),
            cardNo: card.CardNo,
            ownerId: playerId,
            controllerId: card.CardCategoryName == "战场" ? null : playerId);
    }

    private static IReadOnlyList<string> OfficialCardTags(OfficialCard card)
    {
        var tags = new List<string>();
        if (card.CardCategoryNameList.Any(name => name.Contains("单位", StringComparison.Ordinal)))
        {
            tags.Add(CardObjectTags.UnitCard);
        }
        if (card.CardCategoryNameList.Any(name => name.Contains("装备", StringComparison.Ordinal)))
        {
            tags.Add(CardObjectTags.EquipmentCard);
        }
        if (card.CardCategoryNameList.Any(name => name.Contains("法术", StringComparison.Ordinal)))
        {
            tags.Add(CardObjectTags.SpellCard);
        }
        if (card.CardCategoryNameList.Contains("符文", StringComparer.Ordinal))
        {
            tags.Add(CardObjectTags.RuneCard);
        }
        if (card.CardCategoryNameList.Contains("传奇", StringComparer.Ordinal))
        {
            tags.Add("CARD_TYPE:LEGEND");
        }
        if (card.CardCategoryNameList.Contains("战场", StringComparer.Ordinal))
        {
            tags.Add("CARD_TYPE:BATTLEFIELD");
        }

        if (OfficialArmamentCatalog.Find(card.CardNo) is not null) tags.Add(CardEquipmentKeywordNames.Weapon);

        if (!string.IsNullOrWhiteSpace(card.CardCategoryName))
        {
            tags.Add($"CARD_CATEGORY:{card.CardCategoryName.Trim()}");
        }

        if (string.Equals(card.CardCategoryName, "英雄单位", StringComparison.Ordinal))
        {
            tags.Add("CARD_TYPE:HERO");
        }

        if (!string.IsNullOrWhiteSpace(card.Hero))
        {
            tags.Add($"HERO:{card.Hero}");
        }

        tags.AddRange(card.CardColorList
            .Where(color => !string.IsNullOrWhiteSpace(color))
            .Select(color => $"COLOR:{color.Trim()}"));
        tags.AddRange(card.Tag.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return tags.Distinct(StringComparer.Ordinal).ToArray();
    }

}
