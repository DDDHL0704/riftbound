import { buildCommand, enabledCandidate, initialSelection, objectActions, type ObjectAction, type Selection } from "../game/actions";
import { goesWith, nextStep } from "../game/cardSteps";
import { cardInfo } from "../game/cards";
import { fillByIndex, suggestCombat, suggestEffect } from "../game/decisions";
import { boonCountOf, isStunned } from "../game/fieldMight";
import { onlyGains, wayOut } from "../game/ruleChoice";
import type { Candidate, CardInfo, Choice, GameEvent, GameObject, PlayCostQuote, Prompt, SelectionStep, Snapshot } from "../game/types";
import { duePayment, payCommand } from "../ui/table/payment";
import { asPaid, chosenTargets, lacksPower, placeFiltered, priced, targetOptions, withOptionPayment, withOwnPower, type Pick } from "../ui/table/pick";

/*
 * The practice opponent's choices. It only ever answers the prompt the server sent it, with
 * commands built from that prompt's candidates, so the server still decides what is legal.
 * "easy" plays whatever it can in random order; "normal" ranks plays, moves to battlefields it
 * can win, aims harmful effects at the player and helpful ones at itself.
 */

export type Level = "easy" | "normal";

export type Option = {
  /** Stable within a prompt, so a refused option is not tried again. */
  key: string;
  cmd: Record<string, unknown>;
  /**
   * A card play is quoted first; runes it may tap cover mana the quote says is missing. A plain play (no
   * target, no chosen place, nothing beyond its preset rune taps, no power shortfall) already knows its cost
   * and goes straight to the server, as the table does. `without` chooses again when some targets cost too much; null when
   * the rest make no play worth making. What is offered and chosen for another copy of the card reads the `same`, so one
   * that cannot be paid speaks for all.
   */
  play?: { pick: Pick; taps: string[]; plain: boolean; without: (targets: string[]) => Pick | null; same: string };
  /** How long to wait before acting, so the player can follow the opponent's turn. */
  pause: number;
};

const TEMPO = ["END_TURN", "PASS_PRIORITY", "PASS_FOCUS", "PASS"];
const HARMFUL = /伤害|摧毁|击晕|眩晕|返回.{0,6}手|放逐|弃置|−\d|-\d|战力减|不能/;
const HELPFUL = /\+\d|增益|强化|治疗|活跃|获得|抽|抵挡/;
/** Control is taken of the other player's cards, though the text says 获得 (强制征召). */
const TAKES = /获得[^。\n]*控制权/;
/** Whether a text does harm. Damage it wards off (反击风暴, 忍法！气合盾) is none, nor is what the reminder adds to that. */
const harms = (text: string) => TAKES.test(text) || HARMFUL.test(text.replace(/抵挡[^。]*伤害。(（[^）]*）)?/g, ""));

type Ctx = {
  prompt: Prompt;
  snapshot: Snapshot;
  me: string;
  level: Level;
  objects: Record<string, GameObject>;
  /** What the server took back (see `takenBack`). */
  undone: ReadonlySet<string>;
};

function allObjects(snapshot: Snapshot) {
  const out: Record<string, GameObject> = {};
  for (const p of Object.values(snapshot.players)) Object.assign(out, p.objects);
  return out;
}

const controllerOf = (o?: GameObject) => o?.controllerId ?? o?.ownerId;
const shielded = (o?: GameObject) => Boolean(o?.tags?.some((t) => t.startsWith("法盾")));
const shuffle = <T,>(list: T[]) => list.map((x) => [Math.random(), x] as const).sort((a, b) => a[0] - b[0]).map(([, x]) => x);

const anyOf = <T,>(list: T[]): T | undefined => list[Math.floor(Math.random() * list.length)];

/**
 * The easy computer aims at anybody. Of the other player's units it takes those without 法盾 first, as the others cost power
 * to aim at, and only one of those `again` once everybody has been taken.
 */
function anyChoice(ctx: Ctx, choices: Choice[], taken: string[], again: boolean): Choice | undefined {
  const theirs = choices.filter((c) => controllerOf(ctx.objects[c.id]) !== ctx.me);
  const fresh = (list: Choice[]) => list.filter((c) => !taken.includes(c.id));
  const hit = anyOf(fresh(choices)) ?? (again ? anyOf(theirs) : undefined);
  const costly = (c?: Choice) => theirs.some((x) => x === c) && shielded(ctx.objects[c!.id]);
  return costly(hit) ? (anyOf(fresh(theirs).filter((c) => !costly(c))) ?? hit) : hit;
}

/**
 * Picks one choice for a step: harmful effects aim at the opponent's strongest, helpful ones at our own. One taken before is
 * only open to a play that may take it `again` (星落), after the others that are as good.
 */
function preferChoice(ctx: Ctx, choices: Choice[], sourceText: string, taken: string[], again = false): Choice | undefined {
  if (ctx.level === "easy") return anyChoice(ctx, choices, taken, again);
  const open = again ? choices : choices.filter((c) => !taken.includes(c.id));
  if (!open.length) return undefined;
  // Cards drawn on top say nothing of the target: 虚空索敌 damages it, then draws.
  const harmful = TAKES.test(sourceText) || (HARMFUL.test(sourceText) && !HELPFUL.test(sourceText.replace(HARMFUL, "").replace(/抽.{1,2}张牌/g, "")));
  const helpful = !harmful && HELPFUL.test(sourceText);
  const score = (c: Choice) => {
    const o = ctx.objects[c.id] ?? ctx.objects[c.id.split(":").pop() ?? ""];
    const mine = controllerOf(o) === ctx.me;
    const side = o && (harmful || helpful) ? (mine === helpful ? 1000 : -1000) + (o.effectivePower ?? 0) : 0;
    // The other player's units with 法盾 cost power to aim at, so those without come first.
    return side - (!mine && shielded(o) ? 500 : 0) - 50 * taken.filter((id) => id === c.id).length;
  };
  return [...open].sort((a, b) => score(b) - score(a))[0];
}

