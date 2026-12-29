using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class TargetedPowerAbilitySourceContinuityTests
{
    private static MatchState PutUnitInBase(MatchState state)
    {
        state = LocalDestructionRecallTests.At(state, "UNIT", "P1", "BASE");
        return state with { PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
            ["P1"] = state.PlayerZones["P1"] with {
                Hand = state.PlayerZones["P1"].Hand.Where(id => id != "UNIT").ToArray() } } };
    }

    internal static MatchState AsCopy(MatchState state, string id = "UNIT")
        => state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = state.CardObjects[id] with {
                TokenFactoryCardNo = P6TokenFactoryCatalog.ImageTokenCardNo,
                CopyFaceTransitions = [new(0, state.CardObjects[id].ObjectGeneration,
                    P6TokenFactoryCatalog.ImageTokenCardNo, state.CardObjects[id].CardNo!)] } } };

    private static MatchState ChangeUnitFace(MatchState state)
    {
        var source = state.CardObjects["UNIT"];
        var replacement = OfficialGarenConquestBattlefieldCountTests.Printed("UNIT", "OGN·001/298", "P1") with {
            ObjectGeneration = source.ObjectGeneration, IsExhausted = source.IsExhausted,
            TokenFactoryCardNo = source.TokenFactoryCardNo,
            CopyFaceTransitions = [..(source.CopyFaceTransitions ?? []),
                new(state.Tick + 1, source.ObjectGeneration, source.CardNo!, "OGN·001/298")] };
        return state with { Tick = state.Tick + 1,
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) { ["UNIT"] = replacement } };
    }

    private static async Task<MatchState> FlockBeforeResponse(bool startsAsCopy)
    {
        var state = PutUnitInBase(VenUnitEntryBasicTests.Position("RAD·027/167"));
        if (startsAsCopy) state = AsCopy(state);
        var ability = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), item => item.SourceCardNo == "RAD·027/167"
            && item.Kind == ActivatedAbilityKinds.GrantUnitBoonOrTemporaryPower);
        return (await OfficialInsightAndSpellLockTests.Act(state, "P1",
            new ActivateAbilityCommand("UNIT", ability.AbilityId, ["ALLY"]))).State;
    }

    private static MatchState GrantedPosition(bool startsAsCopy = false)
    {
        var state = PutUnitInBase(RadNextBatchUnitTests.SoulOfInspirationPosition());
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["LEGEND"] = state.CardObjects["LEGEND"] with { IsExhausted = false } } };
        return startsAsCopy ? AsCopy(state) : state;
    }

    private static async Task<MatchState> GrantedBeforeResponse()
        => (await OfficialInsightAndSpellLockTests.Act(GrantedPosition(), "P1",
            new ActivateAbilityCommand("LEGEND", P4ActivatedAbilityCatalog.SoulOfInspirationAbilityId, ["ALLY"]))).State;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrintedUnitSkillSurvivesItsSourceCopyingAnotherFace(bool startsAsCopy)
    {
        var captured = await FlockBeforeResponse(startsAsCopy);
        var power = captured.CardObjects["ALLY"].Power;
        var changed = OfficialInsightAndSpellLockTests.Restore(ChangeUnitFace(captured));
        Assert.Equal(startsAsCopy ? 1L : 0L, Assert.Single(changed.StackItems).SimpleActivation!.SourceFaceRevision);
        var done = await OfficialInsightAndSpellLockTests.ResolveTop(changed);
        Assert.Equal(power + 1, done.State.CardObjects["ALLY"].Power);
        Assert.Contains(CardObjectTags.Boon, done.State.CardObjects["ALLY"].Tags);
        Assert.Empty(done.State.StackItems);
        OfficialInsightAndSpellLockTests.Restore(done.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualReturnResponseKeepsThePrintedSkillAfterItsSourceLeaves(bool startsAsCopy)
    {
        const string response = "OGN·104/298";
        var initial = PutUnitInBase(VenUnitEntryBasicTests.Position("RAD·027/167"));
        if (startsAsCopy) initial = AsCopy(initial);
        initial = EquipChainTests.Response(initial, response);
        var ability = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), item => item.SourceCardNo == "RAD·027/167"
            && item.Kind == ActivatedAbilityKinds.GrantUnitBoonOrTemporaryPower);
        var power = initial.CardObjects["ALLY"].Power;
        var game = new Driver(initial);
        await game.Act("P1", new ActivateAbilityCommand("UNIT", ability.AbilityId, ["ALLY"]));
        await game.Act("P1", new PlayCardCommand("RESPONSE", response, ["UNIT"]));
        await game.Top();
        var item = Assert.Single(game.State.StackItems);
        var context = Assert.IsType<SimpleActivationContext>(item.SimpleActivation);
        if (startsAsCopy)
        {
            Assert.False(game.State.CardObjects.ContainsKey("UNIT"));
            var ceased = Assert.IsType<CeasedSimpleActivationSource>(context.CeasedSource);
            foreach (var forged in new[] {
                context with { CeasedSource = null },
                context with { SourceTokenFactoryCardNo = null },
                context with { SourceTokenFactoryCardNo = P6TokenFactoryCatalog.BombTokenCardNo },
                context with { Source = new("UNIT", context.Source.Generation + 1) },
                context with { SourceFaceRevision = context.SourceFaceRevision + 1 },
                context with { CeasedSource = ceased with { TokenFactoryCardNo = P6TokenFactoryCatalog.BombTokenCardNo } },
                context with { CeasedSource = ceased with { DepartedTick = context.AcquiredTick - 1 } },
                context with { CeasedSource = ceased with { DepartedTick = game.State.Tick + 1 } } })
                Assert.Contains(MatchRecoveryValidator.ValidateComponentStateAndViews(game.State with {
                    StackItems = [item with { SimpleActivation = forged }] }),
                    error => error.Contains("printed activation", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains("UNIT", game.State.PlayerZones["P1"].Hand);
            var publicSkill = Assert.IsType<Dictionary<string, object?>>(
                Assert.Single(ResolutionResult.BuildSnapshots(game.State)["P2"].Stack));
            Assert.Equal("HIDDEN", publicSkill["sourceObjectId"]);
            Assert.Equal("HIDDEN", publicSkill["sourceVisibility"]);
            Assert.Equal(item.CardNo, publicSkill["cardNo"]);
            Assert.Equal(item.EffectKind, publicSkill["effectKind"]);
            Assert.DoesNotContain("simpleActivation", publicSkill.Keys);
            Assert.DoesNotContain("ceasedSource", publicSkill.Keys);
        }
        await game.Top();
        Assert.Equal(power + 1, game.State.CardObjects["ALLY"].Power);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["ALLY"].Tags);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public async Task RecoveryRejectsInventedPrintedSourceFaceRevisions(long revision)
    {
        var state = ChangeUnitFace(await FlockBeforeResponse(startsAsCopy: true));
        var item = Assert.Single(state.StackItems);
        var forged = state with { StackItems = [item with {
            SimpleActivation = item.SimpleActivation! with { SourceFaceRevision = revision } }] };
        Assert.Contains(MatchRecoveryValidator.ValidateComponentStateAndViews(forged),
            error => error.Contains("printed activation", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualReturnResponseKeepsTheAlreadyGrantedSkillAfterTheGrantingUnitLeaves(bool startsAsCopy)
    {
        const string response = "OGN·104/298";
        var initial = EquipChainTests.Response(GrantedPosition(startsAsCopy), response);
        var power = initial.CardObjects["ALLY"].Power;
        var game = new Driver(initial);
        await game.Act("P1", new ActivateAbilityCommand("LEGEND", P4ActivatedAbilityCatalog.SoulOfInspirationAbilityId, ["ALLY"]));
        var grant = Assert.IsType<TargetedPowerAbilityGrant>(Assert.Single(game.State.StackItems).TargetedPowerAbility!.Grant);
        Assert.Equal("UNIT", grant.Source.ObjectId);
        Assert.Equal(startsAsCopy ? 1L : 0L, grant.FaceRevision);
        await game.Act("P1", new PlayCardCommand("RESPONSE", response, ["UNIT"]));
        await game.Top();
        if (startsAsCopy)
        {
            Assert.False(game.State.CardObjects.ContainsKey("UNIT"));
            var item = Assert.Single(game.State.StackItems);
            var context = item.TargetedPowerAbility!;
            var capturedGrant = Assert.IsType<TargetedPowerAbilityGrant>(context.Grant);
            var ceased = Assert.IsType<CeasedTargetedPowerSource>(capturedGrant.CeasedSource);
            foreach (var forged in new[] {
                capturedGrant with { CeasedSource = null },
                capturedGrant with { Source = capturedGrant.Source with { Generation = capturedGrant.Source.Generation + 1 } },
                capturedGrant with { FaceRevision = capturedGrant.FaceRevision + 1 },
                capturedGrant with { CeasedSource = ceased with { CardNo = "OGN·001/298" } },
                capturedGrant with { CeasedSource = ceased with { DepartedTick = context.AcquiredTick } },
                capturedGrant with { CeasedSource = ceased with { DepartedTick = game.State.Tick + 1 } } })
                Assert.Contains(MatchRecoveryValidator.ValidateComponentStateAndViews(game.State with {
                    StackItems = [item with { TargetedPowerAbility = context with { Grant = forged } }] }),
                    error => error.Contains("targeted power ability", StringComparison.Ordinal));
        }
        else Assert.Contains("UNIT", game.State.PlayerZones["P1"].Hand);
        Assert.Single(game.State.StackItems);
        await game.Top();
        Assert.Equal(power + 3, game.State.CardObjects["ALLY"].Power);
        Assert.True(game.State.CardObjects["LEGEND"].IsExhausted);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Fact]
    public async Task ImageGrantingTheLegendPowerLeavesAfterTheSkillResolves()
    {
        const string response = "OGN·104/298";
        var game = new Driver(EquipChainTests.Response(GrantedPosition(startsAsCopy: true), response));
        var power = game.State.CardObjects["ALLY"].Power;
        await game.Act("P1", new ActivateAbilityCommand("LEGEND", P4ActivatedAbilityCatalog.SoulOfInspirationAbilityId, ["ALLY"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("RESPONSE", response, ["UNIT"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey("UNIT"));
        Assert.Equal(power + 3, game.State.CardObjects["ALLY"].Power);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("controller")]
    [InlineData("face")]
    public async Task GrantedSkillSurvivesAChangeToTheGrantingUnitsControllerOrFace(string change)
    {
        var captured = await GrantedBeforeResponse();
        var power = captured.CardObjects["ALLY"].Power;
        var changed = change == "controller"
            ? LocalDestructionRecallTests.At(captured, "UNIT", "P2", "BASE")
            : ChangeUnitFace(captured);
        var restored = OfficialInsightAndSpellLockTests.Restore(changed);
        var done = await OfficialInsightAndSpellLockTests.ResolveTop(restored);
        Assert.Equal(power + 3, done.State.CardObjects["ALLY"].Power);
        Assert.Empty(done.State.StackItems);
        OfficialInsightAndSpellLockTests.Restore(done.State);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong-source")]
    [InlineData("missing-token-source")]
    [InlineData("negative-generation")]
    [InlineData("future-generation")]
    [InlineData("negative-face")]
    [InlineData("future-face")]
    [InlineData("wrong-factory")]
    [InlineData("future-tick")]
    public async Task RecoveryRejectsInventedGrantAcquisitionHistory(string change)
    {
        var state = await GrantedBeforeResponse();
        var item = Assert.Single(state.StackItems);
        var context = item.TargetedPowerAbility!;
        var grant = Assert.IsType<TargetedPowerAbilityGrant>(context.Grant);
        var forgedContext = change switch {
            "missing" => context with { Grant = null },
            "wrong-source" => context with { Grant = grant with { Source = new("ALLY", 0) } },
            "missing-token-source" => context with { Grant = grant with {
                Source = new("NEVER-EXISTED", 0), TokenFactoryCardNo = P6TokenFactoryCatalog.ImageTokenCardNo } },
            "negative-generation" => context with { Grant = grant with { Source = grant.Source with { Generation = -1 } } },
            "future-generation" => context with { Grant = grant with { Source = grant.Source with { Generation = 1 } } },
            "negative-face" => context with { Grant = grant with { FaceRevision = -1 } },
            "future-face" => context with { Grant = grant with { FaceRevision = 1 } },
            "wrong-factory" => context with { Grant = grant with { TokenFactoryCardNo = P6TokenFactoryCatalog.ImageTokenCardNo } },
            "future-tick" => context with { AcquiredTick = state.Tick + 1 },
            _ => throw new ArgumentOutOfRangeException(nameof(change)) };
        var forged = state with { StackItems = [item with { TargetedPowerAbility = forgedContext }] };
        Assert.Contains(MatchRecoveryValidator.ValidateComponentStateAndViews(forged),
            error => error.Contains("targeted power ability", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("UNL-001/219", 3, true)]
    [InlineData("UNL-001/219", 3, false)]
    [InlineData("RAD·027/167", 2, true)]
    [InlineData("RAD·027/167", 2, false)]
    public async Task CopiedUnitLeavesBeforeOrAfterItsPowerSkillResolves(string cardNo, int bonus, bool beforeResolution)
    {
        const string response = "OGN·104/298";
        var initial = EquipChainTests.Response(AsCopy(PutUnitInBase(VenUnitEntryBasicTests.Position(cardNo))), response);
        if (cardNo == "RAD·027/167")
        {
            var ally = initial.CardObjects["ALLY"];
            initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["ALLY"] = ally with { Tags = [..ally.Tags, CardObjectTags.Boon] } } };
        }
        var game = new Driver(initial);
        var power = initial.CardObjects["ALLY"].Power;
        var ability = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), a => a.SourceCardNo == cardNo);
        await game.Act("P1", new ActivateAbilityCommand("UNIT", ability.AbilityId, ["ALLY"]));
        if (!beforeResolution) await game.Top();
        await game.Act("P1", new PlayCardCommand("RESPONSE", response, ["UNIT"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey("UNIT"));
        if (beforeResolution) await game.Top();
        AssertResolvedModifier(game, "UNIT", power + bonus);
        await game.ColdCheckpoint();
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(power, game.State.CardObjects["ALLY"].Power);
        Assert.Null(game.State.DepartedTokensThisTurn);
        await game.Replay();
    }

    internal static void AssertResolvedModifier(Driver game, string sourceId, int power)
    {
        var ally = game.State.CardObjects["ALLY"];
        Assert.Equal(power, ally.Power);
        var modifier = Assert.Single(ally.UntilEndOfTurnPowerModifiers);
        Assert.Equal(sourceId, modifier.SourceObjectId);
        var departed = game.State.DepartedTokensThisTurn![sourceId];
        Assert.Equal(modifier.SourceCardNo, departed.CardNo);
        Assert.Equal(P6TokenFactoryCatalog.ImageTokenCardNo, departed.TokenFactoryCardNo);
        Assert.False(game.State.CardObjects.ContainsKey(sourceId));
        foreach (var view in new[] { game.SnapshotFor("P1"), game.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(game.State) })
        {
            var snapshot = JsonSerializer.SerializeToElement(view, JsonSerializerOptions.Web);
            var objects = snapshot.GetProperty("players").GetProperty("P1").GetProperty("objects");
            Assert.False(objects.TryGetProperty(sourceId, out _));
            Assert.Equal(power, objects.GetProperty("ALLY").GetProperty("effectivePower").GetInt32());
            Assert.DoesNotContain("departedTokensThisTurn", snapshot.GetRawText());
        }
        var prompts = ResolutionResult.BuildPrompts(game.State);
        Assert.DoesNotContain("departedTokensThisTurn", JsonSerializer.Serialize(new { prompts, events = game.Events() }, JsonSerializerOptions.Web));
        var missing = game.State with { DepartedTokensThisTurn = null };
        Assert.NotEqual(MatchStateHasher.Hash(game.State), MatchStateHasher.Hash(missing));
        foreach (var bad in new[] { departed with { TurnNumber = departed.TurnNumber - 1 },
            departed with { CardNo = "OGN·001/298" }, departed with { DepartedTick = game.State.Tick + 1 },
            departed with { TokenFactoryCardNo = P6TokenFactoryCatalog.BombTokenCardNo } })
            Assert.NotEmpty(MatchRecoveryValidator.ValidateComponentStateAndViews(game.State with {
                DepartedTokensThisTurn = new Dictionary<string, TurnTokenDeparture> { [sourceId] = bad } }));
        Assert.Contains(MatchRecoveryValidator.ValidateComponentStateAndViews(missing),
            error => error.Contains("power modifier") && error.Contains("source object"));
    }
}
