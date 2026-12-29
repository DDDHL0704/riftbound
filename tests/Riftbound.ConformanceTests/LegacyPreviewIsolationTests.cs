using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class LegacyPreviewIsolationTests
{
    [Theory]
    [InlineData("LGC", "LGC·041/239")]
    [InlineData("RFB", "RFB·001")]
    public async Task PreviewPrintsAreAbsentFromRuntimeSealedAndDraft(string set, string no)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.DoesNotContain(catalog.Cards, card => card.CardNo.StartsWith(set, StringComparison.OrdinalIgnoreCase));
        Assert.False(CardBehaviorRegistry.TryGetByCardNo(no, out _));
        Assert.False(SealedSetCatalog.TryGet(set, out _));
        Assert.DoesNotContain(no, PassDeck.Current.StandaloneMain);
        Assert.Throws<ArgumentException>(() => PassDraft.Deal(catalog, 32, ["OGN", "SFD", set, "RAD"], 0));

        // 小兵的补牌说明尚未生效，即使卡池列了它，限制赛也不认这个牌号。
        var main = Enumerable.Repeat("OGN·001/298", 24).Append(no).ToArray();
        var deck = new OfficialDecklist("", "", main, Enumerable.Repeat("SFD·R01", 12).ToArray(),
            Enumerable.Repeat(SealedDeckRules.BlankBattlefieldCardNo, 3).ToArray());
        var result = OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.Sealed,
            new(new Dictionary<string, int> { [main[0]] = 24, [no] = 1 }, 1));
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("未知牌号"));
    }
}

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData("LGC·041/239", false)]
    [InlineData("LGC·041/239", true)]
    [InlineData("RFB·001", false)]
    [InlineData("RFB·001", true)]
    public async Task LegacyPreviewSubmissionLeavesPracticeAndFriendRoomsUnchanged(string no, bool practice)
    {
        var run = await CityRun.Create(OpeningRules.Standard, practice);
        var (deck, _) = await CityDeck();
        var valid = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields);
        var main = deck.MainDeck.ToArray();
        main[Array.FindIndex(main, card => card != deck.ChampionCardNo)] = no;
        var invalid = valid with { MainDeck = main };
        var before = MatchStateHasher.Hash(run.State);
        var rejected = await run.Live.SubmitDeckAsync("alice", "preview", invalid, CityRaw(invalid), default);
        Assert.False(rejected.Accepted);
        Assert.Equal(ErrorCodes.InvalidDeck, rejected.ErrorCode);
        Assert.Contains("未知牌号", rejected.ErrorMessage);
        Assert.Equal(before, MatchStateHasher.Hash(rejected.State));
        await run.Cold();
        await run.Act("alice", valid);
        await run.Cold();
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(run.Frame(), run.RuleEngine, default));
    }
}
