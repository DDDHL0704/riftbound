import { useSyncExternalStore } from "react";
import { BLANK_BATTLEFIELD, cardInfo, catalogReady, isNeutralColor } from "./cards";
import { SIDEBOARD_MAX } from "./opening";
import type { CardInfo, PreconstructedDeck } from "./types";

// Custom decks live in this browser only. The server validates every submitted deck against the
// official construction rules (src/Riftbound.Engine/OfficialDeckRules.cs); the checks here mirror
// those rules so the editor can say what is missing before anything is sent.

export type CustomDeck = PreconstructedDeck & { custom: true; updatedAt: number };

export const MAIN_MIN = 40;
export const RUNES = 12;
export const FIELDS = 3;
export const MAX_COPIES = 3;
/** The server keeps no larger main deck (DeckLimits.MaximumMainDeckCount). */
const MAIN_MAX = 100;
export const MAX_EXCLUSIVE = 3;

const KEY = "riftbound.web.decks";
let decks: CustomDeck[] = read();
const listeners = new Set<() => void>();

function read(): CustomDeck[] {
  try {
    const raw = JSON.parse(localStorage.getItem(KEY) ?? "[]");
    return Array.isArray(raw) ? raw.filter((d) => d && typeof d.id === "string") : [];
  } catch {
    return [];
  }
}

// Another tab of this browser saved or deleted a deck: take its list, so a save here keeps that deck (AUD-019).
// The deck rules' test loads this module in Node, which has no window.
if (typeof window !== "undefined")
  window.addEventListener("storage", (e) => {
    if (e.key !== KEY && e.key !== null) return;
    decks = read();
    listeners.forEach((fn) => fn());
  });

function write(next: CustomDeck[]) {
  decks = next;
  try {
    localStorage.setItem(KEY, JSON.stringify(next));
  } catch {
    /* kept for this visit only */
  }
  listeners.forEach((fn) => fn());
}

export function useCustomDecks() {
  return useSyncExternalStore(
    (fn) => {
      listeners.add(fn);
      return () => listeners.delete(fn);
    },
    () => decks,
  );
}

/** Told about every local edit, so the signed-in account can store it too (accountDecks.ts). */
type DeckWatcher = { saved: (deck: CustomDeck, before: CustomDeck | undefined) => void; deleted: (id: string) => void };
let watcher: DeckWatcher | null = null;
export function watchDecks(w: DeckWatcher) {
  watcher = w;
}

// Each change starts from the stored list, not this tab's copy, and touches only its own deck.
export function saveDeck(deck: CustomDeck) {
  decks = read();
  const before = decks.find((d) => d.id === deck.id);
  const saved = { ...deck, updatedAt: Date.now() };
  write([saved, ...decks.filter((d) => d.id !== deck.id)]);
  watcher?.saved(saved, before);
}

export function deleteDeck(id: string) {
  decks = read();
  write(decks.filter((d) => d.id !== id));
  watcher?.deleted(id);
}

/** Replaces the whole list after it was brought in step with the account; no edit to pass on. */
export function replaceDecks(next: CustomDeck[]) {
  write(next);
}

export function currentDecks() {
  return decks;
}

export function newDeckFrom(base?: PreconstructedDeck): CustomDeck {
  return {
    id: `custom-${Date.now().toString(36)}`,
    name: base ? `${base.name}（自定义）` : "新卡组",
    description: "",
    legendCardNo: base?.legendCardNo ?? "",
    championCardNo: base?.championCardNo ?? "",
    mainDeck: [...(base?.mainDeck ?? [])],
    runeDeck: [...(base?.runeDeck ?? [])],
    battlefields: [...(base?.battlefields ?? [])],
    additionalLegendCardNos: [...(base?.additionalLegendCardNos ?? [])],
    sideboard: [...(base?.sideboard ?? [])],
    custom: true,
    updatedAt: Date.now(),
  };
}

