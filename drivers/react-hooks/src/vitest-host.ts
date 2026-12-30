/** The host a session has in a Vitest worker: Vitest's fake timers, and @testing-library/react to render. */
import { vi } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import { HookSession as Session, type HookDriverSpec } from './driver.ts';
import type { Host } from './host.ts';

type ReactModule = typeof import('react');
let real: ReactModule | undefined;

export async function realReact(): Promise<ReactModule> {
  if (!real) {
    const mod: any = await vi.importActual('react');
    real = (mod.default ?? mod) as ReactModule;
  }
  return real;
}

export const vitestHost: Host = {
  knowsSourceFiles: true,
  clock: {
    install: (options) => void vi.useFakeTimers(options as Parameters<typeof vi.useFakeTimers>[0]),
    restore: () => void vi.useRealTimers(),
    installed: () => vi.isFakeTimers(),
    advance: (ms) => void vi.advanceTimersByTime(ms),
    runPending: () => void vi.runOnlyPendingTimers(),
    pending: () => vi.getTimerCount(),
  },
  react: realReact,
  act: (fn) => act(fn),
  renderHook(hook, initialProps, wrapper) {
    // One of its own, gone with the component: renderHook leaves its container in the page until the test ends, and a test here
    // mounts hundreds of times, each query of the document slower than the last.
    const container = document.body.appendChild(document.createElement('div'));
    try {
      const { result, rerender, unmount } = renderHook(hook, { initialProps, wrapper, container });
      return {
        result,
        rerender,
        unmount() {
          unmount();
          container.remove();
        },
      };
    } catch (e) {
      container.remove();
      throw e;
    }
  },
};

/** A session in this Vitest worker. */
export class HookSession<P = any, R = any, S = any> extends Session<P, R, S> {
  constructor(spec: HookDriverSpec<P, R, S>) {
    super(spec, vitestHost);
  }
}
