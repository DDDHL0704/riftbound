using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.ConformanceTests;

public sealed partial class PromptCommandAuditTests
{
    // Keep the sampling stream separate from the game's. The same seed can be replayed
    // with a different probe budget without changing a single actual decision.
    public sealed class Walk(int seed)
    {
        private readonly CoreRuleEngine engine = new();
        private readonly Random sample = new(seed);
        private readonly Dictionary<string, long> counts = [], failures = [];
        private readonly Dictionary<string, string> examples = [];
        private readonly Dictionary<string, string> shortfalls = [];
        private readonly Dictionary<string, SubmitDeckCommand> decks = [];
        private readonly Dictionary<string, List<MatchState>> beforeDeck = [];
        private MatchState? allocationMenu;
        private int games, steps;
        public bool Passed => failures.Count == 0;
        private string Format => (seed % 3) switch { 0 => "single", 1 => "series", _ => "sealed" };
        public Task Run() => new SeriesWalk(seed).ObserveGames(Format == "sealed" ? "sealed" : "standard",
            Format != "single", Step, StandbyAction);
        public string Report() => JsonSerializer.Serialize(new { seed, format = Format, games, steps, counts, failures, examples = examples.Values, shortfalls });
        private void Count(string name, int n = 1) => counts[name] = counts.GetValueOrDefault(name) + n;

        // Hiding on a fork opens no chain. To reach the later reveal window
        // (811.1.b–d), make the actual walk play the same legal declaration.
        internal GameCommand? StandbyAction(MatchState state, ActionPromptDto prompt)
        {
            if (prompt.Candidates?.Any(a => a.Enabled && a.Action is CommandTypes.HideCard or CommandTypes.RevealCard) != true)
                return null;
            return Listed(prompt, state, allSources: true)
                .FirstOrDefault(c => c is HideCardCommand or RevealCardCommand && Try(state, prompt.PlayerId, c).Accepted);
        }

        private static (string Source, int Targets) Shape(GameCommand c) => c switch
        {
            PlayCardCommand p => (p.SourceObjectId, p.TargetObjectIds.Count),
            RefusePlayPaymentCommand p => (p.SourceObjectId, p.TargetObjectIds.Count),
            RevealCardCommand p => (p.SourceObjectId, p.TargetObjectIds.Count),
            HideCardCommand h => (h.SourceObjectId, 0),
            ActivateAbilityCommand a => (a.SourceObjectId, a.TargetObjectIds.Count),
            LegendActCommand l => (l.SourceObjectId, l.TargetObjectIds.Count),
            AssembleEquipmentCommand a => (a.SourceObjectId, 1),
            MoveUnitCommand m => (m.SourceObjectId, m.SourceObjectIds?.Count ?? 1),
            TapRuneCommand t => (t.SourceObjectIds == null ? t.SourceObjectId : "", t.SourceObjectIds?.Count ?? 1),
            RecycleRuneCommand r => (r.SourceObjectIds == null ? r.SourceObjectId : "", r.SourceObjectIds?.Count ?? 1),
            ChooseCardsCommand c1 => ("", c1.ChosenObjectIds?.Count ?? 0),
            ChooseHandCardsCommand h => ("", h.ChosenObjectIds?.Count ?? 0),
            AssignCombatDamageCommand d => ("", d.Assignments?.Select(a => a.TargetObjectId).Distinct().Count() ?? 0),
            AssignEffectDamageCommand d => ("", d.Assignments?.Count ?? 0),
            MulliganCommand m => ("", m.HandObjectIds.Count),
            _ => ("", 0)
        };

        private static string Fingerprint(GameCommand c) => Wire(c switch
        {
            PlayCardCommand {Destination:"BASE"} p => p with { Destination = "" },
            MoveUnitCommand { Destination: "BASE" } m => m with { Origin = "BATTLEFIELD" },
            _ => c
        });

        private void Issue(string kind, MatchState state, string seat, GameCommand? c, string detail)
        {
            var source = c == null ? "" : Shape(c).Source;
            var no = state.CardObjects.GetValueOrDefault(source)?.CardNo;
            var key = $"{kind} {c?.CmdType} {no} {detail}";
            failures[key] = failures.GetValueOrDefault(key) + 1;
            if (examples.ContainsKey(key)) return;
            var p = ResolutionResult.BuildPrompts(state)[seat];
            var window = state.PendingRuleChoice?.Request.Kind ?? state.PendingCardChoice?.ChoiceWindow ??
                state.PendingPayment?.PaymentWindow ?? state.PendingEffectPlay?.Parent.EffectKind ??
                state.PendingHandChoice?.ChoiceWindow ?? state.StackItems.LastOrDefault()?.EffectKind;
            var actions = string.Join(",", p.Candidates?.Where(a => a.Enabled).Select(a => a.Action) ?? []);
            var wire = c is null or SubmitDeckCommand ? "" : Wire(c);
            var reason = c is PlayCardCommand play ? engine.PreviewPlayCard(state, seat,
                new("probe", p.PromptId!, state.Tick, play)).Message : "";
            examples[key] = $"{games}/{steps} {state.Phase} {state.TimingState} {seat} {key} [{window}|{actions}] {reason} {wire}";
        }

