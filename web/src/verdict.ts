import type { Mode } from './messages.ts';

const EARTH_M = 6_371_000, DETOUR = 1.3, WALK_M_PER_MIN = 80, FUTURE_SEC = 60;
/** Minutes from the street to where it leaves. */
const ACCESS_MIN: Record<Mode, number> = { Tube: 3, Dlr: 3, Overground: 3, Elizabeth: 3, CableCar: 3, Tram: 1, RiverBus: 1, Bus: 0 };

export interface LatLon { lat: number; lon: number }
export type Verdict = { kind: 'leave-in'; minutes: number } | { kind: 'go-now' } | { kind: 'too-late' } | { kind: 'not-sure' };

/** Whole minutes, rounded up. A straight line with an allowance for streets: it does not know about rivers and railways. */
export function walkMinutes(from: LatLon, to: LatLon, mode: Mode): number {
  const walk = Math.round(metres(from, to) * DETOUR); // whole metres, so that exactly 13 minutes does not become 14
  return Math.ceil(walk / WALK_M_PER_MIN) + ACCESS_MIN[mode];
}

/** Times are in ms on the server's clock (Clock.now), not the phone's. */
export function verdict(a: { leavesAt: number; asOf: number; now: number; walkMin: number; marginMin: number; maxAgeSec: number }): Verdict {
  if (![a.leavesAt, a.asOf, a.now, a.walkMin, a.marginMin, a.maxAgeSec].every(Number.isFinite)) return { kind: 'not-sure' };
  const ageSec = (a.now - a.asOf) / 1000;
  if (ageSec > a.maxAgeSec || ageSec < -FUTURE_SEC) return { kind: 'not-sure' };
  const slack = Math.floor((a.leavesAt - a.now) / 60_000) - a.walkMin;
  if (slack < 0) return { kind: 'too-late' };
  const minutes = Math.floor(slack - a.marginMin);
  return minutes >= 1 ? { kind: 'leave-in', minutes } : { kind: 'go-now' };
}

export function metres(from: LatLon, to: LatLon): number {
  const rad = Math.PI / 180;
  const h = Math.sin((to.lat - from.lat) * rad / 2) ** 2
    + Math.cos(from.lat * rad) * Math.cos(to.lat * rad) * Math.sin((to.lon - from.lon) * rad / 2) ** 2;
  return 2 * EARTH_M * Math.asin(Math.sqrt(Math.min(1, h)));
}
