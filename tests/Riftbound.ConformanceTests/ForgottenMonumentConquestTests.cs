using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.OfficialGraveyardRecastTests;

namespace Riftbound.ConformanceTests;

// 遗忘丰碑（勘误）：「每名玩家在各自的第三回合开始前，无法从此处得分。」 CN 470.3, 471.1: scoring there is
// the conquest itself, so before that turn a player only takes control and no conquest skill triggers.
public sealed class ForgottenMonumentConquestTests
{
    private const string Monument = "SFD·209/221";

    // Game turn 3 is P1's second turn, game turn 5 is P1's third.
    [Theory]
    [InlineData(3, false)] [InlineData(5, true)]
    public async Task TakingItInASpellDuelIsAConquestOnlyFromTheThirdTurn(int turn, bool conquers)
    {
        var state = ConquestLifecycleRegressionTests.State(Monument, 0);
        // The keyword tag is what playing the unit leaves on it.
        var hunter = OfficialGarenConquestBattlefieldCountTests.Printed("UNIT", "UNL-100/219", "P1");
        state = state with { TurnNumber = turn, CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["UNIT"] = hunter with { ControllerId = "P1", Tags = [..hunter.Tags, "狩猎3"] } } };
        var result = await ConquestLifecycleRegressionTests.Conquer(state);
        AssertTaken(result, conquers); Restore(result.State);
        while (result.State.StackItems.Count > 0) result = await Top(result.State);
        Assert.Equal(conquers ? 3 : 0, result.State.PlayerExperience.GetValueOrDefault("P1"));
        Restore(result.State);
    }

    [Theory]
    [InlineData(3, false)] [InlineData(5, true)]
    public async Task TakingItInACombatIsAConquestOnlyFromTheThirdTurn(int turn, bool conquers)
    {
        var state = OfficialLegendConquestTests.CombatPosition();
        state = state with { TurnNumber = turn, CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["BF"] = state.CardObjects["BF"] with { CardNo = Monument } } };
        var result = await OfficialLegendConquestTests.CombatConquer(state);
        AssertTaken(result, conquers);
        // 皮城执法官：「当你征服一处战场时……」
        Assert.Equal(conquers, result.State.PendingCardChoice is not null);
        Assert.False(result.State.CardObjects["LEGEND"].IsExhausted);
        Restore(result.State);
    }

    private static void AssertTaken(ResolutionResult result, bool conquers)
    {
        Assert.Equal("P1", result.State.BattlefieldStates["BF"].ControllerId);
        Assert.Equal(conquers ? 1 : 0, result.Events.Count(e => e.Kind == "BATTLEFIELD_CONQUERED"));
        Assert.Equal(conquers ? 0 : 1, result.Events.Count(e => e.Kind == "BATTLEFIELD_SCORE_PREVENTED"));
        Assert.Equal(conquers ? 1 : 0, result.State.PlayerScores.GetValueOrDefault("P1"));
    }
}
