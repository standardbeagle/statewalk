/** What a run in a page says: one object for a program, and the same in short for whoever only wants to know what failed. */
import type { NotChecked } from './plan.ts';
import { describePlayFailure, type PlayedScenario } from './player.ts';

/** Which plan was played against which code. Two results can be compared only when they name the same plan. */
export interface Fingerprint {
  /** SHA-256 of the plan, as JSON without spaces. */
  plan: string;
  /** SHA-256 of the page's script and styles: component, bindings, stand-in server, player and React. */
  build: string;
}

export interface TimedScenario extends PlayedScenario {
  ms: number;
}

export interface PageResult {
  schema: 'statewalk.page-result/1';
  fingerprint: Fingerprint;
  model: string;
  /** The browser's user agent. */
  browser: string;
  /** The one scenario that was asked for, or null for all of them. */
  only: string | null;
  walks: boolean;
  /** Something passed, and nothing failed. What was not checked is no failure, and no pass either. */
  ok: boolean;
  counts: Record<PlayedScenario['outcome'], number>;
  ms: number;
  scenarios: TimedScenario[];
  notChecked: NotChecked[];
}

/** How many failures a summary tells. A fault that breaks everything says the same hundreds of times. */
const TOLD = 20;

/** A result in a few KB, where the whole has hundreds: without the scenarios that passed, and with the first failures only. */
export interface PageSummary extends Omit<PageResult, 'schema' | 'scenarios' | 'notChecked'> {
  failures: Array<{ name: string; text: string }>;
  /** How many more scenarios failed. The result has them. */
  failuresLeftOut: number;
  notChecked: Array<Omit<NotChecked, 'scenarios'>>;
}

export function resultOf(run: Omit<PageResult, 'schema' | 'ok' | 'counts'>): PageResult {
  const counts = { pass: 0, fail: 0, error: 0, not_checked: 0 };
  for (const { outcome } of run.scenarios) counts[outcome]++;
  return { schema: 'statewalk.page-result/1', ...run, counts, ok: counts.pass > 0 && counts.fail + counts.error === 0 };
}

export function summaryOf({ schema: _, scenarios, notChecked, ...rest }: PageResult): PageSummary {
  const failed = scenarios.filter((s) => s.failure);
  return {
    ...rest,
    failures: failed.slice(0, TOLD).map((s) => ({ name: s.name, text: describePlayFailure(s) })),
    failuresLeftOut: Math.max(0, failed.length - TOLD),
    notChecked: notChecked.map(({ what, why, count, scenarios: about }) => ({ what, why, count: count ?? about?.length })),
  };
}
