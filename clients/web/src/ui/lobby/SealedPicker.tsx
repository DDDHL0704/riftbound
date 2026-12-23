import { useMemo, useState } from "react";
import { draftSetsText } from "../../game/draft";
import { MIX_MAX_PACKS, MIX_MIN_PACKS, mixFits, mixPacks, packTotal, readSealedSetup, sealedForm, sealedSetup, type SealedForm } from "../../game/sealed";
import type { SealedSet } from "../../game/types";
import { BestOfPicker, Seg } from "../Pickers";
import { DraftSets } from "./DraftSets";
import { bestOfText } from "./hall";

/*
 * What a sealed room opens with: packs of one's own or a two-player draft, one set or a mix, how many, and the best-of.
 * The lobby's tray and an invitation ask with the same options, and both start from the account's last setup.
 */

/** `setup` is null while the options cannot open a room; `last` is there until 修改 opens the options themselves. */
export function useSealedForm(server: string, handle: string, sets: SealedSet[]) {
  const start = useMemo(() => {
    const last = readSealedSetup(server, handle, sets);
    return { last, form: sealedForm(sets, last) };
  }, [server, handle, sets]);
  const [edited, setEdited] = useState<SealedForm | null>(null);
  const form = edited ?? start.form;
  return { form, setup: sealedSetup(form, sets), last: edited ? null : start.last, change: (part: Partial<SealedForm>) => setEdited({ ...form, ...part }) };
}

export function SealedPicker({ sets, value }: { sets: SealedSet[]; value: ReturnType<typeof useSealedForm> }) {
  const { form, last, change } = value;
  const { drafting, mixing, mix, count } = form;
  const nameOf = (code: string) => sets.find((s) => s.setCode === code)?.name ?? code;
  if (last)
    return (
      <>
        <span className="rcard__terms tray__last">
          {last.draftSets && <span>两人轮抽</span>}
          {last.draftSets && <span>{draftSetsText(last.draftSets, nameOf)}</span>}
          {last.packs.map((p) => (
            <span key={p.setCode} className="rcard__pack">
              {nameOf(p.setCode)} <b>{p.count}</b>
            </span>
          ))}
          <span>{bestOfText(last.bestOf)}</span>
        </span>
        <button type="button" className="btn btn--ghost btn--small" onClick={() => change({})}>
          修改
        </button>
      </>
    );
  const total = packTotal(mixPacks(form, sets));
  const bump = (setCode: string, by: number) => change({ mix: { ...mix, [setCode]: Math.max(0, Math.min(MIX_MAX_PACKS, (mix[setCode] ?? 0) + by)) } });
  return (
    <>
      <Seg
        label="玩法"
        value={drafting ? "draft" : "solo"}
        options={[
          ["solo", "各自开包"],
          ["draft", "两人轮抽"],
        ]}
        onChange={(v) => change({ drafting: v === "draft" })}
      />
      <Seg
        label="卡包"
        value={mixing ? "mix" : "one"}
        options={[
          ["one", "单一系列"],
          ["mix", "自由组合"],
        ]}
        onChange={(v) => change({ mixing: v === "mix" })}
      />
      {mixing && drafting ? (
        <DraftSets sets={sets} value={form.draftMix} onChange={(draftMix) => change({ draftMix })} />
      ) : mixing ? (
        <div className="tray__mix" aria-label="卡包组合">
          {sets.map((s) => (
            <span key={s.setCode} className={`mix${(mix[s.setCode] ?? 0) > 0 ? " mix--on" : ""}`}>
              <span>{s.name}</span>
              <button type="button" className="mix__step" aria-label={`${s.name}少一包`} disabled={(mix[s.setCode] ?? 0) === 0} onClick={() => bump(s.setCode, -1)}>
                −
              </button>
              <b>{mix[s.setCode] ?? 0}</b>
              <button type="button" className="mix__step" aria-label={`${s.name}多一包`} disabled={total >= MIX_MAX_PACKS} onClick={() => bump(s.setCode, 1)}>
                ＋
              </button>
            </span>
          ))}
          <span className={`small${mixFits(total) ? " muted" : " mix__bad"}`}>
            共 {total} 包{mixFits(total) ? "" : `，需 ${MIX_MIN_PACKS}–${MIX_MAX_PACKS} 包`}
          </span>
        </div>
      ) : (
        <>
          <Seg label="系列" value={form.set} options={sets.map((s) => [s.setCode, s.name] as const)} onChange={(set) => change({ set })} />
          {!drafting && (
            <span className="mix mix--on mix--count" aria-label="包数">
              <button type="button" className="mix__step" aria-label="少一包" disabled={count <= MIX_MIN_PACKS} onClick={() => change({ count: count - 1 })}>
                −
              </button>
              <b>{count}</b> 包
              <button type="button" className="mix__step" aria-label="多一包" disabled={count >= MIX_MAX_PACKS} onClick={() => change({ count: count + 1 })}>
                ＋
              </button>
            </span>
          )}
        </>
      )}
      {!drafting && <BestOfPicker value={form.bestOf} onChange={(bestOf) => change({ bestOf })} />}
    </>
  );
}
