import '@fontsource/fira-sans/latin-400.css';
import '@fontsource/fira-sans/latin-500.css';
import '@fontsource/fira-sans/latin-600.css';
import '@fontsource/fira-sans-extra-condensed/latin-600.css';
import 'maplibre-gl/dist/maplibre-gl.css';
import './page.css';
import { Map as TheMap, NavigationControl, addProtocol, setWorkerUrl, type GeoJSONSource } from 'maplibre-gl';
import workerUrl from 'maplibre-gl/dist/maplibre-gl-worker.mjs?worker&url';
import { Protocol } from 'pmtiles';
import { Fleet } from './animate.ts';
import { stopsIn } from './ask.ts';
import { Clock } from './clock.ts';
import { HOLLOW_FROM, Painter, type Route, type View } from './draw.ts';
import { GROUPS, lineOf } from './lines.ts';
import type { Closed, Message, Mode, RouteInfo, Source, Station } from './messages.ts';
import type { Box } from './labels.ts';
import { make, Panel, type Choice } from './panel.ts';
import { apart, decode, flat, round, Track, type LonLat } from './route.ts';
import { Connection } from './socket.ts';
import { boxAround, coarse, outward, Whereabouts, whereText } from './location.ts';
import { gpsSays, type Departure, type Seen, type Sight, type Stop } from './board.ts';
import type { Place as StopPlace } from './live-panel.ts';
import { SavedPlaces } from './saved.ts';
import { StopsPanel } from './stops.ts';
import { TripsPanel, type TripWorld } from './tripsPanel.ts';
import { NAMES_FROM, NAME_OFFSET_EM, NAME_WIDTH_EM, nameSize, STATIONS_FROM, STOPS_FROM, style } from './style.ts';
import { metres, type LatLon } from './verdict.ts';
import { around, Tiles } from './tiles.ts';
import { filterTexts } from './words.ts';

const byId = (id: string) => document.getElementById(id)!;
const calm = matchMedia('(prefers-reduced-motion: reduce)');
const clock = new Clock(), fleet: Fleet = new Fleet(route => routes.get(route)?.mode), painter = new Painter(byId('vehicles') as HTMLCanvasElement);
const routes = new Map<string, Route>();
const modes = new Set<Mode>(GROUPS.flatMap(g => g.modes));
let selected: string | undefined, sources: Source[] = [], closed: Closed[] = [], note: string | undefined, connected = true, routesFailed = false;
/** Which import our routes came from. */
let network: string | undefined;

setWorkerUrl(workerUrl);
const archive = new Protocol(), BASE = `${location.origin}/tiles/london.pmtiles`, FINEST = 14; // as in tools/fetch-tiles.sh
const tiles = new Tiles(async name => (await archive.tile({ url: `pmtiles://${BASE}/${name}`, type: 'arrayBuffer' }, new AbortController())).data as Uint8Array);
addProtocol('pmtiles', async (request, stop) => {
  if (request.type === 'json') return archive.tile(request, stop);
  const data = await tiles.get(request.url.split('/').slice(-3).join('/'));
  stop.signal.throwIfAborted();
  return { data };
});
// The map draws its own text with the page's fonts, so they have to be there first.
await Promise.allSettled(['400 16px "Fira Sans"', '500 16px "Fira Sans"', '600 16px "Fira Sans Extra Condensed"'].map(f => document.fonts.load(f)));

/** Where a link points: "#15/51.5033/-0.1125". The page does not write its own address so, or the next visit would open there and not where the person is. */
function linked(): { center: [number, number]; zoom: number } | undefined {
  const [zoom, lat, lon, ...more] = location.hash.slice(1).split('/').map(Number);
  return zoom && lat && lon && more.length === 0 ? { center: [lon, lat], zoom } : undefined;
}
const link = linked(), LAST = 'last place';
/** After a reload, for when the phone does not say where they are. */
function last(): string | null { try { return sessionStorage.getItem(LAST); } catch { return null; } }

