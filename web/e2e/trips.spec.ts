import AxeBuilder from '@axe-core/playwright';
import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import type { Stop } from '../src/board.ts';
import type { Trip, Trips } from '../src/trips.ts';
import { byHand, LAT, LON, NORTH, start, tapMiddle, type Setup } from './stub.ts';

const MIN = 60_000;
const stop = (id: string, name: string, metres: number, over: Partial<Stop> = {}): Stop => ({ id, name, letter: id.toUpperCase(), mode: 'Bus', lat: NORTH(metres), lon: LON, group: id, lines: ['159'], ...over });
const P = stop('p', 'Brixton Road', 0), Q = stop('q', 'Loughborough Road', -400), ARCH = stop('arch', 'Marble Arch', 6000), NEAR = stop('n', 'Park Lane', 5700);
const trip = (leaves: number, arrives: number, over: Partial<Trip> = {}): Trip => ({
  vehicle: 'BUS1', line: '159', destination: 'Marble Arch', mode: 'Bus', stopId: 'p', leavesAt: Date.now() + leaves * MIN + 30_000, asOf: Date.now() - 5000, maxAgeSec: 120, isLive: true,
  alightId: 'arch', arrivesAt: Date.now() + arrives * MIN, walkMin: 0, about: false, ...over,
});
const answer = (trips: Trip[], over: Partial<Trips> = {}): Trips => ({
  serverNow: Date.now(), marginMin: 2, to: { group: 'arch', name: 'Marble Arch', stops: [ARCH] }, stops: [P, Q, ARCH, NEAR], lines: [{ line: '159', mode: 'Bus', state: 'Followed' }], trips, ...over,
});
const found = [{ group: 'arch', name: 'Marble Arch', mode: 'Bus', lat: ARCH.lat, lon: LON, lines: ['159'] }];
const usual: Setup = { stops: [P, Q], found, vehicles: [{ k: 'BUS1', r: '159/outbound/0', metres: 4000 }], trips: () => answer([trip(9, 20), trip(20, 32, { vehicle: 'BUS2', alightId: 'n', walkMin: 4, about: true })]) };

const panel = (page: Page, name = 'Where to?') => page.getByRole('region', { name, exact: true });
const rows = (page: Page) => panel(page, 'Trips').locator('.trip');
const allow = (context: BrowserContext, metres: number, accuracy = 10) =>
  context.grantPermissions(['geolocation']).then(() => context.setGeolocation({ latitude: NORTH(metres), longitude: LON, accuracy }));
