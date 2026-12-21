import { useSyncExternalStore } from "react";

/** The account's privacy (#1260): kept by the server, read by the settings page and changed there. */
export type Privacy = { friendsMaySpectate: boolean; invitesFrom: "all" | "friends"; showInOnlineList: boolean };

/*
 * The last settings the server gave, with the account they belong to: the client fills it from the GET, the PUT and
 * the PrivacyChanged event its other tabs cause, and a page signed in as someone else reads nothing from it.
 */
let held: { handle: string; privacy: Privacy } | null = null;
const listeners = new Set<() => void>();
const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => void listeners.delete(listener);
};

export function privacyArrived(handle: string, privacy: Privacy) {
  held = { handle, privacy };
  listeners.forEach((l) => l());
}

/** This account's settings, or null until they have been read. */
export function usePrivacy(handle: string): Privacy | null {
  const now = useSyncExternalStore(subscribe, () => held);
  return now?.handle === handle ? now.privacy : null;
}
