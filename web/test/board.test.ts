import { expect, test } from 'vitest';
import { gpsSays, kindsOf, lanesOf, remarks, rowsOf, sentences, thenText, updated, verdictText, type Board, type Departure, type Situation } from '../src/board.ts';
import type { Source } from '../src/messages.ts';

const NOW = 1_800_000_000_000, MIN = 60_000, METRE = 1 / 111_195;
const STOP = { id: 's', name: 'Brixton Road', letter: 'P', mode: 'Bus', lat: 51.5, lon: -0.12, group: 'g' } as const;
const bus = (min: number, over: Partial<Departure> = {}): Departure =>
  ({ line: '159', destination: 'Marble Arch', mode: 'Bus', stopId: 's', leavesAt: NOW + min * MIN, asOf: NOW, maxAgeSec: 120, isLive: true, ...over });
const board = (departures: Departure[], over: Partial<Board> = {}): Board => ({ group: 'g', name: 'Brixton Road', stops: [STOP], notes: [], departures, ...over });
const at = (metres: number, sure = true): Situation => ({ now: NOW, marginMin: 2, doubted: false, spot: { at: { lat: 51.5 + metres * METRE, lon: -0.12 }, sure } });
const nowhere: Situation = { now: NOW, marginMin: 2, doubted: false };

test('a departure has its walk and its verdict once we know where you are', () => {
  const [row] = rowsOf(board([bus(9)]), at(240)); // 312 m on foot, 4 min
  expect(row).toMatchObject({ name: '159', to: 'Marble Arch', eta: '9 min', walk: 4, verdict: { kind: 'leave-in', minutes: 3 } });
});

test('without a position there are times and no verdicts', () => {
  const [row] = rowsOf(board([bus(9)]), nowhere);
  expect(row!.eta).toBe('9 min');
  expect(row!.verdict).toBeUndefined();
  expect(row!.walk).toBeUndefined();
});

test('a vague position gives no verdict and no walking time', () => {
  const [row] = rowsOf(board([bus(9)]), at(240, false));
  expect(row!.verdict).toEqual({ kind: 'not-sure' });
  expect(row!.walk).toBeUndefined();
});

test('old data is not shown as if it were now', () => {
  expect(rowsOf(board([bus(9, { asOf: NOW - 121_000 })]), at(240))[0]).toMatchObject({ eta: 'was 9 min', verdict: { kind: 'not-sure' } });
  expect(rowsOf(board([bus(9)]), { ...at(240), doubted: true })[0]).toMatchObject({ eta: 'was 9 min', verdict: { kind: 'not-sure' } });
  expect(rowsOf(board([bus(9)]), { ...nowhere, doubted: true })[0]!.eta).toBe('was 9 min');
});

test('what has left goes from the list', () => expect(rowsOf(board([bus(-1), bus(1)]), nowhere).map(r => r.eta)).toEqual(['1 min']));

test('a time from the timetable is called scheduled', () => expect(rowsOf(board([bus(9, { isLive: false })]), nowhere)[0]!.scheduled).toBe(true));

test('GPS near the stop beats the predicted time, and a vehicle that has passed is gone', () => {
  const gps = (says: 'due' | 'maybe-past' | 'past' | undefined): Situation => ({ ...at(240), gps: () => says });
  expect(rowsOf(board([bus(2)]), gps('due'))[0]).toMatchObject({ eta: 'due', verdict: { kind: 'too-late' } });
  expect(rowsOf(board([bus(2)]), gps('past'))).toEqual([]);
  expect(rowsOf(board([bus(2)]), gps('maybe-past'))[0]).toMatchObject({ eta: 'may have gone', verdict: { kind: 'too-late' } });
  expect(rowsOf(board([bus(2)]), gps(undefined))[0]!.eta).toBe('2 min');
  expect(rowsOf(board([bus(9)]), gps('due'))[0]!.eta).toBe('9 min'); // on the other side of the road, on its way round
  expect(rowsOf(board([bus(1), bus(2, { vehicle: 'b' })]), { ...nowhere, gps: d => (d.vehicle ? 'due' : undefined) }).map(r => r.eta)).toEqual(['due', '1 min']);
});

