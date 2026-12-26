import { json } from './ask.ts';
import { updated, type Situation } from './board.ts';
import { whereText, type Whereabouts } from './location.ts';
import { lineOf } from './lines.ts';
import type { Mode, Source } from './messages.ts';
import { make, type Panel } from './panel.ts';
import { metres } from './verdict.ts';

const REFRESH_S = 15;
const PRIVACY = 'Your position stays on this device. Our server only sees which stops and which part of the map you look at, and does not keep it.';
const WALK = 'Walking times are a rough guess: the straight line and a third more, at a normal pace.';

export interface Place { group: string; name: string; letter?: string | undefined; lat: number; lon: number }
interface Found extends Place { mode: Mode; lines: string[] }
export interface World {
  now(): number;
  where: Whereabouts;
  sources(): Source[];
  pretend(): boolean;
  gps: Situation['gps'];
  last: Situation['last'];
  /** Whether the next tap on the map says where the person is. */
  placing(on: boolean): void;
  /** Shows this stop on the map, or none. still: without moving the map. */
  mark(stop: Place | undefined, still?: boolean): void;
}

/** What the panels with times share: fresh answers every 15 s while they can be seen, and the person's place. */
export abstract class LivePanel {
  protected alive: () => boolean = () => false;
  private timer: ReturnType<typeof setInterval> | undefined;
  protected redraw: () => void = () => {};
  protected refresh: () => void = () => {};
  private marginMin = 0;
  private skew = 0;
  private doubted = false;
  protected failed = false;
  private asked = 0;
  private loading = false;
  /** The next tap on the map says where they are: because they pressed the button for it, or because the phone could not say. */
  private setting: 'pressed' | 'offered' | undefined;
  /** They have just asked for their location, and the answer may turn `setting` on. */
  private expecting = false;
  /** Whether the answers are for another area than the person is in now. */
  protected outdated: () => boolean = () => false;

  constructor(protected readonly panel: Panel, protected readonly world: World) {}

  /* What the page tells it */

  /** The person's place has changed, or the question for it was answered. */
  moved(): void {
    if (!this.alive()) return;
    const { state, spot, by } = this.world.where;
    if (state === 'here' && by === 'tap') this.place(undefined);
    else if (spot?.sure) {
      this.expecting = false;
      if (this.setting === 'offered') this.place(undefined);
    } else if (this.expecting && !this.setting && (spot || ['refused', 'lost', 'insecure'].includes(state))) {
      this.expecting = false;
      this.place('offered');
    }
    this.redraw();
    // A phone gives a fix every second: only another area is a reason to ask the server.
    if (!this.loading && this.outdated()) this.refresh();
  }

  returned(longAway: boolean): void {
    if (!this.alive()) return;
    if (longAway) {
      this.doubted = true;
      this.world.where.returned();
    }
    this.redraw();
    this.refresh();
  }

  /** Called when the panel closes or shows something else. */
  left(): void {
    clearInterval(this.timer);
    this.alive = () => false;
    this.world.where.leave();
    this.expecting = false;
    this.place(undefined);
    this.world.mark(undefined);
  }

  /* Shared */

  /** draw is called every second; fetch every 15 s, and now if atOnce. */
  protected begin(name: string, content: Node[], draw: () => void, fetch: (current: () => boolean) => Promise<void>, atOnce: boolean): void {
    const alive = this.panel.use(name, ...content); // this calls left() for what was there before
    this.alive = alive;
    this.failed = this.loading = false;
    this.outdated = () => false;
    this.redraw = () => { if (alive()) draw(); };
    this.refresh = () => {
      const mine = ++this.asked;
      const current = () => alive() && mine === this.asked;
      this.loading = true;
      void fetch(current).then(() => {
        if (!current()) return;
        this.loading = false;
        this.redraw();
      });
    };
    let seconds = 0;
    this.timer = setInterval(() => {
      if (document.hidden) return;
      this.world.where.check();
      if (++seconds % REFRESH_S === 0) this.refresh(); else this.redraw();
    }, 1000);
    this.world.where.resume();
    this.redraw();
    if (atOnce) this.refresh();
  }

  protected situation(): Situation {
    const { spot } = this.world.where;
    return { now: this.world.now() + (Math.abs(this.skew) > 5000 ? this.skew : 0), marginMin: this.marginMin, doubted: this.doubted, ...(spot ? { spot } : {}), gps: this.world.gps, last: this.world.last };
  }

  /** What every answer tells beside its contents. */
  protected heard(answer: { serverNow: number; marginMin: number }): void {
    this.marginMin = answer.marginMin;
    this.skew = answer.serverNow - this.world.now();
    this.doubted = false;
  }

  /** Asks the phone for the place when they have just pressed the button for it; else goes on where it was. */
  protected seek(ask: boolean): void {
    const { state, by } = this.world.where;
    if (ask && by === 'phone' && state !== 'finding' && state !== 'here') this.locate();
    else {
      this.expecting = ask && state === 'finding';
      if (this.outdated()) this.refresh();
    }
  }

