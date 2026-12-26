import { json } from './ask.ts';
import { kindsOf, lanesOf, remarks, rowsOf, thenText, verdictText, type Board, type Lane, type Row, type Stop } from './board.ts';
import { button, letter, line, LivePanel, status, StopSearch, type Place, type World } from './live-panel.ts';
import { boxAround, coarse, nearest, type Near } from './location.ts';
import { morph } from './morph.ts';
import { blind, make, type Panel } from './panel.ts';
import { saveBox } from './saveBox.ts';
import type { SavedPlaces } from './saved.ts';
import type { LatLon } from './verdict.ts';

const GROUPS = 12, REACH_M = [600, 1800], ENOUGH = 3, BRIEF = 3, LANES = 12, MANY = 8;

interface Boards { serverNow: number; marginMin: number; boards: Board[] }

/** The panel's stop, and its list of the stops near you. Both ask for fresh times every 15 s while they can be seen. */
export class StopsPanel extends LivePanel {
  constructor(panel: Panel, world: World, private readonly saved: SavedPlaces, private readonly goTo: (stop: Place) => void) { super(panel, world); }

  /** at: the server's time when it answered. */
  private boards = new Map<string, { board: Board; at: number }>();

  /* One stop or station */

  stop(place: Place, fromNear = false): void {
    let all = false, gone = false, kind: string | undefined;
    const opened = new Set<string>();
    const head = make('h2', 'blind', ...blind(place.letter ?? '', place.name)), body = make('div', 'about');
    const said = status(), named = () => ({ ...place, name: this.boards.get(place.group)?.board.name ?? place.name }), save = saveBox(this.saved, named);
    // Not in what is drawn again every second: moving the field would take the focus from someone who types.
    const go = button('Go here', 'act go', () => this.goTo(named()), 'go');
    const heads = make('div', 'heads', ...(fromNear ? [button('Back to stops near you', 'plain back', () => this.near(false), 'back')] : []), go, save);
    this.begin('Stop', [head, heads, body, said], () => {
      const held = this.boards.get(place.group), board = held?.board, content: Node[] = [];
      go.hidden = save.hidden = gone;
      if (gone) content.push(line(this.world.pretend() ? 'There are no times while the vehicles are pretend.' : 'This stop is not in our list any more. Choose it on the map again.'));
      else if (!board) content.push(line(this.failed ? 'The times did not load. Trying again.' : 'Getting the times…'));
      else {
        const situation = this.situation(), rows = rowsOf(board, situation), lanes = lanesOf(rows), kinds = kindsOf(rows);
        const wanted = kind === undefined ? lanes : lanes.filter(l => kindsOf([l.row])[0] === kind), list = all ? wanted : wanted.slice(0, LANES);
        content.push(...this.position());
        if (kind !== undefined || (kinds.length > 1 && lanes.length > MANY)) content.push(kindButtons(kinds, kind, k => { kind = k; this.redraw(); }));
        if (list.length > 0) content.push(make('ol', 'departures', ...list.map(l => laneItem(l, opened.has(l.id), () => {
          if (!opened.delete(l.id)) opened.add(l.id);
          this.redraw();
        }))));
        else if (kind !== undefined) content.push(line(`Nothing is listed for ${kind} just now.`));
        if (wanted.length > LANES) content.push(button(all ? 'Show fewer' : `Show ${wanted.length - LANES} more`, 'plain', () => { all = !all; this.redraw(); }, 'more'));
        content.push(...remarks(board, rows, this.world.sources(), situation.now - held.at).map(line), ...this.footing(rows, situation.now));
        if (said.textContent === '') said.textContent = list[0] ? `Next: ${spoken(list[0].row)}.` : 'No departures to show.';
      }
      morph(body, content);
    }, async current => {
      const answer = await this.ask([place.group], current);
      if (answer) gone = !answer.has(place.group);
    }, true);
    this.world.mark(place);
  }

  /* The stops near you, and the search */

