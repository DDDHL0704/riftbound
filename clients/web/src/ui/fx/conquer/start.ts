import type { GameEvent, Snapshot } from "../../../game/types";
import { byOid, centre } from "../../Stage";
import { still } from "../board";
import { tellEvent } from "../gpu";
import type { Kind } from "../kind";
import type { Scene } from "../kit";
import type { Moments } from "../plan";
import { Guard, MIDDLE, Pillar, Streak, type Field } from "./look";
import type { Points } from "./plan";
import { LANDS, noPointsComing, pointsSent } from "./score";

type Point = { x: number; y: number };

/** Battlefields that are conquered or held, and points on their way to the score. */
export class Conquests implements Kind {
  /** What has happened and is not told yet, in the order it happened. */
  private due = new Set<GameEvent>();

  before(plans: Moments[], _was: Snapshot, _now: Snapshot, old: Scene | null) {
    const taken = plans.flatMap((p) => p.taken);
    const points = plans.flatMap((p) => p.points);
    for (const { told } of plans) for (const event of told) this.due.add(event);
    // A battlefield can give way to another the moment it is held, and a card that brought a point may be gone.
    const fields = new Map(taken.map(({ field }) => [field, fieldBox(old, field)]));
    const from = new Map(points.map((p) => [p, fields.get(p.from) ?? spot(old, byOid(p.from))]));
    return (scene: Scene) => {
      for (const { event, field, mine, held } of taken) {
        const at = fields.get(field);
        const tell = () => this.tell(event);
        if (at) scene.layer.play(held ? new Guard(scene, at, mine, tell) : new Pillar(scene, at, mine, tell));
        else this.tell(event, false);
      }
      points.forEach((p, i) => {
        const to = spot(scene, byOid(`score:${p.player}`));
        const start = from.get(p);
        if (!to || !start) return this.tell(p.event, false);
        this.send(p);
        // Several at once come one after the other, as far as there is time for that.
        const lands = LANDS + Math.min(i, 1) * 0.04;
        scene.layer.play(new Streak(scene, start, to, p.mine, taken.some((t) => t.field === p.from) ? MIDDLE : 0.05, lands, () => this.arrive(p)));
      });
    };
  }

  finish(past: boolean) {
    noPointsComing();
    // A page nobody sees is still heard.
    if (past && !document.hidden) this.due.clear();
    for (const event of this.due) this.tell(event, false);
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

  /** Its stamp, number and sound: once, now. */
  private tell(event: GameEvent, lit = true) {
    if (this.due.delete(event)) tellEvent(event, lit);
  }
}

const spot = (scene: Scene | null, el: Element | null): Point | null => {
  const at = centre(el);
  return at && still(scene, at);
};

/** A battlefield as it lies on the table; the effects have it at the size it is drawn. */
function fieldBox(scene: Scene | null, id: string): Field | null {
  const el = byOid(id);
  const at = spot(scene, el);
  const card = el?.querySelector<HTMLElement>(".field__card");
  return el && at && { ...at, half: [el.offsetWidth / 2, el.offsetHeight / 2], card: [(card?.offsetWidth ?? 0) / 2, (card?.offsetHeight ?? 0) / 2] };
}
