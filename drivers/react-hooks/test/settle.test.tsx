// Two things a real app's hooks lean on, found binding five's hooks: an answer that reaches the hook through TanStack Query (which tells
// its observers on a zero-delay timer) must be on screen, and its consequences started, within the step that gave it; and a page the
// route table renders beside the hook must be inside the spec's providers.
import { describe, expect, it, vi } from 'vitest';
import { QueryClient, QueryClientProvider, notifyManager, useMutation, useQuery } from '@tanstack/react-query';
import * as rr from 'react-router';
import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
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

describe('zero-delay timers under fake timers', () => {
  /** Runs an effect that sets timers; `show` puts a word on screen. The observed fields hold the fake clock's own time. */
  function timerSession(effect: (show: (word: string) => void) => void) {
    let start = 0;
    return new HookSession(
      defineHookDriver({
        name: 'zero-delay',
        setup: () => {
          start = Date.now();
        },
        hook: () => {
          const [word, show] = useState('Waiting');
          useEffect(() => effect(show), []);
          return word;
        },
        observe: ({ result }) => ({ state: String(result), fields: { elapsed: Date.now() - start } }),
      }),
    );
  }

  async function step(session: HookSession, action: string, args: Record<string, unknown> = {}) {
    expect(await session.handle({ op: 'perform', action, args, machine: 'Hook', instance: 'h1' })).toEqual({ result: 'done' });
    const seen = await session.handle({ op: 'observe', machine: 'Hook', instance: 'h1' });
    return { state: seen.state, elapsed: (seen.fields as { elapsed: number }).elapsed };
  }

  it('runs a zero-delay timer that another timer sets, within the step', async () => {
    const session = timerSession((show) => {
      setTimeout(() => setTimeout(() => setTimeout(() => show('Shown'), 0), 0), 100);
    });
    await session.handle({ op: 'reset' });
    expect(await step(session, 'mount')).toEqual({ state: 'Waiting', elapsed: 0 });
    expect(await step(session, 'tick', { ms: 100 })).toEqual({ state: 'Shown', elapsed: 102 });
    await session.handle({ op: 'bye' });
  });

  it('leaves the clock alone when no such timer is due', async () => {
    const session = timerSession((show) => {
      setTimeout(() => undefined, 0);
      clearTimeout(setTimeout(() => show('Cleared'), 0));
      // Cleared by a promise callback, after the timer that set it has run.
      setTimeout(() => {
        const id = setTimeout(() => show('Cancelled'), 0);
        void Promise.resolve().then(() => clearTimeout(Number(id)));
      }, 0);
      // Cleared by a promise that a second timer, due now, queues.
      setTimeout(() => {
        const id = setTimeout(() => show('Cancelled'), 0);
        void Promise.resolve().then(() => setTimeout(() => void Promise.resolve().then(() => clearTimeout(id)), 0));
      }, 0);
      setTimeout(() => show('Early'), 1);
    });
    await session.handle({ op: 'reset' });
    expect(await step(session, 'mount')).toEqual({ state: 'Waiting', elapsed: 0 });
    await session.handle({ op: 'bye' });
  });

  it('runs a nested timer beside a loop that polls on zero-delay timers', async () => {
    const session = timerSession((show) => {
      let ready = false;
      setTimeout(() => setTimeout(() => (ready = true), 0), 0);
      void (async () => {
        while (!ready) await new Promise<void>((r) => setTimeout(r, 0));
        show('Ready');
      })();
    });
    await session.handle({ op: 'reset' });
    expect(await step(session, 'mount')).toEqual({ state: 'Ready', elapsed: 1 });
    await session.handle({ op: 'bye' });
  });

  it("lets an effect's cleanup clear a nested timer first", async () => {
    let polls = 0;
    const session = new HookSession(
      defineHookDriver({
        name: 'poll-until-ready',
        hook: () => {
          const [ready, setReady] = useState(false);
          useEffect(() => {
            if (ready) return;
            let id: ReturnType<typeof setTimeout>;
            const poll = () => {
              polls++;
              id = setTimeout(poll, 0);
              setReady(true);
            };
            id = setTimeout(poll, 100);
            return () => clearTimeout(id);
          }, [ready]);
          return ready;
        },
        observe: ({ result }) => ({ state: result ? 'Ready' : 'Waiting', fields: { elapsed: 0 } }),
      }),
    );
    await session.handle({ op: 'reset' });
    await step(session, 'mount');
    expect((await step(session, 'tick', { ms: 100 })).state).toBe('Ready');
    expect(polls).toBe(1);
    await session.handle({ op: 'bye' });
  });

  it('sees an update after unmount that comes through a nested timer', async () => {
    const session = new HookSession(
      defineHookDriver({
        name: 'late-through-nested',
        hook: () => {
          const [, show] = useState('');
          useEffect(() => () => void setTimeout(() => setTimeout(() => show('late'), 0), 0), []);
        },
        observe: ({ phase }) => ({ state: phase }),
      }),
    );
    await session.handle({ op: 'reset' });
    for (const action of ['mount', 'unmount']) {
      expect(await session.handle({ op: 'perform', action, args: {}, machine: 'Hook', instance: 'h1' })).toEqual({ result: 'done' });
    }
    const seen = await session.handle({ op: 'observe', machine: 'Hook', instance: 'h1' });
    expect(seen.fields).toMatchObject({ lateUpdates: 1, leaks: 0 });
    await session.handle({ op: 'bye' });
  });

  it('ends the step beside a poll that sets and clears a zero-delay timer every time', async () => {
    const session = timerSession(() => {
      const poll = async () => {
        const spinner = setTimeout(() => undefined, 0);
        await Promise.resolve();
        clearTimeout(spinner);
        setTimeout(poll, 0);
      };
      setTimeout(poll, 0);
    });
    await session.handle({ op: 'reset' });
    expect(await step(session, 'mount')).toEqual({ state: 'Waiting', elapsed: 0 });
    await session.handle({ op: 'bye' });
  });

  it('stops after 50 ms at a timer that sets itself again without end', async () => {
    const session = timerSession(() => {
      const again = () => void setTimeout(again, 0);
      again();
    });
    await session.handle({ op: 'reset' });
    expect(await step(session, 'mount')).toEqual({ state: 'Waiting', elapsed: 50 });
    // Unmounting settles twice, within one step's 50 ms.
    expect(await step(session, 'unmount')).toEqual({ state: 'Waiting', elapsed: 100 });
    await session.handle({ op: 'bye' });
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
