import type { Scene } from "../kit";
import type { Held, Neighbours, Rows } from "../neighbours";
import { Stand, type Remains } from "../remains";
import type { Dying, End, Magic } from "./magic";

/** So many cards are seen to go at a time, each on a canvas of its own; more of them only vanish in a burst. */
const DYING = { full: 4, spare: 2 };

/** Cards that are gone from the board but are seen to go, once something gets to them. Those beside them wait for all of that. */
export class Leaving {
  private held: Held = { cards: new Set(), rows: new Map(), going: 0 };

  constructor(
    private scene: Scene,
    private neighbours: Neighbours,
    /** Whose cards count towards that number. */
    private by: object,
  ) {}

  /** How one goes: as the color of what gets to it has it, or it stands until it is hit and vanishes. Without a picture, and of a unit that lives on elsewhere, only its place stays until then. */
  goes({ slay }: Pick<Magic, "slay">, left: Remains | undefined, from: End["from"], wait: number): Dying {
    const { held, scene } = this;
    held.going++;
    const over = () => {
      if (!--held.going) this.neighbours.release(held);
    };
    if (left && scene.layer.playing(this.by) < DYING[scene.layer.spare ? "spare" : "full"]) {
      const card = slay(scene, left, { from, wait, over });
      scene.layer.play(card, { by: this.by });
      return card;
    }
    const stand = new Stand(scene, left ?? null, over);
    scene.layer.play(stand);
    return stand;
  }

  /** All of them are known by now; `rows` is what lay beside them. */
  hold(rows: Rows) {
    if (this.held.going) this.neighbours.hold(this.held, rows);
  }
}
