import { anyPowerFrom, choiceObjectIds, detailAt, initialSelection, isRecycle, isTap, legendRunes, powerFrom, powerTraitLabel, printedTraits, recyclesByLoss, traitColor, withLegend, type ActionStep, type ObjectAction, type Selection } from "../../game/actions";
import type { Choice, PlayCostQuote } from "../../game/types";

/** `group` holds extra units moving together with the source (one destination, CN 144.3). */
export type Pick = {
  action: ObjectAction;
  sel: Selection;
  step: number;
  group: string[];
  /** Total recycled power the server's cost quote says this play needs (target taxes included). */
  powerNeed?: number;
  /** The costs that quote was for; once the player changes them, the figure no longer holds and is asked again. */
  quotedCosts?: string[];
  /** The colors that power may have, by the quote; empty when any will do. */
  powerTraits?: string[];
  /** What the quote says is missing that recycled runes cannot give ("2 点法力"). */
  lacks?: string[];
  /** The server's reason when it turns the play down and no figure says why. */
  refused?: string;
  /** The play's whole cost as the quote counts it ("3 法力 + 2 符能"), for the bar's title. */
  costText?: string;
  /**
   * The answer given at each step so far, so any step can be taken back: null for an optional step the player
   * left empty, false for one left empty by itself (see `skipDeadTargets`), which has nothing to take back.
   */
  trail?: (string | null | false)[];
};

/** An action and what is chosen for it so far: all that narrowing the next step needs, for the table and the practice opponent. */
type Chosen = { action: ObjectAction; sel: Selection };

/** Prefix of the pseudo-choices that add or remove a unit from a group move. */
export const GROUP = "__unit:";
/** Optional costs of which a play takes at most one. */
const EXCLUSIVE_COST_PREFIXES = ["SHOWCASE:"];
export const TARGETED_SPELL_REDUCTION = "TARGETED_SPELL_REDUCTION:";
export const BOON_PLAY_COST = "BOON_PLAY_COST:";

/** Mirrors an entry of the requirement's `boonAdditionalCostGroups`: one unit whose boons may pay. */
export type BoonCostGroup = { choiceId: string; choicePrefix: string; sourceObjectId: string; maximumCount: number; maximumTotalCount?: number | null };

export function boonGroups(action: ObjectAction): BoonCostGroup[] {
  return action.requirement?.boonAdditionalCostGroups ?? [];
}

const HASTE_READY = "HASTE_READY";

/**
 * Mirrors an entry of the requirement's `optionalCostReductionGroups`: a unit such as 伊泽瑞尔 that takes 1 mana
 * or 1 power off an optional extra cost (急速, 回响). While that cost is paid the server takes exactly one choice
 * of the group and refuses the play without one (CN 356.4.c); `requiresOneOfOptionalCostSelections` lists the
 * cost sets the group reduces.
 */
type ReductionGroup = { choiceIds: string[]; requiresOneOfOptionalCostSelections?: string[][] };

function reductionGroups(action: ObjectAction): ReductionGroup[] {
  return action.requirement?.optionalCostReductionGroups ?? [];
}

const reduces = (g: ReductionGroup, chosen: string[]) =>
  (g.requiresOneOfOptionalCostSelections ?? []).some((set) => set.length > 0 && set.every((id) => chosen.includes(id)));

/** A reduction group's choices exclude each other, so they read as radio buttons. */
export function isReductionChoice(action: ObjectAction, id: string) {
  return reductionGroups(action).some((g) => g.choiceIds.includes(id));
}

/** Keeps each reduction group in step with the costs chosen: one choice while its cost is paid (the first unless the player switched), none otherwise. */
function withReductions(action: ObjectAction, chosen: string[]): string[] {
  let out = chosen;
  for (const g of reductionGroups(action)) {
    const own = out.filter((c) => g.choiceIds.includes(c));
    const rest = out.filter((c) => !g.choiceIds.includes(c));
    if (!reduces(g, rest)) out = rest;
    else {
      // Rune payments stay last, as everywhere else.
      const runes = rest.filter((c) => isTap(c) || isRecycle(c));
      out = [...rest.filter((c) => !isTap(c) && !isRecycle(c)), own[own.length - 1] ?? g.choiceIds[0], ...runes];
    }
  }
  return out;
}

