/*
 * Whether a device keeps up with the effects. One late frame says nothing: a new board, a sound or another tab can cost
 * that. What counts is a whole second in which most of the time went into late frames.
 */

/** Milliseconds looked back on, and how many late frames there must be among them at least. */
const SPAN = 1000;
const FEW = 6;
/** One long halt counts as no more than this. */
const HALT = 250;

export class Pace {
  private gaps: number[] = [];
  private sum = 0;
  private limit: number;

  /** `usual` is the time from one frame to the next while nothing plays. Some screens show only 30 a second; what is slower than that is the device. */
  constructor(usual: number) {
    this.limit = Math.max(22, Math.min(usual, 34) * 1.5);
  }

  /** Takes the time since the last frame, in milliseconds. True once the device cannot keep up; it then counts afresh. */
  late(time: number) {
    const gap = Math.min(time, HALT);
    this.gaps.push(gap);
    this.sum += gap;
    while (this.gaps.length > FEW && this.sum - this.gaps[0] >= SPAN) this.sum -= this.gaps.shift()!;
    const late = this.gaps.filter((g) => g > this.limit);
    if (this.sum < SPAN || late.length < FEW || late.reduce((a, b) => a + b, 0) < this.sum * 0.6) return false;
    this.gaps = [];
    this.sum = 0;
    return true;
  }
}

/** The screen's own pace, out of a few frames in a row: some of them may have been late, so it is one of the shortest. */
export const usualGap = (gaps: number[]) => [...gaps].sort((a, b) => a - b)[Math.floor(gaps.length / 5)];
