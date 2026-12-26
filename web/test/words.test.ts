import { expect, test } from 'vitest';
import { away } from '../src/draw.ts';
import type { Mode, Source } from '../src/messages.ts';
import { due, filterTexts, howWeKnow } from '../src/words.ts';

const lines: { line: string; mode: Mode }[] = [{ line: 'victoria', mode: 'Tube' }, { line: 'central', mode: 'Tube' }, { line: 'dlr', mode: 'Dlr' }, { line: '159', mode: 'Bus' }];
const source = (name: Mode, over: Partial<Source> = {}): Source => ({ name, state: 'ok', count: 1200, ...over });

test('an estimate gives no distance unless one was measured', () => {
  expect(howWeKnow({ how: 'est', at: 0 }, 20_000)).toEqual(['Estimated from arrival times, updated 20 s ago.']);
  expect(howWeKnow({ how: 'est', at: 0, errorM: 150 }, 20_000)).toEqual(['Estimated from arrival times, within about 150 m, updated 20 s ago.']);
});

test('GPS, silence, off route and pretend are each said', () => {
  expect(howWeKnow({ how: 'gps', at: 0, pretend: true, offRoute: true }, 20_000)).toEqual(['Pretend vehicle: made up, not a real one.', 'Off its usual route.', 'GPS, 20 s ago.']);
  expect(howWeKnow({ how: 'gps', at: 0 }, 180_000)).toEqual(['No update for 3 min.']);
  expect(howWeKnow({ how: 'est', at: 0, mode: 'Tube' }, 150_000)).toEqual(['No update for 3 min.']);
  expect(howWeKnow({ how: 'est', at: 0, mode: 'Elizabeth' }, 150_000)).toEqual(['Estimated from arrival times, updated 3 min ago.']);
  expect(howWeKnow({ how: 'est', at: 0, mode: 'Overground' }, 190_000)).toEqual(['No update for 3 min.']);
});

test('a bus on its route says what the bar and the stretch are', () => {
  expect(howWeKnow({ how: 'gps', at: 0, mode: 'Bus' }, 20_000)).toEqual(['Last reported 20 s ago by GPS, at the bar across the road. Most likely on the shaded stretch now.']);
  expect(howWeKnow({ how: 'gps', at: 0, mode: 'Bus', offRoute: true }, 20_000)).toEqual(['Off its usual route.', 'GPS, 20 s ago.']);
});

test('arrival times round down', () => {
  expect([due(59_000), due(60_000), due(179_000), due(-5_000)]).toEqual(['due', '1 min', '2 min', 'due']);
});

test('a filter shows the count, the trouble, or that all its lines are closed', () => {
  const texts = filterTexts([source('Tube', { count: 0 }), source('Bus', { state: 'down', words: 'no data since 14:02' }), source('Dlr'), source('Overground')],
    [{ line: 'victoria' }, { line: 'central' }], lines);
  expect(texts.map(t => t.detail)).toEqual(['closed', 'no data since 14:02', '2,400', '', '']);
});

test('one dead part of Rail is named, and the rest still counted', () => {
  const rail = (...s: Source[]) => filterTexts(s, [], lines)[2]!.detail;
  expect(rail(source('Dlr', { state: 'down', count: 0 }), source('Overground', { count: 90 }), source('Elizabeth', { count: 50 }))).toBe('140, no DLR data');
  expect(rail(source('Dlr', { state: 'degraded', count: 5 }), source('Overground', { count: 90 }))).toBe('95, some DLR missing');
  expect(rail(source('Dlr', { state: 'down', count: 0 }), source('Overground', { state: 'down', count: 0 }))).toBe('no data');
});

test('distance to a bent train is to its nearest side, not its middle', () => {
  expect(away([0, 0, 100, 0, 100, 100], 50, 5)).toBe(5);
  expect(away([0, 0, 100, 0, 100, 100], 108, 60)).toBe(8);
});

test('a mode without a feed yet is no fault: the one that has it is named', () => {
  const rail = (...s: Source[]) => filterTexts([...s, source('Overground', { state: 'absent', count: 0 }), source('Elizabeth', { state: 'absent', count: 0 })], [], lines)[2]!;
  expect(rail(source('Dlr', { count: 40 }))).toMatchObject({ detail: '40, DLR only', trouble: false });
  expect(rail(source('Dlr', { state: 'down', count: 0, words: 'no data since 14:02' }))).toMatchObject({ detail: 'no data since 14:02', trouble: true });
  expect(rail()).toMatchObject({ detail: 'not yet', trouble: false });
});

test('a place the Tube itself gave is told apart from one made from times', () => {
  expect(howWeKnow({ how: 'est', at: 0, text: true }, 20_000)).toEqual(['Estimated from where the Tube says it is and its arrival times, updated 20 s ago.']);
});

test('trouble in part of a mode keeps the count of the rest', () => {
  expect(filterTexts([source('Tube', { state: 'degraded', count: 412, words: 'some lines not shown' })], [], lines)[0]!.detail).toBe('412, some lines not shown');
  expect(filterTexts([source('Tube', { state: 'degraded', count: 0, words: 'line status unknown' })], [], lines)[0]!.detail).toBe('line status unknown');
});
