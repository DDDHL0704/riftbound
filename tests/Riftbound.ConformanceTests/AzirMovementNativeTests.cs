using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.ArmamentMightTests;
using static Riftbound.ConformanceTests.OfficialGraveyardRecastTests;

namespace Riftbound.ConformanceTests;

public sealed class AzirMovementNativeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReturnedAzirRemainsPrivateDuringThePaidSwapAndItsReplay(bool recycle)
    {
        const string azir = "AZIR-INSTANCE-57391";
        var initial = AttackDamageDistributionTests.Spell(AzirMovementAuditTests.AzirPosition(host: azir), "RETURN", "OGN·104/298", "P1");
        if (recycle) initial = RadGearTestPosition.Put(initial, "GREEN", "UNL-R02", "P1", "BASE");
        initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) {
            ["P1"] = recycle ? new(20, 0, new Dictionary<string, int> { [RuneTrait.Red] = 2 })
                : new(20, 3, new Dictionary<string, int> { [RuneTrait.Green] = 1, [RuneTrait.Red] = 2 }) } };
        var game = new VenBasicFlowSpellTests.Driver(initial);
        var command = AzirMovementAuditTests.Command() with { SourceObjectId = azir };
        await game.Act("P1", recycle ? command with { OptionalCosts = ["RECYCLE_RUNE:GREEN"] } : command);
        await game.ColdCheckpoint();
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [azir]));
        await game.Top();
        Assert.Contains(azir, game.State.PlayerZones["P1"].Hand);
        var skill = Assert.Single(game.State.StackItems);
        Assert.NotNull(skill.AzirMovement);
        Assert.DoesNotContain(azir, skill.StackItemId);
        var history = game.Events().Select(e => e.Event).ToArray();
        var replay = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick, history.Length, history, game.State);
        foreach (var view in new[] { game.SnapshotFor("P2"), replay.SpectatorSnapshot })
        {
            Assert.DoesNotContain(azir, JsonSerializer.Serialize(view));
            var row = JsonSerializer.SerializeToElement(Assert.Single(view.Stack));
            Assert.Equal("HIDDEN", row.GetProperty("sourceObjectId").GetString());
            Assert.Equal(skill.EffectKind, row.GetProperty("effectKind").GetString());
        }
        var events = GameEventObjectRefProjector.ProjectEvents(history, game.State, "P2");
        if (recycle)
        {
            var recycled = Assert.Single(history, e => e.Kind == "RUNE_RECYCLED");
            Assert.Contains(azir, Assert.IsType<string>(recycled.Payload["paymentId"]));
            var payment = Assert.Single(events, e => e.Kind == "RUNE_RECYCLED").Payload["paymentId"];
            Assert.Equal(payment, Assert.Single(GameEventObjectRefProjector.ProjectEvents([recycled], game.State, "P2")).Payload["paymentId"]);
            Assert.Equal(payment, Assert.Single(events, e => e.Kind == "POWER_GAINED").Payload["paymentId"]);
            Assert.Contains(events, e => e.Kind == "COST_PAID" && Equals(e.Payload["paymentId"], payment));
        }
        Assert.DoesNotContain(azir, JsonSerializer.Serialize(game.PromptFor("P2")));
        Assert.DoesNotContain(azir, JsonSerializer.Serialize(events));
        Assert.DoesNotContain(azir, JsonSerializer.Serialize(replay.Events));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("OTHER", game.State.ObjectLocations["TARGET"].BattlefieldObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task RecoveryRejectsCopiedMovementWithoutItsArmamentIdentity()
    {
        var game = new VenBasicFlowSpellTests.Driver(await Initial("copied-attach"));
        await game.Act("P1", AzirMovementAuditTests.Command() with
        {
            AbilityInstanceId = CopiedActivatedAbilityTests.Copy(game.State).AbilityInstanceId
        });
        await game.ColdCheckpoint();
        var item = Assert.Single(game.State.StackItems);
        var movement = item.AzirMovement!;
        var origin = movement.Origin!;
        Assert.NotNull(ResumedMatchState.In("RESUMED", game.State));
        foreach (var gear in new[] { null, origin.Equipment with { ObjectId = null! } })
        {
            var bad = item with { AzirMovement = movement with { Origin = origin with { Equipment = gear! } } };
            game.AssertInvalidStoredStack(bad, "invalid captured Azir movement");
            Assert.Null(ResumedMatchState.In("RESUMED", game.State with { StackItems = [bad] }));
        }
        await game.Replay();
    }

    [Theory]
    [InlineData("same-location")]
    [InlineData("move-attach")]
    [InlineData("move-decline")]
    [InlineData("opponent-focus")]
    [InlineData("copied-attach")]
    [InlineData("copied-decline")]
    public async Task ProductionMovementAndChosenArmamentCommandsReplayWithExactEventsAndRecovery(string scenario)
    {
        var initial = await Initial(scenario);
        var engine = new CoreRuleEngine(); var journal = new Journal(); var session = new MatchSession(initial, engine, journal);
        var current = initial; var root = Environment.GetEnvironmentVariable("RIFTBOUND_AZIR_MOVEMENT_EVIDENCE");
        if (root is not null) root = Path.Combine(root, scenario);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }; var native = 0;
        void Export(string name, object value) {
            if (root is null) return; Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, name), JsonSerializer.Serialize(value, value.GetType(), options));
        }
        async Task<ResolutionResult> Submit(string name, string player, GameCommand fallback) {
            var prompt = session.PromptFor(player); Export(name + "-prompt.json", prompt);
            Export(name + "-snapshot.json", ResolutionResult.BuildSnapshots(current)[player]); var command = fallback;
            var raw = JsonSerializer.SerializeToElement(command, command.GetType(), options);
            var path = root is null ? null : Path.Combine(root, name + "-command.json");
            if (path is not null && File.Exists(path)) {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                Assert.Equal(prompt.PromptId, doc.RootElement.GetProperty("promptId").GetString());
                Assert.Equal(current.Tick, doc.RootElement.GetProperty("snapshotTick").GetInt64());
                raw = doc.RootElement.Clone(); command = GameCommandJsonMapper.Map(raw); native++;
            }
            var result = await session.SubmitAsync(player, scenario + "-" + journal.Entries.Count, command,
                raw, default);
            Assert.True(result.Accepted, result.ErrorMessage); current = result.State; Restore(current); PublicRecovery(current); return result;
        }
        var decline = scenario.EndsWith("decline", StringComparison.Ordinal);
        var activation = AzirMovementAuditTests.Command();
        if (scenario.StartsWith("copied", StringComparison.Ordinal))
            activation = activation with { AbilityInstanceId = CopiedActivatedAbilityTests.Copy(initial).AbilityInstanceId };
        var result = await Submit("activate", "P1", activation);
        Assert.Equal("TARGET", result.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.DoesNotContain(result.Events, e => e.Kind is "UNIT_MOVED_TO_BATTLEFIELD" or "EQUIPMENT_ATTACHED");
        result = await Submit("move-pass-1", "P1", new PassPriorityCommand());
        result = await Submit("move-pass-2", "P2", new PassPriorityCommand());
        Assert.Equal("TARGET", result.State.CardObjects["GEAR"].AttachedToObjectId);
        var choice = Assert.IsType<PendingCardChoiceState>(result.State.PendingCardChoice);
        Assert.Equal("AZIR_ARMAMENT_ATTACHMENT", choice.ChoiceWindow);
        result = await Submit("reattach-choice", "P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
            decline ? [] : ["GEAR"]));
        Assert.Equal(decline ? "TARGET" : "HOST", result.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.Equal(scenario == "same-location" ? "F" : "OTHER", result.State.ObjectLocations["HOST"].BattlefieldObjectId);
        Assert.Equal(result.State.ObjectLocations[decline ? "TARGET" : "HOST"], result.State.ObjectLocations["GEAR"]);
        if (scenario == "same-location") {
            Assert.Empty(result.State.StackItems); Assert.DoesNotContain(result.Events, e => e.Kind == "TRIGGER_QUEUED");
            Assert.Equal(0, result.State.CardObjects["TARGET"].MovementCountThisTurn);
        } else {
            Assert.Single(result.State.StackItems, i => i.MovementObserver is not null);
            Assert.DoesNotContain(result.State.CardObjects.Values, c => c.Tags.Contains("金币"));
            result = await Submit("gold-pass-1", "P1", new PassPriorityCommand());
            result = await Submit("gold-pass-2", "P2", new PassPriorityCommand());
            var gold = Assert.Single(result.State.CardObjects.Values, c => c.Tags.Contains("金币"));
            Assert.True(gold.IsExhausted); Assert.Equal("P1", gold.ControllerId);
        }
        if (scenario.StartsWith("copied", StringComparison.Ordinal))
            Assert.Null(Assert.Single(CopiedActivatedAbilityTests.Requirements(result.State)).GetValueOrDefault("abilityInstanceId"));
        if (native > 0) Assert.Equal(journal.Entries.Count, native);
        var commands = journal.Entries.Select(e => new RecoveredCommand(e.PlayerId, e.ClientIntentId, e.CommandType, e.RawCommand,
            e.StartedTick, e.CompletedTick, e.StartedEventSequence, e.CompletedEventSequence, e.Accepted, e.ErrorMessage) { ErrorCode = e.ErrorCode, TypedCommand = e.TypedCommand }).ToArray();
        var events = journal.Entries.SelectMany(e => e.Events.Select((ev, i) => new RecoveredEvent(e.StartedEventSequence + i + 1, e.CompletedTick, i, ev))).ToArray();
        var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, commands, result.State, engine, default, events);
        Assert.True(replay.IsMatch, string.Join("; ", replay.Errors));
        Export("result-snapshot.json", result.Snapshots["P1"]); Export("replay.json", new { nativeCommands = native, commands = commands.Length, replay });
    }

    internal static async Task<MatchState> Initial(string scenario)
    {
        if (scenario == "opponent-focus") return await AzirMovementAuditTests.OpponentFocusPosition();
        var s = AzirMovementAuditTests.AzirPosition(scenario == "same-location");
        if (!scenario.StartsWith("copied", StringComparison.Ordinal)) return s;
        s = AttachedRuleTextTests.AddSong(s, "SONG") with { RunePools = new Dictionary<string, RunePool>(s.RunePools) {
            ["P1"] = new(20, 0, new Dictionary<string, int> { [RuneTrait.Green] = 4 })
        }};
        return (await AttachedRuleTextTests.Attach(s, "SONG")).State;
    }
    private sealed class Journal : IMatchJournal {
        public List<MatchJournalEntry> Entries { get; } = [];
        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken token) { Entries.Add(entry); return ValueTask.CompletedTask; }
    }
}