/**
 * Power the chosen 急速 adds beyond the printed cost, after a reduction taken in power and pool power the printed
 * cost leaves over. Only counted when 急速 asks for the printed cost's color (千尾监视者: blue and blue); otherwise
 * the server's quote names what is missing.
 */
function hastePower(pick: Pick) {
  const req = pick.action.requirement ?? {};
  const chosen = pick.sel.optionalCosts;
  const trait: string = req.hasteReadyPowerTrait ?? "";
  const traits: string[] = req.printedPowerTraits ?? [];
  if (!chosen.includes(HASTE_READY) || (trait && traits.length && !traits.includes(trait))) return 0;
  const hasteGroups = reductionGroups(pick.action).filter((g) => g.requiresOneOfOptionalCostSelections?.some((set) => set.includes(HASTE_READY)));
  const cut = chosen.filter((c) => c.includes(":POWER") && hasteGroups.some((g) => g.choiceIds.includes(c))).length;
  const pool = (trait ? Number(req.availablePowerByTrait?.[trait] ?? 0) : Number(req.availablePower ?? 0)) + Number(req.availableRainbowPower ?? 0);
  const spare = Math.max(0, pool - (Number(req.printedPowerCost ?? 0) - pick.action.powerShortfall));
  return Math.max(0, Number(req.hasteReadyPowerCost ?? 0) - cut - spare);
}

/** Recycles enough runes of the cost's color for `need` power, and drops ones no longer needed, newest first. */
function fitRecycles(pick: Pick, chosen: string[], need: number): string[] {
  const p: Pick = { ...pick, sel: { ...pick.sel, optionalCosts: chosen } };
  let out = chosen;
  for (const id of recyclesByLoss(payingRecycles(p).map((c) => c.id), pick.action.taps)) {
    if (providedPower(p, out) >= need) break;
    if (!out.includes(id)) out = [...out, id];
  }
  for (let last = out.filter(isRecycle).pop(); last && providedPower(p, out.filter((c) => c !== last)) >= need; last = out.filter(isRecycle).pop())
    out = out.filter((c) => c !== last);
  return out;
}

/**
 * The key shared by optional costs that exclude each other, or null. A showcase takes one card; a
 * targeted spell reduction ("TARGETED_SPELL_REDUCTION:<source>:MANA|POWER") takes one dimension per
 * source; boons that ignore the base cost may come from one unit only.
 */
export function exclusiveKey(action: ObjectAction, id: string): string | null {
  const prefix = EXCLUSIVE_COST_PREFIXES.find((p) => id.startsWith(p));
  if (prefix) return prefix;
  if (id.startsWith(TARGETED_SPELL_REDUCTION)) return id.slice(0, id.lastIndexOf(":") + 1);
  if (id.startsWith(BOON_PLAY_COST) && boonGroups(action).some((g) => g.maximumTotalCount === 1)) return BOON_PLAY_COST;
  return null;
}

/** Toggles one optional cost, dropping any it excludes. */
export function toggleCost(pick: Pick, id: string): string[] {
  const chosen = pick.sel.optionalCosts;
  const group = reductionGroups(pick.action).find((g) => g.choiceIds.includes(id));
  // A reduction is switched, never cleared: one of its group must stay picked while its cost is paid.
  if (group && chosen.includes(id)) return chosen;
  const key = group ? null : exclusiveKey(pick.action, id);
  const next = chosen.includes(id)
    ? chosen.filter((c) => c !== id)
    : [...chosen.filter((c) => !(group ? group.choiceIds.includes(c) : key && c.startsWith(key))), id];
  const paid = withReductions(pick.action, next);
  // A targeted reduction switched to or from power leaves that much less or more to recycle.
  if (id.startsWith(TARGETED_SPELL_REDUCTION)) return fitRecycles(pick, paid, neededPower(pick) + powerCut(chosen) - powerCut(paid));
  if ((id === HASTE_READY || group) && pick.powerNeed == null) return fitRecycles(pick, paid, neededPower({ ...pick, sel: { ...pick.sel, optionalCosts: paid } }));
  return paid;
}

