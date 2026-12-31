using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class CopiedBattleScoreOpeningTests
{
    [Theory]
    [InlineData("SFD·148/221", false)]
    [InlineData("SFD·148a/221", true)]
    public async Task EachTextObservesTheSameFirstWinOrTheSameDeparture(string draven, bool dies)
    {
        const string song = "SFD·059/221", fieldNo = "OGN·276/298";
        var challenger = dies ? "OGN·049/298" : "OGN·175/298";
        var roles = ("OGN·259/298", "OGN·205/298");
        var game = await Game.Start($"copied-score-{dies}", fieldNo, "OGN·294/298",
            p1Roles: roles, p1MainCards: [draven, draven, draven, song, song, song],
            p2Roles: roles, p2MainCards: [challenger, challenger, challenger],
            seed: Game.EarlyPairsSeed);
        var field = game.Battlefield("P1", fieldNo);
        IEnumerable<string> Hand(string player, string no) =>
            game.State.PlayerZones[player].Hand.Where(id => game.State.CardObjects[id].CardNo == no);
        IEnumerable<string> Runes(string player) => game.State.PlayerZones[player].Base
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard));
        for (var i = 0; i < 34 && (!Hand("P1", draven).Any() || !Hand("P1", song).Any()
            || Hand("P2", challenger).Count() < 2 || Runes("P1").Count() < 12); i++)
            await game.Round();

        var unit = Hand("P1", draven).First();
        var equipment = Hand("P1", song).First();
        var attackers = Hand("P2", challenger).Take(2).ToArray();
        var runes = Runes("P1").ToArray();
        foreach (var rune in runes.Take(10))
            await game.Act("P1", new TapRuneCommand(rune));
        async Task Recycle(string color) => await game.Act("P1", new RecycleRuneCommand(
            Runes("P1").First(id => game.State.CardObjects[id].Tags.Contains("COLOR:" + color))));
        await Recycle("purple");
        await game.Act("P1", new PlayCardCommand(unit, draven, [], Destination: "BASE"));
        await Recycle("green");
        await game.Act("P1", new PlayCardCommand(equipment, song, [], Destination: "BASE"));
        await Recycle("green");
        await game.Act("P1", new AssembleEquipmentCommand(equipment, unit, ["ASSEMBLE_GREEN"]));
        await game.PassResponses();
        Assert.Equal(unit, game.State.CardObjects[equipment].AttachedToObjectId);
        await game.Act("P1", new EndTurnCommand());
        foreach (var attacker in attackers)
        {
            var costs = Runes("P2").Where(id => !game.State.CardObjects[id].IsExhausted)
                .Take(dies ? 5 : 3).Select(id => $"TAP_RUNE:{id}").ToArray();
            await game.Act("P2", new PlayCardCommand(attacker, challenger, [], Destination: "BASE", OptionalCosts: costs));
        }
        await game.Act("P2", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(unit, field);
        await game.Act("P1", new EndTurnCommand());

        // A pair of five-might units kills the defender. Separate three-might
        // attacks give it two wins in the same turn, only the first scores.
        var beneficiary = dies ? "P2" : "P1";
        var score = game.State.PlayerScores.GetValueOrDefault(beneficiary);
        await Fight(dies ? attackers : [attackers[0]]);
        var skills = game.State.TriggerQueue.Where(t => t.SourceObjectId == unit).ToArray();
        Assert.Equal(2, skills.Length);
        var origins = skills.Select(t => dies
            ? Assert.IsType<DravenBattleDeathScoreContext>(t.DravenBattleDeathScore).Origin
            : Assert.IsType<DravenBattleWinScoreContext>(t.DravenBattleWinScore).Origin).ToArray();
        Assert.Single(origins, origin => origin is null);
        Assert.Equal(equipment, Assert.Single(origins.OfType<RuleTextInstanceBinding>()).Equipment.ObjectId);
        Assert.Equal(2, skills.Select(t => t.TriggerId).Distinct().Count());
        await game.RestoreFromJournal();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: skills.Select(t => t.TriggerId).ToArray()));
        if (dies)
        {
            Assert.Contains(unit, game.State.PlayerZones["P1"].Graveyard);
            for (var i = 0; i < 2; i++)
            {
                var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
                await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["P2"]));
            }
        }
        await game.RestoreFromJournal();
        await game.PassResponses();
        Assert.Equal(score + (dies ? 3 : 2), game.State.PlayerScores[beneficiary]); // conquest is separate
        if (!dies)
        {
            await Fight([attackers[1]]);
            await game.PassResponses();
            Assert.Equal(score + 2, game.State.PlayerScores["P1"]);
        }
        await game.Replay();

        async Task Fight(string[] party)
        {
            await game.Act("P2", new MoveUnitCommand(party[0], "BASE", $"BATTLEFIELD:{field}", SourceObjectIds: party));
            while (game.State.FocusPlayerId is { } focus)
                await game.Act(focus, new PassFocusCommand());
            var battle = game.State.BattleState;
            await game.Act("P2", new DeclareBattleCommand(field, battle.AttackerObjectIds, battle.DefenderObjectIds,
                ["COMBAT_ASSIGNMENT"]));
            while (game.State.Seats.Keys.Select(game.PromptFor)
                .SingleOrDefault(p => p.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } prompt)
                await game.Act(prompt.PlayerId, new AssignCombatDamageCommand(battle.BattleId!, field,
                    CombatTestDriver.Assignments(prompt)));
        }
    }
}