type Field = { id: string; mine: number; theirs: number; controller?: string | null };

function fields(ctx: Ctx): Field[] {
  const opp = Object.keys(ctx.snapshot.players).find((id) => id !== ctx.me) ?? "";
  const power = (ids: string[] = []) => ids.reduce((n, id) => n + (ctx.objects[id]?.effectivePower ?? 0), 0);
  return (ctx.snapshot.table?.battlefields ?? []).map((b) => ({
    id: b.battlefieldObjectId,
    mine: power(b.unitsBySide?.[ctx.me]),
    theirs: power(b.unitsBySide?.[opp]),
    controller: b.controllerId,
  }));
}

/** How much moving a unit of the given might to a destination is worth; 0 or less means stay. */
function moveValue(ctx: Ctx, destination: string, might: number) {
  if (!destination.startsWith("BATTLEFIELD:")) return -1;
  const f = fields(ctx).find((x) => x.id === destination.slice("BATTLEFIELD:".length));
  if (!f) return 1;
  if (ctx.level === "easy") return Math.random() < 0.6 ? 1 : 0;
  const after = f.mine + might;
  if (f.controller === ctx.me && f.theirs === 0) return f.mine === 0 ? 2 : 0;
  if (f.theirs === 0) return 8;
  if (after > f.theirs) return 6 + (f.controller === ctx.me ? 0 : 2);
  return 0;
}

/** The card an action is made with. One an effect plays from outside the table has no object; its requirement names it. */
function sourceCard(ctx: Ctx, action: ObjectAction) {
  return cardInfo(ctx.objects[action.sourceObjectId]?.cardNo ?? action.requirement?.cardNo);
}

/** The parts of a play that have targets of their own: the two effects chosen for 炫音返场, or the play as a whole. */
const partsOf = (action: ObjectAction): (string | undefined)[] => action.modes ?? [undefined];
const targetsOf = (sel: Selection, mode?: string) => (mode ? sel.modeTargets?.[mode] : sel.targets) ?? [];

/** What the card says of a part. The effects of 炫音返场 have a line each, in the order the server lists them. */
function textOf(ctx: Ctx, action: ObjectAction, mode?: string) {
  const text = sourceCard(ctx, action)?.effect ?? "";
  if (!mode) return text;
  const lines = text.split("\n").filter((l) => l.startsWith("-"));
  return lines[action.requirement!.modeChoices.findIndex((m: { mode: string }) => m.mode === mode)] ?? text;
}

/**
 * Whether a part of a spell can do without any target: it takes up to so many of them, or any number. The second kind is
 * known by its text, as the server lists it like a spell without targets while there is nobody to take.
 */
function mayAimAtNothing(ctx: Ctx, action: ObjectAction, mode?: string) {
  if (action.cmdType !== "PLAY_CARD" || !/法术/.test(sourceCard(ctx, action)?.category ?? "")) return false;
  const req = mode ? action.requirement!.modeChoices.find((m: { mode: string }) => m.mode === mode) : action.requirement;
  return !Number(req?.minTargetCount) && (Number(req?.maxTargetCount) > 0 || /任意数量/.test(textOf(ctx, action, mode)));
}

/**
 * Whether such a part is better off with this target than without. A card in a graveyard comes back to its owner (往日阴影).
 * A unit is moved to a base where there is a choice of place (顽皮触手), and left where it is by the spells that take its own
 * home (闪现). What gets ready has to be exhausted. Whether one with 法盾 costs anything is the quote's to say (see `paid`).
 */
function worthTaking(ctx: Ctx, action: ObjectAction, text: string, id: string) {
  const o = ctx.objects[id];
  const mine = controllerOf(o) === ctx.me;
  if (o?.location?.zone === "GRAVEYARD") return mine;
  if (/移动/.test(text)) return ((action.requirement?.destinationChoicesByTargetObjectId?.[id] ?? []) as Choice[]).some((d) => d.id.startsWith("BASE:"));
  if (/活跃/.test(text)) return mine && Boolean(o?.isExhausted);
  return mine !== harms(text);
}

/** What an ability is aimed at, or its own card where it takes no target: `id` is a player's for 发光石. */
type Aim = { ctx: Ctx; action: ObjectAction; taken: string[]; id: string; o?: GameObject; mine: boolean };

const placeOf = (o?: GameObject) => o?.location?.battlefieldObjectId ?? o?.location?.zone;
const isUnit = (o?: GameObject) => Boolean(o?.tags?.includes("CARD_TYPE:UNIT"));

/** 武装 goes on another unit (武器大师, 魄罗熔炉), so a unit is only taken when there is other 武装 for it. 武装 that is a unit goes on none. */
function movesGear({ ctx, action, taken, id }: Aim) {
  const moves = (gear: string, unit: string) => !isUnit(ctx.objects[gear]) && ctx.objects[gear]?.attachedToObjectId !== unit;
  return taken.length ? moves(id, taken[0]) : ((action.requirement?.targetChoicesByIndex?.[1] ?? []) as Choice[]).some((c) => moves(c.id, id));
}

