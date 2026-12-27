using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class SealedSubmittedOpeningTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task AcceptedSealedDeckIsReturnedOnlyToItsOwnerDuringPreparation(int bestOf)
    {
        var run = new Run(bestOf);
        await run.Join("alice");
        await run.Join("bob");
        await run.Choose();
        var battlefieldCount = bestOf == 3 ? 1 : 3;
        var aliceDeck = await Deck(run.State.PlayerSealedPools!["alice"], true, true, battlefieldCount);
        var bobDeck = await Deck(run.State.PlayerSealedPools!["bob"], false, false, battlefieldCount);

        await run.Act("alice", Command(aliceDeck));
        AssertOwnDeck(run.Live.SnapshotFor("alice"), aliceDeck, run.State.PlayerSealedPools!["alice"]);
        Assert.Null(run.Live.SnapshotFor("bob").OpeningSetup?.OwnDeck);
        Assert.Null(ResolutionResult.BuildSpectatorSnapshot(run.State).OpeningSetup?.OwnDeck);
        var duplicate = Command(aliceDeck);
        var rejected = await run.Live.SubmitDeckAsync("alice", "identical-submission", duplicate, Raw(duplicate), default);
        Assert.False(rejected.Accepted);
        Assert.Equal("玩家已经提交相同卡组。", rejected.ErrorMessage);
        await run.Cold();
        AssertOwnDeck(run.Live.SnapshotFor("alice"), aliceDeck, run.State.PlayerSealedPools!["alice"]);

        await run.Act("bob", Command(bobDeck));
        AssertOwnDeck(run.Live.SnapshotFor("alice"), aliceDeck, run.State.PlayerSealedPools!["alice"]);
        AssertOwnDeck(run.Live.SnapshotFor("bob"), bobDeck, run.State.PlayerSealedPools!["bob"]);
        foreach (var snapshot in new[] { ResolutionResult.BuildSpectatorSnapshot(run.State),
            MatchReplayRedactor.BuildSpectatorFrame(run.Journal.Entries[^1]).SpectatorSnapshot })
            Assert.Null(snapshot.OpeningSetup?.OwnDeck);

        if (bestOf == 1) return;

        await run.Act("alice", new ReadyCommand());
        await run.Act("bob", new ReadyCommand());
        await run.Act("alice", new SurrenderCommand());
        await run.Choose();
        Assert.Null(run.Live.SnapshotFor("alice").OpeningSetup?.OwnDeck);
        var nextGameDeck = await Deck(run.State.PlayerSealedPools!["alice"], false, false, 1);
        Assert.NotEqual(JsonSerializer.Serialize(aliceDeck, Json), JsonSerializer.Serialize(nextGameDeck, Json));
        await run.Act("alice", Command(nextGameDeck));
        AssertOwnDeck(run.Live.SnapshotFor("alice"), nextGameDeck, run.State.PlayerSealedPools!["alice"]);
        Assert.Null(run.Live.SnapshotFor("bob").OpeningSetup?.OwnDeck);
        Assert.Null(ResolutionResult.BuildSpectatorSnapshot(run.State).OpeningSetup?.OwnDeck);
    }

    private static void AssertOwnDeck(SnapshotDto snapshot, OfficialDecklist expected, SealedPoolGeneration pool)
    {
        var ownDeck = Assert.IsType<OpeningDeckDto>(snapshot.OpeningSetup?.OwnDeck);
        Assert.Equal(expected.LegendCardNo, ownDeck.LegendCardNo);
        Assert.Equal(expected.ChampionCardNo, ownDeck.ChampionCardNo);
        Assert.Equal(expected.Battlefields, ownDeck.Battlefields);
        Assert.Equal(expected.RuneDeck, ownDeck.RuneDeck);
        Assert.Equal(expected.MainDeck, ownDeck.MainDeck);
        var configured = expected.MainDeck.Concat(expected.RuneDeck).Concat(expected.Battlefields)
            .Append(expected.LegendCardNo).Concat(expected.AdditionalLegendCardNos ?? []).ToList();
        var remaining = pool.Pool.OrderBy(card => card.Key, StringComparer.Ordinal)
            .SelectMany(card => Enumerable.Repeat(card.Key, card.Value))
            .Where(card => !configured.Remove(card));
        Assert.Equal(remaining, ownDeck.Sideboard);
        Assert.Equal(ownDeck.Sideboard, snapshot.OpeningSetup!.Sideboard);
        var wire = JsonSerializer.SerializeToElement(ownDeck, Json);
        Assert.Equal(new[] { "additionalLegendCardNos", "battlefields", "championCardNo", "legendCardNo",
                "mainDeck", "runeDeck", "sideboard" },
            wire.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }
}