// China standard ban list, as enforced by the server (src/Riftbound.Engine/OfficialDeckFormat.cs,
// CN-STANDARD-2026-07-24, official PDF published 2026-07-17). Keep the two in step.
const BANNED_NAMES = new Set(["预判攻势", "战或逃", "废料堆", "劫掠船巷", "幻梦之树", "力量方尖碑", "隐秘追踪者", "荣耀竞技场", "攀圣长阶"]);

export function isBanned(cardNo: string) {
  const c = cardInfo(cardNo);
  if (!c) return false;
  const name = c.name?.trim() ?? "";
  return BANNED_NAMES.has(name) || (name === "德莱文" && c.sub?.trim() === "血斧飞旋");
}

const isExclusive = (c?: CardInfo) => Boolean(c?.category?.startsWith("专属"));
const isUnique = (c?: CardInfo) => c?.limit === 1 || Boolean(c?.effect?.includes("{{唯我}}"));
export const MAIN_CATEGORIES = new Set(["单位", "英雄单位", "装备", "法术", "专属单位", "专属装备", "专属法术", "单位 / 装备"]);

// A card is its name plus subtitle (CN 132.4): 薇古丝·冷眼旁观 and 薇古丝·郁郁 are different cards with a copy limit each,
// while alternate arts (UNL-150 and UNL-150a) are the same card.
export const versionKey = (c: CardInfo) => `${c.name}|${c.sub ?? ""}`;
export const versionOf = (no: string, lookup = cardInfo) => {
  const c = lookup(no);
  return c ? versionKey(c) : no;
};
const fullName = (c: CardInfo) => (c.sub ? `${c.name} · ${c.sub}` : c.name);

// Alternate arts share a version, but the server needs the exact printing in the main deck.
export function withChampion(deck: CustomDeck, no: string, lookup = cardInfo): CustomDeck {
  const version = versionOf(no, lookup);
  if (versionOf(deck.championCardNo, lookup) === version) return deck;
  const existing = deck.mainDeck.find((x) => versionOf(x, lookup) === version);
  if (existing) return { ...deck, championCardNo: existing };

  const mainDeck = [...deck.mainDeck];
  const old = mainDeck.indexOf(deck.championCardNo);
  if (old < 0) mainDeck.unshift(no);
  else mainDeck[old] = no;
  return { ...deck, championCardNo: no, mainDeck };
}

const SECTIONS = {
  传奇: "legendCardNo", 英雄: "championCardNo", 战场: "battlefields", 符文: "runeDeck",
  主牌: "mainDeck", 备牌: "sideboard", 额外传奇: "additionalLegendCardNos",
} as const;
type Section = keyof typeof SECTIONS;
type DeckField = (typeof SECTIONS)[Section];

// Some tokens (e.g. VEN·T02) have a normal category. The blank field belongs to sealed only.
export function fitsSection(section: Section, no: string, card = cardInfo(no)) {
  if (!card || /[·-]T\d+$/.test(no) || no === BLANK_BATTLEFIELD) return false;
  switch (section) {
    case "传奇":
    case "额外传奇": return card.category === "传奇";
    case "英雄": return card.category === "英雄单位";
    case "战场": return card.category === "战场";
    case "符文": return card.category === "符文";
    case "主牌":
    case "备牌": return MAIN_CATEGORIES.has(card.category);
  }
}

type Misplaced = { field: DeckField; no: string; message: string };

// Older imports may contain cards that never appear among the legal choices for their slot.
export function misplacedCards(deck: PreconstructedDeck, lookup = cardInfo) {
  const issues: Misplaced[] = [];
  for (const section of Object.keys(SECTIONS) as Section[]) {
    const field = SECTIONS[section];
    const value = deck[field];
    if (!value) continue;
    for (const no of new Set(typeof value === "string" ? [value] : value)) {
      const card = lookup(no);
      if (!fitsSection(section, no, card)) issues.push({ field, no, message: `《${card?.name ?? no}》不能放在${section}区。` });
    }
  }
  return issues;
}

