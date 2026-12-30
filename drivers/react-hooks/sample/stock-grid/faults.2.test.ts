import { vi } from 'vitest';
import { compareVerdicts } from './faults.ts';

vi.mock('react', async (importOriginal) => (await import('../../src/react-instrument.ts')).instrumentReact(await importOriginal()));

compareVerdicts(2, 4);
