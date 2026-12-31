import { useCallback, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore, type Dispatch, type RefObject, type SetStateAction } from "react";
import { client } from "../../net/client";
import { enabledCandidate } from "../../game/actions";
import { switchPreference, turnChimeOn } from "../../game/prefs";
import { rewindPending } from "../../game/rewind";
import { cue, wantAmbience } from "../../game/sound";
import type { GameObject, Prompt, Snapshot } from "../../game/types";
import { holdToRead, listenCardZoom, type CardZoomTarget, type HoverHandler } from "../Card";
import { activating, openChat, pressed, pressingAgain, SHORTCUTS, typing } from "./shortcuts";

export const TABLE_MIN_WIDTH = 1100;

/**
 * The table needs about 1100 CSS px across. On a narrower touch screen (a tablet held upright, a
 * phone) lay the page out at that width and let the browser scale it to fit, instead of
 * reflowing the board; the lobby keeps the device width.
 */
export function useViewportFit() {
  useEffect(() => {
    const meta = document.querySelector<HTMLMetaElement>('meta[name="viewport"]');
    const view = window.visualViewport;
    if (!meta || !view || Math.min(screen.width, screen.height) >= TABLE_MIN_WIDTH || !matchMedia("(pointer: coarse)").matches) return;
    return fitViewport(meta, view);
  }, []);
}

/** Fits the table to the window now, and again when its width changes, as when a phone is turned. Returns what undoes it. */
export function fitViewport(meta: { content: string }, view: Pick<VisualViewport, "width" | "scale" | "addEventListener" | "removeEventListener">) {
  const before = meta.content;
  let fitted = 0;
  const fit = () => {
    // The window's own width, whatever width the page is laid out at: neither a pinch nor the keyboard changes it.
    const width = view.width * view.scale;
    if (Math.abs(width - fitted) < 8) return;
    fitted = width;
    // Name the scale too: browsers keep the current zoom when only the layout width changes.
    const scale = Math.min(1, width / TABLE_MIN_WIDTH).toFixed(3);
    meta.content = `width=${TABLE_MIN_WIDTH}, initial-scale=${scale}, minimum-scale=${scale}`;
  };
  fit();
  view.addEventListener("resize", fit);
  return () => {
    view.removeEventListener("resize", fit);
    meta.content = before;
  };
}

/**
 * Table hotkeys. Esc calls `onEscape`; Space presses the dock's main button (pass / pass focus /
 * end turn); Enter confirms a complete pick; T taps every ready rune. They act through the DOM so
 * they always press exactly what the player could click.
 */
export function useTableHotkeys(onEscape: () => void) {
  const escape = useRef(onEscape);
  escape.current = onEscape;
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.defaultPrevented) return;
      if (pressingAgain(e)) e.preventDefault();
      if (e.isComposing || e.repeat || typing(e) || activating(e)) return;
      if (pressed(e, SHORTCUTS.cancel)) return escape.current();
      // Enter confirms a half-built selection once it is complete; otherwise it starts a bullet comment.
      if (pressed(e, SHORTCUTS.confirm)) {
        const confirm = [...document.querySelectorAll<HTMLButtonElement>(".pickbar:not(.pickbar--leaving) button")].find((b) => b.textContent?.startsWith("确认") && !b.disabled);
        // After a mouse click on a card, a button or a box, Enter still confirms but does not jump to the chat line.
        const pressing = e.target instanceof Element && e.target.closest("button, a, select, input");
        if (confirm) {
          e.preventDefault();
          confirm.click();
        } else if (!pressing && document.querySelector('[data-rail-tab="chat"]')) {
          // The chat line lives on the rail's chat tab, which may be folded away or behind the record.
          e.preventDefault();
          openChat();
        }
      }
      // Backspace takes back the last answered step of a half-built selection.
      if (pressed(e, SHORTCUTS.back)) {
        const back = [...document.querySelectorAll<HTMLButtonElement>(".pickbar:not(.pickbar--leaving) [data-back]")].pop();
        if (back) {
          e.preventDefault();
          back.click();
        }
      }
      // T taps every ready rune.
      if (pressed(e, SHORTCUTS.tapAll)) document.querySelector<HTMLButtonElement>(".dock__runes:not(:disabled)")?.click();
      if (pressed(e, SHORTCUTS.pass) && !document.querySelector(".pickbar, .menu, .runebar, .mulligan")) {
        const button = document.querySelector<HTMLButtonElement>('.dock [data-hotkey="space"]:not(:disabled)');
        if (button) {
          e.preventDefault();
          button.click();
        }
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
}

