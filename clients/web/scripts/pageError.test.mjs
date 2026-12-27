// Run from clients/web with node --test scripts/pageError.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: page } = await runnerImport("./src/game/pageError.ts", { configFile: false });

const thrown = (name, message, stack = "") => Object.assign(new Error(message), { name, stack: `${name}: ${message}\n${stack}` });

test("an error is told by its words and its places, a file named once", () => {
  const error = thrown("TypeError", "Cannot read properties of undefined (reading 'zones')", "    at Xe (http://10.0.0.8:5088/assets/index-Ab_12.js:40:1234)\n    at Qn (http://10.0.0.8:5088/assets/index-Ab_12.js:41:88)\n    at z (http://10.0.0.8:5088/assets/index-Ab_12.js:9:1)\n    at y (http://10.0.0.8:5088/assets/index-Ab_12.js:9:2)");
  const parts = "\n    at Xe (http://10.0.0.8:5088/assets/index-Ab_12.js:40:1200)\n    at main\n    at Table (http://10.0.0.8:5088/assets/index-Ab_12.js:50:7)";
  assert.equal(page.describeError(error, parts), "TypeError: Cannot read properties of undefined (reading 'zones') @ index-Ab_12.js:40:1234 < 41:88 < 9:1 in index-Ab_12.js:40:1200 < 50:7");
  // The development server's stamps on a file go.
  assert.equal(page.describeError(thrown("Error", "x", "    at Table (http://localhost:5177/src/ui/Table.tsx?t=1766:12:3)")), "Error: x @ Table.tsx:12:3");
});

test("no card, name or password comes along", () => {
  const said = (name, message) => page.describeError(thrown(name, message));
  assert.equal(said("TypeError", "Cannot read properties of undefined (reading '甲-MAIN-OGN-083-298-01')"), "TypeError: Cannot read properties of undefined (reading '…')");
  assert.equal(said("Error", "no object fa1-MAIN-OGN-083-298-01 or OGN·083/298 here"), "Error: no object … or … here");
  assert.equal(said("SyntaxError", `Unexpected token 'h', "hunter2" is not valid JSON`), "SyntaxError: Unexpected token … is not valid JSON");
  assert.equal(said("SyntaxError", `Expected ',' after "{"key":"hunter2", more" at position 9`), "SyntaxError: Expected … at position 9");
  assert.equal(page.describeError("hunter2"), "Error: thrown string");
  // What React says in a build without its texts keeps the number to look up.
  assert.match(said("Error", "Minified React error #185; visit https://react.dev/errors/185 for the full message"), /^Error: Minified React error #185; visit … for the full message$/);
});

test("it goes under the player's words as far as the report has room", () => {
  const error = `2026-12-22T16:45Z TypeError: ${"x".repeat(200)}`;
  assert.equal(page.withPageError("卡住了", null), "卡住了");
  assert.equal(page.withPageError("卡住了", error), `卡住了\n［页面出错］${error}`);
  const long = "长".repeat(400);
  assert.equal([...page.withPageError(long, error)].length, page.REPORT_LIMIT);
  // Nothing readable would fit.
  const full = "长".repeat(480);
  assert.equal(page.withPageError(full, error), full);
});

test("a report sent again keeps its id, one that was changed in between gets its own", () => {
  const sent = new Map();
  const first = page.reportId(sent, "卡住了");
  assert.match(first, /^[0-9a-f]{32}$/);
  assert.equal(page.reportId(sent, "卡住了"), first);
  const more = page.reportId(sent, "卡住了，对手出了提莫以后");
  assert.notEqual(more, first);
  // Changed back to what may have arrived already.
  assert.equal(page.reportId(sent, "卡住了"), first);
});
