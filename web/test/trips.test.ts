import { expect, test } from 'vitest';
import type { Situation, Stop } from '../src/board.ts';
import type { Source } from '../src/messages.ts';
import { tripRemarks, tripRows, walkAll, type DirectLine, type Trip, type Trips } from '../src/trips.ts';

const HOME = { lat: 51.5, lon: -0.12 }, NOW = Date.parse('2027-01-05T09:00:00Z'), MIN = 60_000, SEC = 1000;
const stop = (id: string, metres: number, over: Partial<Stop> = {}): Stop => ({ id, name: id.toUpperCase(), mode: 'Bus', lat: HOME.lat + metres / 111_195, lon: HOME.lon, group: id, ...over });
// p is 4 min away, q 2, far 20; the destination is an hour and a half on foot.
const P = stop('p', 240), Q = stop('q', -120), FAR = stop('far', 1230), DEST = stop('dest', 5500), NEXT_TO = stop('nextTo', 5200);
const trip = (leaves: number, arrives: number, over: Partial<Trip> = {}): Trip => ({
  vehicle: 'X', line: '159', destination: 'Marble Arch', mode: 'Bus', stopId: 'p', leavesAt: NOW + leaves * MIN, asOf: NOW - 5 * SEC, maxAgeSec: 120, isLive: true,
  alightId: 'dest', arrivesAt: NOW + arrives * MIN, walkMin: 0, about: false, ...over,
});
const bus = (line: string, state: DirectLine['state'] = 'Followed'): DirectLine => ({ line, mode: 'Bus', state });
const answer = (trips: Trip[], over: Partial<Trips> = {}): Trips =>
  ({ serverNow: NOW, marginMin: 2, to: { group: 'dest', name: 'Marble Arch', stops: [DEST] }, stops: [P, Q, FAR, DEST, NEXT_TO], lines: [bus('159')], trips, ...over });
const here: Situation = { now: NOW, marginMin: 2, doubted: false, spot: { at: HOME, sure: true } };
const rows = (trips: Trip[], situation: Partial<Situation> = {}, arriveBy?: number) => tripRows(answer(trips), { ...here, ...situation }, arriveBy).rows;

test('a trip says when to leave and when you are there', () => {
  expect(rows([trip(9, 20, { alightId: 'nextTo', walkMin: 5 })])).toMatchObject([{ board: P, alight: NEXT_TO, walk: 4, verdict: { kind: 'leave-in', minutes: 3 }, thereAt: NOW + 25 * MIN }]);
});

test('one row for a vehicle: the place to get on with most time to spare', () => {
  expect(rows([trip(9, 20), trip(8, 20, { stopId: 'q' })])).toMatchObject([{ board: Q, walk: 2 }]); // 6 min to spare against 5
  expect(rows([trip(3, 20), trip(4, 20, { stopId: 'q' })])).toMatchObject([{ board: Q }]); // p is too late
  expect(rows([trip(9, 20), trip(9, 20, { vehicle: 'Y' })])).toHaveLength(2);
});

test('the same bus on its next trip is another row', () => expect(rows([trip(9, 20), trip(39, 50)])).toHaveLength(2));

test('too late everywhere, or gone, is no row', () => {
  expect(rows([trip(3, 20)])).toEqual([]);
  expect(rows([trip(-1, 20)], { spot: { at: HOME, sure: false } })).toEqual([]);
});

test('a stop more than 15 minutes away is not used', () => expect(rows([trip(40, 50, { stopId: 'far' })])).toEqual([]));

test('old times or a rough position stay in the list, not sure', () => {
  expect(rows([trip(9, 20, { asOf: NOW - 121 * SEC })])).toMatchObject([{ verdict: { kind: 'not-sure' } }]);
  expect(rows([trip(9, 20)], { doubted: true })).toMatchObject([{ verdict: { kind: 'not-sure' } }]);
  const [rough] = rows([trip(9, 20)], { spot: { at: HOME, sure: false } });
  expect(rough!.verdict).toEqual({ kind: 'not-sure' });
  expect(rough!.walk).toBeUndefined();
});

test('first there comes first', () =>
  expect(rows([trip(7, 40), trip(9, 20, { vehicle: 'Y' }), trip(8, 18, { vehicle: 'Z', walkMin: 5 })]).map(r => r.trip.vehicle)).toEqual(['Y', 'Z', 'X']));

test('a trip that is no quicker than walking is left out, and counted', () => {
  const near = answer([trip(9, 14), trip(9, 13, { vehicle: 'Y' })], { to: { group: 'dest', name: 'D', stops: [stop('dest', 860)] } }); // 14 min on foot
  const { rows, slower } = tripRows(near, here);
  expect(rows.map(r => r.trip.vehicle)).toEqual(['Y']);
  expect(slower).toBe(1);
  expect(tripRows(near, { ...here, spot: { at: HOME, sure: false } }).rows).toHaveLength(2); // nobody knows how far it is
});

test('without a position all trips show, without a walk or a verdict', () => {
  const { spot, ...nowhere } = here;
  const list = tripRows(answer([trip(3, 20), trip(9, 30, { vehicle: 'Y' })]), nowhere).rows;
  expect(list).toHaveLength(2);
  expect(list[0]!.walk ?? list[0]!.verdict).toBeUndefined();
});

test('a bus that GPS has seen pass is not offered there', () => {
  expect(rows([trip(1, 20, { stopId: 'q' })], { spot: { at: HOME, sure: false }, gps: () => 'past' })).toEqual([]);
  expect(rows([trip(9, 20)], { gps: () => 'past' })).toHaveLength(1); // so far off it is on its way round
});

