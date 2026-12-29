import { cardInfo } from "./cards";
import type { GameObject, TableBattlefield } from "./types";

type Side = "me" | "opp";

/**
 * A battle's likely result from what the two sides deal, as the server reports it (`effectivePower` already
 * holds Assault/Shield while the units attack or defend). It knows nothing of spells, standby cards or triggers.
 */
export type BattleForecast = {
  /** The side whose units are attacking. */
  attacker: Side;
  /** Each side whose units all take lethal damage. */
  wiped: Record<Side, boolean>;
  /** Who keeps or takes the battlefield afterwards; null when nobody is left there (CN 323.6). */
  holder: Side | null;
  /** A standby card here or a pending chain item can still change it. */
  unsure: boolean;
};

export type FieldMight = { me: number; opp: number; forecast: BattleForecast | null };

/** Stunned for this turn: the server marks it with the STUNNED turn effect (watchers and replays are sent the 眩晕 tag instead). A stunned unit deals no combat damage. */
export function isStunned(object?: GameObject) {
  return Boolean(object && ((object.untilEndOfTurnEffects as string[] | undefined)?.includes("STUNNED") || object.tags?.includes("眩晕")));
}

/** Boons on a unit, each +1 might: the server's count (#491), else 1 when only the 增益 tag is present. */
export function boonCountOf(object?: GameObject) {
  if (!object) return 0;
  if (typeof object.boonCount === "number") return object.boonCount;
  return object.tags?.includes("增益") ? 1 : 0;
}

const marked = (object: GameObject | undefined, mark: string) =>
  ((object?.untilEndOfTurnEffects ?? []) as string[]).filter((e) => e === mark || e.startsWith(`${mark}:`));

/** How many times over a unit takes no damage the next time it would (反击风暴): the server marks each on its own, from the second on with a number. */
export const wardsOf = (object?: GameObject) => marked(object, "PREVENT_NEXT_DAMAGE_THIS_TURN").length;

/**
 * The damage that kills a unit when it is dealt all at once, as one side's is in a battle. Null where that hangs on what its
 * controller has take effect first: points it is spared (忍法！气合盾) go further before the damage is doubled (莲花陷阱) than
 * after. All of the next damage warded off leaves none either way.
 */
function lethalDamage(o: GameObject): number | null {
  if (o.cannotTakeDamage || wardsOf(o) > 0) return Infinity;
  const spared = marked(o, "DAMAGE_PREVENTION_THIS_TURN").reduce((n, e) => n + Number(e.slice(e.lastIndexOf(":") + 1)), 0);
  const doubled = marked(o, "DAMAGE_RECEIVED_DOUBLED_THIS_TURN").length;
  const left = Math.max(0, Math.max(1, o.effectivePower ?? 0) - (o.damage ?? 0));
  return spared && doubled ? null : Math.ceil(left / 2 ** doubled) + spared;
}

/** 我无法造成战斗伤害 and 此处战力低于我的敌方单位无法造成战斗伤害, some with a condition; 眩晕's reminder says it of 该单位 or in other words. */
const DEALS_NONE = /(?:我|敌方单位)无法造成战斗伤害/;

/**
 * Both sides' total might at a battlefield as it is dealt in a battle, so the number is the one to be assigned: a stunned
 * unit adds nothing. The server counts it for each unit that fights (`combatDamage`). Null unless both sides have face-up
 * units there, and before the battle also where only the server knows whether one of them will deal its damage: its text
 * says it may not (加里奥, 奥莉安娜, 卑鄙之喉), or its text is not here, as while the catalog loads or after that failed.
 * While the units there fight, also a forecast of the battle (CN 467–468):
 * - each side's units deal their might as damage, and the opposing player assigns it (CN 467.2.c);
 * - a target must take lethal damage before the next one may get any, so a side whose units need no more than
 *   that in all is wiped out whatever the order; a side with a unit that takes no damage is never wiped out. There is no
 *   forecast where what a unit needs is still for its controller to settle (see `lethalDamage`);
 * - only attackers left: they conquer; defenders left: they hold and surviving attackers are recalled (CN 468);
 *   nobody left: the battlefield has no controller (CN 323.6).
 */
export function fieldMight(
  bf: TableBattlefield,
  objects: Record<string, GameObject>,
  meId: string,
  oppId: string | undefined,
  chainPending = false,
): FieldMight | null {
  const units = (playerId?: string) =>
    (playerId ? bf.unitsBySide[playerId] ?? [] : []).map((id) => objects[id]).filter((o): o is GameObject => Boolean(o && !o.isFaceDown));
  const sides: Record<Side, GameObject[]> = { me: units(meId), opp: units(oppId) };
  if (!sides.me.length || !sides.opp.length) return null;
  const known = (o: GameObject) => {
    if (o.combatDamage != null) return true;
    const card = cardInfo(o.cardNo);
    return Boolean(card && o.effectivePower != null && !DEALS_NONE.test(card.effect ?? ""));
  };
  if (![...sides.me, ...sides.opp].every(known)) return null;
  const dealt = (s: Side) => sides[s].reduce((n, o) => n + (o.combatDamage ?? (isStunned(o) ? 0 : Math.max(0, o.effectivePower ?? 0))), 0);
  const result: FieldMight = { me: dealt("me"), opp: dealt("opp"), forecast: null };

  const attacking = (s: Side) => sides[s].some((o) => o.isAttacking);
  const defending = (s: Side) => sides[s].some((o) => o.isDefending);
  const attacker: Side | null = attacking("me") && defending("opp") ? "me" : attacking("opp") && defending("me") ? "opp" : null;
  if (!attacker) return result;

  const other = (s: Side): Side => (s === "me" ? "opp" : "me");
  const wiped = { me: false, opp: false };
  for (const s of ["me", "opp"] as const) {
    const taken = result[other(s)];
    const lethal = sides[s].map(lethalDamage);
    if (!taken || lethal.includes(Infinity)) continue;
    if (lethal.includes(null)) return result;
    wiped[s] = taken >= lethal.reduce<number>((n, x) => n + x!, 0);
  }

  const defender = other(attacker);
  const holder = !wiped[defender] ? defender : !wiped[attacker] ? attacker : null;
  const unsure = chainPending || (bf.standbySlots?.length ?? 0) > 0 || bf.faceDownStandbyCount > 0 || bf.hiddenStandbyCount > 0;
  result.forecast = { attacker, wiped, holder, unsure };
  return result;
}
