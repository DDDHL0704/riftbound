// Slims the official zh-CN catalog into the fields the battle table renders.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { shareTags } from "./card-tags.mjs";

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
// 圣裁之刻, UNL errata 260403 p. 6: from everybody's units, gear and runes, as the server has it played (#1472). Its text
// is not in the server's chain.
errata.set("31485|OGN·244/298", { replace: ["分别选择自己的两名单位", "分别选择两名单位"] });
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
// curated from the CN text in rune-costs.json (the amounts only); the deck builder adds it to the printed power cost.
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
shareTags(cards);
const unknown = Object.keys(runeCosts).filter((no) => !cards[no]);
if (unknown.length) console.warn(`build-cards: rune-costs.json names unknown cards: ${unknown.join(", ")}`);
// public/ also holds the committed art-sw.js; this generated file is git-ignored.
fs.mkdirSync(path.dirname(target), { recursive: true });
fs.writeFileSync(target, JSON.stringify(cards));
console.log(`cards.json: ${Object.keys(cards).length} cards, ${errataApplied} with reviewed errata`);

// Preview cards: a set Riot has shown but not yet released (data/official/preview/*.json, US English until the CN
// text is out). They go to their own file, which only the card gallery reads, so no deck, sealed pool, practice or
// game can ever offer one; their images are copied beside it. Both outputs are git-ignored.
const previewSource = path.resolve(here, "../../../data/official/preview");
const previewTarget = path.resolve(here, "../public/cards-preview.json");
const previewImages = path.resolve(here, "../public/preview");
// The US text's symbols, written as the CN catalog writes them so the gallery draws the same icons; the rest
// ([Reaction], [Deflect 3]…) are keywords. [Add] is a word on the card, not an icon.
const SYMBOL = { Might: "S", A: "A", Exhaust: "横置", Fury: "红色", Calm: "绿色", Mind: "蓝色", Body: "橙色", Chaos: "紫色", Order: "黄色" };
const previewText = (text) => text.replace(/\[([^\]]+)\]/g, (_, k) => (k === "Add" ? "Add" : `{{${SYMBOL[k] ?? k}}}`));
fs.rmSync(previewImages, { recursive: true, force: true });
const previewSets = [];
for (const file of fs.existsSync(previewSource) ? fs.readdirSync(previewSource).filter((f) => f.endsWith(".json")).sort() : []) {
  const set = JSON.parse(fs.readFileSync(path.join(previewSource, file), "utf8"));
  if (set.preview !== true || !set.setCode || !Array.isArray(set.cards)) continue;
  const folder = set.setCode.toLowerCase();
  fs.mkdirSync(path.join(previewImages, folder), { recursive: true });
  const out = {};
  set.cards.forEach((card, i) => {
    let image;
    if (card.frontImage) {
      const name = path.basename(card.frontImage);
      fs.copyFileSync(path.resolve(here, "../../..", card.frontImage), path.join(previewImages, folder, name));
      image = `preview/${folder}/${name}`;
    }
    out[card.cardNo] = {
      name: card.cardName,
      sub: card.subTitle || undefined,
      category: (card.cardCategoryNameList ?? []).join(" / "),
      colors: card.cardColorList ?? [],
      cost: card.energy ?? undefined,
      power: card.power ?? undefined,
      powerCost: card.returnEnergy || undefined,
      effect: card.cardEffect ? previewText(card.cardEffect) : undefined,
      image,
      hero: card.hero || undefined,
      sort: i,
      rarity: RARITY[card.rarity],
    };
  });
  previewSets.push({ code: set.setCode, number: set.setNumber, cards: out });
}
fs.writeFileSync(previewTarget, JSON.stringify({ sets: previewSets }));
console.log(`cards-preview.json: ${previewSets.map((s) => `${s.code} ${Object.keys(s.cards).length}`).join(", ") || "none"}`);
