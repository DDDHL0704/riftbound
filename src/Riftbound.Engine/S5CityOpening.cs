using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record CityDeckRegistration(OfficialDecklist Deck, IReadOnlyList<string> Sideboard);
public sealed record CityOpeningState(
    IReadOnlyDictionary<string, CityDeckRegistration> Registrations,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Sideboards,
    string? FirstPlayerId = null, string? SecondPlayerId = null,
    IReadOnlyDictionary<string, string>? Battlefields = null, long? SelectionCursor = null);

public sealed partial record MatchState
{
    // Keep the persisted City field name for the shared constructed registration.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CityOpeningState? CityOpening { get; init; }
}

public static class CityOpeningRules
{
    public const int MaximumRegisteredSideboardCount = 10;

    private static readonly Lazy<OfficialCardCatalog> Catalog = new(() =>
        OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult());
    public static string Rule(MatchState state) => state.SessionOptions?.OpeningRule ?? OpeningRules.Standard;
    public static bool Enabled(MatchState state) => Rule(state) != OpeningRules.Standard;
    internal static bool SupportsSideboards(MatchState state) => ConstructedSeriesDecks.Enabled(state) || Enabled(state);

    public static string? OptionError(MatchSessionOptions options)
    {
        if (options.OpeningRule is { } rule && !OpeningRules.IsValid(rule)) return "未知的开局规则。";
        if (options.OpeningRule is not (null or OpeningRules.Standard)
            && (options.DeckFormat == OfficialDeckFormat.Sealed || options.AllowLegacyReadyWithoutDeck))
            return "城市挑战赛测试开局只支持提交正式卡组的构筑房间。";
        return null;
    }

    public static void RequireOptions(MatchSessionOptions options)
    {
        if (OptionError(options) is { } error) throw new ArgumentException(error);
    }

    internal static OpeningSetupDto? View(MatchState state, string? viewer)
    {
        if (ConstructedSeriesDecks.Enabled(state)) return SeriesView(state, viewer);
        if (state.SessionOptions?.DeckFormat == OfficialDeckFormat.Sealed) return SealedRoomPools.OpeningView(state, viewer);
        if (!Enabled(state))
        {
            // Single-game tournaments lock the registration at sign-up, without a sideboard exchange window.
            if (viewer is null || state.SessionOptions?.Mode != MatchModes.Tournament
                || state.SessionOptions.MatchmakingDecks?.GetValueOrDefault(viewer)?.Sideboard is not { } reserve)
                return null;
            var ownDeck = OwnDeck(state, viewer, reserve);
            return ownDeck is null ? null : new("READY", "", "", null, reserve, ownDeck);
        }
        var setup = state.CityOpening;
        var sideboard = viewer is null ? null : setup?.Sideboards?.GetValueOrDefault(viewer);
        return new(state.Status == MatchStatuses.InProgress || state.Status == MatchStatuses.Finished ? "PLAYING"
                : setup?.FirstPlayerId is not null ? "SIDEBOARD" : "REGISTER_DECKS",
            setup?.FirstPlayerId ?? "", setup?.SecondPlayerId ?? "",
            viewer is null ? null : setup?.Battlefields?.GetValueOrDefault(viewer),
            sideboard, OwnDeck(state, viewer, sideboard));
    }

    // PlayerDecklists holds the latest accepted configuration, including any swaps made on another device.
    private static OpeningDeckDto? OwnDeck(MatchState state, string? viewer, IReadOnlyList<string>? sideboard) =>
        state.Status == MatchStatuses.Seating && viewer is not null && state.PlayerDecklists.GetValueOrDefault(viewer) is { } deck
            ? new(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields,
                deck.AdditionalLegendCardNos, sideboard)
            : null;

