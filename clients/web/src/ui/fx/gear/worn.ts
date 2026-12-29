import { boxOf, byOid } from "../../Stage";
import { still } from "../board";
import type { Box, Scene } from "../kit";

/** Where gear is worn: on a unit there is only a tag with its name, and what happens to it is as big as a small card there. */
export function wornBox(scene: Scene | null, id: string): Box | null {
  const tag = byOid(id);
  const unit = tag?.parentElement?.closest<HTMLElement>(".obj");
  if (!tag || !unit) return null;
  const [at, by] = [boxOf(tag), boxOf(unit)];
  return at && by && still(scene, { ...at, w: by.w * 0.5, turn: 0 });
}
