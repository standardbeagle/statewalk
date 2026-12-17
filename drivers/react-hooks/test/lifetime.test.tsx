// The kit's instrumentation, checked without statewalk: a session is driven with protocol requests and
// its lifetime fields must name each defect, and stay 0 for the correct twin.
import { describe, expect, it, vi } from 'vitest';
import { useEffect, useRef, useState, useSyncExternalStore } from 'react';
import { HookSession, defineHookDriver, type HookDriverSpec, type Kit } from '../src/index.ts';

vi.mock('react', async (importOriginal) => (await import('../src/react-instrument.ts')).instrumentReact(await importOriginal()));

async function drive(spec: HookDriverSpec<any, any, any>, steps: Array<[string, Record<string, unknown>?, string?, string?]>) {
  const s = new HookSession(spec);
  await s.handle({ op: 'reset' });
  for (const [action, args, machine, instance] of steps) {
    const r = await s.handle({ op: 'perform', action, args: args ?? {}, machine: machine ?? 'Hook', instance: instance ?? 'h1' });
    if (r.result !== 'done') throw new Error(`${action}: ${JSON.stringify(r)}`);
  }
  const obs = await s.handle({ op: 'observe', machine: 'Hook', instance: 'h1' });
  await s.handle({ op: 'bye' });
  return obs.fields as Record<string, number>;
}

function useTicker(clean: boolean) {
  const [n, setN] = useState(0);
  useEffect(() => {
    const id = setInterval(() => setN((x) => x + 1), 1000);
    return clean ? () => clearInterval(id) : undefined;
  }, []);
  return n;
}

function useResize(clean: boolean) {
  const [w, setW] = useState(0);
  useEffect(() => {
    const on = () => setW(window.innerWidth);
    window.addEventListener('resize', on);
    return clean ? () => window.removeEventListener('resize', on) : undefined;
  }, []);
  return w;
}

function useChannel(kit: Kit, clean: boolean) {
  const [v, setV] = useState<unknown>(null);
  useEffect(() => {
    const off = kit.emitter('feed').subscribe(setV);
    return clean ? off : undefined;
  }, [kit]);
  return v;
}

function useUnstable(onChange: () => void) {
  // A dependency recreated every render: the effect re-runs on every parent render.
  const options = { onChange };
  useEffect(() => {
    options.onChange();
  }, [options]);
}

describe('lifetime fields', () => {
  it('an interval left running after unmount is a leak, and its tick a late update', async () => {
    const spec = (clean: boolean) => defineHookDriver({ name: 'ticker', hook: () => useTicker(clean) });
    const bad = await drive(spec(false), [['mount'], ['unmount'], ['tick', { ms: 1000 }]]);
    expect(bad.leaks).toBe(1);
    expect(bad.lateUpdates).toBe(1);
    const good = await drive(spec(true), [['mount'], ['unmount'], ['tick', { ms: 1000 }]]);
    expect(good.leaks).toBe(0);
    expect(good.lateUpdates).toBe(0);
  });

  it('a window listener with no cleanup leaks, and StrictMode doubles it', async () => {
    const spec = (clean: boolean) => defineHookDriver({ name: 'resize', hook: () => useResize(clean) });
    const strict = await drive(spec(false), [['mount_strict']]);
    expect(strict.duplicateListeners).toBe(1);
    const bad = await drive(spec(false), [['mount'], ['unmount']]);
    expect(bad.leaks).toBe(1);
    const good = await drive(spec(true), [['mount_strict'], ['unmount']]);
    expect(good.duplicateListeners).toBe(0);
    expect(good.leaks).toBe(0);
  });

  it('a kit emitter counts subscribers: StrictMode with no cleanup subscribes twice', async () => {
    const spec = (clean: boolean) =>
      defineHookDriver({ name: 'channel', hook: (_p, { kit }) => useChannel(kit, clean), observe: ({ phase, kit }) => ({ state: phase, fields: { subs: kit.emitter('feed').subscribers } }) });
    expect((await drive(spec(false), [['mount_strict']])).subs).toBe(2);
    expect((await drive(spec(true), [['mount_strict']])).subs).toBe(1);
    expect((await drive(spec(false), [['mount'], ['unmount']])).leaks).toBe(1);
  });

  it('churn ignores an effect with no dependency array: it runs every render by design', async () => {
    function useLatest(value: number) {
      const ref = useRef(value);
      useEffect(() => {
        ref.current = value;
      });
      return ref;
    }
    const spec = defineHookDriver({ name: 'latest', hook: () => useLatest(1) });
    const f = await drive(spec, [['mount'], ['rerender_same'], ['rerender_same']]);
    expect(f.churn).toBe(0);
  });

  it('churn counts effect runs caused by a re-render with equal props', async () => {
    const calls = vi.fn();
    const spec = defineHookDriver({ name: 'unstable', hook: () => useUnstable(calls) });
    const f = await drive(spec, [['mount'], ['rerender_same'], ['rerender_same']]);
    expect(f.churn).toBe(2);
  });

  it('a timer owned by a library is not the hook\'s leak', async () => {
    // A store from node_modules would schedule its own timers; here the kit's own code stands in:
    // a timer created from the kit's directory is never attributed to the hook.
    const spec = defineHookDriver({ name: 'none', hook: () => useRef(0).current });
    const f = await drive(spec, [['mount'], ['unmount']]);
    expect(f.leaks).toBe(0);
  });

  it('useSyncExternalStore on a kit store unsubscribes at unmount', async () => {
    const spec = defineHookDriver({
      name: 'store',
      setup: (kit) => ({ store: kit.store(1) }),
      hook: (_p, { setup }) => useSyncExternalStore(setup.store.subscribe, setup.store.getSnapshot),
    });
    const f = await drive(spec, [['mount_strict'], ['unmount']]);
    expect(f.leaks).toBe(0);
    expect(f.liveSubscriptions).toBe(0);
  });
});

