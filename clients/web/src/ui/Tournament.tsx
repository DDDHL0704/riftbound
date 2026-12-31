import { useEffect, useState, type CSSProperties, type ReactNode } from "react";
import { client, watchRefusal, type ClientState, type OnlinePlayer } from "../net/client";
import { storeNow } from "../net/accountDecks";
import { newDeckFrom, saveDeck, useCustomDecks } from "../game/decks";
import { sideboardDeckProblem } from "../game/opening";
import type { PreconstructedDeck, TournamentDetail, TournamentMatchTarget, TournamentPairing, TournamentStanding, TournamentSummary } from "../game/types";
import { Countdown } from "./Countdown";
import { chosenDeckId, DeckGrid, deckProblem, rememberDeck } from "./DeckShelf";
import { LoadFailed } from "./lobby/RoomWall";
import { Name, useNameOf } from "./Name";
import { Seg, Switch } from "./Pickers";
import { Avatar, tierClass } from "./Profile";

/*
 * Small tournaments (D line, TournamentContracts.cs): any account starts one, players enter with a deck their
 * account stores, the organizer starts it, and the server pairs every round, opens the rooms and records the
 * results. The web shows them as cards in the lobby tray, each on its own page, and leads each player into their room.
 */

const FORMAT_NAME: Record<string, string> = { Swiss: "瑞士轮", SingleElimination: "单败淘汰" };
const GAME_NAME: Record<string, string> = { Constructed: "构筑单局", ConstructedBestOfThree: "构筑三局两胜", Sealed: "现开" };
// How a table ended other than by playing it out (TournamentResultReason).
const REASON_NAME: Record<string, string> = { NoShow: "缺席", Withdrawal: "退赛", Disconnect: "掉线", Bye: "轮空", Vacant: "空签", RecoveryIncompatible: "版本不兼容" };
const MIN_PLAYERS = 4;
const CAPACITY = [4, 16] as const;
const TITLE_MAX = 40;

export const tournamentRules = (t: TournamentSummary) => `${FORMAT_NAME[t.format] ?? t.format} · ${GAME_NAME[t.gameFormat] ?? t.gameFormat}`;

/** A tournament its organizer called off before it began (the server's status for it starts with Cancel). */
const cancelled = (t: TournamentSummary) => /^cancel/i.test(t.status);

export function stage(t: TournamentSummary) {
  if (t.status === "Registration") return `${t.entrants}/${t.capacity} 人报名`;
  if (t.status === "Running") return `第 ${t.currentRound}/${t.totalRounds} 轮`;
  return cancelled(t) ? "已取消" : "已结束";
}

const checkTable = () => void client.checkTournament();

/**
 * The room this player is due in: who against, the way in, and the one time that counts now. The time to arrive does
 * until they have been there; away from the table since, they lose unless they are back in time, or ready in time where
 * that comes first. Once it has run out the way in may be gone: `onEnd` asks the server again. `onLost`: the room cannot
 * be opened any more.
 */
export function TournamentCall({ target, disabled, className = "", onEnd = checkTable, onLost }: { target: TournamentMatchTarget; disabled?: boolean; className?: string; onEnd?: () => void; onLost?: () => void }) {
  const { entered, arrivalDeadline, disconnectDeadline: backBy } = target;
  // The server leaves it standing while a game is on.
  const readyBy = target.hasStarted === false ? target.preparationDeadline : null;
  const readyFirst = readyBy && !(backBy && Date.parse(backBy) <= Date.parse(readyBy));
  return (
    <div className={`tcall ${className}`}>
      <span className="tcall__round">第 {target.round} 轮</span>
      <span>
        对手 <b>{target.opponent ? <Name handle={target.opponent} /> : "—"}</b>
      </span>
      {!entered ? (
        <Countdown until={arrivalDeadline} over="到场时间已过" onEnd={onEnd}>
          {" 内进房"}
        </Countdown>
      ) : readyFirst ? (
        <Countdown until={readyBy} onEnd={onEnd}>
          {" 内准备"}
        </Countdown>
      ) : (
        <Countdown until={backBy} late={60} onEnd={onEnd}>
          {" 内回房，否则判负"}
        </Countdown>
      )}
      <button className="btn btn--primary btn--small" disabled={disabled} onClick={() => void client.joinTournamentMatch(target).then((code) => code === "TOURNAMENT_RECOVERY_INCONSISTENT" && onLost?.())}>
        {entered ? "回到对局" : "进入对局"}
      </button>
    </div>
  );
}

