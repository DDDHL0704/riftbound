import type { OutgoingInvite } from "./client";

/**
 * The invitation a tab has out: the one its screen waits on, and the last one it sent. The screen lets go of one that
 * is taken back, or left with the result screen, but only the server says how it ended: the other player may have
 * accepted just before, and then a room is already open for the two of them. An account has one invitation out at a
 * time, so the last one is enough.
 */
export type SentInvite = { waiting: OutgoingInvite | null; last: OutgoingInvite | null };

export const inviteOut = (invite: OutgoingInvite): SentInvite => ({ waiting: invite, last: invite });

/** The player asks for it back: it stays on screen until the server says it has ended, and is not asked for twice at once. */
export const takingBack = (now: SentInvite): SentInvite => ({ ...now, waiting: now.waiting && { ...now.waiting, takingBack: true, unwanted: true } });

/**
 * The server has not ended it, because the other player's yes is being carried out or the call was cut off: it is
 * still out, and the player can ask again.
 */
export const stillOut = (now: SentInvite, inviteId: string): SentInvite =>
  now.waiting?.inviteId === inviteId ? { ...now, waiting: { ...now.waiting, takingBack: false } } : now;

/** Its time is up and nothing has come, lost with a dropped connection perhaps: the screen lets go, and a late yes still counts. */
export const lapsed = (now: SentInvite, inviteId: string): SentInvite => (now.waiting?.inviteId === inviteId ? { ...now, waiting: null } : now);

/**
 * An invitation ended. `mine` is the one this tab sent, told once; `waited` says whether the player was still waiting
 * for it: once asked for back or let go of, only a yes is news. Null for an invitation of another tab, or to this player.
 */
export function inviteOver(now: SentInvite, inviteId: string): { now: SentInvite; mine: OutgoingInvite | null; waited: boolean } {
  if (now.last?.inviteId !== inviteId) return { now, mine: null, waited: false };
  const shown = now.waiting?.inviteId === inviteId;
  return { now: { waiting: shown ? null : now.waiting, last: null }, mine: now.last, waited: shown && !now.waiting?.unwanted };
}

/**
 * Whether a yes takes this page to its table: from the lobby and from the result screen the rematch was asked from,
 * never out of another room. The lobby's other pages count as the lobby, as they do for the server, and lose nothing by
 * it; so does a match watched while waiting, but not one watched after the player gave the invitation up.
 */
export const goesIn = (mine: OutgoingInvite, waited: boolean, at: { phase: string; roomId: string; watching: unknown }) =>
  at.phase === "room" ? mine.rematch === at.roomId : waited || !at.watching;
