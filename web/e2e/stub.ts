import { expect, type Page, type WebSocketRoute } from '@playwright/test';
import type { Board, Stop } from '../src/board.ts';
import type { Trips } from '../src/trips.ts';
import type { Closed, Details, RouteInfo, Source, Vehicle } from '../src/messages.ts';

/* A stubbed server. Every route runs east through the middle of the map, so a vehicle at 5000 m is in the middle of the screen. */
export const [LON, LAT] = [-0.118, 51.509];
const METRES = 111_195 * Math.cos((LAT * Math.PI) / 180);
/** Latitude so many metres north of the middle. */
export const NORTH = (metres: number) => LAT + metres / 111_195;

function encode(points: [number, number][]): string {
  let text = '', before = [0, 0];
  for (const [lon, lat] of points) {
    const here = [Math.round(lat * 1e5), Math.round(lon * 1e5)];
    for (const i of [0, 1]) {
      const step = here[i]! - before[i]!;
      let value = step < 0 ? ~(step << 1) : step << 1;
      for (; value >= 32; value >>= 5) text += String.fromCharCode((32 | (value & 31)) + 63);
      text += String.fromCharCode(value + 63);
    }
    before = here;
  }
  return text;
}
const shape = encode([[LON - 5000 / METRES, LAT], [LON, LAT], [LON + 5000 / METRES, LAT]]);
const route = (line: string, mode: RouteInfo['mode'], to: string): RouteInfo => ({ id: `${line}/outbound/0`, line, mode, to, length: 10_000, shape });
const RAIL = [route('victoria', 'Tube', 'Walthamstow Central'), route('dlr', 'Dlr', 'Bank'), route('tram', 'Tram', 'Wimbledon')];
const BUS = [route('159', 'Bus', 'Marble Arch'), route('88', 'Bus', 'Parliament Hill Fields')];
export const SOURCES: Source[] = [{ name: 'Tube', state: 'ok', count: 412 }, { name: 'Bus', state: 'ok', count: 6210 }, { name: 'Dlr', state: 'ok', count: 40 }, { name: 'Tram', state: 'ok', count: 20 }];

export type Given = Partial<Vehicle> & { k: string; r: string; metres?: number };
export interface Setup { vehicles?: Given[]; sources?: Source[]; closed?: Closed[]; pretend?: boolean; details?: Partial<Details>; /** false: opened by its plain address, which goes to where the person is. */ linked?: boolean; zoom?: number; later?: number; stops?: Stop[]; stations?: object[]; boards?: () => Board[] | number; found?: object[]; trips?: () => Trips | number }

export interface Look { type: 'view'; bbox: [number, number, number, number]; zoom: number; chosen?: string; socket?: number }

export async function start(page: Page, setup: Setup = {}): Promise<{ socket: () => WebSocketRoute; count: () => number; looks: Look[]; asked: string[] }> {
  let socket: WebSocketRoute | undefined, count = 0;
  const looks: Look[] = [], asked: string[] = [];
  await page.route('**/api/routes/rail', r => r.fulfill({ json: RAIL, headers: { etag: '"old"' } }));
  await page.route('**/api/routes/bus', r => r.fulfill({ json: BUS }));
  await page.route('**/api/stations', r => r.fulfill({ json: setup.stations ?? [{ name: 'Embankment', mode: 'Tube', lat: NORTH(1000), lon: LON, group: 'emb' }] }));
  await page.route('**/api/stops?*', r => { asked.push(r.request().url()); return r.fulfill({ json: { stops: setup.stops ?? [], more: false } }); });
  await page.route('**/api/search?*', r => r.fulfill({ json: setup.found ?? [] }));
  await page.route('**/api/boards?*', r => {
    asked.push(r.request().url());
    const wanted = new URL(r.request().url()).searchParams.get('groups')!.split(','), boards = setup.boards?.() ?? [];
    if (typeof boards === 'number') return r.fulfill({ status: boards });
    const given = wanted.map(g => boards.find(b => b.group === g));
    return given.includes(undefined) ? r.fulfill({ status: 404 }) : r.fulfill({ json: { serverNow: Date.now(), marginMin: 2, boards: given } });
  });
  await page.route('**/api/trips?*', r => {
    asked.push(r.request().url());
    const given = setup.trips?.() ?? 404;
    return typeof given === 'number' ? r.fulfill({ status: given }) : r.fulfill({ json: given });
  });
  await page.route('**/tiles/**', r => r.fulfill({ status: 404 }));
  await page.route('**/api/vehicles/*', r => {
    const now = Date.now(), key = decodeURIComponent(r.request().url().split('/').pop()!);
    const on = setup.vehicles?.find(v => v.k === key), info = [...RAIL, ...BUS].find(i => i.id === on?.r)!;
    const next = [{ name: 'Lambeth North', at: now + 20_000 }, { name: 'Westminster Bridge', at: now + 200_000 }];
    return r.fulfill({ json: { key, line: info.line, mode: info.mode, to: info.to, how: on?.how ?? 'est', at: now - 20_000, serverNow: now, next, ...setup.details } satisfies Details });
  });
  await page.routeWebSocket('**/ws/map', ws => {
    [socket, count] = [ws, count + 1];
    ws.onMessage(text => {
      const said = JSON.parse(text as string) as { type: 'time'; id: number } | Look;
      if (said.type === 'view') looks.push({ ...said, socket: count });
      else ws.send(JSON.stringify({ type: 'time', id: said.id, serverNow: Date.now() + (setup.later ?? 0) }));
    });
    ws.send(JSON.stringify({ type: 'sources', serverNow: Date.now(), sources: setup.sources ?? SOURCES, closed: setup.closed ?? [] }));
    ws.send(full(setup));
  });
  await page.goto(setup.linked === false ? '/' : `/#${setup.zoom ?? 15}/${LAT}/${LON}`);
  await page.waitForSelector('body[data-ready]');
  await page.waitForTimeout(300);
  return { socket: () => socket!, count: () => count, looks, asked };
}

