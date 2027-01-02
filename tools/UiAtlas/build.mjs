// Draws the shell's icons, the OSES lettering and the speaker slots into src/Oses.Shell/Ui/atlas.png:
// white shapes with alpha, tinted when drawn (Ui/Icons.cs). Run after changing a shape:
//   node tools/UiAtlas/build.mjs
// Firefox (headless, a throwaway profile, WebDriver BiDi) does the drawing. FIREFOX overrides its path.
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import zlib from 'node:zlib';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const target = path.join(here, '../../src/Oses.Shell/Ui/atlas.png');
const logo = JSON.parse(fs.readFileSync(path.join(here, 'logo.json'), 'utf8'));
const W = 256, H = 512, CELL = 32;

const dot = (x, y, r = 1.2) => `<circle cx="${x}" cy="${y}" r="${r}" fill="#fff" stroke="none"/>`;
const p = d => `<path d="${d}"/>`;
const arcs = ['M9.4 16.6a4 4 0 0 1 5.2 0', 'M6 13a9 9 0 0 1 12 0', 'M2.5 9a14 14 0 0 1 19 0'];
// Same order as enum Icon in Ui/Icons.cs: [size in px, stroke width of the 24-unit drawing, shapes].
const icons = [
  [30, 2.2, arcs.map(p).join('') + dot(12, 20)],                                                              // Wifi
  [30, 2.2, '<circle cx="12" cy="12" r="9"/>' + p('M3 12h18M12 3c5 5 5 13 0 18M12 3c-5 5-5 13 0 18')],         // Zone
  [30, 2.2, '<circle cx="12" cy="12" r="9"/>' + p('M12 7v5l3.5 2')],                                           // Clock
  [30, 2.2, p('M4 9.5v5h3.5L12 19V5L7.5 9.5zM15.5 9a4 4 0 0 1 0 6M18.3 6.5a8 8 0 0 1 0 11')],                  // Volume
  [30, 2.2, '<rect x="3" y="4" width="18" height="13" rx="2"/>' + p('M8 21h8M12 17v4')],                       // Saver
  [30, 2.2, p('M12 3a9 9 0 1 0 0 18c1.8 0 2.3-1.3 1.6-2.6-.8-1.5.2-2.9 1.9-2.900H18a3 3 0 0 0 3-3.300C20.6 6.9 16.7 3 12 3z')
    + dot(7.6, 12.4, 1.4) + dot(9.8, 7.9, 1.4) + dot(14.8, 7.9, 1.4)],                                         // Palette
  [30, 2.2, p('M7 7h10a5 5 0 0 1 5 5.5c0 6-3.5 6.5-5.5 3.5h-9C5.5 19 2 18.5 2 12.5A5 5 0 0 1 7 7zM7 10v4M5 12h4M16 11h.01M18 13h.01')], // Pad
  [30, 2.2, p('M12 3v11M7.5 10l4.5 4.5L16.5 10M4 17v3h16v-3')],                                              // Update
  [30, 2.2, '<circle cx="12" cy="12" r="9"/>' + p('M12 11v5.5M12 7.5h.01')],                                   // About
  [30, 2.2, p('M12 3v9M6.5 6.5a8 8 0 1 0 11 0')],                                                              // Power
  [24, 2.6, dot(12, 20, 1.6)],                                                                                 // WifiDot
  [24, 2.6, p(arcs[0])],                                                                                       // Wifi1
  [24, 2.6, p(arcs[1])],                                                                                       // Wifi2
  [24, 2.6, p(arcs[2])],                                                                                       // Wifi3
  [24, 2.6, p('M4 4l16 16')],                                                                                  // WifiOff
  [22, 2.4, '<rect x="5" y="11" width="14" height="9" rx="2" fill="#fff"/>' + p('M8 11V8a4 4 0 0 1 8 0v3')],   // Lock
  [24, 3.2, p('M4.5 12.5l5 5L19.5 7')],                                                                        // Check
  [22, 3, p('M9 5l7 7-7 7')],                                                                                  // Chevron
  [20, 3.2, p('M12 20V4.500M5 11.500l7-7 7 7')],                                                               // ArrowUp
  [22, 2.8, p('M4 12h15.500M13 5.500l6.5 6.5-6.5 6.5')],                                               // ArrowRight
  [26, 2.2, p('M12 4l8 8h-4.500v7h-7v-7H4z')],                                                                 // Shift
  [26, 2.2, p('M8.5 5.500H21v13H8.500L2.5 12zM12 9.500l5 5M17 9.500l-5 5')],                                // Backspace
  [26, 2.6, p('M7.2 7.2l9.6 9.600M16.8 7.2l-9.6 9.6')],                                                // Cross
  [26, 2.4, '<circle cx="12" cy="12" r="5.4"/>'],                                                              // Circle
  [26, 2.4, p('M12 5.600L17.9 15.600H6.100z')],                                                              // Triangle
  [26, 2.4, '<rect x="7" y="7" width="10" height="10" rx=".5"/>'],                                             // Square
  [30, 2.2, p('M4 4h12.500L20 7.500V20H4zM8 4v5h7V4M7.500 20v-6.500h9V20')],                                 // Saves
  [30, 2.2, p('M6.500 7.500l11 9-5.500 4.500V3l5.500 4.500-11 9')],                                                        // Bluetooth
  [30, 2.2, '<path fill="#fff" d="M7.500 4.500v15l12-7.500z"/>'],                                                  // Play
  [30, 2.2, '<path fill="#fff" d="M7 5h2.500v14H7zM14.500 5H17v14h-2.500z"/>'],                                     // Pause
  [30, 2.2, '<path fill="#fff" d="M5 5.500v13l9.500-6.500z"/>' + p('M18.500 5.500v13')],                            // Next
  [30, 2.2, '<path fill="#fff" d="M19 5.500v13l-9.500-6.500z"/>' + p('M5.500 5.500v13')],                           // Previous
];
// From cell 48 (y = 192), under the lettering and the speaker.
const folder = p('M3 6.5a1.5 1.5 0 0 1 1.5-1.5H9l2.5 3h8a1.5 1.5 0 0 1 1.5 1.5v8a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z');
const files = [
  [30, 2.2, folder],                                                                                           // Folder
  [30, 2.2, p('M6 3h8l5 5v13H6zM14 3v5h5')],                                                                   // File
  [30, 2.2, p('M6 3h8l5 5v13H6zM14 3v5h5M9 13h7M9 17h5')],                                                     // FileText
  [30, 2.2, '<rect x="3" y="4.5" width="18" height="15" rx="2"/>' + p('M4 17l5-5 4 4 2.5-2.5L20 18') + dot(15.5, 9, 1.5)], // FileImage
  [30, 2.2, p('M4 9v11h16V9M3 4h18v5H3zM10 13h4')],                                                            // FileZip
  [26, 2.2, dot(5, 12, 2) + dot(12, 12, 2) + dot(19, 12, 2)],                                                  // More
  [30, 2.2, '<rect x="8.5" y="8.5" width="12" height="12" rx="2"/>' + p('M15.5 8.5V5.5a2 2 0 0 0-2-2h-8a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h3')], // Copy
  [30, 2.2, p('M10.5 19h-6A1.5 1.5 0 0 1 3 17.5v-11A1.5 1.5 0 0 1 4.5 5H9l2.5 3h8A1.5 1.5 0 0 1 21 9.5M14 15.5h7.5M18.5 12l3.5 3.5-3.5 3.5')], // Move
  [30, 2.2, p('M4 20l1-4.5L16 4.5l3.5 3.5L8.5 19zM13.5 7l3.5 3.5')],                                           // Rename
  [30, 2.2, p('M4 7h16M9 7V4h6v3M6 7l1 13.5h10L18 7M10 11v5.5M14 11v5.5')],                                    // Trash
  [30, 2.2, p('M11 19H4.5A1.5 1.5 0 0 1 3 17.5v-11A1.5 1.5 0 0 1 4.5 5H9l2.5 3h8A1.5 1.5 0 0 1 21 9.5V12M17.5 14.5v6.5M14.25 17.75h6.5')], // FolderNew
  [30, 2.2, '<rect x="6" y="6" width="12" height="12" rx="2"/>'
    + p('M9.5 3v3M14.5 3v3M9.5 18v3M14.5 18v3M3 9.5h3M3 14.5h3M18 9.5h3M18 14.5h3') + dot(12, 12, 1.6)],       // Chip
  [30, 2.2, p('M2.5 12.5l4.5 4.5L16 7.5M12.5 16l1 1 8.5-9.5')],                                                // MarkAll
  [30, 2.2, '<rect x="6" y="9" width="12" height="12" rx="2"/>' + p('M8 9V3h8v6M10.700 6h.01M13.300 6h.01')],     // Usb
  [30, 2.2, p('M12 5l7.500 8.500h-15zM4.500 18.500h15')],                                                          // Eject
  [30, 2.2, p('M9 17.500V5.500l11-2v12') + '<circle cx="6.5" cy="17.5" r="2.700"/><circle cx="17.5" cy="15.5" r="2.700"/>'],  // FileMusic
];
// Folder again in large sizes: [x, y, size].
const folders = [[0, 256, 128], [128, 256, 96], [128, 352, 84]];
const slots = [[-23, 13], [-13, 21], [-3, 24], [7, 21], [17, 13]]
  .map(([y, hw]) => `<rect x="${-hw}" y="${y}" width="${2 * hw}" height="5" rx="2.5"/>`).join('');

