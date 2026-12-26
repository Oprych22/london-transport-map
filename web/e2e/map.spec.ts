import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { full, goBack, LAT, LON, NORTH, pixel, SOURCES, start, tapMiddle, type Setup } from './stub.ts';

const panel = (page: Page) => page.getByRole('region', { name: 'Vehicle', exact: true });

test('tapping a vehicle shows where it goes, its next stops and how we know', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0' }] });
  await tapMiddle(page);
  await expect(panel(page).getByRole('heading')).toHaveText('159Marble Arch');
  await expect(panel(page).getByRole('listitem')).toHaveText(['Lambeth Northdue', 'Westminster Bridge3 min']);
  await expect(panel(page)).toContainText(/Estimated from arrival times, updated 2\d s ago/);
  await expect(panel(page)).not.toContainText(' m,');
  await page.keyboard.press('Escape');
  await expect(panel(page)).toBeHidden();
});

test('a bus that only GPS knows says that there are no times for it', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0', how: 'gps' }], details: { next: [] } });
  await tapMiddle(page);
  await expect(panel(page).locator('.about')).toContainText('No arrival times for this bus.');
  await expect(panel(page)).toContainText(/Last reported 2\d s ago by GPS/);
  await expect(panel(page)).not.toContainText('No more stops');
});

test('where vehicles overlap there is a choice', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0' }, { k: 'b', r: '88/outbound/0' }] });
  await tapMiddle(page);
  await expect(panel(page).getByRole('button', { name: /Marble Arch|Parliament/ })).toHaveCount(2);
  await panel(page).getByRole('button', { name: /Parliament/ }).click();
  await expect(panel(page).getByRole('heading')).toHaveText('88Parliament Hill Fields');
});

test('a filter takes its vehicles off the map and brings them back', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0', how: 'gps' }] });
  const bus = page.getByRole('button', { name: 'Bus 6,210' });
  expect((await pixel(page))[3]).toBe(255);
  await bus.click();
  await expect(bus).toHaveAttribute('aria-pressed', 'false');
  await expect.poll(async () => (await pixel(page))[3]).toBe(0);
  await bus.click();
  await expect.poll(async () => (await pixel(page))[3]).toBe(255);
});

test('GPS is solid, an estimate is hollow, a quiet one is faint', async ({ page }) => {
  await start(page, { vehicles: [
    { k: 'gps', r: '159/outbound/0', how: 'gps' },
    { k: 'est', r: '88/outbound/0', metres: 5100 },
    { k: 'old', r: '88/outbound/0', metres: 5200, how: 'gps', at: Date.now() - 180_000 },
  ] });
  const perMetre = (512 * 2 ** 15) / (40_075_017 * Math.cos((LAT * Math.PI) / 180));
  expect(await pixel(page)).toEqual([200, 21, 43, 255]);
  expect(await pixel(page, 100 * perMetre - 1)).toEqual([255, 255, 255, 255]);
  const faint = (await pixel(page, 200 * perMetre - 1))[3]!;
  expect(faint).toBeGreaterThan(80);
  expect(faint).toBeLessThan(130);
  await expect(page.locator('#key')).toHaveText('GPSEstimated');
});

test('off route is ringed and said', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0', how: 'gps', metres: 0, off: [LON, LAT] }], details: { offRoute: true } });
  expect((await pixel(page, 0, 16))[3]! + (await pixel(page, 2, 16))[3]! + (await pixel(page, 4, 15))[3]!).toBeGreaterThan(0);
  await tapMiddle(page);
  await expect(panel(page)).toContainText('Off its usual route.');
});

test('a dead source says so on its button', async ({ page }) => {
  await start(page, { sources: SOURCES.map(s => (s.name === 'Bus' ? { ...s, state: 'down', count: 0, words: 'no data since 14:02' } : s)) });
  await expect(page.getByRole('button', { name: 'Bus no data since 14:02' })).toBeVisible();
});

test('a closed line takes no room on the map; the button of a kind that is closed says so', async ({ page }) => {
  const { socket } = await start(page, { closed: [{ line: 'dlr' }] });
  await expect(page.getByRole('status')).toHaveText('');
  socket().send(JSON.stringify({ type: 'sources', serverNow: Date.now(), sources: SOURCES.map(s => ({ ...s, count: 0 })), closed: [{ line: 'victoria' }, { line: 'dlr' }, { line: 'tram' }] }));
  await expect(page.getByRole('button', { name: 'Tube closed' })).toBeVisible();
  await expect(page.getByRole('status')).toHaveText('');
});

