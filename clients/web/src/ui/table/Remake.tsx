import { useEffect, useMemo, useState } from "react";
import { cardName } from "../../game/cards";
import { readRemake, type Remake, type RemakePart, type RemakeTarget } from "../../game/remake";
import { enabledCandidate } from "../../game/actions";
import type { GameObject, Prompt, Snapshot } from "../../game/types";
import { client } from "../../net/client";
import type { PointedLink } from "./hooks";
import { ruleAnswer } from "./payment";

/** Choosing again for a spell taken over: the table and the decision box answer it together. */
export type RemakeChoice = Remake & {
  /** The part whose targets the table shows. */
  part: RemakePart;
  show: (part: RemakePart) => void;
  /** Its targets that count, marked on the table. */
  chosen: Set<string>;
  sent: boolean;
  answer: (id: string) => void;
};

export function useRemake(prompt: Prompt | null, snapshot: Snapshot, meId: string): RemakeChoice | null {
  const asked = snapshot.timing.pendingPayment?.choiceKind === "SPELL_CHOICE_REMAKE" ? enabledCandidate(prompt, "PAY_COST")?.selectionSteps?.[0]?.choices : undefined;
  const remake = useMemo(() => (asked ? readRemake(asked, prompt?.reason, snapshot, meId) : null), [asked, prompt?.reason, snapshot, meId]);
  const [at, setAt] = useState(0);
  const [sent, setSent] = useState(false);
  useEffect(() => setSent(false), [prompt?.promptId]);
  useEffect(() => {
    if (!remake) setAt(0);
  }, [remake]);
  return useMemo(() => {
    if (!remake) return null;
    const part = remake.parts[at] ?? remake.parts[0];
    return {
      ...remake,
      part,
      show: (p) => setAt(remake.parts.indexOf(p)),
      chosen: new Set(part.targets.flatMap((t) => (t.id && t.valid ? [t.id] : []))),
      sent,
      answer: (id) => {
        const command = ruleAnswer(client.state.prompt, id);
        if (sent || !command) return;
        setSent(true);
        void client.submit(command).then((receipt) => {
          if (!receipt?.accepted) setSent(false);
        });
      },
    };
  }, [remake, at, sent]);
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
 * What the table cannot show or offer: spells on the chain and cards in a graveyard, several targets side by side, the
 * effect of a spell that has several, and where a unit goes. The rest is clicked on the table.
 */
export function RemakePanel({ remake, snapshot, objects, meId, onTable, badges, link }: Props) {
  const { parts, part, show, sent, answer } = remake;
  const item = (id: string) => snapshot.stack.find((s) => s.stackItemId === id);
  const cardNoOf = (id: string) => objects[id]?.cardNo ?? item(id)?.cardNo;
  const nameOf = (id?: string) => {
    if (id?.startsWith("BASE:")) return id === `BASE:${meId}` ? "基地" : "对方基地";
    const no = id && cardNoOf(id);
    return no && no !== "HIDDEN" ? cardName(no) : "背面牌";
  };
  // Two spells of one name on the chain are told apart by what each is for.
  const named = [...new Set([...part.targets.map((t) => t.id), ...part.open])].map(nameOf);
  const aim = (id?: string) => {
    const at = id && named.filter((n) => n === nameOf(id)).length > 1 ? (item(id)?.targetObjectIds as string[] | undefined) : undefined;
    return at?.length ? ` → ${at.map(nameOf).join("、")}` : "";
  };
  const chip = (id: string | undefined, key: string, state: string, does?: string) => (
    <button
      key={key}
      className={`chip${state}${id && link?.from === "board" && link.id === id ? " chip--linked" : ""}`}
      disabled={sent || !does}
      onClick={() => does && answer(does)}
      data-link-id={id}
      {...(id && cardNoOf(id) ? { "data-card-no": cardNoOf(id), "data-object-id": id } : {})}
    >
      {nameOf(id)}
      {aim(id)}
      {id && badges?.has(id) && <span className="chip__badge">{badges.get(id)}</span>}
    </button>
  );
  const target = (t: RemakeTarget, key: string) => chip(t.id, key, t.valid ? " chip--on" : " chip--void", t.remove);
  // A unit cannot move to where it already is.
  const standsAt = (t: RemakeTarget, place: string) => {
    const at = t.id ? objects[t.id]?.location : undefined;
    return at?.zone === "BASE" ? place === `BASE:${at.playerId}` : at?.battlefieldObjectId === place;
  };
  const several = parts.length > 1;
  // A target with a place of its own stands before it.
  const placed = (slot: number) => part.places.some((row) => row.slot === slot);
  // A single target that counts is marked on the table, which says enough.
  const listed = part.targets.some((t, slot) => !placed(slot) && (several || part.targets.length > 1 || !t.valid || !t.id || !onTable(t.id)));
  const apart = part.open.filter((id) => !onTable(id));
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
                    <button key={m.id} className={`option${m.answer ? "" : " is-on"}`} aria-pressed={!m.answer} disabled={sent} onClick={() => m.answer && answer(m.answer)}>
                      {m.id}
                    </button>
                  ))}
                </div>
              )}
              {(listed || apart.length > 0) && (
                <div className="choices">
                  {listed && part.targets.map((t, slot) => !placed(slot) && target(t, `${slot}`))}
                  {apart.map((id) => chip(id, id, "", part.answers.get(id)))}
                </div>
              )}
              {part.places.map((row, k) => {
                const moved = row.slot === undefined ? part.targets : [part.targets[row.slot]];
                return (
                  <div key={k} className="panel__group">
                    <div className="remake__move small muted">
                      {row.slot !== undefined && target(moved[0], "target")}
                      移到
                    </div>
                    <div className="choices">{row.options.map((o) => chip(o.id, o.id, o.answer ? "" : moved.some((t) => standsAt(t, o.id)) ? " chip--void" : " chip--on", o.answer))}</div>
                  </div>
                );
              })}
            </>
          )}
        </div>
      ))}
      <button className="btn btn--wide btn--primary" disabled={sent || !remake.canConfirm} onClick={() => answer("CONFIRM")}>
        确认
      </button>
      <button className="btn btn--wide btn--ghost" disabled={sent} onClick={() => answer("KEEP_ALL")}>
        保留原来的
      </button>
    </div>
  );
}