export function removeMisplaced(deck: CustomDeck, { field, no }: Misplaced): CustomDeck {
  if (field === "legendCardNo" || field === "championCardNo") return { ...deck, [field]: "" };
  const list = [...(deck[field] ?? [])];
  const index = list.indexOf(no);
  if (index >= 0) list.splice(index, 1);
  return { ...deck, [field]: list };
}

/** How many copies of a card the main deck and sideboard may hold together. Any number go of 小蜘蛛, as its text says. */
const maxCopies = (c?: CardInfo) => (c?.effect?.includes(`你的卡组中可以包含任意数量名为“${c.name}”的卡牌`) ? Infinity : isUnique(c) ? 1 : MAX_COPIES);
export const copyLimit = (cardNo: string) => maxCopies(cardInfo(cardNo));

/** Whether a card's colours fit the legend's (colourless always fits). */
export function fitsLegend(cardNo: string, legendNo: string) {
  const legend = cardInfo(legendNo);
  if (!legend) return true;
  return (cardInfo(cardNo)?.colors ?? []).every((c) => isNeutralColor(c) || legend.colors.includes(c));
}

// "如果你的卡组中包含妮蔻，则在起始传奇之外，选择最多三名不同的传奇。" — the server reads the CN erratum
// (AdditionalLegendSelectionParser); the catalog may still print the older "选择三名", which grants the same count.
const EXTRA_LEGENDS = /如果你的卡组中包含([^，。\r\n]+)，则在起始传奇之外，选择(?:最多)?([0-9]+|[一二三四五六七八九])名不同的传奇/;

/** How many legends this deck may register besides its starting legend. */
export function extraLegendAllowance(deck: { mainDeck: string[] }, lookup = cardInfo) {
  const names = new Set(deck.mainDeck.map((no) => lookup(no)?.name));
  let max = 0;
  for (const no of new Set(deck.mainDeck)) {
    const m = EXTRA_LEGENDS.exec(lookup(no)?.effect ?? "");
    if (!m || !names.has(m[1])) continue;
    max = Math.max(max, /^\d+$/.test(m[2]) ? Number(m[2]) : "一二三四五六七八九".indexOf(m[2]) + 1);
  }
  return max;
}

/**
 * What keeps a deck from being played: cards in the wrong part, which the editor offers to take out; what it still
 * lacks (`short`), which the counts show as well; and what is wrong with the cards in it.
 */
