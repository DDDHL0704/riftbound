import { cardInfo } from "./cards";
import type { GameObject, Snapshot, TableBattlefield } from "./types";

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

/** 我无法造成战斗伤害 and 此处战力低于我的敌方单位无法造成战斗伤害, some with a condition; 眩晕's reminder says it of 该单位 or in other words. */
const DEALS_NONE = /(?:我|敌方单位)无法造成战斗伤害/;

/** What each unit deals in the battle here, once the server has it to be assigned. */
export function damagePoolAt(snapshot: Snapshot, battlefieldId: string) {
  const battle = snapshot.timing.battle;
  return battle?.battlefieldObjectId === battlefieldId && battle.damageAssignment?.isPending ? battle.damageAssignment.damagePool : undefined;
}

/**
 * Both sides' total might at a battlefield as it is dealt in a battle, so the number is the one to be assigned: a stunned
 * unit adds nothing. Null unless both sides have face-up units there, and until `pool`, the server's own count, is there
 * also where only the server knows whether one of them deals its damage: its text says it may not (加里奥, 奥莉安娜,
 * 卑鄙之喉), or its text is not here, as while the catalog loads or after that failed.
 * While the units there fight, also a forecast of the battle (CN 467–468):
 * - each side's units deal their might as damage, and the opposing player assigns it (CN 467.2.c);
 * - a target must take lethal damage before the next one may get any, so a side whose units need no more than
 *   that in all is wiped out whatever the order; a side with a unit that cannot take damage is never wiped out;
 * - only attackers left: they conquer; defenders left: they hold and surviving attackers are recalled (CN 468);
 *   nobody left: the battlefield has no controller (CN 323.6).
 */
export function fieldMight(
  bf: TableBattlefield,
  objects: Record<string, GameObject>,
  meId: string,
  oppId: string | undefined,
  chainPending = false,
  pool?: Record<string, number>,
): FieldMight | null {
  const units = (playerId?: string) =>
    (playerId ? bf.unitsBySide[playerId] ?? [] : []).map((id) => objects[id]).filter((o): o is GameObject => Boolean(o && !o.isFaceDown));
  const sides: Record<Side, GameObject[]> = { me: units(meId), opp: units(oppId) };
  if (!sides.me.length || !sides.opp.length) return null;
  const known = (o: GameObject) => {
    if (pool?.[o.objectId] != null) return true;
    const card = cardInfo(o.cardNo);
    return Boolean(card && o.effectivePower != null && !DEALS_NONE.test(card.effect ?? ""));
  };
  if (![...sides.me, ...sides.opp].every(known)) return null;
  const dealt = (s: Side) => sides[s].reduce((n, o) => n + (pool?.[o.objectId] ?? (isStunned(o) ? 0 : Math.max(0, o.effectivePower ?? 0))), 0);
  const result: FieldMight = { me: dealt("me"), opp: dealt("opp"), forecast: null };

  const attacking = (s: Side) => sides[s].some((o) => o.isAttacking);
  const defending = (s: Side) => sides[s].some((o) => o.isDefending);
  const attacker: Side | null = attacking("me") && defending("opp") ? "me" : attacking("opp") && defending("me") ? "opp" : null;
  if (!attacker) return result;

  // The damage that kills every unit of the side: what each still lacks of its might.
  const lethal = (s: Side) =>
    sides[s].some((o) => o.cannotTakeDamage)
      ? Infinity
      : sides[s].reduce((n, o) => n + Math.max(0, (o.effectivePower ?? 0) - (o.damage ?? 0)), 0);
  const other = (s: Side): Side => (s === "me" ? "opp" : "me");
  const wiped = { me: false, opp: false };
  for (const s of ["me", "opp"] as const) wiped[s] = result[other(s)] > 0 && result[other(s)] >= lethal(s);

  const defender = other(attacker);
  const holder = !wiped[defender] ? defender : !wiped[attacker] ? attacker : null;
  const unsure = chainPending || (bf.standbySlots?.length ?? 0) > 0 || bf.faceDownStandbyCount > 0 || bf.hiddenStandbyCount > 0;
  result.forecast = { attacker, wiped, holder, unsure };
  return result;
}