  /** ask: they pressed the button for it, so the phone is asked; else it only goes on where it was. */
  near(ask = true): void {
    let groups: string[] | undefined, area = '', stops: Stop[] = [], wide = false, place = '';
    let here = () => true;
    const search = new StopSearch('Find a stop or station', () => here(), () => this.redraw()), body = make('div', 'about');

    /** The stops around, asked for by area; again only when the area changes. */
    const look = async (at: LatLon) => {
      const reach = async (m: number) => {
        const box = boxAround(at, m).join(',');
        if (box === area) return true;
        const answer = await json<{ stops: Stop[] }>(`/api/stops?bbox=${box}`);
        if (typeof answer === 'number') return false;
        [area, stops] = [box, answer.stops];
        return true;
      };
      const ok = await reach(REACH_M[wide ? 1 : 0]!);
      if (ok && !wide && new Set(stops.map(s => s.group)).size < ENOUGH) {
        wide = true;
        return reach(REACH_M[1]!);
      }
      return ok;
    };

    this.begin('Stops near you', [make('h2', 'choose', 'Stops near you'), search.field, body], () => {
      const content: Node[] = [], { spot } = this.world.where;
      const found = search.items(spot, f => this.stop(f, true));
      if (found) { morph(body, found); return; }
      content.push(...this.position());
      if (spot && groups) {
        // By walking time from where the person is now, also between two answers.
        const asked = new Set(groups), near: Near[] = nearest(stops.filter(s => asked.has(s.group)), spot.at, GROUPS);
        const situation = this.situation(), everything: Row[] = [];
        const items = near.flatMap(({ stop, walk }) => {
          const held = this.boards.get(stop.group), board = held?.board;
          if (!board) return [];
          const rows = rowsOf(board, situation), brief = lanesOf(rows).map(l => l.row).filter(r => r.verdict?.kind !== 'too-late').slice(0, BRIEF);
          everything.push(...brief);
          const alone = board.stops.length === 1 ? stop.letter : undefined;
          const open = button('', 'open-stop', () => this.stop({ ...stop, name: board.name, letter: alone }, true), stop.group);
          open.append(...letter(alone), make('span', 'stop-name', board.name), ' ', make('span', 'walk', spot.sure ? `${walk} min walk` : ''));
          const why = remarks(board, rows, this.world.sources(), situation.now - held.at);
          if (rows.length > 0 && brief.length === 0) why.unshift('Nothing listed that you can still catch.');
          const item = make('li', 'near-stop', make('h3', '', open), ...(brief.length > 0 ? [make('ol', 'departures', ...brief.map(brieflyItem))] : []), ...(why.length > 0 ? [line(why.join(' '))] : []));
          item.dataset.id = stop.group;
          return [item];
        });
        if (items.length > 0) content.push(make('ul', 'near', ...items), ...this.footing(everything, situation.now));
        else if (stops.length === 0) content.push(line('There are no London stops within a mile of there.'));
        else content.push(line(this.world.pretend() ? 'There are no times while the vehicles are pretend.' : this.failed ? 'The times did not load. Trying again.' : 'Getting the times…'));
      } else if (spot) content.push(line(this.failed ? 'The stops did not load. Trying again.' : 'Getting the stops…'));
      morph(body, content);
    }, async current => {
      const { spot } = this.world.where;
      if (!spot) return;
      // By the coarse place, and in an order that means nothing: the nearest twelve in order would tell the server where someone is to 10 m.
      const from = coarse(spot.at);
      place = `${from.lat},${from.lon}`; // whatever comes of it: a failure is asked again by the timer, not at every fix
      if (!await look(from)) { this.failed = true; return; }
      const wanted = nearest(stops, from, GROUPS).map(n => n.stop.group).sort();
      if (wanted.length === 0) { groups = []; return; }
      if (await this.ask(wanted, current)) groups = wanted;
    }, false);
    here = this.alive;
    this.outdated = () => {
      const { spot } = this.world.where;
      if (!spot) return false;
      const { lat, lon } = coarse(spot.at);
      return place !== `${lat},${lon}`;
    };
    this.seek(ask);
  }

