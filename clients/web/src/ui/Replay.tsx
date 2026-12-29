import { useEffect, useMemo, useRef, useState, useSyncExternalStore, type CSSProperties } from "react";
import { AnimatePresence, LayoutGroup } from "motion/react";
import { client } from "../net/client";
import { matchPoint } from "../game/changes";
import { forGood, frameLines, frameObjects as objectsOf, frameStore, passing, playFrom, type FramePage, type ReadError } from "../game/replay";
import type { GameObject, PlayerMatch, ReplayDirectory, ReplayFrame, TableBattlefield } from "../game/types";
import { Card, CardZoom, HoverPreview, previewAnchor, type CardMark, type HoverHandler } from "./Card";
import { handTilt } from "./Foil";
import { GearTag } from "./GearTag";
import { Battlefield, OpponentHand, ScoreSpine, Side, type RenderObject, type ZoneView } from "./Zones";
import { Flights } from "./Stage";
import { ZoneViewer } from "./table/ZoneViewer";
import { touchPointer, useCardZoom } from "./table/hooks";
import { Log } from "./Rail";
import { Name } from "./Name";
import { MODE_NAME } from "./Profile";

/** The server's refusals (#1268), each said in one sentence; a busy server or a network that is out is waited out instead. */
const REFUSALS: Record<string, string> = {
  REPLAY_NOT_FINISHED: "这局还没打完，打完才能回放。",
  MATCH_VOIDED: "这局已作废，没有回放。",
  REPLAY_UNAVAILABLE: "这局的回放已经读不到了。",
  REPLAY_INCOMPATIBLE: "这局是旧版本打的，现在的版本放不了。",
  REPLAY_INCONSISTENT: "这局的记录不完整，放不了。",
  MATCH_NOT_FOUND: "找不到这局对局。",
  AUTHENTICATION_REQUIRED: "登录已失效，重新登录后再看。",
};
const refusal = (e: ReadError) => (e.code && REFUSALS[e.code]) ?? (e.status === 401 ? REFUSALS.AUTHENTICATION_REQUIRED : "回放没有读到，请稍后再试。");

async function readReplay<T>(path: string): Promise<T> {
  const response = await client.readSigned(path);
  const answer: unknown = await response?.json().catch(() => null);
  if (response?.ok && answer) return answer as T;
  const body = answer as { code?: string; retryAfterSeconds?: number | null } | null | undefined;
  const header = Number(response?.headers.get("Retry-After"));
  // A page that broke off on its way is no more of an answer than none at all.
  const error: ReadError = { status: response && !response.ok ? response.status : 0, code: body?.code ?? null, retryAfter: body?.retryAfterSeconds ?? (header > 0 ? header : null) };
  throw error;
}

/** Milliseconds a frame stays on screen while playing, by speed. */
const STEP_MS: Record<number, number> = { 1: 1400, 2: 700, 4: 350 };
const SPEEDS = [1, 2, 4];
const NO_LEGAL = new Map<string, string>();
const noZone = () => () => {};

/**
 * A finished match played back from the player's own seat (#1268): only what they saw then, never the opponent's
 * hand. A game is chosen at the top of the rail; the controls step, seek and play, and frames are read four at a
 * time around the one on screen. Esc, or 返回, goes back to the history.
 */
