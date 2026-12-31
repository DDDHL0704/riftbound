import type { GameEvent, Snapshot } from "../../../game/types";
import { byOid, centre } from "../../Stage";
import { MEET } from "../battle/charge";
import { still } from "../board";
import { soundEvent, tellEvent } from "../gpu";
import type { Kind } from "../kind";
import type { Scene } from "../kit";
import type { Moments } from "../plan";
import { Guard, MIDDLE, Pillar, Streak, type Field } from "./look";
import type { Points } from "./plan";
import { LANDS, noPointsComing, pointsSent } from "./score";

type Point = { x: number; y: number };

/** Seconds after the two sides met: the light that takes the battlefield does not run over that. It is heard when it would be without. */
const AFTER_CLASH = 0.12;

/** Battlefields that are conquered or held, and points on their way to the score. */
export class Conquests implements Kind {
  /** What has happened and is not told yet, in the order it happened; for a point, where on the screen it came from. */
  private due = new Map<GameEvent, Point | null>();

  before(plans: Moments[], _was: Snapshot, _now: Snapshot, old: Scene | null) {
    const taken = plans.flatMap((p) => p.taken);
    const points = plans.flatMap((p) => p.points);
    const fought = new Set(plans.flatMap((p) => p.clashes.map((c) => c.field)));
    for (const { told } of plans) for (const event of told) this.due.set(event, null);
    for (const p of points) this.due.set(p.event, centre(byOid(p.from)));
    // A battlefield can give way to another the moment it is held, and a card that brought a point may be gone.
    const fields = new Map(taken.map(({ field }) => [field, fieldBox(old, field)]));
    const from = new Map(points.map((p) => [p, spot(old, byOid(p.from))]));
    return (scene: Scene) => {
      const place = (id: string) => () => fieldBox(scene, id) ?? fields.get(id)!;
      for (const { event, field, mine, held } of taken) {
        const tell = () => this.tell(event);
        if (fought.has(field)) this.sound(scene, event);
        if (place(field)()) scene.layer.play(held ? new Guard(scene, place(field), mine, tell) : new Pillar(scene, place(field), mine, tell, fought.has(field) ? MEET + AFTER_CLASH : 0));
        else this.tell(event, false);
      }
      points.forEach((p, i) => {
        const to = spot(scene, byOid(`score:${p.player}`));
        const source = fields.get(p.from) ? place(p.from) : () => from.get(p)!;
        if (!to || !source()) return this.tell(p.event, false);
        this.send(p);
        // Several at once come one after the other, as far as there is time for that.
        const lands = LANDS + Math.min(i, 1) * 0.04;
        const leaves = fought.has(p.from) ? MEET : taken.some((t) => t.field === p.from) ? MIDDLE : 0.05;
        scene.layer.play(new Streak(scene, source, to, p.mine, leaves, lands, () => this.arrive(p)));
      });
    };
  }

  finish(past: boolean) {
    noPointsComing();
    // A page nobody sees is still heard.
    if (past && !document.hidden) this.due.clear();
    for (const event of this.due.keys()) this.tell(event, false);
  }

  private sound({ layer }: Scene, event: GameEvent) {
    const at = layer.now + MIDDLE;
    layer.play({
      frame: (now) => {
        if (now < at) return true;
        if (this.due.has(event)) soundEvent(event);
        return false;
      },
      end() {},
    });
  }

  private send(p: Points) {
    pointsSent(p.player, p.amount);
    // Should the frames stop coming, the score is right all the same.
    setTimeout(() => this.arrive(p), 480);
  }

  private arrive(p: Points) {
    if (!this.due.has(p.event)) return;
    pointsSent(p.player, -p.amount);
    this.tell(p.event);
  }

  /** Its stamp, number and sound: once, now. A stamp that nobody sees would still be up as the page is back. */
  private tell(event: GameEvent, lit = true) {
    const from = this.due.get(event) ?? null;
    if (!this.due.delete(event)) return;
    if (document.hidden) soundEvent(event);
    else tellEvent(event, lit, from);
  }
}

const spot = (scene: Scene | null, el: Element | null): Point | null => {
  const at = centre(el);
  return at && still(scene, at);
};

/** A battlefield as it lies on the table; the effects have it at the size it is drawn. */
function fieldBox(scene: Scene | null, id: string): Field | null {
  const el = byOid(id);
  const field = area(scene, el);
  return field && { ...field, card: area(scene, el?.querySelector<HTMLElement>(".field__card")) ?? { ...field, half: [0, 0] } };
}

function area(scene: Scene | null, el: HTMLElement | null | undefined): Field["card"] | null {
  const at = el && spot(scene, el);
  return at ? { ...at, half: [el.offsetWidth / 2, el.offsetHeight / 2] } : null;
}
