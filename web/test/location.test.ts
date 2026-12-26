import { expect, test } from 'vitest';
import { boxAround, coarse, outward, nearest, Whereabouts, whereText } from '../src/location.ts';

const HOME = { lat: 51.50123, lon: -0.12034 };
function phone() {
  let good: PositionCallback = () => {}, bad: PositionErrorCallback = () => {}, watching = 0;
  const geo = {
    watchPosition: (g: PositionCallback, b: PositionErrorCallback) => { [good, bad] = [g, b]; return ++watching; },
    clearWatch: () => { good = () => {}; bad = () => {}; },
  } as unknown as Geolocation;
  return { geo, fix: (accuracy: number) => good({ coords: { latitude: HOME.lat, longitude: HOME.lon, accuracy } } as GeolocationPosition), fail: (code: number) => bad({ code } as GeolocationPositionError), times: () => watching };
}

test('it asks only when told to, and says what it knows', () => {
  const p = phone(), where = new Whereabouts(p.geo, () => {});
  expect([where.state, where.spot, p.times()]).toEqual(['none', undefined, 0]);
  where.find();
  expect(where.state).toBe('finding');
  p.fix(12);
  expect(where.spot).toEqual({ at: HOME, sure: true });
  p.fix(201);
  expect(where.spot!.sure).toBe(false);
  expect(whereText(where)).toBe('Your position is only known to about 200 m.');
});

test('refused, not found and not allowed over http are told apart', () => {
  const p = phone(), where = new Whereabouts(p.geo, () => {});
  where.find();
  p.fail(1);
  expect(whereText(where)).toBe('Your location is blocked for this page.');
  where.find();
  p.fail(3);
  expect(whereText(where)).toBe('Your location was not found.');
  const plain = new Whereabouts(undefined, () => {});
  plain.find();
  expect(whereText(plain)).toBe('Your location only works on the https address of this page.');
});

test('a lost signal keeps the last good position for two minutes, then says how old it is', () => {
  let now = 0;
  const p = phone(), where = new Whereabouts(p.geo, () => {}, () => now);
  where.find();
  p.fix(12);
  p.fail(2);
  now = 119_000;
  expect(where.spot?.sure).toBe(true);
  now = 180_000;
  expect(where.spot?.sure).toBe(false);
  expect(whereText(where)).toBe('Your position is 3 min old.');
});

test('a phone that lies still and says nothing is asked again before its position is too old', () => {
  let now = 0;
  const p = phone(), where = new Whereabouts(p.geo, () => {}, () => now);
  where.find();
  p.fix(12);
  now = 59_000;
  where.check();
  expect(p.times()).toBe(1);
  now = 61_000;
  where.check();
  where.check();
  expect(p.times()).toBe(2);
  p.fix(12);
  now = 130_000;
  expect(where.spot?.sure).toBe(true);
});

test('a place set by hand is doubted after half an hour', () => {
  let now = 0;
  const where = new Whereabouts(undefined, () => {}, () => now);
  where.put(HOME);
  now = 29 * 60_000;
  expect(where.spot?.sure).toBe(true);
  now = 31 * 60_000;
  expect(where.spot?.sure).toBe(false);
  expect(whereText(where)).toBe('You set your place 31 min ago.');
});

test('left before the first fix it goes on when a panel opens again; after a refusal it does not', () => {
  const p = phone(), where = new Whereabouts(p.geo, () => {});
  where.resume();
  expect([where.state, p.times()]).toEqual(['none', 0]); // nobody has asked for it
  where.find();
  where.leave();
  expect(where.state).toBe('none');
  where.resume();
  expect([where.state, p.times()]).toEqual(['finding', 2]);
  p.fix(12);
  where.leave();
  where.resume();
  expect(where.spot?.sure).toBe(true); // no gap in the verdicts
  p.fail(1);
  where.resume();
  expect([where.state, p.times()]).toEqual(['refused', 3]);
});

test('a tap on the map is exact, and the phone does not overrule it', () => {
  const p = phone(), where = new Whereabouts(p.geo, () => {});
  where.find();
  where.put({ lat: 51.6, lon: 0 });
  p.fix(5);
  expect(where.spot).toEqual({ at: { lat: 51.6, lon: 0 }, sure: true });
});

test('after a long time away a position from the phone is found again, a tapped one stays', () => {
  const p = phone(), where = new Whereabouts(p.geo, () => {});
  where.find();
  p.fix(12);
  where.returned();
  expect([where.state, where.spot, p.times()]).toEqual(['finding', undefined, 2]);
  where.put(HOME);
  where.returned();
  expect(where.spot?.at).toEqual(HOME);
});

test('what is asked for does not tell where you are, only the area', () => {
  const box = boxAround(HOME, 600), moved = boxAround({ lat: HOME.lat + 0.001, lon: HOME.lon + 0.001 }, 600);
  expect(moved).toEqual(box);
  const [west, south, east, north] = box, perLon = 111_195 * Math.cos(HOME.lat * Math.PI / 180);
  for (const metres of [(HOME.lon - west) * perLon, (east - HOME.lon) * perLon, (HOME.lat - south) * 111_195, (north - HOME.lat) * 111_195]) expect(metres).toBeGreaterThanOrEqual(599);
  expect(Math.max(east - west, north - south)).toBeLessThan(0.05);
  expect(coarse(HOME)).toEqual(coarse({ lat: HOME.lat + 0.0002, lon: HOME.lon + 0.0002 }));
});

test('near stops come by walking time, a station once, at its nearest entrance', () => {
  const stop = (id: string, group: string, metres: number, mode: 'Bus' | 'Tube' = 'Bus') => ({ id, name: id, mode, lat: HOME.lat + metres / 111_195, lon: HOME.lon, group });
  const near = nearest([stop('far', 'far', 400), stop('tube', 'hub', 50, 'Tube'), stop('hubBus', 'hub', 150), stop('close', 'close', 100)], HOME, 12);
  expect(near.map(n => [n.stop.id, n.walk])).toEqual([['close', 2], ['hubBus', 3], ['far', 7]]);
  expect(nearest([stop('a', 'a', 1), stop('b', 'b', 2)], HOME, 1)).toHaveLength(1);
});

test('the box told to the server near the person covers the screen, and is the same from anywhere in a square', () => {
  const box = (lat: number, lon: number) => outward([lon - 0.004, lat - 0.003, lon + 0.004, lat + 0.003]);
  expect(box(51.50123, -0.12034)).toEqual([-0.1245, 51.498, -0.1155, 51.505]);
  expect(box(51.50151, -0.12021)).toEqual(box(51.50123, -0.12034));
});
