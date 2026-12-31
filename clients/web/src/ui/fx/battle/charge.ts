import { boxOf } from "../../Stage";
import { still } from "../board";
import { inOut, leap, mix, out, type Box, type Scene } from "../kit";
import type { Effect } from "../layer";
import { putAt, putUp, type Remains } from "../remains";

/** Seconds until the two sides meet. */
export const MEET = 0.17;
/** Seconds it takes to come back to its place, and to go on from there to another. */
const BACK = 0.32;
const HOME = 0.3;

/** A unit that still stands runs at the others and back. Its card itself does that; where it was put elsewhere meanwhile, a likeness that then goes there. */
export class Charge implements Effect {
  private begun: number;
  private copy: HTMLElement | null = null;

  constructor(
    private scene: Scene,
    private el: HTMLElement,
    /** What it looked like where it fought, if it is there no longer. */
    private gone: Remains | null,
    private box: Box,
    private reach: number,
  ) {
    this.begun = scene.layer.now;
    if (!gone) return;
    this.copy = putUp(scene, gone);
    el.dataset.entering = "back";
  }

  /** Where it is now, and when this is over, too: those beside it may have gone, and it moves up. Null once it has left there itself. */
  at(): Box | null {
    if (this.copy) return this.box;
    const at = boxOf(this.el);
    return at && still(this.scene, at);
  }

  /** The card itself is what counts now, wherever its likeness has got to. */
  land() {
    if (this.copy) this.end();
  }

  frame(now: number) {
    const { el, copy, gone, scene, reach } = this;
    const t = now - this.begun;
    const y = reach * (t < MEET ? leap(t / MEET) : 1 - out((t - MEET) / BACK));
    if (gone && !copy) return false;
    if (!copy || !gone) {
      el.style.transform = `translateY(${y}px)`;
      return t < MEET + BACK;
    }
    const to = boxOf(el);
    // It has gone on from there already.
    if (!to) return false;
    const way = inOut((t - MEET - BACK * 0.6) / HOME);
    const end = still(scene, to);
    this.box = { x: mix(gone.box.x, end.x, way), y: mix(gone.box.y + y, end.y, way), w: mix(gone.box.w, end.w, way), turn: mix(gone.box.turn, end.turn, way) };
    copy.style.width = `${this.box.w}px`;
    putAt(copy, gone, this.box);
    if (gone.marks) gone.marks.style.opacity = String(1 - way);
    return t < MEET + BACK * 0.6 + HOME;
  }

  end() {
    this.el.style.removeProperty("transform");
    if (!this.copy) return;
    delete this.el.dataset.entering;
    this.copy.remove();
    this.copy = null;
    this.gone?.marks?.remove();
  }
}
