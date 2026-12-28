import type { GameEvent, Prompt, Snapshot } from "../game/types";
import type { EventBatch } from "../net/client";
import recorded from "./recorded.json";

/*
 * What the effects preview plays: a big unit enters, a red spell hits an enemy unit, and that unit is destroyed. Boards
 * and events are what a local server sent one of two players for just that, from a position laid out for it; only the
 * names are made neutral, and what the player could do next is left out. Record it anew rather than write into it.
 */

export const ME = "你";
export type Step = { at: number; events: GameEvent[]; snapshot: Snapshot; prompt: Prompt };

/** First the table comes to rest. */
const REST = 1300;
/** What the server sends, and when, in milliseconds. */
export const SCRIPT = (recorded as unknown as Step[]).map((s, i) => (i ? { ...s, at: s.at + REST } : s));
/** How long the whole of it takes to be seen. */
export const LENGTH = 10200;

export const batch = (seq: number, events: GameEvent[]): EventBatch => ({ seq, events });
