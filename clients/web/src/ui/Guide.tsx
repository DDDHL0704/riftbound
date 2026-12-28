import { Fragment, useEffect, useLayoutEffect, useRef, useState } from "react";
import { BATTLE_FX, MOTION_SPEEDS, setBattleFx, setMotionSpeed, useBattleFx, useMotionSpeed, type BattleFx, type MotionSpeed } from "../game/motion";
import { setTurnChime, useTurnChime } from "../game/prefs";
import { cue, setAmbienceEnabled, setSoundEnabled, setSoundVolume, useAmbienceEnabled, useSoundEnabled, useSoundVolume } from "../game/sound";
import { setAutoPass, setEndTurnCheck, useAutoPassPreference, useEndTurnCheckPreference } from "./table/hooks";
import { measure } from "./Cheatsheet";
import { SHORTCUTS, useShortcutLayer } from "./table/shortcuts";
import { TableLook } from "./TableLook";
import { useDialogFocus } from "./useDialogFocus";
import { Seg } from "./Pickers";

// A first-visit tour of the table: each region is outlined where it actually is on screen, with a
// short note on what it is for. It opens by itself once per browser and from the settings panel; players who
// already know the table use the cheat sheet ("?", Cheatsheet.tsx) instead.

const STEPS: { sel: string; more?: string; title: string; text: string }[] = [
  { sel: ".spine", title: "计分轨", text: "上方是对手、下方是你的分数，先到 8 分获胜。征服或据守战场都能得分。" },
  { sel: ".side--opp", title: "对手区域", text: "对手的传奇与英雄、基地、符文和牌堆。点「废牌」「放逐」可以查看公开的牌。" },
  { sel: ".fields", title: "战场", text: "双方争夺的战场。把单位移动过去即可争夺；你控制的战场每回合可以据守得分。" },
  // On a phone the buttons are in the hand's row (HeroActsRow); elsewhere there is no such row.
  { sel: ".side--me", more: ".hand-row__acts", title: "你的区域", text: "传奇与英雄的技能按钮在旁边；基地放打出的单位；点符文横置得法力，或回收得符能。" },
  { sel: ".hand", title: "手牌", text: "把牌拖到桌面上打出，或点一下选择操作。发光的牌现在就能打出，带浅金边的会自动横置符文付费。" },
  { sel: ".dock", title: "行动按钮", text: `让过、结束回合（${SHORTCUTS.pass.label}），以及一键横置全部符文（${SHORTCUTS.tapAll.label}）。没有可响应的牌时会自动让过，可在设置里关掉。` },
  { sel: ".rail", title: "提示与记录", text: `顶部说明现在该做什么，中间是结算链（上方先结算），下方是对局记录和聊天。以后按 ${SHORTCUTS.help.label} 可以一眼查看所有操作。` },
];

const SEEN_KEY = "riftbound.web.guideSeen";

/** The tour (and the first-time tips) open again at the next table, for a new player starting their first game. */
export function resetGuide() {
  try {
    localStorage.removeItem(SEEN_KEY);
    localStorage.removeItem(TIPS_KEY);
  } catch {
    /* storage off: the tour shows anyway */
  }
}

export function guideSeen() {
  try {
    return localStorage.getItem(SEEN_KEY) === "1";
  } catch {
    return true;
  }
}

// After the tour, a note at the moment a new player first meets something the tour could only name: the first
// response window, the first cost paid by recycling runes. Each shows once per browser.
const TIPS_KEY = "riftbound.web.tipsSeen";
export type Tip = "respond" | "recycle";

function tipsSeen(): string[] {
  try {
    const seen = JSON.parse(localStorage.getItem(TIPS_KEY) ?? "[]");
    return Array.isArray(seen) ? seen : [];
  } catch {
    return [];
  }
}

function markTip(tip: Tip) {
  try {
    localStorage.setItem(TIPS_KEY, JSON.stringify([...new Set([...tipsSeen(), tip])]));
  } catch {
    /* shown again next time */
  }
}

