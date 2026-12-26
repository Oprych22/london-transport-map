import type { Stop } from './board.ts';

/** The answer, or the status when it is not a good one; 0 when nothing came. */
export async function json<T>(address: string): Promise<T | number> {
  try {
    const answer = await fetch(address, { signal: AbortSignal.timeout(12_000) });
    return answer.ok ? await answer.json() as T : answer.status;
  } catch { return 0; }
}

export interface StopsIn { stops: Stop[]; /** Some part was still too full after the last halving, so stops are missing. */ cut: boolean }

/** The server gives 200 at most: a fuller box is asked for in halves, west and east, then south and north, up to 16 parts. The status when that fails. */
export async function stopsIn([west, south, east, north]: [number, number, number, number], halvings = 4): Promise<StopsIn | number> {
  const answer = await json<{ stops: Stop[]; more: boolean }>(`/api/stops?bbox=${west},${south},${east},${north}`);
  if (typeof answer === 'number') return answer;
  if (!answer.more || halvings === 0) return { stops: answer.stops, cut: answer.more };
  const upright = halvings % 2 === 0, middle = Number(((upright ? west + east : south + north) / 2).toFixed(5));
  const halves = await Promise.all([stopsIn(upright ? [west, south, middle, north] : [west, south, east, middle], halvings - 1),
    stopsIn(upright ? [middle, south, east, north] : [west, middle, east, north], halvings - 1)]);
  const failed = halves.find(h => typeof h === 'number');
  if (failed !== undefined) return failed;
  const parts = halves as StopsIn[];
  return { stops: [...new Map(parts.flatMap(p => p.stops).map(s => [s.id, s])).values()], cut: parts.some(p => p.cut) };
}
