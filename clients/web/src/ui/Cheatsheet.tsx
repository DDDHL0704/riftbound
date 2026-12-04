import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { pressed, SHORTCUTS, type Shortcut } from "./table/shortcuts";

/*
 * The cheat sheet: for players who know the game, every region's mouse use and keys at once. The table dims, each
 * region is outlined where it actually is and its note sits beside it. "?" (or the rail's help button) opens it;
 * "?", Esc or a click anywhere closes it. First-time players get the step-by-step tour instead (Guide.tsx).
 */

type Box = { left: number; top: number; width: number; height: number };
/** A side of the region (`in`: inside its top edge), and where along that side: its start, middle or end. */
type Place = `${"above" | "below" | "left" | "right" | "in"} ${"start" | "center" | "end"}`;
type Spot = {
  /** The region: every match of the first selector found on screen, merged into one box; none found, no note. */
  at: string[];
  /** The note stays inside this: a board region's note on the board, the rail's in the rail. */
  within: ".board" | ".rail";
  /** Where the note may sit, best first; the first that stays on screen and clear of the other notes and regions wins. */
  places: Place[];
  say: ReactNode;
};

const K = ({ s }: { s: Shortcut }) => <kbd>{s.label}</kbd>;

const SPOTS: Spot[] = [
  { at: [".side--opp .piles"], within: ".board", places: ["above end", "left center", "below end"], say: "点废牌或放逐，查看对手公开的牌" },
  {
    at: [".fields .field"],
    within: ".board",
    places: ["in start"],
    say: (
      <>
        把单位拖到战场移动，拖回基地撤回；<K s={SHORTCUTS.ping} /> 标记给对手看
      </>
    ),
  },
  { at: [".side--me .heroes"], within: ".board", places: ["above start", "below start"], say: "点传奇、英雄旁的按钮发动技能" },
  { at: [".side--me .base"], within: ".board", places: ["in center", "above center"], say: "点单位选择操作，或直接拖动" },
  {
    at: [".side--me .runezone"],
    within: ".board",
    places: ["above end", "above center", "below center", "in center"],
    say: (
      <>
        点符文横置或回收，<K s={SHORTCUTS.tapAll} /> 全部横置
      </>
    ),
  },
  { at: [".side--me .piles"], within: ".board", places: ["below end", "above end", "left end"], say: "点牌库看卡组，点废牌、放逐查看" },
  { at: [".hand .hand__card"], within: ".board", places: ["left center", "right center", "above center"], say: "拖到桌面打出，或点一下选择操作" },
  {
    at: [".dock"],
    within: ".board",
    places: ["above end", "left center", "left end"],
    say: (
      <>
        <K s={SHORTCUTS.pass} /> 让过或结束回合
      </>
    ),
  },
  {
    // Before anything is played the gutter's top is empty; the note then sits by the dock.
    at: [".lastplayed__card, .chainchip", ".dock"],
    within: ".board",
    places: ["left start", "below center", "above end", "left center"],
    say: (
      <>
        <K s={SHORTCUTS.plays} /> 看本局出牌，<K s={SHORTCUTS.chain} /> 展开结算链
      </>
    ),
  },
  {
    at: [".rail__head"],
    within: ".rail",
    places: ["below center"],
    say: (
      <>
        <K s={SHORTCUTS.confirm} /> 确认，<K s={SHORTCUTS.back} /> 撤回，<K s={SHORTCUTS.cancel} /> 取消，<K s={SHORTCUTS.search} /> 查牌
      </>
    ),
  },
  {
    at: [".chatbox"],
    within: ".rail",
    places: ["above center"],
    say: (
      <>
        <K s={SHORTCUTS.confirm} /> 写弹幕，<K s={SHORTCUTS.phrases} /> 发常用语
      </>
    ),
  },
];

function measure(selectors: string[]): Box | null {
  for (const selector of selectors) {
    const rects = [...document.querySelectorAll(selector)].map((el) => el.getBoundingClientRect()).filter((r) => r.width > 0 && r.height > 0);
    if (!rects.length) continue;
    const left = Math.min(...rects.map((r) => r.left));
    const top = Math.min(...rects.map((r) => r.top));
    return { left, top, width: Math.max(...rects.map((r) => r.right)) - left, height: Math.max(...rects.map((r) => r.bottom)) - top };
  }
  return null;
}

const GAP = 8;
const EDGE = 8;
const clamp = (v: number, lo: number, hi: number) => Math.max(lo, Math.min(v, hi));
/** How much of `a` lies on `b` (with a few pixels of air around `b`). */
const cover = (a: Box, b: Box, air = 0) =>
  Math.max(0, Math.min(a.left + a.width, b.left + b.width + air) - Math.max(a.left, b.left - air)) *
  Math.max(0, Math.min(a.top + a.height, b.top + b.height + air) - Math.max(a.top, b.top - air));

