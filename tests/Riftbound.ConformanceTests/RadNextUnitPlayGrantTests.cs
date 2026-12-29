using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RadNextUnitPlayGrantTests
{
    private const string Spell = "RAD·154/167", Unit = "OGN·001/298";
    private const string Used = "TURN_UNIT_PLAY_GRANT_USED|";

    private static MatchState Position()
    {
        var state = TurnUnitPlayGrantsTests.Position(Spell);
        state = HandDiscardObserverTests.Put(state, "FOLLOW", Unit, "P1", "HAND");
        var cards = state.CardObjects.ToDictionary(); var locations = state.ObjectLocations.ToDictionary();
        var zones = state.PlayerZones.ToDictionary();
        foreach (var id in new[] { "OTHER", "OPEN" }) {
            cards[id] = new(id, cardNo: "OGN·278/298", ownerId: "P2", controllerId: id == "OTHER" ? "P2" : null,
                tags: [P6TokenFactoryCatalog.BattlefieldCardTag]);
            locations[id] = new("P2", "BATTLEFIELD", id);
            zones["P2"] = zones["P2"] with { Battlefields = zones["P2"].Battlefields.Append(id).Distinct(StringComparer.Ordinal).ToArray() };
        }
        return state with { CardObjects = cards, ObjectLocations = locations, PlayerZones = zones };
    }

    private static async Task Grant(Driver game, string source = "GRANT")
    {
        await game.Act("P1", new PlayCardCommand(source, Spell, [])); await game.Top();
    }

    private static async Task ChooseTokenLocation(Driver game, string destination)
    {
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("TOKEN_PLAY_LOCATION", choice.Request.Kind);
        await game.Act(choice.Request.PlayerId, new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", [destination]));
    }

    private static async Task CloseShowdown(Driver game)
    {
        for (var step = 0; step < 12 && game.State.SpellDuelState.IsActive; step++) {
            if (game.State.StackItems.Count > 0) await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
            else await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        }
        Assert.False(game.State.SpellDuelState.IsActive);
    }

    [Fact]
    public async Task OfficialPrintingKeepsItsReactionAndNextUnitText()
    {
        var card = Assert.Single((await OfficialCardCatalog.LoadRuntimeAsync()).Cards, c => c.CardNo == Spell);
        Assert.Equal(39662, card.Id); Assert.Equal(2, card.Energy); Assert.Null(card.ReturnEnergy);
        Assert.Equal("最终抚慰", card.CardName); Assert.Equal("伊芙琳", card.Hero);
        Assert.Contains("下一名单位", card.CardEffect); Assert.Contains("正面朝下", card.CardEffect);
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(Spell, out var behavior));
        Assert.True(behavior.CanPlayDuringPriority); Assert.True(behavior.TurnUnitPlayGrantNextOnly);
        Assert.True(behavior.TurnUnitPlayGrantAnyBattlefield);
    }

    [Theory]
    [InlineData("BASE")] [InlineData("BATTLEFIELD:F")] [InlineData("BATTLEFIELD:OTHER")] [InlineData("BATTLEFIELD:OPEN")]
    public async Task TheNextUnitCanEnterAnyBattlefieldOrBaseAndGetsOneRespondableBoon(string destination)
    {
        var game = new Driver(Position()); await Grant(game);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: destination));
        var at = game.State.ObjectLocations["UNIT"];
        Assert.Equal(destination == "BASE" ? "BASE" : "BATTLEFIELD", at.Zone);
        if (destination != "BASE") Assert.Equal(destination[12..], at.BattlefieldObjectId);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["UNIT"].Tags);
        Assert.Single(game.State.StackItems, item => item.TurnUnitPlayBoon is not null);
        Assert.Single(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith(Used, StringComparison.Ordinal));
        await game.Top(); Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["UNIT"].Tags);
        await CloseShowdown(game);
        await Reject(game.State, new("FOLLOW", Unit, [], Destination:
            destination == "BATTLEFIELD:OPEN" ? "BATTLEFIELD:OTHER" : "BATTLEFIELD:OPEN"));
        await game.Act("P1", new PlayCardCommand("FOLLOW", Unit, [], Destination: "BASE"));
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["FOLLOW"].Tags);
        Assert.DoesNotContain(game.State.StackItems, item => item.TurnUnitPlayBoon is not null);
        await game.Replay();
    }

    [Fact]
    public async Task InvalidLocationsAndAnUnpaidPlayDoNotConsumeTheGrant()
    {
        var game = new Driver(Position()); await Grant(game);
        await Reject(game.State, new("UNIT", Unit, [], Destination: "BATTLEFIELD:INVENTED"));
        var poor = game.State with { RunePools = new Dictionary<string, RunePool>(game.State.RunePools) { ["P1"] = RunePool.Empty } };
        await Reject(poor, new("UNIT", Unit, [], Destination: "BATTLEFIELD:OTHER"));
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith(Used, StringComparison.Ordinal));
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: "BASE")); await game.Top(); await game.Replay();
    }

    [Fact]
    public async Task AnExplicitBattlefieldProhibitionStillRejectsTheGrantedPlay()
    {
        var state = Position();
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["OTHER"] = state.CardObjects["OTHER"] with { CardNo = "SFD·216/221" } } };
        var game = new Driver(state); await Grant(game);
        await Reject(game.State, new("UNIT", Unit, [], Destination: "BATTLEFIELD:OTHER"));
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith(Used, StringComparison.Ordinal));
        await game.Replay();
    }

    [Fact]
    public async Task ARealFaceDownUnitCanUseTheNextUnitPermissionAtAnotherBattlefield()
    {
        var game = await HiddenAtFWithAResponseWindow("OGN·135/298");
        await Reject(game.State, new("SHADOW", "OGN·135/298", [], Destination: "BATTLEFIELD:OTHER"));
        await FlipToOther(game, "OGN·135/298");
        Assert.False(game.State.CardObjects["SHADOW"].IsFaceDown);
        await game.Top(); Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["SHADOW"].Tags);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StandbyShortcutRequiresTheOriginalBattlefieldEvenAfterAGrant(bool rockfall)
    {
        const string card = "OGN·135/298";
        var game = await HiddenAtFWithAResponseWindow(card, state => rockfall
            ? state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
                { ["F"] = state.CardObjects["F"] with { CardNo = "SFD·216/221" } } }
            : state);
        await GrantInResponse(game);
        var candidates = game.PromptFor("P1").Candidates!;
        var shortcut = new RevealCardCommand("SHADOW", card, [], "STANDBY_REACTION", ["STANDBY_REVEAL_0"], "BATTLEFIELD:F");
        Assert.Equal(!rockfall, candidates.Any(c => c.Enabled && c.Action == CommandTypes.RevealCard
            && c.Sources!.Any(s => s.Id == "SHADOW")));
        var play = Assert.Single(candidates, c => c.Enabled && c.Action == CommandTypes.PlayCard);
        var rows = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(play.Metadata!["sourceRequirements"]);
        var row = Assert.Single(rows, r => Equals(r["sourceObjectId"], "SHADOW"));
        var destinations = Assert.IsAssignableFrom<IReadOnlyList<ActionPromptChoiceDto>>(row["destinationChoices"]);
        Assert.Equal(!rockfall, destinations.Any(d => d.Id == "BATTLEFIELD:F"));
        Assert.Contains(destinations, d => d.Id == "BATTLEFIELD:OTHER");
        if (rockfall)
        {
            await RadGearTestPosition.Reject(game.State, "P1", shortcut);
            await game.Act("P1", new PlayCardCommand("SHADOW", card, [], Destination: "BATTLEFIELD:OTHER"));
        }
        else await game.Act("P1", shortcut);
        Assert.Equal(rockfall ? "OTHER" : "F", game.State.ObjectLocations["SHADOW"].BattlefieldObjectId);
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["SHADOW"].Tags);
        await game.Replay();
    }

    // CN 811.1.d.3: the play skill of a unit that was face down chooses at the battlefield the unit entered.
    [Theory]
    [InlineData("SFD·138/221")] [InlineData("OGN·097/298")] [InlineData("VEN·099")]
    public async Task AFaceDownUnitsPlaySkillChoosesAtTheBattlefieldItEntered(string card)
    {
        var game = await HiddenAtFWithAResponseWindow(card, state => {
            state = OfficialHoldSequenceTests.AddUnit(state, "THERE", Unit, "OTHER", "P2");
            // OTHER adds one, so this unit has three might where SFD·138 looks for "three or less".
            return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["THERE"] = state.CardObjects["THERE"] with { Power = 2 } } };
        });
        await FlipToOther(game, card);
        var choice = await SkillTargetChoice(game);
        Assert.Contains("THERE", choice.LegalObjectIds);
        Assert.DoesNotContain("SHADOW-INSIDE", choice.LegalObjectIds);
        await RadGearTestPosition.Reject(game.State, "P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["SHADOW-INSIDE"]));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["THERE"]));
        await game.ColdCheckpoint();
        await ResolveDownToTheOpponentsCard(game);
        Assert.True(card switch {
            "SFD·138/221" => game.State.PlayerZones["P2"].Hand.Contains("THERE"),
            "OGN·097/298" => CurrentPowerTargetTests.DisplayPower(game.State, "THERE") == 1,
            _ => game.State.CardObjects["THERE"].IsEmpowered });
        await game.Replay();
    }

    // CN 811.1.d.3.a: a unit that has left names no battlefield, so what its play skill chose is no longer a legal target.
    [Theory]
    [InlineData("SFD·138/221")] [InlineData("OGN·097/298")] [InlineData("VEN·099")]
    public async Task AFaceDownUnitsPlaySkillLosesItsTargetWhenTheUnitLeaves(string card)
    {
        const string back = "OGN·104/298";
        var game = await HiddenAtFWithAResponseWindow(card, state => AttackDamageDistributionTests.Spell(state, "BACK", back, "P1"));
        await game.Act("P1", new PlayCardCommand("SHADOW", card, []));
        var choice = await SkillTargetChoice(game);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["SHADOW-INSIDE"]));
        await game.Act("P1", new TapRuneCommand("NEXT-UNIT-MANA-1"));
        Assert.True(TargetIsLegalOnTheChain(game));
        await game.Act("P1", new PlayCardCommand("BACK", back, ["SHADOW"])); await game.Top();
        Assert.Contains("SHADOW", game.State.PlayerZones["P1"].Hand);
        Assert.False(TargetIsLegalOnTheChain(game));
        await ResolveDownToTheOpponentsCard(game);
        Assert.Equal("F", game.State.ObjectLocations["SHADOW-INSIDE"].BattlefieldObjectId);
        Assert.Equal(3, CurrentPowerTargetTests.Snapshot(game.State).GetProperty("players").GetProperty("P1")
            .GetProperty("objects").GetProperty("SHADOW-INSIDE").GetProperty("effectivePower").GetInt32());
        Assert.False(game.State.CardObjects["SHADOW-INSIDE"].IsEmpowered);
        await game.Replay();
    }

    // 凯南 VEN·135 buys his stun after choosing the unit. The same rule applies, although his text only says "a unit".
    [Theory]
    [InlineData("VEN·135")] [InlineData("VEN·135a")]
    public async Task AFaceDownKennenStunsOnlyAtTheBattlefieldHeEntered(string card)
    {
        var game = await HiddenAtFWithAResponseWindow(card, state => OfficialHoldSequenceTests.AddUnit(state, "THERE", Unit, "OTHER", "P2"));
        foreach (var n in new[] { 3, 4 }) await game.Act("P1", new TapRuneCommand("NEXT-UNIT-MANA-" + n));
        await FlipToOther(game, card);
        var choice = await SkillTargetChoice(game);
        Assert.Equal(["SHADOW", "THERE"], choice.LegalObjectIds.Order(StringComparer.Ordinal));
        await RadGearTestPosition.Reject(game.State, "P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["SHADOW-INSIDE"]));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["THERE"]));
        await PayForTheStun(game);
        await game.ColdCheckpoint();
        await ResolveDownToTheOpponentsCard(game);
        Assert.Contains("STUNNED", game.State.CardObjects["THERE"].UntilEndOfTurnEffects);
        await game.Replay();
    }

    [Fact]
    public async Task AFaceDownKennenStunsNobodyOnceHeHasLeft()
    {
        const string card = "VEN·135", back = "OGN·104/298";
        var game = await HiddenAtFWithAResponseWindow(card, state => AttackDamageDistributionTests.Spell(state, "BACK", back, "P1"));
        foreach (var n in new[] { 1, 2, 3 }) await game.Act("P1", new TapRuneCommand("NEXT-UNIT-MANA-" + n));
        await game.Act("P1", new PlayCardCommand("SHADOW", card, []));
        var choice = await SkillTargetChoice(game);
        Assert.DoesNotContain("SHADOW-OUTSIDE", choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["SHADOW-INSIDE"]));
        await PayForTheStun(game);
        Assert.True(TargetIsLegalOnTheChain(game));
        await game.Act("P1", new PlayCardCommand("BACK", back, ["SHADOW"])); await game.Top();
        Assert.False(TargetIsLegalOnTheChain(game));
        await ResolveDownToTheOpponentsCard(game);
        Assert.DoesNotContain("STUNNED", game.State.CardObjects["SHADOW-INSIDE"].UntilEndOfTurnEffects);
        await game.Replay();
    }

    // CN 811.1.d.3: a target named together with the unit has to be where the unit enters, too.
    [Fact]
    public async Task AFaceDownUnitsNamedTargetIsCheckedAtTheBattlefieldItEnters()
    {
        const string card = "OGN·097/298";
        var game = await HiddenAtFWithAResponseWindow(card, state => OfficialHoldSequenceTests.AddUnit(state, "THERE", Unit, "OTHER", "P2"));
        var before = CurrentPowerTargetTests.DisplayPower(game.State, "THERE");
        await GrantInResponse(game);
        await Reject(game.State, new("SHADOW", card, ["SHADOW-INSIDE"], Destination: "BATTLEFIELD:OTHER"));
        await game.Act("P1", new PlayCardCommand("SHADOW", card, ["THERE"], Destination: "BATTLEFIELD:OTHER"));
        Assert.Equal("OTHER", game.State.ObjectLocations["SHADOW"].BattlefieldObjectId);
        await OrderOwnTriggers(game);
        await ResolveDownToTheOpponentsCard(game);
        Assert.Equal(before - 2, CurrentPowerTargetTests.DisplayPower(game.State, "THERE"));
        await game.Replay();
    }

    // CN 811.1.d.3.a: a friendly unit is still chosen at the battlefield the card was hidden at.
    [Fact]
    public async Task AFaceDownHerdStillStrengthensAFriendlyUnitWhereItWasHidden()
    {
        const string herd = "RAD·081/167";
        var game = await HiddenAtFWithAResponseWindow(herd);
        await FlipToOther(game, herd);
        var choice = await SkillTargetChoice(game);
        var power = game.State.CardObjects["SHADOW-INSIDE"].Power;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["SHADOW-INSIDE"]));
        await ResolveDownToTheOpponentsCard(game);
        Assert.Equal(power + 3, game.State.CardObjects["SHADOW-INSIDE"].Power);
        Assert.Contains("SHADOW", game.State.PlayerZones["P1"].MainDeck);
        await game.Replay();
    }

    // P1 hides the card at F. On the next turn P2 plays REPLY and passes, so P1 may answer with it.
    private static async Task<Driver> HiddenAtFWithAResponseWindow(string card, Func<MatchState, MatchState>? change = null)
    {
        var initial = HandDiscardObserverTests.Put(StandbySourceRulesTests.Position(card), "GRANT", Spell, "P1", "HAND");
        foreach (var n in new[] { 1, 2, 3, 4 }) {
            var id = "NEXT-UNIT-MANA-" + n;
            initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                [id] = new(id, cardNo: "UNL-R03", ownerId: "P1", controllerId: "P1", tags: [CardObjectTags.RuneCard, "COLOR:blue"]) },
                ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) { [id] = new("P1", "BASE") },
                PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones) { ["P1"] = initial.PlayerZones["P1"] with {
                    Base = initial.PlayerZones["P1"].Base.Append(id).ToArray() } } };
        }
        initial = AttackDamageDistributionTests.Spell(initial, "REPLY", "OGN·048/298", "P2");
        var game = new Driver(change is null ? initial : change(initial));
        await game.Act("P1", new HideCardCommand("SHADOW", card, "BATTLEFIELD:F", ["STANDBY_A"]));
        await FaceDownPlayTestDriver.NextTurn(game);
        foreach (var n in new[] { 1, 2, 3 }) await game.Act("P2", new TapRuneCommand("SHADOW-P2-RUNE-" + n));
        foreach (var n in new[] { 4, 5 }) await game.Act("P2", new RecycleRuneCommand("SHADOW-P2-RUNE-" + n));
        await game.Act("P2", new PlayCardCommand("REPLY", "OGN·048/298", []));
        await game.Act("P2", new PassPriorityCommand());
        return game;
    }

    private static async Task GrantInResponse(Driver game)
    {
        foreach (var n in new[] { 1, 2 }) await game.Act("P1", new TapRuneCommand("NEXT-UNIT-MANA-" + n));
        await Grant(game);
        Assert.Equal("P2", game.State.PriorityPlayerId);
        await game.Act("P2", new PassPriorityCommand());
    }

    private static async Task FlipToOther(Driver game, string card)
    {
        await GrantInResponse(game);
        await game.Act("P1", new PlayCardCommand("SHADOW", card, [], Destination: "BATTLEFIELD:OTHER"));
        Assert.Equal("OTHER", game.State.ObjectLocations["SHADOW"].BattlefieldObjectId);
    }

    private static async Task PayForTheStun(Driver game)
    {
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal(2, payment.ManaCost);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
    }

    // What P1 sees on the chain for the skill of the unit that was face down.
    private static bool TargetIsLegalOnTheChain(Driver game)
    {
        var item = game.SnapshotFor("P1").Stack.Select(entry => Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(entry))
            .Single(entry => Equals(entry["sourceObjectId"], "SHADOW"));
        return Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<bool?>>(item["targetValidity"])) == true;
    }

    // The unit's own skill and the grant's boon trigger together, so P1 orders them first.
    private static async Task OrderOwnTriggers(Driver game)
    {
        if (game.State.TriggerQueue.Count > 1)
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
    }

    private static async Task<PendingCardChoiceState> SkillTargetChoice(Driver game)
    {
        await OrderOwnTriggers(game);
        return Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
    }

    private static async Task ResolveDownToTheOpponentsCard(Driver game)
    {
        for (var step = 0; step < 3 && game.State.StackItems[^1].SourceObjectId != "REPLY"; step++) await game.Top();
        Assert.Equal("REPLY", game.State.StackItems[^1].SourceObjectId);
    }

    [Fact]
    public async Task AnUnusedPermissionExpiresBeforeTheNextTurn()
    {
        var game = new Driver(Position()); await Grant(game);
        await FaceDownPlayTestDriver.NextTurn(game);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith("TURN_UNIT_PLAY_GRANT", StringComparison.Ordinal));
        await FaceDownPlayTestDriver.NextTurn(game);
        await Reject(game.State, new("UNIT", Unit, [], Destination: "BATTLEFIELD:OTHER")); await game.Replay();
    }

    [Fact]
    public async Task SpellsDoNotConsumeTheNextUnitAndTheGrantDoesNotChangeUnitTiming()
    {
        var state = HandDiscardObserverTests.Put(Position(), "OTHER-SPELL", "OGN·048/298", "P1", "HAND");
        var game = new Driver(state); await Grant(game);
        await game.Act("P1", new PlayCardCommand("OTHER-SPELL", "OGN·048/298", []));
        await Reject(game.State, new("UNIT", Unit, [], Destination: "BATTLEFIELD:OTHER"));
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith(Used, StringComparison.Ordinal));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: "BASE")); await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["UNIT"].Tags); await game.Replay();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task MultipleGrantsObserveTheSameNextUnitAndNeverApplyToTheFollowingUnit(bool echo)
    {
        var state = HandDiscardObserverTests.Put(Position(), "GRANT2", Spell, "P1", "HAND");
        if (echo) state = state with { UntilEndOfTurnEffects = state.UntilEndOfTurnEffects.Append(EchoCostRules.GrantPrefix + "P1").ToArray() };
        var game = new Driver(state);
        if (echo) {
            await game.Act("P1", new PlayCardCommand("GRANT", Spell, [], OptionalCosts: ["ECHO"])); await game.Top();
        }
        else { await Grant(game); await Grant(game, "GRANT2"); }
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: "BASE"));
        Assert.Equal(2, game.State.TriggerQueue.Count); Assert.Equal(2, game.State.UntilEndOfTurnEffects.Count(e => e.StartsWith(Used, StringComparison.Ordinal)));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
        await game.Top(); await game.Top();
        Assert.Single(game.State.CardObjects["UNIT"].Tags, tag => tag == CardObjectTags.Boon);
        await game.Act("P1", new PlayCardCommand("FOLLOW", Unit, [], Destination: "BASE"));
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    [Fact]
    public async Task AnActuallyPlayedTokenConsumesTheGrantBeforeTheNextHandUnit()
    {
        var game = new Driver(HandDiscardObserverTests.Put(Position(), "TOKEN-SPELL", "SFD·031/221", "P1", "HAND"));
        await Grant(game); await game.Act("P1", new PlayCardCommand("TOKEN-SPELL", "SFD·031/221", [])); await game.Top();
        await ChooseTokenLocation(game, "BASE");
        var token = Assert.Single(game.State.CardObjects.Values, c => c.Tags.Contains(CardObjectTags.SandSoldier));
        Assert.Single(game.State.StackItems, item => item.TurnUnitPlayBoon is not null); await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[token.ObjectId].Tags);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: "BASE"));
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    [Theory]
    [InlineData("BASE")] [InlineData("BATTLEFIELD:F")] [InlineData("BATTLEFIELD:OTHER")] [InlineData("BATTLEFIELD:OPEN")]
    public async Task AnEffectPlayedTokenSelectsItsRealEntryLocationBeforeAnyBoonOrBattle(string destination)
    {
        var game = new Driver(HandDiscardObserverTests.Put(Position(), "TOKEN-SPELL", "SFD·031/221", "P1", "HAND"));
        await Grant(game); await game.Act("P1", new PlayCardCommand("TOKEN-SPELL", "SFD·031/221", [])); await game.Top();
        Assert.DoesNotContain(game.State.CardObjects.Values, card => card.Tags.Contains(CardObjectTags.SandSoldier));
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith(Used, StringComparison.Ordinal));
        var choice = game.State.PendingRuleChoice!;
        Assert.Equal(new[] { "BASE", "BATTLEFIELD:F", "BATTLEFIELD:OPEN", "BATTLEFIELD:OTHER" }, choice.Request.Options.Select(option => option.Id));
        await ChooseTokenLocation(game, destination);
        var token = Assert.Single(game.State.CardObjects.Values, card => card.Tags.Contains(CardObjectTags.SandSoldier));
        var location = game.State.ObjectLocations[token.ObjectId];
        Assert.Equal(destination == "BASE" ? "BASE" : "BATTLEFIELD", location.Zone);
        Assert.Equal(destination == "BASE" ? null : destination[12..], location.BattlefieldObjectId);
        var entry = Assert.Single(game.Events(), row => row.Event.Kind == "UNIT_TOKEN_CREATED").Event;
        Assert.Equal(location.Zone, entry.Payload["destinationZone"]);
        Assert.DoesNotContain(game.Events(), row => row.Event.Kind is "UNIT_MOVED_TO_BASE" or "UNIT_MOVED_TO_BATTLEFIELD");
        Assert.Single(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith(Used, StringComparison.Ordinal));
        await game.Top(); Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[token.ObjectId].Tags);
        await game.Replay();
    }

    [Fact]
    public async Task ATokenCannotSelectABannedBattlefieldOrAnInventedLocationOrBeChosenByTheOpponent()
    {
        var state = HandDiscardObserverTests.Put(Position(), "TOKEN-SPELL", "SFD·031/221", "P1", "HAND");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["OTHER"] = state.CardObjects["OTHER"] with { CardNo = "SFD·216/221" } } };
        var game = new Driver(state); await Grant(game);
        await game.Act("P1", new PlayCardCommand("TOKEN-SPELL", "SFD·031/221", [])); await game.Top();
        var choice = game.State.PendingRuleChoice!;
        Assert.DoesNotContain(choice.Request.Options, option => option.Id == "BATTLEFIELD:OTHER");
        foreach (var (player, destination) in new[] { ("P1", "BATTLEFIELD:OTHER"), ("P1", "BATTLEFIELD:INVENTED"), ("P2", "BASE") })
        {
            var hash = MatchStateHasher.Hash(game.State);
            var result = await new CoreRuleEngine().ResolveAsync(game.State, new("invalid-token-location", player, CommandTypes.PayCost),
                new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", [destination]), default);
            Assert.False(result.Accepted); Assert.Empty(result.Events); Assert.Equal(hash, MatchStateHasher.Hash(result.State));
        }
        await ChooseTokenLocation(game, "BASE"); await game.Top(); await game.Replay();
    }

    [Fact]
    public async Task AnInstructionThatExplicitlyPlaysItsTokenToBaseKeepsThatRestriction()
    {
        var game = new Driver(HandDiscardObserverTests.Put(Position(), "TOKEN-SPELL", "SFD·076/221", "P1", "HAND"));
        await Grant(game); await game.Act("P1", new PlayCardCommand("TOKEN-SPELL", "SFD·076/221", [])); await game.Top();
        Assert.Null(game.State.PendingRuleChoice);
        var token = Assert.Single(game.State.CardObjects.Values, card => card.TokenFactoryCardNo == "SFD·T01");
        Assert.Equal("BASE", game.State.ObjectLocations[token.ObjectId].Zone);
        await game.Top(); Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[token.ObjectId].Tags);
        await game.Replay();
    }

    [Theory]
    [InlineData("UNL-082/219")] [InlineData("UNL-082a/219")]
    public async Task ACapturedMovementOriginAtBaseRemainsBindingWhileTheTokenConsumesTheGrant(string no)
    {
        var state = OfficialHoldSequenceTests.AddUnit(Position(), "LILLIA", no, "F", "P1");
        state = LocalDestructionRecallTests.At(state, "LILLIA", "P1", "BASE");
        var game = new Driver(state); await Grant(game);
        await game.Act("P1", new MoveUnitCommand("LILLIA", "BASE", "BATTLEFIELD:OPEN"));
        Assert.Single(game.State.StackItems, item => item.MovementObserver is not null);
        await game.Top();
        Assert.Null(game.State.PendingRuleChoice);
        var token = Assert.Single(game.State.CardObjects.Values, card => card.TokenFactoryCardNo == "UNL·T07");
        Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations[token.ObjectId]);
        Assert.Single(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith(Used, StringComparison.Ordinal));
        await game.Top(); Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[token.ObjectId].Tags);
        await game.Replay();
    }

    [Fact]
    public async Task ATokenWithoutTheTemporaryGrantStillHasItsOrdinaryControlledBattlefieldChoice()
    {
        var state = HandDiscardObserverTests.Put(Position(), "TOKEN-SPELL", "SFD·031/221", "P1", "HAND");
        state = OfficialHoldSequenceTests.AddUnit(state, "LOCATION-ANCHOR", Unit, "F", "P1");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("TOKEN-SPELL", "SFD·031/221", [])); await game.Top();
        Assert.Equal(new[] { "BASE", "BATTLEFIELD:F" }, game.State.PendingRuleChoice!.Request.Options.Select(option => option.Id));
        var pending = game.State.PendingRuleChoice!;
        var forged = game.State with { PendingRuleChoice = pending with { Request = pending.Request with {
            Options = pending.Request.Options.Append(new("BATTLEFIELD:OTHER", "伪造的额外位置", ["OTHER"])).ToArray() } } };
        Assert.Contains("invalid replacement choice continuation", OfficialInsightAndSpellLockTests.Errors(forged));
        await ChooseTokenLocation(game, "BATTLEFIELD:F");
        var token = Assert.Single(game.State.CardObjects.Values, card => card.Tags.Contains(CardObjectTags.SandSoldier));
        Assert.Equal("F", game.State.ObjectLocations[token.ObjectId].BattlefieldObjectId);
        Assert.DoesNotContain(CardObjectTags.Boon, token.Tags); await game.Replay();
    }

    [Fact]
    public async Task EchoCannotReuseTheNextUnitPermissionForItsSecondToken()
    {
        var state = HandDiscardObserverTests.Put(Position(), "TOKEN-SPELL", "SFD·031/221", "P1", "HAND");
        state = OfficialHoldSequenceTests.AddUnit(state, "ENEMY-ANCHOR", Unit, "OTHER", "P2");
        state = OfficialHoldSequenceTests.AddUnit(state, "LOCATION-ANCHOR", Unit, "F", "P1");
        var game = new Driver(state); await Grant(game);
        await game.Act("P1", new PlayCardCommand("TOKEN-SPELL", "SFD·031/221", [], OptionalCosts: ["ECHO"])); await game.Top();
        await ChooseTokenLocation(game, "BATTLEFIELD:OTHER");
        var second = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("TOKEN_PLAY_LOCATION", second.Request.Kind);
        Assert.DoesNotContain(second.Request.Options, option => option.Id is "BATTLEFIELD:OTHER" or "BATTLEFIELD:OPEN");
        await ChooseTokenLocation(game, "BASE");
        var tokens = game.State.CardObjects.Values.Where(card => card.Tags.Contains(CardObjectTags.SandSoldier)).ToArray();
        Assert.Equal(2, tokens.Length);
        Assert.Single(game.State.StackItems, item => item.TurnUnitPlayBoon is not null);
        Assert.Single(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith(Used, StringComparison.Ordinal));
        await game.Top();
        Assert.Single(tokens, token => game.State.CardObjects[token.ObjectId].Tags.Contains(CardObjectTags.Boon));
        Assert.Contains(tokens, token => game.State.ObjectLocations[token.ObjectId].BattlefieldObjectId == "OTHER"
            && game.State.CardObjects[token.ObjectId].Tags.Contains(CardObjectTags.Boon));
        await game.Replay();
    }

    [Fact]
    public async Task ReturningThePlayedUnitDuringResponsesDoesNotRestoreTheSpentGrantOrLeakItsHandIdentity()
    {
        var game = new Driver(HandDiscardObserverTests.Put(Position(), "RETURN", "OGN·104/298", "P1", "HAND"));
        await Grant(game); await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: "BASE"));
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["UNIT"])); await game.Top(); await game.Top();
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Hand);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["UNIT"].Tags);
        await game.Act("P1", new PlayCardCommand("FOLLOW", Unit, [], Destination: "BASE"));
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ARealCopyAndDetachmentPreserveTheEarnedBoonAndItsSpentPermission(bool detach)
    {
        var state = HandDiscardObserverTests.Put(Position(), "GLASSES", "VEN·137", "P1", "BASE");
        state = HandDiscardObserverTests.Put(state, "COPY-SOURCE", "OGN·219/298", "P1", "BASE");
        state = HandDiscardObserverTests.Put(state, "ATTACH", "SFD·011/221", "P1", "HAND");
        state = HandDiscardObserverTests.Put(state, "DETACH", "SFD·011/221", "P1", "HAND");
        var game = new Driver(state); await Grant(game);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: "BASE"));
        var earned = Assert.Single(game.State.StackItems).TurnUnitPlayBoon!;
        var receipt = Assert.Single(game.State.UntilEndOfTurnEffects, e => e.StartsWith(Used, StringComparison.Ordinal));
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["UNIT"].Tags);
        await game.Act("P1", new PlayCardCommand("ATTACH", "SFD·011/221", ["UNIT", "GLASSES"])); await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("ATTACHMENT_COPY_SELECTION", choice.Request.Kind);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["COPY:COPY-SOURCE"]));
        Assert.Equal("OGN·219/298", game.State.CardObjects["UNIT"].CardNo);
        Assert.Equal(earned.Unit.Generation, game.State.CardObjects["UNIT"].ObjectGeneration);
        Assert.Contains(receipt, game.State.UntilEndOfTurnEffects);
        // A later public copy cannot rewrite the face of the earlier play's receipt.
        foreach (var revision in new[] { earned.FaceRevision, game.State.CardObjects["UNIT"].CopyFaceTransitions!.Count }) {
            var use = JsonSerializer.Deserialize<TurnUnitPlayGrantUse>(Convert.FromBase64String(receipt[Used.Length..]))!;
            var altered = Used + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(use with {
                UnitCardNo = "OGN·219/298", FaceRevision = revision }));
            var forged = game.State with { UntilEndOfTurnEffects = game.State.UntilEndOfTurnEffects.Select(e => e == receipt ? altered : e).ToArray() };
            Assert.Contains("invalid temporary unit play grant", OfficialInsightAndSpellLockTests.Errors(forged));
        }
        if (detach) {
            await game.Act("P1", new PlayCardCommand("DETACH", "SFD·011/221", ["UNIT", "GLASSES"])); await game.Top();
            Assert.Equal(Unit, game.State.CardObjects["UNIT"].CardNo);
            Assert.Null(game.State.CardObjects["UNIT"].AttachmentUnitCopies);
        }
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["UNIT"].Tags);
        Assert.Contains(receipt, game.State.UntilEndOfTurnEffects);
        await CloseShowdown(game);
        await Reject(game.State, new("FOLLOW", Unit, [], Destination: "BATTLEFIELD:OTHER"));
        await game.Act("P1", new PlayCardCommand("FOLLOW", Unit, [], Destination: "BASE"));
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["FOLLOW"].Tags);
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    [Theory]
    [InlineData("future")] [InlineData("before-grant")] [InlineData("unit-generation")] [InlineData("card")] [InlineData("null-unit")]
    [InlineData("face-revision")] [InlineData("token-factory")]
    [InlineData("malformed")] [InlineData("duplicate")]
    public async Task RecoveryRejectsForgedNextUnitUseReceipts(string branch)
    {
        var game = new Driver(Position()); await Grant(game);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: "BASE"));
        var marker = Assert.Single(game.State.UntilEndOfTurnEffects, effect => effect.StartsWith(Used, StringComparison.Ordinal));
        var use = JsonSerializer.Deserialize<TurnUnitPlayGrantUse>(Convert.FromBase64String(marker[Used.Length..]))!;
        var changed = branch switch {
            "future" => use with { CapturedTick = game.State.Tick + 1 },
            "before-grant" => use with { CapturedTick = 1 },
            "unit-generation" => use with { Unit = use.Unit with { Generation = use.Unit.Generation + 1 } },
            "card" => use with { UnitCardNo = "OGN·002/298" },
            "null-unit" => use with { Unit = null! },
            "face-revision" => use with { FaceRevision = use.FaceRevision + 1 },
            "token-factory" => use with { TokenFactoryCardNo = P6TokenFactoryCatalog.ImageTokenCardNo },
            _ => use
        };
        var bad = Used + (branch == "malformed" ? "invalid-base64" : Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(changed)));
        var corrupted = game.State with { UntilEndOfTurnEffects = game.State.UntilEndOfTurnEffects.Where(e => e != marker)
            .Concat(branch == "duplicate" ? [marker, marker] : new[] { bad }).ToArray() };
        Assert.Contains("invalid temporary unit play grant", OfficialInsightAndSpellLockTests.Errors(corrupted));
    }

    private static async Task Reject(MatchState state, PlayCardCommand command)
    {
        var hash = MatchStateHasher.Hash(state); var views = JsonSerializer.Serialize(ResolutionResult.BuildSnapshots(state));
        var result = await new CoreRuleEngine().ResolveAsync(state, new("invalid-next-unit", "P1", command.CmdType), command, default);
        Assert.False(result.Accepted); Assert.Empty(result.Events); Assert.Equal(hash, MatchStateHasher.Hash(result.State));
        Assert.Equal(views, JsonSerializer.Serialize(ResolutionResult.BuildSnapshots(result.State)));
    }
}
