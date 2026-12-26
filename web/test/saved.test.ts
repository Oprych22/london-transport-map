import { expect, test } from 'vitest';
import type { Situation, Stop } from '../src/board.ts';
import type { Source } from '../src/messages.ts';
import { MOST_SAVED, nextText, SavedPlaces } from '../src/saved.ts';
import type { DirectLine, Trip, Trips } from '../src/trips.ts';

/* The list */

class Store {
  text: string | null = null;
  getItem(): string | null { return this.text; }
  setItem(_: string, text: string): void { this.text = text; }
}
const place = (group: string) => ({ group, name: `Stop ${group}`, lat: 51.5, lon: -0.12 });
const groups = (saved: SavedPlaces) => saved.list.map(p => p.group);

test('a place is kept, with its own name or the stop’s', () => {
  const store = new Store(), saved = new SavedPlaces(() => store);
  expect(saved.list).toEqual([]);
  expect(saved.add(place('a'), '  Home ')).toBe(true);
  expect(saved.add({ ...place('b'), letter: 'P' }, ' ')).toBe(true);
  expect(new SavedPlaces(() => store).list).toEqual([{ ...place('a'), label: 'Home' }, { ...place('b'), letter: 'P', label: 'Stop b' }]);
  expect(saved.find('a')?.label).toBe('Home');
  expect(saved.find('c')).toBeUndefined();
});

test('only what is needed is kept, whatever else the place carries', () => {
  const store = new Store();
  new SavedPlaces(() => store).add({ ...place('a'), lines: ['159'], mode: 'Bus' } as never, 'Home');
  expect(Object.keys(JSON.parse(store.text!)[0]).sort()).toEqual(['group', 'label', 'lat', 'lon', 'name']);
});

test('a stop is in the list once: saved again it gets the new name', () => {
  const store = new Store(), saved = new SavedPlaces(() => store);
  for (const [group, label] of [['a', 'Home'], ['b', 'Work'], ['a', 'Mum']] as const) saved.add(place(group), label);
  expect(saved.list.map(p => p.label)).toEqual(['Mum', 'Work']);
});

test('no more than eight', () => {
  const store = new Store(), saved = new SavedPlaces(() => store);
  for (let i = 0; i < MOST_SAVED; i++) expect(saved.add(place(String(i)), '')).toBe(true);
  expect(saved.full).toBe(true);
  expect(saved.add(place('more'), '')).toBe(false);
  expect(saved.add(place('3'), 'New name')).toBe(true);
  expect(saved.list).toHaveLength(MOST_SAVED);
});

test('renamed, moved up and removed', () => {
  const store = new Store(), saved = new SavedPlaces(() => store);
  for (const g of ['a', 'b', 'c']) saved.add(place(g), g);
  saved.up('c');
  expect(groups(saved)).toEqual(['a', 'c', 'b']);
  saved.up('a');
  saved.up('gone');
  expect(groups(saved)).toEqual(['a', 'c', 'b']);
  saved.rename('c', 'School');
  expect(saved.find('c')?.label).toBe('School');
  saved.rename('c', '');
  expect(saved.find('c')?.label).toBe('Stop c');
  saved.remove('a');
  expect(groups(saved)).toEqual(['c', 'b']);
});

test('another tab’s change is not undone', () => {
  const store = new Store(), one = new SavedPlaces(() => store), two = new SavedPlaces(() => store);
  one.add(place('a'), '');
  two.add(place('b'), '');
  one.add(place('c'), '');
  expect(groups(two)).toEqual(['a', 'b', 'c']);
});

test('a browser that keeps nothing, and rubbish in the store, do no harm', () => {
  const closed = new SavedPlaces(() => { throw new Error('blocked'); });
  expect(closed.list).toEqual([]);
  expect(closed.add(place('a'), '')).toBe(false);
  const store = new Store();
  for (const text of ['{', '7', 'null', '{"a":1}', '[1,null,{"group":"a"}]']) {
    store.text = text;
    expect(new SavedPlaces(() => store).list).toEqual([]);
  }
  store.text = JSON.stringify([{ group: 'x', name: 'X', lat: '1', lon: 0, label: 'X' }, { ...place('a'), label: 'Home' }]);
  expect(groups(new SavedPlaces(() => store))).toEqual(['a']);
});

/* What stands under a place */