  /** The groups the server knows, or nothing when the question failed or came too late. */
  private async ask(groups: string[], current: () => boolean): Promise<Set<string> | undefined> {
    let answers = [await json<Boards>(`/api/boards?groups=${groups.map(encodeURIComponent).join(',')}`)];
    // One stop that is gone after an import makes the whole question fail.
    if (answers[0] === 404 && groups.length > 1 && !this.world.pretend()) answers = await Promise.all(groups.map(g => json<Boards>(`/api/boards?groups=${encodeURIComponent(g)}`)));
    if (!current()) return undefined;
    const good = answers.filter(a => typeof a !== 'number');
    this.failed = answers.some(a => typeof a === 'number' && a !== 404);
    if (this.failed && good.length === 0) return undefined;
    for (const group of groups) this.boards.delete(group);
    for (const answer of good) {
      for (const board of answer.boards) this.boards.set(board.group, { board, at: answer.serverNow });
      this.heard(answer);
    }
    return new Set(good.flatMap(a => a.boards.map(b => b.group)));
  }
}

/** All, Tube, Bus: what a big station's list shows. */
function kindButtons(kinds: string[], chosen: string | undefined, choose: (kind: string | undefined) => void): HTMLElement {
  const names = chosen === undefined || kinds.includes(chosen) ? kinds : [...kinds, chosen];
  const box = make('div', 'kinds', ...[undefined, ...names].map(kind => {
    const made = button(kind ?? 'All', 'kind', () => choose(kind), `kind ${kind ?? 'all'}`);
    made.setAttribute('aria-pressed', String(kind === chosen));
    return made;
  }));
  box.setAttribute('role', 'group');
  box.setAttribute('aria-label', 'Show');
  return box;
}

function chipAndTo(row: Row): HTMLElement {
  const chip = make('span', 'line', row.name);
  chip.style.setProperty('--line', row.colour);
  return make('span', 'to', chip, ' ', make('span', '', row.to), ...(row.scheduled ? [' ', make('span', 'soft', 'scheduled')] : []));
}
const verdictOf = (row: Row) => (row.verdict ? [make('span', `verdict ${row.verdict.kind}`, verdictText(row.verdict)), ' '] : []);

/** A line at a stop: a tap shows its other times under it. */
function laneItem(lane: Lane, open: boolean, toggle: () => void): HTMLLIElement {
  const { row, rest } = lane, then = thenText(lane), walk = row.walk === undefined ? '' : `${row.walk} min walk`, where = [row.where, walk].filter(Boolean).join(', ');
  const parts = [chipAndTo(row), ' ', make('span', 'due', row.eta), ' ', ...verdictOf(row), ...(then ? [make('span', 'then', then), ' '] : []), ...(where ? [make('span', 'where-at', where), ' '] : []), ...(row.seen ? [make('span', where ? 'seen' : 'where-at', row.seen)] : [])];
  const made = make('li', 'departure');
  made.dataset.id = lane.id;
  if (rest.length === 0) { made.append(make('div', 'lane', ...parts)); return made; }
  const head = button('', 'lane', toggle, `open ${lane.id}`);
  head.append(...parts);
  head.setAttribute('aria-expanded', String(open));
  made.append(head);
  if (open) made.append(make('ol', 'later', ...rest.map(r => make('li', '', make('span', 'due', r.eta), ' ', ...verdictOf(r),
    ...(r.scheduled ? [make('span', 'soft', 'scheduled'), ' '] : []), ...(r.to === row.to ? [] : [make('span', 'soft', `to ${r.to}`)])))));
  return made;
}

/** In the list of stops near you, where the stop's heading says the walk. */
const brieflyItem = (row: Row) =>
  make('li', 'departure', make('div', 'lane', chipAndTo(row), ' ', make('span', 'due', row.eta), ' ', ...verdictOf(row), ...(row.where ? [make('span', 'where-at', row.where)] : [])));

const spoken = (row: Row) => [row.name, 'to', row.to, row.eta, ...(row.verdict ? [verdictText(row.verdict)] : [])].join(' ');
