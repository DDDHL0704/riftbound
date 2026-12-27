import { useEffect, useMemo, useRef, useState } from "react";
import { client } from "../net/client";
import { smallArt } from "../game/art";
import { COLOR_HEX, cardInfo, useCards } from "../game/cards";
import { newDeckFrom, saveDeck } from "../game/decks";
import { openDeck, plazaList, withoutDeck, withPage, type PlazaPage } from "../game/plaza";
import type { OpeningDeck } from "../game/types";
import { DeckPreview } from "./DeckPreview";
import { Name } from "./Name";
import { Seg } from "./Pickers";

type Sort = "new" | "used" | "winrate";
type Summary = {
  id: string;
  title: string;
  author: string;
  legendCardNo: string;
  mainColors: string[];
  matches: number;
  wins: number;
  /** A share of 1; absent below 10 games (DeckPlazaRules.MinimumWinRateMatches). */
  winRate: number | null;
  publishedAtUtc: string;
};
type Detail = { summary: Summary; description: string; deck: OpeningDeck & { sideboard?: string[] | null } };

const SORTS = [
  ["new", "最新"],
  ["used", "用得最多"],
  ["winrate", "胜率最高"],
] as const;
const NAME_MAX = 30;

/** How often a published deck was played, counted per seat (#1107), and its win rate once there are 10 games. */
const usage = (s: Summary) => `用过 ${s.matches} 次${s.winRate === null ? "" : `，胜率 ${Math.round(s.winRate * 100)}%`}`;

/*
 * "卡组广场" from the lobby bar: decks players published (#1107), newest, most played or best winning first, one
 * legend at a time if wanted. A deck opens beside the list; it can be copied into the player's own decks, and its
 * author can take it down. While nobody has published one, the page offers to be the first (`onPublish`).
 */
