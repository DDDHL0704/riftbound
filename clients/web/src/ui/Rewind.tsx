import { useEffect } from "react";
import { client, type ClientState } from "../net/client";
import { gameOf } from "../game/plays";
import { isUndoRewind, restoredText, undoText } from "../game/rewind";
import type { Prompt, RewindRequest, RewindTarget, Snapshot } from "../game/types";

/*
 * Rewinding the current game by mutual consent (ADR 0007). Either player picks a step to go back before;
 * the other agrees or refuses. The offers come in `prompt.rewindCandidates`, apart from the rule candidates,
 * so a rewind can be asked or answered in any window without disturbing it.
 */

const offered = (prompt: Prompt | null, action: string) => prompt?.rewindCandidates?.find((c) => c.action === action);

/** A rewind target in words: "第 3 回合 · 对手打出……". */
export function where(t: RewindTarget | undefined, meId: string) {
  if (!t) return "";
  return `第 ${t.turnNumber} 回合 · ${t.playerId === meId ? "你" : "对手"}${t.description}`;
}

/** What a request for this target asks: going back before a step, or undoing the last rewind. */
function asked(t: RewindTarget | undefined, meId: string) {
  if (!t) return "";
  return isUndoRewind(t) ? undoText(t.turnNumber) : `回到 ${where(t, meId)} 之前`;
}

/** What an agreed rewind to this target did, for the line over the board. */
export function rewoundTo(t: RewindTarget, meId: string) {
  return isUndoRewind(t) ? restoredText(t.turnNumber) : `回到${where(t, meId)}之前`;
}

/**
 * The current game's steps, read when what needs them opens and again when their number or the last one changes, or
 * once this seat is back after a drop; null until they are here. An older list is not shown: a click on it would ask
 * for a step that is gone, and a request for a new one could not be read.
 */
function useTargets({ session, snapshot, rewindList }: ClientState) {
  const game = gameOf(snapshot);
  useEffect(() => void client.readRewindTargets(), [session, game, snapshot?.rewindTargetCount, snapshot?.lastRewindTargetStep]);
  if (rewindList === "failed") return rewindList;
  const targets = rewindList?.gameNumber === game ? rewindList.targets : undefined;
  return targets && targets.length === snapshot?.rewindTargetCount && targets.at(-1)?.step === snapshot.lastRewindTargetStep ? targets : null;
}

const Unread = () => (
  <p className="rewind__unread">
    没读到可以回退的步骤。
    <button className="btn btn--ghost btn--small" onClick={() => void client.readRewindTargets()}>
      再读一次
    </button>
  </p>
);

/** The pending request: the asker can take it back, the other player answers it. */
export function RewindRequestBar({ req, state, prompt, meId }: { req: RewindRequest; state: ClientState; prompt: Prompt | null; meId: string }) {
  const targets = useTargets(state);
  const target = targets === "failed" ? undefined : targets?.find((t) => t.step === req.targetStep);
  const mine = req.requesterPlayerId === meId;
  const send = (cmdType: string) => void client.submit({ cmdType, requestStep: req.requestStep });
  return (
    <div className="panel rewind-bar">
      <p className="panel__title">{mine ? "等待对手同意回退" : "对手请求回退"}</p>
      {targets === "failed" ? <Unread /> : <p className="rewind-bar__to">{asked(target, meId)}</p>}
      <div className="tempo">
        {mine
          ? offered(prompt, "CANCEL_REWIND") && (
              <button className="btn btn--ghost btn--small" onClick={() => send("CANCEL_REWIND")}>
                撤回
              </button>
            )
          : (
              <>
                {/* Agreed to only once it can be read what is asked. */}
                {offered(prompt, "ACCEPT_REWIND") && (
                  <button className="btn btn--primary btn--small" disabled={!target} onClick={() => send("ACCEPT_REWIND")}>
                    同意
                  </button>
                )}
                {offered(prompt, "REJECT_REWIND") && (
                  <button className="btn btn--ghost btn--small" onClick={() => send("REJECT_REWIND")}>
                    拒绝
                  </button>
                )}
              </>
            )}
      </div>
    </div>
  );
}

/** Whether the footer should offer to pick a step to rewind to. */
export function canRequestRewind(snapshot: Snapshot, prompt: Prompt | null) {
  return Boolean(snapshot.rewindAllowed && !snapshot.rewindRequest && snapshot.rewindTargetCount && offered(prompt, "REQUEST_REWIND"));
}

/** The steps of this game, newest first; choosing one asks the other player to go back before it. */
export function RewindPicker({ state, meId, onClose }: { state: ClientState; meId: string; onClose: () => void }) {
  const targets = useTargets(state);
  const ask = (step: number) => {
    void client.submit({ cmdType: "REQUEST_REWIND", targetStep: step });
    onClose();
  };
  return (
    <div className="settings rewind" role="dialog" aria-label="回退到">
      <h3>回到哪一步之前</h3>
      {targets === "failed" ? (
        <Unread />
      ) : (
        <ol className="rewind__list">
          {[...(targets ?? [])].reverse().map((t) =>
            isUndoRewind(t) ? (
              <li key={t.step}>
                <button className="rewind__step is-undo" onClick={() => ask(t.step)}>
                  <span className="rewind__turn">第 {t.turnNumber} 回合</span>
                  <span>撤销上次回退</span>
                </button>
              </li>
            ) : (
              <li key={t.step}>
                <button className={`rewind__step${t.playerId === meId ? " is-mine" : ""}`} onClick={() => ask(t.step)}>
                  <span className="rewind__turn">第 {t.turnNumber} 回合</span>
                  <span>
                    {t.playerId === meId ? "你" : "对手"}
                    {t.description}
                  </span>
                </button>
              </li>
            ),
          )}
        </ol>
      )}
      <div className="guide__actions">
        <button className="btn btn--ghost btn--small" onClick={onClose}>
          关闭
        </button>
      </div>
    </div>
  );
}
