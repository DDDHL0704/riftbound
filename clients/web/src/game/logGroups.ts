import type { LogEntry } from "../net/client";
import { itemised } from "./logFacts";

export type LogLine = { entry: LogEntry; count: number; folded: boolean };
/**
 * What the record shows as one row: its first line, and the lines that fold under it until it is opened. `depth` is
 * how many cards were still waiting on the chain when this happened, so an answer sits under the card it answers.
 */
export type LogGroup = { key: number; lines: LogLine[]; depth: number; countered?: true };

// Bookkeeping the table already shows (mana in the pool, passes, phase steps); only the full record has it. A payment
// with runes or a cost to itemise is kept.
const ROUTINE = new Set([
  "MANA_GAINED", "RUNE_TAPPED", "POWER_GAINED", "RUNE_POOL_CLEARED", "PRIORITY_PASSED", "FOCUS_PASSED",
  "TURN_START_BEGAN", "MAIN_PHASE_BEGAN", "OBJECTS_READIED", "TURN_END_CLEANUP_STARTED", "TURN_END_DECLARED",
  "PERMANENT_CONFIRMED", "TRIGGER_QUEUED", "TRIGGERS_MOVED_TO_STACK", "UNTIL_END_OF_TURN_EXPIRED",
  "CLEANUP_REPEATED", "STACK_ITEM_SUSPENDED", "COST_PAID", "RUNE_RECYCLED", "POWER_MODIFIER_EXPIRED",
]);

// Steps of a larger action that the action's own lines already tell (a battle's opening, cleanup and close, a
// played unit arriving). Anything not listed stays in view.
const PROCEDURAL = new Set([
  "BATTLEFIELD_CONTESTED", "SPELL_DUEL_STARTED", "SPELL_DUEL_CLOSED", "BATTLE_DAMAGE_ASSIGNMENT_OPENED", "DAMAGE_REMOVED",
  "BATTLE_CLEANUP_COMPLETED", "BATTLE_RESULT_DETERMINED", "CONTROL_CONFIRMED", "BATTLE_CLOSED", "TRIGGER_CONFIRMED",
  "REFLEXIVE_COPY_CREATED", "UNIT_PLAYED_TO_BASE", "UNIT_PLAYED_TO_BATTLEFIELD", "TOKEN_CEASED_TO_EXIST", "TRIGGERS_ORDERED",
  "PAYMENT_WINDOW_OPENED", "PAYMENT_WINDOW_CLOSED", "BATTLE_ROLES_ESTABLISHED", "LEGEND_EXHAUSTED", "TRIGGER_RESOLVED",
]);

const CARDS = new Set(["CARD_PLAYED", "CARD_PLAYED_FROM_GRAVEYARD", "CARD_HIDDEN"]);
const SKILLS = new Set(["ABILITY_ACTIVATED", "LEGEND_ABILITY_ACTIVATED"]);
/** Something of a card's leaves the chain. */
const ENDS = new Set(["STACK_ITEM_RESOLVED", "STACK_ITEM_COUNTERED", "TRIGGER_NOT_CONFIRMED", "TRIGGER_EXPIRED", "TRIGGER_PAYMENT_DECLINED"]);
/** Never while a card waits on the chain: whatever still seems to is over. */
const CHAIN_EMPTY = new Set(["TURN_END_DECLARED", "TURN_PLAYER_ADVANCED", "SPELL_DUEL_CLOSED", "BATTLE_DECLARED", "MATCH_STARTED"]);
/** Points, battlefields won and the end of a game are never tucked away under the card that brought them. */
const STANDS = /^(SCORE|MATCH|GAME|SERIES|PLAYER|BURNOUT)_|^BATTLEFIELD_(CONQUERED|HELD|CONTROL_)|^BATTLE_(DECLARED|NO_RESULT|SKIPPED)/;

/** Lines that read alike become one with a count; a reveal's or a payment's show different cards or runes and never do. */
function alike(a: LogEntry, b: LogEntry) {
  return a.text === b.text && a.tone === b.tone && a.actor === b.actor && !a.cards && !b.cards && !a.pay && !b.pay;
}

function add(group: LogGroup, entry: LogEntry, folded: boolean) {
  const last = group.lines[group.lines.length - 1];
  if (last && last.folded === folded && alike(last.entry, entry)) last.count++;
  else group.lines.push({ entry, count: 1, folded });
}