export function checkDeck(deck: PreconstructedDeck) {
  // Until the catalog is in no card can be classified, so only the counts are checked (P1-11).
  const ready = catalogReady();
  const misplaced = ready ? misplacedCards(deck) : [];
  const short: string[] = [];
  const wrong: string[] = [];
  const legend = cardInfo(deck.legendCardNo);
  const champion = cardInfo(deck.championCardNo);
  if (ready ? !legend : !deck.legendCardNo) short.push("还没有选择传奇。");
  if (ready ? !champion : !deck.championCardNo) short.push("还没有选择英雄。");
  else if (legend && champion && champion.hero !== legend.hero) wrong.push("英雄必须与传奇是同一位英雄。");
  if (deck.mainDeck.length < MAIN_MIN) short.push(`主牌堆还差 ${MAIN_MIN - deck.mainDeck.length} 张（至少 ${MAIN_MIN} 张）。`);
  if (deck.mainDeck.length > MAIN_MAX) wrong.push(`主牌堆最多 ${MAIN_MAX} 张，现在 ${deck.mainDeck.length} 张。`);
  if (champion && !deck.mainDeck.includes(deck.championCardNo)) wrong.push("主牌堆必须包含 1 张所选英雄。");
  if (deck.runeDeck.length !== RUNES) short.push(`符文需要正好 ${RUNES} 张，现在 ${deck.runeDeck.length} 张。`);
  if (deck.battlefields.length !== FIELDS) short.push(`战场需要正好 ${FIELDS} 张，现在 ${deck.battlefields.length} 张。`);
  const side = deck.sideboard ?? [];
  if (side.length > SIDEBOARD_MAX) wrong.push(`备牌最多 ${SIDEBOARD_MAX} 张，现在 ${side.length} 张。`);

  // A room that registers a sideboard checks the main deck and sideboard together (CN tournament 403.3, S5CityOpening), so copy
  // limits, exclusives, colours and bans count both.
  const cards = [...deck.mainDeck, ...side];
  const copies = new Map<string, { card: CardInfo; n: number }>();
  let exclusive = 0;
  for (const no of cards) {
    const c = cardInfo(no);
    if (!c) continue;
    copies.set(versionKey(c), { card: c, n: (copies.get(versionKey(c))?.n ?? 0) + 1 });
    if (isExclusive(c)) {
      exclusive++;
      if (legend && c.hero !== legend.hero) wrong.push(`专属牌《${c.name}》属于其他英雄。`);
    }
  }
  for (const { card, n } of copies.values()) if (n > maxCopies(card)) wrong.push(`《${fullName(card)}》有 ${n} 张，上限 ${maxCopies(card)} 张。`);
  if (exclusive > MAX_EXCLUSIVE) wrong.push(`专属牌最多 ${MAX_EXCLUSIVE} 张，现在 ${exclusive} 张。`);
  if (legend) {
    const off = [...cards, ...deck.runeDeck, ...deck.battlefields].filter((no) => !fitsLegend(no, deck.legendCardNo));
    if (off.length) wrong.push(`有 ${new Set(off).size} 种牌的颜色不属于所选传奇。`);
  }
  const banned = [...new Set([deck.legendCardNo, deck.championCardNo, ...cards, ...deck.runeDeck, ...deck.battlefields].filter((no) => no && isBanned(no)))];
  for (const no of banned) wrong.push(`《${cardInfo(no)?.name}》是中国区标准赛制禁卡。`);
  const extra = deck.additionalLegendCardNos ?? [];
  const allowance = extraLegendAllowance(deck);
  if (extra.length > allowance) wrong.push(allowance ? `最多额外登记 ${allowance} 名传奇。` : "卡组里没有允许额外登记传奇的牌，请清空额外传奇。");
  // Without the catalog a card's number stands in for its name.
  const names = (list: string[]) => new Set(list.map((no) => versionOf(no)));
  if (names(extra).size !== extra.length) wrong.push("额外传奇的名称不能相同。");
  if (legend && names(extra).has(versionKey(legend))) wrong.push("额外传奇不能与起始传奇同名。");
  if (names(deck.battlefields).size !== deck.battlefields.length) wrong.push("战场不能重名。");
  return { misplaced, short, wrong };
}

export function deckProblems(deck: PreconstructedDeck): string[] {
  const { misplaced, short, wrong } = checkDeck(deck);
  return [...misplaced.map((issue) => issue.message), ...short, ...wrong];
}

// Plain-text deck lists, one line per entry, so a deck can be pasted into chat and back:
//   传奇 UNL-181/219 戏命师
//   战场 OGN·275/298 团结圣坛
//   符文 6 OGN·007/298 红色符文
//   主牌 3 UNL-001/219 某张牌
//   备牌 2 UNL-002/219 另一张牌
// The card number decides; the trailing name is only for people reading the list.
export function exportDeck(deck: PreconstructedDeck): string {
  const counted = (list: string[]) => {
    const m = new Map<string, number>();
    for (const no of list) m.set(no, (m.get(no) ?? 0) + 1);
    return [...m];
  };
  const name = (no: string) => cardInfo(no)?.name ?? "";
  return [
    `# ${deck.name}`,
    `传奇 ${deck.legendCardNo} ${name(deck.legendCardNo)}`,
    `英雄 ${deck.championCardNo} ${name(deck.championCardNo)}`,
    ...deck.battlefields.map((no) => `战场 ${no} ${name(no)}`),
    ...counted(deck.runeDeck).map(([no, n]) => `符文 ${n} ${no} ${name(no)}`),
    ...counted(deck.mainDeck).map(([no, n]) => `主牌 ${n} ${no} ${name(no)}`),
    ...counted(deck.sideboard ?? []).map(([no, n]) => `备牌 ${n} ${no} ${name(no)}`),
    ...(deck.additionalLegendCardNos ?? []).map((no) => `额外传奇 ${no} ${name(no)}`),
  ].join("\n");
}

