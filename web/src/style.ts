import type { FilterSpecification, StyleSpecification } from 'maplibre-gl';
import { BUS_RED, INK, STREET, TABLE, THAMES } from './lines.ts';

/** Bus stops show from this zoom, and stations from the other. */
export const STOPS_FROM = 15, STATIONS_FROM = 11.5;

const width = (...stops: number[]) => ['interpolate', ['exponential', 1.6], ['zoom'], ...stops] as never;
const kind = (...kinds: string[]): FilterSpecification => ['in', ['get', 'kind'], ['literal', kinds]];
const LABEL = ['Fira Sans Medium', 'Fira Sans'], halo = { 'text-color': INK, 'text-halo-color': TABLE, 'text-halo-width': 1.6 };

/** How the station names are written; main.ts works out from it where they stand. */
export const NAMES_FROM = 12.5, NAME_OFFSET_EM = 0.7, NAME_WIDTH_EM = 10;
export const nameSize = (zoom: number) => 12 + 4 * Math.min(Math.max((zoom - NAMES_FROM) / (16 - NAMES_FROM), 0), 1);

/** The model table: one quiet ground, white streets, the river. Colour is left to what moves. */
export const style = (origin: string): StyleSpecification => ({
  version: 8,
  sources: {
    base: { type: 'vector', url: `pmtiles://${origin}/tiles/london.pmtiles` },
    rail: { type: 'geojson', data: { type: 'FeatureCollection', features: [] } },
    stations: { type: 'geojson', data: { type: 'FeatureCollection', features: [] } },
    stops: { type: 'geojson', data: { type: 'FeatureCollection', features: [] } },
    marked: { type: 'geojson', data: { type: 'FeatureCollection', features: [] } },
    here: { type: 'geojson', data: { type: 'FeatureCollection', features: [] } },
  },
  layers: [
    { id: 'table', type: 'background', paint: { 'background-color': TABLE } },
    { id: 'parks', type: 'fill', source: 'base', 'source-layer': 'landuse', filter: kind('park', 'nature_reserve', 'forest', 'wood', 'golf_course', 'cemetery', 'recreation_ground', 'grass'), paint: { 'fill-color': '#D8E2DC' } },
    { id: 'water', type: 'fill', source: 'base', 'source-layer': 'water', filter: ['==', ['geometry-type'], 'Polygon'], paint: { 'fill-color': THAMES } },
    { id: 'buildings', type: 'fill', source: 'base', 'source-layer': 'buildings', minzoom: 14, paint: { 'fill-color': '#D9DFE5' } },
    { id: 'minor', type: 'line', source: 'base', 'source-layer': 'roads', minzoom: 12, filter: kind('minor_road'), layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': STREET, 'line-width': width(12, 0.4, 14, 1.6, 18, 16) } },
    { id: 'major', type: 'line', source: 'base', 'source-layer': 'roads', filter: kind('major_road', 'highway'), layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': STREET, 'line-width': width(8, 0.5, 12, 1.8, 14, 5, 18, 28) } },
    { id: 'rail', type: 'line', source: 'rail', layout: { 'line-join': 'round', 'line-cap': 'round' }, paint: { 'line-color': ['get', 'colour'], 'line-width': width(9, 1, 12, 2, 16, 3.5), 'line-opacity': 0.75 } },
    {
      id: 'street-names', type: 'symbol', source: 'base', 'source-layer': 'roads', minzoom: 14.5, filter: kind('major_road'),
      layout: { 'symbol-placement': 'line', 'text-field': ['get', 'name'], 'text-font': ['Fira Sans'], 'text-size': 12 }, paint: { ...halo, 'text-color': '#4A5765', 'text-halo-color': STREET },
    },
    {
      id: 'places', type: 'symbol', source: 'base', 'source-layer': 'places', maxzoom: 13, filter: ['in', ['get', 'kind_detail'], ['literal', ['suburb', 'quarter', 'town', 'village', 'borough']]],
      layout: { 'text-field': ['get', 'name'], 'text-font': ['Fira Sans'], 'text-size': 13, 'text-padding': 12, 'symbol-sort-key': ['coalesce', ['get', 'min_zoom'], 20] }, paint: { ...halo, 'text-color': '#4A5765' },
    },
    {
      id: 'line-names', type: 'symbol', source: 'rail', minzoom: 11.5,
      layout: { 'symbol-placement': 'line', 'symbol-spacing': 420, 'text-field': ['get', 'name'], 'text-font': LABEL, 'text-size': 12 }, paint: { ...halo, 'text-halo-width': 2 },
    },
    { id: 'about-here', type: 'fill', source: 'here', filter: ['==', ['geometry-type'], 'Polygon'], paint: { 'fill-color': INK, 'fill-opacity': 0.12 } },
    { id: 'stops', type: 'circle', source: 'stops', minzoom: STOPS_FROM, paint: { 'circle-color': STREET, 'circle-stroke-color': BUS_RED, 'circle-stroke-width': 1.75, 'circle-radius': width(15, 4, 16, 8.5, 18, 11) } },
    { id: 'stop-letters', type: 'symbol', source: 'stops', minzoom: 16, layout: { 'text-field': ['get', 'letter'], 'text-font': LABEL, 'text-size': 11, 'text-allow-overlap': true }, paint: { 'text-color': INK } },
    { id: 'station-dots', type: 'circle', source: 'stations', minzoom: STATIONS_FROM, paint: { 'circle-color': STREET, 'circle-stroke-color': INK, 'circle-stroke-width': width(11, 1, 15, 2), 'circle-radius': width(11, 1.5, 15, 5) } },
    {
      id: 'station-names', type: 'symbol', source: 'stations', minzoom: NAMES_FROM,
      layout: { 'text-field': ['get', 'name'], 'text-font': LABEL, 'text-size': ['interpolate', ['linear'], ['zoom'], NAMES_FROM, 12, 16, 16], 'text-max-width': NAME_WIDTH_EM, 'text-variable-anchor': ['left', 'right', 'top', 'bottom'], 'text-radial-offset': NAME_OFFSET_EM, 'text-justify': 'auto' }, paint: halo,
    },
    { id: 'marked', type: 'circle', source: 'marked', paint: { 'circle-color': 'rgba(0,0,0,0)', 'circle-stroke-color': INK, 'circle-stroke-width': 3, 'circle-radius': 15 } },
    { id: 'here', type: 'circle', source: 'here', filter: ['==', ['geometry-type'], 'Point'], paint: { 'circle-color': INK, 'circle-stroke-color': STREET, 'circle-stroke-width': 3, 'circle-radius': 8 } },
  ],
});
