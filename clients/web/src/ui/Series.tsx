import { useEffect, useState } from "react";
import { client } from "../net/client";
import { enabledCandidate } from "../game/actions";
import { cardInfo, cardName, useCards } from "../game/cards";
import { seriesScore } from "../game/sealed";
import type { MatchSeries, Prompt } from "../game/types";

/** Game number and match score of a best-of-three, shown in the room header between games. */
export function SeriesScore({ series, meId }: { series: MatchSeries; meId: string }) {
  const score = seriesScore(series, meId);
  return (
    <p className="sealed__score" aria-label={`第 ${series.gameNumber} 局，总比分 ${score.mine} 比 ${score.theirs}`}>
      <small>第 {series.gameNumber} 局</small>
      <b>
        {score.mine} : {score.theirs}
      </b>
    </p>
  );
}

/** The first game's randomly picked player, or the last game's loser, decides who goes first (tournament 404, 407). */
export function PlayOrder({ series, meId, prompt, pending, drawn }: { series: MatchSeries; meId: string; prompt: Prompt | null; pending: boolean; drawn: boolean }) {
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

type FieldProps = {
  series: MatchSeries;
  meId: string;
  prompt: Prompt | null;
  pending: boolean;
  ready: boolean;
  /** The registered battlefields when this browser knows them; otherwise the list comes from the prompt. */
  deckFields?: string[];
  /** The server's record of this game's pick, where the room sends one (city rooms). */
  selected?: string | null;
  /** City rooms lock a pick at once, so it takes a second press to send. */
  lockOnPick?: boolean;
};

/*
 * Constructed best-of-three: before each game a player secretly picks one registered battlefield, and both are
 * revealed together when the game opens. A field used in a decided game is out for the rest of the match
 * (core 488.5); after a draw the same pair is replayed (tournament 406.1.b), so the server offers only that one.
 */
export function SeriesBattlefield({ series, meId, prompt, pending, ready, deckFields, selected, lockOnPick }: FieldProps) {
  useCards();
  const choose = enabledCandidate(prompt, "CHOOSE_SERIES_BATTLEFIELD");
  const choices = choose?.sources?.map((s) => s.id) ?? [];
  // A standard room stops offering the choice once the player is ready, so the last pick is kept here.
  const [picked, setPicked] = useState<string | null>(null);
  const [draft, setDraft] = useState<string | null>(null);
  const sent: string | null = choose?.metadata?.selectedCardNo ?? selected ?? picked;
  const current = sent ?? draft;
  // Reset for a new game first, then take the server's pick, so a pick made before readying survives.
  useEffect(() => {
    setPicked(null);
    setDraft(null);
  }, [series.gameNumber]);
  useEffect(() => {
    if (choose?.metadata?.selectedCardNo) setPicked(choose.metadata.selectedCardNo);
  }, [choose?.metadata?.selectedCardNo]);

  const used = new Set(series.usedBattlefields[meId] ?? []);
  const fields = [...new Set([...(deckFields ?? []), ...choices, ...used, ...(current ? [current] : [])])];
  const canReady = Boolean(enabledCandidate(prompt, "READY"));
  const canUnready = Boolean(enabledCandidate(prompt, "UNREADY"));

  const send = (cardNo: string) => {
    setPicked(cardNo);
    void client.submit({ cmdType: "CHOOSE_SERIES_BATTLEFIELD", cardNo });
  };
  const pick = (cardNo: string) => {
    if (cardNo === current) return;
    if (lockOnPick) setDraft(cardNo);
    else send(cardNo);
  };
  const confirming = Boolean(lockOnPick && choose && draft && !sent);

  return (
    <div className="setup__pick series">
      <h2>第 {series.gameNumber} 局 · 选择战场</h2>
      <p className="muted">{lockOnPick ? "确定后不能更改，开局时双方同时公开。" : "开局时双方同时公开。"}</p>
      <div className="series__fields" role="radiogroup" aria-label="本局战场">
        {fields.map((no) => {
          const open = choices.includes(no);
          return (
            <button
              key={no}
              role="radio"
              aria-checked={no === current}
              className={`series__field${no === current ? " series__field--on" : ""}${used.has(no) ? " series__field--used" : ""}`}
              disabled={!open || pending || ready}
              title={used.has(no) ? `${cardName(no)}：本场已用过` : cardName(no)}
              onClick={() => pick(no)}
            >
              <span className="city__art">{cardInfo(no)?.image ? <img src={cardInfo(no)!.image} alt={cardName(no)} /> : cardName(no)}</span>
            </button>
          );
        })}
      </div>
      {/* Nothing to press while the pick is still open. */}
      {(canReady || canUnready || !choose || confirming) && (
        <div className="setup__actions">
          {confirming && (
            <button className="btn btn--primary" disabled={pending} onClick={() => send(draft!)}>
              确定战场
            </button>
          )}
          {canReady && !ready && (
            <button className="btn btn--primary" disabled={pending} onClick={() => void client.submit({ cmdType: "READY" })}>
              准备开战
            </button>
          )}
          {canUnready && (
            <button className="btn btn--ghost" disabled={pending} onClick={() => void client.submit({ cmdType: "UNREADY" })}>
              取消准备
            </button>
          )}
          {!canReady && !choose && <p className="muted">{prompt?.reason ?? "等待服务器…"}</p>}
        </div>
      )}
    </div>
  );
}
