import { useEffect, useMemo, useState } from "react";
import { client, type ClientState } from "../net/client";
import { cardInfo, cardName, COLOR_HEX, useCards } from "../game/cards";
import type { PreconstructedDeck, PublicMatch, SealedPackChoice, SealedSet, Snapshot, Prompt, UnfinishedMatch } from "../game/types";
import { MIX_MAX_PACKS, MIX_MIN_PACKS, packMixLabel, readPoolInfo } from "../game/sealed";
import { deckProblems, newDeckFrom, parseDeck, saveDeck, useCustomDecks, type CustomDeck } from "../game/decks";
import { DeckBuilder } from "./DeckBuilder";
import { preloadArt } from "../game/art";
import { enabledCandidate } from "../game/actions";
import { LEVEL_LABEL, startPractice, usePractice } from "../ai/practice";
import type { Level } from "../ai/policy";
import { Showcase } from "./Ambient";
import { CitySetup } from "./CitySetup";
import { cityDeckProblem, citySplit, isCityRule, OPENING_HINT, OPENING_LABEL, OPENING_RULES, openingTag, type OpeningRule } from "../game/opening";
import { sameAsSubmitted } from "../game/matchDeck";

const LEVEL_HINT: Record<Level, string> = { easy: "随意出牌和移动，适合第一次上手", normal: "优先铺场，往能赢下的战场推进" };

export function ConnectScreen({ state }: { state: ClientState }) {
  const [handle, setHandle] = useState(state.handle);
  const [server, setServer] = useState(state.server);
  const busy = state.phase === "connecting";

  return (
    <main className="gate">
      <div className="gate__mark" aria-hidden />
      <h1 className="gate__title">符文战场</h1>
      <form
        className="gate__form"
        onSubmit={(e) => {
          e.preventDefault();
          if (handle.trim()) void client.connect(server.trim(), handle);
        }}
      >
        <label className="formfield">
          <input
            value={handle}
            onChange={(e) => setHandle(e.target.value)}
            placeholder="玩家名"
            aria-label="玩家名"
            autoFocus
            maxLength={24}
          />
        </label>
        <details className="gate__advanced">
          <summary>服务器地址</summary>
          <label className="formfield">
            <input value={server} onChange={(e) => setServer(e.target.value)} aria-label="服务器地址" />
          </label>
        </details>
        <button className="btn btn--primary" type="submit" disabled={busy || !handle.trim()}>
          {busy ? "正在连接…" : "进入大厅"}
        </button>
        {state.connectionNote && <p className="gate__note">{state.connectionNote}</p>}
      </form>
    </main>
  );
}