/** 提灯亚龙 calls a unit of the other player to the battlefield it is at. */
function callsUnit({ ctx, action, id }: Aim) {
  const here = ctx.objects[action.sourceObjectId]?.location?.battlefieldObjectId;
  return Boolean(here) && Object.values(ctx.objects).some((o) => controllerOf(o) === id && isUnit(o) && ["BASE", "BATTLEFIELD"].includes(o.location?.zone) && placeOf(o) !== here);
}

/** 守门者马杜里 goes only to a battlefield where its might is above that of all enemy units there together. */
function outweighs({ ctx, action, id }: Aim) {
  const theirs = Object.values(ctx.objects).filter((o) => isUnit(o) && !o.isFaceDown && placeOf(o) === id && controllerOf(o) !== ctx.me);
  return (ctx.objects[action.sourceObjectId]?.effectivePower ?? 0) > theirs.reduce((n, o) => n + (o.effectivePower ?? 0), 0);
}

/** What abilities do, in the words of their buttons or cards, and when that still changes anything. */
const CHANGES: [does: RegExp, still: (aim: Aim) => boolean][] = [
  // Pays also where it is not moved.
  [/战力超过该处敌方总战力/, outweighs],
  [/贴附/, movesGear],
  // 阿兹尔 trades places with a unit; the target after it is 武装 on that unit.
  [/交换位置/, ({ ctx, action, taken, o }) => taken.length > 0 || placeOf(o) !== placeOf(ctx.objects[action.sourceObjectId])],
  [/(装备|单位)活跃|变为活跃状态(?!，)|活跃自身/, ({ o, mine }) => mine && Boolean(o?.isExhausted)],
  // 幻彩飞禽 gives might to those that have one. 李青 takes any number.
  [/给予[^；，。：]*增益(?!；已有)/, ({ o, mine }) => mine && (!boonCountOf(o) || /不限数量的增益/.test(cardInfo(o?.cardNo)?.effect ?? ""))],
  [/强化另一件装备/, ({ o, mine }) => mine && !o?.isEmpowered],
  [/眩晕/, ({ o, mine }) => !mine && !isStunned(o)],
  [/战力-\d+，最低1/, ({ o, mine }) => !mine && (o?.effectivePower ?? 0) > 1],
  [/选择一名对手.*移动/, callsUnit],
  [/控制权/, ({ ctx, id }) => id !== ctx.me],
  // 受诅咒的石棺, Z型驱动: the table does not say which units are theirs, only that there is none.
  [/放逐的单位/, ({ ctx }) => Object.values(ctx.snapshot.players).some((p) => p.zones?.banished.some((id) => isUnit(ctx.objects[id])))],
];

/**
 * Whether an ability still changes anything with this target: the server offers it all the same, and takes its cost for
 * nothing (阿兹尔 with a unit where it is, 猩红玫瑰 with a ready one). Without those, what does good would next go to the other
 * player, so whose the target is counts too, as for a spell (see `worthTaking`).
 */
function changes(ctx: Ctx, action: ObjectAction, taken: string[], id: string) {
  const { abilityLabel: label = "", cardNo } = action.requirement ?? {};
  // A button with nothing but the name on it (海克斯方程式, 锐雯 · 弃暗投明) leaves it to the card.
  const info = cardInfo(cardNo);
  const does = info?.effect && label.startsWith(info.name) && !label.includes("：") ? info.effect.replace(/（[^）]*）/g, "") : label;
  const still = CHANGES.find(([words]) => words.test(does))?.[1];
  const o = ctx.objects[id];
  return !still || still({ ctx, action, taken, id, o, mine: controllerOf(o) === ctx.me });
}

/** Whether a target may be taken, by one of the effects chosen or by the play as a whole. */
type Open = (target: string, mode?: string) => boolean;

/**
 * Fills every required step; optional ones are left empty where the play may stop there, except by a spell that can do
 * without any target: unless it is to be played `bare`, that takes all those worth taking. Each step chooses among what
 * goes with the targets already taken, as on the table: chosen on their own they make a pair the server refuses (取放自如
 * takes a unit and a 武装 of that unit's controller), and the card is wasted. Targets that are not `open` are passed over.
 * Returns null when a step that must be filled has no choice, or an ability would change nothing.
 */
function select(ctx: Ctx, action: ObjectAction, bare: boolean, open: Open): Selection | null {
  const sel: Selection = initialSelection(action);
  const might = ctx.objects[action.sourceObjectId]?.effectivePower ?? 0;
  for (const step of action.steps) {
    const listed = targetOptions({ action, sel }, step);
    const optional = !step.required && (!listed || listed.canSkip);
    if (optional && (bare || !(step.role === "target" && mayAimAtNothing(ctx, action, step.mode)))) continue;
    const choices = placeFiltered({ action, sel }, step, listed?.choices ?? step.choices);
    if (step.role === "destination") {
      const ranked = action.cmdType === "MOVE_UNIT"
        ? [...choices].sort((a, b) => moveValue(ctx, b.id, might) - moveValue(ctx, a.id, might))
        : choices
            .filter((c) => !ctx.undone.has(attemptOf({ cmdType: action.cmdType, sourceObjectId: action.sourceObjectId, destination: c.id })))
            .sort((a, b) => Number(b.id.startsWith("BASE:")) - Number(a.id.startsWith("BASE:")));
      if (!ranked[0]) return null;
      sel.destination = ranked[0].id;
    } else if (step.role === "move") {
      const c = choices[0];
      if (!c) return null;
      (sel.movements ??= []).push(c.id);
    } else if (step.role === "cost") {
      const c = choices.find((x) => !sel.optionalCosts.includes(x.id));
      if (!c) return null;
      sel.optionalCosts.push(c.id);
    } else {
      const text = textOf(ctx, action, step.mode);
      const taken = targetsOf(sel, step.mode);
      const again = !step.mode && Boolean(action.requirement?.allowsRepeatedTargets);
      const good = choices.filter((x) => open(x.id, step.mode) && (!optional || worthTaking(ctx, action, text, x.id)) && changes(ctx, action, taken, x.id));
      const c = preferChoice(ctx, good, text, taken, again);
      if (!c && optional) continue;
      if (!c) return null;
      if (step.mode) (sel.modeTargets ??= {})[step.mode] = [...taken, c.id];
      else sel.targets.push(c.id);
    }
  }
  // An ability without targets is for its own card (竞技场人气王).
  return action.steps.some((step) => step.role === "target") || changes(ctx, action, [], action.sourceObjectId) ? sel : null;
}