/** Whether to show `tip` now, and how to put it away. It counts as seen once put away or once the moment passes. */
export function useFirstTip(tip: Tip, active: boolean): [boolean, () => void] {
  const [showing, setShowing] = useState(false);
  useEffect(() => {
    if (active && !showing && guideSeen() && !tipsSeen().includes(tip)) setShowing(true);
    if (!active && showing) {
      markTip(tip);
      setShowing(false);
    }
  }, [active, showing, tip]);
  const dismiss = () => {
    markTip(tip);
    setShowing(false);
  };
  return [showing && active, dismiss];
}

export function Coach({ text, onClose }: { text: string; onClose: () => void }) {
  return (
    <div className="coach" role="note">
      <p>{text}</p>
      <button className="btn btn--small" onClick={onClose}>
        知道了
      </button>
    </div>
  );
}

type Spot = { left: number; top: number };

/**
 * Where a note of `w` × `h` goes beside the outlined region: below it, above it, to its right or to its left,
 * kept on screen, at the first of those that leaves the region and its outline uncovered. The score track and
 * the rail run the full height of the table, so their note goes beside them (AUD-007). Where every side covers
 * something (a small screen), the side covering least.
 */
function placeNote(box: DOMRect, w: number, h: number): Spot {
  const margin = 12;
  const gap = 14;
  const x = (left: number) => Math.max(margin, Math.min(left, window.innerWidth - w - margin));
  const y = (top: number) => Math.max(margin, Math.min(top, window.innerHeight - h - margin));
  const middleX = box.left + box.width / 2 - w / 2;
  const middleY = box.top + box.height / 2 - h / 2;
  const spots: Spot[] = [
    { left: x(middleX), top: y(box.bottom + gap) },
    { left: x(middleX), top: y(box.top - gap - h) },
    { left: x(box.right + gap), top: y(middleY) },
    { left: x(box.left - gap - w), top: y(middleY) },
  ];
  // The outline is drawn 6px outside the region.
  const covered = (s: Spot) =>
    Math.max(0, Math.min(s.left + w, box.right + 8) - Math.max(s.left, box.left - 8)) *
    Math.max(0, Math.min(s.top + h, box.bottom + 8) - Math.max(s.top, box.top - 8));
  return spots.find((s) => covered(s) === 0) ?? spots.reduce((best, s) => (covered(s) < covered(best) ? s : best));
}

export function TableGuide({ onClose }: { onClose: () => void }) {
  const [step, setStep] = useState(0);
  const [box, setBox] = useState<DOMRect | null>(null);
  const [spot, setSpot] = useState<Spot>({ left: 12, top: 12 });
  const note = useRef<HTMLDivElement>(null);
  const current = STEPS[step];

  useLayoutEffect(() => {
    const look = () => {
      const at = measure([current.more ? `${current.sel}, ${current.more}` : current.sel]);
      setBox(at && new DOMRect(at.left, at.top, at.width, at.height));
    };
    // On a short screen the table scrolls, and the region may be out of view.
    for (const sel of [current.sel, current.more]) if (sel) document.querySelector(sel)?.scrollIntoView({ block: "nearest", inline: "nearest" });
    look();
    // Regions can still be settling (cards animating in); look again once they have.
    const later = setTimeout(look, 400);
    window.addEventListener("resize", look);
    return () => {
      clearTimeout(later);
      window.removeEventListener("resize", look);
    };
  }, [current]);

  const close = () => {
    try {
      localStorage.setItem(SEEN_KEY, "1");
    } catch {
      /* shown again next time */
    }
    onClose();
  };
  useShortcutLayer(true, close);
  const last = step === STEPS.length - 1;
  // Placed from the note's own size, which changes with each step's text; measured before it is painted.
  useLayoutEffect(() => {
    const el = note.current;
    if (!el) return;
    const next = box ? placeNote(box, el.offsetWidth, el.offsetHeight) : { left: 12, top: 12 };
    setSpot((s) => (s.left === next.left && s.top === next.top ? s : next));
  }, [box, step]);

  return (
    <div className="guide" role="dialog" aria-label="桌面导览" onClick={(e) => e.stopPropagation()}>
      {box && <div className="guide__hole" style={{ left: box.left - 6, top: box.top - 6, width: box.width + 12, height: box.height + 12 }} />}
      <div className="guide__note" ref={note} style={spot}>
        <p className="guide__step">
          {step + 1} / {STEPS.length}
        </p>
        <h3>{current.title}</h3>
        <p>{current.text}</p>
        <div className="guide__actions">
          <button className="btn btn--ghost btn--small" onClick={close}>
            跳过
          </button>
          {step > 0 && (
            <button className="btn btn--small" onClick={() => setStep(step - 1)}>
              上一步
            </button>
          )}
          <button className="btn btn--primary btn--small" onClick={() => (last ? close() : setStep(step + 1))}>
            {last ? "开始对战" : "下一步"}
          </button>
        </div>
      </div>
    </div>
  );
}