let body = '';
const svg = (x, y, size, stroke, shapes) => `<svg x="${x}" y="${y}" width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="${stroke}" stroke-linecap="round" stroke-linejoin="round">${shapes}</svg>`;
[...icons.entries(), ...files.map((f, i) => [48 + i, f])].forEach(([i, [size, stroke, shapes]]) => {
  const x = (i % 8) * CELL + (CELL - size) / 2, y = Math.floor(i / 8) * CELL + (CELL - size) / 2;
  body += svg(x, y, size, stroke, shapes);
});
for (const [x, y, size] of folders) body += svg(x, y, size, 1.8, folder);
// Lettering 86x24 at (0, 128); speaker slots 64x64 at (96, 128).
body += `<svg x="0" y="128" width="86" height="24" viewBox="0 0 ${logo.w} 100" preserveAspectRatio="xMinYMid meet"><path fill="#fff" fill-rule="evenodd" d="${logo.d}"/></svg>`;
body += `<g transform="translate(128 160) rotate(-45)" fill="#fff">${slots}</g>`;
const html = `<!DOCTYPE html><body style="margin:0;background:#000"><svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}" style="display:block">${body}</svg>`;

const prof = fs.mkdtempSync(path.join(os.tmpdir(), 'oses-atlas-'));
const page = path.join(prof, 'atlas.html');
fs.writeFileSync(page, html);
const port = 9300 + Math.floor(Math.random() * 500);
const ff = spawn(process.env.FIREFOX ?? 'C:/Program Files/Mozilla Firefox/firefox.exe',
  ['--headless', '--no-remote', '--profile', prof, `--remote-debugging-port=${port}`, 'about:blank'], { stdio: ['ignore', 'pipe', 'pipe'] });
