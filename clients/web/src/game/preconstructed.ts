import type { PreconstructedDeck } from "./types";

// One read per server address, shared by the lobby, the room setup and the computer opponent: the list does not
// change while the page is open, and starting a practice match should not wait on a second copy of it (AUD-071).
const fetched = new Map<string, Promise<PreconstructedDeck[]>>();

/** The server's preconstructed decks. A failed read is not cached, so the next call tries again. */
export function loadPreconstructed(server: string): Promise<PreconstructedDeck[]> {
  const url = `${server.replace(/\/$/, "")}/decks/preconstructed`;
  let list = fetched.get(url);
  if (!list) {
    list = fetch(url).then((r) => (r.ok ? (r.json() as Promise<PreconstructedDeck[]>) : Promise.reject(new Error(String(r.status)))));
    list.catch(() => fetched.delete(url));
    fetched.set(url, list);
  }
  return list;
}
