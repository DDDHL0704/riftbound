/*
 * The shaders of the effects layer (layer.ts). All colours are premultiplied: light is written with no alpha, so it only
 * adds to the page below, and smoke and shade with some, so they cover it.
 */

/**
 * A quad around a point of the page, in CSS pixels; `vP` is where in it a fragment lies, from the middle, unturned.
 * `uZoom` (a point, and how much closer) and `uShake` are the camera's (camera.ts), so light moves with the table.
 */
export const QUAD = `#version 300 es
in vec2 aCorner;
uniform vec2 uPage, uAt, uHalf, uShake;
uniform vec3 uZoom;
uniform float uTurn;
out vec2 vP;
void main() {
  vP = aCorner * uHalf;
  float c = cos(uTurn), s = sin(uTurn);
  vec2 at = uAt + mat2(c, s, -s, c) * vP;
  at = (uZoom.xy + (at - uZoom.xy) * uZoom.z + uShake) / uPage * 2. - 1.;
  gl_Position = vec4(at.x, -at.y, 0., 1.);
}`;

const HEAD = `#version 300 es
precision highp float;
in vec2 vP;
out vec4 o;
uniform sampler2D uNoise;
uniform float uTime, uSeed;
/** Clouds that repeat every 1; 0 to 1, .5 on the whole. */
float cloud(vec2 p) { return texture(uNoise, p).r; }
float cloud2(vec2 p) { return texture(uNoise, p).g; }
/** What a flame looks like at a heat of 0 to 1 and more: dark red, orange, yellow, nearly white. */
vec3 flame(float h) {
  h = max(h, 0.);
  vec3 c = vec3(smoothstep(0., .45, h), pow(smoothstep(.12, 1.4, h), 1.6), pow(smoothstep(.7, 1.8, h), 2.));
  return c * (.4 + 1.9 * h * h);
}
/** How far outside a card with round corners. */
float outside(vec2 p, vec2 size, float r) {
  vec2 q = abs(p) - size + r;
  return length(max(q, 0.)) + min(max(q.x, q.y), 0.) - r;
}
`;

/** Clouds to look up instead of working them out for every pixel; they repeat without a seam. */
export const NOISE = `#version 300 es
precision highp float;
in vec2 vP;
out vec4 o;
vec2 hash(vec2 p, float k) {
  vec3 q = fract(vec3(p.xyx) * vec3(.1031, .1030, .0973) + k * .137);
  q += dot(q, q.yzx + 33.33);
  return fract((q.xx + q.yz) * q.zy) * 2. - 1.;
}
float grad(vec2 p, float n, float k) {
  vec2 i = floor(p), f = fract(p), u = f * f * f * (f * (f * 6. - 15.) + 10.);
  #define G(x, y) dot(hash(mod(i + vec2(x, y), n), k), f - vec2(x, y))
  return mix(mix(G(0, 0), G(1, 0), u.x), mix(G(0, 1), G(1, 1), u.x), u.y);
}
float clouds(vec2 p, float n, float k) {
  float sum = 0., a = 1.;
  for (int i = 0; i < 5; i++) { sum += a * grad(p * n, n, k); n *= 2.; a *= .52; k += 3.; }
  return clamp(.5 + sum * .78, 0., 1.);
}
void main() {
  vec2 p = vP * .5 + .5;
  o = vec4(clouds(p, 5., 1.), clouds(p, 9., 41.), 0., 1.);
}`;

/** Shade over the table, away from what is to be looked at. */
export const SHADE = `${HEAD}
uniform vec2 uEye;
uniform float uDark, uReach;
void main() {
  float d = length((vP - uEye) * vec2(.8, 1.)) / uReach;
  o = vec4(vec3(.012, .008, .03), 1.) * uDark * smoothstep(.25, 1.25, d);
}`;

/** Light a flame or a burst throws on the table. */
export const LIGHT = `${HEAD}
uniform vec3 uColor;
uniform float uReach;
void main() {
  float d = length(vP) / uReach;
  float l = max(1. - d, 0.);
  o = vec4(uColor * l * l * l, 0.);
}`;

/**
 * A ring of light running outwards from `uStart`, a share of its reach, and hidden by the card it comes from. `uAge` goes
 * from 0 to 1.
 */
