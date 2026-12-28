import { useSyncExternalStore } from "react";

/**
 * A preference remembered in this browser, as one shared value: the settings change it and the screens read it,
 * either in render (`use`) or at the moment it matters (`get`, e.g. when a chime is about to sound). Without
 * storage (private windows that refuse it) the choice lasts until the page closes.
 */
export function choicePreference<T extends string>(key: string, fallback: T, allowed: readonly T[]) {
  let value = (() => {
    try {
      const saved = localStorage.getItem(key);
      return allowed.includes(saved as T) ? (saved as T) : fallback;
    } catch {
      return fallback;
    }
  })();
  const listeners = new Set<() => void>();
  const subscribe = (listener: () => void) => {
    listeners.add(listener);
    return () => void listeners.delete(listener);
  };
  return {
    get: () => value,
    // Given twice: the tests draw to a string, where React asks for the second one.
    use: () => useSyncExternalStore(subscribe, () => value, () => value),
    subscribe,
    set: (next: T) => {
      value = next;
      try {
        localStorage.setItem(key, next);
      } catch {
        /* preference simply isn't remembered */
      }
      listeners.forEach((l) => l());
    },
  };
}

/** A switch remembered in this browser, on unless turned off ("on" / "off" in storage). */
export function switchPreference(key: string) {
  const choice = choicePreference<"on" | "off">(key, "on", ["on", "off"]);
  return {
    get: () => choice.get() === "on",
    use: () => choice.use() === "on",
    set: (on: boolean) => choice.set(on ? "on" : "off"),
  };
}

const turnChime = switchPreference("riftbound.web.turnChime");
/** The chime when the player's turn begins, and the one that calls them back to a hidden tab. */
export const useTurnChime = turnChime.use;
export const turnChimeOn = turnChime.get;
export const setTurnChime = turnChime.set;

const tabAlert = switchPreference("riftbound.web.tabAlert");
/** While the page is hidden: the flashing tab title and the system notification when something waits on the player. */
export const useTabAlert = tabAlert.use;
export const tabAlertOn = tabAlert.get;
export const setTabAlert = tabAlert.set;

const friendOnline = switchPreference("riftbound.web.friendOnlineAlert");
/** A friend coming online flashes the hidden lobby's tab title; it rides on the tab alert above. */
export const useFriendOnlineAlert = friendOnline.use;
export const friendOnlineAlertOn = () => tabAlert.get() && friendOnline.get();
export const setFriendOnlineAlert = friendOnline.set;

const lobbyChat = switchPreference("riftbound.web.lobbyChat");
/** The lobby chat stands open; a player who folds it finds it folded next time. */
export const useLobbyChatOpen = lobbyChat.use;
export const setLobbyChatOpen = lobbyChat.set;
