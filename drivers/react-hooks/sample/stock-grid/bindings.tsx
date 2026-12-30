/**
 * stock-grid.kdl over the grid: how a person does each step, and where on the page each thing is read. The server is a stand-in
 * that holds each save until the model answers it. The main driver, the player and the plain page all use these.
 */
import type { ComponentType } from 'react';
import { defineHookDriver, type Kit } from '../../src/driver.ts';
import type { Item, StockGridProps } from './StockGrid.tsx';

interface Server {
  stored: Record<string, number>;
  save: StockGridProps['save'];
  /** The save that waits for an answer. After a retry that is the last one sent. */
  waiting(): { n: number; id: string; quantity: number };
}

const names: Record<string, string> = { ash: 'Ash', birch: 'Birch', cedar: 'Cedar' };

function server(kit: Kit): Server {
  return {
    stored: { ash: 1, birch: 0, cedar: 1 },
    save: kit.deferred('save'),
    waiting() {
      const request = kit.requests.all().filter((r) => r.status === 'pending').at(-1);
      if (!request) throw new Error('the grid sent nothing that waits for an answer');
      const [id, quantity] = request.args as [string, number];
      return { n: request.n, id, quantity };
    },
  };
}

const all = <E extends Element>(selector: string) => [...document.querySelectorAll<E>(selector)];
function only<E extends Element = HTMLElement>(selector: string): E {
  const found = all<E>(selector);
  if (found.length !== 1) throw new Error(`${found.length} elements match ${selector}`);
  return found[0];
}
/**
 * Whether a person can see all of it, as far as the boxes it is in cut it off. jsdom gives nothing a size, and there everything
 * counts as seen: a fault of the layout cannot show in a unit test.
 */
function seen(element: Element): boolean {
  if (document.body.getClientRects().length === 0) return true;
  const { top, bottom, height } = element.getBoundingClientRect();
  if (height === 0) return false;
  for (let box = element.parentElement; box; box = box.parentElement) {
    const around = box.getBoundingClientRect();
    // A pixel for what browsers round differently.
    if (getComputedStyle(box).overflowY !== 'visible' && (top < around.top - 1 || bottom > around.bottom + 1)) return false;
  }
  return true;
}
const button = (within: string, text: string) => {
  const found = all<HTMLButtonElement>(`${within} button`).filter((b) => b.textContent === text);
  if (found.length !== 1) throw new Error(`${found.length} buttons say ${text} in ${within}`);
  return found[0];
};
/** Sets a control's value as typing or choosing does: React hears of it only through the element's own setter. */
function put(control: HTMLInputElement | HTMLSelectElement, value: string): void {
  Object.getOwnPropertyDescriptor(Object.getPrototypeOf(control), 'value')!.set!.call(control, value);
  control.dispatchEvent(new Event(control instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }));
}
const editor = () => only<HTMLInputElement>('tr[data-row] input:not([type=checkbox])');
const press = (key: string) => void editor().dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true }));

/** What the open editor holds, in its cell or, while its row is not shown, in the line that says so. */
function edit(): { id: string; draft: number } | undefined {
  const cells = all<HTMLInputElement>('tr[data-row] input:not([type=checkbox])').map((input) => ({ id: input.closest('tr')!.dataset.row!, draft: input.value }));
  const hidden = all('[data-hidden-edit]').map((line) => ({ id: line.getAttribute('data-hidden-edit')!, draft: line.querySelector('output')!.textContent! }));
  const found = [...cells, ...hidden];
  if (found.length > 1) throw new Error(`${found.length} edits are open at once`);
  return found[0] && { id: found[0].id, draft: Number(found[0].draft) };
}

/** The bindings of a grid: the sample's own, or one with a fault put in. */
export function gridDriver(name: string, StockGrid: ComponentType<StockGridProps>, more: { strict?: boolean } = {}) {
  return defineHookDriver<Record<string, never>, void, Server>({
    ...more,
    name,
    setup: server,
    hook: () => undefined,
    wrapper: ({ setup }) => {
      const items: Item[] = Object.keys(names).map((id) => ({ id, name: names[id], quantity: setup.stored[id] }));
      return ({ children }) => (
        <>
          <StockGrid items={items} save={setup.save} />
          {children}
        </>
      );
    },
    hookMachine: 'Grid',
    requestMachine: 'none',
    actions: {
      sort: ({ args }) => button('thead', args.by === 'name' ? 'Name' : 'Quantity').click(),
      filter: ({ args }) => put(only<HTMLSelectElement>('select'), String(args.to)),
      turn: () => only(`nav button:not([disabled])`).click(),
      select: ({ instance }) => only(`tr[data-row="${instance}"] input[type=checkbox]`).click(),
      edit: ({ instance }) => only(`tr[data-row="${instance}"] td:last-child button`).click(),
      type: ({ args }) => put(editor(), String(args.quantity)),
      cancel: () => press('Escape'),
      commit: () => press('Enter'),
      retry: () => button('[role=status]', 'Try again').click(),
      dismiss: () => button('[role=alert]', 'Dismiss').click(),
      lands: ({ kit, setup }) => {
        const { n, id, quantity } = setup.waiting();
        setup.stored[id] = quantity;
        kit.requests.resolve(n);
      },
      refused: ({ kit, setup }) => void kit.requests.reject(setup.waiting().n, new Error('it is being counted')),
    },
    observe: {
      Grid: ({ phase }) => {
        if (phase !== 'Mounted') return { state: phase };
        const [, page, pages] = only('nav span').textContent!.match(/^Page (\d+) of (\d+)$/)!.map(Number);
        const open = edit();
        return {
          state: 'Open',
          fields: {
            sort: button('th[aria-sort=ascending]', only('th[aria-sort=ascending]').textContent!).textContent!.toLowerCase(),
            only: only<HTMLSelectElement>('select').value,
            page,
            pages,
            total: Number(only('[data-total]').textContent),
            editing: open?.id ?? 'none',
            draft: open?.draft ?? 0,
          },
        };
      },
      Row: ({ setup, instance }) => {
        const place = all<HTMLElement>('tr[data-row]').filter(seen).findIndex((row) => row.dataset.row === instance) + 1;
        const listed = all('[data-selected]').some((line) => line.getAttribute('data-selected') === instance);
        const fields: Record<string, unknown> = { place, stored: setup.stored[instance], selected: listed };
        if (place > 0) {
          const row = `tr[data-row="${instance}"]`;
          const checked = only<HTMLInputElement>(`${row} input[type=checkbox]`).checked;
          if (checked !== listed) fields.selected = `${checked} by its checkbox and ${listed} in the list`;
          const cell = document.querySelector(`${row} td:last-child button`);
          if (cell) fields.quantity = Number(cell.textContent);
        }
        return { state: 'Listed', fields };
      },
      Save: () => {
        const said = all('[data-saving]');
        if (said.length > 1) throw new Error(`${said.length} lines speak of a save`);
        if (said.length === 0) return { state: 'Idle', fields: { row: 'none' } };
        const state = said[0].getAttribute('role') === 'alert' ? 'Refused' : said[0].querySelector('button') ? 'Lost' : 'Sending';
        return { state, fields: { row: said[0].getAttribute('data-saving') } };
      },
    },
  });
}
