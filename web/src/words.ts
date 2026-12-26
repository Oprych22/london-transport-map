import type { Closed, Details, Mode, Source } from './messages.ts';
import { GROUPS } from './lines.ts';

export function ago(ms: number): string {
  const sec = Math.max(0, Math.round(ms / 1000));
  return sec < 90 ? `${sec} s` : `${Math.round(sec / 60)} min`;
}

/**
 * How old a vehicle's data may be before it is shown as old. The Overground and the Elizabeth line are asked station by station once a minute, and TfL's
 * answer can be 90 s old when it comes, so at 2 minutes nothing is wrong with theirs. The same on the server: Motion.DimAfter.
 */
export const quietAfterMs = (mode?: Mode): number => (mode === 'Overground' || mode === 'Elizabeth' ? 180_000 : 120_000);

/** Whole minutes, rounded down, so nobody is told they have longer than they do. */
export function due(ms: number): string {
  const min = Math.floor(ms / 60_000);
  return min < 1 ? 'due' : `${min} min`;
}

/** How we know where it is. An estimate has a distance only when one was measured. */
export function howWeKnow(d: Pick<Details, 'how' | 'at' | 'errorM' | 'offRoute' | 'pretend' | 'text'> & { mode?: Mode }, now: number): string[] {
  const age = now - d.at, said: string[] = [];
  if (d.pretend) said.push('Pretend vehicle: made up, not a real one.');
  if (d.offRoute) said.push('Off its usual route.');
  if (age > quietAfterMs(d.mode)) said.push(`No update for ${ago(age)}.`);
  else if (d.how === 'gps' && d.mode === 'Bus' && !d.offRoute && !d.pretend) said.push(`Last reported ${ago(age)} ago by GPS, at the bar across the road. Most likely on the shaded stretch now.`);
  else if (d.how === 'gps') said.push(`GPS, ${ago(age)} ago.`);
  else said.push(`Estimated from ${d.text ? 'where the Tube says it is and its ' : ''}arrival times,${d.errorM ? ` within about ${d.errorM} m,` : ''} updated ${ago(age)} ago.`);
  return said;
}

export interface FilterText { name: string; modes: Mode[]; detail: string; trouble: boolean }

const part = (mode: Mode) => (mode === 'Dlr' ? 'DLR' : mode);

/** A button's words: how many are moving, or why there are none. */
export function filterTexts(sources: Source[], closed: Closed[], lines: { line: string; mode: Mode }[]): FilterText[] {
  const shut = new Set(closed.map(c => c.line));
  return GROUPS.map(({ name, modes }) => {
    const all = sources.filter(s => modes.includes(s.name)), mine = all.filter(s => s.state !== 'absent');
    const own = lines.filter(l => modes.includes(l.mode));
    const count = mine.reduce((sum, s) => sum + s.count, 0);
    if (own.length > 0 && own.every(l => shut.has(l.line))) return { name, modes, detail: 'closed', trouble: true };
    if (mine.length === 0) return { name, modes, detail: all.length > 0 ? 'not yet' : '', trouble: false };
    const bad = mine.filter(s => s.state !== 'ok');
    if (bad[0] && bad.length === mine.length && !(count > 0 && bad.some(s => s.state === 'degraded'))) return { name, modes, detail: bad[0].words ?? (bad.every(s => s.state === 'down') ? 'no data' : 'some missing'), trouble: true };
    if (bad.length > 0) {
      const which = bad.map(s => s.state === 'degraded' && s.words ? s.words : mine.length === 1 ? 'some missing' : (s.state === 'down' ? `no ${part(s.name)} data` : `some ${part(s.name)} missing`));
      return { name, modes, detail: [count.toLocaleString('en-GB'), ...which].join(', '), trouble: true };
    }
    const only = mine.length < all.length ? `, ${mine.map(s => part(s.name)).join(' and ')} only` : '';
    return { name, modes, detail: count.toLocaleString('en-GB') + only, trouble: false };
  });
}
