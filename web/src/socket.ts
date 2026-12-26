import type { Clock } from './clock.ts';
import type { Look, Message } from './messages.ts';

const LOOK_MS = 300;

/** Keeps one connection to the server, asks it the time, and tells it where the map looks. */
export class Connection {
  private socket: WebSocket | undefined;
  private wait = 1000;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private heard = 0;
  private checked = Date.now();
  private look = '';
  private told = '';
  private telling: ReturnType<typeof setTimeout> | undefined;

  constructor(private readonly clock: Clock, private readonly got: (message: Message) => void, private readonly state: (open: boolean) => void,
    private readonly slept: () => void) {
    setInterval(() => this.check(), 5000);
  }

  open(): void {
    clearTimeout(this.timer);
    const old = this.socket;
    this.socket = undefined;
    old?.close();
    this.clock.again();
    this.heard = performance.now();
    const socket = new WebSocket(`${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}/ws/map`);
    this.socket = socket;
    socket.onopen = () => {
      if (socket !== this.socket) return;
      this.told = ''; // the server knows nothing about the connection before
      this.tell();
      for (let i = 0; i < 3; i++) setTimeout(() => this.askTime(socket), i * 1500);
    };
    socket.onmessage = event => {
      if (socket !== this.socket) return;
      this.heard = performance.now();
      const message = JSON.parse(event.data as string) as Message;
      if (message.type === 'time') this.clock.answer(message.id, message.serverNow);
      else {
        if (this.clock.heard(message.serverNow)) this.askTime(socket);
        this.wait = 1000;
        this.state(true);
        this.got(message);
      }
    };
    socket.onclose = () => {
      if (socket !== this.socket) return;
      this.state(false);
      this.timer = setTimeout(() => this.open(), this.wait);
      this.wait = Math.min(this.wait * 2, 30_000);
    };
  }

  /** While the map moves this comes with every frame: the server hears it a few times a second, and always the last one. */
  looks(look: Look): void {
    this.look = JSON.stringify(look);
    this.telling ??= setTimeout(() => { this.telling = undefined; this.tell(); }, LOOK_MS);
  }

  private tell(): void {
    if (!this.look || this.look === this.told || this.socket?.readyState !== WebSocket.OPEN) return;
    this.socket.send(this.told = this.look);
  }

  private askTime(socket: WebSocket): void {
    if (socket === this.socket && socket.readyState === WebSocket.OPEN) socket.send(JSON.stringify({ type: 'time', id: this.clock.ask() }));
  }

  /** A connection can die without a word, on a train for instance. Messages come every 15 s. */
  private check(): void {
    const now = Date.now(), gap = now - this.checked;
    this.checked = now;
    // The computer slept, or its clock was changed: either way what is on the screen may be old.
    if (!document.hidden && (gap > 60_000 || gap < 0)) {
      this.slept();
      this.open();
      return;
    }
    const quiet = performance.now() - this.heard, state = this.socket?.readyState;
    if (!(state === WebSocket.OPEN && quiet > 45_000) && !(state === WebSocket.CONNECTING && quiet > 15_000)) return;
    this.state(false);
    this.open();
  }
}
