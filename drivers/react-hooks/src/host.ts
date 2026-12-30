/**
 * What a session needs from where it runs: a clock it can hold still, React's act, and a place to render.
 * vitest-host.ts gives these from Vitest and @testing-library/react.
 */
import type { ComponentType, ReactNode } from 'react';

/** What the fake clock replaces and where it starts. The host's timer library may know more options. */
export interface FakeTimerOptions {
  now?: number | Date;
  /** The names of the globals to fake, such as `setTimeout`. */
  toFake?: string[];
  [option: string]: unknown;
}

/** The fake clock of the global timers. */
export interface Clock {
  install(options?: FakeTimerOptions): void;
  /** Puts the real timers back. Harmless when they are in place. */
  restore(): void;
  installed(): boolean;
  /** Moves the clock, running each timer that comes due. */
  advance(ms: number): void;
  /** Runs the timers that are pending now, not those they set. */
  runPending(): void;
  /** How many timers are pending. */
  pending(): number;
}

export interface RenderedHook<P, R> {
  readonly result: { current: R };
  rerender(props: P): void;
  unmount(): void;
}

export interface Host {
  readonly clock: Clock;
  /** React as it is, without the tracking the code under test sees. */
  react(): Promise<typeof import('react')>;
  act(fn: () => Promise<void>): Promise<void>;
  /** Renders a component that calls the hook, inside the wrapper. */
  renderHook<P, R>(hook: (props: P) => R, props: P, wrapper: ComponentType<{ children: ReactNode }>): RenderedHook<P, R>;
}
