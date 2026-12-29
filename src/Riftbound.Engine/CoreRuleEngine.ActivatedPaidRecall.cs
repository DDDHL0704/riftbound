using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private const string PaidRecallKind = "PAID_RECALL";
    private static readonly IReadOnlyDictionary<string, int> PaidRecallPower = new Dictionary<string, int> { [RuneTrait.Red] = 1 };

    private static bool CurrentPaidRecallTarget(MatchState state, ActivatedPlayGrant grant)
        => grant.Target is { ObjectId.Length: > 0, Generation: >= 0 } binding
            && state.CardObjects.TryGetValue(binding.ObjectId, out var target) && target.ObjectGeneration == binding.Generation
            && IsObjectOnField(state.PlayerZones, binding.ObjectId);

    private static StackResolutionResult ResolveActivatedPaidRecall(MatchState state, StackItemState item)
    {
        var id = item.TargetObjectIds.Single();
        var legal = item.BorrowedExhaust is { } borrowed
            ? IsBorrowedExhaustTarget(state, item.ControllerId, id,
                BorrowedExhaustRules.Spec(state, borrowed)!, item.SourceObjectId)
            : P4ActivatedAbilityCatalog.TryGetByAbilityId(item.SimpleActivation!.AbilityId, out var ability)
                && IsSimpleAbilityTarget(state, item.ControllerId, item.SourceObjectId, id, ability);
        if (!StackObjectRules.ReferencesCurrentObject(state, item, id) || !legal) return NoopStackResolutionResult(state);
        var grant = new ActivatedPlayGrant(state.TurnNumber, item.ControllerId, item.CardNo!, item.StackItemId,
            item.BorrowedExhaust, item.SimpleActivation) { Kind = PaidRecallKind,
                Target = new(id, state.CardObjects[id].ObjectGeneration) };
        if (!ValidActivatedPlayGrant(state, grant)) throw new InvalidOperationException("Invalid paid recall grant.");
        return NoopStackResolutionResult(state) with {
            UntilEndOfTurnEffects = AddUntilEndOfTurnEffect(state.UntilEndOfTurnEffects, ActivatedPlayGrantMarker(grant)),
            Events = [new("PAID_RECALL_GRANTED", "本回合目标下次被摧毁时，可支付红色符能改为移除伤害并休眠召回",
                new Dictionary<string, object?> { ["playerId"] = item.ControllerId, ["targetObjectId"] = id,
                    ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator) })] };
    }

    private static void AddPaidRecallOptions(MatchState state, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, Dictionary<string, RunePool> pools, string target, string player,
        bool declinedOptional, List<DestructionOption> options, ref bool optionalAvailable)
    {
        foreach (var marker in state.UntilEndOfTurnEffects)
        {
            if (ReadActivatedPlayGrant(marker) is not { Kind: PaidRecallKind, Target: { } binding } grant || binding.ObjectId != target
                || binding.Generation != cards[target].ObjectGeneration
                // A prompt weighs the same options after the command, when there is no choice frame.
                || RuleChoices.Value?.ConsumedNextUnitPlayGrants.Contains(grant.StackItemId) == true) continue;
            var payer = grant.ControllerId;
            // The affected unit's controller orders the replacements, but can only decline their own.
            if (declinedOptional && payer == player) continue;
            if (!CanFundRecall(state, zones, cards, pools, payer, 1, RuneTrait.Red)) continue;
            var source = grant.Borrowed?.Borrower.Object.ObjectId ?? grant.Printed!.Source.ObjectId;
            var identity = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(grant.StackItemId)));
            var choiceId = $"PAID_RECALL:{target}:{identity}";
            // Only the grant controller can choose which resources to spend.
            if (payer != player)
            {
                Add("", "选择来路不明的武器的召回效果，由技能控制者决定是否支付");
                continue;
            }
            optionalAvailable = true;
            foreach (var payment in PaidRecallPayments(zones, cards, pools, payer, target))
                Add(payment.Id == "PAY" ? "" : payment.Id["PAY:".Length..], payment.Label);

            void Add(string payment, string label)
                => options.Add(new(new(payment.Length == 0 ? choiceId : choiceId + ":" + payment, label, [target]),
                    target, source, PaidRecallKind, "PAID_RECALL:" + grant.StackItemId, grant.CardNo, Optional: payer == player,
                    Payment: payment, PaidRecall: grant));
        }
    }

    private static IEnumerable<RuleChoiceOption> PaidRecallPayments(IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, IReadOnlyDictionary<string, RunePool> pools, string payer, string target)
    {
        var pool = pools.GetValueOrDefault(payer, RunePool.Empty);
        if (PaymentCostRules.CanPayPowerCost(pool, 0, PaidRecallPower))
            yield return new("PAY", "支付 1 点红色符能，改为移除伤害并休眠召回", [target]);
        if (pool.TotalStoredPower == int.MaxValue) yield break;
        foreach (var rune in PaidRecallRunes(zones, cards, payer))
            yield return new("PAY:RUNE:" + rune, $"回收红色符文 {rune} 支付，改为移除伤害并休眠召回", [target, rune]);
    }

    private static IEnumerable<string> PaidRecallRunes(IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, string player)
        => zones[player].Base.Where(id => cards.TryGetValue(id, out var card) && !card.IsFaceDown
            && card.Tags.Contains(CardObjectTags.RuneCard) && SourceObjectControlledByPlayerOrLegacyOwned(card, player)
            && TryGetRuneTrait(card, out var trait) && trait == RuneTrait.Red).Order(StringComparer.Ordinal);

    private const string RecallQuestion = "是否支付来路不明的武器授予的召回费用？";

    // An unfinished payment from the previous release must still match the entire original question.
    private static RuleChoiceRequest? PreviousRecallQuestion(RuleChoiceRequest request, RuleChoiceFrame frame)
    {
        if (request.Kind != "DESTRUCTION_REPLACEMENT" || request.Preview is not { } preview
            || !preview.UntilEndOfTurnEffects.Any(e => e.StartsWith(ActivatedPaidRecallGrantPrefix, StringComparison.Ordinal))) return null;
        var payer = request.Reason == RecallQuestion;
        return request with { Options = request.Options
            .Where(o => !frame.WeaponRecycles.Contains(o, ReferenceEqualityComparer.Instance))
            .Select(o => payer && o.Id == "DECLINE" ? new RuleChoiceOption("DECLINE", "不支付召回费用") : o).ToArray() };
    }

    private static RuleChoiceOption[] RecallRecycleChoices(MatchState state, string player,
        IReadOnlyList<ReplacementResourceAction> resources, bool anyTrait = false)
    {
        // CN 164.2 / 430.3: non-red power can become mana and then unrestricted power before payment.
        if (!anyTrait && !resources.Any(a => a.ConvertsPower
            && resources.Any(b => b.ConvertsMana && b.SourceId != a.SourceId))) return [];
        var choices = RecycleRunePaymentResourceActionIds(state, player)
            .Select(id => (Id: id, Rune: id[RecycleRunePaymentOptionalCostPrefix.Length..]))
            .Where(choice => anyTrait || TryGetRuneTrait(state.CardObjects[choice.Rune], out var trait) && trait != RuneTrait.Red)
            .Select(choice => new RuleChoiceOption(choice.Id, "回收符文获得 1 点符能，之后继续选择", [choice.Rune])).ToArray();
        // The previous window already included every recycle offered by the Altar or Sett.
        if (!anyTrait) RuleChoices.Value!.WeaponRecycles = choices;
        return choices;
    }

    private static string? ChoosePaidRecallPayment(MatchState state, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, Dictionary<string, RunePool> pools, string payer, string target, List<GameEvent> events)
    {
        while (true)
        {
            var context = ReplacementResourceContext(state, zones, cards, pools, payer);
            var resources = ReplacementResourceActions(context, payer);
            var choices = resources.Select(r => r.Choice).ToList();
            choices.AddRange(PaidRecallPayments(zones, cards, pools, payer, target));
            choices.AddRange(RecallRecycleChoices(context, payer, resources));
            choices.AddRange(TapRuneChoices(context, payer));
            // The payer may have only resource actions. Keep their object ids pointing at the resources.
            var unit = OfficialCardSourceIdentityGroups.KnownDisplayName(cards[target].CardNo) ?? "单位";
            choices.Add(ResolutionResult.VisibleObjectIdForViewer(context, target, payer) == target
                ? new("DECLINE", $"不支付{unit}（{target}）的召回费用", [target])
                : new("DECLINE", "不支付召回费用"));
            var selected = RuleChoices.Value!.Choose(payer, RecallQuestion, choices, powerCost: 1,
                preview: context with { PendingPayment = null });
            if (selected == "DECLINE") return null;
            if (selected == "PAY") return "";
            if (selected.StartsWith("PAY:RUNE:", StringComparison.Ordinal)) return selected["PAY:".Length..];
            if (TryParseRecycleRunePaymentOptionalCost(selected, out var recycled))
            {
                ApplyRuleChoiceRecycleRuneResource(context, zones, cards, pools, payer, recycled, events, RuleChoiceWindow);
                continue;
            }
            if (TryParseTapRunePaymentOptionalCost(selected, out var tappedRune))
            {
                ApplyRuleChoiceTapRuneResource(context, zones, cards, pools, payer, tappedRune, events); continue;
            }
            ApplyReplacementResourceAction(context, zones, cards, pools, payer, resources.Single(r => r.Choice.Id == selected), events);
        }
    }

    private static void PayActivatedRecall(MatchState state, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, Dictionary<string, RunePool> pools,
        DestructionOption option, List<GameEvent> events)
    {
        var grant = option.PaidRecall!;
        if (option.Payment.StartsWith("RUNE:", StringComparison.Ordinal))
            ApplyRuleChoiceRecycleRuneResource(ReplacementResourceContext(state, zones, cards, pools, grant.ControllerId),
                zones, cards, pools, grant.ControllerId, option.Payment[5..], events, RuleChoiceWindow);
        pools[grant.ControllerId] = PaymentCostRules.PayPowerCost(pools.GetValueOrDefault(grant.ControllerId, RunePool.Empty),
            0, PaidRecallPower, PowerPaymentPurpose.Other);
        RuleChoices.Value!.ConsumedNextUnitPlayGrants.Add(grant.StackItemId);
        events.Add(new("COST_PAID", "支付来路不明的武器召回费用", new Dictionary<string, object?> {
            ["playerId"] = grant.ControllerId, ["mana"] = 0, ["power"] = 1, ["powerByTrait"] = PaidRecallPower,
            ["reason"] = PaidRecallKind, [ActivatedPlayGrantConsumedKey] = new[] { grant.StackItemId } }));
    }
}
