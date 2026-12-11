import * as signalR from "@microsoft/signalr";
import { MessagePackHubProtocol } from "@microsoft/signalr-protocol-msgpack";
import { logFacts, type LogFacts } from "../game/logFacts";
import { saveMatchDeck } from "../game/matchDeck";
import { recordPlays, settlePlays, type Plays } from "../game/plays";
import { revealedCards } from "../game/reveal";
import type {
  CommandReceipt,
  GameEvent,
  PlayCostQuote,
  PlayerSession,
  Prompt,
  PublicMatch,
  SealedPackChoice,
  SealedSet,
  ServerMessage,
  Snapshot,
  UnfinishedMatch,
} from "../game/types";

/**
 * `cards` lists the card numbers a reveal showed, so the record can name them after they are hidden again. The
 * facts (who acted, the cards named, a payment's runes) come from the event itself, as the server projected it.
 */
export type LogEntry = { id: number; tick: number; kind: string; text: string; tone: "event" | "error" | "info" | "chat"; cards?: string[] } & LogFacts;

/** A line someone in the room typed; it flies across the table once and stays in the log. */
export type ChatLine = { id: string; playerId: string; text: string };
type ChatMessage = { messageId: string; playerId: string; text: string };
type ChatReceipt = { accepted: boolean; messageId?: string | null; errorCode?: string | null; errorMessage?: string | null };

/** A player marked a public card, battlefield or chain item (`targetId`) for everyone at the table. */
export type TablePing = { id: string; playerId: string; targetId: string };
type PingMessage = { pingId: string; playerId: string; targetId: string };
type PingReceipt = { accepted: boolean; pingId?: string | null; errorCode?: string | null; errorMessage?: string | null };

export type EventBatch = { seq: number; events: GameEvent[] };

export type Phase = "offline" | "connecting" | "lobby" | "matchmaking" | "room";

export type ClientState = {
  phase: Phase;
  server: string;
  handle: string;
  roomId: string;
  session: PlayerSession | null;
  snapshot: Snapshot | null;
  prompt: Prompt | null;
  log: LogEntry[];
  pending: boolean;
  toast: { id: number; text: string; tone: "error" | "info" } | null;
  connectionNote: string;
  /**
   * Recent event batches in arrival order. Several batches can land before React renders,
   * so consumers read every batch newer than the last one they handled.
   */
  eventBatches: EventBatch[];
  /** Per player, how many events of each kind this tab has seen in the current match (for the result screen). */
  tally: Record<string, Record<string, number>>;
  /** The current game's public plays and reveals, each player's, from the events this tab received. */
  plays: Plays | null;
  /** Chat lines of the current room, newest last. Only what arrived while connected: the server keeps no history. */
  chat: ChatLine[];
};

// The room seat lives in sessionStorage so two tabs can hold two different players;
// handle keys and the last login live in localStorage so a name keeps its identity.
// A namespace keeps a second client in the same tab (the practice opponent) from touching the player's.
const storageKeys = (ns: string) => {
  const base = ns ? `riftbound.web.${ns}.` : "riftbound.web.";
  return { session: `${base}session`, last: `${base}last`, keys: `${base}keys` };
};

type Saved = { server: string; handle: string; key: string; roomId?: string; reconnectToken?: string };

function readJson<T>(storage: () => Storage, key: string): T | null {
  try {
    const raw = storage().getItem(key);
    return raw ? (JSON.parse(raw) as T) : null;
  } catch {
    return null;
  }
}

function writeJson(storage: () => Storage, key: string, value: unknown) {
  try {
    if (value == null) storage().removeItem(key);
    else storage().setItem(key, JSON.stringify(value));
  } catch {
    /* storage unavailable: the session simply won't survive a reload */
  }
}

function keyFor(ns: string, handle: string) {
  return readJson<Record<string, string>>(() => localStorage, storageKeys(ns).keys)?.[handle];
}

