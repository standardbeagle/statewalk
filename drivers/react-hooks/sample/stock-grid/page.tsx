/** The spec of the grid's page: what cli/statewalk-page.mjs and faults.ts build into one HTML file. */
import { gridDriver } from './bindings.tsx';
import { StockGrid } from './StockGrid.tsx';

export default gridDriver('stock-grid', StockGrid);