test('pretend vehicles are marked all the time, real ones are not', async ({ page }) => {
  const setup: Setup = { vehicles: [{ k: 'a', r: '159/outbound/0' }], pretend: true };
  const { socket } = await start(page, setup);
  await expect(page.getByText('Pretend vehicles')).toBeVisible();
  socket().send(full({ ...setup, pretend: false }));
  await expect(page.getByText('Pretend vehicles')).toBeHidden();
});

test('a lost connection is said and comes back by itself', async ({ page }) => {
  const { socket, count } = await start(page);
  await socket().close();
  await expect(page.getByRole('status')).toHaveText('Connection lost. Trying again.');
  await expect(page.getByRole('status')).toHaveText('');
  expect(count()).toBe(2);
});

test('the credits are on the screen, and on a phone one tap away', async ({ page }, { project }) => {
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0' }] });
  const credits = [page.getByText('Powered by TfL Open Data'), page.getByRole('link', { name: '© OpenStreetMap' })], about = page.getByRole('button', { name: 'About this map' });
  for (const open of [false, true]) {
    if (open) await tapMiddle(page);
    if (project.name === 'phone') {
      for (const credit of credits) await expect(credit).toBeHidden();
      const before = await about.boundingBox();
      await about.click();
      expect(await about.boundingBox()).toEqual(before); // the finger that opened it can close it
    } else await expect(about).toBeHidden();
    for (const credit of credits) await expect(credit).toBeInViewport({ ratio: 1 });
    if (project.name === 'phone') await about.click();
  }
});

test('on a phone the foot is one low row, and all filters fit', async ({ page }, { project }) => {
  test.skip(project.name !== 'phone');
  await start(page);
  const where = (await page.getByRole('button', { name: 'Where to?' }).boundingBox())!, near = (await page.getByRole('button', { name: 'Stops near me' }).boundingBox())!;
  expect(near.y).toBe(where.y);
  expect(844 - where.y).toBeLessThan(62);
  await expect(page.getByRole('button', { name: 'Zoom in' })).toBeHidden();
  await page.setViewportSize({ width: 360, height: 740 });
  for (const name of ['Tube', 'Bus', 'Rail', 'Tram', 'Boat']) await expect(page.locator('.filter', { hasText: name })).toBeInViewport({ ratio: 1 });
  await expect(page.getByRole('button', { name: 'Bus 6,210' })).toBeVisible(); // the count is still there for a screen reader
});

test('the keyboard reaches the filters, a vehicle and its panel', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: 'victoria/outbound/0' }] });
  for (let i = 0; i < 12 && !(await page.evaluate(() => document.activeElement?.matches('.maplibregl-canvas'))); i++) await page.keyboard.press('Tab');
  await page.keyboard.press('Enter');
  await expect(panel(page)).toBeFocused();
  await expect(panel(page).getByRole('heading')).toHaveText('VictoriaWalthamstow Central');
  await page.keyboard.press('Escape');
  for (let i = 0; i < 12 && !(await page.evaluate(() => document.activeElement?.textContent?.startsWith('Tube'))); i++) await page.keyboard.press('Tab');
  await page.keyboard.press('Space');
  await expect(page.getByRole('button', { name: /^Tube/ })).toHaveAttribute('aria-pressed', 'false');
});

test('the panel leaves the streets where they were and does not cover the map', async ({ page }) => {
  const { looks } = await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0' }] });
  const before = (await page.locator('#map').boundingBox())!;
  const place = async () => {
    const box = (await page.locator('#map').boundingBox())!, { bbox: [west, , east] } = looks.at(-1)!;
    return { left: box.x, bottom: box.y + box.height, lon: (west + east) / 2 };
  };
  await tapMiddle(page);
  await expect(panel(page)).toBeVisible();
  const box = (await panel(page).boundingBox())!, map = await place();
  expect(map.left >= box.width - 1 || map.bottom <= box.y + 1).toBe(true);
  if (page.viewportSize()!.width > 700) { // on a phone it then moves on, because the panel is where the vehicle was
    const moved = (map.left + (before.width - map.left) / 2 - before.width / 2) * 360 / (512 * 2 ** 15);
    await expect.poll(async () => Math.abs((await place()).lon - LON - moved)).toBeLessThan(0.0001);
  }
  await panel(page).getByRole('button', { name: 'Close' }).click();
  await expect.poll(async () => (await page.locator('#map').boundingBox())!.width).toBe(page.viewportSize()!.width);
});

/** How much of the vehicle canvas has exactly this colour. */
const amount = (page: Page, colour: [number, number, number]) => page.evaluate(([r, g, b]) => {
  const canvas = document.querySelector<HTMLCanvasElement>('#vehicles')!, { data } = canvas.getContext('2d')!.getImageData(0, 0, canvas.width, canvas.height);
  let found = 0;
  for (let i = 0; i < data.length; i += 4) if (data[i] === r && data[i + 1] === g && data[i + 2] === b && data[i + 3] === 255) found++;
  return found;
}, colour);
const RED: [number, number, number] = [200, 21, 43], TRAM_GREEN: [number, number, number] = [111, 156, 18];
const DEGREE = (512 * 2 ** 15) / 360; // pixels in a degree of longitude at zoom 15