function loadSaved(ns: string): Saved | null {
  const k = storageKeys(ns);
  const session = readJson<Saved>(() => sessionStorage, k.session);
  if (session) return session;
  const last = readJson<{ server: string; handle: string }>(() => localStorage, k.last);
  return last ? { ...last, key: keyFor(ns, last.handle) ?? "" } : null;
}

function save(ns: string, saved: Saved | null) {
  const k = storageKeys(ns);
  writeJson(() => sessionStorage, k.session, saved);
  if (!saved) return;
  writeJson(() => localStorage, k.last, { server: saved.server, handle: saved.handle });
  const keys = readJson<Record<string, string>>(() => localStorage, k.keys) ?? {};
  writeJson(() => localStorage, k.keys, { ...keys, [saved.handle]: saved.key });
}

function randomKey() {
  const bytes = new Uint8Array(18);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
}

// The room a quick match put this tab in: its setup readies with the lobby's deck (SetupScreen).
const QUICK_KEY = "riftbound.web.quickRoom";
function markQuickRoom(roomId: string) {
  try {
    sessionStorage.setItem(QUICK_KEY, roomId);
  } catch {
    /* the room then waits for the ready button */
  }
}
export function isQuickRoom(roomId: string) {
  try {
    return Boolean(roomId) && sessionStorage.getItem(QUICK_KEY) === roomId;
  } catch {
    return false;
  }
}

export function defaultServer() {
  const fromQuery = new URLSearchParams(location.search).get("server");
  return fromQuery || import.meta.env.VITE_SERVER || "http://127.0.0.1:5088";
}

let seq = 0;

// Error codes from src/Riftbound.Contracts/Protocol.cs. Most server messages are already
// Chinese; a few rule messages are English, so those fall back to the code's meaning.
const ERROR_TEXT: Record<string, string> = {
  INSUFFICIENT_COST: "费用不足，无法执行这个操作。",
  INVALID_TARGET: "选择的目标或选项不合法。",
  PHASE_NOT_ALLOWED: "当前时机不能这样操作。",
  PROMPT_EXPIRED: "局面已更新，请按最新提示重新操作。",
  INVALID_PAYLOAD: "提交的内容不完整，请重新选择。",
  CARD_NOT_IN_HAND: "这张牌已不在手牌中。",
  UNSUPPORTED_COMMAND: "服务端暂不支持这个操作。",
  UNSUPPORTED_CARD_BEHAVIOR: "这张牌的效果服务端暂未支持。",
  MATCH_FINISHED: "对局已经结束。",
  MATCH_NOT_STARTED: "对局尚未开始。",
  INVALID_DECK: "卡组不符合规则。",
  ROOM_FULL: "房间已满。",
  PLAYER_NOT_IN_ROOM: "你不在这个房间里。",
  INVALID_RECONNECT_TOKEN: "重连凭证已失效，请重新加入。",
};

const STALE_TEXT = "行动窗口已更新：局面刚刚变化，请按最新提示重新操作。";

export function readableError(code: string | undefined, message: string | undefined) {
  if (message && /[\u4e00-\u9fff]/.test(message)) return message;
  return (code && ERROR_TEXT[code]) || message || "服务端拒绝了这个操作。";
}

export class GameClient {
  private connection: signalR.HubConnection | null = null;
  private listeners = new Set<() => void>();
  private pingListeners = new Set<(ping: TablePing) => void>();
  private key = "";
  state: ClientState;

  /** `ns` namespaces the stored seat and keys; the player's own client uses the default "". */
  constructor(private readonly ns = "") {
    const saved = loadSaved(ns);
    this.state = {
      phase: "offline",
      server: saved?.server || defaultServer(),
      handle: saved?.handle || "",
      roomId: saved?.roomId || "",
      session: null,
      snapshot: null,
      prompt: null,
      log: [],
      pending: false,
      toast: null,
      chat: [],
      connectionNote: "",
      eventBatches: [],
      tally: {},
      plays: null,
    };
  }

  subscribe = (fn: () => void) => {
    this.listeners.add(fn);
    return () => this.listeners.delete(fn);
  };

  getState = () => this.state;

