import type { Level } from "../ai/policy";

/** How the computer plays in a practice room, chosen when the room was opened. */
export type PracticeSetup = { level: Level; deckId: string };

// Kept in this browser by room number, so the computer that comes back plays as before. The newest twenty stay.
const KEY = "riftbound.web.practice.rooms";
const KEPT = 20;

/** Stands for the room being opened, until it has a number. */
export const NEW_ROOM = "";

function read(): Record<string, PracticeSetup> {
  try {
    return JSON.parse(localStorage.getItem(KEY) || "{}");
  } catch {
    return {};
  }
}

export const practiceSetup = (roomId: string): PracticeSetup | undefined => read()[roomId];

export function savePracticeSetup(roomId: string, setup: PracticeSetup): void {
  const others = Object.entries(read()).filter(([id]) => id !== roomId);
  try {
    localStorage.setItem(KEY, JSON.stringify(Object.fromEntries([...others, [roomId, setup]].slice(-KEPT))));
  } catch {
    /* without storage a computer that comes back plays at the usual level */
  }
}

/** The room just opened gets the setup chosen for it, and a match continued in a new room (续开) keeps its computer. */
export function movePracticeSetup(from: string, to: string): void {
  const setup = practiceSetup(from);
  if (setup) savePracticeSetup(to, setup);
}
