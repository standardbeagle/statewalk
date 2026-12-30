/**
 * The page of a bundle (bundle.ts): plays the plan it holds, all of it or one scenario, and shows the result. `globalThis.statewalk`
 * is the way in for a program; the address's `#run` and `#run=<scenario>` start a run where none can call it.
 */
import type { HookDriverSpec } from '../driver.ts';
import type { Host } from '../host.ts';
import type { NotChecked, Plan } from './plan.ts';
import { describePlayFailure, PlanPlayer } from './player.ts';
import { resultOf, summaryOf, type Fingerprint, type PageResult, type PageSummary, type TimedScenario } from './report.ts';

// Taken at load, before any scenario fakes them.
const realTimeout = globalThis.setTimeout.bind(globalThis);
const now = performance.now.bind(performance);

/** How long the page plays before it lets the browser answer whoever asks for progress. */
const BREATH_MS = 50;

export interface RunOptions {
  /** The name of the one scenario to play. Default: all of them. */
  scenario?: string;
  /** Go on from the scenario before, where the plan has a way (default). */
  walks?: boolean;
}

export type Progress =
  | { phase: 'ready' }
  | { phase: 'running'; done: number; total: number; scenario: string }
  | { phase: 'done'; ok: boolean }
  /** The run itself broke off, so there is no result. */
  | { phase: 'broken'; error: string };

export interface StatewalkPage {
  readonly fingerprint: Fingerprint;
  readonly model: string;
  readonly scenarios: string[];
  /** Plays, and resolves with what failed and what was not checked. Refuses while a run goes on. */
  run(options?: RunOptions): Promise<PageSummary>;
  progress(): Progress;
  /** All of the last run, the scenarios that passed too. Null until one is done. */
  result(): PageResult | null;
}

export interface PageParts {
  spec: HookDriverSpec;
  host: Host;
  plan: Plan;
  fingerprint: Fingerprint;
}

/** Whether elements of this page hear of focus and blur. A browser tells them only in the window that has the focus. */
function hearsFocus(): boolean {
  window.focus();
  const probe = document.body.appendChild(document.createElement('input'));
  let heard = false;
  probe.onfocus = () => (heard = true);
  probe.focus();
  probe.remove();
  return heard;
}

const NO_FOCUS: NotChecked = {
  what: 'what focus and blur do',
  why: 'this window has no focus, so the browser tells no element of either; a component that waits for one can fail here without a fault',
};