const HERE = { lat: 51.5, lon: -0.12 }, NOW = Date.parse('2027-01-05T09:00:00Z'), MIN = 60_000;
const stop = (id: string, metres: number): Stop => ({ id, name: id, mode: 'Bus', lat: HERE.lat + metres / 111_195, lon: HERE.lon, group: id });
const P = stop('p', 240), DEST = stop('dest', 5500);
const trip = (leaves: number, arrives: number, over: Partial<Trip> = {}): Trip => ({
  vehicle: 'X', line: '159', destination: 'Marble Arch', mode: 'Bus', stopId: 'p', leavesAt: NOW + leaves * MIN, asOf: NOW - 5000, maxAgeSec: 120, isLive: true,
  alightId: 'dest', arrivesAt: NOW + arrives * MIN, walkMin: 0, about: false, ...over,
});
const bus = (state: DirectLine['state'], line = '159'): DirectLine => ({ line, mode: 'Bus', state });
const answer = (trips: Trip[], over: Partial<Trips> = {}): Trips =>
  ({ serverNow: NOW, marginMin: 2, to: { group: 'dest', name: 'Marble Arch', stops: [DEST] }, stops: [P, DEST], lines: [bus('Followed')], trips, ...over });
const here: Situation = { now: NOW, marginMin: 2, doubted: false, spot: { at: HERE, sure: true } };
const ok: Source[] = [{ name: 'Bus', state: 'ok', count: 1 }];
const says = (given: Parameters<typeof nextText>[0], sources = ok, situation = here) => nextText(given, DEST, situation, sources);

test('the first trip: when to leave, and when you are there', () => {
  expect(says(answer([trip(20, 31), trip(9, 20)]))).toBe('Leave in 3 min, there 09:20');
  expect(says(answer([trip(6, 20, { about: true })]))).toBe('Go now, there about 09:20');
  expect(says(answer([trip(9, 20)]), ok, { ...here, spot: { at: HERE, sure: false } })).toBe('Not sure, there 09:20');
});

test('nothing direct is only said when every open line is followed', () => {
  expect(says(answer([]))).toBe('Nothing direct you can catch now');
  expect(says(answer([], { lines: [bus('Followed'), bus('Closed', '88')] }))).toBe('Nothing direct you can catch now');
  for (const state of ['StatusUnknown', 'NotFollowed'] as const) expect(says(answer([], { lines: [bus('Followed'), bus(state, '88')] }))).toBe('Nothing in the live times now');
  for (const state of ['down', 'degraded'] as const) expect(says(answer([]), [{ name: 'Bus', state, count: 0 }])).toBe('Nothing in the live times now');
  expect(says(answer([]), [])).toBe('Nothing in the live times now');
  expect(says(answer([], { lines: [] }))).toBe('No direct trip from here');
  expect(says(answer([], { lines: [bus('Closed')] }))).toBe('Closed now');
});

test('a trip that is coming but is no use is not denied', () => {
  // 35 minutes on foot; the bus is there in 40.
  expect(says(answer([trip(25, 40)], { to: { group: 'dest', name: 'D', stops: [stop('dest', 2150)] } }))).toBe('Walking is quicker');
  expect(says(answer([trip(3, 20)]))).toBe('Nothing direct you can catch now');
});

test('a time that is only the timetable says so', () => expect(says(answer([trip(9, 20, { isLive: false })]))).toBe('Leave in 3 min, there 09:20, scheduled'));

test('an old answer without trips says nothing about now', () =>
  expect(says(answer([], { serverNow: NOW - 2 * MIN }))).toBe('The times did not load. Trying again.'));

test('near enough to walk', () => {
  const near = stop('dest', 300);
  expect(says(answer([trip(9, 20)], { to: { group: 'dest', name: 'D', stops: [near] } }))).toBe('Walk there, 5 min');
  expect(nextText('nowhere', near, here, ok)).toBe('Walk there, 5 min');
  expect(nextText('nowhere', DEST, here, ok)).toBe('No stops within 15 minutes’ walk of you');
});

test('no answer', () => {
  expect(says(undefined)).toBe('Looking for trips…');
  expect(says('failed')).toBe('The times did not load. Trying again.');
  expect(says('gone')).toBe('This stop is not in our list any more');
  expect(says(answer([trip(9, 20)]), ok, { now: NOW, marginMin: 2, doubted: false })).toBe('');
});
