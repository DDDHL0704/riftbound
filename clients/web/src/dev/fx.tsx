import { useCallback, useEffect, useState, useSyncExternalStore } from "react";
import { createRoot } from "react-dom/client";
import { preloadArt } from "../game/art";
import { loadCards, useCatalogStatus } from "../game/cards";
import "../game/motion";
import { registerArtCache } from "../game/art";
import { client, type ClientState } from "../net/client";
import "../styles.css";
import { Table } from "../ui/Table";
import { setGpuFx } from "../ui/fx/gpu";
import "./fx.css";
import { batch, LENGTH, ME, SCRIPT } from "./scene";

/*
 * The effects preview (fx.html): the real table with a made-up board, played over and over. `?mode=now` starts with the
 * effects as they are today, `?bare` leaves the buttons out.
 */

loadCards();
registerArtCache();

const params = new URLSearchParams(location.search);
// No first-visit tour over the demonstration.
localStorage.setItem("riftbound.web.guideSeen", "1");
const store = client as unknown as { set(patch: Partial<ClientState>): void };
let seq = 0;

/** Puts the board back to its start, then hands the page what the server would send. */
function play() {
  const [start, ...steps] = SCRIPT;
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
  const [mode, setMode] = useState(params.get("mode") === "now" ? "now" : "new");
  const [round, setRound] = useState(0);
  const again = useCallback(() => setRound((n) => n + 1), []);
  setGpuFx(mode === "new");

  useEffect(() => {
    if (catalog !== "ready") return;
    preloadArt(Object.values(SCRIPT[0].snapshot.players).flatMap((p) => Object.values(p.objects).map((o) => o.cardNo)));
  }, [catalog]);
  useEffect(() => {
    if (catalog !== "ready" || (params.has("wait") && !round)) return void store.set({ phase: "room", handle: ME, roomId: "PREVIEW", snapshot: SCRIPT[0].snapshot, prompt: SCRIPT[0].prompt });
    const stop = play();
    const next = params.has("bare") ? undefined : setTimeout(again, LENGTH + 1500);
    return () => {
      stop();
      clearTimeout(next);
    };
  }, [catalog, mode, round, again]);
  useEffect(() => void ((window as unknown as { replay: () => void }).replay = again), [again]);

  if (catalog !== "ready" || !state.snapshot) return null;
  return (
    <>
      {/* A table of its own for each round, or cards would fly back to where the last one started. */}
      <Table key={`${mode}${round}`} state={state} snapshot={state.snapshot} prompt={state.prompt} />
      {!params.has("bare") && (
        <div className="fxbar">
          {([["now", "现在"], ["new", "新"]] as const).map(([id, name]) => (
            <button key={id} className={`btn${mode === id ? " btn--primary" : ""}`} aria-pressed={mode === id} onClick={() => setMode(id)}>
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
