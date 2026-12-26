import { GROUPS, lineOf } from './lines.ts';
import { rangeText } from './likely.ts';
import type { Mode, Source, Vehicle } from './messages.ts';
import { verdict, walkMinutes, type LatLon, type Verdict } from './verdict.ts';
import { ago, due } from './words.ts';

/* What /api/stops and /api/boards send: see src/App/Api/StopEndpoints.cs. */
export interface Stop { id: string; name: string; letter?: string; mode: Mode; lat: number; lon: number; group: string; lines?: string[] }
export interface Departure {
  line: string; destination?: string; platform?: string; mode: Mode; stopId: string; leavesAt: number; asOf: number; maxAgeSec: number; isLive: boolean;
  /** Its key on the map. */
  vehicle?: string;
  /** Where on the vehicle's route the stop is. Only when it calls there on the trip it is on now. */
  /** waits: the bus stands there until it is due to begin its trip. */
  call?: { route: string; metres: number; waits?: boolean };
}
export interface Note { kind: 'LineClosed' | 'StatusUnknown' | 'NoLiveDeparturesFromTerminus' | 'NothingInLiveData' | 'NotFollowed'; mode?: Mode; line?: string }
export interface Board { group: string; name: string; stops: Stop[]; notes: Note[]; departures: Departure[] }

/** What a measured bus says about a stop. maybe-past: nobody knows yet. */
export type Seen = 'due' | 'maybe-past' | 'past' | undefined;
/** When a measured bus last reported, and how many metres before the stop that was. */
export interface Sight { agoMs: number; shortM: number }
/** Where someone is. Not sure: only roughly known. */
export interface Spot { at: LatLon; sure: boolean }
export interface Situation {
  now: number; marginMin: number;
  /** Back from the background and nothing fresh yet. */
  doubted: boolean;
  spot?: Spot;
  gps?: (departure: Departure) => Seen;
  last?: (departure: Departure) => Sight | undefined;
}
export interface Row { name: string; mode: Mode; colour: string; to: string; where: string; lane: string; leavesAt: number; eta: string; scheduled: boolean; asOf: number; walk?: number; verdict?: Verdict; /** Of a measured bus that is near. */ seen?: string }

export const LEFT_MS = 20_000, SAME_CALL_MS = 180_000, ANSWER_LASTS_MS = 60_000;
const GPS_NEAR_M = 50;
/**
 * A position is up to a minute old when the next comes. Of the buses drawn 25 m past a stop that were not yet measured past it, half had gone;
 * at 100 m 8 in 10, at 200 m more than 9 in 10 (26 December 2026).
 */
const MAY_BE_PAST_M = 10, SURELY_PAST_M = 200;

export function rowsOf(board: Board, { now, marginMin, doubted, spot, gps, last }: Situation): Row[] {
  const stops = new Map(board.stops.map(s => [s.id, s])), several = board.stops.filter(s => s.letter).length > 1;
  return board.departures.flatMap(d => {
    const stop = stops.get(d.stopId);
    if (!stop || d.leavesAt < now - LEFT_MS) return [];
    // A bus due later than this is on its way round, and may be passing on the other side of the road.
    const near = d.leavesAt - now < SAME_CALL_MS, seen = near ? gps?.(d) : undefined;
    if (seen === 'past') return [];
    const leavesAt = seen ? now : d.leavesAt, line = lineOf(d.line, d.mode);
    const old = doubted || !((now - d.asOf) / 1000 <= d.maxAgeSec);
    const sight = near && !old ? last?.(d) : undefined;
    const row: Row = {
      name: line.name, mode: d.mode, colour: line.colour, to: d.destination ?? 'Destination not given', where: whereAt(d, stop, several), lane: `${d.stopId}|${d.line}|${d.platform ?? ''}`,
      leavesAt, eta: seen === 'maybe-past' ? 'may have gone' : old ? `was ${due(leavesAt - now)}` : sight ? rangeText(leavesAt - now) : due(leavesAt - now), scheduled: !d.isLive, asOf: d.asOf,
      ...(sight ? { seen: sightText(sight) } : {}),
    };
    if (spot && (old || !spot.sure)) row.verdict = { kind: 'not-sure' };
    else if (spot) {
      row.walk = walkMinutes(spot.at, stop, stop.mode);
      row.verdict = verdict({ leavesAt, asOf: d.asOf, now, walkMin: row.walk, marginMin, maxAgeSec: d.maxAgeSec });
    }
    return [row];
  }).sort((a, b) => a.leavesAt - b.leavesAt);
}

const sightText = ({ agoMs, shortM }: Sight) => `Last seen ${ago(agoMs)} ago, ${shortM <= GPS_NEAR_M ? 'at the stop' : `${Math.round(shortM / 10) * 10} m away`}`;

const platformText = (platform: string) => platform.replace(/ - Platform /i, ', platform ');

/** "Brixton Road, stop P" or "Euston, Northbound, platform 3". */
export const placeText = (d: Departure, stop: Stop) => [stop.name, d.platform ? platformText(d.platform) : stop.letter ? `stop ${stop.letter}` : ''].filter(Boolean).join(', ');

function whereAt(d: Departure, stop: Stop, several: boolean): string {
  if (d.platform) return platformText(d.platform);
  return several && stop.letter ? `Stop ${stop.letter}` : '';
}

/** A line at one stop or platform. row: the first that can still be caught, or the last one when none can. rest: all the others, the missed ones too. */
export interface Lane { id: string; row: Row; rest: Row[] }