const stop = code => { ff.kill(); setTimeout(() => { fs.rmSync(prof, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 }); process.exit(code); }, 800); };
setTimeout(() => { console.error('Firefox did not answer in 35 s'); stop(2); }, 35000).unref();
await new Promise(r => { for (const s of [ff.stderr, ff.stdout]) s.on('data', b => { if (/listening on/.test(String(b))) r(); }); });

const ws = new WebSocket(`ws://127.0.0.1:${port}/session`);
await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
let id = 0;
const waiting = new Map();
ws.onmessage = m => {
  const d = JSON.parse(m.data), w = waiting.get(d.id);
  if (!w) return;
  waiting.delete(d.id);
  d.type === 'error' ? w[1](new Error(`${d.error}: ${d.message}`)) : w[0](d.result);
};
const call = (method, params = {}) => new Promise((r, j) => { waiting.set(++id, [r, j]); ws.send(JSON.stringify({ id, method, params })); });
await call('session.new', { capabilities: {} });
const { context } = await call('browsingContext.create', { type: 'tab' });
await call('browsingContext.setViewport', { context, viewport: { width: W, height: H }, devicePixelRatio: 1 });
await call('browsingContext.navigate', { context, url: 'file:///' + page.replaceAll('\\', '/'), wait: 'complete' });
const shot = Buffer.from((await call('browsingContext.captureScreenshot', { context })).data, 'base64');
await call('browser.close').catch(() => {});