/** The note at one place against its region, before it is kept on screen. */
function at(place: Place, b: Box, w: number, h: number): Box {
  const [side, align] = place.split(" ");
  const along = (start: number, size: number, own: number) => (align === "end" ? start + size - own : align === "start" ? start : start + (size - own) / 2);
  if (side === "left" || side === "right") return { left: side === "left" ? b.left - w - GAP : b.left + b.width + GAP, top: along(b.top, b.height, h), width: w, height: h };
  const inset = side === "in" ? GAP : 0;
  const top = side === "above" ? b.top - h - GAP : side === "below" ? b.top + b.height + GAP : b.top + GAP;
  return { left: along(b.left + inset, b.width - 2 * inset, w), top, width: w, height: h };
}

/**
 * Each note takes the first of its places that costs least: covering another note costs most, then pushing it back
 * on screen, then covering another region. Anything still touching an earlier note steps away from it.
 */
function layout(regions: { spot: Spot; box: Box }[], sizes: { w: number; h: number }[]): Box[] {
  const placed: Box[] = [];
  regions.forEach(({ spot, box }, i) => {
    const others = regions.filter((_, j) => j !== i).map((r) => r.box);
    const room = measure([spot.within]) ?? { left: 0, top: 0, width: innerWidth, height: innerHeight };
    const keep = (n: Box) => ({
      ...n,
      left: clamp(n.left, room.left + EDGE, room.left + room.width - n.width - EDGE),
      top: clamp(n.top, Math.max(room.top, 0) + EDGE, Math.min(room.top + room.height, innerHeight) - n.height - EDGE),
    });
    let best: { note: Box; cost: number } | null = null;
    for (const place of spot.places) {
      const raw = at(place, box, sizes[i].w, sizes[i].h);
      const note = keep(raw);
      const cost =
        placed.reduce((sum, p) => sum + cover(note, p, 4), 0) * 100 +
        (Math.abs(note.left - raw.left) + Math.abs(note.top - raw.top)) * note.height * 2 +
        others.reduce((sum, o) => sum + cover(note, o), 0);
      if (!best || cost < best.cost) best = { note, cost };
    }
    const note = best!.note;
    const up = note.top + note.height / 2 < box.top + box.height / 2;
    for (let tries = 0; tries < 12; tries++) {
      const hit = placed.find((p) => cover(note, p, 4) > 0);
      if (!hit) break;
      Object.assign(note, keep({ ...note, top: up ? hit.top - note.height - 6 : hit.top + hit.height + 6 }));
    }
    placed.push(note);
  });
  return placed;
}

export function Cheatsheet({ onClose }: { onClose: () => void }) {
  const [regions, setRegions] = useState<{ spot: Spot; box: Box }[]>([]);
  const [notes, setNotes] = useState<Box[] | null>(null);
  const refs = useRef<(HTMLParagraphElement | null)[]>([]);
  const close = useRef(onClose);
  close.current = onClose;

  useLayoutEffect(() => {
    const look = () => {
      setNotes(null);
      setRegions(SPOTS.map((spot) => ({ spot, box: measure(spot.at) })).filter((r): r is { spot: Spot; box: Box } => r.box !== null));
    };
    look();
    window.addEventListener("resize", look);
    return () => window.removeEventListener("resize", look);
  }, []);

  // The notes are first drawn unplaced, to learn their size; then each is set beside its region.
  useLayoutEffect(() => {
    if (notes || !regions.length) return;
    setNotes(layout(regions, refs.current.slice(0, regions.length).map((el) => ({ w: el?.offsetWidth ?? 0, h: el?.offsetHeight ?? 0 }))));
  }, [regions, notes]);

  // While open, the keys belong to the sheet: "?" and Esc close it, and nothing reaches the table's hotkeys.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.metaKey || e.ctrlKey || e.altKey) return;
      e.stopPropagation();
      if (pressed(e, SHORTCUTS.help) || pressed(e, SHORTCUTS.cancel)) {
        e.preventDefault();
        close.current();
      } else if (pressed(e, SHORTCUTS.pass)) e.preventDefault();
    };
    window.addEventListener("keydown", onKey, true);
    return () => window.removeEventListener("keydown", onKey, true);
  }, []);

  return createPortal(
    <div
      className="cheatsheet"
      role="dialog"
      aria-label="操作速查"
      onClick={(e) => {
        e.stopPropagation();
        onClose();
      }}
    >
      {regions.map(({ box }, i) => (
        <div key={`r${i}`} className="cheatsheet__region" style={{ left: box.left - 3, top: box.top - 3, width: box.width + 6, height: box.height + 6 }} />
      ))}
      {regions.map(({ spot }, i) => (
        <p
          key={`n${i}`}
          ref={(el) => {
            refs.current[i] = el;
          }}
          className="cheatsheet__note"
          style={notes?.[i] ? { left: notes[i].left, top: notes[i].top } : { visibility: "hidden" }}
        >
          {spot.say}
        </p>
      ))}
    </div>,
    document.body,
  );
}