/** Power the targeted reductions among the chosen costs take off, 1 each. */
const powerCut = (chosen: string[]) => chosen.filter((c) => c.startsWith(TARGETED_SPELL_REDUCTION) && c.endsWith(":POWER")).length;

/**
 * A spell aimed at 艾瑞莉娅 costs 1 mana or 1 power less. Where the runes there are to recycle do not cover its power, that
 * is taken in power from the start: left to choose, the server goes by the pool as it stands and does not see that
 * runes could be tapped for the mana.
 */
export function withPowerCut(pick: Pick): Pick {
  const { action, sel } = pick;
  const gap = action.powerShortfall - powerFrom(action.requirement, sel.optionalCosts);
  if (gap <= 0) return pick;
  const cuts = offeredCosts(pick).filter((c) => powerCut([c.id])).slice(0, gap).map((c) => c.id);
  return cuts.length ? { ...pick, sel: { ...sel, optionalCosts: [...cuts, ...sel.optionalCosts] } } : pick;
}

/** A chosen target is offered again only when the play may hit one unit more than once (星落 OGN·029). */
export function targetTaken(pick: Pick, id: string) {
  return pick.sel.targets.includes(id) && !pick.action.requirement?.allowsRepeatedTargets;
}

/** Every unit the selection targets, in any mode. */
function chosenTargets(sel: Selection) {
  return new Set([...sel.targets, ...Object.values(sel.modeTargets ?? {}).flat()]);
}

/**
 * The optional costs worth offering once the targets are known: a targeted spell reduction only
 * applies when the spell targets its unit, and the server rejects it otherwise. A boon group with
 * more than one boon to spend gets a stepper instead of a checkbox (see `boonSteppers`).
 */
export function offeredCosts(pick: Pick): Choice[] {
  const targets = chosenTargets(pick.sel);
  const steppers = new Set(boonSteppers(pick.action).map((g) => g.choiceId));
  // A reduction shows only while the cost it reduces is chosen.
  const idle = new Set(reductionGroups(pick.action).filter((g) => !reduces(g, pick.sel.optionalCosts)).flatMap((g) => g.choiceIds));
  return pick.action.optionalCosts.filter((c) => {
    if (steppers.has(c.id) || idle.has(c.id)) return false;
    if (!c.id.startsWith(TARGETED_SPELL_REDUCTION)) return true;
    return (c.objectIds ?? []).some((id) => targets.has(id));
  });
}

/** Boon groups the player may spend several boons from, each one lowering the cost. */
export function boonSteppers(action: ObjectAction): BoonCostGroup[] {
  return boonGroups(action).filter((g) => g.maximumCount > 1 && g.maximumTotalCount !== 1);
}

/** Drops costs no longer offered (a reduction for a unit the player stopped targeting). */
export function offeredSelection(pick: Pick): Selection {
  const offered = new Set(offeredCosts(pick).map((c) => c.id));
  const kept = pick.sel.optionalCosts.filter((c) => !c.startsWith(TARGETED_SPELL_REDUCTION) || offered.has(c));
  return kept.length === pick.sel.optionalCosts.length ? pick.sel : { ...pick.sel, optionalCosts: kept };
}

/**
 * A step the player may answer ahead of the current one. 残酷复活 takes the unit to destroy first just as well as the
 * one to bring back, by a click on it or by dropping the card there: either then narrows the other.
 */
export function aheadStep(pick: Pick): ActionStep | undefined {
  const { steps, requirement } = pick.action;
  if (steps[pick.step]?.role !== "target" || !requirement?.targetObjectIdsByAdditionalCost) return undefined;
  return steps.slice(pick.step + 1).find((s) => s.role === "cost");
}

/** Steps in the order an action asks for them: what it costs comes last. */
const inTurn = (steps: ActionStep[]) => [...steps].sort((a, b) => Number(a.role === "cost") - Number(b.role === "cost"));

/**
 * Applies one choice to a pick, returning the next pick (pure, so drops and clicks share it). A step answered ahead
 * of its turn moves up, so the trail keeps the order the answers came in.
 */