test('a vehicle tapped where the panel opens is brought into sight', async ({ page }) => {
  const phone = page.viewportSize()!.width < 700, [dx, dy] = phone ? [0, 260] : [-860, 0];
  const off: [number, number] = [LON + dx / DEGREE, LAT - (dy / DEGREE) * Math.cos((LAT * Math.PI) / 180)];
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0', how: 'gps', off }] });
  const box = (await page.locator('#map').boundingBox())!;
  await page.mouse.click(box.x + box.width / 2 + dx, box.y + box.height / 2 + dy);
  await expect(panel(page)).toBeVisible();
  await expect.poll(() => amount(page, RED)).toBeGreaterThan(60);
});

test('a phone clock put right while the page is open does not empty the map', async ({ page }) => {
  await page.addInitScript(() => { const real = Date.now; Date.now = () => real() + Number(document.documentElement?.dataset.late ?? 0); });
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0', how: 'gps' }] });
  await page.evaluate(() => { document.documentElement.dataset.late = String(12 * 60_000); });
  await expect.poll(async () => (await pixel(page))[3]).not.toBe(255);
  await expect.poll(async () => await pixel(page), { timeout: 12_000 }).toEqual([...RED, 255]);
});

test('a tram off its route is drawn where it was measured, ringed', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: 'tram/outbound/0', how: 'gps', off: [LON + 100 / DEGREE, LAT] }] });
  expect((await pixel(page))[3]).toBe(0);
  expect(await pixel(page, 100)).toEqual([...TRAM_GREEN, 255]);
});

test('turning a filter off with the keyboard keeps the focus on it', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0' }] });
  await tapMiddle(page);
  await expect(panel(page)).toBeVisible();
  const bus = page.getByRole('button', { name: /^Bus/ });
  await bus.focus();
  await page.keyboard.press('Space');
  await expect(panel(page)).toBeHidden();
  await expect(bus).toBeFocused();
});

test('without motion a new trip shows at once', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  const { socket } = await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0', how: 'gps' }] });
  await page.waitForTimeout(3100 - (Date.now() % 3000)); // just after a step
  const message = JSON.parse(full({ vehicles: [{ k: 'a', r: '159/outbound/0', how: 'gps', n: 2 }] })) as object;
  socket().send(JSON.stringify({ ...message, type: 'update' }));
  await page.waitForTimeout(300);
  expect((await pixel(page))[3]).toBe(255);
});

test('new routes on the server reload the page', async ({ page }) => {
  const { socket, count } = await start(page);
  socket().send(JSON.stringify({ ...JSON.parse(full({})) as object, network: 'new' }));
  await expect.poll(count).toBe(2);
});

test('axe finds nothing serious, and nothing is wider than the screen', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0' }], pretend: true, closed: [{ line: 'dlr' }] });
  await tapMiddle(page);
  await expect(panel(page)).toBeVisible();
  const { violations } = await new AxeBuilder({ page }).analyze();
  expect(violations.filter(v => v.impact === 'serious' || v.impact === 'critical').map(v => [v.id, v.nodes.map(n => n.target)])).toEqual([]);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0);
});

test('the server is told where the map looks, also after a move, a choice and a new connection', async ({ page }) => {
  const { socket, looks } = await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0' }] });
  const last = () => looks.at(-1)!, wide = page.viewportSize()!.width / DEGREE;
  await expect.poll(() => looks.length).toBeGreaterThan(0);
  const [west, south, east, north] = last().bbox;
  expect(last().zoom).toBeCloseTo(15, 1);
  expect(east - west).toBeCloseTo(wide, 3);
  expect(south < LAT && LAT < north).toBe(true);

  const before = looks.length, began = Date.now(), box = (await page.locator('#map').boundingBox())!;
  await page.mouse.move(box.x + 200, box.y + 400);
  await page.mouse.down();
  await page.mouse.move(box.x + 100, box.y + 400, { steps: 20 });
  await page.mouse.up();
  await expect.poll(() => last().bbox[0]).toBeGreaterThan(west + 90 / DEGREE);
  expect(looks.length - before).toBeLessThanOrEqual((Date.now() - began) / 300 + 2); // the drag takes seconds on a busy computer

  await goBack(page, looks, 15);
  await tapMiddle(page);
  await expect.poll(() => last().chosen).toBe('a');
  await page.keyboard.press('Escape');
  await expect.poll(() => last().chosen).toBeUndefined();
  const connection = last().socket!;
  await socket().close();
  await expect.poll(() => last().socket).toBe(connection + 1);
});

