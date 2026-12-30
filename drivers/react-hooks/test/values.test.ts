// values.json is the one table of how an observed value is read; PlayerPlanTests.cs holds statewalk's own reader to it.
import { expect, it } from 'vitest';
import { readValue } from '../src/player/values.ts';
import table from './values.json';

it.each(table as Array<[string, unknown, unknown]>)('reads a %s from %j as %j', (type, node, value) => {
  expect(readValue(type, node) ?? null).toBe(value);
});
