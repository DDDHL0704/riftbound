// The account key a player signs in with, worked out from their name and password on this device.
// Only the key goes to the server (which keeps a hash of it), so the password itself never leaves the page.
// PBKDF2-HMAC-SHA256 is written out here because the game is served over plain http, where browsers
// withhold crypto.subtle. The name is the salt, so two players with the same password get different keys.

const ITERATIONS = 100_000;

const K = Uint32Array.from([
  0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5, 0xd807aa98, 0x12835b01,
  0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174, 0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc,
  0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da, 0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147,
  0x06ca6351, 0x14292967, 0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
  0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070, 0x19a4c116, 0x1e376c08,
  0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3, 0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208,
  0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
]);
const IV = Uint32Array.from([0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19]);
const W = new Uint32Array(64);

/** One SHA-256 block (16 big-endian words) folded into the running state `h`. */
function compress(h: Uint32Array, block: Uint32Array) {
  W.set(block);
  for (let i = 16; i < 64; i++) {
    const x = W[i - 15];
    const y = W[i - 2];
    const s0 = ((x >>> 7) | (x << 25)) ^ ((x >>> 18) | (x << 14)) ^ (x >>> 3);
    const s1 = ((y >>> 17) | (y << 15)) ^ ((y >>> 19) | (y << 13)) ^ (y >>> 10);
    W[i] = W[i - 16] + s0 + W[i - 7] + s1;
  }
  let a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], k = h[7];
  for (let i = 0; i < 64; i++) {
    const t1 = (k + (((e >>> 6) | (e << 26)) ^ ((e >>> 11) | (e << 21)) ^ ((e >>> 25) | (e << 7))) + ((e & f) ^ (~e & g)) + K[i] + W[i]) | 0;
    const t2 = ((((a >>> 2) | (a << 30)) ^ ((a >>> 13) | (a << 19)) ^ ((a >>> 22) | (a << 10))) + ((a & b) ^ (a & c) ^ (b & c))) | 0;
    k = g;
    g = f;
    f = e;
    e = (d + t1) | 0;
    d = c;
    c = b;
    b = a;
    a = (t1 + t2) | 0;
  }
  h[0] += a;
  h[1] += b;
  h[2] += c;
  h[3] += d;
  h[4] += e;
  h[5] += f;
  h[6] += g;
  h[7] += k;
}

/** SHA-256 of `data`, continued from `start` after `before` bytes were already hashed into it. */
function hashFrom(start: Uint32Array, before: number, data: Uint8Array) {
  const h = Uint32Array.from(start);
  const padded = new Uint8Array((data.length + 72) & ~63);
  padded.set(data);
  padded[data.length] = 0x80;
  const view = new DataView(padded.buffer);
  const bits = (before + data.length) * 8;
  view.setUint32(padded.length - 8, Math.floor(bits / 2 ** 32));
  view.setUint32(padded.length - 4, bits >>> 0);
  const block = new Uint32Array(16);
  for (let at = 0; at < padded.length; at += 64) {
    for (let i = 0; i < 16; i++) block[i] = view.getUint32(at + i * 4);
    compress(h, block);
  }
  return h;
}

function bytes(words: Uint32Array) {
  const out = new Uint8Array(words.length * 4);
  const view = new DataView(out.buffer);
  words.forEach((w, i) => view.setUint32(i * 4, w));
  return out;
}

/** PBKDF2-HMAC-SHA256 with one 32-byte output block, as lowercase hex. */
export function pbkdf2Sha256(password: string, salt: string, iterations: number) {
  const encoder = new TextEncoder();
  let key = encoder.encode(password);
  if (key.length > 64) key = bytes(hashFrom(IV, 0, key));
  // HMAC's two keyed starting points are hashed once and reused for every round.
  const pad = (fill: number) => {
    const block = new Uint8Array(64).fill(fill);
    key.forEach((b, i) => (block[i] ^= b));
    return startFrom(block);
  };
  const inner = pad(0x36);
  const outer = pad(0x5c);
  const saltBlock = new Uint8Array([...encoder.encode(salt), 0, 0, 0, 1]);
  let u = hashFrom(outer, 64, bytes(hashFrom(inner, 64, saltBlock)));
  const result = Uint32Array.from(u);
  // Later rounds hash exactly 32 bytes after a 64-byte key block, so each is one padded block per side.
  const innerBlock = new Uint32Array(16);
  const outerBlock = new Uint32Array(16);
  innerBlock[8] = outerBlock[8] = 0x80000000;
  innerBlock[15] = outerBlock[15] = (64 + 32) * 8;
  const hi = new Uint32Array(8);
  const ho = new Uint32Array(8);
  for (let round = 1; round < iterations; round++) {
    innerBlock.set(u);
    hi.set(inner);
    compress(hi, innerBlock);
    outerBlock.set(hi);
    ho.set(outer);
    compress(ho, outerBlock);
    u = ho;
    for (let i = 0; i < 8; i++) result[i] ^= u[i];
  }
  return Array.from(bytes(result), (b) => b.toString(16).padStart(2, "0")).join("");
}

/** The state after hashing one 64-byte block, without padding (HMAC's keyed start). */
function startFrom(block: Uint8Array) {
  const h = Uint32Array.from(IV);
  const view = new DataView(block.buffer);
  const words = new Uint32Array(16);
  for (let i = 0; i < 16; i++) words[i] = view.getUint32(i * 4);
  compress(h, words);
  return h;
}

/** The key for `handle` (already trimmed and lower-cased, as the server keeps names) and `password`. */
export function accountKey(handle: string, password: string) {
  return pbkdf2Sha256(password, `riftbound-account:${handle}`, ITERATIONS);
}
