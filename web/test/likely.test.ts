import { expect, test } from 'vitest';
import { rangeText, reachOf } from '../src/likely.ts';

test('the older the report, the farther the bus may be, up to a limit', () => {
  const reach = [-5_000, 0, 12_000, 31_000, 90_000, 300_000].map(ms => Math.round(reachOf(ms)));
  expect(reach).toEqual([0, 0, 128, 263, 576, 576]);
});

test('on a fast road it may be farther than on a slow one', () => {
  expect([2, 4, 9].map(mps => Math.round(reachOf(60_000, mps)))).toEqual([260, 422, 829]);
});

test('a time is a range, wider the farther off, and never before now', () => {
  expect([-15, 0, 25, 60, 90, 100, 150, 179].map(s => rangeText(s * 1000))).toEqual([
    'within 1 min', 'within 1 min', 'within 1 min', 'within 2 min', 'within 3 min', '1 to 3 min', '1 to 4 min', '2 to 4 min']);
});
