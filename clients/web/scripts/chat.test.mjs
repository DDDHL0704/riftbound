// Run from clients/web with node --test scripts/chat.test.mjs.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: { remainingDraft } } = await runnerImport("./src/ui/useChatDraft.ts", { configFile: false });

test("clear just the submitted portion, including original whitespace", () => {
  assert.equal(remainingDraft(" 你好 ", " 你好 "), "");
  assert.equal(remainingDraft(" 你好 ", " 你好 下一句"), "下一句");
  assert.equal(remainingDraft("好", "好好"), "好");
});

test("a replacement, correction or deletion stays as typed", () => {
  for (const draft of ["下一句", "这张牌可以打", "这张", ""]) {
    assert.equal(remainingDraft("这张牌不能打", draft), draft);
  }
});