/**
 * Where each of the opponent's board objects sits; when one arrives somewhere new (played,
 * moved, returned) it glows for a moment so the change is easy to spot. Returns the glowing ids.
 */
export function useOpponentArrivals(snapshot: Snapshot, meId: string) {
  const [recent, setRecent] = useState<Set<string>>(new Set());
  const oppPlaces = useRef<Map<string, string> | null>(null);
  useEffect(() => {
    const oppId = Object.keys(snapshot.players).find((id) => id !== meId);
    if (!oppId) return;
    const places = new Map<string, string>();
    for (const id of snapshot.players[oppId]?.zones.base ?? []) places.set(id, "base");
    for (const bf of snapshot.table?.battlefields ?? []) for (const id of bf.unitsBySide?.[oppId] ?? []) places.set(id, bf.battlefieldObjectId);
    const before = oppPlaces.current;
    oppPlaces.current = places;
    if (!before) return;
    const moved = [...places].filter(([id, at]) => before.get(id) !== at).map(([id]) => id);
    if (!moved.length) return;
    setRecent((cur) => new Set([...cur, ...moved]));
    // Not cancelled by the next snapshot: each arrival clears only its own glow.
    setTimeout(() => setRecent((cur) => new Set([...cur].filter((id) => !moved.includes(id)))), 2500);
  }, [snapshot, meId]);
  return recent;
}

/**
 * The one orchestrated moment: announce whose turn just began. Returns the banner text, if showing.
 * `hold` defers it while something else owns the middle of the table (the opening mulligan playing out).
 */
export function useTurnBanner(snapshot: Snapshot, meId: string, hold = false) {
  // Each announcement is a new object, so the timer below restarts even when the text repeats.
  const [banner, setBanner] = useState<{ text: string } | null>(null);
  const lastTurn = useRef<string>("");
  useEffect(() => {
    const turnPlayer = snapshot.timing.turnPlayerId || snapshot.activePlayerId;
    const key = `${snapshot.turnNumber}:${turnPlayer}`;
    if (hold || snapshot.timing.phase === "MULLIGAN" || lastTurn.current === key) return;
    const first = lastTurn.current === "";
    lastTurn.current = key;
    if (first && snapshot.turnNumber > 1) return;
    setBanner({ text: turnPlayer === meId ? "你的回合" : "对手回合" });
    if (turnPlayer === meId && turnChimeOn()) cue("turn");
  }, [snapshot.turnNumber, snapshot.activePlayerId, snapshot.timing.turnPlayerId, snapshot.timing.phase, meId, hold]);
  // The timer belongs to the banner, not to the turn check above: a phase change within the turn reruns
  // that check, and clearing its timer there left the banner up for the rest of the turn.
  useEffect(() => {
    if (!banner) return;
    // Short: a start-of-turn prompt often needs an answer right away and the strip sits over the fields.
    const t = setTimeout(() => setBanner(null), 1100);
    return () => clearTimeout(t);
  }, [banner]);
  return banner?.text ?? null;
}

const autoPassPreference = switchPreference("riftbound.web.autoPass");
export const useAutoPassPreference = autoPassPreference.use;
export const setAutoPass = autoPassPreference.set;

const endTurnCheckPreference = switchPreference("riftbound.web.endTurnCheck");
/** Ending the turn with cards still playable or units still able to move asks for a second press. */
export const useEndTurnCheckPreference = endTurnCheckPreference.use;
export const setEndTurnCheck = endTurnCheckPreference.set;

/**
 * A press that gives something up asks twice while there is something to lose (`guard`): the turn with cards left to
 * play, or a play an effect gives for free. The first press arms the button (it is relabelled and those cards glow), a
 * second one within a few seconds runs it. The timeout, Esc (`disarm`) or anything else the player does in between puts it
 * back: `moment` names the prompt, whether a command is under way and whether a play is being put together.
 */
