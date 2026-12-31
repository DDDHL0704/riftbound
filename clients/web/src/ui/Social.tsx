import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { client, type ClientState, type Friend, type IncomingInvite, type LobbyChatLine, type OnlinePlayer } from "../net/client";
import { inviteTerms, lastTable, lastWatch, rememberWatch, type LastTable } from "../game/invite";
import type { OpeningRule } from "../game/opening";
import { rememberSealedSetup, sealedTerms } from "../game/sealed";
import type { PlayerMatch, SealedSet } from "../game/types";
import { cue } from "../game/sound";
import { Avatar, tierClass } from "./Profile";
import { Name, useNameOf } from "./Name";
import { useChatDraft } from "./useChatDraft";
import { useFollow } from "./useFollow";
import { BestOfPicker, RulePicker, Seg, Switch } from "./Pickers";
import { LoadFailed } from "./lobby/RoomWall";
import { SealedPicker, useSealedForm } from "./lobby/SealedPicker";
import { readHistory } from "./MatchHistory";

// Players waiting alone at a table come first, since a game with them can start now; then those who can be invited,
// those searching, those in a match, and (friends only) those away. BUSY is what a stranger sees of someone in a
// queue or a game the system paired; a status this page does not know sorts with the busy ones.
const ORDER = ["WAITING", "LOBBY", "MATCHMAKING", "BUSY", "IN_MATCH", "OFFLINE"];
const rank = (status: string) => (ORDER.includes(status) ? ORDER.indexOf(status) : ORDER.indexOf("IN_MATCH"));
const BUSY: Record<string, string> = { MATCHMAKING: "匹配中", BUSY: "忙碌", IN_MATCH: "对局中" };
const WHERE: Record<string, string> = { LOBBY: "在线", WAITING: "等人", OFFLINE: "离线", ...BUSY };
// A host waiting for an opponent is not busy: their table can be joined.
const busy = (status: string) => status !== "LOBBY" && status !== "WAITING";

/** 等人, and 加入 when the lobby lists that player's open table (`roomId`). */
function Waiting({ join, free }: { join?: () => void; free: boolean }) {
  return (
    <span className="online__table">
      <i className="live" aria-hidden />
      等人
      {join && (
        <button className="btn btn--small" disabled={!free} onClick={join}>
          加入
        </button>
      )}
    </span>
  );
}

/** 对局中, and 观战 when the lobby lists that match as open to watchers. */
function InMatch({ watch, free }: { watch?: () => void; free: boolean }) {
  return (
    <span className="online__table online__table--match">
      对局中
      {watch && (
        <button className="btn btn--small" disabled={!free} onClick={watch}>
          观战
        </button>
      )}
    </span>
  );
}

/** Whole seconds until `deadline` (this browser's clock), redrawn every second while there is one. */
export function useSecondsLeft(deadline: number | undefined) {
  const [, tick] = useState(0);
  useEffect(() => {
    if (!deadline) return;
    const timer = setInterval(() => tick((n) => n + 1), 1000);
    return () => clearInterval(timer);
  }, [deadline]);
  return deadline ? Math.max(0, Math.ceil((deadline - Date.now()) / 1000)) : 0;
}

/** The lines from others after the last one seen. One that has dropped out of the list counts everything as new. */
export function unreadLines(lines: LobbyChatLine[], seen: string, me: string) {
  return lines.slice(lines.findIndex((l) => l.messageId === seen) + 1).filter((l) => l.playerId !== me).length;
}

/**
 * How many lobby chat lines this account has not seen, and what takes note of the newest one coming into view. The last
 * one seen is remembered per server and account.
 */
export function useChatUnread(state: ClientState) {
  const key = `riftbound.web.chatSeen.${state.server}.${state.handle}`;
  const [seen, setSeen] = useState(() => {
    try {
      return localStorage.getItem(key) ?? "";
    } catch {
      return "";
    }
  });
  const see = useCallback(
    (id: string) => {
      setSeen(id);
      try {
        localStorage.setItem(key, id);
      } catch {
        /* seen for this visit only */
      }
    },
    [key],
  );
  return [unreadLines(state.lobbyChat, seen, state.handle), see] as const;
}