/**
 * The tournaments the lobby shows: open and running ones, then the three latest finished, whose standings stay worth a
 * look. A called-off tournament leaves the list. Read again on every notice, several at once only once, and after a
 * dropped connection, which misses them. A read that failed leaves the list as it was, until `retry` or the next one.
 */
export function useTournaments() {
  const [list, setList] = useState<TournamentSummary[]>([]);
  const [failed, setFailed] = useState(false);
  const [tries, setTries] = useState(0);
  useEffect(() => {
    let alive = true;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let reads = 0;
    const read = () => {
      const mine = ++reads;
      void client.lobbyTournaments(3).then((all) => {
        if (!alive || mine !== reads) return;
        setFailed(!all);
        if (all) setList(all);
      });
    };
    read();
    const off = client.onTournament(() => {
      clearTimeout(timer);
      timer = setTimeout(read, 200);
    });
    const offSignedIn = client.onSignedIn(read);
    return () => {
      alive = false;
      clearTimeout(timer);
      off();
      offSignedIn();
    };
  }, [tries]);
  return { list, failed, retry: () => setTries((n) => n + 1) };
}

/** The lobby tray's 小比赛 panel: tournaments as a wall of cards, and a card that starts one. */
export function TournamentTray({
  hidden,
  disabled,
  read: { list, failed, retry },
  deck,
  online,
  onOpen,
}: {
  hidden: boolean;
  disabled: boolean;
  read: ReturnType<typeof useTournaments>;
  /** The lobby's chosen deck, entered with when it is one of this account's own and fits the tournament. */
  deck?: PreconstructedDeck;
  online: OnlinePlayer[] | null;
  onOpen: (id: string) => void;
}) {
  // Who entered and what this player may do, for the tournaments taking entries; each is read again when it changes.
  const [details, setDetails] = useState<Record<string, TournamentDetail>>({});
  const [busy, setBusy] = useState<string | null>(null);

  useEffect(() => {
    if (hidden) return;
    list
      .filter((t) => t.status === "Registration")
      .slice(0, OPEN_DETAILS)
      .filter((t) => details[t.id]?.tournament.version !== t.version)
      .forEach(({ id }) => void client.getTournament(id).then((d) => d && setDetails((all) => ({ ...all, [id]: d }))));
  }, [hidden, list]);

  const act = async (id: string, call: () => Promise<unknown>) => {
    setBusy(id);
    await call();
    const d = await client.getTournament(id);
    if (d) setDetails((all) => ({ ...all, [id]: d }));
    setBusy(null);
  };
  // Entering from the card takes the lobby's deck when the server would take it; otherwise the page offers the
  // player's own decks to pick from.
  const enter = (t: TournamentSummary) => {
    const own = deck && "custom" in deck ? deck : null;
    if (!own || deckProblem(own) || ((t.gameFormat === "ConstructedBestOfThree" || own.sideboard?.length) && sideboardDeckProblem(own))) return onOpen(t.id);
    void act(t.id, async () => {
      if (!(await storeNow(own.id))) return client.toast("这套卡组还没存到账号，稍后再试。");
      await client.registerTournament(t.id, own.id);
    });
  };

  return (
    <div id="tray-tournament" role="tabpanel" aria-labelledby="mode-tournament" className="tray__panel" hidden={hidden}>
      {failed && <LoadFailed text={list.length ? "小比赛没有更新到最新。" : "小比赛没有读到。"} onRetry={retry} />}
      <ul className="wall__grid twall">
        {list.map((t) => (
          <li key={t.id}>
            <TournamentCard
              t={t}
              detail={details[t.id]}
              online={online}
              busy={busy === t.id}
              disabled={disabled}
              onOpen={() => onOpen(t.id)}
              onEnter={() => enter(t)}
              onLeave={() => void act(t.id, () => client.withdrawTournament(t.id))}
              onStart={() => void act(t.id, () => client.startTournament(t.id))}
              onCancel={() => void act(t.id, () => client.cancelTournament(t.id))}
            />
          </li>
        ))}
        <li>
          <NewTournament disabled={disabled} onMade={onOpen} />
        </li>
      </ul>
    </div>
  );
}

