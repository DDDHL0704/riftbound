import * as signalR from "@microsoft/signalr";
import { MessagePackHubProtocol } from "@microsoft/signalr-protocol-msgpack";
import { accountKey } from "./accountKey";
import { askPrivacy, privacyArrived, type Privacy } from "./privacy";
import { goesIn, inviteOut, inviteOver, lapsed, stillOut, takingBack, type SentInvite } from "./sentInvite";
import { EMPTY_ROOM, enterRoom, isCurrent, sameRoom } from "./views";
import { gameOver, matchOver, recordLine } from "../game/endReason";
import { fillIn, pathOf } from "../game/logHistory";
import { logFacts, type LogFacts } from "../game/logFacts";
import { saveMatchDeck, saveRegisteredDeck } from "../game/matchDeck";
import { movePracticeSetup } from "../game/practiceRooms";
import { gameOf, playsFromHistory, recordPlays, settlePlays, type Plays } from "../game/plays";
import { revealedCards } from "../game/reveal";
import { restoredText, undidRewind } from "../game/rewind";
import type {
  AccountDeck,
  AccountDecks,
  CommandReceipt,
  EventHistoryPage,
  GameEvent,
  PlayCostQuote,
  PlayerSession,
  RewindTargetList,
  PreconstructedDeck,
  Prompt,
  RoomPage,
  RoomQuery,
  RoomRow,
  InviteOptions,
  SealedSet,
  ServerMessage,
  ReplayFrame,
  Snapshot,
  UnfinishedMatch,
  RatingChange,
  SaveDecksResult,
  TournamentDetail,
  TournamentList,
  TournamentMatchReady,
  TournamentMatchTarget,
  TournamentSummary,
} from "../game/types";
import { checkForUpdate } from "./version";
import { frameLines } from "../game/replay";
import type { SealedTerms } from "../game/sealed";
import { endedEarly, endOf, startWatch, takeFrame, type Watch, type WatchMessage } from "../game/watch";

/**
 * `cards` lists the card numbers a reveal showed, so the record can name them after they are hidden again. The
 * facts (who acted, the cards named, a payment's runes) come from the event itself, as the server projected it.
 */
/** `settled` marks a refusal that a later accepted command of this player has moved past (P1-09). */
/** A log line; an event's line also says which game and event step it came from, so the history can fill gaps. The log
 * keeps the whole match; the table draws part of it at a time (drawnRows.ts). */
export type LogEntry = {
  id: number;
  tick: number;
  kind: string;
  text: string;
  tone: "event" | "error" | "info";
  cards?: string[];
  settled?: boolean;
  /** The game of the match it belongs to: each has a record of its own. */
  game: number;
  step?: number;
} & LogFacts;

/** A line someone in the room typed; it flies across the table once and stays in the log. */
export type ChatLine = { id: string; playerId: string; text: string };
type ChatMessage = { messageId: string; playerId: string; text: string };
/** Who may sit down in a new room (anyone, or whoever has the password) and whether others may watch (#1262, #1258). */
export type RoomLock = { password?: string; allowSpectators?: boolean };
const lockOptions = (lock?: RoomLock) => ({
  ...(lock?.password ? { access: "password", password: lock.password } : {}),
  ...(lock?.allowSpectators === false ? { allowSpectators: false } : {}),
});
/** A locked room's answers to a join (#1262): no password given, a wrong one, or too many wrong ones for now. */
export type PasswordRefusal = "ROOM_PASSWORD_REQUIRED" | "ROOM_PASSWORD_INVALID" | "ROOM_PASSWORD_RATE_LIMITED";
type ChatReceipt = { accepted: boolean; messageId?: string | null; errorCode?: string | null; errorMessage?: string | null };

/** A player marked a public card, battlefield or chain item (`targetId`) for everyone at the table. */
export type TablePing = { id: string; playerId: string; targetId: string };
type PingMessage = { pingId: string; playerId: string; targetId: string };
type PingReceipt = { accepted: boolean; pingId?: string | null; errorCode?: string | null; errorMessage?: string | null };

export type EventBatch = { seq: number; events: GameEvent[] };

/**
 * A signed-in player and where they are (#1083): LOBBY can be invited; WAITING sits alone in an open constructed or
 * sealed room (#1230); MATCHMAKING and IN_MATCH, which counts a seated room still setting up, are busy.
 */
export type OnlinePlayer = { handle: string; displayName?: string; status: string; avatarCardNo?: string | null; tier: string; rating: number };
/** A line of the lobby's shared chat. */
export type LobbyChatLine = { messageId: string; playerId: string; text: string; sentAtUtc: string };
/** A rematch (#1242): the finished room it was asked from. The invitation's options say what the new table repeats. */
export type RematchTerms = { roomId: string };
/** An invitation to this player. `deadline` is this browser's clock: the server lets it lapse 30 s after sending. */
export type IncomingInvite = { inviteId: string; from: string; options: InviteOptions; deadline: number; rematch?: RematchTerms };
/**
 * The invitation this tab sent and is waiting on; `rematch` is the finished room a rematch was asked from. The player
 * who asks for it back no longer wants it (`unwanted`); `takingBack` while the server is being asked.
 */
export type OutgoingInvite = { inviteId: string; to: string; deadline: number; rematch?: string; takingBack?: boolean; unwanted?: boolean };
/** A friend (#1091): where they are now (as an online player's status, or OFFLINE) and how many of their messages are unread. */
/** `roomId` and `canSpectate` (#1275): the quick or ranked match this friend plays that this account may watch now. */
export type Friend = {
  handle: string;
  displayName?: string;
  status: string;
  avatarCardNo?: string | null;
  tier: string;
  rating: number;
  unread: number;
  roomId?: string | null;
  canSpectate?: boolean;
};
/** Who asked this player to be friends, and whom this player asked; neither has answered yet. */
export type FriendRequests = { incoming: string[]; outgoing: string[] };
/** A private message between two friends. Ids rise with time. */
export type DirectMessage = { messageId: number; from: string; to: string; text: string; sentAtUtc: string };
/** A conversation as far as it has been read: oldest first; `before` is where the next older page starts, null at the very first message. */
export type Conversation = {
  messages: DirectMessage[];
  before: number | null;
  /** The connection dropped after this message, so later ones may be missing here until the newest page is read again (loadDirect). */
  missedAfter?: number;
};
type FriendReceipt = { accepted: boolean; handle?: string | null; errorCode?: string | null; errorMessage?: string | null };
export type InviteResult = { inviteId: string; outcome?: string | null; roomId?: string | null; errorCode?: string | null; errorMessage?: string | null };

// The server ends an invitation 30 s after it is sent (SocialLobby.InviteLifetime). Counting from when it arrived
// keeps a browser whose clock is off from showing the wrong time left; the server's result closes it either way.
const INVITE_LIFETIME_MS = 30_000;
/** How long after that the server's word may still be on its way. */
const INVITE_GRACE_MS = 2000;

const INVITE_ERRORS: Record<string, string> = {
  PLAYER_OFFLINE: "对方已经离线了。",
  PLAYER_BUSY: "对方正在匹配或对局，等会儿再邀请吧。",
  INVITE_PENDING: "上一个邀请还在等回应。",
  INVITE_NOT_FOUND: "这个邀请已经失效了。",
  ACCOUNT_REQUIRED: "登录账号后才能邀请。",
  REMATCH_UNAVAILABLE: "整场结束且双方仍在原房间时才能再约。",
  NOT_FRIENDS: "对方只接受好友的邀请。",
};

// What the inviter hears when the invitation ends without a game.
const OUTCOME_TEXT: Record<string, string> = {
  DECLINED: "拒绝了你的邀请。",
  EXPIRED: "没有回应，邀请已过期。",
  OFFLINE: "已经离线，邀请作废。",
  CANCELLED: "去匹配或进了别的房间，邀请作废。",
};

const NO_REQUESTS: FriendRequests = { incoming: [], outgoing: [] };
/** Why the server refused to let this account watch (#1272), in one sentence; the password ones go by RoomLock. */
const WATCH_REFUSED: Record<string, string> = {
  ACCOUNT_REQUIRED: "注册账号后才能观战。",
  MATCHMAKING: "正在匹配，取消匹配后才能观战。",
  PLAYER_IN_MATCH: "你还坐在一个房间里，离开席位后才能观战。",
  MATCH_NOT_FOUND: "这局对局已经不在了。",
  MATCH_NOT_STARTED: "对局还没开始，开局后再来看。",
  MATCH_FINISHED: "这局已经打完了。",
  SPECTATING_DISABLED: "这个房间不允许观战。",
  SPECTATING_UNSUPPORTED: "这类对局不能观战。",
  SERVER_BUSY: "服务器忙，请稍后再试。",
};
export const watchRefusal = (code: string) => WATCH_REFUSED[code] ?? "没能进入观战，请稍后再试。";

/** Why the server ended a watch other than by the match finishing (SpectatorEnded, #1272). */
const WATCH_ENDED: Record<string, string> = {
  closed: "房间已关闭，观战结束。",
  interrupted: "对局中断，观战结束。",
  replaced: "你在别处开始了观战，这里已停止。",
  revoked: "已不能观看这局，观战结束。",
  slowClient: "网络太慢跟不上，观战已停止，可以重新进入。",
};
/** The conversations as a drop leaves them: each lacks what was sent since its last message. */
const cutShort = (all: Record<string, Conversation>) =>
  Object.fromEntries(Object.entries(all).map(([handle, c]) => [handle, { ...c, missedAfter: c.missedAfter ?? c.messages.at(-1)?.messageId ?? 0 }]));

const NO_LOBBY = { online: null, lobbyChat: [], invites: [], outgoing: null, admin: false, friends: null, friendRequests: NO_REQUESTS, conversations: {}, tournamentMatch: null, watching: null };

// The tournament each account last joined on this device, by account and server, so the lobby can find the room
// it has to enter after a reload: the server sends TournamentMatchReady only once (GetTournament has it again).
const TOURNAMENT_KEY = "riftbound.web.tournament";
// The room each account last sat down in on this device, in whichever tab, until it leaves there or searches for a match.
const SEATED_KEY = "riftbound.web.seated";
// The tournament rooms this tab entered, room id → tournament id, so the result screen can lead back to the page.
const TOURNAMENT_ROOMS_KEY = "riftbound.web.tournamentRooms";

export type Phase = "offline" | "connecting" | "lobby" | "matchmaking" | "room";

/** The room this account watches live (#1272): its frames in order, and why the watch ended if it did. */
export type Watching = { roomId: string; watch: Watch<ReplayFrame, LogEntry>; ended?: string; table?: WatchedTable };
/** A tournament table watched from its event's page (#1278), which is where the watcher goes back to. */
export type WatchedTable = { tournamentId: string; round: number; table: number };
type SpectatorResult<T> = { data: T | null; error: { code: string; message: string } | null } | null;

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
  toast: { id: number; text: string; tone: "error" | "info"; again?: Search } | null;
  connectionNote: string;
  /**
   * Recent event batches in arrival order. Several batches can land before React renders,
   * so consumers read every batch newer than the last one they handled.
   */
  eventBatches: EventBatch[];
  /** The page's seat is away with its connection. What it shows of the room is old, and nothing is sent, until the seat is back with the room's views. */
  restoring: boolean;
  /** The unfinished game this player asked to go back to from the lobby, until the seat is given, refused or no longer wanted (cancelEntry). */
  entering: { roomId: string } | null;
  /** The last room the server closed while this page was not in it: the unfinished games are read again. */
  closed: string | null;
  /**
   * What the log lacks of the current game after a reload or a drop: being read, not all read (`failed`), or `unread`,
   * for a match that is over, whose record is read when the player asks for it.
   */
  history: "unread" | "reading" | "failed" | null;
  /** The current game's public plays and reveals, each player's, from the events this tab received. */
  plays: Plays | null;
  /** The steps a game can go back before, as last read (readRewindTargets); null until then, or when that failed. */
  rewindList: RewindTargetList | "failed" | null;
  /** Chat lines of the current room, newest last (the rail's chat tab). Only what arrived while connected: the server keeps no history. */
  chat: ChatLine[];
  /** Which queue a search runs in while phase is "matchmaking". */
  queue: "quick" | "ranked" | null;
  /** Whether the server has confirmed the search; until then the lobby says it is still joining (P1-10). */
  queued: boolean;
  /** The rating change the server sent when this player's last ranked game ended. */
  rating: RatingChange | null;
  /**
   * Players signed in right now, this one included, kept current by Presence. Null until the list arrives, and for
   * a connection without an account (the practice opponent) or a server without the lobby.
   */
  online: OnlinePlayer[] | null;
  /** The lobby chat, oldest first: the server's last 50 lines, then whatever arrived since. */
  lobbyChat: LobbyChatLine[];
  /** Invitations to this player still waiting for an answer, oldest first. */
  invites: IncomingInvite[];
  outgoing: OutgoingInvite | null;
  watching: Watching | null;
  /** How many accounts watch this player's room (#1270); a count for another room is an old one. */
  spectators: { roomId: string; count: number; revision: number } | null;
  /** Whether the signed-in account may use the admin page (AmIAdmin, #1086). */
  admin: boolean;
  /** This account's friends, kept current by Presence and the friend events. Null for a server without friends. */
  friends: Friend[] | null;
  friendRequests: FriendRequests;
  /** Conversations opened since signing in, by friend; a message for one not opened yet is read from the server on opening. */
  conversations: Record<string, Conversation>;
  /** The tournament room this player is due in now, until its result is in. */
  tournamentMatch: TournamentMatchTarget | null;
};

// The room seat lives in sessionStorage so two tabs can hold two different players;
// handle keys and the last login live in localStorage so a name keeps its identity.
// A namespace keeps a second client in the same tab (the practice opponent) from touching the player's.
const storageKeys = (ns: string) => {
  const base = ns ? `riftbound.web.${ns}.` : "riftbound.web.";
  return { session: `${base}session`, last: `${base}last`, keys: `${base}keys` };
};

/** `cup` is the tournament of a match that ended here: its page is where this tab opens next. */
type Saved = { server: string; handle: string; key: string; roomId?: string; reconnectToken?: string; cup?: string };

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

/** What this device keeps for each account on each server, one thing under each key. */
const ownedBy = (key: string, owner: string) => readJson<Record<string, string>>(() => localStorage, key)?.[owner] ?? null;
function keepFor(key: string, owner: string, value: string | null) {
  if (!owner) return;
  const { [owner]: _old, ...others } = readJson<Record<string, string>>(() => localStorage, key) ?? {};
  writeJson(() => localStorage, key, value ? { ...others, [owner]: value } : others);
}

// The account this device stays signed in to (the player's own client only), until they sign out.
const ACCOUNT_KEY = "riftbound.web.account";
type Account = { server: string; handle: string };
const holdAccount = (account: Account) => writeJson(() => localStorage, ACCOUNT_KEY, account);

