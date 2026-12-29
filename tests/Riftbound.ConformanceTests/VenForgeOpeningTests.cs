using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class VenForgeOpeningTests
{
    [Fact]
    public async Task TheControlledForgeReducesTheFirstEquipmentAbilityPerTurn()
    {
        const string cardNo = "SFD·118/221", forgeCard = "VEN·161", assemble = "ASSEMBLE_ORANGE";
        const string sage = "UNL-093/219";
        var game = await BattlefieldOpening.Start("ven-forge-opening", forgeCard, "OGN·276/298",
            p1Roles: ("UNL-201/219", "UNL-119/219"), p1MainCards: [cardNo, cardNo, cardNo, sage, sage, sage]);
        var forge = game.Battlefield("P1", forgeCard);
        for (var round = 0; round < 34 && (InHand(cardNo).Length < 3 || InHand(sage).Length == 0 || ReadyRunes().Count < 8); round++)
            await game.Round();

        var clubs = InHand(cardNo);
        Assert.Equal(3, clubs.Length);
        await PlayInBase(clubs[0], cardNo, 3);
        await PlayInBase(clubs[1], cardNo, 3);
        var unit = Assert.Single(InHand(sage).Take(1));
        await PlayInBase(unit, sage, 2);
        await game.Round();
        await PlayInBase(clubs[2], cardNo, 3);
        await game.Act("P1", new TapRuneCommand(ReadyRunes()[0].Id));
        Assert.Null(game.State.BattlefieldStates[forge].ControllerId);
        Assert.Equal(1, ManaCost(clubs[0]));
        await game.MoveToUncontrolledBattlefield(unit, forge);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[forge].ControllerId);

        await Assemble(clubs[0], 0);
        await Assemble(clubs[1], 1);
        await game.Round();
        await game.PassResponses();
        await Assemble(clubs[2], 0);
        await game.ReplayWithColdRestarts();

        string[] InHand(string printing) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == printing).ToArray();

        async Task PlayInBase(string source, string printing, int mana)
        {
            var costs = ReadyRunes().Take(mana).Select(rune => $"TAP_RUNE:{rune.Id}").ToArray();
            var play = new PlayCardCommand(source, printing, [], OptionalCosts: costs, Destination: "BASE");
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            Assert.Equal(mana, quote.Cost!.Mana);
            await game.Act("P1", play);
            await game.PassResponses();
        }

        IReadOnlyList<ActionPromptChoiceDto> ReadyRunes() => (game.PromptFor("P1").Candidates ?? [])
            .SingleOrDefault(candidate => candidate.Enabled && candidate.Action == CommandTypes.TapRune)?.Sources ?? [];

        int ManaCost(string club)
        {
            var action = Assert.Single(game.PromptFor("P1").Candidates!,
                candidate => candidate.Enabled && candidate.Action == CommandTypes.AssembleEquipment);
            var sources = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(action.Metadata!["sourceRequirements"]);
            var source = Assert.Single(sources, row => Equals(club, row["sourceObjectId"]));
            return Assert.IsType<int>(source["manaCost"]);
        }

        async Task Assemble(string club, int expectedMana)
        {
            Assert.Equal(expectedMana, ManaCost(club));
            var rune = game.State.PlayerZones["P1"].Base.First(id => game.State.CardObjects[id].Tags
                .Contains("COLOR:orange", StringComparer.OrdinalIgnoreCase));
            await game.Act("P1", new RecycleRuneCommand(rune));
            var pool = game.State.RunePools["P1"];
            await game.Act("P1", new AssembleEquipmentCommand(club, unit, [assemble]));
            Assert.Equal(pool.Mana - expectedMana, game.State.RunePools["P1"].Mana);
            Assert.Equal(pool.TotalPower - 1, game.State.RunePools["P1"].TotalPower);
            await game.PassResponses();
            Assert.Equal(unit, game.State.CardObjects[club].AttachedToObjectId);
        }
    }
}
