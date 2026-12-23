import { cardInfo } from "./cards";

/*
 * Card art comes from an external CDN. Images the player is about to see are fetched ahead in the
 * background, a few at a time, and a shared set records which ones have arrived so a card that
 * mounts later can show its art at once instead of fading in again.
 *
 * An original is 744 pixels wide and 80 to 700 KB. Lists, the hand and the table draw a card some 170 px wide at
 * most, from a small version the CDN makes at about a tenth of the download. Only a card drawn larger takes the
 * original (`large` in ui/Art.tsx).
 */

const CARD_ART = "https://cdn.playloltcg.com/lol/card/";
const SCALED = "?imageMogr2/thumbnail/";
/** Screen pixels for each CSS pixel, as the page was opened. */
const RATIO = globalThis.devicePixelRatio ?? 1;

/**
 * How wide the small pictures are. One size for all places, as the CDN is slow the first time anyone asks for a size:
 * 340 pixels cover 170 px on a 2x screen one to one, and still read well at the 199 px a deck list reaches in a
 * window as wide as a tablet. On a phone's 3x screen their text would blur.
 */
export const smallWidth = (ratio: number) => (ratio > 2.5 ? 600 : 340);
const SMALL = smallWidth(RATIO);

/**
 * Whether a card of 180 to 220 px (the mulligan, the draft, a pile, a battlefield in a big window) needs its original:
 * on a 2x screen only. Below that the small picture still covers it, and a phone draws these cards smaller.
 */
export const midsizeIsLarge = (ratio: number) => ratio > 1.5 && ratio <= 2.5;
export const MIDSIZE_LARGE = midsizeIsLarge(RATIO);

/** Originals whose small version did not come. */
const noSmall = new Set<string>();

/** The small version of a card's picture; any other address stays as it is, and so does one whose small version failed. */
export const smallArt = (url: string) =>
  url.startsWith(CARD_ART) && !url.includes("?") && !noSmall.has(url) ? `${url}${SCALED}${SMALL}x/format/webp/quality/80` : url;

/**
 * A picture did not come: for a small version, the original to take instead, now and wherever that card is drawn until
 * the page is loaded again; null for any other address.
 */
export function smallFailed(url: string) {
  if (!url.includes(SCALED)) return null;
  const original = url.slice(0, url.indexOf(SCALED));
  noSmall.add(original);
  return original;
}

const loaded = new Set<string>();
const queued = new Set<string>();
const waiting: string[] = [];
let active = 0;
const PARALLEL = 6;

export const artLoaded = (src: string) => loaded.has(src);
export const markArtLoaded = (src: string) => void loaded.add(src);

function pump() {
  while (active < PARALLEL && waiting.length) {
    const src = waiting.shift()!;
    active++;
    const img = new Image();
    img.decoding = "async";
    const done = (ok: boolean) => {
      if (ok) loaded.add(src);
      active--;
      pump();
    };
    img.onload = () => done(true);
    img.onerror = () => {
      const original = smallFailed(src);
      if (original) enqueue(original);
      done(false);
    };
    img.src = src;
  }
}

function enqueue(src: string) {
  if (loaded.has(src) || queued.has(src)) return;
  queued.add(src);
  waiting.push(src);
}

/** Starts fetching these cards' small pictures, then the originals of cards about to be drawn `large`. What has loaded is skipped. */
export function preloadArt(cardNos: Iterable<string | null | undefined>, large = false) {
  const originals = [...cardNos].flatMap((no) => cardInfo(no)?.image || []);
  for (const src of [...originals.map(smallArt), ...(large ? originals : [])]) enqueue(src);
  pump();
}

/**
 * Fetches an original and decodes it before `done`, so it takes the small picture's place without a blank frame.
 * The returned function gives it up: a pointer passing over ten cards must not leave ten downloads running.
 */
export function fetchOriginal(src: string, done: () => void) {
  const img = new Image();
  img.src = src;
  img.decode().then(
    () => {
      loaded.add(src);
      done();
    },
    () => {
      /* the small picture stays */
    },
  );
  return () => void (img.src = "");
}

/** Lets the art service worker keep card images on this device between visits. */
export function registerArtCache() {
  document.addEventListener(
    "error",
    (e) => {
      const img = e.target;
      if (!(img instanceof HTMLImageElement)) return;
      // A small picture that does not come is tried once as the original; whoever draws the card only hears of
      // it when that fails too.
      const original = smallFailed(img.src);
      if (original) {
        e.stopPropagation();
        img.src = original;
        return;
      }
      // Any other card image that fails (deck tiles, previews, packs) hides instead of showing a broken icon;
      // those places all print the card's name beside the image.
      img.classList.add("img--broken");
    },
    true,
  );
  // The same element may go on to draw another card.
  document.addEventListener("load", (e) => e.target instanceof HTMLImageElement && e.target.classList.remove("img--broken"), true);
  if (!("serviceWorker" in navigator)) return;
  navigator.serviceWorker.register(`${import.meta.env.BASE_URL}art-sw.js`).catch(() => {
    /* without it images simply come from the CDN each visit */
  });
}
