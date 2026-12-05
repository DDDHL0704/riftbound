import { useRef, useState } from "react";
import { client, readableError } from "../../net/client";
import { cardInfo } from "../../game/cards";
import { enabledCandidate, traitColor } from "../../game/actions";
import type { GameObject, PlayCostQuote, Prompt, Snapshot } from "../../game/types";

/**
 * Why a hand card cannot be played right now, in one sentence.
 *
 * In a window the player can act in, the server puts its own reason for every hand card it does not offer on the
 * PLAY_CARD candidate, disabled or not (#1001): timing, a prohibition, no target, the cost, or something else. Those
 * come from the same checks as playing the card, effect-granted timing included, so they are shown as given. For the
 * cost, the server's cost quote is asked as well, to say what exactly is short. Outside such a window (the opponent's
 * turn, mulligan, a choice still open), and with older servers that send no reasons, the sentence is read off the
 * prompt, judging timing by the card's printed keywords the way the server does (OfficialPrintedTimingRules), or comes
 * from the quote.
 */
export const CANNOT_PLAY = "这张牌现在还不能打出。";

/** Prompt types that ask for a decision first; no card is played until it is made. */
const DECISIONS = new Set(["PAY_COST", "HAND_CHOICE", "CARD_CHOICE", "ORDER_TRIGGERS", "ASSIGN_COMBAT_DAMAGE", "BATTLE_DECLARATION", "TASK_QUEUE"]);

/** A keyword the card prints at the start of a line, which is what lets it be played outside the main window. */
function printsKeyword(cardNo: string | null | undefined, ...keywords: string[]) {
  const lines = (cardInfo(cardNo)?.effect ?? "").split("\n").map((line) => line.trimStart());
  return keywords.some((k) => lines.some((line) => line.startsWith(`{{${k}}}`)));
}

/** The sentence the prompt alone gives, or null when only the server's cost quote can tell. */
function promptReason(prompt: Prompt | null, snapshot: Snapshot, meId: string, object: GameObject | undefined): string | null {
  const type = prompt?.view?.type ?? "WAIT";
  if (!prompt || type === "MATCH_RESULT") return CANNOT_PLAY;
  if (type === "MULLIGAN") return "起手调度还没结束。";
  if (!prompt.actionable) {
    if (snapshot.timing.turnPlayerId !== meId) return "现在是对手的回合。";
    return /[一-鿿]/.test(prompt.reason) ? `${prompt.reason}。` : "等待对手行动。";
  }
  // Only reaction cards answer a chain or a battle; a spell duel also takes swift ones. 伏击 and 灵便 grant
  // reaction, so a card printing them is left to the quote, as is any card while an effect waits for its
  // player to play one (the effect, not the window, decides what may be played then).
  const effectPlay = snapshot.timing.pendingEffectPlay?.playerId === meId;
  if (!effectPlay && type === "STACK_PRIORITY" && !printsKeyword(object?.cardNo, "反应", "灵便", "伏击"))
    return snapshot.stack?.length ? "结算链上有牌，现在只能打出反应牌。" : "战斗中现在只能打出反应牌。";
  if (!effectPlay && type === "SPELL_DUEL_FOCUS" && !printsKeyword(object?.cardNo, "迅捷", "反应", "灵便", "伏击"))
    return "法术对决中只能打出迅捷或反应牌。";
  if (prompt.actions.includes("PLAY_CARD")) return null;
  if (DECISIONS.has(type)) return "先完成当前的选择。";
  return CANNOT_PLAY;
}

/** `code` is TIMING, COST, NO_TARGET, PROHIBITED or OTHER; `message` is one Chinese sentence. */
type ServerReason = { objectId: string; code: string; message: string };

/** The server's reason for a hand card it does not offer (#1001), or undefined on older servers. */
function serverReason(prompt: Prompt | null, id: string): ServerReason | undefined {
  const play = prompt?.candidates?.find((c) => c.action === "PLAY_CARD");
  return (play?.metadata?.unplayableSources as ServerReason[] | undefined)?.find((r) => r.objectId === id);
}

/**
 * The sentence available at once: the server's reason when it has one (except the cost, left to the quote), else what
 * the prompt says. Null when only the quote can tell.
 */
function immediateReason(prompt: Prompt | null, snapshot: Snapshot, meId: string, id: string, object: GameObject | undefined): string | null {
  const server = serverReason(prompt, id);
  if (!server) return promptReason(prompt, snapshot, meId, object);
  if (server.code === "COST") return null;
  // A reaction-only window: say why it is one, which the prompt knows (a chain, or a battle).
  if (server.code === "TIMING" && prompt?.view?.type === "STACK_PRIORITY" && snapshot.timing.pendingEffectPlay?.playerId !== meId)
    return snapshot.stack?.length ? "结算链上有牌，现在只能打出反应牌。" : "战斗中现在只能打出反应牌。";
  return server.message;
}

/** Colors of a rune, from its COLOR: tags. */
const runeColors = (o: GameObject | undefined) => (o?.tags ?? []).filter((t) => t.startsWith("COLOR:")).map((t) => t.slice(6));

