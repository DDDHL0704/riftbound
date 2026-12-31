using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BrushFirstEventOpeningTests
{
    private const string Tree = "OGN·292/298", Spring = "UNL-215/219", Sanctum = "RAD·159/167";
    private const string Poro = "OGN·210/298", Sergeant = "OGN·219/298";

    [Theory]
    [InlineData(Tree, "UNL-031/219")]
    [InlineData(Spring, "OGN·241/298")]
    [InlineData(Sanctum, "SFD·163/221")]
    public async Task AnEventInResponseToBrushReturnCountsWithoutTriggeringTheReplacedSkill(
        string original, string reaction)
    {
        var game = await Game.Start("brush-first", "OGN·276/298", original,
            p1Roles: ("UNL-195/219", "UNL-177/219"),
            p1MainCards: [Poro, Poro, Poro, reaction, reaction, reaction, Sergeant, Sergeant, Sergeant],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(), seed: Game.EarlyPairsSeed);
        var field = game.Battlefield("P2", original);
        for (var i = 0; i < 5; i++) await game.Round();
        var ally = await PlayToBase(Poro, 2);
        string[] group = original == Sanctum
            ? [ally, await PlayToBase(Sergeant, 4), await PlayToBase(Sergeant, 4)] : [ally];
        await game.Round();
        await game.Act("P1", new MoveUnitCommand(ally, "BASE", $"BATTLEFIELD:{field}", SourceObjectIds: group));
        while (game.State.FocusPlayerId is { } player) await game.Act(player, new PassFocusCommand());
        await Confirm("HOLD_IVERN", [Assert.Single(game.State.PlayerZones["P1"].LegendZone)]);
        await game.PassResponses();
        Assert.Equal(P6TokenFactoryCatalog.BrushBattlefieldTokenCardNo, game.State.CardObjects[field].CardNo);

        // Scoring at the start of the next turn gives a window to act on both faces this turn.
        await game.Round();
        if (game.PromptFor("P1").EnabledActions().Contains(CommandTypes.OrderTriggers))
        {
            var order = Assert.Single(game.PromptFor("P1").Candidates!,
                c => c.Enabled && c.Action == CommandTypes.OrderTriggers);
            var ids = JsonSerializer.SerializeToElement(order.Metadata).GetProperty("orderedTriggerIds").Deserialize<string[]>();
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
        }
        if (game.State.PendingCardChoice?.EffectKind == "HOLD_IVERN") await Confirm("HOLD_IVERN", []);
        await Confirm("HOLD_BRUSH_RETURN", [field]);
        if (game.State.PendingCardChoice?.EffectKind == "HOLD_IVERN") await Confirm("HOLD_IVERN", []);
        var turn = game.State.TurnNumber;
        Assert.Equal("BRUSH_RETURN", Assert.Single(game.State.StackItems).HeldContext!.Kind);
        var start = game.Events.Count();
        await PlayHere(1);
        Assert.Equal(P6TokenFactoryCatalog.BrushBattlefieldTokenCardNo, game.State.CardObjects[field].CardNo);
        await game.RestoreFromJournal();
        await game.PassResponses();
        Assert.Equal(original, game.State.CardObjects[field].CardNo);
        Assert.Equal(turn, game.State.TurnNumber);
        await PlayHere(2);
        Assert.DoesNotContain(game.Events.Skip(start), ev => ev.Kind == "TRIGGER_QUEUED"
            && Equals(ev.Payload.GetValueOrDefault("sourceObjectId"), field));
        await game.Replay();

        string Hand(string no) => game.State.PlayerZones["P1"].Hand.First(id => game.State.CardObjects[id].CardNo == no);

        string[] Pay(int cost, bool yellow = false)
        {
            var runes = game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
                .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
            var recycle = yellow ? runes.First(c => c.Tags.Contains($"COLOR:{RuneTrait.Yellow}")) : null;
            var taps = runes.Where(c => c != recycle).Take(cost).Select(c => $"TAP_RUNE:{c.ObjectId}");
            return recycle is null ? taps.ToArray() : [.. taps, $"RECYCLE_RUNE:{recycle.ObjectId}"];
        }

        async Task<string> PlayToBase(string no, int mana)
        {
            var id = Hand(no);
            await game.Act("P1", new PlayCardCommand(id, no, [], Destination: "BASE", OptionalCosts: Pay(mana)));
            await game.PassResponses();
            return id;
        }

        async Task Confirm(string kind, string[] selection)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(kind, choice.EffectKind);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, selection));
        }

        async Task PlayHere(int occurrence)
        {
            var handSize = game.State.PlayerZones["P1"].Hand.Count;
            var id = Hand(reaction);
            var depth = game.State.StackItems.Count;
            await game.Act("P1", original switch {
                Tree => new PlayCardCommand(id, reaction, [ally], OptionalCosts: Pay(1)),
                Spring => new PlayCardCommand(id, reaction, [], Destination: $"BATTLEFIELD:{field}", OptionalCosts: Pay(3, true)),
                _ => new PlayCardCommand(id, reaction, [group[occurrence], ally], OptionalCosts: Pay(2))
            });
            while (game.State.StackItems.Count > depth && game.State.PriorityPlayerId is { } priority)
                await game.Act(priority, new PassPriorityCommand());
            Assert.Null(game.State.PendingCardChoice);
            Assert.Equal(depth, game.State.StackItems.Count);
            if (original == Spring)
            {
                Assert.Equal(field, game.State.ObjectLocations[id].BattlefieldObjectId);
                Assert.Equal(field, game.State.ObjectLocations[ally].BattlefieldObjectId);
            }
            else if (original == Sanctum)
            {
                Assert.Contains(group[occurrence], game.State.PlayerZones["P1"].Graveyard);
                Assert.DoesNotContain(game.State.CardObjects.Values, c => c.Tags.Contains(CardObjectTags.MinionTokenFamily));
            }
            else
            {
                Assert.Contains(id, game.State.PlayerZones["P1"].Graveyard);
                Assert.Equal(handSize - 1, game.State.PlayerZones["P1"].Hand.Count);
            }
        }
    }
}
