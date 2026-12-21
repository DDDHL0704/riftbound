import { useEffect, useRef } from "react";
import { tabAlertOn, turnChimeOn } from "../../game/prefs";
import { cue } from "../../game/sound";

const ALERT_TITLE = "● 轮到你了";
// Practice opponents answer in a blink, so a player who stays away can be called back several times a minute;
// one chime per half minute is enough, while the title keeps flashing for as long as the move waits.
const CHIME_GAP_MS = 30_000;
const ASKED_KEY = "riftbound.web.notifyAsked";

/**
 * Calls a player who switched to another tab or app back to the table. When something starts waiting on
 * them (`waiting` turns true) while the page is hidden, the tab title alternates with "● 轮到你了" and a system
 * notification appears if the browser allows it (both under 标签页提醒 in the settings), and one short chime
 * sounds (under 轮到我时的提示音, through the table's sound settings). Coming back to the page, or the wait ending, restores the title. In the foreground it does nothing: the
 * table's own cues and highlights already do that job.
 */
export function useAwayAlert(waiting: boolean) {
  const flash = useRef<{ base: string; timer: ReturnType<typeof setInterval> } | null>(null);
  const note = useRef<Notification | null>(null);
  const lastChime = useRef(-Infinity);
  const wasWaiting = useRef(false);

  const clear = () => {
    if (flash.current) {
      clearInterval(flash.current.timer);
      document.title = flash.current.base;
      flash.current = null;
    }
    note.current?.close();
    note.current = null;
  };

  useEffect(() => {
    const started = waiting && !wasWaiting.current;
    wasWaiting.current = waiting;
    if (!waiting) return clear();
    // Only a wait that begins while the player is away: one they saw begin is one they already know about.
    if (!started || !document.hidden) return;
    const alert = tabAlertOn();
    if (alert && !flash.current) {
      const base = document.title;
      document.title = ALERT_TITLE;
      // Background tabs run timers at most once a second, which is the rhythm wanted anyway.
      const timer = setInterval(() => {
        document.title = document.title === ALERT_TITLE ? base : ALERT_TITLE;
      }, 1000);
      flash.current = { base, timer };
    }
    const now = Date.now();
    if (now - lastChime.current < CHIME_GAP_MS) return;
    lastChime.current = now;
    if (turnChimeOn()) cue("attention");
    if (!alert) return;
    note.current?.close();
    note.current = systemNotice("轮到你了", "riftbound-turn");
  }, [waiting]);

  useEffect(() => {
    const onVisibility = () => {
      if (document.hidden) return;
      clear();
      lastChime.current = -Infinity;
    };
    document.addEventListener("visibilitychange", onVisibility);
    return () => {
      document.removeEventListener("visibilitychange", onVisibility);
      clear();
    };
  }, []);
}

/**
 * A system notification, for a browser window hidden behind another app where the tab title can't be seen.
 * Permission is asked once, the first time an alert fires; until it is granted (and on plain-http addresses,
 * where browsers offer no notifications) the title and chime carry the alert alone. A newer notice with the same
 * `tag` replaces the older one.
 */
export function systemNotice(body: string, tag: string): Notification | null {
  if (typeof Notification === "undefined") return null;
  if (Notification.permission === "default") {
    let asked = false;
    try {
      asked = localStorage.getItem(ASKED_KEY) === "1";
      localStorage.setItem(ASKED_KEY, "1");
    } catch {
      /* without storage it may be asked again next time */
    }
    if (!asked) void Notification.requestPermission().catch(() => undefined);
    return null;
  }
  if (Notification.permission !== "granted") return null;
  // Silent: the table's chime already sounded, and it follows the player's mute and volume.
  const n = new Notification("符文战场", { body, tag, silent: true });
  n.onclick = () => {
    window.focus();
    n.close();
  };
  return n;
}
