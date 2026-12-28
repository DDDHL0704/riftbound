import { cardInfo } from "../../../game/cards";
import { flightTime } from "../../../game/flights";
import { motionSpeed } from "../../../game/motion";
import type { Snapshot } from "../../../game/types";
import { boxOf, byOid, unitOn } from "../../Stage";
import { still } from "../board";
import type { Kind } from "../kind";
import type { Box, Scene } from "../kit";
import type { Rgb } from "../layer";
import { lightOf } from "../legend/look";
import type { Held, Neighbours, Rows } from "../neighbours";
import type { Moments } from "../plan";
import { remains, type Remains } from "../remains";
import { Shatter } from "../shatter";
import { MAGIC } from "../spell/start";
import { Clasp, Glint } from "./look";
import { wornBox } from "./worn";

/** Seconds until a card is down: one from one's own hand glides there, whatever 动画速度 says (Card.tsx, SPRING). */
const GLIDE = 0.2;
/** So many cards break at a time, each on a canvas of its own; more of them only vanish. */
const BREAKING = { full: 6, spare: 3 };

/** Gear that comes into play, is put on a unit, or is destroyed. */
export class Gear implements Kind {
  /** Those that are not down yet. */
  private coming = new Set<number>();
  private breaking: Shatter[] = [];

  constructor(private neighbours: Neighbours) {}

  before(plans: Moments[], was: Snapshot, now: Snapshot, old: Scene | null) {
    this.neighbours.before(old);
    const forged = plans.flatMap((p) => p.forged).map((gear) => ({ ...gear, seen: Boolean(byOid(gear.id)) }));
    const worn = plans.flatMap((p) => p.worn).map((w) => ({ ...w, from: boxAt(old, byOid(w.gear)) }));
    const hits = plans.flatMap((p) => p.hits);
    const rows: Rows = new Map();
    const scrapped = plans
      .flatMap((p) => p.scrapped)
      .flatMap(({ gear, by }) => {
        const lay = unitOn(gear);
        const card = lay ? remains(old, lay) : pinned(old, gear);
        if (!card) return [];
        if (lay) this.neighbours.note(rows, lay);
        // A spell that was aimed at it is on its way there first.
        const spell = hits.find((h) => h.target === gear && h.source === by);
        return [{ card, lay, wait: spell ? MAGIC[spell.color].flight : 0, colors: colorsOf(was, gear) }];
      });
    return (scene: Scene) => {
      const { layer } = scene;
      const at = (id: string) => () => boxAt(scene, unitOn(id));
      for (const { id, turned, seen } of forged) {
        const place = unitOn(id);
        // Put on a unit at once, it lights up that.
        if (!place) continue;
        // In the stead of the frame that spreads from every card that is new on the board (gpufx.css).
        place.dataset.lit = "";
        const wait = seen && !turned ? GLIDE : (turned ? flightTime({ revealed: true }) : 0) / (motionSpeed() === "fast" ? 2 : 1);
        const timer = window.setTimeout(() => {
          this.coming.delete(timer);
          layer.play(new Glint(layer.now, at(id), colorsOf(now, id)));
        }, wait * 1000);
        this.coming.add(timer);
      }
      for (const { gear, unit, from } of worn) layer.play(new Clasp(layer.now, from, () => boxAt(scene, byOid(gear)), at(unit), colorsOf(now, gear), () => leaves(byOid(gear))));

      const held: Held = { cards: new Set(), rows: new Map(), going: 0 };
      for (const { card, lay, wait, colors } of scrapped) {
        this.breaking = layer.playing(this.breaking);
        if (this.breaking.length >= BREAKING[layer.spare ? "spare" : "full"]) break;
        if (lay) held.going++;
        const over = () => {
          if (lay && !--held.going) this.neighbours.release(held);
        };
        const pieces = new Shatter(scene, card, { wait, edge: colors[0], pieces: 11, speed: 0.75, lasts: 0.42, crack: 0.04, over });
        layer.play(pieces);
        this.breaking.push(pieces);
      }
      if (held.going) this.neighbours.hold(held, rows);
      this.neighbours.check();
    };
  }

  finish() {
    this.coming.forEach(clearTimeout);
    this.coming.clear();
  }
}

const boxAt = (scene: Scene | null, el: HTMLElement | null): Box | null => {
  const at = el && boxOf(el);
  return at && still(scene, at);
};

const colorsOf = (board: Snapshot, id: string): [Rgb, Rgb] => lightOf(cardInfo(Object.values(board.players).map((p) => p.objects[id]).find(Boolean)?.cardNo)?.colors ?? []);

/** Seconds until a card flies to where this one lies (Stage.tsx, hideUntilLanded). */
const leaves = (el: HTMLElement | null) => (el?.matches(".is-landing") && parseFloat(el.style.getPropertyValue("--wait"))) || 0;

/** What breaks of gear that is worn: its card, small. */
function pinned(scene: Scene | null, gear: string): Remains | null {
  const image = byOid(gear)?.querySelector<HTMLImageElement>(".gear-tag__art img");
  const box = wornBox(scene, gear);
  return image?.naturalWidth && box ? { box, image, round: box.w * 0.05 } : null;
}