    private static OpeningSetupDto SeriesView(MatchState state, string? viewer)
    {
        var first = state.SeriesState?.Games?.LastOrDefault()?.FirstPlayerId;
        var second = first is null ? null : state.Seats.Keys.FirstOrDefault(player => player != first);
        var selected = viewer is null ? null : ConstructedSeriesDecks.Selected(state, viewer);
        var sideboard = viewer is null ? null : state.CityOpening?.Sideboards.GetValueOrDefault(viewer);
        if (state.Status is MatchStatuses.InProgress or MatchStatuses.Finished)
            return new("PLAYING", first ?? "", second ?? "", null, sideboard);

        var ownDeck = OwnDeck(state, viewer, sideboard);
        var maySideboard = MaySideboardInSeries(state);
        var needsRegistration = viewer is null ? state.PlayerDecklists.Count < 2 : ownDeck is null;
        var stage = state.SeriesState is not null && first is null ? "CHOOSE_PLAY_ORDER"
            : needsRegistration ? "REGISTER_DECKS"
            : selected is null || maySideboard && !ConstructedSeriesDecks.BothSelected(state) ? "CHOOSE_BATTLEFIELD"
            : maySideboard ? "SIDEBOARD" : "READY";
        return new(stage, first ?? "", second ?? "", selected, sideboard, ownDeck);
    }

    // 403.5, 403.9 and 403.10 lock the first game, the game after a
    // skipped first game and a draw rematch to their existing configuration.
    internal static bool MaySideboardInSeries(MatchState state) => state.SeriesState is { Games.Count: > 1 } series
        // The S5 trial permits sideboarding only in games two and three, even after an earlier draw.
        && (!Enabled(state) || series.BestOf != 3 || series.Games.Count <= 3)
        && series.Games[^2].WinnerPlayerId is not null && !(series.Games.Count == 2 && series.Games[0].Skipped);

    // CN tournament 403.3–4, 401.2.a and 601.1: only equal-size main/sideboard
    // exchanges; rune, legend, extra registered roles and battlefield lists stay fixed.
    internal static IReadOnlyList<string> SubmissionErrors(MatchState state, string player,
        OfficialDecklist deck, IReadOnlyList<string> sideboard, OfficialCardCatalog catalog)
    {
        if (!SupportsSideboards(state)) return sideboard.Count == 0 ? [] : ["当前开局规则不支持登记备牌。"];
        var series = ConstructedSeriesDecks.Enabled(state);
        var setup = state.CityOpening;
        CityDeckRegistration? original = null;
        if (series)
        {
            original = setup?.Registrations.GetValueOrDefault(player);
            if (original is not null && (!MaySideboardInSeries(state) || !ConstructedSeriesDecks.BothSelected(state)))
                return ["本局未开放备牌更换。"];
        }
        else if (setup?.FirstPlayerId is not null)
        {
            original = setup.Registrations[player];
        }
        return ConfigurationErrors(state, deck, sideboard, catalog, original);
    }

    private static IReadOnlyList<string> ConfigurationErrors(MatchState state, OfficialDecklist deck,
        IReadOnlyList<string> sideboard, OfficialCardCatalog catalog, CityDeckRegistration? original = null)
    {
        var errors = RegisteredSideboardErrors(deck, sideboard, catalog, state.SessionOptions!.DeckFormat);
        if (errors.Count > 0) return errors;
        if (original is not null && (!SamePool(original.Deck.MainDeck.Concat(original.Sideboard), deck.MainDeck.Concat(sideboard))
            || !FixedRolesEqual(original.Deck, deck) || sideboard.Count != original.Sideboard.Count))
            return ["备牌只能与已登记主牌堆等量交换，不能改变符文、传奇或战场。"];
        return [];
    }

