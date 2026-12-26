import type { Source } from './messages.ts';
import { nextText, type Answer } from './saved.ts';
import type { LatLon } from './verdict.ts';

/** What /api/home sends: see src/App/Api/HomeEndpoint.cs. Without lat its stop is not in our list any more. */
export interface HomePlace { group: string; label: string; name?: string; lat?: number; lon?: number }
export interface Home { serverNow: number; home: LatLon; places: HomePlace[]; sources: Source[] }

/** Each place with the words the phone has for it, starting from home. */
export function homeRows({ home, places, sources }: Home, answers: ReadonlyMap<string, Answer>, now: number): { label: string; text: string }[] {
  return places.map(({ group, label, lat, lon }) => {
    const answer = lat === undefined || lon === undefined ? 'gone' : answers.get(group);
    const marginMin = typeof answer === 'object' ? answer.marginMin : 0;
    return { label, text: nextText(answer, { lat: lat ?? home.lat, lon: lon ?? home.lon }, { now, marginMin, doubted: false, spot: { at: home, sure: true } }, sources) };
  });
}
