// Makes small sample files for the e2e seed: a GLB plate with two holes' worth of shape, a PNG picture, and shop files.
// Run: node e2e/make-files.mjs <out dir>
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { deflateSync } from "node:zlib";

const out = process.argv[2];
if (!out) throw new Error("Give an output folder");
mkdirSync(out, { recursive: true });

// Boxes in meters: [cx, cy, cz, sx, sy, sz]. A plate with two bosses, so section and measure have something to show.
const boxes = [
  [0, 0, 0, 0.2, 0.006, 0.1],
  [-0.06, 0.013, 0, 0.03, 0.02, 0.03],
  [0.06, 0.013, 0, 0.03, 0.02, 0.03],
];

function boxGeometry([cx, cy, cz, sx, sy, sz], base) {
  const pos = [];
  const nor = [];
  const idx = [];
  const faces = [
    [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
    [[-1, 0, 0], [0, 1, 0], [0, 0, -1]],
    [[0, 1, 0], [0, 0, 1], [1, 0, 0]],
    [[0, -1, 0], [0, 0, -1], [1, 0, 0]],
    [[0, 0, 1], [1, 0, 0], [0, 1, 0]],
    [[0, 0, -1], [-1, 0, 0], [0, 1, 0]],
  ];
  const half = [sx / 2, sy / 2, sz / 2];
  for (const [n, u, v] of faces) {
    const start = base + pos.length / 3;
    for (const [a, b] of [[-1, -1], [1, -1], [1, 1], [-1, 1]]) {
      for (let k = 0; k < 3; k++) pos.push([cx, cy, cz][k] + n[k] * half[k] + a * u[k] * half[k] + b * v[k] * half[k]);
      nor.push(...n);
    }
    idx.push(start, start + 1, start + 2, start, start + 2, start + 3);
  }
  return { pos, nor, idx };
}

function glb() {
  const pos = [];
  const nor = [];
  const idx = [];
  for (const b of boxes) {
    const g = boxGeometry(b, pos.length / 3);
    pos.push(...g.pos);
    nor.push(...g.nor);
    idx.push(...g.idx);
  }
  const p = Buffer.from(new Float32Array(pos).buffer);
  const n = Buffer.from(new Float32Array(nor).buffer);
  const i = Buffer.from(new Uint16Array(idx).buffer);
  const pad = (b) => Buffer.concat([b, Buffer.alloc((4 - (b.length % 4)) % 4)]);
  const bin = Buffer.concat([p, n, pad(i)]);
  const min = [0, 1, 2].map((k) => Math.min(...pos.filter((_, j) => j % 3 === k)));
  const max = [0, 1, 2].map((k) => Math.max(...pos.filter((_, j) => j % 3 === k)));
  const json = {
    asset: { version: "2.0", generator: "6147 PDM e2e seed" },
    scene: 0,
    scenes: [{ nodes: [0] }],
    nodes: [{ mesh: 0, name: "Side Plate" }],
    meshes: [{ primitives: [{ attributes: { POSITION: 0, NORMAL: 1 }, indices: 2, material: 0 }] }],
    materials: [{ pbrMetallicRoughness: { baseColorFactor: [0.75, 0.76, 0.78, 1], metallicFactor: 0.6, roughnessFactor: 0.4 } }],
    buffers: [{ byteLength: bin.length }],
    bufferViews: [
      { buffer: 0, byteOffset: 0, byteLength: p.length, target: 34962 },
      { buffer: 0, byteOffset: p.length, byteLength: n.length, target: 34962 },
      { buffer: 0, byteOffset: p.length + n.length, byteLength: i.length, target: 34963 },
    ],
    accessors: [
      { bufferView: 0, componentType: 5126, count: pos.length / 3, type: "VEC3", min, max },
      { bufferView: 1, componentType: 5126, count: nor.length / 3, type: "VEC3" },
      { bufferView: 2, componentType: 5123, count: idx.length, type: "SCALAR" },
    ],
  };
  let js = Buffer.from(JSON.stringify(json));
  js = Buffer.concat([js, Buffer.alloc((4 - (js.length % 4)) % 4, 0x20)]);
  const header = Buffer.alloc(12);
  header.writeUInt32LE(0x46546c67, 0);
  header.writeUInt32LE(2, 4);
  header.writeUInt32LE(12 + 8 + js.length + 8 + bin.length, 8);
  const chunk = (type, data) => {
    const h = Buffer.alloc(8);
    h.writeUInt32LE(data.length, 0);
    h.writeUInt32LE(type, 4);
    return Buffer.concat([h, data]);
  };
  return Buffer.concat([header, chunk(0x4e4f534a, js), chunk(0x004e4942, bin)]);
}

const CRC = new Int32Array(256).map((_, n) => {
  let c = n;
  for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
  return c;
});
function crc32(b) {
  let c = -1;
  for (const x of b) c = CRC[(c ^ x) & 0xff] ^ (c >>> 8);
  return (c ^ -1) >>> 0;
}

// A grey plate on a plain background, 320 by 200.
function png() {
  const w = 320;
  const h = 200;
  const raw = Buffer.alloc((w * 3 + 1) * h);
  for (let y = 0; y < h; y++) {
    raw[y * (w * 3 + 1)] = 0;
    for (let x = 0; x < w; x++) {
      const inPlate = x > 40 && x < 280 && y > 80 && y < 120;
      const inBoss = y > 55 && y <= 80 && ((x > 70 && x < 110) || (x > 210 && x < 250));
      const v = inPlate || inBoss ? [190, 192, 196] : [34, 33, 30];
      raw.set(v, y * (w * 3 + 1) + 1 + x * 3);
    }
  }
  const chunk = (type, data) => {
    const len = Buffer.alloc(4);
    len.writeUInt32BE(data.length);
    const td = Buffer.concat([Buffer.from(type), data]);
    const crc = Buffer.alloc(4);
    crc.writeUInt32BE(crc32(td));
    return Buffer.concat([len, td, crc]);
  };
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(w, 0);
  ihdr.writeUInt32BE(h, 4);
  ihdr[8] = 8;
  ihdr[9] = 2;
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk("IHDR", ihdr), chunk("IDAT", deflateSync(raw)), chunk("IEND", Buffer.alloc(0))]);
}

