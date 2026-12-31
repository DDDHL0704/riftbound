import { useSyncExternalStore } from "react";
import { client, GameClient, readableError } from "../net/client";
import type { PreconstructedDeck, Prompt } from "../game/types";
import { anyOf, computerDeck } from "./computerDeck";
import { asking, decide, keepUndone, paid, takenBack, type Level, type Undone } from "./policy";
import { sideboardSplit, takesSideboard } from "../game/opening";
import { matchOver } from "../game/endReason";
import { movePracticeSetup, NEW_ROOM, practiceSetup, savePracticeSetup, type PracticeSetup } from "../game/practiceRooms";
import { loadPreconstructed } from "../game/preconstructed";

/*
 * Practice mode: the computer takes the other seat through its own hub connection in this tab.
 * It answers only the prompts the server sends it, so rules, costs and hidden information stay
 * with the server exactly as in a match between two people.
 */

const HANDLE_KEY = "riftbound.web.practice.handle";
/** How long the computer waits before it tries again to read the decks. */
const NO_DECK_MS = 3000;

/** A practice room and the computer's seat in it. */
type Meta = PracticeSetup & { roomId: string; handle: string };

/** The computer's handle in this browser, if it has played here. */
function practiceHandle() {
  try {
    return localStorage.getItem(HANDLE_KEY);
  } catch {
    return null;
  }
}

/** One computer handle per browser, so the player's record shows a single practice opponent. */
function botHandle(holdsKey: (handle: string) => boolean) {
  const saved = practiceHandle();
  // The server holds a name to the key it first came with. A reload before that key was kept leaves a name nobody can
  // use: the computer takes another.
  if (saved && holdsKey(saved)) return saved;
  const handle = `ai_${Math.random().toString(36).slice(2, 8)}`;
  try {
    localStorage.setItem(HANDLE_KEY, handle);
  } catch {
    /* without storage every room gets a new one */
  }
  return handle;
}

class PracticeBot {
  readonly client = new GameClient("practice");
  private deck: ReturnType<typeof computerDeck>;
  /** Asked for its deck, it could not read the list. */
  private deckless = false;
  /** The server its decks are read from. */
  private server = "";
  stopped = false;
  private unsubscribe: (() => void) | null = null;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private busy = false;
  private tried = new Map<string, Set<string>>();
  /** Assemblies and plays the server took back this turn: it is not to try those again (see `takenBack`). */
  private undone: Undone = { turn: 0, attempts: new Set() };
  /** The card it played last, and the last batch of events looked through for one taken back. */
  private played?: Record<string, unknown>;
  private seen = 0;
  /** The prompt a dropped connection left behind. The seat, once back, brings its own, often with the same number. */
  private stale: Prompt | null = null;
  /** A prompt whose every option was refused; the opponent waits for the next prompt. */
  private exhausted = "";
  /** The rewind request this computer already agreed to, so a repeated prompt doesn't answer it twice. */
  private acceptedRewind: number | null = null;
  /** Another is to take its place: its connection gave up, or its seat did not come back after a drop. */
  lost = false;

  constructor(readonly meta: PracticeSetup & { roomId: string }) {
    this.deck = computerDeck(meta.deckId, () => loadPreconstructed(this.server));
  }

  /** Takes the computer's seat, a new one or the one it had. False when it did not get it. */
  async start(server: string, handle: string) {
    this.server = server;
    // Needed only while the room is in setup; the server says whether a deck is still to be submitted.
    await this.deck.take();
    const seated = !this.stopped && (await this.client.connect(server, handle)) && !this.stopped && (await this.sit());
    // The player may have left while it was on its way: whatever it opened since then closes too.
    if (this.stopped) await this.client.close();
    if (this.stopped || !seated) return false;
    this.unsubscribe = this.client.subscribe(() => this.schedule());
    this.schedule();
    return true;
  }

  /**
   * A reload brings the seat back with the connection; otherwise the server knows the computer by its name and key.
   * A seat whose connection dropped before the board came is taken back like any other (see `schedule`).
   */
  private async sit() {
    const seated = () => this.client.state.phase === "room" && this.client.state.roomId === this.meta.roomId;
    if (!seated()) await this.client.joinRoom(this.meta.roomId);
    return seated();
  }

  async stop() {
    this.stopped = true;
    clearTimeout(this.timer);
    this.unsubscribe?.();
    await this.client.close();
  }

