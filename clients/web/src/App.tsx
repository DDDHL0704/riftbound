import { useEffect, useSyncExternalStore } from "react";
import { client } from "./net/client";
import { useUpdateReady } from "./net/version";
import { useCards } from "./game/cards";
import { LobbyScreen, SetupScreen } from "./ui/Lobby";
import { LoginScreen } from "./ui/Login";
import { SealedScreen, sealedSetupOpen } from "./ui/Sealed";
import { DraftScreen } from "./ui/sealed/DraftScreen";
import { Table } from "./ui/Table";
import { resumePractice } from "./ai/practice";
import { Ambient } from "./ui/Ambient";
import { InviteNotice } from "./ui/Social";
import { Watch } from "./ui/Watch";

let resumed = false;

export function App() {
  const state = useSyncExternalStore(client.subscribe, client.getState);
  const updateReady = useUpdateReady();
  useCards();

  useEffect(() => {
    if (resumed) return;
    resumed = true;
    if (client.hasResumableRoom())
      void client.resume().then((ok) => {
        if (ok) void resumePractice();
      });
    // A device that signed in before goes straight to the lobby.
    else if (client.hasAccount()) void client.resumeAccount();
  }, []);

  useEffect(() => {
    if (!state.toast) return;
    const t = setTimeout(() => client.dismissToast(), 4200);
    return () => clearTimeout(t);
  }, [state.toast]);

  let screen;
  if (state.phase === "offline" || state.phase === "connecting") screen = <LoginScreen state={state} />;
  // Watching happens from the lobby, and the lobby comes back when the watcher leaves.
  else if (state.phase === "lobby" && state.watching?.watch.frame) screen = <Watch state={state} />;
  else if (state.phase === "lobby" || state.phase === "matchmaking") screen = <LobbyScreen state={state} />;
  else if (state.snapshot?.draft) screen = <DraftScreen state={state} snapshot={state.snapshot} prompt={state.prompt} />;
  else if (state.snapshot && sealedSetupOpen(state.snapshot)) screen = <SealedScreen state={state} snapshot={state.snapshot} prompt={state.prompt} />;
  else if (!state.snapshot || state.snapshot.timing.roomStatus !== "IN_PROGRESS" && !state.snapshot.timing.winnerPlayerId)
    screen = <SetupScreen state={state} snapshot={state.snapshot} prompt={state.prompt} />;
  else screen = <Table state={state} snapshot={state.snapshot} prompt={state.prompt} />;

  const atTable = screen.type === Table;
  // The login page says it in its form; every other page, lobby and setup included, shows the strip (P1-10).
  const connNote = screen.type !== LoginScreen && state.connectionNote;
  return (
    <>
      {!atTable && <Ambient variant="gate" />}
      {screen}
      {state.phase !== "offline" && state.phase !== "connecting" && <InviteNotice state={state} />}
      {connNote && (
        <div className="conn" role="status">
          {connNote}
        </div>
      )}
      {updateReady && (
        <button className="update" onClick={() => location.reload()}>
          网页已更新，点此刷新
        </button>
      )}
      {state.toast && (
        <div className={`toast toast--${state.toast.tone}`} role="alert" onClick={() => client.dismissToast()}>
          {state.toast.text}
        </div>
      )}
    </>
  );
}