        private IEnumerable<GameCommand> Pick(IEnumerable<GameCommand> options, string side, int limit)
        {
            foreach (var group in options.GroupBy(c => (c.CmdType, Shape(c), Variant: c switch
            {
                _ when side is "inline" or "pathInline" => ("", ""),
                PlayCardCommand p => (p.Mode, string.Join(',', p.OptionalCosts ?? [])),
                ActivateAbilityCommand a => (a.AbilityId, (a.AbilityInstanceId ?? "") + string.Join(',', a.OptionalCosts ?? [])),
                LegendActCommand l => (l.AbilityId, string.Join(',', l.OptionalCosts ?? [])),
                AssembleEquipmentCommand a => ("", string.Join(',', a.OptionalCosts ?? [])),
                HideCardCommand h => (h.OptionalCosts?.FirstOrDefault() ?? "", h.Destination),
                RevealCardCommand r => (r.Mode, string.Join(',', r.OptionalCosts ?? [])),
                PayCostCommand p => (p.PaymentChoiceIds?.FirstOrDefault() ?? "", ""),
                _ => ("", "")
            })))
            {
                var choices = group.ToArray();
                Count(side + "Pool", choices.Length);
                var cap = group.Key.CmdType is CommandTypes.TapRune or CommandTypes.RecycleRune ? 2 : limit;
                if (choices.Length > cap) sample.Shuffle(choices);
                foreach (var cmd in choices.Take(cap))
                {
                    Count(side);
                    Count(side + "." + cmd.CmdType);
                    yield return cmd;
                }
            }
        }

        internal IEnumerable<GameCommand> SamplePayments(MatchState state, ActionPromptDto prompt,
            GameCommand command, PlayCostBreakdownDto? cost, string counter = "inline")
        {
            var options = Inline(state, prompt, command, Shape(command).Source, cost);
            return options.GroupBy(o => o.Method, o => o.Command)
                .SelectMany(group => Pick(group, counter, 4));
        }

        private ResolutionResult SubmitPayment(MatchState state, ActionPromptDto prompt, GameCommand payment, string counter)
        {
            var seat = prompt.PlayerId;
            var attempt = Try(state, seat, payment);
            if (attempt.Accepted) Count(counter + "Accepted");
            else if (payment is PlayCardCommand play &&
                engine.PreviewPlayCard(state, seat, new("probe", prompt.PromptId!, state.Tick, play)).CanPay)
                Issue("quote", state, seat, payment, attempt.ErrorMessage ?? "");
            else if (attempt.ErrorCode == ErrorCodes.InsufficientCost
                || attempt.ErrorCode == ErrorCodes.InvalidTarget && MissingAbilityColor(state, prompt, payment))
                Count(counter + "Incomplete." + attempt.ErrorCode);
            else Issue("payment", state, seat, payment, attempt.ErrorCode + " " + attempt.ErrorMessage);
            return attempt;
        }

        // Every resolution is a fork of the immutable state. Neither the match
        // journal nor its RNG and prompt sequence are used for speculative actions.
        private ResolutionResult Try(MatchState state, string seat, GameCommand c)
        {
            // Only materialize projections the probe actually reads. This is the
            // public live resolver, with its normal command checks still enabled.
            using var projections = DeferredResolutionViews.DuringReplay();
            var input = state with { };
            var result = engine.ResolveAsync(input, new("probe", seat, c.CmdType), c, default).GetAwaiter().GetResult();
            if (!result.Accepted && (result.Events.Count != 0 || !ReferenceEquals(result.State, input)
                && MatchStateHasher.Hash(result.State) != MatchStateHasher.Hash(input)))
                Issue("mutation", state, seat, c, result.ErrorCode ?? "");
            return result;
        }

        private MatchSession Fork(MatchState state) => new(state with { }, engine, NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, state.SessionOptions ?? MatchSessionOptions.Default);

        private ResolutionResult? Fund(MatchState state, string seat, GameCommand c)
        {
            foreach (var kind in new[] { CommandTypes.TapRune, CommandTypes.RecycleRune })
            {
                var prompt = ResolutionResult.BuildPrompts(state)[seat];
                var ids = prompt.Candidates?.FirstOrDefault(a => a.Action == kind && a.Enabled)?.Sources;
                if (ids == null || ids.Count == 0) continue;
                var batch = ids.Select(i => i.Id).ToArray();
                var payment = Try(state, seat, kind == CommandTypes.TapRune
                    ? new TapRuneCommand(batch[0], batch) : new RecycleRuneCommand(batch[0], batch));
                if (!payment.Accepted) continue;
                state = payment.State;
                var funded = Try(state, seat, c);
                if (funded.Accepted) return funded;
            }
            return null;
        }

