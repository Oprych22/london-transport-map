import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import type { Stop } from '../src/board.ts';
import type { Home } from '../src/homeStrip.ts';
import type { Trips } from '../src/trips.ts';

const MIN = 60_000, HOME = { lat: 51.4567, lon: 0.0123 };
const stop = (id: string, metres: number): Stop => ({ id, name: id, mode: 'Bus', lat: HOME.lat + metres / 111_195, lon: HOME.lon, group: id });
const NEAR = stop('near', 0), FAR = stop('far', 6000);
const place = (label: string, group = 'far') => ({ group, label, name: 'Bank', lat: FAR.lat, lon: FAR.lon });

/** The strip in a frame, as on the board. What it says to the board is kept in `heard`. now: the server's time. */
async function board(page: Page, setup: { places?: Home['places']; status?: () => number; trips?: () => number; now?: () => number; query?: string } = {}) {
  const now = setup.now ?? Date.now;
  await page.route('**/api/home', r => {
    const status = setup.status?.() ?? 200;
    return status !== 200 ? r.fulfill({ status }) : r.fulfill({ json: { serverNow: now(), home: HOME, places: setup.places ?? [place('Work'), place('School', 'gone')], sources: [{ name: 'Bus', state: 'ok', count: 1 }] } satisfies Home });
  });
  await page.route('**/api/stops?*', r => r.fulfill({ json: { stops: [NEAR], more: false } }));
  await page.route('**/api/trips?*', r => {
    const status = setup.trips?.() ?? 200;
    if (r.request().url().endsWith('to=gone')) return r.fulfill({ status: 404 });
    if (status !== 200) return r.fulfill({ status });
    return r.fulfill({ json: {
      serverNow: now(), marginMin: 2, to: { group: 'far', name: 'Bank', stops: [FAR] }, stops: [NEAR, FAR], lines: [{ line: '9', mode: 'Bus', state: 'Followed' }],
      trips: [{ vehicle: 'v', line: '9', mode: 'Bus', stopId: 'near', leavesAt: now() + 9 * MIN + 30_000, asOf: now(), maxAgeSec: 120, isLive: true, alightId: 'far', arrivesAt: now() + 30 * MIN, walkMin: 0, about: false }],
    } satisfies Trips });
  });
  await page.route('**/board', r => r.fulfill({ contentType: 'text/html', body: `<!doctype html><meta name="viewport" content="width=device-width"><body style="margin:0"><script>heard = []; onmessage = e => heard.push(e.data)</script><iframe src="/home.html${setup.query ?? ''}" style="border:0;width:100%;height:60px"></iframe>` }));
  await page.goto('/board');
  return { strip: page.frameLocator('iframe'), heard: () => page.evaluate(() => (window as unknown as { heard: { strip: string; height?: number }[] }).heard) };
}

test('says when to leave, and tells the board its height and nothing about home', async ({ page }) => {
  const { strip, heard } = await board(page);
  await expect(strip.locator('li')).toHaveText([/^Work Leave in 7 min, there \d\d:\d\d$/, 'School This stop is not in our list any more']);
  const height = await strip.locator('main').evaluate(e => Math.ceil(e.getBoundingClientRect().height));
  await expect.poll(async () => (await heard()).at(-1)).toEqual({ strip: 'shown', height });
  expect(JSON.stringify(await heard())).not.toMatch(/Work|51\.4|0\.01/);
});

test('without places the board is told so; when the server has trouble it hears nothing', async ({ page }) => {
  let status = 503;
  await page.clock.install();
  const { strip, heard } = await board(page, { status: () => status });
  await expect(strip.locator('#note')).toHaveText('Train and bus times are not answering.');
  expect(await heard()).toEqual([]);
  status = 404;
  await page.clock.runFor(16_000);
  await expect.poll(heard).toEqual([{ strip: 'none' }]);
  status = 200;
  await page.clock.runFor(16_000);
  await expect(strip.locator('li').first()).toContainText('Leave in 7 min');
  await expect(strip.locator('#note')).toBeHidden();
});

