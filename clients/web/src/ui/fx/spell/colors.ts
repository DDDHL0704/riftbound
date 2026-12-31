import { FIRE } from "./fire";
import { HOLY } from "./holy";
import { LIGHTNING } from "./lightning";
import type { Magic } from "./magic";
import type { Color } from "./plan";
import { ROCK } from "./rock";
import { SHADOW } from "./shadow";
import { WIND } from "./wind";

export const MAGIC: Record<Color, Magic> = { red: FIRE, blue: LIGHTNING, green: WIND, orange: ROCK, purple: SHADOW, yellow: HOLY };
