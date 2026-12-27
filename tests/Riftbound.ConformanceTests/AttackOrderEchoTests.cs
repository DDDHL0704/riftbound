using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// 指令：攻击 and 炫音返场: looking at the deck is one of several printed effects, so each execution may look or do
// something else (CN 820.2.a). The Echo is the one 预时之门 gives; the driver recovers after every command.
public sealed class AttackOrderEchoTests
{
    private const string Card = "RAD·033/167";
    private const string Encore = "RAD·152/167";
    private const string Move = "MOVE_DEPLOYED_EQUIPMENT";
    private const string Look = "LOOK_EQUIPMENT";
    private const string Sword = "SFD·022/221";

    private static MatchState Position(string card = Card)
    {
        var state = Put(Put(Create(), "SPELL", card, "P1", "HAND"), "GATE", "SFD·078/221", "P1", "BASE");
        state = Put(state, "GUARD", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "MIRROR", RebuttalRulesTests.Card, "P2", "HAND");
        state = Put(Put(state, "FLAG", "RAD·002/167", "P1", "BASE"), "PORTAL", "RAD·087/167", "P1", "BASE");
        state = Put(state, "THEIRS", "RAD·002/167", "P2", "BASE");
        var cards = state.CardObjects.ToDictionary();
        foreach (var id in new[] { "FLAG", "PORTAL", "THEIRS" })
            cards[id] = cards[id] with { Tags = [..cards[id].Tags, CardEquipmentKeywordNames.Deploy] };
        foreach (var id in new[] { "P1-D1", "P1-D2", "P2-D1" })
            cards[id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, Sword, id[..2]) with { ControllerId = id[..2] };
        return state with { CardObjects = cards };
    }

    private static async Task<Driver> Open(MatchState state)
    {
        var game = new Driver(state);
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        return game;
    }

    private static PlayCardCommand Cast(string mode, string equipment = "FLAG")
        => mode == Move ? new("SPELL", Card, [equipment, "BF"], Move, Destination: "BATTLEFIELD:BF") : new("SPELL", Card, [], Look);
    private static SpellRepeatChoice Repeat(string mode)
        => mode == Move ? new(Move, ["PORTAL", "BF"], Destination: "BATTLEFIELD:BF") : new(Look, [], Destination: "");

    private static string? Field(Driver game, string id) => game.State.ObjectLocations[id].BattlefieldObjectId;

    private static async Task Take(Driver game, string player, string id)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(("DECK_EFFECT", player), (choice.ChoiceWindow, choice.PlayerId));
        Assert.All(game.State.PlayerZones.Values, zones => Assert.DoesNotContain("SPELL", zones.Graveyard));
        await game.Act(player, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
        Assert.Contains(id, game.State.PlayerZones[player].Hand);
    }

    private static Task Decide(Driver game, string option)
    {
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        return game.Act(request.PlayerId, new PayCostCommand(request.Id, "RULE_REPLACEMENT", [option]));
    }

    private static async Task Finished(Driver game)
    {
        Assert.Empty(game.State.StackItems);
        Assert.Null(game.State.PendingCardChoice);
        Assert.Single(game.State.PlayerZones["P1"].Graveyard, id => id == "SPELL");
        Assert.Single(game.State.CardPlays.Resolved, play => play.Source.ObjectId == "SPELL");
        await game.Replay();
    }

    [Theory]
    [InlineData(Move, Look)]
    [InlineData(Look, Move)]
    [InlineData(Look, Look)]
    public async Task EachExecutionMovesOrLooksAsItWasDeclared(string first, string second)
    {
        var game = await Open(Position());
        var rows = CommonCostTests.Requirements(game, CommandTypes.PlayCard).Where(row => Equals(row["sourceObjectId"], "SPELL")).ToArray();
        Assert.Equal([Look, Move], rows.Select(row => (string)row["mode"]!).Order());
        Assert.All(rows, row => Assert.Equal(["ECHO"], Assert.IsAssignableFrom<IReadOnlyList<string>>(row["repeatCostChoiceIds"])));

        await game.PlayQuoted("P1", Cast(first) with { OptionalCosts = ["ECHO"], RepeatChoices = [Repeat(second)] });
        await game.Top();
        if (first == Look)
        {
            Assert.Null(Field(game, "PORTAL")); // The second execution has not started.
            await Take(game, "P1", "P1-D1");
        }
        if (second == Look)
        {
            Assert.Equal(first == Move ? "BF" : null, Field(game, "FLAG"));
            await Take(game, "P1", "P1-D2");
        }
        Assert.Equal(first == Move ? "BF" : null, Field(game, "FLAG"));
        Assert.Equal(second == Move ? "BF" : null, Field(game, "PORTAL"));
        var completed = game.Events().Where(e => e.Event.Kind == "SPELL_EXECUTION_COMPLETED").ToArray();
        Assert.Equal(2, completed.Length);
        var looks = new[] { first, second }.Select((mode, index) => (mode, index)).Where(x => x.mode == Look).Select(x => x.index).ToArray();
        foreach (var kind in new[] { "CARD_REVEALED", "CARD_DRAWN" })
        {
            var actions = game.Events().Where(e => e.Event.Kind == kind).ToArray();
            Assert.Equal(looks, actions.Select(e => Assert.IsType<int>(e.Event.Payload["executionIndex"])));
            Assert.All(actions, e => Assert.Equal(completed[0].Event.Payload["stackItemId"], e.Event.Payload["stackItemId"]));
        }
        await Finished(game);
    }