  private schedule() {
    if (this.stopped) return;
    const { phase, prompt, snapshot, connectionNote } = this.client.state;
    if (this.client.closed || phase !== "room") {
      this.lost = true;
      void this.stop();
      return follow();
    }
    if (connectionNote) this.stale = prompt;
    if (this.busy) return;
    clearTimeout(this.timer);
    if (prompt === this.stale) return;
    // The computer agrees to any rewind the player asks for (ADR 0007), whatever window it is waiting in.
    const accept = prompt?.rewindCandidates?.find((c) => c.action === "ACCEPT_REWIND");
    if (accept?.requestStep != null && accept.requestStep !== this.acceptedRewind && !this.client.state.pending) {
      this.acceptedRewind = accept.requestStep;
      void this.client.submit({ cmdType: "ACCEPT_REWIND", requestStep: accept.requestStep }).then((receipt) => {
        if (receipt) return;
        // Not answered: agree again, with the seat's next prompt after a drop, or in a moment while still connected.
        this.acceptedRewind = null;
        clearTimeout(this.timer);
        this.timer = setTimeout(() => this.schedule(), 1500);
      });
      return;
    }
    if (!prompt?.actionable || !snapshot || this.client.state.pending || prompt.promptId === this.exhausted) return;
    this.timer = setTimeout(() => void this.act(), this.deckless ? NO_DECK_MS : 300);
  }

  private async act() {
    const { prompt, snapshot, handle } = this.client.state;
    if (!prompt?.actionable || !snapshot || this.busy) return;
    this.busy = true;
    try {
      const promptId = prompt.promptId ?? "";
      // It may still change its deck until it is ready, and the server refuses the same one twice.
      if (prompt.candidates?.some((c) => c.action === "SUBMIT_DECK" && c.enabled) && !this.deck.refused() && !snapshot.players[handle]?.deckSubmitted) {
        const deck = await this.deck.take();
        this.deckless = !deck;
        // Without one it looks again in a moment; one that took long to read may be for a prompt already gone.
        if (!deck || this.stopped || this.client.state.prompt !== prompt) return;
        // A city or best-of-three room registers the deck's 40 main cards and its sideboard; preconstructed decks have none.
        const city = takesSideboard(snapshot.openingRule, snapshot.bestOf ?? 1) ? sideboardSplit(deck) : null;
        const receipt = await this.client.submit({
          cmdType: "SUBMIT_DECK",
          legendCardNo: deck.legendCardNo,
          championCardNo: deck.championCardNo,
          mainDeck: city?.mainDeck ?? deck.mainDeck,
          ...(city ? { sideboard: city.sideboard } : {}),
          runeDeck: deck.runeDeck,
          battlefields: deck.battlefields,
          ...(deck.additionalLegendCardNos?.length ? { additionalLegendCardNos: deck.additionalLegendCardNos } : {}),
        });
        // The player's own step can come first and leave this prompt behind: the next one asks for the deck again.
        if (receipt?.errorCode === "PROMPT_EXPIRED") this.exhausted = promptId;
        else if (receipt && !receipt.accepted) {
          // The same deck would be refused again.
          this.deck.refuse();
          client.toast(`电脑的卡组没有通过，请换一套重新开房。${readableError(receipt.errorCode, receipt.message)}`);
        }
        return;
      }
      const tried = this.tried.get(promptId) ?? new Set<string>();
      this.tried.set(promptId, tried);
      if (this.tried.size > 40) this.tried.delete(this.tried.keys().next().value!);
      const current = () => this.client.state.prompt === prompt && prompt !== this.stale;
      const ask = asking((play, taps) => this.client.quotePlayWithTaps(play, taps), current);
      let unanswered = false;
      const news = this.client.state.eventBatches.filter((b) => b.seq > this.seen);
      this.seen = news.at(-1)?.seq ?? this.seen;
      this.undone = keepUndone(this.undone, snapshot.turnNumber, news.flatMap(({ events }) => takenBack(events, handle, this.played)));
      for (const option of decide(prompt, snapshot, handle, this.meta.level, this.undone.attempts)) {
        const same = option.play?.same ?? option.key;
        if (tried.has(option.key) || tried.has(same)) continue;
        const cmd = await paid(option, ask);
        if (!current()) return;
        if (!cmd) {
          // One that got no price is passed over this time only.
          if (cmd === null) tried.add(same);
          else unanswered = true;
          continue;
        }
        await new Promise((r) => setTimeout(r, option.pause));
        if (!current()) return;
        if (cmd.cmdType === "PLAY_CARD") this.played = cmd;
        const receipt = await this.client.submit(cmd, promptId);
        // Cut off before the answer, nothing was refused: the option is still open when the prompt comes again.
        if (receipt?.accepted || prompt === this.stale) return;
        // Nor was it when the server took no more calls.
        if (receipt) tried.add(option.key);
        else unanswered = true;
      }
      if (!unanswered) this.exhausted = promptId;
    } finally {
      this.busy = false;
      // The next prompt may have arrived while this one was being answered; look again.
      this.schedule();
    }
  }
}

