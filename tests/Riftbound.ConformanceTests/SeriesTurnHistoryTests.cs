using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class SeriesTurnHistoryTests
{
    [Theory]
    [InlineData("RAD·043/167")] // 锐雯
    [InlineData("RAD·162/167")] // 野火帮
    [InlineData("SFD·113/221")] // 卢锡安
    [InlineData("VEN·126")]     // 忍法！气合盾
    public async Task ANewGameDoesNotInheritTheFirstGamesTurnRecords(string card)
    {
        var field = card == "RAD·162/167" ? card : "OGN·296/298";
        var unit = card is "RAD·043/167" or "SFD·113/221" ? card : "OGN·219/298";
        var deck = FullGameEndToEndTests.ConstructedSeriesDeck(await OfficialCardCatalog.LoadRuntimeAsync(),
            "OGN·263/298", "OGN·121/298") with { RuneDeck = Enumerable.Repeat("OGN·089/298", 12).ToArray() };
        var state = RuleChoiceRuneCapacityTests.Series(deck, [])(ConquestLifecycleRegressionTests.State(field, 0));
        state = state with
        {
            TurnNumber = 1,
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
            {
                ["UNIT"] = OfficialGarenConquestBattlefieldCountTests.Printed("UNIT", unit, "P1")
            },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(20, 20) }
        };
        // Both openings give the chosen champion the same physical id and generation.
        const string target = "P1-CHAMPION-OGN-121-298-01";
        if (card == "VEN·126")
        {
            state = state with
            {
                CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
                {
                    [target] = OfficialGarenConquestBattlefieldCountTests.Printed(target, deck.ChampionCardNo, "P1")
                },
                PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones)
                {
                    ["P1"] = state.PlayerZones["P1"] with { ChampionZone = [target] }
                }
            };
            state = RadGearTestPosition.Put(state, "SHIELD", card, "P1", "HAND");
        }
        var game = new Driver(state);
        if (card == "VEN·126")
        {
            await game.PlayQuoted("P1", new PlayCardCommand(target, deck.ChampionCardNo, [], Destination: "BASE"));
            await game.Act("P1", new PlayCardCommand("SHIELD", card, [target]));
            await game.Top();
            Assert.Contains(game.State.CardObjects[target].UntilEndOfTurnEffects,
                t => t.StartsWith(TemporaryUnitEffectRules.DamagePreventionPrefix));
        }
        else
        {
            await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", []));
            if (card == "RAD·043/167")
            {
                var mode = game.State.PendingCardChoice!;
                await game.Act("P1", new ChooseCardsCommand(mode.ChoiceId, mode.ChoiceWindow, ["GAIN_BOON"]));
                await game.Top();
                Assert.NotEmpty(game.State.RuleTextModeUses!.Uses);
            }
            else
            {
                await game.Act("P1", new PassFocusCommand());
                await game.Act("P2", new PassFocusCommand());
                await game.Top();
                var prefix = card == "SFD·113/221" ? "FIRST_CONQUEST_SKILL:" : "NEXT_UNIT_PLAY_GRANT:";
                Assert.Contains(game.State.UntilEndOfTurnEffects, entry => entry.StartsWith(prefix));
            }
        }
        var generation = game.State.CardObjects.GetValueOrDefault(target)?.ObjectGeneration;
        await game.Act("P2", new SurrenderCommand());
        await game.ColdCheckpoint();
        var chooser = game.SnapshotFor("P1").Series!.PlayOrderChooserPlayerId!;
        await game.Act(chooser, new ChoosePlayOrderCommand(chooser == "P1"));
        foreach (var player in new[] { "P1", "P2" })
        {
            var select = Assert.Single(game.PromptFor(player).Candidates!, c => c.Action == CommandTypes.ChooseSeriesBattlefield);
            await game.Act(player, new ChooseSeriesBattlefieldCommand(select.Sources![0].Id));
        }
        await game.Act("P1", new ReadyCommand());
        await game.Act("P2", new ReadyCommand());
        Assert.Equal(2, game.SnapshotFor("P1").Series!.GameNumber);
        if (card == "VEN·126")
        {
            await game.Act("P1", new MulliganCommand([]));
            await game.Act("P2", new MulliganCommand([]));
            var runes = game.State.PlayerZones["P1"].Base.Where(id =>
                game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).Take(2).ToArray();
            await game.TapRunes("P1", runes);
            await game.Act("P1", new RecycleRuneCommand(runes[0]));
            await game.PlayQuoted("P1", new PlayCardCommand(target, deck.ChampionCardNo, [], Destination: "BASE"));
            Assert.Contains(target, game.State.PlayerZones["P1"].Base);
            Assert.Equal(generation, game.State.CardObjects[target].ObjectGeneration);
            Assert.Empty(game.State.CardObjects[target].UntilEndOfTurnEffects);
        }
        await game.ColdCheckpoint();
    }
}
