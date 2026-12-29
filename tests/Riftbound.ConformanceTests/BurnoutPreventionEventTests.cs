using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class BurnoutPreventionEventTests
{
    [Fact]
    public async Task StartOfTurnBurnoutQueuesKarmaBeforeMainAndStripsInternalSources()
    {
        var state = RecycledCardBoonTests.AddKarma(Create(), "OGN·235/298", "P2");
        foreach (var id in state.PlayerZones["P2"].MainDeck)
            state = RadUnitEffectTestFixture.Place(state, id, "P2", "GRAVEYARD");
        var game = new Driver(state);
        await game.Act("P1", new EndTurnCommand());
        Assert.Single(game.Events(), entry => entry.Event.Kind == "BURNOUT_APPLIED");
        Assert.DoesNotContain(game.Events(), entry => entry.Event.Payload.ContainsKey("recycledCardBoonSources"));
        Assert.Equal("MAIN", game.State.TurnStartStep);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("KARMA", choice.SourceObjectId);
        await game.ColdCheckpoint();
        await game.Act("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["ENEMY"].BoonCount);
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task BanishmentBeforeBurnoutRemovesKarmaFromTheRecyclingObservers()
    {
        var state = RecycledCardBoonTests.AddKarma(Create(), "OGN·235/298");
        foreach (var id in state.PlayerZones["P1"].MainDeck)
            state = RadUnitEffectTestFixture.Place(state, id, "P1", "GRAVEYARD");
        state = Put(Put(state, "SMOKE", "OGN·093/298", "P1", "HAND"), "BURN", "RAD·124/167", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("SMOKE", "OGN·093/298", ["KARMA"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("BURN", "RAD·124/167", ["KARMA"]));
        await game.Top();
        Assert.Contains("KARMA", game.State.PlayerZones["P1"].Banished);
        Assert.Single(game.Events(), entry => entry.Event.Kind == "BURNOUT_APPLIED");
        Assert.DoesNotContain(game.Events(), entry => entry.Event.Payload.ContainsKey("recycledCardBoonSources"));
        Assert.Null(game.State.PendingCardChoice);
        Assert.Empty(game.State.StackItems);
        Assert.Empty(game.State.TriggerQueue);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task BurnAndMillReportTheSamePreventedPointAsDraw(bool burn, bool resume)
    {
        var state = Put(Create(), "TIANNA", "SFD·060/221", "P1", "BATTLEFIELD", "BF");
        foreach (var id in state.PlayerZones["P1"].MainDeck.Skip(1).ToArray())
            state = RadUnitEffectTestFixture.Place(state, id, "P1", "GRAVEYARD");
        state = burn ? Put(Put(state, "SPELL", "RAD·124/167", "P1", "HAND"), "PORO", "OGN·210/298", "P1", "BASE")
            : Put(state, "OTHER", "SFD·212/221", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        if (burn) await game.Act("P1", new PlayCardCommand("SPELL", "RAD·124/167", ["PORO"]));
        else
        {
            await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
            if (game.State.FocusPlayerId is not null) await DuelBecomesBattleTests.PassTheFocus(game);
        }
        if (resume)
            game = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("before-burnout", game.State)));
        await game.Top();
        var burnout = Assert.Single(game.Events(), e => e.Event.Kind == "BURNOUT_APPLIED");
        Assert.Equal(0, game.State.PlayerScores["P2"]);
        var prevented = Assert.Single(game.Events(), e => e.Event.Kind == "SCORE_GAIN_PREVENTED");
        Assert.Equal(burnout.Sequence + 1, prevented.Sequence);
        Assert.Equal(burnout.Tick, prevented.Tick);
        Assert.Equal(burnout.Order + 1, prevented.Order);
        Assert.Equal("BURNOUT", prevented.Event.Payload["reason"]);
        Assert.Equal("P2", prevented.Event.Payload["playerId"]);
        Assert.Equal(1, prevented.Event.Payload["amount"]);
        Assert.Equal(new[] { "TIANNA" }, Assert.IsType<string[]>(prevented.Event.Payload["preventingSourceObjectIds"]));
        await game.ColdCheckpoint();
        if (!resume) return;

        // 跨版本续开只带走当时的局面，旧房间少一次阻止事件也不能改变新房间的起始序号。
        var next = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("after-burnout", game.State)));
        await next.Act("P1", new EndTurnCommand());
        Assert.Equal(1L, next.Events().First().Sequence);
        Assert.DoesNotContain(next.Events(), e => e.Event.Kind is "SCORE_GAIN_PREVENTED" or "BURNOUT_APPLIED");
        Assert.Equal(0, next.State.PlayerScores["P2"]);
        await next.ColdCheckpoint();
    }
}
