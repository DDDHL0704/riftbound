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
    private int offered, tried, probes, probed, verified, failures, misses, errors, windows, scenes;
    private static string Wire(GameCommand c) => JsonSerializer.Serialize(c, c.GetType(), JsonSerializerOptions.Web);
    private static string Key(GameCommand c) => c switch
    {
        PlayCardCommand {Destination:"BASE"} play => Wire(play with { Destination = "" }),
        MoveUnitCommand {Origin: "BATTLEFIELD:BF", Destination:"BASE"} move => Wire(move with { Origin = "BATTLEFIELD" }),
        _ => Wire(c)
    };

    [Fact]
    public async Task CheckEachOfferedCommandAndSearchForMissingChoices()
    {
        var filter = Environment.GetEnvironmentVariable("RIFT_AUDIT");
        var selected = (filter ?? "OGN·219/298,SFD·064/221,UNL-R01").Split(',');
        var cards = (await OfficialCardCatalog.LoadRuntimeAsync()).Cards
            .Where(c => !OfficialRuleDomainBehaviorCatalog.IsTokenCard(c)).ToArray();
        var units = FunctionalUnitBuilder.Build(cards);
        var work = units.Where(u => filter == "all" || u.Cards.Any(c => selected.Contains(c.CardNo)))
            .Where(u => u.Name != "来路不明的武器").ToArray(); // #1488
        var count = work.Length;
        var jobs = int.Parse(Environment.GetEnvironmentVariable("RIFT_AUDIT_JOBS") ?? "1");
        await Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = jobs }, async (unit, _) =>
        {
            var audit = new PromptCommandAuditTests(output);
            await audit.CheckCard(unit.Cards[0]);
            Assert.True(audit.scenes >= 3, unit.RepresentativeNo);
            lock (work)
            {
                offered += audit.offered; tried += audit.tried; probes += audit.probes; probed += audit.probed;
                verified += audit.verified; windows += audit.windows; failures += audit.failures; scenes += audit.scenes;
                errors += audit.errors; misses += audit.misses;
                output.WriteLine($"CARD {unit.RepresentativeNo} {unit.Size} {audit.tried} {audit.probed} {audit.verified} {audit.windows} {audit.scenes}");
            }
        });
        output.WriteLine($"TOTAL prints={cards.Length} groups={units.Count} audited={count} scenes={scenes} seed={Seed} limit={limit} offered={tried}/{offered} reverse={probed}/{probes} verified={verified} windows={windows} rejected={failures} review={misses} errors={errors}");
        Assert.True(count > 0 && limit > 0);
        if (filter == null) Assert.True(tried > 0 && verified > 0);
        Assert.Equal(0, errors);
        Assert.Equal(0, failures);
    }

    private async Task CheckCard(OfficialCard card)
    {
        var fifth = card.CardCategoryName.Contains("法术") || card.CardCategoryName == "传奇" ? "response" : "copy";
        foreach (var scene in new[] { "rich", "short", "alternative", "shield", fifth })
        {
            try
            {
                if (scene == "response")
                {
                    var defending = Put(Board(card, scene), "SPELL", "OGN·104/298", "P2", "HAND");
                    var response = new Driver(defending with { TurnPlayerId = "P2", ActivePlayerId = "P2" });
                    await response.Act("P2", new PlayCardCommand("SPELL", "OGN·104/298", ["ENEMY"]));
                    if (response.State.PriorityPlayerId == "P2") await response.Act("P2", new PassPriorityCommand());
                    await Check(response, card, scene);
                    continue;
                }
                if (scene == "copy" && card.CardCategoryName.EndsWith("装备", StringComparison.Ordinal))
                {
                    var animated = new Driver(Put(OriannaLegendEquipmentUnitTests.Position(), Field, card.CardNo, "P1", "BASE"));
                    await animated.Act("P2", new EndTurnCommand());
                    // The equipment can trigger before, or at the same time as, the legend.
                    await ReachAnimation(animated, beforeSelection: true);
                    if (animated.State.PendingCardChoice?.LegalObjectIds.Contains(Field) != true) continue;
                    await OriannaLegendEquipmentUnitTests.Select(animated, Field);
                    await OriannaLegendEquipmentUnitTests.Pay(animated);
                    await ReachAnimation(animated, beforeSelection: false);
                    // The imported main phase cleared both pools. Fund the host before enumerating its intents.
                    if (animated.State.PriorityPlayerId == null && animated.State.PendingRuleChoice == null)
                    {
                        string[] runes = ["RUNE-0", "RUNE-1", "RUNE-2", "RUNE-3", "RED", "GREEN"];
                        await animated.TapRunes("P1", runes[1..]);
                        await animated.Act("P1", new RecycleRuneCommand(runes[0], runes));
                    }
                    await Check(animated, card, scene);
                    continue;
                }
                if (scene == "copy" && !card.CardCategoryName.Contains("单位")) continue;
                var g = new Driver(Board(card, scene));
                if (scene == "copy")
                {
                    await g.Act("P1", new AssembleEquipmentCommand("GLASSES", Field, ["ASSEMBLE_YELLOW"]));
                    await g.Top();
                    if (g.State.PendingRuleChoice?.Request is not { } choice
                        || !choice.Options.Any(c => c.Id == "COPY:DONOR")) continue;
                    await g.Act("P1", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", ["COPY:DONOR"]));
                }
                await Check(g, card, scene);
            }
            catch (Exception e)
            {
                errors++;
                output.WriteLine($"ERROR {card.CardNo} {scene} {e}");
            }
        }
    }

    private static async Task ReachAnimation(Driver game, bool beforeSelection)
    {
        for (var step = 0; step < 12; step++)
        {
            if (beforeSelection && game.State.PendingCardChoice?.LegalObjectIds.Contains(Field) == true) return;
            if (Answers(game.PromptFor("P1"), game.State).FirstOrDefault() is { } answer)
                await game.Act("P1", answer);
            else if (game.State.PriorityPlayerId is { } player && game.State.StackItems.Count > 0)
                await game.Act(player, new PassPriorityCommand());
            else return;
        }
    }

    private static MatchState Board(OfficialCard card, string scene)
    {
        var zone = card.CardCategoryName;
        var s = Create(zone == "战场" ? card.CardNo : "OGN·296/298");
        if (scene == "copy")
        {
            s = Put(s, "GLASSES", "VEN·137", "P1", "BASE");
            s = Put(s, "DONOR", card.CardNo, "P1", "BASE");
            return Put(s, Field, "OGN·219/298", "P1", "BASE");
        }
        if (scene == "short")
            s = s with { RunePools = new Dictionary<string,RunePool>(s.RunePools) {
                ["P1"] = new(Math.Max(0, (card.Energy ?? 1)-1), card.ReturnEnergy ?? 0) } };
        if (scene == "alternative")
        {
            s = Put(s, "P1-RUNE-RED", "UNL-R01", "P1", "BASE");
            s = Put(s, "P1-RUNE-GREEN", "UNL-R02", "P1", "BASE");
            s = Put(s, "SPARE", "OGN·219/298", "P1", "HAND");
            s = Put(s, "DEAD", "OGN·219/298", "P1", "GRAVEYARD");
            s = Put(s, "GEAR", "SFD·064/221", "P1", "BASE");
        }
        if (scene == "shield")
        {
            s = Put(s, "VEX", "UNL-150/219", "P2", "BATTLEFIELD", "OTHER");
            s = RadUnitEffectTestFixture.Place(s, "ALLY", "P1", "BATTLEFIELD", "BF");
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
            else
            {
                var i = random.Next(n);
                if (i < limit) sample[i] = c;
            }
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
                    var same = cmd is ActivateAbilityCommand ability
                        && Listed(parent.PromptFor(player), parent.State).OfType<ActivateAbilityCommand>()
                            .Any(c => Key(c with { AbilityInstanceId = null }) == Key(ability));
                    output.WriteLine($"REVIEW {label} {player} {Wire(cmd)}{(same ? " instance-default" : "")}");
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
            output.WriteLine($"ERROR {label} {(reverse ? "reverse" : "offered")} {player} {Wire(cmd)} {e}");
        }
        return null;
    }

    private async Task Check(Driver game, OfficialCard card, string scene)
    {
        scenes++;
        var label = card.CardNo + " " + scene;
        if (card.CardCategoryName is "战场" or "传奇" && scene is "rich" or "alternative")
        {
            // A friendly move into an already controlled battlefield cannot open a conquest choice.
            var s = game.State;
            if (scene == "rich")
            {
                var conquer = new Driver(s with { CardObjects = new Dictionary<string, CardObjectState>(s.CardObjects)
                    { ["BF"] = s.CardObjects["BF"] with { ControllerId = null } } });
                if ((await conquer.TryAct("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF"))).Accepted)
                    await Choices(conquer, label + " MOVE_UNIT");
            }
            else
            {
                var hold = new Driver(RadUnitEffectTestFixture.Place(s, "ALLY", "P1", "BATTLEFIELD", "BF") with
                    { TurnPlayerId = "P2", ActivePlayerId = "P2" });
                await hold.Act("P2", new EndTurnCommand());
                await Choices(hold, label + " HOLD");
                var end = game.Fork();
                await end.Act("P1", new EndTurnCommand());
                await Choices(end, label + " END_TURN");
            }
        }
        var prompt = game.PromptFor("P1");
        var actions = Listed(prompt, game.State).DistinctBy(Key).ToArray();
        var listed = actions.Select(Key).ToHashSet();
        foreach (var group in actions.GroupBy(c => c.CmdType))
        {
            Driver? follow = null;
            foreach (var c in Sample(group, label + group.Key, false))
            {
                var accepted = await Submit(game, "P1", c, label, false);
                follow ??= accepted;
            }
            if (follow != null && (scene == "rich" || follow.State.PendingRuleChoice != null
                || follow.State.PendingPayment != null || follow.State.PendingCardChoice != null)) await Choices(follow, label + " " + group.Key);
        }
        foreach (var group in Reverse(game.State, card).DistinctBy(Key).Where(c => !listed.Contains(Key(c))).GroupBy(c => c.CmdType))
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
                var candidates = choices.Select(Key).ToHashSet();
                foreach (var cmd in Sample(ReverseAnswers(g.State, player).Where(c => !candidates.Contains(Key(c))), label + step, true))
                    await Submit(g, player, cmd, label + " step" + step, true);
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
            else if (g.State.FocusPlayerId is { } focus && g.PromptFor(focus).EnabledActions().Contains(CommandTypes.PassFocus))
                await g.Act(focus, new PassFocusCommand());
            else return;
        }
    }
}
