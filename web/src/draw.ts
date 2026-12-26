import type { Fleet, Place } from './animate.ts';
import { BUS_RED, INK, TABLE, lineOf } from './lines.ts';
import { reachOf } from './likely.ts';
import type { Mode, Vehicle } from './messages.ts';
import { choose, type Box, type Label } from './labels.ts';
import { flat, type Track } from './route.ts';

export interface Route { line: string; mode: Mode; to: string; track: Track }
export interface View { x: number; y: number; scale: number; zoom: number; width: number; height: number; metresPerPixel: number }
export interface Scene { fleet: Fleet; routes: Map<string, Route>; modes: ReadonlySet<Mode>; selected?: string; calm?: boolean; /** Where the map has written names: these win. */ names?: Box[] }
interface Drawn { key: string; points: number[]; reach: number }

export const HOLLOW_FROM = 14;
const LABEL_FONT = '600 15px "Fira Sans Extra Condensed"';
const BUS_M = 11, STAND_IN_M = 120;
const smooth = (zoom: number, z0: number, v0: number, z1: number, v1: number) => v0 + (v1 - v0) * Math.min(Math.max((zoom - z0) / (z1 - z0), 0), 1);

/**
 * Draws the vehicles on a canvas over the map. A map layer would cut the points into tiles in another thread for each frame, which
 * thousands of moving points do not survive at 30 a second, and could not bend a train round a corner.
 */
export class Painter {
  private readonly pen: CanvasRenderingContext2D;
  private drawn: Drawn[] = [];
  private labels: Omit<Label, 'first'>[] = [];
  private labelled: ReadonlySet<string> = new Set();
  private readonly widths = new Map<string, number>();

  constructor(private readonly canvas: HTMLCanvasElement) {
    this.pen = canvas.getContext('2d')!;
  }

  draw(view: View, scene: Scene, now: number): void {
    const { canvas, pen } = this;
    const ratio = Math.min(devicePixelRatio, 2);
    if (canvas.width !== Math.round(view.width * ratio) || canvas.height !== Math.round(view.height * ratio)) {
      canvas.width = Math.round(view.width * ratio);
      canvas.height = Math.round(view.height * ratio);
    }
    pen.setTransform(ratio, 0, 0, ratio, 0, 0);
    pen.clearRect(0, 0, view.width, view.height);
    this.drawn = [];
    this.labels = [];

    const chosen = scene.selected === undefined ? undefined : scene.fleet.get(scene.selected);
    const chosenLine = chosen && scene.routes.get(chosen.r)?.line;
    const dots = new Path2D();
    const buses: (() => void)[] = [], trains: (() => void)[] = [];
    for (const key of scene.fleet.keys()) {
      const place = scene.fleet.place(key, now);
      const route = place && scene.routes.get(place.vehicle.r);
      if (!route || !scene.modes.has(route.mode)) continue;
      const [x, y] = this.spot(view, place, route.track);
      // The chosen one is kept however far out: the map is moved to it.
      if (key !== scene.selected && (x < -200 || y < -200 || x > view.width + 200 || y > view.height + 200)) continue;
      const alpha = (scene.calm ? 1 : place.fade) * (place.quiet ? 0.4 : 1) * (chosenLine !== undefined && route.line !== chosenLine ? 0.25 : 1);
      if (route.mode !== 'Bus' && !place.vehicle.off) trains.push(() => this.train(view, place, route, alpha));
      else if (view.zoom >= 13 || key === scene.selected || route.mode !== 'Bus') buses.push(() => this.bus(view, place, route, x, y, alpha));
      else {
        const r = smooth(view.zoom, 10, 1, 13, 2.6);
        this.drawn.push({ key, points: [x, y], reach: r });
        if (alpha === 1) dots.rect(x - r, y - r, r * 2, r * 2);
        else {
          pen.globalAlpha = alpha;
          pen.fillStyle = BUS_RED;
          pen.fillRect(x - r, y - r, r * 2, r * 2);
        }
      }
    }
    pen.globalAlpha = 1;
    pen.fillStyle = BUS_RED;
    pen.fill(dots);
    if (chosen) this.likely(view, scene, now, scene.selected!);
    if (chosen) this.wayAhead(view, scene, now, scene.selected!);
    for (const draw of buses) draw();
    for (const draw of trains) draw();
    this.write(scene);
    pen.globalAlpha = 1;
    this.ring(view, scene);
  }

