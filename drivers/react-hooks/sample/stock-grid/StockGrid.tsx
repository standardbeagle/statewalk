import { useEffect, useReducer, useRef } from 'react';

export interface Item {
  id: string;
  name: string;
  quantity: number;
}

export interface StockGridProps {
  items: Item[];
  /** Stores a quantity on the server. Rejects with the server's sentence when it is refused. */
  save(id: string, quantity: number): Promise<unknown>;
}

const PAGE_SIZE = 2;
/** How long a save may take before the grid says that no answer came. */
const PATIENCE_MS = 10_000;
/** In pixels. A row grows to its editor, which is a finger's target. */
const ROW = 28;
const EDITOR = 44;
/** The room a full page of rows takes with its header, kept on a shorter page so that the buttons below stay where they are. */
const ROOM = (PAGE_SIZE + 1) * ROW;

type Column = 'name' | 'quantity';
type Filter = 'all' | 'stocked';
type Saving = { phase: 'idle' } | { phase: 'sending' | 'lost' | 'refused'; id: string; before: number; reason?: string };

interface State {
  items: Item[];
  sort: Column;
  filter: Filter;
  page: number;
  selected: ReadonlySet<string>;
  editing: { id: string; draft: string } | null;
  saving: Saving;
}

type Action =
  | { type: 'sort'; by: Column }
  | { type: 'filter'; to: Filter }
  | { type: 'turn'; to: number }
  | { type: 'select'; id: string }
  | { type: 'edit'; id: string }
  | { type: 'draft'; text: string }
  | { type: 'close' }
  | { type: 'commit'; id: string; quantity: number }
  | { type: 'landed' }
  | { type: 'refused'; reason: string }
  | { type: 'lost' }
  | { type: 'retried' }
  | { type: 'dismissed' };

/** Every row that the filter lets through, in order. */
function passing({ items, filter, sort }: State): Item[] {
  const byName = (a: Item, b: Item) => a.name.localeCompare(b.name);
  return items
    .filter((item) => filter === 'all' || item.quantity > 0)
    .sort((a, b) => (sort === 'quantity' ? a.quantity - b.quantity || byName(a, b) : byName(a, b)));
}

function pagesOf(state: State): number {
  return Math.max(1, Math.ceil(passing(state).length / PAGE_SIZE));
}

function withQuantity(items: Item[], id: string, quantity: number): Item[] {
  return items.map((item) => (item.id === id ? { ...item, quantity } : item));
}

function step(state: State, action: Action): State {
  switch (action.type) {
    case 'sort':
      return { ...state, sort: action.by, page: 1 };
    case 'filter':
      return { ...state, filter: action.to, page: 1 };
    case 'turn':
      return { ...state, page: action.to };
    case 'select': {
      const selected = new Set(state.selected);
      if (!selected.delete(action.id)) selected.add(action.id);
      return { ...state, selected };
    }
    case 'edit':
      return { ...state, editing: { id: action.id, draft: String(state.items.find((item) => item.id === action.id)!.quantity) } };
    case 'draft':
      return { ...state, editing: state.editing && { ...state.editing, draft: action.text } };
    case 'close':
      return { ...state, editing: null };
    case 'commit': {
      const before = state.items.find((item) => item.id === action.id)!.quantity;
      return { ...state, items: withQuantity(state.items, action.id, action.quantity), editing: null, saving: { phase: 'sending', id: action.id, before } };
    }
    case 'landed':
      return { ...state, saving: { phase: 'idle' } };
    case 'refused': {
      if (state.saving.phase === 'idle') return state;
      const { id, before } = state.saving;
      return { ...state, items: withQuantity(state.items, id, before), saving: { phase: 'refused', id, before, reason: action.reason } };
    }
    case 'lost':
      return state.saving.phase === 'sending' ? { ...state, saving: { ...state.saving, phase: 'lost' } } : state;
    case 'retried':
      return state.saving.phase === 'lost' ? { ...state, saving: { ...state.saving, phase: 'sending' } } : state;
    case 'dismissed':
      return { ...state, saving: { phase: 'idle' } };
  }
}

/** A step may leave fewer pages than the one that is shown: the last one there is takes its place. */
function reduce(state: State, action: Action): State {
  const next = step(state, action);
  const pages = pagesOf(next);
  return next.page > pages ? { ...next, page: pages } : next;
}

