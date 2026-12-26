import { londonTime } from './arriveBy.ts';
import { ANSWER_LASTS_MS, verdictText, type Situation } from './board.ts';
import type { Place } from './live-panel.ts';
import type { Source } from './messages.ts';
import { tripRows, walkAll, type Trips } from './trips.ts';
import { walkMinutes, type LatLon } from './verdict.ts';

/** label: what the person calls it. name: the stop's. */
export interface SavedPlace extends Place { label: string }

export const MOST_SAVED = 8, LONGEST_LABEL = 30;
const KEY = 'saved-places', WALK_MIN = 30;

const good = (p: Partial<SavedPlace> | null): p is SavedPlace =>
  typeof p?.group === 'string' && typeof p.name === 'string' && typeof p.label === 'string' && Number.isFinite(p.lat) && Number.isFinite(p.lon);

/** The person's places, in this browser only. Read anew each time, as another tab may have changed them. */
export class SavedPlaces {
  /** store: may throw, where the browser keeps nothing. */
  constructor(private readonly store: () => Pick<Storage, 'getItem' | 'setItem'>) {}

  get list(): SavedPlace[] {
    try {
      const kept: unknown = JSON.parse(this.store().getItem(KEY) ?? '[]');
      return Array.isArray(kept) ? kept.filter(good) : [];
    } catch { return []; }
  }
  get full(): boolean { return this.list.length >= MOST_SAVED; }
  find(group: string): SavedPlace | undefined { return this.list.find(p => p.group === group); }

  /** Whether it was kept. */
  add({ group, name, letter, lat, lon }: Place, label: string): boolean {
    const list = this.list, at = list.findIndex(p => p.group === group);
    if (at < 0 && list.length >= MOST_SAVED) return false;
    list.splice(at < 0 ? list.length : at, at < 0 ? 0 : 1, { group, name, ...(letter ? { letter } : {}), lat, lon, label: label.trim() || name });
    return this.keep(list);
  }

  rename(group: string, label: string): boolean { return this.keep(this.list.map(p => (p.group === group ? { ...p, label: label.trim() || p.name } : p))); }
  remove(group: string): boolean { return this.keep(this.list.filter(p => p.group !== group)); }
  up(group: string): boolean {
    const list = this.list, at = list.findIndex(p => p.group === group);
    if (at > 0) list.splice(at - 1, 2, list[at]!, list[at - 1]!);
    return this.keep(list);
  }

  private keep(list: SavedPlace[]): boolean {
    try {
      this.store().setItem(KEY, JSON.stringify(list));
      return true;
    } catch { return false; }
  }
}

const FAILED = 'The times did not load. Trying again.';

/** nowhere: there is no stop to walk to. */
export type Answer = Trips | 'nowhere' | 'gone' | 'failed';

/** What stands under a saved place: the first trip there, or in a few words why there is none. */
export function nextText(answer: Answer | undefined, place: LatLon, situation: Situation, sources: Source[]): string {
  const { spot, now } = situation;
  if (!spot) return '';
  if (answer === undefined) return 'Looking for trips…';
  if (answer === 'failed') return FAILED;
  if (answer === 'gone') return 'This stop is not in our list any more';
  if (answer === 'nowhere') {
    const foot = walkMinutes(spot.at, place, 'Bus');
    return foot <= WALK_MIN ? `Walk there, ${foot} min` : 'No stops within 15 minutes’ walk of you';
  }
  const { rows: [first], slower } = tripRows(answer, situation), foot = walkAll(answer, spot);
  if (first) return `${first.verdict ? `${verdictText(first.verdict)}, ` : ''}there ${first.trip.about ? 'about ' : ''}${londonTime(first.thereAt, 'up')}${first.trip.isLive ? '' : ', scheduled'}`;
  if (slower > 0) return foot === undefined ? 'Walking is quicker' : `Walk there, ${foot} min`;
  if (now - answer.serverNow > ANSWER_LASTS_MS) return FAILED;
  if (foot !== undefined) return `Walk there, ${foot} min`;
  if (answer.lines.length === 0) return 'No direct trip from here';
  const open = answer.lines.filter(l => l.state !== 'Closed'), fine = new Set(sources.filter(s => s.state === 'ok').map(s => s.name));
  if (open.length === 0) return 'Closed now';
  return open.every(l => l.state === 'Followed' && fine.has(l.mode)) ? 'Nothing direct you can catch now' : 'Nothing in the live times now';
}