/** How a connection proves its name: an account (sign in, or register a new one) or a device-held key. */
type SignInMethod = "SignIn" | "Register" | "Authenticate";

/**
 * How getting in ended: `in`; `refused`, the server does not take this name with this key; `away`, the server could not
 * be reached or went meanwhile; `barred`, not for now (a ban, too many tries, signed out in another tab).
 */
type Entry = "in" | "refused" | "away" | "barred";

/** The server's answers that say this device's account is no good any more (PlayerIdentityStatus). */
const REFUSED = new Set(["WrongKey", "UnknownHandle", "HandleClaimed"]);

/** How long the page waits before it tries again to get back in while the server is away. */
const RETRY_MS = 3000;

/**
 * How long a page that was in waits before its first try. A server told to stop closes the connections before it closes
 * its port: a page back within that moment holds on to it, and it is another half a minute until it is gone. A line that
 * went while nobody saw the page, or a while ago, is rather a phone's doing: there it tries once at once before that.
 */
const FIRST_RETRY_MS = 1000;

/** The server sends a heartbeat after 15 seconds without another word: a line lost after a longer silence was dead before that. */
const SILENCE_MS = 17_000;

/** How long the server has to answer a page that is seen again: enough for a phone whose network wakes up with it. */
const ANSWER_MS = 2000;

/**
 * How long a page the server put out leaves this device's login alone. It may be a password changed in another tab: that
 * one saves the new key at the same moment, and what one tab writes takes another a moment to see.
 */
const PUT_OUT_MS = 1000;

/** The keys this device holds. They carry no server: they are the last login's, and count only where that one may be used. */
function readKeys(ns: string): Record<string, string> {
  const k = storageKeys(ns);
  const last = readJson<{ server: string }>(() => localStorage, k.last);
  return (usable(last?.server) && readJson<Record<string, string>>(() => localStorage, k.keys)) || {};
}

/** The key this device holds for a name, if any. */
function keyFor(ns: string, handle: string): string | undefined {
  const keys = readKeys(ns), typed = handle.trim();
  // A key saved before names were lower-cased sits under the typed case, and the server holds the name to it.
  return keys[typed.toLowerCase()] || keys[typed];
}

function loadSaved(ns: string): Saved | null {
  const k = storageKeys(ns);
  const session = readJson<Saved>(() => sessionStorage, k.session);
  // A seat at another server leaves its name alone, to start the sign-in form with.
  if (session) return usable(session.server) ? { ...session, server: serverFor(session.server) } : { server: serverFor(), handle: session.handle, key: "" };
  const last = readJson<{ server: string; handle: string }>(() => localStorage, k.last);
  return last ? { server: serverFor(last.server), handle: last.handle, key: keyFor(ns, last.handle) ?? "" } : null;
}

function save(ns: string, saved: Saved | null) {
  const k = storageKeys(ns);
  writeJson(() => sessionStorage, k.session, saved);
  if (!saved) return;
  // Read before the last login changes: another server's keys go with it.
  const keys = readKeys(ns);
  writeJson(() => localStorage, k.last, { server: saved.server, handle: saved.handle });
  writeJson(() => localStorage, k.keys, { ...keys, [saved.handle]: saved.key });
}

/** Whether two addresses, as typed at sign-in, name one server: capitals in the host or a slash at the end make no other. */
function sameServer(a: string, b: string) {
  const plain = (server: string) => {
    try {
      return new URL(server).href.replace(/\/$/, "");
    } catch {
      return server;
    }
  };
  return plain(a) === plain(b);
}

/**
 * Keeps the login a page has just got in with, and gives the seat it goes back to, if this tab had one there. A password typed
 * by hand is the key this device holds from here on: the room may be gone by now, and then no seat saves it.
 */
export function keepLogin(ns: string, login: Saved, saved: Saved | null, typed: boolean) {
  const seat =
    saved?.roomId && saved.reconnectToken && sameServer(saved.server, login.server) && saved.handle.toLowerCase() === login.handle
      ? { roomId: saved.roomId, reconnectToken: saved.reconnectToken }
      : null;
  if (typed || !seat) save(ns, { ...login, ...seat });
  return seat;
}

/** Takes the room off this tab's seat. The keys stay as this device has them: another tab may have changed the password. */
function leaveSeat(ns: string, { server, handle, key }: Saved, cup?: string | null) {
  writeJson(() => sessionStorage, storageKeys(ns).session, { server, handle, key: keyFor(ns, handle) ?? key, ...(cup ? { cup } : {}) });
}

/** What a page gets back in with by itself: a name, the key this device holds for it, and the way in. */
type Held = { server: string; handle: string; key: string; method: SignInMethod };

/** The account this device is signed in to; null once signed out, in whichever tab. */
function heldAccount(ns: string): Held | null {
  const account = readJson<Account>(() => localStorage, ACCOUNT_KEY);
  const key = account && usable(account.server) && keyFor(ns, account.handle);
  return key ? { server: serverFor(account.server), handle: account.handle, key, method: "SignIn" } : null;
}

/** The seat this tab had before it was reloaded; null once its name was signed out on this device. */
export function heldSeat(ns: string): Held | null {
  const saved = loadSaved(ns);
  const key = saved && keyFor(ns, saved.handle);
  if (!key) return null;
  const { server, handle } = saved;
  const account = heldAccount(ns);
  // Only a connection signed in to the account may change its password or open the admin page.
  return { server, handle, key, method: account?.handle === handle && sameServer(account.server, server) ? "SignIn" : "Authenticate" };
}

/** This device signs in to the name by itself no more. */
function forget(ns: string, handle: string) {
  const { [handle]: _gone, ...keys } = readKeys(ns);
  writeJson(() => localStorage, ACCOUNT_KEY, null);
  writeJson(() => localStorage, storageKeys(ns).keys, keys);
}

/** The server takes this login no more, so the device forgets it, unless another tab has signed in anew since. */
export function forgetRefused(ns: string, refused: Held) {
  const now = heldAccount(ns);
  if (now?.key === refused.key && now.handle === refused.handle && sameServer(now.server, refused.server)) forget(ns, refused.handle);
}

/** The server put this page out: its login is no good any more, unless a tab of this device has just changed the password. */
export async function forgetPutOut(ns: string, held: Held) {
  await new Promise((r) => setTimeout(r, PUT_OUT_MS));
  forgetRefused(ns, held);
}

/** The key of a password changed in this tab, whose room stays as it is. */
export function saveChanged(ns: string, { server, handle }: Account, key: string) {
  const saved = loadSaved(ns);
  save(ns, { server, handle, key, roomId: saved?.roomId, reconnectToken: saved?.reconnectToken });
  // Put back, for a tab put out before this answer came has taken it off, which this one may not even see yet.
  const account = readJson<Account>(() => localStorage, ACCOUNT_KEY);
  if (!account || account.handle === handle) holdAccount({ server, handle });
}

function randomKey() {
  const bytes = new Uint8Array(18);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
}

// The last room the queue paired this tab into: its setup readies with the lobby's deck (SetupScreen). `again` is the
// search that found it, when that was this page's own: closed because not both got ready, the room offers it once more.
const PAIRED_KEY = "riftbound.web.paired";
export type Search = { queue: "quick" | "ranked"; deckId: string };
const paired = () => readJson<{ roomId: string; again?: Search }>(() => sessionStorage, PAIRED_KEY);
export function isQuickRoom(roomId: string) {
  return Boolean(roomId) && paired()?.roomId === roomId;
}
// Why a room of the queue was closed before its game (#1718): it counts for nothing, and the player may search again.
const NOT_READY = "MATCHMAKING_READY_TIMEOUT";

/** On this machine a page and its server have an address each, so the player may name another server. */
export const picksServer = () => import.meta.env.DEV || ["localhost", "127.0.0.1", "[::1]"].includes(location.hostname);

/**
 * The server a page talks to: anywhere but on this machine the one it came from, whatever address this browser saved
 * before; here the one saved, or named in the page's address.
 */
function serverFor(saved?: string) {
  if (!picksServer()) return location.origin;
  return saved || new URLSearchParams(location.search).get("server") || import.meta.env.VITE_SERVER || "http://127.0.0.1:5088";
}

/** Whether what this browser saved at a server may be used here: a published page never sends its own server another's key. */
const usable = (server = "") => picksServer() || sameServer(server, location.origin);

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
  DRAFT_POOL_UNPLAYABLE: "这桌牌无法让双方都组出合法主牌，请重新建房。",
};

/** The calls that ask for a seat in a room. */
type SeatMethod = "JoinRoom" | "JoinRoomWithOptions" | "JoinTournamentMatch" | "Reconnect";

/** A seat not given: the server's code and reason, or `dropped` when the connection went before it could say. */
type SeatRefusal = { code: string; text: string; dropped: boolean };

/**
 * Why a page that was in a room is back in the lobby: its room, or its way back in, went while it was away. The lobby
 * reads the unfinished games as it opens.
 */
const ROOM_LOST: Record<string, string> = {
  // The seat is still there, but asking for it anew failed as well (takeSeatBack).
  INVALID_RECONNECT_TOKEN: "没能自动接回这局，可以在大厅的未完成对局里回去。",
  PLAYER_NOT_IN_ROOM: "你已经不在这个房间里了。",
  // An admin ended the match, or the other player went on with it in a new room (续开 deletes the old one, ADR 0008).
  MATCH_NOT_FOUND: "这局已经不在了。对方要是续开了，会出现在未完成的对局里。",
  // A match saved by another build cannot be replayed; the lobby lists it with 续开 (ADR 0008).
  RECOVERY_INCONSISTENT: "这局是旧版本的存档，接不上了，可以在大厅续开。",
  // A tournament's cannot be continued: the server settles the table, and its page, opened now, says how.
  TOURNAMENT_RECOVERY_INCONSISTENT: "这一桌接不回来了，结果看比赛页。",
};

const SIGNED_OUT = "已在别处退出登录，请重新登录。";

export const STALE_TEXT = "行动窗口已更新：局面刚刚变化，请按最新提示重新操作。";

/**
 * Seconds to wait when the server's rate limit refused a call (#1101): a Hub method over its quota fails with
 * `RATE_LIMITED:<seconds>` in the error text. Null for any other failure.
 */
export function rateLimitWait(error: unknown): number | null {
  const m = /RATE_LIMITED:(\d+)/.exec(error instanceof Error ? error.message : String(error ?? ""));
  return m ? Math.max(1, Number(m[1])) : null;
}

const tooFast = (seconds: number) => `操作太频繁，请 ${seconds} 秒后再试。`;

/** A call failed without the server: the connection is gone, or going while SignalR still calls it connected. */
const cutOff = (failure: unknown) => failure !== undefined && !String(failure).includes("on the server");

export function readableError(code: string | undefined, message: string | undefined) {
  if (message && /[\u4e00-\u9fff]/.test(message)) return message;
  return (code && ERROR_TEXT[code]) || message || "服务端拒绝了这个操作。";
}

export class GameClient {
  private connection: signalR.HubConnection | null = null;
  private listeners = new Set<() => void>();
  private signedInListeners = new Set<() => void>();
  private pingListeners = new Set<(ping: TablePing) => void>();
  /** The last invitations' endings, by id: an invitation's receipt can come after its InviteResult (#1242). */
  private endedInvites = new Map<string, InviteResult>();
  /** The last invitation this tab sent, until the server says how it ended; the screen may have let go of it by then. */
  private lastInvite: OutgoingInvite | null = null;
  /** The deck of the search now under way (state.queue). */
  private searchDeckId = "";
  private tournamentListeners = new Set<(summary: TournamentSummary) => void>();
  private key = "";
  private method: SignInMethod = "Authenticate";
  /** A typed password, held only until the key is worked out from it once the connection is up. */
  private password = "";
  /** The way back in this page is on by itself, until it is in, turned down, or the player signs in by hand. */
  private returning: object | null = null;
  /** When the server was last heard, heartbeats included. */
  private heard = 0;
  private waking: ReturnType<typeof setTimeout> | undefined;
  state: ClientState;