/**
 * What the quoted cost still lacks once every ready rune is tapped and every recyclable one recycled.
 * The quote counts only the pool; the runes come from the prompt's own TAP_RUNE / RECYCLE_RUNE sources.
 */
function costReason(quote: PlayCostQuote, tappable: number, recyclable: GameObject[]): string | null {
  const cost = quote.cost;
  if (!cost) return null;
  const parts: string[] = [];
  const mana = cost.missingMana - tappable;
  if (mana > 0) parts.push(`法力还差 ${mana} 点`);

  // Power: each recycled rune gives one power of its own color; pool power of any color covers what is left.
  const byTrait = cost.powerByTrait ?? {};
  const pool = { ...(cost.availablePowerByTrait ?? {}) };
  let anyColor = cost.availableRainbowPower ?? 0;
  const runesOf = (t: string) => recyclable.filter((r) => runeColors(r).includes(t)).length;
  let colorShort = 0;
  for (const [trait, need] of Object.entries(byTrait)) {
    let short = need - (pool[trait] ?? 0) - runesOf(trait);
    const cover = Math.min(anyColor, Math.max(0, short));
    anyColor -= cover;
    short -= cover;
    if (short <= 0) continue;
    colorShort += short;
    parts.push(runesOf(trait) || pool[trait] ? `${traitColor(trait)}符能还差 ${short} 点` : `缺少${traitColor(trait)}符文`);
  }
  const need = Object.values(byTrait).reduce((n, x) => n + x, 0) + (cost.genericPower ?? 0);
  const have = Object.values(cost.availablePowerByTrait ?? {}).reduce((n, x) => n + x, 0) + (cost.availableRainbowPower ?? 0) + recyclable.length;
  const power = Math.max(0, need - have) - colorShort;
  if (power > 0) parts.push(`符能还差 ${power} 点`);
  if (cost.missingExperience > 0) parts.push(`经验还差 ${cost.missingExperience} 点`);
  return parts.length ? `${parts.join("，")}。` : null;
}

/**
 * Asks the server what playing the card would take now, and puts what stands in the way in one sentence. `fallback`
 * is the server's own reason, used when the quote cannot say more.
 */
async function quoteReason(prompt: Prompt, snapshot: Snapshot, meId: string, id: string, fallback?: string): Promise<string> {
  const me = snapshot.players[meId];
  const objects = me?.objects ?? {};
  const tapIds = (enabledCandidate(prompt, "TAP_RUNE")?.sources ?? []).map((s) => s.id);
  const recyclable = (enabledCandidate(prompt, "RECYCLE_RUNE")?.sources ?? []).map((s) => objects[s.id]).filter(Boolean);
  const cmd = { cmdType: "PLAY_CARD", sourceObjectId: id, cardNo: objects[id]?.cardNo, targetObjectIds: [] };
  // The server adds the taps that cover missing mana when the ready runes are enough (#694).
  const { quote, added } = await client.quotePlayWithTaps(cmd, tapIds.map((r) => `TAP_RUNE:${r}`));
  if (!quote) return fallback ?? CANNOT_PLAY;
  if (!quote.isValid) return fallback ?? readableError(quote.errorCode, quote.message);
  const lack = costReason(quote, added.length ? 0 : tapIds.length, recyclable);
  if (lack) return lack;
  if (fallback) return fallback;
  // Timing and cost allow it, yet the prompt does not offer it: a card that needs a target has none.
  if (quote.requiresTargetSelection) return "现在没有可选的目标。";
  return CANNOT_PLAY;
}

/**
 * Reasons for the hand cards the prompt does not let the player play, per prompt. `reasonOf` answers at once
 * (undefined while a quote is on its way); `explain` asks the server when needed and resolves with the sentence.
 */
export function usePlayBlock(prompt: Prompt | null, snapshot: Snapshot, meId: string) {
  const promptId = prompt?.promptId;
  const [quoted, setQuoted] = useState<{ promptId?: string; reasons: Record<string, string> }>({ reasons: {} });
  const asking = useRef(new Map<string, Promise<string>>());
  const known = quoted.promptId === promptId ? quoted.reasons : {};
  const objectOf = (id: string) => snapshot.players[meId]?.objects[id];

  const reasonOf = (id: string): string | undefined => immediateReason(prompt, snapshot, meId, id, objectOf(id)) ?? known[id];

  const explain = (id: string): Promise<string> => {
    const local = immediateReason(prompt, snapshot, meId, id, objectOf(id));
    if (local) return Promise.resolve(local);
    if (known[id]) return Promise.resolve(known[id]);
    const key = `${promptId}|${id}`;
    const inFlight = asking.current.get(key);
    if (inFlight) return inFlight;
    const ask = quoteReason(prompt!, snapshot, meId, id, serverReason(prompt, id)?.message).finally(() => asking.current.delete(key));
    asking.current.set(key, ask);
    void ask.then((text) => {
      // A newer prompt may have arrived meanwhile; its own reasons are asked again.
      if (client.state.prompt?.promptId !== promptId) return;
      setQuoted((cur) => ({ promptId, reasons: { ...(cur.promptId === promptId ? cur.reasons : {}), [id]: text } }));
    });
    return ask;
  };

  return { reasonOf, explain };
}
