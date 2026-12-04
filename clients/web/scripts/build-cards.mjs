// Slims the official zh-CN catalog into the fields the battle table renders.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const source = path.resolve(here, "../../../data/official/card-catalog.zh-CN.json");
const target = path.resolve(here, "../public/cards.json");

const catalog = JSON.parse(fs.readFileSync(source, "utf8"));

// Later sets (VEN, RAD, tournament reprints…) are not in the base catalog: the server admits them
// from upstream snapshots, by (Id, CardNo) pairs and by `CardNo is "A" or "B"` filters over its
// scoped physical prints, written across src/Riftbound.CardCatalog/*.cs. Read the same so the
// table and deck builder know exactly the cards the server plays.
function admittedAdditions() {
  const sourcesDir = path.resolve(here, "../../../src/Riftbound.CardCatalog");
  const pairs = new Map();
  const byNumber = new Set();
  for (const file of fs.readdirSync(sourcesDir).filter((f) => f.endsWith(".cs"))) {
    const text = fs.readFileSync(path.join(sourcesDir, file), "utf8");
    for (const m of text.matchAll(/Id:\s*(\d+)L,\s*CardNo:\s*"([^"]+)"/g)) pairs.set(m[2], Number(m[1]));
    for (const m of text.matchAll(/CardNo is ((?:"[^"]+"(?:\s+or\s+)?)+)/g)) for (const n of m[1].matchAll(/"([^"]+)"/g)) byNumber.add(n[1]);
  }
  const byId = new Map();
  const byNo = new Map();
  const walk = (dir) => {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      const full = path.join(dir, entry.name);
      if (entry.isDirectory()) walk(full);
      else if (entry.name.endsWith(".json")) {
        let data;
        try {
          data = JSON.parse(fs.readFileSync(full, "utf8"));
        } catch {
          continue;
        }
        // Only full card records: Q&A and page dumps also list cards, often without their faces.
        if (Array.isArray(data?.cards))
          for (const c of data.cards)
            if (c?.id != null && c.cardNo && c.cardName) {
              if (!byId.has(c.id)) byId.set(c.id, c);
              if (!byNo.has(c.cardNo)) byNo.set(c.cardNo, c);
            }
      }
    }
  };
  walk(path.resolve(here, "../../../data/official/upstream"));
  const out = [];
  for (const [cardNo, id] of pairs) {
    const card = byId.get(id);
    if (card) out.push({ ...card, cardNo });
    else console.warn(`build-cards: no upstream record for ${cardNo} (id ${id})`);
  }
  for (const cardNo of byNumber) {
    if (pairs.has(cardNo)) continue;
    const card = byNo.get(cardNo);
    if (card) out.push(card);
    else console.warn(`build-cards: no upstream record for ${cardNo}`);
  }
  return out;
}

// The server shows reviewed CN errata instead of the printed text (ReviewedCardErrata.cs, a chain of
// `id == N && cardNo == "X" ? <text> : …`). Read the same chain so card faces match the rules played.
// Each branch is either a full replacement string or printedText.Replace(old, new); anything else fails
// the build rather than silently showing the printed text.
function reviewedErrata() {
  const file = path.resolve(here, "../../../src/Riftbound.CardCatalog/ReviewedCardErrata.cs");
  const body = fs.readFileSync(file, "utf8").replace(/\/\/[^\n]*/g, "");
  const tokens = body.matchAll(/id == (\d+) && cardNo == "([^"]+)"|printedText\.Replace\(|"(?:[^"\\]|\\.)*"|[?:+]/g);
  const literal = (s) => JSON.parse(s);
  const out = new Map();
  let pending = [];
  let mode = null;
  let parts = [];
  const flush = () => {
    if (!mode) return;
    const rule = mode === "replace" ? { replace: [parts[0], parts[1]] } : { text: parts.join("") };
    if (mode === "replace" && parts.length < 2) throw new Error("build-cards: unreadable Replace in ReviewedCardErrata.cs");
    for (const key of pending) out.set(key, rule);
    pending = [];
    mode = null;
    parts = [];
  };
  for (const [tok, id, cardNo] of tokens) {
    if (id) {
      flush();
      pending.push(`${id}|${cardNo}`);
    } else if (tok === "?") {
      if (!pending.length) throw new Error("build-cards: errata branch without a card in ReviewedCardErrata.cs");
      mode = "text";
    } else if (tok === ":") flush();
    else if (tok.startsWith("printedText")) mode = "replace";
    else if (tok.startsWith('"') && mode) parts.push(literal(tok));
  }
  flush();
  const expected = [...body.matchAll(/id == \d+ && cardNo ==/g)].length;
  if (out.size !== expected) throw new Error(`build-cards: read ${out.size} of ${expected} errata entries`);
  return out;
}

const errata = reviewedErrata();
let errataApplied = 0;
function effectiveText(card) {
  const rule = errata.get(`${card.id}|${card.cardNo}`);
  const printed = card.cardEffect || "";
  if (!rule) return printed;
  errataApplied++;
  if (rule.text != null) return rule.text;
  if (!printed.includes(rule.replace[0])) throw new Error(`build-cards: erratum for ${card.cardNo} no longer matches its printed text`);
  return printed.replace(rule.replace[0], rule.replace[1]);
}

// Power the card text asks its controller to pay (待命, 急速, abilities, extra and alternative costs),
// curated from the CN text in rune-costs.json; the deck builder adds it to the printed power cost.
const runeCostsFile = path.resolve(here, "rune-costs.json");
const runeCosts = fs.existsSync(runeCostsFile) ? JSON.parse(fs.readFileSync(runeCostsFile, "utf8")).cards : {};

// Booster rarity, for how sealed's pack opening presents each card. Alt arts and overnumbered prints are 异画.
const RARITY = { rune_dust: "common", rune_glimmer: "uncommon", rune_shard: "rare", rune_core: "epic", rune_legend: "showcase" };

const cards = {};
const base = [...catalog.cards, ...(Array.isArray(catalog.scopedAdditions) ? catalog.scopedAdditions : [])];
const known = new Set(base.map((c) => c?.cardNo));
for (const card of [...base, ...admittedAdditions().filter((c) => !known.has(c.cardNo))]) {
  // scopedAdditions entries only point at a record (no card data); never let one replace it.
  if (!card?.cardNo || !card.cardName) continue;
  cards[card.cardNo] = {
    name: card.cardName,
    sub: card.subTitle || undefined,
    // Newer records carry only the list; the server joins it the same way (OfficialCardCatalogLoader).
    category: card.cardCategoryName || (card.cardCategoryNameList ?? []).join(" / ") || undefined,
    colors: card.cardColorList ?? [],
    cost: card.energy ?? undefined,
    power: card.power ?? undefined,
    // Printed power cost: a total payable with any of the card's colours (CN 131.3; PrintedPowerCostRules.cs).
    powerCost: card.returnEnergy || undefined,
    runeCosts: runeCosts[card.cardNo],
    effect: effectiveText(card) || undefined,
    errata: errata.has(`${card.id}|${card.cardNo}`) || undefined,
    tag: card.tag || undefined,
    image: card.frontImage || undefined,
    // Deck building: legend/champion pairing, the one-copy limit and the printing's sort order.
    hero: card.hero || undefined,
    limit: card.cardGroupLimit ?? undefined,
    sort: card.listSort ?? undefined,
    rarity: RARITY[card.rarity],
  };
}
// Stopgap: the engine creates bombs as RAD·T01, but the official number is RAD·T02 (the official RAD·T01 is 战鹰)
// and no catalog record names RAD·T01, so the table drew bombs without a face. The fields below come from the
// official CN record (id 40784, read 2026-12-04), its markup written the way the other records write it.
// Remove once the server numbers bombs RAD·T02 and admits that record.
cards["RAD·T01"] ??= {
  name: "炸弹",
  category: "指示物装备",
  colors: [],
  effect: "{{部署}}（仅能将此牌打出到战场上。当对手据守此处时，摧毁此牌。）\n{{绝念>}} 对此处的一名敌方单位造成2点伤害，并摧毁你在此处控制的所有其他“炸弹”。",
  tag: "炸弹",
  image: "https://cdn.playloltcg.com/lol/card/20261029/5c149742af504c87b733288ae40320b3.png",
};
const unknown = Object.keys(runeCosts).filter((no) => !cards[no]);
if (unknown.length) console.warn(`build-cards: rune-costs.json names unknown cards: ${unknown.join(", ")}`);
// public/ also holds the committed art-sw.js; this generated file is git-ignored.
fs.mkdirSync(path.dirname(target), { recursive: true });
fs.writeFileSync(target, JSON.stringify(cards));
console.log(`cards.json: ${Object.keys(cards).length} cards, ${errataApplied} with reviewed errata`);