  /** `ns` namespaces the stored seat and keys; the player's own client uses the default "". */
  constructor(private readonly ns = "") {
    const saved = loadSaved(ns);
    this.state = {
      phase: "offline",
      server: serverFor(saved?.server),
      handle: saved?.handle || "",
      roomId: saved?.roomId || "",
      session: null,
      snapshot: null,
      prompt: null,
      log: [],
      pending: false,
      toast: null,
      chat: [],
      queue: null,
      queued: false,
      rating: null,
      online: null,
      lobbyChat: [],
      invites: [],
      outgoing: null,
      watching: null,
      spectators: null,
      admin: false,
      friends: null,
      friendRequests: NO_REQUESTS,
      conversations: {},
      tournamentMatch: null,
      connectionNote: "",
      eventBatches: [],
      plays: null,
      rewindList: null,
      history: null,
      restoring: false,
      entering: null,
      closed: null,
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

  /**
   * The log line for an event (recordLine), except an agreed undo of the last rewind (AUD-047), whose line says where
   * it restored to.
   */
  private eventText(e: GameEvent, plays: Plays) {
    if (e.kind !== "MATCH_REWOUND") return recordLine(e);
    const turn = e.payload?.turnNumber;
    return typeof turn === "number" && undidRewind(e.payload?.targetStep, plays.rewinds) ? restoredText(turn) : e.description;
  }

  /**
   * The log lines for one event batch, tagged with its game, and with its step when the server sends its position.
   * `plays` holds the game's rewinds, this batch's included.
   */
  private eventEntries(m: ServerMessage<GameEvent[]>, plays: Plays): Omit<LogEntry, "id">[] {
    const events = m.payload || [];
    const facts = logFacts(events);
    const at = m.eventPosition ? { game: m.eventPosition.gameNumber, step: m.eventPosition.step } : { game: gameOf(this.state.snapshot) };
    return events.flatMap((e, i) => {
      // A draft's 104 confirmations name no card: the log is about the game.
      if (e.kind === "DRAFT_PICKED") return [];
      const cards = revealedCards(e);
      return { tick: m.serverTick, kind: e.kind, text: this.eventText(e, plays), tone: "event" as const, ...(cards.length ? { cards } : {}), ...facts[i], ...at };
    });
  }

  /**
   * After a reload or a dropped connection, reads this seat's event batches of the current game back from the
   * server (RequestEventHistory, already hidden as this seat sees them) and fills in what the log and the plays
   * list missed. Only batches on the path the game now stands on are added to the log (pathOf, fillIn). Nothing
   * animates again: the batches never reach `eventBatches`. A page that could not be read leaves the log as it is and
   * says so; reading again goes on from there.
   */
  async fillHistory() {
    const { connection } = this;
    const { roomId, handle } = this.state;
    if (!connection || !roomId || this.ns) return;
    const kept = this.historyPages;
    const read = (this.historyPages =
      kept?.roomId === roomId && kept.handle === handle && kept.game === gameOf(this.state.snapshot)
        ? { ...kept }
        : { roomId, handle, game: null, batches: [], after: 0 });
    this.set({ history: "reading" });
    for (;;) {
      const page = await connection.invoke<EventHistoryPage>("RequestEventHistory", roomId, read.after, 100).catch(() => null);
      // Read anew meanwhile, or the player has left the room.
      if (this.historyPages !== read || this.state.roomId !== roomId) return;
      if (!page || page.error) return this.set({ history: "failed" });
      // A new game that began between two pages makes the earlier pages another game's.
      if (read.game !== null && page.gameNumber !== read.game) break;
      read.game = page.gameNumber ?? null;
      read.batches = [...read.batches, ...page.batches.filter((b) => b.eventPosition)];
      if (page.nextAfterStep == null) break;
      read.after = page.nextAfterStep;
    }
    this.historyPages = null;
    const { batches, game } = read;
    const { snapshot } = this.state;
    if (!batches.length || game === null || gameOf(snapshot) !== game) return this.set({ history: null });
    const plays = playsFromHistory(
      batches.map((b) => ({ position: b.eventPosition!, events: b.payload || [] })),
      this.state.plays,
      snapshot,
    );
    const steps = pathOf(batches).map((b) => ({ step: b.eventPosition!.step, lines: () => this.eventEntries(b, plays).map((e) => ({ ...e, id: ++seq })) }));
    this.set({ log: fillIn(this.state.log, game, steps), plays, history: null });
  }

  /**
   * The pages of the history read so far, while it is being read or after one failed. They tell what only this player
   * may know, so they are no other's, and go as the page leaves the room.
   */
  private historyPages: { roomId: string; handle: string; game: number | null; batches: ServerMessage<GameEvent[]>[]; after: number } | null = null;

  /** Counts the reads of the rewind targets: only the last one's answer is taken. */
  private rewindReads = 0;

  /**
   * Reads the steps this game can go back before, for the list to choose from and for a request to say what it asks.
   * The snapshot only tells how many there are and which is the last.
   */
  async readRewindTargets() {
    const { connection } = this;
    const { roomId } = this.state;
    const read = ++this.rewindReads;
    const list = await connection?.invoke<RewindTargetList>("RequestRewindTargets", roomId).catch(() => null);
    if (read !== this.rewindReads || connection !== this.connection || roomId !== this.state.roomId) return;
    this.set({ rewindList: list && !list.error ? list : "failed" });
  }

  /** What just happened in the game: it plays out on the table, and goes into the log and the list of plays. */
  private takeEvents(m: ServerMessage<GameEvent[]>) {
    // The room just left may still send some. One opened from here has its number by now: Joined comes first.
    if (m.playerId !== this.state.handle || !sameRoom(m.roomId, this.state.roomId)) return;
    const events = m.payload || [];
    this.set({ eventBatches: [...this.state.eventBatches, { seq: ++seq, events }].slice(-20) });
    // After a reconnect the history can bring a step before its own message comes in: it is written down once. The other
    // way round, fillHistory leaves out what is here already.
    const at = m.eventPosition;
    if (at && this.state.log.some((e) => e.game === at.gameNumber && e.step === at.step)) return;
    const plays = recordPlays(this.state.plays, events, this.state.snapshot, at?.step);
    this.set({ plays });
    this.pushLog(this.eventEntries(m, plays));
  }

  private pushLog(entries: Omit<LogEntry, "id">[]) {
    if (!entries.length) return;
    this.set({ log: [...this.state.log, ...entries.map((e) => ({ ...e, id: ++seq }))] });
  }

  /** `again`: the search this offers to make once more (SearchAgain). */
  toast(text: string, tone: "error" | "info" = "error", again?: Search) {
    this.set({ toast: { id: ++seq, text, tone, again } });
  }

  /**
   * What came back for something sent from `roomId`, said only while the page is still there: a room that is gone has
   * just given its reason (ROOM_LOST), and the answer that follows would cover it.
   */
  private toastIn(roomId: string, text: string, tone?: "error" | "info") {
    if (this.state.roomId === roomId) this.toast(text, tone);
  }

  dismissToast() {
    this.set({ toast: null });
  }

  /** A saved room means a reload mid-match: rejoin it without showing the lobby. */
  hasResumableRoom() {
    const saved = loadSaved(this.ns);
    return Boolean(saved?.handle && saved.key && saved.roomId && saved.reconnectToken);
  }

  /** Forgets the room this tab would go back to when loaded again. Its match goes on, and is opened from the lobby. */
  forgetRoom(cup?: string | null) {
    const saved = loadSaved(this.ns);
    if (saved?.roomId) leaveSeat(this.ns, saved, cup);
  }

  /** Connects the practice opponent under its name, with the key this device holds for it or a new one. */
  async connect(server: string, handle: string) {
    return (await this.open(server, handle.trim(), keyFor(this.ns, handle) || randomKey(), "Authenticate")) === "in";
  }

  /** Whether this device has the key of a name, without which `connect` cannot sit in that player's seat again. */
  holdsKey(handle: string) {
    return Boolean(keyFor(this.ns, handle));
  }

  /**
   * Signs in to the player's account, or registers it first. The key is worked out from the name and password
   * here (accountKey); the device then stays signed in until signOut.
   */
  async signIn(server: string, handle: string, password: string, register: boolean) {
    const name = handle.trim().toLowerCase();
    this.stopReturning();
    this.set({ phase: "connecting", server, handle: name, connectionNote: "" });
    // Let the busy state paint before the key derivation holds the page for a moment.
    await new Promise((r) => requestAnimationFrame(() => setTimeout(r)));
    this.password = password;
    const ok = (await this.open(server, name, "", register ? "Register" : "SignIn")) === "in";
    this.password = "";
    if (ok && !this.ns) holdAccount({ server, handle: name });
    return ok;
  }

  /** Whether this device is signed in to an account of this page's server. */
  hasAccount() {
    const account = readJson<Account>(() => localStorage, ACCOUNT_KEY);
    return Boolean(account && usable(account.server));
  }

  /** Signs in again with the account this device remembers (its key was saved at the last sign-in). */
  resumeAccount() {
    return this.comeBack(() => heldAccount(this.ns));
  }

  /** Back to the seat this tab had before it was reloaded. */
  resume() {
    return this.comeBack(() => heldSeat(this.ns));
  }

  /**
   * Gets back in with what this device holds. While the server is away it tries again every few seconds, behind a
   * sign-in page the player can use meanwhile. Every try reads the device anew: another tab may have signed out since,
   * or in with a new password.
   */
  private async comeBack(held: () => Held | null) {
    const mine = (this.returning = {});
    let entry: Entry = "away";
    for (let quiet = false; entry === "away"; quiet = true) {
      if (quiet) await new Promise((r) => setTimeout(r, RETRY_MS));
      if (this.returning !== mine) return;
      const now = held();
      if (!now) {
        this.set({ connectionNote: SIGNED_OUT });
        break;
      }
      entry = await this.open(now.server, now.handle, now.key, now.method, { quiet });
      // Only the server's word against the account ends the stay: a deploy, say, takes the server away for a moment.
      if (entry === "refused") forgetRefused(this.ns, now);
    }
    if (this.returning === mine) this.returning = null;
  }

  /** The player signs in by hand: the page no longer gets in by itself. */
  stopReturning() {
    if (!this.returning) return;
    this.returning = null;
    // The first try holds the form: it runs to its end, and is the last. A later one is dropped on its way.
    if (this.state.phase !== "offline") return;
    const connection = this.connection;
    this.connection = null;
    void connection?.stop().catch(() => undefined);
    this.set({ connectionNote: this.unreachable(this.state.server) });
  }

  private unreachable(server: string) {
    return `无法连接 ${server}，${this.returning ? "正在自动重试…" : "请确认服务端已启动。"}`;
  }

  /** Leaves the account: this device forgets its key, and the page shows the sign-in form again. */
  async signOut() {
    forget(this.ns, this.state.handle);
    await this.toSignIn();
  }

  /** Off the server and back at the sign-in form, with `note` if given. */
  private async toSignIn(note = "") {
    save(this.ns, null);
    const connection = this.connection;
    this.connection = null;
    this.key = "";
    this.historyPages = null;
    this.set({ phase: "offline", roomId: "", session: null, ...EMPTY_ROOM, connectionNote: note, ...NO_LOBBY });
    await connection?.stop().catch(() => undefined);
  }

  private silent = () => Date.now() - this.heard >= SILENCE_MS;

  /**
   * The page is seen again. Its line may have died meanwhile without the browser noticing: SignalR gives it thirty
   * seconds, and a page asleep does not count them. So the server is asked something, and a line on which nothing at all
   * comes back is given up, as SignalR does then. Silence alone proves nothing: long polling brings no heartbeats.
   */
  private wake = () => {
    clearTimeout(this.waking);
    const connection = this.connection;
    if (document.hidden || connection?.state !== signalR.HubConnectionState.Connected) return;
    const asked = Date.now();
    void connection.invoke("AmIAdmin").catch(() => undefined);
    this.waking = setTimeout(() => {
      if (connection.state !== signalR.HubConnectionState.Connected || this.heard >= asked) return;
      // Dead for sure: the first try to be back need not wait.
      this.heard = 0;
      connection["serverTimeout"]();
    }, ANSWER_MS);
  };

  /**
   * Connects with the binary MessagePack hub protocol (#689: smaller frames, same field names and command shapes);
   * a server that does not offer it gets the JSON protocol instead. A `quiet` one leaves the sign-in page as it is until
   * it is in.
   */
  private async open(server: string, handle: string, key: string, method: SignInMethod, { quiet = false, binary = true } = {}): Promise<Entry> {
    const saved = loadSaved(this.ns);
    // The server knows a player by the trimmed, lower-cased name (PlayerIdentityService.NormalizeHandle) and
    // addresses every snapshot and prompt to it, so "Alice" must play as "alice" or none of them reach this seat.
    const normalized = handle.trim().toLowerCase();
    this.key = key;
    this.method = method;
    this.watchPassword = undefined;
    this.set(quiet ? { server, handle: normalized } : { phase: "connecting", server, handle: normalized, connectionNote: "", ...NO_LOBBY });

    await this.connection?.stop().catch(() => undefined);
    // How the connection was lost last, and the tries it took to have it back: the server logs both (#1715).
    let lost = { reason: null as string | null, at: 0, hidden: false, offline: false };
    let tries = 0;
    let atOnce = false;
    const protocol: signalR.IHubProtocol = binary ? new MessagePackHubProtocol() : new signalR.JsonHubProtocol();
    const parse = protocol.parseMessages.bind(protocol);
    protocol.parseMessages = (input, logger) => {
      this.heard = Date.now();
      return parse(input, logger);
    };
    const builder = new signalR.HubConnectionBuilder()
      .withUrl(`${server.replace(/\/$/, "")}/hubs/game`)
      // For as long as it takes: a server being updated can stay away longer than any set number of tries.
      .withAutomaticReconnect({
        nextRetryDelayInMilliseconds: ({ previousRetryCount }) => {
          tries = previousRetryCount + 1;
          if (!previousRetryCount && (atOnce = document.hidden || this.silent())) return 0;
          return previousRetryCount > Number(atOnce) ? RETRY_MS : FIRST_RETRY_MS;
        },
      })
      .withHubProtocol(protocol)
      .configureLogging(signalR.LogLevel.Warning);
    const connection = builder.build();
    this.connection = connection;
    document.addEventListener("visibilitychange", this.wake);

    connection.on("Joined", (m: ServerMessage<PlayerSession>) => this.sitDown(m));
    connection.on("SpectatorFrame", (m: WatchMessage<ReplayFrame>) => this.takeWatch(m));
    connection.on("SpectatorEnded", (m: { roomId: string; watchId: string; reason: string }) => {
      const now = this.state.watching;
      if (!now) return;
      // It can overtake the join's answer, which says whether it is ours (askWatch).
      if (now.watch.watchId === null) this.set({ watching: { ...now, watch: endedEarly(now.watch, m.watchId, m.reason) } });
      else if (now.watch.watchId === m.watchId) this.watchOver(m.reason);
    });
    // Sent to the players on taking a seat, on reconnecting and when the number changes; zero included.
    connection.on("SpectatorCountChanged", (m: { roomId: string; count: number; revision: number }) => {
      const now = this.state.spectators;
      if (now && sameRoom(now.roomId, m.roomId) && m.revision <= now.revision) return;
      this.set({ spectators: m });
    });
    connection.on("Snapshot", (m: ServerMessage<Snapshot>) => {
      this.arrived("Snapshot", m);
      const { handle, roomId, snapshot } = this.state;
      if (m.playerId !== handle || !isCurrent(m.roomId, m.payload.tick, { roomId, snapshot })) return;
      const own = m.payload.openingSetup?.ownDeck;
      if (own && m.roomId) saveRegisteredDeck(m.roomId, this.state.handle, own, m.payload.series?.gameNumber);
      this.set({ snapshot: m.payload, plays: settlePlays(this.state.plays, m.payload) });
      if (this.state.tournamentMatch?.preparationDeadline) this.setTable(this.state.tournamentMatch);
      // The page stays at the finished table, but a reload does not come back to it.
      if (matchOver(m.payload)) this.forgetRoom(this.tournamentOf(m.roomId));
    });
    connection.on("Prompt", (m: ServerMessage<Prompt>) => {
      this.arrived("Prompt", m);
      if (m.playerId !== this.state.handle || !isCurrent(m.roomId, m.payload.snapshotTick, this.state)) return;
      this.set({ prompt: m.payload });
    });
    connection.on("Events", (m: ServerMessage<GameEvent[]>) => this.takeEvents(m));
    connection.on("Chat", (m: ServerMessage<ChatMessage>) => {
      const c = m.payload;
      if (m.roomId !== this.state.roomId || !c?.text) return;
      this.set({ chat: [...this.state.chat, { id: c.messageId, playerId: c.playerId, text: c.text }].slice(-200) });
    });
    connection.on("Ping", (m: ServerMessage<PingMessage>) => {
      const p = m.payload;
      if (m.roomId !== this.state.roomId || !p?.targetId) return;
      this.pingListeners.forEach((fn) => fn({ id: p.pingId, playerId: p.playerId, targetId: p.targetId }));
    });
    connection.on("Error", (m: ServerMessage<{ code: string; message: string }>) => {
      const code = m.payload?.code || "ERROR";
      const text = readableError(m.payload?.code, m.payload?.message);
      // About a seat being asked for, it goes to whoever asked (askSeat).
      const seat = this.askedFor(m.roomId);
      if (seat) {
        Object.assign(seat, { code, text });
        return;
      }
      this.pushLog([{ tick: m.serverTick, game: gameOf(this.state.snapshot), kind: code, text, tone: "error" }]);
      const inRoom = this.state.phase === "room";
      // The lobby has no log to read, so a refused room request has to say so here. One still on its way from the room
      // just left would only cover the reason for leaving it.
      if (!inRoom && !(m.roomId && sameRoom(m.roomId, this.left))) this.toast(text);
      // Only a refusal about this very room ends it; a tournament's carries no room number.
      const lost = inRoom && sameRoom(m.roomId, this.state.roomId) ? ROOM_LOST[code] : undefined;
      if (!lost) return;
      this.backToTournament();
      this.toast(lost, "info");
    });
    connection.on("Rating", (change: RatingChange) => this.set({ rating: change }));
    connection.on("Matchmaking", (m: ServerMessage<{ state: string; roomId?: string; message?: string }>) => {
      const status = m.payload;
      if (status.state === "MATCHED" && status.roomId) {
        void this.joinMatched(status.roomId);
      } else if (status.state === "QUEUED") {
        if (this.state.phase === "matchmaking") this.set({ queued: true });
      } else if (status.state === "REJECTED") {
        this.set({ phase: "lobby", queue: null, queued: false });
        this.toast(status.message || "匹配请求被拒绝");
      } else if ((status.state === "CANCELLED" || status.state === "IDLE") && this.state.phase === "matchmaking") {
        this.set({ phase: "lobby", queue: null, queued: false });
      }
    });
    connection.on("Presence", (p: { handle: string; status: string }) => this.presence(p.handle, p.status));
    connection.on("LobbyChat", (line: LobbyChatLine) => this.addLobbyChat([line]));
    connection.on("Invite", (invite: Omit<IncomingInvite, "deadline">) => {
      if (this.state.invites.some((i) => i.inviteId === invite.inviteId) || this.endedInvites.has(invite.inviteId)) return;
      const rematch = invite.rematch ?? undefined;
      this.set({ invites: [...this.state.invites, { inviteId: invite.inviteId, from: invite.from, options: invite.options, deadline: Date.now() + INVITE_LIFETIME_MS, rematch }] });
    });
    connection.on("InviteResult", (result: InviteResult) => this.inviteEnded(result));
    connection.on("FriendRequest", (m: { from: string }) => {
      const requests = this.state.friendRequests;
      if (m?.from && !requests.incoming.includes(m.from)) this.set({ friendRequests: { ...requests, incoming: [...requests.incoming, m.from] } });
    });
    // A new friend's picture, tier and status come with the list.
    connection.on("FriendAdded", () => void this.refreshFriends());
    // A friend's match opened or closed to watching (#1275): the list says which, so it is read again.
    connection.on("FriendActivityChanged", () => {
      clearTimeout(this.friendsTimer);
      this.friendsTimer = setTimeout(() => void this.refreshFriends(), 300);
    });
    // This page or another of the player's changed the privacy settings (#1260).
    connection.on("PrivacyChanged", (p: Privacy) => privacyArrived(this.state.handle, p));
    connection.on("FriendRemoved", (m: { handle: string }) => {
      const { [m.handle]: _gone, ...conversations } = this.state.conversations;
      this.set({ friends: this.state.friends?.filter((f) => f.handle !== m.handle) ?? null, conversations });
    });
    connection.on("DirectMessage", (m: DirectMessage) => this.addDirect(m));
    // Every change to any tournament goes to every account; the lobby list and an open page read what they show.
    connection.on("TournamentUpdated", (m: { tournament: TournamentSummary }) => {
      const summary = m?.tournament;
      if (!summary) return;
      this.tournamentListeners.forEach((fn) => fn(summary));
      if (summary.id === this.myTournament()) void this.checkTournament();
    });
    connection.on("TournamentMatchReady", (m: TournamentMatchReady) => {
      if (!m?.roomId) return;
      this.rememberTournament(m.tournamentId);
      this.set({ tournamentMatch: { ...m, preparationDeadline: null } });
      if (this.state.phase !== "room") this.toast(`比赛第 ${m.round} 轮已开房，对手 ${this.nameOf(m.opponent)}`, "info");
    });
    // Banned, renamed, or its key changed elsewhere: this page's key no longer signs in.
    connection.on("Kicked", (m: { reason?: string }) => {
      if (this.connection !== connection) return;
      if (this.ns) return void this.close();
      void forgetPutOut(this.ns, { server: this.state.server, handle: this.state.handle, key: this.key, method: this.method });
      void this.toSignIn(m?.reason || SIGNED_OUT);
    });
    connection.on("RoomClosed", (m: { roomId?: string; reason?: string; reasonCode?: string }) => {
      if (!m?.roomId) return;
      const here = m.roomId === this.state.roomId;
      if (here) this.leaveRoom();
      else this.set({ closed: m.roomId });
      // A player who was paired but is not in the room is told in the lobby.
      const unready = m.reasonCode === NOT_READY;
      if (!here && !(unready && this.state.phase === "lobby")) return;
      const pairing = unready ? paired() : null;
      this.toast(m.reason || "这局已经结束了。", "info", pairing?.roomId === m.roomId ? pairing.again : undefined);
    });
    connection.onreconnecting((error) => {
      lost = { reason: error?.message.slice(0, 256) || null, at: Date.now(), hidden: document.hidden, offline: navigator.onLine === false };
      this.awaited = new Set(["Snapshot", "Prompt"]);
      this.set({ connectionNote: "连接中断，正在重连…", restoring: this.state.phase === "room" && !this.matchOver() });
    });
    connection.onreconnected(async () => {
      this.heard = Date.now();
      const drop = lost;
      const took = tries;
      // A restarted server counts revisions from zero again; the count is sent anew once the seat is back.
      this.set({ connectionNote: "", spectators: null, conversations: cutShort(this.state.conversations) });
      // The search belonged to the dropped connection and ended with it. A pairing made before the drop is sent
      // again at sign-in below (#1141), so this goes first and a room found meanwhile still wins.
      if (this.state.phase === "matchmaking") {
        this.set({ phase: "lobby", queue: null, queued: false });
        this.toast("连接中断过，匹配已停止，请重新开始。", "info");
      }
      void checkForUpdate();
      // A registered account is signed in to again, not registered twice.
      if ((await this.authenticate(this.method === "Register" ? "SignIn" : this.method, true)) !== "in") return;
      void this.checkAdmin();
      // Presence and chat sent while the connection was down are gone; read both again.
      void this.refreshLobby();
      void this.checkTournament();
      this.signedInListeners.forEach((fn) => fn());
      // A watch belonged to the dropped connection: join again (a locked room checks its password again).
      const watched = this.state.watching;
      if (watched && !watched.ended) void this.rewatch(watched);
      if (this.state.phase !== "room") return;
      // Dropped as it was coming back from a reload, the page has only the token it kept.
      const token = this.state.session?.reconnectToken ?? loadSaved(this.ns)?.reconnectToken;
      if (!token || !(await this.takeSeatBack(this.state.roomId, token)) || this.ns) return;
      // Dropped again meanwhile, it is the next return that is told.
      if (lost !== drop) return;
      // Only the seat's return is told, by the player's own page and not by the computer it plays against. Nothing waits for it.
      void connection.invoke("ReportDisconnect", drop.reason, Date.now() - drop.at, drop.hidden, drop.offline, took).catch(() => undefined);
    });
    // Only the live connection reports a drop; a connection replaced or refused (name taken) keeps its own note.
    connection.onclose(() => {
      if (this.connection !== connection || this.state.phase === "offline") return;
      this.set({ connectionNote: "已与服务器断开，请刷新页面重新连接。" });
    });

    try {
      await connection.start();
      this.heard = Date.now();
    } catch {
      if (this.connection !== connection) return "away";
      if (binary) return this.open(server, handle, key, method, { quiet, binary: false });
      this.set({ phase: "offline", connectionNote: this.unreachable(server) });
      return "away";
    }
    // The player took over while this one was on its way.
    if (this.connection !== connection) return "away";
    if (this.password) {
      // A renamed account keeps the name its key was first worked out from (AccountKeySaltHandle, #1086).
      this.key = accountKey(method === "SignIn" ? await this.saltHandle(normalized) : normalized, this.password);
      this.password = "";
    }
    // Registering signs the connection in, as a sign-in does (#1147).
    const entry = await this.authenticate(method);
    if (entry !== "in") return entry;
    // Signed out in another tab while this was on its way: the page stays out, and does not put the key back.
    if (this.returning && !keyFor(this.ns, handle)) {
      this.set({ phase: "offline", connectionNote: SIGNED_OUT });
      await connection.stop();
      return "barred";
    }
    void this.checkAdmin();
    // A tab can come back from the browser's cache holding an older page than the server's.
    void checkForUpdate();
    void this.refreshLobby();
    void this.checkTournament();
    this.signedInListeners.forEach((fn) => fn());

    const seat = keepLogin(this.ns, { server, handle: normalized, key: this.key }, saved, !this.returning);
    if (seat) {
      this.set({ phase: "room", roomId: seat.roomId, connectionNote: "" });
      await this.takeSeatBack(seat.roomId, seat.reconnectToken);
    } else {
      if (saved?.cup) this.tournamentPage = saved.cup;
      // Turned down as it signed in again after a drop, the page still holds its room: another account's by now.
      this.set({ phase: "lobby", roomId: "", session: null, ...EMPTY_ROOM, connectionNote: "" });
    }
    return "in";
  }

  /** The views of the room that have not come over the present connection yet. */
  private awaited = new Set<"Snapshot" | "Prompt">();

  /**
   * One of the room's views is in. The table opens again (`restoring`) once both have come since the drop: a seat given
   * just before the next one brings none, and what the page shows then may be long out of date.
   */
  private arrived(view: "Snapshot" | "Prompt", m: ServerMessage<unknown>) {
    if (!this.state.restoring || m.playerId !== this.state.handle || !sameRoom(m.roomId, this.state.roomId)) return;
    this.awaited.delete(view);
    if (!this.awaited.size) this.set({ restoring: false });
  }

  private matchOver() {
    const { snapshot } = this.state;
    return Boolean(snapshot && matchOver(snapshot));
  }

  /** The server has given this page a seat. */
  private sitDown(m: ServerMessage<PlayerSession>) {
    const session = m.payload;
    // It counts whatever was put down to the ask before: the refusal of another action can come in between.
    const seat = this.askedFor(m.roomId) ?? this.asked.find((s) => !s.given && sameRoom(s.roomId, m.roomId));
    if (seat) seat.given = true;
    // The player left while it was on its way, and the server has the leaving right behind it.
    if (seat?.withdrawn) return;
    // Taking a seat (an accepted invitation) ends a watch.
    if (this.state.watching) this.endWatch(false);
    // The rewind targets read before the connection dropped may be out of date; whoever shows them reads them again.
    this.set({ ...enterRoom(m.roomId, this.state), session, rewindList: null, phase: "room", queue: null, queued: false, entering: null });
    // At a table there is no search to make again.
    if (this.state.toast?.again) this.dismissToast();
    const { server, handle } = this.state;
    save(this.ns, { server, handle, key: this.key, roomId: m.roomId, reconnectToken: session.reconnectToken });
    keepFor(SEATED_KEY, this.owner(), m.roomId);
  }

  private async authenticate(method: SignInMethod, reconnecting = false): Promise<Entry> {
    const connection = this.connection!;
    let status: string;
    try {
      const result = await connection.invoke<{ authenticated: boolean; status: string; banReason?: string | null; retryAfterSeconds?: number | null }>(
        method,
        this.state.handle,
        this.key,
      );
      if (this.connection !== connection) return "away";
      if (result.authenticated) return "in";
      status = result.status;
      // Wrong passwords, typed by anyone anywhere, lock an account's sign-in for a quarter of an hour. The key this
      // device holds is no guess and the match goes on meanwhile, so the seat is taken back without signing in.
      if (status === "RATE_LIMITED" && method === "SignIn" && (this.returning || reconnecting) && (this.state.phase === "room" || this.hasResumableRoom()))
        return this.authenticate("Authenticate", reconnecting);
      if (status === "Banned") status = `Banned:${result.banReason ?? ""}`;
      if (status === "RATE_LIMITED") status = `RATE_LIMITED:${result.retryAfterSeconds ?? 60}`;
    } catch (error) {
      // Dropped once more: SignalR reconnects again, and that signs in. Or the player took over.
      if ((reconnecting && cutOff(error)) || this.connection !== connection) return "away";
      status = cutOff(error) ? "CutOff" : error instanceof Error ? error.message : "";
    }
    // Too many sign-in failures or registrations from here, or too many calls on this connection (#1101).
    const wait = rateLimitWait(status);
    if (wait !== null) {
      const minutes = Math.ceil(wait / 60);
      const text =
        status.startsWith("RATE_LIMITED:") && method === "Register"
          ? `这里注册的账号太多了，请 ${minutes} 分钟后再试。`
          : status.startsWith("RATE_LIMITED:") && method === "SignIn"
            ? `密码错误次数太多，请 ${minutes} 分钟后再试。`
            : tooFast(wait);
      this.set({ phase: "offline", connectionNote: text });
      await connection.stop();
      return "barred";
    }
    // Statuses from GameHub.Register / SignIn / Authenticate (PlayerIdentityStatus).
    const why: Record<string, string> = {
      HandleClaimed: method === "Register" ? "这个名字已经有人注册了。换一个，或者直接登录。" : "这个名字已被其他玩家使用，请换一个。",
      UnknownHandle: "没有这个账号，先注册一个吧。",
      // A key kept from before was right then.
      WrongKey: this.returning || reconnecting ? "密码已修改，请重新登录。" : "密码不对。",
      InvalidHandle: "玩家名要 1～24 个字，不能有 : | # , / 这些符号。",
      CutOff: `登录时连接断了，${this.returning ? "正在自动重试…" : "请再试一次。"}`,
    };
    const banned = status.startsWith("Banned:") ? `这个账号已被封禁${status.slice(7) ? `：${status.slice(7)}` : "。"}` : null;
    this.set({ phase: "offline", connectionNote: banned ?? why[status] ?? `登录没有成功（${status || "未知原因"}）` });
    await connection.stop();
    return status === "CutOff" ? "away" : REFUSED.has(status) ? "refused" : "barred";
  }

  /**
   * What a room number opens, before joining it: its type and free seats (#1225). Null when there is no such room
   * or the server refused; the server's Error message says why and shows as a toast.
   */
  async previewRoom(roomId: string) {
    if (sameRoom(roomId, this.left)) this.left = "";
    try {
      return (await this.connection?.invoke<RoomRow | null>("PreviewRoom", roomId)) ?? null;
    } catch (error) {
      const wait = rateLimitWait(error);
      this.toast(wait !== null ? tooFast(wait) : "没能查到这个房间，请稍后再试。");
      return null;
    }
  }

  /** The seats being asked for: whether the server knows, and has given one, or else what it said against it. */
  private asked: { roomId: string; method: SeatMethod; sent: boolean; given: boolean; withdrawn: boolean; code: string; text: string }[] = [];

  /**
   * The ask that an answer about this room belongs to: the server answers one after another, and says once for each
   * whether there is a seat. A tournament's refusal carries no room number.
   */
  private askedFor(roomId: string) {
    return this.asked.find((s) => !s.given && !s.code && (roomId ? sameRoom(s.roomId, roomId) : s.method === "JoinTournamentMatch"));
  }

  /** The last seat asked for: done once its answer is in. */
  private seatAsked: Promise<unknown> = Promise.resolve();

  /**
   * Asks for a seat in a room; null once this page has it, or when the player left meanwhile. The server gives one with
   * `Joined` before the call ends, so a call that ends without it gave none: the page has not moved, and whoever asked
   * says why and what comes of it.
   */
  private askSeat(roomId: string, method: SeatMethod, ...args: unknown[]): Promise<SeatRefusal | null> {
    const asked = this.callForSeat(roomId, method, args);
    this.seatAsked = asked;
    return asked;
  }

  private async callForSeat(roomId: string, method: SeatMethod, args: unknown[]): Promise<SeatRefusal | null> {
    // Nobody who is watching gets a seat, so the watch ends on the server first, one still being asked for too, and one
    // asked for in the meantime. Its board stays on this page until the seat is given; without one the watch goes on.
    const seat = { roomId, method, sent: false, given: false, withdrawn: false, code: "", text: "" };
    this.asked.push(seat);
    // One with no board yet is given up at once: it would open over the lobby just as the player leaves it.
    if (this.state.watching && !this.state.watching.watch.frame) this.endWatch(false);
    let asked;
    do await (asked = this.watchAsked);
    while (asked !== this.watchAsked && !seat.withdrawn);
    // Called off while it waited.
    if (seat.withdrawn) {
      this.asked = this.asked.filter((s) => s !== seat);
      return null;
    }
    const watched = this.state.watching;
    this.leaveWatch();
    seat.sent = true;
    let failure: unknown;
    await this.connection?.invoke(method, ...args).catch((error) => (failure = error));
    this.asked = this.asked.filter((s) => s !== seat);
    if (seat.given || seat.withdrawn) return null;
    const dropped = cutOff(failure);
    if (watched && !watched.ended && !dropped && this.state.watching?.roomId === watched.roomId) void this.rewatch(watched);
    const wait = rateLimitWait(failure);
    return { code: seat.code, text: seat.text || (wait !== null ? tooFast(wait) : "没能进入房间，请稍后再试。"), dropped };
  }

  /**
   * Takes a seat in a room, or back the one this player has. A locked room (#1262) needs its password, which goes in
   * this call only and is kept nowhere; a refusal of it is returned, so the lobby can ask again. Any other reason shows
   * as a toast.
   */
  async joinRoom(roomId: string, password?: string): Promise<PasswordRefusal | null> {
    const { handle, entering } = this.state;
    if (entering?.roomId !== roomId) this.cancelEntry();
    const refusal = await (password === undefined
      ? this.askSeat(roomId, "JoinRoom", roomId, handle, null)
      : this.askSeat(roomId, "JoinRoomWithOptions", roomId, handle, { password }));
    if (refusal?.code.startsWith("ROOM_PASSWORD_")) return refusal.code as PasswordRefusal;
    if (refusal) this.toast(refusal.text);
    else if (this.at(roomId)) this.catchUp();
    return null;
  }

  /** Whether this page is at that room's table, with a game on it. */
  private at(roomId: string) {
    const { phase, snapshot } = this.state;
    return phase === "room" && sameRoom(this.state.roomId, roomId) && snapshot !== null && (snapshot.timing.roomStatus === "IN_PROGRESS" || gameOver(snapshot));
  }

  /** The room last left. What is still refused about it is kept quiet until the player looks its number up again. */
  private left = "";

  /**
   * Takes the seat a search has found; either way that search is over. While the match is on and this seat has not been
   * taken yet, the server sends the pairing again at the next sign-in: a dropped connection makes one by itself,
   * otherwise the player has to. When the server has said why there is no seat, that is what the player reads.
   */
  private async joinMatched(roomId: string) {
    // The same pairing is sent again at a sign-in, when the page searches no more. One it did not search for itself may
    // come from another page of the account, whose queue and deck it does not know.
    if (paired()?.roomId !== roomId) {
      const { phase, queue } = this.state;
      const again = phase === "matchmaking" && queue ? { queue, deckId: this.searchDeckId } : undefined;
      writeJson(() => sessionStorage, PAIRED_KEY, { roomId, again });
    }
    const refusal = await this.askSeat(roomId, "JoinRoom", roomId, this.state.handle, null);
    if (!refusal || this.state.phase === "room") return;
    if (this.state.phase === "matchmaking") this.set({ phase: "lobby", queue: null, queued: false });
    if (!refusal.dropped) this.toast(refusal.code ? refusal.text : "已经配到对手，但没能进去。请刷新页面重试。");
  }

  /**
   * What this page has not seen of the game it sits down at. The server has to play a finished match through again to
   * tell its record, and holds up whatever this page asks for next: that is read when the player wants it.
   */
  private catchUp() {
    // Dropped once more: this waits for the seat as well.
    if (this.state.restoring) return;
    if (this.matchOver()) this.set({ history: "unread" });
    else void this.fillHistory();
  }

  /**
   * Takes this page's seat back after a reload or a drop. Without it the page leaves the room and says why; but at the
   * result of a finished match, where the seat only brings the chat and a rematch, it stays and says nothing.
   * True once the page sits there again.
   */
  private async takeSeatBack(roomId: string, token: string): Promise<boolean> {
    const here = () => this.state.phase === "room" && sameRoom(this.state.roomId, roomId);
    // A rematch accepted just now, or a pairing sent again at sign-in, has asked for its seat already: this one is
    // taken back only where that comes to nothing.
    await this.seatAsked;
    if (!here()) return false;
    const over = this.matchOver();
    let refusal = await this.askSeat(roomId, "Reconnect", roomId, this.state.handle, token);
    // A player who left meanwhile knows.
    if (!here()) return false;
    const stale = refusal?.code === "INVALID_RECONNECT_TOKEN";
    const cup = stale ? this.tournamentOf(roomId) : null;
    let dropped = false;
    const detail = cup ? await this.connection?.invoke<TournamentDetail | null>("GetTournament", cup).catch((error) => ((dropped = cutOff(error)), null)) : null;
    // With the connection gone meanwhile, the page stays as well: all this is asked again once it is back.
    if (!here() || dropped) return false;
    // Lost for being away too long, a tournament's table cannot be entered any more.
    const table = detail?.myMatch?.roomId === roomId ? detail.myMatch : null;
    if (stale && (table || !cup) && ownedBy(SEATED_KEY, this.owner()) === roomId) {
      // Another page of this account was back first and has the new token, or the answer with it got lost. The seat is
      // still the account's, so it is asked for once without one: this page then gets the token the other one has. Not
      // if the account has gone elsewhere since: a seat here ends its search, and closes a room where it waits for someone.
      refusal = await (table ? this.askTable(table) : this.askSeat(roomId, "JoinRoom", roomId, this.state.handle, null));
      if (!here()) return false;
    }
    // Nothing happened since the result.
    if (over) return !refusal;
    if (!refusal) {
      this.catchUp();
      return true;
    }
    // Dropped once more, it is asked for again as soon as the connection is back.
    if (refusal.dropped) return false;
    // The unfinished games leave out a tournament's: the way back into one is on its own page, which opens now.
    this.backToTournament();
    const cupText = detail && !table ? "这一桌已经判完了，结果看比赛页。" : "没能自动接回这局，点「回到对局」就能回去。";
    this.toast(cup ? cupText : ROOM_LOST[refusal.code] ?? (stale ? ROOM_LOST.INVALID_RECONNECT_TOKEN : refusal.text), "info");
    return false;
  }

  /**
   * A constructed room; `bestOf` 3 plays a best-of-three with one registered deck (tournament 401.3). A practice
   * room is marked as one, so the record says 人机练习 rather than a friend game (#1144).
   */
  createRoom(openingRule?: string, bestOf: 1 | 3 = 1, practice = false, lock?: RoomLock) {
    const locked = lockOptions(lock);
    return openingRule || bestOf === 3 || practice || Object.keys(locked).length
      ? this.openRoom("CreatePublicMatchWithOptions", {
          format: "constructed",
          openingRule: openingRule ?? "STANDARD",
          ...(bestOf === 3 ? { bestOf } : {}),
          ...(practice ? { practice } : {}),
          ...locked,
        })
      : this.openRoom("CreatePublicMatch");
  }

  /** Opens a room and gives its number; null when there is none, or none was heard of, which the page says. */
  private async openRoom(method: "CreatePublicMatch" | "CreatePublicMatchWithOptions", ...options: object[]) {
    this.cancelEntry();
    try {
      const result = await this.connection?.invoke<{ match: { roomId: string } } | null>(method, this.state.handle, ...options);
      return result?.match.roomId ?? null;
    } catch (error) {
      const wait = rateLimitWait(error);
      const text = cutOff(error) ? "连接断了，没等到建房结果。连上后先看看房间列表里有没有你的房间。" : "房间没有建成，请稍后再试。";
      this.toast(wait !== null ? tooFast(wait) : text);
      return null;
    }
  }

  /**
   * A sealed room or a two-player draft with these packs. `reuseFrom` opens the same pools as that earlier room, each
   * player getting their own back (ADR 0009, dev only).
   */
  createSealedRoom(terms: SealedTerms, lock?: RoomLock, reuseFrom?: string) {
    return this.openRoom("CreatePublicMatchWithOptions", {
      ...terms,
      ...(reuseFrom ? { reuseSealedPoolsFromRoomId: reuseFrom } : {}),
      ...lockOptions(lock),
    });
  }

  private devHeaders() {
    return { Authorization: `Bearer ${this.key}`, "Content-Type": "application/json" };
  }

  /**
   * This player's unfinished matches (ADR 0008): empty when the server keeps no saves (404 without the feature, 503
   * PERSISTENCE_UNAVAILABLE without a database), null when the list could not be read, so the lobby can offer a retry.
   */
  async listUnfinished(): Promise<UnfinishedMatch[] | null> {
    try {
      const url = `${this.state.server.replace(/\/$/, "")}/dev/players/${encodeURIComponent(this.state.handle)}/unfinished-matches`;
      const response = await fetch(url, { headers: this.devHeaders() });
      if (response.ok) return (await response.json()) as UnfinishedMatch[];
      if (response.status === 404) return [];
      const body: { errorCode?: string } = await response.json().catch(() => ({}));
      return response.status === 503 && body.errorCode === "PERSISTENCE_UNAVAILABLE" ? [] : null;
    } catch {
      return null;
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
   * Goes back to an unfinished game from the lobby: into its room, or on with it in a new one (`anew`, 续开). A long one
   * can take the server a while, so the player may think better of it or turn to something else meanwhile (cancelEntry).
   */
  async enterUnfinished(roomId: string, anew: boolean) {
    const entry = { roomId };
    this.set({ entering: entry });
    const wanted = () => this.state.entering === entry;
    await (anew ? this.resumeMatch(roomId, wanted) : this.joinRoom(roomId));
    if (wanted()) this.set({ entering: null });
  }

  /**
   * The player no longer waits to go back to an unfinished game: a seat still on its way is given up as it comes.
   * Only this connection goes: LeaveRoom would close a room where this account waits alone, under another of its pages too.
   */
  cancelEntry() {
    if (!this.state.entering) return;
    this.set({ entering: null });
    for (const seat of this.asked) seat.withdrawn = true;
    if (this.asked.some((seat) => seat.sent)) void this.connection?.invoke("LeaveRoomConnection").catch(() => undefined);
  }

  /**
   * Opens a new room from an unfinished match's last snapshot, then sits this player in it (ADR 0008), if still
   * `wanted`: the new room is in the unfinished list by then, the other player's as well.
   */
  private async resumeMatch(roomId: string, wanted: () => boolean) {
    let body: { roomId?: string; playerSession?: PlayerSession; message?: string } = {};
    try {
      const response = await fetch(`${this.state.server.replace(/\/$/, "")}/dev/matches/${encodeURIComponent(roomId)}/resume`, {
        method: "POST",
        headers: this.devHeaders(),
        body: JSON.stringify({ playerId: this.state.handle }),
      });
      body = await response.json().catch(() => ({}));
      if (!response.ok || !body.roomId || !body.playerSession) {
        if (wanted()) this.toast(body.message || "续开失败");
        return;
      }
      movePracticeSetup(roomId, body.roomId);
    } catch {
      if (wanted()) this.toast("续开失败：连不上服务器");
      return;
    }
    if (!wanted()) return;
    const refusal = await this.askSeat(body.roomId, "Reconnect", body.roomId, this.state.handle, body.playerSession.reconnectToken);
    if (refusal) this.toast(refusal.text);
    else if (this.at(body.roomId)) this.catchUp();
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
      } catch (error) {
        // A refusal for speed is not an older server without this method: keep using it.
        if (this.quoteWithTaps || rateLimitWait(error) !== null) return { quote: null, added: [] };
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

  /** The sets the server currently opens for sealed (empty when it opens none); null when they could not be read. */
  async listSealedSets(): Promise<SealedSet[] | null> {
    try {
      const response = await fetch(`${this.state.server.replace(/\/$/, "")}/sealed/sets`);
      return response.ok ? ((await response.json()) as SealedSet[]) : null;
    } catch {
      return null;
    }
  }

  /** Runs after every successful sign-in, including the one after a reconnect. */
  /** Runs `fn` after each sign-in, reconnecting included; the result stops that. */
  onSignedIn(fn: () => void) {
    this.signedInListeners.add(fn);
    return () => void this.signedInListeners.delete(fn);
  }

  /** Who the decks on this connection belong to: the account and its server. */
  deckOwner() {
    return this.connection && this.state.handle ? `${this.state.handle}@${this.state.server.replace(/\/$/, "")}` : null;
  }

  /** The account's stored decks (#1096); a connection without an account answers with ACCOUNT_REQUIRED. Null when the call fails. */
  listMyDecks() {
    return this.connection?.invoke<AccountDecks>("ListMyDecks").catch(() => null) ?? Promise.resolve(null);
  }

  saveAccountDecks(decks: AccountDeck[]) {
    return this.connection?.invoke<SaveDecksResult>("SaveDecks", decks).catch(() => null) ?? Promise.resolve(null);
  }

  /** Publishes an account-stored deck to the plaza (#1107); a retry with the same `clientId` returns the same publication. */
  publishDeck(clientId: string, deckId: string, title: string, description: string) {
    if (!this.connection) return Promise.resolve(null);
    return this.connection
      .invoke<{ accepted: boolean; publication?: { id: string } | null; errorCode?: string | null; message?: string | null }>("PublishDeck", clientId, deckId, title, description)
      .catch(() => null);
  }

  deleteAccountDeck(id: string) {
    return this.connection?.invoke<{ accepted: boolean; errorCode?: string | null }>("DeleteDeck", id).catch(() => null) ?? Promise.resolve(null);
  }

  /** Takes a published deck off the plaza (#1107); only its author or an admin may. */
  withdrawDeck(publishedId: string) {
    return this.connection?.invoke<{ accepted: boolean; message?: string | null }>("WithdrawDeck", publishedId).catch(() => null) ?? Promise.resolve(null);
  }

  /** Calls a tournament method; a refusal comes as an Error event, which the lobby shows, and the call gives null. */
  private tournamentCall<T>(method: string, ...args: unknown[]): Promise<T | null> {
    return this.connection?.invoke<T | null>(method, ...args).catch(() => null) ?? Promise.resolve(null);
  }

  /** Tournaments newest first, 20 at a time; `status` is Registration, Running or Finished, or every one when absent. */
  listTournaments(status?: string, cursor?: string | null) {
    return this.tournamentCall<TournamentList>("ListTournaments", status ?? null, cursor ?? null);
  }

  /**
   * What the lobby shows: every tournament taking entries or under way, newest first, then the `finished` latest that
   * are over. The next page is asked for at once, as the server knows a cursor only while its tournament keeps its
   * status. Null when any of it could not be read: the lobby then keeps the list it has until the next notice.
   */
  async lobbyTournaments(finished: number): Promise<TournamentSummary[] | null> {
    const every = async (status: string) => {
      const all: TournamentSummary[] = [];
      for (let cursor: string | null | undefined; ; ) {
        const page = await this.listTournaments(status, cursor);
        if (!page) return null;
        all.push(...page.tournaments);
        if (!page.hasMore || !page.nextCursor) return all;
        cursor = page.nextCursor;
      }
    };
    const [open, running, over] = await Promise.all([every("Registration"), every("Running"), this.listTournaments("Finished")]);
    if (!open || !running || !over) return null;
    // One that starts or ends between two of the reads is in both; the later status counts.
    const live = new Map([...open, ...running].map((t) => [t.id, t]));
    for (const { id } of over.tournaments) live.delete(id);
    return [...[...live.values()].sort((a, b) => b.createdAt.localeCompare(a.createdAt)), ...over.tournaments.slice(0, finished)];
  }

  async getTournament(id: string) {
    const detail = await this.tournamentCall<TournamentDetail>("GetTournament", id);
    const mine = detail?.myMatch;
    if (!mine) return detail;
    const pair = detail.pairings.find((p) => p.round === mine.round && p.table === mine.table);
    return { ...detail, myMatch: { ...mine, entered: pair?.firstPlayer === this.state.handle ? pair.firstEntered : pair?.secondEntered } };
  }

  createTournament(title: string, format: string, gameFormat: string, capacity: number, allowSpectators: boolean) {
    return this.tournamentCall<TournamentSummary>("CreateTournament", { title, format, gameFormat, capacity, allowSpectators });
  }

  /** Enters with a deck the account stores; the server keeps a copy of it for the whole tournament. */
  async registerTournament(id: string, deckId: string) {
    const summary = await this.tournamentCall<TournamentSummary>("RegisterTournament", id, deckId);
    if (summary) this.rememberTournament(id);
    return summary;
  }

  async withdrawTournament(id: string) {
    const summary = await this.tournamentCall<TournamentSummary>("WithdrawTournament", id);
    if (summary && this.myTournament() === id) {
      this.rememberTournament(null);
      this.set({ tournamentMatch: null });
    }
    return summary;
  }

  startTournament(id: string) {
    return this.tournamentCall<TournamentSummary>("StartTournament", id);
  }

  /** Calls off a tournament still taking entries; only its organizer may, and only where the detail says canCancel. */
  async cancelTournament(id: string) {
    const summary = await this.tournamentCall<TournamentSummary>("CancelTournament", id);
    if (summary && this.myTournament() === id) this.rememberTournament(null);
    return summary;
  }

  /**
   * Takes this player's seat in their tournament room; the server sends Joined and the room's views as for any room.
   * Without a seat, the code that says why comes back.
   */
  async joinTournamentMatch(target: TournamentMatchTarget) {
    const { tournamentId, roomId } = target;
    this.cancelEntry();
    const refusal = await this.askTable(target);
    if (refusal) {
      this.toast(refusal.text);
      // The table may have been settled since it was called: then the way in goes.
      void this.checkTournament();
      return refusal.code;
    }
    const rooms = readJson<Record<string, string>>(() => sessionStorage, TOURNAMENT_ROOMS_KEY) ?? {};
    writeJson(() => sessionStorage, TOURNAMENT_ROOMS_KEY, { ...rooms, [roomId]: tournamentId });
    if (this.at(roomId)) this.catchUp();
    return null;
  }

  private askTable({ tournamentId, round, table, attempt, roomId }: TournamentMatchTarget) {
    return this.askSeat(roomId, "JoinTournamentMatch", { tournamentId, round, table, attempt, roomId });
  }

  /** The tournament a room of this tab belongs to, when it was entered as a tournament table. */
  tournamentOf(roomId: string): string | null {
    return readJson<Record<string, string>>(() => sessionStorage, TOURNAMENT_ROOMS_KEY)?.[roomId] ?? null;
  }

  private tournamentPage: string | null = null;

  /** Leaves the room for its tournament's page if it has one (the lobby opens it as it mounts). */
  backToTournament() {
    this.tournamentPage = this.tournamentOf(this.state.roomId);
    this.leaveRoom();
  }

  /** The tournament page the lobby should open, once; `take` clears it. */
  pendingTournamentPage(take = false) {
    const id = this.tournamentPage;
    if (take) this.tournamentPage = null;
    return id;
  }

  /** Subscribes to TournamentUpdated; returns the unsubscribe. */
  onTournament(fn: (summary: TournamentSummary) => void) {
    this.tournamentListeners.add(fn);
    return () => void this.tournamentListeners.delete(fn);
  }

  private owner() {
    return this.state.handle ? `${this.state.handle}@${this.state.server.replace(/\/$/, "")}` : "";
  }

  /** The tournament this account last registered for or was paired in, on this device. */
  myTournament(): string | null {
    return ownedBy(TOURNAMENT_KEY, this.owner());
  }

  private rememberTournament(id: string | null) {
    keepFor(TOURNAMENT_KEY, this.owner(), id);
  }

  /** Reads this account's tournament again: the room to enter now, if any; a finished or left tournament is forgotten. */
  async checkTournament() {
    const id = this.myTournament();
    if (!id || this.ns) return;
    const detail = await this.getTournament(id);
    if (!detail) return;
    if (detail.tournament.status === "Finished" || /^cancel/i.test(detail.tournament.status) || !detail.isRegistered) this.rememberTournament(null);
    this.setTable(detail.myMatch ?? null);
  }

  /** The table to enter now. The server leaves the time to get ready standing through the game it was for: once that is on, it goes. */
  private setTable(table: TournamentMatchTarget | null) {
    this.set({ tournamentMatch: table && this.at(table.roomId) ? { ...table, preparationDeadline: null } : table });
  }

  /**
   * A page of the rooms players opened (#1266), this account's own included; null when the server refused (its Error
   * says why) or could not be asked. The next page passes back `nextCursor` with the same query.
   */
  async listRooms(query: RoomQuery = {}): Promise<RoomPage | null> {
    return (await this.connection?.invoke<RoomPage | null>("ListPublicMatchesWithOptions", query).catch(() => null)) ?? null;
  }

  quickMatch(deck: PreconstructedDeck) {
    return this.enqueue("quick", deck);
  }

  /** Joins the ranked queue (#1076): the server pairs ratings close to each other first, then anyone after 30 s. */
  rankedMatch(deck: PreconstructedDeck) {
    return this.enqueue("ranked", deck);
  }

  /**
   * Queues with the deck chosen in the lobby (#1096): the server checks it on entry and seats the matched room with
   * it, so the room only asks to ready. A refusal arrives as an Error event, which already says why.
   */
  private async enqueue(queue: "quick" | "ranked", deck: PreconstructedDeck) {
    this.cancelEntry();
    keepFor(SEATED_KEY, this.owner(), null);
    this.searchDeckId = deck.id;
    this.set({ phase: "matchmaking", queue, queued: false });
    let refused: number | null = null;
    const status = await this.connection!
      .invoke<{ state: string }>(queue === "ranked" ? "EnqueueRankedMatchmaking" : "EnqueueMatchmaking", this.state.handle, {
        legendCardNo: deck.legendCardNo,
        championCardNo: deck.championCardNo,
        mainDeck: deck.mainDeck,
        runeDeck: deck.runeDeck,
        battlefields: deck.battlefields,
        ...(deck.additionalLegendCardNos?.length ? { additionalLegendCardNos: deck.additionalLegendCardNos } : {}),
        ...(deck.sideboard?.length ? { sideboard: deck.sideboard } : {}),
      })
      .catch((error) => {
        refused = rateLimitWait(error);
        return null;
      });
    const searching = this.state.phase === "matchmaking" && this.state.queue === queue;
    if (status?.state === "QUEUED" && searching) this.set({ queued: true });
    if (status?.state === "REJECTED" || !status) {
      if (searching) this.set({ phase: "lobby", queue: null, queued: false });
      if (!status) this.toast(refused !== null ? tooFast(refused) : "没能开始匹配，请稍后再试。");
    }
  }

  /**
   * The lobby comes back only when the server says the search is over. If a pairing won the race, its MATCHED
   * notice takes the player into the room instead; a cancel that did not get through says so and keeps searching.
   */
  async cancelMatch() {
    const status = await this.connection!
      .invoke<{ state: string }>(this.state.queue === "ranked" ? "CancelRankedMatchmaking" : "CancelMatchmaking", this.state.handle)
      .catch(() => null);
    if (status?.state === "CANCELLED" || status?.state === "IDLE") {
      if (this.state.phase === "matchmaking") this.set({ phase: "lobby", queue: null, queued: false });
    } else if (status?.state !== "MATCHED") this.toast("取消没有成功，请再点一次。");
  }

  /** Sets the account's avatar to a legend print, or back to the name's first letter; the account key is the proof. */
  async setAvatar(cardNo: string | null) {
    const response = await fetch(`${this.state.server.replace(/\/$/, "")}/players/${encodeURIComponent(this.state.handle)}/avatar`, {
      method: "PUT",
      headers: { "Content-Type": "application/json", Authorization: `Bearer ${this.key}` },
      body: JSON.stringify({ cardNo }),
    }).catch(() => null);
    if (!response?.ok) this.toast(response?.status === 401 ? "登录已失效，请重新登录后再换头像。" : "头像没有换成，请稍后再试。");
    return Boolean(response?.ok);
  }

  /** Sets this account's nickname (#1259); the server trims it. Answers the saved name, or why it was refused. */
  async setDisplayName(displayName: string): Promise<{ displayName: string } | { error: string }> {
    const response = await fetch(`${this.state.server.replace(/\/$/, "")}/players/${encodeURIComponent(this.state.handle)}/display-name`, {
      method: "PUT",
      headers: { "Content-Type": "application/json", Authorization: `Bearer ${this.key}` },
      body: JSON.stringify({ displayName }),
    }).catch(() => null);
    if (response?.ok) return { displayName: ((await response.json()) as { displayName: string }).displayName };
    if (response?.status === 401) return { error: "登录已失效，请重新登录后再改。" };
    if (response?.status === 409) return { error: "这个名字已被占用。" };
    if (response?.status === 400) return { error: "昵称要 1～16 个字，不能换行。" };
    return { error: "昵称没有改成，请稍后再试。" };
  }

  /**
   * A read that needs the viewer's proof (history and replays, #1268): the handle and key go in headers, never in
   * the address. Null when the server could not be reached.
   */
  readSigned(path: string) {
    return fetch(`${this.state.server.replace(/\/$/, "")}${path}`, {
      headers: { "X-Player-Handle": encodeURIComponent(this.state.handle), Authorization: `Bearer ${this.key}` },
    }).catch(() => null);
  }

  /** Reads this account's privacy settings (#1260) into the shared copy; false when they could not be read. */
  async readPrivacy() {
    const handle = this.state.handle;
    const answered = askPrivacy(handle);
    const response = await fetch(`${this.state.server.replace(/\/$/, "")}/players/${encodeURIComponent(handle)}/privacy`, {
      headers: { Authorization: `Bearer ${this.key}` },
    }).catch(() => null);
    if (!response?.ok) return false;
    answered((await response.json()) as Privacy);
    return true;
  }

  /** Changes the given privacy settings; the server answers with all three, which become the shared copy. */
  async setPrivacy(change: Partial<Privacy>) {
    const handle = this.state.handle;
    const answered = askPrivacy(handle);
    const response = await fetch(`${this.state.server.replace(/\/$/, "")}/players/${encodeURIComponent(handle)}/privacy`, {
      method: "PUT",
      headers: { "Content-Type": "application/json", Authorization: `Bearer ${this.key}` },
      body: JSON.stringify(change),
    }).catch(() => null);
    if (!response?.ok) {
      this.toast(response?.status === 401 ? "登录已失效，请重新登录后再改。" : "隐私设置没有改成，请稍后再试。");
      return false;
    }
    answered((await response.json()) as Privacy);
    return true;
  }

  /**
   * Reads who is online and the lobby chat (#1083). A connection without an account, or a server without the
   * lobby, leaves `online` null, and the lobby then shows neither.
   */
  async refreshLobby() {
    const connection = this.connection;
    // Only the player's own client shows the lobby; the practice opponent has no account.
    if (!connection || this.ns) return;
    const [list, chat] = await Promise.all([
      connection.invoke<{ players: OnlinePlayer[]; errorCode?: string | null }>("ListOnlinePlayers").catch(() => null),
      connection.invoke<{ messages: LobbyChatLine[]; errorCode?: string | null }>("GetLobbyChat").catch(() => null),
    ]);
    if (this.connection !== connection) return;
    this.set({ online: list && !list.errorCode ? list.players : null });
    if (list?.players) this.noteNames(list.players);
    if (chat && !chat.errorCode) this.addLobbyChat(chat.messages);
    await this.refreshFriends();
  }

  /** Reads this account's friends and the requests not yet answered (#1091); a server without them leaves `friends` null. */
  async refreshFriends() {
    const connection = this.connection;
    if (!connection || this.ns) return;
    const [list, requests] = await Promise.all([
      connection.invoke<{ friends: Friend[]; errorCode?: string | null }>("ListFriends").catch(() => null),
      connection
        .invoke<{ incoming: { handle: string }[]; outgoing: { handle: string }[]; errorCode?: string | null }>("ListFriendRequests")
        .catch(() => null),
    ]);
    if (this.connection !== connection) return;
    if (list?.friends) this.noteNames(list.friends);
    this.set({
      friends: list && !list.errorCode ? list.friends : null,
      friendRequests:
        requests && !requests.errorCode ? { incoming: requests.incoming.map((r) => r.handle), outgoing: requests.outgoing.map((r) => r.handle) } : NO_REQUESTS,
    });
  }

  /** Asks to be friends; if they had already asked, the two become friends at once. */
  async requestFriend(handle: string) {
    const receipt = await this.friendCall("RequestFriend", handle);
    if (receipt) await this.refreshFriends();
  }

  async respondFriend(handle: string, accept: boolean) {
    const requests = this.state.friendRequests;
    this.set({ friendRequests: { ...requests, incoming: requests.incoming.filter((h) => h !== handle) } });
    await this.friendCall("RespondFriend", handle, accept);
  }

  async removeFriend(handle: string) {
    await this.friendCall("RemoveFriend", handle);
  }

  private async friendCall(method: string, ...args: unknown[]) {
    const receipt = await this.connection?.invoke<FriendReceipt>(method, ...args).catch(() => null);
    if (!receipt?.accepted) this.toast(receipt?.errorMessage || "没有连上服务器。");
    return receipt?.accepted ? receipt : null;
  }

  /**
   * Reads a conversation from the server: the newest 50 messages the first time and again after a drop, or, with
   * `older`, the 50 before the oldest one read. Messages that arrived meanwhile are kept; each appears once. Should a
   * drop have missed more than the newest page, what was read before it is asked for anew, so nothing is left out in
   * between. Older ones are not read until what a drop missed is here, and no two pages at once: whichever came second
   * would say where the older ones go on. Gives false when it could not be read.
   */
  loadDirect(handle: string, older = false): Promise<boolean> {
    const { connection } = this;
    const current = this.state.conversations[handle];
    const whole = current !== undefined && current.missedAfter === undefined;
    if (older ? !whole || current.before === null : whole) return Promise.resolve(whole);
    if (!connection) return Promise.resolve(false);
    const now = this.directReads.get(handle);
    if (now?.connection === connection) return now.done;
    const read = { connection, arrived: [] as DirectMessage[], done: Promise.resolve(false) };
    this.directReads.set(handle, read);
    read.done = this.readDirectPage(connection, handle, older ? current!.before : null, read.arrived).finally(() => {
      if (this.directReads.get(handle) === read) this.directReads.delete(handle);
    });
    return read.done;
  }

  /** The conversations being read, with what came in meanwhile: one not here yet has no other place for it. */
  private directReads = new Map<string, { connection: signalR.HubConnection; arrived: DirectMessage[]; done: Promise<boolean> }>();

  /** Reads one page of a conversation: the newest, or the one before message `before`. */
  private async readDirectPage(connection: signalR.HubConnection, handle: string, before: number | null, arrived: DirectMessage[]) {
    const older = before !== null;
    const page = await connection
      .invoke<{ messages: DirectMessage[]; nextBeforeMessageId?: number | null; errorCode?: string | null }>(
        "GetDirectMessages",
        handle,
        before,
        50,
      )
      .catch(() => null);
    if (!page || page.errorCode || this.connection !== connection) return false;
    const latest = this.state.conversations[handle];
    const next = page.nextBeforeMessageId ?? null;
    const missedAfter = latest?.missedAfter;
    const oldest = Math.min(...page.messages.map((m) => m.messageId));
    const gap = !older && missedAfter !== undefined && next !== null && oldest > missedAfter;
    const byId = new Map<number, DirectMessage>();
    for (const m of [...(latest?.messages ?? []), ...page.messages, ...arrived]) if (!gap || m.messageId >= oldest) byId.set(m.messageId, m);
    const messages = [...byId.values()].sort((a, b) => a.messageId - b.messageId);
    this.set({ conversations: { ...this.state.conversations, [handle]: { messages, before: !older && latest && !gap ? latest.before : next } } });
    return true;
  }

  /** A message to or from this player. It joins its conversation if that one is open or being read; one from a friend counts as unread until read. */
  private addDirect(m: DirectMessage) {
    if (!m?.text) return;
    const me = this.state.handle;
    const other = m.from === me ? m.to : m.from;
    const patch: Partial<ClientState> = {};
    const c = this.state.conversations[other];
    if (c) {
      if (c.messages.some((x) => x.messageId === m.messageId)) return;
      patch.conversations = { ...this.state.conversations, [other]: { ...c, messages: [...c.messages, m] } };
    } else this.directReads.get(other)?.arrived.push(m);
    if (m.from !== me) patch.friends = this.state.friends?.map((f) => (f.handle === other ? { ...f, unread: f.unread + 1 } : f)) ?? null;
    this.set(patch);
  }

  /** The conversation with this friend is on screen: what they sent is read. */
  async readDirect(handle: string) {
    const friends = this.state.friends;
    if (!friends?.some((f) => f.handle === handle && f.unread)) return;
    this.set({ friends: friends.map((f) => (f.handle === handle ? { ...f, unread: 0 } : f)) });
    await this.connection?.invoke("MarkDirectMessagesRead", handle).catch(() => undefined);
  }

  async sendDirect(handle: string, text: string): Promise<boolean> {
    if (!this.connection) return false;
    const receipt = await this.connection
      .invoke<{ accepted: boolean; errorMessage?: string | null }>("SendDirectMessage", handle, `dm-${Date.now().toString(36)}-${++seq}`, text)
      .catch(() => null);
    if (!receipt?.accepted) this.toast(receipt?.errorMessage || "消息没有发出去");
    return Boolean(receipt?.accepted);
  }

  private onlineTimer: ReturnType<typeof setTimeout> | undefined;
  /** The name to put in a message about a player; ui/Name points it at the nicknames once it loads. */
  nameOf: (handle: string) => string = (handle) => handle;
  /** Records the nicknames a list carries (#1265), so its names show without asking; set by the name book. */
  noteNames: (players: { handle: string; displayName?: string }[]) => void = () => undefined;
  private friendsTimer: ReturnType<typeof setTimeout> | undefined;

  /** One player's status changed. Someone new has no picture or tier yet, so the whole list is read again. */
  private presence(handle: string, status: string) {
    const online = this.state.online;
    if (!online) return;
    // A friend's status is read from ListFriends, never from the public one: a friend hidden from the online list
    // (#1260) is broadcast as OFFLINE to everyone, yet friends still see where they really are.
    if (this.state.friends?.some((f) => f.handle === handle)) {
      clearTimeout(this.friendsTimer);
      this.friendsTimer = setTimeout(() => void this.refreshFriends(), 300);
    }
    if (status === "OFFLINE") this.set({ online: online.filter((p) => p.handle !== handle) });
    else if (online.some((p) => p.handle === handle)) this.set({ online: online.map((p) => (p.handle === handle ? { ...p, status } : p)) });
    else {
      // Several players arriving together are read once.
      clearTimeout(this.onlineTimer);
      this.onlineTimer = setTimeout(() => void this.refreshLobby(), 300);
    }
  }

  /** Adds lines to the lobby chat; one sent again with the same id is already there, so it is skipped. */
  private addLobbyChat(lines: LobbyChatLine[]) {
    const seen = new Set(this.state.lobbyChat.map((l) => l.messageId));
    const fresh = lines.filter((l) => l?.text && !seen.has(l.messageId));
    if (fresh.length) this.set({ lobbyChat: [...this.state.lobbyChat, ...fresh].slice(-100) });
  }

  async sendLobbyChat(text: string): Promise<boolean> {
    if (!this.connection) return false;
    try {
      const receipt = await this.connection.invoke<ChatReceipt>("SendLobbyChat", `lobby-${Date.now().toString(36)}-${++seq}`, text);
      if (!receipt.accepted) this.toast(receipt.errorMessage || "消息没有发出去");
      return receipt.accepted;
    } catch {
      this.toast("消息没有发出去");
      return false;
    }
  }

  /** Invites a player in the lobby to a private room with these options; it waits for their answer for 30 s. */
  async invite(to: string, options: InviteOptions) {
    if (!this.connection) return false;
    const receipt = await this.connection
      .invoke<{ accepted: boolean; inviteId?: string | null; errorCode?: string | null; errorMessage?: string | null }>("InvitePlayer", to, options)
      .catch(() => null);
    if (!receipt?.accepted || !receipt.inviteId) {
      const code = receipt?.errorCode ?? "";
      this.toast(code === "PLAYER_BUSY" ? this.busyText(to) : INVITE_ERRORS[code] ?? (receipt?.errorMessage || "邀请没有发出去。"));
      return false;
    }
    this.inviteSent(inviteOut({ inviteId: receipt.inviteId, to, deadline: Date.now() + INVITE_LIFETIME_MS }));
    return true;
  }

  private get sent(): SentInvite {
    return { waiting: this.state.outgoing, last: this.lastInvite };
  }

  private setSent({ waiting, last }: SentInvite) {
    this.lastInvite = last;
    this.set({ outgoing: waiting });
  }

  /** An invitation has gone out. One whose end never comes, lost with a dropped connection, is let go of in time. */
  private inviteSent(sent: SentInvite) {
    this.setSent(sent);
    const { inviteId, deadline } = sent.last!;
    setTimeout(() => this.setSent(lapsed(this.sent, inviteId)), deadline - Date.now() + INVITE_GRACE_MS);
    // The answer can come before the receipt; it is the one that counts.
    const ended = this.endedInvites.get(inviteId);
    if (ended) this.inviteEnded(ended);
  }

  /**
   * Asks the opponent of the match that just ended for another one at a new private table with the same terms
   * (#1242); the server knows both. If the opponent asked first, this is the answer and the new table is ready.
   */
  async inviteRematch() {
    const roomId = this.state.roomId;
    if (!this.connection || !roomId) return;
    if (this.agreed?.from === roomId) return this.enterRematch(this.agreed.to);
    const opp = Object.values(this.state.snapshot?.players ?? {}).find((p) => p.id !== this.state.handle);
    const receipt = await this.connection
      .invoke<{ accepted: boolean; inviteId?: string | null; roomId?: string | null; errorCode?: string | null; errorMessage?: string | null }>("InviteRematch", roomId)
      .catch(() => null);
    // Cut off before the receipt, the result sent to both players may have come first.
    if (!receipt && this.agreed?.from === roomId) return this.enterRematch(this.agreed.to);
    if (!receipt?.accepted || !receipt.inviteId) {
      const code = receipt?.errorCode ?? "";
      this.toast(INVITE_ERRORS[code] ?? (receipt?.errorMessage || "再约没有发出去。"));
      return;
    }
    if (receipt.roomId) return this.enterRematch(receipt.roomId);
    const sent = inviteOut({ inviteId: receipt.inviteId, to: opp?.name || opp?.id || "对手", deadline: Date.now() + INVITE_LIFETIME_MS, rematch: roomId });
    // Gone from the result screen meanwhile, the player no longer waits for it.
    this.inviteSent(this.state.roomId === roomId ? sent : { ...sent, waiting: this.state.outgoing });
  }

  /** A rematch both players want, at a table this page could not ask for (a drop, too many calls): 再来一场 goes there. */
  private agreed: { from: string; to: string } | null = null;

  /** Leaves the finished room for the rematch's table; whatever was said or asked at the old one stays there. */
  private async enterRematch(roomId: string) {
    if (this.state.roomId === roomId) return;
    const old = this.state.roomId;
    this.set({
      outgoing: this.state.outgoing?.rematch === old ? null : this.state.outgoing,
      invites: this.state.invites.filter((i) => i.rematch?.roomId !== old),
    });
    const refusal = await this.askSeat(roomId, "JoinRoom", roomId, this.state.handle, null);
    this.agreed = refusal && !refusal.code ? { from: old, to: roomId } : null;
    if (refusal) this.toast(refusal.text);
  }

  /**
   * The server says PLAYER_BUSY when either side is matching or playing. Blame the other player only when the lobby
   * shows them busy; this player may be queued in this tab or another one.
   */
  private busyText(other: string) {
    if (this.state.phase !== "lobby") return "你正在匹配或对局，邀请没有发出去。";
    const status = this.state.online?.find((p) => p.handle === other)?.status;
    return status && status !== "LOBBY" ? INVITE_ERRORS.PLAYER_BUSY : "你或对方正在匹配或对局，邀请没有发出去。";
  }

  /**
   * Takes back this tab's invitation. The server ends it, or names no outcome: the other player's yes is being carried
   * out, and the result that follows takes this tab into the room all the same (inviteEnded).
   */
  async cancelInvite() {
    const outgoing = this.state.outgoing;
    if (!outgoing || outgoing.takingBack || !this.connection) return;
    this.setSent(takingBack(this.sent));
    let failure: unknown;
    const result = await this.connection.invoke<InviteResult>("CancelInvite", outgoing.inviteId).catch((error) => void (failure = error));
    if (result?.outcome) return this.inviteEnded(result);
    this.setSent(stillOut(this.sent, outgoing.inviteId));
    const wait = rateLimitWait(failure);
    if (wait !== null) this.toast(tooFast(wait));
  }

  /**
   * Answers an invitation. Accepting opens the room on the server, and this tab, the one that said yes, goes in;
   * the player's other tabs only see the invitation close.
   */
  async respondInvite(inviteId: string, accept: boolean) {
    if (!this.connection) return;
    const rematch = this.state.invites.find((i) => i.inviteId === inviteId)?.rematch;
    this.set({ invites: this.state.invites.filter((i) => i.inviteId !== inviteId) });
    // Cut off before the answer, the result sent to both players may have come first.
    const result = (await this.connection.invoke<InviteResult>("RespondInvite", inviteId, accept).catch(() => null)) ?? this.endedInvites.get(inviteId);
    if (!result || result.errorCode) {
      if (accept) this.toast(INVITE_ERRORS[result?.errorCode ?? ""] ?? readableError(result?.errorCode ?? undefined, result?.errorMessage ?? undefined));
      return;
    }
    if (accept && result.outcome === "ACCEPTED" && result.roomId) await (rematch ? this.enterRematch(result.roomId) : this.joinRoom(result.roomId));
  }

  /**
   * An invitation ended. For the one this tab sent, an accepted one takes it into the room (the inviter is the
   * host), taken back meanwhile or not, unless the player has gone where it would only drag them away (goesIn); any
   * other ending says why. An invitation to this player just closes.
   */
  private inviteEnded(result: InviteResult) {
    // The receipt and this result can arrive in either order; remember the ending so a late receipt does
    // not reopen it or join twice.
    this.endedInvites.set(result.inviteId, result);
    if (this.endedInvites.size > 20) this.endedInvites.delete(this.endedInvites.keys().next().value!);
    const incoming = this.state.invites.find((i) => i.inviteId === result.inviteId);
    const { now, mine, waited } = inviteOver(this.sent, result.inviteId);
    this.setSent(now);
    this.set({ invites: this.state.invites.filter((i) => i.inviteId !== result.inviteId) });
    // Both asked for the rematch: should this page's own receipt be cut off, 再来一场 still leads to its table.
    if (incoming?.rematch && result.outcome === "ACCEPTED" && result.roomId) this.agreed = { from: incoming.rematch.roomId, to: result.roomId };
    if (mine) {
      const to = this.nameOf(mine.to);
      if (result.outcome === "ACCEPTED" && result.roomId) {
        if (!goesIn(mine, waited, this.state)) return this.toast(`${to} 已经接受了邀请，房间 ${result.roomId} 开好了。`, "info");
        if (!waited) this.toast(`${to} 已经接受了邀请。`, "info");
        void (mine.rematch ? this.enterRematch(result.roomId) : this.joinRoom(result.roomId));
      } else if (!waited) return;
      else if (mine.rematch && result.outcome === "CANCELLED") this.toast(`${to} 离开了，再来一场作废。`, "info");
      else if (result.outcome && OUTCOME_TEXT[result.outcome]) this.toast(`${to} ${OUTCOME_TEXT[result.outcome]}`, "info");
    } else if (incoming && (this.state.phase === "lobby" || incoming.rematch) && (result.outcome === "CANCELLED" || result.outcome === "OFFLINE")) {
      // Out of the lobby, it was this player's own queue or room that ended it; a rematch ends when its sender goes.
      this.toast(`${this.nameOf(incoming.from)} 收回了邀请。`, "info");
    }
  }

  /** SignalR has given up on the connection: it does not come back by itself. */
  get closed() {
    return this.connection?.state === signalR.HubConnectionState.Disconnected;
  }

  /** Drops the connection and forgets the stored seat; the practice opponent uses this when it is done. */
  async close() {
    document.removeEventListener("visibilitychange", this.wake);
    save(this.ns, null);
    const connection = this.connection;
    this.connection = null;
    await connection?.stop().catch(() => undefined);
  }

  private async saltHandle(handle: string) {
    return (await this.connection?.invoke<string | null>("AccountKeySaltHandle", handle).catch(() => null)) || handle;
  }

  private async checkAdmin() {
    const admin = this.ns ? false : Boolean(await this.connection?.invoke<boolean>("AmIAdmin").catch(() => false));
    if (admin !== this.state.admin) this.set({ admin });
  }

  /**
   * Changes this account's password. The server signs out the account's other devices and keeps this connection;
   * the new key is saved here so this device stays signed in. Returns the server's status (Verified, WrongKey, WeakKey).
   */
  async changePassword(oldPassword: string, newPassword: string) {
    if (!this.connection) return "Offline";
    const salt = await this.saltHandle(this.state.handle);
    const [oldKey, newKey] = [accountKey(salt, oldPassword), accountKey(salt, newPassword)];
    const result = await this.connection.invoke<{ accepted: boolean; status: string }>("ChangePassword", oldKey, newKey).catch(() => null);
    if (!result) return "Offline";
    if (result.accepted) {
      this.key = newKey;
      saveChanged(this.ns, this.state, newKey);
    }
    return result.status;
  }

  /** Reports a problem in the current room; the server keeps it with this player's prompt for the admins. */
  /** A problem report from this player's room, or from the lobby (an empty room id) when they are in none. */
  async reportIssue(clientReportId: string, text: string) {
    if (!this.connection) return null;
    return this.connection
      .invoke<{ accepted: boolean; reportId?: number | null; errorCode?: string | null; message?: string | null }>(
        "ReportIssue",
        this.state.roomId ?? "",
        clientReportId,
        text,
        document.querySelector<HTMLScriptElement>('script[type="module"][src*="/assets/index-"]')?.getAttribute("src") ?? "dev",
      )
      .catch(() => null);
  }

  /** An admin hub read or write (#1086); null when the call itself failed. */
  admin<T>(method: string, ...args: unknown[]) {
    return this.connection ? this.connection.invoke<T>(method, ...args).catch(() => null) : Promise.resolve(null);
  }

  /** Resets a player's password; the key is worked out with that account's own salt name. */
  async adminResetPassword(handle: string, password: string) {
    return this.admin<{ accepted: boolean; status: string }>("AdminResetPassword", handle, accountKey(await this.saltHandle(handle), password));
  }

  /**
   * Watches a room live (#1272): the answer is the whole board, then frames follow. A locked room needs its
   * password, kept in memory only, for joining again after a drop. Returns the refusal's code, or null.
   */
  watchRoom(roomId: string, password?: string, table?: WatchedTable): Promise<string | null> {
    this.cancelEntry();
    const asked = this.askWatch(roomId, password, table);
    this.watchAsked = asked.catch(() => null);
    return asked;
  }

  /** The last watch asked for: done once its answer is in and, if the watcher had left by then, the watch as well. */
  private watchAsked: Promise<unknown> = Promise.resolve();

  private async askWatch(roomId: string, password?: string, table?: WatchedTable): Promise<string | null> {
    const connection = this.connection;
    if (!connection) return "SERVER_BUSY";
    // The server would allow it, but a search may seat this player at any moment, and its screen hides the watch.
    if (this.state.phase === "matchmaking") return "MATCHMAKING";
    // Joining again (after a drop) keeps the board on screen until the answer replaces it.
    const shown = this.state.watching?.watch.frame ?? null;
    this.set({ watching: { roomId, watch: { ...startWatch<ReplayFrame, LogEntry>(), frame: shown }, ...(table ? { table } : {}) } });
    let failure: unknown;
    const result = await connection
      .invoke<SpectatorResult<WatchMessage<ReplayFrame>>>("JoinSpectator", roomId, password ? { password } : {})
      .catch((error) => {
        failure = error;
        return null;
      });
    if (!result?.data) {
      // Cut off with the board on screen: it is asked for again once the connection is back.
      if (shown && cutOff(failure) && connection === this.connection) return null;
      if (this.state.watching?.roomId === roomId && !this.state.watching.watch.watchId) this.endWatch();
      return result?.error?.code ?? "SERVER_BUSY";
    }
    // The watcher left before the answer came: the server's side of the watch ends too.
    if (this.state.watching?.roomId !== roomId) {
      void connection.invoke("LeaveSpectator", result.data.watchId).catch(() => undefined);
      return null;
    }
    this.watchPassword = password;
    const over = endOf(this.state.watching.watch, result.data.watchId);
    // Ended already: only a finished match still has a board to show.
    if (!over || over === "finished") this.takeWatch(result.data, true);
    if (over) this.watchOver(over);
    return null;
  }

  /** The server ended this watch: a finished match keeps its last board, anything else clears it. */
  private watchOver(reason: string) {
    if (reason === "finished") return this.set({ watching: { ...this.state.watching!, ended: reason } });
    this.endWatch();
    this.toast(WATCH_ENDED[reason] ?? "观战已结束。", "info");
  }

  /** Joins a watch again; the board stays until then, and a refusal now says why the watch stopped. */
  private async rewatch({ roomId, table }: Watching) {
    let room = roomId;
    if (table) {
      // A tournament's rematch plays in a new room, and a settled round is over: its event says what to watch now.
      const detail = await this.getTournament(table.tournamentId);
      if (this.state.watching?.roomId !== roomId) return;
      const pairing = detail?.pairings.find((p) => p.round === table.round && p.table === table.table);
      if (pairing && !(pairing.canSpectate && pairing.roomId)) {
        this.endWatch();
        return this.toast(pairing.outcome ? watchRefusal("MATCH_FINISHED") : "这桌现在不能观战。", "info");
      }
      if (pairing?.roomId) room = pairing.roomId;
    }
    const code = await this.watchRoom(room, this.watchPassword, table);
    if (code) this.toast(watchRefusal(code), "info");
  }

  /** Takes the watch off the screen. The lobby comes back on the event's page after a tournament table (`back`). */
  private endWatch(back = true) {
    const now = this.state.watching;
    if (back && now?.table && now.watch.frame) this.tournamentPage = now.table.tournamentId;
    this.watchPassword = undefined;
    this.set({ watching: null });
  }

  private watchPassword: string | undefined;
  private watchTick = 0;
  private watchLine = 0;

  /** One frame of the watch, or a join's or sync's answer; a gap asks for the whole board again. */
  private takeWatch(message: WatchMessage<ReplayFrame>, answer = false) {
    const now = this.state.watching;
    if (!now || now.ended || !sameRoom(now.roomId, message.roomId)) return;
    // Each frame's lines are one action in the record, as one server message is at the table.
    const lines = (frame: ReplayFrame) => frameLines(frame, ++this.watchTick, () => ++this.watchLine);
    const { watch, sync } = takeFrame(now.watch, message, lines, answer);
    this.set({ watching: { ...now, watch } });
    if (!sync || !watch.watchId) return;
    void this.connection
      ?.invoke<SpectatorResult<WatchMessage<ReplayFrame>>>("SyncSpectator", watch.watchId)
      .then((r) => {
        if (r?.data) this.takeWatch(r.data, true);
        // The server no longer knows this watch: start it again.
        else if (this.state.watching?.watch.watchId === watch.watchId) void this.rewatch(now);
      })
      .catch((error) => {
        // With the connection gone the watch starts again once it is back. Turned down, it starts again now, once: a
        // refusal of that ends it.
        if (!cutOff(error) && this.state.watching?.watch.watchId === watch.watchId) void this.rewatch(now);
      });
  }

  stopWatching() {
    this.leaveWatch();
    this.endWatch();
  }

  /** Ends the watch on the server; the page still shows it. */
  private leaveWatch() {
    const now = this.state.watching;
    if (now?.watch.watchId && !now.ended) void this.connection?.invoke("LeaveSpectator", now.watch.watchId).catch(() => undefined);
  }

  leaveRoom() {
    leaveSeat(this.ns, { server: this.state.server, handle: this.state.handle, key: this.key });
    // Leaving the result screen ends a rematch either way asked; the player knows why, so it closes quietly.
    const old = this.state.roomId;
    this.left = old;
    this.historyPages = null;
    if (ownedBy(SEATED_KEY, this.owner()) === old) keepFor(SEATED_KEY, this.owner(), null);
    for (const seat of this.asked) seat.withdrawn = true;
    const table = this.state.tournamentMatch;
    this.set({
      phase: "lobby",
      roomId: "",
      session: null,
      ...EMPTY_ROOM,
      // Whatever time to be back was read before is of an earlier absence.
      tournamentMatch: table && sameRoom(table.roomId, old) ? { ...table, disconnectDeadline: null } : table,
      outgoing: old && this.state.outgoing?.rematch === old ? null : this.state.outgoing,
      invites: this.state.invites.filter((i) => !old || i.rematch?.roomId !== old),
    });
    // Tell the server this connection is back in the lobby, otherwise the room still counts as in use and
    // removing it from 未完成的对局 is refused (ADR 0008). The seat and its reconnect token are kept.
    const connection = this.connection;
    void connection?.invoke("LeaveRoom").then(() => {
      if (connection !== this.connection || this.state.phase !== "lobby") return;
      // Away from a tournament's table from now on, the player has only so long to be back.
      void this.checkTournament();
      // Presence only carries status. A finished match may also have changed both players' tiers.
      return this.refreshLobby();
    }).catch(() => undefined);
  }

  /**
   * Sends a chat line to everyone in the room; it comes back through "Chat" like anyone else's.
   * The server refuses empty or over-long lines and more than a few in quick succession, with a reason to show.
   */
  async sendChat(text: string): Promise<boolean> {
    const { roomId } = this.state;
    if (!this.connection || !roomId) return false;
    try {
      const receipt = await this.connection.invoke<ChatReceipt>("SendChat", roomId, this.state.handle, `chat-${Date.now().toString(36)}-${++seq}`, text);
      if (!receipt.accepted) this.toastIn(roomId, receipt.errorMessage || "消息没有发出去");
      return receipt.accepted;
    } catch (error) {
      this.toastIn(roomId, error instanceof Error ? error.message : "消息没有发出去");
      return false;
    }
  }

  /**
   * Marks a public card, battlefield or chain item for everyone in the room; it comes back through "Ping" like the
   * opponent's. A refusal (too many in a row, a target that is not public) is only a quiet note.
   */
  async sendPing(targetId: string) {
    const { roomId } = this.state;
    if (!this.connection || !roomId) return;
    try {
      const receipt = await this.connection.invoke<PingReceipt>("SendPing", roomId, this.state.handle, `ping-${Date.now().toString(36)}-${++seq}`, targetId);
      if (!receipt.accepted) this.toastIn(roomId, receipt.errorMessage || "没有标记成功", "info");
    } catch {
      this.toastIn(roomId, "没有标记成功", "info");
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
   * screen, for commands the page sends on its own and tries again. The answer is null for a command that was not
   * sent or was turned away without a receipt, and undefined when the connection went before one came: the server may
   * have taken it then, and what it sends once the page is back tells.
   */
  async submit(cmd: Record<string, unknown>, forPrompt?: string, quiet = false): Promise<CommandReceipt | null | undefined> {
    if (!this.connection || this.state.pending || this.state.restoring) return null;
    const { prompt, roomId } = this.state;
    if (forPrompt && prompt?.promptId !== forPrompt) {
      this.toast(STALE_TEXT, "info");
      return null;
    }
    const body = { ...cmd, promptId: prompt?.promptId, snapshotTick: prompt?.snapshotTick };
    this.set({ pending: true });
    try {
      const receipt = await this.connection.invoke<CommandReceipt>(
        "SubmitIntent",
        roomId,
        this.state.handle,
        `web-${Date.now().toString(36)}-${++seq}`,
        body,
      );
      if (!receipt.accepted) {
        if (!quiet) this.toastIn(roomId, readableError(receipt.errorCode, receipt.message));
        return receipt;
      }
      if (cmd.cmdType === "SUBMIT_DECK") saveMatchDeck(roomId, this.state.handle, cmd, this.state.snapshot?.series?.gameNumber);
      // Refusals before this went through are history now: the key log stops showing them; the full one keeps them.
      if (this.state.log.some((e) => e.tone === "error" && !e.settled))
        this.set({ log: this.state.log.map((e) => (e.tone === "error" && !e.settled ? { ...e, settled: true } : e)) });
      return receipt;
    } catch (error) {
      const wait = rateLimitWait(error);
      if (!quiet) this.toastIn(roomId, wait !== null ? tooFast(wait) : error instanceof Error ? error.message : "提交失败");
      return cutOff(error) ? undefined : null;
    } finally {
      this.set({ pending: false });
    }
  }

  /**
   * 手动让过 (#1237): every window stops for this player for the rest of the match, a battle's response window
   * included. Before answering, the server sends this player's prompt again carrying `stopAtEveryWindow`.
   */
  async setStopAtEveryWindow(enabled: boolean) {
    if (!this.connection) return false;
    const { roomId } = this.state;
    try {
      const receipt = await this.connection.invoke<{ accepted: boolean; errorCode?: string | null; message?: string | null }>(
        "SetStopAtEveryWindow",
        roomId,
        this.state.handle,
        `web-${Date.now().toString(36)}-${++seq}`,
        { enabled },
      );
      if (receipt.accepted) return true;
      this.toastIn(roomId, readableError(receipt.errorCode ?? undefined, receipt.message ?? undefined));
    } catch (error) {
      const wait = rateLimitWait(error);
      this.toastIn(roomId, wait !== null ? tooFast(wait) : "手动让过没有设置成，请再试一次。");
    }
    return false;
  }
}

export const client = new GameClient();