// White on black → white with alpha = brightness.
const { width, height, rgba } = decode(shot);
if (width !== W || height !== H) throw new Error(`unexpected size ${width}x${height}`);
for (let i = 0; i < rgba.length; i += 4) { rgba[i + 3] = rgba[i]; rgba[i] = rgba[i + 1] = rgba[i + 2] = 255; }
fs.writeFileSync(target, encode(W, H, rgba));
console.log(`${path.relative(process.cwd(), target)}: ${icons.length + files.length} icons, ${fs.statSync(target).size} bytes`);
stop(0);

function decode(png) {
  let pos = 8, width = 0, height = 0, channels = 0;
  const idat = [];
  while (pos < png.length) {
    const len = png.readUInt32BE(pos), type = png.toString('latin1', pos + 4, pos + 8), data = png.subarray(pos + 8, pos + 8 + len);
    if (type === 'IHDR') { width = data.readUInt32BE(0); height = data.readUInt32BE(4); channels = { 2: 3, 6: 4 }[data[9]]; }
    if (type === 'IDAT') idat.push(data);
    pos += 12 + len;
  }
  const raw = zlib.inflateSync(Buffer.concat(idat)), stride = width * channels, out = Buffer.alloc(width * height * 4);
  let prev = Buffer.alloc(stride);
  for (let y = 0; y < height; y++) {
    const filter = raw[y * (stride + 1)], line = Buffer.from(raw.subarray(y * (stride + 1) + 1, (y + 1) * (stride + 1)));
    for (let x = 0; x < stride; x++) {
      const a = x >= channels ? line[x - channels] : 0, b = prev[x], c = x >= channels ? prev[x - channels] : 0;
      const q = a + b - c, pa = Math.abs(q - a), pb = Math.abs(q - b), pc = Math.abs(q - c);
      line[x] += [0, a, b, (a + b) >> 1, pa <= pb && pa <= pc ? a : pb <= pc ? b : c][filter];
    }
    for (let x = 0; x < width; x++) { for (let k = 0; k < 3; k++) out[(y * width + x) * 4 + k] = line[x * channels + k]; out[(y * width + x) * 4 + 3] = 255; }
    prev = line;
  }
  return { width, height, rgba: out };
}

function encode(w, h, rgba) {
  const raw = Buffer.alloc(h * (w * 4 + 1));
  for (let y = 0; y < h; y++) rgba.copy(raw, y * (w * 4 + 1) + 1, y * w * 4, (y + 1) * w * 4);
  const chunk = (type, data) => {
    const b = Buffer.alloc(12 + data.length);
    b.writeUInt32BE(data.length, 0); b.write(type, 4, 'latin1'); data.copy(b, 8);
    b.writeUInt32BE(zlib.crc32(b.subarray(4, 8 + data.length)), 8 + data.length);
    return b;
  };
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(w, 0); ihdr.writeUInt32BE(h, 4); ihdr[8] = 8; ihdr[9] = 6;
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', zlib.deflateSync(raw, { level: 9 })), chunk('IEND', Buffer.alloc(0))]);
}