test('after a sleep the old times are gone until new ones come', async ({ page }) => {
  let trips = 200;
  await page.clock.install();
  const start = Date.now(), { strip } = await board(page, { places: [place('Work')], trips: () => trips });
  await expect(strip.locator('li')).toContainText('Leave in 7 min');
  trips = 500;
  await page.clock.fastForward(5 * MIN); // the timers stood still
  await expect(strip.locator('li')).toHaveText('Work The times did not load. Trying again.');
  trips = 200;
  await page.clock.runFor(16_000);
  await expect(strip.locator('li')).toContainText('Leave in');
  expect(Date.now()).toBeGreaterThan(start);
});

test('dark when the board is, from the start or later', async ({ page }) => {
  const { strip } = await board(page, { query: '?theme=dark' });
  const ground = () => strip.locator('body').evaluate(e => getComputedStyle(e).backgroundColor);
  await expect.poll(ground).toBe('rgb(26, 30, 38)');
  await page.evaluate(() => document.querySelector('iframe')!.contentWindow!.postMessage({ theme: 'light' }, '*'));
  await expect.poll(ground).toBe('rgb(255, 255, 255)');
});

for (const theme of ['light', 'dark']) test(`six long names fit, and it reads well: ${theme}`, async ({ page }) => {
  const { strip } = await board(page, { query: `?theme=${theme}`, places: Array.from({ length: 6 }, (_, i) => place(`${i}${'Wolfeschlegelsteinhausenberger'.slice(1)}`)) });
  await expect(strip.locator('li')).toHaveCount(6);
  expect(await strip.locator('html').evaluate(e => e.scrollWidth - e.clientWidth)).toBe(0);
  expect((await new AxeBuilder({ page }).include('iframe').analyze()).violations.filter(v => v.id !== 'frame-title')).toEqual([]);
});

test('an answer asked for before a sleep is not used after it', async ({ page }) => {
  await page.clock.install();
  const { strip } = await board(page, { places: [place('Work')] });
  await expect(strip.locator('li')).toContainText('Leave in');
  let held: (() => Promise<void>) | undefined, asked = 0;
  const asleepAt = await page.evaluate(() => Date.now());
  await page.route('**/api/trips?*', async r => {
    if (++asked > 1) return r.fulfill({ status: 500 });
    held = () => r.fulfill({ json: {
      serverNow: asleepAt, marginMin: 2, to: { group: 'far', name: 'Bank', stops: [FAR] }, stops: [NEAR, FAR], lines: [{ line: '9', mode: 'Bus', state: 'Followed' }],
      trips: [{ vehicle: 'v', line: '9', mode: 'Bus', stopId: 'near', leavesAt: asleepAt + 9 * MIN + 30_000, asOf: asleepAt, maxAgeSec: 120, isLive: true, alightId: 'far', arrivesAt: asleepAt + 30 * MIN, walkMin: 0, about: false }],
    } satisfies Trips });
  });
  await page.clock.runFor(16_000);
  await expect.poll(() => !!held).toBe(true);
  await page.clock.fastForward(2 * 60 * MIN);
  await page.clock.runFor(1100);
  await expect(strip.locator('li')).not.toContainText('Leave in');
  await held!();
  await page.clock.runFor(1100);
  await page.waitForTimeout(300);
  await expect(strip.locator('li')).not.toContainText('Leave in');
  await expect.poll(() => asked).toBeGreaterThan(1);
});

test('a strip left on all day loads itself again, for a new version and new stops', async ({ page }) => {
  let loads = 0;
  page.on('request', r => { if (r.url().includes('/home.html')) loads++; });
  await page.clock.install();
  const { strip } = await board(page);
  await expect(strip.locator('li')).toHaveCount(2);
  await page.clock.fastForward(5 * 60 * MIN);
  await page.clock.runFor(1100);
  expect(loads).toBe(1);
  await page.clock.fastForward(61 * MIN);
  await page.clock.runFor(1100);
  await expect.poll(() => loads).toBe(2);
  await expect(strip.locator('li')).toHaveCount(2);
});
