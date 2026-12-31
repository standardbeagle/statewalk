// Makes a film's voice into out/voice, once for both sizes, so that no key has to reach the machine that records.
//   AGNT_ENGINE_DIR=<agnt>/site/screenshots MINIMAX_API_KEY=... node voice.mjs <film>
import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url)), name = process.argv[2];
const { synthNarration } = await import(path.resolve(process.env.AGNT_ENGINE_DIR, 'engine/lib/narration.mjs'));
const dir = execFileSync('node', [path.join(here, 'build.mjs'), name, 'wide'], { encoding: 'utf8' }).trim();
const spec = JSON.parse(fs.readFileSync(path.join(dir, 'demo.json'), 'utf8'));
const seconds = synthNarration(spec, path.join(here, 'out/voice'));
for (const { id, text } of spec.narration.segments) console.log(id.padEnd(4), seconds[id].toFixed(1).padStart(5), text);
console.log('spoken', Object.values(seconds).reduce((a, b) => a + b, 0).toFixed(1), 's');
