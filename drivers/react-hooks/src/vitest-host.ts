/** The host a session has in a Vitest worker: Vitest's fake timers, and @testing-library/react to render. */
import { vi } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import { HookSession as Session, type HookDriverSpec } from './driver.ts';
import type { Host } from './host.ts';

type ReactModule = typeof import('react');
let realReact: ReactModule | undefined;

export const vitestHost: Host = {
  clock: {
    install: (options) => void vi.useFakeTimers(options as Parameters<typeof vi.useFakeTimers>[0]),
    restore: () => void vi.useRealTimers(),
    installed: () => vi.isFakeTimers(),
    advance: (ms) => void vi.advanceTimersByTime(ms),
    runPending: () => void vi.runOnlyPendingTimers(),
    pending: () => vi.getTimerCount(),
  },
  async react() {
    if (!realReact) {
      const mod: any = await vi.importActual('react');
      realReact = (mod.default ?? mod) as ReactModule;
    }
    return realReact;
  },
  act: (fn) => act(fn),
  renderHook: (hook, initialProps, wrapper) => renderHook(hook, { initialProps, wrapper }),
};

/** A session in this Vitest worker. */
export class HookSession<P = any, R = any, S = any> extends Session<P, R, S> {
  constructor(spec: HookDriverSpec<P, R, S>) {
    super(spec, vitestHost);
  }
}