export function DeckPlaza({ server, handle, onPublish, onClose }: { server: string; handle: string; onPublish: () => void; onClose: () => void }) {
  const cards = useCards();
  const [sort, setSort] = useState<Sort>("new");
  const [legend, setLegend] = useState("");
  const [held, setHeld] = useState(() => plazaList<Summary>("", 0));
  const turn = useRef(0);
  const [picked, setPicked] = useState<string | null>(null);
  const [detail, setDetail] = useState<Detail | null>(null);
  const [withdrawing, setWithdrawing] = useState(false);
  const base = server.replace(/\/$/, "");

  // Legends by name: a filter on one sends every printing of it.
  const legends = useMemo(() => {
    const byName = new Map<string, string[]>();
    for (const [no, c] of Object.entries(cards)) if (c.category === "传奇") byName.set(c.name, [...(byName.get(c.name) ?? []), no]);
    return [...byName].sort(([a], [b]) => a.localeCompare(b, "zh"));
  }, [cards]);
  const printings = legends.find(([name]) => name === legend)?.[1] ?? [];

  const choice = String(new URLSearchParams([["sort", sort], ["limit", "24"], ...printings.map((no) => ["legend", no])]));
  // From the moment something else is chosen, nothing of the list before is on the page any more.
  const list = held.choice === choice ? held : plazaList<Summary>(choice, 0);
  const focus = openDeck(list, picked);

  const page = (of: number, after: string | null) =>
    fetch(`${base}/decks/plaza?${choice}${after ? `&cursor=${encodeURIComponent(after)}` : ""}`)
      .then((r) => (r.ok ? (r.json() as Promise<PlazaPage<Summary>>) : Promise.reject()))
      .then((p) => setHeld((now) => withPage(now, of, after, p)));

  useEffect(() => {
    const mine = ++turn.current;
    setHeld(plazaList(choice, mine));
    page(mine, null).catch(() => setHeld((now) => (now.turn === mine && now.state === "loading" ? { ...now, state: "failed" } : now)));
  }, [base, choice]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    setDetail(null);
    setWithdrawing(false);
    if (!focus) return;
    let alive = true;
    fetch(`${base}/decks/plaza/${encodeURIComponent(focus)}`)
      .then((r) => (r.ok ? (r.json() as Promise<Detail>) : Promise.reject()))
      .then((d) => alive && setDetail(d))
      .catch(() => alive && client.toast("这套卡组打不开了，可能已被撤回。"));
    return () => {
      alive = false;
    };
  }, [base, focus]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  const more = () => page(list.turn, list.cursor).catch(() => client.toast("没能读到更多卡组，稍后再试。"));

  const copy = (d: Detail) => {
    const deck = newDeckFrom({ id: "", name: "", description: "", ...d.deck, additionalLegendCardNos: d.deck.additionalLegendCardNos ?? [], sideboard: d.deck.sideboard ?? [] });
    saveDeck({ ...deck, name: [...d.summary.title].slice(0, NAME_MAX).join(""), description: d.description });
    client.toast(`“${d.summary.title}”已复制到我的卡组`, "info");
  };

  const withdraw = async (s: Summary) => {
    if (!withdrawing) return setWithdrawing(true);
    const result = await client.withdrawDeck(s.id);
    if (!result?.accepted) return client.toast(result?.message || "没能撤回，稍后再试。");
    setHeld((now) => withoutDeck(now, s.id));
    client.toast(`“${s.title}”已撤回`, "info");
  };

  const shown = detail?.summary.id === focus ? detail : null;
  return (
    <main className="library plaza">
      <header className="library__bar">
        <h1 className="gallery__title">卡组广场</h1>
        <Seg<Sort> label="排序" value={sort} options={SORTS} onChange={setSort} />
        <select className="input plaza__legend" value={legend} onChange={(e) => setLegend(e.target.value)} aria-label="传奇">
          <option value="">全部传奇</option>
          {legends.map(([name]) => (
            <option key={name} value={name}>
              {name}
            </option>
          ))}
        </select>
        <button className="btn btn--ghost library__back" onClick={onClose}>
          返回大厅
        </button>
      </header>
      <section className="library__body">
        <div className="plaza__list">
          {list.state === "failed" ? (
            <p className="muted">广场暂时打不开，稍后再试。</p>
          ) : list.state === "ready" && list.decks.length === 0 ? (
            <div className="plaza__none">
              <p className="muted">{legend ? `${legend}还没有公开的卡组。` : "还没有人公开卡组。"}</p>
              {!legend && client.hasAccount() && (
                <button className="btn btn--primary" onClick={onPublish}>
                  公开我的卡组
                </button>
              )}
            </div>
          ) : (
            <div className="decks" role="radiogroup" aria-label="公开的卡组">
              {list.decks.map((s) => {
                const art = cardInfo(s.legendCardNo);
                return (
                  <button key={s.id} role="radio" aria-checked={s.id === focus} className={`deck plaza__deck${s.id === focus ? " deck--on" : ""}`} onClick={() => setPicked(s.id)}>
                    {art?.image && <img src={smallArt(art.image)} alt="" loading="lazy" />}
                    <span className="deck__name">{s.title}</span>
                    <span className="deck__legend">
                      {s.mainColors.map((c) => (
                        <i key={c} className="plaza__dot" style={{ background: COLOR_HEX[c] }} />
                      ))}
                      <Name handle={s.author} />
                    </span>
                    <span className="deck__legend">{usage(s)}</span>
                  </button>
                );
              })}
            </div>
          )}
          {list.cursor && list.state === "ready" && (
            <button className="btn btn--ghost gallery__more" onClick={() => void more()}>
              再看 24 套
            </button>
          )}
        </div>
        {shown && (
          <div className="library__side">
            <div className="plaza__head">
              <h2>{shown.summary.title}</h2>
              <p className="muted small">
                <Name handle={shown.summary.author} />，{new Date(shown.summary.publishedAtUtc).toLocaleDateString("zh-CN")}公开，{usage(shown.summary)}
              </p>
              {shown.description && <p className="plaza__about">{shown.description}</p>}
            </div>
            <div className="library__actions">
              <button className="btn btn--primary" onClick={() => copy(shown)}>
                复制到我的卡组
              </button>
              {shown.summary.author === handle && (
                <button className={`btn btn--ghost plaza__withdraw${withdrawing ? " is-armed" : ""}`} onBlur={() => setWithdrawing(false)} onClick={() => void withdraw(shown.summary)}>
                  {withdrawing ? "再按一次撤回" : "撤回"}
                </button>
              )}
            </div>
            <DeckPreview deck={{ ...shown.deck, additionalLegendCardNos: shown.deck.additionalLegendCardNos ?? undefined, sideboard: shown.deck.sideboard ?? undefined }} />
          </div>
        )}
      </section>
    </main>
  );
}
