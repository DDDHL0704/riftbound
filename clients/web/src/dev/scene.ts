import type { GameEvent, Prompt, Snapshot } from "../game/types";
import type { EventBatch } from "../net/client";

/*
 * What the effects preview plays. Boards and events are what a local server sent one of two players, from positions laid
 * out for it; only the names are made neutral, and what the player could do next is left out. Record them anew rather
 * than write into them. The first board is there as a whole, of the others what has changed: "-" lists what is gone.
 */

export const ME = "你";
type Board = { snapshot: Snapshot; prompt: Prompt };
export type Step = Board & { at: number; events: GameEvent[] };
type Tree = { [key: string]: unknown };
type Recorded = [Step, ...{ at: number; events: GameEvent[]; change: Tree }[]];

const isTree = (v: unknown): v is Tree => typeof v === "object" && v !== null && !Array.isArray(v);
function merge(was: unknown, change: unknown): unknown {
  if (!isTree(was) || !isTree(change)) return change;
  const { "-": gone = [], ...rest } = change;
  const now = { ...was };
  for (const key of gone as string[]) delete now[key];
  for (const [key, value] of Object.entries(rest)) now[key] = merge(now[key], value);
  return now;
}

/** First the table comes to rest. */
const REST = 1300;
/** Every step with its whole board, and when the server sends it, in milliseconds. */
function unpack([start, ...steps]: Recorded): Step[] {
  let board: Board = { snapshot: start.snapshot, prompt: start.prompt };
  return [start, ...steps.map(({ at, events, change }) => ({ at: at + REST, events, ...(board = merge(board, change) as Board) }))];
}

const files = import.meta.glob<Recorded>("./recorded/*.json", { eager: true, import: "default" });
const play = (name: string) => unpack(files[`./recorded/${name}.json`]);
export const PLAYS: Record<string, { name: string; steps: Step[] }> = {
  red: { name: "红", steps: play("red") },
  green: { name: "绿", steps: play("green") },
  blue: { name: "蓝", steps: play("blue") },
  orange: { name: "橙", steps: play("orange") },
  purple: { name: "紫", steps: play("purple") },
  yellow: { name: "黄", steps: play("yellow") },
  battle: { name: "战斗", steps: play("battle") },
  clash: { name: "交锋", steps: play("clash") },
  stopped: { name: "没打动", steps: play("stopped") },
  leaves: { name: "守军离场", steps: play("leaves") },
  conquer: { name: "征服", steps: play("conquer") },
  legend: { name: "传奇", steps: play("legend") },
  gear: { name: "装备", steps: play("gear") },
  small: { name: "登场", steps: play("small") },
  theirs: { name: "对手登场", steps: play("theirs") },
  enter: { name: "登场技能", steps: play("enter") },
  use: { name: "发动技能", steps: play("use") },
  last: { name: "绝念", steps: play("last") },
};
/** How long the whole of one takes to be seen. */
export const lengthOf = (steps: Step[]) => steps[steps.length - 1].at + 4700;

export const batch = (seq: number, events: GameEvent[]): EventBatch => ({ seq, events });
