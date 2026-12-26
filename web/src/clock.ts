const WRONG_MS = 5000;

/** The server's time. A phone's own clock can be minutes wrong, and every path and age is in server time. */
export class Clock {
  private asked = new Map<number, number>();
  private last = 0;
  private offset: number | undefined;
  private best = Infinity;
  private doubted = false;

  constructor(private readonly phone: () => number = Date.now) {}

  get known(): boolean { return this.offset !== undefined; }
  now(): number { return this.phone() + (this.offset ?? 0); }

  /**
   * The time in any message: good enough until the first answer, late by the time the message took. True when it is so far from ours that
   * the phone's clock must have been changed; ask again then.
   */
  heard(serverNow: number): boolean {
    const wrong = this.known && Math.abs(serverNow - this.now()) > WRONG_MS;
    if (wrong) this.again();
    if (!this.known || this.doubted) this.offset = serverNow - this.phone();
    this.doubted = false;
    return wrong;
  }

  /** Returns the number to send with the question. */
  ask(): number {
    this.asked.set(++this.last, this.phone());
    return this.last;
  }

  answer(id: number, serverNow: number): void {
    const sent = this.asked.get(id);
    if (sent === undefined) return;
    this.asked.delete(id);
    const trip = this.phone() - sent;
    if (trip < 0 || trip > this.best) return;
    this.best = trip;
    this.doubted = false;
    this.offset = serverNow + trip / 2 - this.phone();
  }

  /** After a sleep or a new connection the phone's clock may have been set right: measure again. */
  again(): void {
    this.best = Infinity;
    this.doubted = true;
    this.asked.clear();
  }
}