// Details are read for this many tournaments taking entries at most, within the hub's call limits.
const OPEN_DETAILS = 8;
// Entrants drawn as pictures on a card; more show as a count.
const FACES = 8;

const stageTag = (t: TournamentSummary) =>
  t.status === "Registration" ? "报名中" : t.status === "Running" ? `第 ${t.currentRound}/${t.totalRounds} 轮` : cancelled(t) ? "已取消" : "已结束";

/** One tournament: its name and terms, its organizer, who entered, and what this player can do from here. */
function TournamentCard({
  t,
  detail,
  online,
  busy,
  disabled,
  onOpen,
  onEnter,
  onLeave,
  onStart,
  onCancel,
}: {
  t: TournamentSummary;
  detail?: TournamentDetail;
  online: OnlinePlayer[] | null;
  busy: boolean;
  disabled: boolean;
  onOpen: () => void;
  onEnter: () => void;
  onLeave: () => void;
  onStart: () => void;
  onCancel: () => void;
}) {
  const [confirm, setConfirm] = useState(false);
  const nameOf = useNameOf();
  const who = (handle: string) => online?.find((p) => p.handle === handle);
  const host = who(t.organizer);
  const open = t.status === "Registration";
  const entered = detail ? detail.isRegistered : client.myTournament() === t.id;
  const entrants = detail?.entrants ?? [];
  const full = t.entrants >= t.capacity;
  const organizer = open && detail?.isOrganizer;
  return (
    <article className={`rcard tcard tcard--${t.status.toLowerCase()}${entered && t.status !== "Finished" ? " is-mine" : ""}`}>
      <header className="tcard__head">
        {/* The name opens the tournament; its hit area covers the card, under the card's own buttons. */}
        <button className="tcard__open" onClick={onOpen}>
          {t.title}
        </button>
        <span className={`rcard__seats${full || !open ? " is-full" : ""}`} aria-label={`${t.entrants} 人，共 ${t.capacity} 人`}>
          {t.entrants}
          <i>/{t.capacity}</i>
        </span>
      </header>
      <div className="tcard__host">
        <Avatar cardNo={host?.avatarCardNo} name={nameOf(t.organizer)} size={24} />
        <Name handle={t.organizer} />
        {host?.tier && (
          <span className="muted">
            <span className={tierClass(host.tier)}>{host.tier}</span> {host.rating}
          </span>
        )}
      </div>
      <div className="rcard__terms">
        <span>{FORMAT_NAME[t.format] ?? t.format}</span>
        <span>{GAME_NAME[t.gameFormat]?.replace("构筑", "") ?? t.gameFormat}</span>
        <span className={`tcard__stage${t.status === "Running" ? " is-live" : ""}`}>
          {t.status === "Running" && <span className="live" aria-hidden />}
          {stageTag(t)}
        </span>
      </div>
      {open && entrants.length > 0 && (
        <div className="tcard__faces" aria-label={`已报名：${entrants.map(nameOf).join("、")}`}>
          {entrants.slice(0, FACES).map((name) => (
            <span key={name} title={nameOf(name)}>
              <Avatar cardNo={who(name)?.avatarCardNo} name={nameOf(name)} size={26} />
            </span>
          ))}
          {entrants.length > FACES && <span className="tcard__more">+{entrants.length - FACES}</span>}
        </div>
      )}
      {open &&
        (confirm ? (
          <footer className="rcard__foot tcard__confirm">
            <span>取消这场比赛？</span>
            <span className="tcard__actions">
              <button
                className="btn btn--danger btn--small"
                disabled={busy}
                onClick={() => {
                  setConfirm(false);
                  onCancel();
                }}
              >
                取消比赛
              </button>
              <button className="btn btn--ghost btn--small" onClick={() => setConfirm(false)}>
                不取消
              </button>
            </span>
          </footer>
        ) : (
          <footer className="rcard__foot">
            <span className="tcard__actions">
              {entered ? (
                <button className="btn btn--ghost btn--small" disabled={busy} onClick={onLeave}>
                  退出
                </button>
              ) : (
                <button className="btn btn--primary btn--small" disabled={busy || disabled || full} onClick={onEnter}>
                  {full ? "已满员" : "报名"}
                </button>
              )}
              {organizer && (
                <button
                  className={`btn btn--small${detail.canStart ? " btn--primary" : " btn--ghost"}`}
                  disabled={busy || !detail.canStart}
                  title={detail.canStart ? undefined : `至少 ${MIN_PLAYERS} 人才能开赛`}
                  onClick={onStart}
                >
                  开始
                </button>
              )}
              {organizer && detail.canCancel && (
                <button className="btn btn--ghost btn--small" disabled={busy} onClick={() => setConfirm(true)}>
                  取消
                </button>
              )}
            </span>
          </footer>
        ))}
    </article>
  );
}

