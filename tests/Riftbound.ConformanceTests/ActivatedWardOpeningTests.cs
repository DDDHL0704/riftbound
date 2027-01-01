using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Run = Riftbound.ConformanceTests.SealedSubmittedOpeningTests.Run;

namespace Riftbound.ConformanceTests;

public sealed class ActivatedWardOpeningTests
{
    [Theory]
    [InlineData(ActivatedWardWalk.Legend)]
    [InlineData(ActivatedWardWalk.Unit)]
    [InlineData(ActivatedWardWalk.Equipment)]
    public Task EnemyWardMustBePaidBeforeActivation(string source) => ActivatedWardWalk.Play(source, null);
}

public static class ActivatedWardWalk
{
    internal const string Legend = "OGN·267/298", Unit = "UNL-001/219", Equipment = "OGN·090/298";
    private const string Poro = "OGN·013/298", Recall = "OGN·104/298", KaiSa = "OGN·247/298";

    public static IEnumerable<string> Sources => [Legend, Unit, Equipment];

    public static async Task Play(string sourceNo, Action<int, MatchState, string, GameCommand, ResolutionResult>? observe)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var run = new Run(options: MatchSessionOptions.ForOpeningRule(OpeningRules.Standard));
        await run.Join("alice");
        await run.Join("bob");
        async Task<ResolutionResult> Act(string player, GameCommand command)
        {
            var before = run.State;
            var result = await run.Act(player, command);
            observe?.Invoke(1, before, player, command, result);
            return result;
        }
        async Task Submit(string player, HashSet<string> cards)
        {
            var deck = new ConstructedTargets(catalog, cards).Deck(424242, 0);
            await Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck,
                deck.RuneDeck, ["OGN·294/298", "OGN·296/298", "OGN·297/298"]));
        }
        await Submit("alice", sourceNo switch
        {
            Legend => [Legend], Unit => [KaiSa, Unit, Recall], _ => [KaiSa, Equipment]
        });
        await Submit("bob", [KaiSa, Poro]);
        await Act("alice", new ReadyCommand());
        await Act("bob", new ReadyCommand());
        var first = run.State.ActivePlayerId;
        await Act(first, new MulliganCommand([]));
        await Act(first == "alice" ? "bob" : "alice", new MulliganCommand([]));

        string? Hand(string player, string no) => run.State.PlayerZones[player].Hand
            .FirstOrDefault(id => run.State.CardObjects[id].CardNo == no);
        string[] Ready(string player) => run.State.PlayerZones[player].Base.Where(id =>
            run.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard) && !run.State.CardObjects[id].IsExhausted).ToArray();
        async Task ResolveTo(int remaining)
        {
            while (run.State.StackItems.Count > remaining)
                await Act(run.State.PriorityPlayerId!, new PassPriorityCommand());
        }
        async Task Cast(string player, string no, int mana, params string[] targets)
        {
            await Act(player, new PlayCardCommand(Hand(player, no)!, no, targets,
                OptionalCosts: Ready(player).Take(mana).Select(id => "TAP_RUNE:" + id).ToArray()));
            await ResolveTo(no == Recall ? 1 : 0);
        }

        // Draw naturally. Neither player moves to a battlefield, so no conquest can end the attempt.
        string? source = sourceNo == Legend ? run.State.PlayerZones["alice"].LegendZone.Single() : null;
        string? target = null;
        for (int turn = 0; turn < 72; turn++)
        {
            var player = run.State.TurnPlayerId;
            if (player == "bob" && target == null && Hand(player, Poro) != null)
            {
                await Cast(player, Poro, 2);
                target = run.State.PlayerZones[player].Base.Single(id => run.State.CardObjects[id].CardNo == Poro);
            }
            if (player == "alice" && target != null && (sourceNo != Unit || Hand(player, Recall) != null))
            {
                if (source == null && Hand(player, sourceNo) != null && Ready(player).Length >= (sourceNo == Unit ? 7 : 2))
                {
                    await Cast(player, sourceNo, sourceNo == Unit ? 5 : 1);
                    source = run.State.PlayerZones[player].Base.Single(id => run.State.CardObjects[id].CardNo == sourceNo);
                }
                if (source != null && !run.State.CardObjects[source].IsExhausted) break;
            }
            await Act(player, new EndTurnCommand());
        }
        Assert.NotNull(source);
        Assert.NotNull(target);
        GameCommand activation = sourceNo == Legend
            ? new LegendActCommand(source, LegendActionAbilityCatalog.MissFortuneLegendAbilityId, [target])
            : new ActivateAbilityCommand(source, P4ActivatedAbilityCatalog.GetAll().Single(a => a.SourceCardNo == sourceNo).AbilityId, [target]);

        // CN 405.2 applies to triggers only. An unpaid activation must leave the source ready.
        var hash = MatchStateHasher.Hash(run.State);
        var unpaid = await run.Live.SubmitAsync("alice", "unpaid", activation,
            JsonSerializer.SerializeToElement(activation, activation.GetType(), JsonSerializerOptions.Web), default);
        Assert.False(unpaid.Accepted);
        Assert.Equal(ErrorCodes.InsufficientCost, unpaid.ErrorCode);
        Assert.Equal(hash, MatchStateHasher.Hash(unpaid.State));
        Assert.False(unpaid.State.CardObjects[source].IsExhausted);
        Assert.Empty(unpaid.State.StackItems);
        Assert.Equal(2, unpaid.State.CardObjects[target].Power);

        await Act("alice", new RecycleRuneCommand(Ready("alice").First()));
        Assert.Equal(1, run.State.RunePools["alice"].TotalPower);
        var paid = await Act("alice", activation);
        var cost = Assert.Single(paid.Events, e => e.Kind == "COST_PAID");
        Assert.Equal(1, cost.Payload["totalPowerCost"]);
        Assert.Equal(0, run.State.RunePools["alice"].TotalPower);
        Assert.True(run.State.CardObjects[source].IsExhausted);
        Assert.Single(run.State.StackItems);
        Assert.Equal(2, run.State.CardObjects[target].Power);
        await run.Cold();
        if (sourceNo == Unit)
        {
            // CN 407.4–5. Return the actual source while its ability is already on the chain.
            await Cast("alice", Recall, 1, source);
            Assert.NotNull(Hand("alice", Unit));
            Assert.DoesNotContain(source, run.State.PlayerZones["alice"].Base);
            Assert.Single(run.State.StackItems);
            Assert.Equal(2, run.State.CardObjects[target].Power);
            await run.Cold();
        }
        await ResolveTo(0);
        var poro = run.State.CardObjects[target];
        if (sourceNo == Legend) Assert.Contains("ROAM", poro.UntilEndOfTurnEffects);
        else
        {
            Assert.Equal(sourceNo == Unit ? 5 : 1, poro.Power);
            Assert.Equal(source, Assert.Single(poro.UntilEndOfTurnPowerModifiers).SourceObjectId);
        }
        await run.Cold();
    }
}
