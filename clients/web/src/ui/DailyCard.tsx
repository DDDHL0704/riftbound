import { useEffect, useMemo, useRef, useState } from "react";
import { useCards } from "../game/cards";
import { catalogCards } from "../game/cardSearch";
import { isBanned, MAIN_CATEGORIES } from "../game/decks";
import { EffectText, PeekImage } from "./Card";

const DAY = 86_400_000;
const BEIJING_OFFSET = 8 * 3_600_000;
const beijingDay = () => Math.floor((Date.now() + BEIJING_OFFSET) / DAY);

/** Scatters days over the pool, so consecutive days land far apart in the catalog instead of walking one set card by card. */
function dayIndex(day: number, size: number) {
  let h = Math.imul(day ^ 0x9e3779b9, 0x85ebca6b);
  h ^= h >>> 13;
  h = Math.imul(h, 0xc2b2ae35);
  h ^= h >>> 16;
  return (h >>> 0) % size;
}

export function DailyCard() {
  const cards = useCards();
  const [day, setDay] = useState(beijingDay);
  const preview = useRef<HTMLDialogElement>(null);

  // A lobby left open overnight changes cards at Beijing midnight, regardless of the player's time zone.
  useEffect(() => {
    const midnight = (day + 1) * DAY - BEIJING_OFFSET;
    const timer = window.setTimeout(() => setDay(beijingDay()), midnight - Date.now());
    return () => window.clearTimeout(timer);
  }, [day]);

  // The gallery already groups alternate prints. Keep playable portraits with text, in locale-independent order.
  const pool = useMemo(
    () =>
      catalogCards(cards)
        .filter((no) => {
          const c = cards[no];
          return (MAIN_CATEGORIES.has(c.category) || c.category === "传奇") && c.name.trim() && c.image?.trim() && c.effect?.trim() && !isBanned(no);
        })
        .sort(),
    [cards],
  );
  if (!pool.length) return null;
  const no = pool[dayIndex(day, pool.length)];
  const card = cards[no];
  const name = card.sub ? `${card.name} · ${card.sub}` : card.name;

  return (
    <section className="daily" key={no}>
      <button className="daily__face" aria-label={`查看${name}大图`} aria-haspopup="dialog" onClick={() => preview.current?.showModal()}>
        <PeekImage cardNo={no} className="cardsearch__art" />
      </button>
      <div className="daily__text">
        <h2>今日卡牌</h2>
        <h3>{name}</h3>
        <p className="cardtext">
          {card.errata && <b className="cardtext__errata">中国区勘误</b>}
          {card.effect!.split("\n").map((line, i) => (
            <EffectText key={i} text={line} />
          ))}
        </p>
      </div>
      <dialog className="daily__zoom" aria-label={name} ref={preview} onClick={(e) => e.currentTarget.close()}>
        <button aria-label="关闭大图">
          <PeekImage cardNo={no} className="cardsearch__art" />
        </button>
      </dialog>
    </section>
  );
}