const whereTo = (page: Page) => page.getByRole('button', { name: 'Where to?' });
async function go(page: Page) {
  await whereTo(page).click();
  await panel(page).getByRole('searchbox').fill('marble');
  await panel(page).getByRole('button', { name: /Marble Arch/ }).click();
}
async function goFromHere(page: Page) {
  await go(page);
  await panel(page, 'Trips').getByRole('button', { name: 'Use my location' }).click();
}
const clock = (inMin: number) => new Intl.DateTimeFormat('en-GB', { timeZone: 'Europe/London', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(Date.now() + inMin * MIN);

test('a name leads to trips that say when to leave and when you are there', async ({ page, context }) => {
  await allow(context, 240); // 4 minutes on foot from P
  await start(page, usual);
  await goFromHere(page);
  await expect(panel(page, 'Trips').getByRole('heading')).toHaveText('Marble Arch');
  await expect(rows(page)).toHaveCount(2);
  const first = rows(page).first();
  for (const text of ['Leave in 3 min', '159', 'to Marble Arch', 'from Brixton Road, stop P', '4 min walk']) await expect(first).toContainText(text);
  await expect(first).toContainText(/there \d\d:\d\d/);
  await expect(rows(page).nth(1)).toContainText(/there about \d\d:\d\d/);
  await expect(rows(page).nth(1)).toContainText('get off at Park Lane, 4 min walk');
  await expect(first).not.toContainText('get off');
  await expect(first).not.toContainText('spare');
});

test('an arrive-by time gives the minutes to spare', async ({ page, context }) => {
  await allow(context, 240);
  await start(page, usual);
  await goFromHere(page);
  await expect(rows(page)).toHaveCount(2);
  await panel(page, 'Trips').getByLabel('Arrive by').fill(clock(31));
  await expect(rows(page).first()).toContainText(/\b(9|10) min spare/);
  await expect(rows(page).nth(1)).toContainText(/about [56] min late/);
  await panel(page, 'Trips').getByRole('button', { name: 'Any time' }).click();
  await expect(rows(page).first()).not.toContainText('spare');
  await expect(panel(page, 'Trips').getByLabel('Arrive by')).toHaveValue('');
});

test('a destination can be chosen on the map, or from its own panel', async ({ page }) => {
  const { asked } = await start(page, { ...usual, boards: () => [{ group: 'p', name: 'Brixton Road', stops: [P], notes: [], departures: [] }] });
  await whereTo(page).click();
  await panel(page).getByRole('button', { name: 'Choose it on the map' }).click();
  await tapMiddle(page);
  await expect(panel(page, 'Trips').getByRole('heading')).toHaveText('Brixton Road');
  await panel(page, 'Trips').getByRole('button', { name: 'Close' }).click();
  await tapMiddle(page);
  await panel(page, 'Stop').getByRole('button', { name: 'Go here' }).click();
  await expect(panel(page, 'Trips').getByRole('heading')).toHaveText('Brixton Road');
  expect(asked.filter(a => a.includes('/api/trips'))).toEqual([]); // nobody has said where they are
  await expect(panel(page, 'Trips')).toContainText('Say where you are');
});

test('a tap where no stop is near asks for another', async ({ page }) => {
  await start(page, { ...usual, stops: [] });
  await whereTo(page).click();
  await panel(page).getByRole('button', { name: 'Choose it on the map' }).click();
  await tapMiddle(page);
  await expect(panel(page)).toContainText('There is no stop near there. Tap somewhere else.');
});

test('walking all the way is offered when it is not far', async ({ page, context }) => {
  await allow(context, 0);
  const near = { ...ARCH, lat: NORTH(860) };
  await start(page, { ...usual, trips: () => answer([], { to: { group: 'arch', name: 'Marble Arch', stops: [near] } }) });
  await goFromHere(page);
  await expect(panel(page, 'Trips')).toContainText('Walking all the way: 14 min');
});

test('without a trip it says why, and never that you cannot get there', async ({ page, context }) => {
  await allow(context, 0);
  await start(page, { ...usual, trips: () => answer([], { lines: [] }) });
  await goFromHere(page);
  await expect(panel(page, 'Trips')).toContainText('No direct trip from the stops within 15 minutes’ walk.');
  await expect(panel(page, 'Trips')).not.toContainText(/can.t get there/i);
});

test('with a rough position the trips show and are not sure', async ({ page, context }) => {
  await allow(context, 0, 400);
  await start(page, usual);
  await goFromHere(page);
  await expect(rows(page)).toHaveCount(2);
  await expect(rows(page).first()).toContainText('Not sure');
  await expect(panel(page, 'Trips')).toContainText('only known to about 400 m');
});

test('a chosen trip lights its vehicle, and closing lets it go', async ({ page, context }) => {
  await allow(context, 240);
  const { looks } = await start(page, usual);
  await goFromHere(page);
  await rows(page).first().getByRole('button').click();
  await expect(rows(page).first().getByRole('button')).toHaveAttribute('aria-pressed', 'true');
  await expect.poll(() => looks.at(-1)!.chosen).toBe('BUS1');
  // Both the bus, a kilometre to the west, and the stop are in sight.
  await expect.poll(() => { const [west, south, east, north] = looks.at(-1)!.bbox; return west < LON - 1000 / 69_200 && east > LON && south < LAT && north > LAT; }).toBe(true);
  await expect(rows(page)).toHaveCount(2); // the list is still there
  await panel(page, 'Trips').getByRole('button', { name: 'Close' }).click();
  await expect.poll(() => looks.at(-1)!.chosen).toBeUndefined();
});

test('a chosen vehicle that leaves the live data is said to have gone', async ({ page, context }) => {
  await allow(context, 240);
  let gone = false;
  const { looks } = await start(page, { ...usual, trips: () => answer(gone ? [trip(20, 32, { vehicle: 'BUS2' })] : [trip(9, 20), trip(20, 32, { vehicle: 'BUS2' })]) });
  await goFromHere(page);
  await rows(page).first().getByRole('button').click();
  await expect.poll(() => looks.at(-1)!.chosen).toBe('BUS1');
  gone = true;
  await expect(panel(page, 'Trips')).toContainText('The 159 you chose is not in the live data any more, or you can’t catch it now.', { timeout: 20_000 });
  await expect(rows(page)).toHaveCount(1);
  await expect.poll(() => looks.at(-1)!.chosen).toBeUndefined();
});

test('the server is asked by stops in an order that says nothing, the same from anywhere in a square', async ({ browser }) => {
  const seen: string[] = [];
  for (const metres of [0, 20]) {
    const context = await browser.newContext({ baseURL: 'http://127.0.0.1:4179' }), page = await context.newPage();
    await allow(context, metres);
    const many = Array.from({ length: 70 }, (_, i) => stop(`s${String(i * 37 % 70).padStart(2, '0')}`, `Stop ${i}`, i * 9));
    const { asked } = await start(page, { ...usual, stops: [...many, ARCH] });
    await goFromHere(page);
    await expect(rows(page).first()).toBeVisible();
    const url = new URL(asked.find(a => a.includes('/api/trips'))!), from = url.searchParams.get('from')!.split(',');
    expect(url.searchParams.get('to')).toBe('arch');
    expect(from).toHaveLength(60);
    expect(from).toEqual([...from].sort());
    seen.push(from.join());
    await context.close();
  }
  expect(seen[0]).toBe(seen[1]);
});

test('the platform is named, and a time that is only the timetable says so', async ({ page, context }) => {
  await allow(context, 240);
  await start(page, { ...usual, trips: () => answer([trip(9, 20, { platform: 'Northbound - Platform 3', isLive: false })]) });
  await goFromHere(page);
  await expect(rows(page).first()).toContainText('from Brixton Road, Northbound, platform 3');
  await expect(rows(page).first()).toContainText('scheduled');
});

test('a chosen trip stays chosen when it is better to get off, or on, somewhere else', async ({ page, context }) => {
  await allow(context, -200);
  let later = false;
  const { looks, asked } = await start(page, { ...usual, trips: () => answer([later ? trip(9, 20, { stopId: 'q', alightId: 'n', walkMin: 1 }) : trip(9, 20)]) });
  await goFromHere(page);
  await rows(page).first().getByRole('button').click();
  await expect.poll(() => looks.at(-1)!.chosen).toBe('BUS1');
  later = true;
  const before = asked.length;
  await expect(rows(page).first()).toContainText('get off at Park Lane', { timeout: 20_000 });
  expect(asked.length).toBeGreaterThan(before);
  await expect(rows(page).first().getByRole('button')).toHaveAttribute('aria-pressed', 'true');
  await expect(panel(page, 'Trips')).not.toContainText('any more');
  expect(looks.at(-1)!.chosen).toBe('BUS1');
});

test('an arrive-by time from yesterday means today', async ({ page, context }) => {
  await allow(context, 240);
  await page.addInitScript(() => { const real = Date.now; Date.now = () => real() + Number(document.documentElement?.dataset.late ?? 0); });
  await start(page, usual);
  await goFromHere(page);
  await panel(page, 'Trips').getByLabel('Arrive by').fill(clock(31));
  await panel(page, 'Trips').getByRole('button', { name: 'Close' }).click();
  await page.evaluate(() => { document.documentElement.dataset.late = String(86_400_000); });
  await go(page);
  await expect(panel(page, 'Trips').getByLabel('Arrive by')).toHaveValue(/\d\d:\d\d/);
  await page.waitForTimeout(1200);
  await expect(panel(page, 'Trips')).not.toContainText('has passed');
});

test('at the destination already, it says how far the walk is', async ({ page, context }) => {
  await allow(context, 0);
  await start(page, { ...usual, stops: [{ ...ARCH, lat: NORTH(300) }] });
  await goFromHere(page);
  await expect(panel(page, 'Trips')).toContainText('Walking all the way: 5 min.');
  await expect(panel(page, 'Trips')).not.toContainText('no London stops');
});

test('with many trips five show first', async ({ page, context }) => {
  await allow(context, 240);
  await start(page, { ...usual, trips: () => answer(Array.from({ length: 8 }, (_, i) => trip(9 + i, 20 + i, { vehicle: `B${i}` }))) });
  await goFromHere(page);
  await expect(rows(page)).toHaveCount(5);
  await panel(page, 'Trips').getByRole('button', { name: 'Show 3 more' }).click();
  await expect(rows(page)).toHaveCount(8);
});

test('another destination, and the other panels, still work after a trip', async ({ page, context }) => {
  await allow(context, 240);
  await start(page, { ...usual, vehicles: [{ k: 'BUS1', r: '159/outbound/0', metres: 5000 }], stops: [] });
  await go(page);
  await panel(page, 'Trips').getByRole('button', { name: 'Change destination' }).click();
  await expect(panel(page).getByRole('searchbox')).toBeFocused();
  await panel(page).getByRole('button', { name: 'Close' }).click();
  await tapMiddle(page);
  await expect(panel(page, 'Vehicle')).toContainText('Lambeth North');
});

test('with pretend vehicles it says there are no times', async ({ page, context }) => {
  await allow(context, 240);
  await start(page, { ...usual, pretend: true, trips: () => 404 });
  await goFromHere(page);
  await expect(panel(page, 'Trips')).toContainText('There are no times while the vehicles are pretend.');
});

test('the keyboard alone finds and chooses a trip, and keeps its place', async ({ page, context }) => {
  await allow(context, 240);
  await start(page, usual);
  await whereTo(page).focus();
  await page.keyboard.press('Enter');
  await expect(panel(page).getByRole('searchbox')).toBeFocused();
  await page.keyboard.type('marble');
  await expect(panel(page).getByRole('button', { name: /Marble Arch/ })).toBeVisible();
  await panel(page).getByRole('button', { name: /Marble Arch/ }).press('Enter');
  await panel(page, 'Trips').getByRole('button', { name: 'Use my location' }).press('Enter');
  const first = rows(page).first().getByRole('button');
  await first.press('Enter');
  await expect(first).toHaveAttribute('aria-pressed', 'true');
  await page.waitForTimeout(1500); // it has been drawn again
  await expect(first).toBeFocused();
});

test('axe finds nothing serious, and nothing is wider than the screen', async ({ page, context }) => {
  await allow(context, 240);
  await start(page, usual);
  const check = async () => {
    const { violations } = await new AxeBuilder({ page }).analyze();
    expect(violations.filter(v => v.impact === 'serious' || v.impact === 'critical').map(v => [v.id, v.nodes.map(n => n.target)])).toEqual([]);
    expect(await page.evaluate(() => { const p = document.querySelector('.panel')!; return Math.max(p.scrollWidth - p.clientWidth, document.documentElement.scrollWidth - innerWidth); })).toBeLessThanOrEqual(0);
  };
  await check();
  await whereTo(page).click();
  await check();
  await panel(page).getByRole('searchbox').fill('marble');
  await panel(page).getByRole('button', { name: /Marble Arch/ }).click();
  await panel(page, 'Trips').getByRole('button', { name: 'Use my location' }).click();
  await panel(page, 'Trips').getByLabel('Arrive by').fill(clock(31));
  await rows(page).first().getByRole('button').click();
  await check();
});

for (const [status, says] of [[404, 'not in our list any more'], [500, 'The trips did not load']] as const)
  test(`an answer of ${status} is not asked for again at every fix`, async ({ page }) => {
    const phone = await byHand(page);
    const { asked } = await start(page, { ...usual, trips: () => status });
    await goFromHere(page);
    for (let i = 0; i < 12; i++) { await phone.fix(240 + i); await page.waitForTimeout(200); }
    await expect(panel(page, 'Trips')).toContainText(says);
    expect(asked.filter(a => a.includes('/api/trips')).length).toBeLessThanOrEqual(1);
  });