/** What can be caught first, by time; then the lines with nothing left to catch. */
export function lanesOf(rows: Row[]): Lane[] {
  const lanes = new Map<string, Row[]>(), late = (l: Lane) => Number(l.row.verdict?.kind === 'too-late');
  for (const row of rows) lanes.set(row.lane, [...(lanes.get(row.lane) ?? []), row]);
  return [...lanes].map(([id, all]) => {
    const row = all.find(r => r.verdict?.kind !== 'too-late') ?? all.at(-1)!;
    return { id, row, rest: all.filter(r => r !== row) };
  }).sort((a, b) => late(a) - late(b) || a.row.leavesAt - b.row.leavesAt);
}

/** "then 9, 17 min". One that goes elsewhere, is old or only scheduled says so. */
export function thenText({ row, rest }: Lane): string {
  const next = rest.filter(r => r.leavesAt >= row.leavesAt && r.verdict?.kind !== 'too-late').slice(0, 2);
  if (next.length === 0) return rest.length > 0 ? `${rest.length} missed` : '';
  const plain = next.every(r => r.to === row.to && !r.scheduled && /^\d+ min$/.test(r.eta));
  if (plain) return `then ${next.map(r => r.eta.replace(' min', '')).join(', ')} min`;
  return `then ${next.map(r => [r.eta, ...(r.scheduled ? ['scheduled'] : []), ...(r.to === row.to ? [] : [`to ${r.to}`])].join(' ')).join(', ')}`;
}

/** The names of the filter buttons that these belong to, in their order. */
export const kindsOf = (things: { mode: Mode }[]) => GROUPS.filter(g => things.some(t => g.modes.includes(t.mode))).map(g => g.name);

/**
 * What is known of a measured bus and a stop. Where it was measured is sure but old; where it is drawn is now but a guess. A bus drawn past the stop is never
 * said to be coming, and until it is far past or was measured there, not said to be gone either. One that waits to begin its trip keeps its time: a stand can be
 * a good way past the stop.
 */
export function gpsSays(vehicle: Pick<Vehicle, 'r' | 'how' | 'p'>, call: Departure['call'], drawn: number): Seen {
  if (!call || vehicle.how !== 'gps' || vehicle.p === undefined || vehicle.r !== call.route || call.waits) return undefined;
  const past = vehicle.p - call.metres, drawnPast = drawn - call.metres;
  if (past > GPS_NEAR_M || drawnPast > SURELY_PAST_M) return 'past';
  return drawnPast > MAY_BE_PAST_M ? 'maybe-past' : past >= -GPS_NEAR_M ? 'due' : undefined;
}

export function verdictText(v: Verdict): string {
  return v.kind === 'leave-in' ? `Leave in ${v.minutes} min` : { 'go-now': 'Go now', 'too-late': 'Too late', 'not-sure': 'Not sure' }[v.kind];
}

const DATA: Record<Mode, string> = { Tube: 'Tube', Dlr: 'DLR', Overground: 'Overground', Elizabeth: 'Elizabeth line', Tram: 'tram', Bus: 'bus', RiverBus: 'boat', CableCar: 'cable car' };
const THEY: Partial<Record<Mode, string>> = { CableCar: 'Cable cars', RiverBus: 'Boats', Bus: 'Buses', Tram: 'Trams' };

export const downText = (mode: Mode) => `There is no live ${DATA[mode]} data at the moment, so we can’t say what is coming.`;
export const partText = (mode: Mode) => `Some of the live ${DATA[mode]} data is missing, so something may not be listed.`;

/** Why something is missing. A feed that is down is never called a quiet stop. */
export function sentences(board: Board, sources: Source[]): string[] {
  const said: string[] = [];
  const names = (kind: Note['kind']) => board.notes.filter(n => n.kind === kind && n.line).map(n => lineOf(n.line!, n.mode ?? 'Tube').name);
  const closed = names('LineClosed'), unknown = names('StatusUnknown'), ending = names('NoLiveDeparturesFromTerminus');
  if (closed.length > 0) said.push(`Closed now: ${closed.join(', ')}.`);
  for (const name of unknown) said.push(`We can’t tell if ${name} is running, so it is not listed.`);
  for (const name of ending) said.push(`${name} ends here, and the live data does not say when the next one leaves.`);
  const states = new Map(sources.map(s => [s.name, s.state])), modes = [...new Set(board.stops.map(s => s.mode))];
  const down = modes.filter(m => states.get(m) === 'down');
  for (const mode of down) said.push(downText(mode));
  for (const mode of modes.filter(m => states.get(m) === 'degraded')) said.push(partText(mode));
  for (const { mode } of board.notes.filter(n => n.kind === 'NotFollowed' && n.mode)) said.push(`${THEY[mode!] ?? `${DATA[mode!]} trains`} are not followed yet, so none are listed.`);
  if (board.notes.some(n => n.kind === 'NothingInLiveData') && down.length === 0)
    said.push(modes.some(m => states.has(m)) ? 'Nothing is due here in the live data.' : 'There are no live times for this stop at the moment.');
  return said;
}

/** The sentences of a board whose answer is so old. An empty list always has one, and only a fresh answer can say that nothing is due. */
export function remarks(board: Board, rows: Row[], sources: Source[], ageMs: number): string[] {
  const old = ageMs > ANSWER_LASTS_MS, notes = old ? board.notes.filter(n => n.kind !== 'NothingInLiveData') : board.notes;
  const said = sentences({ ...board, notes }, sources);
  if (rows.length > 0) return said;
  if (old) return [...said, `No times have come for ${ago(ageMs)}.`];
  return said.length > 0 ? said : ['Nothing more is listed just now.'];
}

export function updated(rows: { asOf: number }[], now: number): string {
  return rows.length === 0 ? '' : `Times predicted by TfL, updated ${ago(now - Math.min(...rows.map(r => r.asOf)))} ago.`;
}
