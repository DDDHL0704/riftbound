import { MotionGlobalConfig } from "motion/react";
import { choicePreference } from "./prefs";

export type MotionSpeed = "normal" | "fast" | "off";

// 动画速度 in the settings: normal, twice as fast, or off. Every animation on the page is purely decorative (the
// server drives the match, nothing waits for an animation to end), so changing their pace never changes play.
const speed = choicePreference<MotionSpeed>("riftbound.web.motion", "normal", ["normal", "fast", "off"]);
export const useMotionSpeed = speed.use;
export const motionSpeed = speed.get;
export const MOTION_SPEEDS: readonly (readonly [MotionSpeed, string])[] = [
  ["normal", "标准"],
  ["fast", "快"],
  ["off", "关"],
];
export const setMotionSpeed = speed.set;

const FAST_RATE = 2;

/**
 * At 快, every CSS animation and transition, and the motion library's own WAAPI ones, play at double rate. Looping
 * ones (the ambient glows and pulses) keep their pace. A CSS animation exists from the moment its class is set, so
 * sweeping the page whenever any starts also catches the ones still waiting out a delay, and a delayed follow-up
 * (a bolt's impact after its flight) stays in step with what it follows.
 */
function hasten() {
  if (speed.get() !== "fast") return;
  for (const a of document.getAnimations()) {
    if (a.playbackRate === FAST_RATE) continue;
    if (a.effect?.getTiming().iterations === Infinity) continue;
    a.playbackRate = FAST_RATE;
  }
}

/**
 * At 关, the page carries data-motion="off" (motion.css settles every CSS animation at once and hides the purely
 * decorative layers, as the system's reduced-motion setting does) and the motion library jumps straight to the end.
 */
function apply(next: MotionSpeed) {
  document.documentElement.dataset.motion = next;
  MotionGlobalConfig.skipAnimations = next === "off";
  hasten();
}

if (typeof document !== "undefined") {
  apply(speed.get());
  speed.subscribe(() => apply(speed.get()));
  document.addEventListener("animationstart", hasten, true);
  document.addEventListener("transitionrun", hasten, true);
}
