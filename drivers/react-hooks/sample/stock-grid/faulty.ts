/**
 * Vite plugins that put a fault of faults.json into StockGrid.tsx: `virtual:faulty-grids` has the grid once for each fault, and
 * `faultyGrid` puts one in its place. Somebody else than the model's author chose the faults, after the model was finished,
 * except the one that needs a layout: that was added with the page, for what only a browser shows.
 */
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

export interface Fault {
  name: string;
  /** What goes wrong for the user, and when. */
  what: string;
  /** Only where there is a layout: jsdom has none, so no unit test can show it. */
  layout?: true;
  edits: Array<{ from: string; to: string }>;
}

const here = dirname(fileURLToPath(import.meta.url));
const MODULE = 'virtual:faulty-grids';
const readFaults = () => JSON.parse(readFileSync(join(here, 'faults.json'), 'utf8')) as Fault[];

function putIn({ name, edits }: Fault, code: string): string {
  return edits.reduce((text, { from, to }) => {
    if (text.split(from).length !== 2) throw new Error(`fault ${name}: its text is not in StockGrid.tsx exactly once: ${from}`);
    return text.replace(from, () => to);
  }, code);
}

/** The grid with one fault, wherever it is imported. */
export function faultyGrid(name: string) {
  const fault = readFaults().find((f) => f.name === name);
  if (!fault) throw new Error(`no fault ${name} in faults.json`);
  return {
    name: 'faulty-grid',
    enforce: 'pre' as const,
    transform: (code: string, id: string) => (id === join(here, 'StockGrid.tsx') ? putIn(fault, code) : undefined),
  };
}

export function faultyGrids() {
  const faults = readFaults();
  return {
    name: 'faulty-grids',
    enforce: 'pre' as const,
    resolveId: (id: string) => (id === MODULE ? `\0${MODULE}` : undefined),
    load(id: string) {
      if (id !== `\0${MODULE}`) return undefined;
      const imports = faults.map((_, i) => `import { StockGrid as Grid${i} } from ${JSON.stringify(`${join(here, 'StockGrid.tsx')}?fault=${i}`)};`);
      return `${imports.join('\n')}\nexport default [${faults.map(({ name, what, layout = false }, i) => `{ name: ${JSON.stringify(name)}, what: ${JSON.stringify(what)}, layout: ${layout}, StockGrid: Grid${i} }`).join(', ')}];`;
    },
    transform(code: string, id: string) {
      const index = id.match(/StockGrid\.tsx\?fault=(\d+)$/)?.[1];
      if (index === undefined) return undefined;
      return putIn(faults[Number(index)], code);
    },
  };
}
