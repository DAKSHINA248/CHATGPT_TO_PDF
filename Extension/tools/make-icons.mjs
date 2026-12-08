/**
 * Generates the extension icons (16/32/48/128) with no dependencies.
 *
 *   node tools/make-icons.mjs
 *
 * The mark mirrors the web app's logo: an acid rounded square with a dark
 * north-east arrow. Drawn with 8x supersampling, encoded as RGBA PNG.
 */
import { deflateSync } from "node:zlib";
import { mkdirSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const HERE = dirname(fileURLToPath(import.meta.url));
const OUT_DIR = resolve(HERE, "..", "assets");

const ACID_TOP = [230, 255, 122];
const ACID_BOTTOM = [200, 242, 30];
const INK = [11, 11, 14];

const SIZES = [16, 32, 48, 128];
const SS = 8; // supersampling factor per axis

/* ------------------------------------------------------------------ */
/* Geometry helpers (normalised 0..1 coordinates)                      */
/* ------------------------------------------------------------------ */

function insideRoundedRect(x, y, x0, y0, x1, y1, radius) {
  if (x < x0 || x > x1 || y < y0 || y > y1) return false;
  const cx = Math.min(Math.max(x, x0 + radius), x1 - radius);
  const cy = Math.min(Math.max(y, y0 + radius), y1 - radius);
  const dx = x - cx;
  const dy = y - cy;
  return dx * dx + dy * dy <= radius * radius;
}

function distanceToSegment(px, py, ax, ay, bx, by) {
  const vx = bx - ax;
  const vy = by - ay;
  const wx = px - ax;
  const wy = py - ay;
  const len = vx * vx + vy * vy;
  const t = len === 0 ? 0 : Math.min(1, Math.max(0, (wx * vx + wy * vy) / len));
  const dx = px - (ax + t * vx);
  const dy = py - (ay + t * vy);
  return Math.hypot(dx, dy);
}

function insideCapsule(x, y, ax, ay, bx, by, radius) {
  return distanceToSegment(x, y, ax, ay, bx, by) <= radius;
}

/* The arrow is three capsules: a diagonal shaft plus two head bars. */
const SHAFT_RADIUS = 0.062;
const ARROW_PARTS = [
  // shaft
  [0.285, 0.715, 0.665, 0.335, SHAFT_RADIUS],
  // head: top bar and right bar
  [0.485, 0.275, 0.725, 0.275, SHAFT_RADIUS],
  [0.725, 0.275, 0.725, 0.515, SHAFT_RADIUS],
];

function insideArrow(x, y) {
  for (const [ax, ay, bx, by, r] of ARROW_PARTS) {
    if (insideCapsule(x, y, ax, ay, bx, by, r)) return true;
  }
  return false;
}

/* ------------------------------------------------------------------ */
/* Rendering                                                           */
/* ------------------------------------------------------------------ */

function render(size) {
  const pixels = Buffer.alloc(size * size * 4);
  const samples = SS * SS;
  const step = 1 / SS;

  for (let py = 0; py < size; py++) {
    for (let px = 0; px < size; px++) {
      let bgHits = 0;
      let arrowHits = 0;

      for (let sy = 0; sy < SS; sy++) {
        for (let sx = 0; sx < SS; sx++) {
          const x = (px + (sx + 0.5) * step) / size;
          const y = (py + (sy + 0.5) * step) / size;

          if (insideRoundedRect(x, y, 0.012, 0.012, 0.988, 0.988, 0.245)) {
            bgHits++;
            if (insideArrow(x, y)) arrowHits++;
          }
        }
      }

      if (bgHits === 0) continue;

      const bgAlpha = bgHits / samples;
      const arrowAlpha = arrowHits / samples;

      // Vertical gradient, slightly lighter at the top.
      const t = py / Math.max(1, size - 1);
      const bg = [
        Math.round(ACID_TOP[0] + (ACID_BOTTOM[0] - ACID_TOP[0]) * t),
        Math.round(ACID_TOP[1] + (ACID_BOTTOM[1] - ACID_TOP[1]) * t),
        Math.round(ACID_TOP[2] + (ACID_BOTTOM[2] - ACID_TOP[2]) * t),
      ];

      // Composite the arrow over the background.
      const mix = arrowAlpha / bgAlpha;
      const r = Math.round(bg[0] * (1 - mix) + INK[0] * mix);
      const g = Math.round(bg[1] * (1 - mix) + INK[1] * mix);
      const b = Math.round(bg[2] * (1 - mix) + INK[2] * mix);

      const offset = (py * size + px) * 4;
      pixels[offset] = r;
      pixels[offset + 1] = g;
      pixels[offset + 2] = b;
      pixels[offset + 3] = Math.round(bgAlpha * 255);
    }
  }

  return pixels;
}

/* ------------------------------------------------------------------ */
/* Minimal PNG encoder                                                 */
/* ------------------------------------------------------------------ */

const CRC_TABLE = (() => {
  const table = new Uint32Array(256);
  for (let n = 0; n < 256; n++) {
    let c = n;
    for (let k = 0; k < 8; k++) {
      c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    }
    table[n] = c >>> 0;
  }
  return table;
})();

function crc32(buffer) {
  let crc = 0xffffffff;
  for (let i = 0; i < buffer.length; i++) {
    crc = CRC_TABLE[(crc ^ buffer[i]) & 0xff] ^ (crc >>> 8);
  }
  return (crc ^ 0xffffffff) >>> 0;
}

function pngChunk(type, data) {
  const typeBuffer = Buffer.from(type, "ascii");
  const length = Buffer.alloc(4);
  length.writeUInt32BE(data.length, 0);
  const crc = Buffer.alloc(4);
  crc.writeUInt32BE(crc32(Buffer.concat([typeBuffer, data])), 0);
  return Buffer.concat([length, typeBuffer, data, crc]);
}

function encodePng(width, height, rgba) {
  const stride = width * 4;
  const raw = Buffer.alloc((stride + 1) * height);
  for (let y = 0; y < height; y++) {
    raw[y * (stride + 1)] = 0; // filter: none
    rgba.copy(raw, y * (stride + 1) + 1, y * stride, (y + 1) * stride);
  }

  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(width, 0);
  ihdr.writeUInt32BE(height, 4);
  ihdr[8] = 8; // bit depth
  ihdr[9] = 6; // RGBA
  ihdr[10] = 0;
  ihdr[11] = 0;
  ihdr[12] = 0;

  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    pngChunk("IHDR", ihdr),
    pngChunk("IDAT", deflateSync(raw, { level: 9 })),
    pngChunk("IEND", Buffer.alloc(0)),
  ]);
}

/* ------------------------------------------------------------------ */

mkdirSync(OUT_DIR, { recursive: true });

for (const size of SIZES) {
  const file = join(OUT_DIR, `icon-${size}.png`);
  writeFileSync(file, encodePng(size, size, render(size)));
  console.log(`wrote ${file}`);
}
