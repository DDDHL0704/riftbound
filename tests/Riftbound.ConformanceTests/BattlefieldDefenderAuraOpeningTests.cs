using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldDefenderAuraOpeningTests
{
    [Theory]
    [InlineData("UNL-208/219", true, 4)]
    [InlineData("OGN·276/298", true, 3)]
    [InlineData("UNL-210/219", true, 3)]
    [InlineData("UNL-210/219", false, 1)]
    public async Task LocalDefenderAurasChangeTheDamageAvailableInCombat(string fieldCard, bool allyHere, int damage)
    {
        const string jumper = "SFD·010/221", fairyMother = "OGN·106/298", sentinel = "OGN·096/298";
        var testsEphemeral = fieldCard != "UNL-210/219";
        var secondCard = testsEphemeral ? fairyMother : sentinel;
        var game = await BattlefieldOpening.Start($"defender-aura-{fieldCard}-{allyHere}", fieldCard, "OGN·294/298",
            p1MainCards: [jumper, jumper, jumper, secondCard, secondCard, secondCard],
            // Keep seed 7's first two P2 draws for the attacker. P1 draws both defenders by card five.
            seed: 30539);
        var field = game.Battlefield("P1", fieldCard);
        for (var round = 0; round < 34 && (Hand(jumper).Length == 0 || Hand(secondCard).Length == 0 || Runes().Length < 8); round++)
            await game.Round();

        var anchor = Assert.IsType<string>(Hand(jumper).FirstOrDefault());
        var second = Assert.IsType<string>(Hand(secondCard).FirstOrDefault());
        await Play(anchor, "BASE", 3);
        await game.Act("P1", new EndTurnCommand());
        var attacker = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(anchor, field);
        await game.PassResponses();
        var defender = anchor;
        if (testsEphemeral)
        {
            await Play(second, $"BATTLEFIELD:{field}", 4, power: true);
            defender = Assert.Single(game.State.CardObjects.Values, card => card.ControllerId == "P1"
                && card.TokenFactoryCardNo is not null && card.Tags.Contains(CardObjectTags.UnitCard)).ObjectId;
            Assert.Equal(field, game.State.ObjectLocations[defender].BattlefieldObjectId);
            Assert.Equal(fieldCard == "UNL-208/219", game.State.ContinuousEffects.Any(effect => effect.SourceObjectId == field
                && effect.TargetObjectId == defender && effect.Layer == ContinuousEffectLayers.RuleText));
        }
        else
            await Play(second, allyHere ? $"BATTLEFIELD:{field}" : "BASE", 2);

        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand(attacker, "BASE", $"BATTLEFIELD:{field}", []));
        for (var step = 0; game.State.BattleState.IsActive; step++)
        {
            Assert.InRange(step, 0, 12);
            var prompts = game.State.Seats.Keys.Select(game.PromptFor).ToArray();
            if (prompts.SingleOrDefault(p => p.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } assignment)
            {
                if (assignment.PlayerId == "P1")
                {
                    var pool = JsonSerializer.SerializeToElement(assignment.View!.Metadata).GetProperty("assignableDamagePool");
                    Assert.Equal(damage, pool.GetProperty(defender).GetInt32());
                }
                await game.Act(assignment.PlayerId, new AssignCombatDamageCommand(game.State.BattleState.BattleId!, field,
                    CombatTestDriver.Assignments(assignment)));
            }
            else if (game.State.PriorityPlayerId is { } priority)
                await game.Act(priority, new PassPriorityCommand());
            else if (game.State.FocusPlayerId is { } focus)
                await game.Act(focus, new PassFocusCommand());
            else
            {
                var declaration = Assert.Single(prompts, p => p.EnabledActions().Contains(CommandTypes.DeclareBattle));
                var battle = game.State.BattleState;
                await game.Act(declaration.PlayerId, new DeclareBattleCommand(field, battle.AttackerObjectIds,
                    battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
            }
        }

        Assert.Equal(damage, game.Events.Where(e => e.Kind == "DAMAGE_APPLIED" && e.Payload.ContainsKey("combatRole")
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), defender)).Sum(e => Assert.IsType<int>(e.Payload["damage"])));
        await game.ReplayWithColdRestarts();

        string[] Hand(string cardNo) => game.State.PlayerZones["P1"].Hand.Where(id =>
            game.State.CardObjects[id].CardNo == cardNo).ToArray();

        CardObjectState[] Runes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(string id, string destination, int mana, bool power = false)
        {
            var runes = Runes();
            var blue = power ? runes.First(rune => rune.Tags.Contains("COLOR:blue", StringComparer.OrdinalIgnoreCase)).ObjectId : null;
            var taps = runes.Where(rune => !rune.IsExhausted && rune.ObjectId != blue)
                .Take(mana).Select(rune => "TAP_RUNE:" + rune.ObjectId);
            string[] costs = blue is null ? [..taps] : [..taps, "RECYCLE_RUNE:" + blue];
            var play = new PlayCardCommand(id, game.State.CardObjects[id].CardNo!, [], OptionalCosts: costs, Destination: destination);
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
            await game.PassResponses();
        }
    }
}
