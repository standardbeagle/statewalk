// Two search hooks for the kit's sample. useSearch is correct: it aborts a superseded or unmounted
// request, so only the latest query's answer is shown and nothing updates after unmount. useSearchRacy
// is the common first draft: no abort and no ignore flag. The model finds both of its bugs.
import { useEffect, useState } from 'react';

export interface SearchState {
  status: 'idle' | 'loading' | 'done' | 'error';
  data?: { request: number };
}

export function useSearch(query: string): SearchState {
  const [state, setState] = useState<SearchState>({ status: 'idle' });
  useEffect(() => {
    const controller = new AbortController();
    setState((s) => ({ ...s, status: 'loading' }));
    fetch(`/search?q=${encodeURIComponent(query)}`, { signal: controller.signal })
      .then((r) => r.json())
      .then((data) => setState({ status: 'done', data }))
      .catch((e) => {
        if (e?.name !== 'AbortError') setState((s) => ({ ...s, status: 'error' }));
      });
    return () => controller.abort();
  }, [query]);
  return state;
}

export function useSearchRacy(query: string): SearchState {
  const [state, setState] = useState<SearchState>({ status: 'idle' });
  useEffect(() => {
    setState((s) => ({ ...s, status: 'loading' }));
    fetch(`/search?q=${encodeURIComponent(query)}`)
      .then((r) => r.json())
      .then((data) => setState({ status: 'done', data }))
      .catch(() => setState((s) => ({ ...s, status: 'error' })));
  }, [query]);
  return state;
}
