import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { client, type ClientState, type IncomingInvite, type OnlinePlayer } from "../net/client";
import { openingTag, type OpeningRule } from "../game/opening";
import { cue } from "../game/sound";
import { Avatar, tierClass } from "./Profile";
import { BestOfPicker, RulePicker } from "./Pickers";

// Players who can be invited come first, then those searching, then those in a match.
const ORDER = ["LOBBY", "MATCHMAKING", "IN_MATCH"];
const BUSY: Record<string, string> = { MATCHMAKING: "匹配中", IN_MATCH: "对局中" };

/** Whole seconds until `deadline` (this browser's clock), redrawn every second while there is one. */
function useSecondsLeft(deadline: number | undefined) {
  const [, tick] = useState(0);
  useEffect(() => {
    if (!deadline) return;
    const timer = setInterval(() => tick((n) => n + 1), 1000);
    return () => clearInterval(timer);
  }, [deadline]);
  return deadline ? Math.max(0, Math.ceil((deadline - Date.now()) / 1000)) : 0;
}

/**
 * The lobby's social column (#1083): who else is signed in, with an invitation to a friend room for anyone in the
 * lobby, and the lobby's shared chat. Absent for a server without it.
 */
export function SocialPanel({ state, onOpen }: { state: ClientState; onOpen: (handle: string) => void }) {
  if (!state.online) return null;
  return (
    <aside className="social" aria-label="在线玩家和大厅聊天">
      <OnlineList state={state} online={state.online} onOpen={onOpen} />
      <LobbyChat state={state} onOpen={onOpen} />
    </aside>
  );
}

