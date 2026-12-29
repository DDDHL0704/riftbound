using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BloodAltarOpeningTests
{
    [Theory]
    [InlineData("UNL-206/219", true)]
    [InlineData("UNL-206/219", false)]
    [InlineData("OGN·297/298", false)]
    public async Task BattleDestructionOffersRecallOnlyAtTheAltar(string fieldCard, bool pay)
    {
        const string altar = "UNL-206/219", sentinel = "OGN·096/298";
        var game = await BattlefieldOpening.Start($"blood-altar-opening-{fieldCard}-{pay}", "OGN·294/298", fieldCard,
            p1MainCards: [sentinel, sentinel, sentinel]);
        var field = game.Battlefield("P2", fieldCard);
        for (var round = 0; round < 34 && (FindSentinel() is null || Runes().Count < 5); round++)
            await game.Round();
        var dyingUnit = Assert.IsType<string>(FindSentinel());
        var play = new PlayCardCommand(dyingUnit, sentinel, [], Destination: "BASE",
            OptionalCosts: Runes().Take(2).Select(rune => "TAP_RUNE:" + rune.Id).ToArray());
        Assert.True((await game.Quote("P1", play)).CanPay);
        await game.Act("P1", play);
        await game.PassResponses();

        await game.Act("P1", new EndTurnCommand());
        var defender = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(defender, field, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        Assert.Equal("P2", game.State.BattlefieldStates[field].ControllerId);

        var recycle = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.RecycleRune);
        foreach (var rune in recycle.Sources!.Take(3))
            await game.Act("P1", new RecycleRuneCommand(rune.Id));
        Assert.Equal(3, game.State.RunePools["P1"].TotalPower);
        await game.Act("P1", new MoveUnitCommand(dyingUnit, "BASE", $"BATTLEFIELD:{field}", []));
        var offeredRecall = false;
        var eventCount = game.Events.Count();
        for (var step = 0; game.State.BattleState.IsActive || game.State.PendingRuleChoice is not null; step++)
        {
            Assert.InRange(step, 0, 16);
            var prompts = game.State.Seats.Keys.Select(game.PromptFor).ToArray();
            if (game.State.PendingRuleChoice is { Request: var choice })
            {
                Assert.Equal("DESTRUCTION_REPLACEMENT", choice.Kind);
                var option = choice.Options.SingleOrDefault(candidate => candidate.Id == $"ALTAR:{dyingUnit}:{field}");
                if (option is not null)
                {
                    Assert.Equal("P1", choice.PlayerId);
                    Assert.Equal(3, game.State.RunePools["P1"].TotalPower);
                    offeredRecall = true;
                    if (pay)
                        await game.RestoreFromJournal();
                }
                await game.Act(choice.PlayerId, new PayCostCommand(choice.Id, "RULE_REPLACEMENT",
                    [pay && option is not null ? option.Id : "DECLINE"]));
            }
            else if (prompts.SingleOrDefault(prompt => prompt.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } assignment)
            {
                await game.Act(assignment.PlayerId, new AssignCombatDamageCommand(game.State.BattleState.BattleId!, field,
                    CombatTestDriver.Assignments(assignment)));
            }
            else if (game.State.PriorityPlayerId is { } priority)
                await game.Act(priority, new PassPriorityCommand());
            else if (game.State.FocusPlayerId is { } focus)
                await game.Act(focus, new PassFocusCommand());
            else
            {
                var declaration = Assert.Single(prompts, prompt => prompt.EnabledActions().Contains(CommandTypes.DeclareBattle));
                var battle = game.State.BattleState;
                await game.Act(declaration.PlayerId, new DeclareBattleCommand(field, battle.AttackerObjectIds,
                    battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
            }
        }
        await game.PassResponses();
        Assert.Equal(fieldCard == altar, offeredRecall);
        var recall = game.Events.Skip(eventCount).Where(evt => evt.Kind == "UNIT_RECALLED_TO_BASE").ToArray();
        if (pay)
        {
            Assert.Single(recall);
            Assert.Contains(dyingUnit, game.State.PlayerZones["P1"].Base);
            Assert.True(game.State.CardObjects[dyingUnit].IsExhausted);
            Assert.Equal(0, game.State.CardObjects[dyingUnit].Damage);
            Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        }
        else
        {
            Assert.Empty(recall);
            Assert.Contains(dyingUnit, game.State.PlayerZones["P1"].Graveyard);
            Assert.Equal(3, game.State.RunePools["P1"].TotalPower);
        }

        await game.ReplayWithColdRestarts();

        string? FindSentinel() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id =>
            game.State.CardObjects[id].CardNo == sentinel);
        IReadOnlyList<ActionPromptChoiceDto> Runes() => game.PromptFor("P1").Candidates!
            .SingleOrDefault(c => c.Enabled && c.Action == CommandTypes.TapRune)?.Sources ?? [];
    }
}
