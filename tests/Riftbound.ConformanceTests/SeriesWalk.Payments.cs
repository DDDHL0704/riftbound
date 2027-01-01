using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.ConformanceTests;

public sealed partial class SeriesWalk
{
    // Observe the exact proposal before resolution. A trial is never journalled
    // or substituted for the command that will be submitted to the live room.
    public Func<MatchState, ActionPromptDto, GameCommand, PlayCostQuoteDto?, Action<ResolutionResult>>? InspectPayment { get; init; }

    private async ValueTask<Action<ResolutionResult>?> WatchPayment(GameCommand command, string player,
        ActionPromptDto? prompt = null, PlayCostQuoteDto? quote = null)
    {
        if (InspectPayment == null || command is not (PlayCardCommand or PayCostCommand or ActivateAbilityCommand
            or LegendActCommand or AssembleEquipmentCommand or HideCardCommand or RefusePlayPaymentCommand
            or TapRuneCommand or RecycleRuneCommand)) return null;
        prompt ??= run.Live.PromptFor(player);
        if (command is PlayCardCommand play && quote == null && prompt.PromptId is { } id && prompt.SnapshotTick is long tick)
            quote = await run.Live.PreviewPlayCardAsync(player, new($"pay-{game}-{step}", id, tick, play), default);
        return InspectPayment(State, prompt, command, quote);
    }

    private async Task<ResolutionResult> ProbePayment(CoreRuleEngine engine, MatchState state, ActionPromptDto prompt,
        GameCommand command, string intent, PlayCostQuoteDto? quote = null)
    {
        var check = await WatchPayment(command, prompt.PlayerId, prompt, quote);
        var result = await engine.ResolveAsync(state, new(intent, prompt.PlayerId, command.CmdType), command, default);
        check?.Invoke(result);
        return result;
    }
}