/** The wall's last card: 发起一场, which opens into the form that starts a tournament. */
function NewTournament({ disabled, onMade }: { disabled: boolean; onMade: (id: string) => void }) {
  const [editing, setEditing] = useState(false);
  const [title, setTitle] = useState("");
  const [format, setFormat] = useState("Swiss");
  const [game, setGame] = useState("Constructed");
  const [capacity, setCapacity] = useState(8);
  const [spectators, setSpectators] = useState(true);
  const [busy, setBusy] = useState(false);
  const create = async () => {
    setBusy(true);
    const made = await client.createTournament(title.trim(), format, game, capacity, spectators);
    setBusy(false);
    if (!made) return;
    setTitle("");
    setEditing(false);
    onMade(made.id);
  };
  if (!editing)
    return (
      <button className="tcard tcard--new" disabled={disabled} onClick={() => setEditing(true)}>
        <span aria-hidden>＋</span>
        发起一场
      </button>
    );
  return (
    <form
      className="rcard tcard tform"
      onSubmit={(e) => {
        e.preventDefault();
        if (title.trim()) void create();
      }}
    >
      <input className="input" autoFocus value={title} maxLength={TITLE_MAX} onChange={(e) => setTitle(e.target.value)} placeholder="比赛名称" aria-label="比赛名称" />
      <Seg
        label="赛制"
        value={format}
        options={[
          ["Swiss", "瑞士轮", "按积分配对，打满固定轮数"],
          ["SingleElimination", "单败淘汰", "输一场即出局"],
        ]}
        onChange={setFormat}
      />
      <Seg
        label="对局"
        value={game}
        options={[
          ["Constructed", "单局"],
          ["ConstructedBestOfThree", "三局两胜"],
        ]}
        onChange={setGame}
      />
      <span className="mix mix--on mix--count" aria-label="人数上限">
        <button type="button" className="mix__step" aria-label="少一人" disabled={capacity <= CAPACITY[0]} onClick={() => setCapacity((n) => n - 1)}>
          −
        </button>
        <b>{capacity}</b> 人
        <button type="button" className="mix__step" aria-label="多一人" disabled={capacity >= CAPACITY[1]} onClick={() => setCapacity((n) => n + 1)}>
          ＋
        </button>
      </span>
      <label className="tray__switch">
        <Switch checked={spectators} onChange={setSpectators} />
        允许观战
      </label>
      <footer className="rcard__foot">
        <span className="tcard__actions">
          <button className="btn btn--primary btn--small" type="submit" disabled={disabled || busy || !title.trim()}>
            发起
          </button>
          <button className="btn btn--ghost btn--small" type="button" onClick={() => setEditing(false)}>
            收起
          </button>
        </span>
      </footer>
    </form>
  );
}

const pct = (x: number) => `${Math.round(x * 100)}%`;
const vars = (v: Record<string, string | number>) => v as CSSProperties;

