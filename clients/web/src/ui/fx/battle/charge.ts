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
    el.dataset.entering = "";
  }

  /** Where it is now, and when this is over, too: those beside it may have gone, and it moves up. */
  at() {
    const at = !this.copy && boxOf(this.el);
    return at ? still(this.scene, at) : this.box;
  }

  frame(now: number) {
    const { el, copy, gone, scene, reach } = this;
    const t = now - this.begun;
    const y = reach * (t < MEET ? leap(t / MEET) : 1 - out((t - MEET) / BACK));
    if (!copy || !gone) {
      el.style.transform = `translateY(${y}px)`;
      return t < MEET + BACK;
    }
    const to = boxOf(el);
    const way = to ? inOut((t - MEET - BACK * 0.6) / HOME) : 0;
    const end = to ? still(scene, to) : gone.box;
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
