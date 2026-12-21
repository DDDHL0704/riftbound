using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

internal sealed class TwoPlayerDraft
{
    // The pack sizes and pick count are part of the rules version for the entire series.
    public const string Version = "two-player-draft-v1";
    public const int DefaultPackCount = 8;
    public const int MinimumPackCount = 6;
    public const int MaximumPackCount = 12;
    public const int PicksPerPlayer = 36;
    public const int TotalPicks = 2 * PicksPerPlayer;
    public const string BlockedPickMessage = "选这张后，至少一方将无法凑够 25 张合法主牌";

    internal static int PackCount(IReadOnlyList<SealedPackChoiceDto>? packs) =>
        packs?.Sum(pack => pack.Count) ?? DefaultPackCount;

    public string FirstPickSeat { get; }
    public ImmutableArray<DraftCardDto> Cards { get; }
    public ImmutableArray<string> Picks { get; }
    [JsonIgnore]
    public string? ActiveSeat => Picks.Length == TotalPicks ? null : SeatAt(Picks.Length + 1);
    [JsonIgnore]
    public ImmutableHashSet<string> LegalCopyIds { get; }
    private readonly IReadOnlyDictionary<string, int> _traitsByCopy;

    private TwoPlayerDraft(string firstPickSeat, ImmutableArray<DraftCardDto> cards, ImmutableArray<string> picks,
        IReadOnlyDictionary<string, int> traitsByCopy)
    {
        if (picks.IsDefault) throw new JsonException("Draft picks are missing.");
        FirstPickSeat = firstPickSeat;
        Cards = cards;
        Picks = picks;
        _traitsByCopy = traitsByCopy;
        LegalCopyIds = ActiveSeat is { } seat ? LegalPicks(seat) : [];
    }

    // Checkpoints contain only the physical cards and ordered picks. Rebuild the
    // derived masks and candidates locally, never from a player's previous prompt.
    [JsonConstructor]
    private TwoPlayerDraft(string firstPickSeat, ImmutableArray<DraftCardDto> cards, ImmutableArray<string> picks)
        : this(firstPickSeat, cards, picks, TraitsFor(OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult(), cards))
    {
    }

