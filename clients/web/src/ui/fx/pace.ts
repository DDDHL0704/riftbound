/*
 * Whether a device keeps up with the effects. One late frame says nothing: a sound or another tab can cost that. What
 * counts is a whole second in which most of the time went into late frames. Those in which the table itself changed are
 * left out: a weak phone is late then without any effects, and that is where most frames of a small unit's light may be.
 */

/** Milliseconds looked back on, and how many late frames there must be among them at least. */
const SPAN = 1000;
const FEW = 6;
/** One long halt counts as no more than this. */
const HALT = 250;
/** Frames only come while something plays. After so long a time with nothing, those before it say nothing any more. */
const IDLE = 3000;

export class Pace {
  /** `idle`: for how long nothing had played by then, all in all. */
  private frames: { gap: number; idle: number }[] = [];
  private sum = 0;
  private idle = 0;
  private last = 0;
  private changed = 0;
  private limit: number;

  /** `usual` is the time from one frame to the next while nothing plays. Some screens show only 30 a second; what is slower than that is the device. */
  constructor(usual: number) {
    this.limit = Math.max(22, Math.min(usual, 34) * 1.5);
  }

  /** The table has changed, at that time. */
  table(at: number) {
    this.changed = at;
  }

  /** Takes the time since the last frame, and what time it is, in milliseconds. True once the device cannot keep up; it then counts afresh. */
  late(time: number, at: number) {
    const gap = Math.min(time, HALT);
    if (this.last) this.idle += Math.max(0, at - time - this.last);
    this.last = at;
    if (at - time < this.changed) return false;
    this.frames.push({ gap, idle: this.idle });
    this.sum += gap;
    while (this.idle - this.frames[0].idle > IDLE || (this.frames.length > FEW && this.sum - this.frames[0].gap >= SPAN)) this.sum -= this.frames.shift()!.gap;
    const late = this.frames.filter((f) => f.gap > this.limit);
    if (this.sum < SPAN || late.length < FEW || late.reduce((sum, f) => sum + f.gap, 0) < this.sum * 0.6) return false;
    this.frames = [];
    this.sum = 0;
    return true;
  }
}

/** The screen's own pace, out of a few frames in a row: some of them may have been late, so it is one of the shortest. */
export const usualGap = (gaps: number[]) => [...gaps].sort((a, b) => a - b)[Math.floor(gaps.length / 5)];
