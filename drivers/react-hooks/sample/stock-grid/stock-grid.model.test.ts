// The grid by the main driver, one test with statewalk running, and by the player, one test for each scenario and none running.
import { vi } from 'vitest';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { hookModel, planTests } from '../../src/index.ts';
import { gridDriver } from './bindings.tsx';
import { StockGrid } from './StockGrid.tsx';

vi.mock('react', async (importOriginal) => (await import('../../src/react-instrument.ts')).instrumentReact(await importOriginal()));

const model = join(dirname(fileURLToPath(import.meta.url)), 'stock-grid.kdl');

hookModel(gridDriver('stock-grid', StockGrid), { model, name: 'the grid by the main driver' });
planTests(gridDriver('stock-grid', StockGrid), { model, name: 'the grid played from a plan' });
planTests(gridDriver('stock-grid', StockGrid, { strict: true }), { model, name: 'the grid played under StrictMode' });
