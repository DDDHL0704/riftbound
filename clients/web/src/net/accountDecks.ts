import { client } from "./client";
import { currentDecks, replaceDecks, watchDecks, type CustomDeck } from "../game/decks";
import type { AccountDeck } from "../game/types";

/**
 * Keeps this browser's decks in step with the signed-in account (#1096). The web edits a local copy; the server
 * stores up to 200 decks per account, so they follow the player to another browser.
 *
 * Each deck has an entry saying which account stored it, the server's time for that copy, and whether it changed
 * here since. At sign-in: decks never stored go up, decks changed on another device come down, decks deleted on
 * another device go, and decks of another account leave the list until that account signs in here again.
 * Edits go up shortly after they stop; deletions go at once.
 */

type Entry = { by: string; at: number; dirty?: boolean; deleted?: boolean; rejected?: boolean };

const KEY = "riftbound.web.deckSync";
// A preset deck encodes to about 1 KB, but long names and full sideboards make some larger. A batch holds at most
// ten decks and stays under 24 KB of JSON, which leaves room inside the server's 32 KB message limit (AUD-073).
const BATCH = 10;
const BATCH_BYTES = 24_000;
const PUSH_DELAY_MS = 1500;
const NAME_MAX = 30;

let entries: Record<string, Entry> = read();
// The account whose list was read last; edits go up only once it is known to take decks.
let syncedOwner: string | null = null;
const timers = new Map<string, number>();

function read(): Record<string, Entry> {
  try {
    const raw = JSON.parse(localStorage.getItem(KEY) ?? "{}");
    return raw && typeof raw === "object" && !Array.isArray(raw) ? raw : {};
  } catch {
    return {};
  }
}

// Other tabs keep the same entries; each change here starts from the stored map (AUD-019).
window.addEventListener("storage", (e) => {
  if (e.key === KEY || e.key === null) entries = read();
});

function persist() {
  try {
    localStorage.setItem(KEY, JSON.stringify(entries));
  } catch {
    /* kept for this visit only */
  }
}

const stamp = (d: AccountDeck) => Date.parse(d.updatedAtUtc ?? "") || 0;

// The server takes names of 1–30 characters (DeckLimits.MaximumNameLength); a longer local name is cut.
const toAccount = (d: CustomDeck): AccountDeck => ({
  id: d.id,
  name: [...(d.name.trim() || "未命名卡组")].slice(0, NAME_MAX).join(""),
  legendCardNo: d.legendCardNo,
  championCardNo: d.championCardNo,
  battlefields: d.battlefields,
  runeDeck: d.runeDeck,
  mainDeck: d.mainDeck,
  sideboard: d.sideboard ?? [],
  ...(d.additionalLegendCardNos?.length ? { additionalLegendCardNos: d.additionalLegendCardNos } : {}),
});

const fromAccount = (d: AccountDeck, local?: CustomDeck): CustomDeck => ({
  id: d.id,
  name: d.name,
  description: local?.description ?? "",
  legendCardNo: d.legendCardNo,
  championCardNo: d.championCardNo,
  battlefields: d.battlefields,
  runeDeck: d.runeDeck,
  mainDeck: d.mainDeck,
  sideboard: d.sideboard ?? [],
  additionalLegendCardNos: d.additionalLegendCardNos ?? [],
  custom: true,
  updatedAt: stamp(d),
});

const sameContent = (a: CustomDeck, b: CustomDeck) => JSON.stringify(toAccount(a)) === JSON.stringify(toAccount(b));

let running: Promise<void> | null = null;
let again = false;

/** Brings the list in step with the account; a call while one runs makes it run once more afterwards. */
export function syncAccountDecks(): Promise<void> {
  if (running) {
    again = true;
    return running;
  }
  running = (async () => {
    do {
      again = false;
      await sync();
    } while (again);
  })().finally(() => (running = null));
  return running;
}

async function sync() {
  const owner = client.deckOwner();
  if (!owner) return;
  const listed = await client.listMyDecks();
  // A connection without an account (or an older server) keeps its decks to this browser.
  if (!listed || listed.errorCode || client.deckOwner() !== owner) return;
  syncedOwner = owner;
  entries = read();

  const remote = new Map(listed.decks.map((d) => [d.id, d]));
  const next: CustomDeck[] = [];
  const upload: CustomDeck[] = [];
  for (const local of currentDecks()) {
    const e = entries[local.id];
    const r = remote.get(local.id);
    remote.delete(local.id);
    // A deck the server refused was never stored, so it stays whichever account signs in.
    if (e && e.by !== owner && !e.rejected) continue;
    if (!r) {
      // Stored before and gone now: deleted on another device, unless it changed here since.
      if (e && !e.dirty && !e.rejected) {
        delete entries[local.id];
        continue;
      }
      next.push(local);
      if (!e?.rejected || e.dirty) upload.push(local);
    } else if (e?.dirty || (!e && local.updatedAt > stamp(r) && !sameContent(local, fromAccount(r)))) {
      next.push(local);
      upload.push(local);
    } else if (!e || stamp(r) !== e.at) {
      next.push(fromAccount(r, local));
      entries[local.id] = { by: owner, at: stamp(r) };
    } else {
      next.push(local);
    }
  }
  const deletes: string[] = [];
  for (const r of remote.values()) {
    if (entries[r.id]?.deleted && entries[r.id].by === owner) {
      deletes.push(r.id);
      continue;
    }
    next.push(fromAccount(r));
    entries[r.id] = { by: owner, at: stamp(r) };
  }
  // A deletion the server already carried out has nothing left to send.
  for (const [id, e] of Object.entries(entries)) if (e.deleted && e.by === owner && !deletes.includes(id)) delete entries[id];
  next.sort((a, b) => b.updatedAt - a.updatedAt);
  persist();
  const before = currentDecks();
  if (next.length !== before.length || next.some((d, i) => d !== before[i])) replaceDecks(next);

  await store(owner, upload);
  for (const id of deletes) await remove(owner, id);
}