  protected place(setting: LivePanel['setting']): void {
    this.setting = setting;
    this.world.placing(setting !== undefined);
  }

  protected locate(): void {
    this.expecting = true;
    this.world.where.find();
  }

  /** What is known of the person's place, and the ways to say it. */
  protected position(why = 'Can you catch it? Say where you are, and each time gets its walk.'): Node[] {
    const { where } = this.world, says = make('p', 'where', [whereText(where), this.setting ? 'Tap the map where you are.' : ''].join(' ').trim());
    says.setAttribute('role', 'status');
    const locate = button('Use my location', 'act', () => this.locate(), 'locate'), tap = button('Set it on the map', where.spot?.sure ? 'plain' : 'act', () => { this.place('pressed'); this.redraw(); }, 'place');
    const stop = button('Not now', 'plain', () => { this.expecting = false; this.place(undefined); this.redraw(); }, 'place');
    if (where.state === 'none') {
      if (!this.setting) says.textContent = why;
      return [make('div', 'position', says, make('div', 'acts', locate, this.setting ? stop : tap)), make('p', 'how', PRIVACY)];
    }
    const acts = make('div', 'acts');
    if (where.state !== 'insecure' && (where.by === 'tap' || ['refused', 'lost'].includes(where.state))) {
      if (where.spot?.sure) locate.className = 'plain';
      acts.append(locate);
    }
    acts.append(this.setting ? stop : tap);
    return [make('div', where.spot?.sure ? 'position known' : 'position', says, acts)];
  }

  protected footing(rows: { asOf: number; walk?: number }[], now: number): Node[] {
    const said = [this.failed ? 'The times did not load. Trying again.' : '', updated(rows, now), rows.some(r => r.walk !== undefined) ? WALK : ''].filter(Boolean);
    return said.map(text => make('p', 'how', text));
  }
}

/** A field to find a stop or station by name, and what it found. */
export class StopSearch {
  readonly field: HTMLLabelElement;
  private readonly input = make('input', 'search');
  private found: Found[] | 'failed' | undefined;
  private query = '';
  private wait: ReturnType<typeof setTimeout> | undefined;

  constructor(label: string, private readonly alive: () => boolean, private readonly changed: () => void) {
    this.input.type = 'search';
    this.input.autocomplete = 'off';
    this.field = make('label', 'find', label, this.input);
    this.input.oninput = () => {
      clearTimeout(this.wait);
      this.query = this.input.value.trim();
      if (this.query.replace(/[^\p{L}\p{N}]/gu, '').length < 2) { this.found = undefined; this.changed(); return; }
      this.wait = setTimeout(() => void this.search(this.query), 250);
    };
  }

  private async search(asked: string): Promise<void> {
    const answer = await json<Found[]>(`/api/search?q=${encodeURIComponent(asked)}`);
    if (asked !== this.query || !this.alive()) return;
    this.found = typeof answer === 'number' ? 'failed' : answer;
    if (this.found === 'failed') this.wait = setTimeout(() => void this.search(asked), 3000);
    this.changed();
  }

  /** Nothing while nothing is asked. */
  items(spot: Situation['spot'], pick: (stop: Place) => void): Node[] | undefined {
    if (!this.found) return undefined;
    if (this.found === 'failed') return [line('The search did not load. Trying again.')];
    if (this.found.length === 0) return [line('No stop or station with that name in London.')];
    return [make('ul', 'found', ...this.found.map(f => {
      const open = button('', 'found-stop', () => pick(f), f.group);
      open.append(...letter(f.letter), make('span', 'stop-name', f.name), ' ', make('span', 'soft', linesText(f)));
      if (spot?.sure) open.append(' ', make('span', 'soft', `${far(metres(spot.at, f))} away`));
      return make('li', '', open);
    }))];
  }
}

export const status = () => {
  const said = make('p', 'unseen');
  said.setAttribute('role', 'status');
  return said;
};
export const line = (text: string) => make('p', 'note', text);
export const letter = (text: string | undefined) => (text ? [make('span', 'letter', text), ' '] : []);
export const far = (m: number) => (m < 950 ? `${Math.max(Math.round(m / 50) * 50, 50)} m` : `${(m / 1000).toFixed(1)} km`);

/** id: what it is for, whatever its words are now; the focus stays with it. */
export function button(text: string, className: string, act: () => void, id: string): HTMLButtonElement {
  const made = make('button', className, text);
  made.type = 'button';
  made.dataset.id = id;
  made.onclick = act;
  return made;
}

function linesText({ lines, mode }: Found): string {
  const names = lines.map(l => lineOf(l, mode).name), few = names.slice(0, 6).join(', ');
  return names.length > 6 ? `${few} and ${names.length - 6} more` : few;
}