const map = new TheMap({
  container: 'map', style: style(location.origin),
  center: [-0.118, 51.509], zoom: innerWidth < 700 ? 11.2 : 12.3, minZoom: 8.5, maxZoom: 18.5, maxBounds: [[-1.6, 51.0], [0.9, 52.05]],
  ...(link ?? (JSON.parse(last() ?? '{}') as object)),
  pixelRatio: Math.min(devicePixelRatio, 2), fadeDuration: 0, dragRotate: false, pitchWithRotate: false, touchPitch: false, maxPitch: 0, renderWorldCopies: false,
  attributionControl: false, // the footer has it; on a phone behind its "i"
});
addEventListener('hashchange', () => { const to = linked(); if (to) map.jumpTo(to); });
map.on('moveend', () => {
  const { lng, lat } = map.getCenter();
  try { sessionStorage.setItem(LAST, JSON.stringify({ center: [lng, lat], zoom: map.getZoom() })); } catch { /* then a reload starts at the beginning */ }
});
map.touchZoomRotate.disableRotation();
map.keyboard.disableRotation();
map.addControl(new NavigationControl({ showCompass: false }), 'bottom-right');
map.getCanvas().setAttribute('aria-label', 'Map of London. Arrow keys move it, plus and minus zoom, Enter opens the vehicle or stop nearest the middle.');

/** inSight: also brings it into sight. */
function select(key: string | undefined, inSight = true): void {
  selected = key;
  toFit = undefined;
  const vehicle = key === undefined ? undefined : fleet.get(key), line = vehicle && routes.get(vehicle.r)?.line;
  if (map.getLayer('rail')) map.setPaintProperty('rail', 'line-opacity', line === undefined ? 0.75 : ['case', ['==', ['get', 'line'], line], 0.75, 0.15]);
  look();
  if (key !== undefined && inSight) requestAnimationFrame(() => { paint(); const at = painter.where(key); if (at) keepInSight(at); });
}

const panel = new Panel(byId('panel'), () => clock.now(), select, makeRoom, () => {
  stopsPanel.left();
  tripsPanel.left();
  whereabouts.resume(); // the dot goes on following them
  foldAbout();
});

/** The vehicle of a trip and the stop to catch it at, until both are on the screen. The server sends a far one only when it is asked for. */
let toFit: { key: string; stop: LatLon; until: number } | undefined;

function fitBoth(): void {
  if (!toFit) return;
  const { key, stop, until } = toFit, now = clock.now(), place = fleet.place(key, now), route = place && routes.get(place.vehicle.r);
  if (!place || !route) {
    if (now < until) return;
    toFit = undefined;
    return bring(stop);
  }
  toFit = undefined;
  const [lon, lat] = place.vehicle.off ?? round(route.track.at(place.metres));
  map.fitBounds([[Math.min(lon, stop.lon), Math.min(lat, stop.lat)], [Math.max(lon, stop.lon), Math.max(lat, stop.lat)]], { padding: { top: 90, bottom: 70, left: 50, right: 50 }, maxZoom: 16, duration: 0 });
}
setInterval(fitBoth, 300);

/* Drawing */

function view(): View {
  const { lng, lat } = map.getCenter(), [x, y] = flat([lng, lat]), zoom = map.getZoom(), scale = 512 * 2 ** zoom, box = map.getContainer();
  return { x, y, zoom, scale, width: box.clientWidth, height: box.clientHeight, metresPerPixel: (40_075_017 * Math.cos((lat * Math.PI) / 180)) / scale };
}

function paint(): void {
  // Without motion they step every 3 s instead of gliding.
  const now = calm.matches ? Math.floor(clock.now() / 3000) * 3000 : clock.now();
  painter.draw(view(), { fleet, routes, modes, calm: calm.matches, names: nameBoxes(), ...(selected === undefined ? {} : { selected }) }, now);
}

