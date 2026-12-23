import { useMemo, type CSSProperties } from "react";
import { smallArt } from "../../game/art";
import { useCards } from "../../game/cards";
import type { SealedSet } from "../../game/types";
import { packFace } from "../PackOpening";

/** A draft's four rounds as four wrappers, in opening order; a click on one picks the set both players open then. */
export function DraftSets({ sets, value, onChange }: { sets: SealedSet[]; value: string[]; onChange: (value: string[]) => void }) {
  const cards = useCards();
  const faces = useMemo(() => value.map((code, i) => packFace(cards, code, i)), [cards, value]);
  return (
    <div className="dsets" role="group" aria-label="每一包的系列">
      {value.map((code, i) => (
        <label key={i} className="dsets__pack">
          <span className="packs__mini" style={{ "--tint": faces[i].tint } as CSSProperties}>
            {faces[i].image && <img src={smallArt(faces[i].image)} alt="" draggable={false} />}
          </span>
          <span className="dsets__name">
            <b>{i + 1}</b>
            {sets.find((s) => s.setCode === code)?.name ?? code}
          </span>
          <select aria-label={`第 ${i + 1} 包`} value={code} onChange={(e) => onChange(value.map((v, k) => (k === i ? e.target.value : v)))}>
            {sets.map((s) => (
              <option key={s.setCode} value={s.setCode}>
                {s.name}
              </option>
            ))}
          </select>
        </label>
      ))}
    </div>
  );
}
