/**
 * A Vite plugin that gives `virtual:faulty-grids`: StockGrid.tsx once for each fault of faults.json, with that fault put in.
 * Somebody else than the model's author chose the faults, after the model was finished.
 */
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

export interface Fault {
  name: string;
  /** What goes wrong for the user, and when. */
  what: string;
  edits: Array<{ from: string; to: string }>;
}

const here = dirname(fileURLToPath(import.meta.url));
const MODULE = 'virtual:faulty-grids';

export function faultyGrids() {
  const faults = JSON.parse(readFileSync(join(here, 'faults.json'), 'utf8')) as Fault[];
  return {
    name: 'faulty-grids',
    enforce: 'pre' as const,
    resolveId: (id: string) => (id === MODULE ? `\0${MODULE}` : undefined),
    load(id: string) {
      if (id !== `\0${MODULE}`) return undefined;
      const imports = faults.map((_, i) => `import { StockGrid as Grid${i} } from ${JSON.stringify(`${join(here, 'StockGrid.tsx')}?fault=${i}`)};`);
      return `${imports.join('\n')}\nexport default [${faults.map(({ name, what }, i) => `{ name: ${JSON.stringify(name)}, what: ${JSON.stringify(what)}, StockGrid: Grid${i} }`).join(', ')}];`;
    },
    transform(code: string, id: string) {
      const index = id.match(/StockGrid\.tsx\?fault=(\d+)$/)?.[1];
      if (index === undefined) return undefined;
      const { name, edits } = faults[Number(index)];
      return edits.reduce((text, { from, to }) => {
        if (text.split(from).length !== 2) throw new Error(`fault ${name}: its text is not in StockGrid.tsx exactly once: ${from}`);
        return text.replace(from, () => to);
      }, code);
    },
  };
}
