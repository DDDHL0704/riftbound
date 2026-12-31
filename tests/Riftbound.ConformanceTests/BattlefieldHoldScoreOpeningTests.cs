using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldHoldScoreOpeningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WinningHoldCountsBothFieldsBeforeCheckingVictory(bool awayFirst)
    {
        const string home = "OGN·294/298", away = "OGN·297/298";
        var game = await BattlefieldOpening.Start("two-winning-holds", home, away, seed: BattlefieldOpening.EarlyDrawSeed);
        var fields = new[] { game.Battlefield("P1", home), game.Battlefield("P2", away) };
        if (awayFirst) Array.Reverse(fields);
        foreach (var field in fields)
        {
            var unit = await game.PlayUnitToBase();
            await game.Round();
            await game.MoveToUncontrolledBattlefield(unit, field);
            await game.PassResponses();
        }
        Assert.Equal(3, game.State.PlayerScores["P1"]);
        await game.Round();
        await game.Round();
        Assert.Equal(7, game.State.PlayerScores["P1"]);
        await game.RestoreFromJournal();
        await game.Round();
        Assert.Equal(9, game.State.PlayerScores["P1"]);
        Assert.Equal("P1", game.State.WinnerPlayerId);
        var holds = game.LatestEvents.Where(e => e.Kind == "BATTLEFIELD_HELD")
            .Select(e => (string)e.Payload["battlefieldObjectId"]!);
        Assert.Equal(fields.Order(), holds.Order());
        var win = Assert.Single(game.LatestEvents, e => e.Kind == "MATCH_WON");
        Assert.Equal(2, game.LatestEvents.TakeWhile(e => e != win).Count(e => e.Kind == "SCORE_GAINED"));
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnergyHubPaysFourPowerBeforeOpeningTheHoldResponses(bool pay)
    {
        const string cardNo = "SFD·214/221";
        var game = await BattlefieldOpening.Start($"energy-hub-opening-{pay}", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, field);
        await game.PassResponses();
        Assert.Equal(1, game.State.PlayerScores["P1"]);

        var before = game.State.PlayerZones["P1"];
        await game.Round();
        Assert.Equal(MatchPhases.TurnStart, game.State.Phase);
        Assert.Equal("CHANNEL", game.State.TurnStartStep);
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal(4, payment.PowerCost);
        var skill = Assert.Single(game.State.StackItems, item => item.StackItemId == payment.ResolvingStackItemId);
        Assert.Equal(field, skill.SourceObjectId);
        Assert.Equal(2, game.State.PlayerScores["P1"]);
        Assert.Equal(before.RuneDeck, game.State.PlayerZones["P1"].RuneDeck);

        if (pay)
        {
            // Resource actions during confirmation refresh the same payment window.
            for (var index = 0; index < payment.PowerCost; index++)
            {
                var recycle = Assert.Single(game.PromptFor("P1").Candidates!,
                    item => item.Enabled && item.Action == CommandTypes.RecycleRune);
                var rune = Assert.IsAssignableFrom<IReadOnlyList<ActionPromptChoiceDto>>(recycle.Sources)[0].Id;
                await game.Act("P1", new RecycleRuneCommand(rune));
                Assert.DoesNotContain(rune, game.State.PlayerZones["P1"].Base);
                Assert.Equal(payment.PaymentId, game.State.PendingPayment?.PaymentId);
            }
            Assert.Equal(4, game.State.RunePools["P1"].TotalPower);
        }

        var candidate = Assert.Single(game.PromptFor("P1").Candidates!,
            item => item.Enabled && item.Action == CommandTypes.PayCost);
        var optionId = pay ? "PAY" : "DECLINE";
        // The answer, then an optional rune to recycle for each power still missing.
        Assert.Equal(pay ? 1 : 1 + payment.PowerCost, candidate.SelectionSteps!.Count);
        Assert.Contains(candidate.SelectionSteps[0].Choices, option => option.Id == optionId);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [optionId]));
        Assert.Equal(2, game.State.PlayerScores["P1"]);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        if (pay)
        {
            Assert.Equal(MatchPhases.TurnStart, game.State.Phase);
            Assert.NotNull(game.State.PriorityPlayerId);
        }
        await game.PassResponses();
        Assert.Equal(pay ? 3 : 2, game.State.PlayerScores["P1"]);
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.Replay();
    }

    [Fact]
    public async Task GrandPlazaNeedsSevenUnitsAtTheBattlefieldWhenHeld()
    {
        const string cardNo = "OGN·293/298";
        var game = await BattlefieldOpening.Start("grand-plaza-opening", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var first = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(first, field);
        await game.Round();

        for (var turn = 0; turn < 2; turn++)
        {
            await TapRunes();
            await PlayUnitHere();
            await PlayUnitHere();
            await game.Round();
            Assert.Null(game.State.WinnerPlayerId);
        }

        await TapRunes();
        await PlayUnitHere();
        var baseUnit = await game.PlayUnitToBase();
        Assert.Equal(6, UnitsHere());
        await game.Round();
        Assert.Null(game.State.WinnerPlayerId);
        Assert.DoesNotContain(game.State.StackItems, item => item.HeldContext?.Kind == "SEVEN_WIN");

        await game.Act("P1", new MoveUnitCommand(baseUnit, "BASE", $"BATTLEFIELD:{field}"));
        Assert.Equal(7, UnitsHere());
        Assert.Null(game.State.WinnerPlayerId);
        await game.Round();
        Assert.Equal(field, Assert.Single(game.State.StackItems, item => item.HeldContext?.Kind == "SEVEN_WIN").SourceObjectId);
        Assert.Null(game.State.WinnerPlayerId);
        await game.PassResponses();
        Assert.Equal("P1", game.State.WinnerPlayerId);
        Assert.Contains(game.LatestEvents, e => e.Kind == "MATCH_WON"
            && Equals(e.Payload.GetValueOrDefault("reason"), "BATTLEFIELD_HELD_SEVEN_UNITS_WIN"));
        await game.Replay();

        int UnitsHere() => game.State.PlayerZones["P1"].Battlefields.Count(id =>
            game.State.ObjectLocations[id].BattlefieldObjectId == field
            && game.State.CardObjects[id].Tags.Contains(CardObjectTags.UnitCard));

        async Task TapRunes()
        {
            foreach (var rune in game.State.PlayerZones["P1"].Base.Where(id =>
                game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
                && !game.State.CardObjects[id].IsExhausted).ToArray())
                await game.Act("P1", new TapRuneCommand(rune));
        }

        async Task PlayUnitHere()
        {
            foreach (var id in game.State.PlayerZones["P1"].Hand)
            {
                var card = game.State.CardObjects[id];
                if (!card.Tags.Contains(CardObjectTags.UnitCard))
                    continue;
                var play = new PlayCardCommand(id, card.CardNo!, [], Destination: $"BATTLEFIELD:{field}");
                var quote = await game.Quote("P1", play);
                if (!quote.CanPay || quote.RequiresTargetSelection)
                    continue;

                await game.Act("P1", play);
                await game.PassResponses();
                Assert.Equal(field, game.State.ObjectLocations[id].BattlefieldObjectId);
                return;
            }
            throw new InvalidOperationException("No affordable unit can be played to Grand Plaza.");
        }
    }
}
