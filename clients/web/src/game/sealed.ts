import { BLANK_BATTLEFIELD, cardInfo, cardName, catalogReady, isNeutralColor } from "./cards";
import { extraLegendAllowance, MAIN_CATEGORIES, RUNES } from "./decks";
import { DRAFT_ROUNDS } from "./draft";
import type { CardInfo, MatchSeries, SealedPackChoice, SealedPool, SealedSet } from "./types";

// Sealed deck rules as the server enforces them (src/Riftbound.Engine/SealedDeckRules.cs, tournament
// rules 602.3–602.4). The checks mirror the server's so the builder can say what is missing; the
// server still decides, against the pool it stored for this player.

export const SEALED_MAIN_MIN = 25;
/** The usual limit; a draft whose picks cannot make a deck in three traits is dealt a higher one (`traitLimit`). */
const MAX_TRAITS = 3;
export const traitLimit = (pool: SealedPool) => pool.traitLimit ?? MAX_TRAITS;

export type SealedDeck = {
  legendCardNo: string;
  championCardNo: string;
  mainDeck: string[];
  runeDeck: string[];
  battlefields: string[];
  /** Named besides the starting legend, for 妮蔻. They come out of the pool, and stay out of the traits. */
  additionalLegendCardNos?: string[] | null;
};

export const emptySealedDeck = (): SealedDeck => ({ legendCardNo: "", championCardNo: "", mainDeck: [], runeDeck: [], battlefields: [], additionalLegendCardNos: [] });

/** Best-of-one brings three battlefields and one is drawn; best-of-three names one per game (602.3.e). */
export const fieldsNeeded = (bestOf: number) => (bestOf === 3 ? 1 : 3);

const BASIC_RUNES: Record<string, string> = { 炽烈符文: "red", 翠意符文: "green", 灵光符文: "blue", 摧破符文: "orange", 混沌符文: "purple", 序理符文: "yellow" };

export function isBasicRune(c?: CardInfo) {
  return Boolean(c && c.category === "符文" && !c.effect && BASIC_RUNES[c.name?.trim()] && c.colors.length === 1 && c.colors[0] === BASIC_RUNES[c.name.trim()]);
}

/** One printing of each basic rune, this set's own when it has one: any printing is legal and none is counted. */
export function basicRunePrintings(cards: Record<string, CardInfo>, setCode: string) {
  const best = new Map<string, string>();
  for (const [no, c] of Object.entries(cards)) {
    if (!isBasicRune(c)) continue;
    const color = c.colors[0];
    const cur = best.get(color);
    // Alternate arts carry a letter suffix, so the shortest number is the plain printing.
    const rank = (x: string) => (x.startsWith(setCode) ? 0 : 100) + x.length;
    if (!cur || rank(no) < rank(cur)) best.set(color, no);
  }
  return Object.values(BASIC_RUNES).flatMap((color) => (best.has(color) ? [best.get(color)!] : []));
}

export const poolCounts = (pool: SealedPool) => new Map(pool.pool.map((p) => [p.cardNo, p.count]));

/** Physical copies a deck takes from the pool, the additional legends' too; the chosen champion is one of the main deck's cards. */
export function usedCounts(deck: SealedDeck) {
  const used = new Map<string, number>();
  for (const no of [...deck.mainDeck, ...deck.battlefields, ...(deck.legendCardNo ? [deck.legendCardNo] : []), ...(deck.additionalLegendCardNos ?? [])])
    used.set(no, (used.get(no) ?? 0) + 1);
  return used;
}

const unlimited = (no: string) => no === BLANK_BATTLEFIELD || isBasicRune(cardInfo(no));

/** Traits the deck actually uses, legend, runes and battlefields included (602.4.a.2). */
export function deckTraits(deck: SealedDeck) {
  const traits = new Set<string>();
  for (const no of [...deck.mainDeck, ...deck.runeDeck, ...deck.battlefields, ...(deck.legendCardNo ? [deck.legendCardNo] : [])])
    for (const color of cardInfo(no)?.colors ?? []) if (!isNeutralColor(color)) traits.add(color);
  return [...traits];
}