export const RING = `${HEAD}
uniform vec3 uColor;
uniform vec2 uCard;
uniform float uReach, uAge, uStart, uCardTurn;
void main() {
  float d = length(vP) / uReach;
  vec2 way = vP / max(length(vP), 1.);
  float at = mix(uStart, .97, 1. - pow(1. - uAge, 2.6));
  float uneven = cloud(way * .23 + uSeed);
  float x = d - at + (uneven - .5) * .05 * at;
  // A sharp front, light dragging behind it, and streaks where it is torn.
  float front = exp(-pow(x / (.004 + .012 * uAge), 2.)) * (.45 + 1.3 * smoothstep(.35, .7, uneven));
  float drag = exp(min(x, 0.) / (.03 + .07 * uAge)) * step(x, 0.) * (.12 + .4 * smoothstep(.4, .8, cloud2(way * .9 + vec2(uSeed, d * .3))));
  float c = cos(-uCardTurn), s = sin(-uCardTurn);
  float card = uCard.x > 0. ? smoothstep(-1., 3., outside(mat2(c, s, -s, c) * vP, uCard, 8.)) : 1.;
  o = vec4(uColor * (front + drag) * pow(1. - uAge, 1.7) * card, 0.);
}`;

/** Beams from behind a card, which hides their root. */
export const RAYS = `${HEAD}
uniform vec3 uColor;
uniform vec2 uCard;
uniform float uReach, uCardTurn, uRound;
void main() {
  float d = length(vP) / uReach;
  vec2 way = vP / max(length(vP), 1.);
  float wide = cloud(way * .21 + vec2(uTime * .035, uSeed));
  float thin = cloud2(way * .43 - vec2(uSeed, uTime * .05));
  float beam = pow(smoothstep(.42, .86, wide), 1.6) * 1.1 + pow(smoothstep(.5, .92, thin), 2.) * .8;
  float c = cos(-uCardTurn), s = sin(-uCardTurn);
  float off = outside(mat2(c, s, -s, c) * vP, uCard, uRound);
  float fall = pow(max(1. - d, 0.), 1.7);
  float veil = exp(-max(off, 0.) / (uReach * .16));
  o = vec4(uColor * (beam * fall * 1.7 + veil * .4) * smoothstep(-1., 2., off), 0.);
}`;

/** The light on a card itself: its rim, a gleam running over its face, and a flash in the middle of it. */
export const SHINE = `${HEAD}
uniform vec3 uColor;
uniform vec2 uCard;
uniform float uRound, uRim, uGleam, uFlash;
void main() {
  float off = outside(vP, uCard, uRound);
  float inside = smoothstep(1., -1., off);
  // The glow goes outwards: the picture stays clear.
  float rim = exp(-abs(off) / 2.2) * 1.5 + exp(-abs(off) / (off > 0. ? 11. : 3.)) * .5;
  float across = dot(vP / uCard, vec2(.62, .38));
  float gleam = exp(-pow((across - mix(-1.5, 1.5, uGleam)) / .16, 2.)) + .4 * exp(-pow((across - mix(-1.8, 1.2, uGleam)) / .06, 2.));
  float flash = exp(-dot(vP / uCard, vP / uCard) * 1.1);
  o = vec4(uColor * (rim * uRim + inside * (gleam * .8 * step(.001, uGleam) * step(uGleam, .999) + flash * uFlash)), 0.);
}`;

/** A ball of fire with its tail; it flies along x. `uTail` is the tail's length for a ball of 1; the ball is `uAhead` of the middle. */
export const BALL = `${HEAD}
uniform float uSize, uTail, uHeat, uAhead;
void main() {
  vec2 q = (vP - vec2(uAhead, 0.)) / uSize;
  float back = clamp(-q.x / uTail, 0., 1.);
  vec2 flow = vec2(q.x * .085 + uTime * (.55 + .12 * uTail), q.y * .13 + uSeed);
  float n = cloud(flow) * .62 + cloud2(flow * 1.9 + vec2(uTime * .4, .37)) * .38;
  float wide = q.x > 0. ? 1. : mix(1., .22, pow(back, .7));
  float d = q.x > 0. ? length(q) : abs(q.y) / wide;
  float body = 1.06 - d + (n - .5) * mix(1.1, 3., back) - pow(back, 1.3) * 1.15;
  float heat = smoothstep(-.08, 1.05, body) * mix(1.12, .5, smoothstep(0., .8, back));
  float core = exp(-dot(q, q) * 2.6) * .8;
  float halo = exp(-length(vec2(max(q.x, 0.) + max(-q.x, 0.) * .45, q.y)) * 1.35) * .3;
  o = vec4((flame(heat * step(0., body + .08)) + flame(1.2) * core * .55 + vec3(1., .33, .07) * halo) * uHeat, 0.);
}`;

