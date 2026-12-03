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
  picked: string[];
  toggle: (id: string) => void;
  submit: (ids: string[]) => void;
};

export function useCardChoice(prompt: Prompt | null): CardChoice | null {
  const cand = enabledCandidate(prompt, "CHOOSE_HAND_CARDS") ?? enabledCandidate(prompt, "CHOOSE_CARDS");
  const [picked, setPicked] = useState<string[]>([]);
  useEffect(() => setPicked([]), [prompt?.promptId]);
  // One object per selection, so the table's lit cards are recomputed only when something changed.
  return useMemo(() => {
    if (!cand) return null;
    const seen = new Map<string, Choice>();
    for (const s of cand.selectionSteps ?? []) for (const c of s.choices) if (!seen.has(c.id)) seen.set(c.id, c);
    const choices = [...seen.values()];
    const md = cand.metadata ?? {};
    const min = Number(md.requiredCount ?? 0);
    const max = Number(md.maxCount ?? cand.selectionSteps?.length ?? 1);
    return {
      cand,
      choices,
      min,
      max,
      confirmOne: min === 0 && /CONFIRMATION|OPTIONAL/.test(String(md.choiceWindow ?? "")) && choices.length === 1,
      picked,
      toggle: (id: string) =>
        setPicked((cur) => (cur.includes(id) ? cur.filter((x) => x !== id) : max === 1 ? [id] : cur.length < max ? [...cur, id] : cur)),
      submit: (ids: string[]) => void client.submit({ cmdType: cand.action, choiceId: md.choiceId, choiceWindow: md.choiceWindow, chosenObjectIds: ids }),
    };
  }, [cand, picked]);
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
