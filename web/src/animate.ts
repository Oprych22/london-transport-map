import type { Mode, Vehicle } from './messages.ts';
import { quietAfterMs } from './words.ts';

export const FADE_MS = 700;
const JUMP_M = 500, GONE_MS = 600_000, HIDDEN_MS = 60_000;

export interface Place { vehicle: Vehicle; metres: number; fade: number; quiet: boolean }
interface Entry { vehicle: Vehicle; stepMs: number; shown?: number; since?: number; fresh: boolean }

/** Every vehicle and where it is now, between messages. */
export class Fleet {
  private entries = new Map<string, Entry>();
  private hiddenAt: number | undefined;
  /** False until a full message has come, and again after a long time in the background. */
  current = false;

  /** modeOf: the mode of a route, by its id. */
  constructor(private readonly modeOf: (route: string) => Mode | undefined = () => undefined) {}

  get size(): number { return this.entries.size; }
  keys(): IterableIterator<string> { return this.entries.keys(); }
  get(key: string): Vehicle | undefined { return this.entries.get(key)?.vehicle; }

  full(vehicles: Vehicle[], stepSec: number): void {
    const before = this.current ? this.entries : new Map<string, Entry>();
    this.entries = new Map();
    this.current = true;
    for (const vehicle of vehicles) this.put(vehicle, stepSec, before.get(vehicle.k), before.size > 0);
  }

  update(vehicles: Vehicle[], stepSec: number): void {
    if (!this.current) return;
    for (const vehicle of vehicles) this.put(vehicle, stepSec, this.entries.get(vehicle.k), true);
  }

  gone(keys: string[]): void {
    for (const key of keys) this.entries.delete(key);
  }

  private put(vehicle: Vehicle, stepSec: number, old: Entry | undefined, fadeIn: boolean): void {
    const entry: Entry = { vehicle, stepMs: stepSec * 1000, fresh: fadeIn };
    if (old?.shown !== undefined && old.vehicle.n === vehicle.n && old.vehicle.r === vehicle.r && Math.abs((vehicle.m[0] ?? 0) - old.shown) <= JUMP_M) {
      entry.shown = old.shown;
      entry.since = old.since;
      entry.fresh = false;
    }
    this.entries.set(vehicle.k, entry);
  }

  place(key: string, now: number): Place | undefined {
    const entry = this.entries.get(key);
    if (!entry || !this.current) return undefined;
    const { vehicle, stepMs } = entry;
    const age = now - vehicle.at;
    if (age > GONE_MS) return undefined;
    const step = Math.min(Math.max((now - vehicle.t) / stepMs, 0), vehicle.m.length - 1);
    const from = vehicle.m[Math.floor(step)] ?? 0;
    const to = vehicle.m[Math.ceil(step)] ?? from;
    const metres = Math.max(entry.shown ?? -Infinity, from + (to - from) * (step % 1));
    entry.shown = metres;
    if (entry.fresh) entry.since ??= now;
    const fade = entry.since === undefined ? 1 : Math.min(Math.max((now - entry.since) / FADE_MS, 0), 1);
    return { vehicle, metres, fade, quiet: age > quietAfterMs(this.modeOf(vehicle.r)) };
  }

  /** What is held may be old: show nothing until a full message comes. */
  doubt(): void { this.current = false; }

  hidden(at: number): void { this.hiddenAt = at; }

  /** True when it was away so long that everything must be fetched again. */
  shown(at: number): boolean {
    const away = this.hiddenAt === undefined ? 0 : at - this.hiddenAt;
    this.hiddenAt = undefined;
    if (away <= HIDDEN_MS) return false;
    this.current = false;
    return true;
  }
}
