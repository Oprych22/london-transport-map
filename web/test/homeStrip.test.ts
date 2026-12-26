import { expect, test } from 'vitest';
import type { Stop } from '../src/board.ts';
import { homeRows, type Home } from '../src/homeStrip.ts';
import type { Answer } from '../src/saved.ts';
import type { Trips } from '../src/trips.ts';

const NOW = Date.UTC(2026, 11, 28, 8, 0), MIN = 60_000, HOME = { lat: 51.5, lon: 0 };
const stop = (id: string, metres: number): Stop => ({ id, name: id, mode: 'Bus', lat: 51.5 + metres / 111_195, lon: 0, group: id });
const near = stop('near', 0), work = stop('work', 6000);
const home = (places: Home['places'] = [{ group: 'work', label: 'Work', name: 'Bank', lat: work.lat, lon: 0 }]): Home => ({ serverNow: NOW, home: HOME, places, sources: [{ name: 'Bus', state: 'ok', count: 1 }] });
const trips = (leaves: number[] = [9]): Trips => ({
  serverNow: NOW, marginMin: 2, to: { group: 'work', name: 'Bank', stops: [work] }, stops: [near, work], lines: [{ line: '9', mode: 'Bus', state: 'Followed' }],
  trips: leaves.map(m => ({ vehicle: `v${m}`, line: '9', mode: 'Bus', stopId: 'near', leavesAt: NOW + m * MIN, asOf: NOW, maxAgeSec: 120, isLive: true, alightId: 'work', arrivesAt: NOW + (m + 20) * MIN, walkMin: 0, about: false })),
});
const words = (answer: Answer | undefined, now = NOW, given = home()) => homeRows(given, new Map(answer ? [['work', answer]] : []), now)[0]!.text;

test('says when to leave home, with the margin the server gives', () => {
  expect(homeRows(home(), new Map([['work', trips()]]), NOW)).toEqual([{ label: 'Work', text: 'Leave in 7 min, there 08:29' }]);
  expect(words(trips([2]))).toBe('Go now, there 08:22');
});

test('every other answer has its words', () => {
  expect(words(undefined)).toBe('Looking for trips…');
  expect(words('failed')).toBe('The times did not load. Trying again.');
  expect(words(trips([]))).toBe('Nothing direct you can catch now');
  expect(words({ ...trips([]), lines: [] })).toBe('No direct trip from here');
  expect(words('nowhere', NOW, home([{ group: 'work', label: 'Shop', lat: 51.5 + 300 / 111_195, lon: 0 }]))).toMatch(/^Walk there, \d min$/);
});

test('a place whose stop is gone says so, whatever was known of it', () => {
  expect(words(trips(), NOW, home([{ group: 'work', label: 'Work' }]))).toBe('This stop is not in our list any more');
});

test('old times never say when to leave', () => {
  expect(words(trips([30]), NOW + 3 * MIN)).toBe('Not sure, there 08:50');
  expect(words(trips(), NOW + 60 * MIN)).toBe('The times did not load. Trying again.');
});
