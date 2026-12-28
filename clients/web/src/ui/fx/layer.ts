import { motionSpeed } from "../../game/motion";
import { LOOKS } from "./looks";
import { FINISH, LARGER, NOISE, QUAD, SMALLER, SPECK, SPECK_LOOK } from "./shaders";

/*
 * The effects layer: one canvas over the whole page, drawn by the graphics card. It knows nothing about cards or rules;
 * the effects say what is to be seen. While nothing plays it is taken off the page and no frame runs.
 */

export type Look = keyof typeof LOOKS;
export type Values = Record<string, number | readonly number[] | WebGLTexture>;
export type Rgb = readonly [number, number, number];

/** What a speck is (shaders.ts, SPECK_LOOK). */
export const KIND = { spark: 0, ember: 1, smoke: 2, ash: 3, fire: 4, glint: 5, leaf: 6, stone: 7 } as const;
/** These cover what is below them, the others only add light. */
const COVERS: readonly string[] = ["smoke", "ash", "leaf", "stone"];
export type Speck = {
  kind: keyof typeof KIND;
  x: number;
  y: number;
  /** CSS pixels per second, slowed by `drag`; `fall` pulls it down, or up below 0. */
  vx: number;
  vy: number;
  drag?: number;
  fall?: number;
  /** Seconds. */
  life: number;
  wait?: number;
  /** Half its width at the start and at the end. */
  size: number;
  grown?: number;
  tint?: Rgb;
  /** How far it strays from its way. */
  stray?: number;
};

/**
 * One thing to be seen; `now` is the layer's clock in seconds. False once it is over. `slight`: so short and so often
 * that it says nothing about the device: what is late then is late for the new board.
 */
export type Effect = { frame(now: number, layer: Layer): boolean; end?(): void; slight?: boolean };

type Program = { id: WebGLProgram; at: Map<string, WebGLUniformLocation | null> };
type Target = { texture: WebGLTexture; buffer: WebGLFramebuffer; w: number; h: number };

const SPECKS = 3000;
const FIELDS = 16;
const GLOW_STEPS = 5;
/** The canvas has at most so many pixels: glow is soft, and a 4K screen need not be filled one to one. */
const MOST_PIXELS = matchMedia("(pointer: coarse)").matches ? 1_300_000 : 2_400_000;
const SPARE_PIXELS = 700_000;

export class Layer {
  readonly canvas = document.createElement("canvas");
  /** Seconds that have passed for the effects; it runs twice as fast at 动画速度 快. */
  now = 0;
  /** Where the camera is: the point it closes in on and how much, and how far the table is shaken (camera.ts). */
  view = { x: 0, y: 0, zoom: 1, dx: 0, dy: 0 };
  /** For a device that is slow with all of it: fewer pixels, half the specks, no hot air. */
  spare = false;
  /** Told how long each frame took to come, and when it came, in milliseconds; not of those with only slight effects. */
  onFrame: (gap: number, at: number) => void = () => {};
  /** Told when it cannot draw: no memory for the pictures, or anything else that goes wrong in a frame. */
  onFail: (why: unknown) => void = () => {};
  private gl: WebGL2RenderingContext;
  private programs = new Map<string, Program>();
  private effects: Effect[] = [];
  private specks = new Float32Array(SPECKS * FIELDS);
  /** From here on looks for a place for the next speck; behind `out` there are none. */
  private next = 0;
  private out = 0;
  private fresh = false;
  /** Until when there are specks that cover something. */
  private coverUntil = 0;
  private aliveUntil = 0;
  private speckBuffer: WebGLBuffer;
  private quads: WebGLVertexArrayObject;
  private instances: WebGLVertexArrayObject;
  private noise!: WebGLTexture;
  private scene: Target | null = null;
  private glow: Target[] = [];
  private page: [number, number] = [0, 0];
  private frameId = 0;
  private last = 0;
  /** Where the page was scrolled to when the canvas came up: all places are kept as they were then. */
  private top = 0;

  /** Null where the browser has no WebGL2 or cannot draw into the kind of picture the glow needs. */
  static create(host: HTMLElement): Layer | null {
    try {
      return new Layer(host);
    } catch {
      return null;
    }
  }

