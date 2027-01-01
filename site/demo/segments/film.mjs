// The takes. A line starts with `say`, the picture moves while it is spoken, and the take waits for the line's end. The words
// on the screen are in films/<film>.json beside the spoken ones, and everything else comes from the runs (capture.mjs).
const run = (d, fn, ...a) => d.page.evaluate(([f, x]) => window.stage[f](...x), [fn, a]);
/** Starts a line; `at(share)` waits until that share of it was spoken, `at.done()` for its end. With the line's text, `at('words')`
 *  waits until those words come: the letters before them and the pauses say when. */
const speak = (d, id, text = '') => {
	const t0 = d.now(), len = d.sayDurs[id] * 1000, end = d.say(id, { wait: false });
	const spoken = (s) => { const rests = [...s.matchAll(/<#([\d.]+)#>/g)].reduce((n, m) => n + Number(m[1]) * 1000, 0); return [s.replace(/<#[\d.]+#>/g, '').length, rests]; };
	const share = (words) => { const i = text.indexOf(words); if (i < 0) throw new Error(`${id} does not say "${words}"`); const [all, rests] = spoken(text), [before, rested] = spoken(text.slice(0, i)); return (before / all * (len - rests) + rested) / len; };
	const at = async (when) => { const left = t0 + len * (typeof when === 'string' ? share(when) : when) - d.now(); if (left > 0) await d.sleep(left); };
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
	async 'one-model'(d, D) {
		const names = ['classes', 'API', 'page'], tests = [D.figures.classes, D.figures.api, D.figures.ui], steps = [['draft', 'Draft'], ['submit', 'Submitted'], ['approve', 'Approved']], S = D.screen;
		const level = (i, x) => run(d, 'level', i, x), line = (text) => D.model.findIndex((l) => l.includes(text));
		const shown = (o) => Object.entries(o).map(([name, l]) => [l.result === 'PASS' ? 'good' : 'bad', `level ${name}  ${l.result}`]);
		const grid = { Draft: [0, 0], Submitted: [1, 0], Approved: [2, 0], Cancelled: [0, 1], Rejected: [1, 1] };
		const say = (id) => speak(d, id, D.say[id]), each = async (at, list, todo) => { for (let k = 0; k < list.length; k++) { await at(list[k]); await todo(k); } };
		await run(d, 'tests', S.tests); await run(d, 'diagram', D.moves, grid);
		let at = say('n1');
		await run(d, 'hookOn', 'tests'); run(d, 'words', S.hook, 60);
		const card = async (from, to) => { for (let i = from; i < to; i++) { await run(d, 'test', i); d.sfx('tick'); await d.sleep(330); } };
		await d.sleep(500); await card(0, 1); d.beat('hook');
		await at('one for the button'); await card(1, 2); await at('a few for the classes'); await card(2, 5); await at('more for the API'); await card(5, 8);
		await at.done();

		at = say('n2');
		await run(d, 'open'); await run(d, 'only', 'diagram'); run(d, 'words', S.diagram); d.sfx('whoosh');
		const order = [['Draft', 'None-Draft'], ['Submitted', 'Draft-Submitted'], ['Approved', 'Submitted-Approved'], ['Rejected', 'Submitted-Rejected', 'Rejected-Draft'], ['Cancelled', 'Draft-Cancelled', 'Rejected-Cancelled']];
		for (let i = 0; i < order.length; i++) { await at(.1 + .15 * i); await run(d, 'draw', ...order[i]); d.sfx('tick'); }
		await run(d, 'draw');
		await at.done();

		at = say('n3');
		run(d, 'words', S.file); await run(d, 'file', 'order.kdl', D.model); await at('you write'); await run(d, 'only', 'diagram', 'file'); d.sfx('pop');
		await at('states and arrows'); await run(d, 'light', line('state "Draft"'), line('state "Cancelled"'));
		await at('along with who'); await run(d, 'light', line('action "approve"'), line('action "reject"') - 1); d.sfx('tick');
		await at('That 57-line file'); await run(d, 'unlight'); d.beat('model');
		await at('One test drafts'); await run(d, 'path', S.sequence, steps); await run(d, 'only', 'file', 'path'); d.sfx('whoosh');
		await each(at, ["checks that it's in Draft", 'checks for Submitted', 'checks for Approved'], async (k) => { await run(d, 'step', k); d.sfx('pop'); });
		await at.done();

		at = say('n4');
		run(d, 'words', S.connect); await run(d, 'levels', [['driver', '', S.driver]]); await run(d, 'only', 'file', 'levels');
		await at('one small program'); await level(0, {}); d.sfx('pop');
		await at('say approve'); await level(0, { line: 'approve' }); await run(d, 'light', line('action "approve"'), line('action "reject"') - 1); d.sfx('tick');
		await at("what state the order's"); await level(0, { state: 'Approved', line: '', look: 'good' }); d.sfx('pop');
		await at('the classes, the API'); await run(d, 'levels', names.map((n) => [n, '', 'driver'])); await run(d, 'unlight');
		await each(at, ['the classes, the API', 'the API, and', 'and the page.'], async (k) => { await level(k, {}); d.sfx('tick'); });
		await at.done();

		at = say('n5');
		run(d, 'words', S.run);
		await each(at, ['140 tests on the classes', 'very same 140', 'only needs 25'], async (k) => { await level(k, { state: `${tests[k]} tests`, line: '', look: 'good' }); d.sfx('pop'); });
		await at('every move once'); await run(d, 'light', line('action "draft"'), D.model.length - 1); d.sfx('tick');
		await at('So you know'); await run(d, 'unlight'); for (let k = 0; k < 3; k++) await level(k, { line: S.walked }); d.sfx('chime'); d.beat('tests');
		await at.done();

		at = say('n6');
		run(d, 'words', S.result); await run(d, 'path', S.sequence, steps); await run(d, 'levels', names.map((n) => [n])); await run(d, 'only', 'path', 'levels');
		const walked = async (k) => { await run(d, 'step', k); for (let i = 0; i < 3; i++) await level(i, i === 2 && k === 2 ? { state: 'Submitted', look: 'off' } : { state: steps[k][1], look: k === 2 ? 'good' : '' }); d.sfx(k === 2 ? 'pop' : 'tick'); };
		await each(at, ['a bug in the page', 'on purpose', 'gets approved'], walked);
		const out = [...shown(D.wrong), ['long', D.last]], told = (n) => run(d, 'term', out.map((r, i) => i < n ? r : ['soon', r[1]]));
		await at('The classes pass'); await told(1); await run(d, 'only', 'levels', 'term'); d.sfx('tick');
		await at('the API passes'); await told(2); d.sfx('tick'); await at('points right at the page'); await told(4); d.sfx('pop'); d.beat('named');
		await at.done();

		at = say('n7');
		run(d, 'words', S.part); const alone = async (k, cmd) => { for (let i = 0; i < 3; i++) await level(i, { state: '', look: i === k ? 'good' : 'dim', line: '' }); await run(d, 'term', [['cmd', cmd]]); d.sfx('pop'); };
		for (let i = 0; i < 3; i++) await level(i, { state: '', look: '', line: '' }); await run(d, 'term', [['cmd', `statewalk run order.kdl ${S.all}`]]); d.sfx('tick');
		await at("When you're working"); await alone(0, `statewalk run order.kdl ${S.classes}`); await at("if you're only editing"); await alone(2, `statewalk run order.kdl ${S.page}`);
		await at.done();

		at = say('n8');
		const rows = [S.threads, D.turns.map(([what, who]) => [who === 'c' ? 0 : 1, S.turns[`${who} ${what}`]])], many = D.turns.length;
		run(d, 'words', S.race); await run(d, 'file', 'mutex.kdl', D.race); await run(d, 'threads', ...rows);
		await run(d, 'term', []); await run(d, 'only', 'file'); d.sfx('whoosh');
		const from = D.race.findIndex((l) => l.startsWith('machine "Consumer"')); await at('a small model of its own'); await run(d, 'light', from, from + 30); d.sfx('tick');
		// The story, each step with the words that tell it; then the nine steps once more, as statewalk plays them.
		const turn = async (k) => { await run(d, 'turn', k); d.sfx('tick'); };
		await at('One thread is about'); await run(d, 'only', 'file', 'threads'); await turn(0); await d.sleep(550); await turn(1); await at('just before it does'); await turn(2);
		await at('another puts'); await turn(3); await d.sleep(350); await turn(4); await at('puts an item in and'); await turn(5); await d.sleep(450); await turn(6); await at('wakes whoever'); await turn(7);
		await at('that first thread falls'); await turn(8); await at('with the item sitting'); await run(d, 'rest', S.rest, 'off'); d.sfx('pop'); d.beat('race');
		await at('statewalk finds the nine'); await run(d, 'threads', ...rows); d.sfx('whoosh');
		for (let k = 0; k < many; k++) { await turn(k); await d.sleep(300); }
		await at('the queue fails'); await run(d, 'rest', S.rest, 'off'); d.sfx('pop');
		await at('Then you fix'); run(d, 'words', S.fixed); await run(d, 'levels', [[S.mended]]); await run(d, 'term', [['good', D.mended]]); await run(d, 'only', 'levels', 'term'); await level(0, { state: `${D.figures.queue} tests`, look: 'good' }); d.sfx('chime'); d.beat('mended');
		await at.done();

		at = say('n9');
		run(d, 'words', S.first); await run(d, 'file', 'order.kdl', D.model); await run(d, 'levels', names.map((n) => [n])); await run(d, 'only', 'file', 'levels'); for (let i = 0; i < 3; i++) await level(i, {}); d.sfx('whoosh');
		await at('The model and'); await run(d, 'light', 0, D.model.length - 1); d.sfx('tick'); await at('the small program'); for (let i = 0; i < 3; i++) await level(i, { line: 'driver' }); d.sfx('tick');
		await at('ready to run'); for (let i = 0; i < 3; i++) await level(i, { look: i ? 'dim' : 'good' }); d.sfx('pop'); d.beat('first');
		await at.done();
	},
	async 'would-it-notice'(d, D) {
		const S = D.screen, many = D.figures.wrong, tries = Array.from({ length: many }, () => [S.try, '••••••••']);
		const level = (i, x) => run(d, 'level', i, x), line = (text) => D.model.findIndex((l) => l.includes(text));
		const variant = line('variant "never-locks"'), last = variant + D.figures.variantLines - 1, rule = line('invariant "three-wrong-lock-it"');
		/** The wrong passwords, one after the other, and then what the account is. */
		const signIns = async (at, from, each, end) => {
			await run(d, 'path', S.tries, tries); await run(d, 'levels', [[S.account]]); await run(d, 'only', 'path', 'levels'); await level(0, { look: 'dim' });
			for (let k = 0; k < many; k++) { await at(from + each * k); await run(d, 'step', k); d.sfx('tick'); }
			await at(from + each * many); await level(0, end);
		};
		await run(d, 'file', 'sign-in.kdl', D.model); await run(d, 'path', S.tries, tries); await run(d, 'levels', [[S.account]]);
		let at = speak(d, 'n1');
		await run(d, 'hookOn', 'path', 'levels'); run(d, 'words', S.hook, 60); await level(0, {});
		for (let k = 0; k < many; k++) { await d.sleep(260); await run(d, 'step', k); d.sfx('tick'); }
		for (let k = 0; k < 3; k++) { await level(0, { state: S.locked + '?', look: '' }); await d.sleep(420); await level(0, { state: S.open + '?', look: 'off' }); if (!k) { d.sfx('pop'); d.beat('hook'); } await d.sleep(420); }
		await at.done();

		at = speak(d, 'n2');
		await run(d, 'open'); await run(d, 'hold', variant, last); await run(d, 'only', 'file'); await run(d, 'light', rule); run(d, 'words', S.added); d.sfx('whoosh');
		await at(.24); await run(d, 'light', variant, last); await run(d, 'add', variant, last); d.sfx('pop'); d.beat('added');
		await at(.6); await run(d, 'levels', [[S.model, S.lock], [S.variant, S.none]]); await run(d, 'only', 'file', 'levels'); await level(0, { look: 'good' });
		await at(.72); await level(1, { look: 'off' }); d.sfx('tick');
		await at.done();

		at = speak(d, 'n3');
		const cmd = ['cmd', 'statewalk check sign-in.kdl --variants'];
		await run(d, 'levels', [['three-wrong-lock-it', S.trying]]); await run(d, 'term', [cmd]); await run(d, 'only', 'levels', 'term'); await level(0, {});
		await at(.45); run(d, 'words', S.result); await run(d, 'term', [cmd, ['good', D.result[0]], ['long', D.result[1]]]); await level(0, { state: S.broken, look: 'off' }); d.sfx('pop'); d.beat('found');
		await at.done();

		at = speak(d, 'n4');
		run(d, 'words', S.path); await run(d, 'only', 'path', 'levels'); await signIns(at, .06, .15, { state: S.open, look: 'off' }); d.sfx('pop');
		await at.done();

		at = speak(d, 'n5');
		run(d, 'words', S.noticed); await run(d, 'levels', [['three-wrong-lock-it', S.saw]]); await run(d, 'only', 'levels', 'term'); await level(0, { look: 'good' }); d.sfx('chime'); d.beat('noticed');
		await at(.52); run(d, 'words', S.back); await signIns(at, .58, .09, { state: S.locked, look: 'good' }); d.sfx('chime');
		await at.done();
	},
};
export default async function (d, { name }) { await films[name](d, await d.page.evaluate(() => window.stage.D)); await d.sleep(150); }
