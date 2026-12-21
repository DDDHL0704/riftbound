using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class GameEventPrivacyTests
{
    private const string Card = "P1-PRIVATE-CARD";
    private const string Face = "OGN·121/298";

    [Theory]
    [InlineData("HAND", "CARD_RETURNED_TO_HAND", false)]
    [InlineData("HAND", "CARD_ADDED_TO_HAND", false)]
    [InlineData("MAIN_DECK", "CARDS_RECYCLED", false)]
    [InlineData("RUNE_DECK", "CARDS_RECYCLED", false)]
    [InlineData("STACK", "STACK_ITEM_ADDED", true)]
    [InlineData("BATTLEFIELD", "CARD_HIDDEN", true)]
    public void HiddenIdentityIsRemovedFromReferencesPayloadAndText(string zone, string kind, bool faceDown)
    {
        var state = Position(zone, faceDown);
        var name = OfficialCardSourceIdentityGroups.DisplayName(Face);
        var original = new GameEvent(kind, $"处理{name}", new Dictionary<string, object?>
        {
            ["playerId"] = "P1",
            ["stackItemId"] = $"STACK-1-{Card}",
            ["stackItemIds"] = new[] { $"STACK-1-{Card}" },
            ["sourceObjectId"] = Card,
            ["cardNo"] = Face,
            ["nested"] = new { targetObjectId = Card, targetCardNo = Face, targetCardName = name },
            ["cardIds"] = new[] { Card }
        });
        var opponent = Assert.Single(GameEventObjectRefProjector.ProjectEvents([original], state, "P2"));
        var serialized = JsonSerializer.Serialize(opponent, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.DoesNotContain(Card, serialized);
        Assert.DoesNotContain(Face, serialized);
        Assert.DoesNotContain(name, opponent.Description);
        foreach (var viewer in new string?[] { null, "P2" })
        {
            var frame = ResolutionResult.BuildViewingFrame(state, [original], 1, state.Tick, selfPlayerId: viewer);
            var line = Assert.Single(frame.Events);
            Assert.Equal(opponent.Description, line.Description);
            Assert.DoesNotContain(name, line.Description);
            Assert.DoesNotContain(Card, JsonSerializer.Serialize(line));
            Assert.DoesNotContain(Face, JsonSerializer.Serialize(line));
        }
        Assert.All(opponent.ObjectRefs!, reference => Assert.True(reference.IsHidden && reference.CardNo is null));
        Assert.Equal("STACK-1-HIDDEN", opponent.Payload["stackItemId"]);
        Assert.Equal(["STACK-1-HIDDEN"], Assert.IsType<string[]>(opponent.Payload["stackItemIds"]));
        if (zone is "HAND" or "BATTLEFIELD")
        {
            var owner = Assert.Single(GameEventObjectRefProjector.ProjectEvents([original], state, "P1"));
            Assert.Contains(owner.ObjectRefs!, reference => reference.ObjectId == Card && reference.CardNo == Face);
            Assert.Equal(Face, owner.Payload["cardNo"]);
            Assert.Equal(original.Description, owner.Description);
        }
    }

    [Fact]
    public void ARevealCanBeLoggedAfterTheCardIsAlreadyBackInHand()
    {
        var state = Position("HAND", false);
        var reveal = new GameEvent("CARD_REVEALED", "展示一张牌", new Dictionary<string, object?>
        {
            ["cardObjectId"] = Card,
            ["cardNo"] = Face
        });
        var returned = new GameEvent("CARD_RETURNED_TO_HAND", "返回手牌", new Dictionary<string, object?>
        {
            ["targetObjectId"] = Card
        });
        var events = GameEventObjectRefProjector.ProjectEvents([reveal, returned], state, "P2");
        var shown = Assert.Single(events[0].ObjectRefs!, reference => reference.Role == "展示");
        Assert.Equal(Face, shown.CardNo);
        Assert.Equal("HIDDEN", events[1].Payload["targetObjectId"]);
        Assert.Null(Assert.Single(events[1].ObjectRefs!).CardNo);
        var owner = GameEventObjectRefProjector.ProjectEvents([returned], state, "P1");
        Assert.Equal(Face, Assert.Single(Assert.Single(owner).ObjectRefs!).CardNo);
    }

    [Fact]
    public async Task HistoryUsesEachEventsOriginalDisclosureForBothViewers()
    {
        var state = Position("HAND", false);
        var session = new MatchSession(state, new HandDisclosureEngine(), NoopMatchJournal.Instance);
        await session.SubmitAsync("P1", "private", new PassCommand(), null, default);
        await session.SubmitAsync("P1", "public", new PassCommand(), null, default);

        foreach (var player in new[] { "P1", "P2" })
        {
            var page = await session.ReadEventHistoryAsync(player, 0, 100, default);
            Assert.Equal(2, page.Batches.Count);
            var drawn = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<GameEvent>>(page.Batches[0].Payload));
            var shown = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<GameEvent>>(page.Batches[1].Payload));
            Assert.Equal(player == "P1" ? Face : null, Assert.Single(drawn.ObjectRefs!).CardNo);
            if (player == "P2") Assert.Equal("HIDDEN", drawn.Payload["cardObjectId"]);
            Assert.Contains(shown.ObjectRefs!, reference => reference.Role == "展示" && reference.CardNo == Face);
        }
    }

    private sealed class HandDisclosureEngine : IRuleEngine
    {
        public ValueTask<ResolutionResult> ResolveAsync(MatchState state, PlayerIntent intent, GameCommand command,
            CancellationToken cancellationToken)
        {
            var kind = state.Tick == 7 ? "CARD_DRAWN" : "CARD_REVEALED";
            var gameEvent = new GameEvent(kind, "处理一张牌", new Dictionary<string, object?>
            {
                ["playerId"] = intent.PlayerId,
                ["cardObjectId"] = Card,
                ["cardNo"] = Face
            });
            var next = state with { Tick = state.Tick + 1 };
            return ValueTask.FromResult(new ResolutionResult(true, null, next, [gameEvent],
                ResolutionResult.BuildSnapshots(next), ResolutionResult.BuildPrompts(next)));
        }
    }

    private static MatchState Position(string zone, bool faceDown)
    {
        return new MatchState("event-privacy", 7, 2, "P1",
            new Dictionary<string, string> { ["P1"] = "P1", ["P2"] = "P2" },
            status: MatchStatuses.InProgress,
            cardObjects: new Dictionary<string, CardObjectState>
            {
                [Card] = new(Card, isFaceDown: faceDown, cardNo: Face, ownerId: "P1", controllerId: "P1")
            },
            objectLocations: new Dictionary<string, ObjectLocationState> { [Card] = new("P1", zone) },
            playerZones: new Dictionary<string, PlayerZones>
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Hand = zone == "HAND" ? [Card] : [],
                    Battlefields = zone == "BATTLEFIELD" ? [Card] : [],
                    MainDeck = zone == "MAIN_DECK" ? [Card] : [],
                    RuneDeck = zone == "RUNE_DECK" ? [Card] : []
                },
                ["P2"] = PlayerZones.Empty
            });
    }
}