test('drawn past the stop, a bus may have gone, and from 200 m on it has, though it was measured short of it', () => {
  const says = (drawn: number) => gpsSays({ r: 'a', how: 'gps', p: 900 }, { route: 'a', metres: 1000 }, drawn);
  expect([990, 1010, 1011, 1200, 1201].map(says)).toEqual([undefined, undefined, 'maybe-past', 'maybe-past', 'past']);
  expect(gpsSays({ r: 'a', how: 'gps', p: 980 }, { route: 'a', metres: 1000 }, 1010)).toBe('due');
  expect(gpsSays({ r: 'a', how: 'gps', p: 980 }, { route: 'a', metres: 1000 }, 1100)).toBe('maybe-past'); // was at the stop a minute ago
});

test('a bus waiting to begin at its first stop keeps its time, wherever on the stand it was measured', () => {
  for (const p of [900, 1030, 1140]) expect(gpsSays({ r: 'a', how: 'gps', p }, { route: 'a', metres: 1000, waits: true }, p)).toBeUndefined();
});

test('within 50 m is due; further along the route is past; before it says nothing', () => {
  const bus = { r: '159/outbound/0', how: 'gps' as const, p: 1000 }, call = (metres: number, route = bus.r) => ({ route, metres });
  expect(gpsSays(bus, call(1050), 1000)).toBe('due');
  expect(gpsSays(bus, call(949), 1000)).toBe('past');
  expect(gpsSays(bus, call(1051), 1000)).toBeUndefined();
  expect(gpsSays(bus, undefined, 1000)).toBeUndefined(); // a call of its next trip
  expect(gpsSays(bus, call(900, '159/inbound/0'), 1000)).toBeUndefined(); // it has turned round since
  expect(gpsSays({ ...bus, how: 'est' }, call(900), 1000)).toBeUndefined();
  expect(gpsSays({ r: bus.r, how: 'gps' }, call(900), 1000)).toBeUndefined(); // off its route
});

const lanes = (departures: Departure[], situation = at(240)) => lanesOf(rowsOf(board(departures), situation));

test('a line is one row: the first you can still catch, then the next two; the rest, the missed too, wait behind it', () => {
  const [lane, ...others] = lanes([1, 3, 9, 12, 15, 18].map(m => bus(m)));
  expect(others).toEqual([]);
  expect(lane!.row.eta).toBe('9 min');
  expect(thenText(lane!)).toBe('then 12, 15 min');
  expect(lane!.rest.map(r => r.eta)).toEqual(['1 min', '3 min', '12 min', '15 min', '18 min']);
});

test('what you can catch comes first, and a line with nothing left to catch comes last', () => {
  const all = lanes([bus(1, { line: '3' }), bus(2, { line: '3' }), bus(12), bus(9, { line: '88' })]);
  expect(all.map(l => [l.row.name, l.row.eta])).toEqual([['88', '9 min'], ['159', '12 min'], ['3', '2 min']]);
  expect(all[2]!.row.verdict).toEqual({ kind: 'too-late' });
  expect(thenText(all[2]!)).toBe('1 missed');
});

test('without a position the first is simply the next one', () => {
  const [lane] = lanes([bus(1), bus(9)], nowhere);
  expect([lane!.row.eta, thenText(lane!)]).toEqual(['1 min', 'then 9 min']);
  expect(thenText(lanes([bus(9)], nowhere)[0]!)).toBe('');
});

test('each platform and each stop has its own row', () => {
  expect(lanes([bus(9, { platform: 'Northbound - Platform 1' }), bus(9, { platform: 'Southbound - Platform 2' })])).toHaveLength(2);
});

test('a later one that goes elsewhere, is old or only scheduled says so', () => {
  expect(thenText(lanes([bus(9), bus(12), bus(15, { destination: 'Oxford Circus' })])[0]!)).toBe('then 12 min, 15 min to Oxford Circus');
  expect(thenText(lanes([bus(9), bus(12, { isLive: false })])[0]!)).toBe('then 12 min scheduled');
  expect(thenText(lanes([bus(9), bus(12), bus(15)], { ...nowhere, doubted: true })[0]!)).toBe('then was 12 min, was 15 min');
});

test('the kinds at a station follow the filter buttons', () => {
  expect(kindsOf([bus(1), bus(2, { mode: 'Dlr' }), bus(3, { mode: 'Tube' }), bus(3, { mode: 'Overground' })])).toEqual(['Tube', 'Bus', 'Rail']);
});

test('where a station has several stops, each row says which', () => {
  const two = board([bus(9), bus(10, { stopId: 't' })], { stops: [STOP, { ...STOP, id: 't', letter: 'Q' }] });
  expect(rowsOf(two, nowhere).map(r => r.where)).toEqual(['Stop P', 'Stop Q']);
  expect(rowsOf(board([bus(9)]), nowhere)[0]!.where).toBe('');
  expect(rowsOf(board([bus(9, { platform: 'Westbound - Platform 2' })]), nowhere)[0]!.where).toBe('Westbound, platform 2');
});

