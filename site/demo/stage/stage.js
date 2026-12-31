// The films' pictures. What a scene shows comes from film.json, which capture.mjs makes from the runs.
const D = await (await fetch('film.json')).json();
const $ = (q) => document.querySelector(q);
const wait = (ms) => new Promise((ok) => setTimeout(ok, ms));
const esc = (s) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;');

/** Puts words on the screen, one after the other; the words between asterisks are the ones that count. */
async function words(text, gap = 70) {
	let marked = false;
	$('#words').innerHTML = text.split(' ').map((w) => {
		if (w.startsWith('*')) marked = true;
		const bold = marked; if (w.endsWith('*')) marked = false;
		return `<span>${bold ? '<b>' : ''}${esc(w.replaceAll('*', ''))}${bold ? '</b>' : ''}</span>`;
	}).join(' ');
	await wait(20);
	for (const w of $('#words').children) { w.classList.add('in'); await wait(gap); }
}
const only = (...ids) => { for (const s of document.querySelectorAll('section')) s.classList.toggle('on', ids.includes(s.id)); };

window.stage = {
	D, words, only,
	hook: (text) => { document.body.classList.add('hook'); return words(text, 90); },
	/** Under the hook's words: one bar for each line of the file, then one square for each path, all drawn within `ms`. */
	pour(lines, paths, ms) {
		$('#pour .bars').innerHTML = lines.map((l) => `<i style="width:${Math.min(100, 8 + l.trim().length * 1.6)}%"></i>`).join('');
		$('#pour .cells').innerHTML = '<i></i>'.repeat(paths);
		const all = [...document.querySelectorAll('#pour i')], t0 = performance.now(), split = lines.length;
		return new Promise((ok) => { const step = () => {
			const t = Math.min(1, (performance.now() - t0) / ms), to = t < .3 ? Math.round(split * t / .3) : split + Math.round(paths * (t - .3) / .7);
			for (let i = 0; i < to; i++) all[i].classList.add('in');
			t < 1 ? requestAnimationFrame(step) : ok();
		}; step(); });
	},
	/** The hook's picture is a section of the stage instead of the bars and squares. */
	hookOn(...ids) { document.body.classList.add('hook', 'shown'); only(...ids); },
	open: () => document.body.classList.remove('hook', 'shown'),

	file(name, lines) {
		$('#file .name').textContent = name;
		$('#file .code').innerHTML = `<div>${lines.map((l) => `<span>${esc(l).replace(/(\/\/.*)$/, '<i>$1</i>') || ' '}</span>`).join('')}</div>`;
	},
	/** Scrolls the file until line `from` is near the top, and lights the lines from..to. */
	light(from, to = from) {
		const all = [...$('#file .code div').children], box = $('#file .code'), body = $('#file .code div');
		all.forEach((l, i) => { l.classList.toggle('hl', i >= from && i <= to); l.classList.toggle('dim', i < from || i > to); });
		const up = Math.max(0, Math.min(all[from].offsetTop - box.clientHeight * .3, body.scrollHeight - box.clientHeight + 36));
		body.style.transform = `translateY(${-up}px)`;
	},

	unlight() { for (const l of $('#file .code div').children) l.classList.remove('hl', 'dim'); $('#file .code div').style.transform = ''; },

	/** Panels: [name, state, what is said below]. `level` changes one of them: its state, its line, and 'good', 'off' or ''. */
	levels(rows) { $('#levels').innerHTML = rows.map(([a, b = '', c = '']) => `<div class="level"><span>${esc(a)}</span><b>${esc(b)}</b><small>${esc(c)}</small></div>`).join(''); },
	level(i, { state, line, look } = {}) {
		const l = $('#levels').children[i]; l.classList.add('in');
		if (state !== undefined) l.querySelector('b').textContent = state;
		if (line !== undefined) l.querySelector('small').textContent = line;
		if (look !== undefined) l.className = `level in ${look}`;
	},

	/** Lines from..to come into the file one by one, as added. `hold` hides them first. */
	hold(from, to) { [...$('#file .code div').children].slice(from, to + 1).forEach((l) => l.classList.add('out')); },
	async add(from, to, gap = 260) { for (const l of [...$('#file .code div').children].slice(from, to + 1)) { l.classList.remove('out'); l.classList.add('plus'); await wait(gap); } },

	/** One small square for each path, in groups: [label, how many]. */
	field(groups, unit) {
		$('#field .count b').textContent = '0'; $('#field .count span').textContent = unit;
		$('#field .groups').innerHTML = groups.map(([label, many]) => `<div class="group"><p><b>${many}</b> ${esc(label)}</p><div class="cells">${'<i></i>'.repeat(many)}</div></div>`).join('');
	},
	fill(ms) {
		const cells = [...document.querySelectorAll('#field .cells i')], t0 = performance.now(); let done = 0;
		return new Promise((ok) => { const step = () => {
			const to = Math.min(cells.length, Math.round(cells.length * (performance.now() - t0) / ms));
			for (; done < to; done++) cells[done].classList.add('in');
			$('#field .count b').textContent = done; done < cells.length ? requestAnimationFrame(step) : ok();
		}; step(); });
	},
	/** Lights one group of paths, or all of them (-1). */
	group: (i) => document.querySelectorAll('.group').forEach((g, k) => g.classList.toggle('dim', i >= 0 && k !== i)),
	/** The paths are walked: each square blinks as its path is, and stays lit. */
	async walk(ms) {
		const cells = [...document.querySelectorAll('#field .cells i')]; cells.forEach((c) => c.classList.remove('in')); await wait(200);
		await window.stage.fill(ms - 200);
	},

	/** A path's steps: [what is done, what is seen, 'no' for one that must be refused]. */
	path(kind, steps) { $('#path .kind').textContent = kind; $('#path ol').innerHTML = steps.map(([a, b, c = '']) => `<li class="${c}">${esc(a)}<small>${esc(b)}</small></li>`).join(''); },
	/** The comparison after each step: [what is done, the state in the file, the state the code is in]. */
	compare(rows) {
		for (const r of document.querySelectorAll('#compare .row:not(.head)')) r.remove();
		$('#compare').insertAdjacentHTML('beforeend', rows.map(([a, b, c]) => `<div class="row"><span>${esc(a)}</span><b>${esc(b)}</b><b class="${b === c ? 'same' : 'other'}">${esc(c)}</b></div>`).join(''));
	},
	compared: (i) => document.querySelectorAll('#compare .row:not(.head)')[i].classList.add('in'),
	term(rows) { $('#term').innerHTML = rows.map(([c, t]) => `<div class="${c}">${esc(t)}</div>`).join(''); },
	step: (i) => $('#path ol').children[i].classList.add('in'),
};
document.body.dataset.ready = '1';