        // Seats choose their legal lists in SeriesWalk, including sideboarding and the
        // sealed battlefield. Reuse that exact submission at earlier prompts for the seat.
        private void Setup(MatchState state, string actor, GameCommand actual)
        {
            if (actual is ChoosePlayOrderCommand) decks.Clear();
            if (actual is SubmitDeckCommand deck)
            {
                decks[actor] = deck;
                if (beforeDeck.Remove(actor, out var earlier))
                    foreach (var s in earlier) Submit(s, actor, deck);
            }
            foreach (var (seat, prompt) in ResolutionResult.BuildPrompts(state))
            foreach (var a in (prompt.Candidates ?? []).Where(a => a.Enabled))
            {
                switch (a.Action)
                {
                    case CommandTypes.ChoosePlayOrder:
                        Submit(state, seat, new ChoosePlayOrderCommand(true));
                        Submit(state, seat, new ChoosePlayOrderCommand(false));
                        break;
                    case CommandTypes.ChooseSeriesBattlefield:
                        foreach (var field in a.Sources!) Submit(state, seat, new ChooseSeriesBattlefieldCommand(field.Id));
                        break;
                    case CommandTypes.Ready: Submit(state, seat, new ReadyCommand()); break;
                    case CommandTypes.Unready: Submit(state, seat, new UnreadyCommand()); break;
                    case CommandTypes.SubmitDeck:
                        if (decks.TryGetValue(seat, out var list))
                        {
                            if (actor == seat && actual is SubmitDeckCommand) Submit(state, seat, list);
                            else Count("unchangedDeck");
                        }
                        else
                        {
                            if (!beforeDeck.ContainsKey(seat)) beforeDeck[seat] = [];
                            beforeDeck[seat].Add(state);
                        }
                        break;
                    default: Issue("unbuilt", state, seat, null, a.Action); break;
                }
            }
            void Submit(MatchState s, string seat, GameCommand c)
            {
                var fork = Fork(s);
                var raw = JsonSerializer.SerializeToElement(c, c.GetType(), JsonSerializerOptions.Web);
                var trial = c switch
                {
                    SubmitDeckCommand d => fork.SubmitDeckAsync(seat, "probe", d, raw, default).GetAwaiter().GetResult(),
                    ReadyCommand => fork.ReadyAsync(seat, "probe", raw, default).GetAwaiter().GetResult(),
                    _ => fork.SubmitAsync(seat, "probe", c, raw, default).GetAwaiter().GetResult()
                };
                Count("setup." + c.CmdType);
                if (!trial.Accepted) Issue("setup", s, seat, c, trial.ErrorCode + " " + trial.ErrorMessage);
            }
        }