/** A sortable, filterable, paged table of stock whose quantities are edited in place and saved one at a time. */
export function StockGrid({ items, save }: StockGridProps) {
  const [state, dispatch] = useReducer(reduce, { items, sort: 'name', filter: 'all', page: 1, selected: new Set<string>(), editing: null, saving: { phase: 'idle' } });
  const { saving, editing, selected } = state;
  /** The save whose answer counts, and the timer that gives it up for lost. */
  const attempt = useRef(0);
  const patience = useRef<ReturnType<typeof setTimeout>>();

  useEffect(
    () => () => {
      attempt.current++;
      clearTimeout(patience.current);
    },
    [],
  );

  const send = (id: string, quantity: number) => {
    const mine = ++attempt.current;
    clearTimeout(patience.current);
    patience.current = setTimeout(() => dispatch({ type: 'lost' }), PATIENCE_MS);
    const answered = (action: Action) => {
      if (attempt.current !== mine) return;
      clearTimeout(patience.current);
      dispatch(action);
    };
    save(id, quantity).then(
      () => answered({ type: 'landed' }),
      (error: Error) => answered({ type: 'refused', reason: error.message }),
    );
  };

  const nameOf = (id: string) => state.items.find((item) => item.id === id)!.name;
  const busy = saving.phase === 'sending' || saving.phase === 'lost';
  const commit = () => {
    if (!editing || busy) return;
    const quantity = Number(editing.draft);
    if (quantity === state.items.find((item) => item.id === editing.id)!.quantity) return dispatch({ type: 'close' });
    dispatch({ type: 'commit', id: editing.id, quantity });
    send(editing.id, quantity);
  };
  const retry = () => {
    if (saving.phase !== 'lost') return;
    dispatch({ type: 'retried' });
    send(saving.id, state.items.find((item) => item.id === saving.id)!.quantity);
  };

  const pages = pagesOf(state);
  const rows = passing(state).slice((state.page - 1) * PAGE_SIZE, state.page * PAGE_SIZE);
  const header = (column: Column, title: string) => (
    <th aria-sort={state.sort === column ? 'ascending' : 'none'}>
      <button onClick={() => dispatch({ type: 'sort', by: column })}>{title}</button>
    </th>
  );

  return (
    <section aria-label="Stock">
      <label>
        Show
        <select value={state.filter} onChange={(e) => dispatch({ type: 'filter', to: e.target.value as Filter })}>
          <option value="all">All</option>
          <option value="stocked">In stock</option>
        </select>
      </label>
      <div style={{ minHeight: ROOM }}>
        <table style={{ borderCollapse: 'collapse' }}>
          <thead>
            <tr style={{ height: ROW }}>
              <th>Selected</th>
              {header('name', 'Name')}
              {header('quantity', 'Quantity')}
            </tr>
          </thead>
          <tbody>
            {rows.map(({ id, name, quantity }) => (
              <tr key={id} data-row={id} style={{ height: ROW }}>
                <td>
                  <input type="checkbox" aria-label={`Select ${name}`} checked={selected.has(id)} onChange={() => dispatch({ type: 'select', id })} />
                </td>
                <td>{name}</td>
                <td>
                  {editing?.id === id ? (
                    <input
                      aria-label={`Quantity of ${name}`}
                      style={{ height: EDITOR, boxSizing: 'border-box' }}
                      value={editing.draft}
                      onChange={(e) => dispatch({ type: 'draft', text: e.target.value })}
                      onKeyDown={(e) => {
                        if (e.key === 'Enter') commit();
                        if (e.key === 'Escape') dispatch({ type: 'close' });
                      }}
                    />
                  ) : (
                    <button aria-label={`Edit ${name}`} onClick={() => dispatch({ type: 'edit', id })}>
                      {quantity}
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <p data-total>{state.items.reduce((sum, item) => sum + item.quantity, 0)}</p>
      <nav aria-label="Pages">
        <button aria-label="Previous page" disabled={state.page === 1} onClick={() => dispatch({ type: 'turn', to: state.page - 1 })} />
        <span>
          Page {state.page} of {pages}
        </span>
        <button aria-label="Next page" disabled={state.page === pages} onClick={() => dispatch({ type: 'turn', to: state.page + 1 })} />
      </nav>
      <ul aria-label="Selected rows">
        {[...selected].map((id) => (
          <li key={id} data-selected={id}>
            {nameOf(id)}
          </li>
        ))}
      </ul>
      {editing && !rows.some((row) => row.id === editing.id) && (
        <p data-hidden-edit={editing.id}>
          {nameOf(editing.id)} has an unsaved edit: <output>{editing.draft}</output>
        </p>
      )}
      {saving.phase === 'sending' && (
        <p role="status" data-saving={saving.id}>
          Saving {nameOf(saving.id)}
        </p>
      )}
      {saving.phase === 'lost' && (
        <p role="status" data-saving={saving.id}>
          No answer about {nameOf(saving.id)}. <button onClick={retry}>Try again</button>
        </p>
      )}
      {saving.phase === 'refused' && (
        <p role="alert" data-saving={saving.id}>
          {nameOf(saving.id)} was not saved: {saving.reason} <button onClick={() => dispatch({ type: 'dismissed' })}>Dismiss</button>
        </p>
      )}
    </section>
  );
}
