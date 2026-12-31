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
    public async Task ProbeFollowsTheDefendersDestructionReplacementAndItsCancel()
    {
        // 367–368. The defender decides about the Altar during the opponent's attack.
        var s = DeathObserverAuditTests.NoReplacement();
        var opened = await DestructionOrderTests.AltarBattle(s with
        {
            RunePools = new Dictionary<string, RunePool>(s.RunePools)
            {
                ["P2"] = new(4, 2, new Dictionary<string, int> { [RuneTrait.Blue] = 2 })
            }
        });
        var choice = Assert.IsType<RuleChoiceContinuation>(opened.State.PendingRuleChoice).Request;
        Assert.Equal("P2", choice.PlayerId);
        Assert.Equal("DESTRUCTION_REPLACEMENT", choice.Kind);
        var audit = new Walk(2);
        var hash = MatchStateHasher.Hash(opened.State);
        audit.Follow(opened, new DeclareBattleCommand("BF", ["A"], ["D"], ["COMBAT_ASSIGNMENT"]));
        Assert.True(audit.Passed, audit.Report());
        using var report = JsonDocument.Parse(audit.Report());
        Assert.True(report.RootElement.GetProperty("counts").GetProperty("cancel").GetInt32() > 0);
        Assert.Equal(hash, MatchStateHasher.Hash(opened.State));
        Assert.Contains("D", (await DestructionOrderTests.Select(opened.State, "DECLINE")).State.PlayerZones["P2"].Graveyard);
    }

    [Fact]
    public async Task ProbeFollowsThePowerAllocationBackToTheSameMenuWithoutSpending()
    {
        var s = Put(Create(), "SPELL", "OGN·268/298", "P1", "HAND");
        s = Put(s, "DRAGON", "OGN·142/298", "P2", "BATTLEFIELD", "OTHER");
        var wallet = new RunePool(1, 1, new Dictionary<string, int> { ["blue"] = 1, ["red"] = 1 });
        var game = new Driver(s with { RunePools = new Dictionary<string, RunePool>(s.RunePools) { ["P1"] = wallet } });
        var play = new PlayCardCommand("SPELL", "OGN·268/298", ["OTHER"]);
        var opened = await game.TryAct("P1", play);
        Assert.True(opened.Accepted, opened.ErrorMessage);
        var hash = MatchStateHasher.Hash(game.State);
        var audit = new Walk(1);
        audit.Follow(opened, play);
        Assert.True(audit.Passed, audit.Report());
        using var report = JsonDocument.Parse(audit.Report());
        Assert.True(report.RootElement.GetProperty("counts").GetProperty("cancel").GetInt32() > 0);
        Assert.Equal(hash, MatchStateHasher.Hash(game.State));

        for (int n = 0; n < 4 && game.State.PendingRuleChoice == null; n++)
            await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        var menu = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act("P1", new PayCostCommand(menu.Id, CoreRuleEngine.RuleChoiceWindow, ["SPEND_POWER:ALLOCATE"]));
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id,
            CoreRuleEngine.RuleChoiceWindow, ["CANCEL_INSTRUCTION_POWER_ALLOCATION"]));
        var returned = game.State.PendingRuleChoice!.Request;
        Assert.Equal(menu.Options.Select(c => c.Id), returned.Options.Select(c => c.Id));
        Assert.Equal(3, game.State.RunePools["P1"].TotalPower);
        await game.Act("P1", new PayCostCommand(returned.Id, CoreRuleEngine.RuleChoiceWindow, ["SPEND_POWER:1"]));
        Assert.Equal(2, game.State.RunePools["P1"].TotalPower);
        await game.Replay();
    }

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

    [Fact]
    public async Task LocationChoicesExcludeAllPreviousLocationsEvenWhenTheLastPickWasElsewhere()
    {
        var s = Put(Create(), "BF", "OGN·296/298", "P2", "BATTLEFIELD", "BF");
        s = Put(s, "DRAGON", "UNL-118/219", "P1", "HAND");
        s = Put(s, "A", "OGN·219/298", "P2", "BATTLEFIELD", "BF");
        s = Put(s, "B", "OGN·219/298", "P2", "BATTLEFIELD", "BF");
        s = Put(s, "C", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(s);
        await game.Act("P1", new PlayCardCommand("DRAGON", "UNL-118/219", []));
        var answers = Answers(game.PromptFor("P1"), game.State).OfType<ChooseCardsCommand>().ToArray();
        Assert.DoesNotContain(answers, a => a.ChosenObjectIds!.Contains("A") && a.ChosenObjectIds!.Contains("B"));
        Assert.Contains(answers, a => a.ChosenObjectIds!.Count == 0);
        var command = Assert.Single(answers, a => a.ChosenObjectIds!.SequenceEqual(new[] { "B", "ENEMY", "C" }));
        await game.Act("P1", command);
        await game.Top();
        Assert.Contains("A", game.State.PlayerZones["P2"].Battlefields);
        Assert.All(command.ChosenObjectIds!, id => Assert.Contains(id, game.State.PlayerZones["P2"].Graveyard));
        await game.Replay();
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
                    // A high-power enemy spell targeting our unit makes both price and protection counters relevant.
                    var defending = Put(Board(card, scene), "SPELL", "OGN·029/298", "P2", "HAND");
                    defending = RadUnitEffectTestFixture.Place(defending, "ALLY", "P1", "BATTLEFIELD", "BF");
                    var response = new Driver(defending with { TurnPlayerId = "P2", ActivePlayerId = "P2" });
                    await response.Act("P2", new PlayCardCommand("SPELL", "OGN·029/298", ["ALLY", "ALLY"]));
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
                var board = Board(card, scene);
                var g = new Driver(board);
                if (card.CardCategoryName.Contains("法术") && scene == "alternative")
                {
                    await g.Act("P1", new AssembleEquipmentCommand("GEAR", "ALLY", ["ASSEMBLE_BLUE"]));
                    await g.Top();
                }
                if (card.CardCategoryName.Contains("法术") && scene == "shield")
                {
                    g = new Driver(board with { TurnPlayerId = "P2", ActivePlayerId = "P2" });
                    await g.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF"));
                    if (g.State.FocusPlayerId == "P2") await g.Act("P2", new PassFocusCommand());
                }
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
        if (zone.Contains("法术") && scene == "rich")
        {
            s = Put(s, "SMALL", "OGN·010/298", "P1", "BATTLEFIELD", "BF");
            s = Put(s, "STRONG", "OGN·192/298", "P1", "BASE");
            s = Put(s, "GREEN-UNIT", "UNL-040/219", "P2", "BATTLEFIELD", "OTHER");
            s = Put(s, "ORANGE-UNIT", "OGN·142/298", "P2", "BASE");
            s = Put(s, "DEAD", "OGN·010/298", "P1", "GRAVEYARD");
        }
        if (zone.Contains("法术") && scene == "alternative")
        {
            s = Put(s, "THEIR-GEAR", "SFD·064/221", "P2", "BASE");
            s = Put(s, "DEFENDER", "OGN·010/298", "P2", "BATTLEFIELD", "OTHER");
        }
        if (zone is "战场" or "传奇" && scene == "rich")
        {
            s = Put(s, "FIRST-RUNE", "UNL-R03", "P1", "BASE");
            s = Put(s, "SECOND-RUNE", "UNL-R02", "P1", "BASE");
            s = Put(s, "EQUIPMENT", "SFD·064/221", "P1", "BASE");
            s = Put(s, "HELPER", "OGN·010/298", "P1", "BASE");
            s = Put(s, "FRIEND", "OGN·219/298", "P1", "BASE");
            s = Put(s, "RESERVE", "OGN·219/298", "P1", "HAND");
            s = Put(s, "ANOTHER", "OGN·010/298", "P1", "HAND");
            s = s with { PlayerExperience = new Dictionary<string, int>(s.PlayerExperience) { ["P1"] = 7 } };
        }
        if (zone == "战场")
        {
            // Use a plain unit or a passive legend as the source of a battlefield-granted activation.
            if (scene == "rich") return Put(s, Field, "OGN·255/298", "P1", "LEGEND");
            if (scene == "shield") return Put(s, Field, "OGN·219/298", "P1", "BATTLEFIELD", "BF");
            return s;
        }
        if (zone == "传奇")
        {
            s = Put(s, Field, card.CardNo, "P1", "LEGEND");
            if (scene == "rich" && card.CardEffect.Contains("提莫单位牌"))
                s = Put(s, "TEEMO", "OGN·121/298", "P1", "BASE");
            if (scene == "shield" && card.CardEffect.Contains("解除我的强化"))
                s = s with { CardObjects = new Dictionary<string, CardObjectState>(s.CardObjects) {
                    [Field] = s.CardObjects[Field] with { IsEmpowered = true },
                    ["ALLY"] = s.CardObjects["ALLY"] with { IsExhausted = true } } };
            return s;
        }
        if (zone == "符文") return Put(s, Field, card.CardNo, "P1", "BASE");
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
                var attack = new Driver(RadUnitEffectTestFixture.Place(s, "ALLY", "P1", "BATTLEFIELD", "BF")
                    with { TurnPlayerId = "P2", ActivePlayerId = "P2" });
                if ((await attack.TryAct("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF"))).Accepted)
                    await Choices(attack, label + " DEFEND");
                var ally = s.CardObjects["ALLY"];
                var boosted = s with { CardObjects = new Dictionary<string, CardObjectState>(s.CardObjects)
                    { ["ALLY"] = ally with { Power = ally.Power + 1, Tags = [..ally.Tags, CardObjectTags.Boon] } } };
                var conquer = new Driver(boosted with { CardObjects = new Dictionary<string, CardObjectState>(boosted.CardObjects)
                    { ["BF"] = s.CardObjects["BF"] with { ControllerId = null } } });
                if ((await conquer.TryAct("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF"))).Accepted)
                    await Choices(conquer, label + " MOVE_UNIT", endAfterConquest: true);

                // A spell can satisfy the legend's activation requirement before that spell resolves.
                if (card.CardCategoryName == "传奇")
                {
                    if (card.CardEffect.Contains("过量伤害"))
                    {
                        var overkill = new Driver(OfficialLegendConquestTests.CombatPosition(card.CardNo));
                        await overkill.Act("P1", new MoveUnitCommand("A", "BASE", "BATTLEFIELD:BF"));
                        await Choices(overkill, label + " OVERKILL");
                    }
                    var aimed = new Driver(Put(s, "AIM", "OGN·029/298", "P1", "HAND"));
                    await aimed.Act("P1", new PlayCardCommand("AIM", "OGN·029/298", ["ENEMY", "ENEMY"]));
                    await CheckIntents(aimed, card, label + " TARGET_TWICE");
                    var gear = new Driver(Put(s, "ARMOR", "SFD·064/221", "P1", "HAND"));
                    await gear.Act("P1", new PlayCardCommand("ARMOR", "SFD·064/221", ["ALLY"]));
                    await gear.Top();
                    await CheckIntents(gear, card, label + " ARMAMENT");
                }
                var removal = new Driver(Put(boosted, "REMOVE", "OGN·229/298", "P1", "HAND"));
                await removal.Act("P1", new PlayCardCommand("REMOVE", "OGN·229/298", ["ALLY"]));
                await Choices(removal, label + " DESTROY");
            }
            else
            {
                // These choices need the chosen champion in the graveyard or a standby play on the other turn.
                if (card.CardNo == "OGN·281/298")
                {
                    var tomb = new Driver(OfficialChosenChampionReturnTests.Position());
                    await tomb.Act("P1", new PassPriorityCommand());
                    await Choices(tomb, label + " CHAMPION");
                }
                if (card.CardNo == "RAD·153/167")
                {
                    var hidden = await RadFaceDownPlayLegendTests.Ready(card.CardNo);
                    await hidden.Act("P1", new PlayCardCommand("SHADOW", "OGN·057/298", ["HOST"]));
                    await Choices(hidden, label + " STANDBY");
                }
                var occupied = Put(s, "HOST", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
                foreach (var play in new PlayCardCommand[] {
                    new("PROBE", "OGN·048/298", []), new("PROBE", "OGN·104/298", ["HOST"]),
                    new("PROBE", "SFD·094/221", [], Destination: "BATTLEFIELD:BF"),
                    new("PROBE", "RAD·156/167", [], Destination: "BATTLEFIELD:BF"),
                    new("PROBE", "OGN·050/298", ["ENEMY"]), new("PROBE", "SFD·097/221", ["ALLY"]) })
                {
                    var probe = new Driver(Put(occupied, "PROBE", play.CardNo, "P1", "HAND"));
                    if ((await probe.TryAct("P1", play)).Accepted)
                        await Choices(probe, label + " " + play.CardNo);
                }
                var recycle = game.Fork();
                if ((await recycle.TryAct("P1", new RecycleRuneCommand("P1-RUNE-RED"))).Accepted)
                    await Choices(recycle, label + " RECYCLE");
                var hold = new Driver(RadUnitEffectTestFixture.Place(s, "ALLY", "P1", "BATTLEFIELD", "BF") with
                    { TurnPlayerId = "P2", ActivePlayerId = "P2" });
                await hold.Act("P2", new EndTurnCommand());
                await Choices(hold, label + " HOLD");
                var end = game.Fork();
                await end.Act("P1", new EndTurnCommand());
                await Choices(end, label + " END_TURN");
            }
        }
        await CheckIntents(game, card, label, scene == "rich");
    }

    [Fact]
    public async Task RisingDragonKickCanMoveAnEnemyToTheBattlefieldOfItsStunTarget()
    {
        var state = Put(Create(), Hand, "UNL-038/219", "P1", "HAND");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "BF");
        state = Put(state, "SECOND", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state with { PlayerExperience = new Dictionary<string, int> { ["P1"] = 6, ["P2"] = 0 } });
        var prompt = game.PromptFor("P1");
        var play = Assert.Single(prompt.Candidates!, c => c.Enabled && c.Action == CommandTypes.PlayCard);
        var row = Assert.Single(Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(
            play.Metadata!["sourceRequirements"]));
        Assert.Equal(0, row["movementTargetIndex"]);

        var kick = Assert.Single(Listed(prompt, game.State).OfType<PlayCardCommand>(), p =>
            p.TargetObjectIds.SequenceEqual(["ENEMY", "SECOND"]) && p.Destination == "BATTLEFIELD:OTHER");
        await game.Act("P1", kick);
        await game.Top();
        Assert.Equal("OTHER", game.State.ObjectLocations["ENEMY"].BattlefieldObjectId);
        Assert.DoesNotContain("STUNNED", game.State.CardObjects["ENEMY"].UntilEndOfTurnEffects);
        Assert.Equal(0, game.State.CardObjects["SECOND"].MovementCountThisTurn);
        Assert.Contains("STUNNED", game.State.CardObjects["SECOND"].UntilEndOfTurnEffects);
        await game.Replay();
    }

    [Fact]
    public async Task ATargetAboveTheMightLimitRequiresTheOfferedExperienceChoice()
    {
        var s = Put(Create(), Hand, "UNL-140/219", "P1", "HAND");
        s = Put(s, "LARGE", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        s = Put(s, "SMALL", "OGN·010/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(s with { PlayerExperience = new Dictionary<string, int> { ["P1"] = 5 } });
        var plays = Listed(game.PromptFor("P1"), game.State).OfType<PlayCardCommand>()
            .Where(p => p.SourceObjectId == Hand).ToArray();
        Assert.Contains(plays, p => p.TargetObjectIds.Single() == "SMALL" && p.OptionalCosts!.Count == 0);
        Assert.Contains(plays, p => p.TargetObjectIds.Single() == "SMALL" && p.OptionalCosts!.Contains("SPEND_EXPERIENCE:5"));
        var paid = Assert.Single(plays, p => p.TargetObjectIds.Single() == "LARGE");
        Assert.Equal("SPEND_EXPERIENCE:5", Assert.Single(paid.OptionalCosts!));
        await game.Act("P1", paid);
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        await game.Top();
        Assert.Contains("LARGE", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    private async Task CheckIntents(Driver game, OfficialCard card, string label, bool followStack = false)
    {
        var prompt = game.PromptFor("P1");
        var actions = Listed(prompt, game.State).DistinctBy(Key).ToArray();
        var listed = actions.Select(Key).ToHashSet();
        foreach (var group in actions.Where(c => card.CardCategoryName != "战场" || c is not MoveUnitCommand).GroupBy(c => c.CmdType))
        {
            Driver? follow = null;
            foreach (var c in Sample(group, label + group.Key, false))
            {
                var accepted = await Submit(game, "P1", c, label, false);
                follow ??= accepted;
            }
            if (follow != null && (followStack || follow.State.PendingRuleChoice != null
                || follow.State.PendingPayment != null || follow.State.PendingCardChoice != null)) await Choices(follow, label + " " + group.Key);
        }
        foreach (var group in Reverse(game.State, card).DistinctBy(Key).Where(c => !listed.Contains(Key(c))).GroupBy(c => c.CmdType))
            foreach (var c in Sample(group, label + group.Key, true))
                await Submit(game, "P1", c, label, true);
    }

    private async Task Choices(Driver g, string label, bool endAfterConquest = false)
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
            else if (g.State.PriorityPlayerId is { } p
                && g.PromptFor(p).EnabledActions().Contains(CommandTypes.PassPriority))
                await g.Act(p, new PassPriorityCommand());
            else if (g.State.FocusPlayerId is { } focus && g.PromptFor(focus).EnabledActions().Contains(CommandTypes.PassFocus))
                await g.Act(focus, new PassFocusCommand());
            else if (g.State.BattleState is { IsActive: true } battle)
            {
                var prompts = new[] { g.PromptFor("P1"), g.PromptFor("P2") };
                if (prompts.FirstOrDefault(a => a.EnabledActions().Contains(CommandTypes.DeclareBattle)) is { } declaration)
                    await g.Act(declaration.PlayerId, new DeclareBattleCommand(battle.BattlefieldObjectId!,
                        battle.AttackerObjectIds, battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
                else if (prompts.FirstOrDefault(a => a.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } assignment)
                    await g.Act(assignment.PlayerId, new AssignCombatDamageCommand(battle.BattleId!, battle.BattlefieldObjectId!,
                        CombatTestDriver.Assignments(assignment)));
                else return;
            }
            else if (endAfterConquest && g.State.TurnPlayerId == "P1"
                && g.PromptFor("P1").EnabledActions().Contains(CommandTypes.EndTurn))
                await g.Act("P1", new EndTurnCommand());
            else return;
        }
    }
}