        internal void Step(int game, MatchState state, string actor, GameCommand actual, ResolutionResult result)
        {
            games = game;
            steps++;
            if (steps % 100 == 1)
                Console.WriteLine($"CHECK {seed} {games}/{steps} {state.Phase} {actual.CmdType}");
            if (state.Status != MatchStatuses.InProgress)
            {
                Setup(state, actor, actual);
                return;
            }
            if (beforeDeck.Count != 0) throw new InvalidOperationException("Missing setup submission");
            var hash = MatchStateHasher.Hash(state);
            Count("phase." + state.Phase);
            if (actual is HideCardCommand or RevealCardCommand) Count("played." + actual.CmdType);
            if (state.SpellDuelState.IsActive) Count("duel");
            if (state.BattleState.IsActive) Count("combat");
            if (state.PendingRuleChoice != null) Count("replacement");
            if (state.PendingRuleChoice != null) Count("choice." + state.PendingRuleChoice.Request.Kind);
            if (state.PriorityPlayerId is { } p && p != state.TurnPlayerId) Count("response");
            foreach (var (seat, prompt) in ResolutionResult.BuildPrompts(state))
            {
                Count("seats");
                if (seat != state.TurnPlayerId && prompt.Actionable)
                    Count("opponent." + state.Phase);
                var listed = Declarations(state, prompt).DistinctBy(Wire).ToArray();
                foreach (var a in (prompt.Candidates ?? []).Where(a => a.Enabled))
                {
                    if (a.Action == CommandTypes.RefusePlayPayment) continue;
                    if (!listed.Any(c => c.CmdType == a.Action))
                    {
                        // The shortcut redirects variable-size selections to the full play panel.
                        if (a.Action == CommandTypes.RevealCard
                            && a.Metadata?.GetValueOrDefault("sourceRequirements") is IEnumerable<IReadOnlyDictionary<string, object?>> shortcuts
                            && shortcuts.Any() && shortcuts.All(r => r.GetValueOrDefault("composable") is false
                                && listed.OfType<PlayCardCommand>().Any(p => Equals(p.SourceObjectId, r.GetValueOrDefault("sourceObjectId")))))
                            Count("fullPlayPanel");
                        else Issue("unbuilt", state, seat, null, a.Action);
                    }
                    if (a.Metadata?.GetValueOrDefault("sourceRequirements") is not IEnumerable<IReadOnlyDictionary<string, object?>> rows
                        || a.Action == CommandTypes.DeclareBattle) continue;
                    foreach (var row in rows.Where(r => r.GetValueOrDefault("composable") is true))
                        if (row.GetValueOrDefault("sourceObjectId") is string id
                            && !listed.Any(c => c.CmdType == a.Action && Shape(c).Source == id))
                            Issue("source", state, seat, null, a.Action + " " + state.CardObjects.GetValueOrDefault(id)?.CardNo);
                }
                var offered = listed.Select(Fingerprint).ToHashSet();
                foreach (var ability in listed.OfType<ActivateAbilityCommand>())
                    offered.Add(Wire(ability with { AbilityInstanceId = null }));
                var tested = new Dictionary<string, bool>();
                var usable = new HashSet<(string, string)>();
                foreach (var c in Pick(listed, "forward", 8))
                {
                    var trial = Try(state, seat, c);
                    tested[Wire(c)] = trial.Accepted;
                    var key = (c.CmdType, Shape(c).Source);
                    var quote = c is PlayCardCommand card
                        ? engine.PreviewPlayCard(state, seat, new("probe", prompt.PromptId!, state.Tick, card)) : null;
                    if (quote is { CanPay: true } && !trial.Accepted)
                        Issue("quote", state, seat, c, trial.ErrorMessage ?? "");
                    ResolutionResult? paid = null;
                    foreach (var payment in SamplePayments(state, prompt, c, quote?.Cost))
                    {
                        var wire = Wire(payment);
                        if (tested.ContainsKey(wire)) { Count("inlineShared"); continue; }
                        var attempt = SubmitPayment(state, prompt, payment, "inline");
                        tested[wire] = attempt.Accepted;
                        if (attempt.Accepted)
                        {
                            usable.Add(key);
                            paid ??= attempt;
                            Follow(attempt, payment);
                        }
                    }
                    if (!trial.Accepted && trial.ErrorCode == ErrorCodes.InsufficientCost)
                    {
                        if (paid != null) { Count("paidInline"); continue; }
                        var funded = Fund(state, seat, c);
                        if (funded == null)
                        {
                            Count("unfunded." + c.CmdType);
                            var label = c.CmdType + " " + state.CardObjects.GetValueOrDefault(key.Source)?.CardNo;
                            shortfalls.TryAdd(label, $"{games}/{steps} {quote?.Message ?? trial.ErrorMessage} {Wire(c)}");
                            continue;
                        }
                        trial = funded;
                        Count("funded");
                    }
                    if (!trial.Accepted)
                    {
                        Issue("reject", state, seat, c, trial.ErrorCode + " " + trial.ErrorMessage);
                        continue;
                    }
                    Count("accepted");
                    usable.Add(key);
                    if (Cancel(c)) CheckCancel(state, trial.State, seat, c, allocationMenu);
                    else Follow(trial, c, ParentMenu(state, trial.State, allocationMenu));
                }
                foreach (var pair in listed.Select(c => (c.CmdType, Shape(c).Source)).Distinct())
                {
                    if (usable.Contains(pair) || pair.Source == "") continue;
                    var first = listed.First(c => (c.CmdType, Shape(c).Source) == pair);
                    // 445.2.a: an effect may ask for a declaration even when its fee
                    // cannot be met. Count this separately only after the precise
                    // declared refusal actually succeeded. It is not a paid play.
                    if (state.PendingEffectPlay != null && first is PlayCardCommand play
                        && listed.OfType<RefusePlayPaymentCommand>().Any(r => Wire(r.AsPlayCard()) == Wire(play)
                            && tested.GetValueOrDefault(Wire(r))))
                    {
                        Count("refusalOnly");
                        continue;
                    }
                    Issue("unusable", state, seat, first, "");
                }
                foreach (var c in Pick(Independent(state, seat).DistinctBy(Wire), "reverse", 3))
                {
                    if (tested.TryGetValue(Wire(c), out var accepted))
                    {
                        Count("shared");
                        if (accepted) Count("sharedAccepted");
                        continue;
                    }
                    var trial = Try(state, seat, c);
                    if (!trial.Accepted) continue;
                    Count("reverseAccepted");
                    if (offered.Contains(Fingerprint(c))) continue;
                    // A live session also enforces the order of target selection
                    // and payment (403–405). Check that boundary with the same command.
                    var raw = JsonSerializer.SerializeToElement(c, c.GetType(), JsonSerializerOptions.Web);
                    var live = Fork(state).SubmitAsync(seat, "probe", c, raw, default).GetAwaiter().GetResult();
                    if (!live.Accepted)
                    {
                        Count("session." + live.ErrorCode + "." + c.CmdType);
                        if (live.Events.Count != 0 || MatchStateHasher.Hash(live.State) != hash)
                            Issue("mutation", state, seat, c, live.ErrorCode ?? "");
                        continue;
                    }
                    if (c is PlayCardCommand { RepeatChoices: null } simple
                        && SameExplicitRepeat(state, seat, simple, trial, listed))
                    {
                        Count("explicitRepeat");
                        continue;
                    }
                    if (c is PlayCardCommand { TargetObjectIds.Count: 0, Destination: "BASE" or "" } empty
                        && SameEmptyMove(state, seat, empty, trial, listed))
                    {
                        Count("emptyMove");
                        continue;
                    }
                    if (c is PlayCardCommand { TargetObjectIds.Count: > 0 } play)
                    {
                        if (offered.Contains(Fingerprint(play with { TargetObjectIds = [] }))
                            && OffersAtResolution(state, seat, play, trial))
                        {
                            Count("deferred");
                            continue;
                        }
                        if (ListedTuple(state, prompt, play))
                        {
                            Count("outsideSample");
                            continue;
                        }
                    }
                    if (c is RevealCardCommand reveal)
                    {
                        if (reveal.TargetObjectIds.Count > 0
                            && offered.Contains(Fingerprint(reveal with { TargetObjectIds = [] }))
                            && OffersAtResolution(state, seat, reveal.SourceObjectId, reveal.TargetObjectIds,
                                reveal with { TargetObjectIds = [] }, trial))
                        {
                            Count("deferredReveal");
                            continue;
                        }
                        // 811.1.d: both commands play the face-down card. Require the same result and events.
                        if (listed.OfType<PlayCardCommand>().Any(p => p.SourceObjectId == reveal.SourceObjectId
                            && p.TargetObjectIds.SequenceEqual(reveal.TargetObjectIds)
                            && SameResult(Try(state, seat, p), trial)))
                        {
                            Count("fullPlay");
                            continue;
                        }
                    }
                    Issue("missing", state, seat, c, "");
                }
            }
            // Only the accepted walk action can advance the menu across steps.
            allocationMenu = ParentMenu(state, result.State, allocationMenu);
            if (hash != MatchStateHasher.Hash(state)) throw new InvalidOperationException("Probe changed walk position");
        }

