import { arriveByAt, isTomorrow, londonTime } from './arriveBy.ts';
import { stopsIn } from './ask.ts';
import { placeText, verdictText, type Stop } from './board.ts';
import { button, line, LivePanel, status, StopSearch, type Place, type World } from './live-panel.ts';
import { DirectTrips, nameOf } from './direct.ts';
import { lineOf } from './lines.ts';
import { boxAround, coarse } from './location.ts';
import { morph } from './morph.ts';
import { blind, make, type Panel } from './panel.ts';
import { NOT_KEPT, saveBox } from './saveBox.ts';
import { LONGEST_LABEL, nextText, type Answer, type SavedPlace, type SavedPlaces } from './saved.ts';
import { tripRemarks, tripRows, walkAll, type TripRow, type Trips } from './trips.ts';
import { metres, walkMinutes, type LatLon } from './verdict.ts';
import { due } from './words.ts';

const FEW = 5, TAP_REACH_M = 600;

const KEPT = 'Your places are kept in this browser only. Our server is asked about the stops, and never gets your names for them.';

export interface TripWorld extends World {
  /** The next tap on the map goes here, with the stop under it if there is one; undefined: no longer. */
  picking(on: ((at: LatLon, stop?: Place) => void) | undefined): void;
  /** Lights this vehicle and brings it and the stop into sight, or lets it go. */
  follow(vehicle: string | undefined, stop?: LatLon): void;
}

/** Where to, and what goes straight there from the stops around. */
export class TripsPanel extends LivePanel {
  /** London time as written, and the instant it meant when it was set: that must not move on to tomorrow while they look. */
  private arriveBy: { text: string; at: number } | undefined;

  constructor(panel: Panel, private readonly trips: TripWorld, private readonly saved: SavedPlaces) { super(panel, trips); }

  override left(): void {
    this.trips.picking(undefined);
    super.left();
  }

  /* Where to? */

  choose(): void {
    let here = () => true, picking = false, note = '';
    const search = new StopSearch('Stop or station', () => here(), () => this.redraw()), body = make('div', 'about');
    const pick = async (at: LatLon, stop?: Place) => {
      if (stop) return this.go(stop);
      const around = await stopsIn(boxAround(at, TAP_REACH_M));
      if (!here()) return;
      const near = typeof around === 'number' ? undefined : around.stops.map(s => ({ stop: s, far: metres(at, s) })).sort((a, b) => a.far - b.far)[0];
      if (near && near.far <= TAP_REACH_M) return this.go(near.stop);
      note = typeof around === 'number' ? 'The stops did not load. Tap again.' : 'There is no stop near there. Tap somewhere else.';
      this.redraw();
    };
    const answers = new Map<string, Answer>();
    let editing = false, unkept = false, from = '';
    this.begin('Where to?', [make('h2', 'choose', 'Where to?'), search.field, body], () => {
      const found = search.items(this.world.where.spot, stop => this.go(stop)), places = this.saved.list;
      const set = (on: boolean) => () => {
        [picking, note] = [on, ''];
        this.trips.picking(on ? (at, stop) => void pick(at, stop) : undefined);
        this.redraw();
        if (!on) this.refresh();
      };
      if (places.length === 0) editing = false;
      const edit = button(editing ? 'Done' : 'Edit', 'plain', () => {
        [editing, unkept] = [!editing, false];
        this.redraw();
        if (!editing) this.refresh();
      }, 'edit');
      const situation = this.situation();
      const mine = picking || places.length === 0 ? [] : editing
        ? [make('ul', 'saved', ...places.map((p, i) => this.editItem(p, i > 0, kept => { unkept = !kept; this.redraw(); }))), ...(unkept ? [line(NOT_KEPT)] : []), edit, make('p', 'how', KEPT)]
        : [make('ul', 'saved', ...places.map(p => savedItem(p, this.world.pretend() ? '' : nextText(answers.get(p.group), p, situation, this.world.sources()), () => this.go(p)))), edit];
      morph(body, found ?? [
        ...mine,
        ...(picking ? [line(note || 'Tap a stop on the map, or near one.')] : []),
        make('div', 'acts', button(picking ? 'Not now' : 'Choose it on the map', picking || mine.length > 0 ? 'plain' : 'act', set(!picking), 'pick')),
      ]);
    }, async current => {
      const { spot } = this.world.where, places = this.saved.list;
      if (!spot || editing || picking || places.length === 0) return;
      const square = coarse(spot.at);
      from = nameOf(square);
      const stops = await this.direct.stopsAround(square);
      await Promise.all(places.map(async ({ group }) => {
        const given = stops ? await this.direct.ask(stops, square, group) : 'failed';
        if (!current()) return;
        // The last good answer stays: its times say themselves when they are too old.
        if (given !== 'failed' || typeof answers.get(group) !== 'object') answers.set(group, given);
        if (typeof given === 'object') this.heard(given);
        this.redraw();
      }));
    }, false);
    here = this.alive;
    this.outdated = () => {
      const { spot } = this.world.where;
      return spot !== undefined && !editing && !picking && this.saved.list.length > 0 && from !== nameOf(coarse(spot.at));
    };
    this.seek(false);
    // With places to choose from, a phone's keyboard would only cover them.
    if (this.saved.list.length === 0) search.field.querySelector('input')!.focus();
  }

