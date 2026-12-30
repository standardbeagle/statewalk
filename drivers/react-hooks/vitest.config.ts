import { defineConfig } from 'vitest/config';
import { faultyGrids } from './sample/stock-grid/faulty.ts';

export default defineConfig({
  plugins: [faultyGrids()],
  test: {
    environment: 'jsdom',
    include: ['sample/**/*.test.{ts,tsx}', 'test/**/*.test.{ts,tsx}'],
    // Each model test spawns statewalk, which starts a .NET process: allow it time.
    testTimeout: 120_000,
  },
});
