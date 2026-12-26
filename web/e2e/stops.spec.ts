import AxeBuilder from '@axe-core/playwright';
import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import type { Board, Departure, Stop } from '../src/board.ts';
import { byHand, full, goBack, LAT, LON, NORTH, SOURCES, start, tapMiddle, type Look, type Setup } from './stub.ts';

const MIN = 60_000;
const stop = (id: string, name: string, metres: number, over: Partial<Stop> = {}): Stop => ({ id, name, letter: id.toUpperCase(), mode: 'Bus', lat: NORTH(metres), lon: LON, group: id, lines: ['159'], ...over });
const P = stop('p', 'Brixton Road', 0), Q = stop('q', 'Loughborough Road', -400), TUBE = stop('emb', 'Embankment', 1000, { letter: undefined, mode: 'Tube', lines: ['victoria'] });
/** Half a minute more than said, so that the minute does not change during the test. */
const leaves = (min: number, over: Partial<Departure> = {}): Departure =>
  ({ line: '159', destination: 'Marble Arch', mode: 'Bus', stopId: 'p', leavesAt: Date.now() + min * MIN + 30_000, asOf: Date.now() - 5000, maxAgeSec: 120, isLive: true, ...over });
const board = (at: Stop, departures: Departure[], notes: Board['notes'] = []): Board => ({ group: at.group, name: at.name, stops: [at], notes, departures });
const usual: Setup = { stops: [P, Q, TUBE], boards: () => [board(P, [leaves(2), leaves(9)]), board(Q, [leaves(12, { stopId: 'q', line: '88' })]), board(TUBE, [])] };

const at = (page: Page, name: string) => page.getByRole('region', { name, exact: true });
const rows = (page: Page, name = 'Stop') => at(page, name).locator('.departure');
const allow = (context: BrowserContext, metres: number, accuracy = 10) =>
  context.grantPermissions(['geolocation']).then(() => context.setGeolocation({ latitude: NORTH(metres), longitude: LON, accuracy }));
const nearMe = (page: Page) => page.getByRole('button', { name: 'Stops near me' });

test('tapping a stop shows what leaves, and with a position whether you can catch it', async ({ page, context }) => {
  await allow(context, 240); // 4 minutes on foot
  await start(page, usual);
  await tapMiddle(page);
  await expect(at(page, 'Stop').getByRole('heading')).toHaveText('PBrixton Road');
  await expect(rows(page)).toHaveCount(1);
  await expect(rows(page)).toContainText('2 min');
  await expect(rows(page)).toContainText('then 9 min');
  await expect(page.getByText(/Too late|Leave in/)).toHaveCount(0);
  await expect(at(page, 'Stop')).toContainText('Your position stays on this device');
  await at(page, 'Stop').getByRole('button', { name: 'Use my location' }).click();
  await expect(rows(page)).toContainText('Leave in 3 min');
  await expect(rows(page)).toContainText('4 min walk');
  await expect(rows(page)).not.toContainText('Too late');
  await rows(page).getByRole('button', { name: '1 missed' }).click();
  await expect(rows(page).locator('.later li')).toHaveText([/2 min\s*Too late/]);
  await expect(at(page, 'Stop')).toContainText(/Times predicted by TfL, updated \d+ s ago/);
});

test('a long list of later trains leaves the destination and the platform on one line each', async ({ page, context }) => {
  await allow(context, 100);
  const heathrow = (min: number, destination: string) => leaves(min, { line: 'piccadilly', mode: 'Tube', platform: 'Westbound - Platform 5', destination });
  await start(page, { ...usual, boards: () => [board(P, [heathrow(3, 'Heathrow Terminal 5'), heathrow(7, 'Rayners Lane'), heathrow(11, 'Heathrow Terminal 4')])] });
  await tapMiddle(page);
  await expect(rows(page)).toContainText('to Rayners Lane');
  const to = rows(page).locator('.to > span').last(), platform = rows(page).locator('.where-at');
  const lines = (of: typeof to) => of.evaluate(e => { const r = document.createRange(); r.selectNodeContents(e); return new Set([...r.getClientRects()].map(b => Math.round(b.top))).size; });
  await expect(to).toHaveText('Heathrow Terminal 5');
  await expect(platform).toHaveText('Westbound, platform 5');
  expect([await lines(to), await lines(platform)]).toEqual([1, 1]);
  await at(page, 'Stop').getByRole('button', { name: 'Use my location' }).click();
  await expect(platform).toContainText('min walk');
  expect(await lines(platform)).toBe(1);
});

