/*
 * The order of a live watch's frames (#1272). Joining answers with a full frame; the server then pushes frames
 * numbered by `seq` for that watch. Only a higher seq is taken. A reset frame replaces the board and starts the
 * record again; an ordinary frame adds its events. A gap in the numbers means frames were lost: the watch asks for
 * the whole board again (SyncSpectator) and holds what arrives meanwhile, so nothing after the answer is lost.
 * Frames pushed before the join's answer are held the same way, then taken after it, and so is word that the watch
 * has ended: by the time the answer arrives the server may have stopped it already.
 * The record's lines are made from each frame as it is taken (`lines`), while that frame's board still names its cards.
 */

export type WatchMessage<F> = { roomId: string; watchId: string; seq: number; reset: boolean; frame: F };

export type Watch<F, E> = {
  watchId: string | null;
  seq: number;
  frame: F | null;
  /** `frame` replaced the board (a join, a sync, a rewind): it does not follow from the one before, even with the next number. */
  reset: boolean;
  /** The record's lines since the last reset, oldest first. */
  events: E[];
  /** Frames held until the join's or a sync's answer arrives. */
  held: WatchMessage<F>[];
  /** A sync is on its way: frames are held until it answers. */
  syncing: boolean;
  /** Watches that ended before the join's answer said which one is ours, with the server's reasons. */
  over: { watchId: string; reason: string }[];
};

/** The longest record a watch keeps; older lines drop off the top. */
export const WATCH_EVENTS = 600;

/** The most frames, each a whole board, held for an answer. With older ones dropped it leaves a gap, and the watch syncs once more. */
export const WATCH_HELD = 60;

export function startWatch<F, E>(): Watch<F, E> {
  return { watchId: null, seq: -1, frame: null, reset: true, events: [], held: [], syncing: false, over: [] };
}

/** The server ended a watch: with ours not known yet it is kept, and `endOf` finds it once the join's answer names it. */
export const endedEarly = <F, E>(watch: Watch<F, E>, watchId: string, reason: string): Watch<F, E> => ({ ...watch, over: [...watch.over, { watchId, reason }] });
export const endOf = <F, E>(watch: Watch<F, E>, watchId: string) => watch.over.find((o) => o.watchId === watchId)?.reason;

/**
 * Takes one message: a join's or a sync's answer (`answer`), or a pushed frame. Returns the watch after it and
 * whether a sync should be asked for now.
 */
export function takeFrame<F, E>(
  watch: Watch<F, E>,
  message: WatchMessage<F>,
  lines: (frame: F) => E[],
  answer = false,
): { watch: Watch<F, E>; sync: boolean } {
  if (answer) {
    // A sync's answer older than the board already shown is dropped; a join's answer always starts the watch.
    if (watch.watchId === message.watchId && message.seq <= watch.seq) return release({ ...watch, syncing: false }, lines);
    return release({ ...watch, watchId: message.watchId, seq: message.seq, frame: message.frame, reset: true, events: lines(message.frame), syncing: false }, lines);
  }
  if (watch.watchId === null || watch.syncing) return { watch: { ...watch, held: [...watch.held, message].slice(-WATCH_HELD) }, sync: false };
  return apply(watch, message, lines);
}

function apply<F, E>(watch: Watch<F, E>, message: WatchMessage<F>, lines: (frame: F) => E[]): { watch: Watch<F, E>; sync: boolean } {
  if (message.watchId !== watch.watchId || message.seq <= watch.seq) return { watch, sync: false };
  if (message.reset) return { watch: { ...watch, seq: message.seq, frame: message.frame, reset: true, events: lines(message.frame) }, sync: false };
  if (message.seq !== watch.seq + 1) return { watch: { ...watch, syncing: true, held: [message] }, sync: true };
  const events = [...watch.events, ...lines(message.frame)];
  return { watch: { ...watch, seq: message.seq, frame: message.frame, reset: false, events: events.slice(-WATCH_EVENTS) }, sync: false };
}

/** After an answer, the held frames are taken in order; one may start another sync. */
function release<F, E>(watch: Watch<F, E>, lines: (frame: F) => E[]): { watch: Watch<F, E>; sync: boolean } {
  const held = [...watch.held].sort((a, b) => a.seq - b.seq);
  let next: Watch<F, E> = { ...watch, held: [] };
  for (let i = 0; i < held.length; i++) {
    const step = apply(next, held[i], lines);
    next = step.watch;
    if (step.sync) return { watch: { ...next, held: [...next.held, ...held.slice(i + 1)] }, sync: true };
  }
  return { watch: next, sync: false };
}
