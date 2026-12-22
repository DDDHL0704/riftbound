import { useSyncExternalStore } from "react";
import { client, GameClient } from "../net/client";
import type { PreconstructedDeck, Prompt } from "../game/types";
import { decide, type Level } from "./policy";
import { sideboardSplit, takesSideboard } from "../game/opening";
import { practiceSetup, savePracticeSetup, type PracticeSetup } from "../game/practiceRooms";
import { loadPreconstructed } from "../game/preconstructed";

/*
 * Practice mode: the computer takes the other seat through its own hub connection in this tab.
 * It answers only the prompts the server sends it, so rules, costs and hidden information stay
 * with the server exactly as in a match between two people.
 */

const HANDLE_KEY = "riftbound.web.practice.handle";

type Meta = PracticeSetup & { roomId: string };

/** The computer's handle in this browser, if it has played here. */
export function practiceHandle() {
  try {
    return localStorage.getItem(HANDLE_KEY);
  } catch {
    return null;
  }
}

/** One computer handle per browser, so the player's record shows a single practice opponent. */
function botHandle(holdsKey: (handle: string) => boolean) {
  try {
    const saved = localStorage.getItem(HANDLE_KEY);
    // The server holds a name to the key it first came with. A reload before that key was kept leaves a name nobody can
    // use: the computer takes another.
    if (saved && holdsKey(saved)) return saved;
    const handle = `ai_${Math.random().toString(36).slice(2, 8)}`;
    localStorage.setItem(HANDLE_KEY, handle);
    return handle;
  } catch {
    return `ai_${Math.random().toString(36).slice(2, 8)}`;
  }
}

class PracticeBot {
  readonly client = new GameClient("practice");
  private deck: PreconstructedDeck | null = null;
  private stopped = false;
  private unsubscribe: (() => void) | null = null;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private busy = false;
  private tried = new Map<string, Set<string>>();
  /** The prompt a dropped connection left behind. The seat, once back, brings its own, often with the same number. */
  private stale: Prompt | null = null;
  /** A prompt whose every option was refused; the opponent waits for the next prompt. */
  private exhausted = "";
  /** The rewind request this computer already agreed to, so a repeated prompt doesn't answer it twice. */
  private acceptedRewind: number | null = null;

  constructor(readonly meta: Meta) {}

