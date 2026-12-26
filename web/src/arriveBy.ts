/* London's clock, whatever zone the phone is set to. */

const MIN = 60_000, HOUR = 3_600_000, DAY = 24 * HOUR;
const PARTS = new Intl.DateTimeFormat('en-GB', { timeZone: 'Europe/London', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });

function london(at: number): { day: number; clock: string } {
  const part = Object.fromEntries(PARTS.formatToParts(at).map(p => [p.type, p.value]));
  return { day: Date.UTC(Number(part.year), Number(part.month) - 1, Number(part.day)), clock: `${part.hour}:${part.minute}` };
}

/** The next time that clocks in London show "09:30". Skipped by the change to summer time, it is an hour later, as a clock that nobody changed would have it. */
export function arriveByAt(text: string, now: number): number {
  const [, hours, minutes] = /^(\d\d):(\d\d)$/.exec(text) ?? [];
  if (hours === undefined || Number(hours) > 23 || Number(minutes) > 59) return NaN;
  const today = london(now).day;
  for (const day of [today, today + DAY]) {
    const inWinter = day + Number(hours) * HOUR + Number(minutes) * MIN;
    const right = [inWinter - HOUR, inWinter].filter(at => { const l = london(at); return l.day === day && l.clock === text; });
    const next = (right.length > 0 ? right : [inWinter]).find(at => at > now);
    if (next !== undefined) return next;
  }
  return NaN;
}

/** Up for arriving, down for what must be reached. */
export const londonTime = (at: number, round: 'up' | 'down'): string => london((round === 'up' ? Math.ceil(at / MIN) : Math.floor(at / MIN)) * MIN).clock;

export const isTomorrow = (at: number, now: number): boolean => london(at).day > london(now).day;
