using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

/// <summary>What a prompt offers can be submitted as offered.</summary>
public sealed class OfferedChoicesTests
{
    private const string Vortex = "VEN·160", PlainField = "OGN·296/298", Reflections = "UNL-083/219", Forge = "OGN·212/298";

    public static TheoryData<string> StandbyCards()
    {
        var cards = new TheoryData<string>();
        foreach (var card in OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult().Cards
            .Where(card => StandbyRules.HasPrintedKeyword(card.CardNo) && CardBehaviorRegistry.TryGetByCardNo(card.CardNo, out _))
            .DistinctBy(card => (card.CardName, card.CardEffect)))
            cards.Add(card.CardNo);
        return cards;
    }

    // Friends in two places, enemies here and elsewhere, one of them warded, and nothing in the pool.
    [Theory]
    [MemberData(nameof(StandbyCards))]
    public async Task EveryStandbyPlayOfferedWithoutAPriceIsAcceptedAndCostsNothing(string card)
    {
        var game = await FaceDownInADuel(card, PlainField, recover: false);
        Assert.Contains(Rows(game, CommandTypes.PlayCard), row => Equals(row["sourceObjectId"], "DOWN"));
        foreach (var row in Shortcuts(game))
        foreach (var targets in Selections(row))
        {
            var result = await new CoreRuleEngine().ResolveAsync(game.State, new("offered", "P1", CommandTypes.RevealCard),
                Reveal(row, targets), default);
            Assert.True(result.Accepted, $"{string.Join(",", targets)}: {result.ErrorMessage}");
            Assert.Contains("RUNE", result.State.PlayerZones["P1"].Base);
            Assert.False(result.State.CardObjects["RUNE"].IsExhausted);
        }
    }

    [Fact]
    public async Task ReflectionsPlayedFromStandbyOnlyPairsUnitsInDifferentPlaces()
    {
        var game = await FaceDownInADuel(Reflections, PlainField);
        var row = Assert.Single(Shortcuts(game));
        var pairs = Selections(row);
        Assert.All(pairs, pair => Assert.NotEqual(Place(game.State, pair[0]), Place(game.State, pair[1])));
        Assert.Contains(pairs, pair => pair.SequenceEqual(["FADING", "ALLY"]));
        await RadGearTestPosition.Reject(game.State, "P1", Reveal(row, ["FADING", "FRIEND"]));

        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Act("P1", Reveal(row, ["FADING", "ALLY"]));
        await game.Top();
        Assert.Equal("BASE", Place(game.State, "FADING"));
        Assert.Equal("BF", Place(game.State, "ALLY"));
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }

