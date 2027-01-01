using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 108.7.c: the cards in a hand are private. An effect can outlive its source's stay in public. What everyone can see
// of it must then not say which card in that hand it came from. The drivers check every view after every command, with
// the ids inside longer texts taken apart.
public sealed class HiddenSourceEffectTests
{
    [Theory]
    [InlineData("R", "OTHER")]
    [InlineData("FIELD-1", "FIELD-10")]
    public async Task HiddenRuneDoesNotRenameTheContestedBattlefield(string rune, string field)
    {
        var state = Put(Create(), rune, "OGN·089/298", "P1", "RUNE_DECK");
        if (field != "OTHER") state = Put(state, field, "OGN·278/298", "P2", "BATTLEFIELD", field);
        state = LocalDestructionRecallTests.At(state, "ENEMY", "P2", "BATTLEFIELD", field);
        var game = new Driver(state);
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:" + field, []));
        Assert.Equal(field, game.State.SpellDuelState.BattlefieldObjectId);
        await game.ColdCheckpoint();
        foreach (var viewer in new[] { "P2", ProjectionViewers.Spectator })
        {
            var tasks = Snapshot(game.State, viewer)["timing"]!["battlefieldTasks"]!.AsArray();
            Assert.Equal(["task:start-spell-duel:" + field, "task:start-battle:" + field],
                tasks.Select(task => task!["taskId"]!.GetValue<string>()).ToArray());
        }
    }

    [Fact]
    public async Task ReturningMaskedAttendantBeforeItsCopyResolvesKeepsBothPublicImageIds()
    {
        const string source = "P1-MAIN-UNL-081-219-01";
        var state = Put(Create(), source, MaskedAttendantTests.Card, "P1", "HAND");
        var game = new Driver(Put(state, "BOUNCE", "OGN·104/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand(source, MaskedAttendantTests.Card, [], Destination: "BASE"));
        await game.Top();
        var images = MaskedAttendantTests.Images(game.State).Select(card => card.ObjectId).ToArray();
        Assert.Equal([source + "-TOKEN-001", source + "-TOKEN-002"], images);
        await game.Act("P1", new PlayCardCommand("BOUNCE", "OGN·104/298", [source]));
        await game.Top();
        Assert.Contains(source, game.State.PlayerZones["P1"].Hand);
        await game.ColdCheckpoint();
        await game.Top();

        var ids = new PrivateObjectIdAudit.PrivateIds([source], game.State);
        Assert.Null(PrivateObjectIdAudit.Find(game.SnapshotFor("P2"), ids));
        Assert.Null(PrivateObjectIdAudit.Find(images, ids));
        Assert.NotNull(PrivateObjectIdAudit.Find(images[0] + ":" + source, ids));
        Assert.NotNull(PrivateObjectIdAudit.Find(source + "-TOKEN-003", ids));
        var events = game.Events().Where(row => row.Event.Kind == "UNIT_COPY_RESOLVED").Select(row => row.Event).ToArray();
        foreach (var viewer in new[] { "P1", "P2", ProjectionViewers.Spectator })
        {
            var seen = GameEventObjectRefProjector.ProjectEvents(events, game.State, viewer);
            Assert.All(seen, e => Assert.Equal(viewer == "P1" ? source : "HIDDEN", e.Payload["sourceObjectId"]));
            Assert.Equal(images, seen.Select(e => Assert.IsType<string>(e.Payload["targetObjectId"])).Order());
        }
        await game.Replay();
    }

    // OGN·031 狂暴龙怪：当你打出我时，你在本回合内打出的下一个法术费用减少5。
    // RAD·061 艾克：让一名友方单位返回其所属的手牌，作为打出我的额外费用。
    [Fact]
    public async Task ATurnWideEffectDoesNotNameASourceThatIsBackInHand()
    {
        const string reduction = "GLOBAL:RAGING_DRAKE_NEXT_SPELL_COST_REDUCTION:P1:";
        var state = Put(Put(Create(), "HAND-DRAGON", "OGN·031/298", "P1", "HAND"), "EKKO", "RAD·061/167", "P1", "HAND");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            ["P1"] = new(30, 30, new Dictionary<string, int> { [RuneTrait.Red] = 10, [RuneTrait.Blue] = 10 }) } };
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("HAND-DRAGON", "OGN·031/298", [], Destination: "BASE"));
        while (game.State.StackItems.Count > 0) await game.Top();
        Assert.Contains(reduction + "HAND-DRAGON", EffectIds(game.State, "P2"));

        await game.Act("P1", new PlayCardCommand("EKKO", "RAD·061/167", [],
            OptionalCosts: ["RETURN_FRIENDLY_UNIT:HAND-DRAGON"], Destination: "BASE"));
        while (game.State.StackItems.Count > 0) await game.Top();
        Assert.Contains("HAND-DRAGON", game.State.PlayerZones["P1"].Hand);
        Assert.Contains(reduction + "HAND-DRAGON", EffectIds(game.State, "P1"));
        foreach (var viewer in new[] { "P2", ProjectionViewers.Spectator })
        {
            // The reduction itself was announced in public and stays there.
            Assert.Contains(EffectIds(game.State, viewer), id => id.StartsWith(reduction + "HIDDEN:", StringComparison.Ordinal));
            Assert.DoesNotContain(EffectIds(game.State, viewer), id => id.Contains("HAND-DRAGON", StringComparison.Ordinal));
        }