/** Whether a spell also draws, in a sentence of its own (废物利用), or goes on to give something to all (公开行动), so that it is not thrown away at nothing. */
const doesMore = (ctx: Ctx, action: ObjectAction, mode?: string) => /(^|[。\n])(抽|然后，给予)/.test(textOf(ctx, action, mode));

/** Ranks one board action; 0 or less means "don't". */
function actionValue(ctx: Ctx, action: ObjectAction, sel: Selection) {
  const o = ctx.objects[action.sourceObjectId];
  const info = sourceCard(ctx, action);
  // The unit that gets 破败王者之刃 may be the one destroyed for it: unless something keeps it there, the server takes it all back.
  const destroyed = [...action.requiredCosts, ...sel.optionalCosts].filter((c) => c.startsWith("DESTROY_FRIENDLY_UNIT:")).map((c) => c.split(":")[1]);
  if (action.cmdType === "ASSEMBLE_EQUIPMENT" && destroyed.includes(sel.targets[0])) return 0;
  const free = partsOf(action).filter((mode) => mayAimAtNothing(ctx, action, mode));
  if (free.some((mode) => !targetsOf(sel, mode).length && !doesMore(ctx, action, mode))) return 0;
  if (ctx.level === "easy") return action.cmdType === "HIDE_CARD" ? 0.2 : Math.random() + 0.5;
  switch (action.cmdType) {
    case "PLAY_CARD": {
      const cost = o?.manaCost ?? info?.cost ?? 0;
      const unit = /单位/.test(info?.category ?? "");
      if (unit) return 10 + cost;
      // Spells and gear: only when every target points the right way. One a spell could do without had to be taken where only
      // that brings the price within reach (星芒凝汇 with a unit at 沙蚀墓穴).
      const wrong = partsOf(action).some((mode) =>
        targetsOf(sel, mode).some((t) => {
          const text = textOf(ctx, action, mode);
          if (free.includes(mode)) return !worthTaking(ctx, action, text, t);
          const target = ctx.objects[t] ?? ctx.objects[t.split(":").pop() ?? ""];
          return target && (controllerOf(target) === ctx.me) === harms(text);
        }),
      );
      return wrong ? 0 : 6 + cost;
    }
    case "MOVE_UNIT":
      return sel.destination ? moveValue(ctx, sel.destination, o?.effectivePower ?? 0) : 0;
    case "ACTIVATE_ABILITY":
    case "LEGEND_ACT":
      return 4;
    case "REVEAL_CARD":
      return 3;
    case "ASSEMBLE_EQUIPMENT":
      // It keeps its units rather than destroy one for 破败王者之刃.
      return destroyed.length ? 0 : 3;
    case "HIDE_CARD":
      return 1;
    default:
      return 0;
  }
}

type Ranked = { value: number; option: Option };

/** The given actions with their choices filled in (see `select`), best first; those that cannot be made, or were taken back, are left out. */
function ranked(ctx: Ctx, wanted: (cmdType: string) => boolean, bare = false): Ranked[] {
  const out: Ranked[] = [];
  for (const list of objectActions(ctx.prompt, ctx.objects).values()) {
    for (const action of list) {
      if (!wanted(action.cmdType) || action.staysOff) continue;
      const fill = (open: Open) => {
        const sel = select(ctx, action, bare, open);
        const pick = sel && priced({ action, sel, step: action.steps.length, group: [] });
        // Power the runes recycled by themselves cannot cover makes the play unaffordable for an unattended opponent.
        return pick && !lacksPower(pick) ? pick : null;
      };
      const pick = fill(() => true);
      if (!pick) continue;
      const { sel } = pick;
      const cmd = buildCommand(action, asPaid(withOptionPayment(pick, ctx.snapshot.players[ctx.me].runePool)));
      if (ctx.undone.has(attemptOf(cmd))) continue;
      out.push({
        value: actionValue(ctx, action, sel),
        option: {
          key: `${action.key}|${[sel.targets, ...Object.values(sel.modeTargets ?? {})].join("|")}|${sel.destination ?? ""}`,
          cmd,
          play:
            action.cmdType === "PLAY_CARD"
              ? {
                  pick,
                  without: (targets) => {
                    // Its own units are free to aim at, but none is hit just because another costs too much: an effect keeps
                    // those it took at first, and takes no more.
                    const other = fill((id, mode) => !targets.includes(id) && (targetsOf(sel, mode).includes(id) || controllerOf(ctx.objects[id]) !== ctx.me));
                    return other && actionValue(ctx, action, other.sel) > 0 ? other : null;
                  },
                  same: JSON.stringify([cmd, action.requirement]).replaceAll(action.sourceObjectId, ""),
                  taps: action.taps.filter((t) => !sel.optionalCosts.includes(t)),
                  plain:
                    chosenTargets(sel).size === 0 &&
                    !sel.destination &&
                    !sel.legend &&
                    sel.optionalCosts.length === action.presetCosts.length &&
                    sel.optionalCosts.every((c) => action.presetCosts.includes(c)) &&
                    action.powerShortfall === 0 &&
                    !action.variablePower &&
                    !action.requirement?.costsByChoice,
                }
              : undefined,
          pause: 900,
        },
      });
    }
  }
  return out.sort((a, b) => b.value - a.value);
}

