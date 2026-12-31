using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class LateFirstSkillOpeningTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArenaActivationLeavesTheFirstRealConquestAvailable(bool holdArena)
    {
        const string lucian = "SFD·113/221", arena = "OGN·286/298", other = "OGN·276/298", ready = "UNL-009/219";
        var game = await Game.Start("arena-first", arena, other, p1Roles: ("SFD·183/221", lucian),
            p1MainCards: [ready, ready, ready], seed: Game.EarlyDrawSeed);
        await game.Round();
        var unit = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        await game.Act("P1", new PlayCardCommand(unit, lucian, [], Destination: "BASE", OptionalCosts: Pay(3)));
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, game.Battlefield("P1", arena));
        await game.PassResponses();
        Assert.False(game.State.CardObjects[unit].IsExhausted);
        var source = new ObjectBinding(unit, game.State.CardObjects[unit].ObjectGeneration);
        if (holdArena)
        {
            await game.Round();
            Assert.Equal("ACTIVATE_CONQUEST", Assert.Single(game.State.StackItems).HeldContext!.Kind);
            await game.Act("P1", new PassPriorityCommand());
            await game.Act("P2", new PassPriorityCommand());
            Assert.Equal(unit, Assert.Single(game.State.StackItems).SourceObjectId);
            Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith("FIRST_CONQUEST_SKILL:"));
            await game.PassResponses();
        }
        Assert.Equal(!holdArena, game.State.BattlefieldConquests?.Units?.Contains(source) == true);
        await game.RestoreFromJournal();
        await game.Act("P1", new MoveUnitCommand(unit, "BATTLEFIELD", "BASE"));
        var spell = game.State.PlayerZones["P1"].Hand.First(id => game.State.CardObjects[id].CardNo == ready);
        await game.Act("P1", new PlayCardCommand(spell, ready, [unit], OptionalCosts: Pay(2)));
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(unit, game.Battlefield("P2", other));
        await game.PassResponses();
        Assert.Contains(source, game.State.BattlefieldConquests!.Units!);
        Assert.Equal(!holdArena, game.State.CardObjects[unit].IsExhausted);
        Assert.Single(game.State.UntilEndOfTurnEffects, e => e.StartsWith("FIRST_CONQUEST_SKILL:"));
        await game.Replay();

        string[] Pay(int mana) => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard))
            .Take(mana).Select(c => $"TAP_RUNE:{c.ObjectId}").ToArray();
    }

    [Theory]
    [InlineData("SFD·148/221", false)]
    [InlineData("SFD·148a/221", true)]
    [InlineData("SFD·113/221", false)]
    [InlineData("SFD·113a/221", true)]
    public async Task FirstWinAndConquestBelongToTheUnitBeforeItCopiesTheSkill(string face, bool nextTurn)
    {
        const string sergeant = "OGN·219/298", glasses = "VEN·137", poro = "OGN·210/298";
        var draven = face.StartsWith("SFD·148", StringComparison.Ordinal);
        var ready = draven ? "OGN·173/298" : "OGN·132/298";
        // First four playsets for P1 and two defending Poros by round six.
        var game = await Game.Start("late-first", "OGN·297/298", "OGN·276/298",
            p1Roles: draven ? ("VEN·155", "VEN·113") : ("SFD·205/221", "SFD·110/221"),
            p1MainCards: [sergeant, sergeant, sergeant, face, face, face, glasses, glasses, glasses, ready, ready, ready],
            p2Roles: ("RAD·151/167", "RAD·138/167"), p2MainCards: [poro, poro, poro],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(), seed: 193794);
        for (var i = 0; i < 5; i++) await game.Round();
        var first = game.Battlefield("P1", "OGN·297/298");
        var second = game.Battlefield("P2", "OGN·276/298");
        var original = await Play("P1", face, draven ? 6 : 3, draven ? RuneTrait.Purple : null);
        var host = await Play("P1", sergeant, 4);
        var unit = new ObjectBinding(host, game.State.CardObjects[host].ObjectGeneration);
        await game.Act("P1", new EndTurnCommand());
        var a = await Play("P2", poro, 2);
        var b = await Play("P2", poro, 2);
        await game.Act("P2", new EndTurnCommand());
        var gear = await Play("P1", glasses, 4);
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(a, first, "P2");
        await game.MoveToUncontrolledBattlefield(b, second, "P2");
        await game.Act("P2", new EndTurnCommand());

        await Win("BASE", first, a);
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        Assert.Contains(unit, game.State.BattleWinnersThisTurn!);
        Assert.Contains(unit, game.State.BattlefieldConquests!.Units!);
        if (draven)
            await Play("P1", ready, 2, RuneTrait.Purple, host, "BASE:P1");
        else
            await Play("P1", ready, 3, target: host); // Hills gives the Sergeant Roaming.
        await game.PassResponses();
        Assert.False(game.State.CardObjects[host].IsExhausted);

        var yellow = Runes("P1").First(r => r.Tags.Contains($"COLOR:{RuneTrait.Yellow}"));
        await game.Act("P1", new TapRuneCommand(Runes("P1").First(r => r != yellow).ObjectId));
        await game.Act("P1", new RecycleRuneCommand(yellow.ObjectId));
        await game.Act("P1", new AssembleEquipmentCommand(gear, host, ["ASSEMBLE_YELLOW"]));
        while (game.State.PriorityPlayerId is { } player) await game.Act(player, new PassPriorityCommand());
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("ATTACHMENT_COPY_SELECTION", choice.Request.Kind);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["COPY:" + original]));
        Assert.Equal(face, game.State.CardObjects[host].CardNo);
        Assert.Equal(unit.Generation, game.State.CardObjects[host].ObjectGeneration);
        if (nextTurn) await game.Round();
        await game.RestoreFromJournal();
        Assert.Equal(!nextTurn, game.State.BattleWinnersThisTurn?.Contains(unit) == true);
        var score = game.State.PlayerScores["P1"];
        await Win(draven ? "BASE" : $"BATTLEFIELD:{first}", second, b);
        Assert.Equal(score + (draven && nextTurn ? 2 : 1), game.State.PlayerScores["P1"]);
        Assert.Equal(!draven && nextTurn, !game.State.CardObjects[host].IsExhausted);
        await game.Replay();

        CardObjectState[] Runes(string player) => game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task<string> Play(string player, string no, int mana, string? trait = null, string? target = null,
            string destination = "BASE")
        {
            var id = game.State.PlayerZones[player].Hand.First(id => game.State.CardObjects[id].CardNo == no);
            var runes = Runes(player);
            var power = trait is null ? null : runes.First(r => r.Tags.Contains($"COLOR:{trait}"));
            var costs = runes.Where(r => r != power).Take(mana).Select(r => $"TAP_RUNE:{r.ObjectId}").ToList();
            if (power is not null) costs.Add($"RECYCLE_RUNE:{power.ObjectId}");
            await game.Act(player, new PlayCardCommand(id, no, target is null ? [] : [target],
                Destination: destination, OptionalCosts: costs.ToArray()));
            return id;
        }

        async Task Win(string from, string field, string defender)
        {
            await game.Act("P1", new MoveUnitCommand(host, from, $"BATTLEFIELD:{field}",
                from == "BASE" ? [] : ["ROAM"]));
            while (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
            var battle = game.State.BattleState;
            await game.Act("P1", new DeclareBattleCommand(field, battle.AttackerObjectIds, battle.DefenderObjectIds,
                ["COMBAT_ASSIGNMENT"]));
            while (game.State.Seats.Keys.Select(game.PromptFor)
                .SingleOrDefault(p => p.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } prompt)
                await game.Act(prompt.PlayerId, new AssignCombatDamageCommand(battle.BattleId!, field,
                    CombatTestDriver.Assignments(prompt)));
            await game.PassResponses();
            Assert.Contains(defender, game.State.PlayerZones["P2"].Graveyard);
            Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        }
    }
}
