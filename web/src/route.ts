export type LonLat = [number, number];

/** Google's polyline format with 5 decimals. */
export function decode(text: string): LonLat[] {
  const points: LonLat[] = [];
  let at = 0, lat = 0, lon = 0;
  const step = () => {
    let value = 0, shift = 0, part: number;
    do {
      part = text.charCodeAt(at++) - 63;
      value |= (part & 31) << shift;
      shift += 5;
    } while (part >= 32);
    return value & 1 ? ~(value >> 1) : value >> 1;
  };
  while (at < text.length) {
    lat += step();
    lon += step();
    points.push([lon / 1e5, lat / 1e5]);
  }
  return points;
}

/** Longitude and latitude to the map's own square, 0 to 1 each way. */
export const flat = ([lon, lat]: LonLat): [number, number] =>
  [(lon + 180) / 360, 0.5 - Math.log(Math.tan(Math.PI / 4 + (lat * Math.PI) / 360)) / (2 * Math.PI)];

/** The way back from flat. */
export const round = ([x, y]: [number, number]): LonLat => [x * 360 - 180, (Math.atan(Math.sinh(Math.PI * (1 - 2 * y))) * 180) / Math.PI];

/** A route's shape on the flat map, looked up by the server's metres. */
export class Track {
  /** x, y, x, y ... */
  readonly points: Float64Array;
  private readonly along: Float64Array;

  constructor(shape: LonLat[], readonly length: number) {
    this.points = new Float64Array(shape.length * 2);
    this.along = new Float64Array(shape.length);
    shape.forEach((point, i) => {
      const [x, y] = flat(point);
      this.points[i * 2] = x;
      this.points[i * 2 + 1] = y;
      if (i > 0) this.along[i] = this.along[i - 1]! + Math.hypot(x - this.points[i * 2 - 2]!, y - this.points[i * 2 - 1]!);
    });
    // Rounded points add up to a slightly different length than the server's.
    const scale = length / (this.along[shape.length - 1] || 1);
    for (let i = 0; i < shape.length; i++) this.along[i]! *= scale;
  }

  /** The last corner at or before this distance. */
  private corner(metres: number): number {
    let low = 0, high = this.along.length - 2;
    while (low < high) {
      const middle = (low + high + 1) >> 1;
      if (this.along[middle]! <= metres) low = middle; else high = middle - 1;
    }
    return low;
  }

  at(metres: number): [number, number] {
    const m = Math.min(Math.max(metres, 0), this.length), i = this.corner(m);
    const from = this.along[i]!, long = this.along[i + 1]! - from;
    const share = long > 0 ? Math.min((m - from) / long, 1) : 0;
    const p = this.points, x = p[i * 2]!, y = p[i * 2 + 1]!;
    return [x + (p[i * 2 + 2]! - x) * share, y + (p[i * 2 + 3]! - y) * share];
  }

  /** The piece between two distances with its corners: x, y, x, y ... */
  part(from: number, to: number): number[] {
    const start = Math.max(from, 0), end = Math.min(to, this.length);
    const piece = this.at(start);
    const line: number[] = [piece[0], piece[1]];
    for (let i = this.corner(start) + 1; i < this.along.length && this.along[i]! < end; i++)
      if (this.along[i]! > start) line.push(this.points[i * 2]!, this.points[i * 2 + 1]!);
    line.push(...this.at(end));
    return line;
  }
}

/** Further than this from every line drawn, in metres, is a way of its own. The two directions are up to 50 m apart in places. */
const APART = 50;
/** A piece is carried on to within JOINED of the drawn line so that they meet, but no more than REACH. */
const JOINED = 10, REACH = 200;

/** The parts of these shapes that run well away from the drawn ones: a loop used in one direction only, such as the trams' in Croydon. Each once. */
export function apart(shapes: LonLat[][], drawn: LonLat[][]): LonLat[][] {
  const lines = new Nearby(), pieces: LonLat[][] = [];
  drawn.forEach(line => lines.add(line));
  for (const shape of shapes) {
    const off = shape.map(point => lines.away(point)), found: LonLat[][] = [];
    for (let i = 0; i < shape.length; i++) {
      if (off[i]! <= APART) continue;
      let from = i, to = i;
      while (to + 1 < shape.length && off[to + 1]! > APART) to++;
      i = to;
      for (let gone = 0; from > 0 && off[from]! > JOINED && gone < REACH; from--) gone += between(shape[from]!, shape[from - 1]!);
      for (let gone = 0; to + 1 < shape.length && off[to]! > JOINED && gone < REACH; to++) gone += between(shape[to]!, shape[to + 1]!);
      found.push(shape.slice(from, to + 1));
    }
    pieces.push(...found);
    found.forEach(piece => lines.add(piece));
  }
  return pieces;
}

const NORTH = 111_195, EAST = NORTH * Math.cos((51.5 * Math.PI) / 180); // metres in a degree, in London
const between = (a: LonLat, b: LonLat) => Math.hypot((a[0] - b[0]) * EAST, (a[1] - b[1]) * NORTH);

/** Lines by the squares they pass, so that a point is only measured against what is near it: all against all took seconds. */
class Nearby {
  private static readonly SQUARE = 200; // metres
  private readonly squares = new Map<number, [number, number, number, number][]>();
  private static key(x: number, y: number): number { return x * 1e6 + y; }

  add(line: LonLat[]): void {
    const square = (metres: number) => Math.floor(metres / Nearby.SQUARE);
    for (let i = 1; i < line.length; i++) {
      const ax = line[i - 1]![0] * EAST, ay = line[i - 1]![1] * NORTH, bx = line[i]![0] * EAST, by = line[i]![1] * NORTH;
      for (let x = square(Math.min(ax, bx) - APART); x <= square(Math.max(ax, bx) + APART); x++)
        for (let y = square(Math.min(ay, by) - APART); y <= square(Math.max(ay, by) + APART); y++) {
          const key = Nearby.key(x, y), here = this.squares.get(key);
          if (here) here.push([ax, ay, bx, by]); else this.squares.set(key, [[ax, ay, bx, by]]);
        }
    }
  }

  /** Metres from a point to the nearest line, or to the first within JOINED, as nearer makes no difference; Infinity when further than APART. */
  away([lon, lat]: LonLat): number {
    const x = lon * EAST, y = lat * NORTH;
    let best = Infinity;
    for (const [ax, ay, bx, by] of this.squares.get(Nearby.key(Math.floor(x / Nearby.SQUARE), Math.floor(y / Nearby.SQUARE))) ?? []) {
      const dx = bx - ax, dy = by - ay;
      const share = Math.min(Math.max(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy || 1), 0), 1);
      best = Math.min(best, Math.hypot(ax + dx * share - x, ay + dy * share - y));
      if (best <= JOINED) return best;
    }
    return best > APART ? Infinity : best;
  }
}
