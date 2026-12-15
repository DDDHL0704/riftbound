import { useEffect, useState, type CSSProperties, type ReactNode } from "react";
import { client, type ClientState } from "../net/client";
import { storeNow } from "../net/accountDecks";
import { newDeckFrom, saveDeck, useCustomDecks } from "../game/decks";
import { sideboardDeckProblem } from "../game/opening";
import type { PreconstructedDeck, TournamentDetail, TournamentMatchTarget, TournamentPairing, TournamentStanding, TournamentSummary } from "../game/types";
import { chosenDeckId, DeckGrid, deckProblem, rememberDeck } from "./DeckShelf";
import { Seg } from "./Pickers";

/*
 * Small tournaments (D line, TournamentContracts.cs): any account starts one, players enter with a deck their
 * account stores, the organizer starts it, and the server pairs every round, opens the rooms and records the
 * results. The web lists them in the lobby tray, shows one on its own page and leads each player into their room.
 */

const FORMAT_NAME: Record<string, string> = { Swiss: "瑞士轮", SingleElimination: "单败淘汰" };
const GAME_NAME: Record<string, string> = { Constructed: "构筑单局", ConstructedBestOfThree: "构筑三局两胜", Sealed: "现开" };
// How a table ended other than by playing it out (TournamentResultReason).
const REASON_NAME: Record<string, string> = { NoShow: "缺席", Withdrawal: "退赛", Disconnect: "掉线", Bye: "轮空", Vacant: "空签", RecoveryIncompatible: "版本不兼容" };
const MIN_PLAYERS = 4;
const CAPACITY = [4, 16] as const;
const TITLE_MAX = 40;

export const tournamentRules = (t: TournamentSummary) => `${FORMAT_NAME[t.format] ?? t.format} · ${GAME_NAME[t.gameFormat] ?? t.gameFormat}`;

function stage(t: TournamentSummary) {
  if (t.status === "Registration") return `${t.entrants}/${t.capacity} 人报名`;
  if (t.status === "Running") return `第 ${t.currentRound}/${t.totalRounds} 轮`;
  return "已结束";
}

/** Seconds left until `iso`, counted on this browser's clock; ticks once a second while mounted. */
function useLeft(iso: string | null | undefined) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    if (!iso) return;
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, [iso]);
  return iso ? Math.max(0, Math.floor((Date.parse(iso) - now) / 1000)) : null;
}

const clock = (s: number) => `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`;

/** The room this player is due in: who against, the time left to arrive, and the way in. */
export function TournamentCall({ target, disabled, className = "" }: { target: TournamentMatchTarget; disabled?: boolean; className?: string }) {
  const left = useLeft(target.arrivalDeadline);
  return (
    <div className={`tcall ${className}`}>
      <span className="tcall__round">第 {target.round} 轮</span>
      <span>
        对手 <b>{target.opponent ?? "—"}</b>
      </span>
      {left !== null && <span className={`tcall__left${left < 120 ? " is-late" : ""}`}>{left > 0 ? `${clock(left)} 内进房` : "到场时间已过"}</span>}
      <button className="btn btn--primary btn--small" disabled={disabled} onClick={() => void client.joinTournamentMatch(target)}>
        进入对局
      </button>
    </div>
  );
}

