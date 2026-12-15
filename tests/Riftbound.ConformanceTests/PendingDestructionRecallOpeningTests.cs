using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class PendingDestructionRecallOpeningTests
{
    private const string Weapon = "OGN·023/298";
    private const string Highlander = "OGS·020/024";
    private const string Retreat = "UNL-175/219";
    private const string Rearguard = "OGN·010/298";
    private const string Poro = "OGN·052/298";
    private const string Revenge = "OGN·229/298";
    private const string Home = "OGN·276/298";
    private const string Away = "OGN·294/298";

    [Theory]
    [InlineData(Highlander, false)]
    [InlineData(Highlander, true)]
    [InlineData(Retreat, false)]
    [InlineData(Retreat, true)]
    public async Task ReactionProtectsTheChosenUnitInBaseOrOnTheBattlefield(string card, bool atBattlefield)
    {
        var roles = card == Highlander ? ("UNL-191/219", "UNL-113/219") : ("OGN·253/298", "OGN·243/298");
        var unit = card == Highlander ? Poro : Rearguard;
        var game = await BattlefieldOpening.Start($"reaction-recall-{card}-{atBattlefield}", Home, Away,
            p1Roles: roles, p1MainCards: [card, card, card, unit, unit, unit],
            p2Roles: ("OGN·265/298", "OGN·117/298"), p2MainCards: [Revenge, Revenge, Revenge]);
        for (var round = 0; round < 30 && (InHand(game, "P1", card) is null || InHand(game, "P1", unit) is null
            || InHand(game, "P2", Revenge) is null || Runes(game, "P1").Length < 7 || Runes(game, "P2").Length < 7
            || Runes(game, "P2").Count(rune => rune.Tags.Contains("COLOR:yellow")) < 2); round++)
            await game.Round();

        var target = Assert.IsType<string>(InHand(game, "P1", unit));
        await Play(game, "P1", new PlayCardCommand(target, unit, [], Destination: "BASE"));
        await game.PassResponses();
        await game.Round();
        await PlaceTarget(game, target, atBattlefield);
        var generation = game.State.CardObjects[target].ObjectGeneration;
        await game.Act("P1", new EndTurnCommand());

        var attack = Assert.IsType<string>(InHand(game, "P2", Revenge));
        await Play(game, "P2", new PlayCardCommand(attack, Revenge, [target]));
        await game.Act("P2", new PassPriorityCommand());
        var reaction = Assert.IsType<string>(InHand(game, "P1", card));
        await Play(game, "P1", new PlayCardCommand(reaction, card, [target]));
        await game.PassResponses();

        AssertRecalled(game, target, generation);
        Assert.Contains(reaction, game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWeaponInBaseCanProtectAFriendlyUnitAtEitherLocation(bool atBattlefield)
    {
        var game = await BattlefieldOpening.Start($"weapon-recall-{atBattlefield}", Home, Away,
            p1Roles: ("OGN·253/298", "OGN·243/298"),
            p1MainCards: [Weapon, Weapon, Weapon, Rearguard, Rearguard, Rearguard, Revenge, Revenge, Revenge]);
        for (var round = 0; round < 30 && (InHand(game, "P1", Weapon) is null || InHand(game, "P1", Revenge) is null
            || InHand(game, "P1", Rearguard) is null || Runes(game, "P1").Length < 7
            || Runes(game, "P1").Count(rune => rune.Tags.Contains("COLOR:yellow")) < 2); round++)
            await game.Round();

        var target = Assert.IsType<string>(InHand(game, "P1", Rearguard));
        var gear = Assert.IsType<string>(InHand(game, "P1", Weapon));
        await Play(game, "P1", new PlayCardCommand(target, Rearguard, [], Destination: "BASE"));
        await game.PassResponses();
        await Play(game, "P1", new PlayCardCommand(gear, Weapon, []));
        await game.PassResponses();
        await game.Round();
        await PlaceTarget(game, target, atBattlefield);
        var generation = game.State.CardObjects[target].ObjectGeneration;
        Assert.Contains(gear, game.State.PlayerZones["P1"].Base);

        var destroy = Assert.IsType<string>(InHand(game, "P1", Revenge));
        var discard = game.State.PlayerZones["P1"].Hand.First(id => id != destroy);
        var ability = P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId;
        await game.Act("P1", new ActivateAbilityCommand(gear, ability, [target], [$"DISCARD_HAND_CARD:{discard}"]));
        Assert.True(game.State.CardObjects[gear].IsExhausted);
        Assert.Contains(discard, game.State.PlayerZones["P1"].Graveyard);
        await game.PassResponses();

        var red = Runes(game, "P1").First(rune => rune.Tags.Contains("COLOR:red"));
        await game.Act("P1", new RecycleRuneCommand(red.ObjectId));
        await Play(game, "P1", new PlayCardCommand(destroy, Revenge, [target]));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PassPriorityCommand());
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        var pay = Assert.Single(choice.Options, option => option.Id.StartsWith($"PAID_RECALL:{target}:", StringComparison.Ordinal)
            && !option.Id.Contains(":RUNE:", StringComparison.Ordinal));
        await game.Act("P1", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [pay.Id]), verifyColdRetry: true);

        AssertRecalled(game, target, generation);
        Assert.Contains(game.Events, evt => evt.Kind == "COST_PAID"
            && Equals(evt.Payload.GetValueOrDefault("reason"), "PAID_RECALL") && Equals(evt.Payload.GetValueOrDefault("power"), 1));
        await game.Replay();
    }

    private static async Task PlaceTarget(BattlefieldOpening game, string target, bool atBattlefield)
    {
        var battlefield = atBattlefield ? game.Battlefield("P1", Home) : null;
        if (battlefield is not null)
        {
            await game.MoveToUncontrolledBattlefield(target, battlefield);
            await game.PassResponses();
        }
        Assert.Equal(battlefield, game.State.ObjectLocations[target].BattlefieldObjectId);
    }

    private static void AssertRecalled(BattlefieldOpening game, string target, long generation)
    {
        var card = game.State.CardObjects[target];
        Assert.Contains(target, game.State.PlayerZones["P1"].Base);
        Assert.Equal(generation, card.ObjectGeneration);
        Assert.True(card.IsExhausted);
        Assert.Equal(0, card.Damage);
        Assert.Contains(game.Events, evt => evt.Kind == "UNIT_RECALLED_TO_BASE"
            && Equals(evt.Payload.GetValueOrDefault("targetObjectId"), target));
        Assert.DoesNotContain(game.Events, evt => evt.Kind == "UNIT_DESTROYED"
            && Equals(evt.Payload.GetValueOrDefault("targetObjectId"), target));
    }

    private static string? InHand(BattlefieldOpening game, string player, string no)
        => game.State.PlayerZones[player].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == no);

    private static CardObjectState[] Runes(BattlefieldOpening game, string player)
        => game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task Play(BattlefieldOpening game, string player, PlayCardCommand command)
    {
        var preliminary = await game.Quote(player, command);
        Assert.True(preliminary.IsValid, preliminary.Message);
        var price = Assert.IsType<PlayCostBreakdownDto>(preliminary.Cost);
        var runes = Runes(game, player);
        var typed = price.PowerByTrait.SelectMany(entry => runes.Where(rune =>
            rune.Tags.Contains($"COLOR:{entry.Key}", StringComparer.OrdinalIgnoreCase)).Take(entry.Value)).ToArray();
        var recycled = typed.Concat(runes.Except(typed).Take(price.GenericPower)).ToArray();
        var taps = runes.Except(recycled).Take(price.Mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        command = command with { OptionalCosts = [.. taps, .. recycled.Select(rune => $"RECYCLE_RUNE:{rune.ObjectId}")] };
        var quote = await game.Quote(player, command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, command);
    }
}
