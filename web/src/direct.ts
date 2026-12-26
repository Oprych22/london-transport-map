import { json, stopsIn } from './ask.ts';
import type { Stop } from './board.ts';
import { boxAround, nearest } from './location.ts';
import type { Answer } from './saved.ts';
import { FARTHEST_MIN, type Trips } from './trips.ts';
import type { LatLon } from './verdict.ts';

/** REACH_M: further than anyone walks in 15 minutes in a straight line. The place asked from is up to 75 m off, so one minute more is asked for. */
const GROUPS = 60, REACH_M = 1000;

export const nameOf = ({ lat, lon }: LatLon) => `${lat},${lon}`;

/** Asks the server what goes straight to a place, from the stops around a coarse one. */
export class DirectTrips {
  private around: { square: string; stops: Stop[] } | undefined;

  /** Asked by the coarse place, as the boards are. Nothing when it failed. */
  async stopsAround(square: LatLon): Promise<Stop[] | undefined> {
    const named = nameOf(square);
    if (this.around?.square === named) return this.around.stops;
    const answer = await stopsIn(boxAround(square, REACH_M));
    if (typeof answer === 'number') return undefined;
    this.around = { square: named, stops: answer.stops };
    return answer.stops;
  }

  /** What goes straight to a group of stops from those around, named in an order that means nothing. */
  async ask(stops: Stop[], square: LatLon, to: string): Promise<Answer> {
    const groups = nearest(stops, square, Infinity).filter(n => n.walk <= FARTHEST_MIN + 1 && n.stop.group !== to).slice(0, GROUPS).map(n => n.stop.group).sort();
    if (groups.length === 0) return 'nowhere';
    const given = await json<Trips>(`/api/trips?from=${groups.map(encodeURIComponent).join(',')}&to=${encodeURIComponent(to)}`);
    return typeof given !== 'number' ? given : given === 404 ? 'gone' : 'failed';
  }
}
