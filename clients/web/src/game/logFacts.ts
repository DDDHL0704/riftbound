import type { GameEvent } from "./types";

/**
 * A card an event names. `hidden`: the server hid it from this viewer (a face-down standby card), so it has no
 * number; a card that merely left play can also arrive without one, and is then not drawn at all.
 */
export type LogRef = { objectId: string; cardNo: string | null; hidden?: true };

/**
 * One rune a payment used, by its card number when the event carries it (the domain colour comes from the card). A
 * replay or a watch names its runes by number alone: a recycled one is back in the rune deck, so its id stays private.
 */
export type PaidRune = { objectId?: string; cardNo?: string };

/**
 * What a payment spent and how (COST_PAID). Runes are exhausted for mana and recycled for power; one rune can be
 * both, and is then listed under both. Mana beyond the runes exhausted here came from the pool, which the event
 * does not itemise.
 */
export type LogPayment = {
  mana: number;
  /** Power by domain colour ("red": 1); "" for power of any colour. */
  power: Record<string, number>;
  experience: number;
  tapped: PaidRune[];
  recycled: PaidRune[];
};

/**
 * `source` is the card a line comes from, by its id: it ties a card's lines together and is never shown. `rewoundTo` is
 * the step the players went back to before.
 */
export type LogFacts = { actor?: string; source?: string; refs?: LogRef[]; pay?: LogPayment; rewoundTo?: number };

/** Whether a payment has anything to itemise; a cost paid with nothing (or only other costs) keeps its own words. */
export function itemised(pay: LogPayment | undefined): pay is LogPayment {
  return Boolean(pay && (pay.mana > 0 || Object.keys(pay.power).length || pay.experience > 0 || pay.tapped.length || pay.recycled.length));
}

const str = (v: unknown) => (typeof v === "string" && v ? v : undefined);
const num = (v: unknown) => (typeof v === "number" && Number.isFinite(v) ? v : 0);
const strings = (v: unknown) => (Array.isArray(v) ? v.filter((x): x is string => typeof x === "string") : undefined);
const visible = (cardNo: unknown) => (typeof cardNo === "string" && cardNo && cardNo !== "HIDDEN" ? cardNo : null);

/**
 * Who acted: the player the event names, else the controller of what caused it. Phase and turn events name no
 * player of their own and stay neutral.
 */
function actorOf(e: GameEvent): string | undefined {
  const p = e.payload ?? {};
  return (
    str(p.playerId) ??
    str(p.controllerId) ??
    str(p.attackingPlayerId) ??
    str(p.causedByPlayerId) ??
    str(p.destroyedByPlayerId) ??
    e.objectRefs?.find((r) => r.role === "来源" && r.controllerId)?.controllerId ??
    undefined
  );
}

/**
 * Per event of one batch, what the record shows beside its text. Cards come from the server's object references.
 * The server hides face-down cards there ("HIDDEN", no number: drawn as a card back) but not every card in a hidden
 * zone, so the record only draws cards its text already names (see LogText). Rune taps and recycles earlier in the
 * same batch fill in runes a payment lists only by id.
 */
export function logFacts(events: GameEvent[]): LogFacts[] {
  const runeCards = new Map<string, string>();
  // Taps and recycles by payment, for a payment event that does not list its runes itself.
  const spent = new Map<string, { tapped: string[]; recycled: string[] }>();
  return events.map((e) => {
    const p = e.payload ?? {};
    const facts: LogFacts = {};
    // A new turn belongs to the player whose turn it is.
    const actor = e.kind === "TURN_PLAYER_ADVANCED" ? str(p.turnPlayerId) : actorOf(e);
    if (actor) facts.actor = actor;
    // Played again by another card's skill, a card is the skill's target (or named as the one played), not its source.
    const again = e.kind === "CARD_PLAYED_FROM_GRAVEYARD" ? (str(p.playedObjectId) ?? str(p.targetObjectId)) : undefined;
    const source = again ?? str(p.sourceObjectId);
    if (source && source !== "HIDDEN") facts.source = source;
    if (e.kind === "MATCH_REWOUND" && typeof p.targetStep === "number") facts.rewoundTo = p.targetStep;
    const refs = (e.objectRefs ?? [])
      .filter((r) => r.role !== "符文" && r.role !== "回收")
      .map((r): LogRef => (r.isHidden || r.objectId === "HIDDEN" ? { objectId: r.objectId, cardNo: null, hidden: true } : { objectId: r.objectId, cardNo: visible(r.cardNo) }));
    if (refs.length) facts.refs = refs;
    for (const r of e.objectRefs ?? []) if ((r.role === "符文" || r.role === "回收") && visible(r.cardNo)) runeCards.set(r.objectId, r.cardNo!);
    const runeId = str(p.sourceObjectId);
    if ((e.kind === "RUNE_TAPPED" || e.kind === "RUNE_RECYCLED") && runeId) {
      if (visible(p.cardNo)) runeCards.set(runeId, p.cardNo as string);
      const paymentId = str(p.paymentId);
      if (paymentId) {
        const s = spent.get(paymentId) ?? { tapped: [], recycled: [] };
        (e.kind === "RUNE_TAPPED" ? s.tapped : s.recycled).push(runeId);
        spent.set(paymentId, s);
      }
    }
    if (e.kind === "COST_PAID") {
      const own = spent.get(str(p.paymentId) ?? "");
      const byId = (objectId: string): PaidRune => (runeCards.has(objectId) ? { objectId, cardNo: runeCards.get(objectId) } : { objectId });
      // A viewer's payment lists its runes by card number (#1282), each group complete; ids then add nothing.
      const runes = (cardNos: unknown, ids: unknown, inBatch?: string[]): PaidRune[] =>
        strings(cardNos)?.map((cardNo) => ({ cardNo })) ?? (strings(ids) ?? inBatch ?? []).map(byId);
      const byTrait = p.powerByTrait && typeof p.powerByTrait === "object" ? (p.powerByTrait as Record<string, unknown>) : {};
      const power: Record<string, number> = {};
      for (const [trait, n] of Object.entries(byTrait)) if (num(n) > 0) power[trait] = num(n);
      // Power the plan did not tie to a domain (a generic power cost) has no colour of its own.
      const generic = num(p.totalPowerCost ?? p.power) - Object.values(power).reduce((a, b) => a + b, 0);
      if (generic > 0) power[""] = generic;
      facts.pay = {
        mana: num(p.totalManaCost ?? p.mana),
        power,
        experience: num(p.experienceCost ?? p.experience),
        tapped: runes(p.tappedRuneCardNos, p.tappedRuneObjectIds, own?.tapped),
        recycled: runes(p.recycledRuneCardNos, p.recycledRuneObjectIds, own?.recycled),
      };
    }
    return facts;
  });
}
