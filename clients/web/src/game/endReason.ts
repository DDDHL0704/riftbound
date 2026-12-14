import type { EventBatch } from "../net/client";

/**
 * How the game was decided, from the events this tab saw: who conceded or was given the loss, or the point that
 * won it (the winner's last SCORE_GAINED before MATCH_WON). A special win (a battlefield's or a card's) says so in
 * the server's words. Null when the deciding events never reached this tab, as after a reload.
 */
export function endReason(batches: EventBatch[], meId: string, oppName: string): string | null {
  const events = batches.flatMap((b) => b.events);
  let at = events.length - 1;
  while (at >= 0 && events[at].kind !== "MATCH_WON") at--;
  if (at < 0) return null;
  const won = events[at].payload ?? {};
  const winner = won.winnerPlayerId;
  const who = (id: unknown) => (id === meId ? "你" : oppName);
  if (won.reason === "SURRENDER") return `${who(won.surrenderedPlayerId)}认输了`;
  if (won.reason === "GAME_LOSS") return `${winner === meId ? oppName : "你"}被判本局负`;
  for (let i = at - 1; i >= 0; i--) {
    const e = events[i];
    if (e.kind === "MATCH_STARTED" || e.kind === "TURN_START_BEGAN") break;
    if (e.kind === "SCORE_GAINED" && e.payload?.playerId === winner) return `决定分：${e.description}`;
  }
  return won.reason ? events[at].description : null;
}