/** How much of a line counts as all of it: at the end of its list a fraction of a pixel can stay cut off. */
const WHOLE = 0.9;

/** Calls `seen` once `line` is on screen: scrolled to in its own list, and that part of the list inside the window. */
export function whenSeen(line: Element, seen: () => void) {
  const watcher = new IntersectionObserver(
    (entries) => {
      if (entries.at(-1)!.intersectionRatio < WHOLE) return;
      watcher.disconnect();
      seen();
    },
    { threshold: WHOLE },
  );
  watcher.observe(line);
  return () => watcher.disconnect();
}

/**
 * The last opponent and the table to open again (#1387), from the newest matches of this player's own history; practice
 * games are passed over. Null until it is read, and for a server that keeps no history.
 */
export function useLastTable(server: string, handle: string, version: number): LastTable | null {
  const [matches, setMatches] = useState<PlayerMatch[]>([]);
  useEffect(() => {
    let alive = true;
    readHistory(handle).then(
      (page) => alive && setMatches(page.items),
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [server, handle, version]);
  return useMemo(() => lastTable(matches, lastWatch(server, handle)), [matches, server, handle]);
}

/**
 * Where a player is, by each list that has them. The friend list also has those the online list hides (#1260), and
 * learns of a change a moment later than the online list (#1275).
 */
const placesOf = (state: ClientState, handle: string) => [state.friends, state.online].flatMap((list) => list?.find((p) => p.handle === handle)?.status ?? []);

/**
 * Whether this player and `other` could sit down now. This one may hold a seat from another tab, and hidden from the
 * online list does not find themselves in it.
 */
export function bothInLobby(state: ClientState, other: string) {
  const theirs = placesOf(state, other);
  return state.phase === "lobby" && theirs.length > 0 && [...placesOf(state, state.handle), ...theirs].every((status) => status === "LOBBY");
}

/**
 * The lobby's social column (#1083): who else is signed in, with an invitation to a friend room for anyone in the
 * lobby, then the lobby's shared chat, which folds to one line that lights up with unread lines. With friends (#1091), a
 * second tab lists them; choosing one puts the conversation with them where the lobby chat was. `extra` goes
 * between the two. Absent for a server without the lobby.
 */
export function SocialPanel({
  state,
  onOpen,
  talking,
  onTalk,
  chatOpen,
  onChat,
  onSeen,
  unread,
  extra,
  tables = {},
  watchable = {},
  sets = [],
  again = null,
}: {
  state: ClientState;
  onOpen: (handle: string) => void;
  talking: string | null;
  onTalk: (handle: string | null) => void;
  chatOpen: boolean;
  onChat: (open: boolean) => void;
  /** The newest line of the lobby chat came into view. */
  onSeen: (messageId: string) => void;
  unread: number;
  extra?: ReactNode;
  /** Joins each waiting host's open table, from the lobby's room list (asking a locked one's password). */
  tables?: Record<string, () => void>;
  /** Watches the match each player in it plays, where the lobby's room list shows it open to watchers. */
  watchable?: Record<string, () => void>;
  /** The sealed sets the server opens; without any, an invitation is for a constructed game. */
  sets?: SealedSet[];
  /** The last opponent, whose row offers the same table again while both players are free. */
  again?: LastTable | null;
}) {
  const [tab, setTab] = useState<"online" | "friends">("online");
  if (!state.online) return null;
  const friends = state.friends;
  const friend = friends?.find((f) => f.handle === talking);
  // Requests to answer and friends with unread messages.
  const waiting = state.friendRequests.incoming.length + (friends ?? []).filter((f) => f.unread > 0).length;
  const table = again && bothInLobby(state, again.handle) ? again : null;
  return (
    <aside className="social" aria-label="在线玩家、好友和聊天">
      <section className="online">
        {friends ? (
          <div className="social__tabs" role="tablist" aria-label="在线和好友">
            <button role="tab" aria-selected={tab === "online"} onClick={() => setTab("online")}>
              在线 <b>{state.online.length}</b>
            </button>
            <button role="tab" aria-selected={tab === "friends"} onClick={() => setTab("friends")}>
              好友 <b>{friends.length}</b>
              {waiting > 0 && <i className="social__dot" aria-label={`${waiting} 项待看`} />}
            </button>
          </div>
        ) : (
          <h2>
            在线 <b>{state.online.length}</b>
          </h2>
        )}
        {friends && tab === "friends" ? (
          <FriendList state={state} friends={friends} talking={friend?.handle ?? null} onOpen={onOpen} onTalk={onTalk} tables={tables} watchable={watchable} sets={sets} again={table} />
        ) : (
          <OnlineList state={state} online={state.online} onOpen={onOpen} tables={tables} sets={sets} again={table} />
        )}
      </section>
      {extra}
      {friend ? (
        <DirectChat key={friend.handle} state={state} friend={friend} sets={sets} onOpen={onOpen} onBack={() => onTalk(null)} />
      ) : (
        <LobbyChat state={state} onOpen={onOpen} open={chatOpen} onToggle={() => onChat(!chatOpen)} onSeen={onSeen} unread={unread} />
      )}
    </aside>
  );
}

/** The last opponent leads either list while their table can be opened again. */
const first = (again: LastTable | null, p: { handle: string }) => Number(again?.handle === p.handle);

/** The friend's half of an invitation: the button, its rules form, or the seconds left on the one sent. */
function useInvite(state: ClientState) {
  const outgoing = state.outgoing;
  const left = useSecondsLeft(outgoing?.deadline);
  // Searching for a match, this player is busy too; the server would refuse.
  const free = state.phase === "lobby";
  return { outgoing, left, free };
}

/** The seconds left on the invitation this tab sent, and taking it back. */
function InviteWait({ left, takingBack }: { left: number; takingBack?: boolean }) {
  return (
    <span className="online__wait">
      等 {left} 秒
      <button className="btn btn--ghost btn--small" disabled={takingBack} onClick={() => void client.cancelInvite()}>
        收回
      </button>
    </span>
  );
}

/** Under the last opponent's row: the table the two had, and a button that invites them to it again. */
function Again({ table, sets, disabled }: { table: LastTable; sets: SealedSet[]; disabled: boolean }) {
  return (
    <div className="online__again">
      <span>{inviteTerms(table.options, (code) => sets.find((s) => s.setCode === code)?.name ?? code)}</span>
      <button className="btn btn--small" disabled={disabled} onClick={() => void client.invite(table.handle, table.options)}>
        再开一桌
      </button>
    </div>
  );
}

function OnlineList({
  state,
  online,
  onOpen,
  tables,
  sets,
  again,
}: {
  state: ClientState;
  online: OnlinePlayer[];
  onOpen: (handle: string) => void;
  tables: Record<string, () => void>;
  sets: SealedSet[];
  again: LastTable | null;
}) {
  const nameOf = useNameOf();
  const [inviting, setInviting] = useState<string | null>(null);
  const { outgoing, left, free } = useInvite(state);
  useEffect(() => {
    if (!free) setInviting(null);
  }, [free]);
  const others = online
    .filter((p) => p.handle !== state.handle)
    .sort((a, b) => first(again, b) - first(again, a) || rank(a.status) - rank(b.status) || nameOf(a.handle).localeCompare(nameOf(b.handle)));
  return others.length ? (
        <ul className="online__list">
          {others.map((p) => (
            <li key={p.handle} className={busy(p.status) ? "is-busy" : undefined}>
              <button className="online__who" onClick={() => onOpen(p.handle)}>
                <Avatar cardNo={p.avatarCardNo} name={nameOf(p.handle)} size={28} />
                <Name handle={p.handle} className="online__name" />
                <span className={tierClass(p.tier)}>{p.tier}</span>
              </button>
              {outgoing?.to === p.handle ? (
                <InviteWait left={left} takingBack={outgoing.takingBack} />
              ) : p.status === "WAITING" ? (
                <Waiting join={tables[p.handle]} free={free} />
              ) : p.status === "LOBBY" ? (
                <button
                  className="btn btn--small"
                  disabled={!free || Boolean(outgoing)}
                  aria-expanded={inviting === p.handle}
                  onClick={() => setInviting(inviting === p.handle ? null : p.handle)}
                >
                  邀请
                </button>
              ) : (
                <span className="online__busy">{BUSY[p.status] ?? ""}</span>
              )}
              {inviting === p.handle && free && p.status === "LOBBY" && !outgoing ? (
                <InviteForm state={state} to={p.handle} sets={sets} onDone={() => setInviting(null)} />
              ) : (
                again?.handle === p.handle && <Again table={again} sets={sets} disabled={Boolean(outgoing)} />
              )}
            </li>
          ))}
        </ul>
      ) : (
        <p className="online__alone">现在只有你在线。</p>
      );
}

/**
 * Friend requests to answer, then friends (those who can be invited first, offline last), then the requests this
 * player sent. Choosing a friend opens the conversation with them.
 */
function FriendList({
  state,
  friends,
  talking,
  onOpen,
  onTalk,
  tables,
  watchable,
  sets,
  again,
}: {
  state: ClientState;
  friends: Friend[];
  talking: string | null;
  onOpen: (handle: string) => void;
  onTalk: (handle: string) => void;
  tables: Record<string, () => void>;
  watchable: Record<string, () => void>;
  sets: SealedSet[];
  again: LastTable | null;
}) {
  const nameOf = useNameOf();
  const invite = useInvite(state);
  const free = invite.free;
  const { incoming, outgoing } = state.friendRequests;
  const sorted = [...friends].sort((a, b) => first(again, b) - first(again, a) || rank(a.status) - rank(b.status) || nameOf(a.handle).localeCompare(nameOf(b.handle)));
  if (!incoming.length && !sorted.length && !outgoing.length) return <p className="online__alone">还没有好友。点玩家的名字打开资料，就能加好友。</p>;
  return (
    <ul className="online__list">
      {incoming.map((h) => (
        <li key={`in-${h}`} className="friend--asking">
          <button className="online__who" onClick={() => onOpen(h)}>
            <Avatar name={nameOf(h)} size={28} />
            <Name handle={h} className="online__name" />
            <span className="online__busy">想加你为好友</span>
          </button>
          <span className="friend__answer">
            <button className="btn btn--primary btn--small" onClick={() => void client.respondFriend(h, true)}>
              同意
            </button>
            <button className="btn btn--ghost btn--small" onClick={() => void client.respondFriend(h, false)}>
              拒绝
            </button>
          </span>
        </li>
      ))}
      {sorted.map((f) => (
        <li key={f.handle} className={`${busy(f.status) ? "is-busy" : ""} ${f.handle === talking ? "is-on" : ""}`}>
          <button className="online__who" aria-label={`和 ${nameOf(f.handle)} 私聊`} onClick={() => onTalk(f.handle)}>
            <Avatar cardNo={f.avatarCardNo} name={nameOf(f.handle)} size={28} />
            <Name handle={f.handle} className="online__name" />
            <span className={tierClass(f.tier)}>{f.tier}</span>
          </button>
          {f.unread > 0 ? (
            <b className="friend__unread" aria-label={`${f.unread} 条未读`}>
              {f.unread}
            </b>
          ) : invite.outgoing?.to === f.handle ? (
            <InviteWait left={invite.left} takingBack={invite.outgoing.takingBack} />
          ) : f.status === "WAITING" ? (
            <Waiting join={tables[f.handle]} free={free} />
          ) : f.status === "IN_MATCH" && watchable[f.handle] ? (
            <InMatch watch={watchable[f.handle]} free={free} />
          ) : (
            <span className="online__busy">{WHERE[f.status] ?? ""}</span>
          )}
          {again?.handle === f.handle && <Again table={again} sets={sets} disabled={Boolean(invite.outgoing)} />}
        </li>
      ))}
      {outgoing.map((h) => (
        <li key={`out-${h}`} className="is-busy">
          <button className="online__who" onClick={() => onOpen(h)}>
            <Avatar name={nameOf(h)} size={28} />
            <Name handle={h} className="online__name" />
          </button>
          <span className="online__busy">等对方同意</span>
        </li>
      ))}
    </ul>
  );
}

/**
 * The table an invitation proposes; the invited player sees all of it before answering. A sealed one has the options of
 * a new sealed room, watching included, and starts from the last one this account opened.
 */
function InviteForm({ state, to, sets, onDone }: { state: ClientState; to: string; sets: SealedSet[]; onDone: () => void }) {
  const [format, setFormat] = useState<"constructed" | "sealed">("constructed");
  const [rule, setRule] = useState<OpeningRule>("STANDARD");
  const [bestOf, setBestOf] = useState<1 | 3>(1);
  const packs = useSealedForm(state.server, state.handle, sets);
  const [watch, setWatch] = useState(() => lastWatch(state.server, state.handle) ?? true);
  const [sending, setSending] = useState(false);
  const sealed = format === "sealed" ? packs.setup : null;
  // Under a row far down the list, or on a phone, the options would open (or grow) out of sight.
  const box = useRef<HTMLFormElement>(null);
  useEffect(() => {
    box.current?.scrollIntoView({ block: "nearest" });
  }, [format, packs.form.mixing, packs.form.drafting]);
  const send = async () => {
    setSending(true);
    const sent = await client.invite(to, sealed ? { ...sealedTerms(sealed), allowSpectators: watch } : { openingRule: rule, bestOf });
    if (sent && sealed) {
      rememberSealedSetup(state.server, state.handle, sealed);
      rememberWatch(state.server, state.handle, watch);
    }
    setSending(false);
    onDone();
  };
  return (
    <form
      ref={box}
      className="online__invite"
      onSubmit={(e) => {
        e.preventDefault();
        void send();
      }}
    >
      {sets.length > 0 && (
        <Seg
          label="模式"
          value={format}
          options={[
            ["constructed", "构筑"],
            ["sealed", "现开"],
          ]}
          onChange={setFormat}
        />
      )}
      {format === "sealed" ? (
        <>
          <SealedPicker sets={sets} value={packs} />
          <label className="tray__switch">
            <Switch checked={watch} onChange={setWatch} />
            允许观战
          </label>
        </>
      ) : (
        <>
          <RulePicker value={rule} onChange={setRule} />
          <BestOfPicker value={bestOf} onChange={setBestOf} />
        </>
      )}
      <button className="btn btn--primary btn--small" type="submit" disabled={sending || (format === "sealed" && !sealed)}>
        邀请 <Name handle={to} /> 对战
      </button>
    </form>
  );
}

const clock = (iso: string) => new Date(iso).toLocaleTimeString("zh-CN", { hour: "2-digit", minute: "2-digit" });

/**
 * The conversation with one friend, where the lobby chat was. What arrives while it is open counts as read; the
 * friend can be invited from its head while both are in the lobby.
 */
export function DirectChat({ state, friend, sets, onOpen, onBack }: { state: ClientState; friend: Friend; sets: SealedSet[]; onOpen: (handle: string) => void; onBack: () => void }) {
  const nameOf = useNameOf();
  const friendName = nameOf(friend.handle);
  const conversation = state.conversations[friend.handle];
  const lines = conversation?.messages ?? [];
  const { text, setText, sending, submit } = useChatDraft((line) => client.sendDirect(friend.handle, line));
  const { box, onScroll } = useFollow<HTMLOListElement>(lines.at(-1)?.messageId);
  const [inviting, setInviting] = useState(false);
  const { outgoing, left, free } = useInvite(state);
  useEffect(() => {
    if (!free) setInviting(false);
  }, [free]);
  const [failed, setFailed] = useState(false);
  const read = useCallback(() => void client.loadDirect(friend.handle).then((ok) => setFailed(!ok)), [friend.handle]);
  useEffect(() => {
    read();
    // What was sent while the connection was down is read as soon as it is back.
    return client.onSignedIn(read);
  }, [read]);
  // Only what is here to be seen counts as read.
  const whole = conversation !== undefined && conversation.missedAfter === undefined;
  useEffect(() => {
    if (friend.unread && whole) void client.readDirect(friend.handle);
  }, [friend.handle, friend.unread, whole]);
  return (
    <section className="lobbychat dm">
      <header className="dm__head">
        <button className="dm__back" aria-label="回到大厅聊天" onClick={onBack}>
          ←
        </button>
        <button className="dm__who" onClick={() => onOpen(friend.handle)}>
          <Name handle={friend.handle} />
        </button>
        <span className="online__busy">{WHERE[friend.status] ?? ""}</span>
        {outgoing?.to === friend.handle ? (
          <InviteWait left={left} takingBack={outgoing.takingBack} />
        ) : (
          friend.status === "LOBBY" && (
            <button className="btn btn--small" disabled={!free || Boolean(outgoing)} aria-expanded={inviting} onClick={() => setInviting(!inviting)}>
              邀请
            </button>
          )
        )}
      </header>
      {inviting && free && friend.status === "LOBBY" && !outgoing && <InviteForm state={state} to={friend.handle} sets={sets} onDone={() => setInviting(false)} />}
      <ol className="lobbychat__lines" ref={box} role="log" aria-label={`和 ${friendName} 的私聊`} onScroll={onScroll}>
        {conversation?.before != null && (
          <li>
            <button className="dm__older" disabled={!whole} onClick={() => void client.loadDirect(friend.handle, true)}>
              更早的消息
            </button>
          </li>
        )}
        {lines.map((l) => (
          <li key={l.messageId} className={l.from === state.handle ? "is-me" : undefined} title={clock(l.sentAtUtc)}>
            <Name handle={l.from} className="lobbychat__who" />
            {l.text}
          </li>
        ))}
        {conversation && !lines.length && <li className="lobbychat__empty">还没有聊过。</li>}
        {failed && (
          <li>
            <LoadFailed text="消息没有读到。" onRetry={read} />
          </li>
        )}
      </ol>
      <form className="lobbychat__send" onSubmit={submit}>
        <input className="input" value={text} placeholder={`发给 ${friendName}`} aria-label={`私聊 ${friendName}`} onChange={(e) => setText(e.target.value)} />
        <button className="btn btn--small" type="submit" disabled={sending || !text.trim()}>
          发送
        </button>
      </form>
    </section>
  );
}

/** The lobby's shared chat. It follows the newest line unless the player has scrolled up to read. */
function LobbyChat({
  state,
  onOpen,
  open,
  onToggle,
  onSeen,
  unread,
}: {
  state: ClientState;
  onOpen: (handle: string) => void;
  open: boolean;
  onToggle: () => void;
  onSeen: (messageId: string) => void;
  unread: number;
}) {
  return (
    <section className={`lobbychat${open ? "" : " is-shut"}`} id="lobby-chat">
      <h2>
        <button className="lobbychat__toggle" aria-expanded={open} onClick={onToggle}>
          大厅聊天
          {!open && unread > 0 && <b className="lobbychat__unread">{unread}</b>}
        </button>
      </h2>
      {open && <ChatLines state={state} onOpen={onOpen} onSeen={onSeen} />}
    </section>
  );
}

function ChatLines({ state, onOpen, onSeen }: { state: ClientState; onOpen: (handle: string) => void; onSeen: (messageId: string) => void }) {
  const { text, setText, sending, submit } = useChatDraft((line) => client.sendLobbyChat(line));
  const lines = state.lobbyChat;
  // The list stays at 100 lines as the oldest one drops off.
  const newest = lines.at(-1)?.messageId;
  const { box, onScroll } = useFollow<HTMLOListElement>(newest);
  const last = useRef<HTMLLIElement>(null);
  useEffect(() => {
    if (newest && last.current) return whenSeen(last.current, () => onSeen(newest));
  }, [newest, onSeen]);
  return (
    <>
      <ol className="lobbychat__lines" ref={box} role="log" onScroll={onScroll}>
        {lines.map((l) => (
          <li key={l.messageId} ref={l.messageId === newest ? last : undefined} className={l.playerId === state.handle ? "is-me" : undefined} title={clock(l.sentAtUtc)}>
            <button className="lobbychat__who" onClick={() => onOpen(l.playerId)}>
              <Name handle={l.playerId} />
            </button>
            {l.text}
          </li>
        ))}
        {!lines.length && <li className="lobbychat__empty">还没有人说话。</li>}
      </ol>
      <form className="lobbychat__send" onSubmit={submit}>
        <input className="input" value={text} placeholder="说点什么" aria-label="大厅聊天" onChange={(e) => setText(e.target.value)} />
        <button className="btn btn--small" type="submit" disabled={sending || !text.trim()}>
          发送
        </button>
      </form>
    </>
  );
}

/**
 * Invitations to this player, over whatever screen they are on. Each one counts down from when it was sent and
 * can be answered at once: two friends asking at nearly the same time both show, oldest first.
 */
export function InviteNotice({ state }: { state: ClientState }) {
  const newest = state.invites.at(-1)?.inviteId;
  useEffect(() => {
    if (newest) cue("attention");
  }, [newest]);
  if (!state.invites.length) return null;
  return (
    <div className="invites">
      {state.invites.map((invite) => (
        <InviteCard key={invite.inviteId} invite={invite} sender={state.online?.find((p) => p.handle === invite.from)} />
      ))}
    </div>
  );
}

/** The sealed sets' names by code, read when `wanted`; a code stands in until they arrive. */
function useSetNames(wanted: boolean) {
  const [names, setNames] = useState<Record<string, string>>({});
  useEffect(() => {
    if (!wanted) return;
    let alive = true;
    void client.listSealedSets().then((list) => alive && list && setNames(Object.fromEntries(list.map((s) => [s.setCode, s.name]))));
    return () => {
      alive = false;
    };
  }, [wanted]);
  return names;
}

function InviteCard({ invite, sender }: { invite: IncomingInvite; sender?: OnlinePlayer }) {
  // The bar draws itself. The alternative text ticks against the real deadline, even without animations.
  const seconds = useSecondsLeft(invite.deadline);
  const [left] = useState(() => Math.max(0, invite.deadline - Date.now()));
  const [answering, setAnswering] = useState(false);
  const id = `invite-${invite.inviteId}`;
  const from = useNameOf()(invite.from);
  const answer = (accept: boolean) => {
    setAnswering(true);
    void client.respondInvite(invite.inviteId, accept);
  };
  const sets = useSetNames(invite.options.format === "sealed");
  // A keyboard player lands on 接受 when the invitation arrives, unless they are typing somewhere (P1-14).
  const accept = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    const at = document.activeElement;
    const typing = at instanceof HTMLElement && (at.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(at.tagName));
    if (!typing) accept.current?.focus({ preventScroll: true });
  }, []);
  return (
    <div className="invite" role="alertdialog" aria-labelledby={`${id}-title`} aria-describedby={`${id}-rules`}>
      <Avatar cardNo={sender?.avatarCardNo} name={from} size={44} />
      <div className="invite__text">
        <strong id={`${id}-title`} title={from === invite.from ? undefined : invite.from}>
          {invite.rematch ? `${from} 想再来一场` : `${from} 邀请你对战`}
        </strong>
        <span id={`${id}-rules`}>
          {inviteTerms(invite.options, (code) => sets[code] ?? code)}
          <span className="invite__seconds">剩 {seconds} 秒</span>
        </span>
      </div>
      <div className="invite__actions">
        <button ref={accept} className="btn btn--primary" disabled={answering} onClick={() => answer(true)}>
          接受
        </button>
        <button className="btn btn--ghost" disabled={answering} onClick={() => answer(false)}>
          拒绝
        </button>
      </div>
      <i className="invite__time" style={{ animationDuration: `${left}ms`, ["--from" as string]: left / 30_000 }} aria-hidden />
    </div>
  );
}