  /** What is drawn within reach of a point, nearest first; only what is about as near as the nearest. */
  pick(x: number, y: number, within: number): string[] {
    const near = this.drawn.map(d => ({ key: d.key, distance: Math.max(0, away(d.points, x, y) - d.reach) }))
      .filter(d => d.distance <= within).sort((a, b) => a.distance - b.distance);
    return near.filter(d => d.distance <= near[0]!.distance + 6).slice(0, 8).map(d => d.key);
  }

  where(key: string): [number, number] | undefined {
    const points = this.drawn.find(d => d.key === key)?.points;
    if (!points) return undefined;
    const middle = Math.floor(points.length / 4) * 2;
    return [points[middle]!, points[middle + 1]!];
  }

  private spot(view: View, place: Place, track: Track): [number, number] {
    const [x, y] = place.vehicle.off ? flat(place.vehicle.off) : track.at(place.metres);
    return [(x - view.x) * view.scale + view.width / 2, (y - view.y) * view.scale + view.height / 2];
  }

  private line(view: View, track: Track, from: number, to: number): number[] {
    const points = track.part(from, to);
    for (let i = 0; i < points.length; i += 2) {
      points[i] = (points[i]! - view.x) * view.scale + view.width / 2;
      points[i + 1] = (points[i + 1]! - view.y) * view.scale + view.height / 2;
    }
    return points;
  }

  private stroke(points: number[], colour: string, width: number, dash: number[] = []): void {
    const { pen } = this;
    pen.beginPath();
    pen.moveTo(points[0]!, points[1]!);
    for (let i = 2; i < points.length; i += 2) pen.lineTo(points[i]!, points[i + 1]!);
    pen.setLineDash(dash);
    pen.strokeStyle = colour;
    pen.lineWidth = width;
    pen.stroke();
    pen.setLineDash([]);
  }

  /** A bus, or anything that has left its route: there is no track to bend it along. */
  private bus(view: View, place: Place, route: Route, x: number, y: number, alpha: number): void {
    const { pen } = this, { vehicle } = place;
    const long = Math.max(smooth(view.zoom, 13, 9, 14.5, 20), BUS_M / view.metresPerPixel);
    const wide = Math.max(smooth(view.zoom, 13, 5, 14.5, 10), 2.6 / view.metresPerPixel);
    const [ax, ay] = route.track.at(place.metres - 8), [bx, by] = route.track.at(place.metres + 8);
    this.drawn.push({ key: vehicle.k, points: [x, y], reach: wide / 2 });
    pen.save();
    pen.globalAlpha = alpha;
    pen.translate(x, y);
    pen.rotate(Math.atan2(by - ay, bx - ax));
    const shape = (gap: number) => {
      const l = long / 2 - gap, w = wide / 2 - gap, nose = Math.min(wide * 0.55, long / 2);
      pen.beginPath();
      pen.moveTo(-l, -w);
      pen.lineTo(l - nose, -w);
      pen.lineTo(l, 0);
      pen.lineTo(l - nose, w);
      pen.lineTo(-l, w);
      pen.closePath();
    };
    shape(0);
    pen.lineJoin = 'round';
    pen.strokeStyle = '#fff';
    pen.lineWidth = 2.5;
    pen.stroke();
    pen.fillStyle = lineOf(route.line, route.mode).colour;
    pen.fill();
    if (vehicle.how === 'est' && view.zoom >= HOLLOW_FROM) {
      shape(wide * 0.24);
      pen.fillStyle = '#fff';
      pen.fill();
    }
    pen.restore();
    if (vehicle.off) this.circle(x, y, long * 0.8, [4, 3], alpha);
    if (view.zoom >= 15) this.label(lineOf(route.line, route.mode).name, x, y - (Math.abs(by - ay) * long + Math.abs(bx - ax) * wide) / 2 / (Math.hypot(bx - ax, by - ay) || 1) - 4, alpha, vehicle.k);
  }

