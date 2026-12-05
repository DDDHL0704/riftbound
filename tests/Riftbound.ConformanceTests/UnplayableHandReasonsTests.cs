using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class UnplayableHandReasonsTests
{
    private const string Draw = "VEN·049";
    private const string Swift = "UNL-007/219";
    private const string Response = "OGN·048/298";
    private const string ReasonsKey = "unplayableSources";
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpponentsTurnDistinguishesOrdinaryAndSwiftSpellsInFocus(bool hasSwift)
    {
        var initial = AddHand(RadSpellDuelReactionTests.Position(), "P2-ORDINARY-HAND-SPELL", Draw, "P2");
        if (hasSwift)
            initial = AddHand(initial, "P2-SWIFT-HAND-SPELL", Swift, "P2");
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await RadSpellDuelReactionTests.OpenDuel(game);
        await game.Act("P1", new PassFocusCommand());

        var prompt = game.PromptFor("P2");
        Assert.Equal("P1", game.State.TurnPlayerId);
        Assert.True(prompt.Actionable);
        Assert.Equal(PromptTypes.SpellDuelFocus, prompt.View?.Type);
        Assert.Equal(hasSwift, prompt.Actions.Contains(CommandTypes.PlayCard));
        var play = PlayCandidate(prompt);
        Assert.Equal(hasSwift, play.Enabled);
        Assert.Equal(hasSwift ? ["P2-SWIFT-HAND-SPELL"] : Array.Empty<string>(), play.Sources!.Select(source => source.Id));
        var requirements = JsonSerializer.SerializeToElement(play.Metadata, Wire).GetProperty("sourceRequirements");
        Assert.Equal(hasSwift ? 1 : 0, requirements.GetArrayLength());
        AssertReason(prompt, "P2-ORDINARY-HAND-SPELL", "TIMING");
        Assert.Single(Reasons(prompt));

        var opponentPrompt = JsonSerializer.Serialize(game.PromptFor("P1"), Wire);
        Assert.DoesNotContain(ReasonsKey, opponentPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("P2-ORDINARY-HAND-SPELL", opponentPrompt, StringComparison.Ordinal);
        var opponentSnapshot = JsonSerializer.Serialize(game.SnapshotFor("P1"), Wire);
        Assert.DoesNotContain(ReasonsKey, opponentSnapshot, StringComparison.Ordinal);
        Assert.DoesNotContain("P2-ORDINARY-HAND-SPELL", opponentSnapshot, StringComparison.Ordinal);
        Assert.DoesNotContain(ReasonsKey, JsonSerializer.Serialize(game.SnapshotFor("P2"), Wire), StringComparison.Ordinal);

        await game.ColdCheckpoint();
        Assert.Equal(JsonSerializer.Serialize(prompt, Wire), JsonSerializer.Serialize(game.PromptFor("P2"), Wire));
        if (hasSwift)
        {
            await game.Act("P2", new PlayCardCommand("P2-SWIFT-HAND-SPELL", Swift, ["HOST"]));
            Assert.Contains(game.State.StackItems, item => item.SourceObjectId == "P2-SWIFT-HAND-SPELL");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGrantedReactionUsesTheActualTimingInAnOpenOrClosedDuel(bool closed)
    {
        var initial = RadSpellDuelReactionTests.Position();
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await RadSpellDuelReactionTests.OpenDuel(game);
        if (closed)
            await game.Act("P1", new PlayCardCommand("OPEN", Response, []));

        var prompt = game.PromptFor("P1");
        Assert.Equal(closed ? PromptTypes.StackPriority : PromptTypes.SpellDuelFocus, prompt.View?.Type);
        var play = PlayCandidate(prompt);
        Assert.True(play.Enabled);
        Assert.Contains(play.Sources!, source => source.Id == "SPELL");
        Assert.DoesNotContain(Reasons(prompt), reason => reason.GetProperty("objectId").GetString() == "SPELL");
        await game.Act("P1", new PlayCardCommand("SPELL", Draw, []));
        Assert.Contains(game.State.StackItems, item => item.SourceObjectId == "SPELL");
    }

    [Theory]
    [InlineData("mana", Draw, "COST")]
    [InlineData("power", "RAD·063/167", "COST")]
    [InlineData("ward", Swift, "COST")]
    [InlineData("experience", "UNL-140/219", "COST")]
    [InlineData("additional", "UNL-142/219", "COST")]
    [InlineData("target", Swift, "NO_TARGET")]
    [InlineData("target-and-mana", Swift, "NO_TARGET")]
    public void ExplainsCostAndTargetFailuresFromThePlayCandidateChecks(string branch, string cardNo, string code)
    {
        var initial = VenUnitEntryBasicTests.Position(cardNo);
        if (branch == "additional")
        {
            var zones = initial.PlayerZones["P1"];
            initial = initial with
            {
                PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones)
                {
                    ["P1"] = zones with { Base = ["GEAR"], Graveyard = [..zones.Graveyard, "ALLY"] }
                },
                ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations)
                {
                    ["ALLY"] = new("P1", "GRAVEYARD")
                }
            };
        }
        if (branch is "experience" or "ward")
        {
            initial = RadUnitEffectTestFixture.Place(initial, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
            var enemy = initial.CardObjects["ENEMY"];
            initial = initial with
            {
                CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects)
                {
                    ["ENEMY"] = branch == "experience" ? enemy with { Power = 5 }
                        : enemy with { Tags = [..enemy.Tags, CardObjectTags.Spellshield] }
                }
            };
        }
        var pool = branch switch
        {
            "mana" or "target-and-mana" => RunePool.Empty,
            "power" => new RunePool(20, 0),
            "ward" => new RunePool(20, PrintedCostFixture.Power(Swift)),
            _ => initial.RunePools["P1"]
        };
        initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P1"] = pool } };

        var game = new Driver(initial);
        var prompt = game.PromptFor("P1");
        Assert.False(PlayCandidate(prompt).Enabled);
        AssertReason(prompt, "UNIT", code);
    }

    [Fact]
    public async Task ResolvedProhibitionBlocksAnOtherwiseLegalReactionBeforeTargetsOrCosts()
    {
        const string brinhil = "OGN·026/298";
        var initial = AddHand(VenUnitEntryBasicTests.Position(brinhil), "OPEN-CHAIN", Response);
        initial = AddHand(initial, "P2-BLOCKED-REACTION", Response, "P2");
        initial = AddHand(initial, "P2-BLOCKED-ORDINARY", Draw, "P2");
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };

        await game.Act("P1", new PlayCardCommand("UNIT", brinhil, [], Destination: "BASE"));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("OPEN-CHAIN", Response, []));
        if (game.State.PriorityPlayerId != "P2")
            await game.Act("P1", new PassPriorityCommand());

        var prompt = game.PromptFor("P2");
        Assert.Equal(PromptTypes.StackPriority, prompt.View?.Type);
        Assert.False(PlayCandidate(prompt).Enabled);
        var reason = AssertReason(prompt, "P2-BLOCKED-REACTION", "PROHIBITED");
        Assert.Contains("本回合内不能打出卡牌", reason, StringComparison.Ordinal);
        AssertReason(prompt, "P2-BLOCKED-ORDINARY", "TIMING");
    }

    [Fact]
    public async Task ChoiceUsesATimingReasonAndReconnectionKeepsTheSamePrivatePrompt()
    {
        const string entry = "VEN·026";
        var initial = AddHand(VenUnitEntryBasicTests.Position(entry), "WAITING-HAND-SPELL", Draw);
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await game.Act("P1", new PlayCardCommand("UNIT", entry, [], Destination: "BASE"));
        Assert.NotNull(game.State.PendingCardChoice);

        var session = MatchSession.CreateDevelopmentResume(game.State, new CoreRuleEngine(),
            NoopMatchJournal.Instance, NoopMatchPlayerStore.Instance);
        var seat = await session.EnsurePlayerAsync("P1", default);
        var prompt = session.PromptFor("P1");
        Assert.DoesNotContain(CommandTypes.PlayCard, prompt.Actions);
        Assert.False(PlayCandidate(prompt).Enabled);
        AssertReason(prompt, "WAITING-HAND-SPELL", "TIMING");
        var reconnected = await session.ReconnectPlayerAsync("P1", seat.ReconnectToken, default);
        Assert.Equal(prompt.PlayerId, reconnected.PlayerId);
        Assert.Equal(JsonSerializer.Serialize(prompt, Wire), JsonSerializer.Serialize(session.PromptFor("P1"), Wire));
    }

    [Fact]
    public void UnknownCardBehaviorUsesOther()
    {
        var initial = VenUnitEntryBasicTests.Position(Draw);
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = initial.CardObjects["UNIT"] with { CardNo = "unknown-card" }
        } };
        var game = new Driver(initial);

        AssertReason(game.PromptFor("P1"), "UNIT", "OTHER");
    }

    private static MatchState AddHand(MatchState state, string id, string no, string player = "P1")
        => HandDiscardObserverTests.Put(state, id, no, player, "HAND");

    private static ActionPromptCandidateDto PlayCandidate(ActionPromptDto prompt)
        => Assert.Single(prompt.Candidates!, candidate => candidate.Action == CommandTypes.PlayCard);

    private static JsonElement[] Reasons(ActionPromptDto prompt)
        => PlayCandidate(prompt).Metadata!.TryGetValue(ReasonsKey, out var reasons)
            ? JsonSerializer.SerializeToElement(reasons, Wire).EnumerateArray().ToArray()
            : [];

    private static string AssertReason(ActionPromptDto prompt, string objectId, string code)
    {
        var reason = Assert.Single(Reasons(prompt), entry => entry.GetProperty("objectId").GetString() == objectId);
        Assert.Equal(code, reason.GetProperty("code").GetString());
        var message = Assert.IsType<string>(reason.GetProperty("message").GetString());
        Assert.EndsWith("。", message, StringComparison.Ordinal);
        return message;
    }
}
