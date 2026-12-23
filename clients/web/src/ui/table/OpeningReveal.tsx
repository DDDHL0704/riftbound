import { useEffect, useLayoutEffect, useMemo, useRef, useState, type CSSProperties } from "react";
import { AnimatePresence, motion, useIsPresent, useReducedMotion } from "motion/react";
import { artLoaded, markArtLoaded, smallArt } from "../../game/art";
import { BLANK_BATTLEFIELD, cardInfo } from "../../game/cards";
import type { TableBattlefield } from "../../game/types";
import { Art } from "../Art";

/*
 * The opening of a game, before the mulligan: the two battlefields large in the middle, each under its
 * owner's name; then they shrink into their places on the table; then who takes the first turn. Just over two
 * seconds, and any click or key ends it at once. It plays once per game in this browser: a reload, a
 * reconnect or a rewind into the mulligan does not play it again; a series' next game is a new game.
 */

const SEEN_KEY = "riftbound.web.openingSeen";
/** Games remembered: enough for any series in progress, small enough to stay out of the way. */
const SEEN_MAX = 40;

function seenGames(): string[] {
  try {
    const list = JSON.parse(localStorage.getItem(SEEN_KEY) || "[]");
    return Array.isArray(list) ? list : [];
  } catch {
    return [];
  }
}

function rememberGame(game: string) {
  try {
    const list = seenGames().filter((g) => g !== game);
    localStorage.setItem(SEEN_KEY, JSON.stringify([...list, game].slice(-SEEN_MAX)));
  } catch {
    /* without storage the opening just plays again after a reload */
  }
}

/**
 * Whether the opening of `game` (room and game number; null outside a fresh mulligan) is playing now.
 * The game is remembered as soon as it starts, so a reload halfway through does not start it over.
 */
export function useOpening(game: string | null) {
  // Read once per game during render, so the mulligan panel never shows for a frame before the opening.
  const fresh = useMemo(() => (game && !seenGames().includes(game) ? game : null), [game]);
  const [ended, setEnded] = useState<string | null>(null);
  useEffect(() => {
    if (fresh) rememberGame(fresh);
  }, [fresh]);
  return { active: fresh !== null && ended !== fresh, end: () => setEnded(fresh) };
}

type Phase = "show" | "fly" | "order";

/**
 * When each phase begins and when the opening ends (ms), counted from when the art is ready. With reduced
 * motion the cards do not travel: they fade out in the middle while the table's own cards fade in.
 */
const TIMES = { full: { fly: 900, order: 1350, end: 2050 }, reduced: { fly: 800, order: 1100, end: 1750 } };
/** The longest the opening waits for battlefield art the browser has not seen yet (it fades in if later). */
const ART_WAIT = 450;

type Place = { left: number; top: number; width: number; height: number };

/** Where each battlefield card lies on the table, relative to `box`. */
function measure(fields: TableBattlefield[], box: DOMRect) {
  const places: Record<string, Place> = {};
  for (const bf of fields) {
    const r = document.querySelector(`.field[data-oid="${CSS.escape(bf.battlefieldObjectId)}"] .field__card`)?.getBoundingClientRect();
    if (r?.width) places[bf.battlefieldObjectId] = { left: r.left - box.left, top: r.top - box.top, width: r.width, height: r.height };
  }
  return places;
}