export function Replay({ match, onClose, onRefused }: { match: PlayerMatch; onClose: () => void; onRefused: () => void }) {
  const [dir, setDir] = useState<ReplayDirectory | null>(null);
  const [dirError, setDirError] = useState<ReadError | null>(null);
  // Bumped to read the directory again: after a wait on a busy server or a dead network, and when the replay has expired (410).
  const [dirRead, setDirRead] = useState(0);
  const [game, setGame] = useState(0);
  const [at, setAt] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [speed, setSpeed] = useState(1);
  const room = match.roomId;
  const stage = useStageScale();
  // The history passes a new function each render; the waits below must not restart with it.
  const refused = useRef(onRefused);
  refused.current = onRefused;

  useEffect(() => {
    let alive = true;
    readReplay<ReplayDirectory>(`/matches/${encodeURIComponent(room)}/replay`).then(
      (d) => {
        if (!alive) return;
        setDir(d);
        setDirError(null);
        // The first game with frames, unless one is already chosen (the directory read again after expiring).
        setGame((g) => g || (d.games.find((x) => x.frameCount > 0)?.gameNumber ?? 0));
      },
      (e: ReadError) => alive && setDirError(e),
    );
    return () => {
      alive = false;
    };
  }, [room, dirRead]);

  useEffect(() => {
    if (!dirError) return;
    if (dirError.status === 403) return refused.current();
    if (!passing(dirError)) return;
    const t = setTimeout(() => setDirRead((n) => n + 1), (dirError.retryAfter ?? 2) * 1000);
    return () => clearTimeout(t);
  }, [dirError]);

  const count = dir?.games.find((g) => g.gameNumber === game)?.frameCount ?? 0;
  const store = useMemo(() => {
    if (!dir || !game || !count) return null;
    const path = `/matches/${encodeURIComponent(room)}/replay/games/${game}/frames`;
    return frameStore(count, (from, limit) =>
      readReplay<FramePage>(`${path}?${new URLSearchParams({ replayId: dir.replayId, from: String(from), limit: String(limit) })}`),
    );
  }, [dir, game, count, room]);
  const version = useSyncExternalStore(store?.subscribe ?? noSubscribe, store?.version ?? zero);

  // Read around the frame on screen; a short pause first, so dragging the bar asks only where it stops.
  useEffect(() => {
    if (!store) return;
    const t = setTimeout(() => store.want(at), 120);
    return () => clearTimeout(t);
  }, [store, at, version]);

  const failure = store?.failure();
  useEffect(() => {
    if (!failure || !store) return;
    if (failure.status === 403) return refused.current();
    // An expired replay is looked up again; the same game and frame stay chosen.
    if (failure.status === 410) return setDirRead((n) => n + 1);
    if (!passing(failure)) return;
    const t = setTimeout(() => store.retry(), (failure.retryAfter ?? 2) * 1000);
    return () => clearTimeout(t);
  }, [failure, store]);

  const frame = store?.frame(at);
  // The board stays on the last frame shown until the one asked for arrives.
  const shown = useRef<{ store: unknown; frame: ReplayFrame | null; at: number }>({ store: null, frame: null, at: 0 });
  if (shown.current.store !== store) shown.current = { store, frame: null, at: 0 };
  if (frame) Object.assign(shown.current, { frame, at });

  // Playing waits on a frame not read yet rather than skipping it, and stops at the end of the game.
  const gone = forGood(dirError);
  useEffect(() => {
    if (!playing || !store) return;
    const next = playFrom(store, at, gone);
    if (next === "stop") return setPlaying(false);
    if (next === "wait") return;
    const t = setTimeout(() => {
      // Asked for right here, a frame that did not come ahead of time gets another try before the screen says so.
      store.want(at + 1);
      setAt(at + 1);
    }, STEP_MS[speed]);
    return () => clearTimeout(t);
  }, [playing, at, store, version, speed, gone]);

  const go = (i: number) => setAt(Math.max(0, Math.min(count - 1, i)));
  const pickGame = (n: number) => {
    setPlaying(false);
    setGame(n);
    setAt(0);
  };

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.defaultPrevented || e.isComposing) return;
      if (e.key === "Escape") return onClose();
      // The progress bar steps by itself under the arrow keys.
      if (e.target instanceof HTMLInputElement) return;
      if (e.key === "ArrowLeft") (setPlaying(false), go(at - 1));
      else if (e.key === "ArrowRight") (setPlaying(false), go(at + 1));
      else if (e.key === " " && !(e.target instanceof HTMLButtonElement)) setPlaying((p) => !p);
      else return;
      e.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  });

  const self = dir?.players.find((p) => p.seat === dir.selfSeat);
  const other = dir?.players.find((p) => p.seat !== dir.selfSeat);
  const meId = self?.playerId ?? "";
  const oppId = other?.playerId;
  const practice = match.mode === "practice";
  const view = shown.current.frame;
  const viewObjects = useMemo(() => (view ? objectsOf(view) : {}), [view]);

  const entries = useMemo(() => {
    if (!store) return [];
    // Numbered by its frame, a line keeps its number (and stays opened) when frames before it are read later.
    return store.upTo(at).flatMap(({ index, frame: f }) => {
      let id = index * 1000;
      return frameLines(f, index, () => ++id);
    });
    // `version` brings in frames as they are read.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [store, at, version]);

  // The card preview, the held card and the cards in flight sit outside the board, which a narrow screen scales down.
  const { hoverCard, preview } = useCardPreview(view, viewObjects, meId);

  const games = dir?.games ?? [];
  // What keeps the frame asked for off the screen for good; one that is only late leaves the board there, dimmed.
  const missing = store?.failedAt(at);
  const message = frame
    ? null
    : gone
      ? refusal(dirError!)
      : dir && !game
        ? REFUSALS.REPLAY_UNAVAILABLE
        : forGood(missing)
          ? refusal(missing!)
          : !view && (dirError ?? missing)?.status === 0
            ? "连不上服务器，正在重试。"
            : null;

  return (
    <div className="replay" role="dialog" aria-label="对局回放">
      <div className="replay__stage" ref={stage}>
        {view?.snapshot && !message ? (
          <ReplayBoard frame={view} meId={meId} oppId={oppId} loading={!frame} hoverCard={hoverCard} />
        ) : (
          <div className="replay__blank">
            {message ? <p>{message}</p> : view ? <Intermission frame={view} meId={meId} /> : <span className="pulse" aria-hidden />}
          </div>
        )}
      </div>

      <aside className="replay__rail">
        <header className="replay__head">
          <button className="btn btn--ghost btn--small" onClick={onClose}>
            返回
          </button>
          <div className="replay__who">
            <b>对 {practice ? "电脑" : match.opponent ? <Name handle={match.opponent} /> : "—"}</b>
            <span className="muted">
              {MODE_NAME[match.mode ?? ""] ?? "对局"} · {new Date(match.finishedAtUtc).toLocaleDateString("zh-CN", { month: "numeric", day: "numeric" })} ·{" "}
              {match.voided ? "作废" : match.won ? "胜" : "负"}
            </span>
          </div>
        </header>

        {games.length > 1 && (
          <div className="replay__games" role="tablist" aria-label="选局">
            {games.map((g) => (
              <button
                key={g.gameNumber}
                role="tab"
                aria-selected={g.gameNumber === game}
                className={`replay__game${g.gameNumber === game ? " is-on" : ""}`}
                disabled={g.frameCount === 0}
                title={g.frameCount === 0 ? (g.startKind === "skipped" ? "这局没有开打" : "这局的记录读不到") : undefined}
                onClick={() => pickGame(g.gameNumber)}
              >
                第 {g.gameNumber} 局
                {g.winnerSeat && <small className={g.winnerSeat === dir?.selfSeat ? "records__win" : "records__loss"}>{g.winnerSeat === dir?.selfSeat ? "胜" : "负"}</small>}
              </button>
            ))}
          </div>
        )}

        <p className="replay__turn">{view ? turnLine(view, meId) : " "}</p>

        <div className="replay__log log">
          {view?.snapshot && <Log entries={entries} objects={viewObjects} meId={meId} oppId={practice ? undefined : oppId} full={false} />}
        </div>

        <div className="replay__controls">
          <div className="replay__track">
          <input
            className="replay__seek"
            type="range"
            min={0}
            max={Math.max(count - 1, 0)}
            value={at}
            disabled={!count}
            aria-label="进度"
            style={{ "--done": `${count > 1 ? (at / (count - 1)) * 100 : 0}%` } as CSSProperties}
            onChange={(e) => {
              setPlaying(false);
              go(Number(e.target.value));
            }}
          />
          <span className="replay__step">{count ? `${at + 1} / ${count}` : ""}</span>
          </div>
          <div className="replay__buttons">
            <button className="btn btn--ghost btn--small replay__icon" aria-label="回到开头" disabled={!count || at === 0} onClick={() => (setPlaying(false), go(0))}>
              <Icon d="M5 5h2.6v14H5zM19 5l-9.4 7 9.4 7z" />
            </button>
            <button className="btn btn--ghost btn--small replay__icon" aria-label="上一步" disabled={!count || at === 0} onClick={() => (setPlaying(false), go(at - 1))}>
              <Icon d="M15 5l-7 7 7 7" stroke />
            </button>
            <button
              className="btn btn--primary btn--small replay__play"
              aria-label={playing ? "暂停" : "播放"}
              disabled={!count || (!playing && at >= count - 1)}
              onClick={() => setPlaying(!playing)}
            >
              {playing ? <Icon d="M7 5h4v14H7zM13 5h4v14h-4z" /> : <Icon d="M7 4l13 8-13 8z" />}
            </button>
            <button className="btn btn--ghost btn--small replay__icon" aria-label="下一步" disabled={!count || at >= count - 1} onClick={() => (setPlaying(false), go(at + 1))}>
              <Icon d="M9 5l7 7-7 7" stroke />
            </button>
            <button className="btn btn--ghost btn--small replay__icon" aria-label="跳到结尾" disabled={!count || at >= count - 1} onClick={() => (setPlaying(false), go(count - 1))}>
              <Icon d="M16.4 5H19v14h-2.6zM5 5l9.4 7L5 19z" />
            </button>
            <button className="btn btn--ghost btn--small replay__speed" aria-label="播放速度" onClick={() => setSpeed(SPEEDS[(SPEEDS.indexOf(speed) + 1) % SPEEDS.length])}>
              {speed}×
            </button>
          </div>
        </div>
      </aside>
      {view?.snapshot && <Flights key={game} snapshot={view.snapshot} meId={meId} batches={[{ seq: shown.current.at, events: view.events }]} frames />}
      {preview}
    </div>
  );
}

/**
 * The card preview on hover and the held card, both outside the board, which a narrow screen scales down. A new
 * frame can move the card under the pointer away, so it closes the preview; the held card is shown as the frame has it.
 */
export function useCardPreview(frame: ReplayFrame | null, objects: Record<string, GameObject>, meId: string) {
  const [hover, setHover] = useState<{ cardNo: string; object?: GameObject; rect: DOMRect } | null>(null);
  const [zoom, closeZoom] = useCardZoom(objects, () => setHover(null));
  useEffect(() => setHover(null), [frame]);
  const hoverCard: HoverHandler = (cardNo, object, from) => {
    if (cardNo && touchPointer()) return;
    setHover(cardNo && from ? { cardNo, object, rect: previewAnchor(from) } : null);
  };
  const hand = (frame?.snapshot?.players[meId]?.zones.hand ?? []) as string[];
  const preview = (
    <>
      <AnimatePresence>{zoom && <CardZoom key={zoom.object?.objectId ?? zoom.cardNo} {...zoom} onClose={closeZoom} />}</AnimatePresence>
      <AnimatePresence>
        {hover && !zoom && <HoverPreview key={hover.cardNo + (hover.object?.objectId ?? "")} {...hover} docked={Boolean(hover.object && hand.includes(hover.object.objectId))} />}
      </AnimatePresence>
    </>
  );
  return { hoverCard, preview };
}

const noSubscribe = () => () => {};
const zero = () => 0;

function Icon({ d, stroke }: { d: string; stroke?: boolean }) {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden>
      <path d={d} fill={stroke ? "none" : "currentColor"} stroke={stroke ? "currentColor" : "none"} strokeWidth={2.4} strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
}

/**
 * On a narrow screen the board keeps the table's proportions and is scaled down to the screen's width (the rail
 * goes under it); the scale is written to the stage as --s.
 */
export function useStageScale() {
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const stage = ref.current;
    if (!stage) return;
    const fit = () => stage.style.setProperty("--s", String(Math.min(1, stage.clientWidth / BOARD_WIDTH)));
    fit();
    const watch = new ResizeObserver(fit);
    watch.observe(stage);
    return () => watch.disconnect();
  }, []);
  return ref;
}
/** The width the board is laid out at before a narrow screen scales it (replay.css uses the same). */
const BOARD_WIDTH = 1000;