export function useSecondPress(guard: boolean, moment: string, run: () => void) {
  const [armed, setArmed] = useState(false);
  useEffect(() => setArmed(false), [moment]);
  useEffect(() => {
    if (!armed) return;
    const t = setTimeout(() => setArmed(false), 4000);
    return () => clearTimeout(t);
  }, [armed]);
  const press = () => {
    setArmed(guard && !armed);
    if (!guard || armed) run();
  };
  return { armed: armed && guard, press, disarm: () => setArmed(false) };
}

// 手动让过 (#1237): the server keeps it for the match and sends it in this player's prompt. A press stops auto-pass
// here at once; the pressed value stands in until the server's answer, which comes after the prompt carrying it.
let stopPressed: boolean | null = null;
const stopListeners = new Set<() => void>();
const pressStop = (next: boolean | null) => {
  stopPressed = next;
  stopListeners.forEach((l) => l());
};
const subscribeStop = (listener: () => void) => {
  stopListeners.add(listener);
  return () => void stopListeners.delete(listener);
};
export function useStopAtEveryWindow(prompt: Prompt | null) {
  const pressed = useSyncExternalStore(subscribeStop, () => stopPressed);
  return pressed ?? Boolean(prompt?.stopAtEveryWindow);
}
export async function setStopAtEveryWindow(enabled: boolean) {
  pressStop(enabled);
  await client.setStopAtEveryWindow(enabled);
  pressStop(null);
}

/**
 * Auto-pass: in a priority or focus window where this player has nothing at all to respond with,
 * pass after a short beat. Any playable card or ability (`respondable`) stops it, and so does a half-built choice or a
 * command still on its way (`busy`), and a rewind one of the players has asked for: the pass would end the request
 * before it is answered. Once that is settled the beat starts again.
 * Returns whether the server turned the pass for this prompt down, which leaves it to the player. One that was cut off
 * may have gone through: the prompt that comes with the connection says what is next.
 */
export function useAutoPass(enabled: boolean, snapshot: Snapshot, prompt: Prompt | null, respondable: boolean, busy: boolean) {
  const rewinding = rewindPending(snapshot, prompt);
  // Each prompt is passed once: a pass that was refused is the player's to make, and one that went through is not
  // repeated while the next prompt is on its way.
  const passed = useRef<Prompt | null>(null);
  const [refused, setRefused] = useState<Prompt | null>(null);
  useEffect(() => {
    if (!enabled || !prompt?.actionable || busy || rewinding) return;
    const type = prompt.view?.type;
    if (type !== "STACK_PRIORITY" && type !== "SPELL_DUEL_FOCUS") return;
    if (respondable) return;
    const passAction = enabledCandidate(prompt, "PASS_PRIORITY") ? "PASS_PRIORITY" : enabledCandidate(prompt, "PASS_FOCUS") ? "PASS_FOCUS" : null;
    if (!passAction) return;
    const t = setTimeout(() => {
      if (passed.current === prompt || client.state.pending || client.state.prompt?.promptId !== prompt.promptId) return;
      passed.current = prompt;
      void client.submit({ cmdType: passAction }).then((receipt) => receipt === undefined || receipt?.accepted || setRefused(prompt));
    }, 700);
    return () => clearTimeout(t);
  }, [enabled, prompt, respondable, busy, rewinding]);
  return prompt !== null && refused === prompt;
}

/**
 * The ambience bed plays only while the table is open and the game undecided (and only if the
 * player keeps it on); the closing cue plays once, when the result arrives during this visit.
 */
export function useResultSounds(over: boolean, won: boolean) {
  useEffect(() => {
    wantAmbience(!over);
    return () => wantAmbience(false);
  }, [over]);
  const seenOver = useRef(over);
  useEffect(() => {
    if (over && !seenOver.current) cue(won ? "win" : "loss");
    seenOver.current = over;
  }, [over, won]);
}

// The kind of pointer last used. A tap also sends mouseover and mouseenter, which would open the hover preview
// and leave it lying over the next decision (AUD-006); on touch a card is read by holding it instead.
let pointerKind = "mouse";
for (const type of ["pointerover", "pointerdown", "pointermove"] as const)
  window.addEventListener(type, (e) => (pointerKind = e.pointerType), { capture: true, passive: true });
export const touchPointer = () => pointerKind === "touch";

