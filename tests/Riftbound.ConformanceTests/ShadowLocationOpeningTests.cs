using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ShadowLocationOpeningTests
{
    [Theory]
    [InlineData("BASE")]
    [InlineData("OTHER_BATTLEFIELD")]
    [InlineData("SAME_BATTLEFIELD")]
    public async Task ShadowEntersReadyAtBattlefieldsAndOnlyTargetsTheAttackerHere(string location)
    {
        const string shadowCard = "UNL-194/219", defenderCard = "OGN·052/298", attackerCard = "OGN·175/298";
        const string homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        const string ability = P4ActivatedAbilityCatalog.ShadowStunAbilityId;
        var game = await BattlefieldOpening.Start($"shadow-location-{location}", homeCard, awayCard,
            p1Roles: ("UNL-232/219", "UNL-055/219"),
            p1MainCards: [shadowCard, shadowCard, shadowCard, defenderCard, defenderCard, defenderCard],
            p2Roles: ("UNL-232/219", "UNL-055/219"),
            p2MainCards: [attackerCard, attackerCard, attackerCard]);
        for (var round = 0; round < 28 && (Hand("P1", shadowCard) is null || Hand("P1", defenderCard) is null
            || Hand("P2", attackerCard) is null || ReadyRunes("P1").Length < 5 || ReadyRunes("P2").Length < 3); round++)
            await game.Round();

        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        var defender = await PlayUnit("P1", defenderCard, 2, "BASE");
        await game.Act("P1", new EndTurnCommand());
        var attacker = await PlayUnit("P2", attackerCard, 3, "BASE");
        await game.Act("P2", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(defender, home);
        if (location == "OTHER_BATTLEFIELD")
        {
            var secondDefender = Hand("P1", defenderCard) is not null
                ? await PlayUnit("P1", defenderCard, 2, "BASE")
                : await game.PlayUnitToBase();
            await RoundAndDeclineLegendDraw();
            await game.MoveToUncontrolledBattlefield(secondDefender, away);
        }

        var sourceField = location == "SAME_BATTLEFIELD" ? home : location == "OTHER_BATTLEFIELD" ? away : null;
        var shadow = await PlayUnit("P1", shadowCard, 3, sourceField is null ? "BASE" : $"BATTLEFIELD:{sourceField}");
        Assert.Equal(sourceField, game.State.ObjectLocations[shadow].BattlefieldObjectId);
        Assert.Equal(sourceField is null, game.State.CardObjects[shadow].IsExhausted);

        if (sourceField is null)
            await RoundAndDeclineLegendDraw();
        Assert.False(game.State.CardObjects[shadow].IsExhausted);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand(attacker, "BASE", $"BATTLEFIELD:{home}"));
        await game.PassResponses();
        Assert.Equal(home, game.State.BattleState.BattlefieldObjectId);
        Assert.True(game.State.CardObjects[attacker].IsAttacking);
        await game.Act("P2", new PassFocusCommand());
        Assert.Equal("P1", game.State.FocusPlayerId);
        await game.Act("P1", new TapRuneCommand(ReadyRunes("P1")[0]));

        var candidate = game.PromptFor("P1").Candidates!.SingleOrDefault(option => option.Action == CommandTypes.ActivateAbility);
        var requirements = candidate?.Metadata?.GetValueOrDefault("sourceRequirements")
            as IEnumerable<IReadOnlyDictionary<string, object?>>;
        var requirement = requirements?.SingleOrDefault(entry => Equals(entry["sourceObjectId"], shadow)
            && Equals(entry["abilityId"], ability));
        if (sourceField == home)
        {
            Assert.NotNull(requirement);
            var choices = Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>>(
                requirement["targetChoicesByIndex"]);
            Assert.Equal(attacker, Assert.Single(choices["0"]).Id);
            var payments = Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(requirement["paymentResourceChoices"]);
            var recycle = payments.First(choice => choice.Id.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal));
            await game.Act("P1", new ActivateAbilityCommand(shadow, ability, [attacker], [recycle.Id]));
            Assert.True(game.State.CardObjects[shadow].IsExhausted);
            Assert.DoesNotContain("STUNNED", game.State.CardObjects[attacker].UntilEndOfTurnEffects);
            await game.PassResponses();
            Assert.Contains("STUNNED", game.State.CardObjects[attacker].UntilEndOfTurnEffects);
        }
        else
            Assert.Null(requirement);

        await game.Replay();

        async Task RoundAndDeclineLegendDraw()
        {
            await game.Round();
            // Shadow requires Vex's legend. Decline its optional draw before continuing the setup.
            while (game.State.PendingCardChoice is { EffectKind: "HOLD_VEX" } choice)
            {
                await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
                await game.PassResponses();
            }
        }

        string? Hand(string player, string card) => game.State.PlayerZones[player].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == card);

        string[] ReadyRunes(string player) => game.State.PlayerZones[player].Base
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
                && !game.State.CardObjects[id].IsExhausted).ToArray();

        async Task<string> PlayUnit(string player, string card, int mana, string destination)
        {
            var id = Assert.IsType<string>(Hand(player, card));
            var command = new PlayCardCommand(id, card, [], Destination: destination,
                OptionalCosts: ReadyRunes(player).Take(mana).Select(rune => $"TAP_RUNE:{rune}").ToArray());
            var quote = await game.Quote(player, command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act(player, command);
            await game.PassResponses();
            return id;
        }
    }
}
