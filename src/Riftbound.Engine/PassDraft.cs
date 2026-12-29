using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;

namespace Riftbound.Engine;

internal sealed record PassCard(string CardNo, bool Foil);

// Slot numbers and the private opening never leave the authoritative checkpoint.
// Picks are in original seat order, independent of the order commands arrive in.
internal sealed record PassDraft(ImmutableArray<PassCard> Cards, ImmutableArray<ImmutableArray<int>> Picks,
    [property: JsonRequired] long HandStartTick)
{
    internal const string Version = "pass-draft-v2";
    internal const int Rounds = 4;
    internal const int PackSize = 13;
    internal const int Seats = 2;
    internal const int PerSeat = Rounds * PackSize;

    internal int Number => Picks.Min(p => p.Length) + 1;
    internal int Round => (Number - 1) / PackSize + 1;
    internal int InPack => (Number - 1) % PackSize + 1;
    internal bool Complete => Number > PerSeat;
    internal bool Confirmed(int seat) => Picks[seat].Length == Number;

    internal static int PassTo(int seat, int round, int seats) =>
        (seat + (round % 2 == 1 ? 1 : seats - 1)) % seats;

    internal static PassDraft Deal(OfficialCardCatalog catalog, long seed, IReadOnlyList<string> sets, long tick,
        SealedSetConfiguration? configuration = null)
    {
        if (sets.Count != Rounds) throw new ArgumentException("轮抽需要按顺序指定四个系列。");
        var packs = new SealedPack[Rounds * Seats];
        // Generate once per set, then put repeated rounds back in the requested order.
        foreach (var group in Enumerable.Range(0, Rounds).GroupBy(i => sets[i]))
        {
            var pool = SealedPackGenerator.Generate(catalog, group.Key,
                FormattableString.Invariant($"{Version}:{seed}:{group.Key}"), group.Count() * Seats, configuration);
            var index = 0;
            foreach (var round in group)
                for (var seat = 0; seat < Seats; seat++)
                    packs[round * Seats + seat] = pool.Packs[index++];
        }

        var cards = ImmutableArray.CreateBuilder<PassCard>(packs.Length * PackSize);
        foreach (var pack in packs)
        {
            var eligible = pack.Cards.Where(c => c.EntersPool()).OrderBy(c => c.CardNo, StringComparer.Ordinal)
                .ThenBy(c => c.Foil).Select(c => new PassCard(c.CardNo, c.Foil)).ToArray();
            if (eligible.Length != PackSize) throw new InvalidDataException("轮抽包张数不符。");
            cards.AddRange(eligible);
        }
        return new(cards.MoveToImmutable(), [[], []], tick);
    }

    // Even when a player takes every available non-main card, they must be able
    // to submit 25 without requiring a specific legend or any help from opponents.
    internal bool Playable(IReadOnlySet<string> standaloneMain)
    {
        var unavailable = new int[Seats];
        for (var pack = 0; pack < Rounds * Seats; pack++)
        {
            var other = 0;
            for (var i = 0; i < PackSize; i++)
                if (!standaloneMain.Contains(Cards[pack * PackSize + i].CardNo)) other++;
            for (var seat = 0; seat < Seats; seat++)
                unavailable[seat] += Math.Min(other, pack % Seats == seat ? 7 : 6);
        }
        return unavailable.All(n => PerSeat - n >= SealedDeckRules.MinimumMainDeckCount);
    }

    private static int PackStart(int seat, int zeroBasedPick)
    {
        var round = zeroBasedPick / PackSize + 1;
        var owner = seat;
        // The next round's direction is the inverse of this round's pass.
        for (var i = 0; i < zeroBasedPick % PackSize; i++)
            owner = PassTo(owner, round + 1, Seats);
        return ((round - 1) * Seats + owner) * PackSize;
    }

    // A resumed room has only its baseline. Check every pick belonged to the
    // pack that seat held, even when the final pool totals happen to match.
    internal static bool ValidPicks(ImmutableArray<ImmutableArray<int>> picks)
    {
        if (picks.IsDefault || picks.Length != Seats || picks.Any(p => p.IsDefault || p.Length > PerSeat)
            || picks.Max(p => p.Length) - picks.Min(p => p.Length) > 1) return false;
        var seen = new HashSet<int>();
        for (var seat = 0; seat < Seats; seat++)
            for (var i = 0; i < picks[seat].Length; i++)
            {
                var slot = picks[seat][i];
                var start = PackStart(seat, i);
                if (slot < start || slot >= start + PackSize || !seen.Add(slot)) return false;
            }
        return true;
    }

    internal int[] Hand(int seat)
    {
        if (Complete) return [];
        var start = PackStart(seat, Number - 1);
        var taken = Picks.SelectMany(p => p).ToHashSet();
        return Enumerable.Range(start, PackSize).Where(slot => !taken.Contains(slot)).ToArray();
    }

    internal string CopyId(int index) => FormattableString.Invariant($"{Number}-{index + 1}");

    internal PassDraft? Confirm(int seat, string copyId, long tick)
    {
        if (Complete || Confirmed(seat)) return null;
        var slots = Hand(seat);
        var number = Number;
        for (var i = 0; i < slots.Length; i++)
        {
            if (copyId != CopyId(i)) continue;
            var picks = Picks.SetItem(seat, Picks[seat].Add(slots[i]));
            return this with { Picks = picks, HandStartTick = picks.All(p => p.Length == number) ? tick : HandStartTick };
        }
        return null;
    }
}