        private static bool SameResult(ResolutionResult first, ResolutionResult second)
            => first.Accepted && second.Accepted && MatchStateHasher.Hash(first.State) == MatchStateHasher.Hash(second.State)
                && MatchStateHasher.HashValue(first.Events) == MatchStateHasher.HashValue(second.Events);

        // A different trigger may ask for payment before the preselection
        // is checked. Compare both actual continuations for every offered answer.
        private bool SameAfterOrder(ResolutionResult plain, ResolutionResult hinted)
        {
            if (SameResult(plain, hinted)) return true;
            if (!plain.Accepted || !hinted.Accepted
                || MatchStateHasher.HashValue(plain.Events) != MatchStateHasher.HashValue(hinted.Events)) return false;
            var prompt = plain.Prompts.Values.FirstOrDefault(p => p.Actionable && p.Actions.Contains(CommandTypes.PayCost));
            if (prompt == null) return false;
            var other = hinted.Prompts[prompt.PlayerId];
            var payments = Answers(prompt, plain.State).OfType<PayCostCommand>().ToArray();
            return payments.Length > 0 && payments.Select(Wire).SequenceEqual(Answers(other, hinted.State).OfType<PayCostCommand>().Select(Wire))
                && payments.All(p => SameResult(Try(plain.State, prompt.PlayerId, p), Try(hinted.State, prompt.PlayerId, p)));
        }

        // CN 355.17.a, 356.4. The row is a union. A price for one
        // destination or target cannot be attached to every other one.
        private bool CompatiblePayment(MatchState s, ActionPromptDto prompt, PlayCardCommand play, HashSet<(string, string)> offeredFees)
        {
            const string fieldCost = "BATTLEFIELD_UNIT_PLAY:";
            const string cut = "SPELL_POWER_REDUCTION:";
            var selected = play.OptionalCosts ?? [];
            PlayCostQuoteDto Quote(PlayCardCommand declaration) =>
                engine.PreviewPlayCard(s, prompt.PlayerId, new("probe", prompt.PromptId!, s.Tick, declaration));
            if (s.PendingEffectPlay == null)
            {
                var fee = play.Destination.StartsWith("BATTLEFIELD:", StringComparison.Ordinal)
                    ? fieldCost + play.Destination["BATTLEFIELD:".Length..] : "";
                if (selected.Any(id => id.StartsWith(fieldCost, StringComparison.Ordinal) && id != fee)) return false;
                if (fee.Length > 0 && offeredFees.Contains((play.SourceObjectId, fee)) && !selected.Contains(fee)
                    && !Quote(play).IsValid && Quote(play with { OptionalCosts = [..selected, fee] }).IsValid) return false;
            }
            if (selected.FirstOrDefault(id => id.StartsWith(cut, StringComparison.Ordinal)) is { } split)
            {
                var plain = Quote(play with { OptionalCosts = selected.Where(id => id != split).ToArray() });
                if (plain.Cost is { } cost && cost.SpellPowerReductionChoices?.Any(c => c.Id == split) != true) return false;
            }
            return true;
        }

