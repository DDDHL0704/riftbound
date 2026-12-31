using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record MatchState
{
    // Private authoritative data, never serialized as part of an event or prompt.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, SealedPoolGeneration>? PlayerSealedPools { get; init; }
}

public static class SealedRoomPools
{
    private const string MixedGeneratorVersion = SealedPackGenerator.Version + "+mixed-v1";

    public static string? OptionError(MatchSessionOptions options)
    {
        const int minPacks = 6, maxPacks = 12;
        if (options.DeckFormat != OfficialDeckFormat.Sealed)
            return options.SealedSetCode is not null || options.SealedPacks is not null
                || options.SealedConfigurationVersion is not null || options.TwoPlayerDraftVersion is not null || options.DraftSets is not null
                || options.SealedPoolOverridesByPlayer is not null || options.SealedBestOf != 0
                ? "非现开房间不能设置现开系列或多局配置。" : null;
        if (options.SealedConfiguration is not { } configuration) return "不支持该卡包配置版本。";
        if (options.TwoPlayerDraftVersion is not null) return DraftRoom.OptionError(options, configuration);
        if (options.DraftSets is not null) return "仅轮抽支持按顺序指定四包。";
        if (options.AllowLegacyReadyWithoutDeck || !options.HideSubmittedDeckIdentities)
            return "现开房间必须校验卡组并隐藏提交内容。";
        if (options.SealedBestOf is not (1 or 3)) return "现开比赛只支持单局制或三局两胜。";
        if (options.SealedPoolOverridesByPlayer is { } overrides
            && overrides.Any(entry => string.IsNullOrWhiteSpace(entry.Key) || entry.Value is null
                || entry.Value.ConfigurationVersion != configuration.Version || entry.Value.ConfigurationSha256 != configuration.Sha256))
            return "复用的现开卡池不完整。";
        if (options.SealedPoolOverridesByPlayer?.Values.Any(pool => pool.GeneratorVersion is PassDraft.Version or "two-player-draft-v1") == true)
            return "两人轮抽的选牌结果不能复用为普通现开卡池。";
        if (options.SealedPacks is { } choices)
        {
            if (options.SealedSetCode is not null) return "请选择自定义卡包组合或单一系列。";
            if (choices.Count == 0 || choices.Any(choice => choice is null))
                return "自定义卡包组合不能为空，且每项都必须完整。";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            foreach (var choice in choices)
            {
                if (choice.Count < 1) return "每个系列的卡包数量必须至少为 1。";
                if (!configuration.TryGet(choice.SetCode, out var set) || !set.Enabled
                    || choice.SetCode != set.SetCode)
                    return "卡包组合中有尚未开放现开赛的系列。";
                if (!seen.Add(set.SetCode)) return "自定义卡包组合中的系列不能重复。";
                total += choice.Count;
            }
            if (total < minPacks || total > maxPacks)
                return $"自定义卡包组合的总包数必须为 {minPacks} 至 {maxPacks} 包。";
            return null;
        }
        if (!configuration.TryGet(options.SealedSetCode, out var singleSet) || !singleSet.Enabled
            || options.SealedSetCode != singleSet.SetCode)
            return "该系列尚未开放现开赛。";
        return null;
    }

    public static void RequireOptions(MatchSessionOptions options)
    {
        if (OptionError(options) is { } error) throw new ArgumentException(error);
    }

    internal static MatchState AddPlayer(MatchState state, string playerId, OfficialCardCatalog catalog)
    {
        var options = state.SessionOptions!;
        RequireOptions(options);
        var pools = (state.PlayerSealedPools ?? ImmutableDictionary<string, SealedPoolGeneration>.Empty)
            .ToImmutableSortedDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        if (pools.ContainsKey(playerId)) throw new InvalidOperationException("Player already has a sealed pool.");
        if (options.SealedPoolOverridesByPlayer is { } overrides)
            return state with { PlayerSealedPools = pools.Add(playerId, overrides[playerId]) };
        var seed = options.SealedPacks is null
            ? PoolSeed(state.Seed, options.SealedSetCode!, state.Seats[playerId])
            : MixedPoolSeed(state.Seed, options.SealedPacks, state.Seats[playerId]);
        var configuration = options.SealedConfiguration!;
        var generated = options.SealedPacks is null
            ? SealedPackGenerator.Generate(catalog, options.SealedSetCode!, seed, configuration: configuration)
            : GenerateMixed(catalog, options.SealedPacks, seed, configuration);
        return state with { PlayerSealedPools = pools.Add(playerId, generated) };
    }

    private static string PoolSeed(long openingSeed, string setCode, string seat)
    {
        var key = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(key, openingSeed);
        return Convert.ToHexStringLower(HMACSHA256.HashData(key,
            Encoding.UTF8.GetBytes($"sealed-pool-v1\0{setCode}\0{seat}")));
    }

