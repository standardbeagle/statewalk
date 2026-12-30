/**
 * The host a player has in a plain page: React's own act, react-dom, and a fake clock. They come as arguments, so that the
 * page decides which copies it holds and nothing here names a package.
 */
import type { Clock, FakeTimerOptions, Host } from '../host.ts';
import { renderHookWith, type CreateRoot } from './render.ts';

type React = typeof import('react');

/** The parts of @sinonjs/fake-timers this uses. */
export interface FakeTimers {
  install(options?: any): { tick(ms: number): unknown; runToLast(): unknown; countTimers(): number; uninstall(): void };
}

export function pageHost({ React, createRoot, fakeTimers }: { React: React; createRoot: CreateRoot; fakeTimers: FakeTimers }): Host {
  const act = (React as unknown as { act?: Host['act'] }).act;
  if (!act) throw new Error("this React has no act: a page needs React 18.3 or later, built for development");
  let installed: ReturnType<FakeTimers['install']> | undefined;
  const clock: Clock = {
    install(options?: FakeTimerOptions) {
      // As Vitest does by default: a promise's callbacks are never held back.
      installed = fakeTimers.install({ toFake: FAKED.filter((name) => name in globalThis), ...options });
    },
    restore() {
      installed?.uninstall();
      installed = undefined;
    },
    installed: () => installed !== undefined,
    advance: (ms) => void installed?.tick(ms),
    runPending: () => void installed?.runToLast(),
    pending: () => installed?.countTimers() ?? 0,
  };
  return {
    // A bundle is one file, whoever wrote the part a frame is in.
    knowsSourceFiles: false,
    clock,
    react: async () => React,
    async act(fn) {
      const g = globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean };
      const before = g.IS_REACT_ACT_ENVIRONMENT;
      g.IS_REACT_ACT_ENVIRONMENT = true;
      try {
        await act(fn);
      } finally {
        g.IS_REACT_ACT_ENVIRONMENT = before;
      }
    },
    renderHook: (hook, props, wrapper) => renderHookWith(React, createRoot, hook, props, wrapper),
  };
}

const FAKED = ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'setImmediate', 'clearImmediate', 'Date', 'performance', 'requestAnimationFrame', 'cancelAnimationFrame'];