/** Splits decks into batches by count and by encoded size, keeping their order. */
function batches(list: CustomDeck[]): CustomDeck[][] {
  const out: CustomDeck[][] = [];
  const encoder = new TextEncoder();
  let batch: CustomDeck[] = [];
  let bytes = 0;
  for (const deck of list) {
    const size = encoder.encode(JSON.stringify(toAccount(deck))).length;
    if (batch.length && (batch.length === BATCH || bytes + size > BATCH_BYTES)) {
      out.push(batch);
      batch = [];
      bytes = 0;
    }
    batch.push(deck);
    bytes += size;
  }
  if (batch.length) out.push(batch);
  return out;
}

/**
 * Stores decks on the account a batch at a time. A batch the server refuses as invalid goes again one deck at a
 * time, so one bad deck holds back no other; that deck is not tried again until it changes.
 */
async function store(owner: string, list: CustomDeck[]) {
  const refused: string[] = [];
  for (const batch of batches(list)) {
    const result = await client.saveAccountDecks(batch.map(toAccount));
    if (client.deckOwner() !== owner || !result) return;
    if (result.accepted) {
      stored(owner, result.decks, batch);
    } else if (result.errorCode === "DECK_INVALID") {
      for (const deck of batch) {
        const one = batch.length > 1 ? await client.saveAccountDecks([toAccount(deck)]) : result;
        if (client.deckOwner() !== owner || !one) return;
        if (one.accepted) stored(owner, one.decks, [deck]);
        else {
          entries = read();
          entries[deck.id] = { by: owner, at: 0, rejected: true };
          refused.push(`“${deck.name}”${one.message ? `：${readable(one.message)}` : ""}`);
        }
      }
      persist();
    } else {
      // In a queue the account keeps its decks as they are; they go up at the next edit or sign-in.
      if (result.errorCode !== "DECK_LOCKED") client.toast(result.message || "卡组没能存到账号。");
      return;
    }
  }
  if (refused.length) client.toast(refused.length > 1 ? `有 ${refused.length} 套卡组没能存到账号，比如${refused[0]}` : `卡组${refused[0]}，没能存到账号。`);
}

// The server names the deck's fields as the API spells them (AccountDeckValidation).
const FIELDS: Record<string, string> = {
  legendCardNo: "传奇",
  championCardNo: "英雄",
  battlefields: "战场",
  runeDeck: "符文",
  mainDeck: "主牌",
  sideboard: "备牌",
  additionalLegendCardNos: "额外传奇",
};
const readable = (message: string) => message.replace(/\b(\w+) (?=中有|不能|至多|最多)/g, (all, field: string) => FIELDS[field] ?? all).replace(/。$/, "");

function stored(owner: string, all: AccountDeck[], sent: CustomDeck[]) {
  entries = read();
  const saved = new Map(all.map((d) => [d.id, d]));
  for (const deck of sent) {
    const now = currentDecks().find((d) => d.id === deck.id);
    // An edit made while the call was out stays marked, for the next push.
    const copy = saved.get(deck.id);
    entries[deck.id] = { by: owner, at: copy ? stamp(copy) : 0, dirty: Boolean(now && !sameContent(now, deck)) };
  }
  persist();
}

async function remove(owner: string, id: string) {
  const result = await client.deleteAccountDeck(id);
  if (result?.accepted && client.deckOwner() === owner) {
    entries = read();
    delete entries[id];
    persist();
  }
}

/**
 * Makes sure the account holds this deck as it is now, so it can be published: an edit still waiting goes up at
 * once. False when it cannot be there: no account, another account's deck, one the server refused, or the list
 * not read yet since sign-in.
 */
export async function storeNow(id: string): Promise<boolean> {
  const owner = client.deckOwner();
  const deck = currentDecks().find((d) => d.id === id);
  const e = entries[id];
  if (!owner || owner !== syncedOwner || !deck || (e && (e.by !== owner || e.rejected))) return false;
  if (e && !e.dirty && !timers.has(id)) return true;
  window.clearTimeout(timers.get(id));
  timers.delete(id);
  await store(owner, [deck]);
  const after = entries[id];
  return Boolean(after && after.by === owner && !after.rejected && !after.dirty);
}

async function push(id: string) {
  const owner = client.deckOwner();
  const deck = currentDecks().find((d) => d.id === id);
  if (!owner || owner !== syncedOwner || !deck || (entries[id] && entries[id].by !== owner)) return;
  await store(owner, [deck]);
}

watchDecks({
  saved(deck, before) {
    if (before && sameContent(before, deck)) return;
    const e = entries[deck.id];
    if (e) {
      e.dirty = true;
      e.rejected = false;
      persist();
    }
    window.clearTimeout(timers.get(deck.id));
    timers.set(
      deck.id,
      window.setTimeout(() => {
        timers.delete(deck.id);
        void push(deck.id);
      }, PUSH_DELAY_MS),
    );
  },
  deleted(id) {
    window.clearTimeout(timers.get(id));
    timers.delete(id);
    const e = entries[id];
    if (!e) return;
    // Remembered until the server confirms, so the next sign-in does not bring the deck back.
    entries[id] = { ...e, deleted: true, dirty: false };
    persist();
    const owner = client.deckOwner();
    if (owner && owner === syncedOwner && e.by === owner) void remove(owner, id);
  },
});

client.onSignedIn(() => void syncAccountDecks());
