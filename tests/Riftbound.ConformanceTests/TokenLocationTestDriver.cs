using Riftbound.Contracts;
using Riftbound.Engine;
using FlowDriver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using StandbyDriver = Riftbound.ConformanceTests.StandbyDefendObserverTests.Driver;

namespace Riftbound.ConformanceTests;

internal static class TokenLocationTestDriver
{
    internal static async Task PlaceTokensInBase(this FlowDriver game)
    {
        while (game.State.PendingRuleChoice is { Request.Kind: "TOKEN_PLAY_LOCATION" } choice)
            await game.Act(choice.Request.PlayerId, new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["BASE"]));
    }

    internal static async Task PlaceTokensInBase(this StandbyDriver game)
    {
        while (game.State.PendingRuleChoice is { Request.Kind: "TOKEN_PLAY_LOCATION" } choice)
            await game.Act(choice.Request.PlayerId, new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["BASE"]));
    }
}