/** The lobby tray's 小比赛 panel: tournaments still open or running, and a form to start one. */
export function TournamentTray({ hidden, disabled, onOpen }: { hidden: boolean; disabled: boolean; onOpen: (id: string) => void }) {
  const [list, setList] = useState<TournamentSummary[]>([]);
  const [title, setTitle] = useState("");
  const [format, setFormat] = useState("Swiss");
  const [game, setGame] = useState("Constructed");
  const [capacity, setCapacity] = useState(8);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (hidden) return;
    let alive = true;
    const read = () =>
      void client.listTournaments().then((r) => {
        // Open and running ones, then the three latest finished, whose standings stay worth a look.
        if (alive && r) setList([...r.tournaments.filter((t) => t.status !== "Finished"), ...r.tournaments.filter((t) => t.status === "Finished").slice(0, 3)]);
      });
    read();
    const off = client.onTournament(read);
    return () => {
      alive = false;
      off();
    };
  }, [hidden]);

  // The tournament this account entered on this device, marked in the list.
  const mine = client.myTournament();

  const create = async () => {
    setBusy(true);
    const made = await client.createTournament(title.trim(), format, game, capacity);
    setBusy(false);
    if (!made) return;
    setTitle("");
    onOpen(made.id);
  };

  return (
    <div id="tray-tournament" role="tabpanel" aria-labelledby="mode-tournament" className="tray__panel" hidden={hidden}>
      {list.length > 0 && (
        <ul className="rooms tlist">
          {list.map((t) => (
            <li key={t.id} className={t.status === "Finished" ? "is-over" : mine === t.id ? "is-mine" : undefined}>
              <button className="tlist__open" onClick={() => onOpen(t.id)}>
                <b className="tlist__title">{t.title}</b>
                {mine === t.id && t.status !== "Finished" && <span className="tlist__in">已报名</span>}
                <span className="rooms__rules">{tournamentRules(t)}</span>
                <span className="muted">{stage(t)}</span>
                <span className="muted small">{t.organizer}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
      <form
        className="tray__join tform"
        onSubmit={(e) => {
          e.preventDefault();
          if (title.trim()) void create();
        }}
      >
        <input className="input" value={title} maxLength={TITLE_MAX} onChange={(e) => setTitle(e.target.value)} placeholder="比赛名称" aria-label="比赛名称" />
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
        <button className="btn btn--primary tray__go" type="submit" disabled={disabled || busy || !title.trim()}>
          发起比赛
        </button>
      </form>
    </div>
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

/** One Swiss table: both players with the winner lit, then the score or how it ended. */
function SwissTable({ p, me }: { p: TournamentPairing; me: string }) {
  const done = Boolean(p.outcome);
  const bye = !p.secondPlayer || p.outcome === "Bye";
  const live = !done && p.firstEntered && p.secondEntered;
  const result = bye ? "轮空" : done ? verdict(p) : live ? "对局中" : p.roomId ? "等待进房" : "";
  const who = (name: string | null | undefined, entered: boolean) => (
    <span className={`tpair__who${done && p.winner === name ? " is-won" : ""}${done && p.winner && p.winner !== name ? " is-lost" : ""}${name === me ? " is-me" : ""}`}>
      {name ?? "—"}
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
      <span className="tpair__result">{result}</span>
    </li>
  );
}

/** The knockout's round names, counted back from the final. */
function roundName(round: number, total: number) {
  const left = total - round;
  return left === 0 ? "决赛" : left === 1 ? "半决赛" : left === 2 ? "八强" : `第 ${round} 轮`;
}

/** One knockout table as two lines, the winner lit; a table not drawn yet shows empty lines. */
function BracketMatch({ p, me }: { p?: TournamentPairing; me: string }) {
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
        <span className="bmatch__name">{name ?? (bye ? "轮空" : "")}</span>
        {done && !bye && <b className="bmatch__score">{games > 0 ? wins : lost && why ? why : ""}</b>}
      </span>
    );
  };
  return (
    <div className={`bmatch${live ? " is-live" : ""}${seated(p, me) ? " is-mine" : ""}`}>
      {line(p.firstPlayer, p.firstGameWins)}
      {line(p.secondPlayer, p.secondGameWins)}
    </div>
  );
}

/**
 * The single-elimination bracket: one column per round, each table centred between the two it is fed from (the
 * winners of tables 2k−1 and 2k meet at table k of the next round), and the champion at the end.
 */
function Bracket({ t, pairings, me }: { t: TournamentSummary; pairings: TournamentPairing[]; me: string }) {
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
              <BracketMatch p={pairings.find((p) => p.round === round && p.table === i + 1)} me={me} />
            </div>
          ))}
        </div>
      ))}
      <div className="bracket__round bracket__round--end">
        <div className="bracket__slot">
          <div className={`bmatch bmatch--champ${champion ? "" : " is-empty"}${champion && champion === me ? " is-mine" : ""}`}>
            <span className="bmatch__p is-won">{champion ?? ""}</span>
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
          <b>{s.player}</b>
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
          <th title="对手平均比赛胜率">OMW</th>
          <th title="本人单局胜率">GW</th>
          <th title="对手平均单局胜率">OGW</th>
        </tr>
      </thead>
      <tbody>
        {standings.map((s) => (
          <tr key={s.entryId} className={s.player === me ? "is-me" : undefined}>
            <td className="tstand__place">{s.place > 0 ? s.place : ""}</td>
            <td>{s.player}</td>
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
  const [busy, setBusy] = useState(false);
  const [leaving, setLeaving] = useState(false);

  useEffect(() => {
    let alive = true;
    let version = -1;
    const read = () =>
      void client.getTournament(id).then((d) => {
        if (!alive) return;
        if (!d) return setFailed(true);
        version = d.tournament.version;
        setDetail(d);
      });
    read();
    // Any change, this player's or another's, comes as a newer version of the summary.
    const off = client.onTournament((s) => s.id === id && s.version !== version && read());
    return () => {
      alive = false;
      off();
    };
  }, [id]);

  const t = detail?.tournament;
  const act = async (call: () => Promise<unknown>) => {
    setBusy(true);
    await call();
    const d = await client.getTournament(id);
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

  const me = state.handle;
  const pairings = detail?.pairings ?? [];
  const rounds = [...new Set(pairings.map((p) => p.round))].sort((a, b) => b - a);
  const swiss = t?.format === "Swiss";
  // Out of a knockout once a table of this player's ends without them winning it.
  const knockedOut = !swiss && pairings.some((p) => p.outcome && p.outcome !== "Interrupted" && seated(p, me) && p.winner !== me);
  const open = t?.status === "Registration";
  // Who has entered so far (TournamentDetailDto.Entrants); standings list only seeded players, from the start on.
  const entrants = detail?.entrants ?? [];
  const start = detail?.isOrganizer && open && (
    <>
      <button className="btn btn--primary" disabled={busy || !detail.canStart} onClick={() => void act(() => client.startTournament(id))}>
        开始比赛
      </button>
      {!detail.canStart && <span className="muted small">至少 {MIN_PLAYERS} 人才能开赛</span>}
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
            <span className="muted">发起人 {t.organizer}</span>
          </span>
        )}
        <button className="btn btn--ghost library__back" onClick={onClose}>
          返回大厅
        </button>
      </header>
      {failed && !detail && <p className="muted">这场比赛打不开了。</p>}
      {detail && t && (
        <section className={`library__body${open || swiss ? "" : " tpage__body--wide"}`}>
          <div className="tpage__main">
            {t.status === "Finished" && <Podium standings={detail.standings} me={me} />}
            {detail.myMatch && <TournamentCall target={detail.myMatch} className="tcall--page" />}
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
            {!open && !swiss && <Bracket t={t} pairings={pairings} me={me} />}
            {swiss &&
              rounds.map((round) => (
                <section key={round} className="tround">
                  <h2>第 {round} 轮</h2>
                  <ol className="tround__tables">
                    {pairings
                      .filter((p) => p.round === round)
                      .map((p) => (
                        <SwissTable key={p.table} p={p} me={me} />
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