export function LobbyScreen({ state }: { state: ClientState }) {
  const [code, setCode] = useState("");
  const [rooms, setRooms] = useState<PublicMatch[]>([]);
  const [roomRule, setRoomRule] = useState<OpeningRule>("STANDARD");
  const [sets, setSets] = useState<SealedSet[]>([]);
  const [sealedSet, setSealedSet] = useState("");
  const [bestOf, setBestOf] = useState<1 | 3>(1);
  const [mixing, setMixing] = useState(false);
  const [mix, setMix] = useState<Record<string, number>>({});

  useEffect(() => {
    let alive = true;
    const refresh = () =>
      client
        .listRooms()
        .then((r) => alive && setRooms(r.filter((room) => room.hostPlayerId !== state.handle)))
        .catch(() => undefined);
    void refresh();
    const timer = setInterval(refresh, 4000);
    return () => {
      alive = false;
      clearInterval(timer);
    };
  }, [state.handle]);

  useEffect(() => {
    let alive = true;
    void client.listSealedSets().then((list) => {
      if (!alive) return;
      setSets(list);
      setSealedSet((current) => current || list[0]?.setCode || "");
      // Start the mix as an even split of the first two sets, which adds up to the official six.
      setMix((current) => (Object.keys(current).length ? current : Object.fromEntries(list.map((s, i) => [s.setCode, i < 2 ? (list.length > 1 ? 3 : 6) : 0]))));
    });
    return () => {
      alive = false;
    };
  }, [state.server]);

  const matching = state.phase === "matchmaking";
  const roomRules = (r: PublicMatch) =>
    r.format === "sealed"
      ? `现开 · ${r.sealedPacks?.length ? packMixLabel(r.sealedPacks, sets) : (sets.find((s) => s.setCode === r.setCode)?.name ?? r.setCode)} · ${r.bestOf === 3 ? "三局两胜" : "单局"}`
      : openingTag(r.openingRule);
  const packs: SealedPackChoice[] = sets.flatMap((s) => ((mix[s.setCode] ?? 0) > 0 ? [{ setCode: s.setCode, count: mix[s.setCode] }] : []));
  const mixTotal = packs.reduce((a, p) => a + p.count, 0);
  const mixOk = mixTotal >= MIX_MIN_PACKS && mixTotal <= MIX_MAX_PACKS;
  const bump = (setCode: string, by: number) => setMix((m) => ({ ...m, [setCode]: Math.max(0, Math.min(MIX_MAX_PACKS, (m[setCode] ?? 0) + by)) }));

  return (
    <main className="gate gate--lobby">
      <header className="lobby__head">
        <Showcase />
        <h1 className="gate__title gate__title--small">符文战场</h1>
        <p className="lobby__who">
          <strong>{state.handle}</strong>
        </p>
      </header>
      <section className="lobby__grid">
        <Unfinished handle={state.handle} disabled={matching} />
        <div className="lobby__block">
          <h2>快速匹配</h2>
          {matching ? (
            <div className="lobby__matching">
              <span className="pulse" aria-hidden /> 正在寻找对手…
              <button className="btn btn--ghost" onClick={() => void client.cancelMatch()}>
                取消匹配
              </button>
            </div>
          ) : (
            <button className="btn btn--primary" onClick={() => void client.quickMatch()}>
              开始匹配
            </button>
          )}
        </div>
        <div className="lobby__block">
          <h2>好友对战</h2>
          <RulePicker value={roomRule} onChange={setRoomRule} />
          <div className="lobby__row">
            <button className="btn" disabled={matching} onClick={() => void client.createRoom(roomRule)}>
              创建房间
            </button>
          </div>
          <form
            className="lobby__row"
            onSubmit={(e) => {
              e.preventDefault();
              if (code.trim()) void client.joinRoom(code.trim().toUpperCase());
            }}
          >
            <input
              className="input"
              value={code}
              onChange={(e) => setCode(e.target.value)}
              placeholder="房间号"
              aria-label="房间号"
            />
            <button className="btn" type="submit" disabled={matching || !code.trim()}>
              加入
            </button>
          </form>
        </div>
        <PracticeBlock server={state.server} disabled={matching} />
        {sets.length > 0 && (
          <div className="lobby__block lobby__block--wide">
            <h2>现开赛</h2>
            {mixing && <p className="muted small">非官方玩法 · 合计 {MIX_MIN_PACKS}–{MIX_MAX_PACKS} 包，双方相同</p>}
            <div className="lobby__options">
              <div className="lobby__option" role="radiogroup" aria-label="卡包">
                <span className="muted small">卡包</span>
                <button role="radio" aria-checked={!mixing} className={`chip${!mixing ? " chip--on" : ""}`} onClick={() => setMixing(false)}>
                  单一系列
                </button>
                <button role="radio" aria-checked={mixing} className={`chip${mixing ? " chip--on" : ""}`} onClick={() => setMixing(true)}>
                  自由组合
                </button>
              </div>
              {mixing ? (
                <div className="lobby__option lobby__mix" aria-label="卡包组合">
                  {sets.map((s) => (
                    <span key={s.setCode} className={`mix${(mix[s.setCode] ?? 0) > 0 ? " mix--on" : ""}`}>
                      <span>{s.name}</span>
                      <button className="mix__step" aria-label={`${s.name}少一包`} disabled={(mix[s.setCode] ?? 0) === 0} onClick={() => bump(s.setCode, -1)}>
                        −
                      </button>
                      <b>{mix[s.setCode] ?? 0}</b>
                      <button className="mix__step" aria-label={`${s.name}多一包`} disabled={mixTotal >= MIX_MAX_PACKS} onClick={() => bump(s.setCode, 1)}>
                        ＋
                      </button>
                    </span>
                  ))}
                  <span className={`small${mixOk ? " muted" : " mix__bad"}`}>
                    共 {mixTotal} 包{mixOk ? "" : `，需 ${MIX_MIN_PACKS}–${MIX_MAX_PACKS} 包`}
                  </span>
                </div>
              ) : (
                <div className="lobby__option" role="radiogroup" aria-label="系列">
                  <span className="muted small">系列</span>
                  {sets.map((s) => (
                    <button key={s.setCode} role="radio" aria-checked={s.setCode === sealedSet} className={`chip${s.setCode === sealedSet ? " chip--on" : ""}`} onClick={() => setSealedSet(s.setCode)}>
                      {s.name}
                    </button>
                  ))}
                </div>
              )}
              <div className="lobby__option" role="radiogroup" aria-label="赛制">
                <span className="muted small">赛制</span>
                {(
                  [
                    [1, "单局"],
                    [3, "三局两胜"],
                  ] as const
                ).map(([n, label]) => (
                  <button key={n} role="radio" aria-checked={n === bestOf} className={`chip${n === bestOf ? " chip--on" : ""}`} onClick={() => setBestOf(n)}>
                    {label}
                  </button>
                ))}
              </div>
              <button
                className="btn btn--primary"
                disabled={matching || (mixing ? !mixOk : !sealedSet)}
                onClick={() => void (mixing ? client.createSealedRoom(null, bestOf, packs) : client.createSealedRoom(sealedSet, bestOf))}
              >
                创建现开房间
              </button>
            </div>
          </div>
        )}
        <div className="lobby__block lobby__block--wide">
          <h2>等待中的房间</h2>
          {rooms.length === 0 ? (
            <p className="muted">暂无</p>
          ) : (
            <ul className="rooms">
              {rooms.map((r) => (
                <li key={r.roomId}>
                  <span className="rooms__code">{r.roomId}</span>
                  <span className="muted">
                    {r.hostPlayerId}，{r.seatCount}/{r.capacity} 人
                  </span>
                  {roomRules(r) && <span className="rooms__rules">{roomRules(r)}</span>}
                  <button className="btn btn--small" disabled={matching} onClick={() => void client.joinRoom(r.roomId)}>
                    加入
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>
      </section>
      <Records server={state.server} handle={state.handle} />
    </main>
  );
}

const RESUME_ERRORS: Record<string, string> = { SNAPSHOT_MISSING: "没有可用的存档", SNAPSHOT_INCOMPATIBLE: "存档和当前版本不兼容" };

/**
 * This player's unfinished matches on a development server with saves (ADR 0008). A match the running build
 * still loads is joined again; one saved by another build can be continued in a new room from its last
 * snapshot (续开). A sealed room this browser played can also open a new room with the same pools, carrying
 * the deck built there (ADR 0009). Any entry can be removed for both players; the server cleans up the obviously
 * dead ones by itself. The block is absent when there is nothing unfinished.
 */
function Unfinished({ handle, disabled }: { handle: string; disabled: boolean }) {
  const [list, setList] = useState<UnfinishedMatch[]>([]);
  const [busy, setBusy] = useState(false);
  // Removal deletes the match for the other player too, so it takes a second click on the same entry.
  const [confirming, setConfirming] = useState<string | null>(null);
  useEffect(() => {
    let alive = true;
    void client.listUnfinished().then((l) => alive && setList(l));
    return () => {
      alive = false;
    };
  }, [handle]);
  if (!list.length) return null;
  const run = async (task: () => Promise<unknown>) => {
    setBusy(true);
    try {
      await task();
    } finally {
      setBusy(false);
    }
  };
  return (
    <div className="lobby__block lobby__block--wide">
      <h2>未完成的对局</h2>
      <ul className="rooms">
        {list.map((m) => {
          const others = m.players.map((p) => p.playerId).filter((id) => id !== handle);
          const pool = readPoolInfo(m.roomId, handle);
          return (
            <li key={m.roomId}>
              <span className="rooms__code">{m.roomId}</span>
              <span className="muted">
                {others.length ? `对 ${others.join("、")}` : "等待对手"} · {new Date(m.updatedAt).toLocaleString("zh-CN", { month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" })}
              </span>
              {m.canRecoverDirectly ? (
                <button className="btn btn--small btn--primary" disabled={disabled || busy} onClick={() => void run(() => client.joinRoom(m.roomId))}>
                  回到对局
                </button>
              ) : m.canResume ? (
                <button className="btn btn--small btn--primary" disabled={disabled || busy} onClick={() => void run(() => client.resumeMatch(m.roomId))}>
                  续开
                </button>
              ) : (
                <span className="muted small">{RESUME_ERRORS[m.resumeError ?? ""] ?? "暂时无法继续"}</span>
              )}
              {pool && !m.canRecoverDirectly && (
                <button
                  className="btn btn--small"
                  disabled={disabled || busy}
                  onClick={() => void run(() => client.createSealedRoom(pool.setCode, pool.bestOf, pool.packs, m.roomId))}
                >
                  同卡池开新房
                </button>
              )}
              <button
                className={`btn btn--small ${confirming === m.roomId ? "btn--danger" : "btn--ghost"}`}
                disabled={disabled || busy}
                onBlur={() => setConfirming(null)}
                onMouseLeave={() => setConfirming(null)}
                onClick={() =>
                  confirming === m.roomId
                    ? void run(async () => {
                        setConfirming(null);
                        if (await client.removeUnfinished(m.roomId)) setList((l) => l.filter((x) => x.roomId !== m.roomId));
                      })
                    : setConfirming(m.roomId)
                }
              >
                {confirming === m.roomId ? "确认移除" : "移除"}
              </button>
            </li>
          );
        })}
      </ul>
    </div>
  );
}

type Profile = { handle: string; totalMatches: number; wins: number; losses: number; winRate: number };
type MatchRecord = { roomId: string; winnerPlayerId: string; finishedAt: string; players: { playerId: string; score: number; won: boolean }[] };
type Ranked = Profile & { rank: number };

/** This player's record, recent matches and the server's leaderboard. */
function Records({ server, handle }: { server: string; handle: string }) {
  const [profile, setProfile] = useState<Profile | null>(null);
  const [matches, setMatches] = useState<MatchRecord[]>([]);
  const [board, setBoard] = useState<Ranked[]>([]);
  useEffect(() => {
    const base = server.replace(/\/$/, "");
    const get = <T,>(path: string) => fetch(base + path).then((r) => (r.ok ? (r.json() as Promise<T>) : Promise.reject(r.status)));
    const who = encodeURIComponent(handle);
    let alive = true;
    void Promise.allSettled([get<Profile>(`/players/${who}`), get<MatchRecord[]>(`/players/${who}/matches?limit=8`), get<Ranked[]>("/leaderboard?limit=10")]).then(([p, m, b]) => {
      if (!alive) return;
      if (p.status === "fulfilled") setProfile(p.value);
      if (m.status === "fulfilled") setMatches(m.value);
      if (b.status === "fulfilled") setBoard(b.value);
    });
    return () => {
      alive = false;
    };
  }, [server, handle]);

  if (!profile && !board.length) return null;
  const when = (iso: string) => {
    const d = new Date(iso);
    return Number.isNaN(d.getTime()) ? "" : d.toLocaleString("zh-CN", { month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" });
  };
  return (
    <section className="records">
      <div className="lobby__block">
        <h2>我的战绩</h2>
        {profile && profile.totalMatches > 0 ? (
          <p className="records__summary">
            <b>{profile.totalMatches}</b> 局 · <b className="records__win">{profile.wins}</b> 胜 <b className="records__loss">{profile.losses}</b> 负 · 胜率{" "}
            <b>{Math.round(profile.winRate * 100)}%</b>
          </p>
        ) : (
          <p className="muted">暂无</p>
        )}
        {matches.length > 0 && (
          <ul className="records__list">
            {matches.map((m) => {
              const me = m.players.find((p) => p.playerId === handle);
              const opp = m.players.find((p) => p.playerId !== handle);
              return (
                <li key={m.roomId + m.finishedAt}>
                  <span className={me?.won ? "records__win" : "records__loss"}>{me?.won ? "胜" : "负"}</span>
                  <span className="records__opp">对 {opp?.playerId ?? "—"}</span>
                  <span className="records__score">
                    {me?.score ?? 0} : {opp?.score ?? 0}
                  </span>
                  <span className="muted">{when(m.finishedAt)}</span>
                </li>
              );
            })}
          </ul>
        )}
      </div>
      <div className="lobby__block">
        <h2>排行榜</h2>
        {board.length === 0 ? (
          <p className="muted">暂无</p>
        ) : (
          <ol className="records__board">
            {board.map((r) => (
              <li key={r.handle} className={r.handle === handle ? "is-me" : ""}>
                <span className="records__rank">{r.rank}</span>
                <span className="records__opp">{r.handle}</span>
                <span className="muted">
                  {r.wins} 胜 {r.losses} 负
                </span>
                <span>{Math.round(r.winRate * 100)}%</span>
              </li>
            ))}
          </ol>
        )}
      </div>
    </section>
  );
}

export function SetupScreen({ state, snapshot, prompt }: { state: ClientState; snapshot: Snapshot | null; prompt: Prompt | null }) {
  const [decks, setDecks] = useState<PreconstructedDeck[]>([]);
  // The deck a room was registered with survives a reload, so a city room can still swap from the same pool.
  const deckKey = `riftbound.web.roomDeck.${state.roomId}`;
  const [deckId, setDeckId] = useState<string>(() => {
    try {
      return sessionStorage.getItem(deckKey) ?? "";
    } catch {
      return "";
    }
  });
  const [copied, setCopied] = useState(false);
  const custom = useCustomDecks();
  const [editing, setEditing] = useState<CustomDeck | null>(null);
  const [importing, setImporting] = useState<string | null>(null);
  const [importErrors, setImportErrors] = useState<string[]>([]);

  useEffect(() => {
    fetch(`${state.server.replace(/\/$/, "")}/decks/preconstructed`)
      .then((r) => r.json())
      .then((d: PreconstructedDeck[]) => {
        setDecks(d);
        setDeckId((current) => current || d[0]?.id || "");
      })
      .catch(() => client.toast("无法读取预组卡组列表"));
  }, [state.server]);

  const me = snapshot?.players[state.handle];
  const opponent = snapshot ? Object.values(snapshot.players).find((p) => p.id !== state.handle) : undefined;
  const practice = usePractice();
  const canSubmit = Boolean(enabledCandidate(prompt, "SUBMIT_DECK"));
  const canReady = Boolean(enabledCandidate(prompt, "READY"));
  const canUnready = Boolean(enabledCandidate(prompt, "UNREADY"));
  const all: PreconstructedDeck[] = [...custom, ...decks];
  const deck = all.find((d) => d.id === deckId);
  // Fetch the chosen deck's art while the player is still in setup, so the table opens fully drawn.
  useEffect(() => {
    if (deck) preloadArt([deck.legendCardNo, deck.championCardNo, ...deck.battlefields, ...deck.mainDeck, ...deck.runeDeck]);
  }, [deck]);
  const city = isCityRule(snapshot?.openingRule);
  const setup = snapshot?.openingSetup;
  const cityProblem = city && deck ? cityDeckProblem(deck) : null;
  const deckIssues = [...(deck && "custom" in deck ? deckProblems(deck) : []), ...(cityProblem ? [cityProblem] : [])];
  // Until READY the server takes another deck (#742): a different pick reads "改用此卡组" and must be sent before readying.
  const submitted = Boolean(me?.deckSubmitted);
  const split = deck && city ? citySplit(deck) : null;
  const changed = !submitted || !deck || !sameAsSubmitted(state.roomId, state.handle, { ...deck, mainDeck: split?.mainDeck ?? deck.mainDeck });

  const submitDeck = () => {
    if (!deck) return;
    try {
      sessionStorage.setItem(deckKey, deck.id);
    } catch {
      /* without storage a reload falls back to the first deck */
    }
    const split = city ? citySplit(deck) : null;
    void client.submit({
      cmdType: "SUBMIT_DECK",
      legendCardNo: deck.legendCardNo,
      championCardNo: deck.championCardNo,
      mainDeck: split?.mainDeck ?? deck.mainDeck,
      ...(split ? { sideboard: split.sideboard } : {}),
      runeDeck: deck.runeDeck,
      battlefields: deck.battlefields,
      ...(deck.additionalLegendCardNos?.length ? { additionalLegendCardNos: deck.additionalLegendCardNos } : {}),
    });
  };

  if (editing)
    return (
      <DeckBuilder
        initial={editing}
        onClose={() => {
          setDeckId(editing.id);
          setEditing(null);
        }}
      />
    );

  return (
    <main className="gate gate--setup">
      <header className="setup__head">
        <div>
          <button
            className="setup__code"
            title="复制房间号"
            onClick={() => {
              void navigator.clipboard?.writeText(state.roomId).then(() => setCopied(true));
            }}
          >
            {state.roomId}
          </button>
          {copied && <span className="muted">已复制</span>}
          {openingTag(snapshot?.openingRule) && (
            <span className="setup__rule" title={OPENING_HINT[snapshot!.openingRule as OpeningRule]}>
              {openingTag(snapshot?.openingRule)}
            </span>
          )}
        </div>
        <div className="setup__seats">
          <Seat name={me?.name ?? state.handle} deck={me?.deckSubmitted} ready={me?.ready} self />
          <span className="setup__vs">对</span>
          <Seat
            name={opponent?.name && practice?.roomId === state.roomId ? `电脑 · ${LEVEL_LABEL[practice.level]}` : opponent?.name}
            deck={opponent?.deckSubmitted}
            ready={opponent?.ready}
          />
        </div>
        <button className="btn btn--ghost" onClick={() => client.leaveRoom()}>
          返回大厅
        </button>
      </header>

      {city && setup?.stage === "SIDEBOARD" && deck ? (
        <CitySetup
          deck={deck}
          setup={setup}
          me={state.handle}
          rule={snapshot!.openingRule as OpeningRule}
          ready={!!me?.ready}
          canSubmit={canSubmit}
          canReady={canReady}
          canUnready={canUnready}
          pending={state.pending}
        />
      ) : (
      <section className="setup__body">
        <div className="setup__pick">
        <h2>{me?.deckSubmitted ? "卡组已提交" : "选择卡组"}</h2>
        <div className="decks" role="radiogroup" aria-label="预组卡组">
          {all.map((d) => {
            const legend = cardInfo(d.legendCardNo);
            const champion = cardInfo(d.championCardNo);
            return (
              <button
                key={d.id}
                role="radio"
                aria-checked={d.id === deckId}
                className={`deck${d.id === deckId ? " deck--on" : ""}`}
                disabled={!canSubmit}
                onClick={() => setDeckId(d.id)}
              >
                {champion?.image && <img src={champion.image} alt="" loading="lazy" />}
                <span className="deck__name">
                  {"custom" in d && <em className="deck__tag">自定义</em>}
                  {d.name}
                </span>
                <span className="deck__legend">{legend?.name ?? d.legendCardNo}</span>
              </button>
            );
          })}
        </div>
        <div className="setup__actions">
          {canSubmit && changed && (
            <button className="btn btn--primary" disabled={!deck || state.pending || deckIssues.length > 0} onClick={submitDeck}>
              {submitted ? "改用此卡组" : "使用此卡组"}
            </button>
          )}
          {canSubmit && deck && (
            <button className="btn btn--ghost" onClick={() => setEditing("custom" in deck ? (deck as CustomDeck) : newDeckFrom(deck))}>
              {"custom" in deck ? "编辑卡组" : "复制并编辑"}
            </button>
          )}
          {canSubmit && (
            <button className="btn btn--ghost" onClick={() => setEditing(newDeckFrom())}>
              新建卡组
            </button>
          )}
          {canSubmit && (
            <button className="btn btn--ghost" onClick={() => (setImporting(""), setImportErrors([]))}>
              导入卡组
            </button>
          )}
          {deckIssues.length > 0 && <p className="warn small">这套卡组还不完整：{deckIssues[0]}</p>}
          {canReady && !changed && (
            <button className="btn btn--primary" disabled={state.pending} onClick={() => void client.submit({ cmdType: "READY" })}>
              准备开战
            </button>
          )}
          {canUnready && (
            <button className="btn btn--ghost" disabled={state.pending} onClick={() => void client.submit({ cmdType: "UNREADY" })}>
              取消准备
            </button>
          )}
          {!canSubmit && !canReady && <p className="muted">{prompt?.reason ?? "等待服务器…"}</p>}
        </div>
        {importing !== null && (
          <div className="import">
            <textarea className="input import__text" rows={8} value={importing} onChange={(e) => setImporting(e.target.value)} placeholder={"# 卡组名\n传奇 UNL-181/219 戏命师\n主牌 3 …"} />
            {importErrors.length > 0 && (
              <ul className="db__problems">
                {importErrors.slice(0, 5).map((e) => (
                  <li key={e}>{e}</li>
                ))}
              </ul>
            )}
            <div className="lobby__row">
              <button
                className="btn btn--primary"
                disabled={!importing.trim()}
                onClick={() => {
                  const { deck: parsed, errors } = parseDeck(importing);
                  if (errors.length || !parsed.legendCardNo) {
                    setImportErrors(errors.length ? errors : ["没有找到传奇。"]);
                    return;
                  }
                  saveDeck(parsed);
                  setImporting(null);
                  setEditing(parsed);
                }}
              >
                导入并打开
              </button>
              <button className="btn btn--ghost" onClick={() => setImporting(null)}>
                取消
              </button>
            </div>
          </div>
        )}
        </div>
        {deck && <DeckPreview deck={deck} />}
      </section>
      )}
    </main>
  );
}

/** Sections of the main deck, in the order a player reads a list. */
const SECTIONS: [string, (category: string) => boolean][] = [
  ["单位", (c) => c.includes("单位")],
  ["法术", (c) => c.includes("法术")],
  ["装备", (c) => c.includes("装备")],
];

/**
 * The chosen deck at a glance: its key cards, the main deck by type and cost, the cost curve and runes.
 * In a game, `left` gives how many copies of each main-deck card are still in the deck.
 */
export function DeckPreview({ deck, left }: { deck: PreconstructedDeck; left?: Map<string, number> }) {
  useCards(); // re-render once card names and images arrive
  const [peek, setPeek] = useState<string | null>(null);
  const rows = useMemo(() => {
    const counts = new Map<string, number>();
    for (const no of deck.mainDeck) counts.set(no, (counts.get(no) ?? 0) + 1);
    return [...counts].map(([no, n]) => ({ no, n, info: cardInfo(no) })).sort((a, b) => (a.info?.cost ?? 99) - (b.info?.cost ?? 99) || (a.info?.name ?? a.no).localeCompare(b.info?.name ?? b.no, "zh"));
  }, [deck]);
  const curve = useMemo(() => {
    const bins = Array.from({ length: 8 }, () => 0);
    for (const no of deck.mainDeck) bins[Math.min(7, cardInfo(no)?.cost ?? 0)]++;
    return bins;
  }, [deck, rows]); // eslint-disable-line react-hooks/exhaustive-deps
  const peak = Math.max(1, ...curve);
  const runes = useMemo(() => {
    const byColor = new Map<string, number>();
    for (const no of deck.runeDeck) {
      const color = cardInfo(no)?.colors?.[0] ?? "colorless";
      byColor.set(color, (byColor.get(color) ?? 0) + 1);
    }
    return [...byColor];
  }, [deck, rows]); // eslint-disable-line react-hooks/exhaustive-deps
  const other = rows.filter((r) => !SECTIONS.some(([, test]) => test(r.info?.category ?? "")));

  const thumb = (no: string, label: string) => (
    <figure className="dp__key" key={label + no} onMouseEnter={() => setPeek(no)} onMouseLeave={() => setPeek(null)}>
      {cardInfo(no)?.image ? <img src={cardInfo(no)!.image} alt="" loading="lazy" /> : <span className="dp__keyname">{cardName(no)}</span>}
      <figcaption>
        <span className="muted">{label}</span> {cardName(no)}
      </figcaption>
    </figure>
  );
  const list = (title: string, items: typeof rows) =>
    items.length > 0 && (
      <div className="dp__section" key={title}>
        <h4>
          {title} <span className="muted">{items.reduce((a, r) => a + r.n, 0)}</span>
        </h4>
        <ul>
          {items.map((r) => (
            <li key={r.no} className={left?.get(r.no) === 0 ? "is-out" : undefined} onMouseEnter={() => setPeek(r.no)} onMouseLeave={() => setPeek(null)}>
              <span className="dp__cost">{r.info?.cost ?? "–"}</span>
              <span className="dp__dots">
                {(r.info?.colors ?? []).map((c) => (
                  <i key={c} style={{ background: COLOR_HEX[c] ?? COLOR_HEX.colorless }} />
                ))}
              </span>
              <span className="dp__name">{r.info?.name ?? r.no}</span>
              <span className="dp__count">{left ? `${left.get(r.no) ?? r.n}/${r.n}` : `×${r.n}`}</span>
            </li>
          ))}
        </ul>
      </div>
    );

  return (
    <aside className="dp" aria-label={`卡组预览：${deck.name}`}>
      {deck.name && <h3 className="dp__title">{deck.name}</h3>}
      {deck.description && <p className="dp__desc">{deck.description}</p>}
      <div className="dp__keys">
        {thumb(deck.legendCardNo, "传奇")}
        {thumb(deck.championCardNo, "英雄")}
      </div>
      <div className="dp__fields">
        <span className="muted">战场</span>
        {deck.battlefields.map((no) => (
          <span key={no} className="chip" onMouseEnter={() => setPeek(no)} onMouseLeave={() => setPeek(null)}>
            {cardName(no)}
          </span>
        ))}
      </div>
      <div className="dp__stats">
        <div className="dp__curve" aria-label="费用曲线">
          {curve.map((n, cost) => (
            <div key={cost} className="dp__bar" title={`${cost === 7 ? "7+" : cost} 费：${n} 张`}>
              <span style={{ height: `${(n / peak) * 100}%` }}>{n > 0 && <b>{n}</b>}</span>
              <small>{cost === 7 ? "7+" : cost}</small>
            </div>
          ))}
        </div>
        <div className="dp__runes" aria-label="符文">
          <span className="muted">符文 {deck.runeDeck.length}</span>
          {runes.map(([color, n]) => (
            <span key={color} className="dp__rune">
              <i style={{ background: COLOR_HEX[color] ?? COLOR_HEX.colorless }} />×{n}
            </span>
          ))}
        </div>
      </div>
      <div className="dp__list">
        {SECTIONS.map(([title, test]) => list(title, rows.filter((r) => test(r.info?.category ?? ""))))}
        {list("其他", other)}
      </div>
      {peek && cardInfo(peek)?.image && <img className="dp__peek" src={cardInfo(peek)!.image} alt={cardName(peek)} />}
    </aside>
  );
}

export function Seat({ name, deck, ready, self }: { name?: string; deck?: boolean; ready?: boolean; self?: boolean }) {
  return (
    <div className={`seat${self ? " seat--self" : " seat--opp"}`}>
      <span className="seat__name">{name ?? "等待对手加入"}</span>
      <span className="seat__state">{!name ? "空位" : ready ? "已准备" : deck ? "已选卡组" : "选卡组中"}</span>
    </div>
  );
}

/** Practice against the computer: it joins a fresh room with a preconstructed deck. */
function PracticeBlock({ server, disabled }: { server: string; disabled: boolean }) {
  const [level, setLevel] = useState<Level>("normal");
  const [deckId, setDeckId] = useState("random");
  const [decks, setDecks] = useState<PreconstructedDeck[]>([]);
  const [starting, setStarting] = useState(false);
  const [rule, setRule] = useState<OpeningRule>("STANDARD");
  useEffect(() => {
    fetch(`${server.replace(/\/$/, "")}/decks/preconstructed`)
      .then((r) => r.json())
      .then((d: PreconstructedDeck[]) => setDecks(d))
      .catch(() => undefined);
  }, [server]);
  return (
    <div className="lobby__block lobby__block--wide lobby__practice">
      <h2>人机练习</h2>
      <div className="lobby__options">
        <div className="lobby__option" role="radiogroup" aria-label="难度">
          <span className="muted small">难度</span>
          {(Object.keys(LEVEL_LABEL) as Level[]).map((l) => (
            <button key={l} role="radio" aria-checked={level === l} className={`chip${level === l ? " chip--on" : ""}`} onClick={() => setLevel(l)} title={LEVEL_HINT[l]}>
              {LEVEL_LABEL[l]}
            </button>
          ))}
        </div>
        <label className="lobby__option">
          <span className="muted small">电脑卡组</span>
          <select className="input lobby__select" value={deckId} onChange={(e) => setDeckId(e.target.value)}>
            <option value="random">随机</option>
            {decks.map((d) => (
              <option key={d.id} value={d.id}>
                {d.name}
              </option>
            ))}
          </select>
        </label>
        <RulePicker value={rule} onChange={setRule} />
        <button
          className="btn btn--primary"
          disabled={disabled || starting}
          onClick={() => {
            setStarting(true);
            void startPractice(level, deckId, rule).finally(() => setStarting(false));
          }}
        >
          {starting ? "正在准备…" : "开始练习"}
        </button>
      </div>
    </div>
  );
}

/** The opening a new constructed room uses; the three test modes say what they change on hover. */
function RulePicker({ value, onChange }: { value: OpeningRule; onChange: (rule: OpeningRule) => void }) {
  return (
    <div className="lobby__option" role="radiogroup" aria-label="开局规则">
      <span className="muted small">开局</span>
      {OPENING_RULES.map((r) => (
        <button key={r} role="radio" aria-checked={value === r} className={`chip${value === r ? " chip--on" : ""}`} onClick={() => onChange(r)} title={OPENING_HINT[r]}>
          {OPENING_LABEL[r]}
        </button>
      ))}
    </div>
  );
}
