import { useEffect, useMemo, useRef, useState } from "react";
import { useDialogFocus } from "./useDialogFocus";
import { client } from "../net/client";
import { cardInfo, cardName, useCards } from "../game/cards";
import type { Ladder, PlayerLegend, PlayerMatch, PlayerProfile } from "../game/types";
import { MatchHistory } from "./MatchHistory";

const base = (server: string) => server.replace(/\/$/, "");
const get = <T,>(server: string, path: string) =>
  fetch(base(server) + path).then((r) => (r.ok ? (r.json() as Promise<T>) : Promise.reject(r.status)));

/** Ladder tiers from lowest to highest (#1076); the class colours each so a column of them reads at a glance. */
const TIERS = ["黑铁", "青铜", "白银", "黄金", "铂金", "钻石", "大师", "王者"];
export const tierClass = (tier: string) => `tier tier--${Math.max(0, TIERS.indexOf(tier))}`;

export const MODE_NAME: Record<string, string> = { ranked: "排位", quick: "快速", friend: "好友", sealed: "现开", practice: "人机练习", tournament: "小比赛" };

/** "2026-12" → "12 月". */
export const seasonName = (id: string) => `${Number(id.slice(5)) || id} 月`;

export const when = (iso: string) => {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? "" : d.toLocaleString("zh-CN", { month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" });
};

export const signed = (n: number) => (n > 0 ? `+${n}` : `${n}`);

/** A player's picture: the art of the legend print they chose, or the first letter of their name. */
export function Avatar({ cardNo, name, size = 32 }: { cardNo?: string | null; name: string; size?: number }) {
  useCards();
  const art = cardInfo(cardNo)?.image;
  return (
    <span className="avatar" style={{ width: size, height: size, fontSize: size * 0.46 }} aria-hidden>
      {art ? <img src={art} alt="" loading="lazy" decoding="async" draggable={false} /> : [...name][0]?.toUpperCase()}
    </span>
  );
}

/** The lobby's data: this player's profile and recent matches, and this season's ladder. Each is null until it arrives. */
export function useLobbyRecords(server: string, handle: string, version: number) {
  const [profile, setProfile] = useState<PlayerProfile | null>(null);
  const [matches, setMatches] = useState<PlayerMatch[]>([]);
  const [ladder, setLadder] = useState<Ladder | null>(null);
  useEffect(() => {
    const who = encodeURIComponent(handle);
    let alive = true;
    // Each read fills its own part as soon as it arrives; a slow ladder does not hold up the record (P1-11).
    const fill = <T,>(read: Promise<T>, set: (value: T) => void) => void read.then((value) => alive && set(value)).catch(() => undefined);
    fill(get<PlayerProfile>(server, `/players/${who}`), setProfile);
    fill(get<PlayerMatch[]>(server, `/players/${who}/matches?limit=8`), setMatches);
    fill(get<Ladder>(server, `/ladder?limit=50&me=${who}`), setLadder);
    return () => {
      alive = false;
    };
  }, [server, handle, version]);
  return { profile, matches, ladder };
}

/** One finished match from the player's side: result, opponent, both legends, then the rating change or the mode. */
export function MatchRow({ m }: { m: PlayerMatch }) {
  const legends = m.myLegendCardNo || m.opponentLegendCardNo ? `${cardName(m.myLegendCardNo)} 对 ${cardName(m.opponentLegendCardNo)}` : "";
  const games = m.myGameWins != null && m.opponentGameWins != null ? `${m.myGameWins}:${m.opponentGameWins}` : null;
  return (
    <li className="match">
      <span className={m.won ? "records__win" : "records__loss"}>{m.won ? "胜" : "负"}</span>
      <span className="match__who">
        <span className="records__opp">{m.mode === "practice" ? "电脑" : (m.opponent ?? "—")}</span>
        {legends && <small className="muted">{legends}</small>}
      </span>
      <span className="match__end">
        {m.ratingDelta != null ? (
          <span className={`records__score ${m.ratingDelta >= 0 ? "records__win" : "records__loss"}`}>{signed(m.ratingDelta)}</span>
        ) : (
          <span className="muted">{MODE_NAME[m.mode ?? ""] ?? ""}</span>
        )}
        {games && <b>{games}</b>}
      </span>
      <span className="muted">{when(m.finishedAtUtc)}</span>
    </li>
  );
}

/**
 * A player's card over the lobby: picture, tier, rating and place, this season's ranked record, the legends they
 * play most and their last 20 matches. On their own card the player can change the picture to any legend print.
 */
/** friend; asking: they asked this player; asked: this player asked them; none. */
export type Friendship = "friend" | "asking" | "asked" | "none";

export function ProfileSheet({
  server,
  handle,
  own,
  friendship,
  onTalk,
  onClose,
  onChanged,
}: {
  server: string;
  handle: string;
  own: boolean;
  friendship?: Friendship;
  onTalk?: () => void;
  onClose: () => void;
  onChanged: () => void;
}) {
  useCards();
  const [profile, setProfile] = useState<PlayerProfile | null>(null);
  // null until read; "failed" when the read failed, which is not the same as no matches yet (P1-11).
  const [matches, setMatches] = useState<PlayerMatch[] | "failed" | null>(null);
  const [legends, setLegends] = useState<PlayerLegend[]>([]);
  const [failed, setFailed] = useState(false);
  const [picking, setPicking] = useState(false);
  const [history, setHistory] = useState(false);
  useEffect(() => {
    const who = encodeURIComponent(handle);
    let alive = true;
    // The profile, the matches and the legends each show as soon as they arrive (P1-11).
    get<PlayerProfile>(server, `/players/${who}`).then((p) => alive && setProfile(p), () => alive && setFailed(true));
    get<PlayerMatch[]>(server, `/players/${who}/matches?limit=20`).then((m) => alive && setMatches(m), () => alive && setMatches("failed"));
    get<PlayerLegend[]>(server, `/players/${who}/legends`).then((l) => alive && setLegends(l), () => undefined);
    return () => {
      alive = false;
    };
  }, [server, handle]);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && (picking ? setPicking(false) : history ? setHistory(false) : onClose());
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [picking, history, onClose]);

  const choose = async (cardNo: string | null) => {
    if (await client.setAvatar(cardNo)) {
      setProfile((p) => (p ? { ...p, avatarCardNo: cardNo } : p));
      setPicking(false);
      onChanged();
    }
  };
  const s = profile?.season;
  const sheet = useRef<HTMLDivElement>(null);
  useDialogFocus(sheet);

  return (
    <div ref={sheet} className="profile" role="dialog" aria-modal aria-label={`${handle} 的资料`} onClick={onClose}>
      <div className="profile__box" onClick={(e) => e.stopPropagation()}>
        <header className="profile__head">
          {own ? (
            <button className="profile__face" aria-label="换头像" aria-expanded={picking} onClick={() => setPicking(!picking)}>
              <Avatar cardNo={profile?.avatarCardNo} name={handle} size={72} />
            </button>
          ) : (
            <Avatar cardNo={profile?.avatarCardNo} name={handle} size={72} />
          )}
          <div className="profile__who">
            <h2>{handle}</h2>
            {profile && (
              <p>
                <span className={tierClass(profile.tier)}>{profile.tier}</span>
                <b className="profile__rating">{profile.rating}</b>
                {profile.rank != null && <span className="muted">第 {profile.rank} 名</span>}
              </p>
            )}
          </div>
          {!own && friendship && <FriendActions handle={handle} friendship={friendship} onTalk={onTalk} />}
          <button className="btn btn--ghost btn--small profile__close" onClick={onClose}>
            关闭
          </button>
        </header>

        {picking ? (
          <AvatarPicker current={profile?.avatarCardNo ?? null} name={handle} onPick={(c) => void choose(c)} />
        ) : history ? (
          <MatchHistory server={server} handle={handle} own={own} onBack={() => setHistory(false)} />
        ) : failed ? (
          <p className="muted">资料没有读到，请稍后再试。</p>
        ) : (
          profile && (
            <div className="profile__body">
              <dl className="profile__stats">
                <div>
                  <dt>{seasonName(s!.id)}排位</dt>
                  <dd>
                    <b className="records__win">{s!.wins}</b> 胜 <b className="records__loss">{s!.losses}</b> 负
                  </dd>
                </div>
                <div>
                  <dt>排位胜率</dt>
                  <dd>
                    <b>{s!.wins + s!.losses ? Math.round(s!.winRate * 100) : 0}%</b>
                  </dd>
                </div>
                <div>
                  <dt>全部对局</dt>
                  <dd>
                    <b>{profile.totalMatches}</b> 局
                  </dd>
                </div>
              </dl>
              {legends.length > 0 && (
                <section>
                  <h3>常用传奇</h3>
                  <ul className="profile__legends">
                    {legends.slice(0, 6).map((l) => (
                      <li key={l.legendCardNo}>
                        <Avatar cardNo={l.legendCardNo} name={cardName(l.legendCardNo)} size={36} />
                        <span>{cardName(l.legendCardNo)}</span>
                        <span className="muted">{l.matches} 局</span>
                        <b>{Math.round(l.winRate * 100)}%</b>
                      </li>
                    ))}
                  </ul>
                </section>
              )}
              <section>
                <div className="profile__section-head">
                  <h3>最近对局</h3>
                  <button className="btn btn--ghost btn--small" onClick={() => setHistory(true)}>
                    {own ? "我的过往对局" : "过往对局"}
                  </button>
                </div>
                {matches === "failed" ? (
                  <p className="muted small">战绩没有读到，请稍后再试。</p>
                ) : matches?.length ? (
                  <ul className="records__list">
                    {matches.map((m) => (
                      <MatchRow key={m.roomId + m.finishedAtUtc} m={m} />
                    ))}
                  </ul>
                ) : (
                  matches && <p className="muted small">还没有打完的对局。</p>
                )}
              </section>
            </div>
          )
        )}
      </div>
    </div>
  );
}

/** Each legend once (its first print in the catalog), by name, plus the plain letter. */
function AvatarPicker({ current, name, onPick }: { current: string | null; name: string; onPick: (cardNo: string | null) => void }) {
  const cards = useCards();
  const legends = useMemo(() => {
    const first = new Map<string, string>();
    for (const [no, c] of Object.entries(cards)) if (c.category === "传奇" && c.image && !first.has(c.name)) first.set(c.name, no);
    return [...first].sort(([a], [b]) => a.localeCompare(b, "zh-Hans-CN"));
  }, [cards]);
  return (
    <div className="picker">
      <button className={`picker__item${current == null ? " is-on" : ""}`} title="名字首字" onClick={() => onPick(null)}>
        <Avatar name={name} size={56} />
      </button>
      {legends.map(([legend, no]) => (
        <button key={no} className={`picker__item${current === no ? " is-on" : ""}`} title={legend} onClick={() => onPick(no)}>
          <Avatar cardNo={no} name={legend} size={56} />
        </button>
      ))}
    </div>
  );
}

/** Adding, answering or leaving a friendship from someone's card; a friend can be written to from here. */
function FriendActions({ handle, friendship, onTalk }: { handle: string; friendship: Friendship; onTalk?: () => void }) {
  const [busy, setBusy] = useState(false);
  const [arming, setArming] = useState(false);
  const run = async (action: Promise<void>) => {
    setBusy(true);
    await action;
    setBusy(false);
  };
  return (
    <div className="profile__friend">
      {friendship === "none" && (
        <button className="btn btn--primary btn--small" disabled={busy} onClick={() => void run(client.requestFriend(handle))}>
          加好友
        </button>
      )}
      {friendship === "asked" && <span className="muted small">已申请，等对方同意</span>}
      {friendship === "asking" && (
        <button className="btn btn--primary btn--small" disabled={busy} onClick={() => void run(client.respondFriend(handle, true))}>
          同意加好友
        </button>
      )}
      {friendship === "friend" && (
        <>
          {onTalk && (
            <button className="btn btn--small" onClick={onTalk}>
              私聊
            </button>
          )}
          <button
            className={`btn btn--small ${arming ? "btn--danger" : "btn--ghost"}`}
            disabled={busy}
            onBlur={() => setArming(false)}
            onClick={() => (arming ? void run(client.removeFriend(handle)) : setArming(true))}
          >
            {arming ? "再按一次删除" : "删除好友"}
          </button>
        </>
      )}
    </div>
  );
}
