using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BrushOpeningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScoringAtBrushOffersToRestoreItsOriginalBattlefield(bool restore)
    {
        const string poro = "OGN·210/298", original = "OGN·276/298";
        var game = await BattlefieldOpening.Start($"brush-opening-{restore}", "OGN·294/298", original,
            p1Roles: ("UNL-195/219", "UNL-177/219"), p1MainCards: [poro, poro, poro]);
        var field = game.Battlefield("P2", original);
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        for (var round = 0; round < 33 && HandPoros().Length < 2; round++)
            await game.Round();
        var poros = HandPoros();
        Assert.True(poros.Length >= 2);
        var mover = poros[0];
        var ally = poros[1];
        await PlayToBase(mover);
        await game.Round();
        await PlayToBase(ally);
        Assert.Equal(2, Might(mover));
        Assert.Equal(2, Might(ally));

        await game.MoveToUncontrolledBattlefield(mover, field);
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        await Confirm("HOLD_IVERN", "TRIGGER_COST_CONFIRMATION", legend, accept: true);
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        Assert.Equal(original, game.State.CardObjects[field].CardNo);
        await game.PassResponses();
        Assert.Equal(P6TokenFactoryCatalog.BrushBattlefieldTokenCardNo, game.State.CardObjects[field].CardNo);
        Assert.Equal(3, Might(mover));
        Assert.Equal(2, Might(ally));

        await game.Round();
        // The same score may also offer Ivern's replacement. Decline it so
        // this check follows only Brush's own instruction to restore the field.
        for (var step = 0; step < 5 && game.State.PendingCardChoice?.EffectKind != "HOLD_BRUSH_RETURN"; step++)
        {
            if (game.State.PendingCardChoice?.EffectKind == "HOLD_IVERN")
            {
                await Confirm("HOLD_IVERN", "TRIGGER_COST_CONFIRMATION", legend, accept: false);
                continue;
            }

            var ordering = Assert.Single(game.PromptFor("P1").Candidates!,
                candidate => candidate.Enabled && candidate.Action == CommandTypes.OrderTriggers);
            var ids = JsonSerializer.SerializeToElement(ordering.Metadata).GetProperty("orderedTriggerIds").Deserialize<string[]>();
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
        }
        Assert.Equal(2, game.State.PlayerScores["P1"]);
        Assert.Equal(3, Might(mover));
        await game.RestoreFromJournal();
        await Confirm("HOLD_BRUSH_RETURN", "TRIGGER_OPTIONAL_CONFIRMATION", field, restore);
        if (restore)
        {
            Assert.Equal(P6TokenFactoryCatalog.BrushBattlefieldTokenCardNo, game.State.CardObjects[field].CardNo);
            Assert.Equal(3, Might(mover));
        }
        if (game.State.PendingCardChoice?.EffectKind == "HOLD_IVERN")
            await Confirm("HOLD_IVERN", "TRIGGER_COST_CONFIRMATION", legend, accept: false);
        await game.PassResponses();

        Assert.Equal(restore ? original : P6TokenFactoryCatalog.BrushBattlefieldTokenCardNo, game.State.CardObjects[field].CardNo);
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        Assert.Equal(field, game.State.ObjectLocations[mover].BattlefieldObjectId);
        Assert.Equal(2, game.State.PlayerScores["P1"]);
        Assert.Equal(restore ? 2 : 3, Might(mover));
        Assert.Equal(2, Might(ally));
        await game.Replay();

        string[] HandPoros() => game.State.PlayerZones["P1"].Hand.Where(id => game.State.CardObjects[id].CardNo == poro).ToArray();

        async Task PlayToBase(string id)
        {
            var tap = Assert.Single(game.PromptFor("P1").Candidates!,
                candidate => candidate.Enabled && candidate.Action == CommandTypes.TapRune);
            var costs = tap.Sources!.Take(2).Select(rune => $"TAP_RUNE:{rune.Id}").ToArray();
            var play = new PlayCardCommand(id, poro, [], OptionalCosts: costs, Destination: "BASE");
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
            await game.PassResponses();
        }

        int Might(string id) => ResolutionResult.SnapshotEffectivePower(game.State, game.State.CardObjects[id],
            game.State.ObjectLocations[id]);

        async Task Confirm(string effect, string window, string source, bool accept)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(effect, choice.EffectKind);
            Assert.Equal(window, choice.ChoiceWindow);
            Assert.Equal("P1", choice.PlayerId);
            Assert.Equal(0, choice.RequiredCount);
            Assert.Equal(source, Assert.Single(choice.LegalObjectIds));
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, accept ? [source] : []));
        }
    }
}