/** The same single line again (a refusal repeated, a pass after a pass) only counts up. */
function joinRepeats(groups: LogGroup[]) {
  const out: LogGroup[] = [];
  for (const g of groups) {
    const last = out[out.length - 1];
    if (last && last.lines.length === 1 && g.lines.length === 1 && last.depth === g.depth && alike(last.lines[0].entry, g.lines[0].entry))
      last.lines[0].count += g.lines[0].count;
    else out.push(g);
  }
  return out;
}

/** The entries of one server message (one tick) belong to one action. */
function actions(entries: LogEntry[]) {
  const out: LogEntry[][] = [];
  for (const e of entries) {
    const last = out[out.length - 1];
    if (last && last[0].tick === e.tick) last.push(e);
    else out.push([e]);
  }
  return out;
}

/** The runes called and the card drawn as every turn begins, right before its main phase: held battlefields' skills may have come first. */
function turnSteps(action: LogEntry[]) {
  const steps = new Set<LogEntry>();
  const kinds = new Set(["CARD_DRAWN", "RUNES_CALLED"]);
  for (let i = action.findIndex((e) => e.kind === "MAIN_PHASE_BEGAN") - 1; i >= 0 && kinds.size; i--) {
    if (kinds.delete(action[i].kind)) steps.add(action[i]);
    else if (!ROUTINE.has(action[i].kind)) break;
  }
  return steps;
}

/** A card played or a skill used, and its row. */
type Play = { source?: string; group: LogGroup };
/** What waits on the chain: such a card itself, or a skill it set off. */
type Wait = { play: Play; what: "itself" | "skill" };
/** How things stand after an action. Never changed in place: going back to before a step takes up the one of that time again. */
type Standing = {
  /** In the order they went on, so the last is the one to resolve. */
  chain: Wait[];
  /** The chain was seen empty since the record began: nothing waits on it that the record does not know of. */
  whole: boolean;
  countered: Set<LogGroup>;
  /** Cards countered whose own number is out of sight, as they went back to a hand; which ones is not known yet. */
  unseen: LogEntry[];
  turn?: LogGroup;
};
const START: Standing = { chain: [], whole: false, countered: new Set(), unseen: [] };

/**
 * The record with one row to a card played or a skill used: paying for it, the chain, its resolution and what that did
 * fold under it, however many answers came in between. They are told apart by the card they come from, the one thing a
 * player's, a watcher's and a replay's events all carry. The runes and the draw every turn begins with fold under the
 * turn's own line. The rest is as the server tells it, one row to an action.
 */