export function applyChoice(pick: Pick, step: ActionStep, choiceId: string): Pick {
  const sel: Selection = { ...pick.sel, targets: [...pick.sel.targets], movements: [...(pick.sel.movements ?? [])] };
  if (step.role === "destination") sel.destination = choiceId;
  else if (step.role === "move") sel.movements!.push(choiceId);
  // Cost steps add up when a cost takes several options; rune payments stay last.
  else if (step.role === "cost")
    sel.optionalCosts = [...sel.optionalCosts.filter((c) => !isTap(c) && !isRecycle(c)), choiceId, ...sel.optionalCosts.filter((c) => isTap(c) || isRecycle(c))];
  else if (step.mode) sel.modeTargets = { ...sel.modeTargets, [step.mode]: [...(sel.modeTargets?.[step.mode] ?? []), choiceId] };
  else sel.targets.push(choiceId);
  const { steps } = pick.action;
  const action = steps[pick.step] === step ? pick.action : { ...pick.action, steps: [...steps.slice(0, pick.step), step, ...steps.slice(pick.step).filter((s) => s !== step)] };
  return { ...pick, action, sel, step: pick.step + 1, trail: [...(pick.trail ?? []), choiceId] };
}

/** Leaves the current optional step empty; `auto` when no choice could be made there. */
export function skipped(pick: Pick, auto = false): Pick {
  return { ...pick, step: pick.step + 1, trail: [...(pick.trail ?? []), auto ? false : null] };
}

/**
 * What still goes with the answers so far where the unit destroyed to pay decides which targets the play can take
 * (残酷复活 brings back one that costs no more): the server lists the targets of each. Null when it lists none.
 */
function paidOptions(pick: Chosen, step: ActionStep | undefined): Choice[] | null {
  const byCost: Record<string, string[]> | undefined = pick.action.requirement?.targetObjectIdsByAdditionalCost;
  if (!byCost || (step?.role !== "target" && step?.role !== "cost")) return null;
  if (step.role === "cost") return step.choices.filter((c) => pick.sel.targets.every((id) => byCost[c.id]?.includes(id)));
  const paid = [...pick.action.requiredCosts, ...pick.sel.optionalCosts].find((id) => byCost[id]);
  return paid ? step.choices.filter((c) => byCost[paid].includes(c.id)) : step.choices;
}

/**
 * What a target step may take, from the server's list of every legal target combination (#734): the cards that
 * extend the targets chosen so far into one of them, and whether the chosen ones already form one, so the step
 * may stay empty. Targets go to the server as one ordered list, so the next one lands at `targets.length`
 * whatever earlier steps were left out. Null when the step is no plain target step or the server lists nothing:
 * an empty list means the targets constrain nothing between them (星落 may hit any unit twice); a play is
 * only offered when it has a legal target, so empty never means "none". A target tied to the cost that pays for it,
 * and that cost, go by the server's list of those pairs instead.
 */
export function targetOptions(pick: Chosen, step: ActionStep | undefined): { choices: Choice[]; canSkip: boolean } | null {
  const paid = paidOptions(pick, step);
  if (paid) return { choices: paid, canSkip: !step?.required };
  const listed: string[][] | undefined = pick.action.requirement?.legalTargetSelections;
  if (step?.role !== "target" || step.mode || !Array.isArray(listed) || !listed.length) return null;
  const chosen = pick.sel.targets;
  const fits = listed.filter((s) => chosen.every((id, k) => s[k] === id));
  const next = new Set(fits.filter((s) => s.length > chosen.length).map((s) => s[chosen.length]));
  return { choices: step.choices.filter((c) => next.has(c.id)), canSkip: fits.some((s) => s.length === chosen.length) };
}

/** Places every listed object can go, or null for none listed. */
function sharedPlaces(perTarget: Record<string, Choice[]>, ids: string[]) {
  return ids.reduce<Set<string> | null>((acc, id) => {
    const own = new Set(perTarget[id].map((d) => d.id));
    return acc ? new Set([...acc].filter((d) => own.has(d))) : own;
  }, null);
}

/**
 * A step's choices that go with the places of the targets chosen so far, where the server lists each target's
 * places: where moving targets can all go (#478), or the battlefield all targets must share (灼热焦土). A target
 * must still share a place with the earlier ones, and the place chosen must suit them all. Targets that each go their
 * own way (虚空来袭) share nothing: a move takes the places of the unit chosen right before it.
 */
