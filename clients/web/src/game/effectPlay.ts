import { enabledCandidate, type ObjectAction } from "./actions";
import { cardInfo } from "./cards";
import type { Candidate, Prompt, Snapshot } from "./types";

/**
 * The effect that waits for this player to play a card (峡谷先锋 one from the hand, 增援 one from the deck), if any; or, by its
 * step, the one that waits to be told which card it will play (CHOOSE_CARDS: 前来相助 with its echo, Z型驱动).
 */
export function effectPlayFor(snapshot: Snapshot, me: string, step = "PLAY_CARD") {
  const pending = snapshot.timing.pendingEffectPlay;
  // 透骨尖钉 first asks for a unit of the opponent's hand: that is an ordinary card choice.
  return pending?.playerId === me && pending.step === step ? pending : null;
}

/**
 * Going on without that play, while the server allows it: it comes as a choice of no cards. One that offers cards is asked
 * before the play itself, by an effect that first has them all chosen (前来相助 with its echo, Z型驱动).
 */
export function playSkip(prompt: Prompt | null) {
  const choose = enabledCandidate(prompt, "CHOOSE_CARDS");
  return choose?.metadata?.choiceWindow === "EFFECT_PLAY" && !choose.metadata.maxCount ? choose : undefined;
}

/** The command that goes on without the play. */
export const withoutPlay = ({ action, metadata }: Candidate) => ({ cmdType: action, choiceId: metadata?.choiceId, choiceWindow: metadata?.choiceWindow, chosenObjectIds: [] });

/**
 * The server's terms for the price, as a player says them. They are about the printed cost: 法盾 or a battlefield that
 * makes cards dearer still adds to it, unless every cost is waived. Extra costs are asked for by the play itself.
 */
function priceWords(terms: string) {
  if (/^以 1 通用符能/.test(terms)) return "牌面费用换成 1 点任意符能";
  if (/^忽略一切费用/.test(terms)) return "不用付费用";
  if (/忽略基础法力与符能/.test(terms)) return "不用付牌面费用";
  if (/^忽略基础法力/.test(terms)) return "不用付牌面法力，符能照付";
  if (/^费用减少/.test(terms)) return terms.replace(/^费用减少 (\d+).*/, "法力费用减少 $1，符能照付");
  return /^正常支付/.test(terms) ? "照常付费" : terms;
}

/** What may be played: by the effect's own words where it names a kind of card, else by the cards on offer. */
function whatToPlay(effect: string, plays: ObjectAction[]) {
  if (/武装/.test(effect)) return "一件武装";
  if (/待命/.test(effect)) return "一张待命牌";
  const kinds = plays.map((a) => cardInfo(a.requirement?.cardNo)?.category ?? "");
  return kinds.every((k) => k.endsWith("单位")) ? "一名单位" : kinds.every((k) => k === "装备") ? "一件装备" : "一张牌";
}

/** The same for an effect that has its cards chosen first, and plays them once it is done. `none`: an echo finds none left to take. */
export function effectChoiceNote(reason: string, none: boolean) {
  if (none) return "没有能打出的牌。";
  const price = priceWords(reason.split(" · ")[1] ?? "");
  return `选下一张要打出的牌，结算完再依次打出${price && `，${price}`}。`;
}

/**
 * One sentence for what the effect asks. The server's own ("《从手牌打出单位并无视基础法力费用》要求再次打出 · 忽略基础法力，…")
 * names its rule, not the card, and calls a first play another one.
 */
export function effectPlayNote(reason: string, plays: ObjectAction[]) {
  if (!plays.length) return "现在没有能打出的牌。";
  const [effect, terms = ""] = reason.split(" · ");
  const price = priceWords(terms);
  if (!plays.every((a) => a.requirement?.sourceZone === "HAND")) return price && `${price}。`;
  const places: string[] = plays.flatMap((a) => (a.requirement?.destinationChoices ?? []).map((d: { id: string }) => d.id));
  const what = whatToPlay(effect, plays);
  const where = !what.endsWith("单位") || !places.length ? "" : places.every((p) => p === "BASE") ? "到基地" : places.every((p) => p.startsWith("BATTLEFIELD:")) ? "到战场" : "";
  return `从手牌打出${what}${where}${price && `，${price}`}。`;
}