type Ask = (cmd: Record<string, unknown>, taps: string[]) => Promise<{ quote: PlayCostQuote | null; added: string[] }>;

/**
 * Asks for the prices of one action. The server takes 20 calls a second from a connection and 100 in ten, and tells no price
 * beyond that. So they go out eight a second and end after `most`, or when the prompt they are about is no longer `current`.
 */
export function asking(ask: Ask, current: () => boolean, most = 20, apart = 125): Ask {
  let next = 0;
  return async (cmd, taps) => {
    if (most-- > 0) await new Promise((r) => setTimeout(r, Math.max(0, next - Date.now())));
    if (most < 0 || !current()) return { quote: null, added: [] };
    next = Date.now() + apart;
    return ask(cmd, taps);
  };
}

/**
 * The command of an option once it is paid for, by the server's quotes: null when it cannot be, undefined when a price did
 * not come, which says nothing of the card. Power of the card's own colors that turns out to be missing is recycled:
 * 星芒凝汇 is offered for one less while a unit at 沙蚀墓穴 could be its target. For what targets add, no rune goes: those
 * that cost more are left out one after the other, and others taken in their place where the play needs them. Only a quote
 * tells which they are, as 法盾 may come from a level (踏苔蜥), or count for nothing where its unit stands (世界之壳).
 */
export async function paid(option: Option, ask: Ask): Promise<Record<string, unknown> | null | undefined> {
  const { play } = option;
  if (!play || play.plain) return option.cmd;
  type Priced = { pick: Pick; cmd: Record<string, unknown>; quote: PlayCostQuote | null; ok: boolean };
  const price = async (pick: Pick): Promise<Priced> => {
    const { quote, added } = await ask(buildCommand(pick.action, pick.sel), play.taps);
    const ok = Boolean(quote?.isValid && quote.canPay);
    const more = ok ? null : withOwnPower(pick, quote);
    return more ? price(more) : { pick, cmd: buildCommand(pick.action, asPaid({ ...pick, addedTaps: added })), quote, ok };
  };
  const tax = (x: Priced) => (x.quote?.isValid && x.quote.cost?.genericPower) || 0;
  let best = await price(play.pick);
  const costly: string[] = [];
  const targets = [...chosenTargets(play.pick.sel)].reverse();
  // Those taken in the place of others join the list as it goes.
  for (const id of targets) {
    if (best.ok || !tax(best)) break;
    const pick = play.without([...costly, id]);
    if (!pick) continue;
    const next = await price(pick);
    // What a single target adds is known to be its own, however much the next one adds.
    const taken = chosenTargets(pick.sel);
    const single = taken.size === 1 && chosenTargets(best.pick.sel).size === 1;
    if (next.quote && !next.ok && !(next.quote.isValid && (single || tax(next) < tax(best)))) continue;
    costly.push(id);
    targets.push(...[...taken].filter((t) => !targets.includes(t)));
    best = next;
  }
  return best.ok ? best.cmd : best.quote ? null : undefined;
}

const worth = (x: Ranked) => x.value > 0;
const options = (list: Ranked[]) => list.map((x) => x.option);

function boardOptions(ctx: Ctx): Option[] {
  return options(ranked(ctx, (cmd) => cmd !== "TAP_RUNE" && cmd !== "RECYCLE_RUNE" && cmd !== "REFUSE_PLAY_PAYMENT").filter(worth));
}

/**
 * A card an effect makes this player play (光明未来), on whoever's turn. The prompt's own choice is then to do without it;
 * the server offers that, or takes a refusal to pay, only while the play is optional or costs something. So: a play that
 * is worth it, then not playing, and last a play that does no good but has to be made. The one at nothing can be paid even
 * when its targets turn out to cost more: 法盾 given by another card (禁魔石丰碑) shows only in the server's quote.
 */
function effectOptions(ctx: Ctx, without: Option[]): Option[] {
  const plays = ranked(ctx, (cmd) => cmd === "PLAY_CARD");
  const refusals = ranked(ctx, (cmd) => cmd === "REFUSE_PLAY_PAYMENT");
  const bare = ranked(ctx, (cmd) => cmd === "PLAY_CARD", true).filter((x) => !plays.some((y) => y.option.key === x.option.key));
  return [...options(plays.filter(worth)), ...without, ...options(refusals), ...options(plays.filter((x) => !worth(x))), ...options(bare)];
}

/**
 * Asked which unit: its own weakest is destroyed, the other player's strongest goes back to hand or none does. Targets
 * that no longer go together are taken out until the rest do; a target taken out and put back in turn would never end.
 */
function preferUnit(ctx: Ctx, choices: Choice[]): Choice | undefined {
  const power = (c: Choice) => ctx.objects[c.id]?.effectivePower ?? 0;
  switch (ctx.snapshot.timing.pendingPayment?.choiceKind) {
    case "KINGS_EDICT_CHOOSE_UNIT":
    case "EACH_PLAYER_DESTROY_OWN_UNIT":
      return [...choices].sort((a, b) => power(a) - power(b))[0];
    case "HURRICANE_SWEEP_RETURN_UNIT":
      return choices.filter((c) => controllerOf(ctx.objects[c.id]) !== ctx.me).sort((a, b) => power(b) - power(a))[0];
    case "TARGET_GROUP":
      return choices.find((c) => c.id === "CONFIRM") ?? choices.find((c) => c.id.startsWith("RESTORE:")) ?? choices[0];
    default:
      return choices[0];
  }
}

