/*
 * Hot air: the table behind it shimmers. WebGL cannot bend what the page draws, but a filter on a page element can bend
 * what lies behind that element. Where a browser has no such filters the air stays still.
 */

/** The noise repeats after so many pixels. */
const TILE = 128;
/** How far it bends what is behind it, in pixels. */
const BEND = 18;
// One tile of noise, two of them on top of each other, a piece of one tile's height out of those, moving up: it rises
// without a seam and without end.
const FILTER = `<svg width="0" height="0"><filter id="gpufx-haze" x="0" y="0" width="100%" height="100%" color-interpolation-filters="sRGB">
<feTurbulence type="fractalNoise" baseFrequency=".0234 .0156" numOctaves="2" stitchTiles="stitch" x="0" y="0" width="${TILE}" height="${TILE}"/>
<feTile x="0" y="0" width="${TILE}" height="${TILE * 2}"/>
<feOffset x="0" y="0" width="${TILE}" height="${TILE}"/>
<feTile result="air"/>
<feDisplacementMap in="SourceGraphic" in2="air" scale="${BEND}" xChannelSelector="R" yChannelSelector="G"/></filter></svg>`;

/** All of it shares one filter: in each frame it bends as much as the hottest needs. */
const heat = { at: 0, most: 0 };

export class Haze {
  private el = document.createElement("div");
  private filter: Element;

  constructor(
    host: HTMLElement,
    private layer: { readonly spare: boolean },
  ) {
    if (!host.querySelector("#gpufx-haze")) host.insertAdjacentHTML("beforeend", FILTER);
    this.filter = host.querySelector("#gpufx-haze")!;
    this.el.className = "gpufx__haze";
    host.append(this.el);
  }

  /** Around a point of the table at `now` seconds; `strong` from 0 to 1. */
  show(x: number, y: number, w: number, h: number, now: number, strong: number) {
    // It costs more than all the rest together.
    if (this.layer.spare) return this.remove();
    Object.assign(this.el.style, { width: `${w}px`, height: `${h}px`, transform: `translate(${x - w / 2}px, ${y - h / 2}px)` });
    if (heat.at !== now) Object.assign(heat, { at: now, most: 0 });
    if (strong <= heat.most) return;
    heat.most = strong;
    this.filter.querySelector("feOffset")!.setAttribute("dy", String(-((now * 110) % TILE)));
    this.filter.querySelector("feDisplacementMap")!.setAttribute("scale", String(BEND * strong));
  }

  remove() {
    this.el.remove();
  }
}