/** The middle of what the page last told the server it looks at. */
const middle = (looks: Look[]) => { const { bbox: [w, s, e, n] } = looks.at(-1)!; return [(w + e) / 2, (s + n) / 2] as const; };

test('opened by its plain address it goes to where you are, and a stop has its verdict at once', async ({ page, context }) => {
  await allow(context, 3000);
  const { looks } = await start(page, { ...usual, linked: false });
  await expect.poll(() => Math.abs(middle(looks)[1] - NORTH(3000))).toBeLessThan(0.001);
  expect(looks.at(-1)!.zoom).toBeGreaterThan(15);
  expect(Math.abs(middle(looks)[1] - NORTH(3000))).toBeGreaterThan(0.00001); // to about there: the server is not told exactly
  await nearMe(page).click();
  await expect(at(page, 'Stops near you')).toContainText('Walking from your location.');
});

test('a link to a place stays there and does not ask where you are', async ({ page, context }) => {
  await allow(context, 3000);
  await page.addInitScript(() => { const w = window as unknown as { asks: number }; w.asks = 0; for (const f of ['watchPosition', 'getCurrentPosition'] as const) navigator.geolocation[f] = (() => ++w.asks) as never; });
  await start(page, usual);
  await tapMiddle(page);
  await expect(rows(page)).toHaveCount(1);
  expect(await page.evaluate(() => (window as unknown as { asks: number }).asks)).toBe(0);
});

test('a position that comes late does not take the map away from someone who has moved it, and one far from London is left alone', async ({ page }) => {
  const phone = await byHand(page);
  const { looks } = await start(page, { ...usual, linked: false });
  await phone.fix(200_000);
  await page.waitForTimeout(300);
  expect(Math.abs(middle(looks)[1] - LAT)).toBeLessThan(0.02);
  const box = (await page.locator('#map').boundingBox())!, [x, y] = [box.x + box.width / 2, box.y + box.height / 2];
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x - 60, y - 60, { steps: 4 });
  await page.mouse.up();
  await page.waitForTimeout(600);
  const before = middle(looks);
  await phone.fix(3000);
  await page.waitForTimeout(400);
  expect(middle(looks)).toEqual(before);
});

test('refused at the start, the map stays and says nothing about it', async ({ page }) => {
  const phone = await byHand(page);
  const { looks } = await start(page, { ...usual, linked: false });
  await phone.fail(1);
  expect(Math.abs(middle(looks)[1] - LAT)).toBeLessThan(0.02);
  await expect(page.getByRole('status').first()).toHaveText('');
  await expect(page.locator('body.placing')).toHaveCount(0);
});

test('near stops come sorted by walking time and open from the list', async ({ page, context }) => {
  await allow(context, -300);
  const { looks, asked } = await start(page, usual);
  await nearMe(page).click();
  const near = at(page, 'Stops near you');
  await expect(near.locator('.near-stop h3')).toHaveText([/Loughborough Road\s*2 min walk/, /Brixton Road\s*5 min walk/, /Embankment\s*25 min walk/]);
  await expect(near.locator('.near-stop').first()).toContainText('Leave in 8 min');
  await near.getByRole('button', { name: /Brixton Road/ }).click();
  await expect(at(page, 'Stop').getByRole('heading')).toHaveText('PBrixton Road');
  await at(page, 'Stop').getByRole('button', { name: 'Back to stops near you' }).click();
  await expect(near.locator('.near-stop')).toHaveCount(3);
  // Nothing sent has the position in it, nor in its middle.
  const mine = NORTH(-300);
  for (const url of asked) expect(url).not.toContain(mine.toFixed(4));
  for (const look of looks.slice(1)) expect(Math.abs((look.bbox[1] + look.bbox[3]) / 2 - mine)).toBeGreaterThan(0.00005);
});

