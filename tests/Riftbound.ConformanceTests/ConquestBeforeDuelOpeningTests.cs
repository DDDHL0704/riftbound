using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ConquestBeforeDuelOpeningTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConquestDrawMustFinishBeforeTheOtherBattleCanDefend(bool playMap)
    {
        const string sergeant = "OGN·219/298", wind = "OGN·173/298", teemo = "OGN·121/298";
        const string map = "UNL-085/219", study = "OGN·083/298";
        // A second Teemo is on top and a Map is sixth. Drawing first changes the damage by one.
        var game = await Game.Start("conquest-before-defend", "OGN·276/298", "OGN·297/298",
            p1Roles: ("VEN·155", "VEN·113"), p1MainCards: [sergeant, sergeant, sergeant, wind, wind, wind],
            p2Roles: ("RAD·151/167", "RAD·138/167"),
            p2MainCards: [teemo, teemo, teemo, map, map, map, study, study, study, sergeant, sergeant, sergeant],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(), seed: 53061);
        for (var round = 0; round < 3; round++) await game.Round();
        var first = game.Battlefield("P1", "OGN·276/298");
        var second = game.Battlefield("P2", "OGN·297/298");
        var conqueror = await Play("P1", sergeant, 4);
        var attacker = await Play("P1", sergeant, 4);
        await game.Act("P1", new EndTurnCommand());
        var defender = await Play("P2", teemo, 2, RuneTrait.Blue);
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(defender, second, "P2");
        if (playMap) await Play("P2", map, 2);
        await game.Act("P2", new EndTurnCommand());

        var deck = game.State.PlayerZones["P2"].MainDeck.Take(6).ToArray();
        Assert.Equal(teemo, game.State.CardObjects[deck[0]].CardNo);
        Assert.Equal(map, game.State.CardObjects[deck[5]].CardNo);
        await game.Act("P1", new MoveUnitCommand(conqueror, "BASE", $"BATTLEFIELD:{first}"));
        await Play("P1", wind, 2, RuneTrait.Purple, attacker, $"BATTLEFIELD:{second}");
        await game.PassResponses();
        Assert.Equal(first, game.State.SpellDuelState.BattlefieldObjectId);
        while (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        if (playMap)
        {
            Assert.False(game.State.SpellDuelState.IsActive);
            Assert.False(game.State.BattleState.IsActive);
            Assert.Null(game.State.PendingCardChoice);
            Assert.Empty(game.State.TriggerQueue);
            Assert.Equal(map, Assert.Single(game.State.StackItems).CardNo);
            Assert.Equal(deck[0], game.State.PlayerZones["P2"].MainDeck.First());
            await game.RestoreFromJournal();
            // Resolve just the draw. Teemo now waits for its target on the new chain.
            await game.Act("P2", new PassPriorityCommand());
            await game.Act("P1", new PassPriorityCommand());
            Assert.Contains(deck[0], game.State.PlayerZones["P2"].Hand);
        }

        Assert.Equal(second, game.State.SpellDuelState.BattlefieldObjectId);
        Assert.Equal(defender, Assert.Single(game.State.StackItems).SourceObjectId);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("P2", choice.PlayerId);
        Assert.Equal(attacker, Assert.Single(choice.LegalObjectIds));
        await game.Act("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [attacker]));
        await game.PassResponses();
        var shown = Assert.Single(game.Events, e => e.Kind == "MAIN_DECK_CARDS_REVEALED"
            && Equals(e.Payload["sourceObjectId"], defender));
        Assert.Equal(deck.Skip(playMap ? 1 : 0).Take(5), Assert.IsAssignableFrom<IEnumerable<string>>(shown.Payload["cardIds"]));
        Assert.Equal(playMap ? 1 : 2, game.State.CardObjects[attacker].Damage);
        await game.Replay();

        async Task<string> Play(string player, string no, int mana, string? trait = null, string? target = null,
            string destination = "BASE")
        {
            var id = game.State.PlayerZones[player].Hand.First(id => game.State.CardObjects[id].CardNo == no);
            var runes = game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
                .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
            var power = trait is null ? null : runes.First(r => r.Tags.Contains($"COLOR:{trait}"));
            var costs = runes.Where(r => r != power).Take(mana).Select(r => $"TAP_RUNE:{r.ObjectId}").ToList();
            if (power is not null) costs.Add($"RECYCLE_RUNE:{power.ObjectId}");
            await game.Act(player, new PlayCardCommand(id, no, target is null ? [] : [target],
                Destination: destination, OptionalCosts: costs.ToArray()));
            return id;
        }
    }
}
