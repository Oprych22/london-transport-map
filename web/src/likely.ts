/*
 * How sure we are of a measured bus, from what buses did on 26 December 2026 (README.md).
 * Each holds about 9 times in 10, on slow roads and on fast ones. Set on one part of a recording and checked on another.
 */

/** After so many seconds, 9 in 10 buses had gone no farther than so many metres from where they last reported, on a road where they do 4 m/s. None had gone back. */
const REACH: [sec: number, metres: number][] = [[0, 0], [12, 133], [17, 170], [22, 213], [27, 248], [35, 300], [45, 355], [60, 440], [90, 600]];
const USUAL_MPS = 4;

/** mps: how fast buses go on that road. */
export function reachOf(ageMs: number, mps = USUAL_MPS): number {
  const sec = Math.max(ageMs / 1000, 0), i = REACH.findIndex(([s]) => s >= sec), byRoad = 0.22 + 0.185 * mps;
  if (i < 0) return REACH.at(-1)![1] * byRoad;
  if (i === 0) return 0;
  const [s0, m0] = REACH[i - 1]!, [s1, m1] = REACH[i]!;
  return (m0 + ((m1 - m0) * (sec - s0)) / (s1 - s0)) * byRoad;
}

/** When a bus expected in so long will come, in whole minutes. The farther off, the wider. */
export function rangeOf(expectedMs: number): [from: number, to: number] {
  const sec = expectedMs / 1000, ahead = Math.max(sec, 0);
  return [Math.max(0, Math.floor((sec - 15 - 0.2 * ahead) / 60)), Math.max(1, Math.ceil((sec + 30 + 0.15 * ahead) / 60))];
}

export function rangeText(expectedMs: number): string {
  const [from, to] = rangeOf(expectedMs);
  return from > 0 ? `${from} to ${to} min` : `within ${to} min`;
}
