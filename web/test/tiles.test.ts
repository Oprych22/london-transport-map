import { expect, test } from 'vitest';
import { around, Tiles } from '../src/tiles.ts';

const bytes = (n: number) => new Uint8Array([n]);

test('the tiles around the view, nearest first, without those in it', () => {
  // Zoom 2: 4 by 4 tiles of 90 degrees. The view is inside tile 1/1.
  const ring = around({ west: -80, south: 10, east: -10, north: 60 }, 2.7, 14);
  expect(ring).toHaveLength(8);
  expect(ring).not.toContain('2/1/1');
  expect(ring).toEqual(expect.arrayContaining(['2/0/0', '2/1/0', '2/2/2', '2/0/1']));
  expect(new Set(ring.slice(0, 4))).toEqual(new Set(['2/1/0', '2/0/1', '2/2/1', '2/1/2']));
});

test('no tiles outside the world, and none finer than the map has', () => {
  expect(around({ west: -170, south: 70, east: -100, north: 80 }, 2, 14)).toHaveLength(3);
  expect(around({ west: -0.12, south: 51.5, east: -0.119, north: 51.501 }, 18, 14).every(t => t.startsWith('14/'))).toBe(true);
});

test('a tile fetched ahead is not fetched again', async () => {
  const asked: string[] = [], tiles = new Tiles(async tile => { asked.push(tile); return bytes(1); });
  tiles.ahead(['1/0/0', '1/0/1']);
  expect(await tiles.get('1/0/0')).toEqual(bytes(1));
  tiles.ahead(['1/0/0']);
  expect(asked).toEqual(['1/0/0', '1/0/1']);
});

test('each answer is a copy: the map gives its bytes away to another thread', async () => {
  const tiles = new Tiles(async () => bytes(7));
  structuredClone(await tiles.get('1/0/0'), { transfer: [(await tiles.get('1/0/0')).buffer as ArrayBuffer] });
  const first = await tiles.get('1/0/0');
  first[0] = 0;
  expect(await tiles.get('1/0/0')).toEqual(bytes(7));
});

test('a tile that failed is asked for again', async () => {
  let times = 0;
  const tiles = new Tiles(async () => { if (times++ === 0) throw new Error('no network'); return bytes(2); });
  tiles.ahead(['1/0/0']);
  await expect(tiles.get('1/0/0')).rejects.toThrow('no network');
  expect(await tiles.get('1/0/0')).toEqual(bytes(2));
});

test('the tile unused for longest is dropped', async () => {
  const asked: string[] = [], tiles = new Tiles(async tile => { asked.push(tile); return bytes(1); }, 2);
  await tiles.get('a');
  await tiles.get('b');
  await tiles.get('a');
  await tiles.get('c');
  await tiles.get('a');
  await tiles.get('b');
  expect(asked).toEqual(['a', 'b', 'c', 'b']);
});