    public static IReadOnlyList<string> RegisteredSideboardErrors(OfficialDecklist deck, IReadOnlyList<string> sideboard,
        OfficialCardCatalog catalog, OfficialDeckFormat format)
    {
        if (deck.MainDeck.Count != OfficialDeckValidator.MinimumMainDeckCount || sideboard.Count > MaximumRegisteredSideboardCount)
            return [$"构筑主牌堆须为 {OfficialDeckValidator.MinimumMainDeckCount} 张，备牌至多 {MaximumRegisteredSideboardCount} 张。"];
        if (!deck.MainDeck.Contains(deck.ChampionCardNo, StringComparer.Ordinal))
            return ["主牌堆必须包含 1 张所选英雄牌；该牌开局进入英雄区。"];
        var combined = OfficialDeckValidator.Validate(deck with { MainDeck = deck.MainDeck.Concat(sideboard).ToArray() },
            catalog, format);
        return combined.Errors;
    }

    internal static bool FixedRolesEqual(OfficialDecklist original, OfficialDecklist deck)
        => original.LegendCardNo == deck.LegendCardNo && original.RuneDeck.SequenceEqual(deck.RuneDeck)
            && original.Battlefields.SequenceEqual(deck.Battlefields)
            && (original.AdditionalLegendCardNos ?? []).SequenceEqual(deck.AdditionalLegendCardNos ?? []);

    internal static bool SamePool(IEnumerable<string> left, IEnumerable<string> right)
        => left.Order(StringComparer.Ordinal).SequenceEqual(right.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    internal static IReadOnlyDictionary<string, int>? SideboardCounts(MatchState state)
        => state.CityOpening is { } setup
            ? setup.Sideboards.ToDictionary(x => x.Key, x => x.Value.Count, StringComparer.Ordinal) : null;

    internal static bool ValidInsight(MatchState state) =>
        state.PendingCardChoice is not { ChoiceWindow: CoreRuleEngine.OpeningInsightWindow } insight
        || CoreRuleEngine.ValidCityInsightChoice(state, insight);

    public static IReadOnlyList<string> Validate(MatchState state)
    {
        try
        {
            if (OptionError(state.SessionOptions ?? MatchSessionOptions.Default) is { } option) return [option];
            if (!SupportsSideboards(state)) return state.CityOpening is null ? [] : ["constructed setup outside its opening rule"];
            if (!ValidInsight(state)) return ["invalid city private Insight continuation"];
            if (state.CityOpening is not { } setup)
                return state.PlayerDecklists.Count == 0 ? [] : ["constructed deck registration is missing"];
            if (setup.Registrations is null || setup.Sideboards is null
                || !setup.Registrations.Keys.Order().SequenceEqual(state.PlayerDecklists.Keys.Order())
                || !setup.Sideboards.Keys.Order().SequenceEqual(setup.Registrations.Keys.Order())
                || setup.Registrations.Keys.Any(p => !state.Seats.ContainsKey(p))) return ["invalid constructed registrations"];
            var series = ConstructedSeriesDecks.Enabled(state);
            foreach (var (player, registration) in setup.Registrations)
            {
                if (registration is null || registration.Deck is null || registration.Sideboard is null
                    || setup.Sideboards[player] is null
                    || ConfigurationErrors(state, registration.Deck, registration.Sideboard, Catalog.Value).Count > 0
                    || ConfigurationErrors(state, state.PlayerDecklists[player], setup.Sideboards[player], Catalog.Value,
                        setup.FirstPlayerId is not null || series ? registration : null).Count > 0
                    || series && state.SeriesState is { Games.Count: 1 }
                        && !MatchSession.OfficialDecklistsEqual(registration.Deck, state.PlayerDecklists[player]))
                    return ["invalid constructed registered deck or sideboard pool"];
            }
            if (series)
                return setup.FirstPlayerId is null && setup.SecondPlayerId is null && setup.Battlefields is null
                    && setup.SelectionCursor is null ? [] : ["constructed series uses the shared play-order and battlefield ledger"];
            if (setup.FirstPlayerId is null)
                return setup.Registrations.Count < 2 && setup.SecondPlayerId is null && setup.Battlefields is null
                    && setup.SelectionCursor is null && state.ReadyPlayerIds.Count == 0
                    && state.Status is MatchStatuses.Seating or MatchStatuses.Finished
                    ? [] : ["invalid city pre-selection stage"];
            if (state.Seats.Count != 2 || setup.Registrations.Count != 2 || setup.SelectionCursor is not { } cursor
                || cursor < 0 || cursor > state.RngCursor || setup.Battlefields is null) return ["invalid city selected opening"];
            var expected = MatchSession.SelectCityOpening(state, cursor);
            if (expected.First != setup.FirstPlayerId || expected.Second != setup.SecondPlayerId
                || !expected.Fields.OrderBy(x => x.Key).SequenceEqual(setup.Battlefields.OrderBy(x => x.Key))
                || expected.Cursor > state.RngCursor
                || state.OpeningSecondActionPlayerId is not null
                    && state.OpeningSecondActionPlayerId != setup.SecondPlayerId)
                return ["city play order or battlefield selection disagrees with its original random stream"];
            return [];
        }
        catch (Exception e) when (e is NullReferenceException or ArgumentException or InvalidOperationException
            or KeyNotFoundException or OverflowException) { return ["malformed city opening state"]; }
    }
}

public sealed partial class MatchSession
{
    public string OpeningRule => CityOpeningRules.Rule(state);

