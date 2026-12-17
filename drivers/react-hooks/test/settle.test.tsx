// Two things a real app's hooks lean on, found binding five's hooks: an answer that reaches the hook through TanStack Query (which tells
// its observers on a zero-delay timer) must be on screen, and its consequences started, within the step that gave it; and a page the
// route table renders beside the hook must be inside the spec's providers.
import { describe, expect, it, vi } from 'vitest';
import { QueryClient, QueryClientProvider, notifyManager, useMutation, useQuery } from '@tanstack/react-query';
import * as rr from 'react-router';
import { createContext, useContext, useEffect, type ReactNode } from 'react';
import { HookSession, defineHookDriver, memoryRouter, type Kit } from '../src/index.ts';

vi.mock('react', async (importOriginal) => (await import('../src/react-instrument.ts')).instrumentReact(await importOriginal()));

/** Reads a schema, then writes once it has it: the shape of a hook whose write waits on a read. */
function useWriteAfterRead(kit: Kit, write: () => Promise<unknown>) {
  const schema = useQuery({ queryKey: ['schema'], queryFn: () => Promise.resolve({ ready: true }) });
  const save = useMutation({ mutationFn: write });
  const ready = schema.data?.ready === true;
  useEffect(() => {
    if (ready) save.mutate();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [ready]);
  return { ready, saved: save.isSuccess, requests: kit.requests.started().length };
}

function querySpec(fakeTimers: boolean) {
  return defineHookDriver<Record<string, never>, ReturnType<typeof useWriteAfterRead>, { write: () => Promise<unknown>; client: QueryClient }>({
    name: 'write-after-read',
    fakeTimers,
    setup: (kit) => ({ write: kit.deferred('write'), client: new QueryClient({ defaultOptions: { queries: { retry: false } } }) }),
    wrapper:
      ({ setup }) =>
      ({ children }) => <QueryClientProvider client={setup.client}>{children}</QueryClientProvider>,
    hook: (_p, { kit, setup }) => useWriteAfterRead(kit, setup.write),
    observe: ({ result }) => ({ state: result?.saved ? 'Saved' : result?.ready ? 'Writing' : 'Reading' }),
  });
}

async function steps(session: HookSession, actions: Array<[string, string?]>) {
  await session.handle({ op: 'reset' });
  const seen: string[] = [];
  for (const [action, instance] of actions) {
    const r = await session.handle({ op: 'perform', action, args: {}, machine: instance?.startsWith('r') ? 'Request' : 'Hook', instance: instance ?? 'h1' });
    if (r.result !== 'done') throw new Error(`${action}: ${JSON.stringify(r)}`);
    seen.push(String((await session.handle({ op: 'observe', machine: 'Hook', instance: 'h1' })).state));
  }
  await session.handle({ op: 'bye' });
  return seen;
}

describe('TanStack Query', () => {
  for (const fake of [true, false]) {
    it(`settles a read, the write it starts and that write's answer within their steps (${fake ? 'fake' : 'real'} timers)`, async () => {
      expect(await steps(new HookSession(querySpec(fake)), [['mount'], ['resolve', 'r1']])).toEqual(['Writing', 'Saved']);
    });
  }

  it('leaves notifyManager as it found it after the scenario', async () => {
    const before = vi.fn();
    notifyManager.setScheduler(before);
    try {
      await steps(new HookSession(querySpec(true)), [['mount']]);
      notifyManager.schedule(() => undefined);
      expect(before).toHaveBeenCalled();
    } finally {
      notifyManager.setScheduler((cb) => setTimeout(cb, 0));
    }
  });
});

describe('providers and the router', () => {
  it("wraps the whole route table, so a page beside the hook reads the wrapper's context", async () => {
    const Theme = createContext('none');
    function Page() {
      return <p data-testid="page">{useContext(Theme)}</p>;
    }
    let pageSaw = '';
    const session = new HookSession(
      defineHookDriver({
        name: 'providers',
        wrapper:
          () =>
          ({ children }: { children: ReactNode }) => <Theme.Provider value="dark">{children}</Theme.Provider>,
        router: () =>
          memoryRouter(rr as any, {
            routes: (hook) => [{ path: '*', element: <>{hook}<Page /></> }],
          }),
        hook: () => useContext(Theme),
        observe: ({ result }) => {
          pageSaw = document.querySelector('[data-testid="page"]')?.textContent ?? '';
          return { state: String(result) };
        },
      }),
    );
    expect(await steps(session, [['mount']])).toEqual(['dark']);
    expect(pageSaw).toBe('dark');
  });
});