function payOptions(ctx: Ctx): Option[] {
  const cand = enabledCandidate(ctx.prompt, "PAY_COST");
  const md = cand?.metadata ?? {};
  if (!cand || md.serverPaymentState === "WAIT") return [];
  const steps = cand.selectionSteps ?? [];
  const spend: Choice[] = md.paymentChoices ?? [];
  const due = duePayment(ctx.prompt, ctx.snapshot.players[ctx.me], ctx.objects);
  const pay = (ids: string[]) => payCommand(due, ids, due.first);
  const first = steps[0]?.choices ?? [];
  const decline = first.find((c) => wayOut(c.id));
  // A rule choice may offer runes to tap or recycle before it can be paid (MODE_INSTRUCTION_PAYMENT); those only gain
  // resources and ask again, so they are not an answer. With power of another colour floating, taking them would
  // recycle rune after rune.
  const accept = preferUnit(ctx, first.filter((c) => !wayOut(c.id) && !onlyGains(c.id)));
  const out: Option[] = [];
  if (!due.short && (accept || !steps.length)) out.push({ key: "pay", cmd: steps.length ? pay([accept!.id]) : pay(spend.map((c) => c.id)), pause: 500 });
  if (decline) out.push({ key: "decline", cmd: { cmdType: "PAY_COST", ...due.payment, paymentChoiceIds: [decline.id] }, pause: 500 });
  return out;
}

/**
 * Answers steps that each offer their own cards. The skills that ask so send units back to hand (海渊巨兽, 祸心陌客): its
 * own weakest goes, and the other player's strongest, from a battlefield that has one. 祸心陌客 wants four units there, of
 * both players together, or nothing happens.
 */
function stepByStep(ctx: Ctx, steps: SelectionStep[], skill: string): string[] {
  const { objects, me, level } = ctx;
  const unitsAt = (id: string) => Object.values(ctx.snapshot.table?.battlefields?.find((b) => b.battlefieldObjectId === id)?.unitsBySide ?? {}).flat().length;
  const enough = ({ id }: Choice) => !/不少于四名单位/.test(skill) || unitsAt(id) >= 4;
  const loss = ({ id }: Choice) => (controllerOf(objects[id]) === me ? 1 : -1) * (objects[id]?.effectivePower ?? 0);
  const picked: string[] = [];
  for (let offer = nextStep(steps, picked, objects); offer?.length; offer = nextStep(steps, picked, objects)) {
    const open = level === "easy" ? shuffle(offer) : [...offer].sort((a, b) => loss(a) - loss(b));
    const on = open.filter((c) => nextStep(steps, [...picked, c.id], objects)?.length);
    picked.push((on.find(enough) ?? on[0] ?? open[0]).id);
  }
  return picked;
}

/**
 * Whether a card does some good when a skill plays it. Of the spells, one that counters has nothing to counter then, and
 * one that harms has to take its own card unless the other player has one where it looks, of no more might than it takes
 * (罡风). Where it looks and that might go for units only: 冥火销魂 takes any equipment.
 */
function doesGood(ctx: Ctx, card: CardInfo) {
  const text = card.effect ?? "";
  if (!/法术/.test(card.category)) return true;
  if (/无效化/.test(text)) return false;
  const units = /单位/.test(text);
  const gear = units ? /单位或(?:一件)?装备/.test(text) : /装备/.test(text);
  if ((!units && !gear) || !harms(text)) return true;
  if (/友方/.test(text) && !/敌方/.test(text)) return false;
  const zones = /战场[上中]/.test(text) ? ["BATTLEFIELD"] : /基地中/.test(text) ? ["BASE"] : ["BATTLEFIELD", "BASE"];
  const most = Number(/(?:一名|总计战力)不得?高于(\d+)/.exec(text)?.[1] ?? Infinity);
  const theirs = Object.values(ctx.objects).filter((o) => controllerOf(o) !== ctx.me && ["BATTLEFIELD", "BASE"].includes(o.location?.zone) && !shielded(o));
  return theirs.some(
    (o) =>
      (gear && o.tags?.includes("CARD_TYPE:EQUIPMENT")) ||
      (units && o.tags?.includes("CARD_TYPE:UNIT") && zones.includes(o.location.zone) && (o.effectivePower ?? 0) <= most),
  );
}

/** The unit it gives 兰博 to recycle: the weakest in its base, as one at a battlefield may be all that holds it. */
function spareUnit(ctx: Ctx, source: string): GameObject | undefined {
  return Object.values(ctx.objects)
    .filter((o) => o.location?.zone === "BASE" && o.tags?.includes("CARD_TYPE:UNIT") && controllerOf(o) === ctx.me && o.objectId !== source)
    .sort((a, b) => a.effectivePower - b.effectivePower)[0];
}

/**
 * Whether a unit is worth the one 兰博 recycles for it, whose might comes off its mana: it must not be weaker, and must be
 * payable, as the one recycled is gone even when it is not. One that costs power is left alone.
 */
function worthUnit(ctx: Ctx, card: CardInfo, spare: GameObject | undefined) {
  if (!spare || card.powerCost || (card.power ?? 0) < spare.effectivePower) return false;
  const { runePool, zones } = ctx.snapshot.players[ctx.me];
  return (card.cost ?? 0) - spare.effectivePower <= runePool.mana + zones.baseRunes.filter((id) => !ctx.objects[id]?.isExhausted).length;
}

/**
 * What an effect plays once it is done (前来相助 with its echo, Z型驱动), one card at a time: the dearest that can still be paid
 * for after those already chosen, as one that cannot goes back to the hand. One that costs power is left alone, unless it is free.
 */
