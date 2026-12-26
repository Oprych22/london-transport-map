#!/usr/bin/env bash
# Fetches what National Rail's lines are made from into data/: the main-line tracks, the stations, and the junctions. By hand, when a line changes.
# Tracks (c) OpenStreetMap contributors, ODbL. Stations: NaPTAN, Open Government Licence. Junctions: YA Tiploc List, each row with its own source and licence (README.md).
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p data
trap 'rm -f data/rail-tracks.json.new data/naptan-rail.csv.new data/rail-places.csv.new' EXIT

# fetch FILE CHECK CURL-ARGUMENTS...: CHECK is a command that is given the new file. The old file stays until a good one is there.
fetch() {
  local file=$1 check=$2 attempt; shift 2
  for attempt in 1 2 3 4 5; do
    # The public server of OpenStreetMap is often busy: it then answers 429, 502 or 504 at once.
    if curl -sfL -m 90 --compressed -A london-map-import -o "$file.new" "$@" && $check "$file.new"; then mv "$file.new" "$file"; echo "$file"; return; fi
    echo "$file: attempt $attempt failed" >&2; sleep $((attempt * 5))
  done
  return 1
}
tracks() { jq -e '(.remark | not) and (.elements | length > 10000)' "$1" > /dev/null; }
stations() { head -1 "$1" | grep -q ATCOCode && [ "$(wc -l < "$1")" -gt 2500 ]; }
places() { head -1 "$1" | grep -q stop_url && [ "$(wc -l < "$1")" -gt 8000 ]; }

# Crossovers belong to it: without them Blackheath to Dartford has no way.
fetch data/rail-tracks.json tracks https://overpass-api.de/api/interpreter --data-urlencode \
  'data=[out:json][timeout:80][bbox:51.2,-1.1,51.85,0.4];way[railway=rail][service!~"^(yard|siding|spur)$"];out skel geom;'
fetch data/naptan-rail.csv stations 'https://naptan.api.dft.gov.uk/v1/access-nodes?dataFormat=csv&atcoAreaCodes=910'
fetch data/rail-places.csv places https://raw.githubusercontent.com/Jnction/YA_Tiploc_List/main/tiplocs-merged.csv
