export interface Bounds { west: number; south: number; east: number; north: number }

/** The names ("z/x/y") of the base map's tiles in a border one tile wide around the view, nearest to its middle first. */
export function around({ west, south, east, north }: Bounds, zoom: number, finest: number): string[] {
  const z = Math.min(Math.floor(zoom), finest), count = 2 ** z;
  const across = (lon: number) => ((lon + 180) / 360) * count;
  const down = (lat: number) => ((1 - Math.asinh(Math.tan((lat * Math.PI) / 180)) / Math.PI) / 2) * count;
  const [left, right, top, bottom] = [across(west), across(east), down(north), down(south)].map(Math.floor) as [number, number, number, number];
  const middleX = (across(west) + across(east) - 1) / 2, middleY = (down(north) + down(south) - 1) / 2;
  const found: { name: string; far: number }[] = [];
  for (let x = Math.max(left - 1, 0); x <= Math.min(right + 1, count - 1); x++)
    for (let y = Math.max(top - 1, 0); y <= Math.min(bottom + 1, count - 1); y++)
      if (x < left || x > right || y < top || y > bottom) found.push({ name: `${z}/${x}/${y}`, far: Math.hypot(x - middleX, y - middleY) });
  return found.sort((a, b) => a.far - b.far).map(t => t.name);
}

/**
 * Keeps the base map's tiles, and fetches some before they are in sight. The map itself asks for a tile only when its edge is on the screen, and on a
 * phone away from home the answer takes 0.1 to 0.3 s: too late for a swipe (measured 2026-12-26).
 */
export class Tiles {
  private readonly kept = new Map<string, Promise<Uint8Array>>();

  constructor(private readonly fetchTile: (name: string) => Promise<Uint8Array>, private readonly most = 80) {}

  /** A copy: the map hands the bytes over to another thread, and they are gone here. */
  async get(name: string): Promise<Uint8Array> {
    return (await this.keep(name)).slice();
  }

  ahead(names: string[]): void {
    for (const name of names) this.keep(name).catch(() => { /* asked for again when it is in sight */ });
  }

  private keep(name: string): Promise<Uint8Array> {
    const tile = this.kept.get(name) ?? this.fetchTile(name);
    this.kept.delete(name); // last in the row again
    this.kept.set(name, tile);
    tile.catch(() => { if (this.kept.get(name) === tile) this.kept.delete(name); });
    if (this.kept.size > this.most) this.kept.delete(this.kept.keys().next().value!);
    return tile;
  }
}
