using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.ConformanceTests;

public sealed partial class SeriesWalk
{
    private string? limitedSet;
    private Dictionary<string, OfficialCard> prints = [];
    private IReadOnlySet<string> preferred = new HashSet<string>();
    private readonly HashSet<string> usedLegends = [];
    private readonly Dictionary<string, int> probes = [];
    private readonly List<string> signals = [];

    public bool HasPromptMismatch => signals.Count > 0;
    public object LimitedSummary() => new { format, set = limitedSet, swaps, fields, picks, checks, commands, probes, signals, last };

    public Task PlayLimited(string mode, IReadOnlySet<string> targets,
        Action<int, MatchState, string, GameCommand, ResolutionResult> onStep)
    {
        format = mode;
        observe = onStep;
        preferred = targets;
        var sets = SealedSetCatalog.Available;
        limitedSet = sets[seed % sets.Count].SetCode;
        return Play();
    }

    private DraftCardDto DraftChoice(DraftDto draft) => draft.Cards.OrderBy(_ => random.Next())
        .OrderByDescending(c => preferred.Contains(c.CardNo))
        .ThenByDescending(c => prints[c.CardNo].CardCategoryName == "传奇").First();

    // Tournament 602.3.e.4, 602.4.a.2–7. Rebuild from this seat's actual copies between games.
    // The two-seat draft uses the room's minimum and only relaxes traits when its pool requires it.
    private OfficialDecklist LimitedDeck(OfficialCardCatalog catalog, string player)
    {
        var pool = State.PlayerSealedPools![player];
        var context = SealedRoomPools.DeckContext(State.SessionOptions!, pool);
        var owned = pool.Pool.OrderBy(p => p.Key, StringComparer.Ordinal)
            .SelectMany(p => Enumerable.Repeat(prints[p.Key], p.Value)).ToArray();
        var masks = Enumerable.Range(1, 63).Where(m => int.PopCount(m) == context.TraitLimit).ToArray();
        var plans = new List<(OfficialCard? Legend, int Mask, OfficialCard[] Cards)>();
        foreach (var mask in masks)
        {
            bool Fits(OfficialCard c) => (DraftMainDeck.ColorMask(c) & ~mask) == 0;
            var cards = owned.Where(Fits).ToArray();
            foreach (var legend in cards.Where(c => c.CardCategoryName == "传奇").Cast<OfficialCard?>().Append(null))
            {
                var candidates = cards.Where(c => OfficialDeckValidator.IsSealedMainCard(c)
                    && (!OfficialDeckValidator.RequiresSealedLegend(c) || c.Hero == legend?.Hero)).ToArray();
                if (candidates.Length >= SealedDeckRules.MinimumMainDeckCount) plans.Add((legend, mask, candidates));
            }
        }
        foreach (var (legend, mask, cards) in plans.OrderBy(_ => random.Next())
            .OrderByDescending(p => p.Legend != null && !usedLegends.Contains(p.Legend.CardNo) && preferred.Contains(p.Legend.CardNo))
            .ThenByDescending(p => p.Legend != null && !usedLegends.Contains(p.Legend.CardNo))
            .ThenByDescending(p => p.Cards.Count(c => preferred.Contains(c.CardNo)))
            .ThenByDescending(p => p.Legend != null))
        {
            var shuffled = cards.OrderBy(_ => random.Next()).ToArray();
            var cheap = shuffled.Where(c => c.CardCategoryName.Contains("单位") && c.Energy <= 3).Take(6);
            var main = shuffled.OrderByDescending(c => preferred.Contains(c.CardNo)).ThenByDescending(c => cheap.Contains(c))
                .Take(SealedDeckRules.MinimumMainDeckCount).ToArray();
            var champion = main.FirstOrDefault(c => c.CardCategoryName == "英雄单位")?.CardNo ?? "";
            var runes = catalog.Cards.Where(c => SealedDeckRules.IsBasicRune(c) && (DraftMainDeck.ColorMask(c) & ~mask) == 0)
                .DistinctBy(DraftMainDeck.ColorMask).ToArray();
            var deck = new OfficialDecklist(legend?.CardNo ?? "", champion, main.Select(c => c.CardNo).ToArray(),
                Enumerable.Range(0, OfficialDeckValidator.RuneDeckCount).Select(i => runes[i % runes.Length].CardNo).ToArray(),
                [SealedDeckRules.BlankBattlefieldCardNo]);
            if (!OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.Sealed, context).IsValid) continue;
            if (legend != null) usedLegends.Add(legend.CardNo);
            cheapReactions.UnionWith(main.Where(c => c.CardEffect.Contains("{{反应}}") && c.Energy <= 2).Select(c => c.CardNo));
            return deck;
        }
        throw new InvalidOperationException("No legal limited deck");
    }

    // CN 164.2. Tap before recycling. Typed deficits take matching runes before generic power.
    private static GameCommand Fund(GameCommand option, JsonElement row)
    {
        static JsonElement Get(JsonElement parent, string key) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out var v) ? v : default;
        int N(string key) => Get(row, key) is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : 0;
        if (Get(row, "paymentResourceChoices") is not { ValueKind: JsonValueKind.Array } resources
            || resources.GetArrayLength() == 0) return option;
        var mana = N("manaCost");
        var power = option is PlayCardCommand ? N("minimumPowerCost") : N("powerCost");
        if (option is HideCardCommand { OptionalCosts: [var fee] })
        {
            var cost = Get(Get(row, "costsByChoice"), fee);
            mana = cost.GetProperty("mana").GetInt32();
            power = cost.GetProperty("power").GetInt32();
        }
        if (option is AssembleEquipmentCommand assembly &&
            Get(Get(row, "manaCostByTargetObjectId"), assembly.TargetObjectId) is { ValueKind: JsonValueKind.Number } price)
            mana = price.GetInt32();
        var choices = resources.EnumerateArray().Select(c => c.GetProperty("id").ToString()).ToArray();
        var taps = choices.Where(c => c.StartsWith("TAP_RUNE:", StringComparison.Ordinal)).Take(mana - N("availableMana"));
        var runes = choices.Where(c => c.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal)).ToArray();
        var byRune = Get(row, "paymentResourcePowerByChoice");
        var costs = Get(row, option is PlayCardCommand ? "minimumPowerCostByTrait" : "powerCostByTrait");
        // CN 809.1.c. Each selection of an opposing warded target adds its own tax.
        var taxes = Get(option is PlayCardCommand ? Get(row, "targetPayment") : row, "spellshieldTaxPowerByTargetObjectId");
        IReadOnlyList<string> targets = option switch
        {
            PlayCardCommand play => play.TargetObjectIds,
            ActivateAbilityCommand ability => ability.TargetObjectIds,
            LegendActCommand legend => legend.TargetObjectIds,
            _ => []
        };
        foreach (var target in targets)
            if (Get(taxes, target) is { ValueKind: JsonValueKind.Number } tax) power += tax.GetInt32();
        var matching = new List<string>();
        if (costs.ValueKind == JsonValueKind.Object)
            foreach (var cost in costs.EnumerateObject())
            {
                if (option is ActivateAbilityCommand) power += cost.Value.GetInt32();
                var have = Get(Get(row, "availablePowerByTrait"), cost.Name);
                var need = cost.Value.GetInt32() - (have.ValueKind == JsonValueKind.Number ? have.GetInt32() : 0);
                matching.AddRange(runes.Where(r => Get(Get(byRune, r), "trait").ToString() == cost.Name).Take(need));
            }
        var spare = runes.Except(matching);
        var generic = power - N("availablePower") - matching.Count;
        // Some skills can only be paid by funding a legend first. Reserve the skill's
        // colored runes and recycle the legend's own fee before activating it.
        if (option is ActivateAbilityCommand skill && taps.Count() + N("availableMana") < mana
            && choices.FirstOrDefault(c => c.StartsWith("LEGEND_RESOURCE:", StringComparison.Ordinal)) is { } legendId
            && Get(Get(byRune, legendId), "mana") is { ValueKind: JsonValueKind.Number } gain)
        {
            var rate = Get(byRune, legendId);
            var feeRunes = Get(rate, "requiredRecycleRuneCount") is { ValueKind: JsonValueKind.Number } count
                ? spare.Take(count.GetInt32())
                : Get(rate, "requiredRecycleRunePowerByTrait").EnumerateObject().SelectMany(cost =>
                    spare.Where(r => Get(Get(byRune, r), "trait").ToString() == cost.Name).Take(cost.Value.GetInt32()));
            return skill with { OptionalCosts = [
                ..(skill.OptionalCosts ?? []).Except(choices), ..taps.Take(mana - N("availableMana") - gain.GetInt32()),
                ..feeRunes, legendId, ..matching, ..spare.Except(feeRunes).Take(generic)] };
        }
        var recycle = matching.Concat(spare.Take(generic));
        if (!taps.Any() && !recycle.Any()) return option;
        // A required legend payment may already recycle these very runes.
        string[] Costs(IReadOnlyList<string>? original) =>
            [..taps, ..(original ?? []).Where(c => !taps.Contains(c)), ..recycle.Except(original ?? [])];
        return option switch
        {
            PlayCardCommand c => c with { OptionalCosts = Costs(c.OptionalCosts) },
            ActivateAbilityCommand c => c with { OptionalCosts = Costs(c.OptionalCosts) },
            LegendActCommand c => c with { OptionalCosts = Costs(c.OptionalCosts) },
            HideCardCommand c => c with { OptionalCosts = Costs(c.OptionalCosts) },
            AssembleEquipmentCommand c => c with { OptionalCosts = Costs(c.OptionalCosts) },
            _ => option
        };
    }

    private void Count(string key) => probes[key] = probes.GetValueOrDefault(key) + 1;

    private static IEnumerable<IReadOnlyDictionary<string, object?>> Rows(ActionPromptCandidateDto c) =>
        c.Metadata?.GetValueOrDefault("sourceRequirements") as IEnumerable<IReadOnlyDictionary<string, object?>> ?? [];

    private static IEnumerable<GameCommand> BasicOptions(ActionPromptDto prompt, ActionPromptCandidateDto[] enabled)
    {
        foreach (var a in enabled)
        {
            if (a.Action == CommandTypes.EndTurn) yield return new EndTurnCommand();
            if (a.Action == CommandTypes.PassFocus) yield return new PassFocusCommand();
            if (a.Action == CommandTypes.PassPriority) yield return new PassPriorityCommand();
            if (a.Action == CommandTypes.TapRune)
                foreach (var rune in a.Sources ?? []) yield return new TapRuneCommand(rune.Id);
            if (a.Action == CommandTypes.RecycleRune)
                foreach (var rune in a.Sources ?? []) yield return new RecycleRuneCommand(rune.Id);
        }
        foreach (var move in TokenRecoveryWalkTests.Moves(prompt)) yield return move;
    }

    // Each probe starts at the unchanged authoritative position. Only the selected command
    // goes to the session, where it must still be accepted, journalled and replayed.
    private async Task<GameCommand> LimitedAction(ActionPromptDto prompt)
    {
        var engine = new CoreRuleEngine();
        var player = prompt.PlayerId;
        var enabled = (prompt.Candidates ?? []).Where(c => c.Enabled).ToArray();
        var offered = new HashSet<(string, string, string)>();
        var available = new List<(GameCommand Command, string No)>();
        foreach (var candidate in enabled.Where(c => c.Action is CommandTypes.PlayCard or CommandTypes.ActivateAbility
            or CommandTypes.LegendAct or CommandTypes.HideCard or CommandTypes.RevealCard or CommandTypes.AssembleEquipment))
        {
            foreach (var _ in Rows(candidate).Where(r => r.GetValueOrDefault("composable") is not true))
                Count("notComposable/" + candidate.Action);
            var rows = Rows(candidate).Where(r => r.GetValueOrDefault("composable") is true)
                .Select(r => JsonSerializer.SerializeToElement(r, JsonSerializerOptions.Web)).ToArray();
            foreach (var row in rows)
            {
                var id = row.GetProperty("sourceObjectId").ToString();
                var no = State.CardObjects[id].CardNo ?? "";
                offered.Add((candidate.Action, id, row.TryGetProperty("abilityId", out var skill) ? skill.ToString() : ""));
                var sample = PromptCommandAuditTests.RowCommands(candidate.Action, row, rows, State).Take(4).ToArray();
                if (sample.Length == 0) { Count("uncomposed/" + candidate.Action); continue; }
                var priorCount = available.Count;
                random.Shuffle(sample);
                foreach (var suggestion in sample)
                {
                    var choice = Fund(suggestion, row);
                    PlayCostQuoteDto? quote = null;
                    if (choice is PlayCardCommand play)
                    {
                        quote = await run.Live.PreviewPlayCardAsync(player,
                            new($"walk-{game}-{step}", prompt.PromptId!, prompt.SnapshotTick!.Value, play), default);
                        if (!quote.IsValid || !quote.CanPay || quote.RequiresTargetSelection)
                        {
                            // A complete negative quote is testable on the original position too.
                            if (InspectPayment != null && quote.IsValid && !quote.RequiresTargetSelection)
                                await ProbePayment(engine, State, prompt, choice, "offered", quote);
                            Count("conditional/" + (quote.ErrorCode ?? "price"));
                            continue;
                        }
                    }
                    var trial = await ProbePayment(engine, State, prompt, choice, "offered", quote);
                    if (trial.Accepted)
                    {
                        Count("ok/" + choice.CmdType);
                        available.Add((choice, no));
                        break;
                    }
                    Count("declined/" + choice.CmdType + "/" + trial.ErrorCode);
                    if (choice is PlayCardCommand) signals.Add($"{game}/{step + 1} quoted {trial.ErrorCode}");
                }
                if (available.Count == priorCount) Count("noSampleAccepted/" + candidate.Action);
            }
        }
        foreach (var basic in BasicOptions(prompt, enabled))
        {
            var result = await ProbePayment(engine, State, prompt, basic, "basic");
            Count((result.Accepted ? "ok/" : "declined/") + basic.CmdType);
            if (!result.Accepted) signals.Add($"{game}/{step + 1} {basic.CmdType} {result.ErrorCode}");
        }
        if (enabled.Any(c => c.Action is CommandTypes.EndTurn or CommandTypes.PassFocus or CommandTypes.PassPriority))
        {
            await CheckOmitted(engine, prompt, offered);
        }
        if (enabled.Any(c => c.Action is CommandTypes.ChooseCards or CommandTypes.ChooseHandCards
            or CommandTypes.PayCost or CommandTypes.OrderTriggers))
        {
            var answers = PromptCommandAuditTests.Answers(prompt, State).Take(12).ToArray();
            var legal = new List<GameCommand>();
            foreach (var answer in answers)
            {
                var trial = await ProbePayment(engine, State, prompt, answer, "answer");
                Count((trial.Accepted ? "ok/" : "declined/") + answer.CmdType + (trial.Accepted ? "" : "/" + trial.ErrorCode));
                if (trial.Accepted) legal.Add(answer);
            }
            if (legal.Count > 0) return legal[random.Next(legal.Count)];
        }
        if (available.Count > 0)
        {
            var chosen = available.OrderBy(_ => random.Next()).OrderByDescending(a => preferred.Contains(a.No))
                .ThenByDescending(a => a.Command is HideCardCommand).First();
            return chosen.Command;
        }
        return await Next(State, prompt);
    }

    // Sample absent sources independently of the prompt, using only this seat and public targets.
    private async Task CheckOmitted(CoreRuleEngine engine, ActionPromptDto prompt, HashSet<(string, string, string)> offered)
    {
        var player = prompt.PlayerId;
        var zones = State.PlayerZones[player];
        var unitTargets = State.CardObjects.Values.Where(c => !c.IsFaceDown && c.Tags.Contains(CardObjectTags.UnitCard)
            && State.ObjectLocations.GetValueOrDefault(c.ObjectId)?.Zone is "BASE" or "BATTLEFIELD")
            .OrderBy(c => c.ObjectId, StringComparer.Ordinal).ToArray();
        var omitted = new List<(GameCommand Option, string Kind)>();
        foreach (var id in zones.Hand.Concat(zones.ChampionZone).Concat(zones.Battlefields.Where(id => State.CardObjects[id].IsFaceDown)))
        {
            var card = State.CardObjects[id];
            if (card.CardNo is not { } no || !prints.TryGetValue(no, out var print)
                || offered.Contains((CommandTypes.PlayCard, id, ""))) continue;
            var shadow = card.StandbyPlacement;
            if (shadow != null && State.TurnNumber <= shadow.TurnNumber)
            {
                Count("standbyPlacedThisTurn"); // CN 811.1.b
                continue;
            }
            var kind = card.IsFaceDown ? "standby" : print.CardEffect.Contains("{{反应}}") ? "reaction"
                : print.CardEffect.Contains("{{迅捷}}") ? "swift" : "other";
            if (kind == "other" && !prompt.Actions.Contains(CommandTypes.EndTurn)
                || kind == "swift" && prompt.Actions.Contains(CommandTypes.PassPriority)) continue;
            foreach (var b in CardBehaviorRegistry.ForCardNo(no))
            {
                var count = b.MinTargetCount < 0 ? b.RequiredTargetCount : b.MinTargetCount;
                var targets = b.CountersTargetStackSpell
                    ? State.StackItems.Reverse().Take(count).Select(i => i.StackItemId).ToArray()
                    : unitTargets.Where(t => shadow == null
                        || State.ObjectLocations[t.ObjectId].BattlefieldObjectId == shadow.Battlefield.ObjectId)
                    .Where(t => b.TargetScope switch
                {
                    CardTargetScopes.EnemyUnit => t.ControllerId != player,
                    CardTargetScopes.FriendlyUnit => t.ControllerId == player,
                    _ => true
                }).Take(count).Select(t => t.ObjectId).ToArray();
                if (targets.Length != count) continue;
                if (shadow != null && !offered.Contains((CommandTypes.RevealCard, id, "")))
                {
                    var destination = b.PlaysSourceToBaseAsUnit || b.PlaysSourceToBaseAsEquipment
                        ? "BATTLEFIELD:" + shadow.Battlefield.ObjectId : "STACK";
                    omitted.Add((new RevealCardCommand(id, no, targets, string.IsNullOrEmpty(b.Mode)
                        ? "STANDBY_REACTION" : b.Mode, ["STANDBY_REVEAL_0"], destination), "reveal"));
                }
                omitted.Add((new PlayCardCommand(id, no, targets, b.Mode), kind));
            }
        }
        foreach (var id in zones.LegendZone.Concat(zones.Base).Concat(zones.Battlefields))
        {
            var card = State.CardObjects[id];
            if (card.IsFaceDown || card.ControllerId != player) continue;
            foreach (var a in P4ActivatedAbilityCatalog.GetAll().Where(a => P4ActivatedAbilityCatalog.IsSourceCardNoForAbility(a, card.CardNo)
                && !a.PaymentOnlyResource && (!a.ExhaustsSourceAsCost || !card.IsExhausted)
                && a.RequiredTargetCount <= unitTargets.Length))
                if (!offered.Contains((CommandTypes.ActivateAbility, id, a.AbilityId)))
                    omitted.Add((new ActivateAbilityCommand(id, a.AbilityId,
                        unitTargets.Take(a.RequiredTargetCount).Select(t => t.ObjectId).ToArray()), "skill"));
            foreach (var a in P6LegendAbilityCatalog.GetImplementedLegendActionSurfaces()
                .Where(a => !a.RequiresTarget && a.SourceCardNo == card.CardNo))
                if (!offered.Contains((CommandTypes.LegendAct, id, a.AbilityId)))
                    omitted.Add((new LegendActCommand(id, a.AbilityId, []), "legend"));
        }
        if (omitted.Count > 0)
        {
            var (option, kind) = omitted.OrderBy(_ => random.Next())
                .OrderByDescending(o => o.Kind is "standby" or "reveal").First();
            var trial = await ProbePayment(engine, State, prompt, option, "missing");
            Count($"reverse/{kind}/" + (trial.Accepted ? "accepted" : trial.ErrorCode));
            if (trial.Accepted) signals.Add($"{game}/{step + 1} missing {kind}");
        }
    }
}