  private train(view: View, place: Place, route: Route, alpha: number): void {
    const { pen } = this, line = lineOf(route.line, route.mode);
    const boat = route.mode === 'RiverBus', tram = route.mode === 'Tram';
    // The place is the middle of the train, so at a station it fills the platform. No length known: a plain fixed size.
    const long = Math.max((line.metres ?? (boat || tram ? 32 : STAND_IN_M)) / view.metresPerPixel, smooth(view.zoom, 10, 8, 14, 20));
    const wide = Math.max(smooth(view.zoom, 10, 4.5, 14.5, 11), 2.8 / view.metresPerPixel);
    const half = (long * view.metresPerPixel) / 2, nose = wide * 0.45 * view.metresPerPixel;
    // Near the end of the line the train stands wholly on it.
    const middle = Math.min(Math.max(place.metres, half), Math.max(route.track.length - half, half));
    const body = this.line(view, route.track, middle - half, middle + half - nose);
    const tip = this.line(view, route.track, middle + half - nose, middle + half);
    this.drawn.push({ key: place.vehicle.k, points: body, reach: wide / 2 });
    pen.globalAlpha = alpha;
    pen.lineJoin = 'round';
    const [tx, ty] = tip.slice(-2) as [number, number], [bx, by] = body.slice(-2) as [number, number];
    const angle = Math.atan2(ty - by, tx - bx);
    const front = (w: number, reach: number, colour: string) => {
      pen.beginPath();
      pen.moveTo(bx - Math.sin(angle) * w, by + Math.cos(angle) * w);
      pen.lineTo(bx + Math.cos(angle) * reach, by + Math.sin(angle) * reach);
      pen.lineTo(bx + Math.sin(angle) * w, by - Math.cos(angle) * w);
      pen.closePath();
      pen.fillStyle = colour;
      pen.fill();
    };
    const rim = wide > 7 ? 1.25 : 0.8;
    // Butt ends: one pixel of outline is added by drawing the back a little longer.
    const back = this.line(view, route.track, middle - half - rim * view.metresPerPixel, middle - half + rim * view.metresPerPixel);
    this.stroke([...back.slice(0, 2), ...body], INK, wide + rim * 2);
    front(wide / 2 + rim, wide * 0.45 + rim * 2, INK);
    this.stroke(body, line.colour, wide);
    front(wide / 2, wide * 0.45, line.colour);
    if (view.zoom >= HOLLOW_FROM && place.vehicle.how === 'est') {
      const gap = wide * 0.25 * view.metresPerPixel;
      const inside = this.line(view, route.track, middle - half + gap, middle + half - nose - gap * 0.3);
      const length = long - wide * 0.45 - wide * 0.33, car = line.cars ? length / line.cars : 0;
      this.stroke(inside, '#fff', wide * 0.5, car > 6 ? [car - 1.5, 1.5] : []);
    }
    if (view.zoom >= 14) {
      const at = Math.max(Math.floor(body.length / 4) * 2, 2), dx = body[at]! - body[at - 2]!, dy = body[at + 1]! - body[at - 1]!;
      const x = (body[0]! + bx) / 2, y = (body[1]! + by) / 2;
      // Beside a train that runs up the screen, above one that runs across.
      if (Math.abs(dy) > Math.abs(dx)) this.label(line.name, Math.max(body[at]!, x) + wide / 2 + 6, y + 5, alpha, place.vehicle.k, 'left');
      else this.label(line.name, x, Math.min(y, body[at + 1]!) - wide / 2 - 6, alpha, place.vehicle.k);
    }
  }

  /** Kept until all vehicles are drawn: which labels fit is known only then. */
  private label(text: string, x: number, y: number, alpha: number, key: string, align: CanvasTextAlign = 'center'): void {
    let width = this.widths.get(text);
    if (width === undefined) {
      this.pen.font = LABEL_FONT;
      this.widths.set(text, width = this.pen.measureText(text).width);
    }
    const left = align === 'left' ? x : x - width / 2;
    this.labels.push({ key, text, x, y, alpha, align, box: [left, y - 12, left + width, y + 3] });
  }