  /** Table pings as they arrive. None are kept, so a reconnect or a reload never replays an old one. */
  onPing = (fn: (ping: TablePing) => void) => {
    this.pingListeners.add(fn);
    return () => {
      this.pingListeners.delete(fn);
    };
  };

  private set(patch: Partial<ClientState>) {
    this.state = { ...this.state, ...patch };
    this.listeners.forEach((fn) => fn());
  }

  private pushLog(entries: Omit<LogEntry, "id">[]) {
    if (!entries.length) return;
    const log = [...this.state.log, ...entries.map((e) => ({ ...e, id: ++seq }))].slice(-300);
    this.set({ log });
  }

  toast(text: string, tone: "error" | "info" = "error") {
    this.set({ toast: { id: ++seq, text, tone } });
  }

  dismissToast() {
    this.set({ toast: null });
  }

  /** A saved room means a reload mid-match: rejoin it without showing the lobby. */
  hasResumableRoom() {
    const saved = loadSaved(this.ns);
    return Boolean(saved?.handle && saved.key && saved.roomId && saved.reconnectToken);
  }

  /**
   * Connects with the binary MessagePack hub protocol (#689: smaller frames, same field names and command shapes);
   * a server that does not offer it gets the JSON protocol instead.
   */
  async connect(server: string, handle: string, binary = true): Promise<boolean> {
    const saved = loadSaved(this.ns);
    // The server knows a player by the trimmed, lower-cased name (PlayerIdentityService.NormalizeHandle) and
    // addresses every snapshot and prompt to it, so "Alice" must play as "alice" or none of them reach this seat.
    const typed = handle.trim();
    const normalized = typed.toLowerCase();
    // A key saved before names were lower-cased sits under the typed case, and the server holds the name to it.
    this.key = keyFor(this.ns, normalized) || keyFor(this.ns, typed) || randomKey();
    this.set({ phase: "connecting", server, handle: normalized, connectionNote: "" });

    await this.connection?.stop().catch(() => undefined);
    const builder = new signalR.HubConnectionBuilder()
      .withUrl(`${server.replace(/\/$/, "")}/hubs/game`)
      .withAutomaticReconnect([0, 1000, 2000, 5000, 10000])
      .configureLogging(signalR.LogLevel.Warning);
    const connection = (binary ? builder.withHubProtocol(new MessagePackHubProtocol()) : builder).build();
    this.connection = connection;

    connection.on("Joined", (m: ServerMessage<PlayerSession>) => {
      const session = m.payload;
      if (this.state.phase === "matchmaking") markQuickRoom(m.roomId);
      this.set({ session, roomId: m.roomId, phase: "room" });
      save(this.ns, { server, handle: this.state.handle, key: this.key, roomId: m.roomId, reconnectToken: session.reconnectToken });
    });
    connection.on("Snapshot", (m: ServerMessage<Snapshot>) => {
      if (m.playerId !== this.state.handle) return;
      const current = this.state.snapshot;
      if (current && m.payload.tick < current.tick) return;
      this.set({ snapshot: m.payload, plays: settlePlays(this.state.plays, m.payload) });
    });
    connection.on("Prompt", (m: ServerMessage<Prompt>) => {
      if (m.playerId !== this.state.handle) return;
      this.set({ prompt: m.payload });
    });
    connection.on("Events", (m: ServerMessage<GameEvent[]>) => {
      const events = m.payload || [];
      const tally = { ...this.state.tally };
      for (const e of events) {
        const who = e.payload?.playerId;
        if (typeof who !== "string") continue;
        tally[who] = { ...tally[who], [e.kind]: (tally[who]?.[e.kind] ?? 0) + 1 };
      }
      this.set({
        eventBatches: [...this.state.eventBatches, { seq: ++seq, events }].slice(-20),
        tally,
        plays: recordPlays(this.state.plays, events, this.state.snapshot),
      });
      const facts = logFacts(events);
      this.pushLog(
        events.map((e, i) => {
          const cards = revealedCards(e);
          return { tick: m.serverTick, kind: e.kind, text: e.description, tone: "event" as const, ...(cards.length ? { cards } : {}), ...facts[i] };
        }),
      );
    });
    connection.on("Chat", (m: ServerMessage<ChatMessage>) => {
      const c = m.payload;
      if (m.roomId !== this.state.roomId || !c?.text) return;
      const who = c.playerId === this.state.handle ? "你" : this.state.snapshot?.players[c.playerId]?.name || c.playerId;
      this.set({ chat: [...this.state.chat, { id: c.messageId, playerId: c.playerId, text: c.text }].slice(-30) });
      this.pushLog([{ tick: m.serverTick, kind: "CHAT", text: `${who}：${c.text}`, tone: "chat", actor: c.playerId }]);
    });
    connection.on("Ping", (m: ServerMessage<PingMessage>) => {
      const p = m.payload;
      if (m.roomId !== this.state.roomId || !p?.targetId) return;
      this.pingListeners.forEach((fn) => fn({ id: p.pingId, playerId: p.playerId, targetId: p.targetId }));
    });
    connection.on("Error", (m: ServerMessage<{ code: string; message: string }>) => {
      const text = readableError(m.payload?.code, m.payload?.message);
      this.pushLog([{ tick: m.serverTick, kind: m.payload?.code || "ERROR", text, tone: "error" }]);
      // The lobby has no log to read, so a refused room request has to say so here.
      if (this.state.phase !== "room") this.toast(text);
      if (m.payload?.code === "INVALID_RECONNECT_TOKEN" || m.payload?.code === "PLAYER_NOT_IN_ROOM") {
        this.leaveRoom();
      } else if (m.payload?.code === "RECOVERY_INCONSISTENT" && this.state.phase === "room") {
        // A match saved by another build cannot be replayed; the lobby lists it with 续开 (ADR 0008).
        this.leaveRoom();
        this.toast("这局是旧版本的存档，接不上了，可以在大厅续开。", "info");
      }
    });
    connection.on("Matchmaking", (m: ServerMessage<{ state: string; roomId?: string; message?: string }>) => {
      const status = m.payload;
      if (status.state === "MATCHED" && status.roomId) {
        void this.joinRoom(status.roomId);
      } else if (status.state === "REJECTED") {
        this.set({ phase: "lobby" });
        this.toast(status.message || "匹配请求被拒绝");
      }
    });
    connection.onreconnecting(() => this.set({ connectionNote: "连接中断，正在重连…" }));
    connection.onreconnected(async () => {
      this.set({ connectionNote: "" });
      if (!(await this.authenticate())) return;
      const resume = loadSaved(this.ns);
      if (this.state.phase === "room" && resume?.roomId && resume.reconnectToken) {
        await connection.invoke("Reconnect", resume.roomId, this.state.handle, resume.reconnectToken);
      }
    });
    // Only the live connection reports a drop; a connection replaced or refused (name taken) keeps its own note.
    connection.onclose(() => {
      if (this.connection !== connection || this.state.phase === "offline") return;
      this.set({ connectionNote: "已与服务器断开，请刷新页面重新连接。" });
    });

    try {
      await connection.start();
    } catch {
      if (binary) return this.connect(server, handle, false);
      this.set({ phase: "offline", connectionNote: `无法连接 ${server}，请确认服务端已启动。` });
      return false;
    }
    if (!(await this.authenticate())) return false;

    if (saved && saved.handle.toLowerCase() === normalized && saved.roomId && saved.reconnectToken) {
      this.set({ phase: "room", roomId: saved.roomId });
      await connection.invoke("Reconnect", saved.roomId, normalized, saved.reconnectToken);
    } else {
      save(this.ns, { server, handle: normalized, key: this.key });
      this.set({ phase: "lobby" });
    }
    return true;
  }

