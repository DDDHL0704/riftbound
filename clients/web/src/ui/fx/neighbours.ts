import { still } from "./board";
import type { Scene } from "./kit";

type Place = { x: number; y: number };
/** Cards kept where they were, until all that go beside them are gone; and what lies in each of their rows in the meantime. */
export type Held = { cards: Set<HTMLElement>; rows: Map<HTMLElement, HTMLElement[]>; going: number };
/** Where the cards of some rows were. */
export type Rows = Map<HTMLElement, Map<HTMLElement, Place>>;

const inRow = (row: HTMLElement) => [...row.querySelectorAll<HTMLElement>(":scope > .obj")];

/** The cards beside one that is seen to go although it is gone: they do not move into its place before that is over. */
export class Neighbours {
  private scene: Scene | null = null;
  private held = new Set<Held>();
  /** Where the held ones stood before the board changed again. */
  private stood = new Map<HTMLElement, Place>();

  /** The board is about to change. */
  before(scene: Scene | null) {
    this.scene = scene;
    this.stood = new Map([...this.held].flatMap((h) => [...h.cards]).map((el) => [el, this.place(el)]));
  }

  /** Notes where all cards in the row of this one are. */
  note(rows: Rows, el: HTMLElement) {
    const row = el.parentElement!;
    if (!rows.has(row)) rows.set(row, new Map(inRow(row).map((card) => [card, this.place(card)])));
  }

  hold(held: Held, rows: Rows) {
    for (const [row, places] of rows) {
      const cards = inRow(row);
      // One that came at the same time stands in their way.
      if (cards.some((el) => !places.has(el))) continue;
      held.rows.set(row, cards);
      for (const el of cards) {
        // The last to hold a card has it.
        for (const other of this.held) other.cards.delete(el);
        this.keep(el, places.get(el)!);
        held.cards.add(el);
      }
    }
    this.held.add(held);
  }

  /** A card more or less in a row, and those held there would lie over others: they go to their own places now. */
  check() {
    for (const { cards, rows } of this.held)
      for (const [row, had] of rows) {
        const now = inRow(row);
        if (now.length === had.length && now.every((el) => had.includes(el))) continue;
        rows.delete(row);
        const free = now.filter((el) => cards.delete(el));
        for (const el of free) this.keep(el, this.stood.get(el)!);
        // They are seen there first, or there is nothing to move from.
        void row.offsetWidth;
        this.settle(free);
      }
  }

  release(held: Held) {
    this.held.delete(held);
    this.settle(held.cards);
  }

  private place(el: HTMLElement): Place {
    const { x, y } = el.getBoundingClientRect();
    return still(this.scene, { x, y });
  }

  private keep(el: HTMLElement, { x, y }: Place) {
    el.style.transition = "none";
    el.style.translate = "none";
    const now = this.place(el);
    el.style.translate = `${x - now.x}px ${y - now.y}px`;
  }

  private settle(cards: Iterable<HTMLElement>) {
    for (const el of cards) {
      el.style.transition = "translate 0.28s ease-out";
      el.style.translate = "0px 0px";
      const done = () => !this.holds(el) && ["transition", "translate"].forEach((p) => el.style.removeProperty(p));
      // Nothing moves with animations off, or where it stood in its place already.
      const move = el.getAnimations().find((a) => a instanceof CSSTransition && a.transitionProperty === "translate");
      if (move) move.finished.then(done, done);
      else done();
    }
  }

  private holds = (el: HTMLElement) => [...this.held].some((h) => h.cards.has(el));
}
