using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Xunit.Abstractions;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// dotnet test --filter FullyQualifiedName~PromptCommandAudit --environment RIFT_AUDIT=all --logger "console;verbosity=detailed"
// A card number (or comma-separated list) in place of "all" repeats the very same sample.
public sealed partial class PromptCommandAuditTests(ITestOutputHelper output)
{
    private const int Seed = 20261229;
    private const string Hand = "HAND-CARD", Field = "FIELD-CARD";
    private readonly int limit = int.Parse(Environment.GetEnvironmentVariable("RIFT_AUDIT_LIMIT") ?? "12");
    private int offered, tried, probes, probed, verified, failures, misses, errors, windows;
    private static string Wire(GameCommand c) => JsonSerializer.Serialize(c, c.GetType(), JsonSerializerOptions.Web);

    [Fact]
    public async Task CheckEachOfferedCommandAndSearchForMissingChoices()
    {
        var filter = Environment.GetEnvironmentVariable("RIFT_AUDIT");
        var selected = (filter ?? "OGN·219/298,SFD·064/221,UNL-R01").Split(',');
        var cards = (await OfficialCardCatalog.LoadRuntimeAsync()).Cards
            .Where(c => !OfficialRuleDomainBehaviorCatalog.IsTokenCard(c)).ToArray();
        var units = FunctionalUnitBuilder.Build(cards);
        var count = 0;
        foreach (var unit in units.Where(u => filter == "all" || u.Cards.Any(c => selected.Contains(c.CardNo))))
        {
            if (unit.Name == "来路不明的武器") continue; // #1488
            var card = unit.Cards[0];
            count++;
            var before = (tried, probed, verified, windows);
            foreach (var scene in new[] { "rich", "short", "alternative", "shield" })
            {
                try
                {
                    var g = new Driver(Board(card, scene));
                    await Check(g, card, scene);
                }
                catch (Exception e)
                {
                    errors++;
                    output.WriteLine($"ERROR {card.CardNo} {scene} {e}");
                }
            }
            output.WriteLine($"CARD {card.CardNo} {unit.Size} {tried-before.tried} {probed-before.probed} {verified-before.verified} {windows-before.windows}");
        }
        output.WriteLine($"TOTAL prints={cards.Length} groups={units.Count} audited={count} seed={Seed} limit={limit} offered={tried}/{offered} reverse={probed}/{probes} verified={verified} windows={windows} rejected={failures} review={misses} errors={errors}");
        Assert.True(count > 0 && verified > 0 && limit > 0);
        Assert.Equal(0, errors);
        Assert.Equal(0, failures);
    }

    private static MatchState Board(OfficialCard card, string scene)
    {
        var zone = card.CardCategoryName;
        var s = Create(zone == "战场" ? card.CardNo : "OGN·296/298");
        if (scene == "short")
            s = s with { RunePools = new Dictionary<string,RunePool>(s.RunePools) {
                ["P1"] = new(Math.Max(0, (card.Energy ?? 1)-1), card.ReturnEnergy ?? 0) } };
        if (scene == "alternative")
        {
            s = Put(s, "R", "UNL-R01", "P1", "BASE");
            s = Put(s, "G", "UNL-R02", "P1", "BASE");
            s = Put(s, "SPARE", "OGN·219/298", "P1", "HAND");
            s = Put(s, "DEAD", "OGN·219/298", "P1", "GRAVEYARD");
            s = Put(s, "GEAR", "SFD·064/221", "P1", "BASE");
        }
        if (scene == "shield")
        {
            s = Put(s, "VEX", "UNL-150/219", "P2", "BASE");
            s = Put(s, "OPP-RUNE", "UNL-R02", "P2", "BASE");
        }
        if (zone == "战场") return s;
        if (zone is "传奇" or "符文") return Put(s, Field, card.CardNo, "P1", zone == "传奇" ? "LEGEND" : "BASE");
        s = Put(s, Hand, card.CardNo, "P1", "HAND");
        if (zone.Contains("法术")) return s;
        return scene == "shield" && zone.Contains("单位")
            ? Put(s, Field, card.CardNo, "P1", "BATTLEFIELD", "BF")
            : Put(s, Field, card.CardNo, "P1", "BASE");
    }

    private IEnumerable<GameCommand> Sample(IEnumerable<GameCommand> all, string key, bool reverse)
    {
        // Reservoir sampling keeps later modes and long target lists eligible without storing the product.
        var random = new Random(key.Aggregate(Seed, (hash, c) => unchecked(hash * 31 + c)));
        var sample = new List<GameCommand>();
        var n = 0;
        foreach (var c in all)
        {
            n++;
            if (n <= limit) sample.Add(c);
            else if (random.Next(n) is var i && i < limit) sample[i] = c;
        }
        if (reverse) probes += n;
        else offered += n;
        return sample;
    }

    private async Task<Driver?> Submit(Driver parent, string player, GameCommand cmd, string label, bool reverse)
    {
        if (reverse) probed++; else tried++;
        try
        {
            var fork = parent.Fork();
            var result = await fork.TryAct(player, cmd);
            if (result.Accepted)
            {
                verified++;
                if (reverse)
                {
                    misses++;
                    output.WriteLine($"REVIEW {label} {player} {Wire(cmd)}");
                }
                return fork;
            }
            if (reverse) return null;
            failures++;
            var message = result.ErrorMessage ?? "";
            var reason = new[] { "费用", "法力", "符能", "支付", "资源" }.Any(message.Contains) ? "费用"
                : new[] { "时机", "优先权", "阶段", "窗口" }.Any(message.Contains) ? "时机" : "目标";
            output.WriteLine($"REJECT {label} {reason} {player} {Wire(cmd)} {result.ErrorCode} {message}");
        }
        catch (Exception e)
        {
            errors++;
            output.WriteLine($"ERROR {label} {player} {Wire(cmd)} {e}");
        }
        return null;
    }

    private async Task Check(Driver game, OfficialCard card, string scene)
    {
        var label = card.CardNo + " " + scene;
        var prompt = game.PromptFor("P1");
        var actions = Listed(prompt).DistinctBy(Wire).ToArray();
        var listed = actions.Select(Wire).ToHashSet();
        foreach (var group in actions.GroupBy(c => c.CmdType))
        {
            Driver? follow = null;
            foreach (var c in Sample(group, label + group.Key, false))
            {
                var accepted = await Submit(game, "P1", c, label, false);
                follow ??= accepted;
            }
            if (follow != null && scene == "rich") await Choices(follow, label + " " + group.Key);
        }
        foreach (var group in Reverse(game.State, card).DistinctBy(Wire).Where(c => !listed.Contains(Wire(c))).GroupBy(c => c.CmdType))
            foreach (var c in Sample(group, label + group.Key, true))
                await Submit(game, "P1", c, label, true);
    }

    private async Task Choices(Driver g, string label)
    {
        for (var step = 0; step < 10; step++)
        {
            Driver? next = null;
            foreach (var player in new[] { "P1", "P2" })
            {
                var choices = Answers(g.PromptFor(player), g.State).ToArray();
                if (choices.Length == 0) continue;
                windows++;
                foreach (var cmd in Sample(choices, label + step, false))
                {
                    var accepted = await Submit(g, player, cmd, label + " step" + step, false);
                    next ??= accepted;
                }
                break;
            }
            if (next != null) g = next;
            else if (g.State.StackItems.Count > 0 && g.State.PriorityPlayerId is { } p
                && g.PromptFor(p).EnabledActions().Contains(CommandTypes.PassPriority))
                await g.Act(p, new PassPriorityCommand());
            else return;
        }
    }
}