test('refused: times stay, there are no verdicts, it says why, and a tap on the map sets the place', async ({ page }) => {
  await start(page, usual);
  await tapMiddle(page);
  await at(page, 'Stop').getByRole('button', { name: 'Use my location' }).click();
  await expect(at(page, 'Stop')).toContainText('Your location is blocked for this page. Tap the map where you are.');
  await expect(rows(page).first()).toContainText('2 min');
  await expect(page.getByText(/Too late|Leave in|Not sure/)).toHaveCount(0);
  await tapMiddle(page);
  await expect(at(page, 'Stop')).toContainText('Walking from the place you set on the map.');
  await expect(rows(page)).toContainText(/Leave in \d min|Go now/);
  await expect(at(page, 'Stop').getByRole('heading')).toHaveText('PBrixton Road');
});

test('a position known to 400 m gives no verdict until the map is tapped', async ({ page, context }) => {
  await allow(context, 0, 400);
  await start(page, usual);
  await tapMiddle(page);
  await at(page, 'Stop').getByRole('button', { name: 'Use my location' }).click();
  await expect(at(page, 'Stop')).toContainText('Your position is only known to about 400 m.');
  await expect(rows(page)).toHaveText([/Not sure/]);
  await tapMiddle(page);
  await expect(rows(page)).toContainText(/Leave in \d min|Go now/);
});

test('a bus that GPS sees at the stop is due, and once past it is gone', async ({ page }) => {
  const bus = { k: 'LTZ1', r: '159/outbound/0', how: 'gps' as const, at: Date.now() };
  const setup: Setup = { ...usual, vehicles: [{ ...bus, metres: 4985, p: 4985 }], boards: () => [board(P, [leaves(2, { vehicle: 'LTZ1', call: { route: bus.r, metres: 5000 } }), leaves(9)])] };
  const { socket } = await start(page, setup);
  await tapMiddle(page);
  await page.getByRole('button', { name: /Brixton Road/ }).click(); // the bus stands there too, so there is a choice
  await expect(rows(page).first()).toContainText('within 1 min');
  await expect(rows(page).first()).toContainText(/Last seen \d+ s ago, at the stop/);
  // Drawn past the stop, but measured before it: nobody knows, and it is not said to be coming.
  socket().send(full({ vehicles: [{ ...bus, metres: 5120, p: 4800, at: Date.now() }] }));
  await expect(rows(page).first()).toContainText('may have gone');
  await expect(rows(page)).not.toContainText('2 min');
  socket().send(full({ vehicles: [{ ...bus, metres: 5120, p: 5080, at: Date.now() }] }));
  await expect(rows(page)).not.toContainText('may have gone');
  await expect(rows(page)).toContainText('9 min');
});

test('back from the background nothing is sure until fresh times come', async ({ page, context }) => {
  await allow(context, 240);
  await page.addInitScript(() => { const real = Date.now; Date.now = () => real() + Number(document.documentElement?.dataset.late ?? 0); });
  let dead = false, answers = 0;
  await start(page, { ...usual, boards: () => { answers++; return dead ? 503 : [board(P, [leaves(9)])]; } });
  await tapMiddle(page);
  await at(page, 'Stop').getByRole('button', { name: 'Use my location' }).click();
  await expect(rows(page)).toContainText('Leave in 3 min');
  const show = (hidden: boolean) => page.evaluate(h => { Object.defineProperty(document, 'hidden', { value: h, configurable: true }); document.dispatchEvent(new Event('visibilitychange')); }, hidden);
  await show(true);
  dead = true;
  await page.evaluate(() => { document.documentElement.dataset.late = '90000'; });
  const before = answers;
  await show(false);
  await expect(rows(page)).toContainText('Not sure');
  await expect(rows(page)).toContainText('was ');
  await expect.poll(() => answers).toBeGreaterThan(before); // asked at once
  await expect(at(page, 'Stop')).toContainText('The times did not load. Trying again.');
  dead = false;
  await expect(rows(page)).toContainText(/Leave in \d min/, { timeout: 20_000 });
});

