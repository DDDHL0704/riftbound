import { useEffect, useSyncExternalStore } from "react";
import { nameBook, sameName, type NameEntry } from "../game/names";
import { client } from "../net/client";

const base = () => client.state.server.replace(/\/$/, "");

const book = nameBook(async (handles) => {
  const query = new URLSearchParams();
  for (const h of handles) query.append("handles", h);
  const response = await fetch(`${base()}/player-names?${query}`);
  if (!response.ok) throw new Error(`player-names ${response.status}`);
  return (await response.json()) as NameEntry[];
});

// Names belong to one server; a reconnect to the same one asks for every shown name again.
let bookServer = "";
client.onSignedIn(() => {
  if (client.state.server === bookServer) return book.stale();
  bookServer = client.state.server;
  book.forget();
});

/** Records names a payload already carries (the profile, and the friends, online and ladder lists). */
export const noteNames = (entries: NameEntry[]) => book.note(entries);

/** The name to show for a handle: the nickname, or the handle until it is known. Empty stays empty. */
export function useDisplayName(handle: string | null | undefined) {
  useSyncExternalStore(book.subscribe, book.version);
  // Every render checks: a name gone stale while shown is asked for again.
  useEffect(() => {
    if (handle) book.want(handle);
  });
  return handle ? book.nameOf(handle) : (handle ?? "");
}

/** A player's name as shown anywhere: the nickname, with the handle on hover when it differs. */
export function Name({ handle, className }: { handle: string; className?: string }) {
  const name = useDisplayName(handle);
  return (
    <span className={className} title={sameName(name, handle) ? undefined : handle}>
      {name}
    </span>
  );
}