/**
 * The deck without one trait: every card that has it goes, a card of two traits included. Colourless cards stay,
 * and so do the battlefields, which belong to no trait.
 */
export function withoutTrait(deck: SealedDeck, trait: string): SealedDeck {
  const keep = (no: string) => !cardInfo(no)?.colors.includes(trait);
  const one = (no: string) => (keep(no) ? no : "");
  return { ...deck, legendCardNo: one(deck.legendCardNo), championCardNo: one(deck.championCardNo), mainDeck: deck.mainDeck.filter(keep), runeDeck: deck.runeDeck.filter(keep) };
}

/**
 * The deck with the additional legends it may still name: they go with the last card that lets it name them, and one
 * goes when the deck starts with a legend of its name. Until the cards are read nothing says what 妮蔻 is, so all stay.
 */
export function fitExtraLegends(deck: SealedDeck): SealedDeck {
  if (!catalogReady()) return deck;
  const named = deck.additionalLegendCardNos ?? [];
  const fits = named.filter((no) => cardName(no) !== cardName(deck.legendCardNo)).slice(0, extraLegendAllowance(deck));
  return fits.length === named.length ? deck : { ...deck, additionalLegendCardNos: fits };
}

/** Whether adding this card would take the deck past the trait limit. */
export function breaksTraits(no: string, traits: string[], limit: number) {
  const next = new Set(traits);
  for (const color of cardInfo(no)?.colors ?? []) if (!isNeutralColor(color)) next.add(color);
  return next.size > limit;
}

/** How many more games this battlefield can be named this match: each physical copy once, blank without limit. */
export function fieldUsesLeft(no: string, owned: number, usedBefore: string[] | undefined) {
  if (no === BLANK_BATTLEFIELD) return Infinity;
  return owned - (usedBefore ?? []).filter((x) => x === no).length;
}

/** Problems that would make the server reject this deck; empty when it is ready to submit. */
export function sealedProblems(deck: SealedDeck, pool: SealedPool, bestOf: number, usedBefore?: string[]): string[] {
  const out: string[] = [];
  const owned = poolCounts(pool);
  if (deck.mainDeck.length < SEALED_MAIN_MIN) out.push(`主牌堆还差 ${SEALED_MAIN_MIN - deck.mainDeck.length} 张（至少 ${SEALED_MAIN_MIN} 张）。`);
  if (deck.championCardNo && !deck.mainDeck.includes(deck.championCardNo)) out.push("主牌堆必须包含 1 张所选英雄。");
  if (deck.runeDeck.length !== RUNES) out.push(`符文需要正好 ${RUNES} 张，现在 ${deck.runeDeck.length} 张。`);
  const fields = fieldsNeeded(bestOf);
  if (deck.battlefields.length !== fields) out.push(`战场需要正好 ${fields} 张，现在 ${deck.battlefields.length} 张。`);

  const traits = deckTraits(deck);
  const limit = traitLimit(pool);
  if (traits.length > limit) out.push(`卡组用到了 ${traits.length} 种特性，最多 ${limit} 种（传奇、符文和战场都算）。`);

  const legend = cardInfo(deck.legendCardNo);
  for (const no of new Set(deck.mainDeck)) {
    const c = cardInfo(no);
    if (!c) continue;
    if (!MAIN_CATEGORIES.has(c.category)) out.push(`《${c.name}》不能放进主牌堆。`);
    // Signature spells are exempt from the hero tag (602.4.a.3.b); other signature cards are not (core 103.3.d.2).
    if (c.category.startsWith("专属") && c.category !== "专属法术" && c.hero !== legend?.hero) out.push(`专属牌《${c.name}》需要对应英雄的传奇。`);
  }
  for (const [no, n] of usedCounts(deck)) {
    if (!unlimited(no) && n > (owned.get(no) ?? 0)) out.push(`《${cardInfo(no)?.name ?? no}》用了 ${n} 张，卡池只有 ${owned.get(no) ?? 0} 张。`);
  }
  for (const no of deck.runeDeck) if (cardInfo(no) && !isBasicRune(cardInfo(no))) out.push(`《${cardInfo(no)?.name}》不是基础符文。`);
  if (bestOf === 3) {
    for (const no of new Set(deck.battlefields)) if (fieldUsesLeft(no, owned.get(no) ?? 0, usedBefore) <= 0) out.push(`《${cardInfo(no)?.name ?? no}》本场已经用过了。`);
  }
  return [...new Set(out)];
}

