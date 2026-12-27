// Run from clients/web with node --test scripts/sentInvite.test.mjs.
// Taking an invitation back while the other player says yes: whose word counts, in whatever order it comes in.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: { inviteOut, inviteOver, takenBack, takingBack } } = await runnerImport("./src/net/sentInvite.ts", { configFile: false });

const invite = { inviteId: "1", to: "乙", deadline: 0 };
const told = ({ mine, waited }) => [mine?.to ?? null, waited];

test("the player hears how an invitation they wait for ended, once", () => {
  const over = inviteOver(inviteOut(invite), "1");
  assert.deepEqual(told(over), ["乙", true]);
  assert.equal(over.now.waiting, null);
  // The server's result comes in again with the receipt.
  assert.deepEqual(told(inviteOver(over.now, "1")), [null, false]);
});

test("a yes that was first still counts after the player asked for the invitation back", () => {
  const asked = takingBack(inviteOut(invite));
  // It shows until the server has answered, and cannot be asked for twice.
  assert.equal(asked.waiting.takingBack, true);
  assert.deepEqual(told(inviteOver(asked, "1")), ["乙", false]);
  // The server turned the asking down, then said yes for the other player.
  const answered = takenBack(asked, "1", true);
  assert.equal(answered.waiting, null);
  assert.deepEqual(told(inviteOver(answered, "1")), ["乙", false]);
});

test("asked for back without an answer, it is still out and can be asked for again", () => {
  const cut = takenBack(takingBack(inviteOut(invite)), "1", false);
  assert.equal(cut.waiting.takingBack, false);
  assert.deepEqual(told(inviteOver(cut, "1")), ["乙", true]);
});

test("the answer about one invitation leaves the next one alone", () => {
  const next = { ...invite, inviteId: "2", to: "丙" };
  const now = inviteOut(next);
  assert.equal(takenBack(now, "1", true), now);
  assert.deepEqual(told(inviteOver(now, "1")), [null, false]);
  assert.equal(inviteOver(now, "1").now.waiting, next);
});
