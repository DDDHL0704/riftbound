import type { ReactNode } from "react";
import { COLOR_HEX } from "../game/cards";

/** What kind of action a record line tells, for the icon at its start. */
export type LogAction =
  | "play"
  | "move"
  | "pay"
  | "battle"
  | "duel"
  | "conquer"
  | "score"
  | "draw"
  | "damage"
  | "destroy"
  | "reveal"
  | "ability"
  | "rune"
  | "chat"
  | "error"
  | "step";

// First match wins: a spell duel is not a battle, a battle's damage is damage, a card played from the graveyard
// is a play, triggers moved to the chain are triggers.
const ACTIONS: [RegExp, LogAction][] = [
  [/^(COST_PAID|RUNE_TAPPED|RUNE_RECYCLED|MANA_GAINED|POWER_GAINED|EXPERIENCE_SPENT)$|_COST_PAID$/, "pay"],
  [/^TRIGGER/, "ability"],
  [/^SCORE_/, "score"],
  [/^MATCH_WON$|^GAME_(WON|LOSS_AWARDED)$/, "score"],
  [/CONQUERED$|_HELD$/, "conquer"],
  [/DUEL/, "duel"],
  [/DAMAGE/, "damage"],
  [/(^|_)BATTLE(_|$)|COMBAT|ATTACK|DEFEND|CONTESTED/, "battle"],
  [/DESTROYED|BANISHED|DISCARDED|BURNED|MILLED|CEASED|COUNTERED/, "destroy"],
  [/PLAYED|^STANDBY_PLAY|^CARD_HIDDEN$|TOKEN_CREATED$/, "play"],
  [/MOVED|RECALLED|SWAPPED|RETURNED_TO_HAND/, "move"],
  [/DRAWN$|^DRAW/, "draw"],
  [/REVEAL/, "reveal"],
  [/^RUNES?_/, "rune"],
  [/RESOLVED|ACTIVATED|TRIGGER|ABILITY|INSIGHT|GRANTED|APPLIED|EFFECT|COPY/, "ability"],
];

export function actionOf(kind: string, tone: string): LogAction {
  if (tone === "chat") return "chat";
  if (tone === "error") return "error";
  return ACTIONS.find(([re]) => re.test(kind))?.[1] ?? "step";
}

// Line drawings on a 16-unit grid, stroked in the current colour.
const PATHS: Record<LogAction, ReactNode> = {
  // A card going out of the hand.
  play: (
    <>
      <rect x="2" y="3" width="7.5" height="10.5" rx="1.3" />
      <path d="M11 8.2h3.6M12.8 6.4l1.8 1.8-1.8 1.8" />
    </>
  ),
  // A unit travelling along a curve.
  move: <path d="M2.2 12.5c1.6-5.6 6.4-7.6 10.6-5.6M10.6 4.6l2.4 2-2 2.4" />,
  // A coin.
  pay: (
    <>
      <circle cx="8" cy="8" r="5.8" />
      <path d="M8 5.2 10.2 8 8 10.8 5.8 8z" />
    </>
  ),
  // Crossed swords.
  battle: <path d="M3 3l8 8M13 3l-8 8M9.2 12.6l3.4-3.4M3.4 9.2l3.4 3.4M11 11l2.4 2.4M5 11l-2.4 2.4" />,
  // A spell duel: a bolt.
  duel: <path d="M9.2 1.8 4.2 9h3.6l-1 5.2L11.8 7H8.2z" />,
  // A flag planted on a battlefield.
  conquer: <path d="M4 14.2V2M4 2.6h8.4l-2 3 2 3H4" />,
  // A point: a star.
  score: <path d="m8 1.8 1.9 3.9 4.3.6-3.1 3 .7 4.3L8 11.6l-3.8 2 .7-4.3-3.1-3 4.3-.6z" />,
  // A card off the top of the deck.
  draw: (
    <>
      <rect x="5.5" y="1.8" width="8" height="10" rx="1.3" />
      <path d="M3.4 4.6v8.2c0 .8.6 1.4 1.4 1.4h6" />
    </>
  ),
  // A hit.
  damage: <path d="m8 1.6 1.3 3.9 3.9-1.2-2.1 3.6 3.3 2.3-4.1.4.3 4.1L8 12l-2.6 2.7.3-4.1-4.1-.4 3.3-2.3-2.1-3.6 3.9 1.2z" />,
  // A card torn through.
  destroy: (
    <>
      <rect x="3.5" y="2" width="9" height="12" rx="1.3" />
      <path d="M3.5 8.4 6 6.8l2 2.4 2.4-2.4 2.1 1.4" />
    </>
  ),
  // An eye.
  reveal: (
    <>
      <path d="M1.6 8c2.2-4.2 10.6-4.2 12.8 0-2.2 4.2-10.6 4.2-12.8 0z" />
      <circle cx="8" cy="8" r="1.9" />
    </>
  ),
  // A spark: an ability or effect at work.
  ability: <path d="M8 1.8 9.3 6.7l4.9 1.3-4.9 1.3L8 14.2 6.7 9.3 1.8 8l4.9-1.3z" />,
  // A rune.
  rune: <path d="M8 1.8 12.6 8 8 14.2 3.4 8zM8 5v6" />,
  chat: <path d="M2.4 3.4h11.2v7.4H7.4l-3 2.6v-2.6h-2z" />,
  error: <path d="M8 2.2 14.2 13.4H1.8zM8 6.4v3.4M8 11.6v.2" />,
  step: <circle cx="8" cy="8" r="1.6" fill="currentColor" stroke="none" />,
};

/** The small drawing at the start of a record line. */
export function LogIcon({ action }: { action: LogAction }) {
  return (
    <svg className={`log__icon log__icon--${action}`} viewBox="0 0 16 16" aria-hidden="true">
      {PATHS[action]}
    </svg>
  );
}

/** A rune in its domain's colour; colourless when the event did not say which rune it was. */
export function RuneGlyph({ color, title }: { color?: string; title?: string }) {
  const fill = (color && COLOR_HEX[color]) || COLOR_HEX.colorless;
  return (
    <svg className="log__rune" viewBox="0 0 10 13" role="img" aria-label={title}>
      {title && <title>{title}</title>}
      <path d="M5 .8 9.2 6.5 5 12.2.8 6.5z" fill={fill} stroke="rgba(0,0,0,0.45)" strokeWidth="0.8" />
      <path d="M5 3.4v6.2" stroke="rgba(255,255,255,0.55)" strokeWidth="0.9" />
    </svg>
  );
}