test('closed, terminus, dead feed and unknown stop each have their sentence', async ({ page }) => {
  const tube = { ...TUBE, lat: LAT };
  const setup: Setup = { stops: [], boards: () => [{ ...board(tube, [], [{ kind: 'LineClosed', mode: 'Tube', line: 'victoria' }]), group: 'emb' }], zoom: 14 };
  const { socket, looks } = await start(page, setup);
  await page.mouse.click(...(await above(page, 1000, 14)));
  await expect(at(page, 'Stop')).toContainText('Closed now: Victoria.');
  setup.boards = () => [board(tube, [], [{ kind: 'NoLiveDeparturesFromTerminus', mode: 'Tube', line: 'victoria' }])];
  await reopen(page, looks);
  await expect(at(page, 'Stop')).toContainText('Victoria ends here, and the live data does not say when the next one leaves.');
  setup.boards = () => [board(tube, [], [{ kind: 'NothingInLiveData' }])];
  socket().send(JSON.stringify({ type: 'sources', serverNow: Date.now(), sources: SOURCES.map(s => ({ ...s, state: 'down' })), closed: [] }));
  await reopen(page, looks);
  await expect(at(page, 'Stop')).toContainText('There is no live Tube data at the moment, so we can’t say what is coming.');
  await expect(at(page, 'Stop')).not.toContainText('Nothing is due');
  setup.boards = () => [];
  await reopen(page, looks);
  await expect(at(page, 'Stop')).toContainText('This stop is not in our list any more.');
});
/** The screen point so many metres north of the middle of the map. */
async function above(page: Page, metres: number, zoom: number): Promise<[number, number]> {
  const box = (await page.locator('#map').boundingBox())!, perPixel = (40_075_017 * Math.cos((LAT * Math.PI) / 180)) / (512 * 2 ** zoom);
  return [box.x + box.width / 2, box.y + box.height / 2 - metres / perPixel];
}
async function reopen(page: Page, looks: Look[]) {
  await page.keyboard.press('Escape');
  await expect(at(page, 'Stop')).toBeHidden();
  await goBack(page, looks, 14);
  await page.mouse.click(...(await above(page, 1000, 14)));
}

test('a stop that is gone after an import does not take the others with it', async ({ page, context }) => {
  await allow(context, -300);
  await start(page, { ...usual, boards: () => [board(P, [leaves(9)])] }); // it knows one of the three
  await nearMe(page).click();
  await expect(at(page, 'Stops near you').locator('.near-stop h3')).toHaveText([/Brixton Road/]);
});

test('search tells places with one name apart and opens the one chosen', async ({ page }) => {
  const found = [{ group: 'p', name: 'Station Road', letter: 'P', mode: 'Bus', lat: LAT, lon: LON, lines: ['159'] }, { group: 'q', name: 'Station Road', letter: 'Q', mode: 'Bus', lat: NORTH(-400), lon: LON, lines: ['88', '3'] }];
  await start(page, { ...usual, found });
  await nearMe(page).click();
  await page.getByRole('searchbox', { name: 'Find a stop or station' }).fill('station road');
  await expect(page.locator('.found button')).toHaveText([/P\s*Station Road\s*159/, /Q\s*Station Road\s*88, 3/]);
  await page.locator('.found button').nth(1).click();
  await expect(rows(page)).toContainText('88');
});