        private IEnumerable<GameCommand> Declarations(MatchState s, ActionPromptDto prompt)
        {
            var offered = Offered(s, prompt).ToArray();
            var fees = offered.OfType<PlayCardCommand>().SelectMany(p => (p.OptionalCosts ?? [])
                .Where(id => id.StartsWith("BATTLEFIELD_UNIT_PLAY:", StringComparison.Ordinal))
                .Select(id => (p.SourceObjectId, id))).ToHashSet();
            foreach (var c in offered)
            {
                if (c is PlayCardCommand play && !CompatiblePayment(s, prompt, play, fees))
                {
                    Count("conditionalFee");
                    continue;
                }
                // The refusal prompt explicitly requires a nonzero final resource price.
                if (c is RefusePlayPaymentCommand r &&
                    engine.PreviewPlayCard(s, prompt.PlayerId, new("probe", prompt.PromptId!, s.Tick, r.AsPlayCard())).Cost
                        is { Mana: 0, GenericPower: 0 } fee && fee.PowerByTrait.Values.All(x => x == 0))
                {
                    Count("zeroPrice");
                    continue;
                }
                yield return c;
            }
        }

        // 355.13 allows zero targets. A destination still appears on the stack
        // for an explicit choice. Verify the actual result after both players pass.
        private bool SameEmptyMove(MatchState state, string seat, PlayCardCommand empty,
            ResolutionResult submitted, IEnumerable<GameCommand> listed)
        {
            if (!CardBehaviorRegistry.ForCardNo(empty.CardNo).Any(b => b.Mode == empty.Mode
                && b.AnyNumberOfTargets && b.MovesTargetsToChosenLocation)) return false;
            var full = listed.OfType<PlayCardCommand>().FirstOrDefault(p => p.SourceObjectId == empty.SourceObjectId
                && p.Destination.Length > 0 && Wire(p with { Destination = empty.Destination }) == Wire(empty));
            if (full == null) return false;
            var other = Try(state, seat, full);
            for (var i = 0; i < state.Seats.Count; i++)
            {
                if (!other.Accepted || !submitted.Accepted || other.State.PriorityPlayerId is not { } player
                    || player != submitted.State.PriorityPlayerId) return false;
                submitted = Try(submitted.State, player, new PassPriorityCommand());
                other = Try(other.State, player, new PassPriorityCommand());
            }
            return other.Accepted && submitted.Accepted && !submitted.State.StackItems.Any(i => i.SourceObjectId == empty.SourceObjectId)
                && MatchStateHasher.Hash(other.State) == MatchStateHasher.Hash(submitted.State);
        }

        // An omitted repeat defaults to the original choices. The prompt names
        // each execution explicitly (820.2). Verify both actual plays, including
        // what they spent and the complete events, before treating them as one.
        internal bool SameExplicitRepeat(MatchState state, string seat, PlayCardCommand simple,
            ResolutionResult submitted, IEnumerable<GameCommand> listed)
        {
            foreach (var full in listed.OfType<PlayCardCommand>().Where(p => p.SourceObjectId == simple.SourceObjectId
                && p.RepeatChoices is { Count: > 0 } && Fingerprint(p with { RepeatChoices = null }) == Fingerprint(simple)))
            {
                var other = Try(state, seat, full);
                if (other.Accepted && MatchStateHasher.Hash(other.State) == MatchStateHasher.Hash(submitted.State)
                    && MatchStateHasher.HashValue(other.Events) == MatchStateHasher.HashValue(submitted.Events)) return true;
            }
            return false;
        }

        private static bool ListedTuple(MatchState s, ActionPromptDto prompt, PlayCardCommand play)
        {
            var action = prompt.Candidates?.FirstOrDefault(a => a.Enabled && a.Action == CommandTypes.PlayCard);
            if (action?.Metadata?.GetValueOrDefault("sourceRequirements") is not IEnumerable<IReadOnlyDictionary<string, object?>> rows)
                return false;
            var sources = rows.Where(r => r.GetValueOrDefault("composable") is true && Equals(r["sourceObjectId"], play.SourceObjectId))
                .Select(r => JsonSerializer.SerializeToElement(r, JsonSerializerOptions.Web)).ToArray();
            return sources.SelectMany(row => Plays(row, sources, s, true, play.TargetObjectIds))
                .Any(c => Fingerprint(c) == Fingerprint(play));
        }

        // Unit entry skills can accept early targets. Prove that the ordinary
        // untargeted play reaches a prompt accepting exactly the same selection.
        internal bool OffersAtResolution(MatchState s, string player, PlayCardCommand early, ResolutionResult submitted)
            => OffersAtResolution(s, player, early.SourceObjectId, early.TargetObjectIds, early with { TargetObjectIds = [] }, submitted);

