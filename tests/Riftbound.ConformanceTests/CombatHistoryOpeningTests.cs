using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class CombatHistoryOpeningTests
{
    [Theory]
    [InlineData("SFD·110/221")]
    [InlineData("SFD·110a/221")]
    public async Task FioraDoublesAgainInASecondBattleOfTheSameTurn(string fiora)
    {
        const string challenger = "OGN·175/298";
        var roles = ("OGN·267/298", "OGN·162/298");
        var game = await Game.Start("two-battles", "OGN·276/298", "OGN·294/298",
            p1Roles: roles, p1MainCards: [fiora, fiora, fiora],
            p2Roles: roles, p2MainCards: [challenger, challenger, challenger],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: Game.EarlyPairsSeed);
        IEnumerable<string> Hand(string player, string no) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == no);
        CardObjectState[] Ready(string player) => game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var turn = 0; turn < 34 && (Ready("P1").Length < 12 || !Hand("P1", fiora).Any()
            || Hand("P2", challenger).Count() < 2); turn++)
            await game.Round();

        var defender = Hand("P1", fiora).First();
        var attackers = Hand("P2", challenger).Take(2).ToArray();
        var field = game.Battlefield("P1", "OGN·276/298");
        var orange = Ready("P1").First(r => r.Tags.Contains($"COLOR:{RuneTrait.Orange}"));
        var taps = Ready("P1").Except([orange]).Take(3).Select(c => $"TAP_RUNE:{c.ObjectId}");
        await game.Act("P1", new PlayCardCommand(defender, fiora, [], Destination: "BASE",
            OptionalCosts: [.. taps, $"RECYCLE_RUNE:{orange.ObjectId}"]));
        await game.Act("P1", new EndTurnCommand());
        foreach (var attacker in attackers)
            await game.Act("P2", new PlayCardCommand(attacker, challenger, [], Destination: "BASE",
                OptionalCosts: Ready("P2").Take(3).Select(c => $"TAP_RUNE:{c.ObjectId}").ToArray()));
        await game.Act("P2", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(defender, field);
        await game.Act("P1", new EndTurnCommand());

        var turnNumber = game.State.TurnNumber;
        foreach (var attacker in attackers)
        {
            Assert.Equal(turnNumber, game.State.TurnNumber);
            await game.Act("P2", new MoveUnitCommand(attacker, "BASE", $"BATTLEFIELD:{field}"));
            Assert.Equal(defender, Assert.Single(game.State.StackItems).SourceObjectId);
            await game.PassResponses();
            Assert.Equal(6, game.State.CardObjects[defender].Power);
            await game.RestoreFromJournal();
            while (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
            var battle = game.State.BattleState;
            await game.Act("P2", new DeclareBattleCommand(field, battle.AttackerObjectIds, battle.DefenderObjectIds,
                ["COMBAT_ASSIGNMENT"]));
            while (game.State.Seats.Keys.Select(game.PromptFor)
                .SingleOrDefault(p => p.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } prompt)
                await game.Act(prompt.PlayerId, new AssignCombatDamageCommand(battle.BattleId!, field,
                    CombatTestDriver.Assignments(prompt)));
            await game.PassResponses();
            Assert.Contains(attacker, game.State.PlayerZones["P2"].Graveyard);
            Assert.Contains(defender, game.State.PlayerZones["P1"].Battlefields);
            Assert.Equal(3, game.State.CardObjects[defender].Power);
            Assert.Empty(game.State.CardObjects[defender].UntilEndOfTurnPowerModifiers);
        }
        await game.Replay();
    }
}