/** How a finished table reads: the game score, or what decided it when it was not played out. */
function verdict(p: TournamentPairing) {
  if (!p.outcome) return "";
  if (p.outcome === "Draw") return "平局";
  if (p.outcome === "DoubleLoss") return `双负${p.reason && p.reason !== "Played" ? ` · ${REASON_NAME[p.reason] ?? p.reason}` : ""}`;
  if (p.outcome === "Interrupted") return "中断";
  const games = p.firstGameWins + p.secondGameWins + p.drawnGames;
  const why = p.reason && p.reason !== "Played" ? REASON_NAME[p.reason] ?? p.reason : "";
  const score = games > 0 ? `${p.firstGameWins}–${p.secondGameWins}${p.drawnGames ? `（平 ${p.drawnGames}）` : ""}` : "";
  return [score, why].filter(Boolean).join(" · ");
}

const seated = (p: TournamentPairing, me: string) => p.firstPlayer === me || p.secondPlayer === me;

/** One Swiss table: both players with the winner lit, then the score or how it ended, or the way to watch it. */
function SwissTable({ p, me, onWatch }: { p: TournamentPairing; me: string; onWatch: (p: TournamentPairing) => void }) {
  const done = Boolean(p.outcome);
  const bye = !p.secondPlayer || p.outcome === "Bye";
  const live = !done && p.firstEntered && p.secondEntered;
  const result = bye ? "轮空" : done ? verdict(p) : live ? "对局中" : p.roomId ? "等待进房" : "";
  const who = (name: string | null | undefined, entered: boolean) => (
    <span className={`tpair__who${done && p.winner === name ? " is-won" : ""}${done && p.winner && p.winner !== name ? " is-lost" : ""}${name === me ? " is-me" : ""}`}>
      {name ? <Name handle={name} /> : "—"}
      {!done && p.roomId && entered && <i className="tpair__here" aria-label="已进房" />}
    </span>
  );
  return (
    <li className={`tpair${done ? " is-done" : ""}${live ? " is-live" : ""}${seated(p, me) ? " is-mine" : ""}`}>
      <span className="tpair__table">{p.table}</span>
      {who(p.firstPlayer, p.firstEntered)}
      {/* A bye keeps the empty columns, so its result lines up with the others. */}
      <span className="tpair__vs">{bye ? "" : "vs"}</span>
      {bye ? <span /> : who(p.secondPlayer, p.secondEntered)}
      {p.canSpectate ? <WatchTable p={p} className="tpair__watch" onWatch={onWatch} /> : <span className="tpair__result">{result}</span>}
    </li>
  );
}

function WatchTable({ p, className, onWatch }: { p: TournamentPairing; className: string; onWatch: (p: TournamentPairing) => void }) {
  return (
    <button className={`btn btn--small ${className}`} onClick={() => onWatch(p)}>
      观战
    </button>
  );
}

/** The knockout's round names, counted back from the final. */
function roundName(round: number, total: number) {
  const left = total - round;
  return left === 0 ? "决赛" : left === 1 ? "半决赛" : left === 2 ? "八强" : `第 ${round} 轮`;
}

/** One knockout table as two lines, the winner lit; a table not drawn yet shows empty lines. */
function BracketMatch({ p, me, onWatch }: { p?: TournamentPairing; me: string; onWatch: (p: TournamentPairing) => void }) {
  if (!p)
    return (
      <div className="bmatch is-empty">
        <span className="bmatch__p" />
        <span className="bmatch__p" />
      </div>
    );
  const done = Boolean(p.outcome);
  const bye = !p.secondPlayer || p.outcome === "Bye";
  const live = !done && p.firstEntered && p.secondEntered;
  const games = p.firstGameWins + p.secondGameWins + p.drawnGames;
  const why = p.reason && p.reason !== "Played" && p.reason !== "Bye" ? REASON_NAME[p.reason] ?? p.reason : "";
  const line = (name: string | null | undefined, wins: number) => {
    const won = done && p.winner === name;
    const lost = done && Boolean(name) && p.winner !== name;
    return (
      <span className={`bmatch__p${won ? " is-won" : ""}${lost ? " is-lost" : ""}${name && name === me ? " is-me" : ""}`}>
        <span className="bmatch__name">{name ? <Name handle={name} /> : bye ? "轮空" : ""}</span>
        {done && !bye && <b className="bmatch__score">{games > 0 ? wins : lost && why ? why : ""}</b>}
      </span>
    );
  };
  return (
    <div className={`bmatch${live ? " is-live" : ""}${seated(p, me) ? " is-mine" : ""}`}>
      {line(p.firstPlayer, p.firstGameWins)}
      {line(p.secondPlayer, p.secondGameWins)}
      {p.canSpectate && <WatchTable p={p} className="bmatch__watch" onWatch={onWatch} />}
    </div>
  );
}

