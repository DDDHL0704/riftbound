import { cardInfo } from "../../../game/cards";
import { flightTime } from "../../../game/flights";
import { motionSpeed } from "../../../game/motion";
import type { Snapshot } from "../../../game/types";
import { boxOf, byOid } from "../../Stage";
import { inPlay, still } from "../board";
import type { Kind } from "../kind";
import type { Box, Scene } from "../kit";
import type { Rgb } from "../layer";
import { lightOf } from "../legend/look";
import type { Held, Neighbours, Rows } from "../neighbours";
import type { Moments } from "../plan";
import { remains, type Remains } from "../remains";
import { Shatter } from "../shatter";
import type { Spells } from "../spell/start";
import { Clasp, Glint } from "./look";
import { wornBox } from "./worn";

/** Seconds until a card is down: one from one's own hand glides there, whatever 动画速度 says (Card.tsx, SPRING). */
const GLIDE = 0.2;
/** So many cards break at a time, each on a canvas of its own; more of them only vanish. */
const BREAKING = { full: 6, spare: 3 };

/** Gear that comes into play, is put on a unit, or is destroyed. */
export class Gear implements Kind {
  /** Those that are not down yet, by their timer. */
  private coming = new Map<number, HTMLElement>();

  constructor(
    private neighbours: Neighbours,
    /** They start before this. */
    private spells: Pick<Spells, "arrives">,
  ) {}

  before(plans: Moments[], was: Snapshot, now: Snapshot, old: Scene | null) {
    this.neighbours.before(old);
    const forged = plans.flatMap((p) => p.forged).map((gear) => ({ ...gear, seen: Boolean(byOid(gear.id)) }));
    const worn = plans.flatMap((p) => p.worn).map((w) => ({ ...w, from: boxAt(old, byOid(w.gear)) }));
    const rows: Rows = new Map();
    const scrapped = plans
      .flatMap((p) => p.scrapped)
      .flatMap((gear) => {
        const lay = inPlay(gear);
        const card = lay ? remains(old, lay) : pinned(old, gear);
        if (!card) return [];
        if (lay) this.neighbours.note(rows, lay);
        return [{ gear, card, lay, colors: colorsOf(was, gear) }];
      });
    return (scene: Scene) => {
      const { layer } = scene;
      for (const { id, turned, seen } of forged) {
        const place = inPlay(id);
        // Put on a unit at once, it lights up that.
        if (!place) continue;
        // In the stead of the frame that spreads from every card that is new on the board (gpufx.css).
        place.dataset.lit = "";
        const wait = seen && !turned ? GLIDE : (turned ? flightTime({ revealed: true }) : 0) / (motionSpeed() === "fast" ? 2 : 1);
        const timer = window.setTimeout(() => {
          this.coming.delete(timer);
          const slot = kept(() => inPlay(id));
          layer.play(new Glint(layer.now, () => boxAt(scene, slot()), colorsOf(now, id)));
        }, wait * 1000);
        this.coming.set(timer, place);
      }
      for (const { gear, unit, from } of worn) {
        const tag = kept(() => tagOn(unit, gear));
        layer.play(new Clasp(layer.now, from, () => boxAt(scene, tag()), () => boxAt(scene, tag()?.closest<HTMLElement>(".obj") ?? null), colorsOf(now, gear), () => leaves(tag())));
      }

      const held: Held = { cards: new Set(), rows: new Map(), going: 0 };
      for (const { gear, card, lay, colors } of scrapped) {
        if (layer.playing(this) >= BREAKING[layer.spare ? "spare" : "full"]) break;
        if (lay) held.going++;
        const over = () => {
          if (lay && !--held.going) this.neighbours.release(held);
        };
        layer.play(new Shatter(scene, card, { wait: this.spells.arrives(gear), edge: colors[0], pieces: 11, speed: 0.75, lasts: 0.42, crack: 0.04, over }), { by: this });
      }
      if (held.going) this.neighbours.hold(held, rows);
      this.neighbours.check();
    };
  }

  finish() {
    for (const [timer, place] of this.coming) {
      clearTimeout(timer);
      // Without its light it has the frame of every new card.
      delete place.dataset.lit;
    }
    this.coming.clear();
  }
}

const boxAt = (scene: Scene | null, el: HTMLElement | null): Box | null => {
  const at = el && boxOf(el);
  return at && still(scene, at);
};

/** An element that is asked for every frame, and looked for again only once it has left the page. */
function kept(find: () => HTMLElement | null) {
  let el: HTMLElement | null = null;
  return () => (el = el?.isConnected ? el : find());
}

/** The tag of gear on the unit that wears it; null once another one does, or none. */
function tagOn(unit: string, gear: string) {
  const tag = byOid(gear);
  return inPlay(unit)?.contains(tag) ? tag : null;
}

const colorsOf = (board: Snapshot, id: string): [Rgb, Rgb] => lightOf(cardInfo(Object.values(board.players).map((p) => p.objects[id]).find(Boolean)?.cardNo)?.colors ?? []);

/** Seconds until a card flies to where this one lies (Stage.tsx, hideUntilLanded). */
const leaves = (el: HTMLElement | null) => (el?.matches(".is-landing") && parseFloat(el.style.getPropertyValue("--wait"))) || 0;

/** What breaks of gear that is worn: its card, small. */
function pinned(scene: Scene | null, gear: string): Remains | null {
  const image = byOid(gear)?.querySelector<HTMLImageElement>(".gear-tag__art img");
  const box = wornBox(scene, gear);
  return image?.naturalWidth && box ? { box, image, round: box.w * 0.05 } : null;
}