/** The burst where it hits: fire rolling outwards that breaks up and leaves smoke. `uAge` goes from 0 to 1. */
export const BOOM = `${HEAD}
uniform float uReach, uAge;
void main() {
  vec2 q = vP / uReach;
  float d = length(q);
  vec2 way = q / max(d, .001);
  float grown = 1. - exp(-7. * uAge);
  // Clouds that grow with it, themselves bent by clouds: billows instead of a ball.
  vec2 at = q * .3 / (.35 + .75 * grown) + uSeed + vec2(0., uAge * .08);
  vec2 bend = vec2(cloud(at), cloud(at + 5.3)) - .5;
  float big = cloud(at + bend * .3);
  float fine = cloud2(at * 2.1 + bend * .5 + uSeed * 1.7 + vec2(0., uAge * .1));
  float lobes = cloud(way * .19 + uSeed * 3.1);
  float rim = grown * (.34 + .62 * smoothstep(.25, .75, lobes)) * (.86 + (big - .5) * .9);
  float body = smoothstep(rim, rim * .45, d);
  float n = big * .55 + fine * .45;
  float torn = smoothstep(uAge * 1.3 - .3, uAge * 1.3 + .1, n + body * .22 - .06);
  float heat = body * torn * (.05 + n * 1.95) * mix(1.05, .45, smoothstep(.08, .6, uAge));
  float smoke = body * smoothstep(.12, .45, uAge) * (1. - smoothstep(.5, 1., uAge)) * n * .7;
  o = vec4(flame(heat) * (1. - smoothstep(.45, .85, uAge)) + vec3(.045, .03, .035) * smoke, smoke);
}`;

/**
 * What burns on a card: a bright line where it is being eaten away, sparks behind that, and flames rising from it.
 * `uMap` says when the fire comes to each place of the card (burn.ts), `uGone` how far it is; the card itself is cut by
 * the same map, so the line lies on its edge.
 */
export const BURN = `${HEAD}
uniform sampler2D uMap;
uniform vec2 uCard;
uniform float uCardTurn, uGone, uTall;
/** How long until the fire is here: below 0 it has passed. Far off the card, never. */
float until(vec2 p) {
  float c = cos(-uCardTurn), s = sin(-uCardTurn);
  vec2 at = (mat2(c, s, -s, c) * p) / uCard * .5 + .5;
  if (min(at.x, at.y) < 0. || max(at.x, at.y) > 1.) return 9.;
  return texture(uMap, at).r - uGone;
}
float front(vec2 p) {
  float u = until(p);
  return u > 8. ? 0. : exp(-pow(max(u, 0.) / .05, 2.)) * smoothstep(-.17, -.005, u);
}
void main() {
  float live = smoothstep(0., .06, uGone) * (1. - smoothstep(1., 1.16, uGone));
  float u = until(vP);
  float line = 0.;
  if (u < 8.) {
    line = exp(-pow(u / .016, 2.)) * 1.25 + exp(-pow(max(u, 0.) / .06, 2.)) * smoothstep(-.02, .0, u) * .42;
    float bits = smoothstep(.62, .8, cloud2(vP * .021 + uSeed));
    line += bits * smoothstep(-.3, -.01, u) * step(u, 0.) * .85;
  }
  float tongue = 0.;
  // Each pixel looks from a little elsewhere, or the steps would show.
  float shift = fract(52.98 * fract(dot(gl_FragCoord.xy, vec2(.0671, .00584))));
  for (int i = 0; i < 16; i++) {
    float k = (float(i) + shift) / 16.;
    float sway = (cloud(vec2(vP.x * .006 + uSeed, vP.y * .0045 + uTime * .75 + k * .12)) - .5) * 46. * k;
    tongue = max(tongue, front(vP + vec2(sway, k * uTall)) * (1. - k * .92));
  }
  float lick = cloud(vec2(vP.x * .011 + uSeed, vP.y * .0068 + uTime * 1.05)) * .6 + cloud2(vec2(vP.x * .017, vP.y * .01 + uTime * 1.5)) * .4;
  float heat = smoothstep(.25, 1.1, tongue * (.2 + lick * 1.5)) * .95;
  o = vec4((flame(heat) + flame(line)) * live, 0.);
}`;

