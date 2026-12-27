import { useEffect, useState } from "react";
import { client, type ClientState } from "../net/client";
import { RoomCode } from "./RoomCode";
import { useCards } from "../game/cards";
import { PackOpening } from "./PackOpening";
import { SealedBuilder } from "./sealed/SealedBuilder";
import { draftSetsText } from "../game/draft";
import { gameOver } from "../game/endReason";
import { deckLock, draftFromSamePool, fieldUsesLeft, packMixLabel, poolCounts, readDraft, rememberPool, writeDraft, type SealedDeck } from "../game/sealed";
import type { OpeningDeck, Prompt, SealedSet, Snapshot } from "../game/types";
import { PlayOrder, SeriesScore } from "./Series";
import { Seat } from "./Lobby";

/** Sealed rooms stay on this screen until a game is under way, including the gaps between games. */
export function sealedSetupOpen(snapshot: Snapshot) {
  if (snapshot.format !== "sealed") return false;
  const phase = snapshot.series?.phase;
  if (phase === "choosing_play_order" || phase === "submitting_decks") return true;
  return phase !== "finished" && snapshot.timing.roomStatus !== "IN_PROGRESS" && !gameOver(snapshot);
}

const asSealed = (d: OpeningDeck): SealedDeck => ({
  legendCardNo: d.legendCardNo,
  championCardNo: d.championCardNo,
  mainDeck: d.mainDeck,
  runeDeck: d.runeDeck,
  battlefields: d.battlefields,
  additionalLegendCardNos: d.additionalLegendCardNos,
});

export function SealedScreen({ state, snapshot, prompt }: { state: ClientState; snapshot: Snapshot; prompt: Prompt | null }) {
  useCards();
  const [draft, setDraft] = useState(() => readDraft(state.roomId, state.handle));
  // Tearing the last pack already counts every pack as opened; stay on the packs until the player moves on.
  const [stayOnPacks, setStayOnPacks] = useState(false);
  // Set names for the header of a custom pack list or a draft; the codes stand in until they load.
  const [sets, setSets] = useState<SealedSet[]>([]);
  const named = Boolean(snapshot.sealedPacks?.length || snapshot.draftSets?.length);
  useEffect(() => {
    if (!named) return;
    let alive = true;
    void client.listSealedSets().then((list) => alive && list && setSets(list));
    return () => {
      alive = false;
    };
  }, [state.server, named]);
  const pool = snapshot.sealedPool;
  const series = snapshot.series ?? null;
  const me = snapshot.players[state.handle];
  const opponent = Object.values(snapshot.players).find((p) => p.id !== state.handle);
  const bestOf = snapshot.bestOf ?? series?.bestOf ?? 1;
  const lock = deckLock(series, state.handle);
  // The server's copy wins, so a reconnect on another device needs nothing from this browser.
  const lockedDeck = series?.lockedDeck;
  // The deck this seat already submitted for this game, sent back by the server (#1138), so a seat that moved to
  // another browser can ready with it instead of building it again (AUD-082).
  const registered = snapshot.openingSetup?.ownDeck?.mainDeck.length ? asSealed(snapshot.openingSetup.ownDeck) : null;
  const deck = lockedDeck ? { ...lockedDeck, battlefields: lock === "all" || !draft.deck.battlefields.length ? lockedDeck.battlefields : draft.deck.battlefields } : draft.deck;

  const update = (next: typeof draft) => {
    setDraft(next);
    writeDraft(state.roomId, state.handle, next);
  };

  // A new game starts from the last deck, minus any battlefield that has now been used up.
  const gameNumber = series?.gameNumber ?? 1;
  useEffect(() => {
    if (!pool) return;
    // Drafted cards are not dealt again (the server refuses), so only a sealed room's pools are kept to reopen.
    if (!snapshot.twoPlayerDraft) rememberPool(state.roomId, state.handle, pool, bestOf);
    if (draft.forGame === gameNumber) return;
    if (lock !== "none") return update({ ...draft, forGame: gameNumber, edited: false, packsOpened: pool.packs.length, deck });
    // A room opened with the pools of an earlier one (ADR 0009) starts from the deck built there.
    const base = draft.deck.mainDeck.length
      ? draft
      : registered
        ? { deck: registered, packsOpened: pool.packs.length }
        : (draftFromSamePool(state.roomId, state.handle, pool) ?? draft);
    const owned = poolCounts(pool);
    const left = new Map<string, number>();
    const battlefields = base.deck.battlefields.filter((no) => {
      const uses = fieldUsesLeft(no, owned.get(no) ?? 0, series?.usedBattlefields[state.handle]) - (left.get(no) ?? 0);
      left.set(no, (left.get(no) ?? 0) + 1);
      return uses > 0;
    });
    update({ ...base, forGame: gameNumber, edited: false, deck: { ...base.deck, battlefields } });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [gameNumber, pool]);

  // A submission made on another device after this page opened fills an empty draft here; edits stay as they are,
  // a draft emptied by hand included, on this page and after a reload.
  const registeredKey = registered ? JSON.stringify(registered) : "";
  useEffect(() => {
    if (!pool || lock !== "none" || !registered || draft.forGame !== gameNumber || draft.edited || draft.deck.mainDeck.length) return;
    update({ ...draft, deck: registered, packsOpened: pool.packs.length });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [registeredKey]);

  let body;
  if (series?.phase === "choosing_play_order") body = (
      <PlayOrder series={series} meId={state.handle} prompt={prompt} pending={state.pending} drawn={lock === "all"} summaries={snapshot.gameSummaries} />
    );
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
        onChange={(deck) => update({ ...draft, deck, edited: true })}
        prompt={prompt}
        pending={state.pending}
        submitted={Boolean(me?.deckSubmitted)}
        submittedDeck={lock === "none" ? registered : null}
        usedBefore={series?.usedBattlefields[state.handle]}
        opponentSideboard={opponent ? snapshot.sideboardCounts?.[opponent.id] : undefined}
        gameNumber={gameNumber}
      />
    );

  return (
    <main className="sealed">
      <header className="sealed__head">
        <div>
          <p className="muted small">
            {snapshot.twoPlayerDraft ? "两人轮抽" : "现开"}
            {snapshot.sealedPacks?.length ? ` · ${packMixLabel(snapshot.sealedPacks, sets)}` : ""}
            {snapshot.draftSets?.length ? ` · ${draftSetsText(snapshot.draftSets, (code) => sets.find((s) => s.setCode === code)?.name ?? code)}` : ""}
            {bestOf === 3 ? " · 三局两胜" : " · 单局"}
          </p>
          <RoomCode code={state.roomId} className="setup__code" />
        </div>
        {series && series.bestOf > 1 && <SeriesScore series={series} meId={state.handle} />}
        <div className="setup__seats">
          <Seat handle={state.handle} deck={me?.deckSubmitted} ready={me?.ready} self />
          <span className="setup__vs">对</span>
          <Seat handle={opponent?.id} deck={opponent?.deckSubmitted} ready={opponent?.ready} />
        </div>
        <button className="btn btn--ghost" onClick={() => client.leaveRoom()}>
          返回大厅
        </button>
      </header>
      {body}
    </main>
  );
}