/**
 * The single-elimination bracket: one column per round, each table centred between the two it is fed from (the
 * winners of tables 2k−1 and 2k meet at table k of the next round), and the champion at the end.
 */
function Bracket({ t, pairings, me, onWatch }: { t: TournamentSummary; pairings: TournamentPairing[]; me: string; onWatch: (p: TournamentPairing) => void }) {
  const rounds = Math.max(1, t.totalRounds);
  const final = pairings.find((p) => p.round === rounds && p.outcome);
  const champion = final?.winner ?? null;
  return (
    <div className="bracket" style={vars({ "--cols": rounds + 1 })}>
      {Array.from({ length: rounds }, (_, i) => i + 1).map((round) => (
        <h3 key={`h${round}`} className={round === t.currentRound && t.status === "Running" ? "is-now" : undefined}>
          {roundName(round, rounds)}
        </h3>
      ))}
      <h3>冠军</h3>
      {Array.from({ length: rounds }, (_, i) => i + 1).map((round) => (
        <div key={round} className="bracket__round">
          {Array.from({ length: 2 ** (rounds - round) }, (_, i) => (
            <div key={i} className="bracket__slot">
              <BracketMatch p={pairings.find((p) => p.round === round && p.table === i + 1)} me={me} onWatch={onWatch} />
            </div>
          ))}
        </div>
      ))}
      <div className="bracket__round bracket__round--end">
        <div className="bracket__slot">
          <div className={`bmatch bmatch--champ${champion ? "" : " is-empty"}${champion && champion === me ? " is-mine" : ""}`}>
            <span className="bmatch__p is-won">{champion ? <Name handle={champion} /> : ""}</span>
          </div>
        </div>
      </div>
    </div>
  );
}

/** A finished tournament's first three places; a knockout has two players sharing third. */
function Podium({ standings, me }: { standings: TournamentStanding[]; me: string }) {
  const top = standings.filter((s) => s.place >= 1 && s.place <= 3).sort((a, b) => a.place - b.place);
  if (!top.length) return null;
  return (
    <ol className="podium">
      {top.map((s) => (
        <li key={s.entryId} className={`podium__p podium__p--${s.place}${s.player === me ? " is-me" : ""}`}>
          <span className="podium__place">{["", "冠军", "亚军", "季军"][s.place]}</span>
          <b>
            <Name handle={s.player} />
          </b>
        </li>
      ))}
    </ol>
  );
}

