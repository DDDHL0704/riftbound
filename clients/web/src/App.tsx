import { useEffect, useSyncExternalStore } from "react";
import { client } from "./net/client";
import { useUpdateReady } from "./net/version";
import { useCards } from "./game/cards";
import { gameOver } from "./game/endReason";
import { LobbyScreen, SetupScreen } from "./ui/Lobby";
import { LoginScreen } from "./ui/Login";
import { SealedScreen, sealedSetupOpen } from "./ui/Sealed";
import { DraftScreen } from "./ui/sealed/DraftScreen";
import { Table } from "./ui/Table";
import { Ambient } from "./ui/Ambient";
import { InviteNotice } from "./ui/Social";
import { Watch } from "./ui/Watch";

let resumed = false;

export function App() {
  const live = useSyncExternalStore(client.subscribe, client.getState);
  // Nothing goes out while the seat is away: the room's pages stand as they do while a command is on its way.
  const state = live.restoring ? { ...live, pending: true } : live;
  const updateReady = useUpdateReady();
  useCards();

  useEffect(() => {
    if (resumed) return;
    resumed = true;
    if (client.hasResumableRoom()) void client.resume();
    // A device that signed in before goes straight to the lobby.
    else if (client.hasAccount()) void client.resumeAccount();
  }, []);

  // A search to make again waits in the lobby for the player, who may well be away.
  const again = state.phase === "lobby" && !state.watching ? state.toast?.again : undefined;
  useEffect(() => {
    if (!state.toast || again) return;
    const t = setTimeout(() => client.dismissToast(), 4200);
    return () => clearTimeout(t);
  }, [state.toast, again]);

  let screen;
  if (state.phase === "offline" || state.phase === "connecting") screen = <LoginScreen state={state} />;
  // Watching happens from the lobby, and the lobby comes back when the watcher leaves.
  else if (state.phase === "lobby" && state.watching?.watch.frame) screen = <Watch state={state} />;
  else if (state.phase === "lobby" || state.phase === "matchmaking") screen = <LobbyScreen state={state} />;
  else if (state.snapshot?.draft) screen = <DraftScreen state={state} snapshot={state.snapshot} prompt={state.prompt} />;
  else if (state.snapshot && sealedSetupOpen(state.snapshot)) screen = <SealedScreen state={state} snapshot={state.snapshot} prompt={state.prompt} />;
  else if (!state.snapshot || (state.snapshot.timing.roomStatus !== "IN_PROGRESS" && !gameOver(state.snapshot)))
    screen = <SetupScreen state={state} snapshot={state.snapshot} prompt={state.prompt} />;
  else screen = <Table state={state} snapshot={state.snapshot} prompt={state.prompt} />;

  const atTable = screen.type === Table;
  // The login page says it in its form; every other page, lobby and setup included, shows the strip (P1-10).
  const connNote = screen.type !== LoginScreen && (state.connectionNote || (state.restoring && "正在恢复对局…"));
  return (
    <>
      {!atTable && <Ambient variant="gate" />}
      {screen}
      {state.phase !== "offline" && state.phase !== "connecting" && <InviteNotice state={state} />}
      {connNote && (
        <div className="conn" role="status">
          {connNote}
          {state.restoring && atTable && (
            <button className="conn__leave" onClick={() => client.backToTournament()}>
              {client.tournamentOf(state.roomId) ? "回到比赛" : "返回大厅"}
            </button>
          )}
        </div>
      )}
      {updateReady && (
        <button className="update" onClick={() => location.reload()}>
          网页已更新，点此刷新
        </button>
      )}
      {state.toast && (
        <div className={`toast toast--${state.toast.tone}`} role="alert" onClick={() => client.dismissToast()}>
          <span>{state.toast.text}</span>
          {again && (
            <button className="conn__leave" onClick={() => void client.searchAgain(again)}>
              重新匹配
            </button>
          )}
        </div>
      )}
    </>
  );
}