function OnlineList({ state, online, onOpen }: { state: ClientState; online: OnlinePlayer[]; onOpen: (handle: string) => void }) {
  const [inviting, setInviting] = useState<string | null>(null);
  const outgoing = state.outgoing;
  const left = useSecondsLeft(outgoing?.deadline);
  // Searching for a match, this player is busy too; the server would refuse.
  const free = state.phase === "lobby";
  const others = online
    .filter((p) => p.handle !== state.handle)
    .sort((a, b) => ORDER.indexOf(a.status) - ORDER.indexOf(b.status) || a.handle.localeCompare(b.handle));
  return (
    <section className="online">
      <h2>
        在线 <b>{online.length}</b>
      </h2>
      {others.length ? (
        <ul className="online__list">
          {others.map((p) => (
            <li key={p.handle} className={p.status === "LOBBY" ? undefined : "is-busy"}>
              <button className="online__who" onClick={() => onOpen(p.handle)}>
                <Avatar cardNo={p.avatarCardNo} name={p.handle} size={28} />
                <span className="online__name">{p.handle}</span>
                <span className={tierClass(p.tier)}>{p.tier}</span>
              </button>
              {outgoing?.to === p.handle ? (
                <span className="online__wait">
                  等 {left} 秒
                  <button className="btn btn--ghost btn--small" onClick={() => void client.cancelInvite()}>
                    收回
                  </button>
                </span>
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
              {inviting === p.handle && p.status === "LOBBY" && !outgoing && <InviteForm to={p.handle} onDone={() => setInviting(null)} />}
            </li>
          ))}
        </ul>
      ) : (
        <p className="online__alone">现在只有你在线。</p>
      )}
    </section>
  );
}

/** The friend-room rules an invitation proposes; the invited player sees them before answering. */
function InviteForm({ to, onDone }: { to: string; onDone: () => void }) {
  const [rule, setRule] = useState<OpeningRule>("STANDARD");
  const [bestOf, setBestOf] = useState<1 | 3>(1);
  const [sending, setSending] = useState(false);
  return (
    <form
      className="online__invite"
      onSubmit={(e) => {
        e.preventDefault();
        setSending(true);
        void client.invite(to, { openingRule: rule, bestOf }).then(() => {
          setSending(false);
          onDone();
        });
      }}
    >
      <RulePicker value={rule} onChange={setRule} />
      <BestOfPicker value={bestOf} onChange={setBestOf} />
      <button className="btn btn--primary btn--small" type="submit" disabled={sending}>
        邀请 {to} 对战
      </button>
    </form>
  );
}

const clock = (iso: string) => new Date(iso).toLocaleTimeString("zh-CN", { hour: "2-digit", minute: "2-digit" });

/** The lobby's shared chat. It follows the newest line unless the player has scrolled up to read. */
function LobbyChat({ state, onOpen }: { state: ClientState; onOpen: (handle: string) => void }) {
  const [text, setText] = useState("");
  const [sending, setSending] = useState(false);
  const list = useRef<HTMLOListElement>(null);
  const atEnd = useRef(true);
  const lines = state.lobbyChat;
  useLayoutEffect(() => {
    const el = list.current;
    if (el && atEnd.current) el.scrollTop = el.scrollHeight;
  }, [lines.length]);
  const send = async () => {
    const line = text.trim();
    if (!line || sending) return;
    setSending(true);
    atEnd.current = true;
    if (await client.sendLobbyChat(line)) setText("");
    setSending(false);
  };
  return (
    <section className="lobbychat">
      <h2>大厅聊天</h2>
      <ol
        className="lobbychat__lines"
        ref={list}
        role="log"
        onScroll={(e) => {
          const el = e.currentTarget;
          atEnd.current = el.scrollHeight - el.scrollTop - el.clientHeight < 24;
        }}
      >
        {lines.map((l) => (
          <li key={l.messageId} className={l.playerId === state.handle ? "is-me" : undefined} title={clock(l.sentAtUtc)}>
            <button className="lobbychat__who" onClick={() => onOpen(l.playerId)}>
              {l.playerId}
            </button>
            {l.text}
          </li>
        ))}
        {!lines.length && <li className="lobbychat__empty">还没有人说话。</li>}
      </ol>
      <form
        className="lobbychat__send"
        onSubmit={(e) => {
          e.preventDefault();
          void send();
        }}
      >
        <input className="input" value={text} maxLength={40} placeholder="说点什么" aria-label="大厅聊天" onChange={(e) => setText(e.target.value)} />
        <button className="btn btn--small" type="submit" disabled={sending || !text.trim()}>
          发送
        </button>
      </form>
    </section>
  );
}

/**
 * An invitation to this player, over whatever screen they are on. The bar along its foot runs out with the
 * invitation; several arrive one after another.
 */
export function InviteNotice({ state }: { state: ClientState }) {
  const invite = state.invites[0];
  useEffect(() => {
    if (invite) cue("attention");
  }, [invite?.inviteId]);
  if (!invite) return null;
  return <InviteCard key={invite.inviteId} invite={invite} sender={state.online?.find((p) => p.handle === invite.from)} />;
}

function InviteCard({ invite, sender }: { invite: IncomingInvite; sender?: OnlinePlayer }) {
  // Read once: the bar animates from here to empty by itself.
  const [left] = useState(() => Math.max(0, invite.deadline - Date.now()));
  const [answering, setAnswering] = useState(false);
  const answer = (accept: boolean) => {
    setAnswering(true);
    void client.respondInvite(invite.inviteId, accept);
  };
  const rules = [openingTag(invite.options.openingRule) ?? "标准开局", invite.options.bestOf === 3 ? "三局两胜" : "单局"].join("，");
  return (
    <div className="invite" role="alertdialog" aria-labelledby="invite-title" aria-describedby="invite-rules">
      <Avatar cardNo={sender?.avatarCardNo} name={invite.from} size={44} />
      <div className="invite__text">
        <strong id="invite-title">{invite.from} 邀请你对战</strong>
        <span id="invite-rules">{rules}</span>
      </div>
      <div className="invite__actions">
        <button className="btn btn--primary" disabled={answering} onClick={() => answer(true)}>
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