/** Where each station name stands, from its station. The map does not say, so it is asked what is at each of the four places the name may take. */
let written: { at: LatLon; box: Box }[] = [];
const ruler = document.createElement('canvas').getContext('2d')!;
function findNames(): void {
  written = [];
  if (map.getZoom() < NAMES_FROM || !map.getLayer('station-names')) return;
  const shown = new Set(map.queryRenderedFeatures({ layers: ['station-names'] }).map(f => f.properties.name as string)), size = nameSize(map.getZoom()), off = NAME_OFFSET_EM * size;
  const bounds = map.getBounds();
  ruler.font = `500 ${size}px "Fira Sans"`;
  for (const { name, lat, lon } of stations) {
    if (!shown.has(name) || !bounds.contains([lon, lat])) continue;
    const width = ruler.measureText(name).width, most = NAME_WIDTH_EM * size, w = Math.min(width, most) / 2, h = (Math.ceil(width / most) * size * 1.2) / 2;
    const { x, y } = map.project([lon, lat]);
    for (const [dx, dy] of [[off + w, 0], [-off - w, 0], [0, off + h], [0, -off - h]] as const)
      if (map.queryRenderedFeatures([x + dx, y + dy], { layers: ['station-names'] }).some(f => f.properties.name === name)) {
        written.push({ at: { lat, lon }, box: [dx - w, dy - h, dx + w, dy + h] });
        break;
      }
  }
}
map.on('idle', findNames);
const nameBoxes = (): Box[] => (map.getZoom() < NAMES_FROM ? [] : written.map(({ at, box: [left, top, right, bottom] }) => {
  const { x, y } = map.project([at.lon, at.lat]);
  return [x + left, y + top, x + right, y + bottom];
}));

let paintedByMap = false;
map.on('render', () => { paint(); paintedByMap = true; }); // together with the map, so nothing swims while it is dragged
const showRate = new URLSearchParams(location.search).has('fps') ? rateMeter() : undefined;
(function frame() {
  if (!paintedByMap) paint();
  paintedByMap = false;
  showRate?.();
  requestAnimationFrame(frame);
})();

function rateMeter(): () => void {
  const box = make('p', 'rate');
  document.body.append(box);
  let frames = 0, since = performance.now(), slowest = 0, last = since;
  return () => {
    const now = performance.now();
    frames++;
    slowest = Math.max(slowest, now - last);
    last = now;
    if (now - since < 1000) return;
    box.textContent = `${Math.round((frames * 1000) / (now - since))} frames a second, slowest ${Math.round(slowest)} ms, ${fleet.size.toLocaleString('en-GB')} vehicles`;
    [frames, since, slowest] = [0, now, 0];
  };
}

/* Choosing a vehicle */

const choiceOf = (key: string): Choice | undefined => {
  const vehicle = fleet.get(key), route = vehicle && routes.get(vehicle.r);
  return route && { key, line: lineOf(route.line, route.mode).name, to: vehicle.to ?? route.to };
};

function open(x: number, y: number, within: number): void {
  const { lat, lng } = map.unproject([x, y]);
  if (placing) return whereabouts.put({ lat, lon: lng });
  if (picking) return picking({ lat, lon: lng }, placesAt(x, y, within)[0]);
  const choices = [...painter.pick(x, y, within).map(choiceOf).filter(c => c !== undefined), ...stopsAt(x, y, within)];
  if (choices.length > 1) panel.choose(choices);
  else if (choices[0]?.open) choices[0].open();
  else if (choices[0]) void panel.show(choices[0]);
  else if (!byId('panel').hidden) panel.close();
}
map.on('click', event => open(event.point.x, event.point.y, 18));
map.getCanvas().addEventListener('keydown', event => {
  if (event.key !== 'Enter') return;
  const box = map.getContainer();
  open(box.clientWidth / 2, box.clientHeight / 2, 120);
});

/** Moves the map when what was tapped is under the panel, the buttons or the footer. */
function keepInSight([x, y]: [number, number]): void {
  const { clientWidth: width, clientHeight: height } = map.getContainer(), low = height - document.querySelector('.foot')!.clientHeight;
  if (x < 50 || x > width - 50 || y < 110 || y > low - 40) map.panBy([x - width / 2, y - (70 + low) / 2]);
}

/**
 * The panel stands beside the map, not over it: Chrome left part of a half-covered map blank (2026-12-25), and a phone need not draw
 * what nobody sees. The streets stay where they were on the screen.
 */
function makeRoom(change: () => void): void {
  const middle = () => {
    const box = map.getContainer().getBoundingClientRect();
    return [box.left + box.width / 2, box.top + box.height / 2] as const;
  };
  const [x, y] = middle();
  change();
  map.resize();
  const [toX, toY] = middle();
  map.panBy([toX - x, toY - y], { duration: 0 });
}

/* Stops, and where the person is */

