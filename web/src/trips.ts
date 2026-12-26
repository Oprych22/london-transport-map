import { londonTime } from './arriveBy.ts';
import { ANSWER_LASTS_MS, downText, LEFT_MS, partText, SAME_CALL_MS, type Departure, type Situation, type Spot, type Stop } from './board.ts';
import { lineOf } from './lines.ts';
import type { Mode, Source } from './messages.ts';
import { verdict, walkMinutes, type Verdict } from './verdict.ts';
import { ago } from './words.ts';

/* What /api/trips sends: see src/App/Api/TripEndpoints.cs. */
export interface Trip extends Departure {
  vehicle: string; alightId: string; arrivesAt: number;
  /** Tells this trip of the vehicle from its next, where the feed does. */
  trip?: string;
  /** From where they get off to the destination. */
  walkMin: number;
  /** The arrival is our sum of usual run times, or may be another train's. */
  about: boolean;
}
export interface DirectLine { line: string; mode: Mode; state: 'Followed' | 'Closed' | 'StatusUnknown' | 'NotFollowed' }
export interface Trips { serverNow: number; marginMin: number; to: { group: string; name: string; stops: Stop[] }; stops: Stop[]; lines: DirectLine[]; trips: Trip[] }

/** walk: to the stop. thereAt: at the destination, the last walk included. spare: whole minutes before the arrive-by time, below 0 when late. */
export interface TripRow { trip: Trip; board: Stop; alight: Stop; leavesAt: number; walk?: number; verdict?: Verdict; thereAt: number; spare?: number }
/** slower: how many were left out because walking is as quick. */
export interface TripList { rows: TripRow[]; slower: number }

export const FARTHEST_MIN = 15;
const MIN = 60_000, WALK_ALL_MIN = 30, NAMED = 6;

export function tripRows(answer: Trips, { now, marginMin, doubted, spot, gps }: Situation, arriveBy?: number): TripList {
  const stops = new Map(answer.stops.map(s => [s.id, s])), best = new Map<string, TripRow>();
  for (const trip of answer.trips) {
    const board = stops.get(trip.stopId), alight = stops.get(trip.alightId);
    if (!board || !alight || trip.leavesAt < now - LEFT_MS) continue;
    const seen = trip.leavesAt - now < SAME_CALL_MS ? gps?.(trip) : undefined;
    if (seen === 'past' || seen === 'maybe-past') continue; // in doubt it is not offered
    const row: TripRow = { trip, board, alight, leavesAt: seen === 'due' ? now : trip.leavesAt, thereAt: trip.arrivesAt + trip.walkMin * MIN };
    if (arriveBy !== undefined) row.spare = Math.floor((arriveBy - row.thereAt) / MIN);
    if (spot?.sure) {
      row.walk = walkMinutes(spot.at, board, board.mode);
      if (row.walk > FARTHEST_MIN) continue;
      row.verdict = doubted ? { kind: 'not-sure' } : verdict({ leavesAt: row.leavesAt, asOf: trip.asOf, now, walkMin: row.walk, marginMin, maxAgeSec: trip.maxAgeSec });
      if (row.verdict.kind === 'too-late') continue;
    } else if (spot) row.verdict = { kind: 'not-sure' };
    // One vehicle can be caught at several stops.
    const key = `${trip.vehicle}|${trip.arrivesAt}`, other = best.get(key);
    if (!other || latestStart(row) > latestStart(other)) best.set(key, row);
  }
  const onFoot = spot?.sure ? now + footMinutes(answer, spot) * MIN : Infinity, all = [...best.values()], rows = all.filter(r => r.thereAt < onFoot);
  return { rows: rows.sort((a, b) => a.thereAt - b.thereAt || latestStart(b) - latestStart(a)), slower: all.length - rows.length };
}

const latestStart = (row: TripRow) => row.leavesAt - (row.walk ?? 0) * MIN;

/** To the street in front of its nearest stop, and not to a platform. */
const footMinutes = (answer: Trips, spot: Spot) => Math.min(...answer.to.stops.map(s => walkMinutes(spot.at, s, 'Bus')));

/** Minutes for walking all the way, when that is a sensible thing to do. */
export function walkAll(answer: Trips, spot: Spot): number | undefined {
  const minutes = footMinutes(answer, spot);
  return spot.sure && minutes <= WALK_ALL_MIN ? minutes : undefined;
}

const and = (names: string[]) => names.length < 2 ? names.join('') : `${names.slice(0, -1).join(', ')} and ${names.at(-1)}`;

/** Why something, or all of it, is missing. "No direct trip" is only said when no line goes there. */
export function tripRemarks(answer: Trips, { rows, slower }: TripList, sources: Source[], arriveBy: number | undefined, now: number): string[] {
  const said: string[] = [], states = new Map(sources.map(s => [s.name, s.state])), old = now - answer.serverNow > ANSWER_LASTS_MS;
  if (answer.lines.length === 0 && rows.length === 0) said.push('No direct trip from the stops within 15 minutes’ walk. Trips with a change are not covered yet.');
  const names = (state: DirectLine['state'], also: (l: DirectLine) => boolean = () => true) => answer.lines.filter(l => l.state === state && also(l)).map(l => lineOf(l.line, l.mode).name);
  const go = (lines: string[]) => {
    const few = lines.length > NAMED ? [...lines.slice(0, NAMED), `${lines.length - NAMED} more`] : lines;
    return `${and(few)} ${lines.length > 1 ? 'go' : 'goes'} there without a change, but`;
  };
  const closed = names('Closed'), unfollowed = names('NotFollowed');
  if (closed.length > 0) said.push(`${go(closed)} ${closed.length > 1 ? 'are' : 'is'} closed now.`);
  if (unfollowed.length > 0) said.push(`${go(unfollowed)} ${unfollowed.length > 1 ? 'are' : 'is'} not followed yet.`);
  for (const name of names('StatusUnknown')) said.push(`We can’t tell if ${name} is running, so it is not listed.`);
  const modes = [...new Set(answer.lines.filter(l => l.state === 'Followed').map(l => l.mode))];
  for (const mode of modes) if (states.get(mode) === 'down') said.push(downText(mode)); else if (states.get(mode) === 'degraded') said.push(partText(mode));
  if (rows.length === 0) {
    const quiet = names('Followed', l => states.get(l.mode) !== 'down');
    if (old) said.push(`No times have come for ${ago(now - answer.serverNow)}.`);
    else if (slower > 0) said.push('Walking is quicker than anything that is coming.');
    else if (quiet.length > 0) said.push(`${go(quiet)} none that you can catch is in the live data now.`);
  }
  if (arriveBy !== undefined) {
    const last = Math.max(...rows.map(r => r.thereAt));
    if (arriveBy <= now) said.push(`${londonTime(arriveBy, 'down')} has passed.`);
    else if (rows.length > 0 && arriveBy > last) said.push(`Live times only reach ${londonTime(last, 'up')}, so later trips may be in time too.`);
  }
  return said;
}
