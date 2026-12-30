/**
 * Faults somebody else chose, one at a time in the grid: the player has to say of every scenario what the main driver says, in
 * Vitest and in a plain page in Chromium, with walks and without. Which faults are caught is written down here, the missed ones too.
 * Each part is a test file of its own (faults.N.test.ts), so that they run side by side.
 */
import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';
import { build } from 'vite';
import faulty from 'virtual:faulty-grids';
import { PlanPlayer, playerHost, runHookModel, type PlayedPlan } from '../../src/index.ts';
import { planOf } from '../../src/generated.ts';
import type { Plan } from '../../src/index.ts';
import { gridDriver } from './bindings.tsx';
import { StockGrid } from './StockGrid.tsx';
import { faultyGrids } from './faulty.ts';

const here = dirname(fileURLToPath(import.meta.url));
const model = join(here, 'stock-grid.kdl');
const grids = [{ name: 'none', what: 'the grid as it is', StockGrid }, ...faulty];

/** The faults no scenario shows, and why. The model was finished before they were chosen, and was not changed for them. */
const missed: Record<string, string> = {
  'superseded-answer-still-counts': 'the model has one save, and no answer to an earlier attempt after a retry',
  'lost-save-not-busy': 'the model says a second save is out of its bounds while one is lost, so nobody tries it',
  'enter-while-saving-discards-draft': 'the same while one is on its way',
  'page-clamp-uses-old-state': 'the model has the rule, but gen covers moves and pairs of them, and none empties the page that is shown',
};

interface InPage {
  fresh: Record<string, PlayedPlan>;
  walks: Record<string, PlayedPlan>;
}

/** Plays every grid in a page that has nothing but the bundle. */
async function playInChromium(plan: Plan, only: string[]): Promise<InPage> {
  const built = await build({
    configFile: false,
    logLevel: 'error',
    mode: 'development',
    define: { 'process.env.NODE_ENV': '"development"' },
    plugins: [faultyGrids()],
    build: { write: false, minify: false, lib: { entry: join(here, 'page.tsx'), formats: ['iife'], name: 'stockGrid' } },
  });
  const [{ output }] = [built].flat() as Array<{ output: Array<{ code: string }> }>;
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage();
    await page.addScriptTag({ content: output[0].code });
    const play = (walks: boolean) => page.evaluate(([p, w, o]) => (globalThis as any).playInPage(p, w, o), [plan, walks, only] as const);
    return { fresh: await play(false), walks: await play(true) };
  } finally {
    await browser.close();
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
  let inPage: InPage;
  beforeAll(async () => {
    plan = await planOf(process.env.STATEWALK ?? 'statewalk', model);
    inPage = await playInChromium(plan, mine.map((g) => g.name));
  }, 300_000);

  const table: string[] = [];
  afterAll(() => console.log(`fault: scenarios that fail alone / in walks / only in the walk\n${table.join('\n')}`));

  describe.each(mine)('$name: $what', ({ name, StockGrid }) => {
    it('gets one verdict from the main driver, the player and the page', async () => {
      const spec = gridDriver(name, StockGrid);
      const main = await runHookModel(spec, { model, confirm: false });
      const fresh = await new PlanPlayer(spec, plan, await playerHost(), { walks: false }).playAll();
      const walks = await new PlanPlayer(spec, plan, await playerHost()).playAll();
      table.push(`${name}: ${failing(fresh)} / ${failing(walks)} / ${walks.scenarios.filter((s) => s.failure?.onlyInWalk).length}`);
      expect({
        playerAndMainDriver: differing(verdicts(fresh), verdicts(main)),
        vitestAndPage: differing(verdicts(fresh), verdicts(inPage.fresh[name])),
        vitestAndPageInWalks: differing(verdicts(walks), verdicts(inPage.walks[name])),
      }).toEqual({ playerAndMainDriver: [], vitestAndPage: [], vitestAndPageInWalks: [] });
      const caught = name !== 'none' && !(name in missed);
      expect({ alone: failing(fresh) > 0, inWalks: failing(walks) > 0 }).toEqual({ alone: caught, inWalks: caught });
    });
  });
}
