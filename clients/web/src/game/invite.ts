import { DRAFT_ROUNDS, draftSetsText } from "./draft";
import { openingTag } from "./opening";
import { OFFICIAL_PACKS } from "./sealed";
import type { InviteOptions, PlayerMatch } from "./types";

/** Everything an invitation proposes, in one line: both players read the same words before they agree. */
export function inviteTerms(o: InviteOptions, setName: (code: string) => string) {
  const bestOf = o.bestOf === 3 ? "三局两胜" : "单局";
  if (o.format !== "sealed") return [openingTag(o.openingRule) ?? "标准开局", bestOf, ...(o.allowSpectators === false ? ["不可观战"] : [])].join("，");
  const one = o.setCode ?? "";
  const packs = o.twoPlayerDraft
    ? draftSetsText(o.draftSets?.length ? o.draftSets : Array.from({ length: DRAFT_ROUNDS }, () => one), setName)
    : (o.packs?.length ? o.packs : [{ setCode: one, count: OFFICIAL_PACKS }]).map((p) => `${setName(p.setCode)} ${p.count} 包`).join(" + ");
  // A narrow line breaks between the sets, not inside "3 包".
  return [o.twoPlayerDraft ? "两人轮抽" : "现开", packs.replace(/ (\d+) 包/g, "\u00a0$1\u00a0包"), bestOf, o.allowSpectators === false ? "不可观战" : "可观战"].join("，");
}

/** The last opponent and the table to open with them again. */
export type LastTable = { handle: string; options: InviteOptions };

/**
 * The newest of this player's matches that was against a person, as an invitation to the same table. Only in a friend,
 * sealed or draft room did a player choose whether it may be watched; the others always say yes in the history, so
 * there this player's own last choice counts (`watch`), and without one nobody watches.
 */
export function lastTable(history: PlayerMatch[], watch: boolean | null): LastTable | null {
  const m = history.find((row) => row.mode !== "practice");
  if (!m?.opponent || !m.settings) return null;
  const chosen = m.mode === "friend" || m.mode === "sealed" || m.mode === "draft";
  return { handle: m.opponent, options: chosen ? m.settings : { ...m.settings, allowSpectators: watch ?? false } };
}

const watchKey = (server: string, handle: string) => `riftbound.web.lastWatch.${server}.${handle}`;

/** Whether the last room this account opened may be watched; null before the first one. */
export function lastWatch(server: string, handle: string): boolean | null {
  try {
    const saved = localStorage.getItem(watchKey(server, handle));
    return saved === "on" ? true : saved === "off" ? false : null;
  } catch {
    return null;
  }
}

export function rememberWatch(server: string, handle: string, on: boolean) {
  try {
    localStorage.setItem(watchKey(server, handle), on ? "on" : "off");
  } catch {
    /* the next room just starts from the default */
  }
}
