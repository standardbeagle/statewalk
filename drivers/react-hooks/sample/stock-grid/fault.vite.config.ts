/** For cli/statewalk-page.mjs --config: the grid's page with the fault of faults.json that $FAULT names, or with none. */
import { faultyGrid } from './faulty.ts';

export default { plugins: process.env.FAULT ? [faultyGrid(process.env.FAULT)] : [] };
