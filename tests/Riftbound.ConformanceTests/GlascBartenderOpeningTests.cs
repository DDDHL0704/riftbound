using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class GlascBartenderOpeningTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private const string Bartender = "SFD·165/221";
    private const string EligibleUnit = "UNL-114/219";
    private const string TooMuchPower = "OGN·150/298";
    private const string DestroySpell = "SFD·163/221";
    private const string OwnField = "OGN·294/298";
    private const string OtherField = "OGN·297/298";

    [Theory]
    [InlineData("BASE")]
    [InlineData("BATTLEFIELD")]
    [InlineData(null)]
    public async Task LastBreathOffersAnEligibleUnitWithOrdinaryPlayDestinationsFromOpening(string? destination)
    {
        var game = await BattlefieldOpening.Start($"glasc-opening-{destination ?? "decline"}", OwnField, OtherField,
            p1Roles: ("UNL-203/219", "UNL-116/219"),
            p1MainCards: [EligibleUnit, EligibleUnit, EligibleUnit, TooMuchPower, TooMuchPower, TooMuchPower,
                Bartender, Bartender, Bartender, DestroySpell, DestroySpell, DestroySpell],
            // Same fields and first player, with all three destruction spells by draw nine.
            seed: 358010);
        var field = game.Battlefield("P1", OwnField);
        var other = game.Battlefield("P2", OtherField);
        var anchor = await game.PlayUnitToBase();
        var spellsSpent = 0;

        await WaitForHand(EligibleUnit, TooMuchPower, Bartender);
        var eligible = Hand(EligibleUnit).First();
        var expensive = Hand(TooMuchPower).First();
        var bartender = Hand(Bartender).First();
        await PayAndPlay(eligible, "BASE");
        await Destroy(eligible);
        Assert.Contains(eligible, game.State.PlayerZones["P1"].Graveyard);
        Assert.Null(game.State.PendingCardChoice);

        await game.Round();
        await PayAndPlay(expensive, "BASE");
        await Destroy(expensive);
        Assert.Contains(expensive, game.State.PlayerZones["P1"].Graveyard);
        Assert.Null(game.State.PendingCardChoice);

        await game.Round();
        await game.MoveToUncontrolledBattlefield(anchor, field);
        await game.PassResponses();
        await PayAndPlay(bartender, "BASE");
        await Destroy(bartender);

        Assert.Contains(bartender, game.State.PlayerZones["P1"].Graveyard);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(bartender, choice.SourceObjectId);
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        Assert.Equal(0, choice.RequiredCount);
        Assert.Equal(eligible, Assert.Single(choice.LegalObjectIds));
        Assert.Null(game.State.PriorityPlayerId);
        Assert.Null(game.State.PendingEffectPlay);
        Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P2").EnabledActions());
        await game.RestoreFromJournal();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
            destination is null ? [] : [eligible]));

        if (destination is null)
        {
            Assert.Empty(game.State.StackItems);
            Assert.Null(game.State.PendingEffectPlay);
            Assert.Contains(eligible, game.State.PlayerZones["P1"].Graveyard);
            await game.Replay();
            return;
        }

        var stack = Assert.Single(game.State.StackItems);
        Assert.Equal(bartender, stack.SourceObjectId);
        Assert.Equal(eligible, Assert.Single(stack.TargetObjectIds));
        Assert.Null(game.State.PendingEffectPlay);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Null(game.State.PendingEffectPlay);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        var effectPlay = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Equal("GRAVEYARD", effectPlay.SourceZone);
        Assert.Equal(eligible, Assert.Single(effectPlay.Sources).Key);
        await game.RestoreFromJournal();

        var candidate = Assert.Single(game.PromptFor("P1").Candidates!,
            option => option.Action == CommandTypes.PlayCard && option.Enabled);
        var requirements = JsonSerializer.SerializeToElement(candidate.Metadata, WebJson).GetProperty("sourceRequirements");
        var source = Assert.Single(requirements.EnumerateArray());
        Assert.Equal(eligible, source.GetProperty("sourceObjectId").GetString());
        Assert.Equal(new[] { "BASE", $"BATTLEFIELD:{field}" }.Order(StringComparer.Ordinal),
            source.GetProperty("destinationChoices").EnumerateArray()
                .Select(option => option.GetProperty("id").GetString()!).Order(StringComparer.Ordinal));
        var invalid = new PlayCardCommand(eligible, EligibleUnit, [], Destination: $"BATTLEFIELD:{other}");
        Assert.False((await game.Quote("P1", invalid)).IsValid);

        var play = new PlayCardCommand(eligible, EligibleUnit, [],
            Destination: destination == "BASE" ? "BASE" : $"BATTLEFIELD:{field}");
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
        Assert.Equal(0, cost.Mana);
        Assert.Equal(0, cost.GenericPower + cost.PowerByTrait.Values.Sum());
        var pool = game.State.RunePools["P1"];
        await game.Act("P1", play, verifyColdRetry: true);
        await game.PassResponses();
        Assert.Equal(MatchStateHasher.HashValue(pool), MatchStateHasher.HashValue(game.State.RunePools["P1"]));
        Assert.Equal(destination, game.State.ObjectLocations[eligible].Zone);
        Assert.Equal(destination == "BASE" ? null : field, game.State.ObjectLocations[eligible].BattlefieldObjectId);
        Assert.DoesNotContain(eligible, game.State.PlayerZones["P1"].Graveyard);
        Assert.Null(game.State.PendingEffectPlay);
        await game.Replay();

        string[] Hand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        async Task WaitForHand(params string[] cardNos)
        {
            for (var turn = 0; turn < 35; turn++)
            {
                var runes = game.State.PlayerZones["P1"].Base.Count(id =>
                    game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard));
                if (runes >= 10 && cardNos.All(no => Hand(no).Length > 0) && Hand(DestroySpell).Length == 3)
                    return;
                await game.Round();
            }
            throw new InvalidOperationException("The registered opening did not draw the required cards.");
        }

        async Task Destroy(string target)
        {
            var spell = Hand(DestroySpell)[0];
            await PayAndPlay(spell, null, [target, anchor]);
            Assert.Equal(++spellsSpent, game.State.PlayerZones["P1"].Graveyard.Count(id =>
                game.State.CardObjects[id].CardNo == DestroySpell));
        }

        async Task PayAndPlay(string id, string? at, string[]? targets = null)
        {
            var cardNo = game.State.CardObjects[id].CardNo!;
            var play = new PlayCardCommand(id, cardNo, targets ?? [], Destination: at ?? "");
            var quote = await game.Quote("P1", play);
            var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
            foreach (var (trait, amount) in cost.PowerByTrait)
            {
                var needed = amount - game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(trait);
                for (var index = 0; index < needed; index++)
                {
                    var option = Assert.Single(game.PromptFor("P1").Candidates!, c =>
                        c.Action == CommandTypes.RecycleRune && c.Enabled);
                    var rune = option.Sources!.First(source =>
                        game.State.CardObjects[source.Id].Tags.Contains("COLOR:" + trait, StringComparer.OrdinalIgnoreCase));
                    if (!game.State.CardObjects[rune.Id].IsExhausted)
                        await game.Act("P1", new TapRuneCommand(rune.Id));
                    await game.Act("P1", new RecycleRuneCommand(rune.Id));
                }
            }
            quote = await game.Quote("P1", play);
            cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
            if (cost.MissingMana > 0)
            {
                var tap = Assert.Single(game.PromptFor("P1").Candidates!, c =>
                    c.Action == CommandTypes.TapRune && c.Enabled);
                play = play with { OptionalCosts = tap.Sources!.Take(cost.MissingMana).Select(c => "TAP_RUNE:" + c.Id).ToArray() };
                quote = await game.Quote("P1", play);
            }
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
            while (game.State.PriorityPlayerId is { } priority)
                await game.Act(priority, new PassPriorityCommand());
        }
    }
}
