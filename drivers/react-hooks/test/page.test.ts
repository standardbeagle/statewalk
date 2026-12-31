// The page as one file (src/bundle.ts): that it asks the network for nothing, says which plan and build a result is of, and lists what
// nobody checked. That its verdicts are the unit test's, fault by fault, is in sample/stock-grid/faults.ts.
import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { createHash } from 'node:crypto';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { chromium, type Browser, type Page } from 'playwright';
import { buildPage, type BuiltPage } from '../src/bundle.ts';
import { planOf } from '../src/generated.ts';
import type { Plan } from '../src/index.ts';
import type { StatewalkPage } from '../src/player/app.ts';
import type { PageResult } from '../src/player/report.ts';
import { faultyGrid } from '../sample/stock-grid/faulty.ts';

const sample = resolve('sample/stock-grid');
const spec = join(sample, 'page.tsx');

let dir: string;
let browser: Browser;
let plan: Plan;
let built: BuiltPage;

beforeAll(async () => {
  dir = mkdtempSync(join(tmpdir(), 'swrh-page-'));
  plan = await planOf(process.env.STATEWALK ?? 'statewalk', join(sample, 'stock-grid.kdl'));
  built = await buildPage({ spec, plan });
  browser = await chromium.launch();
}, 300_000);
afterAll(async () => {
  await browser?.close();
  rmSync(dir, { recursive: true, force: true });
});

/** The page opened from a file, and every request it makes after that for something that is not in it. */
async function open(html: string, hash = ''): Promise<{ page: Page; requests: string[] }> {
  const file = join(dir, `${createHash('sha256').update(html).digest('hex')}.html`);
  writeFileSync(file, html);
  const url = pathToFileURL(file).href;
  const page = await browser.newPage();
  const requests: string[] = [];
  page.on('request', (r) => r.url().split('#')[0] !== url && !r.url().startsWith('data:') && requests.push(r.url()));
  page.on('websocket', (s) => requests.push(s.url()));
  await page.goto(url + hash);
  await page.waitForFunction(() => 'statewalk' in globalThis);
  return { page, requests };
}
const play = (page: Page, options = {}): Promise<PageResult> =>
  page.evaluate(async (o) => {
    const { statewalk } = globalThis as unknown as { statewalk: StatewalkPage };
    await statewalk.run(o);
    return statewalk.result()!;
  }, options);