let bot: PracticeBot | null = null;
/** The practice room the player is in, whether or not the computer has to be there: it does not for a match that is over. */
let room: Meta | null = null;
const listeners = new Set<() => void>();
const notify = () => listeners.forEach((fn) => fn());

// The lobby has usually read the list already; this reuses that read (or the one still in flight).
const fetchDecks = (server: string) => loadPreconstructed(server).catch((): PreconstructedDeck[] => []);

/** Creates a practice room for the player; the computer takes the other seat with a preconstructed deck. */
export async function startPractice(level: Level, deckId: string | "random", openingRule?: string) {
  const decks = await fetchDecks(client.state.server);
  const deck = deckId === "random" ? anyOf(decks) : decks.find((d) => d.id === deckId);
  if (!deck) {
    client.toast("无法读取电脑使用的卡组");
    return;
  }
  // Kept before the room is asked for: the page may be reloaded before it hears the room's number.
  savePracticeSetup(NEW_ROOM, { level, deckId: deck.id });
  await client.createRoom(openingRule, 1, true);
}

/**
 * The computer sits wherever the player practises and leaves when the player does. So it comes to a room just opened,
 * and is back after a reload, on 回到对局, in the new room of a match continued with 续开, and when its own connection
 * was lost while the player's was not. The room's board says that it is practice and whose seat the other one is; in a
 * room just opened nobody has it yet.
 */
function follow() {
  const { phase, roomId, snapshot, handle, server, connectionNote } = client.state;
  // A reload signs in first; the seat comes after.
  if (phase === "connecting") return;
  if (room && (phase !== "room" || roomId !== room.roomId)) {
    void bot?.stop();
    room = bot = null;
    notify();
  }
  if (phase !== "room" || snapshot?.mode !== "practice") return;
  // One that lost its seat comes in again, unless the match is over. While this page is cut off itself it waits, and so
  // does one that had just tried in vain.
  if (connectionNote && bot?.stopped) bot.lost = true;
  const over = matchOver(snapshot);
  if (room && (over || (bot && (!bot.lost || connectionNote)))) return;
  const before = Object.keys(snapshot.players).find((id) => id !== handle);
  if (!before && !practiceSetup(roomId)) movePracticeSetup(NEW_ROOM, roomId);
  const setup = practiceSetup(roomId) ?? { level: "normal" as const, deckId: "" };
  if (over) {
    room = { roomId, ...setup, handle: before ?? "" };
    return notify();
  }
  const mine = new PracticeBot({ roomId, ...setup });
  const seat = before ?? botHandle((name) => mine.client.holdsKey(name));
  room = { roomId, ...setup, handle: seat };
  bot = mine;
  notify();
  // It stays `bot` when it gets no seat: the names still read 电脑, and it is not tried again until the player comes back.
  if (before && !mine.client.holdsKey(before)) return client.toast("这局的电脑在开局的那个浏览器里，要回那边继续。");
  void mine
    .start(server, seat)
    .catch(() => false)
    .then((seated) => {
      if (seated || bot !== mine) return;
      void mine.stop();
      client.toast("电脑没能入座，请刷新页面再试一次。");
    });
}
client.subscribe(() => follow());

/** The practice room this tab is in, if any (for labels such as "电脑 · 普通"). */
export function usePractice() {
  return useSyncExternalStore(
    (fn) => {
      listeners.add(fn);
      return () => listeners.delete(fn);
    },
    () => room,
  );
}

// Read-only handle for the UI soak and devtools, like window.__rb for the player's client.
if (import.meta.env.DEV) (window as unknown as { __practice: () => PracticeBot | null }).__practice = () => bot;

export const LEVEL_LABEL: Record<Level, string> = { easy: "简单", normal: "普通" };