/** Twelve runes split as evenly as possible across the traits the deck uses. */
export function evenRunes(deck: SealedDeck, printings: string[]) {
  const traits = deckTraits({ ...deck, runeDeck: [] });
  const choices = printings.filter((no) => traits.includes(cardInfo(no)?.colors[0] ?? ""));
  if (!choices.length) return deck.runeDeck;
  return Array.from({ length: RUNES }, (_, i) => choices[i % choices.length]);
}

/** Games won by each side, from this viewer's seat. */
export function seriesScore(series: MatchSeries, meId: string) {
  const mine = series.wins[meId] ?? 0;
  const theirs = Object.entries(series.wins).find(([id]) => id !== meId)?.[1] ?? 0;
  return { mine, theirs };
}

export type DeckLock = "none" | "deck" | "all";

/**
 * What the next game lets this player change. After a draw nothing can change, the battlefield included;
 * after a skipped opening only the battlefield can. The snapshot does not name the case, but a draw follows
 * a game that recorded this player's battlefield and a skipped opening recorded none.
 */
export function deckLock(series: MatchSeries | null, meId: string): DeckLock {
  if (!series?.lockedDeck) return "none";
  return series.usedBattlefields[meId]?.length ? "all" : "deck";
}

// The draft stays in this browser, per room and player, so a reload or the next game of a match starts
// from the last deck rather than an empty one. It is never sent until the player submits it.
const key = (roomId: string, handle: string) => `riftbound.web.sealed.${roomId}.${handle}`;

export type SealedDraft = {
  deck: SealedDeck;
  packsOpened: number;
  forGame?: number;
  /** The player changed the deck for this game here, so an empty one was emptied on purpose. */
  edited?: boolean;
};

export function readDraft(roomId: string, handle: string): SealedDraft {
  try {
    const raw = JSON.parse(localStorage.getItem(key(roomId, handle)) ?? "null");
    if (raw?.deck) return raw as SealedDraft;
  } catch {
    /* falls through to an empty draft */
  }
  return { deck: emptySealedDeck(), packsOpened: 0 };
}

export function writeDraft(roomId: string, handle: string, draft: SealedDraft) {
  try {
    localStorage.setItem(key(roomId, handle), JSON.stringify(draft));
  } catch {
    /* kept for this visit only */
  }
}

/** The official sealed pool: six packs of one set, sent as a plain set code. */
export const OFFICIAL_PACKS = 6;
/**
 * Custom pack lists (unofficial, server PR #457): 6–12 packs in total, each set listed once. A single set
 * with any count other than the official six goes through this path as a one-entry list.
 */
export const MIX_MIN_PACKS = 6;
export const MIX_MAX_PACKS = 12;

/**
 * The packs and format of the last sealed room this account opened from the lobby, kept per server and account so
 * the next one is a single click. `mixed` says which form it came from: a mix that happens to hold one set stays a mix.
 * A draft keeps the sets of its four rounds instead of packs.
 */
export type SealedSetup = { mixed: boolean; packs: SealedPackChoice[]; bestOf: 1 | 3; draftSets?: string[] };

const setupKey = (server: string, handle: string) => `riftbound.web.lastSealed.${server}.${handle}`;

export function rememberSealedSetup(server: string, handle: string, setup: SealedSetup) {
  try {
    localStorage.setItem(setupKey(server, handle), JSON.stringify(setup));
  } catch {
    /* the lobby just starts from its defaults next time */
  }
}

/**
 * The last setup, checked against the sets the server opens now. One that names a set no longer open, or no longer
 * adds up to 6–12 packs (four for a draft), is dropped whole rather than quietly changed.
 */