export function playerPage({ spec, host, plan, fingerprint }: PageParts): StatewalkPage {
  let state: Exclude<Progress, { phase: 'done' }> | { phase: 'done'; result: PageResult } = { phase: 'ready' };
  const names = plan.scenarios.map((s) => s.name);

  const move = (next: typeof state) => {
    state = next;
    view.show(next);
  };

  async function play(indices: number[], only: string | null, walks: boolean): Promise<PageResult> {
    const deaf = hearsFocus() ? [] : [NO_FOCUS];
    const player = new PlanPlayer(spec, plan, host, { walks });
    const scenarios: TimedScenario[] = [];
    const began = now();
    let breath = began;
    try {
      for (const index of indices) {
        const start = now();
        if (start - breath > BREATH_MS) {
          move({ phase: 'running', done: scenarios.length, total: indices.length, scenario: names[index] });
          await new Promise<void>((ok) => realTimeout(ok, 0));
          breath = now();
        }
        const from = now();
        scenarios.push({ ...(await player.play(index)), ms: now() - from });
      }
    } finally {
      await player.close();
    }
    const others: NotChecked[] = only === null ? [] : [{ what: 'every other scenario of the plan', why: `only "${only}" was asked for`, count: names.length - 1 }];
    return resultOf({
      fingerprint,
      model: plan.model,
      browser: navigator.userAgent,
      only,
      walks,
      ms: now() - began,
      scenarios,
      notChecked: [...deaf, ...others, ...plan.notChecked, ...player.unseen()],
    });
  }

  const page: StatewalkPage = {
    fingerprint,
    model: plan.model,
    scenarios: names,
    async run({ scenario, walks = true } = {}) {
      if (state.phase === 'running') throw new Error(`a run is going on, at ${state.done} of ${state.total}`);
      const indices = names.flatMap((name, i) => (scenario === undefined || name === scenario ? [i] : []));
      if (indices.length === 0) throw new Error(scenario === undefined ? 'the plan has no scenarios' : `the plan has no scenario "${scenario}"`);
      move({ phase: 'running', done: 0, total: indices.length, scenario: names[indices[0]] });
      try {
        const result = await play(indices, scenario ?? null, walks);
        move({ phase: 'done', result });
        return summaryOf(result);
      } catch (e) {
        move({ phase: 'broken', error: e instanceof Error ? (e.stack ?? e.message) : String(e) });
        throw e;
      }
    },
    progress: () => (state.phase === 'done' ? { phase: 'done', ok: state.result.ok } : state),
    result: () => (state.phase === 'done' ? state.result : null),
  };

  const view = createView(page);
  Object.assign(globalThis, { statewalk: page });
  const asked = location.hash.match(/^#run(?:=(.*))?$/);
  // What goes wrong is on the page already.
  if (asked) page.run({ scenario: asked[1] && decodeURIComponent(asked[1]) }).catch((e) => view.say(String(e)));
  return page;
}

const STYLE = `
:host { font: 14px/1.5 system-ui, sans-serif; color: #1b1b1b; background: #fff; }
:host([data-phase=running]) { position: fixed; inset: auto 0 0 0; pointer-events: none; }
:host([data-phase=running]) .rest { display: none; }
main { padding: 12px 16px; max-width: 70rem; }
code, pre { font: 12px/1.5 ui-monospace, monospace; overflow-wrap: anywhere; white-space: pre-wrap; }
[role=status] { font-weight: 600; margin: 0; }
h2 { font-size: 1em; margin: 1em 0 .25em; }
input { width: min(40rem, 60vw); }
`;

/**
 * The page's own part. It is in a shadow root because bindings look in the whole document for what the component shows, and
 * they must not find the report there. While a run goes on it takes no room, so that the component's layout is its own.
 */
function createView(page: StatewalkPage) {
  const host = document.body.appendChild(document.createElement('div'));
  const root = host.attachShadow({ mode: 'open' });
  const el = (tag: string, text = '', ...children: Node[]) => {
    const made = document.createElement(tag);
    made.textContent = text;
    made.append(...children);
    return made;
  };
  const status = el('p', 'Ready');
  status.setAttribute('role', 'status');
  const report = el('div');
  const name = el('input') as HTMLInputElement;
  name.setAttribute('aria-label', 'One scenario to run, or empty for all');
  name.placeholder = `All ${page.scenarios.length} scenarios, or the name of one`;
  name.setAttribute('list', 'names');
  const names = el('datalist', '', ...page.scenarios.map((s) => Object.assign(document.createElement('option'), { value: s })));
  names.id = 'names';
  const run = el('button', 'Run');
  run.onclick = () => void page.run({ scenario: name.value || undefined }).catch((e) => say(String(e)));
  const rest = el('div', '', el('p', '', name, names, run), el('code', `plan ${page.fingerprint.plan}\nbuild ${page.fingerprint.build}`), report);
  rest.className = 'rest';
  root.append(el('style', STYLE), el('main', '', el('h1', page.model), status, rest));

  /** The whole result as JSON, for whoever can read the page and not call into it. */
  let json: HTMLElement | undefined;

  function say(text: string): void {
    status.textContent = text;
    document.title = `${page.model}: ${text.split('\n', 1)[0]}`;
  }

  function section(title: string, items: Node[]): Node[] {
    return items.length ? [el('h2', `${title} (${items.length})`), el('ul', '', ...items)] : [];
  }

  return {
    say,
    show(state: Exclude<Progress, { phase: 'done' }> | { phase: 'done'; result: PageResult }): void {
      host.dataset.phase = state.phase;
      json?.remove();
      report.replaceChildren();
      if (state.phase === 'running') return say(`Running ${state.done} of ${state.total}: ${state.scenario}`);
      if (state.phase === 'broken') return say(`Broke off: ${state.error}`);
      if (state.phase === 'ready') return say('Ready');
      const { result } = state;
      const { notChecked } = summaryOf(result);
      const { pass, fail, error, not_checked } = result.counts;
      say(`${result.ok ? 'Passed' : 'Not passed'}: ${pass} passed, ${fail} failed, ${error} errors, ${not_checked} not checked, in ${Math.round(result.ms)} ms`);
      json = document.body.appendChild(Object.assign(document.createElement('script'), { type: 'application/json', id: 'statewalk-result' }));
      json.textContent = JSON.stringify(result);
      report.append(
        el('p', `${result.browser}. ${result.only === null ? 'All scenarios' : `Only "${result.only}"`}, ${result.walks ? 'in walks' : 'each from a fresh mount'}.`),
        ...section('Failed', result.scenarios.filter((s) => s.failure).map((s) => el('li', s.name, el('pre', describePlayFailure(s))))),
        ...section('Not checked', notChecked.map((n) => el('li', `${n.what}: ${n.why}${n.count ? ` (${n.count} scenarios)` : ''}`))),
        el('details', '', el('summary', `Passed (${pass})`), el('ul', '', ...result.scenarios.filter((s) => s.outcome === 'pass').map((s) => el('li', `${s.name} (${s.ms.toFixed(1)} ms)`)))),
      );
    },
  };
}
