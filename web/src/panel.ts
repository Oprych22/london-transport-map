import type { Details } from './messages.ts';
import { lineOf } from './lines.ts';
import { due, howWeKnow } from './words.ts';

/** One of several things under a finger. `open` is for what is not a vehicle. */
export interface Choice { key: string; line: string; to: string; open?: () => void }

export function make<K extends keyof HTMLElementTagNameMap>(tag: K, className = '', ...children: (Node | string)[]): HTMLElementTagNameMap[K] {
  const made = document.createElement(tag);
  if (className) made.className = className;
  made.append(...children);
  return made;
}

/** The heading looks like the blind on the front of the vehicle. */
export const blind = (line: string, to: string) => [...(line ? [make('span', 'blind-line', line)] : []), make('span', 'blind-to', to)];

/** The one panel: a vehicle, a choice between things in the same place, or what someone else puts in it (stops.ts). */
export class Panel {
  private asked = 0;
  private timer: ReturnType<typeof setInterval> | undefined;
  private cameFrom: Element | null = null;

  constructor(private readonly box: HTMLElement, private readonly now: () => number, private readonly picked: (key: string | undefined) => void,
    private readonly layout: (change: () => void) => void, private readonly changes: () => void) {
    addEventListener('keydown', event => { if (event.key === 'Escape' && !box.hidden) this.close(); });
  }

  /** For content that looks after itself. Returns whether it is still there. */
  use(name: string, ...content: Node[]): () => boolean {
    const mine = ++this.asked;
    clearInterval(this.timer);
    this.picked(undefined);
    this.changes();
    this.fill(name, ...content);
    return () => mine === this.asked;
  }

  close(): void {
    const inside = this.box.contains(document.activeElement);
    this.asked++;
    clearInterval(this.timer);
    this.layout(() => {
      this.box.hidden = true;
      document.body.classList.remove('with-panel');
    });
    this.picked(undefined);
    this.changes();
    if (inside && this.cameFrom instanceof HTMLElement) this.cameFrom.focus({ preventScroll: true });
    this.cameFrom = null;
  }

  choose(choices: Choice[]): void {
    this.asked++;
    clearInterval(this.timer);
    this.picked(undefined);
    this.changes();
    const list = make('ul', 'choices');
    for (const choice of choices) {
      const button = make('button', 'blind', ...blind(choice.line, choice.to));
      button.onclick = () => { if (choice.open) choice.open(); else void this.show(choice); };
      list.append(make('li', '', button));
    }
    this.fill('Vehicle', make('h2', 'choose', 'Which one?'), list);
  }

  async show(choice: Choice): Promise<void> {
    const mine = ++this.asked;
    clearInterval(this.timer);
    this.picked(choice.key);
    this.changes();
    const head = make('h2', 'blind', ...blind(choice.line, choice.to));
    const body = make('div', 'about', make('p', '', 'Getting its next stops…'));
    const said = make('p', 'unseen');
    said.setAttribute('role', 'status');
    this.fill('Vehicle', head, body, said);
    let shown = '';
    let details: Details | undefined, failed = '', skew = 0;
    const fetchIt = async () => {
      try {
        const answer = await fetch(`/api/vehicles/${encodeURIComponent(choice.key)}`);
        if (mine !== this.asked) return;
        if (answer.status === 404) { details = undefined; failed = 'It has finished its trip, or its data has stopped.'; }
        else if (!answer.ok) throw new Error(String(answer.status));
        else {
          details = await answer.json() as Details;
          skew = details.serverNow - this.now();
          failed = '';
        }
      } catch { failed = details ? '' : 'Its next stops did not load. Trying again.'; }
      if (mine === this.asked) draw();
    };
    const draw = () => {
      if (!details) { shown = ''; body.replaceChildren(make('p', '', failed || 'Getting its next stops…')); return; }
      const now = this.now() + (Math.abs(skew) > 5000 ? skew : 0);
      const next = details.next.filter(s => s.at > now - 20_000), how = howWeKnow(details, now);
      // Rebuilt only when the stops change, so a screen reader keeps its place; otherwise just the numbers move on.
      const content = [details.line, details.to, how.length, next.length, ...next.map(s => s.name)].join('|');
      const none = `No arrival times for this ${details.mode === 'Bus' ? 'bus' : 'vehicle'}.`;
      if (content !== shown) {
        head.replaceChildren(...blind(lineOf(details.line, details.mode).name, details.to));
        const stops = make('ol', 'stops', ...next.map(s => make('li', '', make('span', '', s.name), make('span', 'due'))));
        body.replaceChildren(details.next.length > 0 ? stops : make('p', '', none), ...how.map(() => make('p', 'how')));
        if (shown === '') said.textContent = next[0] ? `Next stop ${next[0].name}, ${due(next[0].at - now)}.` : details.next.length > 0 ? 'No more stops.' : none;
        shown = content;
      }
      const write = (selector: string, texts: string[]) => body.querySelectorAll(selector).forEach((box, i) => {
        if (box.textContent !== texts[i]) box.textContent = texts[i] ?? '';
      });
      write('.due', next.map(s => due(s.at - now)));
      write('.how', how);
    };
    let seconds = 0;
    this.timer = setInterval(() => {
      if (++seconds % 10 === 0) void fetchIt(); else if (details) draw();
    }, 1000);
    await fetchIt();
  }

  private fill(name: string, ...content: Node[]): void {
    this.box.setAttribute('aria-label', name);
    this.box.scrollTop = 0;
    if (this.box.hidden) this.cameFrom = document.activeElement;
    const close = make('button', 'close', '×');
    close.setAttribute('aria-label', 'Close');
    close.onclick = () => this.close();
    this.box.replaceChildren(close, ...content); // first, so that it can stay in its corner while the rest scrolls
    if (this.box.hidden) this.layout(() => {
      this.box.hidden = false;
      document.body.classList.add('with-panel');
    });
    this.box.focus({ preventScroll: true });
  }
}