/** Sparks, embers, flames, smoke, ash and glints. Where each one is follows from its start alone, so nothing is worked out per frame. */
export const SPECK = `#version 300 es
in vec2 aCorner;
in vec4 aFrom, aLife, aLook, aTint;
uniform vec2 uPage, uShake;
uniform vec3 uZoom;
uniform float uTime, uCover;
out vec2 vP;
out vec4 vTint;
flat out float vKind, vSeed;
out float vAge;
void main() {
  float t = uTime - aLife.x, age = t / aLife.y;
  bool covers = aLook.w > 1.5 && aLook.w < 3.5;
  if (t < 0. || age >= 1. || covers != (uCover > .5)) { gl_Position = vec4(2., 2., 0., 1.); return; }
  float drag = aLife.z, seed = aLook.z;
  vec2 at = aFrom.xy + aFrom.zw * (1. - exp(-drag * t)) / drag + vec2(0., aLife.w * t * t * .5);
  vec2 v = aFrom.zw * exp(-drag * t) + vec2(0., aLife.w * t);
  // Hot air: what floats strays from its way more and more.
  float stray = aTint.w * min(t * 1.6, 1.);
  at += stray * vec2(sin(seed * 61. + t * (2. + seed * 3.)) + .5 * sin(seed * 17. + t * 6.1), .6 * cos(seed * 43. + t * (1.7 + seed * 2.)));
  float size = mix(aLook.x, aLook.y, age);
  vec2 along = vec2(1., 0.);
  vec2 half_ = vec2(size);
  if (aLook.w < .5) {
    float speed = length(v);
    along = v / max(speed, .001);
    half_ = vec2(size + min(speed * .022, 34.), size);
  } else if (aLook.w > 1.5) {
    float a = seed * 6.28 + t * (seed - .5) * (aLook.w > 2.5 && aLook.w < 3.5 ? 9. : 2.4);
    along = vec2(cos(a), sin(a));
    if (aLook.w > 4.5) along = vec2(1., 0.);
  }
  vP = aCorner;
  if (aLook.w < .5) vP.x *= half_.x / half_.y;
  vec2 c = aCorner * half_;
  at += along * c.x + vec2(-along.y, along.x) * c.y;
  at = (uZoom.xy + (at - uZoom.xy) * uZoom.z + uShake) / uPage * 2. - 1.;
  gl_Position = vec4(at.x, -at.y, 0., 1.);
  vTint = vec4(aTint.rgb, half_.x / half_.y);
  vKind = aLook.w; vSeed = seed; vAge = age;
}`;

