import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    environment: 'jsdom',
    include: ['sample/**/*.test.{ts,tsx}', 'test/**/*.test.{ts,tsx}'],
    // Each model test spawns statewalk, which starts a .NET process: allow it time.
    testTimeout: 120_000,
  },
});