test('minutes to spare count both walks and round the careful way', () => {
  const by = NOW + 30 * MIN;
  expect(rows([trip(9, 17.5, { walkMin: 4 })], {}, by)[0]!.spare).toBe(8);
  expect(rows([trip(9, 27, { walkMin: 4 })], {}, by)[0]!.spare).toBe(-1);
  expect(rows([trip(9, 26, { walkMin: 4 })], {}, by)[0]!.spare).toBe(0);
  expect(rows([trip(9, 17.5)])[0]!.spare).toBeUndefined();
});

test('walking all the way is offered up to half an hour', () => {
  const to = (metres: number) => answer([], { to: { group: 'dest', name: 'D', stops: [stop('d1', metres + 500), stop('d2', metres, { mode: 'Tube' })] } });
  expect(walkAll(to(860), here.spot!)).toBe(14); // to the street, not the platform
  expect(walkAll(to(1840), here.spot!)).toBe(30);
  expect(walkAll(to(1850), here.spot!)).toBeUndefined();
  expect(walkAll(to(860), { at: HOME, sure: false })).toBeUndefined();
});

const OK: Source[] = [{ name: 'Bus', state: 'ok', count: 9 }, { name: 'Tube', state: 'ok', count: 9 }];
const remarks = (over: Partial<Trips>, o: { sources?: Source[]; arriveBy?: number; now?: number } = {}) => {
  const given = answer([], over), found = tripRows(given, { ...here, now: o.now ?? NOW }, o.arriveBy);
  return tripRemarks(given, found, o.sources ?? OK, o.arriveBy, o.now ?? NOW);
};
const tube = (line: string, state: DirectLine['state'], mode: DirectLine['mode'] = 'Tube'): DirectLine => ({ line, mode, state });

test('no line goes there', () => expect(remarks({ lines: [] })).toEqual(['No direct trip from the stops within 15 minutes’ walk. Trips with a change are not covered yet.']));

test('lines go there, and none is coming', () => {
  expect(remarks({ lines: [bus('159'), bus('n3')] })).toEqual(['159 and N3 go there without a change, but none that you can catch is in the live data now.']);
  expect(remarks({ lines: [bus('159')] })).toEqual(['159 goes there without a change, but none that you can catch is in the live data now.']);
  expect(remarks({ lines: ['1', '2', '3', '4', '5', '6', '7', '8'].map(l => bus(l)) })[0]).toMatch(/^1, 2, 3, 4, 5, 6 and 2 more go there/);
});

test('closed, not followed and unknown lines are named, also beside trips', () => {
  const lines = [tube('victoria', 'Closed'), tube('elizabeth', 'NotFollowed', 'Elizabeth'), tube('jubilee', 'StatusUnknown'), bus('159')];
  const said = ['Victoria goes there without a change, but is closed now.', 'Elizabeth line goes there without a change, but is not followed yet.', 'We can’t tell if Jubilee is running, so it is not listed.'];
  expect(remarks({ lines, trips: [trip(9, 20)] })).toEqual(said);
  expect(remarks({ lines: lines.slice(0, 3) })).toEqual(said);
  expect(remarks({ lines: [tube('victoria', 'Closed'), tube('central', 'Closed')] })).toEqual(['Victoria and Central go there without a change, but are closed now.']);
});

test('a dead feed is never called a quiet line', () => {
  const down: Source[] = [{ name: 'Bus', state: 'down', count: 0 }, { name: 'Tube', state: 'ok', count: 9 }];
  expect(remarks({}, { sources: down })).toEqual(['There is no live bus data at the moment, so we can’t say what is coming.']);
  expect(remarks({ lines: [tube('victoria', 'Followed'), bus('159')] }, { sources: down }).join(' ')).toMatch(/no live bus data.*Victoria goes there without a change, but none/);
});

test('beside a trip it is never said that there is none', () => expect(remarks({ lines: [], trips: [trip(9, 20)] })).toEqual([]));

test('an old answer does not say that nothing comes', () => expect(remarks({}, { now: NOW + 3 * MIN })).toEqual(['No times have come for 3 min.']));

test('when walking is quicker than all of them it says so', () =>
  expect(remarks({ trips: [trip(9, 60)], to: { group: 'dest', name: 'D', stops: [stop('dest', 860)] } })).toEqual(['Walking is quicker than anything that is coming.']));

test('arriving later than the live times reach', () => {
  const trips = [trip(9, 20), trip(20, 49.5, { vehicle: 'Y' })];
  expect(remarks({ trips }, { arriveBy: NOW + 60 * MIN })).toEqual(['Live times only reach 09:50, so later trips may be in time too.']);
  expect(remarks({ trips }, { arriveBy: NOW + 30 * MIN })).toEqual([]);
});

test('an arrive-by time that has passed says so', () => expect(remarks({ trips: [trip(9, 20)] }, { arriveBy: NOW - MIN })).toEqual(['08:59 has passed.']));

test('it never says that you can’t get there', () => {
  const states = ['Followed', 'Closed', 'StatusUnknown', 'NotFollowed'] as const;
  for (const lines of [[], ...states.map(s => [tube('victoria', s)])]) for (const state of ['ok', 'degraded', 'down'] as const)
    expect(remarks({ lines }, { sources: [{ name: 'Tube', state, count: 0 }] }).join(' ')).not.toMatch(/can.t get there/i);
});