    private static string MixedPoolSeed(long openingSeed, IReadOnlyList<SealedPackChoiceDto> packs, string seat)
    {
        var key = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(key, openingSeed);
        var composition = string.Join("\0", packs.Select(pack => $"{pack.SetCode}:{pack.Count}"));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key,
            Encoding.UTF8.GetBytes($"sealed-pool-mixed-v1\0{composition}\0{seat}")));
    }

    internal static SealedPoolGeneration GenerateMixed(OfficialCardCatalog catalog,
        IReadOnlyList<SealedPackChoiceDto> choices, string poolSeed, SealedSetConfiguration configuration)
    {
        var packs = new List<SealedPack>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var choice in choices)
        {
            for (var index = 0; index < choice.Count; index++)
            {
                var packNumber = packs.Count + 1;
                var packSeed = Convert.ToHexStringLower(HMACSHA256.HashData(Convert.FromHexString(poolSeed),
                    Encoding.UTF8.GetBytes($"sealed-pack-v1\0{packNumber}\0{choice.SetCode}")));
                var generated = SealedPackGenerator.Generate(catalog, choice.SetCode, packSeed, 1, configuration).Packs[0];
                var pack = generated with { PackNumber = packNumber, SetCode = choice.SetCode };
                packs.Add(pack);
                foreach (var cardNo in pack.PoolCardNos)
                    counts[cardNo] = counts.GetValueOrDefault(cardNo) + 1;
            }
        }
        return new(string.Empty, poolSeed, configuration.Version, configuration.Sha256,
            MixedGeneratorVersion, packs.ToImmutableArray(),
            counts.ToImmutableSortedDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal));
    }

    private static PassDeckSize? DraftSize(MatchSessionOptions options, SealedPoolGeneration pool) =>
        options.TwoPlayerDraftVersion == PassDraft.Version
            ? PassDeck.Current.Count(pool.Pool.SelectMany(p => Enumerable.Repeat(p.Key, p.Value)), final: true)
            : null;

    // Use the same private allocation for the UI, every submission, readiness and recovery.
    internal static SealedDeckValidationContext DeckContext(MatchSessionOptions options, SealedPoolGeneration pool) =>
        new(pool.Pool, options.SealedBestOf) { TraitLimit = DraftSize(options, pool)?.TraitLimit ?? 3 };

    public static SealedPoolDto? ViewFor(MatchState state, string viewerPlayerId)
    {
        if (state.SessionOptions?.DeckFormat != OfficialDeckFormat.Sealed
            || !state.Seats.ContainsKey(viewerPlayerId)
            || state.PlayerSealedPools is not { } pools
            || !pools.TryGetValue(viewerPlayerId, out var pool)
            || pool is null || pool.Packs is null || pool.Pool is null
            || pool.Packs.Any(pack => pack?.Cards is null || pack.Cards.Any(card => card is null)))
            return null;
        var size = DraftSize(state.SessionOptions, pool);
        return new(pool.SetCode,
            pool.Packs.Select(pack => new SealedPackDto(pack.SetCode, pack.Cards.Select(card =>
                new SealedPackCardDto(card.CardNo, card.Slot, card.Foil)).ToArray())).ToArray(),
            pool.Pool.OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new SealedPoolCardDto(entry.Key, entry.Value)).ToArray(), size?.TraitLimit, size?.MaxMainDeckCount);
    }

    internal static OpeningSetupDto? OpeningView(MatchState state, string? viewer)
    {
        if (viewer is null || state.Status != MatchStatuses.Seating || !state.Seats.ContainsKey(viewer)
            || !state.PlayerDecklists.TryGetValue(viewer, out var deck)
            || state.PlayerSealedPools?.GetValueOrDefault(viewer) is not { } pool
            || state.SeriesState?.Games.LastOrDefault()?.FirstPlayerId is not { } first)
            return null;

        var second = state.Seats.Keys.First(player => player != first);
        var configured = ConfiguredCardCounts(deck);
        var sideboard = pool.Pool.OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .SelectMany(entry => Enumerable.Repeat(entry.Key, UnallocatedCopies(entry, configured))).ToArray();
        return new("READY", first, second, null, sideboard, new(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields, deck.AdditionalLegendCardNos, sideboard));
    }

    private static Dictionary<string, int> ConfiguredCardCounts(OfficialDecklist deck) =>
        deck.MainDeck.Concat(deck.RuneDeck).Concat(deck.Battlefields)
            .Concat(string.IsNullOrEmpty(deck.LegendCardNo) ? [] : new[] { deck.LegendCardNo })
            .Concat(deck.AdditionalLegendCardNos ?? [])
            .GroupBy(cardNo => cardNo, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    private static int UnallocatedCopies(KeyValuePair<string, int> card, IReadOnlyDictionary<string, int> configured) =>
        Math.Max(0, card.Value - configured.GetValueOrDefault(card.Key));

    // CN tournament 403.6 / 602.4.a.7: only the number of unallocated pool
    // cards is public. The selected champion is already in the main deck.
    public static IReadOnlyDictionary<string, int>? SideboardCountsFor(MatchState state)
    {
        if (state.SessionOptions?.DeckFormat != OfficialDeckFormat.Sealed || state.PlayerSealedPools is not { } pools)
            return null;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var player in ResolutionResult.SnapshotSeats(state).Select(entry => entry.Key))
        {
            if (!state.PlayerDecklists.TryGetValue(player, out var deck)
                && state.LastCompletedSeriesGame?.State.PlayerDecklists.TryGetValue(player, out deck) != true)
                continue;
            if (deck is null || !pools.TryGetValue(player, out var pool)) continue;
            var configured = ConfiguredCardCounts(deck);
            // Unlimited external runes/blank battlefields and the display-only
            // rune/token slot do not add cards to the authoritative usable pool.
            counts[player] = pool.Pool.Sum(entry => UnallocatedCopies(entry, configured));
        }
        return counts.Count == 0 ? null : counts;
    }

    internal static string? ViewError(MatchState state, SnapshotDto snapshot, string? viewerPlayerId)
    {
        var sealedRoom = state.SessionOptions?.DeckFormat == OfficialDeckFormat.Sealed;
        var setup = CityOpeningRules.View(state, viewerPlayerId);
        // Older constructed singles stored city setup without OwnDeck and no setup at all for tournament seats.
        if (!sealedRoom && state.SessionOptions?.MatchBestOf == 1 && setup?.OwnDeck is not null
            && snapshot.OpeningSetup?.OwnDeck is null)
            setup = CityOpeningRules.Enabled(state) ? setup with { OwnDeck = null } : null;
        if (snapshot.OpeningRule != CityOpeningRules.Rule(state)
            || MatchStateHasher.HashValue(snapshot.OpeningSetup) != MatchStateHasher.HashValue(setup))
            return "snapshot opening rule or private setup disagrees with its viewer";
        if (!(snapshot.DraftSets ?? []).SequenceEqual(state.SessionOptions?.DraftSets ?? [])
            || snapshot.TwoPlayerDraft != (state.SessionOptions?.TwoPlayerDraftVersion is not null)
            || (snapshot.Draft is not null || state.Draft is not null)
                && MatchStateHasher.HashValue(snapshot.Draft) != MatchStateHasher.HashValue(DraftRoom.ViewFor(state, viewerPlayerId)))
            return "snapshot draft disagrees with its viewer";
        var expectedPool = viewerPlayerId is null ? null : ViewFor(state, viewerPlayerId);
        return snapshot.Format != (sealedRoom ? MatchFormats.Sealed : MatchFormats.Constructed)
            || snapshot.SetCode != state.SessionOptions?.SealedSetCode
            || MatchStateHasher.HashValue(snapshot.SealedPacks) != MatchStateHasher.HashValue(state.SessionOptions?.SealedPacks)
            || snapshot.BestOf != (state.SessionOptions?.MatchBestOf ?? 1)
            || MatchStateHasher.HashValue(snapshot.Series) != MatchStateHasher.HashValue(RoomMatchSeries.ViewFor(state, viewerPlayerId))
            || MatchStateHasher.HashValue(snapshot.SideboardCounts) != MatchStateHasher.HashValue(
                CityOpeningRules.SideboardCounts(state) ?? SideboardCountsFor(state))
            || (snapshot.SealedPool is not null || expectedPool is not null)
                && MatchStateHasher.HashValue(snapshot.SealedPool) != MatchStateHasher.HashValue(expectedPool)
            ? "snapshot room format, sideboard counts or private sealed pool disagrees with its viewer" : null;
    }

    // Structural validation is also used by synchronous checkpoint restore.
    // Action-log audit rebuilds each pool from its room seat and creation options.
    public static IReadOnlyList<string> Validate(MatchState state)
    {
        var options = state.SessionOptions ?? MatchSessionOptions.Default;
        if (OptionError(options) is { } error) return [error];
        if (options.TwoPlayerDraftVersion is not null) return DraftRoom.Validate(state);
        if (state.Draft is not null || state.CompletedDraft is not null) return ["unexpected draft in a non-draft room"];
        if (options.DeckFormat != OfficialDeckFormat.Sealed)
            return state.PlayerSealedPools is null ? [] : ["non-sealed room contains sealed pools"];
        var configuration = options.SealedConfiguration!;
        var pools = state.PlayerSealedPools;
        if (state.Seats.Count == 0)
            return pools is null ? [] : ["empty sealed room contains player pools"];
        if (pools is null || !pools.Keys.Order(StringComparer.Ordinal).SequenceEqual(state.Seats.Keys.Order(StringComparer.Ordinal)))
            return ["sealed pools do not match room seats"];
        var packSetCodes = (options.SealedPacks ?? [new SealedPackChoiceDto(options.SealedSetCode!, SealedPackGenerator.PacksPerPlayer)])
            .SelectMany(choice => Enumerable.Repeat(choice.SetCode, choice.Count)).ToArray();
        if (options.SealedPoolOverridesByPlayer is { } overrides
            && state.Seats.Keys.Any(player => !overrides.ContainsKey(player)))
            return ["sealed pool reuse room contains an unexpected player"];
        foreach (var (playerId, pool) in pools)
        {
            var reusedPool = options.SealedPoolOverridesByPlayer?.GetValueOrDefault(playerId);
            if (pool is null || pool.SetCode != (options.SealedSetCode ?? string.Empty)
                || !(reusedPool is null
                    ? HasGeneratedMetadata(state, options, playerId, pool, configuration)
                    : MatchStateHasher.HashValue(pool) == MatchStateHasher.HashValue(reusedPool))
                || pool.Packs is null || pool.Packs.Count != packSetCodes.Length
                || pool.Pool is null || pool.Pool.Any(entry => entry.Value <= 0))
                return ["sealed pool metadata is invalid"];
            if (!pool.Packs.Select(pack => pack?.PackNumber ?? 0).SequenceEqual(Enumerable.Range(1, packSetCodes.Length)))
                return ["sealed pack order is invalid"];
            for (var index = 0; index < pool.Packs.Count; index++)
            {
                var pack = pool.Packs[index];
                if (pack is null || !configuration.TryGet(packSetCodes[index], out var set))
                    return ["sealed pack series is invalid"];
                if (!HasExpectedLayout(pack, set)) return ["sealed pack cards are invalid"];
            }
            var counts = pool.Packs.SelectMany(pack => pack.PoolCardNos).GroupBy(no => no, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            if (!counts.OrderBy(entry => entry.Key, StringComparer.Ordinal).SequenceEqual(pool.Pool.OrderBy(entry => entry.Key, StringComparer.Ordinal)))
                return ["sealed pool counts disagree with packs"];
        }
        return [];
    }

    internal static bool HasExpectedLayout(SealedPack pack, SealedSetDefinition set)
    {
        var slots = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["common"] = set.Booster.CommonSlots, ["uncommon"] = set.Booster.UncommonSlots,
            [SealedPackGenerator.RareSlot] = set.Booster.RareSlots, ["foil"] = set.Booster.FoilSlots,
            ["rune_or_token"] = set.Booster.RuneOrTokenSlots
        };
        if (set.Booster.LegendOrBattlefieldSlot is not null)
            slots[SealedLegendOrBattlefieldSlot.Name] = 1;
        var size = slots.Values.Sum();
        return pack.SetCode == set.SetCode && pack.Cards?.Count == size
            && pack.PoolCardNos?.Count == size - set.Booster.RuneOrTokenSlots
            && pack.Cards.All(card => card is not null && !string.IsNullOrWhiteSpace(card.CardNo)
                && IsCardNoInSet(card.CardNo, set)
                && card.Foil == (card.Slot is SealedPackGenerator.RareSlot or "foil" or "rune_or_token"))
            && slots.All(slot => pack.Cards.Count(card => card.Slot == slot.Key) == slot.Value)
            && pack.Cards.Where(card => card.EntersPool()).Select(card => card.CardNo).SequenceEqual(pack.PoolCardNos);
    }

    private static bool HasGeneratedMetadata(MatchState state, MatchSessionOptions options, string playerId,
        SealedPoolGeneration pool, SealedSetConfiguration configuration)
    {
        var expectedSeed = options.SealedPacks is null
            ? PoolSeed(state.Seed, options.SealedSetCode!, state.Seats[playerId])
            : MixedPoolSeed(state.Seed, options.SealedPacks, state.Seats[playerId]);
        return pool.Seed == expectedSeed
            && pool.ConfigurationVersion == configuration.Version
            && pool.ConfigurationSha256 == configuration.Sha256
            && pool.GeneratorVersion == (options.SealedPacks is null ? SealedPackGenerator.Version : MixedGeneratorVersion);
    }

    private static bool IsCardNoInSet(string cardNo, SealedSetDefinition set) =>
        cardNo.StartsWith(set.SetCode + "·", StringComparison.Ordinal)
        || set.SetCode == "UNL" && cardNo.StartsWith("UNL-", StringComparison.Ordinal);
}
