import type { Spot, Stop } from './board.ts';
import { metres, walkMinutes, type LatLon } from './verdict.ts';
import { ago } from './words.ts';

const SURE_M = 200, ASK: PositionOptions = { enableHighAccuracy: true, maximumAge: 10_000, timeout: 20_000 };
/** The server gets areas on this grid, never a box with someone in its middle. */
const GRID = 0.005;

/** A walker is 150 m on after two minutes. A place they set themselves lasts longer. */
const FIX_LASTS_MS = 120_000, TAP_LASTS_MS = 1_800_000, ASK_AGAIN_MS = 60_000;

/** Where the person is: from the phone, asked when the page opens or they tap for it, or from a tap on the map. It never leaves the browser. */
export class Whereabouts {
  state: 'none' | 'finding' | 'refused' | 'lost' | 'insecure' | 'here' = 'none';
  by: 'phone' | 'tap' = 'phone';
  accuracyM = 0;
  private at: LatLon | undefined;
  private since = 0;
  private watch: number | undefined;
  private askedAt = 0;
  /** They have asked for it, and the phone may go on answering. */
  private wanted = false;

  /** geo: none where the browser does not give it, as over plain http. */
  constructor(private readonly geo: Geolocation | undefined, private readonly changed: () => void, private readonly now: () => number = Date.now) {}

  get ageMs(): number { return this.now() - this.since; }
  get fresh(): boolean { return this.ageMs <= (this.by === 'tap' ? TAP_LASTS_MS : FIX_LASTS_MS); }
  get spot(): Spot | undefined { return this.state === 'here' && this.at ? { at: this.at, sure: this.accuracyM <= SURE_M && this.fresh } : undefined; }

  /** The person asks for it. */
  find(): void {
    this.leave();
    this.by = 'phone';
    if (!this.geo) return this.set('insecure');
    this.wanted = true;
    this.start();
    this.set('finding');
  }

  /** Goes on asking the phone when a panel opens again. What was known counts until it is too old. */
  resume(): void {
    if (!this.wanted || this.watch !== undefined) return;
    this.start();
    if (this.state !== 'here') this.set('finding');
  }

  put(at: LatLon): void {
    this.leave();
    this.wanted = false;
    [this.at, this.accuracyM, this.by, this.since] = [at, 0, 'tap', this.now()];
    this.set('here');
  }

  /** Back after a long time: the person may have moved. */
  returned(): void { if (this.watch !== undefined) this.find(); }

  /** To be called now and then. Some phones say nothing while they lie still, so an old position is asked for anew before it counts as old. */
  check(): void {
    if (this.watch === undefined || this.state !== 'here' || this.ageMs < ASK_AGAIN_MS || this.now() - this.askedAt < ASK_AGAIN_MS / 2) return;
    this.leave();
    this.start();
  }

  /** Stops asking the phone. */
  leave(): void {
    if (this.watch !== undefined) this.geo?.clearWatch(this.watch);
    this.watch = undefined;
    if (this.state === 'finding') this.state = 'none';
  }

  private start(): void {
    this.askedAt = this.now();
    this.watch = this.geo!.watchPosition(({ coords }) => {
      this.at = { lat: coords.latitude, lon: coords.longitude };
      [this.accuracyM, this.since] = [coords.accuracy, this.now()];
      this.set('here');
    }, error => {
      if (error.code === 1) {
        this.leave();
        this.wanted = false;
        this.set('refused');
      } else if (this.state !== 'here') this.set('lost'); // it goes on looking
    }, ASK);
  }

  private set(state: Whereabouts['state']): void {
    this.state = state;
    this.changed();
  }
}

export function whereText(where: Whereabouts): string {
  switch (where.state) {
    case 'none': return '';
    case 'finding': return 'Finding where you are…';
    case 'refused': return 'Your location is blocked for this page.';
    case 'lost': return 'Your location was not found.';
    case 'insecure': return 'Your location only works on the https address of this page.';
    case 'here':
      if (!where.fresh) return where.by === 'tap' ? `You set your place ${ago(where.ageMs)} ago.` : `Your position is ${ago(where.ageMs)} old.`;
      if (!where.spot!.sure) return `Your position is only known to about ${Number(where.accuracyM.toPrecision(1)).toLocaleString('en-GB')} m.`;
      return where.by === 'tap' ? 'Walking from the place you set on the map.' : 'Walking from your location.';
  }
}

const tidy = (degrees: number) => Number(degrees.toFixed(5));

/** west, south, east, north: at least so many metres each way, on the grid. */
export function boxAround(at: LatLon, eastWest: number, northSouth = eastWest): [number, number, number, number] {
  const lat = northSouth / 111_195, lon = eastWest / 111_195 / Math.cos((at.lat * Math.PI) / 180);
  const down = (v: number) => tidy(Math.floor(v / GRID) * GRID), up = (v: number) => tidy(Math.ceil(v / GRID) * GRID);
  return [down(at.lon - lon), down(at.lat - lat), up(at.lon + lon), up(at.lat + lat)];
}

/** About 75 m off at most. The map moves here and not to the person, because the server is told where the map looks. */
export const coarse = (at: LatLon): LatLon => ({ lat: tidy(Math.round(at.lat / 0.001) * 0.001), lon: tidy(Math.round(at.lon / 0.0015) * 0.0015) });

/** A box around the screen on the same coarse steps, so that its middle does not say where a person in the middle of the map is. */
export const outward = ([west, south, east, north]: [number, number, number, number]): [number, number, number, number] =>
  [tidy(Math.floor(west / 0.0015) * 0.0015), tidy(Math.floor(south / 0.001) * 0.001), tidy(Math.ceil(east / 0.0015) * 0.0015), tidy(Math.ceil(north / 0.001) * 0.001)];

export interface Near { stop: Stop; walk: number }

/** Each station once, by its stop that takes least time to reach. */
export function nearest(stops: Stop[], at: LatLon, max: number): Near[] {
  const sorted = stops.map(stop => ({ stop, walk: walkMinutes(at, stop, stop.mode), far: metres(at, stop) })).sort((a, b) => a.walk - b.walk || a.far - b.far);
  const seen = new Set<string>();
  return sorted.filter(n => !seen.has(n.stop.group) && seen.add(n.stop.group)).slice(0, max).map(({ stop, walk }) => ({ stop, walk }));
}
