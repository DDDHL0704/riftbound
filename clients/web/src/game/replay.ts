import type { LogEntry } from "../net/client";
import { cardName } from "./cards";
import { logFacts } from "./logFacts";
import { revealedCards } from "./reveal";
import type { GameEvent, GameObject, ReplayFrame } from "./types";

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
 * Names a card the event refers to as this player saw it at that frame, or `fallback` (the server's own words for
 * an unnamed card: 一张牌, 战场). The replay already leaves out every card this player could not see.
 */
export type ReplayCardName = (objectId: string, fallback?: string) => string;

/**
 * A replay's events carry only a bare label per kind (#1244: 打出卡牌, 单位进入战场) and the payload fields that
 * stay public: the players, a few numbers, and the cards this player could see. The live table shows the server's
 * own line for each event, so this writes that same line wherever the payload can fill it in: the server's wording,
 * the acting player's handle (the record reads it as 你 or the nickname), cards by plain name as the server writes
 * them. Where the live line depends on what caused the event (a destroyed unit, most triggers), the replay's label
 * stands. Null drops the event: a bare board refresh, and a turn's start, which the next turn's line says.
 */
export function replayText(e: GameEvent, card: ReplayCardName, turnPlayer?: string): string | null {
  const p = e.payload ?? {};
  const who = text(p.playerId) || text(p.controllerId);
  const src = text(p.sourceObjectId);
  const unit = text(p.unitObjectId) || src;
  const field = text(p.battlefieldObjectId);
  switch (e.kind) {
    case "GAME_UPDATED":
    case "TURN_START_BEGAN":
      return null;
    case "TURN_PLAYER_ADVANCED":
      return turnPlayer ? `回合推进至 ${turnPlayer}` : null;
    case "MATCH_STARTED":
      return "双方已准备，比赛开始";
    case "MULLIGAN_PHASE_COMPLETED":
      return "双方完成起手调度，开始第一个回合";
    case "BATTLE_CLOSED":
      return "战斗结算完成";
    case "TRIGGER_QUEUED":
      return "触发能力加入队列";
    case "TRIGGER_RESOLVED":
      return "触发能力结算";
    case "RUNES_CALLED":
      return `召出 ${count(p.count)} 张符文`;
    case "UNIT_PLAYED_TO_BASE":
      return `${card(unit)}打出单位到基地`;
    case "UNIT_PLAYED_TO_BATTLEFIELD":
      return `${card(unit)}打出单位到战场`;
    case "DAMAGE_APPLIED":
      return src ? `${card(src)}造成 ${count(p.damage)} 点伤害` : e.description;
    case "STACK_ITEM_RESOLVED":
      return src ? `${card(src)}的技能结算` : e.description;
    case "CARD_HIDDEN":
      return `在${card(field, "战场")}布置一张背面待命牌`;
    case "CARD_REVEALED":
      return field ? "从待命状态打出" : e.description;
    case "MATCH_WON":
      return text(p.winnerPlayerId) ? `${text(p.winnerPlayerId)} 达到获胜分数并获胜` : e.description;
  }
  // The rest of the server's lines lead with the player who acted.
  if (!who) return e.description;
  switch (e.kind) {
    case "CARD_PLAYED":
      return `${who} 打出${card(src)}`;
    case "UNIT_MOVED_TO_BASE":
      return `${who} 将单位移动到基地`;
    case "UNIT_MOVED_TO_BATTLEFIELD":
      return `${who} 将单位移动到战场`;
    case "BATTLE_DECLARED":
      return `${who} 声明战斗`;
    case "BATTLEFIELD_CONQUERED":
      return `${who} 征服战场`;
    case "BATTLEFIELD_HELD":
      return `${who} 据守${card(field, "战场")}`;
    case "SCORE_GAINED":
      return `${who} 获得 ${count(p.amount)} 分`;
    case "CARD_DRAWN":
      return `${who} 抽 ${count(p.count)} 张牌`;
    case "CARDS_RECYCLED":
      return `${who} 回收 ${count(p.count)} 张牌`;
    case "MULLIGAN_COMPLETED":
      return `${who} 完成起手调度`;
  }
  return e.description;
}

/** Every card on a frame's board, by object id. */
export function frameObjects(frame: ReplayFrame) {
  const all: Record<string, GameObject> = {};
  for (const p of Object.values(frame.snapshot?.players ?? {})) Object.assign(all, p.objects);
  return all;
}

/**
 * One frame's events as record lines, numbered from `nextId`. Cards go by name as that frame showed them: the
 * event's own references, else the frame's board; both hold only what the viewer could see, and a face-down card
 * goes by the words the server uses for it. `tick` groups one frame's lines as one action.
 */
export function frameLines(frame: ReplayFrame, tick: number, nextId: () => number): LogEntry[] {
  const facts = logFacts(frame.events);
  const objects = frameObjects(frame);
  const fields = new Map((frame.snapshot?.table?.battlefields ?? []).map((b) => [b.battlefieldObjectId, b.cardNo]));
  const turnPlayer = frame.snapshot?.activePlayerId;
  return frame.events.flatMap((e, i): LogEntry[] => {
    const card: ReplayCardName = (objectId, fallback = "一张牌") => {
      const ref = e.objectRefs?.find((r) => r.objectId === objectId && !r.isHidden);
      const object = objects[objectId];
      if (ref?.isFaceDown || object?.isFaceDown) return "背面待命牌";
      const cardNo = ref?.cardNo ?? object?.cardNo ?? fields.get(objectId);
      return cardNo && cardNo !== "HIDDEN" ? cardName(cardNo) : fallback;
    };
    const text = replayText(e, card, turnPlayer);
    if (text === null) return [];
    const cards = revealedCards(e);
    const actor = e.kind === "TURN_PLAYER_ADVANCED" ? turnPlayer : facts[i].actor;
    return [{ id: nextId(), tick, kind: e.kind, text, tone: "event", ...(cards.length ? { cards } : {}), ...facts[i], ...(actor ? { actor } : {}) }];
  });
}