  /** A saved place while the list is edited. What is typed is kept at once. */
  private editItem(place: SavedPlace, canRise: boolean, changed: (kept: boolean) => void): HTMLLIElement {
    const { group, label } = place, name = make('input', 'search');
    name.maxLength = LONGEST_LABEL;
    name.defaultValue = label;
    name.setAttribute('aria-label', `Your name for ${place.name}`);
    name.oninput = () => changed(this.saved.rename(group, name.value));
    const remove = button('Remove', 'plain', () => changed(this.saved.remove(group)), `remove ${group}`), up = button('Move up', 'plain', () => changed(this.saved.up(group)), `up ${group}`);
    remove.setAttribute('aria-label', `Remove ${label}`);
    up.setAttribute('aria-label', `Move up ${label}`);
    const item = make('li', 'saved-edit', make('label', 'soft', place.name, name), make('div', 'acts', ...(canRise ? [up] : []), remove));
    item.dataset.id = `edit ${group}`;
    return item;
  }

  /* What both ask */

  private readonly direct = new DirectTrips();

  /* The trips */

  go(place: Place): void {
    // Set for one list. In the next it is the next 09:30 again, once that one has passed.
    if (this.arriveBy && this.arriveBy.at <= this.situation().now) this.arriveBy.at = arriveByAt(this.arriveBy.text, this.situation().now);
    let answer: Trips | undefined, gone = false, nowhere = false, all = false, from = '', chosen: { key: string; line: string; stop: string } | undefined, lost = '', around: Stop[] = [];
    const head = make('h2', 'blind', ...blind('', place.name)), body = make('div', 'about'), said = status();
    const time = make('input', 'time');
    time.type = 'time';
    time.value = this.arriveBy?.text ?? '';
    time.onchange = () => {
      const at = arriveByAt(time.value, this.situation().now);
      this.arriveBy = Number.isNaN(at) ? undefined : { text: time.value, at };
      this.redraw();
    };
    const tomorrow = make('span', 'soft'), any = button('Any time', 'plain', () => { time.value = ''; this.arriveBy = undefined; time.focus(); this.redraw(); }, 'any');
    const controls = make('div', 'trip-asks', make('label', 'by', 'Arrive by ', time), any, tomorrow, button('Change destination', 'plain', () => this.choose(), 'change'), saveBox(this.saved, () => ({ ...place, name: answer?.to.name ?? place.name })));

    const choose = (row: TripRow, key: string) => {
      const same = chosen?.key === key;
      [chosen, lost] = [same ? undefined : { key, line: lineOf(row.trip.line, row.trip.mode).name, stop: row.board.id }, ''];
      this.trips.follow(chosen && row.trip.vehicle, row.board);
      this.world.mark(chosen && row.board, true);
      this.redraw();
    };

    this.begin('Trips', [head, controls, body, said], () => {
      const situation = this.situation(), { now, spot } = situation, by = this.arriveBy, content: Node[] = [];
      any.hidden = !by;
      tomorrow.textContent = by && isTomorrow(by.at, now) ? 'tomorrow' : '';
      content.push(...this.position('Say where you are, and see what goes there from the stops around you.'));
      if (!spot) return morph(body, content);
      if (gone) content.push(line(this.world.pretend() ? 'There are no times while the vehicles are pretend.' : 'This stop is not in our list any more. Choose it again.'));
      else if (nowhere) {
        const feet = around.filter(s => s.group === place.group).map(s => walkMinutes(spot.at, s, 'Bus'));
        content.push(line(feet.length > 0 ? `Walking all the way: ${Math.min(...feet)} min.` : 'There are no London stops within 15 minutes’ walk of there.'));
      }
      else if (!answer) content.push(line(this.failed ? 'The trips did not load. Trying again.' : 'Looking for trips…'));
      else {
        const list = tripRows(answer, situation, by?.at), { rows } = list, shown = all ? rows : rows.slice(0, FEW), foot = walkAll(answer, spot), keys = keysOf(rows);
        const still = chosen && rows[keys.indexOf(chosen.key)];
        if (chosen && still && still.board.id !== chosen.stop) {
          chosen.stop = still.board.id;
          this.world.mark(still.board, true);
        } else if (chosen && !still) {
          [lost, chosen] = [`The ${chosen.line} you chose is not in the live data any more, or you can’t catch it now.`, undefined];
          this.trips.follow(undefined);
          this.world.mark(undefined);
        }
        if (lost) content.push(line(lost));
        if (shown.length > 0) content.push(make('ol', 'departures', ...shown.map((r, i) => tripItem(r, now, keys[i]!, keys[i] === chosen?.key, () => choose(r, keys[i]!)))));
        if (rows.length > FEW) content.push(button(all ? 'Show fewer' : `Show ${rows.length - FEW} more`, 'plain', () => { all = !all; this.redraw(); }, 'more'));
        if (foot !== undefined) content.push(line(`Walking all the way: ${foot} min.`));
        content.push(...tripRemarks(answer, list, this.world.sources(), by?.at, now).map(line));
        content.push(...this.footing(shown.map(r => ({ asOf: r.trip.asOf, ...(r.walk === undefined ? {} : { walk: r.walk }) })), now));
        if (said.textContent === '') said.textContent = shown[0] ? `First: ${spoken(shown[0])}.` : 'No trips to show.';
      }
      morph(body, content);
    }, async current => {
      const { spot } = this.world.where;
      if (!spot) return;
      const square = coarse(spot.at);
      from = nameOf(square); // whatever comes of it: a failure is asked again by the timer, not at every fix
      const stops = await this.direct.stopsAround(square);
      if (!current()) return;
      if (!stops) { this.failed = true; return; }
      around = stops;
      const given = await this.direct.ask(stops, square, place.group);
      if (!current()) return;
      this.failed = given === 'failed';
      gone = given === 'gone';
      nowhere = given === 'nowhere';
      if (typeof given === 'object') {
        answer = given;
        this.heard(given);
        // A stop chosen by its own name may belong to a station.
        head.querySelector('.blind-to')!.textContent = given.to.name;
      }
    }, false);
    this.outdated = () => {
      const { spot } = this.world.where;
      if (!spot) return false;
      return from !== nameOf(coarse(spot.at));
    };
    this.seek(false);
  }
}

