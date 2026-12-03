import { useEffect, useMemo, useState } from "react";
import { enabledCandidate } from "../../game/actions";
import type { Candidate, Choice, GameObject, Prompt } from "../../game/types";
import { client } from "../../net/client";

/**
 * A card choice the server asks for (an enemy unit to return, cards to discard, a battlefield). The decision box
 * offers the cards, and the same cards on the table answer it too, so the table owns the selection and both stay
 * in step.
 */
export type CardChoice = {
  cand: Candidate;
  choices: Choice[];
  min: number;
  max: number;
  /** An optional ability with one card on offer: answered with 发动 / 放弃, not by picking. */
  confirmOne: boolean;
  /**
   * The target is optional but the ability resolves either way (迦娜: move an enemy unit here, or not, and the
   * damage is still removed). The server words the step "可选择目标或直接继续结算", so picking nothing must not read
   * as giving the ability up.
   */
  skipContinues: boolean;
  picked: string[];
  /** What the current step asks for, when the steps are answered in order (a battlefield, then a unit there). */
  stepLabel?: string;
  toggle: (id: string) => void;
  submit: (ids: string[]) => void;
};

export function useCardChoice(prompt: Prompt | null, objects: Record<string, GameObject>): CardChoice | null {
  const cand = enabledCandidate(prompt, "CHOOSE_HAND_CARDS") ?? enabledCandidate(prompt, "CHOOSE_CARDS");
  const [picked, setPicked] = useState<string[]>([]);
  useEffect(() => setPicked([]), [prompt?.promptId]);
  // One object per selection, so the table's lit cards are recomputed only when something changed.
  return useMemo(() => {
    if (!cand) return null;
    const md = cand.metadata ?? {};
    const steps = cand.selectionSteps ?? [];
    const min = Number(md.requiredCount ?? 0);
    const skipContinues = min === 0 && steps.some((s) => /继续结算/.test(s.label ?? ""));
    const max = Number(md.maxCount ?? steps.length ?? 1);
    const submit = (ids: string[]) => void client.submit({ cmdType: cand.action, choiceId: md.choiceId, choiceWindow: md.choiceWindow, chosenObjectIds: ids });
    // Steps that each offer their own cards are answered in order (祸心陌客: a battlefield, then an enemy unit there,
    // sent as [battlefield, unit]). Otherwise every step offers the same cards, picked in any order.
    const sequential = steps.length > 1 && steps.some((s) => !sameIds(s.choices, steps[0].choices));
    if (sequential) {
      const isField = (id: string | undefined) => Boolean(id && objects[id]?.location?.zoneKind === "battlefield-site");
      // A step after a battlefield offers only the cards at that battlefield ("该处的敌方单位").
      const offered = (k: number) => {
        const prev = picked[k - 1];
        return isField(prev) ? steps[k].choices.filter((c) => objects[c.id]?.location?.battlefieldObjectId === prev) : steps[k].choices;
      };
      const at = picked.length;
      const current = at < steps.length ? offered(at) : [];
      const byId = new Map(steps.flatMap((s) => s.choices).map((c) => [c.id, c] as const));
      return {
        cand,
        choices: [...picked.map((id) => byId.get(id)!).filter(Boolean), ...current],
        min,
        max,
        confirmOne: false,
        skipContinues,
        picked,
        stepLabel: at < steps.length && current.length > 0 ? steps[at].label : undefined,
        // Taking back a pick also takes back the picks that depended on it.
        toggle: (id: string) =>
          setPicked((cur) => (cur.includes(id) ? cur.slice(0, cur.indexOf(id)) : current.some((c) => c.id === id) ? [...cur, id] : cur)),
        submit,
      };
    }
    const seen = new Map<string, Choice>();
    for (const s of steps) for (const c of s.choices) if (!seen.has(c.id)) seen.set(c.id, c);
    const choices = [...seen.values()];
    return {
      cand,
      choices,
      min,
      max,
      confirmOne: min === 0 && /CONFIRMATION|OPTIONAL/.test(String(md.choiceWindow ?? "")) && choices.length === 1,
      skipContinues,
      picked,
      toggle: (id: string) =>
        setPicked((cur) => (cur.includes(id) ? cur.filter((x) => x !== id) : max === 1 ? [id] : cur.length < max ? [...cur, id] : cur)),
      submit,
    };
  }, [cand, picked, objects]);
}

function sameIds(a: Choice[], b: Choice[]) {
  return a.length === b.length && a.every((c, i) => c.id === b[i].id);
}

/**
 * Numbers the offered cards that look like another offered card (same card, or both face down), in the order
 * given, so the decision box and the board can name each one alike. Cards that look unique get no number.
 */
export function duplicateBadges(ids: string[], objects: Record<string, GameObject>): Map<string, number> {
  const groups = new Map<string, string[]>();
  for (const id of new Set(ids)) {
    const o = objects[id];
    if (!o) continue;
    // The viewer's own face-down cards still show their face (cardNo known); the opponent's are all backs.
    const look = o.cardNo || "?";
    groups.set(look, [...(groups.get(look) ?? []), id]);
  }
  const badges = new Map<string, number>();
  for (const group of groups.values()) if (group.length > 1) group.forEach((id, i) => badges.set(id, i + 1));
  return badges;
}
