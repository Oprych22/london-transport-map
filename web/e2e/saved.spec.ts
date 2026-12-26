import AxeBuilder from '@axe-core/playwright';
import { expect, test, type BrowserContext, type Page, type TestInfo } from '@playwright/test';
import type { Stop } from '../src/board.ts';
import type { Trip, Trips } from '../src/trips.ts';
import { LON, NORTH, start, tapMiddle, type Setup } from './stub.ts';

const MIN = 60_000;
const stop = (id: string, name: string, metres: number): Stop => ({ id, name, letter: id.toUpperCase(), mode: 'Bus', lat: NORTH(metres), lon: LON, group: id, lines: ['159'] });
const P = stop('p', 'Brixton Road', 0), ARCH = stop('arch', 'Marble Arch', 6000);
const trip = (leaves: number, arrives: number): Trip => ({
  vehicle: 'BUS1', line: '159', destination: 'Marble Arch', mode: 'Bus', stopId: 'p', leavesAt: Date.now() + leaves * MIN + 30_000, asOf: Date.now() - 5000, maxAgeSec: 120, isLive: true,
  alightId: 'arch', arrivesAt: Date.now() + arrives * MIN, walkMin: 0, about: false,
});
const answer = (trips: Trip[]): Trips => ({ serverNow: Date.now(), marginMin: 2, to: { group: 'arch', name: 'Marble Arch', stops: [ARCH] }, stops: [P, ARCH], lines: [{ line: '159', mode: 'Bus', state: 'Followed' }], trips });
const usual: Setup = {
  stops: [P, stop('q', 'Loughborough Road', -400)], found: [{ group: 'arch', name: 'Marble Arch', mode: 'Bus', lat: ARCH.lat, lon: LON, lines: ['159'] }],
  trips: () => answer([trip(9, 20)]), boards: () => [{ group: 'p', name: 'Brixton Road', stops: [P], notes: [], departures: [] }],
};
const kept = (...places: [string, string, string][]) => places.map(([group, name, label]) => ({ group, name, label, lat: NORTH(6000), lon: LON }));
const THREE = kept(['arch', 'Marble Arch', 'Home'], ['kx', 'King’s Cross St. Pancras Underground Station', 'Work'], ['sch', 'Loughborough Junction', 'Loughborough Junction']);

const panel = (page: Page, name = 'Where to?') => page.getByRole('region', { name, exact: true });
const places = (page: Page) => panel(page).locator('.saved li');
const whereTo = (page: Page) => page.getByRole('button', { name: 'Where to?' }).click();
const allow = (context: BrowserContext) => context.grantPermissions(['geolocation']).then(() => context.setGeolocation({ latitude: NORTH(240), longitude: LON, accuracy: 10 }));
const having = (page: Page, list: object[]) => page.addInitScript(l => { if (!localStorage.getItem('saved-places')) localStorage.setItem('saved-places', l); }, JSON.stringify(list));
const names = (page: Page) => places(page).locator('.stop-name').allTextContents();
/** Opened by its plain address, so the page finds the person by itself, as on their phone. */
const located: Setup = { ...usual, linked: false };

test('a place saved from its trips is there after a reload, with when to leave, and opens its trips', async ({ page, context }) => {
  await allow(context);
  const { asked } = await start(page, located);
  await whereTo(page);
  await panel(page).getByRole('searchbox').fill('marble');
  await panel(page).getByRole('button', { name: /Marble Arch/ }).click();
  const trips = panel(page, 'Trips');
  await trips.getByRole('button', { name: 'Save this place' }).click();
  await expect(trips.getByLabel(/Your name for it/)).toBeFocused();
  await page.keyboard.type('Home');
  await page.waitForTimeout(1300); // drawn again meanwhile
  await page.keyboard.press('Enter');
  await expect(trips.getByText('Saved as Home')).toBeFocused();
  await page.reload();
  await page.waitForSelector('body[data-ready]');
  await whereTo(page);
  await expect(places(page)).toHaveCount(1);
  await expect(places(page)).toContainText('Home');
  await expect(places(page)).toContainText('Marble Arch');
  await expect(places(page)).toContainText(/Leave in 3 min, there \d\d:\d\d/);
  await expect(panel(page).getByRole('searchbox')).not.toBeFocused();
  expect(asked.join()).not.toContain('Home');
  await places(page).getByRole('button').click();
  await expect(trips.getByRole('heading')).toHaveText('Marble Arch');
  await expect(trips.locator('.trip')).toHaveCount(1);
  await expect(trips).toContainText('Saved as Home');
});

test('a stop is saved from its own panel, and may keep its name', async ({ page }) => {
  await start(page, usual);
  await tapMiddle(page);
  const board = panel(page, 'Stop');
  await board.getByRole('button', { name: 'Save this place' }).click();
  await board.getByRole('button', { name: 'Not now' }).click();
  await board.getByRole('button', { name: 'Save this place' }).click();
  await page.waitForTimeout(1300); // drawn again meanwhile
  await expect(board.getByLabel(/Your name for it/)).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(board.getByText('Saved', { exact: true })).toBeFocused();
  await page.waitForTimeout(1300);
  await expect(board.getByText('Saved', { exact: true })).toBeFocused();
  await board.getByRole('button', { name: 'Close' }).click();
  await whereTo(page);
  expect(await names(page)).toEqual(['Brixton Road']);
});

test('without a position only the names show, and nothing is asked', async ({ page }) => {
  await having(page, THREE);
  const { asked } = await start(page, usual);
  await whereTo(page);
  await expect(places(page)).toHaveCount(3);
  await page.waitForTimeout(1200);
  await expect(places(page).first().locator('.next')).toBeEmpty();
  expect(asked.filter(a => a.includes('/api/trips'))).toEqual([]);
});

