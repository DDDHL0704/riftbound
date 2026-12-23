// Run from clients/web with node --test scripts/cardTurn.test.mjs.
// A card's face on the table, by its stylesheet: exhausting or readying it turns it where it is.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";

const css = readFileSync("src/styles/cards.css", "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
/** Each rule's selector, and what it sets: property → value. */
const rules = [...css.matchAll(/([^{}]+)\{([^{}]*)\}/g)].map(([, selector, body]) => ({
  selector: selector.trim(),
  sets: new Map([...body.matchAll(/([\w-]+):([^;]+);/g)].map(([, name, value]) => [name, value.trim()])),
}));
const card = rules.find((r) => r.selector === ".card").sets;

test("a card lying down differs from a standing one only in what glides: anything else would jump ahead of the turn", () => {
  const glides = [...card.get("transition").matchAll(/([a-z-]+) [\d.]+s/g)].map((m) => m[1]);
  const lying = rules.filter((r) => /\.card-slot--(exhausted|landscape) \.card\b/.test(r.selector));
  assert.ok(lying.length >= 2);
  for (const { selector, sets } of lying) assert.deepEqual([...sets.keys()].filter((name) => !glides.includes(name)), [], selector);
});

test("its size is its own and it stays in the middle of its slot, which takes another shape as the card lies down", () => {
  assert.equal(card.get("width"), "var(--w)");
  assert.equal(card.get("height"), "calc(var(--w) * var(--card-ratio))");
  assert.deepEqual([card.get("inset"), card.get("margin")], ["0", "auto"]);
});
