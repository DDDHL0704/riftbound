import { CLASH, GUARD, SCAR } from "./battle/look";
import { BURN } from "./burn";
import { PILLAR, STREAK } from "./conquer/look";
import { EDGE } from "./dissolve";
import { RAYS } from "./entrance/look";
import { HALO } from "./legend/look";
import { LIGHT, RING, SHADE, SHINE } from "./shaders";
import { BALL, BOOM } from "./spell/fire";
import { SHAFT, SUN } from "./spell/holy";
import { WAVE } from "./spell/landing";
import { BOLT, PLASMA } from "./spell/lightning";
import { BOULDER, CRACKS } from "./spell/rock";
import { VORTEX } from "./spell/shadow";
import { CUT, GUST, WHIRL } from "./spell/wind";

/** All that Layer.draw can draw. One that belongs to a single effect lies with that. */
export const LOOKS = {
  shade: SHADE,
  light: LIGHT,
  ring: RING,
  rays: RAYS,
  shine: SHINE,
  ball: BALL,
  boom: BOOM,
  burn: BURN,
  edge: EDGE,
  wave: WAVE,
  bolt: BOLT,
  plasma: PLASMA,
  whirl: WHIRL,
  gust: GUST,
  cut: CUT,
  boulder: BOULDER,
  cracks: CRACKS,
  vortex: VORTEX,
  sun: SUN,
  shaft: SHAFT,
  pillar: PILLAR,
  streak: STREAK,
  halo: HALO,
  clash: CLASH,
  scar: SCAR,
  guard: GUARD,
};