function turnLine(frame: ReplayFrame, meId: string) {
  const s = frame.snapshot;
  const winner = s?.timing.winnerPlayerId;
  if (frame.phase === "betweenGames") return `第 ${frame.gameNumber} 局结束`;
  if (frame.phase === "gameEnded" || frame.phase === "matchEnded") return !winner ? "双方都被判负" : winner === meId ? "你赢下了这局" : "对手赢下了这局";
  if (!s) return "";
  return `第 ${s.turnNumber} 回合 · ${(s.timing.turnPlayerId || s.activePlayerId) === meId ? "你的回合" : "对手的回合"}`;
}

/** Between two games of a series there is no board: the score so far stands in for it. */
function Intermission({ frame, meId }: { frame: ReplayFrame; meId: string }) {
  const wins = frame.wins ?? {};
  const mine = wins[meId] ?? 0;
  const theirs = Object.entries(wins).find(([id]) => id !== meId)?.[1] ?? 0;
  return (
    <p className="replay__score">
      <b>{mine}</b>
      <span className="muted">:</span>
      <b>{theirs}</b>
    </p>
  );
}

/**
 * The table as this player saw it at one frame, drawn with the live table's own pieces (score spine, sides,
 * battlefields, hand) but nothing to click: cards still show their preview on hover, and the piles open.
 */
