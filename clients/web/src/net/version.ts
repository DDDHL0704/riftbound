import { useSyncExternalStore } from "react";

/**
 * Notices when the server has a newer build of the page than the one this tab is running.
 *
 * A deploy restarts the server, so an open tab reconnects but keeps running the bundle it loaded until the
 * player reloads. The built page names its entry script by content hash, so a served page that names another
 * entry is a newer build. The dev server's page has no hashed entry, so nothing is checked there.
 */
const ENTRY = /<script[^>]*\ssrc="([^"]*\/assets\/index-[^"]+\.js)"/;

const loaded = document.querySelector<HTMLScriptElement>('script[type="module"][src*="/assets/index-"]')?.getAttribute("src") ?? null;
let newer = false;
const listeners = new Set<() => void>();

/** Called after each (re)connect: the server that just came up may be serving a new build. */
export async function checkForUpdate() {
  if (!loaded || newer) return;
  try {
    const page = await fetch(import.meta.env.BASE_URL, { cache: "no-store" });
    if (!page.ok) return;
    const served = (await page.text()).match(ENTRY)?.[1];
    if (!served || served === loaded) return;
    newer = true;
    listeners.forEach((l) => l());
  } catch {
    // Unreachable for now; the next reconnect checks again.
  }
}

export function useUpdateReady() {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => newer,
  );
}
