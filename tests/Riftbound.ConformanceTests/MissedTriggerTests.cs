using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.CommonTriggerTimingTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// Triggers, repetitions and replacements the printed texts give that a real play used to skip.
public sealed class MissedTriggerTests
{
    private const string Vanilla = "OGN·219/298", Meditate = "OGN·048/298", Lotus = "UNL-013/219";
    private const string Hoard = "VEN·022", Zilean = "UNL-086/219", Heimerdinger = "RAD·132/167";

    private static MatchState HeldBy(MatchState state, string field, string player)
        => Change(state, field, c => c with { ControllerId = player });

    private static async Task Replace(Driver game, string skill = "REPLACER")
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TOKEN_ENTRY_REPLACEMENT", choice.ChoiceWindow);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [skill]));
    }

    [Fact]
    public async Task EachPlayOfTheSameDrakeReducesTheNextSpell()
    {
        var state = Put(Put(Create(), "HOST", "OGN·181/298", "P1", "BASE"), "DRAKE", "OGN·031/298", "P1", "HAND");
        var game = new Driver(Put(state, "NOVA", "RAD·059/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("DRAKE", "OGN·031/298", [])); await Settle(game, "DECLINE");
        await game.Act("P1", new ActivateAbilityCommand("HOST", PrintedExhaustAbilityTests.Ability(game.State), ["DRAKE"]));
        await game.Top(); Assert.Contains("DRAKE", game.State.PlayerZones["P1"].Hand);
        await game.Act("P1", new PlayCardCommand("DRAKE", "OGN·031/298", [])); await Settle(game, "DECLINE");
        Assert.Equal(18, game.State.RunePools["P1"].Mana);
        await game.Act("P1", new PlayCardCommand("NOVA", "RAD·059/167", ["ENEMY"])); // printed cost 9
        Assert.Equal(18, game.State.RunePools["P1"].Mana);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith("RAGING_DRAKE_", StringComparison.Ordinal));
        await game.Replay();
    }

    [Fact]
    public async Task AUnitWhoseHoldSkillSendsItHomeFromGhostBayOffersARune()
    {
        var game = new Driver(OfficialHoldSequenceTests.AddUnit(OfficialHoldSequenceTests.State("UNL-214/219"),
            "BLITZCRANK", "OGN·067/298", "F", "P1"));
        await game.Act("P1", new PassPriorityCommand()); await game.Top();
        Assert.Contains("BLITZCRANK", game.State.PlayerZones["P1"].Hand);
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal(("P1", 1), (payment.PlayerId, payment.ManaCost));
        await Settle(game, "PAY");
        Assert.Contains("R1", game.State.PlayerZones["P1"].Base);
        Assert.True(game.State.CardObjects["R1"].IsExhausted); await game.Replay();
    }

    [Theory]
    [InlineData("SFD·207/221", "SFD·T02")] [InlineData("UNL-217/219", "UNL·T02")]
    public async Task ABramblebackAlsoRepeatsAConquestEffectThatPlaysAUnit(string field, string token)
    {
        var state = Put(Put(Create(field), "DEFENDER", "OGN·010/298", "P2", "BATTLEFIELD", "BF"), "BRAMBLEBACK", "UNL-029/219", "P1", "BASE");
        var game = new Driver(HeldBy(Put(state, "THIRD", Vanilla, "P1", "BASE"), "BF", "P2"));
        await SivirAttackConquestOverkillTests.Conquer(game, "BRAMBLEBACK", "ALLY", "THIRD");
        for (var step = 0; step < 40 && (game.State.StackItems.Count > 0 || game.State.TriggerQueue.Count > 0); step++)
            if (game.State.PendingPayment is { } payment)
                await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow,
                    [payment.LegalPaymentChoiceIds.First(id => id != "DECLINE")]));
            else if (game.State.PendingRuleChoice is not null) await game.PlaceTokensInBase();
            else if (game.State.PendingCardChoice is { } choice)
                await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [choice.LegalObjectIds[0]]));
            else if (game.State.TriggerQueue.Count > 0) await game.Act("P1", new OrderTriggersCommand(
                OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
            else await game.Top();
        Assert.Equal(2, game.State.CardObjects.Values.Count(c => c.TokenFactoryCardNo == token)); await game.Replay();
    }

    [Fact]
    public async Task ARepeatedVaultsHoldRaisesUnitCostsTwice()
    {
        var state = OfficialHoldSequenceTests.AddUnit(OfficialHoldSequenceTests.State("UNL-219/219"), "GOLEM", "UNL-087/219", "F", "P1");
        string[] runes = ["A1", "A2", "A3", "A4", "A5", "A6"];
        foreach (var id in runes) state = Put(state, id, "UNL-R01", "P1", "BASE");
        var game = new Driver(Put(state, "PLAY", Vanilla, "P1", "HAND")); // printed cost 4
        await game.Act("P1", new PassPriorityCommand()); await Settle(game, "DECLINE");
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.TapRunes("P1", [..runes, "R1", "R2"]);
        await game.Act("P1", new PlayCardCommand("PLAY", Vanilla, []));
        Assert.Equal(2, game.State.RunePools["P1"].Mana); await game.Replay();
    }

    // The mark on the turn names the holder, and one player's name can begin the other's.
    [Fact]
    public async Task TheVaultsRaiseNothingForAnOpponentWhoseNameBeginsTheHolders()
    {
        const string weaver = "VEN·123"; // printed cost 3
        var state = OfficialHoldSequenceTests.AddUnit(OfficialHoldSequenceTests.State("UNL-219/219"), "HOLDER", Vanilla, "F", "P1");
        state = OfficialHoldSequenceTests.AddUnit(state, "GUARD", Vanilla, "OTHER", "P2");
        string[] mine = ["A1", "A2", "A3", "A4", "A5"], theirs = ["B1", "B2", "B3", "B4"];
        foreach (var id in mine) state = Put(state, id, "UNL-R01", "P1", "BASE");
        foreach (var id in theirs) state = Put(state, id, "UNL-R01", "P2", "BASE");
        state = Put(Put(state, "OPENER", Meditate, "P1", "HAND"), "PLAY", Vanilla, "P1", "HAND"); // printed costs 2 and 4
        var game = new Driver(Renamed(Put(state, "WEAVER", weaver, "P2", "HAND"), "anna", "ann"));
        await game.Act("anna", new PassPriorityCommand()); await game.Top();
        await game.TapRunes("anna", [..mine, "R1", "R2"]);
        await game.Act("anna", new PlayCardCommand("OPENER", Meditate, []));
        await game.Act("anna", new PassPriorityCommand()); await game.TapRunes("ann", theirs);
        await game.Act("ann", new PlayCardCommand("WEAVER", weaver, [], Destination: "BATTLEFIELD:OTHER"));
        Assert.Equal(1, game.State.RunePools["ann"].Mana);
        while (game.State.StackItems.Count > 0) await game.Top();
        await game.Act("anna", new PlayCardCommand("PLAY", Vanilla, []));
        Assert.Equal(0, game.State.RunePools["anna"].Mana); await game.Replay();
    }

    private static MatchState Renamed(MatchState state, string first, string second)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var json = JsonSerializer.Serialize(state, options).Replace("\"P1\"", $"\"{first}\"").Replace("\"P2\"", $"\"{second}\"");
        return JsonSerializer.Deserialize<MatchState>(json, options)! with {
            Seats = new Dictionary<string, string> { [first] = "P1", [second] = "P2" } };
    }

    [Theory]
    [InlineData(Zilean, "VEN·T05", 2)] [InlineData(Heimerdinger, "SFD·T01", 1)]
    public async Task TheUnitZedPlaysForAConquestCanBeReplaced(string replacer, string token, int count)
    {
        var state = Put(Put(Create("OGN·280/298"), "ZED", "VEN·112", "P1", "BASE"), "REPLACER", replacer, "P1", "BATTLEFIELD", "OTHER");
        var game = new Driver(HeldBy(HeldBy(state, "BF", "P2"), "OTHER", "P1"));
        await SivirAttackConquestOverkillTests.Conquer(game, "ZED"); await game.Top(); await Replace(game);
        var played = game.State.CardObjects.Values.Where(c => c.TokenFactoryCardNo is not null).ToArray();
        Assert.Equal(count, played.Length);
        Assert.All(played, unit => { Assert.Equal(token, unit.TokenFactoryCardNo);
            Assert.Contains(unit.ObjectId, game.State.PlayerZones["P1"].Base); });
        await game.Replay();
    }

    [Fact]
    public async Task TheMinionViktorPlaysOnAnOpponentsTurnCanBeReplaced()
    {
        var state = Put(Put(Create(), "VIKTOR", "OGN·117/298", "P1", "BASE"), "REPLACER", Zilean, "P1", "BATTLEFIELD", "BF");
        state = Put(Put(state, "MINE", Meditate, "P1", "HAND"), "THEIRS", Meditate, "P2", "HAND");
        var game = new Driver(Turn(state, "P2"));
        await game.Act("P2", new PlayCardCommand("THEIRS", Meditate, []));
        await Respond(game, "P1", new PlayCardCommand("MINE", Meditate, [])); await game.Top();
        Assert.NotNull(game.State.StackItems[^1].OutsideHandPlayObserver); await game.Top(); await Replace(game);
        Assert.Equal(2, game.State.CardObjects.Values.Count(c => c.Tags.Contains(CardObjectTags.MinionTokenFamily)));
        await game.Replay();
    }

    // CN 371.1, 479.3.c: “每回合限一次” limits one skill, and a song gives its unit a second one.
    private const string Song = "SFD·059/221";

    private static int Minions(Driver game)
        => game.State.CardObjects.Values.Count(c => c.Tags.Contains(CardObjectTags.MinionTokenFamily));

    private static async Task Sing(Driver game, string song, string unit)
    {
        await game.Act("P1", new AssembleEquipmentCommand(song, unit, ["ASSEMBLE_GREEN"])); await game.Top();
        Assert.Equal(unit, game.State.CardObjects[song].AttachedToObjectId);
    }

    private static async Task<Driver> SungZilean()
    {
        var state = Put(Put(Create(), "REPLACER", Zilean, "P1", "BATTLEFIELD", "BF"), "SONG", Song, "P1", "BASE");
        foreach (var id in new[] { "FIRST", "SECOND", "THIRD" }) state = Put(state, id, "OGN·211/298", "P1", "HAND");
        var game = new Driver(Put(state, "BREAK", "VEN·003", "P1", "HAND"));
        await Sing(game, "SONG", "REPLACER"); return game;
    }

    private static async Task PlayWithMinion(Driver game, string id)
    {
        await game.Act("P1", new PlayCardCommand(id, "OGN·211/298", [])); await game.Top();
    }

    private static async Task Keep(Driver game)
    {
        while (game.State.PendingCardChoice is { ChoiceWindow: "TOKEN_ENTRY_REPLACEMENT" } choice)
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
    }

    [Fact]
    public async Task ZileanAndTheSongOnHimEachCopyOneTokenATurn()
    {
        var game = await SungZilean();
        await PlayWithMinion(game, "FIRST"); await Replace(game); await Replace(game, "SONG"); Assert.Equal(3, Minions(game));
        await PlayWithMinion(game, "SECOND"); Assert.Equal(4, Minions(game)); await game.Replay();
    }

    [Fact]
    public async Task ZileansOwnCopyIsStillUnusedWhenTheSongThatCopiedOneBreaks()
    {
        var game = await SungZilean();
        await PlayWithMinion(game, "FIRST"); await Replace(game, "SONG"); await Keep(game); Assert.Equal(2, Minions(game));
        await game.Act("P1", new PlayCardCommand("BREAK", "VEN·003", ["SONG"])); await game.Top();
        await PlayWithMinion(game, "SECOND"); await Replace(game); Assert.Equal(4, Minions(game));
        await PlayWithMinion(game, "THIRD"); Assert.Equal(5, Minions(game)); await game.Replay();
    }

    [Fact]
    public async Task SongsOnViktorAndZileanMakeFourMinionsOfOneCardOnAnOpponentsTurn()
    {
        var state = Put(Put(Create(), "VIKTOR", "OGN·117/298", "P1", "BASE"), "REPLACER", Zilean, "P1", "BATTLEFIELD", "BF");
        state = Put(Put(state, "SONG1", Song, "P1", "BASE"), "SONG2", Song, "P1", "BASE");
        state = Put(Put(state, "MINE", Meditate, "P1", "HAND"), "THEIRS", Meditate, "P2", "HAND");
        foreach (var id in new[] { "A1", "A2" }) state = Put(state, id, "UNL-R01", "P1", "BASE");
        foreach (var id in new[] { "B1", "B2" }) state = Put(state, id, "UNL-R01", "P2", "BASE");
        var game = new Driver(state);
        await Sing(game, "SONG1", "VIKTOR"); await Sing(game, "SONG2", "REPLACER");
        await game.Act("P1", new EndTurnCommand());
        await game.TapRunes("P2", ["B1", "B2"]); await game.Act("P2", new PlayCardCommand("THEIRS", Meditate, []));
        await game.Act("P2", new PassPriorityCommand()); await game.TapRunes("P1", ["A1", "A2"]);
        await game.Act("P1", new PlayCardCommand("MINE", Meditate, [])); await game.Top();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
        for (var copies = 1; copies <= 2; copies++)
        {
            await game.Top(); await Replace(game, copies == 1 ? "SONG2" : "REPLACER"); await Keep(game); Assert.Equal(2 * copies, Minions(game));
        }
        await game.Replay();
    }

    // The erratum counts the first choice at the battlefield each turn, whichever player makes it.
    [Fact]
    public async Task OnlyTheFirstPlayerToChooseTheirUnitUnderTheDreamingTreeDraws()
    {
        var state = Put(Put(Create("OGN·292/298"), "GUARD", Vanilla, "P2", "BATTLEFIELD", "BF"), "MINE", Lotus, "P1", "HAND");
        var game = new Driver(HeldBy(Put(state, "THEIRS", Lotus, "P2", "HAND"), "BF", "P2"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal("P1", game.State.FocusPlayerId);
        await game.Act("P1", new PlayCardCommand("MINE", Lotus, ["ALLY"]));
        await Respond(game, "P2", new PlayCardCommand("THEIRS", Lotus, ["GUARD"]));
        while (game.State.StackItems.Count > 0) await game.Top();
        Assert.Equal(new[] { "P1-D0" }, game.State.PlayerZones["P1"].Hand);
        Assert.Empty(game.State.PlayerZones["P2"].Hand); await game.Replay();
    }

    [Theory]
    [InlineData("VEN·049", "GRAVEYARD", null, 1)] [InlineData("VEN·081", "GRAVEYARD", "ALLY", 2)]
    [InlineData(Meditate, "GRAVEYARD", null, 2)] [InlineData("VEN·049", "HAND", null, 2)]
    public async Task TheStargazerReducesAFlowSpellFromTheGraveyardAtItsPrintedCostToo(string no, string zone, string? target, int mana)
    {
        var state = Put(Put(Put(Create(), "HOARD", Hoard, "P1", "BASE"), "STARGAZER", "VEN·098", "P1", "BASE"), "SPELL", no, "P1", zone);
        var command = new PlayCardCommand("SPELL", no, target is null ? [] : [target],
            OptionalCosts: zone == "GRAVEYARD" ? ["NORMAL_GRAVEYARD_PLAY"] : []);
        Assert.Equal(mana, new CoreRuleEngine().PreviewPlayCard(state, "P1", PlayCostPreviewTests.Request(state, command)).Cost!.Mana);
        var game = new Driver(state); await game.Act("P1", command);
        Assert.Equal(30 - mana, game.State.RunePools["P1"].Mana); await game.Replay();
    }

    private static MatchState HoardingZed(MatchState state)
        => ZedLegendBanishTests.Legend(Put(state, "HOARD", Hoard, "P1", "BASE"));

    private static string?[] Seen(MatchState state)
        => state.TriggerQueue.Select(t => t.EmpowerOtherObserver?.Observed.ObjectId)
            .Concat(state.StackItems.Select(i => i.EmpowerOtherObserver?.Observed.ObjectId)).ToArray();

    [Fact]
    public async Task ZedIsEmpoweredWhenTheHoardBanishesTheCardHisOwnSkillDiscards()
    {
        var state = HoardingZed(Put(Create(), "FODDER", Vanilla, "P1", "HAND"));
        var game = new Driver(Change(state, "LEGEND", c => c with { IsEmpowered = true }));
        await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.ZedLegendAbilityId, [], [])); await game.Top();
        var choice = Assert.IsType<PendingHandChoiceState>(game.State.PendingHandChoice);
        await game.Act("P1", new ChooseHandCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["FODDER"]));
        Assert.Contains("FODDER", game.State.PlayerZones["P1"].Banished);
        Assert.Equal(new[] { "FODDER" }, Seen(game.State)); Assert.False(game.State.CardObjects["LEGEND"].IsEmpowered);
        await game.Top(); Assert.True(game.State.CardObjects["LEGEND"].IsEmpowered); await game.Replay();
    }

    [Fact]
    public async Task ZedSeesEveryCardOfAHandTheHoardBanishesInsteadOfDiscarding()
    {
        var state = Put(Put(Create(), "FIRST", Vanilla, "P1", "HAND"), "SECOND", Vanilla, "P1", "HAND");
        var game = new Driver(HoardingZed(Put(state, "REVERSAL", "OGN·201/298", "P1", "HAND")));
        await game.Act("P1", new PlayCardCommand("REVERSAL", "OGN·201/298", [])); await game.Top();
        Assert.All(new[] { "FIRST", "SECOND" }, id => {
            Assert.Contains(id, game.State.PlayerZones["P1"].Banished); Assert.Single(Seen(game.State), seen => seen == id); });
        await Settle(game, "DECLINE");
        Assert.True(game.State.CardObjects["LEGEND"].IsEmpowered); await game.Replay();
    }

    // CN 412.1, 412.4: a discard an opponent orders is still performed, and answered for, by the player whose hand it is.
    [Fact]
    public async Task ZedIsEmpoweredWhenAnOpponentMakesHisControllerDiscardIntoTheHoard()
    {
        var state = Put(Put(Create(), "FODDER", Vanilla, "P1", "HAND"), "SPIRIT", "UNL-121/219", "P2", "HAND");
        var game = new Driver(Turn(HoardingZed(state), "P2"));
        await game.Act("P2", new PlayCardCommand("SPIRIT", "UNL-121/219", []));
        var player = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P2", new ChooseCardsCommand(player.ChoiceId, player.ChoiceWindow, ["P1"])); await game.Top();
        var discard = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act("P1", new PayCostCommand(discard.Id, "RULE_REPLACEMENT",
            [discard.Options.Single(o => o.ObjectIds?.Contains("FODDER") == true).Id]));
        Assert.Contains("FODDER", game.State.PlayerZones["P1"].Banished);
        Assert.Equal(new[] { "FODDER" }, Seen(game.State)); await game.Top();
        Assert.True(game.State.CardObjects["LEGEND"].IsEmpowered); await game.Replay();
    }
}