    private static MatchState RecordConstructedRegistration(MatchState state, string player, OfficialDecklist deck,
        IReadOnlyList<string> sideboard, List<GameEvent> events)
    {
        if (!CityOpeningRules.SupportsSideboards(state)) return state;
        var current = state.CityOpening ?? new(new Dictionary<string, CityDeckRegistration>(),
            new Dictionary<string, IReadOnlyList<string>>());
        var registrations = current.Registrations.ToDictionary();
        var sideboards = current.Sideboards.ToDictionary();
        sideboards[player] = sideboard.ToArray();
        var series = ConstructedSeriesDecks.Enabled(state);
        if (series) registrations.TryAdd(player, new(deck, sideboards[player]));
        else if (current.FirstPlayerId is null) registrations[player] = new(deck, sideboards[player]);
        current = current with { Registrations = registrations, Sideboards = sideboards };
        if (!series && current.FirstPlayerId is null && registrations.Count == 2)
        {
            var selection = SelectCityOpening(state with { CityOpening = current }, state.RngCursor);
            current = current with { FirstPlayerId = selection.First, SecondPlayerId = selection.Second,
                Battlefields = selection.Fields, SelectionCursor = state.RngCursor };
            state = state with { RngCursor = selection.Cursor, ActivePlayerId = selection.First, TurnPlayerId = selection.First };
            events.Add(new("S5_PLAY_ORDER_DETERMINED", "测试开局先后手已确定", new Dictionary<string, object?>
                { ["firstPlayerId"] = selection.First, ["secondPlayerId"] = selection.Second }));
            events.Add(new("S5_BATTLEFIELDS_SELECTED", "双方已随机选定战场，各自私下查看后更换备牌",
                new Dictionary<string, object?> { ["count"] = 2 }));
        }
        return state with { CityOpening = current };
    }

    internal static (string First, string Second, Dictionary<string, string> Fields, long Cursor) SelectCityOpening(
        MatchState state, long cursor)
    {
        var players = state.Seats.OrderBy(x => x.Value, StringComparer.Ordinal).Select(x => x.Key).ToArray();
        var order = RandomizeStable(players, state.Seed, cursor++, "TURN_ORDER");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var player in players)
        {
            var choices = state.CityOpening!.Registrations[player].Deck.Battlefields;
            fields[player] = RandomizeStable(choices, state.Seed, cursor, $"{player}:BATTLEFIELDS")[0];
            if (choices.Count > 1) cursor++;
        }
        return (order[0], order[1], fields, cursor);
    }
}
