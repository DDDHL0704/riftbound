using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class SeriesHistoryBoundarySqlAcceptance
{
    private const string SarcophagusCardNo = "UNL-148/219";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task RunAsync(NpgsqlDataSource source, string output, OfficialCardCatalog catalog)
    {
        Directory.CreateDirectory(output);
        await RunBlackMarket();
        await RunSarcophagus();

        async Task RunBlackMarket()
        {
            var market = "RAD·158/167";
            var original = Deck("first");
            var deck = original with
            {
                Battlefields = [market, .. original.Battlefields.Where(cardNo => cardNo != market).Take(2)]
            };
            Check(OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.ChinaStandard20260724).IsValid,
                "The Black Market SQL series deck must remain China-standard legal.");
            await RunSeries("black-market", deck, Deck("second"), engine: new CoreRuleEngine(),
                useBlackMarket: true);
        }

        async Task RunSarcophagus()
        {
            var setup = new SarcophagusSetupEngine(catalog, SarcophagusCardNo, "OGN·219/298");
            await RunSeries("cursed-sarcophagus", Deck("first"), Deck("second"), setup,
                useBlackMarket: false);
        }

        async Task RunSeries(string label, OfficialDecklist aliceDeck, OfficialDecklist bobDeck,
            IRuleEngine engine, bool useBlackMarket)
        {
            var folder = Path.Combine(output, label);
            Directory.CreateDirectory(folder);
            var room = RoomIdentifiers.Canonicalize($"aud025-{label}-" + Guid.NewGuid().ToString("N"));
            var options = MatchSessionOptions.ForConstructedSeries();
            var journal = new PostgresMatchJournal(source);
            var recovery = new PostgresMatchRecoveryStore(source);
            var players = new PostgresMatchPlayerStore(source);
            var registry = new InMemoryMatchSessionRegistry(engine, journal, recovery, players);
            IMatchSession session = await registry.GetOrCreateAsync(room, options, default);
            var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
            var nextIntent = 0;
            try
            {
                foreach (var player in new[] { "alice", "bob" })
                    tokens[player] = (await session.EnsurePlayerAsync(player, default)).ReconnectToken;
                var state = (await Load()).AuthoritativeState!;

                // Which seat chooses is drawn at random; either way Alice plays first, as the steps below need.
                var chooser = session.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
                await Act(chooser, new ChoosePlayOrderCommand(chooser == "alice"));
                await Act("alice", Submit(aliceDeck));
                await Act("bob", Submit(bobDeck));
                await Act("alice", new ChooseSeriesBattlefieldCommand(aliceDeck.Battlefields[0]));
                await Act("bob", new ChooseSeriesBattlefieldCommand(bobDeck.Battlefields[0]));
                await Act("alice", new ReadyCommand());
                await Act("bob", new ReadyCommand());
                await Act("alice", new MulliganCommand([]));
                await Act("bob", new MulliganCommand([]));

                if (useBlackMarket)
                {
                    var battlefield = state.PlayerZones["alice"].Battlefields.Single(objectId =>
                        state.CardObjects[objectId].CardNo == "RAD·158/167");
                    var runes = state.PlayerZones["alice"].Base.Where(objectId =>
                        catalog.Cards.Single(card => card.CardNo == state.CardObjects[objectId].CardNo).CardCategoryName == "符文").ToArray();
                    Check(runes.Length >= 2, "The Black Market SQL fixture requires two base runes.");
                    await Act("alice", new RecycleRuneCommand(runes[0], runes.Take(2).ToArray()));
                    await Act("alice", new ActivateAbilityCommand(battlefield, P4ActivatedAbilityCatalog.BlackMarketAbilityId, []));
                    await ResolveStack();
                    Check(state.UntilEndOfTurnEffects!.Any(effect =>
                        effect.StartsWith("PRINTED_ACTIVATION_USED:", StringComparison.Ordinal)),
                        "The first game must persist the actual Black Market activation-use record.");
                }
                else
                {
                    var sarcophagus = state.PlayerZones["alice"].Hand.Single(objectId =>
                        state.CardObjects[objectId].CardNo == SarcophagusCardNo);
                    await Act("alice", new PlayCardCommand(sarcophagus, SarcophagusCardNo, []));
                    await ResolveStack();
                    Check(state.LinkedExiles.Count == 1, "The first game must create an actual linked-exile record.");
                }

                await Act("bob", new SurrenderCommand());
                Check(state.Status == MatchStatuses.Seating
                    && state.SeriesState!.Games is [{ Completed: true }, { Started: false }],
                    "The first game must finish into the between-games seating state.");
                await Cold("between-games");
                var nextChooser = session.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
                await Act(nextChooser, new ChoosePlayOrderCommand(true));
                await Act("alice", new ChooseSeriesBattlefieldCommand(aliceDeck.Battlefields[1]));
                await Act("bob", new ChooseSeriesBattlefieldCommand(bobDeck.Battlefields[1]));
                await Act("alice", new ReadyCommand());
                await Act("bob", new ReadyCommand());
                Check(state.Status == MatchStatuses.InProgress && state.SeriesState!.Games.Count == 2,
                    "Both seats must schedule the second series game before cold recovery.");
                if (useBlackMarket)
                    Check(!(state.UntilEndOfTurnEffects ?? []).Any(effect =>
                        effect.StartsWith("PRINTED_ACTIVATION_USED:", StringComparison.Ordinal)),
                        "The second game must not carry the previous game's activation-use record.");
                else Check(state.LinkedExiles.Count == 0, "The second game must start with an empty linked-exile ledger.");
                await Cold("second-game-scheduled");
                await File.WriteAllTextAsync(Path.Combine(folder, "receipt.json"), JsonSerializer.Serialize(new
                {
                    status = "PASSED_AUD025_POSTGRES_SERIES_BOUNDARIES",
                    room,
                    label,
                    historyRows = (await recovery.LoadAsync(room, default))!.Events.Count,
                    checkpoints = new[] { "between-games", "second-game-scheduled" },
                    coldRecoveryAndFullJournalReplayPassed = true
                }, Json));

                async Task ResolveStack()
                {
                    while (state.StackItems.Count > 0)
                        await Act(state.PriorityPlayerId!, new PassPriorityCommand());
                }

                async Task Act(string player, GameCommand command)
                {
                    var raw = JsonSerializer.SerializeToElement(command, command.GetType(), Json);
                    var id = $"aud025-sql-{++nextIntent}";
                    var result = command switch
                    {
                        SubmitDeckCommand deck => await session.SubmitDeckAsync(player, id, deck, raw, default),
                        ReadyCommand => await session.ReadyAsync(player, id, raw, default),
                        _ => await session.SubmitAsync(player, id, command, raw, default)
                    };
                    Check(result.Accepted, result.ErrorMessage ?? $"{command.GetType().Name} was rejected.");
                    state = result.State;
                }

                async Task Cold(string checkpoint)
                {
                    var frame = await Load();
                    Check(frame.IsConsistent, $"SQL recovery frame is inconsistent at {checkpoint}: {string.Join("; ", frame.ValidationErrors)}");
                    Check((await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default)).Count == 0,
                        $"SQL history validation failed at {checkpoint}.");
                    var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(frame.ReplayInitialState!, frame.Commands,
                        frame.AuthoritativeState!, engine, default, frame.Events);
                    Check(replay.IsMatch, $"Original journal replay failed at {checkpoint}: {string.Join("; ", replay.Errors)}");
                    session = await new InMemoryMatchSessionRegistry(engine, journal, recovery, players, options)
                        .GetOrCreateAsync(room, default);
                    state = frame.AuthoritativeState!;
                    foreach (var player in tokens.Keys.ToArray())
                    {
                        tokens[player] = (await session.ReconnectPlayerAsync(player, tokens[player], default)).ReconnectToken;
                        Check(MatchStateHasher.HashValue(session.SnapshotFor(player))
                            == MatchStateHasher.HashValue(frame.PlayerViews[player].Snapshot),
                            $"SQL cold recovery changed {player}'s private snapshot at {checkpoint}.");
                        Check(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(session.PromptFor(player), Json),
                            JsonSerializer.SerializeToNode(frame.PlayerViews[player].Prompt, Json)),
                            $"SQL cold recovery changed {player}'s prompt at {checkpoint}.");
                    }
                }

                async Task<MatchRecoveryFrame> Load() => await recovery.LoadAsync(room, default)
                    ?? throw new InvalidOperationException($"AUD-025 SQL room '{room}' disappeared.");
            }
            finally
            {
                await using var connection = await source.OpenConnectionAsync();
                await using var command = new NpgsqlCommand("delete from matches where match_id=@room", connection);
                command.Parameters.AddWithValue("room", room);
                await command.ExecuteNonQueryAsync();
            }
        }

        OfficialDecklist Deck(string slot)
        {
            var index = slot == "first" ? 0 : 1;
            return PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
                .Where(candidate => OfficialDeckValidator.Validate(candidate.Decklist, catalog,
                    OfficialDeckFormat.ChinaStandard20260724).IsValid)
                .Skip(index).First().Decklist;
        }

        static SubmitDeckCommand Submit(OfficialDecklist deck) => new(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields);

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    private sealed class SarcophagusSetupEngine(OfficialCardCatalog catalog, string sarcophagusCardNo,
        string graveyardUnitCardNo) : IRuleEngine
    {
        private readonly IRuleEngine core = new CoreRuleEngine();

        public PlayCostQuoteDto PreviewPlayCard(MatchState state, string playerId, PlayCostPreviewRequestDto request)
            => core.PreviewPlayCard(state, playerId, request);

        public async ValueTask<ResolutionResult> ResolveAsync(MatchState state, PlayerIntent intent,
            GameCommand command, CancellationToken cancellationToken)
        {
            var result = await core.ResolveAsync(state, intent, command, cancellationToken);
            if (command is not MulliganCommand || result.State.MulliganCompletedPlayerIds.Count != 2)
                return result;
            var zones = result.State.PlayerZones["alice"];
            var sarcophagus = zones.MainDeck.FirstOrDefault(objectId =>
                result.State.CardObjects[objectId].CardNo != result.State.PlayerDecklists["alice"].ChampionCardNo);
            var unit = zones.MainDeck.FirstOrDefault(objectId => objectId != sarcophagus
                && catalog.Cards.Single(card => card.CardNo == result.State.CardObjects[objectId].CardNo).CardCategoryName == "单位");
            if (sarcophagus is null || unit is null) return result;

            CardObjectState Face(string objectId, string cardNo)
            {
                if (!CardBehaviorRegistry.TryGetByCardNo(cardNo, out var behavior))
                    throw new InvalidOperationException($"Missing card behavior for {cardNo}.");
                return result.State.CardObjects[objectId] with { CardNo = cardNo, ManaCost = behavior.ManaCost };
            }

            var nextZones = new Dictionary<string, PlayerZones>(result.State.PlayerZones, StringComparer.Ordinal)
            {
                ["alice"] = zones with
                {
                    MainDeck = zones.MainDeck.Where(objectId => objectId != sarcophagus && objectId != unit).ToArray(),
                    Hand = zones.Hand.Append(sarcophagus).ToArray(),
                    Graveyard = zones.Graveyard.Append(unit).ToArray()
                }
            };
            var locations = new Dictionary<string, ObjectLocationState>(result.State.ObjectLocations, StringComparer.Ordinal)
            {
                [sarcophagus] = new("alice", "HAND"), [unit] = new("alice", "GRAVEYARD")
            };
            var objects = new Dictionary<string, CardObjectState>(result.State.CardObjects, StringComparer.Ordinal)
            {
                [sarcophagus] = Face(sarcophagus, sarcophagusCardNo), [unit] = Face(unit, graveyardUnitCardNo)
            };
            var pools = new Dictionary<string, RunePool>(result.State.RunePools, StringComparer.Ordinal)
            {
                ["alice"] = result.State.RunePools["alice"] with { Mana = 20, Power = 20 }
            };
            var next = result.State with { PlayerZones = nextZones, ObjectLocations = locations,
                CardObjects = objects, RunePools = pools };
            return result with { State = next, Snapshots = ResolutionResult.BuildSnapshots(next),
                Prompts = ResolutionResult.BuildPrompts(next) };
        }
    }
}
