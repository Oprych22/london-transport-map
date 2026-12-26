import { afterEach, expect, test, vi } from 'vitest';
import { stopsIn } from '../src/ask.ts';
import type { Stop } from '../src/board.ts';

const BOX: [number, number, number, number] = [-0.16, 51.49, -0.07, 51.525];
const stop = (i: number, lon: number, lat: number): Stop => ({ id: `s${i}`, name: `Stop ${i}`, mode: 'Bus', lat, lon, group: `s${i}`, lines: [] });
/** cols by rows stops, evenly over the box and off its edges. */
const spread = (cols: number, rows: number) => Array.from({ length: cols * rows }, (_, i) =>
  stop(i, BOX[0] + ((i % cols) + 0.5) * (BOX[2] - BOX[0]) / cols, BOX[1] + (Math.floor(i / cols) + 0.5) * (BOX[3] - BOX[1]) / rows));

/** A server that gives 200 of the stops in the box, and says when there were more. */
function server(stops: Stop[], fails: (asked: number) => boolean = () => false): { asked: () => number } {
  let asked = 0;
  vi.stubGlobal('fetch', async (address: string) => {
    if (fails(++asked)) return { ok: false, status: 500 };
    const [west, south, east, north] = new URL(address, 'http://x').searchParams.get('bbox')!.split(',').map(Number) as [number, number, number, number];
    const inside = stops.filter(s => s.lon >= west && s.lon <= east && s.lat >= south && s.lat <= north);
    return { ok: true, json: async () => ({ stops: inside.slice(0, 200), more: inside.length > 200 }) };
  });
  return { asked: () => asked };
}
afterEach(() => vi.unstubAllGlobals());

test('a box with 150 stops is one question and is not cut', async () => {
  const { asked } = server(spread(15, 10));
  expect(await stopsIn(BOX)).toMatchObject({ cut: false, stops: { length: 150 } });
  expect(asked()).toBe(1);
});

test('a box with 215 stops in each quarter strip gives them all, once each', async () => {
  server(spread(20, 43));
  const answer = await stopsIn(BOX) as { stops: Stop[]; cut: boolean };
  expect(answer.cut).toBe(false);
  expect(new Set(answer.stops.map(s => s.id)).size).toBe(860);
  expect(answer.stops).toHaveLength(860);
});

test('a box that is still too full after four halvings says so', async () => {
  server(Array.from({ length: 4000 }, (_, i) => stop(i, -0.1, 51.5)));
  expect(await stopsIn(BOX)).toMatchObject({ cut: true });
});

test('one failed part fails the whole', async () => {
  server(spread(20, 43), asked => asked === 3);
  expect(await stopsIn(BOX)).toBe(500);
});