/**
 * Puts the middle of the map back, and waits until the page has told the server so. By way of another place, as going to the address it has does
 * nothing; and asked again, as the map writes its address up to 300 ms late, over ours.
 */
export async function goBack(page: Page, looks: Look[], zoom: number): Promise<void> {
  for (const lat of [LAT + 0.02, LAT]) await expect(async () => {
    await page.goto(`/#${zoom}/${lat}/${LON}`);
    await expect.poll(() => {
      const { bbox: [west, south, east, north] } = looks.at(-1)!;
      return Math.max(Math.abs((west + east) / 2 - LON), Math.abs((south + north) / 2 - lat));
    }, { timeout: 1500 }).toBeLessThan(1e-4);
  }).toPass({ timeout: 12_000 });
}

export const full = (setup: Setup) => JSON.stringify({
  type: 'full', serverNow: Date.now(), pretend: setup.pretend ?? false, stepSec: 5,
  vehicles: (setup.vehicles ?? []).map(({ metres = 5000, ...v }) => ({ n: 1, t: Date.now(), m: [metres, metres], how: 'est', at: Date.now() - 20_000, ...v })),
});

/** The colour on the vehicle canvas, some pixels right of and below the middle. */
export const pixel = (page: Page, dx = 0, dy = 0) => page.evaluate(([dx, dy]) => {
  const canvas = document.querySelector<HTMLCanvasElement>('#vehicles')!, ratio = canvas.width / canvas.clientWidth;
  return [...canvas.getContext('2d')!.getImageData(canvas.width / 2 + dx! * ratio, canvas.height / 2 + dy! * ratio, 1, 1).data];
}, [dx, dy]);
export const tapMiddle = async (page: Page) => {
  const box = (await page.locator('#map').boundingBox())!;
  await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
};

/** A phone whose fixes the test gives by hand: (metres north of the middle, accuracy), or an error code. */
export async function byHand(page: Page) {
  await page.addInitScript(() => {
    const w = window as unknown as { good?: PositionCallback; bad?: PositionErrorCallback };
    navigator.geolocation.watchPosition = (good, bad) => { w.good = good; w.bad = bad!; return 1; };
    navigator.geolocation.clearWatch = () => { delete w.good; delete w.bad; };
  });
  return {
    fix: (metres: number, accuracy = 10) => page.evaluate(([latitude, longitude, accuracy]) => (window as unknown as { good?: PositionCallback }).good?.({ coords: { latitude, longitude, accuracy }, timestamp: Date.now() } as GeolocationPosition), [NORTH(metres), LON, accuracy] as const),
    fail: (code: number) => page.evaluate(c => (window as unknown as { bad?: PositionErrorCallback }).bad?.({ code: c } as GeolocationPositionError), code),
  };
}
