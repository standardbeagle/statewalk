// The takes. A line starts with `say`, the picture moves while it is spoken, and the take waits for the line's end. The words
// on the screen are in films/<film>.json beside the spoken ones, and everything else comes from the runs (capture.mjs).
const run = (d, fn, ...a) => d.page.evaluate(([f, x]) => window.stage[f](...x), [fn, a]);
/** Starts a line; `at(share)` waits until that share of it was spoken, `at.done()` for its end. */
const speak = (d, id) => {
	const t0 = d.now(), len = d.sayDurs[id] * 1000, end = d.say(id, { wait: false });
	const at = async (share) => { const left = t0 + len * share - d.now(); if (left > 0) await d.sleep(left); };
	at.len = len;
	at.done = () => end;
	return at;
};

export async function setup(d) {
	await d.page.waitForFunction(() => document.body.dataset.ready === '1');
	await d.page.evaluate(() => document.fonts.ready);
	await d.hideCursor();
}

const films = {
	async 'every-order'(d, D) {
		const line = (text) => D.model.findIndex((l) => l.includes(text)), lit = (from, to, less = 0) => run(d, 'light', line(from), line(to) - less);
		const steps = async (at, from, many) => { for (let i = 0; i < many; i++) { await at(from + (.94 - from) / many * i); await run(d, 'step', i); d.sfx('tick'); } };
		await run(d, 'file', 'order.kdl', D.model);
		let at = speak(d, 'n1');
		// The words and the 57 lines that turn into 165 squares have the frame first, then the file itself.
		run(d, 'pour', D.model, D.figures.paths, at.len * .5); await run(d, 'hook', D.screen.hook); d.sfx('pop'); d.beat('hook');
		await at(.58); await run(d, 'open'); await run(d, 'only', 'file'); await lit('state "None"', 'state "Cancelled"');
		await at(.82); await lit('action "approve"', 'action "reject"', 1);
		await at.done();

		at = speak(d, 'n2');
		await run(d, 'field', Object.entries(D.screen.groups).map(([k, label]) => [label, D.kinds[k]]), 'paths');
		await run(d, 'unlight'); run(d, 'words', D.screen.paths);
		await at(.2); await run(d, 'only', 'file', 'field'); d.sfx('whoosh');
		await run(d, 'fill', Math.max(900, at.len * .55)); d.sfx('chime'); d.beat('counted');
		await at.done();

		at = speak(d, 'n3');
		await run(d, 'path', D.screen.groups.pairs, [['draft', 'Draft'], ['submit', 'Submitted'], ['reject', 'Rejected'], ['revise', 'Draft'], ['submit', 'Submitted']]);
		run(d, 'words', D.screen.one); await run(d, 'group', 1); await run(d, 'only', 'field', 'path');
		await steps(at, .24, 5);
		await at.done();

		at = speak(d, 'n4');
		await run(d, 'path', D.screen.groups.refusals, [['draft', 'Draft'], ['submit', 'Submitted'], ['customer cancels', 'refused', 'no']]);
		run(d, 'words', D.screen.refused); await run(d, 'group', 2);
		await steps(at, .1, 3); d.sfx('pop');
		await at.done();

		at = speak(d, 'n5');
		// The driver walks all the paths; then one of them, step by step, both states side by side.
		run(d, 'words', D.screen.code); await run(d, 'group', -1); await run(d, 'only', 'field', 'term');
		await run(d, 'term', [['cmd', 'statewalk run order.kdl paths --driver …']]); await run(d, 'walk', at.len * .32);
		await run(d, 'term', [['cmd', 'statewalk run order.kdl paths --driver …'], ['good', D.result]]); d.sfx('chime'); d.beat('passed');
		await run(d, 'compare', [['draft', 'Draft', 'Draft'], ['submit', 'Submitted', 'Submitted'], ['reject', 'Rejected', 'Rejected'], ['revise', 'Draft', 'Draft'], ['submit', 'Submitted', 'Submitted']]);
		await at(.44); await run(d, 'only', 'compare', 'term');
		for (let k = 0; k < 5; k++) { await at(.5 + .09 * k); await run(d, 'compared', k); d.sfx('tick'); }
		await at.done();
	},
};
export default async function (d, { name }) { await films[name](d, await d.page.evaluate(() => window.stage.D)); await d.sleep(150); }