  private write(scene: Scene): void {
    const { pen } = this, chosen = choose(this.labels.map(l => ({ ...l, first: l.key === scene.selected })), scene.names ?? [], this.labelled);
    this.labelled = new Set(chosen.map(l => l.key));
    pen.font = LABEL_FONT;
    pen.lineJoin = 'round';
    pen.lineWidth = 3.5;
    pen.strokeStyle = TABLE;
    pen.fillStyle = INK;
    for (const { text, x, y, alpha, align } of chosen) {
      pen.globalAlpha = alpha;
      pen.textAlign = align;
      pen.strokeText(text, x, y);
      pen.fillText(text, x, y);
    }
  }

  /** The chosen bus only: a bar where it last reported, and the stretch of road where it most likely is by now. */
  private likely(view: View, scene: Scene, now: number, key: string): void {
    const place = scene.fleet.place(key, now), route = place && scene.routes.get(place.vehicle.r), from = place?.vehicle.p;
    if (!route || from === undefined || place.vehicle.how !== 'gps' || place.vehicle.off || place.quiet) return;
    const { pen } = this, wide = Math.max(18, 14 / view.metresPerPixel);
    const road = this.line(view, route.track, from, Math.max(from + reachOf(now - place.vehicle.at, place.vehicle.v), place.metres));
    pen.lineJoin = 'round';
    pen.globalAlpha = 0.3;
    this.stroke(road, BUS_RED, wide);
    pen.globalAlpha = 1;
    const [x0, y0, x1, y1] = this.line(view, route.track, from - 5, from + 5) as [number, number, number, number], [x, y] = road as [number, number];
    const long = Math.hypot(x1 - x0, y1 - y0) || 1, dx = (-(y1 - y0) / long) * (wide / 2 + 3), dy = ((x1 - x0) / long) * (wide / 2 + 3);
    const bar = [x - dx, y - dy, x + dx, y + dy];
    this.stroke(bar, '#fff', 7);
    this.stroke(bar, INK, 4);
  }

  private wayAhead(view: View, scene: Scene, now: number, key: string): void {
    const place = scene.fleet.place(key, now), route = place && scene.routes.get(place.vehicle.r);
    if (!route || place.vehicle.off) return; // off its route, nobody knows the way
    const way = this.line(view, route.track, place.metres, route.track.length);
    this.pen.lineJoin = 'round';
    this.stroke(way, INK, 7);
    this.stroke(way, lineOf(route.line, route.mode).colour, 4);
  }

  private ring(view: View, scene: Scene): void {
    const at = scene.selected === undefined ? undefined : this.where(scene.selected);
    const vehicle: Vehicle | undefined = scene.selected === undefined ? undefined : scene.fleet.get(scene.selected);
    if (!at || !vehicle || vehicle.off || (view.zoom >= HOLLOW_FROM && scene.routes.get(vehicle.r)?.mode !== 'Bus')) return; // a long train stands out by itself
    this.circle(at[0], at[1], Math.max(22, view.zoom >= 15 ? 28 : 0), [], 1);
  }

  private circle(x: number, y: number, r: number, dash: number[], alpha: number): void {
    const { pen } = this;
    pen.globalAlpha = alpha;
    for (const [colour, width] of [['#fff', 5], [INK, 2.5]] as const) {
      pen.beginPath();
      pen.arc(x, y, r, 0, Math.PI * 2);
      pen.setLineDash(colour === INK ? dash : []);
      pen.strokeStyle = colour;
      pen.lineWidth = width;
      pen.stroke();
    }
    pen.setLineDash([]);
  }
}

/** Distance from a point to a line of points. */
export function away(points: number[], x: number, y: number): number {
  let best = Math.hypot(points[0]! - x, points[1]! - y);
  for (let i = 2; i < points.length; i += 2) {
    const ax = points[i - 2]!, ay = points[i - 1]!, dx = points[i]! - ax, dy = points[i + 1]! - ay;
    const share = Math.min(Math.max(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy || 1), 0), 1);
    best = Math.min(best, Math.hypot(ax + dx * share - x, ay + dy * share - y));
  }
  return best;
}
