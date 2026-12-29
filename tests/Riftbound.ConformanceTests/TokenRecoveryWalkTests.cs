using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class TokenRecoveryWalkTests
{
    [Fact]
    public async Task PromptChoicesSurviveRestartAfterEveryCommand()
        => await Walk(1452, 16);

    // Start in a main phase with enough resources on both sides to respond to copied skills.
    private static async Task<MatchState> Position(Random random)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog).Single(d => d.Id == "jhin-lowcurve").Decklist;
        var main = deck.MainDeck.ToArray();
        main[Array.FindLastIndex(main, no => no != deck.ChampionCardNo)] = "RAD·167/167";
        var decks = new Dictionary<string, OfficialDecklist>();
        string[] units = ["UNL-001/219", "UNL-027/219", "SFD·038/221", "OGN·059/298", "RAD·027/167"];
        string[] spells = ["OGN·104/298", "SFD·163/221", "OGN·229/298"];
        string[] plays = ["UNL-200/219", "VEN·051", "RAD·167/167", "OGN·051/298", "OGN·094/298"];
        var state = Create();
        foreach (var player in new[] { "P1", "P2" })
        {
            decks[player] = deck with { MainDeck = main, AdditionalLegendCardNos = [random.Next(2) == 0 ? "OGN·261/298" : "RAD·145/167"] };
            var cards = state.CardObjects.ToDictionary();
            foreach (var id in state.PlayerZones[player].MainDeck)
                cards[id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, Pick(random, plays), player);
            state = state with { CardObjects = cards };
            state = Put(state, player + "-UNIT", Pick(random, units), player, "BASE");
            state = Put(state, player + "-GEAR", random.Next(2) == 0 ? "SFD·078/221" : "RAD·022/167", player, "BASE");
            state = Put(state, player + "-GLASSES", "VEN·137", player, "BASE");
            state = Put(state, player + "-MIRROR", "UNL-200/219", player, "HAND");
            state = Put(state, player + "-RETURN", "OGN·104/298", player, "HAND");
            state = Put(state, player + "-KILL", Pick(random, spells), player, "HAND");
            foreach (var card in random.GetItems<string>(plays, 2).Distinct())
                state = Put(state, player + "-" + card, card, player, "HAND");
        }
        var active = random.Next(2) == 0 ? "P1" : "P2";
        return state with { PlayerDecklists = decks, ActivePlayerId = active, TurnPlayerId = active,
            PlayerScores = new Dictionary<string, int> { ["P1"] = 7, ["P2"] = 7 } };
    }

    private static T Pick<T>(Random random, IReadOnlyList<T> items) => items[random.Next(items.Count)];

    private static async Task Walk(int seed, int steps)
    {
        var random = new Random(seed);
        var game = new Driver(await Position(random));
        var copies = new Dictionary<string, (long Generation, long Tick)>();
        var recoveredDeparture = false;
        for (var step = 0; step < steps && game.State.Status == MatchStatuses.InProgress; ++step)
        {
            var prompt = new[] { game.PromptFor("P1"), game.PromptFor("P2") }.Single(p => p.Actionable);
            var command = Choose(prompt, random);
            var cold = await game.ActAndReadBack(prompt.PlayerId, command);
            // Act restores the stored frame, retries the intent and verifies the complete replay.
            Assert.Equal(MatchStateHasher.Hash(game.State), MatchStateHasher.Hash(cold));
            foreach (var (player, view) in ResolutionResult.BuildSnapshots(game.State))
                Assert.Equal(MatchStateHasher.HashValue(view), MatchStateHasher.HashValue(game.SnapshotFor(player)));
            Assert.Equal(MatchStateHasher.HashValue(ResolutionResult.BuildSpectatorSnapshot(game.State)),
                MatchStateHasher.HashValue(ResolutionResult.BuildSpectatorSnapshot(cold)));
            // Both observations must come from restored frames of the same incarnation, in order.
            recoveredDeparture |= cold.DepartedTokensThisTurn?.Any(pair =>
                copies.TryGetValue(pair.Key, out var copy) && copy.Generation == pair.Value.Generation
                && copy.Tick < pair.Value.DepartedTick && !cold.CardObjects.ContainsKey(pair.Key)) == true;
            foreach (var token in cold.CardObjects.Values.Where(c => c.TokenFactoryCardNo is not null
                && c.CopyFaceTransitions is { Count: > 0 } && c.TokenFactoryCardNo != c.CardNo))
                copies.TryAdd(token.ObjectId, (token.ObjectGeneration, cold.Tick));
        }
        Assert.True(recoveredDeparture);
    }

    private static GameCommand Choose(ActionPromptDto prompt, Random random)
    {
        var actions = (prompt.Candidates ?? []).Where(c => c.Enabled).ToArray();
        var commands = new List<GameCommand>();
        foreach (var action in actions)
        {
            var meta = action.Metadata;
            switch (action.Action)
            {
                case "ORDER_TRIGGERS":
                    return new OrderTriggersCommand(OrderedTriggerIds: (IReadOnlyList<string>)meta!["orderedTriggerIds"]!);
                case "CHOOSE_CARDS":
                    var legal = ((IEnumerable<string>)meta!["legalObjectIds"]!).ToArray();
                    random.Shuffle(legal);
                    return new ChooseCardsCommand((string)meta["choiceId"]!, (string)meta["choiceWindow"]!,
                        legal.Take(Math.Min(legal.Length, (int)meta["maxCount"]!)).ToArray());
                case "PAY_COST":
                    var options = ((IEnumerable<ActionPromptChoiceDto>)meta!["paymentChoices"]!).ToArray();
                    return new PayCostCommand((string)meta["paymentId"]!, (string)meta["paymentWindow"]!, [Pick(random, options).Id]);
                case "PASS_PRIORITY": commands.Add(new PassPriorityCommand()); break;
                case "PASS_FOCUS": commands.Add(new PassFocusCommand()); break;
            }
            if (action.Action is not ("PLAY_CARD" or "ACTIVATE_ABILITY" or "ASSEMBLE_EQUIPMENT" or "MOVE_UNIT")
                || meta?.GetValueOrDefault("sourceRequirements") is not IEnumerable<IReadOnlyDictionary<string, object?>> rows) continue;
            foreach (var row in rows.Where(r => r["composable"] is true))
            {
                var id = (string)row["sourceObjectId"]!;
                string[] Choices(string key) => ((IEnumerable<ActionPromptChoiceDto>)row[key]!).Select(c => c.Id).ToArray();
                if (action.Action == "ASSEMBLE_EQUIPMENT")
                {
                    var targets = Choices("targetChoices");
                    var costs = Choices("optionalCostChoices");
                    if (targets.Length > 0 && costs.Length > 0)
                        commands.Add(new AssembleEquipmentCommand(id, Pick(random, targets), [Pick(random, costs)]));
                    continue;
                }
                if (action.Action == "MOVE_UNIT")
                {
                    var places = Choices("destinationChoices");
                    if (places.Length > 0) commands.Add(new MoveUnitCommand(id, (string)row["origin"]!, Pick(random, places), []));
                    continue;
                }
                if (action.Action == "PLAY_CARD" && row["sourceZone"] is "GRAVEYARD") continue;
                var wanted = (int)row["minTargetCount"]!;
                var selected = new List<string>();
                var choices = JsonSerializer.SerializeToElement(row["targetChoicesByIndex"], JsonSerializerOptions.Web);
                for (var i = 0; i < wanted && choices.TryGetProperty(i.ToString(), out var byIndex); i++)
                {
                    var targets = byIndex.EnumerateArray().Select(c => c.GetProperty("id").GetString()!).Except(selected).ToArray();
                    if (targets.Length == 0) break;
                    selected.Add(Pick(random, targets));
                }
                if (selected.Count != wanted) continue;
                if (action.Action == "PLAY_CARD")
                {
                    var no = (string)row["cardNo"]!;
                    var echo = no == "UNL-200/219" && Choices("optionalCostChoices").Contains("ECHO");
                    commands.Add(new PlayCardCommand(id, no, selected, row["mode"] as string ?? "",
                        echo ? ["ECHO"] : [], RepeatChoices: echo ? [new("", selected)] : null));
                }
                else
                {
                    var costs = row.GetValueOrDefault("requiredAdditionalCostChoiceCount") is 1
                        ? Choices("additionalCostChoices") : [];
                    if (costs.Length == 0 && row.GetValueOrDefault("requiredAdditionalCostChoiceCount") is 1) continue;
                    commands.Add(new ActivateAbilityCommand(id, (string)row["abilityId"]!, selected,
                        costs.Length == 0 ? [] : [Pick(random, costs)]));
                }
            }
        }
        // Let copies resolve before spending every removal in the first response window.
        if (commands.Any(c => c is PassPriorityCommand) && random.Next(2) == 0) return new PassPriorityCommand();
        if (commands.Count == 0 && actions.Any(a => a.Action == "END_TURN")) return new EndTurnCommand();
        return Pick(random, commands);
    }
}
