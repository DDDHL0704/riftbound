using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

internal sealed record DraftCard(string CopyId, string CardNo, string SetCode, bool Foil);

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

    public string FirstPickSeat { get; }
    public ImmutableArray<DraftCard> Cards { get; }
    public ImmutableArray<string> Picks { get; }
    public string? ActiveSeat => Picks.Length == TotalPicks ? null : SeatAt(Picks.Length + 1);
    public ImmutableHashSet<string> LegalCopyIds { get; }
    private readonly IReadOnlyDictionary<string, int> _traitsByCopy;

    private TwoPlayerDraft(string firstPickSeat, ImmutableArray<DraftCard> cards, ImmutableArray<string> picks,
        IReadOnlyDictionary<string, int> traitsByCopy)
    {
        FirstPickSeat = firstPickSeat;
        Cards = cards;
        Picks = picks;
        _traitsByCopy = traitsByCopy;
        LegalCopyIds = ActiveSeat is { } seat ? LegalPicks(seat) : [];
    }

    public static TwoPlayerDraft Create(OfficialCardCatalog catalog, long openingSeed, MatchSessionOptions options)
    {
        if (options.DeckFormat != OfficialDeckFormat.Sealed || options.SealedBestOf != 3
            || options.EffectiveMode != MatchModes.Sealed || options.SealedPoolOverridesByPlayer is not null
            || options.OpeningRule is not (null or OpeningRules.Standard))
            throw new ArgumentException("两人轮抽只支持标准开局、全新卡池的三局两胜现开房。");
        if (SealedRoomPools.OptionError(options, MinimumPackCount, MaximumPackCount) is { } error)
            throw new ArgumentException(error);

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

        var cards = ImmutableArray.CreateBuilder<DraftCard>();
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

        var catalogByNo = catalog.Cards.ToDictionary(card => card.CardNo, StringComparer.Ordinal);
        var traits = cards.ToDictionary(card => card.CopyId,
            card => DraftMainDeck.TraitMask(catalogByNo[card.CardNo]), StringComparer.Ordinal);
        var draft = new TwoPlayerDraft(first, cards.ToImmutable(), [], traits);
        if (draft.LegalCopyIds.Count == 0)
            throw new MatchSessionException("DRAFT_POOL_UNPLAYABLE", "这桌牌无法让双方都组出合法主牌，请重新建房");
        return draft;
    }

    public string SeatAt(int pickNumber) => pickNumber % 4 is 1 or 0
        ? FirstPickSeat : FirstPickSeat == "P1" ? "P2" : "P1";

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

    private ImmutableHashSet<string> LegalPicks(string seat)
    {
        var mine = new List<int>();
        var theirs = new List<int>();
        var remaining = new Dictionary<string, int>(_traitsByCopy, StringComparer.Ordinal);
        for (var index = 0; index < Picks.Length; index++)
        {
            remaining.Remove(Picks[index], out var traits);
            (SeatAt(index + 1) == seat ? mine : theirs).Add(traits);
        }

        var legal = DraftMainDeck.LegalMasks(mine, theirs, remaining.Values);
        return remaining.Where(pair => legal.Contains(pair.Value)).Select(pair => pair.Key)
            .ToImmutableHashSet(StringComparer.Ordinal);
    }
}