const nothing = { type: 'FeatureCollection', features: [] } as const;
const point = (at: LatLon, properties = {}) => ({ type: 'Feature', properties, geometry: { type: 'Point', coordinates: [at.lon, at.lat] } }) as const;
let stations: Station[] = [], busStops: Stop[] = [], placing = false, picking: Parameters<TripWorld['picking']>[0], marked: StopPlace | undefined, wasHere = false;
/** They asked to be put in the middle, and the phone has not answered yet. */
let centring = false, hereNote: string | undefined, hereNoteEnds: ReturnType<typeof setTimeout> | undefined;

const whereabouts = new Whereabouts(isSecureContext ? navigator.geolocation : undefined, () => {
  showHere();
  stopsPanel.moved();
  tripsPanel.moved();
});
const world: TripWorld = {
  now: () => clock.now(), where: whereabouts, sources: () => sources, pretend: () => !byId('pretend').hidden, gps: seenByGps, last: lastSeen,
  placing: on => {
    placing = on;
    document.body.classList.toggle('placing', on);
  },
  picking: on => {
    picking = on;
    document.body.classList.toggle('placing', on !== undefined);
  },
  follow: (key, stop) => {
    select(key, false);
    if (key !== undefined && stop) toFit = { key, stop, until: clock.now() + 6000 };
    fitBoth();
  },
  mark: (stop, still = false) => {
    marked = stop;
    map.getSource<GeoJSONSource>('marked')?.setData(stop ? point(stop) : nothing);
    if (stop && !still) requestAnimationFrame(() => bring(stop));
  },
};
const saved = new SavedPlaces(() => localStorage);
const tripsPanel = new TripsPanel(panel, world, saved), stopsPanel = new StopsPanel(panel, world, saved, stop => tripsPanel.go(stop));
byId('where-to').onclick = () => tripsPanel.choose();

byId('near-me').onclick = () => {
  wasHere = false;
  stopsPanel.near();
  showHere();
};

byId('centre').onclick = () => {
  [centring, wasHere, toFit] = [true, true, undefined];
  if (whereabouts.spot && whereabouts.fresh) centre();
  else whereabouts.find();
};

/** Puts the person exactly in the middle once it is known where they are. What the server is told of it is coarse: see look(). */
function centre(): void {
  const { spot, state } = whereabouts;
  if (state === 'none') return;
  centring = state === 'finding';
  if (!spot) return sayHere(whereText(whereabouts));
  if (!inLondon(spot.at)) return sayHere('You are outside London, where this map ends.');
  sayHere(undefined);
  map.jumpTo({ center: [spot.at.lon, spot.at.lat], zoom: Math.max(map.getZoom(), STOPS_FROM + 0.2) });
}

function sayHere(text: string | undefined): void {
  hereNote = text;
  clearTimeout(hereNoteEnds);
  if (text !== undefined && !centring) hereNoteEnds = setTimeout(() => sayHere(undefined), 8000);
  words();
}

/* The person's place, from the start: a link to a place is left alone, and so is a map they have moved themselves. */
map.on('movestart', event => {
  if (!(event as { originalEvent?: Event }).originalEvent) return;
  wasHere = true;
  if (!centring) return;
  centring = false;
  sayHere(undefined);
});
if (!link && isSecureContext && 'geolocation' in navigator) whereabouts.find();
setInterval(() => { if (!document.hidden) whereabouts.check(); }, 5000);

/** The stops and stations drawn within reach of a point, nearest first. */
function placesAt(x: number, y: number, within: number): StopPlace[] {
  const zoom = map.getZoom(), all: StopPlace[] = [
    ...(zoom >= STATIONS_FROM ? stations.filter(s => modes.has(s.mode)) : []),
    ...(zoom >= STOPS_FROM && modes.has('Bus') ? busStops : []),
  ];
  const near = all.map(stop => { const at = map.project([stop.lon, stop.lat]); return { stop, far: Math.hypot(at.x - x, at.y - y) }; })
    .filter(s => s.far <= within).sort((a, b) => a.far - b.far);
  const seen = new Set<string>();
  return near.filter(s => s.far <= near[0]!.far + 6 && !seen.has(s.stop.group) && seen.add(s.stop.group)).slice(0, 4).map(s => s.stop);
}
const stopsAt = (x: number, y: number, within: number): Choice[] =>
  placesAt(x, y, within).map(stop => ({ key: stop.group, line: stop.letter ?? '', to: stop.name, open: () => stopsPanel.stop(stop) }));

