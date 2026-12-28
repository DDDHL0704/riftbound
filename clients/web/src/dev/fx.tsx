import { useCallback, useEffect, useState, useSyncExternalStore } from "react";
import { createRoot } from "react-dom/client";
import { preloadArt } from "../game/art";
import { loadCards, useCatalogStatus } from "../game/cards";
import { BATTLE_FX, setBattleFx, useBattleFx } from "../game/motion";
import { registerArtCache } from "../game/art";
import { client, type ClientState } from "../net/client";
import "../styles.css";
import { Table } from "../ui/Table";
import "./fx.css";
import { batch, lengthOf, ME, PLAYS, type Step } from "./scene";

/*
 * The effects preview (fx.html): the real table with a made-up board, played over and over. `?play=blue` picks what is
 * played, `?mode=now` starts with the plain effects, `?bare` leaves the buttons out.
 */

loadCards();
registerArtCache();

const params = new URLSearchParams(location.search);
// No first-visit tour over the demonstration.
localStorage.setItem("riftbound.web.guideSeen", "1");
setBattleFx(params.get("mode") === "now" ? "plain" : "rich");
const store = client as unknown as { set(patch: Partial<ClientState>): void };
let seq = 0;

/** Puts the board back to its start, then hands the page what the server would send. */
function play([start, ...steps]: Step[]) {
  store.set({ phase: "room", handle: ME, roomId: "PREVIEW", snapshot: start.snapshot, prompt: start.prompt, eventBatches: [], log: [], plays: null, pending: false });
  const timers = steps.map((s) =>
    setTimeout(() => {
      store.set({ eventBatches: [...client.state.eventBatches, batch(++seq, s.events)] });
      store.set({ snapshot: s.snapshot, prompt: s.prompt });
    }, s.at),
  );
  return () => timers.forEach(clearTimeout);
}

function Preview() {
  const state = useSyncExternalStore(client.subscribe, client.getState);
  const catalog = useCatalogStatus();
  const mode = useBattleFx();
  const [which, setWhich] = useState(params.get("play") ?? "red");
  const { steps } = PLAYS[which];
  const [round, setRound] = useState(0);
  const again = useCallback(() => setRound((n) => n + 1), []);

  useEffect(() => {
    if (catalog !== "ready") return;
    preloadArt(Object.values(steps[0].snapshot.players).flatMap((p) => Object.values(p.objects).map((o) => o.cardNo)));
  }, [catalog, steps]);
  useEffect(() => {
    if (catalog !== "ready" || (params.has("wait") && !round)) return void store.set({ phase: "room", handle: ME, roomId: "PREVIEW", snapshot: steps[0].snapshot, prompt: steps[0].prompt });
    const stop = play(steps);
    const next = params.has("bare") ? undefined : setTimeout(again, lengthOf(steps) + 1500);
    return () => {
      stop();
      clearTimeout(next);
    };
  }, [catalog, mode, steps, round, again]);
  useEffect(() => void ((window as unknown as { replay: () => void }).replay = again), [again]);

  if (catalog !== "ready" || !state.snapshot) return null;
  return (
    <>
      {/* A table of its own for each round, or cards would fly back to where the last one started. */}
      <Table key={`${mode}${which}${round}`} state={state} snapshot={state.snapshot} prompt={state.prompt} />
      {!params.has("bare") && (
        <div className="fxbar">
          {Object.entries(PLAYS).map(([id, { name }]) => (
            <button key={id} className={`btn${which === id ? " btn--primary" : ""}`} aria-pressed={which === id} onClick={() => setWhich(id)}>
              {name}
            </button>
          ))}
          {BATTLE_FX.map(([id, name]) => (
            <button key={id} className={`btn${mode === id ? " btn--primary" : ""}`} aria-pressed={mode === id} onClick={() => setBattleFx(id)}>
              {name}
            </button>
          ))}
          <button className="btn" onClick={again}>
            重播
          </button>
        </div>
      )}
    </>
  );
}

createRoot(document.getElementById("root")!).render(<Preview />);
