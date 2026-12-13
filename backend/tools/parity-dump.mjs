// parity-dump.mjs
//
// What this is: a standalone copy of the clustering and UN M49 place-matching logic from ../Northstar/northstar.mjs
// (git commit a5b7aa8 plus the working-tree changes present on 2026-12-13), with Date.now() replaced by
// NOW = the maximum `retrieved` timestamp in the input, so the output is deterministic. It produces the golden file
// tests/Northstar.Tests/Fixtures/parity-expected.json that ParityTests compares the C# Clusterer/PlaceMatcher against.
//
// Usage: node tools/parity-dump.mjs <articles.json> <m49.csv> <out.json>
//
// Regenerate the golden file (run from backend/):
//   node tools/parity-dump.mjs ../Northstar/northstar-data.json src/Northstar.Api/seed/m49.csv tests/Northstar.Tests/Fixtures/parity-expected.json
//
// tests/Northstar.Tests/Fixtures/parity-input.json is the committed copy of the articles input. If you regenerate from
// a changed ../Northstar/northstar-data.json, copy that file over parity-input.json too so the test input matches.
// To reproduce the current golden file exactly, use the fixture copy:
//   node tools/parity-dump.mjs tests/Northstar.Tests/Fixtures/parity-input.json src/Northstar.Api/seed/m49.csv <out.json>

import { createHash } from 'node:crypto';
import fs from 'node:fs';

const [ARTICLES_FILE, M49_ARG, OUT_FILE] = process.argv.slice(2);
let articles = new Map(), clusters = [];
articles = new Map(JSON.parse(fs.readFileSync(ARTICLES_FILE, 'utf8')));
const NOW = Math.max(...[...articles.values()].map(a => a.retrieved));

// ---------- UN M49 ----------
function csv(text) {
  const d = text.split('\n')[0].includes(';') ? ';' : ',';
  const rows = []; let row = [], cell = '', q = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (q) { if (c === '"' && text[i + 1] === '"') { cell += '"'; i++; } else if (c === '"') q = false; else cell += c; }
    else if (c === '"') q = true;
    else if (c === d) { row.push(cell); cell = ''; }
    else if (c === '\n') { row.push(cell.replace(/\r$/, '')); rows.push(row); row = []; cell = ''; }
    else cell += c;
  }
  if (cell) rows.push([...row, cell]);
  return rows;
}
const geo = new Map(), matchers = [];
const ALIASES = { 826: ['UK', 'Britain'], 840: ['United States', 'US', 'U.S.'], 643: ['Russia'], 410: ['South Korea'], 408: ['North Korea'], 704: ['Vietnam'], 760: ['Syria'], 792: ['Turkey'], 275: ['Gaza', 'Palestinian'] };
const rx = s => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
try {
  const [head, ...rows] = csv(fs.readFileSync(M49_ARG, 'utf8').replace(/^﻿/, ''));
  const col = n => head.indexOf(n);
  for (const r of rows) {
    let parent = null;
    for (const [codeName, labelName] of [['Region Code', 'Region Name'], ['Sub-region Code', 'Sub-region Name'], ['Intermediate Region Code', 'Intermediate Region Name'], ['M49 Code', 'Country or Area']]) {
      const code = Number(r[col(codeName)]), name = r[col(labelName)];
      if (!code || !name) continue;
      if (!geo.has(code)) geo.set(code, { code, name, parent, country: codeName === 'M49 Code' });
      parent = code;
    }
  }
  for (const g of geo.values()) if (g.country)
    for (const n of new Set([g.name.replace(/\s*\(.*?\)/g, ''), ...(ALIASES[g.code] || [])])) matchers.push([n.length, new RegExp(`(?<![\\p{L}])${rx(n)}(?![\\p{L}])`, 'gu'), g.code]);
  matchers.sort((a, b) => b[0] - a[0]);
} catch (e) { console.warn('M49 not loaded:', e.message); }
const chain = code => { const out = []; for (let g = geo.get(code); g; g = geo.get(g.parent)) out.unshift(g); return out; };
function places(title, summary) {
  const found = new Map();
  for (const [text, confidence] of [[title, 'headline'], [summary, 'summary mention']]) {
    let rest = text;
    for (const [, re, code] of matchers) rest = rest.replace(re, () => { if (!found.has(code)) found.set(code, confidence); return ' '; });
  }
  return [...found];
}

const STOP = new Set('the a an and or of to in on for with at by from as is are was were be it its that this after over says say said new how why what who will has have not but us uk live news amid into more than'.split(' '));
const words = t => new Set((t.toLowerCase().match(/[\p{L}\p{N}]+/gu) || []).filter(w => w.length > 1 && !STOP.has(w)));
const when = a => a.published || a.retrieved;
function build() {
  for (const [k, a] of articles) if (NOW - when(a) > 7 * 864e5) articles.delete(k);
  const out = [];
  for (const a of [...articles.values()].sort((x, y) => when(x) - when(y))) {
    const w = words(a.title);
    // compare with each cluster's first headline only, which stops chains of loosely related items
    const hit = out.find(c => { const n = [...w].filter(x => c.words.has(x)).length; return when(a) - c.first < 72 * 36e5 && n >= 3 && n / Math.min(w.size, c.words.size) >= 0.5; });
    if (hit) { hit.items.push(a); hit.last = when(a); }
    else out.push({ id: createHash('sha256').update(a.url).digest('hex').slice(0, 12), words: w, items: [a], first: when(a), last: when(a) });
  }
  for (const c of out) {
    c.publishers = new Set(c.items.map(a => a.publisher)).size;
    c.places = places(c.items.map(a => a.title).join('. '), c.items.map(a => a.summary).join('. '));
  }
  clusters = out.sort((a, b) => b.last - a.last);
}

build();

const placesInputs = [
  ['UK and Britain talks', ''],
  ['U.S. sanctions on Russia', ''],
  ['South Korea vs North Korea', ''],
  ['Guinea-Bissau and Guinea', ''],
  ['Niger and Nigeria', ''],
  ['Democratic Republic of the Congo', ''],
  ['Gaza ceasefire', ''],
  ['Turkey Türkiye', ''],
  ['Flooding hits the region', 'Rain in Kenya affects farmers'],
  ['France closes borders', 'France and Germany respond'],
  ['Dominica and Dominican Republic', ''],
  ['Sudan and South Sudan', ''],
  ['Côte d’Ivoire election', ''],
  ['france', ''],
  ['', '']
];

const out = {
  now: NOW,
  clusters: clusters.map(c => ({
    id: c.id,
    urls: c.items.map(a => a.url),
    first: c.first,
    last: c.last,
    publishers: c.publishers,
    places: c.places
  })),
  placesCases: placesInputs.map(([title, summary]) => ({ title, summary, result: places(title, summary) }))
};

fs.writeFileSync(OUT_FILE, JSON.stringify(out, null, 2) + '\n');
console.log(`clusters=${out.clusters.length} now=${NOW} wrote ${OUT_FILE}`);
