using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
namespace Riftbound.ConformanceTests;

internal static class RecastTestDriver
{
    // CN 383.3.a, 383.3.b and 355.10.a: the graveyard card, then the unit recycled to pay for it, are named
    // while the skill is being confirmed, before either player can respond.
    internal static async Task<ResolutionResult> Confirm(ResolutionResult result, params string[] ids)
    {
        var events = result.Events.ToList();
        foreach (var id in ids)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(result.State.PendingCardChoice);
            Assert.Contains(choice.ChoiceWindow, new[] { "TRIGGER_CONFIRMATION", "TRIGGER_COST_CONFIRMATION" });
            Assert.Null(result.State.PriorityPlayerId); OfficialGraveyardRecastTests.Restore(result.State);
            result = await OfficialGraveyardRecastTests.Act(result.State, choice.PlayerId,
                new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
            events.AddRange(result.Events);
        }
        return result with { Events=events };
    }
    internal static async Task<ResolutionResult> Open(ResolutionResult result, params string[] ids)
    {
        var events = result.Events.ToList();
        for (var i=0; i<12 && result.State.PendingEffectPlay is null; i++)
        {
            Assert.NotEmpty(result.State.StackItems);
            result = result.State.PendingCardChoice is null ? await OfficialGraveyardRecastTests.Top(result.State)
                : await Confirm(result with { Events=[] }, ids);
            events.AddRange(result.Events);
        }
        Assert.NotNull(result.State.PendingEffectPlay);
        return result with { Events=events };
    }
    internal static async Task<ResolutionResult> Complete(ResolutionResult result, string source, string[] targets)
    {
        result = await Open(result, source); var events=result.Events.ToList();
        result = await OfficialGraveyardRecastTests.Act(result.State, result.State.PendingEffectPlay!.PlayerId,
            new PlayCardCommand(source,result.State.CardObjects[source].CardNo!,targets));
        events.AddRange(result.Events);
        for(var i=0;i<12 && result.State.StackItems.Count>0;i++)
        {
            result = await OfficialTokenReplacementTests.ConfirmBaseTokenLocations(
                await OfficialGraveyardRecastTests.Top(result.State));
            events.AddRange(result.Events);
            if(result.State.PendingCardChoice is { } choice)
            {
                result=await OfficialGraveyardRecastTests.Act(result.State,choice.PlayerId,new ChooseCardsCommand(choice.ChoiceId,choice.ChoiceWindow,[]));events.AddRange(result.Events);
            }
        }
        Assert.Empty(result.State.StackItems);
        return result with {Events=events};
    }
}