/** Anything that names a card (log lines, choice chips, panels) carries data-card-no and previews it on hover. */
export function useCardNameHover(hoverCard: HoverHandler, objects: Record<string, GameObject>) {
  const hoverRef = useRef(hoverCard);
  hoverRef.current = hoverCard;
  const objectsRef = useRef(objects);
  objectsRef.current = objects;
  useEffect(() => {
    const over = (e: globalThis.MouseEvent) => {
      const el = (e.target as Element | null)?.closest?.("[data-card-no]") as HTMLElement | null;
      if (!el?.dataset.cardNo) return;
      const object = el.dataset.objectId ? objectsRef.current[el.dataset.objectId] : undefined;
      hoverRef.current(el.dataset.cardNo, object, el);
    };
    // On touch, holding a named card opens it large, as holding a card does (cards carry their own handler).
    const down = (e: globalThis.PointerEvent) => {
      if (e.pointerType !== "touch") return;
      const el = (e.target as Element | null)?.closest?.("[data-card-no]") as HTMLElement | null;
      if (!el?.dataset.cardNo || el.closest(".card, .gear-tag, .field__card")) return;
      const object = el.dataset.objectId ? objectsRef.current[el.dataset.objectId] : undefined;
      holdToRead(el.dataset.cardNo, object, el).onPointerDown(e);
    };
    document.addEventListener("mouseover", over);
    document.addEventListener("pointerdown", down);
    return () => {
      document.removeEventListener("mouseover", over);
      document.removeEventListener("pointerdown", down);
    };
  }, []);
}

/** The preview that is open: a card, and what the pointer was on to open it (`from`), with where that was then. */
export type Hover = { cardNo: string; object?: GameObject; from: Element; rect: DOMRect } | null;

/**
 * The open preview, or the card held open, with its card as it is now: while it is read it can be hurt, or become a copy
 * of another. A card's name (data-card-no) goes on standing for the card it names.
 */
export function hoverNow<T extends CardZoomTarget>(open: T | null, objects: Record<string, GameObject>): T | null {
  const object = open?.object && objects[open.object.objectId];
  if (!object) return open;
  return { ...open, object, cardNo: (!open.from.matches("[data-card-no]") && object.cardNo) || open.cardNo };
}

/**
 * Closes what was opened on an element once that is off the page: a card that is played, moved or destroyed is taken off
 * it, and an element that is gone sends nothing, so the page is watched for it.
 */
function useCloseWhenGone<T extends CardZoomTarget>(from: Element | undefined, setOpen: Dispatch<SetStateAction<T | null>>) {
  useEffect(() => {
    if (!from) return;
    const look = () => {
      // Only its own: the next card may have opened one by now.
      if (!from.isConnected) setOpen((o) => (o?.from === from ? null : o));
    };
    look();
    const page = new MutationObserver(look);
    page.observe(document.body, { childList: true, subtree: true });
    return () => page.disconnect();
  }, [from, setOpen]);
}

/**
 * The card held open on touch (CardZoom) as it is now, and what closes it. It closes itself when its card leaves the page.
 * `onOpen` answers false to leave it closed.
 */
export function useCardZoom(objects: Record<string, GameObject>, onOpen: () => void | false) {
  const [zoom, setZoom] = useState<CardZoomTarget | null>(null);
  const opening = useRef(onOpen);
  opening.current = onOpen;
  useEffect(
    () =>
      listenCardZoom((z) => {
        if (opening.current() !== false) setZoom(z);
      }),
    [],
  );
  useCloseWhenGone(zoom?.from, setZoom);
  const close = useCallback(() => setZoom(null), []);
  return [hoverNow(zoom, objects), close] as const;
}

/**
 * Closes the preview once the pointer is no longer on what opened it, whether or not the pointer moved. A mouseleave
 * cannot be relied on for that: an element that is gone sends none, and a card's name has none at all, and the record
 * scrolls it away: what the pointer is over next tells.
 */
export function useHoverAutoClear(hover: Hover, setHover: Dispatch<SetStateAction<Hover>>) {
  const from = hover?.from;
  useCloseWhenGone(from, setHover);
  useEffect(() => {
    if (!from) return;
    // Only its own preview: the next card under the pointer may have opened one by now.
    const pointed = (e: PointerEvent) => {
      if (!from.contains(e.target as Node)) setHover((h) => (h?.from === from ? null : h));
    };
    window.addEventListener("pointerover", pointed);
    window.addEventListener("pointermove", pointed);
    return () => {
      window.removeEventListener("pointerover", pointed);
      window.removeEventListener("pointermove", pointed);
    };
  }, [from, setHover]);
}

