import { cardInfo } from "../../../game/cards";
import { legendsUsed } from "../../../game/changes";
import type { Snapshot } from "../../../game/types";
import { boxOf, byOid } from "../../Stage";
import type { Kind } from "../kind";
import type { Scene } from "../kit";
import type { Moments } from "../plan";
import { Halo, lightOf } from "./look";

/** Legends that use an ability, or have one triggered. */
export class Legends implements Kind {
  before(plans: Moments[], was: Snapshot, now: Snapshot) {
    if (!plans.some((p) => p.any)) return () => {};
    const events = plans.flatMap((p) => p.legend);
    const used = legendsUsed(was, now, events);
    return (scene: Scene) =>
      used.forEach((id, i) => {
        // It turns on its side as it acts.
        const card = () => {
          const el = byOid(id);
          const at = el && boxOf(el);
          return at && scene.camera.still(at);
        };
        const colors = cardInfo(Object.values(now.players).map((p) => p.objects[id]).find(Boolean)?.cardNo)?.colors ?? [];
        const chosen = events.some((e) => e.kind === "LEGEND_ABILITY_ACTIVATED" && e.payload.sourceObjectId === id);
        scene.layer.play(new Halo(scene, card, lightOf(colors), chosen, i * 0.1));
      });
  }
}
