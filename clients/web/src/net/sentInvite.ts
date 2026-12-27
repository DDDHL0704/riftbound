import type { OutgoingInvite } from "./client";

/**
 * The invitation a tab has out: the one its screen waits on, and the last one it sent. The screen lets go of one that
 * is taken back, or left with the result screen, but only the server says how it ended: the other player may have
 * accepted just before, and then a room is already open for the two of them. An account has one invitation out at a
 * time, so the last one is enough.
 */
export type SentInvite = { waiting: OutgoingInvite | null; last: OutgoingInvite | null };

export const inviteOut = (invite: OutgoingInvite): SentInvite => ({ waiting: invite, last: invite });

/** The player asked for it back: it stays on screen until the server has answered, and is not asked for twice. */
export const takingBack = (now: SentInvite): SentInvite => ({ ...now, waiting: now.waiting && { ...now.waiting, takingBack: true } });

/** The server has answered that, whatever it said; without an answer (`answered` false) the player can ask again. */
export const takenBack = (now: SentInvite, inviteId: string, answered: boolean): SentInvite =>
  now.waiting?.inviteId === inviteId ? { ...now, waiting: answered ? null : { ...now.waiting, takingBack: false } } : now;

/**
 * An invitation ended. `mine` is the one this tab sent, told once; `waited` says whether the player was still waiting
 * for it: once let go of, only a yes is news. Null for an invitation of another tab, or to this player.
 */
export function inviteOver(now: SentInvite, inviteId: string): { now: SentInvite; mine: OutgoingInvite | null; waited: boolean } {
  if (now.last?.inviteId !== inviteId) return { now, mine: null, waited: false };
  const shown = now.waiting?.inviteId === inviteId;
  return { now: { waiting: shown ? null : now.waiting, last: null }, mine: now.last, waited: shown && !now.waiting?.takingBack };
}
