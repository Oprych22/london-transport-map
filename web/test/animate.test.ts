import { expect, test } from 'vitest';
import { Fleet, FADE_MS } from '../src/animate.ts';
import type { Vehicle } from '../src/messages.ts';

const vehicle = (m: number[], t = 0, over: Partial<Vehicle> = {}): Vehicle => ({ k: 'a', n: 1, r: 'victoria/0', t, m, how: 'est', at: t, ...over });
const fleet = (...vehicles: Vehicle[]) => {
  const made = new Fleet();
  made.full(vehicles, 5);
  return made;
};
const metres = (made: Fleet, now: number) => made.place('a', now)?.metres;

test('follows the path between its points', () => {
  const made = fleet(vehicle([0, 50, 150]));
  expect(metres(made, 2_500)).toBe(25);
  expect(metres(made, 7_500)).toBe(100);
});

test('holds at the end of a path that has run out', () => {
  expect(metres(fleet(vehicle([0, 50])), 60_000)).toBe(50);
});

test('never moves backwards within a trip, whatever a new path says', () => {
  const made = fleet(vehicle([0, 100]));
  expect(metres(made, 5_000)).toBe(100);
  made.update([vehicle([40, 60, 160], 5_000)], 5);
  expect(metres(made, 5_000)).toBe(100);
  expect(metres(made, 10_000)).toBe(100);
  expect(metres(made, 15_000)).toBe(160);
});

test('a new trip starts where it says and fades in', () => {
  const made = fleet(vehicle([900, 1000]));
  metres(made, 5_000);
  made.update([vehicle([0, 10], 5_000, { n: 2 })], 5);
  expect(made.place('a', 5_000)).toMatchObject({ metres: 0, fade: 0 });
  expect(made.place('a', 5_000 + FADE_MS)?.fade).toBe(1);
});

test('more than 500 m out moves there and fades in, instead of racing', () => {
  const made = fleet(vehicle([0, 100]));
  metres(made, 5_000);
  made.update([vehicle([700, 720], 5_000)], 5);
  expect(made.place('a', 5_000)).toMatchObject({ metres: 700, fade: 0 });
});

test('a vehicle 501 m behind its shown place moves back only by a jump', () => {
  const made = fleet(vehicle([1000, 1100]));
  metres(made, 5_000);
  made.update([vehicle([400, 420], 5_000)], 5);
  expect(made.place('a', 5_000)).toMatchObject({ metres: 400, fade: 0 });
});

test('the Overground and the Elizabeth line are quiet only after 3 minutes', () => {
  const made = new Fleet(route => (route === 'mildmay/0' ? 'Overground' : 'Tube'));
  made.full([vehicle([0, 100], 0, { r: 'mildmay/0' }), vehicle([0, 100], 0, { k: 'b' })], 5);
  expect(made.place('a', 150_000)?.quiet).toBe(false);
  expect(made.place('a', 181_000)?.quiet).toBe(true);
  expect(made.place('b', 150_000)?.quiet).toBe(true);
});

test('quiet for 2 minutes is faint, for 10 minutes gone', () => {
  const made = fleet(vehicle([0, 100]));
  expect(made.place('a', 119_000)?.quiet).toBe(false);
  expect(made.place('a', 121_000)?.quiet).toBe(true);
  expect(made.place('a', 601_000)).toBeUndefined();
});

test('gone removes, full replaces everything', () => {
  const made = fleet(vehicle([0, 1]), vehicle([0, 1], 0, { k: 'b' }));
  made.gone(['a']);
  expect([...made.keys()]).toEqual(['b']);
  made.full([vehicle([0, 1], 0, { k: 'c' })], 5);
  expect([...made.keys()]).toEqual(['c']);
});

test('after 60 s hidden nothing is shown until a full message arrives', () => {
  const made = fleet(vehicle([0, 100]));
  made.hidden(1_000);
  expect(made.shown(30_000)).toBe(false); // a short look away changes nothing
  expect(made.current).toBe(true);
  made.hidden(40_000);
  expect(made.shown(101_000)).toBe(true);
  expect(made.current).toBe(false);
  expect(made.place('a', 1_000)).toBeUndefined();
  made.update([vehicle([0, 100])], 5);
  expect(made.place('a', 1_000)).toBeUndefined();
  made.full([vehicle([0, 100])], 5);
  expect(made.place('a', 0)).toBeDefined();
});
