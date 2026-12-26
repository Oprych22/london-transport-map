import { expect, test } from 'vitest';
import walks from '../../tests/fixtures/walks.json';
import type { Mode } from '../src/messages.ts';
import { verdict, walkMinutes } from '../src/verdict.ts';

const HOME = { lat: 51.5, lon: -0.12 };
const north = (metres: number) => ({ lat: HOME.lat + metres / 111_195, lon: HOME.lon });
const NOW = 1_800_000_000_000, SEC = 1000, MIN = 60_000;
const after = (etaMs: number, over: Partial<Parameters<typeof verdict>[0]> = {}) =>
  verdict({ leavesAt: NOW + etaMs, asOf: NOW, now: NOW, walkMin: 4, marginMin: 2, maxAgeSec: 120, ...over });

test('800 m is 13 minutes to a bus stop and 16 to a Tube station', () => {
  expect(walkMinutes(HOME, north(800), 'Bus')).toBe(13);
  expect(walkMinutes(HOME, north(800), 'Tube')).toBe(16);
});

test('the server walks as fast as the phone', () => { // src/Core/Trips/Walk.cs reads the same cases
  for (const { from, to, mode, minutes } of walks)
    expect(walkMinutes({ lat: from[0]!, lon: from[1]! }, { lat: to[0]!, lon: to[1]! }, mode as Mode)).toBe(minutes);
});

test('800 m to the east is as far as 800 m to the north', () => {
  const east = { lat: HOME.lat, lon: HOME.lon + 800 / (111_195 * Math.cos(HOME.lat * Math.PI / 180)) };
  expect(walkMinutes(HOME, east, 'Bus')).toBe(13);
});

test('walking rounds up', () => expect(walkMinutes(HOME, north(810), 'Bus')).toBe(14));

test('getting from the street to the platform takes time, also from next door', () => {
  const access = { Tube: 3, Dlr: 3, Overground: 3, Elizabeth: 3, CableCar: 3, Tram: 1, RiverBus: 1, Bus: 0 } as const;
  for (const [mode, minutes] of Object.entries(access)) expect(walkMinutes(HOME, HOME, mode as keyof typeof access)).toBe(minutes);
});

test('says when to leave, with the margin kept', () => {
  expect(after(9 * MIN)).toEqual({ kind: 'leave-in', minutes: 3 });
  expect(after(7 * MIN)).toEqual({ kind: 'leave-in', minutes: 1 });
});

test('go now when only the margin is left', () => {
  expect(after(7 * MIN - SEC)).toEqual({ kind: 'go-now' });
  expect(after(4 * MIN)).toEqual({ kind: 'go-now' });
});

test('too late when the walk is longer', () => {
  expect(after(4 * MIN - SEC)).toEqual({ kind: 'too-late' });
  expect(after(-SEC, { walkMin: 0 })).toEqual({ kind: 'too-late' });
});

test('a measured margin with a fraction still gives whole minutes', () =>
  expect(after(9 * MIN, { marginMin: 1.5 })).toEqual({ kind: 'leave-in', minutes: 3 }));

test('not sure when the news is old, even when it would be too late', () => {
  expect(after(9 * MIN, { asOf: NOW - 120 * SEC })).toEqual({ kind: 'leave-in', minutes: 3 });
  expect(after(9 * MIN, { asOf: NOW - 121 * SEC })).toEqual({ kind: 'not-sure' });
  expect(after(0, { asOf: NOW - 121 * SEC })).toEqual({ kind: 'not-sure' });
});

test('not sure when the news is from the future', () => {
  expect(after(9 * MIN, { asOf: NOW + 60 * SEC })).toEqual({ kind: 'leave-in', minutes: 3 });
  expect(after(9 * MIN, { asOf: NOW + 61 * SEC })).toEqual({ kind: 'not-sure' });
});

test('not sure when a number is missing', () => {
  for (const field of ['leavesAt', 'asOf', 'now', 'walkMin', 'marginMin', 'maxAgeSec'])
    expect(after(9 * MIN, { [field]: NaN })).toEqual({ kind: 'not-sure' });
  expect(after(9 * MIN, { maxAgeSec: undefined })).toEqual({ kind: 'not-sure' });
});