  /** Takes the computer's seat, a new one or the one it had. False when it did not get it. */
  async start(server: string, handle: string) {
    const decks = await fetchDecks(server);
    // Needed only while the room is in setup; the server says whether a deck is still to be submitted.
    this.deck = decks.find((d) => d.id === this.meta.deckId) ?? null;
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
   * Only the board says that it is seated: the page has the room's number before the server has answered.
   */
  private async sit() {
    const seated = () => this.client.state.roomId === this.meta.roomId && this.client.state.snapshot !== null;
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
    const { prompt, snapshot, connectionNote } = this.client.state;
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
    this.timer = setTimeout(() => void this.act(), 300);
  }

  private async act() {
    const { prompt, snapshot, handle } = this.client.state;
    if (!prompt?.actionable || !snapshot || this.busy) return;
    this.busy = true;
    try {
      const promptId = prompt.promptId ?? "";
      // It may still change its deck until it is ready, and the server refuses the same one twice.
      if (prompt.candidates?.some((c) => c.action === "SUBMIT_DECK" && c.enabled) && this.deck && !snapshot.players[handle]?.deckSubmitted) {
        // A city or best-of-three room registers the deck's 40 main cards and its sideboard; preconstructed decks have none.
        const city = takesSideboard(snapshot.openingRule, snapshot.bestOf ?? 1) ? sideboardSplit(this.deck) : null;
        await this.client.submit({
          cmdType: "SUBMIT_DECK",
          legendCardNo: this.deck.legendCardNo,
          championCardNo: this.deck.championCardNo,
          mainDeck: city?.mainDeck ?? this.deck.mainDeck,
          ...(city ? { sideboard: city.sideboard } : {}),
          runeDeck: this.deck.runeDeck,
          battlefields: this.deck.battlefields,
          ...(this.deck.additionalLegendCardNos?.length ? { additionalLegendCardNos: this.deck.additionalLegendCardNos } : {}),
        });
        return;
      }
      const tried = this.tried.get(promptId) ?? new Set<string>();
      this.tried.set(promptId, tried);
      if (this.tried.size > 40) this.tried.delete(this.tried.keys().next().value!);
      for (const option of decide(prompt, snapshot, handle, this.meta.level)) {
        if (tried.has(option.key)) continue;
        let cmd = option.cmd;
        if (option.play && !option.play.plain) {
          // Quote the play like the table does (one round trip, missing mana covered by rune taps); skip what can't be paid.
          const { quote, added } = await this.client.quotePlayWithTaps(cmd, option.play.taps);
          if (added.length) cmd = { ...cmd, optionalCosts: [...added, ...((cmd.optionalCosts as string[]) ?? [])] };
          if (quote && !(quote.isValid && quote.canPay)) {
            tried.add(option.key);
            continue;
          }
        }
        await new Promise((r) => setTimeout(r, option.pause));
        if (this.client.state.prompt !== prompt || prompt === this.stale) return;
        const receipt = await this.client.submit(cmd, promptId);
        // Cut off before the answer, nothing was refused: the option is still open when the prompt comes again.
        if (receipt?.accepted || prompt === this.stale) return;
        tried.add(option.key);
      }
      this.exhausted = promptId;
    } finally {
      this.busy = false;
      // The next prompt may have arrived while this one was being answered; look again.
      this.schedule();
    }
  }
}

let bot: PracticeBot | null = null;
const listeners = new Set<() => void>();
const notify = () => listeners.forEach((fn) => fn());

// The lobby has usually read the list already; this reuses that read (or the one still in flight).
const fetchDecks = (server: string) => loadPreconstructed(server).catch((): PreconstructedDeck[] => []);

/** Creates a practice room for the player; the computer takes the other seat with a preconstructed deck. */
export async function startPractice(level: Level, deckId: string | "random", openingRule?: string) {
  const decks = await fetchDecks(client.state.server);
  const deck = deckId === "random" ? decks[Math.floor(Math.random() * decks.length)] : decks.find((d) => d.id === deckId);
  if (!deck) {
    client.toast("无法读取电脑使用的卡组");
    return;
  }
  const roomId = await client.createRoom(openingRule, 1, true);
  if (!roomId) return;
  const setup = { level, deckId: deck.id };
  savePracticeSetup(roomId, setup);
  follow(setup);
}

/**
 * The computer sits wherever the player practises and leaves when the player does. So it is back after a reload, on
 * 回到对局, and in the new room of a match continued with 续开. The room's board says that it is practice and whose seat
 * the other one is; a room just opened has nobody there yet, and startPractice gives its setup.
 */
function follow(opened?: PracticeSetup) {
  const { phase, roomId, snapshot, handle, server } = client.state;
  // A reload signs in first; the seat comes after.
  if (phase === "connecting") return;
  if (bot && (phase !== "room" || roomId !== bot.meta.roomId)) {
    void bot.stop();
    bot = null;
    notify();
  }
  if (bot || phase !== "room" || snapshot?.mode !== "practice") return;
  const before = Object.keys(snapshot.players).find((id) => id !== handle);
  const setup = opened ?? practiceSetup(roomId) ?? (before ? { level: "normal" as const, deckId: "" } : null);
  if (!setup) return;
  const mine = new PracticeBot({ roomId, ...setup });
  const seat = before ?? botHandle((name) => mine.client.holdsKey(name));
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

/** The practice room this tab is hosting, if any (for labels such as "电脑 · 普通"). */
export function usePractice() {
  return useSyncExternalStore(
    (fn) => {
      listeners.add(fn);
      return () => listeners.delete(fn);
    },
    () => bot?.meta ?? null,
  );
}

// Read-only handle for the UI soak and devtools, like window.__rb for the player's client.
if (import.meta.env.DEV) (window as unknown as { __practice: () => PracticeBot | null }).__practice = () => bot;

export const LEVEL_LABEL: Record<Level, string> = { easy: "简单", normal: "普通" };