  async resume() {
    const saved = loadSaved(this.ns);
    if (!saved) return false;
    return this.connect(saved.server, saved.handle);
  }

  private async authenticate() {
    const result = await this.connection!.invoke<{ authenticated: boolean; status: string }>(
      "Authenticate",
      this.state.handle,
      this.key,
    );
    if (!result.authenticated) {
      const why =
        result.status === "HandleClaimed"
          ? "这个名字已被其他玩家使用，请换一个。"
          : result.status === "InvalidHandle"
            ? "名字不可用：请使用字母、数字或下划线。"
            : `身份验证失败（${result.status}）`;
      this.set({ phase: "offline", connectionNote: why });
      await this.connection?.stop();
      return false;
    }
    return true;
  }

  async joinRoom(roomId: string) {
    this.set({ snapshot: null, prompt: null, log: [], tally: {}, plays: null, roomId });
    await this.connection!.invoke("JoinRoom", roomId, this.state.handle, null);
  }

  /** A constructed room; `bestOf` 3 plays a best-of-three with one registered deck (tournament 401.3). */
  async createRoom(openingRule?: string, bestOf: 1 | 3 = 1) {
    this.set({ snapshot: null, prompt: null, log: [], tally: {}, plays: null });
    const result = await (openingRule || bestOf === 3
      ? this.connection!.invoke<{ match: { roomId: string } } | null>("CreatePublicMatchWithOptions", this.state.handle, {
          format: "constructed",
          openingRule: openingRule ?? "STANDARD",
          ...(bestOf === 3 ? { bestOf } : {}),
        })
      : this.connection!.invoke<{ match: { roomId: string } } | null>("CreatePublicMatch", this.state.handle));
    return result?.match.roomId ?? null;
  }