/** Reads a list written by exportDeck; lines it cannot use come back as errors. */
export function parseDeck(text: string, lookup = cardInfo): { deck: CustomDeck; errors: string[] } {
  const deck = newDeckFrom();
  const errors: string[] = [];
  const copies = new Map<string, number>();
  const fields = new Set<string>();
  const extraLines: number[] = [];
  let exclusive = 0;
  for (const [i, raw] of text.split(/\r?\n/).entries()) {
    const line = raw.trim();
    if (!line) continue;
    if (line.startsWith("#")) {
      deck.name = line.slice(1).trim().slice(0, 30) || deck.name;
      continue;
    }
    const m = /^(额外传奇|传奇|英雄|战场|符文|主牌|备牌)[\s:：]+(?:(\d+)\s*[x×]?\s+)?(\S+)/.exec(line);
    if (!m) {
      errors.push(`第 ${i + 1} 行看不懂：${line.slice(0, 30)}`);
      continue;
    }
    const [, label, count, no] = m;
    const section = label as Section;
    const card = lookup(no);
    if (!card) {
      errors.push(`第 ${i + 1} 行的牌号 ${no} 不存在。`);
      continue;
    }
    const version = versionKey(card);
    const field = SECTIONS[section];
    const n = Number(count ?? 1);
    const fail = (why: string) => errors.push(`第 ${i + 1} 行，${why}`);
    if (!fitsSection(section, no, card)) {
      fail(`《${card.name}》不能放在${section}区。`);
      continue;
    }
    if (!Number.isSafeInteger(n) || n < 1) {
      fail("数量必须是正整数。");
      continue;
    }
    if (field === "legendCardNo" || field === "championCardNo") {
      if (n !== 1 || deck[field]) fail(`${section}只能指定一张。`);
      else deck[field] = no;
      continue;
    }
    if (field === "additionalLegendCardNos") {
      if (n !== 1) fail("每名额外传奇只能登记一次。");
      else if (deck.additionalLegendCardNos?.some((x) => versionOf(x, lookup) === version)) fail("额外传奇不能重名。");
      else {
        (deck.additionalLegendCardNos ??= []).push(no);
        extraLines.push(i + 1);
      }
      continue;
    }
    const list = (deck[field] ??= []);
    const limit = field === "runeDeck" ? RUNES : field === "battlefields" ? FIELDS : field === "sideboard" ? SIDEBOARD_MAX : MAIN_MAX;
    if (list.length + n > limit) {
      fail(`${section}最多 ${limit} 张。`);
      continue;
    }
    if (field === "battlefields") {
      if (n > 1 || fields.has(version)) {
        fail("战场不能重名。");
        continue;
      }
      fields.add(version);
    }
    if (field === "mainDeck" || field === "sideboard") {
      // Count across lines, printings and both piles before expanding an untrusted quantity.
      const total = (copies.get(version) ?? 0) + n;
      if (total > maxCopies(card)) {
        fail(`《${fullName(card)}》主牌和备牌合计最多 ${maxCopies(card)} 张。`);
        continue;
      }
      if (isExclusive(card)) {
        if (exclusive + n > MAX_EXCLUSIVE) {
          fail(`专属牌合计最多 ${MAX_EXCLUSIVE} 张。`);
          continue;
        }
        exclusive += n;
      }
      copies.set(version, total);
    }
    for (let k = 0; k < n; k++) list.push(no);
  }
  // The main deck grants extra legends and may follow them in the pasted list.
  const allowed = extraLegendAllowance(deck, lookup);
  for (const line of extraLines.slice(allowed)) errors.push(`第 ${line} 行，本卡组最多登记 ${allowed} 名额外传奇。`);
  return { deck, errors };
}