test('verdicts in words', () => {
  expect([{ kind: 'leave-in', minutes: 3 }, { kind: 'go-now' }, { kind: 'too-late' }, { kind: 'not-sure' }].map(v => verdictText(v as never)))
    .toEqual(['Leave in 3 min', 'Go now', 'Too late', 'Not sure']);
});

const source = (name: Source['name'], state: Source['state']): Source => ({ name, state, count: 0 });
const ok = [source('Bus', 'ok'), source('Tube', 'ok')];
test('a dead feed is never called a quiet stop', () => {
  const quiet = board([], { notes: [{ kind: 'NothingInLiveData' }] });
  expect(sentences(quiet, ok)).toEqual(['Nothing is due here in the live data.']);
  expect(sentences(quiet, [source('Bus', 'down')])).toEqual(['There is no live bus data at the moment, so we can’t say what is coming.']);
  expect(sentences(quiet, [])).toEqual(['There are no live times for this stop at the moment.']); // not connected yet
  expect(sentences(board([bus(3)]), [source('Bus', 'degraded')])).toEqual(['Some of the live bus data is missing, so something may not be listed.']);
  expect(sentences(board([bus(3)]), ok)).toEqual([]);
});

test('closed, ending here, unknown and not followed each have their sentence', () => {
  const tube = { ...STOP, id: 'v', mode: 'Tube' } as const;
  expect(sentences(board([], { stops: [tube], notes: [{ kind: 'LineClosed', mode: 'Tube', line: 'circle' }, { kind: 'LineClosed', mode: 'Tube', line: 'district' }] }), ok)).toEqual(['Closed now: Circle, District.']);
  expect(sentences(board([], { stops: [tube], notes: [{ kind: 'NoLiveDeparturesFromTerminus', mode: 'Tube', line: 'victoria' }] }), ok)).toEqual(['Victoria ends here, and the live data does not say when the next one leaves.']);
  expect(sentences(board([], { stops: [tube], notes: [{ kind: 'StatusUnknown', mode: 'Tube', line: 'victoria' }] }), ok)).toEqual(['We can’t tell if Victoria is running, so it is not listed.']);
  expect(sentences(board([], { notes: [{ kind: 'NotFollowed', mode: 'Overground' }] }), ok)).toEqual(['Overground trains are not followed yet, so none are listed.']);
});

test('an empty list always says why, and an old answer never says that nothing is due', () => {
  const quiet = board([], { notes: [{ kind: 'NothingInLiveData' }] });
  expect(remarks(quiet, [], ok, 5000)).toEqual(['Nothing is due here in the live data.']);
  expect(remarks(quiet, [], ok, 180_000)).toEqual(['No times have come for 3 min.']);
  expect(remarks(board([bus(-1)]), [], ok, 5000)).toEqual(['Nothing more is listed just now.']);
  expect(remarks(board([bus(3)]), rowsOf(board([bus(3)]), nowhere), ok, 180_000)).toEqual([]);
});

test('the age is that of the oldest time on the screen', () => {
  expect(updated(rowsOf(board([bus(3), bus(4, { asOf: NOW - 40_000 })]), nowhere), NOW)).toBe('Times predicted by TfL, updated 40 s ago.');
  expect(updated([], NOW)).toBe('');
});

test('a measured bus that is near has a range and says where it was last seen', () => {
  const last = (shortM: number): Situation => ({ ...nowhere, last: () => ({ agoMs: 25_000, shortM }) });
  expect(rowsOf(board([bus(1)]), last(204))[0]).toMatchObject({ eta: 'within 2 min', seen: 'Last seen 25 s ago, 200 m away' });
  expect(rowsOf(board([bus(0)]), last(20))[0]).toMatchObject({ eta: 'within 1 min', seen: 'Last seen 25 s ago, at the stop' });
  expect(rowsOf(board([bus(1)]), { ...last(204), gps: () => 'maybe-past' })[0]).toMatchObject({ eta: 'may have gone', seen: 'Last seen 25 s ago, 200 m away' });
  expect(rowsOf(board([bus(9)]), last(204))[0]).not.toHaveProperty('seen'); // on its way round
  expect(rowsOf(board([bus(1)]), { ...last(204), doubted: true })[0]!.eta).toBe('was 1 min');
});