test('nothing found is said', async ({ page }) => {
  await start(page, usual);
  await nearMe(page).click();
  await page.getByRole('searchbox').fill('nowhere');
  await expect(page.getByText('No stop or station with that name in London.')).toBeVisible();
});

const BUSES = Array.from({ length: 14 }, (_, i) => String(i + 1));
/** Fourteen bus lines and two Tube platforms, each with five times, for someone 4 minutes away. */
const busy = (): Board => ({
  ...board(P, [
    ...BUSES.flatMap(l => [1, 5, 10, 15, 20].map(m => leaves(m + Number(l), { line: l }))),
    ...['Northbound', 'Southbound'].flatMap(way => [1, 3, 6, 9, 12].map(m => leaves(m, { line: 'victoria', mode: 'Tube', platform: `${way} - Platform 1`, stopId: 'emb', destination: 'Brixton' }))),
  ]), stops: [P, { ...TUBE, group: 'p', lat: LAT }],
});

test('a big station has one row a line, those you can catch first, and can show one kind', async ({ page, context }) => {
  await allow(context, 240);
  await start(page, { ...usual, boards: () => [busy()] });
  await tapMiddle(page);
  await at(page, 'Stop').getByRole('button', { name: 'Use my location' }).click();
  await expect(rows(page).first()).toContainText(/Go now|Leave in/);
  await expect(rows(page)).toHaveCount(12);
  await expect(rows(page).filter({ hasText: 'Too late' })).toHaveCount(0);
  await page.getByRole('button', { name: 'Show 4 more' }).click();
  await expect(at(page, 'Stop').getByRole('button', { name: 'Close' })).toBeInViewport({ ratio: 1 }); // however far down the list
  await expect(rows(page)).toHaveCount(16);
  await page.getByRole('button', { name: 'Tube', exact: true }).click();
  await expect(rows(page)).toHaveCount(2);
  await expect(rows(page).first()).toContainText('Northbound, platform 1');
  await expect(page.getByRole('button', { name: 'Tube', exact: true })).toBeFocused();
  await page.getByRole('button', { name: 'All', exact: true }).click();
  await expect(rows(page)).toHaveCount(16);
});

test('an opened line stays open when fresh times come', async ({ page }) => {
  let min = 9;
  await start(page, { ...usual, boards: () => [board(P, [leaves(min--), leaves(20), leaves(30), leaves(40)])] });
  await tapMiddle(page);
  const head = rows(page).getByRole('button');
  await expect(head).toHaveAttribute('aria-expanded', 'false');
  await head.click();
  await expect(rows(page).locator('.later li')).toHaveCount(3);
  await expect(head.locator('.due')).toHaveText('8 min', { timeout: 20_000 });
  await expect(rows(page).locator('.later li')).toHaveCount(3);
  await expect(head).toBeFocused();
});

test('with pretend vehicles it says there are no times', async ({ page }) => {
  await start(page, { ...usual, pretend: true, boards: () => 404 });
  await tapMiddle(page);
  await expect(at(page, 'Stop')).toContainText('There are no times while the vehicles are pretend.');
});

test('the keyboard opens a stop and keeps its place when the times change', async ({ page }) => {
  let min = 9;
  await start(page, { ...usual, boards: () => [board(P, [leaves(min--)])] });
  await page.locator('.maplibregl-canvas').focus();
  await page.keyboard.press('Enter');
  await expect(at(page, 'Stop')).toBeFocused();
  await at(page, 'Stop').getByRole('button', { name: 'Set it on the map' }).focus();
  await expect(rows(page)).toContainText('8 min', { timeout: 20_000 });
  await expect(at(page, 'Stop').getByRole('button', { name: 'Set it on the map' })).toBeFocused();
});

