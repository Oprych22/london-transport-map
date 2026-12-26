import { expect, test } from 'vitest';
import { apart, decode, flat, round, Track } from '../src/route.ts';

test('reads the polyline format the server writes', () => {
  expect(decode('_ibE_ibE')).toEqual([[1, 1]]);
  expect(decode('_p~iF~ps|U_ulLnnqC_mqNvxq`@')).toEqual([[-120.2, 38.5], [-120.95, 40.7], [-126.453, 43.252]]);
});

const east = new Track([[-0.1, 51.5], [-0.09, 51.5], [-0.08, 51.5]], 1000); // told it is 1000 m long

test('a distance is a share of the length the server knows', () => {
  expect(east.at(0)[0]).toBeCloseTo((-0.1 + 180) / 360, 9);
  expect(east.at(500)[0]).toBeCloseTo((-0.09 + 180) / 360, 9);
  expect(east.at(5000)[0]).toBeCloseTo((-0.08 + 180) / 360, 9);
});

test('a train bends: the part between two distances keeps the corners', () => {
  const corner = new Track([[0, 51.5], [0.01, 51.5], [0.01, 51.51]], 2000);
  expect(corner.part(500, 1500).length).toBe(3 * 2);
  expect(corner.part(0, 100).length).toBe(2 * 2);
  expect(corner.part(-50, 50).length).toBe(2 * 2); // starts at the start
});

test('from the flat map and back is the same place', () => {
  const [lon, lat] = round(flat([-0.118, 51.509]));
  expect(lon).toBeCloseTo(-0.118, 9);
  expect(lat).toBeCloseTo(51.509, 9);
});

const M = 1 / 111_195; // degrees of latitude in a metre
const metres = (points: [number, number][]): [number, number][] => points.map(([x, y]) => [x * M / Math.cos((51.5 * Math.PI) / 180), 51.5 + y * M]);
const straight = metres(Array.from({ length: 101 }, (_, i) => [i * 20, 0]));

test('the way back on the track beside it is not drawn again', () => {
  expect(apart([metres(Array.from({ length: 101 }, (_, i) => [2000 - i * 20, 25]))], [straight])).toEqual([]);
});

test('a loop that only one direction runs is drawn once, and joins the line at both ends', () => {
  const loop = metres([...Array.from({ length: 41 }, (_, i) => [i * 20, 4]), ...Array.from({ length: 15 }, (_, i) => [800, 24 + i * 20]),
    ...Array.from({ length: 20 }, (_, i) => [820 + i * 20, 304]), ...Array.from({ length: 15 }, (_, i) => [1200, 284 - i * 20]), ...Array.from({ length: 41 }, (_, i) => [1200 + i * 20, 4])] as [number, number][]);
  const pieces = apart([loop, loop], [straight]);
  expect(pieces.length).toBe(1);
  const north = ([, lat]: [number, number]) => (lat - 51.5) / M;
  expect(Math.max(...pieces[0]!.map(north))).toBeCloseTo(304, 0);
  expect(north(pieces[0]![0]!)).toBeLessThan(10);
  expect(north(pieces[0]!.at(-1)!)).toBeLessThan(10);
  expect(pieces[0]!.length).toBeLessThan(60); // not the stretches beside the line
});

test('a line drawn one way only is left as it is', () => {
  expect(apart([], [straight])).toEqual([]);
});