/** Brings a stop into sight: a small move when it is on the screen, else the map goes there. */
function bring(stop: LatLon): void {
  const at = map.project([stop.lon, stop.lat]), { clientWidth: width, clientHeight: height } = map.getContainer();
  if (at.x >= 0 && at.y >= 0 && at.x <= width && at.y <= height) keepInSight([at.x, at.y]);
  else map.jumpTo({ center: [stop.lon, stop.lat], zoom: Math.max(map.getZoom(), STOPS_FROM) });
}

const inLondon = ({ lat, lon }: LatLon) => lat > 51.2 && lat < 51.8 && lon > -0.75 && lon < 0.45;

/** The dot, and how far off it may be. The first time the map goes there, but only to about there: the server is told where the map looks. */
function showHere(): void {
  const { spot, accuracyM } = whereabouts;
  const ring = spot && accuracyM > 25 ? [{ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [Array.from({ length: 49 }, (_, i) => {
    const angle = (i * Math.PI) / 24, lat = accuracyM / 111_195;
    return [spot.at.lon + (Math.cos(angle) * lat) / Math.cos((spot.at.lat * Math.PI) / 180), spot.at.lat + Math.sin(angle) * lat];
  })] } } as const] : [];
  map.getSource<GeoJSONSource>('here')?.setData(spot ? { type: 'FeatureCollection', features: [...ring, point(spot.at)] } : nothing);
  if (centring) return centre();
  if (!spot || wasHere || whereabouts.by === 'tap' || !inLondon(spot.at)) return;
  wasHere = true;
  if (marked || selected !== undefined) return; // they are looking at something
  const { lat, lon } = coarse(spot.at);
  map.jumpTo({ center: [lon, lat], zoom: STOPS_FROM + 0.2 }); // so near that the stops show, so far that the dot is in sight
}

/** A measured position near the stop says more than the predicted time. Only for vehicles the map has. */
function seenByGps(departure: Departure): Seen {
  const place = departure.vehicle === undefined ? undefined : fleet.place(departure.vehicle, clock.now());
  return place && !place.quiet ? gpsSays(place.vehicle, departure.call, place.metres) : undefined;
}

/** Only for a call on the trip it was measured on. */
function lastSeen(departure: Departure): Sight | undefined {
  const now = clock.now(), place = departure.vehicle === undefined ? undefined : fleet.place(departure.vehicle, now), { call } = departure;
  if (!place || place.quiet || !call || place.vehicle.how !== 'gps' || place.vehicle.p === undefined || place.vehicle.r !== call.route) return undefined;
  return { agoMs: now - place.vehicle.at, shortM: call.metres - place.vehicle.p };
}

let stopsArea = '';
/** The bus stops for the part of the map on the screen. */
async function fetchStops(): Promise<void> {
  if (map.getZoom() < STOPS_FROM) return;
  const { lat, lng } = map.getCenter(), { metresPerPixel, width, height } = view(), seen = map.getBounds();
  const [west, south, east, north] = stopsArea.split(',').map(Number) as [number, number, number, number];
  if (stopsArea && seen.getWest() >= west && seen.getSouth() >= south && seen.getEast() <= east && seen.getNorth() <= north) return;
  // Half a screen more on each side, so that a swipe finds its stops there. Not on a screen so large that the server would refuse the box.
  const border = Math.max(width, height) * metresPerPixel < 3000 ? 2 : 1;
  const box = boxAround({ lat, lon: lng }, (metresPerPixel * width * border) / 2, (metresPerPixel * height * border) / 2), area = box.join(',');
  stopsArea = area;
  try {
    const answer = await stopsIn(box);
    if (area !== stopsArea) return;
    if (typeof answer === 'number') throw new Error(String(answer));
    const { stops, cut } = answer;
    if (cut) stopsArea = ''; // some are missing: the next move asks again, round the new middle
    // A stop inside a station opens the whole station, so it goes by its own letter only when it stands alone.
    busStops = stops.filter(s => s.mode === 'Bus');
    map.getSource<GeoJSONSource>('stops')?.setData({ type: 'FeatureCollection', features: busStops.map(s => point(s, { letter: s.letter ?? '' })) });
  } catch { if (area === stopsArea) stopsArea = ''; } // asked again at the next move
}
map.on('moveend', () => void fetchStops());