export const SPECK_LOOK = `${HEAD.replace("in vec2 vP;", "in vec2 vP;\nin vec4 vTint;\nflat in float vKind, vSeed;\nin float vAge;")}
void main() {
  float left = 1. - vAge;
  if (vKind < .5) {
    // A spark: a short stroke, brightest at its head.
    float x = max(abs(vP.x) - (vTint.w - 1.), 0.);
    float d = length(vec2(x, vP.y));
    float head = .35 + .65 * smoothstep(-vTint.w, vTint.w, vP.x);
    o = vec4(vTint.rgb * (exp(-d * d * 7.) * 2.4) * head * smoothstep(0., .45, left), 0.);
  } else if (vKind < 1.5) {
    // An ember: a glowing dot that flickers.
    float d = length(vP);
    float flicker = .72 + .28 * sin(uTime * (17. + vSeed * 23.) + vSeed * 50.);
    float l = exp(-d * d * 26.) * 2.6 + exp(-d * d * 5.) * .34;
    o = vec4(vTint.rgb * l * flicker * smoothstep(0., .5, left) * smoothstep(0., .06, vAge) * (1. - smoothstep(.8, 1., d)), 0.);
  } else if (vKind < 2.5) {
    // Smoke or dust.
    float d = length(vP);
    float n = cloud(vP * .19 + vSeed * 7.);
    float a = smoothstep(1., .15, d + (n - .5) * 1.3) * smoothstep(0., .12, vAge) * left * left * .5;
    o = vec4(vTint.rgb * a, a);
  } else if (vKind < 3.5) {
    // Ash: a dark flake whose rim still glows.
    vec2 q = abs(vP + (cloud(vP * .3 + vSeed) - .5) * .7);
    float off = max(q.x, q.y * 1.35) - .55;
    float a = smoothstep(.06, -.06, off) * smoothstep(0., .3, left) * .85;
    o = vec4(vec3(.05, .035, .035) * a + flame(.62) * exp(-off * off * 90.) * smoothstep(.75, .1, vAge), a);
  } else if (vKind < 4.5) {
    // A lick of fire that thins out as it cools.
    float d = length(vP);
    float n = cloud(vP * .2 + vSeed * 5. - vec2(0., uTime * .1)) * .6 + cloud2(vP * .42 + vSeed * 3.) * .4;
    float body = 1. - d - (n - .3) * (.55 + vAge * 1.5);
    float heat = smoothstep(0., .75, body) * mix(1.15, .5, vAge);
    o = vec4(flame(heat) * smoothstep(0., .25, left) * vTint.rgb, 0.);
  } else {
    // A glint: a four-pointed star.
    vec2 q = abs(vP);
    float star = exp(-q.x * q.y * 160.) * pow(max(1. - length(vP), 0.), 2.);
    float twinkle = pow(.5 + .5 * sin(uTime * (7. + vSeed * 9.) + vSeed * 40.), 2.);
    o = vec4(vTint.rgb * star * 1.7 * (.25 + twinkle) * smoothstep(0., .1, vAge) * smoothstep(0., .4, left), 0.);
  }
}`;

/** Half the size, or twice, softly: a few steps down and back up blur light far and wide. */
export const SMALLER = `#version 300 es
precision highp float;
in vec2 vP;
out vec4 o;
uniform sampler2D uFrom;
uniform vec2 uStep;
void main() {
  vec2 p = vP * .5 + .5;
  vec3 c = texture(uFrom, p).rgb * 4.;
  c += texture(uFrom, p + uStep).rgb + texture(uFrom, p - uStep).rgb;
  c += texture(uFrom, p + vec2(uStep.x, -uStep.y)).rgb + texture(uFrom, p + vec2(-uStep.x, uStep.y)).rgb;
  o = vec4(c / 8., 0.);
}`;
export const LARGER = `#version 300 es
precision highp float;
in vec2 vP;
out vec4 o;
uniform sampler2D uFrom;
uniform vec2 uStep;
uniform float uShare;
void main() {
  vec2 p = vP * .5 + .5, s = uStep;
  vec3 c = texture(uFrom, p + vec2(-s.x * 2., 0.)).rgb + texture(uFrom, p + vec2(s.x * 2., 0.)).rgb;
  c += texture(uFrom, p + vec2(0., s.y * 2.)).rgb + texture(uFrom, p + vec2(0., -s.y * 2.)).rgb;
  c += (texture(uFrom, p + s).rgb + texture(uFrom, p - s).rgb + texture(uFrom, p + vec2(s.x, -s.y)).rgb + texture(uFrom, p + vec2(-s.x, s.y)).rgb) * 2.;
  o = vec4(c / 12. * uShare, 0.);
}`;

/** The picture with its glow, held below white so that nothing glares. */
export const FINISH = `#version 300 es
precision highp float;
in vec2 vP;
out vec4 o;
uniform sampler2D uFrom, uGlow;
uniform float uGlowing;
void main() {
  vec2 p = vP * .5 + .5;
  vec4 c = texture(uFrom, p);
  vec3 x = c.rgb + texture(uGlow, p).rgb * uGlowing;
  // Only what is hottest of all turns white.
  x += max(max(x.r, max(x.g, x.b)) - 2.4, 0.) * .15;
  vec3 l = 1. - exp(-x);
  // A little grain: a wide soft glow over a dark table would show in steps.
  float grain = fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233))) * 43758.5453) - .5;
  float most = max(l.r, max(l.g, l.b));
  // Light only added to a white card would be white: the brighter it is, the more it takes the place of what is below.
  o = vec4(max(l + grain / 255. * step(.002, most), 0.), 1. - (1. - c.a) * (1. - .82 * smoothstep(.3, 1., most)));
}`;