        await game.Act("P1", new EndTurnCommand());
        var expired = Assert.Single(game.Events(), entry => entry.Event.Kind == "UNTIL_END_OF_TURN_EXPIRED").Event;
        foreach (var viewer in new[] { "P2", ProjectionViewers.Spectator })
        {
            var seen = Assert.Single(GameEventObjectRefProjector.ProjectEvents([expired], game.State, viewer));
            Assert.Contains("RAGING_DRAKE_NEXT_SPELL_COST_REDUCTION:P1:HIDDEN", Assert.IsType<string[]>(seen.Payload["effectIds"]));
        }
        await game.Replay();
    }

    // SFD·184 冷酷追击：移动一名友方单位。在本回合内，该单位拥有“当我征服一处战场时，你可以选择让我返回基地”。
    // OGS·010 安妮：当你打出我时，让一张法术牌从你的废牌堆返回你的手牌。
    [Fact]
    public async Task AUnitsGrantedSkillDoesNotNameTheSpellOnceItIsBackInHand()
    {
        var initial = AttackDamageDistributionTests.Spell(RuthlessPursuitTests.Position(), "ANNIE", "OGS·010/024", "P1");
        var game = RuthlessPursuitTests.Driver(initial, "source-private-hand");
        await game.Act("P1", new PlayCardCommand("PURSUIT", RuthlessPursuitTests.Card, ["HOST"], Destination: "BATTLEFIELD:F"));
        await game.Top();
        await ReturnWithAnnie(game, "PURSUIT");
        var grant = Assert.Single(game.State.CardObjects["HOST"].UntilEndOfTurnEffects,
            effect => effect.StartsWith("GRANTED_CONQUEST_RETURN_BASE|", StringComparison.Ordinal));
        foreach (var viewer in new[] { "P1", "P2", ProjectionViewers.Spectator })
        {
            // The whole record used to be readable: it holds the spell's id in base64.
            var view = Snapshot(game.State, viewer).ToJsonString();
            Assert.DoesNotContain(grant, view);
            Assert.DoesNotContain(Convert.ToBase64String("PURSUIT"u8), view);
            Assert.Contains("GRANTED_CONQUEST_RETURN_BASE|", view);
        }
        await RuthlessPursuitTests.Replay(initial, game);
    }

    // OGN·053 秘奥义！慈悲度魂落：在本回合内，增益为友方单位提供的战力额外+1。
    [Fact]
    public async Task ABoonBonusDoesNotNameTheSpellOnceItIsBackInHandNorWhenTheTurnEnds()
    {
        var initial = AttackDamageDistributionTests.Spell(SecretArtMercyCurrentTests.Position(), "ANNIE", "OGS·010/024", "P1");
        var game = SecretArtMercyCurrentTests.Driver(initial, "source-private-hand-views");
        await SecretArtMercyCurrentTests.Cast(game);
        await ReturnWithAnnie(game, "MERCY");
        foreach (var (viewer, source) in new[] { ("P1", "MERCY"), ("P2", "HIDDEN"), (ProjectionViewers.Spectator, "HIDDEN") })
        {
            var rows = Effects(game.State, viewer).Where(row => row["effectKind"]?.GetValue<string>() == "TEMPORARY_FRIENDLY_BOON_MIGHT").ToArray();
            Assert.Equal(["BOONED", "HOST"], rows.Select(row => row["targetObjectId"]!.GetValue<string>()).Order());
            Assert.All(rows, row =>
            {
                Assert.Equal(1, row["powerDelta"]!.GetValue<int>());
                Assert.Equal(source, row["sourceObjectId"]!.GetValue<string>());
                Assert.Equal(source, Assert.Single(row["sourceDependencyObjectIds"]!.AsArray())!.GetValue<string>());
            });
        }
        var beforeEnd = game.Events().Length;
        await game.Act("P1", new EndTurnCommand());
        // Usage records are cleared at handoff. No public effect expires here.
        var ending = game.Events().Skip(beforeEnd).Select(entry => entry.Event).ToArray();
        Assert.DoesNotContain(ending, e => e.Kind == "UNTIL_END_OF_TURN_EXPIRED");
        var text = JsonSerializer.Serialize(ending);
        Assert.DoesNotContain("FRIENDLY_BOON_MIGHT|", text);
        Assert.DoesNotContain("MERCY", text);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    private static async Task ReturnWithAnnie(StandbyDefendObserverTests.Driver game, string spell)
    {
        await game.Act("P1", new PlayCardCommand("ANNIE", "OGS·010/024", [], Destination: "BASE"));
        for (var step = 0; !game.State.PlayerZones["P1"].Hand.Contains(spell); step++)
        {
            Assert.InRange(step, 0, 8);
            if (game.State.PendingCardChoice is { } choice)
                await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [spell]));
            else await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        }
    }

    private static JsonNode Snapshot(MatchState state, string viewer) => JsonSerializer.SerializeToNode(
        viewer == ProjectionViewers.Spectator ? ResolutionResult.BuildSpectatorSnapshot(state) : ResolutionResult.BuildSnapshots(state)[viewer],
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    private static JsonObject[] Effects(MatchState state, string viewer)
        => Snapshot(state, viewer)["timing"]!["continuousEffects"]!.AsArray().Select(row => row!.AsObject()).ToArray();
    private static string[] EffectIds(MatchState state, string viewer)
        => Effects(state, viewer).Select(row => row["effectId"]!.GetValue<string>()).ToArray();
}
