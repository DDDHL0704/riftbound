using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task BlackMarketUseColdRecoversBetweenGamesAndAfterGameTwoStarts()
    {
        var run = await CityRun.Create(OpeningRules.Standard, practice: false, bestOf: 3);
        var (deck, reserve) = await CityDeck(nightmare: true);
        var (opponentDeck, opponentReserve) = await CityDeck();
        var marketDeck = deck with
        {
            Battlefields = [P4ActivatedAbilityCatalog.BlackMarketCardNo, .. deck.Battlefields.Skip(1)]
        };
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.True(OfficialDeckValidator.Validate(marketDeck, catalog,
            OfficialDeckFormat.ChinaStandard20260724).IsValid);

        await ChooseCitySeriesOrder(run, "alice");
        await run.Act("alice", CityCommand(marketDeck, reserve));
        await run.Act(run.Other, CityCommand(opponentDeck, opponentReserve));
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(P4ActivatedAbilityCatalog.BlackMarketCardNo));
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(opponentDeck.Battlefields[0]));
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        await run.Act("alice", new MulliganCommand([]));
        await run.Act(run.Other, new MulliganCommand([]));

        var market = Assert.Single(run.State.PlayerZones["alice"].Battlefields,
            objectId => run.State.CardObjects[objectId].CardNo == P4ActivatedAbilityCatalog.BlackMarketCardNo);
        var runes = run.State.PlayerZones["alice"].Base.Where(objectId =>
            catalog.Cards.Single(card => card.CardNo == run.State.CardObjects[objectId].CardNo).CardCategoryName == "符文").ToArray();
        await run.Act("alice", new RecycleRuneCommand(runes[0], runes.Take(2).ToArray()));
        await run.Act("alice", new ActivateAbilityCommand(market,
            P4ActivatedAbilityCatalog.BlackMarketAbilityId, []));
        while (run.State.StackItems.Count > 0)
            await run.Act(run.State.PriorityPlayerId!, new PassPriorityCommand());
        await run.Act(run.Other, new SurrenderCommand());

        await AssertColdReplay(run);
        await ChooseCitySeriesOrder(run, run.Other);
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(marketDeck.Battlefields[1]));
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(opponentDeck.Battlefields[1]));
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        Assert.Equal(2, run.State.SeriesState!.Games.Count);
        Assert.Empty(run.State.UntilEndOfTurnEffects);
        await AssertColdReplay(run);
    }

    private static async Task AssertColdReplay(CityRun run)
    {
        var frame = run.Frame();
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame,
            run.RuleEngine, default));
        await run.Cold();
    }

    [Fact]
    public async Task CursedSarcophagusUseColdRecoversBetweenGamesAndAfterGameTwoStarts()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var setupEngine = new SarcophagusSetupEngine(catalog, "UNL-148/219", "OGN·219/298");
        var run = await CityRun.Create(OpeningRules.Standard, practice: false, bestOf: 3,
            ruleEngine: setupEngine);
        var (deck, reserve) = await CityDeck();
        var (opponentDeck, opponentReserve) = await CityDeck(nightmare: true);
        await ChooseCitySeriesOrder(run, "alice");
        await run.Act("alice", CityCommand(deck, reserve));
        await run.Act(run.Other, CityCommand(opponentDeck, opponentReserve));
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(opponentDeck.Battlefields[0]));
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        await run.Act("alice", new MulliganCommand([]));
        await run.Act(run.Other, new MulliganCommand([]));

        var sarcophagus = Assert.Single(run.State.PlayerZones["alice"].Hand,
            objectId => run.State.CardObjects[objectId].CardNo == setupEngine.SarcophagusCardNo);
        Assert.Single(run.State.PlayerZones["alice"].Graveyard,
            objectId => run.State.CardObjects[objectId].CardNo == setupEngine.GraveyardUnitCardNo);
        await run.Act("alice", new PlayCardCommand(sarcophagus, setupEngine.SarcophagusCardNo, []));
        while (run.State.StackItems.Count > 0)
            await run.Act(run.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Single(run.State.LinkedExiles);
        Assert.Contains(run.Journal.Entries.SelectMany(entry => entry.Events),
            gameEvent => gameEvent.Kind == "LINKED_EXILE_CREATED");
        await run.Act(run.Other, new SurrenderCommand());

        await AssertColdReplay(run);
        await ChooseCitySeriesOrder(run, run.Other);
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(deck.Battlefields[1]));
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(opponentDeck.Battlefields[1]));
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        Assert.Equal(2, run.State.SeriesState!.Games.Count);
        Assert.Empty(run.State.LinkedExiles);
        await AssertColdReplay(run);
    }

    private sealed class SarcophagusSetupEngine(OfficialCardCatalog catalog,
        string sarcophagusCardNo, string graveyardUnitCardNo) : IRuleEngine
    {
        private readonly CoreRuleEngine core = new();
        public string SarcophagusCardNo => sarcophagusCardNo;
        public string GraveyardUnitCardNo => graveyardUnitCardNo;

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
            var unit = zones.MainDeck.FirstOrDefault(objectId =>
                objectId != sarcophagus
                && catalog.Cards.Single(card => card.CardNo == result.State.CardObjects[objectId].CardNo)
                    .CardCategoryName == "单位");
            if (sarcophagus is null || unit is null) return result;

            CardObjectState WithCardFace(string objectId, string cardNo)
            {
                if (!CardBehaviorRegistry.TryGetByCardNo(cardNo, out var behavior))
                    throw new InvalidOperationException($"Missing card behavior for {cardNo}.");
                return result.State.CardObjects[objectId] with
                {
                    CardNo = cardNo,
                    ManaCost = behavior.ManaCost
                };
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
                [sarcophagus] = new("alice", "HAND"),
                [unit] = new("alice", "GRAVEYARD")
            };
            var cardObjects = new Dictionary<string, CardObjectState>(result.State.CardObjects, StringComparer.Ordinal)
            {
                [sarcophagus] = WithCardFace(sarcophagus, sarcophagusCardNo),
                [unit] = WithCardFace(unit, graveyardUnitCardNo)
            };
            var runePools = new Dictionary<string, RunePool>(result.State.RunePools, StringComparer.Ordinal)
            {
                ["alice"] = result.State.RunePools["alice"] with { Mana = 20, Power = 20 }
            };
            var next = result.State with
            {
                PlayerZones = nextZones, ObjectLocations = locations,
                RunePools = runePools, CardObjects = cardObjects
            };
            return result with
            {
                State = next,
                Snapshots = ResolutionResult.BuildSnapshots(next),
                Prompts = ResolutionResult.BuildPrompts(next)
            };
        }
    }
}
