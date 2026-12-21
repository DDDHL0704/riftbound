/*
 * Players' nicknames (#1259). Logins, friends, records and the ladder keep using the handle; every place that shows
 * a name shows the nickname instead. The book below holds them by handle, shared by the whole page: names come from
 * GET /player-names in batches and from any payload that already carries them (the profile, later the friends,
 * online and ladder lists). A name older than 30 seconds is asked for again the next time it is shown; there is no
 * push when someone renames.
 */

export type NameEntry = { handle: string; displayName: string };
export type NameLookup = (handles: string[]) => Promise<NameEntry[]>;

export const NAME_TTL_MS = 30_000;
/** GET /player-names refuses the whole batch past 100 different handles. */
export const NAME_BATCH = 100;
export const NAME_MAX = 16;

const keyOf = (handle: string) => handle.trim().toLowerCase();

/** Two names that differ only in case or outer spaces are the same name, so the handle need not show beside it. */
export const sameName = (a: string, b: string) => keyOf(a) === keyOf(b);

const graphemes = typeof Intl !== "undefined" && "Segmenter" in Intl ? new Intl.Segmenter("zh", { granularity: "grapheme" }) : null;

/** Characters as the server counts them for the 1–16 rule: visible characters, after the outer spaces go. */
export function nameLength(text: string) {
  const trimmed = text.trim();
  return graphemes ? [...graphemes.segment(trimmed)].length : [...trimmed].length;
}

export function nameBook(lookup: NameLookup, now = () => Date.now()) {
  // null: the server knows no nickname for this handle, so the handle itself is shown.
  const known = new Map<string, { name: string | null; at: number }>();
  const wanted = new Set<string>();
  const asking = new Set<string>();
  const listeners = new Set<() => void>();
  let version = 0;
  let timer: ReturnType<typeof setTimeout> | null = null;

  const changed = () => {
    version++;
    listeners.forEach((l) => l());
  };

  function note(entries: NameEntry[]) {
    const at = now();
    for (const e of entries) if (e?.handle) known.set(keyOf(e.handle), { name: e.displayName || null, at });
    if (entries.length) changed();
  }

  /** The name to show for this handle: its nickname once known, the handle until then. */
  function nameOf(handle: string) {
    return known.get(keyOf(handle))?.name ?? handle;
  }

  /** Asks for this handle's name with the next batch unless a fresh one is held or already on its way. */
  function want(handle: string) {
    const key = keyOf(handle);
    if (!key || asking.has(key)) return;
    const held = known.get(key);
    if (held && now() - held.at < NAME_TTL_MS) return;
    wanted.add(key);
    // Everything asked for in the same render goes in one request.
    timer ??= setTimeout(() => void flush(), 0);
  }

  async function flush() {
    timer = null;
    const all = [...wanted];
    wanted.clear();
    for (let i = 0; i < all.length; i += NAME_BATCH) {
      const batch = all.slice(i, i + NAME_BATCH);
      batch.forEach((k) => asking.add(k));
      try {
        const found = await lookup(batch);
        // A handle the answer leaves out is held as itself, so it is not asked for again on every render.
        const at = now();
        for (const k of batch) if (!found.some((e) => keyOf(e.handle) === k)) known.set(k, { name: null, at });
        note(found);
      } catch {
        // Unread names keep showing as handles; the next render asks again.
      } finally {
        batch.forEach((k) => asking.delete(k));
      }
    }
  }

  return {
    note,
    nameOf,
    want,
    flush,
    /** After a reconnect every name is asked for again as it is shown. */
    stale() {
      for (const e of known.values()) e.at = -Infinity;
      changed();
    },
    /** Another server or account: nothing held belongs to it. */
    forget() {
      known.clear();
      changed();
    },
    subscribe(listener: () => void) {
      listeners.add(listener);
      return () => void listeners.delete(listener);
    },
    version: () => version,
  };
}
