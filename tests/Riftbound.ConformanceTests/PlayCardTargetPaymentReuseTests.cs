using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class PlayCardTargetPaymentReuseTests
{
    // Switcheroo still lists ordered pairs. Bellows Breath uses the location picker.
    private const string Switcheroo = "SFD·145/221";

    [Theory]
    [InlineData(3, 1, 6)]
    [InlineData(12, 14, 500)]
    public void OrdinaryTargetCombinationsQuoteOnce(int targets, int turn, long tick)
    {
        var state = GroupedTargetTests.Group(targets) with { TurnNumber = turn, Tick = tick };
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(Switcheroo, out var spell));

        var calls = 0;
        var selections = ActionPromptBuilder.PlayCardLegalTargetSelections(state, "P1", spell, null,
            (_, ward) =>
            {
                calls++;
                Assert.Equal(0, ward);
                return true;
            });

        Assert.Equal(1, calls);
        Assert.Contains(selections, selection => selection.SequenceEqual(["D", "D2"]));
        Assert.True(selections.Count >= targets * (targets - 1));
    }

    [Fact]
    public void DifferentSpellshieldTaxesAreQuotedIndependently()
    {
        var state = GroupedTargetTests.Group(8) with { TurnNumber = 14, Tick = 500 };
        var cards = new Dictionary<string, CardObjectState>(state.CardObjects)
        {
            ["D"] = state.CardObjects["D"] with { Tags = [CardObjectTags.UnitCard, CardObjectTags.Spellshield] }
        };
        state = state with { CardObjects = cards };
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(Switcheroo, out var spell));

        var quotedTaxes = new List<int>();
        var selections = ActionPromptBuilder.PlayCardLegalTargetSelections(state, "P1", spell, null,
            (_, ward) =>
            {
                quotedTaxes.Add(ward);
                return ward == 0;
            });

        Assert.Equal(2, quotedTaxes.Count);
        Assert.Contains(0, quotedTaxes);
        Assert.Contains(quotedTaxes, ward => ward > 0);
        Assert.Contains(selections, selection => selection.SequenceEqual(["D2", "D3"]));
        Assert.DoesNotContain(selections, selection => selection.Contains("D"));
    }

    [Fact]
    public void EachCandidateIsCheckedAtMostOnceEvenWhenEveryPairIsLegal()
    {
        var state = GroupedTargetTests.Group(8) with { TurnNumber = 14, Tick = 500 };
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(Switcheroo, out var spell));
        spell = spell with { TargetTraitsManaReductionTags = CardObjectTags.UnitCard };
        var seen = new List<IReadOnlyList<string>>();

        var selections = ActionPromptBuilder.PlayCardLegalTargetSelections(state, "P1", spell, null,
            (targets, _) =>
            {
                seen.Add(targets);
                return true;
            });

        Assert.Contains(seen, targets => targets.Contains("D"));
        Assert.Contains(seen, targets => !targets.Contains("D"));
        Assert.All(seen, candidate => Assert.Single(candidate));
        Assert.Equal(selections.SelectMany(pair => pair).Distinct().Order(), seen.Select(candidate => candidate.Single()).Order());
        Assert.True(selections.Count > seen.Count);
    }
}
