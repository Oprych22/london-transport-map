#!/usr/bin/env bash
# Cuts London's base map out of the Protomaps build of OpenStreetMap into data/london.pmtiles. By hand, a few times a year.
# Same area as fetch-osm.sh. Data (c) OpenStreetMap contributors, ODbL. Needs the go-pmtiles program: PMTILES=/path/to/pmtiles.
# Usage: tools/fetch-tiles.sh [yyyymmdd], default yesterday's build (builds are kept for about a week).
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p data
build=${1:-$(date -u -d yesterday +%Y%m%d)}
"${PMTILES:-pmtiles}" extract "https://build.protomaps.com/$build.pmtiles" data/london.pmtiles.new --bbox=-1.1,51.2,0.4,51.85 --maxzoom=14
mv data/london.pmtiles.new data/london.pmtiles
ls -lh data/london.pmtiles