    [Fact]
    public async Task AStandbyCardThatCostsPowerInTheVortexDuelIsOnlyOfferedWithItsPrice()
    {
        const string learn = "OGN·083/298";
        Assert.Single(Shortcuts(await FaceDownInADuel(learn, PlainField)));

        var game = await FaceDownInADuel(learn, Vortex);
        Assert.Empty(Shortcuts(game));
        var row = Assert.Single(Rows(game, CommandTypes.PlayCard), r => Equals(r["sourceObjectId"], "DOWN"));
        Assert.Contains(Assert.IsAssignableFrom<IReadOnlyList<ActionPromptChoiceDto>>(row["paymentResourceChoices"]),
            choice => choice.Id == "RECYCLE_RUNE:RUNE");
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.PlayQuoted("P1", new PlayCardCommand("DOWN", learn, [], OptionalCosts: ["RECYCLE_RUNE:RUNE"]));
        await game.Top();
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(hand + 2, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }

    // CN 811.1.d waives the base cost only, so a warded target still costs power.
    [Fact]
    public async Task AWardedTargetIsOnlyOfferedWithItsPrice()
    {
        const string bounty = "SFD·070/221";
        var game = await FaceDownInADuel(bounty, PlainField);
        var offered = Selections(Assert.Single(Shortcuts(game))).Select(Assert.Single).ToArray();
        Assert.Contains("ENEMY", offered);
        Assert.DoesNotContain("WARDED", offered);

        await game.PlayQuoted("P1", new PlayCardCommand("DOWN", bounty, ["WARDED"], OptionalCosts: ["RECYCLE_RUNE:RUNE"]));
        await game.Top();
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].RuneDeck);
        Assert.Contains("WARDED", game.State.PlayerZones["P2"].Graveyard);
        await game.Replay();
    }

    // A spell that targets her costs one mana or one power less, and which of them is up to the player. Without a word about it the
    // mana goes, so the price in power stands as soon as it can be paid.
    [Fact]
    public async Task AReductionTheShortcutCannotNameIsLeftToTheFullPlay()
    {
        const string block = "OGN·057/298", irelia = "SFD·141/221";
        var game = await FaceDownInADuel(block, Vortex, friend: irelia);
        var row = Assert.Single(Shortcuts(game));
        Assert.Equal(["FRIEND"], Selections(row).Select(Assert.Single));
        var free = await new CoreRuleEngine().ResolveAsync(game.State, new("offered", "P1", CommandTypes.RevealCard), Reveal(row, ["FRIEND"]), default);
        Assert.True(free.Accepted, free.ErrorMessage);

        await game.Act("P1", new RecycleRuneCommand("RUNE"));
        Assert.Equal(1, game.State.RunePools["P1"].TotalPower);
        Assert.Empty(Shortcuts(game));
        var play = Assert.Single(Rows(game, CommandTypes.PlayCard), r => Equals(r["sourceObjectId"], "DOWN"));
        var power = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<ActionPromptChoiceDto>>(play["targetedSpellReductionChoices"]),
            choice => choice.Id.EndsWith(":POWER", StringComparison.Ordinal));
        await game.PlayQuoted("P1", new PlayCardCommand("DOWN", block, ["FRIEND"], OptionalCosts: [power.Id]));
        await game.Top();
        Assert.Equal(1, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("DOWN", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    // CN 340.1 and 445.2.c: only skills that add resources may be used while a play is being completed.
    [Fact]
    public async Task WhileAnEffectAsksForAPlayOnlySkillsThatAddResourcesAreOffered()
    {
        const string help = "SFD·111/221", unit = "OGN·219/298";
        var initial = RadGearTestPosition.Put(RadGearTestPosition.Create(), "FRIEND", unit, "P1", "BATTLEFIELD", "BF");
        initial = RadGearTestPosition.Put(initial, "FORGE", Forge, "P1", "BASE");
        initial = RadGearTestPosition.Put(initial, "EGG", "VEN·075", "P1", "BASE");
        initial = RadGearTestPosition.Put(initial, "HELP", help, "P1", "HAND");
        initial = RadGearTestPosition.Put(initial, "UNIT", unit, "P1", "HAND");
        var game = new Driver(initial);
        Assert.Contains(Rows(game, CommandTypes.ActivateAbility), row => Equals(row["sourceObjectId"], "FORGE"));
        await game.PlayQuoted("P1", new PlayCardCommand("HELP", help, []));
        await game.Top();
        Assert.NotNull(game.State.PendingEffectPlay);

        var egg = Assert.Single(Rows(game, CommandTypes.ActivateAbility));
        Assert.Equal("EGG", egg["sourceObjectId"]);
        var mana = game.State.RunePools["P1"].Mana;
        await game.Act("P1", new ActivateAbilityCommand("EGG", (string)egg["abilityId"]!, []));
        Assert.Equal(mana + 1, game.State.RunePools["P1"].Mana);
        Assert.NotNull(game.State.PendingEffectPlay);
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", unit, [], Destination: "BATTLEFIELD:BF"));
        while (game.State.StackItems.Count > 0) await game.Top();
        Assert.Equal("BF", Place(game.State, "UNIT"));

        var forge = Assert.Single(Rows(game, CommandTypes.ActivateAbility), row => Equals(row["sourceObjectId"], "FORGE"));
        await game.Act("P1", new ActivateAbilityCommand("FORGE", (string)forge["abilityId"]!, []));
        await game.Top();
        Assert.Contains("FORGE", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    /// <summary>P1 hid the card last turn; P2 attacks its battlefield and passes, so P1 may answer.</summary>
    private static async Task<Driver> FaceDownInADuel(string card, string field, bool recover = true, string friend = "OGN·219/298")
    {
        var state = RadGearTestPosition.Create(field);
        state = RadGearTestPosition.Put(state, "FRIEND", friend, "P1", "BATTLEFIELD", "BF");
        state = RadGearTestPosition.Put(state, "FADING", "UNL-081/219", "P1", "BATTLEFIELD", "BF");
        state = RadGearTestPosition.Put(state, "WARDED", "OGN·013/298", "P2", "BASE");
        state = RadGearTestPosition.Put(state, "FAR", "OGN·219/298", "P2", "BASE");
        state = RadGearTestPosition.Put(state, "RUNE", "UNL-R01", "P1", "BASE");
        state = RadGearTestPosition.Put(state, "DOWN", card, "P1", "HAND");
        state = Keyword(Keyword(state, "FADING", "瞬息"), "WARDED", CardObjectTags.Spellshield);
        var game = new Driver(state) { RecoverAfterEveryCommand = recover };
        await game.Act("P1", new HideCardCommand("DOWN", card, "BATTLEFIELD:BF", ["STANDBY_A"]));
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", [], ["ENEMY", "WARDED"]));
        await game.Act("P2", new PassFocusCommand());
        Assert.Equal("P1", game.State.FocusPlayerId);
        Assert.Equal((0, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        return game;
    }

    // A unit gets its keywords when it is played; these start on the table.
    private static MatchState Keyword(MatchState state, string unit, string keyword)
        => state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [unit] = state.CardObjects[unit] with { Tags = [.. state.CardObjects[unit].Tags, keyword] } } };

    private static IEnumerable<IReadOnlyDictionary<string, object?>> Rows(Driver game, string action)
        => CommonCostTests.Requirements(game, action);

    private static IReadOnlyDictionary<string, object?>[] Shortcuts(Driver game)
        => Rows(game, CommandTypes.RevealCard).Where(row => row["composable"] is true).ToArray();

    // As the table does it: the listed combinations, or with none listed any choice for each target.
    private static IReadOnlyList<string>[] Selections(IReadOnlyDictionary<string, object?> row)
    {
        if (row.GetValueOrDefault("legalTargetSelections") is IReadOnlyList<IReadOnlyList<string>> { Count: > 0 } listed)
            return listed.ToArray();
        var choices = Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>>(row["targetChoicesByIndex"]);
        IReadOnlyList<string>[] all = [[]];
        var result = new List<IReadOnlyList<string>>();
        for (var count = 0; count <= (int)row["maxTargetCount"]!; count++)
        {
            if (count >= (int)row["minTargetCount"]!) result.AddRange(all);
            if (count < choices.Count)
                all = all.SelectMany(chosen => choices[count.ToString()].Where(choice => !chosen.Contains(choice.Id))
                    .Select(choice => (IReadOnlyList<string>)[.. chosen, choice.Id])).ToArray();
        }
        return result.ToArray();
    }

    private static RevealCardCommand Reveal(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> targets)
        => new((string)row["sourceObjectId"]!, (string)row["cardNo"]!, targets, (string)row["mode"]!,
            (IReadOnlyList<string>)row["requiredOptionalCosts"]!,
            Assert.Single((IReadOnlyList<ActionPromptChoiceDto>)row["destinationChoices"]!).Id);

    private static string Place(MatchState state, string id)
        => state.ObjectLocations[id] is { Zone: "BATTLEFIELD" } at ? at.BattlefieldObjectId! : state.ObjectLocations[id].Zone;
}