test('renamed, moved up and removed, and it stays so', async ({ page }) => {
  await having(page, THREE);
  await start(page, usual);
  await whereTo(page);
  await panel(page).getByRole('button', { name: 'Edit' }).click();
  await expect(panel(page).getByRole('button', { name: 'Move up Home' })).toHaveCount(0);
  await panel(page).getByLabel('Your name for King').fill('');
  await panel(page).getByLabel('Your name for King').pressSequentially('The office', { delay: 150 });
  await panel(page).getByRole('button', { name: 'Move up The office' }).click();
  await panel(page).getByRole('button', { name: 'Remove Home' }).click();
  await panel(page).getByRole('button', { name: 'Done' }).click();
  expect(await names(page)).toEqual(['The office', 'Loughborough Junction']);
  await page.reload();
  await page.waitForSelector('body[data-ready]');
  await whereTo(page);
  expect(await names(page)).toEqual(['The office', 'Loughborough Junction']);
});

test('a browser that keeps nothing says so, for a new place and for a change', async ({ page }) => {
  await having(page, THREE);
  await start(page, usual);
  await page.evaluate(() => { Storage.prototype.setItem = () => { throw new Error('full'); }; });
  await tapMiddle(page);
  await panel(page, 'Stop').getByRole('button', { name: 'Save this place' }).click();
  await page.keyboard.press('Enter');
  await expect(panel(page, 'Stop')).toContainText('This browser would not keep it.');
  await panel(page, 'Stop').getByRole('button', { name: 'Close' }).click();
  await whereTo(page);
  await panel(page).getByRole('button', { name: 'Edit' }).click();
  await panel(page).getByRole('button', { name: 'Remove Home' }).click();
  await expect(panel(page)).toContainText('This browser would not keep it.');
  await expect(places(page)).toHaveCount(3);
});

test('back from choosing on the map, the times are asked for at once', async ({ page, context }) => {
  await allow(context);
  await having(page, THREE);
  const { asked } = await start(page, located);
  await whereTo(page);
  await expect(places(page).first()).toContainText('Leave in');
  await panel(page).getByRole('button', { name: 'Choose it on the map' }).click();
  const before = asked.filter(a => a.includes('/api/trips')).length;
  await panel(page).getByRole('button', { name: 'Not now' }).click();
  await expect.poll(() => asked.filter(a => a.includes('/api/trips')).length, { timeout: 3000 }).toBe(before + 3);
});

test('the ninth is refused, and it says what to do', async ({ page }) => {
  await having(page, kept(...Array.from({ length: 8 }, (_, i): [string, string, string] => [`s${i}`, `Stop ${i}`, `Stop ${i}`])));
  await start(page, usual);
  await tapMiddle(page);
  await panel(page, 'Stop').getByRole('button', { name: 'Save this place' }).click();
  await expect(panel(page, 'Stop')).toContainText('You have 8 saved places. Remove one under “Where to?” first.');
});

test('one place that is gone does not hide the others', async ({ page, context }) => {
  await allow(context);
  await having(page, THREE);
  await start(page, located);
  await page.route('**/api/trips?*', r => (r.request().url().includes('to=kx') ? r.fulfill({ status: 404 }) : r.request().url().includes('to=sch') ? r.fulfill({ status: 500 }) : r.fulfill({ json: answer([trip(9, 20)]) })));
  await whereTo(page);
  await expect(places(page).nth(0)).toContainText('Leave in 3 min');
  await expect(places(page).nth(1)).toContainText('This stop is not in our list any more');
  await expect(places(page).nth(2)).toContainText('The times did not load. Trying again.');
});

test('choosing on the map still works with saved places', async ({ page }) => {
  await having(page, THREE);
  await start(page, usual);
  await whereTo(page);
  await panel(page).getByRole('button', { name: 'Choose it on the map' }).click();
  await expect(panel(page)).toContainText('Tap a stop on the map, or near one.');
  await tapMiddle(page);
  await expect(panel(page, 'Trips').getByRole('heading')).toHaveText('Brixton Road');
});

async function check(page: Page, info: TestInfo, name: string) {
  await page.screenshot({ path: info.outputPath(`${name}.png`) });
  const { violations } = await new AxeBuilder({ page }).analyze();
  expect(violations.filter(v => v.impact === 'serious' || v.impact === 'critical').map(v => [v.id, v.nodes.map(n => n.target)])).toEqual([]);
  expect(await page.evaluate(() => { const p = document.querySelector('.panel')!; return p.scrollWidth - p.clientWidth; })).toBeLessThanOrEqual(0);
}

test('axe finds nothing serious in the list, and nothing is wider than the screen', async ({ page, context }, info) => {
  await allow(context);
  await having(page, THREE);
  await start(page, located);
  await whereTo(page);
  await expect(places(page).first()).toContainText('Leave in');
  await check(page, info, 'list');
  await panel(page).getByRole('button', { name: 'Edit' }).click();
  await check(page, info, 'edit');
  await panel(page).getByRole('button', { name: 'Done' }).click();
  await places(page).first().getByRole('button').click();
  await expect(panel(page, 'Trips').locator('.trip')).toHaveCount(1);
  await check(page, info, 'trips');
});

test('axe finds nothing serious in the form that saves', async ({ page }, info) => {
  await start(page, usual);
  await tapMiddle(page);
  await check(page, info, 'stop');
  await panel(page, 'Stop').getByRole('button', { name: 'Save this place' }).click();
  await check(page, info, 'save');
});