/** The same from one answer to the next, though its times and the best stops change. A bus that comes round again is numbered. */
function keysOf(rows: TripRow[]): string[] {
  const seen = new Map<string, number>();
  return rows.map(({ trip }) => {
    const key = `${trip.vehicle}|${trip.line}|${trip.trip ?? ''}`, times = (seen.get(key) ?? 0) + 1;
    seen.set(key, times);
    return times > 1 ? `${key}|${times}` : key;
  });
}

/** A saved place: the person's name for it, large, the stop, and the first trip there. */
function savedItem(place: SavedPlace, next: string, go: () => void): HTMLLIElement {
  const open = button('', 'saved-stop', go, `saved ${place.group}`);
  open.append(make('span', 'stop-name', place.label), ' ', make('span', 'soft', place.label === place.name ? '' : place.name), ' ', make('span', 'next', next));
  const item = make('li', '', open);
  item.dataset.id = `place ${place.group}`;
  return item;
}

const thereText = (row: TripRow) => `there ${row.trip.about ? 'about ' : ''}${londonTime(row.thereAt, 'up')}`;
const spareText = ({ spare, trip }: TripRow) => (spare === undefined ? '' : `${trip.about ? 'about ' : ''}${Math.abs(spare)} min ${spare < 0 ? 'late' : 'spare'}`);

function tripItem(row: TripRow, now: number, key: string, chosen: boolean, choose: () => void): HTMLLIElement {
  const { trip, board, alight, walk, verdict } = row, { name, colour } = lineOf(trip.line, trip.mode);
  const old = verdict?.kind === 'not-sure', leaves = due(row.leavesAt - now);
  const chip = make('span', 'line', name), open = button('', 'trip-open', choose, `trip ${key}`);
  chip.style.setProperty('--line', colour);
  open.setAttribute('aria-pressed', String(chosen));
  open.append(make('span', `verdict ${verdict?.kind ?? ''}`.trim(), verdict ? verdictText(verdict) : `Leaves in ${leaves}`.replace('in due', 'now')), ' ', make('span', 'due', thereText(row)), ' ',
    make('span', 'to', chip, ' ', make('span', '', trip.destination ? `to ${trip.destination}` : 'Destination not given')), ' ', make('span', row.spare !== undefined && row.spare < 0 ? 'spare late' : 'spare', spareText(row)), ' ', make('span', 'legs', `from ${placeText(trip, board)}`), ' ',
    make('span', 'soft legs', [trip.isLive ? '' : 'scheduled', walk === undefined ? '' : `${walk} min walk`, verdict ? `${old ? 'said to leave' : 'leaves'} ${leaves === 'due' ? 'now' : `in ${leaves}`}` : '', trip.walkMin > 0 ? `get off at ${alight.name}, ${trip.walkMin} min walk` : ''].filter(Boolean).join(', ')));
  const item = make('li', 'trip', open);
  item.dataset.id = `item ${key}`;
  return item;
}

const spoken = (row: TripRow) => [...(row.verdict ? [verdictText(row.verdict)] : []), lineOf(row.trip.line, row.trip.mode).name, 'to', row.trip.destination ?? 'a destination not given', 'from', placeText(row.trip, row.board), thereText(row)].join(' ');
