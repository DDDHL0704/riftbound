import { boxOf } from "../Stage";
import { still } from "./board";
import { place, type Box, type Scene } from "./kit";
import type { Effect } from "./layer";

/** What is kept of a card that is gone from the board: its picture, and the numbers on it. */
export type Remains = { box: Box; image: HTMLImageElement; round: number; marks?: HTMLElement };

/** What stands on a unit in the corners of its card. */
const NUMBERS = ".card__power, .card__damage, .card__boon, .card__empower, .card__stun";

/** Takes that of a card on the board, while it is there; null without a picture. `at`: it goes there, and not where it lies. */
export function remains(scene: Scene | null, el: HTMLElement | null, at?: Box | null): Remains | null {
  const image = el?.querySelector<HTMLImageElement>(":scope > .card-slot > .card > .card__art");
  const slot = el?.querySelector<HTMLElement>(":scope > .card-slot");
  const box = el && boxOf(el);
  if (!image?.naturalWidth || !slot || !box) return null;
  const k = at ? at.w / box.w : 1;
  const marks = document.createElement("div");
  marks.className = "gpufx__marks";
  Object.assign(marks.style, { width: `${slot.offsetWidth * k}px`, height: `${slot.offsetHeight * k}px` });
  for (const number of slot.querySelectorAll<HTMLElement>(NUMBERS)) {
    const copy = number.cloneNode(true) as HTMLElement;
    // Its size may come from where it was.
    const { minWidth, height, fontSize } = getComputedStyle(number);
    Object.assign(copy.style, { minWidth, height, fontSize });
    marks.append(copy);
  }
  return { box: at ?? still(scene, box), image, round: parseFloat(getComputedStyle(image).borderTopLeftRadius) * k, marks };
}

/** Puts it up as it was: the card and its numbers. */
export function putUp({ cards }: Scene, card: Remains): HTMLElement {
  const el = document.createElement("div");
  el.className = "gpufx__card is-standing";
  el.style.width = `${card.box.w}px`;
  const picture = document.createElement("img");
  picture.src = card.image.currentSrc;
  el.append(picture);
  cards.append(el, ...(card.marks ? [card.marks] : []));
  putAt(el, card, card.box);
  return el;
}
export function putAt(el: HTMLElement, { marks }: Remains, box: Box) {
  place(el, box);
  if (marks) place(marks, { ...box, turn: 0 });
}

/** A card that is no longer on the board stands where it lay until it is hit; one without a picture only keeps its place. */
export class Stand implements Effect {
  private el: HTMLElement | null;
  private struck = false;

  constructor(
    scene: Scene,
    private card: Remains | null,
    private over: () => void,
  ) {
    this.el = card && putUp(scene, card);
  }

  hit() {
    this.struck = true;
  }

  frame() {
    return !this.struck;
  }

  end() {
    this.el?.remove();
    this.card?.marks?.remove();
    this.over();
  }
}
