import { useEffect, useReducer, useState, type ComponentProps, type ReactNode, type SyntheticEvent } from "react";
import { artLoaded, fetchOriginal, markArtLoaded, smallArt } from "../game/art";

/** What the element draws by now: the original, where the small picture failed (registerArtCache). */
const drawn = (e: SyntheticEvent<HTMLImageElement>) => e.currentTarget.getAttribute("src")!;

/**
 * The address to draw a card's picture from: the small picture's, and where the card is drawn `large` the original's as
 * soon as that has arrived. It is only asked for once the small one shows, so on a slow line the card is there early
 * and turns sharp a little later.
 */
function useArt(original: string, large = false) {
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  const src = large && artLoaded(original) ? original : smallArt(original);
  const wanted = large && src !== original && artLoaded(src);
  useEffect(() => (wanted ? fetchOriginal(original, redraw) : undefined), [wanted, original]);
  return {
    src,
    onLoad: (e: SyntheticEvent<HTMLImageElement>) => {
      markArtLoaded(drawn(e));
      redraw();
    },
    // A large picture is decoded before it is swapped in; "async" could still leave the card empty for a frame.
    decoding: large ? ("sync" as const) : ("async" as const),
  };
}

type ArtProps = {
  /** The original's address (`CardInfo.image`). */
  src: string;
  className?: string;
  alt?: string;
  /** Shown when the image cannot be loaded, e.g. the card's name and cost. */
  fallback: ReactNode;
  lazy?: boolean;
  /** Drawn too wide for the small picture (game/art.ts). */
  large?: boolean;
};

/** A card image that fades in once loaded and falls back to text when the CDN fails. */
export function Art({ src: original, className = "", alt = "", fallback, lazy, large }: ArtProps) {
  const { src, onLoad, decoding } = useArt(original, large);
  const [state, setState] = useState<{ src: string; status: "wait" | "ok" | "bad" }>(() => ({ src, status: artLoaded(src) ? "ok" : "wait" }));
  // A new source starts over (the same element can be reused for another card).
  const status = state.src === src ? state.status : artLoaded(src) ? "ok" : "wait";
  if (status === "bad") return <>{fallback}</>;
  return (
    <img
      className={`${className} art art--${status}`}
      src={src}
      alt={alt}
      loading={lazy ? "lazy" : undefined}
      decoding={decoding}
      draggable={false}
      onLoad={(e) => {
        onLoad(e);
        setState({ src: drawn(e), status: "ok" });
      }}
      onError={(e) => setState({ src: drawn(e), status: "bad" })}
    />
  );
}

/** A card drawn large by a plain image: no fading in, and it hides when it cannot be loaded. */
export function LargeArt({ src = "", ...rest }: ComponentProps<"img">) {
  const art = useArt(src, true);
  return <img {...rest} {...art} />;
}