export function OpeningReveal({
  battlefields,
  meId,
  oppName,
  order,
  orderMine,
  onDone,
}: {
  battlefields: TableBattlefield[];
  meId: string;
  oppName: string;
  /** Who takes the first turn, worded as on the mulligan panel. */
  order?: string;
  orderMine: boolean;
  onDone: () => void;
}) {
  const reduced = useReducedMotion() ?? false;
  const times = reduced ? TIMES.reduced : TIMES.full;
  const fields = battlefields.filter((bf) => bf.cardNo);
  const [phase, setPhase] = useState<Phase>("show");
  // The large cards come up once there is a picture for each, or after a short wait. The small one will do, which the room
  // has fetched already: they turn sharp when the originals come.
  const arts = fields.flatMap((bf) => (bf.cardNo !== BLANK_BATTLEFIELD && cardInfo(bf.cardNo)?.image) || []).map((src) => (artLoaded(src) ? src : smallArt(src)));
  const [ready, setReady] = useState(() => arts.every(artLoaded));
  const root = useRef<HTMLDivElement>(null);
  const [places, setPlaces] = useState<Record<string, Place>>({});
  const done = useRef(onDone);
  done.current = onDone;
  // While the opening fades out the mulligan panel is already up and takes clicks and keys.
  const present = useIsPresent();
  const live = useRef(present);
  live.current = present;

  const remeasure = () => {
    const box = root.current?.getBoundingClientRect();
    if (box) setPlaces(measure(fields, box));
  };
  // Measured before the first paint for the large cards' shape, and again as they leave, in case the table moved.
  useLayoutEffect(remeasure, []); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    if (ready) return;
    let left = arts.length;
    for (const src of arts) {
      const img = new Image();
      img.onload = () => {
        markArtLoaded(src);
        if (--left === 0) setReady(true);
      };
      img.onerror = () => --left === 0 && setReady(true);
      img.src = src;
    }
    const t = setTimeout(() => setReady(true), ART_WAIT);
    return () => clearTimeout(t);
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    if (!ready) return;
    const timers = [
      setTimeout(() => {
        remeasure();
        setPhase("fly");
      }, times.fly),
      setTimeout(() => setPhase("order"), times.order),
      setTimeout(() => done.current(), times.end),
    ];
    return () => timers.forEach(clearTimeout);
  }, [ready]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    // A click anywhere ends it; on the board the click lands on the opening itself and does nothing else.
    const onClick = () => {
      if (live.current) done.current();
    };
    // Any plain key ends it too and goes no further (Space would otherwise press the dock's button).
    const onKey = (e: KeyboardEvent) => {
      if (!live.current || e.metaKey || e.ctrlKey || e.altKey) return;
      e.stopPropagation();
      e.preventDefault();
      done.current();
    };
    window.addEventListener("click", onClick, true);
    window.addEventListener("keydown", onKey, true);
    return () => {
      window.removeEventListener("click", onClick, true);
      window.removeEventListener("keydown", onKey, true);
    };
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  // The large cards keep the shape of the cards on the table, so the trip there only scales them evenly.
  const first = Object.values(places)[0];
  const ratio = first ? first.width / first.height : 1.398;
  const big = `min(42cqw, ${Math.round(58 * ratio)}cqh, 520px)`;
  const landed = phase === "order";
  // Who goes first is said between the two battlefields where they now lie (the board's middle has the dock beside it).
  const [a, b] = fields.map((bf) => places[bf.battlefieldObjectId]).filter(Boolean).sort((x, y) => x.left - y.left);
  const between: CSSProperties | undefined =
    a && b ? { position: "absolute", left: (a.left + a.width + b.left) / 2, top: a.top + a.height / 2, translate: "-50% -50%" } : undefined;

  return (
    <motion.div
      ref={root}
      className={`opening opening--${phase}${reduced ? " opening--still" : ""}${present ? "" : " is-leaving"}`}
      exit={{ opacity: 0, transition: { duration: 0.2 } }}
    >
      <motion.div
        className="opening__scrim"
        initial={{ opacity: 0 }}
        animate={{ opacity: phase === "show" ? 1 : 0 }}
        transition={{ duration: phase === "show" ? 0.25 : 0.4 }}
      />
      {ready && (
        <div className="opening__fields">
          {fields.map((bf, i) => {
            const info = cardInfo(bf.cardNo);
            const mine = bf.zonePlayerId === meId;
            const place = places[bf.battlefieldObjectId];
            // Leaving, the card takes its place on the table and motion's layout animation carries it there.
            const travel = phase !== "show" && place && !reduced;
            const style = (
              travel
                ? { position: "absolute", left: place.left, top: place.top, width: place.width, height: place.height, borderRadius: 10 }
                : { width: big, aspectRatio: `${ratio}`, borderRadius: 16 }
            ) as CSSProperties;
            const shown = reduced ? phase === "show" : !landed;
            return (
              <div className="opening__field" key={bf.battlefieldObjectId}>
                {/* Holds the card's room while it travels, so its owner's name fades where it was. */}
                {travel && <div style={{ width: big, aspectRatio: `${ratio}` }} />}
                <motion.div
                  layout
                  className={`opening__card${bf.cardNo === BLANK_BATTLEFIELD ? " is-blank" : ""}`}
                  style={style}
                  initial={reduced ? { opacity: 0 } : { opacity: 0, scale: 0.86, y: 28 }}
                  animate={{ opacity: shown ? 1 : 0, scale: 1, y: 0 }}
                  transition={{
                    layout: { duration: 0.45, ease: [0.45, 0, 0.2, 1] },
                    opacity: shown ? { duration: 0.3, delay: i * 0.12 } : { duration: reduced ? 0.3 : 0.15 },
                    default: { duration: 0.4, delay: i * 0.12, ease: [0.2, 0.8, 0.2, 1] },
                  }}
                >
                  {bf.cardNo !== BLANK_BATTLEFIELD && info?.image ? (
                    <Art src={info.image} className="opening__art" large fallback={<span className="opening__fallback">{info?.name ?? bf.cardNo}</span>} />
                  ) : (
                    <span className="opening__fallback">{info?.name ?? ""}</span>
                  )}
                </motion.div>
                <motion.p
                  className={`opening__owner ${mine ? "is-mine" : "is-theirs"}`}
                  initial={{ opacity: 0 }}
                  animate={{ opacity: phase === "show" ? 1 : 0 }}
                  transition={phase === "show" ? { duration: 0.3, delay: 0.15 + i * 0.12 } : { duration: 0.15 }}
                >
                  {mine ? "你的战场" : `${oppName}的战场`}
                </motion.p>
              </div>
            );
          })}
        </div>
      )}
      <AnimatePresence>
        {landed && order && (
          <motion.p
            key="order"
            className={`opening__order ${orderMine ? "is-mine" : "is-theirs"}`}
            style={between}
            role="status"
            initial={reduced ? { opacity: 0 } : { opacity: 0, scale: 0.7 }}
            animate={{ opacity: 1, scale: 1 }}
            transition={reduced ? { duration: 0.25 } : { type: "spring", stiffness: 320, damping: 22 }}
          >
            {order}
          </motion.p>
        )}
      </AnimatePresence>
    </motion.div>
  );
}
