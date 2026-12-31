import { cardInfo } from "../../../game/cards";
import { flightDelay } from "../../../game/flights";
import type { Snapshot } from "../../../game/types";
import { boxOf, byOid, unitOn } from "../../Stage";
import { chainBox, inPlay, still } from "../board";
import { wornBox } from "../gear/worn";
import type { Kind } from "../kind";
import type { Box, Scene } from "../kit";
import type { Effect } from "../layer";
import type { Neighbours, Rows } from "../neighbours";
import type { Moments } from "../plan";
import { remains, type Remains } from "../remains";
import { MAGIC } from "../spell/colors";
import { Leaving } from "../spell/leaving";
import { DEEDS, lookOf, named } from "../spell/plan";
import { PLAIN } from "./plain";
import type { Act } from "./plan";

/** Next to a spell: how much smaller it is where it hits, how much weaker, and how little it shakes the table. */
const SIZE = 0.58;
const SHARE = 0.6;
const JOLT = 0.4;
/** A card that was moved has glided to its new place by then (Card.tsx). */
const GLIDE = 0.3;

const objectOf = ({ players }: Snapshot, id: string) => Object.values(players).map((p) => p.objects[id]).find(Boolean);
const onTable = (board: Snapshot, id: string) => {
  const at = objectOf(board, id)?.location;
  return at?.zone === "BASE" || Boolean(at?.battlefieldObjectId);
};
/** The table changes its size with the window, and with the log beside it. */
const layoutNow = () => {
  const board = document.querySelector<HTMLElement>(".board");
  return `${board?.offsetWidth} ${board?.offsetHeight}`;
};
/** How far down the page the top of what places are measured from is (camera.ts, still). */
const topOf = (scene: Scene | null) => window.scrollY + (scene?.layer.scrolled ?? 0);
/** Of several things that happen to a unit in one step the worst is what shows. */
const weight = ({ killed, damage, deed }: Act) => (killed ? 1e6 : 0) + damage * DEEDS.length - DEEDS.indexOf(deed);

/** Something that has its turn only at that time, and once the card it comes from is down (fx/entrance). It finds the table as it is by then. */
class Later implements Effect {
  constructor(
    private at: number,
    private source: string,
    private act: () => void,
  ) {}
  frame(now: number) {
    if (now < this.at || inPlay(this.source)?.dataset.entering !== undefined) return true;
    this.act();
    return false;
  }
  end() {}
}

/**
 * Abilities that do something to units. What a spell of the same color throws comes straight out of their card, only
 * quicker, smaller and quieter. Nothing waits for it: numbers and sounds are there at once.
 */
export class Skills implements Kind {
  /** Where cards that have left the table were seen last: what they still do comes from there. By how far down the page that is, and only for as long as the table is laid out like that. */
  private left = new Map<string, Box & { layout: string }>();

  constructor(private neighbours: Neighbours) {}

  before(plans: Moments[], was: Snapshot, now: Snapshot, scene: Scene | null) {
    this.neighbours.before(scene);
    for (const id of Object.values(was.players).flatMap((p) => Object.keys(p.objects))) {
      if (!onTable(was, id) || onTable(now, id)) continue;
      const at = this.place(scene, id);
      if (at) this.left.set(id, { ...at, y: at.y + topOf(scene), layout: layoutNow() });
    }
    const all = named(plans.flatMap((p) => p.acts), was, now);
    // A spell or a battle that gets at the same unit is what shows there.
    const taken = new Set(plans.flatMap((p) => [...p.hits.map((h) => h.target), ...p.fallen]));
    const acts = all.filter((a, i) => !taken.has(a.target) && !all.some((b, j) => b.target === a.target && (weight(b) > weight(a) || (weight(b) === weight(a) && j < i))));
    const kept = new Map<string, Remains>();
    const rows: Rows = new Map();
    const stood = new Map<string, Box>();
    for (const { target, killed, banished } of acts) {
      const el = unitOn(target);
      const at = el && boxOf(el);
      if (!at) continue;
      stood.set(target, still(scene, at));
      if (!(killed || banished) || onTable(now, target)) continue;
      const card = remains(scene, el);
      if (card) kept.set(target, card);
      this.neighbours.note(rows, el);
    }
    return (scene: Scene) => {
      const { layer, camera } = scene;
      const leaving = new Leaving(scene, this.neighbours, this);
      let shaken = false;
      acts.forEach((act, i) => {
        const { source, target, deed, killed, banished } = act;
        const there = onTable(now, target);
        /** It may be moved along by others while the light is on its way. */
        let at = stood.get(target) ?? null;
        const where = () => {
          const el = there ? unitOn(target) : null;
          const seen = el && boxOf(el);
          return (at = seen ? camera.still(seen) : at)!;
        };
        if (!where()) return;
        const look = lookOf(cardInfo(act.cardNo || (objectOf(now, source) ?? objectOf(was, source))?.cardNo));
        const magic = look ? MAGIC[look] : PLAIN;
        const share = SHARE * acts.filter((a) => a.source === source).length ** -0.5;
        const goes = !there && (killed || banished);
        // What it does to itself needs no way, and one that goes back to a hand is on its way there already.
        const near = source === target || (!there && !goes);
        const wait = flightDelay(i, acts.length) + (act.led && there && deed !== "move" ? GLIDE : 0);
        const gone = goes ? leaving.goes(magic, kept.get(target), this.origin(scene, source), Infinity) : null;
        const strike = (at: Box, dx: number, dy: number, from: { x: number; y: number }) => {
          layer.play(magic.strike[deed](scene, { at, from, dx, dy, deed, gone: goes, share, size: SIZE }));
          // Once for all of them.
          if (deed === "harm" && !shaken) camera.jolt(at.x, at.y, magic.jolt * JOLT);
          if (deed === "harm") shaken = true;
          gone?.hit(dx, dy);
        };
        layer.play(
          new Later(layer.now + wait, source, () => {
            if (near) return strike(where(), 0, 0, where());
            const ball = magic.gather(scene, this.origin(scene, source), true);
            layer.play(ball.loose(where, (at, dx, dy) => strike(at, dx, dy, ball.home)));
          }),
        );
      });
      leaving.hold(rows);
      this.neighbours.check();
    };
  }

  finish(past: boolean) {
    if (past) this.left.clear();
  }

  /** Where a card shows on the table: a unit, gear, a legend or a battlefield. */
  private place(scene: Scene | null, id: string): Box | null {
    const el = unitOn(id) ?? byOid(id)?.querySelector<HTMLElement>(":scope > .field__mid .field__card");
    const at = el && boxOf(el);
    return at ? still(scene, at) : wornBox(scene, id);
  }

  /** Where an ability comes from. Of a card this player does not see, that is where the chain is, and tells nothing. */
  private origin(scene: Scene, id: string): Box {
    const left = this.left.get(id);
    return this.place(scene, id) ?? (left?.layout === layoutNow() ? { ...left, y: left.y - topOf(scene) } : chainBox(scene));
  }
}