function pdf(title) {
  const text = `BT /F1 18 Tf 72 720 Td (${title}) Tj ET`;
  const objs = [
    "<< /Type /Catalog /Pages 2 0 R >>",
    "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
    `<< /Length ${text.length} >>\nstream\n${text}\nendstream`,
    "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
  ];
  let s = "%PDF-1.4\n";
  const offs = [];
  objs.forEach((o, i) => {
    offs.push(s.length);
    s += `${i + 1} 0 obj\n${o}\nendobj\n`;
  });
  const x = s.length;
  s += `xref\n0 ${objs.length + 1}\n0000000000 65535 f \n` + offs.map((o) => `${String(o).padStart(10, "0")} 00000 n \n`).join("");
  s += `trailer\n<< /Size ${objs.length + 1} /Root 1 0 R >>\nstartxref\n${x}\n%%EOF\n`;
  return s;
}

const dxf = "0\nSECTION\n2\nENTITIES\n0\nLINE\n8\n0\n10\n0\n20\n0\n11\n200\n21\n0\n0\nENDSEC\n0\nEOF\n";
const step = "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('6147 PDM e2e seed'),'2;1');\nFILE_NAME('plate.step','2026-11-22T00:00:00',(''),(''),'','','');\nFILE_SCHEMA(('AUTOMOTIVE_DESIGN'));\nENDSEC;\nDATA;\nENDSEC;\nEND-ISO-10303-21;\n";
const stl = "solid plate\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 200 0 0\nvertex 200 100 0\nendloop\nendfacet\nendsolid plate\n";

writeFileSync(join(out, "preview.glb"), glb());
writeFileSync(join(out, "preview.png"), png());
writeFileSync(join(out, "part.pdf"), pdf("6147 PDM sample drawing"));
writeFileSync(join(out, "part.dxf"), dxf);
writeFileSync(join(out, "part.step"), step);
writeFileSync(join(out, "part.stl"), stl);
console.log("Sample files written to " + out);
