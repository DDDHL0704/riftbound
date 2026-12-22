namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal static bool RequiresInstructionCostHistory(UnitEventContext? context)
        => context is not null && UnitEventSpecForContext(context)?.Timing == UnitEventTimings.OpponentTurnSpellPlayed;

    internal static string InstructionCostCaptureHash(UnitEventContext context, string source, string controller)
        => MatchStateHasher.HashValue(new { Source = source, Controller = controller, Context = context with { Mode = null } });
}