export function placeFiltered(pick: Chosen, step: ActionStep | undefined, choices: Choice[]): Choice[] {
  if (step?.role === "move") {
    const own: Choice[] | undefined = pick.action.requirement?.movementDestinationChoicesByTargetObjectId?.[pick.sel.targets.at(-1) ?? ""];
    return own ? choices.filter((c) => own.some((d) => d.id === c.id)) : choices;
  }
  const perTarget: Record<string, Choice[]> | null = pick.action.requirement?.destinationChoicesByTargetObjectId ?? null;
  if (!perTarget || (step?.role !== "target" && step?.role !== "destination")) return choices;
  const placed = pick.sel.targets.filter((id) => perTarget[id]);
  if (step.role === "destination") {
    const shared = sharedPlaces(perTarget, placed);
    return shared ? choices.filter((c) => shared.has(c.id)) : choices;
  }
  return choices.filter((c) => !perTarget[c.id] || (sharedPlaces(perTarget, [...placed, c.id])?.size ?? 0) > 0);
}

/**
 * What a card dropped on the table answers right away: the first step, or the one that may come before it. `ids` run
 * from the top down, so of units lying over each other the uppermost that can be chosen is taken.
 */
export function droppedChoice(pick: Pick, ids: string[]): { step: ActionStep; choice: Choice } | undefined {
  const open = [pick.action.steps[pick.step], aheadStep(pick)].flatMap((step) =>
    step ? placeFiltered(pick, step, targetOptions(pick, step)?.choices ?? step.choices).map((choice) => ({ step, choice })) : [],
  );
  for (const id of ids) {
    const hit = open.find(({ choice }) => choiceObjectIds(choice).includes(id));
    if (hit) return hit;
  }
  return undefined;
}

/**
 * Passes over target steps that can take nothing, so the player is never left at a step with no choice and
 * no way on (风箱炎息 hits up to three units in one place: with one unit there, the second and third have
 * none). An optional step whose every choice is in another place than the targets taken is dead too
 * (灼热焦土 after the last unit of that battlefield, AUD-037). Once a target is left out every later one is too,
 * with its move: a later target would shift into the empty place in the ordered list and mean something else.
 */
export function skipDeadTargets(pick: Pick): Pick {
  let p = pick;
  for (let step = p.action.steps[p.step]; step && !step.mode && (step.role === "target" || step.role === "move"); step = p.action.steps[p.step]) {
    const leftOut = p.action.steps.slice(0, p.step).some((s, i) => s.role === "target" && !s.mode && typeof p.trail?.[i] !== "string");
    const options = targetOptions(p, step);
    const live = step.role === "target" ? placeFiltered(p, step, options?.choices ?? step.choices).filter((c) => !targetTaken(p, c.id)) : null;
    const dead = live !== null && live.length === 0 && (options ? options.canSkip : !step.required);
    if (!leftOut && !dead) break;
    p = skipped(p, true);
  }
  return p;
}

/**
 * The pick as it stood before step `k` was answered: that answer and every later one are taken back. The
 * selection is rebuilt from the start, so costs and quotes that depended on the old targets go too, and what was
 * answered ahead of its turn waits for it again.
 */
export function rewind(pick: Pick, k: number): Pick {
  const { steps } = pick.action;
  const action = { ...pick.action, steps: [...steps.slice(0, k), ...inTurn(steps.slice(k))] };
  let p: Pick = { action, sel: initialSelection(action), step: 0, group: pick.group, trail: [] };
  for (const id of (pick.trail ?? []).slice(0, k)) p = typeof id === "string" ? applyChoice(p, p.action.steps[p.step], id) : skipped(p, id === false);
  return p;
}

/** Power the play still needs from recycles: the quote's figure when we have one, else the printed shortfall plus 急速. */
export function neededPower(pick: Pick) {
  // Waiting on the new quote, nothing holds the player back; confirming asks again anyway.
  if (quoteStale(pick)) return providedPower(pick, pick.sel.optionalCosts);
  return pick.powerNeed ?? pick.action.powerShortfall + hastePower(pick);
}

const sameCosts = (a: string[], b: string[]) => a.length === b.length && a.every((c) => b.includes(c));

/**
 * The bar needs a quote it does not have: the last one was for other costs than the ones now chosen (AUD-005), or the
 * price hangs on the targets, all chosen now, and the requirement can only give its lowest (`targetDependentCosts`).
 */