  private constructor(private host: HTMLElement) {
    const gl = this.canvas.getContext("webgl2", { alpha: true, antialias: false, depth: false, stencil: false });
    if (!gl || !(gl.getExtension("EXT_color_buffer_float") || gl.getExtension("EXT_color_buffer_half_float"))) throw new Error("no WebGL2");
    this.gl = gl;
    const corners = gl.createBuffer();
    this.quads = gl.createVertexArray();
    this.instances = gl.createVertexArray();
    this.speckBuffer = gl.createBuffer();
    for (const vao of [this.quads, this.instances]) {
      gl.bindVertexArray(vao);
      gl.bindBuffer(gl.ARRAY_BUFFER, corners);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
      gl.enableVertexAttribArray(0);
      gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    }
    gl.bindBuffer(gl.ARRAY_BUFFER, this.speckBuffer);
    gl.bufferData(gl.ARRAY_BUFFER, this.specks, gl.DYNAMIC_DRAW);
    for (let i = 0; i < 4; i++) {
      gl.enableVertexAttribArray(1 + i);
      gl.vertexAttribPointer(1 + i, 4, gl.FLOAT, false, FIELDS * 4, i * 16);
      gl.vertexAttribDivisor(1 + i, 1);
    }
    for (const [name, look] of Object.entries({ ...LOOKS, noise: NOISE, smaller: SMALLER, larger: LARGER, finish: FINISH })) this.compile(name, QUAD, look);
    this.compile("speck", SPECK, SPECK_LOOK);
    this.makeNoise();
    this.warm();
  }

  private compile(name: string, vertex: string, look: string) {
    const gl = this.gl;
    const id = gl.createProgram();
    for (const [type, source] of [[gl.VERTEX_SHADER, vertex], [gl.FRAGMENT_SHADER, look]] as const) {
      const shader = gl.createShader(type)!;
      gl.shaderSource(shader, source);
      gl.compileShader(shader);
      gl.attachShader(id, shader);
    }
    for (const [i, attribute] of ["aCorner", "aFrom", "aLife", "aLook", "aTint"].entries()) gl.bindAttribLocation(id, i, attribute);
    gl.linkProgram(id);
    this.programs.set(name, { id, at: new Map() });
  }

  private use(name: string, values: Values) {
    const gl = this.gl;
    const program = this.programs.get(name)!;
    gl.useProgram(program.id);
    let unit = 0;
    for (const [key, value] of Object.entries(values)) {
      if (!program.at.has(key)) program.at.set(key, gl.getUniformLocation(program.id, key));
      const at = program.at.get(key)!;
      if (typeof value === "number") gl.uniform1f(at, value);
      else if (Array.isArray(value)) value.length === 2 ? gl.uniform2fv(at, value) : value.length === 3 ? gl.uniform3fv(at, value) : gl.uniform4fv(at, value);
      else {
        gl.activeTexture(gl.TEXTURE0 + unit);
        gl.bindTexture(gl.TEXTURE_2D, value as WebGLTexture);
        gl.uniform1i(at, unit++);
      }
    }
  }

