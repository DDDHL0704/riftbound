import { useMemo } from "react";
import { cardInfo, COLOR_HEX, useCards } from "../game/cards";
import { byColor, PLAY, POWER_COLOR_NAME, powerDemand, type PowerDeck, type PowerDemandRow } from "../game/powerDemand";

/**
 * Runes beside the power the deck asks for, one row per colour: the runes in the rune deck, the printed power
 * costs of the main deck, and the power its card text can ask for. A row opens to the cards behind it.
 */
export function PowerTable({ deck, onPeek }: { deck: PowerDeck; onPeek: (no: string | null) => void }) {
  // Costs and colours come from the card data, which can arrive after a restored deck (a reload on a slow link).
  const cards = useCards();
  const rows = useMemo(() => {
    const demand = powerDemand(deck);
    // The legend's colours and the runes' colours always show, so rune counts are there before any card asks.
    const shown = [...(cardInfo(deck.legendCardNo)?.colors ?? []), ...deck.runeDeck.map((no) => cardInfo(no)?.colors?.[0] ?? "")];
    const missing = [...new Set(shown)].filter((c) => POWER_COLOR_NAME[c] && !demand.some((r) => r.key === c));
    const empty = (c: string): PowerDemandRow => ({ key: c, colors: [c], play: 0, effect: 0, variable: false, most: 0, sources: [] });
    return [...demand, ...missing.map(empty)].sort(byColor);
  }, [deck, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const runes = useMemo(() => {
    const m = new Map<string, number>();
    for (const no of deck.runeDeck) {
      const color = cardInfo(no)?.colors?.[0] ?? "colorless";
      m.set(color, (m.get(color) ?? 0) + 1);
    }
    return m;
  }, [deck.runeDeck, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  if (!rows.length) return null;
  return (
    <div className="db__power small">
      <div className="db__power-row db__power-head muted">
        <span />
        <span>符文</span>
        <span>打出</span>
        <span>效果</span>
      </div>
      {rows.map((row) => {
        const cells = (
          <>
            <span className="db__power-color">
              {row.colors.length ? row.colors.map((c) => <i key={c} style={{ background: COLOR_HEX[c] }} />) : <i className="is-any" />}
              {row.colors.length ? row.colors.map((c) => POWER_COLOR_NAME[c]).join("或") : "任意"}
            </span>
            <span>{row.colors.length === 1 ? runes.get(row.colors[0]) || "" : ""}</span>
            <span>{row.play || ""}</span>
            <span>{row.effect || row.variable ? `${row.effect}${row.variable ? "+" : ""}` : ""}</span>
          </>
        );
        if (!row.sources.length) return <div key={row.key} className="db__power-row">{cells}</div>;
        return (
          <details key={row.key}>
            <summary className="db__power-row">{cells}</summary>
            <ul>
              {row.most > 1 && <li className="muted db__power-note">单次最多 {row.most} 点</li>}
              {row.sources.map((s, i) => {
                const amount = `${s.amount}${s.variable ? "+" : ""}`;
                const play = s.use === PLAY;
                return (
                  <li key={`${s.cardNo}|${i}`} className="db__power-row" title={play ? undefined : cardInfo(s.cardNo)?.effect?.replace(/\{\{|\}\}/g, "")} onMouseEnter={() => onPeek(s.cardNo)} onMouseLeave={() => onPeek(null)}>
                    <span>
                      {s.name}
                      {s.copies > 1 && <span className="muted"> ×{s.copies}</span>}
                      {!play && <span className="muted"> · {s.use}</span>}
                    </span>
                    <span />
                    <span>{play ? amount : ""}</span>
                    <span>{play ? "" : amount}</span>
                  </li>
                );
              })}
            </ul>
          </details>
        );
      })}
    </div>
  );
}
