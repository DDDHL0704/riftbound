using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class LastBreathLocationOpeningTests
{
    private const string LastStand = "OGN·069/298";
    private const string FieldCard = "OGN·276/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KogMawDamagesOnlyUnitsAtTheBattlefieldWhereItDied(bool diesAtBattlefield)
    {
        const string kogMaw = "OGN·190/298", poro = "OGN·052/298";
        var game = await BattlefieldOpening.Start($"kog-maw-last-breath-location-{diesAtBattlefield}", FieldCard, "OGN·294/298",
            p1Roles: ("OGN·259/298", "OGN·205/298"),
            p1MainCards: [kogMaw, kogMaw, kogMaw, poro, poro, poro, LastStand, LastStand, LastStand]);
        var field = game.Battlefield("P1", FieldCard);
        var destination = $"BATTLEFIELD:{field}";
        for (var round = 0; round < 33 && (Hand(game, poro).Length < 2 || Hand(game, kogMaw).Length == 0
            || Hand(game, LastStand).Length == 0 || ReadyRunes(game).Length < 8); round++)
            await game.Round();

        var allies = Hand(game, poro);
        Assert.True(allies.Length >= 2);
        await Play(game, new PlayCardCommand(allies[0], poro, [], Destination: "BASE"), 2);
        await Play(game, new PlayCardCommand(allies[1], poro, [], Destination: "BASE"), 2);
        await game.Round();
        await game.MoveToUncontrolledBattlefield(allies[0], field);
        await game.PassResponses();
        var source = Assert.Single(Hand(game, kogMaw).Take(1));
        await Play(game, new PlayCardCommand(source, kogMaw, [], Destination: diesAtBattlefield ? destination : "BASE"), 3, "purple");
        await DestroyAtBeginning(game, source);
        var lastBreath = Assert.IsType<LastBreathBattlefieldDamageContext>(Assert.Single(game.State.StackItems).LastBreathBattlefieldDamage);
        Assert.Equal(source, lastBreath.Source.ObjectId);
        Assert.Equal(diesAtBattlefield ? field : null, lastBreath.BattlefieldObjectId);
        Assert.Equal(0, game.State.CardObjects[allies[0]].Damage);
        var beforeResolution = game.Events.Count();
        await game.PassResponses();

        var damage = game.Events.Skip(beforeResolution).Where(evt => evt.Kind == "DAMAGE_APPLIED").ToArray();
        if (diesAtBattlefield)
        {
            var hit = Assert.Single(damage);
            Assert.Equal(allies[0], hit.Payload["targetObjectId"]);
            Assert.Equal(4, Assert.IsType<int>(hit.Payload["damage"]));
            Assert.Contains(allies[0], game.State.PlayerZones["P1"].Graveyard);
        }
        else
        {
            Assert.Empty(damage);
            Assert.Equal(field, game.State.ObjectLocations[allies[0]].BattlefieldObjectId);
        }
        Assert.Contains(allies[1], game.State.PlayerZones["P1"].Base);
        Assert.Equal(0, game.State.CardObjects[allies[1]].Damage);
        await game.Replay();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LonelyPoroDrawsOnlyWithoutAnotherFriendlyUnitWhereItDied(bool poroAtBattlefield, bool allyAtBattlefield)
    {
        const string lonelyPoro = "SFD·036/221", allyCard = "OGN·052/298";
        var game = await BattlefieldOpening.Start($"lonely-poro-last-breath-{poroAtBattlefield}-{allyAtBattlefield}",
            FieldCard, "OGN·294/298", p1Roles: ("OGN·259/298", "OGN·205/298"),
            p1MainCards: [lonelyPoro, lonelyPoro, lonelyPoro, allyCard, allyCard, allyCard, LastStand, LastStand, LastStand]);
        var field = game.Battlefield("P1", FieldCard);
        for (var round = 0; round < 33 && (Hand(game, lonelyPoro).Length == 0 || Hand(game, allyCard).Length == 0
            || Hand(game, LastStand).Length == 0 || ReadyRunes(game).Length < 6); round++)
            await game.Round();

        var source = Assert.Single(Hand(game, lonelyPoro).Take(1));
        var ally = Assert.Single(Hand(game, allyCard).Take(1));
        await Play(game, new PlayCardCommand(source, lonelyPoro, [], Destination: "BASE"), 2);
        await Play(game, new PlayCardCommand(ally, allyCard, [], Destination: "BASE"), 2);
        await game.Round();
        if (poroAtBattlefield)
            await game.MoveToUncontrolledBattlefield(source, field);
        if (allyAtBattlefield)
        {
            if (poroAtBattlefield)
                await game.Act("P1", new MoveUnitCommand(ally, "BASE", $"BATTLEFIELD:{field}"));
            else
                await game.MoveToUncontrolledBattlefield(ally, field);
        }

        await DestroyAtBeginning(game, source);
        var beforeResponses = game.Events.Count();
        if (poroAtBattlefield != allyAtBattlefield)
        {
            var draw = Assert.IsType<LastBreathDrawContext>(Assert.Single(game.State.StackItems).LastBreathDraw);
            Assert.Equal(source, draw.Source.ObjectId);
            Assert.True(draw.SourceWasAlone);
            var nextCard = game.State.PlayerZones["P1"].MainDeck[0];
            await game.PassResponses();
            Assert.Contains(nextCard, game.State.PlayerZones["P1"].Hand);
            Assert.Contains(game.Events.Skip(beforeResponses), evt => evt.Kind == "TRIGGER_RESOLVED"
                && Equals(source, evt.Payload.GetValueOrDefault("sourceObjectId")));
        }
        else
        {
            Assert.Empty(game.State.StackItems);
            Assert.Empty(game.State.TriggerQueue);
        }
        await game.Replay();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SorrowOffersOnlyPermanentsAtItsDeathLocation(bool diesAtBattlefield, bool decline)
    {
        const string sorrow = "RAD·126/167", poro = "OGN·052/298", gearCard = "SFD·059/221";
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var game = await BattlefieldOpening.Start($"sorrow-last-breath-{diesAtBattlefield}-{decline}",
            FieldCard, "OGN·294/298", p1Roles: ("OGN·261/298", "OGN·238/298"),
            p1MainCards: [sorrow, sorrow, sorrow, poro, poro, poro, gearCard, gearCard, gearCard, LastStand, LastStand, LastStand],
            catalog: catalog);
        var field = game.Battlefield("P1", FieldCard);
        for (var round = 0; round < 33 && (Hand(game, poro).Length < 2 || Hand(game, sorrow).Length == 0
            || Hand(game, gearCard).Length == 0 || Hand(game, LastStand).Length == 0 || ReadyRunes(game).Length < 9); round++)
            await game.Round();

        var allies = Hand(game, poro);
        Assert.True(allies.Length >= 2);
        await Play(game, new PlayCardCommand(allies[0], poro, [], Destination: "BASE"), 2);
        await Play(game, new PlayCardCommand(allies[1], poro, [], Destination: "BASE"), 2);
        var gear = Assert.Single(Hand(game, gearCard).Take(1));
        await Play(game, new PlayCardCommand(gear, gearCard, [], Destination: "BASE"), 3, "green");
        await game.Round();
        await game.MoveToUncontrolledBattlefield(allies[0], field);
        await game.PassResponses();

        var source = Assert.Single(Hand(game, sorrow).Take(1));
        await Play(game, new PlayCardCommand(source, sorrow, [],
            Destination: diesAtBattlefield ? $"BATTLEFIELD:{field}" : "BASE"), 4);
        await DestroyAtBeginning(game, source);

        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(source, choice.SourceObjectId);
        Assert.Equal(0, choice.RequiredCount);
        var action = Assert.Single(game.PromptFor("P1").Candidates!,
            candidate => candidate.Enabled && candidate.Action == CommandTypes.ChooseCards);
        var offered = Assert.Single(action.SelectionSteps!).Choices.Select(option => option.Id).Order();
        var expected = diesAtBattlefield ? new[] { allies[0] } : new[] { allies[1], gear };
        Assert.Equal(expected.Order(), offered);
        Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P2").EnabledActions());

        var target = diesAtBattlefield ? allies[0] : gear;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, decline ? [] : [target]));
        Assert.DoesNotContain(target, game.State.PlayerZones["P1"].Graveyard);
        await game.PassResponses();
        Assert.Equal(!decline, game.State.PlayerZones["P1"].Graveyard.Contains(target));
        Assert.Contains(allies[1], game.State.PlayerZones["P1"].Base);
        if (diesAtBattlefield)
            Assert.Contains(gear, game.State.PlayerZones["P1"].Base);
        else
            Assert.Equal(field, game.State.ObjectLocations[allies[0]].BattlefieldObjectId);
        await game.Replay();
    }

    private static async Task DestroyAtBeginning(BattlefieldOpening game, string source)
    {
        var spell = Assert.Single(Hand(game, LastStand).Take(1));
        await Play(game, new PlayCardCommand(spell, LastStand, [source]), 3, "green");
        await game.Round();
        var ephemeral = Assert.Single(game.State.StackItems);
        Assert.Equal(source, ephemeral.SourceObjectId);
        Assert.NotNull(ephemeral.EphemeralStart);
        for (var pass = 0; pass < 2; pass++)
        {
            var priority = Assert.IsType<string>(game.State.PriorityPlayerId);
            await game.Act(priority, new PassPriorityCommand());
        }
        Assert.Contains(source, game.State.PlayerZones["P1"].Graveyard);
    }

    private static string[] Hand(BattlefieldOpening game, string card) => game.State.PlayerZones["P1"].Hand
        .Where(id => game.State.CardObjects[id].CardNo == card).ToArray();

    private static CardObjectState[] ReadyRunes(BattlefieldOpening game) => game.State.PlayerZones["P1"].Base
        .Select(id => game.State.CardObjects[id]).Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard))
        .ToArray();

    private static async Task Play(BattlefieldOpening game, PlayCardCommand command, int mana, string? trait = null)
    {
        var runes = ReadyRunes(game);
        var recycled = trait is null ? null
            : runes.First(rune => rune.Tags.Contains($"COLOR:{trait}", StringComparer.OrdinalIgnoreCase));
        var taps = runes.Where(rune => rune != recycled).Take(mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray();
        command = command with { OptionalCosts = recycled is null ? taps : [..taps, $"RECYCLE_RUNE:{recycled.ObjectId}"] };
        var quote = await game.Quote("P1", command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", command);
        await game.PassResponses();
    }
}