/** Swiss standings: points, then the three tiebreak rates (tournament 409.2–3). */
function Standings({ standings, me }: { standings: TournamentStanding[]; me: string }) {
  return (
    <table className="tstand__table">
      <thead>
        <tr>
          <th />
          <th />
          <th>积分</th>
          <th title="对手平均比赛胜率">对手胜率</th>
          <th title="本人单局胜率">单局胜率</th>
          <th title="对手平均单局胜率">对手单局胜率</th>
        </tr>
      </thead>
      <tbody>
        {standings.map((s) => (
          <tr key={s.entryId} className={s.player === me ? "is-me" : undefined}>
            <td className="tstand__place">{s.place > 0 ? s.place : ""}</td>
            <td>
              <Name handle={s.player} />
            </td>
            <td className="tstand__num">{s.points}</td>
            <td className="tstand__num">{pct(s.opponentsMatchWinRate)}</td>
            <td className="tstand__num">{pct(s.gameWinRate)}</td>
            <td className="tstand__num">{pct(s.opponentsGameWinRate)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/**
 * Entering: the player's own decks to pick from (the server takes a deck the account stores, #1096), checked as
 * the server will check it, and the button. Without an own deck, the lobby's preset can be copied into one.
 */
function Entry({ t, lobbyDeck, busy, onEnter, children }: { t: TournamentSummary; lobbyDeck?: PreconstructedDeck; busy: boolean; onEnter: (deckId: string) => void; children?: ReactNode }) {
  const own = useCustomDecks();
  const [pick, setPick] = useState(chosenDeckId);
  const deck = own.find((d) => d.id === pick) ?? own.find((d) => !deckProblem(d)) ?? own[0];
  // A best-of-three registers a sideboard, and the server checks any deck carrying one the same way.
  const problem = deck ? (deckProblem(deck) ?? (t.gameFormat === "ConstructedBestOfThree" || deck.sideboard?.length ? sideboardDeckProblem(deck) : null)) : null;
  const full = t.entrants >= t.capacity;
  const choose = (id: string) => {
    setPick(id);
    rememberDeck(id);
  };
  if (!own.length)
    return (
      <div className="tentry">
        <p className="tentry__none">报名要用自己保存的卡组</p>
        <div className="library__actions">
          {lobbyDeck && (
            <button
              className="btn btn--ghost"
              onClick={() => {
                const copy = newDeckFrom(lobbyDeck);
                saveDeck(copy);
                choose(copy.id);
              }}
            >
              复制「{lobbyDeck.name}」
            </button>
          )}
          {children}
        </div>
      </div>
    );
  return (
    <div className="tentry">
      <DeckGrid decks={own} selected={deck?.id} compact disabled={busy} onPick={choose} />
      <div className="library__actions">
        <button className="btn btn--primary" disabled={busy || !deck || Boolean(problem) || full} onClick={() => deck && onEnter(deck.id)}>
          {full ? "已满员" : "报名"}
        </button>
        {problem && <span className="warn small">{problem}</span>}
        {children}
      </div>
    </div>
  );
}

/** A tournament on its own page: entering and leaving, starting it, the rounds and the standings or bracket. */
export function TournamentPage({ id, state, deck, onClose }: { id: string; state: ClientState; deck?: PreconstructedDeck; onClose: () => void }) {
  const [detail, setDetail] = useState<TournamentDetail | null>(null);
  const [failed, setFailed] = useState(false);
  const [tries, setTries] = useState(0);
  const [busy, setBusy] = useState(false);
  const [leaving, setLeaving] = useState(false);
  const [calling, setCalling] = useState(false);

  useEffect(() => {
    let alive = true;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const read = () =>
      void client.getTournament(id).then((d) => {
        if (!alive) return;
        setFailed(!d);
        if (d) setDetail(d);
      });
    read();
    // Read again on every notice, whatever its version: a table starting play keeps the version yet opens it to
    // watchers (#1278). Several at once are read once.
    const off = client.onTournament((s) => {
      if (s.id !== id) return;
      clearTimeout(timer);
      timer = setTimeout(read, 200);
    });
    // Notices sent while the connection was down are gone.
    const offSignedIn = client.onSignedIn(read);
    return () => {
      alive = false;
      clearTimeout(timer);
      off();
      offSignedIn();
    };
  }, [id, tries]);

  const t = detail?.tournament;
  const act = async (call: () => Promise<unknown>) => {
    setBusy(true);
    await call();
    const d = await client.getTournament(id);
    setFailed(!d);
    if (d) setDetail(d);
    setBusy(false);
  };
  const enter = (deckId: string) =>
    act(async () => {
      if (!(await storeNow(deckId))) {
        client.toast("这套卡组还没存到账号，稍后再试。");
        return;
      }
      await client.registerTournament(id, deckId);
    });

  // The watch takes the whole screen and comes back to this page when it ends.
  const watch = async ({ roomId, round, table }: TournamentPairing) => {
    if (!roomId) return;
    const code = await client.watchRoom(roomId, undefined, { tournamentId: id, round, table });
    if (code) client.toast(watchRefusal(code), "info");
  };

  const me = state.handle;
  const pairings = detail?.pairings ?? [];
  const rounds = [...new Set(pairings.map((p) => p.round))].sort((a, b) => b - a);
  const swiss = t?.format === "Swiss";
  // Out of a knockout once a table of this player's ends without them winning it.
  const knockedOut = !swiss && pairings.some((p) => p.outcome && p.outcome !== "Interrupted" && seated(p, me) && p.winner !== me);
  const open = t?.status === "Registration";
  // Who has entered so far (TournamentDetailDto.Entrants); standings list only seeded players, from the start on.
  const entrants = detail?.entrants ?? [];
  // Calling it off asks once more; the page then goes back to the lobby, where it has left the list.
  const callOff = async () => {
    if (!calling) return setCalling(true);
    setCalling(false);
    setBusy(true);
    const done = await client.cancelTournament(id);
    setBusy(false);
    if (done) {
      client.toast("比赛已取消。", "info");
      onClose();
    }
  };
  const start = detail?.isOrganizer && open && (
    <>
      <button className="btn btn--primary" disabled={busy || !detail.canStart} onClick={() => void act(() => client.startTournament(id))}>
        开始比赛
      </button>
      {!detail.canStart && <span className="muted small">至少 {MIN_PLAYERS} 人才能开赛</span>}
      {detail.canCancel && (
        <button className={`btn ${calling ? "btn--danger" : "btn--ghost"}`} disabled={busy} onClick={() => void callOff()} onBlur={() => setCalling(false)}>
          {calling ? "确认取消比赛" : "取消比赛"}
        </button>
      )}
    </>
  );

  return (
    <main className="library tpage">
      <header className="library__bar">
        <h1 className="gallery__title">{t?.title ?? "小比赛"}</h1>
        {t && (
          <span className="tpage__meta">
            <span className="rooms__rules">{tournamentRules(t)}</span>
            <span>{stage(t)}</span>
            <span className="muted">
              发起人 <Name handle={t.organizer} />
            </span>
          </span>
        )}
        <button className="btn btn--ghost library__back" onClick={onClose}>
          返回大厅
        </button>
      </header>
      {failed && <LoadFailed text={detail ? "赛况没有更新到最新。" : "这场比赛没有读到。"} onRetry={() => setTries((n) => n + 1)} />}
      {t && cancelled(t) && <p className="muted">发起人取消了这场比赛。</p>}
      {detail && t && !cancelled(t) && (
        <section className={`library__body${open || swiss ? "" : " tpage__body--wide"}`}>
          <div className="tpage__main">
            {t.status === "Finished" && <Podium standings={detail.standings} me={me} />}
            {detail.myMatch && <TournamentCall target={detail.myMatch} className="tcall--page" onEnd={() => setTries((n) => n + 1)} />}
            {open && !detail.isRegistered && (
              <Entry t={t} lobbyDeck={deck} busy={busy} onEnter={(deckId) => void enter(deckId)}>
                {start}
              </Entry>
            )}
            {detail.isRegistered && t.status !== "Finished" && (
              <div className="library__actions">
                {open && detail.isRegistered && <span className="tpage__in">已报名</span>}
                {!knockedOut && (
                  <button
                    className="btn btn--ghost"
                    disabled={busy}
                    onClick={() => {
                      // Leaving a running tournament gives up the current table, so it asks once more.
                      if (t.status === "Running" && !leaving) return setLeaving(true);
                      setLeaving(false);
                      void act(() => client.withdrawTournament(id));
                    }}
                  >
                    {leaving ? "确认退出，本轮判负" : "退出比赛"}
                  </button>
                )}
                {start}
              </div>
            )}
            {!open && !swiss && <Bracket t={t} pairings={pairings} me={me} onWatch={(p) => void watch(p)} />}
            {swiss &&
              rounds.map((round) => (
                <section key={round} className="tround">
                  <h2>第 {round} 轮</h2>
                  <ol className="tround__tables">
                    {pairings
                      .filter((p) => p.round === round)
                      .map((p) => (
                        <SwissTable key={p.table} p={p} me={me} onWatch={(p) => void watch(p)} />
                      ))}
                  </ol>
                </section>
              ))}
          </div>
          {(open || swiss) && (
            <aside className="library__side tstand">
              {open ? (
                <>
                  <h2>
                    已报名 {t.entrants}/{t.capacity}
                  </h2>
                  {entrants.length > 0 && (
                    <ol className="tstand__entrants">
                      {entrants.map((name) => (
                        <li key={name} className={name === me ? "is-me" : undefined}>
                          {name}
                        </li>
                      ))}
                    </ol>
                  )}
                </>
              ) : (
                <>
                  <h2>排名</h2>
                  <Standings standings={detail.standings} me={me} />
                </>
              )}
            </aside>
          )}
        </section>
      )}
    </main>
  );
}
