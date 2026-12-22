import { useState } from "react";
import { smallArt } from "../game/art";
import { cardInfo, cardName } from "../game/cards";
import type { PreconstructedDeck } from "../game/types";

// The standard opening (OfficialDeckValidator.OpeningHandCount, MaximumMulliganCount).
const HAND = 4;
const SWAPS = 2;

function shuffled<T>(list: readonly T[]) {
  const out = [...list];
  for (let i = out.length - 1; i > 0; i--) {
    const j = Math.floor(Math.random() * (i + 1));
    [out[i], out[j]] = [out[j], out[i]];
  }
  return out;
}

type Hand = { cards: string[]; library: string[]; picked: number[]; drawn: number; done: boolean };

/** As the server deals it (MatchSession/Opening.cs): one champion copy leaves the main deck, the rest is shuffled. */
function deal(deck: PreconstructedDeck): Hand {
  const main = [...deck.mainDeck];
  const champion = main.indexOf(deck.championCardNo);
  if (champion >= 0) main.splice(champion, 1);
  const order = shuffled(main);
  return { cards: order.slice(0, HAND), library: order.slice(HAND), picked: [], drawn: 0, done: false };
}

/**
 * A practice opening hand from a copy of the deck (AUD-023): draw four, set up to two aside, and see what replaces
 * them, as in ResolveMulligan (the replacements come off the top; the set-aside cards go under the deck). Nothing is
 * sent to the server or recorded; another hand starts from the whole deck again.
 */
export function TryHand({ deck }: { deck: PreconstructedDeck }) {
  const [hand, setHand] = useState(() => deal(deck));

  const toggle = (i: number) =>
    setHand((h) => {
      if (h.done) return h;
      if (h.picked.includes(i)) return { ...h, picked: h.picked.filter((x) => x !== i) };
      return h.picked.length < SWAPS ? { ...h, picked: [...h.picked, i] } : h;
    });

  const mulligan = () =>
    setHand((h) => {
      const kept = h.cards.filter((_, i) => !h.picked.includes(i));
      const drawn = h.library.slice(0, h.picked.length);
      return { ...h, cards: [...kept, ...drawn], library: h.library.slice(drawn.length), drawn: drawn.length, done: true };
    });

  return (
    <section className="tryhand" aria-label="试起手">
      <div className="tryhand__cards">
        {hand.cards.map((no, i) => {
          const out = !hand.done && hand.picked.includes(i);
          const fresh = hand.done && i >= hand.cards.length - hand.drawn;
          const info = cardInfo(no);
          return (
            <button
              key={`${i}:${no}`}
              type="button"
              className={`tryhand__card${out ? " is-out" : ""}${fresh ? " is-new" : ""}`}
              aria-pressed={hand.done ? undefined : out}
              aria-label={cardName(no)}
              disabled={hand.done || (!out && hand.picked.length >= SWAPS)}
              onClick={() => toggle(i)}
            >
              {info?.image ? <img src={smallArt(info.image)} alt="" /> : <span className="dp__fallback">{cardName(no)}</span>}
            </button>
          );
        })}
      </div>
      <div className="library__actions">
        {hand.done ? (
          <button className="btn btn--primary" onClick={() => setHand(deal(deck))}>
            再试一手
          </button>
        ) : (
          <button className="btn btn--primary" onClick={mulligan}>
            {hand.picked.length ? `换掉 ${hand.picked.length} 张` : "保留起手"}
          </button>
        )}
        {!hand.done && <span className="muted small">点牌选出要换的，最多 {SWAPS} 张</span>}
      </div>
    </section>
  );
}
