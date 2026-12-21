import type { GameEvent, ReplayFrame } from "./types";

/** Frames asked for at a time (#1268 allows 1–8); the page after the one on screen is read ahead. */
export const FRAME_PAGE = 4;

export type FramePage = { frames: { index: number; frame: ReplayFrame }[]; nextFrom: number | null };
export type FrameRead = (from: number, limit: number) => Promise<FramePage>;

/**
 * The frames of one game of a replay, read a page at a time as the viewer reaches them, never all at once. Wanting
 * a frame reads the page that starts there (or, stepping back towards frames already held, the page that ends
 * there), and once that page is in, the next page ahead too, so stepping and playing forward seldom wait. A page
 * the server cut short leaves its missing frames to be asked for again. A failed read is kept for the screen to
 * show or wait out; `retry` clears it and asks again.
 */
export function frameStore(count: number, read: FrameRead) {
  const frames = new Map<number, ReplayFrame>();
  const asked = new Set<number>();
  const listeners = new Set<() => void>();
  let version = 0;
  let failure: unknown = null;
  let last = 0;
  const changed = () => {
    version++;
    for (const l of listeners) l();
  };
  const free = (i: number) => i >= 0 && i < count && !frames.has(i) && !asked.has(i);

  const readAround = (i: number) => {
    if (!free(i)) return;
    let from = i;
    // Coming back towards frames already held: read the page that ends here rather than one frame at a time.
    if (i + 1 < count && !free(i + 1)) while (from > i - FRAME_PAGE + 1 && free(from - 1)) from--;
    let limit = 0;
    while (limit < FRAME_PAGE && free(from + limit)) limit++;
    for (let k = from; k < from + limit; k++) asked.add(k);
    read(from, limit).then(
      (page) => {
        for (const f of page.frames) frames.set(f.index, f.frame);
        for (let k = from; k < from + limit; k++) asked.delete(k);
        failure = null;
        changed();
        want(last);
      },
      (error) => {
        for (let k = from; k < from + limit; k++) asked.delete(k);
        failure = error;
        changed();
      },
    );
  };

  const want = (i: number) => {
    last = i;
    if (failure !== null) return;
    readAround(i);
    if (!frames.has(i)) return;
    // One page ahead of the frame on screen.
    let next = i + 1;
    while (next < count && frames.has(next)) next++;
    if (next <= i + FRAME_PAGE) readAround(next);
  };

  return {
    count,
    frame: (i: number) => frames.get(i),
    want,
    failure: () => failure,
    retry() {
      failure = null;
      changed();
      want(last);
    },
    /**
     * The unbroken run of held frames that ends at `i`, in order: the record leading up to the frame on screen. After
     * a jump it starts at the jump, not with the early frames read before and a gap after them.
     */
    upTo(i: number) {
      const out: { index: number; frame: ReplayFrame }[] = [];
      for (let k = i; k >= 0 && frames.has(k); k--) out.unshift({ index: k, frame: frames.get(k)! });
      return out;
    },
    subscribe(fn: () => void) {
      listeners.add(fn);
      return () => void listeners.delete(fn);
    },
    version: () => version,
  };
}

export type FrameStore = ReturnType<typeof frameStore>;

const text = (v: unknown) => (typeof v === "string" && v ? v : "");
const count = (v: unknown) => (typeof v === "number" && Number.isFinite(v) ? v : 1);

/**
 * A replay's events carry a bare label per kind (#1244: 打出卡牌, 造成伤害); who acted and on what is in the payload.
 * This writes the record line the live table would show: the acting player's handle (the record reads it as 你 or
 * the nickname), the cards by name through `card` (which says 一张牌 for one this player could not see), numbers.
 * Null drops the event from the record: a bare board refresh, and the turn's start, which the new turn's line says.
 */
export function replayText(e: GameEvent, card: (id: string) => string, turnPlayer?: string): string | null {
  const p = e.payload ?? {};
  const who = text(p.playerId) || text(p.controllerId);
  const src = text(p.sourceObjectId);
  const target = text(p.targetObjectId) || text(p.unitObjectId) || src;
  const field = text(p.battlefieldObjectId);
  const at = field ? ` ${card(field)}` : "";
  switch (e.kind) {
    case "GAME_UPDATED":
    case "TURN_START_BEGAN":
      return null;
    case "TURN_PLAYER_ADVANCED":
      return turnPlayer ? `回合推进至 ${turnPlayer}` : null;
    case "CARD_PLAYED":
      return `${who} 打出 ${card(src)}`;
    case "UNIT_PLAYED_TO_BASE":
    case "UNIT_MOVED_TO_BASE":
      return `${card(target)} 进入基地`;
    case "UNIT_PLAYED_TO_BATTLEFIELD":
    case "UNIT_MOVED_TO_BATTLEFIELD":
      return `${card(target)} 进入战场${at}`;
    case "DAMAGE_APPLIED":
      return `${card(src)} 对 ${card(target)} 造成 ${count(p.damage)} 点伤害`;
    case "UNIT_DESTROYED":
      return `${card(target)} 被摧毁`;
    case "BATTLEFIELD_CONQUERED":
      return `${who} 征服${at}`;
    case "BATTLEFIELD_HELD":
      return `${who} 据守${at}`;
    case "SCORE_GAINED":
      return `${who} 获得 ${count(p.amount)} 分`;
    case "CARD_DRAWN":
      return `${who} 抽 ${count(p.count)} 张牌`;
    case "RUNES_CALLED":
      return `${who} 召出 ${count(p.count)} 张符文`;
    case "CARD_HIDDEN":
      return `${who} 在${at} 布置背面待命牌`;
    case "CARD_REVEALED":
      return `${who} 展示 ${card(src)}`;
    case "TRIGGER_QUEUED":
      return `${card(src)} 的技能触发`;
    case "TRIGGER_RESOLVED":
    case "STACK_ITEM_RESOLVED":
      return `${card(src)} 结算`;
  }
  // Anything else: the player who did it, what happened, and the card it is about.
  return [who, e.description, src ? card(src) : ""].filter(Boolean).join(" ");
}