    [Fact]
    public async Task TheMirrorCanTurnTheSecondMoveIntoALookAtItsOwnDeck()
    {
        var game = await Open(Position());
        await game.PlayQuoted("P1", Cast(Move) with { OptionalCosts = ["ECHO"], RepeatChoices = [Repeat(Move)] });
        await Mirror(game, ["第 1 次", "重选目标 1 为", "（THEIRS）"], ["第 2 次", "模式 " + Look],
            ["第 2 次", "移除目标 2"], ["第 2 次", "移除目标 1"]);
        await game.Top();
        Assert.Equal("BF", Field(game, "THEIRS"));
        await Take(game, "P2", "P2-D1");
        Assert.Null(Field(game, "FLAG"));
        Assert.Null(Field(game, "PORTAL"));
        await Finished(game);
    }

    [Theory]
    [InlineData(Move)]
    [InlineData(Look)]
    public async Task TheMirrorSendsTheEquipmentToTheBattlefieldItChose(string declared)
    {
        var game = new Driver(Position());
        await game.PlayQuoted("P1", Cast(declared));
        if (declared == Move) await Mirror(game, ["重选目标 1 为", "（THEIRS）"], ["重选目标 2 为", "（OTHER）"]);
        else await Mirror(game, ["模式 " + Move], ["添加目标 1 为", "（THEIRS）"], ["添加目标 2 为", "（OTHER）"]);
        Assert.Equal("BATTLEFIELD:OTHER", Assert.Single(game.State.StackItems).Destination);
        await game.Top();
        Assert.Equal("OTHER", Field(game, "THEIRS"));
        await Finished(game);
    }

    // P2 takes the spell over, makes these edits, and leaves it on the chain with its new choices.
    private static async Task Mirror(Driver game, params string[][] edits)
    {
        var id = Assert.Single(game.State.StackItems).StackItemId;
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("MIRROR", RebuttalRulesTests.Card, [id]));
        await game.Top();
        await Decide(game, "PAY:ANY");
        foreach (var edit in edits) await Decide(game, RebuttalRulesTests.Option(game.State, edit));
        await Decide(game, "CONFIRM");
        Assert.Equal("P2", Assert.Single(game.State.StackItems).ControllerId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NocturneSeenByTheLookMayBeBanished(bool echo)
    {
        var game = await Open(Nocturne(Position(), "P1-D0"));
        await game.PlayQuoted("P1", echo ? Cast(Look) with { OptionalCosts = ["ECHO"], RepeatChoices = [Repeat(Look)] } : Cast(Look));
        await game.Top();
        await Decide(game, "BANISH");
        await Take(game, "P1", "P1-D1");
        if (echo) await Take(game, "P1", "P1-D2");
        await DeclineNocturne(game);
        await Finished(game);
    }

    [Fact]
    public async Task ALookLeftWithNoCardsDoesNotEndTheSpell()
    {
        var state = Nocturne(Position(), "P1-D0");
        state = state with { PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
            ["P1"] = state.PlayerZones["P1"] with { MainDeck = ["P1-D0"], Graveyard = [.. state.PlayerZones["P1"].MainDeck.Skip(1)] } },
            ObjectLocations = state.ObjectLocations.ToDictionary(p => p.Key, p => p.Key.StartsWith("P1-D", StringComparison.Ordinal)
                && p.Key != "P1-D0" ? new ObjectLocationState("P1", "GRAVEYARD") : p.Value) };
        var game = await Open(state);
        await game.PlayQuoted("P1", Cast(Look) with { OptionalCosts = ["ECHO"], RepeatChoices = [Repeat(Move)] });
        await game.Top();
        await Decide(game, "BANISH");
        Assert.Equal("BF", Field(game, "PORTAL"));
        await DeclineNocturne(game);
        await Finished(game);
    }

    // Two printed effects are chosen each time. Both times the second one is the look.
    [Fact]
    public async Task EncoreLooksAgainAfterTheFirstLookBanishedNocturne()
    {
        var game = await Open(Nocturne(Position(Encore), "P1-D0"));
        await game.PlayQuoted("P1", new("SPELL", Encore, [], ModeChoices: [new("MIGHT", ["ALLY"]), new("LOOK", [])],
            OptionalCosts: ["ECHO"], RepeatChoices: [new("", [], ModeChoices: [new("DAMAGE", ["ENEMY"]), new("LOOK", [])])]));
        await game.Top();
        await Decide(game, "BANISH");
        await Take(game, "P1", "P1-D1");
        await Take(game, "P1", "P1-D2");
        var events = game.Events();
        Assert.Equal([0, 1], events.Where(e => e.Event.Kind == "CARD_DRAWN")
            .Select(e => Assert.IsType<int>(e.Event.Payload["executionIndex"])));
        Assert.Equal([0, 0, 1, 1], events.Where(e => e.Event.Kind == "SPELL_MODE_COMPLETED")
            .Select(e => Assert.IsType<int>(e.Event.Payload["executionIndex"])));
        Assert.Equal(5, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(2, game.State.CardObjects["ENEMY"].Damage);
        await DeclineNocturne(game);
        await Finished(game);
    }

    private static MatchState Nocturne(MatchState state, string id) => state with {
        CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, "OGN·194/298", "P1") with { ControllerId = "P1" } } };

    private static async Task DeclineNocturne(Driver game)
    {
        var pending = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Equal(["P1-D0"], pending.Sources.Keys);
        await game.Act("P1", new ChooseCardsCommand(pending.ChoiceId, "EFFECT_PLAY", []));
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Banished);
    }
}