describe('requests', () => {
  it('a request the hook starts and aborts in one step (a StrictMode remount) gets no number', async () => {
    function useLoad() {
      const [v, setV] = useState<unknown>(null);
      useEffect(() => {
        const c = new AbortController();
        fetch('/x', { signal: c.signal }).then((r) => r.json()).then(setV, () => {});
        return () => c.abort();
      }, []);
      return v;
    }
    const s = new HookSession(defineHookDriver({ name: 'load', setup: (kit) => kit.installFetch(), hook: useLoad, observe: ({ phase, result }) => ({ state: phase, fields: { v: JSON.stringify(result) } }) }));
    await s.handle({ op: 'reset' });
    await s.handle({ op: 'perform', action: 'mount_strict', machine: 'Hook', instance: 'h1', args: {} });
    expect((await s.handle({ op: 'observe', machine: 'Request', instance: 'r1' })).state).toBe('Pending');
    expect((await s.handle({ op: 'observe', machine: 'Request', instance: 'r2' })).state).toBe('None');
    await s.handle({ op: 'perform', action: 'resolve', machine: 'Request', instance: 'r1', args: {} });
    expect((await s.handle({ op: 'observe', machine: 'Hook', instance: 'h1' })).fields).toMatchObject({ v: '{"request":1}' });
    await s.handle({ op: 'bye' });
  });
});

describe('attribution', () => {
  it("the kit's own listener on a hook's AbortSignal is never the hook's leak", async () => {
    function useOnce() {
      const [v, setV] = useState<unknown>(null);
      useEffect(() => {
        const c = new AbortController();
        fetch('/x', { signal: c.signal }).then((r) => r.json()).then(setV, () => {});
      }, []);
      return v;
    }
    const s = new HookSession(defineHookDriver({ name: 'once', setup: (kit) => kit.installFetch(), hook: useOnce }));
    await s.handle({ op: 'reset' });
    await s.handle({ op: 'perform', action: 'mount', machine: 'Hook', instance: 'h1', args: {} });
    await s.handle({ op: 'perform', action: 'resolve', machine: 'Request', instance: 'r1', args: {} });
    await s.handle({ op: 'perform', action: 'unmount', machine: 'Hook', instance: 'h1', args: {} });
    const obs = await s.handle({ op: 'observe', machine: 'Hook', instance: 'h1' });
    expect((obs.fields as Record<string, number>).leaks).toBe(0);
    await s.handle({ op: 'bye' });
  });
});