/**
 * Small popover in the table's rail footer: the match and sound settings and the keyboard shortcuts, plus the tour.
 * The lobby's 设置 page (Settings.tsx) holds the same settings and more; both change the same stored values.
 */
export function SettingsPanel({ onClose, onGuide }: { onClose: () => void; onGuide?: () => void }) {
  useShortcutLayer(true, onClose);
  const on = useSoundEnabled();
  const volume = useSoundVolume();
  const ambience = useAmbienceEnabled();
  const turnChime = useTurnChime();
  const autoPass = useAutoPassPreference();
  const endTurnCheck = useEndTurnCheckPreference();
  const motion = useMotionSpeed();
  const battleFx = useBattleFx();
  const panel = useRef<HTMLDivElement>(null);
  useDialogFocus(panel);
  return (
    <div ref={panel} className="settings" role="dialog" aria-label="设置" onClick={(e) => e.stopPropagation()}>
      <h3>设置</h3>
      <label className="settings__row" title="对手行动后，如果你没有任何可以响应的牌或技能，自动让过">
        <input type="checkbox" checked={autoPass} onChange={(e) => setAutoPass(e.target.checked)} />
        自动让过
      </label>
      <label className="settings__row">
        <input type="checkbox" checked={endTurnCheck} onChange={(e) => setEndTurnCheck(e.target.checked)} />
        结束回合前二次确认
      </label>
      <div className="settings__row">
        动画速度
        <Seg<MotionSpeed> label="动画速度" value={motion} options={MOTION_SPEEDS} onChange={setMotionSpeed} />
      </div>
      <div className="settings__row">
        战斗特效
        <Seg<BattleFx> label="战斗特效" value={battleFx} options={BATTLE_FX} onChange={setBattleFx} />
      </div>
      <TableLook />
      <label className="settings__row">
        <input type="checkbox" checked={on} onChange={(e) => setSoundEnabled(e.target.checked)} />
        音效
      </label>
      <label className="settings__row">
        总音量
        <input
          type="range"
          min={5}
          max={100}
          value={Math.round(volume * 100)}
          disabled={!on}
          onChange={(e) => setSoundVolume(Number(e.target.value) / 100)}
          onPointerUp={() => cue("score-me")}
        />
        <span className="muted">{Math.round(volume * 100)}%</span>
      </label>
      <label className="settings__row">
        <input type="checkbox" checked={turnChime} disabled={!on} onChange={(e) => setTurnChime(e.target.checked)} />
        轮到我时的提示音
      </label>
      <label className="settings__row">
        <input type="checkbox" checked={ambience} disabled={!on} onChange={(e) => setAmbienceEnabled(e.target.checked)} />
        背景氛围
      </label>
      <h4>快捷键</h4>
      <dl className="settings__keys">
        {Object.values(SHORTCUTS).map((s) => (
          <Fragment key={s.label}>
            <dt>
              <kbd>{s.label}</kbd>
            </dt>
            <dd>{s.does}</dd>
          </Fragment>
        ))}
      </dl>
      <div className="guide__actions">
        {onGuide && (
          <button className="btn btn--small" onClick={onGuide}>
            桌面导览
          </button>
        )}
        <button className="btn btn--primary btn--small" onClick={onClose}>
          完成
        </button>
      </div>
    </div>
  );
}