        private bool OffersAtResolution(MatchState s, string player, string entered, IReadOnlyList<string> targets,
            GameCommand untargeted, ResolutionResult submitted)
        {
            var trial = Try(s, player, untargeted);
            // CN 355.5.b: PERMANENT_CONFIRMED echoes the preselection even if
            // the later trigger cannot use it. Compare every other event field.
            string Effects(ResolutionResult r) => MatchStateHasher.HashValue(r.Events.Select(e => new
            {
                e.Kind, e.Description, e.ObjectRefs,
                Payload = e.Payload.Where(kv => kv.Key != "targetObjectIds" || e.Kind != "PERMANENT_CONFIRMED"
                    || !Equals(e.Payload.GetValueOrDefault("sourceObjectId"), entered)).ToArray()
            }).ToArray());
            if (trial.Accepted && MatchStateHasher.Hash(trial.State) == MatchStateHasher.Hash(submitted.State)
                && Effects(trial) == Effects(submitted)) return true;
            // 355.5.b, 383.3.d: a trailing target can belong to the observer
            // of the play. Don't satisfy it with a different trigger's menu.
            var source = entered;
            if (targets is [var target])
            {
                bool Requested(UnitPlayMightContext? context) => context?.PlayedUnit.ObjectId == entered
                    && context.RequestedTarget?.ObjectId == target;
                source = submitted.State.TriggerQueue.FirstOrDefault(t => Requested(t.UnitPlayMight))?.SourceObjectId
                    ?? submitted.State.StackItems.FirstOrDefault(i => Requested(i.UnitPlayMight))?.SourceObjectId
                    ?? source;
            }
            for (int n = 0; trial.Accepted && n < 24; n++)
            {
                s = trial.State;
                if (s.StackItems.Any(i => i.SourceObjectId == source
                    && i.TargetObjectIds.SequenceEqual(targets))) return true;
                if (s.PendingCardChoice is { } q && q.PlayerId == player)
                {
                    var choices = Answers(trial.Prompts[player], s).OfType<ChooseCardsCommand>();
                    if (q.SourceObjectId == source)
                        return choices.Any(a => a.ChosenObjectIds?.SequenceEqual(targets) == true
                            && Try(s, player, a).Accepted);
                    if (q.ChoiceWindow != "TRIGGER_CONFIRMATION" || choices.FirstOrDefault() is not { } other) return false;
                    trial = Try(s, player, other);
                    continue;
                }
                var ordering = trial.Prompts.Values.FirstOrDefault(p => p.Actionable && p.Actions.Contains(CommandTypes.OrderTriggers));
                if (ordering != null && Answers(ordering, s).OfType<OrderTriggersCommand>().FirstOrDefault() is { } order)
                {
                    // CN 355.5.b. An early hint may remain on a placeholder until
                    // ordering. It is inert only if every offered order leads to
                    // exactly the same confirmation state and events without it.
                    if (n == 0 && submitted.State.StackItems.Any(i => i.PermanentPlayTargetsPending
                            && i.SourceObjectId == entered && i.TargetObjectIds.SequenceEqual(targets)
                            && submitted.State.TriggerQueue.Any(t => t.PermanentPlayStackItemId == i.StackItemId))
                        && Effects(trial) == Effects(submitted)
                        && Answers(ordering, s).OfType<OrderTriggersCommand>()
                            .All(o => SameAfterOrder(Try(s, ordering.PlayerId, o), Try(submitted.State, ordering.PlayerId, o))))
                        return true;
                    trial = Try(s, ordering.PlayerId, order);
                    continue;
                }
                if (s.PriorityPlayerId is not { } p) return false;
                trial = Try(s, p, new PassPriorityCommand());
            }
            return false;
        }

        private static bool Cancel(GameCommand cmd) => cmd is PayCostCommand p
            && p.PaymentChoiceIds?.Any(x => x.StartsWith("CANCEL_", StringComparison.Ordinal)) == true;

        private static bool HasCancel(MatchState s) =>
            s.PendingRuleChoice?.Request.Options.Any(o => o.Id.StartsWith("CANCEL_", StringComparison.Ordinal)) == true;

        // Cancelling any quantity or its confirmation returns to the original
        // payment menu, never to an intermediate range (371.2, 445.2).
        private static MatchState? ParentMenu(MatchState from, MatchState to, MatchState? menu)
            => !HasCancel(to) ? null : HasCancel(from) ? menu : from;

        private void CheckCancel(MatchState from, MatchState to, string seat, GameCommand c, MatchState? menu)
        {
            // Selection receipts and the new prompt id can change. The board, resources
            // and previously available alternatives must survive backing out of allocation.
            static string Facts(MatchState s)
            {
                s = s.PendingRuleChoice?.Request.Preview ?? s;
                return MatchStateHasher.HashValue(new { s.CardObjects, s.ObjectLocations, s.PlayerZones, s.RunePools,
                    s.PlayerScores, s.PlayerExperience, s.BattlefieldStates });
            }
            static string Choices(RuleChoiceRequest q) => MatchStateHasher.HashValue(new { q.PlayerId, q.Kind, q.Options });
            Count("cancel");
            if (to.PendingRuleChoice?.Request is not { } next || HasCancel(to) || next.PlayerId != seat)
                Issue("cancel", from, seat, c, "no parent menu");
            else if (Facts(menu ?? from) != Facts(to))
                Issue("cancel", from, seat, c, "position changed " + menu?.PendingRuleChoice?.Request.Kind);
            else if (menu?.PendingRuleChoice?.Request is { } first && Choices(first) != Choices(next))
                Issue("cancel", from, seat, c, $"options changed {first.Kind} -> {next.Kind}");
        }

