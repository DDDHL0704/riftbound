using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class DancingGrenadeTests
{
    internal const string Card = "UNL-020/219";

    private static void AssertReplayHasNoResolvingSpell(MatchState state)
    {
        Assert.NotNull(state.PendingEffectPlay?.SourceReplay);
        foreach (var snapshot in ResolutionResult.BuildSnapshots(state).Values.Append(ResolutionResult.BuildSpectatorSnapshot(state)))
            Assert.Null(snapshot.Timing.GetValueOrDefault("resolvingSpell"));
        var viewing = ResolutionResult.BuildViewingFrame(state, [], 1, state.Tick).Snapshot!;
        Assert.Null(viewing.Timing.GetValueOrDefault("resolvingSpell"));
    }

    [Fact]
    public async Task ActualDamageOffersOnlyTheAffectedUnitsControllerTheSourceReplay()
    {
        var initial = Position();
        var driver = Driver(initial, "decline");
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["VICTIM"]));
        var resolved = await driver.Top();
        Assert.Equal(2, driver.State.CardObjects["VICTIM"].Damage);
        var pending = Assert.IsType<PendingEffectPlayState>(driver.State.PendingEffectPlay);
        Assert.Equal("P2", pending.PlayerId);
        Assert.Equal("STACK", pending.SourceZone);
        AssertReplayHasNoResolvingSpell(driver.State);
        Assert.Single(pending.Sources, s => s.Key == "GRENADE");
        Assert.DoesNotContain("GRENADE", driver.State.PlayerZones["P1"].Graveyard);
        Assert.Contains(CommandTypes.PlayCard, resolved.Prompts["P2"].Actions);
        Assert.Contains(resolved.Prompts["P2"].Candidates!.Single(c => c.Action == CommandTypes.PlayCard).Sources!, s => s.Id == "GRENADE");
        await driver.Act("P2", new ChooseCardsCommand(pending.ChoiceId, "EFFECT_PLAY", []));
        Assert.Null(driver.State.PendingEffectPlay);
        Assert.Equal(2, driver.State.CardObjects["VICTIM"].Damage);
        Assert.Contains("GRENADE", driver.State.PlayerZones["P1"].Graveyard);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task ActualReplaysPayOneGenericPowerAndDealThreeThenFourDamage()
    {
        var initial = Position();
        var driver = Driver(initial, "three-four");
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["VICTIM"]));
        await driver.Top();
        var pending = Assert.IsType<PendingEffectPlayState>(driver.State.PendingEffectPlay);
        Assert.Equal("P2", pending.PlayerId);
        var old = driver.State.RunePools["P2"];
        await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
        Assert.Null(driver.State.PendingEffectPlay);
        Assert.Equal(old.Mana, driver.State.RunePools["P2"].Mana);
        Assert.Equal(old.TotalPower - 1, driver.State.RunePools["P2"].TotalPower);
        var second = await driver.Top();
        Assert.Equal(3, Convert.ToInt32(Assert.Single(second.Events, e => e.Kind == "DAMAGE_APPLIED").Payload["damage"]));
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["VICTIM"]));
        var third = await driver.Top();
        Assert.Equal(4, Convert.ToInt32(Assert.Single(third.Events, e => e.Kind == "DAMAGE_APPLIED").Payload["damage"]));
        pending = Assert.IsType<PendingEffectPlayState>(driver.State.PendingEffectPlay);
        await driver.Act("P2", new ChooseCardsCommand(pending.ChoiceId, "EFFECT_PLAY", []));
        Assert.Contains("VICTIM", driver.State.PlayerZones["P2"].Graveyard);
        Assert.Contains("GRENADE", driver.State.PlayerZones["P1"].Graveyard);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    internal static MatchState Position()
        => AttackDamageDistributionTests.Spell(DeadlyFlourishTests.Position(), "GRENADE", Card, "P1");

    // CN 354.3-354.4: the spell has been played and the cleanup is over before its next play chooses a target.
    // CN 429.5.c: the cleanup destroyed the unit because of the first caster's spell.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheUnitIsDestroyedByTheFirstPlayBeforeTheNextOneChoosesATarget(bool replayed)
    {
        var initial = RadGearTestPosition.Put(WithPhoenix("OGN·219/298", "P2"), "STUDENT", "OGN·103/298", "P1", "BASE");
        var driver = Driver(initial, $"lethal-{replayed}");
        await Cast(driver);
        Assert.Contains("VICTIM", driver.State.PlayerZones["P2"].Graveyard);
        Assert.Equal("P2", Assert.IsType<PendingEffectPlayState>(driver.State.PendingEffectPlay).PlayerId);
        await RadGearTestPosition.Reject(driver.State, "P2", new PlayCardCommand("GRENADE", Card, ["VICTIM"]));
        if (replayed) await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["ALLY"]));
        else await Decline(driver);
        string[] skills = ["STUDENT", "PHOENIX"]; // Played, then destroyed.
        Assert.Equal(replayed ? ["GRENADE", .. skills] : skills, driver.State.StackItems.Select(item => item.SourceObjectId));
        var cost = Assert.IsType<PendingPaymentState>(driver.State.PendingPayment);
        await driver.Act("P1", new PayCostCommand(cost.PaymentId, cost.PaymentWindow, ["PAY"]));
        await driver.Top();
        await driver.Act("P1", new PlayCardCommand("PHOENIX", DestructionGraveyardFamilyTests.Phoenix, []));
        while (driver.State.StackItems.Count > 0) await driver.Top();
        Assert.Contains("PHOENIX", driver.State.PlayerZones["P1"].Base);
        Assert.Equal(replayed ? 3 : 0, driver.State.CardObjects["ALLY"].Damage);
        if (replayed) await Decline(driver);
        Assert.Contains("GRENADE", driver.State.PlayerZones["P1"].Graveyard);
        Assert.Null(driver.State.BattlefieldStates["OTHER"].ControllerId);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task TheSkillsOfThatCleanupAreOrderedAboveTheNextPlay()
    {
        var initial = WithPhoenix("UNL-062/219", "P1");
        var driver = Driver(initial, "ordered-above-replay");
        await Cast(driver);
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["ENEMY"]));
        string[] order = ["VICTIM", "PHOENIX"];
        await driver.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: order
            .Select(source => driver.State.TriggerQueue.Single(trigger => trigger.SourceObjectId == source).TriggerId).ToArray()));
        Assert.Equal(["GRENADE", "PHOENIX", "VICTIM"], driver.State.StackItems.Select(item => item.SourceObjectId));
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    // CN 354.1, 323.5: a spell that is played again is on the chain already, and a battlefield is only given up in an open
    // state. Until then its controller keeps the standby card there.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheBattlefieldLeftEmptyIsGivenUpWhenTheSpellIsNotPlayedAgain(bool replayed)
    {
        const string hidden = "UNL-083/219";
        var initial = RadGearTestPosition.Put(WithPhoenix("OGN·219/298", "P1"), "STANDBY", hidden, "P1", "HAND");
        var driver = Driver(initial, $"empty-battlefield-{replayed}");
        void Kept()
        {
            Assert.Equal("P1", driver.State.BattlefieldStates["BF"].ControllerId);
            Assert.Equal("BATTLEFIELD", driver.State.ObjectLocations["STANDBY"].Zone);
        }
        await driver.Act("P1", new HideCardCommand("STANDBY", hidden, "BATTLEFIELD:BF", ["STANDBY_A"]));
        await Cast(driver);
        Kept();
        if (replayed) await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["ENEMY"]));
        else await Decline(driver);
        var cost = Assert.IsType<PendingPaymentState>(driver.State.PendingPayment);
        await driver.Act("P1", new PayCostCommand(cost.PaymentId, cost.PaymentWindow, ["DECLINE"]));
        while (driver.State.StackItems.Count > 0) await driver.Top();
        if (replayed)
        {
            Kept();
            await Decline(driver);
        }
        Assert.Null(driver.State.BattlefieldStates["BF"].ControllerId);
        Assert.Contains("STANDBY", driver.State.PlayerZones["P1"].Graveyard);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    // The first two damage are lethal, and the caster has a phoenix in the graveyard.
    private static MatchState WithPhoenix(string victim, string owner)
    {
        var state = RadGearTestPosition.Create();
        state = state with { CardPlays = new(5, [], []), RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            ["P1"] = new(30, 30, new Dictionary<string, int> { ["red"] = 30 }) } };
        state = RadGearTestPosition.Put(RadGearTestPosition.Put(RadGearTestPosition.Put(state, "GRENADE", Card, "P1", "HAND"),
            "PHOENIX", DestructionGraveyardFamilyTests.Phoenix, "P1", "GRAVEYARD"), "VICTIM", victim, owner, "BATTLEFIELD", owner == "P1" ? "BF" : "OTHER");
        return CommonTriggerTimingTests.Change(state, "VICTIM", unit => unit with { Damage = 2 });
    }

    [Fact]
    public async Task PreventedDamageIsNotCountedButTheLinkedReplayCanStillBeChosen()
    {
        var initial = Position();
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["VICTIM"] = initial.CardObjects["VICTIM"] with { UntilEndOfTurnEffects = ["PREVENT_NEXT_DAMAGE_THIS_TURN"] } } };
        var driver = Driver(initial, "prevented-damage");
        await Cast(driver);
        Assert.Equal(0, driver.State.CardObjects["VICTIM"].Damage);
        await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
        await driver.Top();
        Assert.Equal(2, driver.State.CardObjects["HOST"].Damage);
        await Decline(driver);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualEchoInstructionsKeepSeparateDecisionsAndSharedDamageHistory(bool replayFirst)
    {
        var initial = Position() with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] };
        var driver = Driver(initial, replayFirst ? "echo-replay-first" : "echo-decline-both");
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["VICTIM"], OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["VICTIM"])]));
        await driver.Top();
        Assert.Equal(4, driver.State.CardObjects["VICTIM"].Damage);
        AssertReplayHasNoResolvingSpell(driver.State);
        if (replayFirst)
        {
            // The card is on the chain again, so the second instruction has nothing left to play.
            await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
            Assert.Null(driver.State.PendingEffectPlay);
            await driver.Top();
            Assert.Equal(4, driver.State.CardObjects["HOST"].Damage);
            await Decline(driver);
        }
        else
        {
            await Decline(driver);
            AssertReplayHasNoResolvingSpell(driver.State);
            await Decline(driver);
        }
        Assert.Contains("GRENADE", driver.State.PlayerZones["P1"].Graveyard);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    // CN 354.3-354.4: the echo and the cleanup are over before either unit's controller may play the spell again.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AnEchoedSpellIsOverBeforeItIsPlayedAgain(bool first, bool second)
    {
        var initial = RadGearTestPosition.Put(WithPhoenix("OGN·219/298", "P2"), "STUDENT", "OGN·103/298", "P1", "BASE")
            with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] };
        var driver = Driver(initial, $"echo-over-{first}-{second}");
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["VICTIM"], OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["ALLY"])]));
        await driver.Top();
        Assert.Contains("VICTIM", driver.State.PlayerZones["P2"].Graveyard);
        Assert.Equal(2, driver.State.CardObjects["ALLY"].Damage);
        if (first) await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["ENEMY"]));
        else
        {
            await Decline(driver);
            Assert.Equal("P1", Assert.IsType<PendingEffectPlayState>(driver.State.PendingEffectPlay).PlayerId);
            if (second) await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["ALLY"]));
            else await Decline(driver);
        }
        Assert.Null(driver.State.PendingEffectPlay);
        string[] chain = [.. first ? ["P2 GRENADE"] : Array.Empty<string>(), .. second ? ["P1 GRENADE"] : Array.Empty<string>(), "P1 STUDENT", "P1 PHOENIX"];
        Assert.Equal(chain, driver.State.StackItems.Select(item => $"{item.ControllerId} {item.SourceObjectId}"));
        var cost = Assert.IsType<PendingPaymentState>(driver.State.PendingPayment);
        await driver.Act("P1", new PayCostCommand(cost.PaymentId, cost.PaymentWindow, ["PAY"]));
        await driver.Top();
        await driver.Act("P1", new PlayCardCommand("PHOENIX", DestructionGraveyardFamilyTests.Phoenix, []));
        while (driver.State.StackItems.Count > 0 || driver.State.PendingEffectPlay is not null)
            await (driver.State.PendingEffectPlay is null ? driver.Top() : Decline(driver));
        Assert.Contains("PHOENIX", driver.State.PlayerZones["P1"].Base);
        Assert.Equal(first, driver.State.PlayerZones["P2"].Graveyard.Contains("ENEMY"));
        Assert.Equal(second, driver.State.PlayerZones["P1"].Graveyard.Contains("ALLY"));
        Assert.Contains("GRENADE", driver.State.PlayerZones["P1"].Graveyard);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("unit")]
    [InlineData("controller")]
    public async Task ASaveCannotChangeWhoIsAskedNext(string change)
    {
        var driver = Driver(Position() with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] }, $"forged-next-{change}");
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["VICTIM"], OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["HOST"])]));
        await driver.Top();
        var pending = driver.State.PendingEffectPlay!;
        var next = Assert.Single(pending.SourceReplay!.Later!);
        Assert.Equal(("HOST", "P1"), (next.Unit.ObjectId, next.ControllerId));
        SourceReplayOffer[] later = change switch {
            "none" => [], "unit" => [next with { Unit = new("GRENADE", 1) }], _ => [next with { ControllerId = "P2" }] };
        var forged = driver.State with { PendingEffectPlay = pending with { SourceReplay = pending.SourceReplay with { Later = later } } };
        Assert.Contains(OfficialInsightAndSpellLockTests.Errors(forged), error => error.Contains("source replay"));
    }

    [Fact]
    public async Task ActualInvalidTargetSkipsBothDamageAndItsLinkedReplay()
    {
        var initial = AttackDamageDistributionTests.Spell(Position(), "RETURN", "OGN·104/298", "P2");
        var driver = Driver(initial, "invalid-target");
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["VICTIM"]));
        await driver.Act("P1", new PassPriorityCommand());
        await driver.Act("P2", new PlayCardCommand("RETURN", "OGN·104/298", ["VICTIM"]));
        await driver.Top();
        var resolved = await driver.Top();
        Assert.Null(driver.State.PendingEffectPlay);
        Assert.DoesNotContain(resolved.Events, e => e.Kind == "DAMAGE_APPLIED");
        Assert.Contains("GRENADE", driver.State.PlayerZones["P1"].Graveyard);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 1, true)]
    [InlineData(2, 2, false)]
    [InlineData(2, 3, true)]
    public async Task ActualReplayQuotesTheAlternativeBaseCostPlusSpellshield(int shield, int power, bool payable)
    {
        var initial = Position();
        initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) {
            ["P2"] = new(0, 0, new Dictionary<string, int> { [RuneTrait.Blue] = power }) },
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["HOST"] = initial.CardObjects["HOST"] with { Tags = shield == 0 ? initial.CardObjects["HOST"].Tags : [..initial.CardObjects["HOST"].Tags, "法盾2"] } } };
        var driver = Driver(initial, $"cost-{shield}-{power}");
        await Cast(driver);
        var prompt = ResolutionResult.BuildPrompts(driver.State)["P2"];
        var quote = new CoreRuleEngine().PreviewPlayCard(driver.State, "P2", new("quote", prompt.PromptId!, driver.State.Tick,
            new("GRENADE", Card, ["HOST"])));
        Assert.True(quote.IsValid, quote.Message);
        Assert.Equal(payable, quote.CanPay);
        if (payable)
        {
            await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
            Assert.Equal(0, driver.State.RunePools["P2"].Mana);
            Assert.Equal(power - 1 - shield, driver.State.RunePools["P2"].TotalPower);
            await driver.Top();
        }
        await Decline(driver);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task TheNewlyPlayedSpellCanBeCounteredBeforeItsNextDamage()
    {
        var initial = AttackDamageDistributionTests.Spell(Position(), "COUNTER", "OGN·064/298", "P1");
        var driver = Driver(initial, "counter-replay");
        await Cast(driver);
        await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
        var child = Assert.Single(driver.State.StackItems);
        Assert.Equal("P2", child.ControllerId);
        await driver.Act("P2", new PassPriorityCommand());
        await driver.Act("P1", new PlayCardCommand("COUNTER", "OGN·064/298", [child.StackItemId]));
        await driver.Top();
        Assert.Equal(0, driver.State.CardObjects["HOST"].Damage);
        Assert.Empty(driver.State.StackItems);
        Assert.Null(driver.State.PendingEffectPlay);
        Assert.Contains("GRENADE", driver.State.PlayerZones["P1"].Graveyard);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Theory]
    [InlineData("actor")]
    [InlineData("source-generation")]
    [InlineData("source-zone")]
    [InlineData("power-waiver")]
    [InlineData("mana-waiver")]
    [InlineData("completion")]
    [InlineData("turn")]
    [InlineData("history-amount")]
    [InlineData("history-tick")]
    [InlineData("unit-generation")]
    [InlineData("execution-index")]
    [InlineData("actor-and-controller")]
    public async Task RecoveryRejectsIndependentSourceReplayContinuationMutations(string mutation)
    {
        var driver = new StandbyDefendObserverTests.Driver(Position());
        await Cast(driver);
        var state = driver.State; var p = state.PendingEffectPlay!;
        var c = p.SourceReplay!; var progress = c.Progress;
        var forged = mutation switch {
            "actor" => p with { PlayerId = "P1" },
            "actor-and-controller" => p with { PlayerId = "P1", SourceReplay = c with { ControllerId = "P1" } },
            "unit-generation" => p with { SourceReplay = c with { Unit = new("VICTIM", 999999) } },
            "execution-index" => p with { Parent = p.Parent with { CompletedRepeatExecutions = 999999 } },
            "source-generation" => p with { Sources = new Dictionary<string, long> { ["GRENADE"] = 999999 } },
            "source-zone" => p with { SourceZone = "HAND" },
            "power-waiver" => p with { IgnoreBasePower = false },
            "mana-waiver" => p with { IgnoreBaseMana = false },
            "completion" => p with { SourceReplay = c with { DecisionCompleted = true } },
            "turn" => p with { SourceReplay = c with { Progress = progress with { TurnNumber = 999999 } } },
            "history-amount" => p with { SourceReplay = c with { Progress = progress with {
                DamageOccurrences = [progress.DamageOccurrences[0] with { Amount = 0 }] } } },
            _ => p with { SourceReplay = c with { Progress = progress with {
                DamageOccurrences = [progress.DamageOccurrences[0] with { Tick = 999999 }] } } }
        };
        if (mutation is "turn" or "history-amount" or "history-tick")
            forged = forged with { Parent = p.Parent with { SourceReplay = forged.SourceReplay!.Progress } };
        Assert.Contains(OfficialInsightAndSpellLockTests.Errors(state with { PendingEffectPlay = forged }),
            e => e.Contains("source replay"));
    }

    [Fact]
    public async Task AReturnedEarlierDamageRecipientCannotLeakItsCurrentPrivateIncarnation()
    {
        var initial = AttackDamageDistributionTests.Spell(Position(), "RETURN", "OGN·104/298", "P2");
        var driver = Driver(initial, "history-recipient-private");
        await Cast(driver);
        await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
        await driver.Act("P2", new PlayCardCommand("RETURN", "OGN·104/298", ["VICTIM"]));
        await driver.Top();
        Assert.Equal("HAND", driver.State.ObjectLocations["VICTIM"].Zone);
        await driver.Top();
        Assert.Equal(3, driver.State.CardObjects["HOST"].Damage);
        await Decline(driver);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task ACompletedTurnAndFreshIncarnationDoNotInheritOldDamageHistory()
    {
        var initial = Position();
        var driver = Driver(initial, "expires-new-incarnation");
        await Cast(driver);
        await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
        await driver.Top();
        await Decline(driver);
        await driver.Act("P1", new EndTurnCommand());
        Assert.True(driver.State.TurnNumber > initial.TurnNumber);
        Assert.Equal(0, driver.State.CardObjects["HOST"].Damage);
        Assert.Equal(0, driver.State.CardObjects["VICTIM"].Damage);
        Assert.Null(driver.State.PendingEffectPlay);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
        var fresh = Position() with { TurnNumber = driver.State.TurnNumber };
        fresh = fresh with { CardObjects = new Dictionary<string, CardObjectState>(fresh.CardObjects) {
            ["GRENADE"] = fresh.CardObjects["GRENADE"] with { ObjectGeneration = 2 } } };
        var independent = Driver(fresh, "fresh-incarnation");
        await Cast(independent);
        Assert.Equal(2, independent.State.CardObjects["VICTIM"].Damage);
        Assert.Equal(3, independent.State.PendingEffectPlay!.SourceReplay!.Progress.Source.Generation);
        await Decline(independent);
        await RideTheWindCurrentMovementTests.Replay(fresh, independent);
    }

    [Fact]
    public async Task AMinionThatCeasedToExistStillGaveItsControllerTheReplay()
    {
        var initial = Position();
        var token = Assert.Single(P6TokenFactoryCatalog.GetAll(), c => c.CardNo == P6TokenFactoryCatalog.ZaunMinionTokenCardNo);
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["VICTIM"] = token.CreateObject("VICTIM", "P2", "P2") } };
        var driver = Driver(initial, "minion-handoff");
        await Cast(driver);
        Assert.False(driver.State.CardObjects.ContainsKey("VICTIM"));
        await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
        await driver.Top();
        Assert.Equal(3, driver.State.CardObjects["HOST"].Damage);
        await Decline(driver);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    // The card made into a token that copies it.
    internal static CardObjectState Image(CardObjectState card)
        => card with { TokenFactoryCardNo = P6TokenFactoryCatalog.ImageTokenCardNo,
            CopyFaceTransitions = [new(0, card.ObjectGeneration, P6TokenFactoryCatalog.ImageTokenCardNo, card.CardNo!)] };

    [Fact]
    public async Task ThePhoenixIsPlayedForAnImageASpellDestroyed()
    {
        var initial = CommonTriggerTimingTests.Change(WithPhoenix("OGN·219/298", "P2"), "VICTIM", Image);
        var driver = Driver(initial, "image-phoenix");
        await Cast(driver);
        Assert.False(driver.State.CardObjects.ContainsKey("VICTIM"));
        await Decline(driver);
        var cost = Assert.IsType<PendingPaymentState>(driver.State.PendingPayment);
        await driver.Act("P1", new PayCostCommand(cost.PaymentId, cost.PaymentWindow, ["PAY"]));
        await driver.Top();
        await driver.Act("P1", new PlayCardCommand("PHOENIX", DestructionGraveyardFamilyTests.Phoenix, []));
        while (driver.State.StackItems.Count > 0) await driver.Top();
        Assert.Contains("PHOENIX", driver.State.PlayerZones["P1"].Base);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task AnImageThatCeasedToExistStillGaveItsControllerTheReplay()
    {
        var initial = CommonTriggerTimingTests.Change(Position(), "VICTIM", unit => Image(unit) with { Damage = 3 });
        var driver = Driver(initial, "image-handoff");
        await Cast(driver);
        Assert.False(driver.State.CardObjects.ContainsKey("VICTIM"));
        await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
        await driver.Top();
        Assert.Equal(3, driver.State.CardObjects["HOST"].Damage);
        await Decline(driver);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task ARealFriendlyTargetGivesItsControllerTheSameReplayPermission()
    {
        var initial = Position();
        var driver = Driver(initial, "friendly-recipient");
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["HOST"]));
        await driver.Top();
        Assert.Equal("P1", driver.State.PendingEffectPlay!.PlayerId);
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["VICTIM"]));
        await driver.Top();
        Assert.Equal(3, driver.State.CardObjects["VICTIM"].Damage);
        await Decline(driver);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("source-null")]
    [InlineData("source-generation")]
    [InlineData("history-null")]
    [InlineData("history-id")]
    [InlineData("premature-completion")]
    public async Task RecoveryRejectsMissingOrForgedProgressOnTheActuallyReplayedStackItem(string mutation)
    {
        var driver = new StandbyDefendObserverTests.Driver(Position());
        await Cast(driver);
        await driver.Act("P2", new PlayCardCommand("GRENADE", Card, ["HOST"]));
        var item = Assert.Single(driver.State.StackItems); var progress = item.SourceReplay!;
        var forged = mutation switch {
            "missing" => item with { SourceReplay = null },
            "premature-completion" => item with { SourceReplayDecisionCompleted = true },
            "source-null" => item with { SourceReplay = progress with { Source = null! } },
            "source-generation" => item with { SourceReplay = progress with { Source = new("GRENADE", 999999) } },
            "history-null" => item with { SourceReplay = progress with { DamageOccurrences = null! } },
            _ => item with { SourceReplay = progress with { DamageOccurrences = [progress.DamageOccurrences[0] with { StackItemId = "STACK-FORGED-GRENADE" }] } }
        };
        Assert.Contains(OfficialInsightAndSpellLockTests.Errors(driver.State with { StackItems = [forged] }), e => e.Contains("source replay"));
    }

    internal static async Task<ResolutionResult> Cast(StandbyDefendObserverTests.Driver driver)
    {
        await driver.Act("P1", new PlayCardCommand("GRENADE", Card, ["VICTIM"]));
        return await driver.Top();
    }
    internal static Task<ResolutionResult> Decline(StandbyDefendObserverTests.Driver driver)
    {
        var p = Assert.IsType<PendingEffectPlayState>(driver.State.PendingEffectPlay);
        return driver.Act(p.PlayerId, new ChooseCardsCommand(p.ChoiceId, "EFFECT_PLAY", []));
    }

    internal static StandbyDefendObserverTests.Driver Driver(MatchState state, string branch)
    {
        var root = Environment.GetEnvironmentVariable("RIFTBOUND_DANCING_GRENADE_EVIDENCE");
        return new(state, string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, branch));
    }
}
