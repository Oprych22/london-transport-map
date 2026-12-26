#!/usr/bin/env bash
# Fetches London's rail tracks and Thames ferry routes from OpenStreetMap into data/osm-rail.json. By hand, when a line changes.
# The area reaches Reading, Shenfield and Chesham. Data (c) OpenStreetMap contributors, ODbL.
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p data
query='[out:json][timeout:50][bbox:51.2,-1.1,51.85,0.4];
(
  relation[type=route][route~"^(subway|light_rail|tram)$"][network~"Underground|Docklands|London Trams"];
  relation[type=route][route=train][ref~"^(Liberty|Lioness|Mildmay|Suffragette|Weaver|Windrush|Elizabeth)$"];
)->.lines;
.lines out body;
way(r.lines:""); out skel geom;
way[route=ferry](51.4,-0.32,51.55,0.25); out body geom;'
for attempt in 1 2 3 4 5; do
  # The public server is often busy: it then answers 429, 502 or 504 at once.
  if curl -sf -m 58 --compressed -A london-map-import --data-urlencode "data=$query" -o data/osm-rail.json.new https://overpass-api.de/api/interpreter \
     && jq -e '(.remark | not) and (.elements | length > 1000)' data/osm-rail.json.new > /dev/null; then
    mv data/osm-rail.json.new data/osm-rail.json
    jq -r '"\([.elements[]|select(.type=="relation")]|length) routes, \([.elements[]|select(.type=="way")]|length) ways, as of \(.osm3s.timestamp_osm_base)"' data/osm-rail.json
    exit 0
  fi
  echo "Attempt $attempt failed" >&2; sleep $((attempt * 5))
done
rm -f data/osm-rail.json.new; exit 1
