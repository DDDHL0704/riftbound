using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.ConformanceTests;

public sealed partial class PromptCommandAuditTests
{
    private static readonly Lazy<ILookup<string, P4ActivatedAbilityDefinition>> NativeAbilities = new(() =>
        P4ActivatedAbilityCatalog.GetAll().Where(a => !a.BorrowedSourceAlias)
            .SelectMany(a => P4ActivatedAbilityCatalog.SourceCardNosForAbility(a).Distinct().Select(no => (no, a)))
            .ToLookup(pair => pair.no, pair => pair.a, StringComparer.Ordinal));

    // The public target universe grows with both graveyards. Sample long
    // products before pairing them with every mode, destination and fee.
    private static IEnumerable<string[]> ProbeTargets(string[] pool, int min, int max, bool repeat = false)
    {
        if (max <= 1 || pool.Length <= 12 || max > 3) return Tuples(_ => pool, min, max, repeat);
        var random = new Random(Seed);
        return Enumerable.Range(min, max - min + 1).SelectMany(n => n < 2 ? Tuples(_ => pool, n, n)
            : Enumerable.Range(0, 32).Select(_ => repeat ? random.GetItems(pool, n) : pool.OrderBy(_ => random.Next()).Take(n).ToArray()));
    }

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
            var visible = question.ContextObjectIds.Where(id => ResolutionResult.VisibleObjectIdForViewer(state, id, player) == id);
            var ids = visible.Concat(publicObjects).Concat(state.PlayerZones[player].Hand)
                .Concat(question.LegalObjectIds).Distinct().Order(StringComparer.Ordinal).ToArray();
            foreach (var picked in ProbeTargets(ids, question.RequiredCount, question.MaxCount))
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
        string[] destinations = ["BASE","BATTLEFIELD:BF","BATTLEFIELD:OTHER"];
        if (s.ObjectLocations.ContainsKey(Hand))
            foreach (var cmd in ProbePlays(s, "P1", Hand, no, visible, friends, destinations)) yield return cmd;
        foreach (var cmd in ProbeField(s, "P1", source, no, visible, friends, destinations, card.CardCategoryName == "传奇"))
            yield return cmd;
    }

    private static IEnumerable<PlayCardCommand> ProbePlays(MatchState s, string player, string hand, string no,
        string[] visible, string[] friends, string[] destinations)
    {
        foreach (var b in CardBehaviorRegistry.ForCardNo(no))
        {
            var min = b.MinTargetCount < 0 ? b.RequiredTargetCount : b.MinTargetCount;
            var pool = b.TargetScope is CardTargetScopes.AnyUnit or CardTargetScopes.EnemyUnit or CardTargetScopes.FriendlyUnit
                ? visible.Where(id => s.CardObjects.TryGetValue(id, out var c) && c.Tags.Contains(CardObjectTags.UnitCard)).ToArray() : visible;
            if (b.AnyNumberOfTargets)
            {
                var tag = b.TargetScope == CardTargetScopes.FriendlyEquipment ? CardObjectTags.EquipmentCard : CardObjectTags.UnitCard;
                pool = pool.Where(id => s.ObjectLocations.GetValueOrDefault(id)?.Zone is "BASE" or "BATTLEFIELD"
                    && s.CardObjects[id].Tags.Contains(tag)).ToArray();
            }
            if (b.CountersTargetStackSpell) pool = s.StackItems.Select(item => item.StackItemId).ToArray();
            var max = b.AnyNumberOfTargets ? pool.Length : b.RequiredTargetCount;
            // Standby can add a play target absent from the face-up card, e.g. the
            // unit to attach to. Keep the untargeted declaration for entry effects.
            var standby = s.CardObjects[hand].IsFaceDown;
            if (standby)
            {
                max = Math.Max(max, b.StandbyReactionMaxTargetCount);
                if (StandbyRules.AttachesSelfOnPlay(no)) max = Math.Max(max, 1);
            }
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
                fees = fees.Concat(s.PlayerZones[player].Hand.Where(id => id != hand).Select(id => new[] { "DISCARD_HAND_CARD:" + id }));
            fees = fees.Concat(CardPermissionKeywordRules.HasteReadyCostChoices(b).Keys.Select(id => new[] { id }));
            string[] places = b.PlaysSourceToBaseAsUnit || b.MovesTargetsToChosenLocation || b.CommandedMovement != null
                ? destinations : [""];
            // Chosen movement identifies whose base the unit enters. BASE alone
            // is the default (no destination), still worth probing for zero targets.
            if (b.MovesTargetsToChosenLocation)
                places = [.. places, .. s.Seats.Keys.Select(id => "BASE:" + id)];
            // 811.1.d.1: an omitted destination (also encoded as BASE) defaults
            // to the placement battlefield. Probe each actual location once.
            if (standby && (b.PlaysSourceToBaseAsUnit || b.PlaysSourceToBaseAsEquipment))
                places = destinations.Where(d => d != "BASE").ToArray();
            if (b.PlaysSourceToBaseAsUnit && min > 0)
                foreach (var destination in places)
                foreach (var fee in fees)
                    yield return new PlayCardCommand(hand, no, [], b.Mode, fee, destination);
            foreach (var ids in ProbeTargets(pool, min, max, b.AllowsRepeatedTargets))
            foreach (var destination in places)
            foreach (var fee in fees)
                yield return new PlayCardCommand(hand, no, ids, b.Mode, fee, destination);
        }
    }

    private static IEnumerable<GameCommand> ProbeField(MatchState s, string player, string source, string no,
        string[] visible, string[] friends, string[] destinations, bool legend)
    {
        if (!s.ObjectLocations.TryGetValue(source, out var place)) yield break;
        if (friends.Contains(source))
        {
            var origin = place.Zone == "BASE" ? "BASE" : "BATTLEFIELD:" + place.BattlefieldObjectId;
            foreach (var d in destinations.Where(d => d != origin))
                yield return new MoveUnitCommand(source, origin, d, []);
        }
        if (AssembleEquipmentProfileCatalog.TryGet(no, out var profile))
        foreach (var host in friends)
        {
            var n = profile.RequiredGraveyardRecycleCardCount;
            var grave = s.PlayerZones[player].Graveyard.Select(id => "RECYCLE_GRAVEYARD_CARD:" + id).ToArray();
            IEnumerable<string[]> fees = profile.RequiresDestroyFriendlyUnitCost
                ? friends.Select(id => new[] { "DESTROY_FRIENDLY_UNIT:" + id }) : Tuples(_ => grave, n, n);
            foreach (var fee in fees) yield return new AssembleEquipmentCommand(source, host, [profile.OptionalCost, ..fee]);
            if (profile.HasExhaustUnitAlternative)
                foreach (var id in friends) yield return new AssembleEquipmentCommand(source, host, ["EXHAUST_FRIENDLY_UNIT:" + id]);
        }
        foreach (var ability in NativeAbilities.Value[no])
        {
            var simple = ability.SimpleEffect;
            IEnumerable<string[]> fees = simple?.DestroyFriendlyTagAsCost != null
                ? visible.Select(id => new[] { "DESTROY_FRIENDLY_PERMANENT:" + id })
                : simple?.MovesToExhaustedCostUnit == true || simple?.ExhaustFriendlyUnitMinimumPowerAsCost != null
                ? friends.Select(id => new[] { "EXHAUST_FRIENDLY_UNIT:" + id })
                : simple is { DiscardsHandCardAsCost: true } or { DiscardsEquipmentAsCost: true }
                    ? s.PlayerZones[player].Hand.Select(id => new[] { "DISCARD_HAND_CARD:" + id }) : [Array.Empty<string>()];
            if (ResourceQuantityRules.ConversionPrefix(ability.AbilityId) is { } prefix)
            {
                var wallet = s.RunePools[player];
                var maximum = ability.AbilityId == P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId
                    ? wallet.Mana : wallet.TotalPower;
                fees = Enumerable.Range(0, maximum + 1).Select(n => new[] { prefix + n });
            }
            foreach (var ids in ProbeTargets(visible, ability.RequiredTargetCount, ability.MaximumTargetCount ?? ability.RequiredTargetCount))
            foreach (var fee in fees)
                yield return new ActivateAbilityCommand(source, ability.AbilityId, ids, fee);
        }
        if (legend)
        foreach (var field in typeof(LegendActionAbilityCatalog).GetFields().Where(f => f.IsLiteral))
        {
            if (field.GetRawConstantValue() is not string ability || !LegendActionAbilityCatalog.IsSourceCardNoForAbility(ability, no)) continue;
            foreach (var ids in ProbeTargets(visible, 0, 2))
                yield return new LegendActCommand(source, ability, ids, []);
        }
    }
}
