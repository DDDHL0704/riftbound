import { cardInfo } from "../../game/cards";
import type { GameEvent } from "../../game/types";
import { planBattle, type BattleMoments } from "./battle/plan";
import { planConquests, type ConquestMoments } from "./conquer/plan";
import { planEntrances, type EntranceMoments } from "./entrance/plan";
import { planGear, type GearMoments } from "./gear/plan";
import { planLegends, type LegendMoments } from "./legend/plan";
import { planSkills, type SkillMoments } from "./skill/plan";
import { planSpells, type SpellMoments } from "./spell/plan";

/*
 * Which of the server's events the effects layer shows. Each kind of effects reads its own out of them; all others keep
 * the effects they have (Stage.tsx, Overlay.tsx).
 */

/** A card that was played. */
export type Cast = { id: string; cardNo: string; mine: boolean };
export type Moments = EntranceMoments &
  SpellMoments &
  SkillMoments &
  BattleMoments &
  ConquestMoments &
  LegendMoments &
  GearMoments & {
    /** More happened than a player letting something pass: what is still in the air makes way. */
    any: boolean;
  };

export const planMoments = (events: GameEvent[], meId: string, infoOf = cardInfo): Moments => ({
  ...planEntrances(events, meId, infoOf),
  ...planSpells(events, meId, infoOf),
  ...planSkills(events, meId, infoOf),
  ...planBattle(events),
  ...planConquests(events, meId),
  ...planLegends(events),
  ...planGear(events),
  any: events.some((e) => !e.kind.endsWith("_PASSED")),
});
