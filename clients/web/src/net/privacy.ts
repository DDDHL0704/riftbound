import { useSyncExternalStore } from "react";

/** The account's privacy (#1260): kept by the server, read by the settings page and changed there. */
export type Privacy = { friendsMaySpectate: boolean; invitesFrom: "all" | "friends"; showInOnlineList: boolean };

/*
 * The last settings the server gave, with the account they belong to: the client fills it from the GET, the PUT and
 * the PrivacyChanged event every save causes in all of the account's tabs, and a page signed in as someone else reads
 * nothing from it. The event comes at once, an answer takes its time: `at` tells which of them is the newer.
 */
let held: { handle: string; privacy: Privacy; at: number } | null = null;
let clock = 0;
const listeners = new Set<() => void>();
const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => void listeners.delete(listener);
};

/** The server has just saved these settings. */
export const privacyArrived = (handle: string, privacy: Privacy) => take(handle, privacy, ++clock);

/** Settings are being asked for, or saved. The answer counts as of now, so it does not replace what has come in since. */
export function askPrivacy(handle: string) {
  const at = ++clock;
  return (privacy: Privacy) => take(handle, privacy, at);
}

function take(handle: string, privacy: Privacy, at: number) {
  if (held && held.at > at) return;
  held = { handle, privacy, at };
  listeners.forEach((l) => l());
}

export const privacyOf = (handle: string) => (held?.handle === handle ? held.privacy : null);

/** This account's settings, or null until they have been read. */
export function usePrivacy(handle: string): Privacy | null {
  return useSyncExternalStore(subscribe, () => privacyOf(handle));
}
