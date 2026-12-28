import { BURN } from "./burn";
import { PILLAR, STREAK } from "./conquer/look";
import { RAYS } from "./entrance/look";
import { LIGHT, RING, SHADE, SHINE } from "./shaders";
import { BALL, BOOM } from "./spell/fire";

/** All that Layer.draw can draw. One that belongs to a single effect lies with that. */
export const LOOKS = { shade: SHADE, light: LIGHT, ring: RING, rays: RAYS, shine: SHINE, ball: BALL, boom: BOOM, burn: BURN, pillar: PILLAR, streak: STREAK };