export type PointedLink = { id: string; from: "box" | "board" } | null;

/**
 * Which offered card the pointer is on, and where: in a choice list (an element with data-link-id, in the decision
 * box or the pick bar) or on the board. The other place then marks the same card, so cards that look alike can be
 * matched before one is picked.
 */
export function usePointedLink(): PointedLink {
  const [link, setLink] = useState<PointedLink>(null);
  useEffect(() => {
    const over = (e: globalThis.MouseEvent) => {
      const t = e.target as Element | null;
      const listed = t?.closest?.("[data-link-id]") as HTMLElement | null;
      const onBoard = listed ? null : (t?.closest?.(".board [data-oid]") as HTMLElement | null);
      const next: PointedLink = listed?.dataset.linkId
        ? { id: listed.dataset.linkId, from: "box" }
        : onBoard?.dataset.oid
          ? { id: onBoard.dataset.oid, from: "board" }
          : null;
      setLink((cur) => (cur?.id === next?.id && cur?.from === next?.from ? cur : next));
    };
    document.addEventListener("mouseover", over);
    return () => document.removeEventListener("mouseover", over);
  }, []);
  return link;
}

/**
 * The page in or out of fullscreen. `supported` is false where the browser offers no fullscreen for a page (an
 * iPhone, an embedding frame without permission); the toggle is then not shown at all.
 */
export function useFullscreen() {
  const [on, setOn] = useState(() => Boolean(document.fullscreenElement));
  useEffect(() => {
    const sync = () => setOn(Boolean(document.fullscreenElement));
    document.addEventListener("fullscreenchange", sync);
    return () => document.removeEventListener("fullscreenchange", sync);
  }, []);
  const toggle = () => {
    // A refused request (no user gesture, a policy) leaves the page as it was.
    if (document.fullscreenElement) void document.exitFullscreen().catch(() => {});
    else void document.documentElement.requestFullscreen?.().catch(() => {});
  };
  return { supported: Boolean(document.fullscreenEnabled && document.documentElement.requestFullscreen), on, toggle };
}

const SIDEWAYS = "(pointer: coarse) and (max-width: 1260px) and (max-height: 740px)";
const onSideways = (change: () => void) => {
  const query = matchMedia(SIDEWAYS);
  query.addEventListener("change", change);
  return () => query.removeEventListener("change", change);
};
/**
 * Whether the heroes' buttons go into the hand's row. On a touch screen held sideways every row has its least height, and
 * under the heroes' cards they made that one so tall that the units on the battlefields stood on the base.
 */
export const useActsInHandRow = () => useSyncExternalStore(onSideways, () => matchMedia(SIDEWAYS).matches);

/**
 * How far apart the hand's cards sit when the fanned hand would not fit its row; null while it fits.
 *
 * The fan needs the cards' own width at the default overlap plus how far the outer cards swing out. When
 * that is wider than the row, the hand lies flat and the cards close up just enough to fit, keeping 16px
 * at each end for the lifted card (AUD-053). Measured from the row, which the board keeps to its column.
 */
export function useHandFit(ref: RefObject<HTMLElement | null>, count: number): number | null {
  const [step, setStep] = useState<number | null>(null);
  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) return;
    const fit = () => {
      const slot = el.querySelector<HTMLElement>(".card-slot--hand");
      let next: number | null = null;
      if (slot && count > 1) {
        const w = slot.offsetWidth;
        const room = el.clientWidth - 32;
        const loose = w * 0.84;
        // The table's fan: the outermost card is turned this far about a point well below the hand.
        const turn = (((count - 1) / 2) * Math.min(5, 40 / count) * Math.PI) / 180;
        const fanned = w + (count - 1) * loose + 2 * 1.2 * slot.offsetHeight * Math.sin(turn);
        if (fanned > room) next = Math.max(0, Math.min(loose, (room - w) / (count - 1)));
      }
      setStep((prev) => (prev === next || (prev !== null && next !== null && Math.abs(prev - next) < 0.5) ? prev : next));
    };
    fit();
    const ro = new ResizeObserver(fit);
    ro.observe(el);
    return () => ro.disconnect();
  }, [ref, count]);
  return step;
}