    private static Dictionary<string, int> TraitsFor(OfficialCardCatalog catalog, ImmutableArray<DraftCardDto> cards)
    {
        if (cards.IsDefaultOrEmpty) throw new JsonException("Draft cards are missing.");
        var catalogByNo = catalog.Cards.ToDictionary(card => card.CardNo, StringComparer.Ordinal);
        var traits = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var card in cards)
            if (card is null || string.IsNullOrEmpty(card.CopyId) || string.IsNullOrEmpty(card.CardNo)
                || !catalogByNo.TryGetValue(card.CardNo, out var official)
                || !traits.TryAdd(card.CopyId, DraftMainDeck.TraitMask(official)))
                throw new JsonException("Invalid draft card or duplicate copy.");
        return traits;
    }

    internal static string? OptionError(MatchSessionOptions options)
    {
        if (options.TwoPlayerDraftVersion is not (null or Version))
            return "不支持该两人轮抽规则版本。";
        if (options.DeckFormat != OfficialDeckFormat.Sealed || options.SealedBestOf != 3
            || options.EffectiveMode != MatchModes.Sealed || options.SealedPoolOverridesByPlayer is not null
            || options.OpeningRule is not (null or OpeningRules.Standard) || options.MatchmakingDecks is not null)
            return "两人轮抽只支持标准开局、全新卡池的三局两胜现开房。";
        return SealedRoomPools.OptionError(options, MinimumPackCount, MaximumPackCount);
    }

    public static TwoPlayerDraft Create(OfficialCardCatalog catalog, long openingSeed, MatchSessionOptions options)
    {
        if (OptionError(options) is { } error) throw new ArgumentException(error);

        // Neither draw consumes the game's shuffle cursor or the series play-order draw.
        byte[] Draw(string purpose) => SHA256.HashData(Encoding.UTF8.GetBytes(
            FormattableString.Invariant($"{Version}:{openingSeed}:{purpose}")));
        var first = (Draw("first")[0] & 1) == 0 ? "P1" : "P2";
        var composition = options.SealedPacks is { } packs
            ? string.Join(",", packs.Select(pack => FormattableString.Invariant($"{pack.SetCode}:{pack.Count}")))
            : options.SealedSetCode!;
        var seed = Convert.ToHexStringLower(Draw($"pool:{composition}"));
        var pool = options.SealedPacks is { } choices
            ? SealedRoomPools.GenerateMixed(catalog, choices.Select(choice =>
                (SealedSetCatalog.GetEnabled(choice.SetCode), choice.Count)), seed)
            : SealedPackGenerator.Generate(catalog, options.SealedSetCode!, seed, DefaultPackCount);

        var cards = ImmutableArray.CreateBuilder<DraftCardDto>();
        foreach (var pack in pool.Packs)
        {
            for (var index = 0; index < pack.Cards.Count; index++)
            {
                var card = pack.Cards[index];
                if (!card.EntersPool()) continue;
                var copyId = FormattableString.Invariant($"p{pack.PackNumber:D2}-s{index + 1:D2}");
                cards.Add(new(copyId, card.CardNo, pack.SetCode, card.Foil));
            }
        }

        var opening = cards.ToImmutable();
        var draft = new TwoPlayerDraft(first, opening, [], TraitsFor(catalog, opening));
        if (draft.LegalCopyIds.Count == 0)
            throw new MatchSessionException(ErrorCodes.DraftPoolUnplayable, "这桌牌无法让双方都组出合法主牌，请重新建房");
        return draft;
    }

    public string SeatAt(int pickNumber) => SeatAt(FirstPickSeat, pickNumber);

    internal static string SeatAt(string first, int pickNumber) => pickNumber % 4 is 1 or 0
        ? first : first == "P1" ? "P2" : "P1";

    public ErrorDto? TryPick(string seat, int pickNumber, string copyId, out TwoPlayerDraft next)
    {
        next = this;
        if (ActiveSeat is null || seat != ActiveSeat)
            return new(ErrorCodes.PhaseNotAllowed, "当前不能执行此操作");
        if (pickNumber != Picks.Length + 1)
            return new(ErrorCodes.PromptExpired, "请按最新选牌提示操作");
        if (!_traitsByCopy.ContainsKey(copyId) || Picks.Contains(copyId))
            return new(ErrorCodes.InvalidTarget, "这张牌已不可选");
        if (!LegalCopyIds.Contains(copyId))
            return new(ErrorCodes.InvalidTarget, BlockedPickMessage);

        next = new(FirstPickSeat, Cards, Picks.Add(copyId), _traitsByCopy);
        return null;
    }

    internal TwoPlayerDraft? ReplayPicks(ImmutableArray<string> picks)
    {
        var replayed = this;
        foreach (var id in picks)
        {
            if (string.IsNullOrWhiteSpace(id) || replayed.ActiveSeat is not { } seat
                || replayed.TryPick(seat, replayed.Picks.Length + 1, id, out var next) is not null)
                return null;
            replayed = next;
        }
        return replayed;
    }

    private ImmutableHashSet<string> LegalPicks(string seat)
    {
        var mine = new List<int>();
        var theirs = new List<int>();
        var remaining = new Dictionary<string, int>(_traitsByCopy, StringComparer.Ordinal);
        for (var index = 0; index < Picks.Length; index++)
        {
            if (string.IsNullOrEmpty(Picks[index]) || !remaining.Remove(Picks[index], out var traits))
                throw new JsonException("Missing or already picked draft copy.");
            (SeatAt(index + 1) == seat ? mine : theirs).Add(traits);
        }

        var legal = DraftMainDeck.LegalMasks(mine, theirs, remaining.Values);
        return remaining.Where(pair => legal.Contains(pair.Value)).Select(pair => pair.Key)
            .ToImmutableHashSet(StringComparer.Ordinal);
    }
}