export function readSealedSetup(server: string, handle: string, sets: SealedSet[]): SealedSetup | null {
  let saved: Partial<SealedSetup> | null;
  try {
    saved = JSON.parse(localStorage.getItem(setupKey(server, handle)) ?? "null");
  } catch {
    return null;
  }
  const packs = Array.isArray(saved?.packs) ? saved.packs : [];
  const open = new Set(sets.map((s) => s.setCode));
  const draftSets = saved?.draftSets;
  if (Array.isArray(draftSets))
    return draftSets.length === DRAFT_ROUNDS && draftSets.every((code) => open.has(code)) ? { mixed: Boolean(saved?.mixed), packs: [], bestOf: 3, draftSets } : null;
  // Saved when a draft was one table of packs.
  if (saved && "draft" in saved && saved.draft) return null;
  const total = packs.reduce((a, p) => a + p.count, 0);
  if (!packs.length || packs.some((p) => !open.has(p.setCode) || !Number.isInteger(p.count) || p.count < 1)) return null;
  if (total < MIX_MIN_PACKS || total > MIX_MAX_PACKS || (!saved?.mixed && packs.length !== 1)) return null;
  return { mixed: Boolean(saved?.mixed), packs: packs.map((p) => ({ setCode: p.setCode, count: p.count })), bestOf: saved?.bestOf === 3 ? 3 : 1 };
}

/**
 * The sealed options as a player sets them. Both ways to play and both kinds of packs keep their own choices, so
 * switching back finds them as they were.
 */
export type SealedForm = {
  drafting: boolean;
  mixing: boolean;
  /** One set, and how many packs of it (four each in a draft). */
  set: string;
  count: number;
  /** A mix: packs per set, or the set of each of a draft's four rounds. */
  mix: Record<string, number>;
  draftMix: string[];
  bestOf: 1 | 3;
};

/** The options to start from: the last setup's, and the defaults for whatever it did not use. */
export function sealedForm(sets: SealedSet[], last: SealedSetup | null): SealedForm {
  const [only] = last && !last.mixed ? last.packs : [];
  return {
    drafting: Boolean(last?.draftSets),
    mixing: last?.mixed ?? false,
    set: (last?.draftSets && !last.mixed ? last.draftSets[0] : only?.setCode) ?? sets[0]?.setCode ?? "",
    count: only?.count ?? OFFICIAL_PACKS,
    // An even split of the first two sets adds up to the official six.
    mix: Object.fromEntries(
      sets.map((s, i) => [s.setCode, last?.mixed && !last.draftSets ? (last.packs.find((p) => p.setCode === s.setCode)?.count ?? 0) : i > 1 ? 0 : sets.length > 1 ? 3 : 6]),
    ),
    draftMix: last?.draftSets && last.mixed ? last.draftSets : sets.length ? Array.from({ length: DRAFT_ROUNDS }, (_, i) => sets[i % sets.length].setCode) : [],
    bestOf: last?.bestOf ?? 1,
  };
}

/** A mix's packs in the order the sets are listed, and how many that makes. */
export const mixPacks = (form: SealedForm, sets: SealedSet[]): SealedPackChoice[] =>
  sets.flatMap((s) => (form.mix[s.setCode] > 0 ? [{ setCode: s.setCode, count: form.mix[s.setCode] }] : []));
export const packTotal = (packs: SealedPackChoice[]) => packs.reduce((a, p) => a + p.count, 0);
export const mixFits = (total: number) => total >= MIX_MIN_PACKS && total <= MIX_MAX_PACKS;

/** What the options add up to; null while they cannot open a room (no set yet, a mix outside 6–12 packs). */
export function sealedSetup(form: SealedForm, sets: SealedSet[]): SealedSetup | null {
  const { drafting, mixing, set, count, draftMix, bestOf } = form;
  if (!mixing && !set) return null;
  if (drafting) {
    const draftSets = mixing ? draftMix : Array.from({ length: DRAFT_ROUNDS }, () => set);
    return draftSets.length === DRAFT_ROUNDS ? { mixed: mixing, packs: [], bestOf: 3, draftSets } : null;
  }
  const packs = mixing ? mixPacks(form, sets) : [{ setCode: set, count }];
  return !mixing || mixFits(packTotal(packs)) ? { mixed: mixing, packs, bestOf } : null;
}