export function logGroups(entries: LogEntry[]): LogGroup[] {
  const groups: LogGroup[] = [];
  const open = (e: LogEntry, depth: number) => {
    const group: LogGroup = { key: e.id, lines: [{ entry: e, count: 1, folded: false }], depth };
    groups.push(group);
    return group;
  };
  let now = START;
  const before: { step: number; was: Standing }[] = [];
  const depth = () => new Set(now.chain.filter((w) => w.what === "itself").map((w) => w.play)).size;
  const cards = () => now.chain.filter((w) => w.what === "itself" && CARDS.has(w.play.group.lines[0].entry.kind));
  const waiting = (e: LogEntry) => {
    if (e.source) return now.chain.filter((w) => w.play.source === e.source).pop();
    // A spell that went back to a hand or a deck as it resolved has no number left for a watcher: the last of them it is.
    return e.kind === "STACK_ITEM_RESOLVED" && !e.text.includes("技能") ? cards().pop() : undefined;
  };
  const counter = (group: LogGroup, e?: LogEntry) => {
    now = { ...now, countered: new Set(now.countered).add(group) };
    if (e) add(group, e, true);
  };
  /** Once no more cards wait than were countered out of sight, those are the ones. Until then none is marked. */
  const tellUnseen = () => {
    const left = cards();
    const { unseen } = now;
    if (!now.whole || !unseen.length || left.length !== unseen.length) return;
    now = { ...now, chain: now.chain.filter((w) => !left.includes(w)), unseen: [] };
    for (const w of left) counter(w.play.group, unseen.length === 1 ? unseen[0] : undefined);
  };

  for (const action of actions(entries)) {
    const { step } = action[0];
    if (step !== undefined) before.push({ step, was: now });
    const steps = turnSteps(action);
    const begun: Play[] = [];
    let rest: LogGroup | undefined;
    // The card this action is about: the one that resolves, else one that still waits and is named as the cause.
    const resolves = action.find((e) => e.kind === "STACK_ITEM_RESOLVED" || e.kind === "STACK_ITEM_SUSPENDED");
    // A card countered out of sight names no cause: that is the last on the chain, the one resolving.
    const counters = action.some((e) => e.kind === "STACK_ITEM_COUNTERED");
    const about = resolves ? waiting(resolves) : (action.filter((e) => e.source).map(waiting).find(Boolean) ?? (counters ? now.chain[now.chain.length - 1] : undefined));
    let play = about?.play;

    for (const e of action) {
      if (e.tone !== "event") {
        open(e, 0);
        continue;
      }
      if (e.kind === "MATCH_REWOUND") {
        // The chain and the countered cards are again as they were before that step (the first one after it, if it has no lines).
        now = before.find((b) => b.step >= (e.rewoundTo ?? Infinity))?.was ?? START;
        open(e, 0);
        continue;
      }
      if (CHAIN_EMPTY.has(e.kind)) {
        now = { ...now, chain: [], unseen: [], whole: true };
        play = undefined;
      }
      // A card a skill plays from the graveyard is told twice, as played and then as coming from there: one row, saying where from.
      const again = e.kind === "CARD_PLAYED_FROM_GRAVEYARD" && e.source ? begun.find((p) => p.source === e.source) : undefined;
      if (again) {
        again.group.lines[0].entry = e;
        continue;
      }
      // A skill used while paying for a card is part of paying for it.
      if (CARDS.has(e.kind) || (SKILLS.has(e.kind) && !begun.length)) {
        play = { source: e.source, group: open(e, depth()) };
        begun.push(play);
        continue;
      }
      if (e.kind === "TURN_PLAYER_ADVANCED") {
        const turn = open(e, 0);
        now = { ...now, turn };
        // The clean-up the last turn ended with is a step of every turn too.
        if (rest?.lines.every((l) => PROCEDURAL.has(l.entry.kind))) {
          groups.splice(groups.indexOf(rest), 1);
          for (const l of rest.lines) add(turn, l.entry, true);
        }
        rest = undefined;
        continue;
      }
      // The battle goes on after what just resolved.
      if (/^BATTLE_(?!ROLES)/.test(e.kind) && !begun.length) play = undefined;
      let own = begun.find((p) => p.source && p.source === e.source) ?? play;
      if (own && own.source === e.source && (e.kind === "STACK_ITEM_ADDED" || e.kind === "TRIGGER_QUEUED"))
        now = { ...now, chain: [...now.chain, { play: own, what: e.kind === "STACK_ITEM_ADDED" ? "itself" : "skill" }] };
      if (ENDS.has(e.kind)) {
        const ended = waiting(e);
        if (ended) now = { ...now, chain: now.chain.filter((w) => w !== ended) };
        if (e.kind === "STACK_ITEM_COUNTERED") {
          // Told under both: what the one card did, and how the other ended.
          if (ended?.what === "itself") counter(ended.play.group);
          if (ended && ended.play !== own) add(ended.play.group, e, true);
          if (!e.source && !e.text.endsWith("技能失效")) now = { ...now, unseen: [...now.unseen, e] };
        } else {
          own = ended?.play;
          if (e.kind === "STACK_ITEM_RESOLVED") play = own;
        }
        tellUnseen();
      }
      if (steps.has(e) && now.turn) add(now.turn, e, true);
      else if (ROUTINE.has(e.kind) && !itemised(e.pay)) continue;
      else if (own && !STANDS.test(e.kind)) add(own.group, e, true);
      // Asking to go back answers no card.
      else if (!rest) rest = open(e, e.kind.startsWith("REWIND_") ? 0 : depth());
      else add(rest, e, steps.has(e) || PROCEDURAL.has(e.kind));
    }
    // A row begins with what happened, not with a step on the way there.
    if (rest && PROCEDURAL.has(rest.lines[0].entry.kind)) {
      const at = rest.lines.findIndex((l) => !l.folded && !PROCEDURAL.has(l.entry.kind));
      if (at > 0) {
        rest.lines[0].folded = true;
        rest.lines.unshift(...rest.lines.splice(at, 1));
      }
    }
  }
  for (const group of now.countered) group.countered = true;
  return joinRepeats(groups);
}

// A rune tap (or recycle) is followed by a "gained mana (power)" event saying the same thing.
const ECHOES: Record<string, string> = { MANA_GAINED: "RUNE_TAPPED", POWER_GAINED: "RUNE_RECYCLED" };

/** The full record: every line in the order it happened, nothing folded. */
export function fullGroups(entries: LogEntry[]): LogGroup[] {
  let last = "";
  const told = entries.filter((e) => {
    const echo = ECHOES[e.kind] === last;
    last = e.kind;
    return !echo;
  });
  return joinRepeats(
    actions(told).map((action) => {
      const group: LogGroup = { key: action[0].id, lines: [], depth: 0 };
      for (const e of action) add(group, e, false);
      return group;
    }),
  );
}