export function quoteStale(pick: Pick) {
  if (pick.powerNeed == null) return pick.step >= pick.action.steps.length && Boolean(pick.action.requirement?.targetDependentCosts);
  return !sameCosts(pick.sel.optionalCosts, pick.quotedCosts ?? []);
}

/**
 * The pick with the server's quote for its current costs: the power still missing on top of what the chosen recycles
 * give, the colors it may have, what else is missing, and the whole cost for the title (AUD-040). `reason` is the
 * server's for a quote that cannot be paid; it is shown when nothing is known to be missing.
 */
export function withQuote(pick: Pick, quote: PlayCostQuote | null, reason?: string): Pick {
  const costs = pick.sel.optionalCosts;
  const have = anyPowerFrom(pick.action.requirement, costs);
  const cost = quote?.isValid ? quote.cost : undefined;
  if (!cost) return { ...pick, powerNeed: have, quotedCosts: costs, powerTraits: [], lacks: [], refused: reason, costText: undefined };
  const byTrait = Object.entries(cost.powerByTrait ?? {}).filter(([, n]) => n > 0);
  const generic = cost.genericPower ?? 0;
  const power = generic + byTrait.reduce((n, [, k]) => n + k, 0);
  const mana = cost.mana ?? 0;
  const costText = [mana ? `${mana} 法力` : "", ...byTrait.map(([t, n]) => `${n} ${traitColor(t)}符能`), generic ? `${generic} 符能` : ""].filter(Boolean).join(" + ") || "免费";
  const missingPower = quote!.canPay ? 0 : cost.missingPower;
  // The mana is quoted without the runes left to tap when they do not cover it.
  const missingMana = cost.missingMana - pick.action.taps.filter((t) => !costs.includes(t)).length;
  const lacks = quote!.canPay ? [] : [missingMana > 0 ? `${missingMana} 点法力` : "", cost.missingExperience > 0 ? `${cost.missingExperience} 点经验` : ""].filter(Boolean);
  return {
    ...pick,
    powerNeed: have + missingPower,
    quotedCosts: costs,
    // The quote settles on one color for a card of two, though a rune of either pays it.
    powerTraits: generic ? [] : [...new Set([...byTrait.map(([t]) => t), ...printedTraits(pick.action.requirement)])],
    lacks,
    refused: missingPower || lacks.length ? undefined : reason,
    costText: power || mana ? costText : undefined,
  };
}

/**
 * What the bar says about paying: what is still missing and whether runes can cover it, or which of them pay.
 * `short` holds the play back.
 */
export function paymentLine(pick: Pick): { text: string; short: boolean } | null {
  // While a new quote is on its way the last one says nothing any more.
  const quoted = !quoteStale(pick);
  if (quoted && pick.refused) return { text: pick.refused, short: true };
  const lacks = (quoted && pick.lacks) || [];
  const costs = pick.sel.optionalCosts;
  const need = neededPower(pick);
  const have = providedPower(pick, costs);
  const color = neededPowerColor(pick);
  const runes = payingRecycles(pick).map((c) => c.id);
  const missing = Math.max(0, need - have);
  if (!missing) return lacks.length ? { text: `还差 ${lacks.join("、")}`, short: true } : need > 0 ? { text: `需回收符文支付 ${need} ${color}符能 · 已选 ${have}`, short: false } : null;
  const covered = providedPower(pick, [...new Set([...costs, ...runes])]) >= need;
  // Before any quote the figure is the printed one, and unticking a rune leaves it as it was.
  if (covered && pick.powerNeed == null) return { text: `需回收符文支付 ${need} ${color}符能 · 已选 ${have}`, short: true };
  const how = covered ? "勾选要回收的符文" : runes.length ? `可回收的${color}符文不够` : `没有可回收的${color}符文`;
  return { text: `还差 ${[...lacks, `${missing} 点${color}符能`].join("、")}，${how}`, short: true };
}