function forEffect({ snapshot, objects, me, level }: Ctx, ids: string[], min: number) {
  const reason = snapshot.timing.pendingEffectPlay?.reason ?? "";
  const less = Number(/费用减少 (\d+)/.exec(reason)?.[1] ?? 0);
  const price = (cardNo?: string | null) => Math.max(0, (cardInfo(cardNo)?.cost ?? 0) - less);
  const { runePool, zones } = snapshot.players[me];
  const chosen = snapshot.stack.filter((item) => item.deckPlayPendingCard && item.controllerId === me);
  const mana = runePool.mana + zones.baseRunes.filter((id) => !objects[id]?.isExhausted).length - chosen.reduce((sum, item) => sum + price(item.cardNo), 0);
  const fits = (cardNo?: string | null) => price(cardNo) <= mana && !cardInfo(cardNo)?.powerCost;
  const good = shuffle(ids).filter((id) => min > 0 || fits(objects[id]?.cardNo));
  if (level === "normal") good.sort((a, b) => price(objects[b]?.cardNo) - price(objects[a]?.cardNo));
  return good.slice(0, 1);
}

/** The cards it takes where the server offers some. */
function chosenCards(ctx: Ctx, choose: Candidate): string[] {
  const { prompt, objects, level } = ctx;
  const steps = choose.selectionSteps ?? [];
  const ids = [...new Set(steps.flatMap((s) => s.choices.map((c) => c.id)))];
  const { requiredCount, maxCount, choiceWindow, reason, sourceObjectId, exclusiveChoiceGroups: groups } = choose.metadata ?? {};
  const min = Number(requiredCount ?? 0);
  const skill = cardInfo(objects[sourceObjectId]?.cardNo)?.effect ?? "";
  if (nextStep(steps, [], objects)) return stepByStep(ctx, steps, skill);
  if (choiceWindow === "EFFECT_PLAY" && ids.length) return forEffect(ctx, ids, min);
  // 兰博's skill asks for a unit of the graveyard, then for the one to recycle for it.
  const spare = /回收另一名友方单位/.test(skill) ? spareUnit(ctx, sourceObjectId) : null;
  if (spare !== null && choiceWindow === "TRIGGER_COST_CONFIRMATION") return ids.filter((id) => id === spare?.objectId);
  // A card for nothing but its source exhausted (愁云使者, 魔法鲜豆).
  if (choiceWindow === "TRIGGER_COST_CONFIRMATION" && /你可以选择让[^，。]*变为休眠状态，以此抽/.test(skill)) return ids.filter((id) => id === sourceObjectId);
  // A skill that plays a card of a graveyard (卡莎, 菲兹, 咂魂者): the dearest that does some good, if any.
  if (min === 0 && choiceWindow === "TRIGGER_CONFIRMATION" && /废牌堆中[^\n]*打出/.test(skill) && ids.every((id) => objects[id]?.location?.zone === "GRAVEYARD")) {
    const card = (id: string) => cardInfo(objects[id].cardNo);
    const good = shuffle(ids).filter((id) => card(id) && (spare === null ? doesGood(ctx, card(id)!) : worthUnit(ctx, card(id)!, spare)));
    if (level === "normal") good.sort((a, b) => (card(b)!.cost ?? 0) - (card(a)!.cost ?? 0));
    return good.slice(0, 1);
  }
  // 让最多两枚符文变为活跃状态 (黑暗之女 at the end of the turn, 彗): it costs nothing, and the other player's runes may be on offer too.
  if (/_RUNE_TARGETS$/.test(choiceWindow)) return ids.filter((id) => controllerOf(objects[id]) === ctx.me && objects[id].isExhausted).slice(0, Number(maxCount));
  // 远古巨龙 hits a unit of the other player's at each place, and any damage of its own destroys one: the strongest there
  // that 法盾 does not make cost power. The server names those at one place, and how many it takes in all.
  if (groups) {
    const open = shuffle(ids).filter((id) => !shielded(objects[id]));
    if (level === "normal") open.sort((a, b) => (objects[b]?.effectivePower ?? 0) - (objects[a]?.effectivePower ?? 0));
    return open.reduce<string[]>((taken, id) => (goesWith(id, taken, groups) ? [...taken, id] : taken), []).slice(0, Number(maxCount));
  }
  // Another optional pick is worth taking when it gains a card or a rune; anything else is left alone. An optional
  // trigger's confirmation says what it does only in its reason (破败修道院: 弃置一张手牌并召出休眠符文).
  const said = `${prompt.view?.message ?? ""}${prompt.view?.title ?? ""}${choiceWindow === "TRIGGER_OPTIONAL_CONFIRMATION" ? (reason ?? "") : ""}`;
  const wants = min === 0 && Number(maxCount ?? 1) > 0 && /加入|抽|获得|打出|返回你的手|召出/.test(said);
  return shuffle(ids).slice(0, Math.max(min, wants ? 1 : 0));
}