test('axe finds nothing serious in the panels, and nothing is wider than the screen', async ({ page, context }) => {
  await allow(context, 240);
  let boards = usual.boards!;
  const { looks } = await start(page, { ...usual, boards: () => boards() });
  const check = async () => {
    const { violations } = await new AxeBuilder({ page }).analyze();
    expect(violations.filter(v => v.impact === 'serious' || v.impact === 'critical').map(v => [v.id, v.nodes.map(n => n.target)])).toEqual([]);
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0);
    expect(await page.evaluate(() => { const p = document.querySelector('.panel')!; return p.scrollWidth - p.clientWidth; })).toBeLessThanOrEqual(0);
  };
  await nearMe(page).click();
  await expect(at(page, 'Stops near you').locator('.near-stop')).toHaveCount(3);
  await check();
  await at(page, 'Stops near you').getByRole('button', { name: /Brixton Road/ }).click();
  await expect(rows(page).first()).toContainText('1 missed');
  await rows(page).first().getByRole('button').click();
  await check();
  await page.keyboard.press('Escape');
  boards = () => [busy()];
  await goBack(page, looks, 15);
  await tapMiddle(page);
  await expect(rows(page)).toHaveCount(12);
  await check();
});

test('it can be put on the home screen', async ({ page, request }) => {
  await start(page);
  const address = await page.locator('link[rel=manifest]').getAttribute('href');
  const manifest = await (await request.get(address!)).json() as { name: string; display: string; icons: { src: string; sizes: string }[] };
  expect([manifest.name, manifest.display]).toEqual(['London transport, moving now', 'standalone']);
  expect(manifest.icons.map(i => i.sizes)).toEqual(expect.arrayContaining(['192x192', '512x512']));
  for (const icon of manifest.icons) expect((await request.get(icon.src)).headers()['content-type']).toBe('image/png');
});

const use = (page: Page) => at(page, 'Stop').getByRole('button', { name: 'Use my location' });

test('closing the panel before the first fix does not leave it finding for ever', async ({ page }) => {
  const phone = await byHand(page);
  await start(page, usual);
  await nearMe(page).click();
  await expect(at(page, 'Stops near you')).toContainText('Finding where you are');
  await expect(page.getByRole('button', { name: 'Set it on the map' })).toBeVisible();
  await page.keyboard.press('Escape');
  await nearMe(page).click();
  await phone.fix(-300);
  await expect(page.locator('.near-stop')).toHaveCount(3);
  await page.getByRole('button', { name: /Brixton Road/ }).click();
  await expect(rows(page).first()).toContainText(/Leave in \d min/); // the verdict is there without a new fix
});

test('a fix every moment neither stops the list from loading nor asks the server each time', async ({ page }) => {
  const phone = await byHand(page);
  const { asked } = await start(page, usual);
  await page.route('**/api/boards?*', async r => { await new Promise(done => setTimeout(done, 700)); await r.fallback(); });
  await nearMe(page).click();
  for (let i = 0; i < 12; i++) { await phone.fix(-300 + i); await page.waitForTimeout(200); }
  await expect(page.locator('.near-stop')).toHaveCount(3);
  expect(asked.filter(a => a.includes('boards')).length).toBeLessThanOrEqual(2);
});

test('the order of the stops asked for says nothing about the position', async ({ page }) => {
  const phone = await byHand(page);
  const { asked } = await start(page, usual);
  await nearMe(page).click();
  await phone.fix(-300);
  await expect(page.locator('.near-stop')).toHaveCount(3);
  expect(asked.filter(a => a.includes('boards')).map(a => new URL(a).searchParams.get('groups'))).toEqual(['emb,p,q']);
});

