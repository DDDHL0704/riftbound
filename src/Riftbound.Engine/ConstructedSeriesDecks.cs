using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record MatchState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConstructedSeriesBattlefields? ConstructedBattlefields { get; init; }
}

public sealed record ConstructedSeriesBattlefields(
    IReadOnlyDictionary<string, string> Pending,
    IReadOnlyList<ConstructedBattlefieldSelection> Revealed);

public sealed record ConstructedBattlefieldSelection(int GameNumber, IReadOnlyDictionary<string, string> Cards);

internal static class ConstructedSeriesDecks
{
    internal static bool Enabled(MatchState state) => state.SessionOptions?.ConstructedBestOf == 3;

    internal static string? OptionError(MatchSessionOptions? options) => options?.ConstructedBestOf switch
    {
        null or 0 => null,
        3 when options.DeckFormat == OfficialDeckFormat.ChinaStandard20260724
            && !options.AllowLegacyReadyWithoutDeck && options.HideSubmittedDeckIdentities => null,
        _ => "构筑三局两胜需要正式卡组及私密登记。"
    };

    internal static void RequireOptions(MatchSessionOptions options)
    {
        if (OptionError(options) is { } error) throw new ArgumentException(error);
    }

    internal static IReadOnlyList<string> SubmissionErrors(MatchState state, string player) =>
        Enabled(state) && !CityOpeningRules.Enabled(state) && state.PlayerDecklists.ContainsKey(player)
            ? ["构筑比赛的卡组登记后不可更改（401.3）。"] : [];

    internal static string? Selected(MatchState state, string player) =>
        state.ConstructedBattlefields?.Pending?.GetValueOrDefault(player);

    internal static bool BothSelected(MatchState state) => state.ConstructedBattlefields?.Pending?.Count == 2;

    // Core 488.5 removes the fields from decisive games only. Tournament
    // 406.1.b requires the immediate rematch after a draw to use the same pair.
    internal static IReadOnlyList<string> Choices(MatchState state, string player)
    {
        if (!state.PlayerDecklists.TryGetValue(player, out var deck)) return [];
        var games = state.SeriesState!.Games;
        if (games.Count > 1 && games[^2].WinnerPlayerId is null)
            return [state.ConstructedBattlefields!.Revealed[^1].Cards[player]];
        var used = (state.ConstructedBattlefields?.Revealed ?? [])
            .Where(game => games[game.GameNumber - 1].WinnerPlayerId is not null)
            .Select(game => game.Cards[player]).ToHashSet(StringComparer.Ordinal);
        return deck.Battlefields.Where(field => !used.Contains(field)).ToArray();
    }

