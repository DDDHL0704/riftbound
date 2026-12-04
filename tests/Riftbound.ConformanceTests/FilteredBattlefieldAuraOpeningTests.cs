using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class FilteredBattlefieldAuraOpeningTests
{
    private const string HomeCard = "OGN·276/298";
    private const string AwayCard = "OGN·297/298";

    [Fact]
    public async Task SettCountsBoonedAlliesOnlyWhileTheyShareHisBattlefield()
    {
        const string settCard = "OGN·240/298", allyCard = "UNL-092/219", rookieCard = "OGN·136/298";
        var game = await Start("sett-boon-location-opening", ("UNL-203/219", "UNL-116/219"), settCard, allyCard, rookieCard);
        var sett = InHand(game, settCard)!;
        var ally = InHand(game, allyCard)!;
        var rookie = InHand(game, rookieCard)!;
        var home = game.Battlefield("P1", HomeCard);
        await SubmitPlay(game, new PlayCardCommand(sett, settCard, [], Destination: "BASE"), 4, "yellow");
        await game.PassResponses();
        await SubmitPlay(game, new PlayCardCommand(ally, allyCard, [], Destination: "BASE"), 2);
        await game.PassResponses();
        await SubmitPlay(game, new PlayCardCommand(rookie, rookieCard, [], Destination: "BASE"), 2);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [ally]));
        await game.PassResponses();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[ally].Tags);
        Assert.Empty(Aura(game, sett));

        await game.Round();
        await game.MoveToUncontrolledBattlefield(sett, home);
        Assert.Empty(Aura(game, sett));
        await game.Act("P1", new MoveUnitCommand(ally, "BASE", $"BATTLEFIELD:{home}"));
        AssertBonus(game, sett, ally);

        await game.Round();
        await game.PassResponses();
        await game.Act("P1", new MoveUnitCommand(ally, "BATTLEFIELD", "BASE"));
        Assert.Empty(Aura(game, sett));
        await game.Replay();
    }

    [Fact]
    public async Task PetalPixieCountsEphemeralAlliesOnlyAtHerBattlefield()
    {
        const string pixieCard = "UNL-076/219", allyCard = "OGN·052/298", ephemeralCard = "OGN·069/298";
        var game = await Start("pixie-ephemeral-location-opening", ("UNL-189/219", "UNL-082/219"), pixieCard, allyCard, ephemeralCard);
        var pixie = InHand(game, pixieCard)!;
        var ally = InHand(game, allyCard)!;
        var home = game.Battlefield("P1", HomeCard);
        await SubmitPlay(game, new PlayCardCommand(pixie, pixieCard, [], Destination: "BASE"), 2);
        await game.PassResponses();
        await SubmitPlay(game, new PlayCardCommand(ally, allyCard, [], Destination: "BASE"), 2);
        await game.PassResponses();
        await game.Round();

        await SubmitPlay(game, new PlayCardCommand(InHand(game, ephemeralCard)!, ephemeralCard, [ally]), 3, "green");
        await game.PassResponses();
        Assert.Contains(CardObjectTags.Ephemeral, game.State.CardObjects[ally].Tags);
        Assert.Empty(Aura(game, pixie));
        await game.MoveToUncontrolledBattlefield(pixie, home);
        Assert.Empty(Aura(game, pixie));
        await game.Act("P1", new MoveUnitCommand(ally, "BASE", $"BATTLEFIELD:{home}"));
        AssertBonus(game, pixie, ally);

        await game.Round();
        await game.PassResponses();
        Assert.Contains(ally, game.State.PlayerZones["P1"].Graveyard);
        Assert.Empty(Aura(game, pixie));
        await game.Replay();
    }

    private static async Task<BattlefieldOpening> Start(string room, (string Legend, string Champion) roles,
        string source, string ally, string grant)
    {
        var game = await BattlefieldOpening.Start(room, HomeCard, AwayCard, p1Roles: roles,
            p1MainCards: [source, source, source, ally, ally, ally, grant, grant, grant]);
        for (var round = 0; round < 30 && !Ready(); round++)
            await game.Round();
        Assert.True(Ready());
        return game;

        bool Ready() => ReadyRunes(game).Count >= 9
            && InHand(game, source) is not null && InHand(game, ally) is not null && InHand(game, grant) is not null;
    }

    private static string? InHand(BattlefieldOpening game, string cardNo) =>
        game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

    private static IReadOnlyList<ActionPromptChoiceDto> ReadyRunes(BattlefieldOpening game) =>
        game.PromptFor("P1").Candidates!
            .SingleOrDefault(candidate => candidate.Enabled && candidate.Action == CommandTypes.TapRune)?.Sources ?? [];

    private static async Task SubmitPlay(BattlefieldOpening game, PlayCardCommand command, int mana, string? trait = null)
    {
        var runes = ReadyRunes(game);
        var power = trait is null ? null : runes.First(rune =>
            game.State.CardObjects[rune.Id].Tags.Contains($"COLOR:{trait}")).Id;
        var costs = runes.Where(rune => rune.Id != power).Take(mana)
            .Select(rune => $"TAP_RUNE:{rune.Id}").ToList();
        if (power is not null)
            costs.Add($"RECYCLE_RUNE:{power}");

        command = command with { OptionalCosts = costs };
        var quote = await game.Quote("P1", command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", command);
    }

    private static void AssertBonus(BattlefieldOpening game, string unit, string participant)
    {
        var effect = Assert.Single(Aura(game, unit));
        Assert.Equal(1, effect.PowerDelta);
        Assert.Equal(participant, Assert.Single(effect.ParticipantObjectIds!));
    }

    private static IEnumerable<ContinuousEffectState> Aura(BattlefieldOpening game, string unit) =>
        game.State.ContinuousEffects.Where(effect => effect.SourceObjectId == unit && effect.TargetObjectId == unit
            && effect.EffectKind == StaticAuraKinds.SameBattlefieldFriendlyFilteredUnitCountToSourcePower);
}