  /**
   * One set (official six packs) or, with `packs`, a custom ordered mix where setCode stays empty.
   * `reuseFrom` opens the same pools as that earlier room, each player getting their own back (ADR 0009, dev only).
   */
  async createSealedRoom(setCode: string | null, bestOf: 1 | 3, packs?: SealedPackChoice[], reuseFrom?: string) {
    this.set({ snapshot: null, prompt: null, log: [], tally: {}, plays: null });
    const result = await this.connection!.invoke<{ match: { roomId: string } } | null>(
      "CreatePublicMatchWithOptions",
      this.state.handle,
      {
        ...(packs ? { format: "sealed", setCode: null, bestOf, packs } : { format: "sealed", setCode, bestOf }),
        ...(reuseFrom ? { reuseSealedPoolsFromRoomId: reuseFrom } : {}),
      },
    );
    return result?.match.roomId ?? null;
  }

  private devHeaders() {
    return { Authorization: `Bearer ${this.key}`, "Content-Type": "application/json" };
  }

  /** This player's unfinished matches (ADR 0008); empty when the server is not a development server with saves. */
  async listUnfinished(): Promise<UnfinishedMatch[]> {
    try {
      const url = `${this.state.server.replace(/\/$/, "")}/dev/players/${encodeURIComponent(this.state.handle)}/unfinished-matches`;
      const response = await fetch(url, { headers: this.devHeaders() });
      return response.ok ? ((await response.json()) as UnfinishedMatch[]) : [];
    } catch {
      return [];
    }
  }

  /**
   * Deletes an unfinished match for both players (ADR 0008). The server refuses while a player is still in it.
   * Returns whether it is gone, so the list can drop it.
   */
  async removeUnfinished(roomId: string): Promise<boolean> {
    try {
      const response = await fetch(`${this.state.server.replace(/\/$/, "")}/dev/matches/${encodeURIComponent(roomId)}/remove`, {
        method: "POST",
        headers: this.devHeaders(),
        body: JSON.stringify({ playerId: this.state.handle }),
      });
      // Already gone (cleaned up by the server or removed by the other player) counts as done.
      if (response.ok || response.status === 404) return true;
      const body: { message?: string } = await response.json().catch(() => ({}));
      this.toast(body.message || "移除失败");
    } catch {
      this.toast("移除失败：连不上服务器");
    }
    return false;
  }

