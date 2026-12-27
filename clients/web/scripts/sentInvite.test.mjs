// Run from clients/web with node --test scripts/sentInvite.test.mjs.
// Taking an invitation back while the other player says yes: whose word counts, in whatever order it comes in.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: { goesIn, inviteOut, inviteOver, lapsed, stillOut, takingBack } } = await runnerImport("./src/net/sentInvite.ts", { configFile: false });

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
});

test("an invitation the server did not end stays on screen and can be asked for again", () => {
  // The other player's yes is being carried out: the server names no outcome yet.
  const out = stillOut(takingBack(inviteOut(invite)), "1");
  assert.equal(out.waiting.inviteId, "1");
  assert.equal(out.waiting.takingBack, false);
  // Only the yes is still news to a player who wanted it back.
  assert.deepEqual(told(inviteOver(out, "1")), ["乙", false]);
  assert.equal(inviteOver(out, "1").now.waiting, null);
});

test("an invitation whose end never came is let go of, and a yes that comes late still counts", () => {
  const now = lapsed(inviteOut(invite), "1");
  assert.equal(now.waiting, null);
  assert.deepEqual(told(inviteOver(now, "1")), ["乙", false]);
  // Its time running out says nothing about the next one.
  const next = inviteOut({ ...invite, inviteId: "2" });
  assert.equal(lapsed(next, "1"), next);
});

test("a yes takes the player to the table unless they have gone to another one", () => {
  const lobby = { phase: "lobby", roomId: "", watching: null };
  const room = (roomId) => ({ phase: "room", roomId, watching: null });
  assert.equal(goesIn(invite, true, lobby), true);
  assert.equal(goesIn(invite, false, lobby), true);
  assert.equal(goesIn(invite, true, room("RB-2")), false);
  const rematch = { ...invite, rematch: "RB-1" };
  assert.equal(goesIn(rematch, true, room("RB-1")), true);
  assert.equal(goesIn(rematch, false, room("RB-2")), false);
  assert.equal(goesIn(rematch, false, lobby), true);
  // Watching while waiting for the answer, they still want it; not after they gave the invitation up.
  const watching = { ...lobby, watching: {} };
  assert.equal(goesIn(invite, true, watching), true);
  assert.equal(goesIn(invite, false, watching), false);
});

test("the answer about one invitation leaves the next one alone", () => {
  const next = { ...invite, inviteId: "2", to: "丙" };
  const now = inviteOut(next);
  assert.equal(stillOut(now, "1"), now);
  assert.deepEqual(told(inviteOver(now, "1")), [null, false]);
  assert.equal(inviteOver(now, "1").now.waiting, next);
});
