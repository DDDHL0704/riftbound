using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

/// <summary>Two printings of one card do the same, also when their texts are worded differently.</summary>
public sealed class AlternatePrintTests
{
    // UNL-060: "When I hold, draw 1." UNL-087: hold effects of its player here trigger one more time.
    [Theory]
    [InlineData("UNL-060/219", false, 2)] [InlineData("UNL-060a/219", false, 2)]
    [InlineData("UNL-060/219", true, 3)] [InlineData("UNL-060a/219", true, 3)]
    public async Task EitherVilemawDrawsWhenItHolds(string card, bool withGolem, int drawn)
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "HOST", card, "P1", "BATTLEFIELD", "BF");
        if (withGolem) state = RadGearTestPosition.Put(state, "GOLEM", "UNL-087/219", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(state);
        await game.Act("P1", new EndTurnCommand());
        await Pass(game);
        await game.Act("P2", new EndTurnCommand());
        await Pass(game);
        Assert.Equal(("P1", MatchPhases.Main), (game.State.TurnPlayerId, game.State.Phase));
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        Assert.Equal(drawn, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }

    // A table that lists cards by number finds the other printings by their text. A printing worded differently has to be listed too.
    [Fact]
    public void ACardListedByNumberIsListedInEveryWording()
    {
        var tables = Directory.GetFiles(Path.Combine(Root(), "src", "Riftbound.Engine"), "*.cs", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetFileName(path), Source: File.ReadAllText(path)))
            .Where(file => file.Source.Contains("OfficialCardSourceIdentityGroups.BuildByRepresentativeCardNo(", StringComparison.Ordinal)).ToArray();
        Assert.Contains(tables, table => table.Name == "CoreRuleEngine.Hold.cs");
        var wordings = Wordings.Value;
        Assert.Contains(wordings, card => card.Any(numbers => numbers.Contains("UNL-060a/219")));
        foreach (var (name, source) in tables)
        foreach (var card in wordings)
        {
            var listed = card.Where(numbers => numbers.Any(no => source.Contains($"\"{no}\"", StringComparison.Ordinal))).ToArray();
            Assert.True(listed.Length == 0 || listed.Length == card.Length, $"{name} lists only {string.Join(", ", listed.SelectMany(numbers => numbers))}");
        }
    }

    [Fact]
    public void TheRegistryDescribesEveryWordingAlike()
    {
        foreach (var card in Wordings.Value)
        {
            var descriptions = card.SelectMany(numbers => numbers).Where(no => CardBehaviorRegistry.TryGetByCardNo(no, out _)).Select(no => {
                CardBehaviorRegistry.TryGetByCardNo(no, out var behavior);
                return (No: no, Text: MatchStateHasher.HashValue(behavior with { CardNo = "", DisplayName = "", EffectKind = "" }));
            }).ToArray();
            Assert.True(descriptions.DistinctBy(entry => entry.Text).Count() <= 1, string.Join(", ", descriptions.Select(entry => entry.No)));
        }
    }

    /// <summary>Cards that have more than one wording: for each, the card numbers of every wording.</summary>
    private static readonly Lazy<string[][][]> Wordings = new(() =>
    {
        var cards = OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult().Cards
            .GroupBy(card => (card.CardName, card.SubTitle, card.Energy, card.Power))
            .Select(card => (Left: card.Select(print => OfficialCardSourceIdentityGroups.NormalizeCardNo(print.CardNo)).ToHashSet(), Wordings: new List<string[]>()))
            .ToArray();
        // One more wording of every card at a time.
        while (cards.Any(card => card.Left.Count > 0))
        {
            var groups = OfficialCardSourceIdentityGroups.BuildByRepresentativeCardNo(cards.Select(card => card.Left.FirstOrDefault()));
            foreach (var card in cards.Where(card => card.Left.Count > 0))
            {
                card.Wordings.Add(groups[card.Left.First()].ToArray());
                card.Left.ExceptWith(card.Wordings[^1]);
            }
        }
        return cards.Where(card => card.Wordings.Count > 1).Select(card => card.Wordings.ToArray()).ToArray();
    });

    private static async Task Pass(Driver game)
    {
        while (true)
        {
            if (ResolutionResult.HasOpenOrderTriggersWindow(game.State))
                await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
            else if (game.State.PriorityPlayerId is { } player) await game.Act(player, new PassPriorityCommand());
            else return;
        }
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Riftbound.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Could not locate the repository root.");
    }
}
