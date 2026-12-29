import { Fragment, useEffect, useMemo, useState, type MouseEvent } from "react";
import { cardName, nameObjectIds } from "../../game/cards";
import { chainOrder } from "../../game/chainOrder";
import { boxed, clicks, readRemake, type Remake, type RemakeOption, type RemakePart, type RemakeTarget } from "../../game/remake";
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
  ways: Map<string, Choice>;
  click: (id: string) => void;
  /** Takes every click on the table's cards, battlefields and bases. */
  onBoard: (e: MouseEvent) => void;
  /** Its targets that count, marked on the table. */
  chosen: Set<string>;
  sent: boolean;
  answer: (choiceId: string) => void;
};

/**
 * What a click on the table is on: the card under the pointer, or a battlefield or base where no card lies. A card stands
 * for itself alone, so one of no use is not taken for the unit it is attached to or the battlefield it is at. One face
 * down to this player has no id.
 */
export function clickedOn(target: Element): { id?: string } | null {
  const thing = target.closest<HTMLElement>(".obj__gear-item, .obj, .standby-hidden, .field, .base");
  return thing && { id: thing.dataset.oid ?? (thing.dataset.dropOwner && `BASE:${thing.dataset.dropOwner}`) };
}

export function useRemake(prompt: Prompt | null, snapshot: Snapshot): RemakeChoice | null {
  const remake = useMemo(() => {
    const choices = enabledCandidate(prompt, "PAY_COST")?.selectionSteps?.[0]?.choices;
    return prompt?.spellChoiceRemake && choices ? readRemake(choices, prompt.spellChoiceRemake, snapshot.stack) : null;
  }, [prompt, snapshot.stack]);
  const [at, setAt] = useState<number>();
  const [held, setHeld] = useState<{ prompt?: string; slot?: number }>({});
  const [sent, setSent] = useState(false);
  useEffect(() => setSent(false), [prompt?.promptId]);
  // An echo of 倒转神通 takes two spells and asks about one after the other.
  useEffect(() => setAt(undefined), [prompt?.spellChoiceRemake?.stackItemId]);
  return useMemo(() => {
    if (!remake) return null;
    const part = remake.parts.find((p) => p.index === at) ?? remake.parts[0];
    // It holds until the server has asked again.
    const hand = (held.prompt === prompt?.promptId ? held.slot : undefined) ?? part.next;
    const ways = clicks(part, hand);
    const answer = (id: string) => {
      const command = ruleAnswer(client.state.prompt, id);
      if (sent || !command) return;
      setSent(true);
      // Another effect may put it before or after the others: it stays in hand.
      setAt(part.index);
      void client.submit(command).then((receipt) => {
        if (!receipt?.accepted) setSent(false);
      });
    };
    const click = (id: string) => {
      const way = ways.get(id);
      if (way) answer(way.id);
    };
    return {
      ...remake,
      part,
      show: (p) => {
        setAt(p.index);
        setHeld({});
      },
      hand,
      take: (slot) => setHeld({ prompt: prompt?.promptId, slot }),
      ways,
      click,
      onBoard: (e) => {
        const on = clickedOn(e.target as Element);
        if (!on) return;
        e.stopPropagation();
        if (on.id) click(on.id);
      },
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
  const { parts, part, show, hand, take, ways, click, sent, answer } = remake;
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
      data-picks
      data-link-id={id}
      {...(id && cardNoOf(id) ? { "data-card-no": cardNoOf(id), "data-object-id": id } : {})}
    >
      <span className="chip__name">{nameOf(id) + aim(id)}</span>
      {id && badges?.has(id) && <span className="chip__badge">{badges.get(id)}</span>}
      {removes && <span aria-label="移除">×</span>}
    </button>
  );
  // Of several targets one is in hand: a click on another takes that one, on it, takes it back.
  const target = (t: RemakeTarget, slot: number) => {
    const elsewhere = part.slots.length > 0 && slot !== hand;
    const { remove } = t;
    return chip(t.id, `${slot}`, `${t.valid ? " chip--on" : " chip--void"}${part.slots.length > 0 && !elsewhere ? " chip--hand" : ""}`, elsewhere ? () => take(slot) : remove && (() => answer(remove.id)), !elsewhere && Boolean(remove));
  };
  const several = parts.length > 1;
  const goes = (options: RemakeOption[]) => (
    <div className="choices">{options.map((o) => chip(o.id, o.id, o.answer ? "" : o.valid ? " chip--on" : " chip--void", o.answer && (() => answer(o.answer!.id))))}</div>
  );
  // Where targets go their own ways, each has a line, with its place below it.
  const [whole, own] = [part.places.filter((row) => row.slot === undefined), part.places.filter((row) => row.slot !== undefined)];
  const box = boxed(part, several, onTable);
  // Those of use for the target in hand, spells in the order the chain lists them. It is taken back by its own chip alone.
  const chain = chainOrder(snapshot.stack).map((s) => s.stackItemId);
  const apart = box.apart.filter((id) => ways.has(id) && ways.get(id) !== part.targets[hand]?.remove).sort((a, b) => chain.indexOf(a) - chain.indexOf(b));
  // A battlefield is only outlined on the table, as the other one on offer is, so the one chosen is named here.
  const listed = box.targets || part.targets.some((t) => snapshot.table?.battlefields.some((f) => f.battlefieldObjectId === t.id));
  return (
    <div className="panel remake">
      {parts.map((p) => (
        <div key={p.index} className={`panel${several ? " remake__part" : ""}${p === part ? "" : " remake__part--other"}`}>
          {/* The effect marked below it already names the part of 炫音返场 in hand. */}
          {several && !(p === part && p.modes.some((m) => !m.answer && m.id === p.label)) && (
            <button className="remake__label" aria-pressed={p === part} onClick={() => show(p)}>
              {p.label}
              {p !== part && (
                <span>
                  {p.targets.map((t, slot) => (
                    <Fragment key={slot}>
                      {slot > 0 && "、"}
                      {t.valid ? nameOf(t.id) : <s>{nameOf(t.id)}</s>}
                    </Fragment>
                  ))}
                  {p.missing && " ＋"}
                </span>
              )}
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
              {own.length > 0 &&
                part.targets.map((t, slot) => {
                  const row = own.find((r) => r.slot === slot);
                  return (
                    <div key={slot} className="panel__group">
                      <div className="remake__move small muted">
                        {target(t, slot)}
                        {row && "移到"}
                      </div>
                      {row && goes(row.options)}
                    </div>
                  );
                })}
              {listed && ((!own.length && part.targets.length > 0) || part.more) && (
                <div className="choices">
                  {!own.length && part.targets.map(target)}
                  {part.more && (
                    <button className={`chip chip--free${hand === part.targets.length ? " chip--hand" : ""}`} disabled={sent} aria-label="再加一个目标" onClick={() => take(part.targets.length)}>
                      ＋
                    </button>
                  )}
                </div>
              )}
              {apart.length > 0 && <div className="choices">{apart.map((id) => chip(id, id, "", () => click(id)))}</div>}
              {whole.map(({ options }) => (
                <div key="whole" className="panel__group">
                  <div className="remake__move small muted">移到</div>
                  {goes(options)}
                </div>
              ))}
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
      <div className="remake__actions">
        <button className="btn btn--wide btn--primary" disabled={sent || !remake.canConfirm} onClick={() => answer("CONFIRM")}>
          确认
        </button>
        <button className="btn btn--wide btn--ghost" disabled={sent} onClick={() => answer("KEEP_ALL")}>
          保留原来的
        </button>
      </div>
    </div>
  );
}
