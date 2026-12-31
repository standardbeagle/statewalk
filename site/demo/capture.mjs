// node capture.mjs <film>   ->   out/<film>/film.json: the film's words, and what its runs give now.
// Runs the film's commands on the sample in this checkout and compares every figure with the ones the film says
// (films/<film>.json, "figures"). One that differs stops the take here: then the words are wrong, not the run.
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url)), repo = path.resolve(here, '../..');
const name = process.argv[2];
const film = JSON.parse(fs.readFileSync(path.join(here, 'films', `${name}.json`), 'utf8'));
const out = path.join(here, 'out', name);
fs.mkdirSync(out, { recursive: true });
const statewalk = [process.env.STATEWALK_DLL ?? path.join(repo, 'src/Statewalk/bin/Release/net10.0/Statewalk.dll')];

/** Runs statewalk and gives its text; `exit` is the exit code it has to end with. */
const run = (args, { exit = 0, env = {} } = {}) => {
	const r = spawnSync('dotnet', [...statewalk, ...args], { cwd: repo, encoding: 'utf8', env: { ...process.env, ...env }, maxBuffer: 1 << 28 });
	assert.equal(r.status, exit, `statewalk ${args.join(' ')} ended with ${r.status}:\n${r.stderr}${r.stdout.slice(-2000)}`);
	return r.stdout;
};
const lines = (file) => fs.readFileSync(path.join(repo, file), 'utf8').trimEnd().split('\n');

const runs = {
	'every-order'() {
		const model = 'samples/order/order.kdl', paths = path.join(out, 'paths');
		const gen = JSON.parse(run(['gen', model, '--out', paths, '--json']));
		const kinds = Object.fromEntries(gen.files.map((f) => [path.basename(f.path, '.feature'), f.scenarios]));
		const names = gen.files.flatMap((f) => fs.readFileSync(path.resolve(repo, f.path), 'utf8').split('\n').filter((l) => l.startsWith('Scenario: ')).map((l) => l.slice(10)));
		const text = lines(model);
		// The paths walked through the sample's own code, by its driver.
		const walked = run(['run', model, paths, '--driver', 'dotnet samples/order/Order.Driver/bin/Release/net10.0/Order.Driver.dll']).split('\n');
		const result = walked.find((l) => / scenarios: /.test(l));
		// The two paths the film draws are among them.
		const refusals = fs.readFileSync(path.join(paths, 'refusals.feature'), 'utf8');
		assert(names.includes('revise o1: Rejected -> Draft, then submit o1: Draft -> Submitted'));
		assert(/refusals when o1=Submitted, o2=None\n  Do draft on o1 as cara\n.*\n  Do submit on o1 as cara.*\n.*\n(?:  .*\n)*?  Do cancel on o1 as cara   # forbidden: state\n  Expect refused/.test(refusals));
		return {
			figures: { lines: text.length, actions: text.filter((l) => /^\s+action "/.test(l)).length, ...kinds, paths: names.length, passed: Number(result.match(/(\d+) passed/)[1]) },
			model: text, names, kinds, result,
		};
	},
	'would-it-notice'() {
		const model = 'samples/sign-in/sign-in.kdl', text = lines(model);
		const out = run(['check', model, '--variants', '--out', path.join(here, 'out', name, 'checked')]).split('\n');
		const at = out.indexOf('variant never-locks: breaks three-wrong-lock-it, as expected');
		assert(at > 0, 'the variant without the lock no longer breaks its rule');
		const steps = out[at + 1].trim().replace('shortest path: init → ', '').split(' → ');
		assert(steps.every((s) => s === 'sign-in on olive-account with password=wrong'), out[at + 1]);
		const from = text.findIndex((l) => l.startsWith('variant "never-locks"'));
		return { figures: { wrong: steps.length, variantLines: text.indexOf('}', from) - from + 1 }, model: text, result: [out[at], out[at + 1].trim()] };
	},
};

const { figures, ...data } = runs[name]();
assert.deepEqual(figures, film.figures, `${name}: a run gives other figures than the film says`);
const commit = execFileSync('git', ['rev-parse', '--short', 'HEAD'], { cwd: repo, encoding: 'utf8' }).trim();
fs.writeFileSync(path.join(out, 'film.json'), JSON.stringify({ name, commit, figures, screen: film.screen, ...data }));
console.log(`${name} at ${commit}:`, figures);
