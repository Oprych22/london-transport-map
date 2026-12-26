import { afterEach, expect, test } from 'vitest';
import { arriveByAt, isTomorrow, londonTime } from '../src/arriveBy.ts';

declare const process: { env: Record<string, string | undefined> };

const at = (iso: string) => Date.parse(iso), home = process.env.TZ;
afterEach(() => { if (home === undefined) delete process.env.TZ; else process.env.TZ = home; });

// The phone can be set to any zone: the time is London's.
for (const zone of ['Europe/London', 'America/New_York']) {
  const inZone = (name: string, run: () => void) => test(`${name} (phone in ${zone})`, () => {
    process.env.TZ = zone;
    expect(new Date(at('2027-01-05T12:00:00Z')).getHours()).toBe(zone === 'Europe/London' ? 12 : 7); // the zone is really set
    run();
  });

  inZone('a time still to come is today, and one gone by is tomorrow', () => {
    expect(arriveByAt('09:30', at('2027-01-05T08:50:00Z'))).toBe(at('2027-01-05T09:30:00Z'));
    expect(arriveByAt('00:20', at('2027-01-05T23:50:00Z'))).toBe(at('2027-01-06T00:20:00Z'));
    expect(arriveByAt('09:30', at('2027-01-05T09:31:00Z'))).toBe(at('2027-01-06T09:30:00Z'));
  });

  inZone('in summer it is summer time', () => {
    expect(arriveByAt('09:30', at('2027-07-05T07:50:00Z'))).toBe(at('2027-07-05T08:30:00Z'));
    expect(arriveByAt('00:20', at('2027-07-05T22:50:00Z'))).toBe(at('2027-07-05T23:20:00Z'));
  });

  inZone('a time that the clocks skip is the one an hour later', () => {
    const skipped = arriveByAt('01:30', at('2027-03-28T00:10:00Z'));
    expect(skipped).toBe(at('2027-03-28T01:30:00Z'));
    expect(londonTime(skipped, 'down')).toBe('02:30');
  });

  inZone('a time that comes twice is the first one still ahead', () => {
    expect(arriveByAt('01:30', at('2027-10-30T23:50:00Z'))).toBe(at('2027-10-31T00:30:00Z'));
    expect(arriveByAt('01:30', at('2027-10-31T00:40:00Z'))).toBe(at('2027-10-31T01:30:00Z'));
    expect(arriveByAt('01:30', at('2027-10-31T01:40:00Z'))).toBe(at('2027-11-01T01:30:00Z'));
  });

  inZone('shown in London, rounded the careful way', () => {
    expect(londonTime(at('2027-01-05T09:20:10Z'), 'up')).toBe('09:21');
    expect(londonTime(at('2027-01-05T09:20:00Z'), 'up')).toBe('09:20');
    expect(londonTime(at('2027-01-05T09:20:59Z'), 'down')).toBe('09:20');
    expect(londonTime(at('2027-01-05T23:59:30Z'), 'up')).toBe('00:00');
  });

  inZone('says when it is another day', () => {
    expect(isTomorrow(at('2027-07-05T23:20:00Z'), at('2027-07-05T22:50:00Z'))).toBe(true);
    expect(isTomorrow(at('2027-07-05T22:55:00Z'), at('2027-07-05T22:50:00Z'))).toBe(false);
  });
}

test('no time is no instant', () => { for (const text of ['', '9', '25:00', '10:60', 'ab:cd']) expect(arriveByAt(text, 0)).toBeNaN(); });