/* Filters, notices and the key */

const buttons = new Map(GROUPS.map(group => {
  const button = make('button', 'filter', make('span', 'filter-name', group.name), ' ', make('span', 'filter-detail'));
  button.setAttribute('aria-pressed', 'true');
  button.onclick = () => {
    const show = button.getAttribute('aria-pressed') !== 'true';
    button.setAttribute('aria-pressed', String(show));
    for (const mode of group.modes) if (show) modes.add(mode); else modes.delete(mode);
    const shown = selected === undefined ? undefined : routes.get(fleet.get(selected)?.r ?? '');
    if (shown && !modes.has(shown.mode)) panel.close();
    showRail();
  };
  byId('filters').append(button);
  return [group.name, button] as const;
}));

function showRail(): void {
  for (const layer of ['rail', 'line-names']) if (map.getLayer(layer)) map.setFilter(layer, ['in', ['get', 'mode'], ['literal', [...modes]]]);
  for (const layer of ['stops', 'stop-letters']) if (map.getLayer(layer)) map.setLayoutProperty(layer, 'visibility', modes.has('Bus') ? 'visible' : 'none');
}

function words(): void {
  const lines = [...new Map([...routes.values()].map(r => [r.line, { line: r.line, mode: r.mode }])).values()];
  for (const text of filterTexts(sources, closed, lines)) {
    const button = buttons.get(text.name)!;
    button.querySelector('.filter-detail')!.textContent = text.detail;
    button.classList.toggle('trouble', text.trouble);
    button.classList.toggle('counted', /^[\d,]+$/.test(text.detail));
  }
  const notices = [
    !connected && 'Connection lost. Trying again.',
    connected && !fleet.current && 'Getting fresh positions…',
    routesFailed && 'The routes did not load. Trying again.',
    note,
    hereNote,
  ].filter(n => typeof n === 'string');
  const box = byId('notices');
  if (box.textContent !== notices.join('')) box.replaceChildren(...notices.map(n => make('p', '', n)));
}

/** Says what solid and hollow mean, and promises GPS only where some position is measured. */
function key(): void {
  const gps = [...fleet.keys()].some(k => fleet.get(k)?.how === 'gps'), near = map.getZoom() >= HOLLOW_FROM;
  const says = near ? (gps ? 'both' : 'hollow') : gps ? 'zoom' : fleet.size > 0 ? 'estimated' : 'nothing', box = byId('key');
  if (box.dataset.says === says) return;
  box.dataset.says = says;
  const hollow = [make('span', 'hollow'), 'Estimated'];
  box.replaceChildren(...{
    both: [make('span', 'solid'), 'GPS', ...hollow], hollow, zoom: ['Zoom in to see which positions are GPS'], estimated: ['All positions here are estimated'], nothing: [],
  }[says]);
}
/* On a phone the key and the credits wait behind the "i". */
function foldAbout(fold = true): void {
  byId('about').setAttribute('aria-expanded', String(!fold));
  document.body.classList.toggle('about-open', !fold);
}
byId('about').onclick = () => foldAbout(document.body.classList.contains('about-open'));
map.on('zoom', key);
key();
words();

/* Data */

const connection = new Connection(clock, (message: Message) => {
  if (message.type === 'sources') ({ sources, closed, note } = message);
  else if (message.type === 'gone') fleet.gone(message.keys);
  else if (message.type !== 'time') {
    if (network !== undefined && message.network !== undefined && message.network !== network) return location.reload(); // its metres are along routes we do not have
    byId('pretend').hidden = !message.pretend;
    fleet[message.type](message.vehicles, message.stepSec);
    if (message.type === 'full') map.resize(); // the bar takes some of the height
  }
  words();
  key();
}, open => { connected = open; words(); }, () => {
  fleet.doubt();
  stopsPanel.returned(true);
  tripsPanel.returned(true);
});