export function ReplayBoard({ frame, meId, oppId, loading, hoverCard }: { frame: ReplayFrame; meId: string; oppId?: string; loading: boolean; hoverCard: HoverHandler }) {
  const snapshot = frame.snapshot!;
  const me = snapshot.players[meId];
  const opp = oppId ? snapshot.players[oppId] : Object.values(snapshot.players).find((p) => p.id !== meId);
  const objects = useMemo(() => objectsOf(frame), [frame]);
  // The cards this frame's events name light up, as the live table marks what just moved.
  const touched = useMemo(() => new Set(frame.events.flatMap((e) => (e.objectRefs ?? []).map((r) => r.objectId))), [frame]);
  const [zoneView, setZoneView] = useState<ZoneView>(null);
  const picked = new Set(snapshot.timing.publicRuleChoices?.map((c) => c.objectId));
  const marks = (o: GameObject | undefined): CardMark[] => {
    const out: CardMark[] = [];
    if (o && picked.has(o.objectId)) out.push("selected");
    if (o?.isAttacking) out.push("attacking");
    if (o?.isDefending) out.push("defending");
    if (o && touched.has(o.objectId)) out.push("recent");
    return out;
  };
  const render: RenderObject = (id, size = "board", opts) => {
    const o = objects[id];
    const gear = Object.values(objects).filter((x) => x.attachedToObjectId === id);
    return (
      <div className={`obj${gear.length ? " obj--equipped" : ""}`} key={id} data-oid={id}>
        <Card object={o} cardNo={o?.cardNo} size={size} peek={opts?.peek} animate={!opts?.still} marks={marks(o)} onHover={hoverCard} />
        {gear.length > 0 && (
          <div className="obj__gear" style={{ "--gear-n": gear.length } as CSSProperties}>
            {gear.map((a) => (
              <div key={a.objectId} className="obj__gear-item" data-oid={a.objectId}>
                <GearTag object={a} marks={marks(a)} onHover={hoverCard} />
              </div>
            ))}
          </div>
        )}
      </div>
    );
  };
  if (!me) return null;
  const battlefields: TableBattlefield[] = snapshot.table?.battlefields ?? [];
  const goal = snapshot.timing.winningScore || 8;
  const duel = snapshot.timing.spellDuel;
  const hand = me.zones.hand;
  const zoneIds = zoneView ? snapshot.players[zoneView.playerId]?.zones[zoneView.zone] ?? [] : [];

  return (
    <LayoutGroup>
      <div className={`table table--replay${loading ? " is-loading" : ""}`}>
        <ScoreSpine me={me} opp={opp} goal={goal} point={matchPoint(snapshot)} />
        <div className="board">
          <div className="board__rift" aria-hidden />
          {opp && <OpponentHand player={opp} />}
          {opp && (
            <Side player={opp} side="opp" render={render} onZone={noZone} legal={NO_LEGAL} onOpenZone={setZoneView} heroActions={() => []} onHeroAction={() => {}} />
          )}
          <div className="fields">
            {battlefields.map((bf) => (
              <Battlefield
                key={bf.battlefieldObjectId}
                bf={bf}
                meId={meId}
                oppId={opp?.id}
                objects={objects}
                render={render}
                onZone={noZone}
                legal={NO_LEGAL}
                hover={hoverCard}
                related={false}
                // Several can be contested at once, all in red: this is the one whose spell duel is on.
                mark={duel?.isActive && duel.battlefieldObjectId === bf.battlefieldObjectId ? "picked" : null}
                chainPending={(snapshot.stack?.length ?? 0) > 0}
              />
            ))}
          </div>
          <Side player={me} side="me" render={render} onZone={noZone} legal={NO_LEGAL} onOpenZone={setZoneView} heroActions={() => []} onHeroAction={() => {}} />
          {/* A watcher sees neither hand: the lower seat's is drawn face down, as the upper one always is. */}
          {me.zones.handHidden > 0 && !hand.length ? (
            <div className="hand hand--hidden">
              <OpponentHand player={me} />
            </div>
          ) : (
          <div className="hand" aria-label="你的手牌">
            {hand.map((id, i) => {
              const angle = (i - (hand.length - 1) / 2) * Math.min(5, 40 / Math.max(hand.length, 1));
              return (
                <div
                  className="hand__card"
                  key={id}
                  style={{ transform: `rotate(${angle}deg) translateY(${Math.abs(angle) * 1.6}px)`, ["--fan" as string]: `${angle}deg`, ["--i" as string]: i }}
                  {...handTilt}
                >
                  {render(id, "hand")}
                </div>
              );
            })}
          </div>
          )}
          {zoneView && (
            <ZoneViewer
              zoneView={zoneView}
              zoneIds={zoneIds}
              objects={objects}
              heroActions={() => []}
              hoverCard={hoverCard}
              onClose={() => setZoneView(null)}
              onAction={() => {}}
            />
          )}
        </div>
      </div>
    </LayoutGroup>
  );
}
