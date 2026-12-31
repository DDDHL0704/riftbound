using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class TriggerOrderSummaryTests
{
    private const string CrystalhandHunter = "UNL-094/219";

    [Fact]
    public void UnitCreationAndHuntTriggersUseReadableSharedSummaries()
    {
        var createUnit = new TriggerQueueItemState("unit-trigger-id", "P1", "HUNTER",
            "SOURCE_PLAY_OR_SCORE_UNIT_TOKEN", "BATTLEFIELD_HELD")
        {
            SourceCardNo = CrystalhandHunter,
            SourceUnitTokens = new(CrystalhandHunter, new("HUNTER", 0), "P1", 1, 0, "HOLD", "OTHER")
        };
        var hunt = new TriggerQueueItemState("experience-trigger-id", "P1", "HUNTER",
            "HOLD_EXPERIENCE", "BATTLEFIELD_HELD")
        {
            SourceCardNo = CrystalhandHunter,
            HeldContext = new(CrystalhandHunter, "OTHER", "EXPERIENCE", 1)
        };
        var state = Position() with { TriggerQueue = [createUnit, hunt] };

        Assert.Equal("打出随从", ResolutionResult.OrderTriggerSummary(state, createUnit, "P1"));
        Assert.Equal("获得 1 经验", ResolutionResult.OrderTriggerSummary(state, hunt, "P1"));
        var choices = new List<Riftbound.Contracts.ActionPromptChoiceDto>();
        Assert.Equal(["打出随从", "获得 1 经验"], ResolutionResult.OrderTriggerViews(state, "P1", choices)
            .Select(row => (string)row["summary"]!).ToArray());
        Assert.Equal(["打出随从", "获得 1 经验"], choices
            .Select(choice => choice.Label).ToArray());
    }

    [Fact]
    public void TriggerWithoutReadableSummaryShowsOnlyItsPublicCardName()
    {
        var trigger = new TriggerQueueItemState("private-trigger-sequence-identifier", "P1", "HUNTER",
            "INTERNAL_EFFECT_CODE", "BATTLEFIELD_HELD")
        {
            SourceCardNo = CrystalhandHunter
        };

        var summary = ResolutionResult.OrderTriggerSummary(Position(), trigger, "P1");

        Assert.Equal("晶手猎人", summary);
        Assert.DoesNotContain("INTERNAL_EFFECT_CODE", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("private-trigger-sequence-identifier", summary, StringComparison.Ordinal);
    }

    private static MatchState Position()
        => RadGearTestPosition.Put(RadGearTestPosition.Create(), "HUNTER", CrystalhandHunter,
            "P1", "BATTLEFIELD", "OTHER");
}
