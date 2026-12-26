import './home.css';
import { json } from './ask.ts';
import { Clock } from './clock.ts';
import { DirectTrips } from './direct.ts';
import { homeRows, type Home } from './homeStrip.ts';
import { coarse } from './location.ts';
import { morph } from './morph.ts';
import { make } from './panel.ts';
import type { Answer } from './saved.ts';

/* "Leaving home", in a frame on the Home board, a page on a tablet at home. The board hears that it is alive and how high it is, and nothing about home. */

/** RENEW_MS: a tablet shows this page for weeks, so it loads itself again now and then, for a new version and new stops around home. */
const REFRESH_S = 15, SLEPT_MS = 60_000, RENEW_MS = 6 * 3600_000;
const strip = document.querySelector<HTMLElement>('main')!, list = strip.querySelector('ul')!, note = strip.querySelector<HTMLElement>('#note')!;
const clock = new Clock(), direct = new DirectTrips(), answers = new Map<string, Answer>();
let given: Home | undefined, well = false, loading = false, seconds = 0, tickedAt = Date.now();
/** Raised by a sleep: what was asked before it is not listened to after it, as its old clock would make old times look new. */
let run = 0;
const openedAt = Date.now();

const tell = (message: object) => { if (parent !== window) parent.postMessage(message, '*'); };
const alive = () => { if (well) tell({ strip: 'shown', height: Math.ceil(strip.getBoundingClientRect().height) }); };

function draw(): void {
  if (given) morph(list, homeRows(given, answers, clock.now()).map(({ label, text }) => make('li', '', make('span', 'label', label), ' ', make('span', 'next', text))));
}

async function load(): Promise<void> {
  if (loading) return;
  loading = true;
  const mine = run;
  try {
    const answer = await json<Home>('/api/home');
    if (mine !== run) return;
    well = typeof answer === 'object';
    if (typeof answer === 'number') {
      if (answer === 404) {
        given = undefined;
        list.replaceChildren();
        tell({ strip: 'none' });
      }
      note.textContent = answer === 404 ? 'No places are set up.' : given ? '' : 'Train and bus times are not answering.';
      return;
    }
    given = answer;
    note.textContent = '';
    clock.heard(answer.serverNow);
    draw();
    alive();
    const square = coarse(answer.home), stops = await direct.stopsAround(square);
    if (mine !== run) return;
    await Promise.all(answer.places.filter(p => p.lat !== undefined).map(async ({ group }) => {
      const trips = stops ? await direct.ask(stops, square, group) : 'failed';
      if (mine !== run) return;
      // The last good answer stays: its times say themselves when they are too old.
      if (trips !== 'failed' || typeof answers.get(group) !== 'object') answers.set(group, trips);
      if (typeof trips === 'object') clock.heard(trips.serverNow);
      draw();
    }));
  } finally { if (mine === run) loading = false; }
}

/** A tablet that slept has old times, and says so until new ones come. */
function woken(): void {
  const slept = Date.now() - tickedAt > SLEPT_MS;
  tickedAt = Date.now();
  if (!slept) return;
  run++;
  loading = false;
  answers.clear();
  clock.again();
  draw();
  void load();
}

const dress = (theme: unknown) => { document.documentElement.dataset.theme = theme === 'dark' ? 'dark' : 'light'; };
dress(new URLSearchParams(location.search).get('theme'));
addEventListener('message', e => { if (e.source === parent && typeof e.data?.theme === 'string') dress(e.data.theme); });
new ResizeObserver(alive).observe(strip);
document.addEventListener('visibilitychange', () => { if (!document.hidden) woken(); });
setInterval(() => {
  if (document.hidden) return;
  woken();
  if (well && Date.now() - openedAt > RENEW_MS) { location.reload(); return; }
  if (++seconds % REFRESH_S === 0) void load(); else draw();
}, 1000);
void load();
