using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class LegacyUpgradeTests
{
    private const string Upgrade = "LGC·214/239", Effect = "CREATE_GEAR_THEN_TRANSFORM", Scrap = "LGC·T06";

    private static async Task<OfficialCard> Print()
    {
        var preview = await OfficialCardCatalogLoader.LoadFromFileAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "lgc.json"));
        return Assert.Single(preview.Cards, c => c.CardNo == Upgrade);
    }

    // LGC 214: the spell itself has no targets. "Then do this" opens a new skill.
    private static PreviewSpellScope Open(OfficialCard card, string scrap = Scrap) => new(card,
        new(Upgrade, card.CardName, card.Energy!.Value, Effect, 0, 0,
            CreatedBaseEquipmentTokenCount: 2, CreatedBaseEquipmentTokenName: "Scrap",
            CreatedBaseEquipmentTokenIsExhausted: false,
            UnitEventAbility: new(CoreRuleEngine.SpellInstructionReflexiveTiming,
                CoreRuleEngine.TemporaryEquipmentUnitEffect, 3, AnyNumberOfTargets: true)), scrap);

    private static MatchState Position(OfficialCard card)
    {
        var state = Put(Create(), "GEAR", "SFD·022/221", "P1", "BASE");
        state = Put(state, "ENEMY-GEAR", "SFD·033/221", "P2", "BASE");
        return state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["SPELL"] = PrintedCardFactory.Create("SPELL", "P1", card) },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { Hand = ["SPELL"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) {
                ["SPELL"] = new("P1", "HAND") } };
    }

    // Full event stream on main 928d76883, including the second selection. The cost is asked for once the target is locked.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriannaKeepsHerEntireTransformationAndReselectionStream(bool preview)
    {
        using var scope = preview ? Open(await Print()) : null;
        var game = new Driver(OriannaLegendEquipmentUnitTests.Position());
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        foreach (var id in new[] { "GEAR", "SECOND" })
        {
            if (id == "SECOND") await OriannaLegendEquipmentUnitTests.NextOwnMain(game);
            await OriannaLegendEquipmentUnitTests.Select(game, id);
            await OriannaLegendEquipmentUnitTests.Pay(game);
            await game.Top();
            Assert.NotNull(game.State.CardObjects[id].LegendEquipmentUnit);
        }
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.Equal("65b5e80dfa5200a90fc22b96b6e60d24fc0f878cc1b22d81509ed68d21503905",
            MatchStateHasher.HashValue(game.Events()));
        await game.Replay();
    }

    private static async Task<string[]> Cast(Driver game, string scrap = Scrap)
    {
        var pool = game.State.RunePools["P1"];
        await game.PlayQuoted("P1", new PlayCardCommand("SPELL", Upgrade, []));
        Assert.Equal(pool.Mana - 6, game.State.RunePools["P1"].Mana);
        Assert.Equal(pool.TotalStoredPower - 1, game.State.RunePools["P1"].TotalStoredPower);
        Assert.Empty(Assert.Single(game.State.StackItems).TargetObjectIds);
        Assert.Null(game.State.PendingCardChoice);
        Assert.DoesNotContain(game.State.CardObjects.Values, TokenObjectRules.IsToken);
        await game.Top();
        Assert.Equal(Upgrade, game.State.CardObjects["SPELL"].CardNo);
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        var tokens = game.State.CardObjects.Values.Where(TokenObjectRules.IsToken).OrderBy(c => c.ObjectId).ToArray();
        Assert.Equal(2, tokens.Length);
        Assert.All(tokens, t => {
            Assert.Equal(scrap, t.CardNo);
            Assert.Equal(scrap, t.TokenFactoryCardNo);
            Assert.False(t.IsExhausted);
            Assert.Contains(CardObjectTags.EquipmentCard, t.Tags);
            Assert.DoesNotContain(CardObjectTags.UnitCard, t.Tags);
        });
        var play = Assert.Single(game.State.CardPlays.Finalized);
        Assert.Equal(Upgrade, play.CardNo);
        Assert.Equal(6, play.PaidMana);
        Assert.Equal(Upgrade, Assert.Single(game.State.CardPlays.Resolved).CardNo);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED"
            && Equals(e.Event.Payload.GetValueOrDefault("tokenInstruction"), "CREATE")));
        var ids = tokens.Select(t => t.ObjectId).ToArray();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(0, choice.RequiredCount);
        Assert.Equal(3, choice.MaxCount);
        Assert.Equal(ids.Append("GEAR").Order(), choice.LegalObjectIds.Order());
        Assert.Equal(Upgrade, Assert.Single(game.State.StackItems).UnitEvent!.CardNo);
        await game.ColdCheckpoint();
        return ids;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task GearBecomesAThreeMightUnitOnlyForThisTurn(int count)
    {
        var print = await Print();
        using var scope = Open(print);
        var game = new Driver(Position(print));
        var tokens = await Cast(game);
        var all = tokens.Append("GEAR").ToArray();
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, all.Take(count).ToArray()));
        Assert.Equal(count, Assert.Single(game.State.StackItems).TargetObjectIds.Count);
        await game.ColdCheckpoint();
        await game.Top();
        await game.ColdCheckpoint();
        var transformed = OfficialInsightAndSpellLockTests.Restore(game.State);
        await CheckReconnectedView(transformed, all, count);
        foreach (var id in all)
        {
            var card = transformed.CardObjects[id];
            Assert.Contains(CardObjectTags.EquipmentCard, card.Tags);
            var selected = all.Take(count).Contains(id);
            Assert.Equal(selected, card.Tags.Contains(CardObjectTags.UnitCard));
            if (selected) Assert.Equal(3, TemporaryUnitEffectRules.BaseMight(card));
        }
        await game.Act("P1", new EndTurnCommand());
        await game.ColdCheckpoint();
        var restored = OfficialInsightAndSpellLockTests.Restore(game.State);
        await CheckReconnectedView(restored, all, 0);
        Assert.Equal("P2", restored.TurnPlayerId);
        foreach (var id in all)
        {
            var card = restored.CardObjects[id];
            Assert.Contains(CardObjectTags.EquipmentCard, card.Tags);
            Assert.DoesNotContain(CardObjectTags.UnitCard, card.Tags);
            Assert.Empty(card.UntilEndOfTurnEffects);
        }
        await game.Replay();
    }

    private static async Task CheckReconnectedView(MatchState state, IReadOnlyList<string> gear, int count)
    {
        var session = MatchSession.CreateDevelopmentResume(state, new CoreRuleEngine(),
            NoopMatchJournal.Instance, NoopMatchPlayerStore.Instance);
        var player = await session.EnsurePlayerAsync("P1", default);
        await session.ReconnectPlayerAsync("P1", player.ReconnectToken, default);
        foreach (var view in new[] { session.SnapshotFor("P1"), session.SnapshotFor("P2"),
            ResolutionResult.BuildSpectatorSnapshot(state) })
        {
            var objects = JsonSerializer.SerializeToElement(view.Players["P1"]).GetProperty("objects");
            for (var i = 0; i < gear.Count; i++)
            {
                var card = objects.GetProperty(gear[i]);
                var tags = card.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()).ToArray();
                Assert.Contains(CardObjectTags.EquipmentCard, tags);
                Assert.Equal(i < count, tags.Contains(CardObjectTags.UnitCard));
                if (i < count)
                {
                    Assert.Equal(3, card.GetProperty("basePower").GetInt32());
                    Assert.Equal(3, card.GetProperty("effectivePower").GetInt32());
                }
            }
        }
    }

    [Fact]
    public async Task PreviewCannotBePlayedOutsideScopeOrTargetGearBeforeCreation()
    {
        var print = await Print();
        Assert.Equal("升级！！！", print.CardName);
        Assert.Equal(["专属法术"], print.CardCategoryNameList);
        Assert.Equal("黑默丁格", print.Hero);
        Assert.Equal("创建两个（活跃的）“零件”装备指示物。\n"
            + "然后进行一次→选择任意数量你控制的装备。它们在本回合内变为3{{S}}的装备单位。\n"
            + "（“零件”具有“{{反应}}{{横置}}，摧毁此牌：{{获得}}{{1}}。”）", print.CardEffect);
        var initial = Position(print);
        await Reject(initial, "P1", new PlayCardCommand("SPELL", Upgrade, []));
        using (Open(print))
        {
            Assert.DoesNotContain((await OfficialCardCatalog.LoadRuntimeAsync()).Cards, card => card.CardNo == Upgrade);
            Assert.DoesNotContain(CardBehaviorRegistry.GetAll(), behavior => behavior.CardNo == Upgrade);
            Assert.False(PrintedCardFactory.TryCreate("SPELL", "P1", Upgrade, out _));
            await Reject(initial, "P1", new PlayCardCommand("SPELL", Upgrade, ["GEAR"]));
            var game = new Driver(initial);
            var tokens = await Cast(game);
            var choice = game.State.PendingCardChoice!;
            foreach (var targets in new[] { new[] { "ENEMY-GEAR" }, new[] { "ALLY" }, new[] { tokens[0], tokens[0] } })
                await Reject(game.State, "P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, targets));
        }
        Assert.False(CardBehaviorRegistry.TryGetByCardNo(Upgrade, out _));
        Assert.False(CardBehaviorRegistry.TryGetByEffectKind(Effect, out _));
        Assert.False(P6TokenFactoryCatalog.TryGetByCardNo(Scrap, out _));
        await Reject(initial, "P1", new PlayCardCommand("SPELL", Upgrade, []));
    }

    [Fact]
    public async Task MovedScrapIsRecalledAsEquipmentWhenTheTurnEnds()
    {
        var print = await Print();
        const string alternate = "LGC·T07";
        using var scope = Open(print, alternate);
        var game = new Driver(RadUnitEffectTestFixture.Place(Position(print), "ALLY", "P1", "BATTLEFIELD", "BF"));
        var id = (await Cast(game, alternate))[0];
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
        await game.Top();
        var generation = game.State.CardObjects[id].ObjectGeneration;
        await game.Act("P1", new MoveUnitCommand(id, "BASE", "BATTLEFIELD:BF"));
        Assert.Equal("BF", game.State.ObjectLocations[id].BattlefieldObjectId);
        await game.ColdCheckpoint();
        Assert.Equal(3, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects[id]));
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations[id]);
        var gear = game.State.CardObjects[id];
        Assert.Equal(generation, gear.ObjectGeneration);
        Assert.Equal(alternate, gear.CardNo);
        Assert.DoesNotContain(CardObjectTags.UnitCard, gear.Tags);
        Assert.Contains(CardObjectTags.EquipmentCard, gear.Tags);
        Assert.True(gear.IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task SpendingSelectedScrapInResponseLeavesOnlyTheOtherTarget()
    {
        var print = await Print();
        using var scope = Open(print);
        var game = new Driver(Position(print));
        var ids = await Cast(game);
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ids));
        if (game.State.PriorityPlayerId == "P2") await game.Act("P2", new PassPriorityCommand());
        await game.Act("P1", new ActivateAbilityCommand(ids[0], P4ActivatedAbilityCatalog.ScrapResourceAbilityId, []));
        Assert.False(game.State.CardObjects.ContainsKey(ids[0]));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(ids[0]));
        Assert.Equal(3, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects[ids[1]]));
        Assert.Single(game.Events(), e => e.Event.Kind == "BASE_MIGHT_SET_UNTIL_END_OF_TURN");
        await game.Replay();
    }

    [Fact]
    public async Task AttachedEquipmentDetachesAndRecoveryRequiresTheOriginalDuration()
    {
        var print = await Print();
        using var scope = Open(print);
        var game = new Driver(Position(print));
        await game.Act("P1", new AssembleEquipmentCommand("GEAR", "ALLY", ["ASSEMBLE_RED"]));
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["GEAR"].AttachedToObjectId);
        await Cast(game);
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["GEAR"]));
        await game.Top();
        var gear = game.State.CardObjects["GEAR"];
        Assert.Null(gear.AttachedToObjectId);
        Assert.Single(game.Events(), e => e.Event.Kind == "EQUIPMENT_DETACHED");
        var missing = gear with { UntilEndOfTurnEffects = gear.UntilEndOfTurnEffects
            .Where(effect => effect != CoreRuleEngine.TemporaryEquipmentUnitEffect).ToArray() };
        var bad = game.State with { CardObjects = new Dictionary<string, CardObjectState>(game.State.CardObjects) { ["GEAR"] = missing } };
        Assert.Contains("temporary equipment unit differs from accepted history", ArmamentGrantedCombatTriggerTests.Errors(game, bad));
        await game.Act("P1", new EndTurnCommand());
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        await game.Replay();
    }
}