/** The bar's cost line: the quote's whole cost once there is one, else the printed cost at the chosen place. */
export function pickDetail(pick: Pick) {
  let detail = detailAt(pick.action, pick.sel.destination);
  // The legend's mana stands in for some of the automatic taps.
  if (detail && pick.sel.legend) {
    const taps = pick.sel.optionalCosts.filter(isTap).length;
    detail = [...detail.split(" · ").filter((p) => !p.startsWith("自动横置")), ...(taps ? [`自动横置 ${taps} 枚符文`] : [])].join(" · ");
  }
  if (!pick.costText || !detail) return detail;
  // The printed figure and its automatic taps give way to what the server counted.
  return [pick.costText, ...detail.split(" · ").slice(1).filter((p) => !p.startsWith("自动横置"))].join(" · ");
}

/**
 * The same action offered again by a new prompt while a rewind was asked for, refused or withdrawn: the
 * player's unsent choices carry over and the cost is asked again (AUD-046). Anything else starts over.
 */
export function carryPick(pick: Pick | null, actions: Map<string, ObjectAction[]>): Pick | null {
  if (!pick) return null;
  const offer = ({ promptId: _p, ...a }: ObjectAction) => JSON.stringify({ ...a, steps: inTurn(a.steps) });
  const same = (actions.get(pick.action.sourceObjectId) ?? []).find((a) => a.key === pick.action.key && offer(a) === offer(pick.action));
  return same ? { ...pick, action: { ...same, steps: pick.action.steps }, quotedCosts: pick.powerNeed != null ? undefined : pick.quotedCosts } : null;
}

export function providedPower(pick: Pick, chosen: string[]) {
  return pick.powerNeed != null ? anyPowerFrom(pick.action.requirement, chosen) : powerFrom(pick.action.requirement, chosen);
}

/** The color the missing power must have ("红色"), or empty when any color will do. */
export function neededPowerColor(pick: Pick) {
  return powerTraitLabel(pick.powerNeed != null ? (pick.powerTraits ?? []) : printedTraits(pick.action.requirement));
}

/**
 * Runes whose recycling helps pay: those of the colors the quote, or before one the printed cost, takes (an orange
 * rune cannot pay a red cost, so it is not offered). One already chosen stays listed so it can be undone.
 */
export function payingRecycles(pick: Pick): Choice[] {
  // Runes recycled for the legend pay the legend, not the play.
  const recycles = pick.action.recycles.filter((c) => !pick.sel.legend?.includes(c.id));
  const traits = pick.powerNeed != null ? (pick.powerTraits ?? []) : undefined;
  return recycles.filter((c) => pick.sel.optionalCosts.includes(c.id) || powerFrom(pick.action.requirement, [c.id], traits) > 0);
}

/** The legend payment chosen, if any. */
export function chosenLegend(pick: Pick) {
  const id = pick.sel.legend?.[pick.sel.legend.length - 1];
  return pick.action.legends.find((l) => l.id === id);
}

/** Chooses a legend payment, or none for the ordinary taps. */
export function chooseLegend(pick: Pick, id: string | null): Pick {
  const pay = pick.action.legends.find((l) => l.id === id);
  return { ...pick, sel: withLegend(pick.action, pick.sel, pay && legendRunes(pick.action, pick.sel, pay)) };
}

/** The runes the player may pick for a legend payment that takes any runes; none for one that names its colors. */
export function legendRuneChoices(pick: Pick): Choice[] {
  return chosenLegend(pick)?.runeCount ? pick.action.recycles.filter((c) => !pick.sel.optionalCosts.includes(c.id)) : [];
}

/** Picks or drops a rune for the legend; past the count it takes, the first one picked gives way. */
export function toggleLegendRune(pick: Pick, id: string): Pick {
  const pay = chosenLegend(pick);
  if (!pay?.runeCount) return pick;
  const runes = (pick.sel.legend ?? []).filter((c) => c !== pay.id);
  const next = runes.includes(id) ? runes.filter((c) => c !== id) : [...runes, id].slice(-pay.runeCount);
  return { ...pick, sel: withLegend(pick.action, pick.sel, [...next, pay.id]) };
}

/** The legend side of the payment is settled: none needed and none chosen, or one chosen with all its runes. */
export function legendReady(pick: Pick) {
  const pay = chosenLegend(pick);
  if (!pay) return !pick.action.legendNeeded;
  return (pick.sel.legend?.length ?? 1) - 1 >= pay.runeCount;
}
