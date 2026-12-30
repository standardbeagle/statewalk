/**
 * Faults somebody else chose, one at a time in the grid: the player has to say of every scenario what the main driver says, in
 * Vitest and in the page (bundle.ts) in a browser, with walks and without. Which faults are caught is written down here, the missed ones too.
 * Each part is a test file of its own (faults.N.test.ts), so that they run side by side.
 */
import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import * as playwright from 'playwright';
import faulty from 'virtual:faulty-grids';
import { buildPage } from '../../src/bundle.ts';
import { PlanPlayer, playerHost, runHookModel } from '../../src/index.ts';
import { planOf } from '../../src/generated.ts';
import type { Plan } from '../../src/index.ts';
import type { StatewalkPage } from '../../src/player/app.ts';
import type { PageResult } from '../../src/player/report.ts';
import { gridDriver } from './bindings.tsx';
import { StockGrid } from './StockGrid.tsx';
import { faultyGrid } from './faulty.ts';

const here = dirname(fileURLToPath(import.meta.url));
const model = join(here, 'stock-grid.kdl');
const grids = [{ name: 'none', what: 'the grid as it is', layout: false, StockGrid }, ...faulty];

/** The faults no scenario shows, and why. The model was finished before they were chosen, and was not changed for them. */
const missed: Record<string, string> = {
  'superseded-answer-still-counts': 'the model has one save, and no answer to an earlier attempt after a retry',
  'lost-save-not-busy': 'the model says a second save is out of its bounds while one is lost, so nobody tries it',
  'enter-while-saving-discards-draft': 'the same while one is on its way',
  'page-clamp-uses-old-state': 'the model has the rule, but gen covers moves and pairs of them, and none empties the page that is shown',
};

/** The browsers of Playwright to compare with, by name. */
const browsers = (process.env.PAGE_BROWSERS ?? 'chromium').split(',') as Array<'chromium' | 'firefox' | 'webkit'>;

interface InPage {
  fresh: PageResult;
  walks: PageResult;
}

/** Builds the page of a grid and plays it in a browser that has nothing else. */
async function playInPage(browser: playwright.Browser, plan: Plan, fault: string): Promise<InPage> {
  const { html } = await buildPage({ spec: join(here, 'page.tsx'), plan, vite: { plugins: fault === 'none' ? [] : [faultyGrid(fault)] } });
  const dir = mkdtempSync(join(tmpdir(), 'swrh-page-'));
  try {
    writeFileSync(join(dir, 'page.html'), html);
    const page = await browser.newPage();
    await page.goto(pathToFileURL(join(dir, 'page.html')).href);
    const play = (walks: boolean) =>
      page.evaluate(async (w) => {
        const { statewalk } = globalThis as unknown as { statewalk: StatewalkPage };
        await statewalk.run({ walks: w });
        return statewalk.result()!;
      }, walks);
    const played = { fresh: await play(false), walks: await play(true) };
    await page.close();
    return played;
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

const verdicts = (played: { scenarios: Array<{ name: string; outcome: string; failure: { kind: string } | null }> }) =>
  Object.fromEntries(played.scenarios.map((s) => [s.name, s.failure ? `${s.outcome}: ${s.failure.kind}` : s.outcome]));
/** The scenarios that two of them judge differently. */
const differing = (one: Record<string, string>, other: Record<string, string>) =>
  Object.keys(one).filter((name) => one[name] !== other[name]).map((name) => `${name}: ${one[name]} and ${other[name]}`);
const failing = (played: { scenarios: Array<{ outcome: string }> }) => played.scenarios.filter((s) => s.outcome === 'fail' || s.outcome === 'error').length;

/** Part `part` of `parts` of the grids. */
export function compareVerdicts(part: number, parts: number): void {
  const mine = grids.filter((_, i) => i % parts === part);
  let plan: Plan;
  const open: Array<[string, playwright.Browser]> = [];
  beforeAll(async () => {
    plan = await planOf(process.env.STATEWALK ?? 'statewalk', model);
    for (const name of browsers) open.push([name, await playwright[name].launch()]);
  }, 300_000);

  const table: string[] = [];
  afterAll(async () => {
    for (const [, browser] of open) await browser.close();
    console.log(`fault: scenarios that fail alone / in walks / only in the walk, and ms for all of them\n${table.join('\n')}`);
  });
  const row = (where: string, played: { scenarios: Array<{ outcome: string; failure: { onlyInWalk: boolean } | null }> }, alone: { scenarios: Array<{ outcome: string }> }, ms: number[]) =>
    table.push(`${where}: ${failing(alone)} / ${failing(played)} / ${played.scenarios.filter((s) => s.failure?.onlyInWalk).length}, ${ms.map(Math.round).join(' / ')} ms`);

  describe.each(mine)('$name: $what', ({ name, layout, StockGrid }) => {
    it('gets one verdict from the main driver, the player and the page', async () => {
      const spec = gridDriver(name, StockGrid);
      const main = await runHookModel(spec, { model, confirm: false });
      const times = [performance.now()];
      const fresh = await new PlanPlayer(spec, plan, await playerHost(), { walks: false }).playAll();
      times.push(performance.now());
      const walks = await new PlanPlayer(spec, plan, await playerHost()).playAll();
      times.push(performance.now());
      row(`${name} in Vitest`, walks, fresh, [times[1] - times[0], times[2] - times[1]]);
      expect(differing(verdicts(fresh), verdicts(main))).toEqual([]);
      const caught = name !== 'none' && !layout && !(name in missed);
      expect({ alone: failing(fresh) > 0, inWalks: failing(walks) > 0 }).toEqual({ alone: caught, inWalks: caught });

      for (const [where, browser] of open) {
        const page = await playInPage(browser, plan, name);
        row(`${name} in ${where}`, page.walks, page.fresh, [page.fresh.ms, page.walks.ms]);
        const alone = differing(verdicts(fresh), verdicts(page.fresh));
        const inWalks = differing(verdicts(walks), verdicts(page.walks));
        if (!layout) expect({ where, alone, inWalks }).toEqual({ where, alone: [], inWalks: [] });
        else {
          // The one difference there may be: jsdom has no layout, so every scenario passes there, and the page sees the row go.
          expect(alone.length).toBeGreaterThan(0);
          expect([...alone, ...inWalks].filter((d) => !d.endsWith(': pass and fail: data-mismatch'))).toEqual([]);
          const rows = page.fresh.scenarios.flatMap((s) => s.failure?.mismatches ?? []).map((m) => `${m.instance.replace(/^.*\./, '')} ${m.observed}`);
          expect([...new Set(rows)]).toEqual(['place 0']);
        }
      }
    });
  });
}
