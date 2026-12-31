using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class StandbyHistoryOpeningTests
{
    private const string Monk = "OGN·167/298", Ally = "OGN·175/298", Cub = "OGN·135/298", Study = "OGN·083/298";

    [Theory]
    [InlineData("RAD·153/167", false)]
    [InlineData("RAD·175/167", false)]
    [InlineData("RAD·175*/167", true)]
    public async Task HidingDoesNotPlayAndOnlyTheLegendIsLimitedAcrossTwoReveals(string legend, bool opponentTurn)
    {
        var game = await Game.Start("hidden-history", "OGN·276/298", "OGN·297/298", p1Roles: (legend, "RAD·109/167"),
            p1MainCards: [Monk, Monk, Monk, Ally, Ally, Ally, Cub, Cub, Cub], p2Roles: ("UNL-189/219", "UNL-082/219"),
            p2MainCards: [Study, Study, Study], catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: Game.EarlyPairsSeed);
        IEnumerable<string> Hand(string player, string no) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == no);
        IEnumerable<string> Runes(string player) => game.State.PlayerZones[player].Base
            .Where(id => !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard));
        string[] Pay(string player, int mana) => Runes(player).Take(mana).Select(id => $"TAP_RUNE:{id}").ToArray();
        for (var i = 0; i < 34 && (Runes("P1").Count() < 12 || !Hand("P1", Monk).Any() || !Hand("P1", Ally).Any()
            || Hand("P1", Cub).Count() < 2 || !Hand("P2", Study).Any()); i++)
            await game.Round();

        var monk = Hand("P1", Monk).First();
        var ally = Hand("P1", Ally).First();
        await game.Act("P1", new PlayCardCommand(monk, Monk, [], Destination: "BASE", OptionalCosts: Pay("P1", 4)));
        await game.Act("P1", new PlayCardCommand(ally, Ally, [], Destination: "BASE", OptionalCosts: Pay("P1", 3)));
        await game.Round();
        var home = game.Battlefield("P1", "OGN·276/298");
        var away = game.Battlefield("P2", "OGN·297/298");
        await game.MoveToUncontrolledBattlefield(monk, home);
        await game.MoveToUncontrolledBattlefield(ally, away);
        var hidden = Hand("P1", Cub).Take(2).ToArray();
        string[] destinations = ["BATTLEFIELD:" + home, "BATTLEFIELD:" + away];
        for (var i = 0; i < 2; i++)
            await game.Act("P1", new HideCardCommand(hidden[i], Cub, destinations[i], ["STANDBY_A", "RECYCLE_RUNE:" + Runes("P1").First()]));
        await game.RestoreFromJournal();
        Assert.Empty(game.State.CardPlays.Finalized);
        Assert.Empty(game.State.CardPlays.Resolved);
        Assert.DoesNotContain(Cub, JsonSerializer.Serialize(game.SnapshotFor("P2")));
        Assert.Equal(4, game.State.CardObjects[monk].Power);
        await game.Act("P1", new EndTurnCommand());
        if (opponentTurn)
        {
            await game.Act("P2", new PlayCardCommand(Hand("P2", Study).First(), Study, [], OptionalCosts: Pay("P2", 4)));
            await game.Act("P2", new PassPriorityCommand());
        }
        else await game.Act("P2", new EndTurnCommand());

        var initial = game.State.PlayerZones["P1"].Hand.Count;
        var discarded = 0;
        for (var i = 0; i < (opponentTurn ? 1 : 2); i++)
        {
            var mode = opponentTurn ? "STANDBY_REACTION" : "STANDBY_REVEAL";
            await game.Act("P1", new RevealCardCommand(hidden[i], Cub, [], mode, ["STANDBY_REVEAL_0"], destinations[i]));
            await Settle();
            Assert.Equal(i + 1, game.State.CardPlays.Resolved.Count(p => p.PlayerId == "P1"));
            Assert.Equal(4 + (i + 1) * 2, game.State.CardObjects[monk].Power);
            Assert.Equal(initial + (opponentTurn ? 0 : 1), game.State.PlayerZones["P1"].Hand.Count);
            Assert.Equal(opponentTurn ? 1 : 2, game.State.DrawLedger.Counts["P1"]);
            Assert.Equal(opponentTurn ? 1 : 0, discarded);
            await game.RestoreFromJournal();
        }
        await game.Replay();

        async Task Settle()
        {
            for (var step = 0; step < 32; step++)
            {
                if (game.State.PendingHandChoice is { } choice)
                {
                    Assert.True(opponentTurn);
                    Assert.Equal(1, choice.RequiredCount);
                    await game.Act("P1", new ChooseHandCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [choice.LegalObjectIds[0]]));
                    discarded++;
                }
                else if (game.State.PriorityPlayerId is { } priority)
                    await game.Act(priority, new PassPriorityCommand());
                else if (game.PromptFor("P1").EnabledActions().Contains(CommandTypes.OrderTriggers))
                {
                    var option = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.OrderTriggers);
                    var ids = JsonSerializer.SerializeToElement(option.Metadata).GetProperty("orderedTriggerIds")
                        .EnumerateArray().Select(t => t.GetString()!).ToArray();
                    await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
                }
                else
                {
                    Assert.Empty(game.State.StackItems);
                    Assert.Empty(game.State.TriggerQueue);
                    return;
                }
            }
            throw new InvalidOperationException("Unresolved standby triggers.");
        }
    }
}