test('the choice names where a vehicle really goes when that is not the end of its route', async ({ page }) => {
  await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0', to: 'Oxford Circus' }, { k: 'b', r: '88/outbound/0' }] });
  await tapMiddle(page);
  await expect(panel(page).getByRole('button', { name: /Oxford Circus/ })).toBeVisible();
});

test('the credits TfL asks for can be opened', async ({ page }) => {
  await start(page);
  const about = page.getByRole('button', { name: 'About this map' });
  if (await about.isVisible()) await about.click();
  await page.getByText('Data credits').click();
  await expect(page.getByText('Contains OS data © Crown copyright and database rights 2016')).toBeInViewport({ ratio: 1 });
  await expect(page.getByText('Geomni UK Map data © and database rights 2019')).toBeInViewport({ ratio: 1 });
  // What the bus open data regulations ask for (2020 No. 749, 16(3)), and that nobody takes this for TfL's own.
  await expect(page.getByText('cannot warrant its accuracy or quality')).toBeInViewport({ ratio: 1 });
  await expect(page.getByText('not an official service')).toBeInViewport({ ratio: 1 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});

test('GPS is not promised where no position is measured', async ({ page }) => {
  const { socket } = await start(page, { vehicles: [{ k: 'a', r: '159/outbound/0' }], zoom: 12 });
  await expect(page.locator('#key')).toHaveText('All positions here are estimated');
  socket().send(full({ vehicles: [{ k: 'a', r: '159/outbound/0', how: 'gps' }] }));
  await expect(page.locator('#key')).toHaveText('Zoom in to see which positions are GPS');
});

test('old news about closed lines is called old', async ({ page }) => {
  const { socket } = await start(page);
  socket().send(JSON.stringify({ type: 'sources', serverNow: Date.now(), sources: SOURCES, closed: [{ line: 'dlr' }], note: 'Line closures were last checked at 04:50.' }));
  await expect(page.getByRole('status')).toHaveText('Line closures were last checked at 04:50.');
});

test('a label over a station name or another label is left out', async ({ page }) => {
  await page.addInitScript(() => {
    const w = window as unknown as { said: string[] }, real = CanvasRenderingContext2D.prototype.fillText;
    w.said = [];
    CanvasRenderingContext2D.prototype.fillText = function (...a) { if (this.canvas.id === 'vehicles') { w.said.push(a[0]); w.said.splice(0, w.said.length - 200); } return real.apply(this, a); };
  });
  // Two buses in one place, one beside a station whose name is written over it, and one by itself.
  const metresEast = (m: number) => LON + m / (111_195 * Math.cos((LAT * Math.PI) / 180));
  await start(page, {
    zoom: 16, stations: [{ name: 'Embankment', mode: 'Tube', lat: LAT + 12 / 111_195, lon: metresEast(-120), group: 'emb' }],
    vehicles: [{ k: 'a', r: '159/outbound/0', metres: 5100 }, { k: 'b', r: '88/outbound/0', metres: 5104 }, { k: 'c', r: '88/outbound/0', metres: 4960 }],
  });
  const written = async () => { await page.evaluate(() => { (window as unknown as { said: string[] }).said.length = 0; }); await page.waitForTimeout(300); return page.evaluate(() => [...new Set((window as unknown as { said: string[] }).said)]); };
  await expect.poll(written).toEqual(['159']);
});

test('where the stops did not all fit, a move asks for them again, and nothing does without one', async ({ page }) => {
  await start(page);
  let asked = 0;
  const stops = Array.from({ length: 200 }, (_, i) => ({ id: `s${i}`, name: `Stop ${i}`, letter: 'A', mode: 'Bus', lat: NORTH(i), lon: LON, group: `s${i}`, lines: ['159'] }));
  await page.route('**/api/stops?*', r => { asked++; return r.fulfill({ json: { stops, more: true } }); });
  const drag = async (by: number) => {
    const box = (await page.locator('#map').boundingBox())!;
    await page.mouse.move(box.x + 200, box.y + 400);
    await page.mouse.down();
    await page.mouse.move(box.x + 200 + by, box.y + 400, { steps: 10 });
    await page.mouse.up();
    await page.waitForTimeout(1500);
  };
  await page.reload(); // the first answer is now the too-full one
  await page.waitForSelector('body[data-ready]');
  await page.waitForTimeout(1500);
  const first = asked;
  expect(first).toBeGreaterThan(0);
  await page.waitForTimeout(2000);
  expect(asked).toBe(first);
  await drag(50); // inside the box it asked for
  expect(asked).toBeGreaterThan(first);
});
