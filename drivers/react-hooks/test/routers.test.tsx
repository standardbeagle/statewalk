// Both router harnesses: the hook renders inside the router and the built-in actions move it.
import { describe, expect, it } from 'vitest';
import * as virtual from '@standardbeagle/virtual-router';
import * as rr from 'react-router';
import { HookSession, defineHookDriver, memoryRouter, virtualRouter } from '../src/index.ts';

async function run(session: HookSession, steps: Array<[string, Record<string, unknown>?]>) {
  await session.handle({ op: 'reset' });
  const out: string[] = [];
  for (const [action, args] of steps) {
    const r = await session.handle({ op: 'perform', action, args: args ?? {}, machine: 'Hook', instance: 'h1' });
    out.push(r.result === 'done' ? String((await session.handle({ op: 'observe', machine: 'Hook', instance: 'h1' })).state) : r.result);
  }
  await session.handle({ op: 'bye' });
  return out;
}

describe('virtualRouter', () => {
  it('navigates, and has no replace', async () => {
    const s = new HookSession(
      defineHookDriver({
        name: 'vr',
        router: () => virtualRouter(virtual, { initial: '/' }),
        hook: () => virtual.usePath(),
        observe: ({ result }) => ({ state: String(result) }),
      }),
    );
    expect(await run(s, [['mount'], ['navigate', { to: '/a' }], ['navigate', { to: '/b' }], ['back'], ['navigate', { to: '/c', replace: true }]])).toEqual([
      '/',
      '/a',
      '/b',
      '/a',
      'unsupported',
    ]);
  });
});

describe('memoryRouter', () => {
  it('pushes, replaces and goes back', async () => {
    const s = new HookSession(
      defineHookDriver({
        name: 'rr',
        router: () => memoryRouter(rr as any, { initialEntries: ['/'] }),
        hook: () => rr.useLocation().pathname,
        observe: ({ result }) => ({ state: String(result) }),
      }),
    );
    expect(await run(s, [['mount'], ['navigate', { to: '/a' }], ['navigate', { to: '/b', replace: true }], ['back'], ['forward']])).toEqual(['/', '/a', '/b', '/', '/b']);
  });
});
