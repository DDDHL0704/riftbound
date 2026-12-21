import { useEffect, useRef } from "react";
import type { ClientState } from "../../net/client";
import { friendOnlineAlertOn, tabAlertOn } from "../../game/prefs";
import { cue } from "../../game/sound";
import { systemNotice } from "../table/awayAlert";

/**
 * Calls a player who left the lobby for another tab back when something there is for them: a friend comes online,
 * or an invitation arrives. While the page is hidden the tab title alternates with what happened; an invitation,
 * which lapses after 30 s, also chimes and raises a system notification when the browser allows one. Seeing the
 * page again restores the title. Friends already online when the lobby opens, and anything that happens while the
 * page is in view, raise nothing: the lobby itself shows those. The settings turn off the title and notification
 * (标签页提醒) and the friends' part of it (好友上线提醒); the invitation's chime follows the sound settings.
 */
export function useTabAlert(state: Pick<ClientState, "friends" | "invites">) {
  // Who was online at the last look (null until the friend list first arrives), and the invitations already seen.
  const online = useRef<Set<string> | null>(null);
  const invites = useRef<Set<string>>(new Set());
  const flash = useRef<{ base: string; line: string; timer: ReturnType<typeof setInterval> } | null>(null);
  const note = useRef<Notification | null>(null);

  const clear = () => {
    if (flash.current) {
      clearInterval(flash.current.timer);
      document.title = flash.current.base;
      flash.current = null;
    }
    note.current?.close();
    note.current = null;
  };

  /** Starts the title flashing with `text`, or switches an alert already flashing to the newer news. */
  const raise = (text: string) => {
    const line = `● ${text}`;
    if (flash.current) {
      flash.current.line = line;
      return;
    }
    const base = document.title;
    document.title = line;
    // Background tabs run timers at most once a second, which is the rhythm wanted anyway.
    const timer = setInterval(() => {
      const f = flash.current;
      if (f) document.title = document.title === f.base ? f.line : f.base;
    }, 1000);
    flash.current = { base, line, timer };
  };

  useEffect(() => {
    if (!state.friends) return;
    const now = new Set(state.friends.filter((f) => f.status !== "OFFLINE").map((f) => f.handle));
    const before = online.current;
    online.current = now;
    if (!before || !document.hidden || !friendOnlineAlertOn()) return;
    const arrived = [...now].filter((h) => !before.has(h));
    if (arrived.length) raise(arrived.length > 1 ? `${arrived[0]} 等 ${arrived.length} 位好友上线了` : `${arrived[0]} 上线了`);
  }, [state.friends]);

  useEffect(() => {
    const fresh = state.invites.find((i) => !invites.current.has(i.inviteId));
    // An invitation that left the list never comes back, so only the current ones need remembering.
    invites.current = new Set(state.invites.map((i) => i.inviteId));
    if (!fresh || !document.hidden) return;
    cue("attention");
    if (!tabAlertOn()) return;
    raise(`${fresh.from} 邀请你对战`);
    note.current?.close();
    note.current = systemNotice(`${fresh.from} 邀请你对战`, "riftbound-invite");
  }, [state.invites]);

  useEffect(() => {
    const onVisibility = () => {
      if (!document.hidden) clear();
    };
    document.addEventListener("visibilitychange", onVisibility);
    return () => {
      document.removeEventListener("visibilitychange", onVisibility);
      clear();
    };
  }, []);
}