function promptOptions(ctx: Ctx): Option[] {
  const { prompt, snapshot, me, level } = ctx;
  const out: Option[] = [];
  const add = (key: string, cmd: Record<string, unknown>, pause = 600) => out.push({ key, cmd, pause });

  if (enabledCandidate(prompt, "MULLIGAN")) {
    const hand = snapshot.players[me]?.zones.hand ?? [];
    const max = Number(prompt.view?.maxSelection ?? 2);
    const swap = level === "normal" ? hand.filter((id) => (ctx.objects[id]?.manaCost ?? 0) >= 5).slice(0, max) : [];
    add("mulligan", { cmdType: "MULLIGAN", handObjectIds: swap }, 1200);
  }
  if (enabledCandidate(prompt, "CHOOSE_PLAY_ORDER")) add("order", { cmdType: "CHOOSE_PLAY_ORDER", goFirst: true });
  if (enabledCandidate(prompt, "READY")) add("ready", { cmdType: "READY" });

  const triggers = enabledCandidate(prompt, "ORDER_TRIGGERS");
  if (triggers?.metadata) add("triggers", { cmdType: "ORDER_TRIGGERS", orderedTriggerIds: triggers.metadata.orderedTriggerIds ?? triggers.metadata.triggerIds ?? [] });

  const choose = enabledCandidate(prompt, "CHOOSE_HAND_CARDS") ?? enabledCandidate(prompt, "CHOOSE_CARDS");
  if (choose) {
    const { choiceId, choiceWindow } = choose.metadata ?? {};
    add("choose", { cmdType: choose.action, choiceId, choiceWindow, chosenObjectIds: chosenCards(ctx, choose) });
  }

  out.push(...payOptions(ctx));

  const combat = enabledCandidate(prompt, "ASSIGN_COMBAT_DAMAGE");
  if (combat?.metadata && combat.metadata.assignmentState !== "WAIT") {
    const md = combat.metadata;
    add("combat", { cmdType: "ASSIGN_COMBAT_DAMAGE", battleId: md.battleId, battlefieldId: md.battlefieldId, assignments: suggestCombat(md).filter((a) => a.damage > 0) });
  }
  const effect = enabledCandidate(prompt, "ASSIGN_EFFECT_DAMAGE");
  if (effect?.metadata && effect.metadata.assignmentState !== "WAIT") {
    const md = effect.metadata;
    // Enemy targets first, so the default split lands on the player's side.
    const enemyFirst = (ids: string[]) => [...ids].sort((a, b) => Number(controllerOf(ctx.objects[a]) === me) - Number(controllerOf(ctx.objects[b]) === me));
    const ordered = { ...md, requiredAssignments: (md.requiredAssignments ?? []).map((r: any) => ({ ...r, legalTargetObjectIds: enemyFirst(r.legalTargetObjectIds ?? []) })) };
    add("effect", { cmdType: "ASSIGN_EFFECT_DAMAGE", stackItemId: md.stackItemId, assignments: suggestEffect(ordered).filter((a) => a.damage > 0) });
  }

  const battle = enabledCandidate(prompt, "DECLARE_BATTLE");
  const req = battle?.metadata?.sourceRequirements?.[0];
  if (req) {
    add("battle", {
      cmdType: "DECLARE_BATTLE",
      battlefieldId: req.battlefieldChoices?.[0]?.id,
      attackerObjectIds: fillByIndex(req.attackerChoicesByIndex, req.maxAttackerCount ?? req.minAttackerCount),
      defenderObjectIds: fillByIndex(req.targetChoicesByIndex, req.maxDefenderCount ?? req.minDefenderCount),
      optionalCosts: req.requiredOptionalCosts ?? [],
    });
  }
  return out;
}

/** A play by its card and place, an assembly by its gear and unit. */
const attemptOf = (x: Record<string, unknown>) => [x.cmdType, x.sourceObjectId, x.destination ?? x.targetObjectId].join(" ");

/**
 * What `me` did and the server took back, as paying for it had made it impossible: 莫德凯撒 lives on by another unit when
 * 破败王者之刃 destroys him, or a 中娅沙漏 that is a unit for now goes in the place of the one 追猎雪狼 costs, and was the
 * only one where it was to ambush. All is as it was before, so the same would end the same way again. The server does not
 * tell which card it was, as the other player hears of it too: it is the one `played` last.
 */
export const takenBack = (events: GameEvent[], me: string, played?: Record<string, unknown>) =>
  events.flatMap(({ kind, payload }) => {
    if (payload.playerId !== me) return [];
    if (kind === "ASSEMBLY_CANCELLED") return attemptOf({ cmdType: "ASSEMBLE_EQUIPMENT", ...payload });
    return kind === "AMBUSH_CANCELLED" && played ? attemptOf(played) : [];
  });

/** What was taken back, and the turn that was in. */
export type Undone = { turn: number; attempts: ReadonlySet<string> };

/** Adds what was taken back since. It counts for that turn only: by the next one the board is another, and the same may go through. */
export const keepUndone = (last: Undone, turn: number, more: string[]): Undone => ({ turn, attempts: new Set(turn === last.turn ? [...last.attempts, ...more] : []) });

/** Everything worth trying for this prompt, best first, ending with passing or ending the turn, but nothing in `undone`. */
export function decide(prompt: Prompt, snapshot: Snapshot, me: string, level: Level, undone: ReadonlySet<string> = new Set()): Option[] {
  const ctx: Ctx = { prompt, snapshot, me, level, objects: allObjects(snapshot), undone };
  const effectWaits = snapshot.timing.pendingEffectPlay?.playerId === me;
  const out = effectWaits ? effectOptions(ctx, promptOptions(ctx)) : promptOptions(ctx);
  // Board actions only on our own main phase; in reaction windows the opponent simply passes.
  const type = prompt.view?.type ?? "";
  const myTurn = (snapshot.timing.turnPlayerId || snapshot.activePlayerId) === me;
  if (!effectWaits && type === "MAIN_ACTION" && myTurn) out.push(...boardOptions(ctx));
  for (const action of TEMPO) if (enabledCandidate(prompt, action)) out.push({ key: action, cmd: { cmdType: action }, pause: action === "END_TURN" ? 900 : 450 });
  return out;
}
