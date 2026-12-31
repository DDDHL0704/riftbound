import { client } from "../../net/client";
import { enabledCandidate } from "../../game/actions";
import { gameOf } from "../../game/plays";

/** Taps or recycles runes, as many as one command takes. */
export const runRunes = async (cmdType: "TAP_RUNE" | "RECYCLE_RUNE", ids: string[]) =>
  ids.length ? client.submit({ cmdType, sourceObjectId: ids[0], sourceObjectIds: ids.slice(0, 12) }) : null;

/**
 * Taps the ready ones of the chosen runes, then recycles those of them the server still lets go. A tap that did not go
 * through leaves them all where they are: recycling a ready rune throws its mana away.
 */
export async function tapThenRecycle(ready: string[], recyclable: string[]) {
  const table = () => `${client.state.roomId}:${gameOf(client.state.snapshot)}`;
  const at = table();
  const tapped = await runRunes("TAP_RUNE", ready);
  if (!tapped?.accepted || table() !== at) return;
  // Re-read after tapping: the server decides what is legal now.
  const legal = new Set((enabledCandidate(client.state.prompt, "RECYCLE_RUNE")?.sources ?? []).map((s) => s.id));
  const left = recyclable.filter((id) => legal.has(id));
  if (left.length) await runRunes("RECYCLE_RUNE", left);
  else client.toast("符文已经横置，现在不能回收。", "info");
}
