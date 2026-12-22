import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./App";
import { ErrorPage } from "./ui/ErrorPage";
import { loadCards } from "./game/cards";
import { registerArtCache } from "./game/art";
import { client } from "./net/client";
// Puts the chosen 动画速度 into effect before anything animates.
import "./game/motion";
// Keeps the decks in step with the signed-in account.
import "./net/accountDecks";
import "./styles.css";

loadCards();
registerArtCache();
// Handy for inspecting live protocol state from the devtools console.
if (import.meta.env.DEV) (window as unknown as { __rb: typeof client }).__rb = client;
createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <ErrorPage>
      <App />
    </ErrorPage>
  </StrictMode>,
);