/** What a sealed room is opened with, in the words the server takes: for a new room and for an invitation alike. */
export type SealedTerms = {
  format: "sealed";
  bestOf: 1 | 3;
  /** The one set: six packs each, or four in a draft. */
  setCode?: string | null;
  /** Any other packs, in order. */
  packs?: SealedPackChoice[];
  twoPlayerDraft?: boolean;
  /** A draft with a set for each of its four rounds. */
  draftSets?: string[];
};

export function sealedTerms({ mixed, packs, bestOf, draftSets }: SealedSetup): SealedTerms {
  if (draftSets) return { format: "sealed", bestOf: 3, twoPlayerDraft: true, ...(mixed ? { draftSets } : { setCode: draftSets[0] }) };
  // Six packs of one set stay the official room; any other count is sent as a one-set pack list.
  if (!mixed && packs[0].count === OFFICIAL_PACKS) return { format: "sealed", bestOf, setCode: packs[0].setCode };
  return { format: "sealed", bestOf, setCode: null, packs };
}

export function packMixLabel(packs: SealedPackChoice[], sets: SealedSet[]) {
  return packs.map((p) => `${sets.find((s) => s.setCode === p.setCode)?.name ?? p.setCode}×${p.count}`).join(" + ");
}

/**
 * What a sealed room was opened with, kept per room and player so the lobby can open a new room with the
 * same pools (ADR 0009) and the new room can pick up the deck built in the old one. `sig` identifies the
 * player's own pool: reusing pools gives each player back exactly theirs, so the same signature finds the
 * old room's draft.
 */
export type SealedPoolInfo = { sig: string; setCode: string | null; packs?: SealedPackChoice[]; bestOf: 1 | 3 };

const poolKey = (roomId: string, handle: string) => `riftbound.web.sealedPool.${roomId}.${handle}`;

export function poolSignature(pool: SealedPool) {
  return pool.pool
    .map((c) => `${c.cardNo}×${c.count}`)
    .sort()
    .join("|");
}

/** The ordered pack mix the room was created with, read back from the packs it opened. */
function packChoices(pool: SealedPool): SealedPackChoice[] {
  const out: SealedPackChoice[] = [];
  for (const p of pool.packs) {
    const last = out[out.length - 1];
    if (last && last.setCode === p.setCode) last.count++;
    else if (p.setCode) out.push({ setCode: p.setCode, count: 1 });
  }
  return out;
}

export function rememberPool(roomId: string, handle: string, pool: SealedPool, bestOf: number) {
  const info: SealedPoolInfo = {
    sig: poolSignature(pool),
    setCode: pool.setCode,
    ...(pool.setCode ? {} : { packs: packChoices(pool) }),
    bestOf: bestOf === 3 ? 3 : 1,
  };
  try {
    localStorage.setItem(poolKey(roomId, handle), JSON.stringify(info));
  } catch {
    /* the lobby just will not offer the same pools again */
  }
}

export function readPoolInfo(roomId: string, handle: string): SealedPoolInfo | null {
  try {
    return JSON.parse(localStorage.getItem(poolKey(roomId, handle)) ?? "null");
  } catch {
    return null;
  }
}

/** The deck this player built in another room with the very same pool, for a room that reused it. */
export function draftFromSamePool(roomId: string, handle: string, pool: SealedPool): SealedDraft | null {
  const sig = poolSignature(pool);
  try {
    for (let i = 0; i < localStorage.length; i++) {
      const k = localStorage.key(i) ?? "";
      const m = k.match(/^riftbound\.web\.sealedPool\.(.+)\.([^.]+)$/);
      if (!m || m[1] === roomId || m[2] !== handle) continue;
      if (JSON.parse(localStorage.getItem(k) ?? "null")?.sig !== sig) continue;
      const old = readDraft(m[1], handle);
      if (old.deck.mainDeck.length) return { deck: old.deck, packsOpened: pool.packs.length };
    }
  } catch {
    /* start from an empty deck */
  }
  return null;
}