  /**
   * Opens a new room from an unfinished match's last snapshot, then sits this player in it (ADR 0008).
   * The other player finds the new room in their own unfinished list.
   */
  async resumeMatch(roomId: string) {
    let body: { roomId?: string; playerSession?: PlayerSession; message?: string } = {};
    try {
      const response = await fetch(`${this.state.server.replace(/\/$/, "")}/dev/matches/${encodeURIComponent(roomId)}/resume`, {
        method: "POST",
        headers: this.devHeaders(),
        body: JSON.stringify({ playerId: this.state.handle }),
      });
      body = await response.json().catch(() => ({}));
      if (!response.ok || !body.roomId || !body.playerSession) {
        this.toast(body.message || "续开失败");
        return;
      }
    } catch {
      this.toast("续开失败：连不上服务器");
      return;
    }
    this.set({ snapshot: null, prompt: null, log: [], tally: {}, plays: null, roomId: body.roomId, phase: "room" });
    await this.connection!.invoke("Reconnect", body.roomId, this.state.handle, body.playerSession.reconnectToken);
  }

  /** Whether the server offers PreviewPlayCardWithRuneTaps (#694); unknown until the first quote. */
  private quoteWithTaps: boolean | null = null;

  /**
   * Quotes a play and, when mana is missing, adds rune taps from `tapCandidates` in the same round trip (#694).
   * `added` goes in front of the command's optional costs when it is sent. A server without that method gets
   * the older two-step quote: quote, add the missing taps, quote again.
   */
  async quotePlayWithTaps(cmd: Record<string, unknown>, tapCandidates: string[]): Promise<{ quote: PlayCostQuote | null; added: string[] }> {
    const prompt = this.state.prompt;
    if (!this.connection || !prompt?.promptId) return { quote: null, added: [] };
    if (this.quoteWithTaps !== false) {
      try {
        const result = await this.connection.invoke<{ quote: PlayCostQuote; addedOptionalCosts?: string[] }>(
          "PreviewPlayCardWithRuneTaps",
          this.state.roomId,
          { requestId: `quote-${++seq}`, promptId: prompt.promptId, snapshotTick: prompt.snapshotTick, command: cmd },
          tapCandidates,
        );
        this.quoteWithTaps = true;
        return { quote: result.quote, added: result.addedOptionalCosts ?? [] };
      } catch {
        if (this.quoteWithTaps) return { quote: null, added: [] };
        this.quoteWithTaps = false;
      }
    }
    let quote = await this.previewPlayCard(cmd);
    const missing = quote?.isValid ? quote.cost?.missingMana ?? 0 : 0;
    const selected = (cmd.optionalCosts as string[] | undefined) ?? [];
    const taps = tapCandidates.filter((t) => !selected.includes(t)).slice(0, missing);
    if (missing === 0 || taps.length < missing) return { quote, added: [] };
    quote = await this.previewPlayCard({ ...cmd, optionalCosts: [...taps, ...selected] });
    return { quote, added: taps };
  }

  /** The sets the server currently opens for sealed; empty when it cannot say. */
  async listSealedSets(): Promise<SealedSet[]> {
    try {
      const response = await fetch(`${this.state.server.replace(/\/$/, "")}/sealed/sets`);
      return response.ok ? ((await response.json()) as SealedSet[]) : [];
    } catch {
      return [];
    }
  }

  async listRooms() {
    return (
      (await this.connection?.invoke<PublicMatch[]>("ListPublicMatches")) ?? []
    );
  }

  async quickMatch() {
    this.set({ phase: "matchmaking" });
    await this.connection!.invoke("EnqueueMatchmaking", this.state.handle);
  }

  async cancelMatch() {
    await this.connection!.invoke("CancelMatchmaking", this.state.handle);
    this.set({ phase: "lobby" });
  }

  /** Drops the connection and forgets the stored seat; the practice opponent uses this when it is done. */
  async close() {
    save(this.ns, null);
    const connection = this.connection;
    this.connection = null;
    await connection?.stop().catch(() => undefined);
  }

