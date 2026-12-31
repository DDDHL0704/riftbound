import type { EventBatch } from "../net/client";
import { cardName } from "./cards";
import type { GameEvent, Snapshot } from "./types";

/** Whether the game is over. A tournament's may end with no winner: neither player got ready in time, or both dropped out. */
export const gameOver = (snapshot: Snapshot) => snapshot.timing.roomStatus === "FINISHED";

/** Whether a best of three goes on after this game. */
export const matchContinues = ({ series }: Snapshot) => Boolean(series && series.bestOf > 1 && series.phase !== "finished");

/** Whether the whole match is over: nobody has anything left to come back to. */
export const matchOver = (snapshot: Snapshot) => gameOver(snapshot) && !matchContinues(snapshot);

/** What a player did who was given the loss (TournamentGameLossDecision, RankedFinishReasons). */
const LOST_BY: Record<string, string> = {
  GAME_LOSS: "被判本局负",
  TIMEOUT: "用完了时间",
  IDLE: "太久没有操作",
  ABANDONED: "掉线太久",
  TOURNAMENT_NO_SHOW: "没有按时准备好",
  TOURNAMENT_WITHDRAWAL: "退出了比赛",
  TOURNAMENT_DISCONNECT: "掉线太久",
};

/** Where a card goes back to that an effect did not play after all. */
const BACK_TO: Record<string, string> = { HAND: "手牌", GRAVEYARD: "废牌堆", BANISHED: "放逐区" };

/**
 * The record's line for an event: the server's words, except for a loss that was given. There the server speaks to the
 * winner ("对手被判整场负") and everyone reads it, so the line names who lost, and how where the event says it: a
 * replay's and a watched game's do not. A card played from the graveyard goes unnamed in the server's words too, and so
 * does one that an effect has had chosen, which both players see (CN 354.3).
 */
export function recordLine(e: GameEvent) {
  if (e.kind === "CARD_PLAYED_FROM_GRAVEYARD") {
    const { playerId, playedCardNo, targetObjectId } = e.payload ?? {};
    const no = playedCardNo ?? e.objectRefs?.find((r) => r.objectId === targetObjectId)?.cardNo;
    if (playerId && no) return `${playerId} 从废牌堆打出「${cardName(String(no))}」`;
  }
  // The skill of its own that 狂野钩爪 makes waits on the chain too, but only a card to play has a place in the order.
  if (e.kind === "STACK_ITEM_PENDING" && e.payload.orderIndex != null) return `${e.payload.controllerId} 将打出「${cardName(String(e.payload.cardNo))}」`;
  if (e.kind === "EFFECT_PLAY_RETURNED") {
    // Back in the other player's hand, it has no number any more.
    const { cardNo, destinationZone } = e.payload;
    return `${cardNo ? `「${cardName(String(cardNo))}」` : "一张牌"}没有打出，回到${BACK_TO[String(destinationZone)] ?? "原处"}`;
  }
  // Both players pick in turn, so the line says whose pick it is.
  if (e.kind === "RULE_CHOICE_SELECTED") return `${e.payload.playerId} 选择了「${e.payload.cardName}」`;
  const { loserPlayerId, reason } = e.payload ?? {};
  if (e.kind !== "MATCH_WON" || !loserPlayerId) return e.description;
  const lostBy = LOST_BY[String(reason)];
  return lostBy ? `${loserPlayerId} ${lostBy}` : e.description.replace(/^对手/, () => `${loserPlayerId} `);
}

/**
 * How the game was decided, from the events this tab saw: who conceded or was given the loss, or the point that won it,
 * the winner's last before MATCH_WON. One gained as the other player burned out comes without a SCORE_GAINED, and the
 * event it has only says who burned out. A special win (a battlefield's or a card's) says so in the server's words: only
 * a win on points comes without a reason, and points gained in the same turn did not decide a special one. Null when the
 * deciding events never reached this tab, as after a reload.
 */
export function endReason(batches: EventBatch[], meId: string, oppName: string): string | null {
  const events = batches.flatMap((b) => b.events);
  let at = events.length - 1;
  while (at >= 0 && events[at].kind !== "MATCH_WON" && events[at].kind !== "MATCH_DRAWN") at--;
  if (at < 0) return null;
  const end = events[at].payload ?? {};
  const winner = end.winnerPlayerId;
  const lostBy = LOST_BY[String(end.reason)];
  if (events[at].kind === "MATCH_DRAWN") return lostBy ? `双方都${lostBy}` : events[at].description;
  if (end.reason === "SURRENDER") return `${end.surrenderedPlayerId === meId ? "你" : oppName}认输了`;
  if (lostBy) return `${winner === meId ? oppName : "你"}${lostBy}`;
  if (end.reason) return events[at].description;
  for (let i = at - 1; i >= 0; i--) {
    const e = events[i];
    if (e.kind === "MATCH_STARTED" || e.kind === "TURN_START_BEGAN") break;
    if (e.kind === "SCORE_GAINED" && e.payload?.playerId === winner) return `决定分：${e.description}`;
    if (e.kind === "BURNOUT_APPLIED" && e.payload?.scoredPlayerId === winner)
      return winner === meId ? `决定分：${oppName}燃尽，你得 1 分` : `决定分：你燃尽，${oppName}得 1 分`;
  }
  return null;
}
