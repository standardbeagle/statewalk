// node build.mjs <film> <wide|tall>   ->   out/<film>-<size>/demo.json, the spec agnt's demo engine records.
// Both sizes say the same lines and use the same scene; only the frame differs, and stage.css lays the picture out for it.
import { once } from 'node:events';
import fs from 'node:fs';
import net from 'node:net';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const [name, size] = process.argv.slice(2);
const film = JSON.parse(fs.readFileSync(path.join(here, 'films', `${name}.json`), 'utf8'));
const viewport = { wide: { width: 1920, height: 1080 }, tall: { width: 1080, height: 1350 } }[size];
if (!viewport) throw new Error('the size is wide or tall');
// A port nobody uses now: a take must not show the stage of another one on the same machine.
const probe = net.createServer().listen(0, '127.0.0.1');
await once(probe, 'listening');
const { port } = probe.address(), url = `http://127.0.0.1:${port}/`;
probe.close();

const spec = {
	name: `statewalk-${name}-${size}`, viewport, uiZoom: 1.5, fps: 30, captionBand: 100, capture: { scale: 1, slow: 1.5 },
	lint: { strict: true, maxOutro: 4 },
	env: { PORT: port },
	setup: { upstream: '../../upstream.mjs', waitFor: url },
	cardBrand: { name: 'statewalk' },
	segments: [
		{ id: 'film', type: 'browser', script: '../../segments/film.mjs', args: { name }, raw: true, contentFrame: 'top', url },
		{ id: 'end', type: 'card', dur: film.card.seconds, title: film.card.title, ...(film.card.sub && { sub: film.card.sub }), cta: { url: film.address } },
	],
	narration: {
		provider: 'minimax', voice: 'English_captivating_female1',
		minimax: { model: 'speech-2.8-hd', speed: 1.15, pitch: -1, timbre: -10 },
		segments: film.lines.map(({ id, text, minimax }) => ({ id, text, ...(minimax && { minimax }), ...(id === 'end' && { at: 'end+0.35' }) })),
	},
};
const dir = path.join(here, 'out', `${name}-${size}`);
fs.mkdirSync(dir, { recursive: true });
fs.writeFileSync(path.join(dir, 'demo.json'), JSON.stringify(spec, null, 2));
console.log(dir);
