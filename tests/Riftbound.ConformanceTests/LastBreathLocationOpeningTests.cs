using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class LastBreathLocationOpeningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KogMawDamagesOnlyUnitsAtTheBattlefieldWhereItDied(bool diesAtBattlefield)
    {
        const string kogMaw = "OGN·190/298", poro = "OGN·052/298", lastStand = "OGN·069/298";
        const string fieldCard = "OGN·276/298";
        var game = await BattlefieldOpening.Start($"kog-maw-last-breath-location-{diesAtBattlefield}", fieldCard, "OGN·294/298",
            p1Roles: ("OGN·259/298", "OGN·205/298"),
            p1MainCards: [kogMaw, kogMaw, kogMaw, poro, poro, poro, lastStand, lastStand, lastStand]);
        var field = game.Battlefield("P1", fieldCard);
        var destination = $"BATTLEFIELD:{field}";
        for (var round = 0; round < 33 && (Hand(poro).Length < 2 || Hand(kogMaw).Length == 0
            || Hand(lastStand).Length == 0 || ReadyRunes().Length < 8); round++)
            await game.Round();

        var allies = Hand(poro);
        Assert.True(allies.Length >= 2);
        await Play(new PlayCardCommand(allies[0], poro, [], Destination: "BASE"), 2);
        await Play(new PlayCardCommand(allies[1], poro, [], Destination: "BASE"), 2);
        await game.Round();
        await game.MoveToUncontrolledBattlefield(allies[0], field);
        await game.PassResponses();
        var source = Assert.Single(Hand(kogMaw).Take(1));
        await Play(new PlayCardCommand(source, kogMaw, [], Destination: diesAtBattlefield ? destination : "BASE"), 3, "purple");
        var spell = Assert.Single(Hand(lastStand).Take(1));
        await Play(new PlayCardCommand(spell, lastStand, [source]), 3, "green");
        await game.Round();

        var ephemeral = Assert.Single(game.State.StackItems);
        Assert.Equal(source, ephemeral.SourceObjectId);
        Assert.Equal("CAPTURED_EPHEMERAL_START_DESTROY", ephemeral.EffectKind);
        for (var pass = 0; pass < 2; pass++)
        {
            var priority = Assert.IsType<string>(game.State.PriorityPlayerId);
            await game.Act(priority, new PassPriorityCommand());
        }
        Assert.Contains(source, game.State.PlayerZones["P1"].Graveyard);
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

        string[] Hand(string card) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == card).ToArray();

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(PlayCardCommand command, int mana, string? trait = null)
        {
            var runes = ReadyRunes();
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
}
