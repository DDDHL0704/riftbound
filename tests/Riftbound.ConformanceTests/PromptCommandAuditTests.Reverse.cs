using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.ConformanceTests;

public sealed partial class PromptCommandAuditTests
{
    // Submitted answers use only public objects and cards visible to the answering seat.
    private static IEnumerable<GameCommand> ReverseAnswers(MatchState state, string player)
    {
        if (state.PendingRuleChoice?.Request is { } request && request.PlayerId == player)
        {
            foreach (var option in request.Options)
                yield return new PayCostCommand(request.Id, CoreRuleEngine.RuleChoiceWindow, [option.Id]);
        }
        else if (state.PendingPayment is { } payment && payment.PlayerId == player)
        {
            foreach (var option in payment.LegalPaymentChoiceIds)
                yield return new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [option]);
        }
        else if (state.PendingHandChoice is { } hand && hand.PlayerId == player)
        {
            var ids = state.PlayerZones[player].Hand.ToArray();
            foreach (var picked in Tuples(_ => ids, hand.RequiredCount, hand.MaxCount))
                yield return new ChooseHandCardsCommand(hand.ChoiceId, hand.ChoiceWindow, picked);
        }
        else if (state.PendingCardChoice is { } question && question.PlayerId == player)
        {
            var publicObjects = state.ObjectLocations.Where(pair => pair.Value.Zone is "BASE" or "BATTLEFIELD" or "GRAVEYARD"
                && !state.CardObjects[pair.Key].IsFaceDown).Select(pair => pair.Key);
            var ids = question.ContextObjectIds.Concat(publicObjects).Concat(state.PlayerZones[player].Hand)
                .Concat(question.LegalObjectIds).Distinct().Order(StringComparer.Ordinal).ToArray();
            foreach (var picked in Tuples(_ => ids, question.RequiredCount, question.MaxCount))
                yield return new ChooseCardsCommand(question.ChoiceId, question.ChoiceWindow, picked);
        }
    }

    // The reverse search starts from printed definitions and the public board, even for a missing source row.
    private static IEnumerable<GameCommand> Reverse(MatchState s, OfficialCard card)
    {
        var no = card.CardNo;
        var source = card.CardCategoryName == "战场" ? "BF" : Field;
        var visible = s.ObjectLocations.Where(p => p.Value.Zone is "BASE" or "BATTLEFIELD" or "LEGEND" or "GRAVEYARD"
            || p.Value is { Zone: "HAND", PlayerId: "P1" } && p.Key != Hand)
            .Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
        var friends = visible.Where(id => s.ObjectLocations[id] is { PlayerId: "P1", Zone: "BASE" or "BATTLEFIELD" }
            && s.CardObjects[id].Tags.Contains(CardObjectTags.UnitCard)).ToArray();
        if (card.CardCategoryName == "符文")
        {
            yield return new TapRuneCommand(Field);
            yield return new RecycleRuneCommand(Field);
            yield break;
        }
        if (s.ObjectLocations.ContainsKey(Hand))
        foreach (var b in CardBehaviorRegistry.ForCardNo(no))
        {
            var min = b.MinTargetCount < 0 ? b.RequiredTargetCount : b.MinTargetCount;
            var max = b.AnyNumberOfTargets ? visible.Length : b.RequiredTargetCount;
            var pool = b.TargetScope is CardTargetScopes.AnyUnit or CardTargetScopes.EnemyUnit or CardTargetScopes.FriendlyUnit
                ? visible.Where(id => s.CardObjects[id].Tags.Contains(CardObjectTags.UnitCard)).ToArray() : visible;
            if (b.CountersTargetStackSpell) pool = s.StackItems.Select(item => item.StackItemId).ToArray();
            var cost = b.RequiresDestroyFriendlyUnitAdditionalCost ? "DESTROY_FRIENDLY_UNIT:"
                : b.RequiresDestroyFriendlyPowerfulUnitAdditionalCost ? "DESTROY_FRIENDLY_POWERFUL_UNIT:"
                : b.RequiresDestroyFriendlyTraitUnitAdditionalCost ? "DESTROY_FRIENDLY_TRAIT_UNIT:"
                : b.RequiresExhaustFriendlyUnitAdditionalCost ? "EXHAUST_FRIENDLY_UNIT:"
                : b.RequiresReturnFriendlyEquipmentAdditionalCost ? "RETURN_FRIENDLY_EQUIPMENT:"
                : b.RequiresReturnFriendlyUnitAdditionalCost ? "RETURN_FRIENDLY_UNIT:" : null;
            IEnumerable<string[]> fees = cost == null ? [Array.Empty<string>()] :
                (cost == "RETURN_FRIENDLY_EQUIPMENT:" ? visible : friends).Select(id => new[] { cost + id });
            if (b.Showcase != null)
                fees = fees.Concat(visible.Select(id => new[] { "SHOWCASE:" + id }));
            if (b.MaySacrificeUnitForPrintedCostReduction)
                fees = fees.Concat(friends.Select(id => new[] { "DESTROY_FRIENDLY_UNIT:" + id }));
            if (b.TargetEffectAdditionalManaCost > 0 || b.TargetEffectAdditionalPowerCost > 0)
            {
                var payment = new List<string>();
                if (b.TargetEffectAdditionalManaCost > 0) payment.Add($"SPEND_MANA:{b.TargetEffectAdditionalManaCost}");
                if (b.TargetEffectAdditionalPowerCost > 0)
                    payment.Add($"SPEND_POWER:{RuneTrait.Normalize(b.TargetEffectAdditionalPowerTrait)}:{b.TargetEffectAdditionalPowerCost}");
                fees = fees.Append(payment.ToArray());
            }
            if (b.MayReturnFriendlyEquipmentAdditionalCost) fees = fees.Concat(visible.Select(id => new[] { "RETURN_FRIENDLY_EQUIPMENT:" + id }));
            if (b.MayDestroyFriendlyPermanentAdditionalCost) fees = fees.Concat(visible.Select(id => new[] { "DESTROY_FRIENDLY_PERMANENT:" + id }));
            if (b.EffectRepeatCountIfExhaustFriendlyUnitOptionalCost > 0)
                fees = fees.Concat(friends.Select(id => new[] { "EXHAUST_FRIENDLY_UNIT:" + id }));
            if (b.EffectRepeatCountIfDiscardHandCardOptionalCost > 0 || b.DamageAmountIfDiscardHandCardOptionalCost > 0)
                fees = fees.Concat(s.PlayerZones["P1"].Hand.Where(id => id != Hand).Select(id => new[] { "DISCARD_HAND_CARD:" + id }));
            fees = fees.Concat(CardPermissionKeywordRules.HasteReadyCostChoices(b).Keys.Select(id => new[] { id }));
            string[] places = b.PlaysSourceToBaseAsUnit || b.MovesTargetsToChosenLocation || b.CommandedMovement != null
                ? ["BASE","BATTLEFIELD:BF","BATTLEFIELD:OTHER"] : [""];
            foreach (var ids in Tuples(_ => pool, min, max, b.AllowsRepeatedTargets))
            foreach (var destination in places)
            foreach (var fee in fees)
                yield return new PlayCardCommand(Hand, no, ids, b.Mode, fee, destination);
        }
        if (!s.ObjectLocations.TryGetValue(source, out var place)) yield break;
        if (friends.Contains(source))
        {
            var origin = place.Zone == "BASE" ? "BASE" : "BATTLEFIELD:" + place.BattlefieldObjectId;
            foreach (var d in new[] {"BASE","BATTLEFIELD:BF","BATTLEFIELD:OTHER"}.Where(d => d != origin))
                yield return new MoveUnitCommand(source, origin, d, []);
        }
        if (AssembleEquipmentProfileCatalog.TryGet(no, out var profile))
        foreach (var host in friends)
        {
            var n = profile.RequiredGraveyardRecycleCardCount;
            var grave = s.PlayerZones["P1"].Graveyard.Select(id => "RECYCLE_GRAVEYARD_CARD:" + id).ToArray();
            IEnumerable<string[]> fees = profile.RequiresDestroyFriendlyUnitCost
                ? friends.Select(id => new[] { "DESTROY_FRIENDLY_UNIT:" + id }) : Tuples(_ => grave, n, n);
            foreach (var fee in fees) yield return new AssembleEquipmentCommand(source, host, [profile.OptionalCost, ..fee]);
            if (profile.HasExhaustUnitAlternative)
                foreach (var id in friends) yield return new AssembleEquipmentCommand(source, host, ["EXHAUST_FRIENDLY_UNIT:" + id]);
        }
        foreach (var ability in P4ActivatedAbilityCatalog.GetAll().Where(a => P4ActivatedAbilityCatalog.IsSourceCardNoForAbility(a, no)))
        {
            var simple = ability.SimpleEffect;
            IEnumerable<string[]> fees = simple?.DestroyFriendlyTagAsCost != null
                ? visible.Select(id => new[] { "DESTROY_FRIENDLY_PERMANENT:" + id })
                : simple?.MovesToExhaustedCostUnit == true || simple?.ExhaustFriendlyUnitMinimumPowerAsCost != null
                ? friends.Select(id => new[] { "EXHAUST_FRIENDLY_UNIT:" + id })
                : simple is { DiscardsHandCardAsCost: true } or { DiscardsEquipmentAsCost: true }
                    ? s.PlayerZones["P1"].Hand.Select(id => new[] { "DISCARD_HAND_CARD:" + id }) : [Array.Empty<string>()];
            if (ResourceQuantityRules.ConversionPrefix(ability.AbilityId) is { } prefix)
            {
                var wallet = s.RunePools["P1"];
                var maximum = ability.AbilityId == P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId
                    ? wallet.Mana : wallet.TotalPower;
                fees = Enumerable.Range(0, maximum + 1).Select(n => new[] { prefix + n });
            }
            foreach (var ids in Tuples(_ => visible, ability.RequiredTargetCount, ability.MaximumTargetCount ?? ability.RequiredTargetCount))
            foreach (var fee in fees)
                yield return new ActivateAbilityCommand(source, ability.AbilityId, ids, fee);
        }
        if (card.CardCategoryName == "传奇")
        foreach (var field in typeof(LegendActionAbilityCatalog).GetFields().Where(f => f.IsLiteral))
        {
            if (field.GetRawConstantValue() is not string ability || !LegendActionAbilityCatalog.IsSourceCardNoForAbility(ability, no)) continue;
            foreach (var ids in Tuples(_ => visible, 0, 2))
                yield return new LegendActCommand(source, ability, ids, []);
        }
    }
}