  leaveRoom() {
    save(this.ns, { server: this.state.server, handle: this.state.handle, key: this.key });
    this.set({ phase: "lobby", roomId: "", session: null, snapshot: null, prompt: null, log: [], tally: {}, plays: null, chat: [] });
    // Tell the server this connection is back in the lobby, otherwise the room still counts as in use and
    // removing it from 未完成的对局 is refused (ADR 0008). The seat and its reconnect token are kept.
    void this.connection?.invoke("LeaveRoom").catch(() => undefined);
  }

  /**
   * Sends a chat line to everyone in the room; it comes back through "Chat" like anyone else's.
   * The server refuses empty or over-long lines and more than a few in quick succession, with a reason to show.
   */
  async sendChat(text: string): Promise<boolean> {
    if (!this.connection || !this.state.roomId) return false;
    try {
      const receipt = await this.connection.invoke<ChatReceipt>("SendChat", this.state.roomId, this.state.handle, `chat-${Date.now().toString(36)}-${++seq}`, text);
      if (!receipt.accepted) this.toast(receipt.errorMessage || "消息没有发出去");
      return receipt.accepted;
    } catch (error) {
      this.toast(error instanceof Error ? error.message : "消息没有发出去");
      return false;
    }
  }

  /**
   * Marks a public card, battlefield or chain item for everyone in the room; it comes back through "Ping" like the
   * opponent's. A refusal (too many in a row, a target that is not public) is only a quiet note.
   */
  async sendPing(targetId: string) {
    if (!this.connection || !this.state.roomId) return;
    try {
      const receipt = await this.connection.invoke<PingReceipt>("SendPing", this.state.roomId, this.state.handle, `ping-${Date.now().toString(36)}-${++seq}`, targetId);
      if (!receipt.accepted) this.toast(receipt.errorMessage || "没有标记成功", "info");
    } catch {
      this.toast("没有标记成功", "info");
    }
  }

  /**
   * Asks the server what a PLAY_CARD command would cost right now (target taxes included).
   * The quote is informational; submission is still authorized by the server.
   */
  async previewPlayCard(cmd: Record<string, unknown>): Promise<PlayCostQuote | null> {
    const prompt = this.state.prompt;
    if (!this.connection || !prompt?.promptId) return null;
    try {
      return await this.connection.invoke<PlayCostQuote>("PreviewPlayCard", this.state.roomId, {
        requestId: `quote-${++seq}`,
        promptId: prompt.promptId,
        snapshotTick: prompt.snapshotTick,
        command: cmd,
      });
    } catch {
      return null;
    }
  }

  /**
   * Sends intent bound to the prompt it answers; the server decides legality. `forPrompt` names the
   * prompt a selection was built from: once that prompt is gone the selection is stale, so it is
   * dropped here instead of being sent under the newer prompt's identity. `quiet` keeps a refusal off the
   * screen, for commands the page sends on its own and tries again.
   */
  async submit(cmd: Record<string, unknown>, forPrompt?: string, quiet = false): Promise<CommandReceipt | null> {
    if (!this.connection || this.state.pending) return null;
    const prompt = this.state.prompt;
    if (forPrompt && prompt?.promptId !== forPrompt) {
      this.toast(STALE_TEXT, "info");
      return null;
    }
    const body = { ...cmd, promptId: prompt?.promptId, snapshotTick: prompt?.snapshotTick };
    this.set({ pending: true });
    try {
      const receipt = await this.connection.invoke<CommandReceipt>(
        "SubmitIntent",
        this.state.roomId,
        this.state.handle,
        `web-${Date.now().toString(36)}-${++seq}`,
        body,
      );
      if (!receipt.accepted) {
        if (!quiet) this.toast(readableError(receipt.errorCode, receipt.message));
      } else if (cmd.cmdType === "SUBMIT_DECK") saveMatchDeck(this.state.roomId, this.state.handle, cmd);
      return receipt;
    } catch (error) {
      if (!quiet) this.toast(error instanceof Error ? error.message : "提交失败");
      return null;
    } finally {
      this.set({ pending: false });
    }
  }
}

export const client = new GameClient();
