import { useEffect, useState } from "react";
import { client } from "../net/client";
import { useDisplayName } from "./Name";
import { enabledCandidate } from "../game/actions";
import { cardInfo, cardName, useCards } from "../game/cards";
import { seriesScore } from "../game/sealed";
import type { GamePlayerStats, GameSummary, MatchSeries, Prompt } from "../game/types";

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

const STAT_ROWS: [keyof GamePlayerStats, string][] = [
  ["cardsPlayed", "打出卡牌"],
  ["battlefieldsConquered", "征服战场"],
  ["battlefieldsHeld", "据守战场"],
  ["cardsDrawn", "抽牌"],
];

/**
 * What each side did in the finished games, from the summaries the server keeps, so a reload or the game before never
 * changes the numbers. One game reads 你 against 对手; a best-of-three (`perGame`) sets its games side by side, each
 * cell 你 : 对手. Rows where neither side did anything are left out. The summaries do not say who won each game.
 */
export function SeriesGames({ summaries, meId, perGame }: { summaries: GameSummary[]; meId: string; perGame: boolean }) {
  if (!summaries.length) return null;
  const pair = (s: GameSummary, k: keyof GamePlayerStats) => {
    const other = Object.keys(s.players).find((id) => id !== meId);
    return [s.players[meId]?.[k] ?? 0, (other && s.players[other]?.[k]) || 0];
  };
  const rows = STAT_ROWS.filter(([k]) => summaries.some((s) => pair(s, k).some(Boolean)));
  if (!perGame) {
    const game = summaries[summaries.length - 1];
    return (
      <div className="result__stats">
        <p className="muted">共 {game.turnCount} 回合</p>
        {rows.length > 0 && (
          <table>
            <thead>
              <tr>
                <th />
                <th>你</th>
                <th>对手</th>
              </tr>
            </thead>
            <tbody>
              {rows.map(([k, label]) => (
                <tr key={k}>
                  <th>{label}</th>
                  {pair(game, k).map((n, i) => (
                    <td key={i}>{n}</td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    );
  }
  return (
    <div className="result__stats result__stats--games">
      <table>
        <thead>
          <tr>
            <th>你 : 对手</th>
            {summaries.map((s) => (
              <th key={s.gameNumber}>第 {s.gameNumber} 局</th>
            ))}
          </tr>
        </thead>
        <tbody>
          <tr>
            <th>回合</th>
            {summaries.map((s) => (
              <td key={s.gameNumber}>{s.turnCount}</td>
            ))}
          </tr>
          {rows.map(([k, label]) => (
            <tr key={k}>
              <th>{label}</th>
              {summaries.map((s) => {
                const [mine, theirs] = pair(s, k);
                return (
                  <td key={s.gameNumber}>
                    {mine}
                    <i> : </i>
                    {theirs}
                  </td>
                );
              })}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

/**
 * The first game's randomly picked player, or the last game's loser, decides who goes first (tournament 404, 407).
 * From the second game on, the games played so far sit under the choice.
 */
export function PlayOrder({
  series,
  meId,
  prompt,
  pending,
  drawn,
  summaries,
}: {
  series: MatchSeries;
  meId: string;
  prompt: Prompt | null;
  pending: boolean;
  drawn: boolean;
  summaries?: GameSummary[] | null;
}) {
  const chooser = series.playOrderChooserPlayerId;
  const chooserName = useDisplayName(chooser);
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
        <p className="muted">{chooser && chooser !== meId ? `${first ? "" : drawn ? "上一局打平。" : `第 ${series.gameNumber - 1} 局你获胜。`}等待 ${chooserName} 决定先后手…` : (prompt?.reason ?? "等待服务器…")}</p>
      )}
      {!first && summaries && <SeriesGames summaries={summaries} meId={meId} perGame />}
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
  /** The server's record of this game's pick. */
  selected?: string | null;
};

/*
 * Constructed best-of-three: before each game a player secretly picks one registered battlefield, and both are
 * revealed together when the game opens. A field used in a decided game is out for the rest of the match
 * (core 488.5); after a draw the same pair is replayed (tournament 406.1.b), so the server offers only that one.
 */
export function SeriesBattlefield({ series, meId, prompt, pending, ready, deckFields, selected }: FieldProps) {
  useCards();
  const choose = enabledCandidate(prompt, "CHOOSE_SERIES_BATTLEFIELD");
  const choices = choose?.sources?.map((s) => s.id) ?? [];
  // The choice is no longer offered once sent, so the pick is kept here until the server's record arrives.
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
  // The server locks a pick at once (it may open the sideboard window), so it takes a second press to send.
  const pick = (cardNo: string) => {
    if (cardNo !== current) setDraft(cardNo);
  };
  const confirming = Boolean(choose && draft && !sent);

  return (
    <div className="setup__pick series">
      <h2>第 {series.gameNumber} 局 · 选择战场</h2>
      <p className="muted">确定后不能更改，开局时双方同时公开。</p>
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
