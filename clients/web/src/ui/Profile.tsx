import { useEffect, useMemo, useRef, useState, type CSSProperties } from "react";
import { useDialogFocus } from "./useDialogFocus";
import { client } from "../net/client";
import { smallArt } from "../game/art";
import { cardInfo, cardName, useCards } from "../game/cards";
import { avatarChoices, form, tierClass } from "../game/profile";
import type { Ladder, PlayerLegend, PlayerMatch, PlayerProfile } from "../game/types";
import { MatchHistory } from "./MatchHistory";
import { Name, noteNames, useDisplayName } from "./Name";
import { sameName } from "../game/names";
import { RatingChart } from "./RatingChart";

export { tierClass };

const base = (server: string) => server.replace(/\/$/, "");
const get = <T,>(server: string, path: string) =>
  fetch(base(server) + path).then((r) => (r.ok ? (r.json() as Promise<T>) : Promise.reject(r.status)));

export const MODE_NAME: Record<string, string> = { ranked: "排位", quick: "快速", friend: "好友", sealed: "现开", draft: "轮抽", practice: "人机练习", tournament: "小比赛" };

/** "2026-12" → "12 月". */
export const seasonName = (id: string) => `${Number(id.slice(5)) || id} 月`;

export const when = (iso: string) => {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? "" : d.toLocaleString("zh-CN", { month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" });
};

export const signed = (n: number) => (n > 0 ? `+${n}` : `${n}`);

/** A player's picture: the art of the card they chose, or the first letter of their name. */
export function Avatar({ cardNo, name, size = 32 }: { cardNo?: string | null; name: string; size?: number }) {
  useCards();
  const art = cardInfo(cardNo)?.image;
  return (
    <span className="avatar" style={{ width: size, height: size, fontSize: size * 0.46 }} aria-hidden>
      {art ? <img src={smallArt(art)} alt="" loading="lazy" decoding="async" draggable={false} /> : [...name][0]?.toUpperCase()}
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
    fill(
      get<PlayerProfile>(server, `/players/${who}`).then((p) => {
        noteNames([p]);
        return p;
      }),
      setProfile,
    );
    fill(get<PlayerMatch[]>(server, `/players/${who}/matches?limit=8`), setMatches);
    fill(
      get<Ladder>(server, `/ladder?limit=50&me=${who}`).then((l) => {
        // The ladder names each player (#1265): no lookup for them.
        client.noteNames([...l.entries, ...(l.me ? [l.me] : [])].map((e) => ({ handle: e.playerId, displayName: e.displayName })));
        return l;
      }),
      setLadder,
    );
    return () => {
      alive = false;
    };
  }, [server, handle, version]);
  return { profile, matches, ladder };
}

/** One finished match from the player's side: result, opponent, both legends, then the rating change or the mode. One an admin voided counts for nothing. */
export function MatchRow({ m }: { m: PlayerMatch }) {
  const legends = m.myLegendCardNo || m.opponentLegendCardNo ? `${cardName(m.myLegendCardNo)} 对 ${cardName(m.opponentLegendCardNo)}` : "";
  const games = m.myGameWins != null && m.opponentGameWins != null ? `${m.myGameWins}:${m.opponentGameWins}` : null;
  return (
    <li className="match">
      <span className={m.voided ? "muted" : m.won ? "records__win" : "records__loss"}>{m.voided ? "作废" : m.won ? "胜" : "负"}</span>
      <span className="match__who">
        <span className="records__opp">{m.mode === "practice" ? "电脑" : m.opponent ? <Name handle={m.opponent} /> : "—"}</span>
        {legends && <small className="muted">{legends}</small>}
      </span>
      <span className="match__end">
        {m.ratingDelta != null && !m.voided ? (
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

/** friend; asking: they asked this player; asked: this player asked them; none. */
export type Friendship = "friend" | "asking" | "asked" | "none";

/** The newest decks this player published to the plaza (#1107, by author since #1256). */
async function publishedBy(server: string, handle: string) {
  const query = new URLSearchParams({ author: handle, sort: "new", limit: "6" });
  const page: { items: PlazaDeck[] } = await get(server, `/decks/plaza?${query}`);
  return page.items;
}
type PlazaDeck = { id: string; title: string; author: string; legendCardNo: string; matches: number; wins: number; winRate: number | null };

const percent = (wins: number, games: number) => (games ? `${Math.round((wins / games) * 100)}%` : "—");

/**
 * A player's page over the lobby. The head carries the picture, tier, rating and place; under it this season's ranked
 * record, the last ten results and every match played. The left column follows the season: the rating line and the
 * latest matches. The right one sums the player up: legends, modes and the decks they published. On their own page
 * the player can change the picture to any official card.
 */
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
  const [decks, setDecks] = useState<PlazaDeck[]>([]);
  const [failed, setFailed] = useState(false);
  const [picking, setPicking] = useState(false);
  const [history, setHistory] = useState(false);
  // A replay of one of the matches fills the screen; the sheet keeps its place in the history under it.
  const [watching, setWatching] = useState(false);
  useEffect(() => {
    const who = encodeURIComponent(handle);
    let alive = true;
    // Every part shows as soon as it arrives (P1-11); the extras just stay away when their read fails.
    get<PlayerProfile>(server, `/players/${who}`).then(
      (p) => {
        noteNames([p]);
        if (alive) setProfile(p);
      },
      () => alive && setFailed(true),
    );
    get<PlayerMatch[]>(server, `/players/${who}/matches?limit=20`).then((m) => alive && setMatches(m), () => alive && setMatches("failed"));
    get<PlayerLegend[]>(server, `/players/${who}/legends`).then((l) => alive && setLegends(l.filter((x) => x.legendCardNo)), () => undefined);
    publishedBy(server, handle).then((d) => alive && setDecks(d), () => undefined);
    return () => {
      alive = false;
    };
  }, [server, handle]);
  useEffect(() => {
    // A replay open over the history takes Esc itself.
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && !watching && (picking ? setPicking(false) : history ? setHistory(false) : onClose());
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [picking, history, watching, onClose]);

  const choose = async (cardNo: string | null) => {
    if (await client.setAvatar(cardNo)) {
      setProfile((p) => (p ? { ...p, avatarCardNo: cardNo } : p));
      setPicking(false);
      onChanged();
    }
  };
  const sheet = useRef<HTMLDivElement>(null);
  useDialogFocus(sheet);
  const art = cardInfo(profile?.avatarCardNo)?.image;
  // The nickname leads; the handle, which logins and friend requests use, shows under it when it differs.
  const name = useDisplayName(handle);

  return (
    <div ref={sheet} className="profile" role="dialog" aria-modal aria-label={`${name} 的资料`} onClick={onClose}>
      <div className={`profile__box${watching ? " profile__box--replay" : ""}`} onClick={(e) => e.stopPropagation()}>
        {!watching && (
        <header className="profile__head">
          {art && <img className="profile__backdrop" src={art} alt="" aria-hidden decoding="async" />}
          {own ? (
            <button className="profile__face" aria-label="换头像" aria-expanded={picking} onClick={() => setPicking(!picking)}>
              <Avatar cardNo={profile?.avatarCardNo} name={name} size={88} />
            </button>
          ) : (
            <Avatar cardNo={profile?.avatarCardNo} name={name} size={88} />
          )}
          <div className="profile__who">
            <h2>{name}</h2>
            {!sameName(name, handle) && <span className="profile__handle">{handle}</span>}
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
        )}

        {picking ? (
          <AvatarPicker current={profile?.avatarCardNo ?? null} name={handle} onPick={(c) => void choose(c)} />
        ) : history ? (
          <MatchHistory handle={handle} own={own} onBack={() => setHistory(false)} onWatch={setWatching} />
        ) : failed ? (
          <p className="muted">资料没有读到，请稍后再试。</p>
        ) : (
          profile && <ProfileBody profile={profile} matches={matches} legends={legends} decks={decks} own={own} onHistory={() => setHistory(true)} />
        )}
      </div>
    </div>
  );
}

function ProfileBody({
  profile,
  matches,
  legends,
  decks,
  own,
  onHistory,
}: {
  profile: PlayerProfile;
  matches: PlayerMatch[] | "failed" | null;
  legends: PlayerLegend[];
  decks: PlazaDeck[];
  own: boolean;
  onHistory: () => void;
}) {
  const s = profile.season;
  const list = Array.isArray(matches) ? matches : [];
  const run = profile.streak;
  const recent = form(list);
  const points = profile.ratingHistory.map((p) => p.rating);
  return (
    <div className="profile__body">
      <dl className="profile__stats">
        <div>
          <dt>{seasonName(s.id)}排位</dt>
          <dd>
            <b className="records__win">{s.wins}</b> 胜 <b className="records__loss">{s.losses}</b> 负
          </dd>
        </div>
        <div>
          <dt>排位胜率</dt>
          <dd>
            <b>{percent(s.wins, s.wins + s.losses)}</b>
          </dd>
        </div>
        {profile.totalMatches > 0 && (
          <div>
            <dt>近 {recent.length || 10} 局</dt>
            <dd className="profile__form">
              {run && (
                <b className={run.won ? "records__win" : "records__loss"}>
                  {run.count} {run.won ? "连胜" : "连败"}
                </b>
              )}
              <span className="pips" aria-label={recent.map((m) => (m.won ? "胜" : "负")).join("")}>
                {recent.map((m) => (
                  <i key={m.roomId + m.finishedAtUtc} className={m.won ? "pip pip--win" : "pip pip--loss"} title={`${when(m.finishedAtUtc)} ${m.won ? "胜" : "负"} ${m.opponent ?? ""}`} />
                ))}
              </span>
            </dd>
          </div>
        )}
        <div>
          <dt>全部对局</dt>
          <dd>
            <b>{profile.totalMatches}</b> 局 <span className="muted">胜率 {percent(profile.wins, profile.totalMatches)}</span>
          </dd>
        </div>
      </dl>

      <div className="profile__cols">
        <div className="profile__col">
          {points.length > 1 && (
            <section>
              <h3>{seasonName(s.id)}段位分</h3>
              <RatingChart points={points} />
            </section>
          )}
          <section className="profile__recent">
            <div className="profile__section-head">
              <h3>最近对局</h3>
              <button className="btn btn--ghost btn--small" onClick={onHistory}>
                {own ? "我的过往对局" : "过往对局"}
              </button>
            </div>
            {matches === "failed" ? (
              <p className="muted small">战绩没有读到，请稍后再试。</p>
            ) : list.length ? (
              <ul className="records__list">
                {list.slice(0, 10).map((m) => (
                  <MatchRow key={m.roomId + m.finishedAtUtc} m={m} />
                ))}
              </ul>
            ) : (
              matches && <p className="muted small">还没有打完的对局。</p>
            )}
          </section>
        </div>
        <div className="profile__col">
          {legends.length > 0 && (
            <section>
              <h3>常用传奇</h3>
              <ul className="profile__rows">
                {legends.slice(0, 6).map((l) => (
                  <li key={l.legendCardNo}>
                    <Avatar cardNo={l.legendCardNo} name={cardName(l.legendCardNo)} size={36} />
                    <span className="profile__name">{cardName(l.legendCardNo)}</span>
                    <span className="muted">{l.matches} 局</span>
                    <Rate wins={l.wins} games={l.matches} />
                  </li>
                ))}
              </ul>
            </section>
          )}
          {profile.modes.length > 0 && (
            <section>
              <h3>各模式</h3>
              <ul className="profile__rows profile__rows--plain">
                {profile.modes.map((m) => (
                  <li key={m.mode}>
                    <span className="profile__name">{MODE_NAME[m.mode] ?? "早期对局"}</span>
                    <span className="muted">
                      {m.wins} 胜 {m.matches - m.wins} 负
                    </span>
                    <Rate wins={m.wins} games={m.matches} />
                  </li>
                ))}
              </ul>
            </section>
          )}
          {decks.length > 0 && (
            <section>
              <h3>公开的卡组</h3>
              <ul className="profile__rows">
                {decks.slice(0, 6).map((d) => (
                  <li key={d.id}>
                    <Avatar cardNo={d.legendCardNo} name={cardName(d.legendCardNo)} size={36} />
                    <span className="profile__name">{d.title}</span>
                    <span className="muted">用过 {d.matches} 次</span>
                    {d.winRate == null ? <span /> : <Rate wins={d.wins} games={d.matches} />}
                  </li>
                ))}
              </ul>
            </section>
          )}
        </div>
      </div>
    </div>
  );
}

/** A win rate as a number over a thin bar, so a column of them compares at a glance. */
function Rate({ wins, games }: { wins: number; games: number }) {
  const share = games ? wins / games : 0;
  return (
    <span className="rate">
      <b>{percent(wins, games)}</b>
      <i style={{ "--share": `${Math.round(share * 100)}%` } as CSSProperties} />
    </span>
  );
}

/**
 * The picture to choose: any official card (#1256). It opens on the legends and the plain letter; typing searches
 * every card by name or number.
 */
export function AvatarPicker({ current, name, onPick }: { current: string | null; name: string; onPick: (cardNo: string | null) => void }) {
  const cards = useCards();
  const [query, setQuery] = useState("");
  const choices = useMemo(() => avatarChoices(cards, query), [cards, query]);
  return (
    <div className="picker">
      <input className="input picker__search" type="search" placeholder="搜索任意卡牌" aria-label="搜索卡牌" value={query} onChange={(e) => setQuery(e.target.value)} />
      {!query.trim() && (
        <button className={`picker__item${current == null ? " is-on" : ""}`} title="名字首字" onClick={() => onPick(null)}>
          <Avatar name={name} size={56} />
        </button>
      )}
      {choices.map(([no, label]) => (
        <button key={no} className={`picker__item${current === no ? " is-on" : ""}`} title={`${label} ${no}`} onClick={() => onPick(no)}>
          <Avatar cardNo={no} name={label} size={56} />
        </button>
      ))}
      {query.trim() && !choices.length && <p className="muted small picker__none">没有找到这张卡。</p>}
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
