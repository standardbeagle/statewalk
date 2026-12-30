// The kit's sample: the correct hook passes its model; the racy draft fails it, on both bugs.
import { expect, vi } from 'vitest';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import { defineHookDriver, hookModel, planTests, type StatewalkRun } from '../src/index.ts';
import { useSearch, useSearchRacy, type SearchState } from './use-search.ts';

// Every hook import from 'react' in the code under test goes through the kit's tracked hooks.
vi.mock('react', async (importOriginal) => (await import('../src/react-instrument.ts')).instrumentReact(await importOriginal()));

const model = join(dirname(fileURLToPath(import.meta.url)), 'use-search.kdl');

function searchDriver(name: string, hook: (q: string) => SearchState) {
  return defineHookDriver<{ query: string }, SearchState>({
    name,
    setup: (kit) => kit.installFetch(),
    hook: ({ query }) => hook(query),
    // Mount searches for "a"; each rerender searches for the next letter.
    props: (_args, prev) => ({ query: prev ? String.fromCharCode(prev.query.charCodeAt(0) + 1) : 'a' }),
    observe: ({ phase, result }) => ({
      state: phase,
      shown: result?.data?.request ?? null,
      fields: {
        shown: result?.data ? `r${result.data.request}` : 'none',
        loading: result?.status === 'loading' ? 1 : 0,
        failed: result?.status === 'error' ? 1 : 0,
      },
    }),
  });
}

hookModel(searchDriver('use-search', useSearch), { model, name: 'useSearch keeps the latest answer and stops at unmount' });

hookModel(searchDriver('use-search-racy', useSearchRacy), {
  model,
  name: 'useSearchRacy is caught: an older answer overwrites a newer one, and it updates after unmount',
  verify(run: StatewalkRun) {
    expect(run.ok).toBe(false);
    const mismatched = run.scenarios.flatMap((s) => s.failure?.mismatches ?? []).map((m) => m.instance);
    expect(mismatched).toContain('h1.stale');
    expect(mismatched).toContain('h1.lateUpdates');
  },
});

// The same bindings, each scenario a Vitest test of its own with no statewalk running.
planTests(searchDriver('use-search', useSearch), { model, name: 'useSearch played from a plan' });
