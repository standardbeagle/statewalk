/**
 * Registers a plan's scenarios as Vitest tests, one each, played in this worker with no statewalk running.
 *
 *   planTests(spec, { model: 'models/grid.kdl' })
 *
 * Tests that follow one another go on on one mounted component where the plan has a way. A test run alone, or after one that
 * failed, mounts its own (docs/react-hooks.md). The player itself knows nothing of Vitest (player/player.ts).
 */
import { afterAll, describe, test } from 'vitest';
import { createRoot } from 'react-dom/client';
import { basename, resolve } from 'node:path';
import type { HookDriverSpec } from './driver.ts';
import { planOf } from './generated.ts';
import type { Host } from './host.ts';
import { describePlayFailure, PlanPlayer, type PlayerOptions } from './player/player.ts';
import { renderHookWith } from './player/render.ts';
import { realReact, vitestHost } from './vitest-host.ts';

export interface PlanTestsOptions extends PlayerOptions {
  /** The model file, relative to the working directory or absolute. */
  model: string;
  /** Feature files or directories to play, each scenario whole. Default: what `statewalk gen` writes for the model. */
  features?: string | string[];
  /** The statewalk command, which writes the plan before the tests start. Default $STATEWALK, else `statewalk` on PATH. */
  statewalk?: string;
  /** The name of the group of tests. Default `<model file> played`. */
  name?: string;
  /** Vitest's timeout for each scenario, in ms. Default: the project's. */
  timeout?: number;
}

/** What a player needs in a Vitest worker. */
export async function playerHost(): Promise<Host> {
  const React = await realReact();
  return { ...vitestHost, renderHook: (hook, props, wrapper) => renderHookWith(React, createRoot, hook, props, wrapper) };
}

export function planTests(spec: HookDriverSpec, opts: PlanTestsOptions): void {
  if (process.env.STATEWALK_DRIVER_SOCKET) {
    test.skip(`${opts.name ?? basename(opts.model)}: this worker is statewalk's driver, and plays no plan`, () => undefined);
    return;
  }
  // One after the other in the plan's order, whatever the project's setting: the tests share a component.
  describe(opts.name ?? `${basename(opts.model)} played`, { concurrent: false, shuffle: false }, async () => {
    const plan = await planOf(opts.statewalk ?? process.env.STATEWALK ?? 'statewalk', resolve(opts.model), opts.features === undefined ? undefined : [opts.features].flat().map((f) => resolve(f)));
    const player = new PlanPlayer(spec, plan, await playerHost(), opts);
    afterAll(() => player.close());
    plan.scenarios.forEach(({ name }, index) => {
      // Never retried: a second try would mount fresh, and hide a failure that only the walk shows.
      test(name, { retry: 0, timeout: opts.timeout }, async (ctx) => {
        const played = await player.play(index);
        if (played.outcome === 'not_checked') ctx.skip(`not checked: ${played.why}`);
        if (played.failure) throw new Error(describePlayFailure(played));
      });
    });
    for (const { what, why } of plan.notChecked) test.skip(`not checked: ${what}: ${why}`, () => undefined);
    test('the binding shows all that the model declares', (ctx) => {
      const unseen = player.unseen();
      if (unseen.length > 0) ctx.skip(`not checked: ${unseen.map((u) => `${u.what}: ${u.why} (${u.scenarios!.length} scenarios)`).join('; ')}`);
    });
  });
}