describe('the page as one file', () => {
  it('plays the whole plan and asks the network for nothing', async () => {
    const { page, requests } = await open(built.html);
    const result = await play(page);
    expect(result.counts).toEqual({ pass: plan.scenarios.length, fail: 0, error: 0, not_checked: 0 });
    expect(result.ok).toBe(true);
    expect(requests).toEqual([]);
  });

  it('leaves no message port open, since each makes the next message slower in Safari', async () => {
    const { page } = await open(built.html);
    const ports = await page.evaluate(async () => {
      const Real = globalThis.MessageChannel;
      let [opened, closed] = [0, 0];
      globalThis.MessageChannel = function () {
        const channel = new Real();
        for (const port of [channel.port1, channel.port2]) {
          opened++;
          const close = port.close.bind(port);
          port.close = () => (closed++, close());
        }
        return channel;
      } as unknown as typeof MessageChannel;
      const { statewalk } = globalThis as unknown as { statewalk: StatewalkPage };
      await statewalk.run({ scenario: statewalk.scenarios[0] });
      return { opened, closed };
    });
    expect(ports.opened).toBeGreaterThan(0);
    expect(ports.closed).toBe(ports.opened);
  });

  it('refuses a request that the component would make, which the check would see', async () => {
    const ask = (page: Page) => page.evaluate(() => fetch('http://127.0.0.1:9/x').then(() => 'sent', () => 'refused'));
    const shut = await open(built.html);
    expect([await ask(shut.page), shut.requests]).toEqual(['refused', []]);
    // The same page without its policy: the check does see a request.
    const free = await open(built.html.replace(/<meta http-equiv="Content-Security-Policy"[^>]*>/, ''));
    await ask(free.page);
    expect(free.requests).toEqual(['http://127.0.0.1:9/x']);
  });

  it('names the plan and the build in the result, on the page and in the summary', async () => {
    const { page } = await open(built.html);
    const result = await play(page);
    expect(built.fingerprint.plan).toBe(createHash('sha256').update(JSON.stringify(plan)).digest('hex'));
    expect(result.fingerprint).toEqual(built.fingerprint);
    expect(JSON.parse((await page.locator('#statewalk-result').textContent())!)).toEqual(result);
    for (const print of Object.values(built.fingerprint)) expect(await page.locator('main').textContent()).toContain(print);
    const summary = await page.evaluate(() => (globalThis as unknown as { statewalk: StatewalkPage }).statewalk.run());
    expect(summary.fingerprint).toEqual(built.fingerprint);
    // An agent reads it: it does not name each scenario that something was not checked in.
    expect(JSON.stringify(summary).length).toBeLessThan(5_000);
  });

  it('has the same fingerprint when nothing changed, and another build when only the code did', async () => {
    const [again, faulty] = [await buildPage({ spec, plan }), await buildPage({ spec, plan, vite: { plugins: [faultyGrid('sort-keeps-page')] } })];
    expect(again.fingerprint).toEqual(built.fingerprint);
    expect(faulty.fingerprint.plan).toBe(built.fingerprint.plan);
    expect(faulty.fingerprint.build).not.toBe(built.fingerprint.build);
  });

  it('says so when the window has no focus, where no element hears of focus or blur', async () => {
    const { page } = await open(built.html);
    const scenario = plan.scenarios[0].name;
    const deaf = (r: PageResult) => r.notChecked.filter((n) => n.what === 'what focus and blur do').length;
    expect(deaf(await play(page, { scenario }))).toBe(0);
    // Playwright gives every page the focus and has no way to take it, so here focus does what it does in such a window: nothing.
    await page.evaluate(() => void (HTMLElement.prototype.focus = () => {}));
    expect(deaf(await play(page, { scenario }))).toBe(1);
  });

  it('tells the first failures in the summary and counts the others, which the page shows', async () => {
    const { html } = await buildPage({ spec, plan, vite: { plugins: [faultyGrid('editor-pushes-row-out')] } });
    const { page } = await open(html);
    const summary = await page.evaluate(() => (globalThis as unknown as { statewalk: StatewalkPage }).statewalk.run());
    expect(summary.ok).toBe(false);
    expect([summary.failures.length, summary.failures.length + summary.failuresLeftOut]).toEqual([20, summary.counts.fail]);
    expect(await page.locator('main li pre').count()).toBe(summary.counts.fail);
  });

  it('lists what was not checked, with the reason, and never as passed', async () => {
    const hidden: Plan = structuredClone(plan);
    // A step the binding does not know, as the last one of the first scenario; and a field it never shows.
    hidden.requests.push({ text: 'fly', request: { op: 'perform', machine: 'Grid', action: 'fly', instance: 'grid', actor: 'pat', args: {} } } as Plan['requests'][number]);
    const [first] = hidden.scenarios;
    first.steps.push({ do: hidden.requests.length - 1, see: first.steps.at(-1)!.see });
    hidden.machines.Grid.fields.colour = 'string';
    for (const look of hidden.looks) look[hidden.instances.findIndex((i) => i.machine === 'Grid')].fields.colour = 'red';
    const { page } = await open((await buildPage({ spec, plan: hidden })).html);
    const result = await play(page, { walks: false });
    expect(result.scenarios[0]).toMatchObject({ name: first.name, outcome: 'not_checked' });
    expect(result.counts.not_checked).toBe(1);
    expect(result.counts.pass).toBe(plan.scenarios.length - 1);
    expect(result.notChecked).toEqual(expect.arrayContaining([...plan.notChecked, expect.objectContaining({ what: 'fly' }), expect.objectContaining({ what: 'Grid.colour', why: 'the binding never shows it' })]));
    const shown = await page.locator('main').textContent();
    for (const { what, why } of result.notChecked) expect(shown).toContain(`${what}: ${why}`);
  });

  it('runs one scenario, by call or by address, and says that the others were not', async () => {
    const { name } = plan.scenarios[7];
    const called = await play((await open(built.html)).page, { scenario: name });
    const { page } = await open(built.html, `#run=${encodeURIComponent(name)}`);
    const addressed = JSON.parse((await page.locator('#statewalk-result').textContent())!) as PageResult;
    for (const result of [called, addressed]) {
      expect(result.scenarios.map((s) => [s.name, s.outcome])).toEqual([[name, 'pass']]);
      expect(result.only).toBe(name);
      expect(result.notChecked[0]).toEqual({ what: 'every other scenario of the plan', why: `only "${name}" was asked for`, count: plan.scenarios.length - 1 });
    }
  });

  it('answers for its progress while it runs, and refuses a second run', async () => {
    const { page } = await open(built.html);
    const seen = await page.evaluate(async () => {
      const { statewalk } = globalThis as unknown as { statewalk: StatewalkPage };
      const phases = [statewalk.progress().phase];
      const run = statewalk.run({ walks: false });
      const second = await statewalk.run().catch((e: Error) => e.message);
      phases.push(statewalk.progress().phase);
      await run;
      return { phases: [...phases, statewalk.progress().phase], second };
    });
    expect(seen.phases).toEqual(['ready', 'running', 'done']);
    expect(seen.second).toMatch(/^a run is going on/);
    // From outside, as a runner does.
    await page.evaluate(() => void (globalThis as unknown as { statewalk: StatewalkPage }).statewalk.run({ walks: false }));
    const asked = await page.evaluate(() => (globalThis as unknown as { statewalk: StatewalkPage }).statewalk.progress());
    expect(asked).toMatchObject({ phase: 'running', total: plan.scenarios.length });
  });

  it('says which scenario it does not have', async () => {
    const { page } = await open(built.html);
    await expect(play(page, { scenario: 'nobody wrote this' })).rejects.toThrow('the plan has no scenario "nobody wrote this"');
  });
});
