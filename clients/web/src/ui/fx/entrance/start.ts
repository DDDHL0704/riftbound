import { cardInfo } from "../../../game/cards";
import type { Snapshot } from "../../../game/types";
import { boxOf } from "../../Stage";
import { handBox, inPlay } from "../board";
import type { Kind } from "../kind";
import type { Scene } from "../kit";
import type { Moments } from "../plan";
import { Entrance } from "./look";

/** Big units entering. */
export class Entrances implements Kind {
  /** Those whose cards are still in the air. */
  private landing = new Map<string, { card: Entrance; place: HTMLElement }>();

  before(plans: Moments[], _was: Snapshot, _now: Snapshot, old: Scene | null) {
    const entered = plans.flatMap((p) => p.entered).map((card) => ({ card, from: handBox(old, card) }));
    return (scene: Scene) => {
      // What comes next does not wait for a card that is still in the air.
      if (plans.some((p) => p.any)) for (const { card } of this.landing.values()) card.hurry();
      entered.forEach(({ card: c, from }, i) => {
        const place = inPlay(c.id);
        if (!place) return;
        const slot = () => {
          const el = inPlay(c.id);
          const at = el && boxOf(el);
          return at && scene.camera.still(at);
        };
        const landed = () => {
          delete this.landing.get(c.id)?.place.dataset.entering;
          this.landing.delete(c.id);
        };
        const entrance = new Entrance(scene, cardInfo(c.cardNo)?.image ?? "", from, slot, landed);
        scene.layer.play(entrance);
        this.arriving(c.id, entrance, place);
        // Of several at once the first has the stage.
        if (i) entrance.hurry();
      });
      // A unit that moves on before its card is down stands in an element of its own there.
      for (const [id, to] of this.landing) {
        const now = inPlay(id);
        if (now && now !== to.place) this.arriving(id, to.card, now);
      }
    };
  }

  /** No unit may be there without being seen. */
  used() {
    for (const { card } of this.landing.values()) card.land();
  }

  finish() {
    for (const { place } of this.landing.values()) delete place.dataset.entering;
    this.landing.clear();
  }

  /** The unit itself is there and can be used, only not seen yet. */
  private arriving(id: string, card: Entrance, place: HTMLElement) {
    delete this.landing.get(id)?.place.dataset.entering;
    place.dataset.entering = "";
    this.landing.set(id, { card, place });
  }
}
