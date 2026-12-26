/* What the server sends. Short names because thousands of vehicles come at a time: see MapVehicle in src/App/Map/MapPicture.cs. */

export interface Vehicle {
  k: string;
  /** Trip. Changes when it turns round. */
  n: number;
  /** Route id. */
  r: string;
  /** Server time of the first point, ms. */
  t: number;
  /** Metres along the route, one point each step. */
  m: number[];
  how: 'gps' | 'est';
  /** When the data is from, ms. */
  at: number;
  /** Longitude and latitude, when it has left its route. */
  off?: [number, number];
  /** Metres along the route where GPS measured it, at `at`. It is drawn farther on, where it should be by now. */
  p?: number;
  /** How fast buses go on the road from there, m/s. */
  v?: number;
  /** Where it goes, only when that is not the end of its route. */
  to?: string;
}

/** Absent: there is no feed for it yet. */
export interface Source { name: Mode; state: 'ok' | 'degraded' | 'down' | 'absent'; count: number; words?: string }
export interface Closed { line: string; words?: string }

export type Message =
  | { type: 'full' | 'update'; serverNow: number; pretend?: boolean; network?: string; stepSec: number; vehicles: Vehicle[] }
  | { type: 'gone'; serverNow: number; keys: string[] }
  | { type: 'sources'; serverNow: number; sources: Source[]; closed: Closed[]; note?: string }
  | { type: 'time'; serverNow: number; id: number };

/** What the browser sends: the part of the map it shows as west, south, east, north, and the vehicle that is open. */
export interface Look { type: 'view'; bbox: [number, number, number, number]; zoom: number; chosen?: string }

export type Mode = 'Tube' | 'Dlr' | 'Overground' | 'Elizabeth' | 'Tram' | 'Bus' | 'RiverBus' | 'CableCar';

export interface RouteInfo { id: string; line: string; mode: Mode; to: string; length: number; shape: string }
export interface Station { name: string; mode: Mode; lat: number; lon: number; group: string }

export interface Details {
  key: string; line: string; mode: Mode; to: string; how: 'gps' | 'est'; at: number; serverNow: number;
  /** Placed by what the Tube says about where it is, and not by times alone. */
  text?: boolean;
  offRoute?: boolean; pretend?: boolean; errorM?: number;
  next: { name: string; at: number }[];
}