  private target(w: number, h: number, format: number): Target {
    const gl = this.gl;
    const texture = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, texture);
    gl.texStorage2D(gl.TEXTURE_2D, 1, format, w, h);
    for (const [k, v] of [[gl.TEXTURE_MIN_FILTER, gl.LINEAR], [gl.TEXTURE_MAG_FILTER, gl.LINEAR], [gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE], [gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE]]) gl.texParameteri(gl.TEXTURE_2D, k, v);
    const buffer = gl.createFramebuffer();
    gl.bindFramebuffer(gl.FRAMEBUFFER, buffer);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0);
    if (gl.checkFramebufferStatus(gl.FRAMEBUFFER) !== gl.FRAMEBUFFER_COMPLETE) throw new Error("no float target");
    return { texture, buffer, w, h };
  }

  private makeNoise() {
    const gl = this.gl;
    const { texture } = this.target(256, 256, gl.RGBA8);
    gl.viewport(0, 0, 256, 256);
    gl.bindVertexArray(this.quads);
    this.whole("noise", {});
    gl.bindTexture(gl.TEXTURE_2D, texture);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.REPEAT);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.REPEAT);
    this.noise = texture;
  }

  /** Every program draws once now, or the first effect of a match would stutter while they are made ready. */
  private warm() {
    const gl = this.gl;
    this.target(4, 4, gl.RGBA16F);
    gl.viewport(0, 0, 4, 4);
    gl.bindVertexArray(this.quads);
    for (const name of this.programs.keys()) if (name !== "speck") this.whole(name, name === "noise" ? {} : { [name === "smaller" || name === "larger" || name === "finish" ? "uFrom" : "uNoise"]: this.noise });
    if (gl.getError()) throw new Error("the effects do not draw here");
  }

  /** A quad over all of the target. */
  private whole(name: string, values: Values) {
    this.use(name, { uPage: [2, -2], uAt: [1, -1], uHalf: [1, 1], uTurn: 0, uZoom: [0, 0, 1], uShake: [0, 0], ...values });
    this.gl.drawArrays(this.gl.TRIANGLE_STRIP, 0, 4);
  }

  private fit() {
    const page: [number, number] = [window.innerWidth, window.innerHeight];
    const scale = Math.min(window.devicePixelRatio, Math.sqrt((this.spare ? SPARE_PIXELS : MOST_PIXELS) / (page[0] * page[1])));
    const [w, h] = page.map((n) => Math.round(n * scale));
    this.page = page;
    if (this.scene?.w === w && this.scene.h === h) return;
    const gl = this.gl;
    const old = [this.scene, ...this.glow];
    // Should there be no room for the new ones, the next to ask starts from nothing.
    this.scene = null;
    this.glow = [];
    for (const t of old) {
      if (!t) continue;
      gl.deleteTexture(t.texture);
      gl.deleteFramebuffer(t.buffer);
    }
    Object.assign(this.canvas, { width: w, height: h });
    this.scene = this.target(w, h, gl.RGBA16F);
    this.glow = Array.from({ length: this.spare ? GLOW_STEPS - 1 : GLOW_STEPS }, (_, i) => this.target(Math.max(1, w >> (i + 1)), Math.max(1, h >> (i + 1)), gl.RGBA16F));
    if (gl.getError()) throw new Error("no memory for the effects");
  }

  /** What plays keeps the layer going. One that goes `first` runs before all others in every frame. */
  play(effect: Effect, first = false) {
    this.effects[first ? "unshift" : "push"](effect);
    if (this.frameId) return;
    this.top = window.scrollY;
    this.host.style.setProperty("--scrolled", "0px");
    this.host.append(this.canvas);
    this.last = performance.now();
    this.frameId = requestAnimationFrame(this.tick);
  }

  /** Those of them that still play. */
  playing<E extends Effect>(effects: E[]) {
    return effects.filter((e) => this.effects.includes(e));
  }

  /** Ends everything at once: the layer is empty. */
  stop() {
    cancelAnimationFrame(this.frameId);
    this.frameId = 0;
    this.aliveUntil = this.coverUntil = 0;
    this.specks.fill(0);
    this.next = this.out = 0;
    for (const e of this.effects.splice(0)) e.end?.();
    this.canvas.remove();
  }

  dispose() {
    this.stop();
    this.gl.getExtension("WEBGL_lose_context")?.loseContext();
  }

  /** Draws one of the looks around a point of the page; `half` is half its width and height, in CSS pixels. */
  draw(look: Look, x: number, y: number, half: readonly [number, number], values: Values, turn = 0) {
    this.use(look, { uPage: this.page, uAt: [x, y], uHalf: half, uTurn: turn, ...this.camera(), uTime: this.now, uSeed: 0, uNoise: this.noise, ...values });
    this.gl.drawArrays(this.gl.TRIANGLE_STRIP, 0, 4);
  }

  /** The same over the whole page, which the camera does not move. */
  cover(look: Look, values: Values) {
    const [w, h] = this.page;
    this.draw(look, w / 2, h / 2, [w / 2, h / 2], { uZoom: [0, 0, 1], uShake: [0, 0], ...values });
  }

  /** How far the page has been scrolled since: a phone held sideways does not show all of the table. */
  get scrolled() {
    return this.frameId ? this.top - window.scrollY : 0;
  }

  private camera = () => ({ uZoom: [this.view.x, this.view.y, this.view.zoom], uShake: [this.view.dx, this.view.dy + this.scrolled] });

  /** Lets a speck go. When all of them are out, one gives way. */
  speck({ kind, x, y, vx, vy, drag = 2, fall = 0, life, wait = 0, size, grown = size, tint = [1, 1, 1], stray = 0 }: Speck) {
    if (this.spare && Math.random() < 0.5) return;
    const born = this.now + wait;
    while (this.next < SPECKS && this.alive(this.next)) this.next++;
    const at = this.next < SPECKS ? this.next : Math.floor(Math.random() * SPECKS);
    this.specks.set([x, y, vx, vy, born, life, drag, fall, size, grown, Math.random(), KIND[kind], ...tint, stray], at * FIELDS);
    this.out = Math.max(this.out, at + 1);
    this.aliveUntil = Math.max(this.aliveUntil, born + life);
    if (COVERS.includes(kind)) this.coverUntil = Math.max(this.coverUntil, born + life);
    this.fresh = true;
  }

  private alive = (i: number) => this.specks[i * FIELDS + 4] + this.specks[i * FIELDS + 5] > this.now;

  /** A picture of single numbers from 0 to 1, `w` across. */
  picture(data: Float32Array, w: number): WebGLTexture {
    const gl = this.gl;
    const texture = gl.createTexture();
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, texture);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.R16F, w, data.length / w, 0, gl.RED, gl.FLOAT, data);
    for (const [k, v] of [[gl.TEXTURE_MIN_FILTER, gl.LINEAR], [gl.TEXTURE_MAG_FILTER, gl.LINEAR], [gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE], [gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE]]) gl.texParameteri(gl.TEXTURE_2D, k, v);
    // Asked for here and in fit() only: the page waits for the answer.
    if (gl.getError()) throw new Error("no memory for a picture");
    return texture;
  }
  drop(picture: WebGLTexture) {
    this.gl.deleteTexture(picture);
  }

  /** One frame. What goes wrong in it is the end of the effects, never of the page. */
  private tick = (at: number) => {
    const gap = Math.max(0, at - this.last);
    this.last = at;
    const slight = this.effects.length > 0 && this.effects.every((e) => e.slight);
    try {
      this.step(gap);
    } catch (why) {
      return this.onFail(why);
    }
    // Last, as it may be the end of this layer.
    if (!slight) this.onFrame(gap, at);
  };

  private step(gap: number) {
    this.now += (gap / 1000) * (motionSpeed() === "fast" ? 2 : 1);
    this.next = 0;
    this.fit();
    this.host.style.setProperty("--scrolled", `${this.scrolled}px`);
    const gl = this.gl;
    const scene = this.scene!;
    gl.bindFramebuffer(gl.FRAMEBUFFER, scene.buffer);
    gl.viewport(0, 0, scene.w, scene.h);
    gl.clearColor(0, 0, 0, 0);
    gl.clear(gl.COLOR_BUFFER_BIT);
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    // What covers goes below what shines, but its specks are only known once the effects have run: they show a frame later.
    if (this.now < this.coverUntil) this.drawSpecks(1);
    gl.bindVertexArray(this.quads);
    const run = (effects: Effect[]) => effects.filter((e) => !e.frame(this.now, this));
    const before = [...this.effects];
    const over = run(before);
    // What begins as another ends is there at once: a ball and its blow leave no dark frame between them.
    over.push(...run(this.effects.filter((e) => !before.includes(e))));
    this.drawSpecks(0);
    this.finish();
    for (const e of over) {
      this.effects.splice(this.effects.indexOf(e), 1);
      e.end?.();
    }
    if (this.effects.length || this.now < this.aliveUntil) this.frameId = requestAnimationFrame(this.tick);
    else this.stop();
  }

  private drawSpecks(covering: number) {
    const gl = this.gl;
    while (this.out && !this.alive(this.out - 1)) this.out--;
    if (!this.out) return;
    if (this.fresh) {
      gl.bindBuffer(gl.ARRAY_BUFFER, this.speckBuffer);
      gl.bufferSubData(gl.ARRAY_BUFFER, 0, this.specks, 0, this.out * FIELDS);
      this.fresh = false;
    }
    gl.bindVertexArray(this.instances);
    this.use("speck", { uPage: this.page, ...this.camera(), uTime: this.now, uCover: covering, uNoise: this.noise });
    gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, this.out);
  }

  /** The glow around all that shines, and both together on the canvas. */
  private finish() {
    const gl = this.gl;
    const into = (t: Target | null, name: string, values: Values) => {
      gl.bindFramebuffer(gl.FRAMEBUFFER, t?.buffer ?? null);
      gl.viewport(0, 0, t?.w ?? this.canvas.width, t?.h ?? this.canvas.height);
      this.whole(name, values);
    };
    gl.bindVertexArray(this.quads);
    gl.disable(gl.BLEND);
    const steps = [this.scene!, ...this.glow];
    for (let i = 1; i < steps.length; i++) into(steps[i], "smaller", { uFrom: steps[i - 1].texture, uStep: [0.5 / steps[i].w, 0.5 / steps[i].h] });
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE);
    for (let i = steps.length - 1; i > 1; i--) into(steps[i - 1], "larger", { uFrom: steps[i].texture, uStep: [0.5 / steps[i].w, 0.5 / steps[i].h], uShare: 0.85 });
    gl.disable(gl.BLEND);
    into(null, "finish", { uFrom: this.scene!.texture, uGlow: this.glow[0].texture, uGlowing: 0.3 });
  }
}
