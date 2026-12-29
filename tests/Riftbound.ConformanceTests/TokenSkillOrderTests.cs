using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class TokenSkillOrderTests
{
    [Theory]
    [InlineData("SONG1", "SONG2")]
    [InlineData("SONG2", "SONG1")]
    public async Task CanSpendEitherCopiedSkillFirst(string first, string second)
    {
        var state = Put(Create(), "Z", "UNL-086/219", "P1", "BATTLEFIELD", "BF");
        foreach (var song in new[] { "SONG1", "SONG2" }) state = Put(state, song, "SFD·059/221", "P1", "BASE");
        var game = new Driver(Put(state, "CREATE", "UNL-069/219", "P1", "HAND"));
        foreach (var song in new[] { "SONG1", "SONG2" })
        {
            await game.Act("P1", new AssembleEquipmentCommand(song, "Z", ["ASSEMBLE_GREEN"]));
            await game.Top();
        }
        await game.Act("P1", new PlayCardCommand("CREATE", "UNL-069/219", []));
        await game.Top();
        Assert.Equal(new[] { "SONG1", "SONG2", "Z" }, game.State.PendingCardChoice!.LegalObjectIds);
        await Choose(first);
        Assert.DoesNotContain(first, game.State.PendingCardChoice!.LegalObjectIds);
        Assert.Contains(second, game.State.PendingCardChoice.LegalObjectIds);
        await Choose(second);
        Assert.Equal("Z", Assert.Single(game.State.PendingCardChoice!.LegalObjectIds));
        await Choose("Z");
        await game.PlaceTokensInBase();
        Assert.Equal(5, OfficialTokenReplacementTests.Tokens(game.State).Length);

        async Task Choose(string source)
        {
            var choice = game.State.PendingCardChoice!;
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [source]));
        }
    }
}