test('setting the place by hand is not undone by the next fix, and "Not now" stays', async ({ page }) => {
  const phone = await byHand(page), placing = page.locator('body.placing');
  await start(page, usual);
  await tapMiddle(page);
  await use(page).click();
  await phone.fix(240);
  await at(page, 'Stop').getByRole('button', { name: 'Set it on the map' }).click();
  await phone.fix(241);
  await expect(placing).toHaveCount(1);
  await at(page, 'Stop').getByRole('button', { name: 'Not now' }).click();
  await phone.fix(240, 500);
  await phone.fix(240, 500);
  await expect(at(page, 'Stop')).toContainText('only known to about 500 m');
  await expect(placing).toHaveCount(0);
});

test('after a refusal, a panel opened later does not take a tap on the map as your place', async ({ page }) => {
  await start(page, usual);
  await tapMiddle(page);
  await use(page).click();
  await expect(page.locator('body.placing')).toHaveCount(1);
  await page.keyboard.press('Escape');
  await page.locator('.maplibregl-canvas').focus();
  await page.keyboard.press('Enter');
  await expect(rows(page).first()).toBeVisible();
  await expect(page.locator('body.placing')).toHaveCount(0);
  await expect(at(page, 'Stop').getByRole('button', { name: 'Set it on the map' })).toBeVisible();
});

test('a dead feed is named also where another kind has times, and passed times are not a quiet stop', async ({ page, context }) => {
  await allow(context, 0);
  const mixed: Board = { ...board(P, [leaves(9)]), stops: [P, { ...TUBE, group: 'p', lat: LAT }] };
  let dead = false;
  const sources: Setup['sources'] = SOURCES.map(s => (s.name === 'Tube' ? { ...s, state: 'down' } : s));
  const setup: Setup = { stops: [P], sources, boards: () => (dead ? 503 : [mixed]) };
  const { socket } = await start(page, setup);
  await nearMe(page).click();
  const near = at(page, 'Stops near you');
  await expect(near.locator('.near-stop')).toContainText('no live Tube data');
  await expect(near.locator('.departure')).toHaveCount(1);
  dead = true;
  setup.later = 30 * MIN; // half an hour passes
  socket().send(JSON.stringify({ type: 'sources', serverNow: Date.now() + setup.later, sources, closed: [] }));
  await expect(near.locator('.departure')).toHaveCount(0);
  await expect(near).toContainText('No times have come for 30 min.');
  await expect(near).not.toContainText(/Nothing (is due|listed|more)/);
});

test('the focus stays on a button whose words change', async ({ page }) => {
  await start(page, { ...usual, boards: () => [board(P, BUSES.map(l => leaves(9, { line: l })))] });
  await tapMiddle(page);
  for (const [name, then] of [['Show 2 more', 'Show fewer'], ['Set it on the map', 'Not now']] as const) {
    await at(page, 'Stop').getByRole('button', { name }).focus();
    await page.keyboard.press('Enter');
    await expect(at(page, 'Stop').getByRole('button', { name: then })).toBeFocused();
  }
});

test('a search that fails says so and tries again', async ({ page }) => {
  await start(page, { ...usual, found: [{ ...P, lines: ['159'] }] });
  let dead = true;
  await page.route('**/api/search?*', r => (dead ? r.fulfill({ status: 503 }) : r.fallback()));
  await nearMe(page).click();
  await page.getByRole('searchbox').fill('brixton');
  await expect(page.getByText('The search did not load. Trying again.')).toBeVisible();
  dead = false;
  await expect(page.locator('.found button')).toHaveCount(1);
});

const centreOnMe = (page: Page) => page.getByRole('button', { name: 'Centre the map on me' });
/** Where the middle of the map really is, which only the browser knows. */
const mapMiddle = (page: Page) => page.evaluate(() => (JSON.parse(sessionStorage.getItem('last place') ?? '{"center":[0,0]}') as { center: [number, number] }).center);
const notices = (page: Page) => page.getByRole('status');

