import type { Mode } from './messages.ts';

export const INK = '#1B2430', TABLE = '#E3E8EC', STREET = '#FFFFFF', THAMES = '#A9C0D0', BUS_RED = '#C8152B';

/** `metres`: a full train, from Wikipedia's London Underground rolling stock table (read 2026-12-25). Lines without one have no source yet. */
interface Line { name: string; colour: string; metres?: number; cars?: number }

const LINES: Record<string, Line> = {
  bakerloo: { name: 'Bakerloo', colour: '#B36305', metres: 114, cars: 7 },
  central: { name: 'Central', colour: '#E32017', metres: 133, cars: 8 },
  circle: { name: 'Circle', colour: '#FFD300', metres: 117.5, cars: 7 },
  district: { name: 'District', colour: '#00782A', metres: 117.5, cars: 7 },
  'hammersmith-city': { name: 'Hammersmith & City', colour: '#F3A9BB', metres: 117.5, cars: 7 },
  jubilee: { name: 'Jubilee', colour: '#8A9196', metres: 126, cars: 8 },
  metropolitan: { name: 'Metropolitan', colour: '#9B0056', metres: 134, cars: 8 },
  northern: { name: 'Northern', colour: '#111111', metres: 108, cars: 6 },
  piccadilly: { name: 'Piccadilly', colour: '#003688' },
  victoria: { name: 'Victoria', colour: '#0098D4', metres: 133, cars: 8 },
  'waterloo-city': { name: 'Waterloo & City', colour: '#95CDBA', metres: 66.5, cars: 4 },
  dlr: { name: 'DLR', colour: '#00A4A7' },
  elizabeth: { name: 'Elizabeth line', colour: '#6950A1' },
  liberty: { name: 'Liberty', colour: '#61686B' },
  lioness: { name: 'Lioness', colour: '#FFA600' },
  mildmay: { name: 'Mildmay', colour: '#006FE6' },
  suffragette: { name: 'Suffragette', colour: '#18A95D' },
  weaver: { name: 'Weaver', colour: '#9B0058' },
  windrush: { name: 'Windrush', colour: '#DC241F' },
  tram: { name: 'Tram', colour: '#6F9C12' },
  'london-cable-car': { name: 'Cable car', colour: '#7A6A5B' },
  'woolwich-ferry': { name: 'Woolwich Ferry', colour: '#1F5673' },
};

export function lineOf(id: string, mode: Mode): Line {
  return LINES[id] ?? { name: id.toUpperCase(), colour: mode === 'RiverBus' ? '#1F5673' : BUS_RED };
}

/** What one filter button shows and hides. The cable car has no positions, only a status. */
export const GROUPS: { name: string; modes: Mode[] }[] = [
  { name: 'Tube', modes: ['Tube'] },
  { name: 'Bus', modes: ['Bus'] },
  { name: 'Rail', modes: ['Dlr', 'Overground', 'Elizabeth'] },
  { name: 'Tram', modes: ['Tram'] },
  { name: 'Boat', modes: ['RiverBus'] },
];