        internal void Follow(ResolutionResult result, GameCommand origin, MatchState? initialMenu = null)
        {
            if (origin is SurrenderCommand) return;
            // Explore sibling answers, then finish each selected path even if the branch budget is exhausted.
            var siblings = 48;
            Visit(result, 0, initialMenu);
            void Visit(ResolutionResult current, int depth, MatchState? menu)
            {
                var s = current.State;
                if (s.Status != MatchStatuses.InProgress || !CoreRuleEngine.IsChainUnfinished(s)) return;
                if (s.PendingRuleChoice is { } q) Count("pathChoice." + q.Request.Kind);
                if (depth >= 64) { Issue("depth", s, s.ActivePlayerId, origin, "64"); return; }
                var progressed = false;
                foreach (var prompt in current.Prompts.Values.Where(p => p.Actionable))
                {
                    var seat = prompt.PlayerId;
                    if (prompt.Candidates?.Any(a => a.Enabled && a.Action == CommandTypes.PassPriority) == true)
                    {
                        var passed = Try(s, seat, new PassPriorityCommand());
                        Count("path.PASS_PRIORITY");
                        if (!passed.Accepted) Issue("path", s, seat, new PassPriorityCommand(), passed.ErrorMessage ?? "");
                        else Visit(passed, depth + 1, null);
                        return;
                    }
                    var options = s.PendingEffectPlay != null || prompt.Actions.Contains(CommandTypes.AssignEffectDamage)
                        ? Declarations(s, prompt).Where(c => c is ChooseCardsCommand or ChooseHandCardsCommand
                            or PayCostCommand or OrderTriggersCommand or AssignEffectDamageCommand
                            or PlayCardCommand or RefusePlayPaymentCommand)
                        : Answers(prompt, s);
                    var all = options.DistinctBy(Wire).OrderByDescending(Cancel).ToArray();
                    Count("pathPool", all.Length);
                    foreach (var c in all)
                    {
                        if (progressed && !Cancel(c) && siblings <= 0) continue;
                        if (progressed) siblings--;
                        Count("path." + c.CmdType);
                        var trial = Try(s, seat, c);
                        if (!trial.Accepted && trial.ErrorCode == ErrorCodes.InsufficientCost)
                        {
                            var quote = c is PlayCardCommand card
                                ? engine.PreviewPlayCard(s, seat, new("probe", prompt.PromptId!, s.Tick, card)) : null;
                            if (quote is { CanPay: true }) Issue("quote", s, seat, c, trial.ErrorMessage ?? "");
                            // A later play can also use a resource ability, e.g. Lux, in
                            // its payment. Keep following a paid path before testing refusal.
                            ResolutionResult? funded = null;
                            foreach (var paid in SamplePayments(s, prompt, c, quote?.Cost, "pathInline"))
                            {
                                var attempt = SubmitPayment(s, prompt, paid, "pathInline");
                                if (!attempt.Accepted) continue;
                                if (funded == null) funded = attempt;
                                else if (siblings > 0)
                                {
                                    siblings--;
                                    Visit(attempt, depth + 1, null);
                                }
                            }
                            funded ??= Fund(s, seat, c);
                            if (funded == null)
                            {
                                Count("pathUnfunded");
                                if (s.PendingEffectPlay != null && c is PlayCardCommand &&
                                    all.OfType<RefusePlayPaymentCommand>().Any(r => Wire(r.AsPlayCard()) == Wire(c)
                                        && Try(s, seat, r).Accepted)) Count("pathRefusalAvailable");
                                var label = "path " + c.CmdType + " " + s.CardObjects.GetValueOrDefault(Shape(c).Source)?.CardNo;
                                shortfalls.TryAdd(label, $"{games}/{steps} {quote?.Message ?? trial.ErrorMessage} {Wire(c)}");
                                continue;
                            }
                            trial = funded;
                        }
                        if (!trial.Accepted)
                        {
                            Issue("path", s, seat, c, trial.ErrorCode + " " + trial.ErrorMessage);
                            continue;
                        }
                        if (Cancel(c)) { CheckCancel(s, trial.State, seat, c, menu); continue; }
                        progressed = true;
                        Visit(trial, depth + 1, ParentMenu(s, trial.State, menu));
                    }
                }
                if (!progressed)
                    Issue("blocked", s, s.ActivePlayerId, origin, s.PendingRuleChoice?.Request.Kind ??
                        s.PendingCardChoice?.ChoiceWindow ?? s.PendingPayment?.PaymentWindow ?? s.PendingHandChoice?.ChoiceWindow ?? "chain");
            }
        }
    }
}
