using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class FullGameEndToEndTests
{
    [Fact]
    public async Task CancelledAssemblyInGameTwoPreservesTheFirstGameAndTheHost()
    {
        const string blade = "SFD·178/221", poro = "OGN·210/298", morde = "RAD·020/167";
        const long seed = 424242;
        var run = new SealedSubmittedOpeningTests.Run(seed: seed, options: MatchSessionOptions.ForConstructedSeries());
        await run.Join("alice");
        await run.Join("bob");
        async Task Step(string player, GameCommand command)
        {
            await run.Act(player, command);
            await run.Cold();
        }

        var deck = BuildLowCurveOfficialDeck(await OfficialCardCatalog.LoadRuntimeAsync(), "RAD·143/167", morde, [blade, poro]);
        var main = deck.MainDeck.ToArray();
        // Game one shuffles two main decks and two rune decks. The champion starts outside the shuffle.
        var order = DeterministicShuffle.Shuffle(Enumerable.Range(1, main.Length - 1).ToArray(), seed, 4, "opening-v1", "alice:MAIN_DECK");
        foreach (var (no, slot) in new[] { (blade, order[0]), (poro, order[1]) })
        {
            var index = Array.IndexOf(main, no);
            (main[slot], main[index]) = (main[index], main[slot]);
        }
        string[] runes = [.. Enumerable.Repeat("UNL-R06", 8), .. Enumerable.Repeat("UNL-R01", 4)];
        string[] fields = ["OGN·282/298", "OGN·296/298", "OGN·278/298"];
        foreach (var game in new[] { 1, 2 })
        {
            var chooser = run.Live.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
            await Step(chooser, new ChoosePlayOrderCommand(chooser == "alice"));
            foreach (var player in new[] { "alice", "bob" })
            {
                if (game == 1) await Step(player, new SubmitDeckCommand(deck.LegendCardNo, morde, main, runes, fields));
                await Step(player, new ChooseSeriesBattlefieldCommand(fields[game-1]));
            }
            await Step("alice", new ReadyCommand());
            await Step("bob", new ReadyCommand());
            if (game == 1) await Step("alice", new SurrenderCommand());
        }
        await Step("alice", new MulliganCommand([]));
        await Step("bob", new MulliganCommand([]));
        string FromHand(string no) => run.State.PlayerZones["alice"].Hand.First(id => run.State.CardObjects[id].CardNo == no);
        var host = FromHand(poro);
        var weapon = FromHand(blade);
        var champion = Assert.Single(run.State.PlayerZones["alice"].ChampionZone);
        string[] Runes() => run.State.PlayerZones["alice"].Base.Where(id => run.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        string Rune(string no) => Runes().First(id => run.State.CardObjects[id].CardNo == no);
        while (run.State.PlayerZones["alice"].RuneDeck.Count > 0)
        {
            await Step("alice", new EndTurnCommand());
            await Step("bob", new EndTurnCommand());
        }
        var all = Runes();
        Assert.Equal(12, all.Length);
        await Step("alice", new TapRuneCommand(all[0], all));
        await Step("alice", new PlayCardCommand(host, poro, []));
        await Step("alice", new PlayCardCommand(weapon, blade, [], OptionalCosts: ["RECYCLE_RUNE:" + Rune("UNL-R06")]));
        await Step("alice", new PlayCardCommand(champion, morde, [], OptionalCosts: ["RECYCLE_RUNE:" + Rune("UNL-R01")]));
        var before = run.State;
        await Step("alice", new AssembleEquipmentCommand(weapon, host,
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:" + Rune("UNL-R06"), "DESTROY_FRIENDLY_UNIT:" + champion]));
        var choice = Assert.IsType<RuleChoiceContinuation>(run.State.PendingRuleChoice).Request;
        await Step("alice", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [$"SACRIFICE_RECALL:{champion}:{host}"]));
        Assert.Equal(2, run.Live.SnapshotFor("alice").Series!.GameNumber);
        Assert.Equal("ASSEMBLY_CANCELLED", Assert.Single(run.Journal.Entries[^1].Events).Kind);
        Assert.Equal(MatchStateHasher.Hash(before with { Tick = run.State.Tick }), MatchStateHasher.Hash(run.State));
    }
}
