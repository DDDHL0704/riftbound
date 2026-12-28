import { standbySpot } from "../../game/flights";
import type { GameEvent, Snapshot } from "../../game/types";
import { boxOf, byOid, centre, standing } from "../Stage";
import type { Box, Scene } from "./kit";
import type { Cast } from "./plan";

/*
 * What lies where: by the rules, and on the page.
 */

/** Where a card lies by the rules, wherever that is on the screen: which battlefield, or what other zone. */
export function lies({ players }: Snapshot, id: string): string {
  const at = Object.values(players).map((p) => p.objects[id]).find(Boolean)?.location;
  return at?.battlefieldObjectId || at?.zone || "";
}

/** A card where it lies in a base or on a battlefield. Null once it is anywhere else, even where it can still be seen: in a hand. */
export const inPlay = (id: string) => {
  const el = byOid(id);
  return el?.matches(".base__units > .obj, .field__row > .obj") ? el : null;
};

/** Where a point that shows on the screen now lies on the table at rest. */
export const still = <P extends { x: number; y: number; w?: number }>(scene: Scene | null, at: P) => scene?.camera.still(at) ?? at;

/** Where a unit on the table comes to lie if it is moved to a battlefield: next to those on its side. Null if it is not that it goes to. */
export function besideBox(scene: Scene | null, field: string, unit: HTMLElement): Box | null {
  const row = byOid(field)?.querySelector<HTMLElement>(unit.closest(".field__row--opp, .side--opp") ? ".field__row--opp" : ".field__row--me");
  const at = boxOf(unit);
  if (!row || !at) return null;
  const all = row.getBoundingClientRect();
  const last = [...row.querySelectorAll<HTMLElement>(":scope > .obj")].at(-1);
  const w = (last && boxOf(last)?.w) || at.w;
  const x = last ? Math.min(last.getBoundingClientRect().right + w * 0.6, all.right - w / 2) : all.left + all.width / 2;
  return still(scene, { ...at, x, y: all.top + all.height / 2, w });
}

/** Where a card was in its player's hand; the opponent's come from the middle of theirs. */
export function handBox(scene: Scene | null, { id, mine }: Cast): Box {
  const card = byOid(id);
  const el = card ?? document.querySelector<HTMLElement>(mine ? ".hand" : ".opp-hand");
  const at = (el && boxOf(el)) ?? { x: window.innerWidth / 2, y: mine ? window.innerHeight : 0, w: 0, turn: 0 };
  return still(scene, card ? at : { ...at, w: 70 });
}

/** Where the standby card lay that this tells of. */
export function standbyBox(scene: Scene | null, was: Snapshot, revealed: GameEvent): Box | null {
  const spot = standbySpot(was, revealed);
  const el = spot && standing(spot);
  const at = el && boxOf(el);
  return at ? still(scene, at) : null;
}

/** Where the chain shows its cards: a spell that has been there so long that its ball went out flies from there. */
export function chainBox(scene: Scene | null): Box {
  const pile = document.querySelector<HTMLElement>(".chainchip__pile");
  const middle = centre(document.querySelector(".fields")) ?? { x: window.innerWidth / 2, y: window.innerHeight / 2 };
  return still(scene, (pile && boxOf(pile)) ?? { ...middle, w: 70, turn: 0 });
}
