import { useEffect, useMemo, useRef, useState } from "react";
import { cardName, nameObjectIds } from "../../game/cards";
import { chainOrder } from "../../game/chainOrder";
import { boxed, clicks, readRemake, type Remake, type RemakePart, type RemakeTarget } from "../../game/remake";
import { enabledCandidate } from "../../game/actions";
import type { Choice, GameObject, Prompt, Snapshot } from "../../game/types";
import { client } from "../../net/client";
import type { PointedLink } from "./hooks";
import { ruleAnswer } from "./payment";

/** Choosing again for a spell taken over: the table and the decision box answer it together. */
export type RemakeChoice = Remake & {
  /** The part whose targets the table shows. */
  part: RemakePart;
  show: (part: RemakePart) => void;
  /** Which of its targets is being chosen, by its place in the list. */
  hand: number;
  take: (slot: number) => void;
  /** What a click on each card, battlefield or base changes. */
  ways: Map<string, Choice[]>;
  click: (id: string) => void;
  /** The one clicked last, when that could mean several things: the box asks which. */
  unsure?: string;
  /** Its targets that count, marked on the table. */
  chosen: Set<string>;
  sent: boolean;
  answer: (choiceId: string) => void;
};

export function useRemake(prompt: Prompt | null, snapshot: Snapshot, meId: string): RemakeChoice | null {
  const asked = snapshot.timing.pendingPayment?.choiceKind === "SPELL_CHOICE_REMAKE" ? enabledCandidate(prompt, "PAY_COST")?.selectionSteps?.[0]?.choices : undefined;
  const seen = useRef({ about: "", fits: new Set<string>() });
  const remake = useMemo(() => {
    if (!asked) return null;
    // The chain stays as it is until the new choices are confirmed, so by it one question is told from the next.
    const about = JSON.stringify(snapshot.stack);
    if (seen.current.about !== about) seen.current = { about, fits: new Set() };
    return readRemake(asked, prompt?.reason, snapshot, meId, seen.current.fits);
  }, [asked, prompt?.reason, snapshot, meId]);
  const [at, setAt] = useState(0);
  const [held, setHeld] = useState<{ prompt?: string; slot?: number; unsure?: string }>({});
  const [sent, setSent] = useState(false);
  useEffect(() => setSent(false), [prompt?.promptId]);
  useEffect(() => {
    if (!remake) setAt(0);
  }, [remake]);
  return useMemo(() => {
    if (!remake) return null;
    const part = remake.parts[at] ?? remake.parts[0];
    // Both hold until the server has asked again.
    const { slot, unsure } = held.prompt === prompt?.promptId ? held : {};
    const hand = slot ?? part.next;
    const ways = clicks(part, hand);
    const answer = (id: string) => {
      const command = ruleAnswer(client.state.prompt, id);
      if (sent || !command) return;
      setSent(true);
      void client.submit(command).then((receipt) => {
        if (!receipt?.accepted) setSent(false);
      });
    };
    return {
      ...remake,
      part,
      show: (p) => {
        setAt(remake.parts.indexOf(p));
        setHeld({});
      },
      hand,
      take: (slot) => setHeld({ prompt: prompt?.promptId, slot }),
      ways,
      click: (id) => {
        const [way, other] = ways.get(id) ?? [];
        if (other) setHeld({ prompt: prompt?.promptId, slot, unsure: id });
        else if (way) answer(way.id);
      },
      unsure,
      chosen: new Set(part.targets.flatMap((t) => (t.id && t.valid ? [t.id] : []))),
      sent,
      answer,
    };
  }, [remake, at, held, prompt?.promptId, sent]);
}

type Props = {
  remake: RemakeChoice;
  snapshot: Snapshot;
  objects: Record<string, GameObject>;
  meId: string;
  /** Whether a card lies where it can be clicked. */
  onTable: (id: string) => boolean;
  badges?: Map<string, number>;
  link?: PointedLink;
};

/**
 * What the table cannot show or offer: spells on the chain and cards in a graveyard, several targets side by side and
 * which of them is being chosen, the effect of a spell that has several, and where a unit goes. The rest is clicked on
 * the table.
 */
