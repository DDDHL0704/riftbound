using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class TwoPlayerDraftTests
{
    [Fact]
    public async Task SingleSetUsesEightSharedPacksAndStablePhysicalCopies()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var options = MatchSessionOptions.ForSealed("OGN", 3);
        var draft = TwoPlayerDraft.Create(catalog, 1, options);
        var repeat = TwoPlayerDraft.Create(catalog, 1, options);
        Assert.Equal("two-player-draft-v1", TwoPlayerDraft.Version);
        Assert.Equal("P2", draft.FirstPickSeat);
        Assert.Equal(draft.FirstPickSeat, repeat.FirstPickSeat);
        Assert.Equal(draft.Cards.ToArray(), repeat.Cards.ToArray());
        Assert.Equal("P1", TwoPlayerDraft.Create(catalog, 2, options).FirstPickSeat);
        Assert.All(draft.Cards, card => Assert.Equal("OGN", card.SetCode));
        AssertPackSlots(draft, 8);

        var copies = draft.Cards.GroupBy(card => card.CardNo).First(group => group.Count() > 1).Take(2).ToArray();
        Assert.Null(draft.TryPick("P2", 1, copies[0].CopyId, out var second));
        Assert.DoesNotContain(copies[0].CopyId, second.LegalCopyIds);
        Assert.Contains(copies[1].CopyId, second.LegalCopyIds);
        AssertRejected(second, "P2", 2, copies[1].CopyId, ErrorCodes.PhaseNotAllowed);
        AssertRejected(second, "P1", 2, copies[0].CopyId, ErrorCodes.InvalidTarget);
        Assert.Null(second.TryPick("P1", 2, copies[1].CopyId, out var third));
        Assert.Equal("P1", third.ActiveSeat);
        AssertRejected(third, "P1", 2, third.LegalCopyIds.First(), ErrorCodes.PromptExpired);
        Assert.Equal(copies.Select(card => card.CopyId), third.Picks);
        Assert.Empty(draft.Picks);
    }

    private static void AssertPackSlots(TwoPlayerDraft draft, int packs)
    {
        // Current enabled sets put the rune/token in slot 14, after the foil.
        var slots = from pack in Enumerable.Range(1, packs)
                    from slot in Enumerable.Range(1, 13)
                    select ($"p{pack:D2}-s{slot:D2}", slot >= 11);
        Assert.Equal(slots, draft.Cards.Select(card => (card.CopyId, card.Foil)));
    }

    [Theory]
    [InlineData(6, 1L)]
    [InlineData(8, 2L)]
    [InlineData(12, 3L)]
    public async Task SnakeDraftKeepsTwoIndependentlyValidBestOfThreeDecks(int packs, long seed)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var options = MatchSessionOptions.ForSealed([new("RAD", 2), new("SFD", packs - 3), new("VEN", 1)], 3);
        var draft = TwoPlayerDraft.Create(catalog, seed, options);
        AssertPackSlots(draft, packs);
        Assert.Equal(Enumerable.Repeat("RAD", 26).Concat(Enumerable.Repeat("SFD", (packs - 3) * 13))
            .Concat(Enumerable.Repeat("VEN", 13)), draft.Cards.Select(card => card.SetCode));

        var a = draft.FirstPickSeat;
        var b = a == "P1" ? "P2" : "P1";
        var order = Enumerable.Repeat(new[] { a, b, b, a }, 18).SelectMany(block => block).ToArray();
        var pools = new Dictionary<string, List<string>> { [a] = [], [b] = [] };
        var remaining = draft.Cards.ToList();
        var sawBlocked = false;
        for (var index = 0; index < order.Length; index++)
        {
            var seat = order[index];
            Assert.Equal(seat, draft.ActiveSeat);
            Assert.Subset(remaining.Select(card => card.CopyId).ToHashSet(), draft.LegalCopyIds);
            var blocked = remaining.FirstOrDefault(card => !draft.LegalCopyIds.Contains(card.CopyId));
            if (blocked is not null && !sawBlocked)
            {
                var error = AssertRejected(draft, seat, index + 1, blocked.CopyId, ErrorCodes.InvalidTarget);
                Assert.Equal("选这张后，至少一方将无法凑够 25 张合法主牌", error.Message);
                sawBlocked = true;
            }

            var choice = remaining.First(card => draft.LegalCopyIds.Contains(card.CopyId));
            Assert.Null(draft.TryPick(seat, index + 1, choice.CopyId, out var next));
            Assert.Equal(choice.CopyId, next.Picks[index]);
            pools[seat].Add(choice.CardNo);
            remaining.Remove(choice);
            draft = next;
        }

        Assert.True(sawBlocked);
        Assert.Equal(72, draft.Picks.Distinct().Count());
        Assert.Null(draft.ActiveSeat);
        Assert.Empty(draft.LegalCopyIds);
        AssertRejected(draft, a, 73, remaining[0].CopyId, ErrorCodes.PhaseNotAllowed);
        foreach (var picked in pools.Values)
        {
            Assert.Equal(36, picked.Count);
            var pool = picked.CountBy(no => no).ToDictionary();
            // Independent three-trait search followed by the full sealed validator.
            await SealedSubmittedOpeningTests.Deck(pool, withLegend: false, withChampion: false, battlefieldCount: 1);
        }
    }

    [Fact]
    public async Task TwoDeficitsCannotShareOnePhysicalCopy()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        int Mask(string no) => DraftMainDeck.TraitMask(catalog.Cards.Single(card => card.CardNo == no));
        var main = Mask("OGN·001/298");
        var legend = Mask("OGN·253/298");
        Assert.True(main > 0);
        Assert.Equal(-1, legend);
        Assert.True(Mask("OGN·030/298") >= 0);
        Assert.True(DraftMainDeck.TraitMask(catalog.Cards.First(card => card.CardCategoryName == "专属法术")) >= 0);
        Assert.Equal(-1, Mask("SFD·190/221"));
        Assert.Equal(-1, Mask("UNL-194/219"));

        // Two picks each. A legend leaves one matching copy for two deficits.
        var owned = Enumerable.Repeat(main, 24).Concat(Enumerable.Repeat(legend, 10)).ToArray();
        Assert.Empty(DraftMainDeck.LegalMasks(owned, owned, [main, legend, legend, legend]));
        var legal = DraftMainDeck.LegalMasks(owned, owned, [main, main, legend, legend]);
        Assert.Contains(main, legal);
        Assert.Contains(legend, legal);
        Assert.Empty(DraftMainDeck.LegalMasks(owned, owned, [main, main, main]));
    }

    [Fact]
    public async Task OnlyFreshStandardSealedSeriesWithValidPackChoicesAreEligible()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var valid = MatchSessionOptions.ForSealed("UNL", 3);
        void Reject(MatchSessionOptions options) =>
            Assert.Throws<ArgumentException>(() => TwoPlayerDraft.Create(catalog, 1, options));
        Reject(MatchSessionOptions.ForSealed("UNL"));
        Reject(valid with { Mode = MatchModes.Practice });
        Reject(valid with { OpeningRule = OpeningRules.S5CityMode1 });
        Reject(valid with { SealedPoolOverridesByPlayer = new Dictionary<string, SealedPoolGeneration>() });
        Reject(valid with { SealedPacks = [new("OGN", 6)] });
        var mixed = valid with { SealedSetCode = null };
        Reject(mixed with { SealedPacks = [new("OGN", 5)] });
        Reject(mixed with { SealedPacks = [new("OGN", 13)] });
        Reject(mixed with { SealedPacks = [new("OGN", 3), new("OGN", 3)] });
        Reject(mixed with { SealedPacks = [new("OGN", 6), new("VEN", 0)] });
    }

    private static ErrorDto AssertRejected(TwoPlayerDraft draft, string seat, int number, string copyId, string code)
    {
        var error = draft.TryPick(seat, number, copyId, out var next);
        Assert.Same(draft, next);
        Assert.NotNull(error);
        Assert.Equal(code, error.Code);
        return error;
    }
}