test('the button in the corner puts the person exactly in the middle, again after the map was moved, and the server is told only about where', async ({ page, context }) => {
  await allow(context, 3000);
  const { looks } = await start(page, usual);
  for (let i = 0; i < 2; i++) {
    await centreOnMe(page).click();
    await expect.poll(async () => Math.abs((await mapMiddle(page))[1] - NORTH(3000))).toBeLessThan(0.000005);
    await expect.poll(() => Math.abs(middle(looks)[1] - NORTH(3000))).toBeLessThan(0.001);
    for (const edge of [1, 3] as const) expect(looks.at(-1)!.bbox[edge] * 1000).toBeCloseTo(Math.round(looks.at(-1)!.bbox[edge] * 1000), 5);
    await expect(notices(page)).toHaveText('');
    const box = (await page.locator('#map').boundingBox())!;
    await page.mouse.move(box.x + box.width / 2, box.y + 300);
    await page.mouse.down();
    await page.mouse.move(box.x + box.width / 2, box.y + 500, { steps: 5 });
    await page.mouse.up();
    await expect.poll(async () => Math.abs((await mapMiddle(page))[1] - NORTH(3000))).toBeGreaterThan(0.0005);
  }
});

test('the button says when it is still looking, and why it cannot', async ({ page }) => {
  const phone = await byHand(page);
  await start(page, usual);
  await centreOnMe(page).click();
  await expect(notices(page)).toHaveText('Finding where you are…');
  await phone.fail(1);
  await expect(notices(page)).toHaveText('Your location is blocked for this page.');
  await centreOnMe(page).click();
  await phone.fix(400_000);
  await expect(notices(page)).toHaveText('You are outside London, where this map ends.');
  expect((await mapMiddle(page))[1]).toBeLessThan(LAT + 0.001);
});

test('a map moved while the phone is still looking is left where it is', async ({ page }) => {
  const phone = await byHand(page);
  await start(page, usual);
  await centreOnMe(page).click();
  const box = (await page.locator('#map').boundingBox())!;
  await page.mouse.move(box.x + box.width / 2, box.y + 300);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width / 2, box.y + 400, { steps: 5 });
  await page.mouse.up();
  await expect(notices(page)).toHaveText('');
  await phone.fix(3000);
  await page.waitForTimeout(300);
  expect(Math.abs((await mapMiddle(page))[1] - LAT)).toBeLessThan(0.01);
});

test('the button stands in the bottom right corner and covers no other', async ({ page }) => {
  await start(page, usual);
  const mine = (await centreOnMe(page).boundingBox())!, map = (await page.locator('#map').boundingBox())!;
  expect(map.x + map.width - (mine.x + mine.width)).toBeLessThan(20);
  expect(map.y + map.height - (mine.y + mine.height)).toBeLessThan(150);
  expect(Math.min(mine.width, mine.height)).toBeGreaterThanOrEqual(44);
  for (const name of ['Stops near me', 'Where to?', 'About this map', 'Zoom in', 'Zoom out']) {
    const button = page.getByRole('button', { name }), other = await button.isVisible() ? await button.boundingBox() : null;
    if (other) expect(other.x + other.width <= mine.x || other.x >= mine.x + mine.width || other.y + other.height <= mine.y || other.y >= mine.y + mine.height, name).toBe(true);
  }
});

for (const [what, setup, part] of [['the times', { ...usual, boards: () => 500 }, 'boards'], ['the stops', usual, '/api/stops']] as const)
  test(`when ${what} fail, the server is not asked again at every fix`, async ({ page }) => {
    const phone = await byHand(page);
    const { asked } = await start(page, setup);
    let stopsAsked = 0;
    if (part === '/api/stops') await page.route('**/api/stops?*', r => { stopsAsked++; return r.fulfill({ status: 500 }); });
    await nearMe(page).click();
    for (let i = 0; i < 12; i++) { await phone.fix(-300 + i); await page.waitForTimeout(200); }
    await expect(at(page, 'Stops near you')).toContainText('did not load');
    expect(part === '/api/stops' ? stopsAsked : asked.filter(a => a.includes(part)).length).toBeLessThanOrEqual(1);
  });
