/**
 * Renders a hook with react-dom alone. The player does so in Vitest too: @testing-library/react unmounts what it rendered
 * after every test, and a long walk goes on over many.
 */
import type { ComponentType, ReactNode } from 'react';
import type { RenderedHook } from '../host.ts';

type React = typeof import('react');
/** `createRoot` of react-dom/client. */
export type CreateRoot = (container: Element) => { render(node: ReactNode): void; unmount(): void };

export function renderHookWith<P, R>(
  R: React,
  createRoot: CreateRoot,
  hook: (props: P) => R,
  props: P,
  wrapper: ComponentType<{ children: ReactNode }>,
): RenderedHook<P, R> {
  const result = {} as { current: R };
  const Harness = ({ of }: { of: P }) => {
    const value = hook(of);
    R.useEffect(() => {
      result.current = value;
    });
    return null;
  };
  const container = document.body.appendChild(document.createElement('div'));
  const root = createRoot(container);
  const render = (of: P) => root.render(R.createElement(wrapper, null, R.createElement(Harness, { of })));
  try {
    render(props);
  } catch (e) {
    container.remove();
    throw e;
  }
  return {
    result,
    rerender: render,
    unmount() {
      root.unmount();
      container.remove();
    },
  };
}