export function RemakePanel({ remake, snapshot, objects, meId, onTable, badges, link }: Props) {
  const { parts, part, show, hand, take, ways, click, unsure, sent, answer } = remake;
  const item = (id: string) => snapshot.stack.find((s) => s.stackItemId === id);
  const cardNoOf = (id: string) => objects[id]?.cardNo ?? item(id)?.cardNo;
  const nameOf = (id?: string) => {
    if (id?.startsWith("BASE:")) return id === `BASE:${meId}` ? "基地" : "对方基地";
    const no = id && cardNoOf(id);
    return no && no !== "HIDDEN" ? cardName(no) : "背面牌";
  };
  // Two spells of one name on the chain are told apart by what each is for.
  const named = [...new Set([...part.targets.map((t) => t.id), ...part.offers.map((o) => o.id)])].map(nameOf);
  const aim = (id?: string) => {
    const at = id && named.filter((n) => n === nameOf(id)).length > 1 ? (item(id)?.targetObjectIds as string[] | undefined) : undefined;
    return at?.length ? ` → ${at.map(nameOf).join("、")}` : "";
  };
  const chip = (id: string | undefined, key: string, state: string, does?: () => void, removes?: boolean) => (
    <button
      key={key}
      className={`chip${state}${id && link?.from === "board" && link.id === id ? " chip--linked" : ""}`}
      disabled={sent || !does}
      onClick={does}
      data-link-id={id}
      {...(id && cardNoOf(id) ? { "data-card-no": cardNoOf(id), "data-object-id": id } : {})}
    >
      <span className="chip__name">{nameOf(id) + aim(id)}</span>
      {id && badges?.has(id) && <span className="chip__badge">{badges.get(id)}</span>}
      {removes && <span aria-label="移除">×</span>}
    </button>
  );
  // Where a click could be for any of several targets, one is in hand: a click on another takes that one, on it, takes it back.
  const target = (t: RemakeTarget, slot: number) => {
    const elsewhere = part.slots.length > 0 && slot !== hand;
    const { remove } = t;
    return chip(t.id, `${slot}`, `${t.valid ? " chip--on" : " chip--void"}${part.slots.length > 0 && !elsewhere ? " chip--hand" : ""}`, elsewhere ? () => take(slot) : remove && (() => answer(remove.id)), !elsewhere && Boolean(remove));
  };
  // The server's words for a change, with the card's name for its id.
  const words = ({ label }: Choice, id: string) => label.replace(/^第 \d+ 次：/, "").replace(/ 为 .*$/, ` 为 ${nameOf(id)}${aim(id)}`);
  // A unit cannot move to where it already is.
  const standsAt = (t: RemakeTarget, place: string) => {
    const at = t.id ? objects[t.id]?.location : undefined;
    return at?.zone === "BASE" ? place === `BASE:${at.playerId}` : at?.battlefieldObjectId === place;
  };
  const several = parts.length > 1;
  // A target with a place of its own stands before it.
  const placed = (slot: number) => part.places.some((row) => row.slot === slot);
  const box = boxed(part, several, onTable);
  // Spells in the order the chain lists them.
  const chain = chainOrder(snapshot.stack).map((s) => s.stackItemId);
  const apart = box.apart.sort((a, b) => chain.indexOf(a) - chain.indexOf(b));
  // A battlefield is only outlined on the table, as the other one on offer is, so the one chosen is named here.
  const listed = box.targets || part.targets.some((t) => snapshot.table?.battlefields.some((f) => f.battlefieldObjectId === t.id));
  const unplaced = [...part.targets.keys()].filter((slot) => !placed(slot));
  const more = part.slots.includes(part.targets.length);
  return (
    <div className="panel remake">
      {parts.map((p, i) => (
        <div key={i} className={`panel${several ? " remake__part" : ""}${p === part ? "" : " remake__part--other"}`}>
          {/* The effect marked below it already names the part of 炫音返场 in hand. */}
          {several && !(p === part && p.modes.some((m) => !m.answer && m.id === p.label)) && (
            <button className="remake__label" aria-pressed={p === part} onClick={() => show(p)}>
              {p.label}
              {p !== part && <span>{p.targets.map((t) => nameOf(t.id)).join("、")}</span>}
            </button>
          )}
          {p === part && (
            <>
              {part.modes.length > 0 && (
                <div className="choices choices--options">
                  {part.modes.map((m) => (
                    <button key={m.id} className={`option${m.answer ? "" : " is-on"}`} aria-pressed={!m.answer} disabled={sent} onClick={() => m.answer && answer(m.answer.id)}>
                      {m.id}
                    </button>
                  ))}
                </div>
              )}
              {listed && (unplaced.length > 0 || more) && (
                <div className="choices">
                  {unplaced.map((slot) => target(part.targets[slot], slot))}
                  {more && (
                    <button className={`chip chip--free${hand === part.targets.length ? " chip--hand" : ""}`} disabled={sent} aria-label="再加一个目标" onClick={() => take(part.targets.length)}>
                      ＋
                    </button>
                  )}
                </div>
              )}
              {apart.length > 0 && <div className="choices">{apart.map((id) => chip(id, id, "", ways.has(id) ? () => click(id) : undefined))}</div>}
              {unsure && (
                <div className="choices choices--options">
                  {ways.get(unsure)?.map((way) => (
                    <button key={way.id} className="option" disabled={sent} onClick={() => answer(way.id)}>
                      {words(way, unsure)}
                    </button>
                  ))}
                </div>
              )}
              {part.places.map((row, k) => {
                const moved = row.slot === undefined ? part.targets : [part.targets[row.slot]];
                return (
                  <div key={k} className="panel__group">
                    <div className="remake__move small muted">
                      {row.slot !== undefined && target(moved[0], row.slot)}
                      移到
                    </div>
                    <div className="choices">{row.options.map((o) => chip(o.id, o.id, o.answer ? "" : !remake.canConfirm && moved.some((t) => standsAt(t, o.id)) ? " chip--void" : " chip--on", o.answer && (() => answer(o.answer!.id))))}</div>
                  </div>
                );
              })}
            </>
          )}
        </div>
      ))}
      {remake.rest.length > 0 && (
        <div className="choices choices--options">
          {remake.rest.map((c) => (
            <button key={c.id} className="option" disabled={sent} onClick={() => answer(c.id)}>
              {nameObjectIds(c.label, objects)}
            </button>
          ))}
        </div>
      )}
      <button className="btn btn--wide btn--primary" disabled={sent || !remake.canConfirm} onClick={() => answer("CONFIRM")}>
        确认
      </button>
      <button className="btn btn--wide btn--ghost" disabled={sent} onClick={() => answer("KEEP_ALL")}>
        保留原来的
      </button>
    </div>
  );
}
