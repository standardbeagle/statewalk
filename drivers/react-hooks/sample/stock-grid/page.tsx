/** The sample in a plain page: the same plan, bindings and grids as in Vitest, with nothing of Node or Vitest (faults.ts). */
import * as React from 'react';
import { createRoot } from 'react-dom/client';
import fakeTimers from '@sinonjs/fake-timers';
import faulty from 'virtual:faulty-grids';
import { pageHost } from '../../src/player/page-host.ts';
import type { Plan } from '../../src/player/plan.ts';
import { PlanPlayer, type PlayedPlan } from '../../src/player/player.ts';
import { gridDriver } from './bindings.tsx';
import { StockGrid } from './StockGrid.tsx';

export async function playInPage(plan: Plan, walks: boolean, only: string[]): Promise<Record<string, PlayedPlan>> {
  const played: Record<string, PlayedPlan> = {};
  for (const grid of [{ name: 'none', StockGrid }, ...faulty].filter((g) => only.includes(g.name))) {
    played[grid.name] = await new PlanPlayer(gridDriver(grid.name, grid.StockGrid), plan, pageHost({ React, createRoot, fakeTimers }), { walks }).playAll();
  }
  return played;
}

Object.assign(globalThis, { playInPage });