/** Vehicles come only for what is on the screen and a border around it, and for the open one wherever it is. */
function look(): void {
  const bounds = map.getBounds(), round = (degrees: number) => Number(degrees.toFixed(5));
  const [west, south, east, north] = [round(bounds.getWest()), round(bounds.getSouth()), round(bounds.getEast()), round(bounds.getNorth())];
  if (west >= east || south >= north) return; // a window without a size
  const { lat, lng } = map.getCenter(), { spot } = whereabouts, box: [number, number, number, number] = [west, south, east, north];
  const onThem = spot !== undefined && metres(spot.at, { lat, lon: lng }) < 150;
  connection.looks({ type: 'view', bbox: onThem ? outward(box) : box, zoom: map.getZoom(), ...(selected === undefined ? {} : { chosen: selected }) });
}
map.on('move', look);

/** The streets just outside the screen, so that they are there when a swipe brings them in. Not before the first ones are drawn: those come first. */
function fetchAhead(): void {
  const box = map.getBounds();
  tiles.ahead(around({ west: box.getWest(), south: box.getSouth(), east: box.getEast(), north: box.getNorth() }, map.getZoom(), FINEST));
}
map.once('idle', () => { fetchAhead(); map.on('move', fetchAhead); });
look();
connection.open();

document.addEventListener('visibilitychange', () => {
  if (document.hidden) {
    fleet.hidden(Date.now());
    whereabouts.leave();
  } else {
    whereabouts.resume();
    const long = fleet.shown(Date.now());
    if (long) {
      words();
      connection.open();
    }
    stopsPanel.returned(long);
    tripsPanel.returned(long);
  }
});

async function load<T>(address: string): Promise<T> {
  for (let wait = 1000; ; wait = Math.min(wait * 2, 30_000)) {
    try {
      const answer = await fetch(address);
      if (answer.ok) {
        const body = await answer.json() as T;
        network ??= answer.headers.get('etag')?.replace(/^W\/|"/g, '');
        routesFailed = false;
        words();
        return body;
      }
    } catch { /* said below, and tried again */ }
    routesFailed = true;
    words();
    await new Promise(done => setTimeout(done, wait));
  }
}

function keep(infos: RouteInfo[]): void {
  for (const { id, line, mode, to, length, shape } of infos) routes.set(id, { line, mode, to, track: new Track(decode(shape), length) });
  words();
}

const loaded = new Promise<void>(done => { if (map.isStyleLoaded()) done(); else map.once('load', () => done()); });
const rail = await load<RouteInfo[]>('/api/routes/rail');
keep(rail);
void load<RouteInfo[]>('/api/routes/bus').then(keep);
stations = await load<Station[]>('/api/stations');
await loaded;
/** One direction of each line, as both run on nearly the same tracks, and the other only where it goes its own way. */
function railShapes(): { route: RouteInfo; shape: LonLat[] }[] {
  const shown = rail.filter(r => r.mode !== 'RiverBus');
  return [...new Set(shown.map(r => r.line))].flatMap(id => {
    const line = shown.filter(r => r.line === id);
    const [out, back] = ['/outbound/', '/inbound/'].map(way => line.filter(r => r.id.includes(way)).map(r => decode(r.shape))) as [LonLat[][], LonLat[][]];
    return [...out, ...apart(back, out)].map(shape => ({ route: line[0]!, shape }));
  });
}
map.getSource<GeoJSONSource>('rail')!.setData({
  type: 'FeatureCollection',
  features: railShapes().map(({ route, shape }) => {
    const line = lineOf(route.line, route.mode);
    return { type: 'Feature', properties: { line: route.line, mode: route.mode, name: line.name, colour: line.colour }, geometry: { type: 'LineString', coordinates: shape } };
  }),
});
map.getSource<GeoJSONSource>('stations')!.setData({
  type: 'FeatureCollection',
  features: stations.filter(s => s.mode !== 'RiverBus').map(s => ({ type: 'Feature', properties: { name: s.name }, geometry: { type: 'Point', coordinates: [s.lon, s.lat] } })),
});
showRail();
showHere();
if (marked) map.getSource<GeoJSONSource>('marked')!.setData(point(marked));
void fetchStops();
document.body.dataset.ready = 'true';
