import { useEffect, useState } from "react";
import { client, type ClientState } from "../net/client";
import { enabledCandidate } from "../game/actions";
import { useCards } from "../game/cards";
import { PackOpening } from "./PackOpening";
import { SealedBuilder } from "./sealed/SealedBuilder";
import { deckLock, draftFromSamePool, fieldUsesLeft, poolCounts, readDraft, rememberPool, seriesScore, writeDraft } from "../game/sealed";
import type { MatchSeries, Prompt, Snapshot } from "../game/types";
import { Seat } from "./Lobby";

/** Sealed rooms stay on this screen until a game is under way, including the gaps between games. */
export function sealedSetupOpen(snapshot: Snapshot) {
  if (snapshot.format !== "sealed") return false;
  const phase = snapshot.series?.phase;
  if (phase === "choosing_play_order" || phase === "submitting_decks") return true;
  return phase !== "finished" && snapshot.timing.roomStatus !== "IN_PROGRESS" && !snapshot.timing.winnerPlayerId;
}

export function SealedScreen({ state, snapshot, prompt }: { state: ClientState; snapshot: Snapshot; prompt: Prompt | null }) {
  useCards();
  const [draft, setDraft] = useState(() => readDraft(state.roomId, state.handle));
  // Tearing the last pack already counts every pack as opened; stay on the packs until the player moves on.
  const [stayOnPacks, setStayOnPacks] = useState(false);
  const pool = snapshot.sealedPool;
  const series = snapshot.series ?? null;
  const me = snapshot.players[state.handle];
  const opponent = Object.values(snapshot.players).find((p) => p.id !== state.handle);
  const bestOf = snapshot.bestOf ?? series?.bestOf ?? 1;
  const lock = deckLock(series, state.handle);
  // The server's copy wins, so a reconnect on another device needs nothing from this browser.
  const lockedDeck = series?.lockedDeck;
  const deck = lockedDeck ? { ...lockedDeck, battlefields: lock === "all" || !draft.deck.battlefields.length ? lockedDeck.battlefields : draft.deck.battlefields } : draft.deck;

  const update = (next: typeof draft) => {
    setDraft(next);
    writeDraft(state.roomId, state.handle, next);
  };

  // A new game starts from the last deck, minus any battlefield that has now been used up.
  const gameNumber = series?.gameNumber ?? 1;
  useEffect(() => {
    if (!pool) return;
    rememberPool(state.roomId, state.handle, pool, bestOf);
    if (draft.forGame === gameNumber) return;
    if (lock !== "none") return update({ ...draft, forGame: gameNumber, packsOpened: pool.packs.length, deck });
    // A room opened with the pools of an earlier one (ADR 0009) starts from the deck built there.
    const base = draft.deck.mainDeck.length ? draft : (draftFromSamePool(state.roomId, state.handle, pool) ?? draft);
    const owned = poolCounts(pool);
    const left = new Map<string, number>();
    const battlefields = base.deck.battlefields.filter((no) => {
      const uses = fieldUsesLeft(no, owned.get(no) ?? 0, series?.usedBattlefields[state.handle]) - (left.get(no) ?? 0);
      left.set(no, (left.get(no) ?? 0) + 1);
      return uses > 0;
    });
    update({ ...base, forGame: gameNumber, deck: { ...base.deck, battlefields } });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [gameNumber, pool]);

  let body;
  if (series?.phase === "choosing_play_order") body = <PlayOrder series={series} meId={state.handle} prompt={prompt} pending={state.pending} drawn={lock === "all"} />;
  else if (!pool) body = <p className="sealed__wait muted">{prompt?.reason ?? "等待服务器发放卡包…"}</p>;
  else if (lock === "none" && (stayOnPacks || draft.packsOpened < pool.packs.length))
    body = (
      <PackOpening
        pool={pool}
        opened={draft.packsOpened}
        onSeen={(n) => {
          setStayOnPacks(true);
          update({ ...draft, packsOpened: n });
        }}
        onDone={() => {
          setStayOnPacks(false);
          update({ ...draft, packsOpened: pool.packs.length });
        }}
      />
    );
  else
    body = (
      <SealedBuilder
        pool={pool}
        bestOf={bestOf}
        deck={deck}
        lock={lock}
        onChange={(deck) => update({ ...draft, deck })}
        prompt={prompt}
        pending={state.pending}
        submitted={Boolean(me?.deckSubmitted)}
        usedBefore={series?.usedBattlefields[state.handle]}
        opponentSideboard={opponent ? snapshot.sideboardCounts?.[opponent.id] : undefined}
        gameNumber={gameNumber}
      />
    );

  const score = series && series.bestOf > 1 ? seriesScore(series, state.handle) : null;
  return (
    <main className="sealed">
      <header className="sealed__head">
        <div>
          <p className="muted small">
            现开{snapshot.sealedPacks?.length ? ` · ${snapshot.sealedPacks.map((p) => `${p.setCode}×${p.count}`).join(" + ")}` : ""}
            {bestOf === 3 ? " · 三局两胜" : " · 单局"}
          </p>
          <button className="setup__code" title="复制房间号" onClick={() => void navigator.clipboard?.writeText(state.roomId)}>
            {state.roomId}
          </button>
        </div>
        {score && (
          <p className="sealed__score" aria-label={`第 ${series!.gameNumber} 局，总比分 ${score.mine} 比 ${score.theirs}`}>
            <small>第 {series!.gameNumber} 局</small>
            <b>
              {score.mine} : {score.theirs}
            </b>
          </p>
        )}
        <div className="setup__seats">
          <Seat name={me?.name ?? state.handle} deck={me?.deckSubmitted} ready={me?.ready} self />
          <span className="setup__vs">对</span>
          <Seat name={opponent?.name} deck={opponent?.deckSubmitted} ready={opponent?.ready} />
        </div>
        <button className="btn btn--ghost" onClick={() => client.leaveRoom()}>
          返回大厅
        </button>
      </header>
      {body}
    </main>
  );
}

function PlayOrder({ series, meId, prompt, pending, drawn }: { series: MatchSeries; meId: string; prompt: Prompt | null; pending: boolean; drawn: boolean }) {
  const chooser = series.playOrderChooserPlayerId;
  const canChoose = Boolean(enabledCandidate(prompt, "CHOOSE_PLAY_ORDER"));
  const first = series.gameNumber === 1;
  return (
    <section className="sealed__order">
      <h2>{series.bestOf > 1 ? `第 ${series.gameNumber} 局 · 先后手` : "先后手"}</h2>
      {canChoose ? (
        <>
          <p className="muted">{first ? "你被随机选中来决定先后手。" : drawn ? "上一局打平，由你决定这一局的先后手。" : `第 ${series.gameNumber - 1} 局你落败，由你决定这一局的先后手。`}</p>
          <div className="lobby__row">
            <button className="btn btn--primary" disabled={pending} onClick={() => void client.submit({ cmdType: "CHOOSE_PLAY_ORDER", goFirst: true })}>
              我先手
            </button>
            <button className="btn" disabled={pending} onClick={() => void client.submit({ cmdType: "CHOOSE_PLAY_ORDER", goFirst: false })}>
              我后手
            </button>
          </div>
        </>
      ) : (
        <p className="muted">{chooser && chooser !== meId ? `${first ? "" : drawn ? "上一局打平。" : `第 ${series.gameNumber - 1} 局你获胜。`}等待 ${chooser} 决定先后手…` : (prompt?.reason ?? "等待服务器…")}</p>
      )}
    </section>
  );
}
