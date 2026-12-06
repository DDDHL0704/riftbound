using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class AhriMightReductionOpeningTests
{
    private const string Ahri = "RAD·038/167";
    private const string AlternateAhri = "RAD·SP1/005";
    private const string Extortion = "OGN·095/298";
    private const string Defender = "OGN·018/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Theory]
    [InlineData(Ahri, "SAME_BATTLEFIELD")]
    [InlineData(AlternateAhri, "SAME_BATTLEFIELD")]
    [InlineData(AlternateAhri, "OTHER_BATTLEFIELD")]
    [InlineData(AlternateAhri, "BASE")]
    public async Task ARealMightReductionTriggersAhriOnlyAtTheTargetsBattlefield(string printing, string location)
    {
        var game = await BattlefieldOpening.Start($"ahri-reduction-opening-{printing}-{location}", Stairs, Hills,
            p1Roles: ("OGN·255/298", printing), p1MainCards: [Extortion, Extortion, Extortion],
            p2MainCards: [Defender, Defender, Defender], catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 30 && (Hand(game, "P1", Extortion) is null || Hand(game, "P2", Defender) is null
            || ReadyRunes(game, "P1").Length < 6 || !ReadyRunes(game, "P1").Any(rune => rune.Tags.Contains("COLOR:green"))); round++)
            await game.Round();

        var ahri = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var spell = Assert.IsType<string>(Hand(game, "P1", Extortion));
        var enemy = Assert.IsType<string>(Hand(game, "P2", Defender));
        var field = game.Battlefield("P1", Stairs);
        var green = ReadyRunes(game, "P1").First(rune => rune.Tags.Contains("COLOR:green")).ObjectId;
        await Play(game, "P1", ahri, 4, [], "BASE", green);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        await Play(game, "P2", enemy, 3, [], "BASE");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(enemy, field, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        var local = location == "SAME_BATTLEFIELD";
        if (local)
        {
            await game.Act("P1", new MoveUnitCommand(ahri, "BASE", $"BATTLEFIELD:{field}"));
            var disarm = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(disarm.ChoiceId, disarm.ChoiceWindow, [enemy]));
            await game.PassResponses();
            if (game.State.FocusPlayerId is { } focus && focus != "P1")
                await game.Act(focus, new PassFocusCommand());
        }
        else if (location == "OTHER_BATTLEFIELD")
        {
            await game.MoveToUncontrolledBattlefield(ahri, game.Battlefield("P2", Hills));
            await game.PassResponses();
        }

        var before = game.State.CardObjects[ahri].Power;
        var targetBefore = game.State.CardObjects[enemy].Power;
        Assert.Equal(local ? 5 : 4, before);
        Assert.Equal(local ? 2 : 3, targetBefore);
        await Play(game, "P1", spell, 1, [enemy]);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Equal(targetBefore - 1, game.State.CardObjects[enemy].Power);
        Assert.Equal(before, game.State.CardObjects[ahri].Power);

        if (local)
        {
            var skill = Assert.Single(game.State.StackItems);
            Assert.Equal(ahri, skill.SourceObjectId);
            Assert.Equal(enemy, skill.UnitEvent!.MightReduction!.Target.ObjectId);
            await game.RestoreFromJournal();
        }
        await game.PassResponses();
        Assert.Equal(before + (local ? 1 : 0), game.State.CardObjects[ahri].Power);
        await game.Replay();
    }

    private static string? Hand(BattlefieldOpening game, string player, string cardNo) =>
        game.State.PlayerZones[player].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

    private static CardObjectState[] ReadyRunes(BattlefieldOpening game, string player) =>
        game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(rune => !rune.IsExhausted && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task Play(BattlefieldOpening game, string player, string id, int mana,
        IReadOnlyList<string> targets, string destination = "", string? recycledRune = null)
    {
        var taps = ReadyRunes(game, player).Where(rune => rune.ObjectId != recycledRune).Take(mana)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        string[] costs = recycledRune is null ? [.. taps] : [.. taps, $"RECYCLE_RUNE:{recycledRune}"];
        var play = new PlayCardCommand(id, game.State.CardObjects[id].CardNo!, targets,
            Destination: destination, OptionalCosts: costs);
        var quote = await game.Quote(player, play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, play);
    }
}
