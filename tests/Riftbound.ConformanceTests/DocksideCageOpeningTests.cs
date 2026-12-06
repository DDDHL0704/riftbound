using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DocksideCageOpeningTests
{
    private const string Cage = "RAD·136/167";
    private const string Poro = "OGN·210/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Fact]
    public async Task CageBanishesOnlyAtItsBattlefieldAndDestroysItselfWhenItsControllerHolds()
    {
        const string player = "P1";
        var game = await BattlefieldOpening.Start("dockside-cage-opening", Stairs, Hills,
            p1Roles: ("OGN·261/298", "OGN·238/298"), p1MainCards: [Poro, Poro, Poro, Cage, Cage, Cage],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 35 && (Hand(Cage).Length == 0 || Hand(Poro).Length < 3
            || Runes().Length < 8 || Runes().Count(rune => rune.Tags.Contains("COLOR:yellow")) < 2); round++)
            await game.Round();

        var poros = Hand(Poro);
        Assert.Equal(3, poros.Length);
        var cage = Hand(Cage).First();
        foreach (var poro in poros)
        {
            await Play(poro, Poro, "BASE", 2);
            await game.PassResponses();
        }
        await game.Round();

        var field = game.Battlefield(player, Stairs);
        var destination = $"BATTLEFIELD:{field}";
        await game.MoveToUncontrolledBattlefield(poros[0], field);
        await game.PassResponses();
        await game.Act(player, new MoveUnitCommand(poros[1], "BASE", destination));
        await Play(cage, Cage, destination, 6, 2);
        Assert.Equal(new ObjectLocationState(player, "BATTLEFIELD", field), game.State.ObjectLocations[cage]);

        var entry = ChoicePrompt();
        Assert.Equal(cage, entry.GetProperty("sourceObjectId").GetString());
        Assert.Equal(poros.Take(2).Order(StringComparer.Ordinal), ChoiceIds(entry).Order(StringComparer.Ordinal));
        await Choose(entry, poros[0]);
        Assert.Empty(game.State.LinkedExiles);
        await game.PassResponses();

        var link = Assert.Single(game.State.LinkedExiles);
        Assert.Equal(cage, link.SourceObjectId);
        Assert.Equal(poros[0], Assert.Single(link.Objects).Key);
        Assert.Contains(poros[0], game.State.PlayerZones[player].Banished);
        Assert.Equal(field, game.State.ObjectLocations[poros[1]].BattlefieldObjectId);
        Assert.Contains(poros[2], game.State.PlayerZones[player].Base);
        Assert.Null(game.State.PendingEffectPlay);

        await game.Round();
        var skill = Assert.Single(game.State.StackItems, item => item.SourceObjectId == cage);
        Assert.Equal(field, skill.HeldContext!.BattlefieldObjectId);
        var hold = ChoicePrompt();
        Assert.Equal(cage, Assert.Single(ChoiceIds(hold)));
        await Choose(hold, cage);
        Assert.Contains(cage, game.State.PlayerZones[player].Graveyard);
        Assert.Null(game.State.PendingEffectPlay);
        await game.RestoreFromJournal();
        await game.PassResponses();

        var effectPlay = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Equal("BANISHED", effectPlay.SourceZone);
        Assert.Equal(poros[0], Assert.Single(effectPlay.Sources).Key);
        var replay = new PlayCardCommand(poros[0], Poro, [], Destination: "BASE");
        var quote = await game.Quote(player, replay);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(0, Assert.IsType<PlayCostBreakdownDto>(quote.Cost).Mana);
        await game.Act(player, replay);
        await game.PassResponses();
        Assert.Contains(poros[0], game.State.PlayerZones[player].Base);
        Assert.Null(game.State.PendingEffectPlay);
        await game.Replay();

        string[] Hand(string cardNo) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        CardObjectState[] Runes() => game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(string source, string cardNo, string location, int mana, int power = 0)
        {
            var runes = Runes();
            var recycled = runes.Where(rune => rune.Tags.Contains("COLOR:yellow")).Take(power).ToArray();
            Assert.Equal(power, recycled.Length);
            var taps = runes.Except(recycled).Take(mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
            var play = new PlayCardCommand(source, cardNo, [], Destination: location,
                OptionalCosts: [.. taps, .. recycled.Select(rune => $"RECYCLE_RUNE:{rune.ObjectId}")]);
            var quote = await game.Quote(player, play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act(player, play);
        }

        JsonElement ChoicePrompt()
        {
            var candidate = Assert.Single(game.PromptFor(player).Candidates!,
                row => row.Enabled && row.Action == CommandTypes.ChooseCards);
            return JsonSerializer.SerializeToElement(candidate.Metadata, JsonSerializerOptions.Web);
        }

        static IEnumerable<string> ChoiceIds(JsonElement prompt) => prompt.GetProperty("legalObjectIds")
            .EnumerateArray().Select(choice => choice.GetString()!);

        Task Choose(JsonElement prompt, string id) => game.Act(player, new ChooseCardsCommand(
            prompt.GetProperty("choiceId").GetString()!, prompt.GetProperty("choiceWindow").GetString()!, [id]));
    }
}