    internal static ResolutionResult Choose(MatchState state, string player, ChooseSeriesBattlefieldCommand command)
    {
        if (!Enabled(state) || RoomMatchSeries.Current(state)?.Phase != MatchSeriesPhase.SubmittingDecks
            || state.ReadyPlayerIds.Contains(player) || !Choices(state, player).Contains(command.CardNo, StringComparer.Ordinal))
            return ResolutionResult.Rejected(state, "当前不能选择这张战场。", ErrorCodes.PhaseNotAllowed);
        if (CityOpeningRules.Enabled(state) && Selected(state, player) is not null)
            return ResolutionResult.Rejected(state, "本局战场已锁定。", ErrorCodes.PhaseNotAllowed);
        if (Selected(state, player) == command.CardNo)
            return ResolutionResult.Rejected(state, "已经选定这张战场。", ErrorCodes.PhaseNotAllowed);
        var fields = state.ConstructedBattlefields ?? new(new Dictionary<string, string>(StringComparer.Ordinal), []);
        var pending = new Dictionary<string, string>(fields.Pending, StringComparer.Ordinal) { [player] = command.CardNo };
        var next = state with { Tick = state.Tick + 1, ConstructedBattlefields = fields with { Pending = pending } };
        var events = new[] { new GameEvent("SERIES_BATTLEFIELD_CHOSEN", "玩家已私下选择战场",
            new Dictionary<string, object?> { ["playerId"] = player }) };
        return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), ResolutionResult.BuildPrompts(next));
    }

    internal static MatchState RecordOpening(MatchState state, IReadOnlyDictionary<string, string> selections)
    {
        if (!Enabled(state)) return state;
        var fields = state.ConstructedBattlefields!;
        return state with { ConstructedBattlefields = new(new Dictionary<string, string>(StringComparer.Ordinal),
            [.. fields.Revealed, new(state.SeriesState!.Games.Count, selections)]) };
    }

    internal static ConstructedSeriesBattlefields? NextGame(MatchState state, MatchSeries series)
    {
        if (state.ConstructedBattlefields is not { } fields) return null;
        var previous = series.State.Games[^2];
        // A skipped game never revealed its private choices.
        var pending = previous.WinnerPlayerId is null ? fields.Revealed[^1].Cards
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return fields with { Pending = pending };
    }

    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> UsedBattlefields(MatchState state)
    {
        var games = state.SeriesState!.Games;
        var shown = (state.ConstructedBattlefields?.Revealed ?? []).Where(selection =>
            selection?.Cards is not null && selection.GameNumber > 0 && selection.GameNumber <= games.Count
            && games[selection.GameNumber - 1] is { Started: true } game && (!game.Completed || game.WinnerPlayerId is not null));
        return ResolutionResult.SnapshotSeats(state).ToDictionary(seat => seat.Key, seat => (IReadOnlyList<string>)
            shown.Where(field => field.Cards.ContainsKey(seat.Key)).Select(field => field.Cards[seat.Key]).ToArray(),
            StringComparer.Ordinal);
    }

    internal static IReadOnlyList<string> Validate(MatchState state)
    {
        if (!Enabled(state))
            return state.ConstructedBattlefields is null ? [] : ["constructed battlefields outside a constructed series"];

        var series = state.SeriesState!;
        var fields = state.ConstructedBattlefields;
        var games = series.Games.Where(game => game.Started).ToArray();
        var revealed = fields?.Revealed ?? [];
        if (fields is not null && (fields.Pending is null || fields.Revealed is null)
            || revealed.Count != games.Length
            || games.Length > 0 && state.PlayerDecklists.Count != 2)
            return ["constructed battlefield history disagrees with started games"];

        var used = series.PlayerIds.ToDictionary(player => player, _ => new HashSet<string>(StringComparer.Ordinal),
            StringComparer.Ordinal);
        for (var index = 0; index < games.Length; index++)
        {
            var game = games[index];
            var selection = revealed[index];
            if (selection is null || selection.GameNumber != game.GameNumber || selection.Cards is null
                || selection.Cards.Count != series.PlayerIds.Count)
                return ["invalid revealed constructed battlefield selection"];
            var afterDraw = game.GameNumber > 1 && series.Games[game.GameNumber - 2].WinnerPlayerId is null;
            foreach (var player in series.PlayerIds)
            {
                if (!selection.Cards.TryGetValue(player, out var card)
                    || !state.PlayerDecklists.TryGetValue(player, out var deck)
                    || !deck.Battlefields.Contains(card, StringComparer.Ordinal) || used[player].Contains(card)
                    || afterDraw && (index == 0 || revealed[index - 1].Cards[player] != card))
                    return ["invalid or reused constructed battlefield"];
                if (game.WinnerPlayerId is not null) used[player].Add(card);
            }
        }

        var current = series.Games[^1];
        var pending = fields?.Pending;
        if (pending is not null && pending.Count > 0)
        {
            if (current.Started || current.FirstPlayerId is null && !current.Skipped
                || pending.Any(pair => !state.Seats.ContainsKey(pair.Key)
                    || !Choices(state, pair.Key).Contains(pair.Value, StringComparer.Ordinal)))
                return ["invalid private constructed battlefield selection"];
        }
        if (!current.Started && state.ReadyPlayerIds.Any(player => Selected(state, player) is null))
            return ["constructed readiness requires a battlefield"];
        if (series.Games.Count > 1 && series.Games[^2].WinnerPlayerId is null && !current.Started
            && pending?.Count != 2)
            return ["constructed draw must retain both battlefields"];
        return [];
    }
}
