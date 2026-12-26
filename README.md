# London transport map

London's buses, Tube, DLR, Overground, Elizabeth line and trams on one live map, moving, and the answer to "when do I have to
leave to catch it?". **Live at [transport.bromputers.co.uk](https://transport.bromputers.co.uk).**

![The live map: central London with trains on their lines and buses on the roads](docs/map.jpg)

A personal project in C#/.NET 10 and TypeScript. It is not an official service: Transport for London and the Department for
Transport do not run, endorse or support it.

## The problem

There is no feed that says where every vehicle is. Transport for London (TfL) publishes *when* a train or bus should reach each stop. Only
buses have open GPS, and a bus reports about every 38 seconds. So most of the work is turning arrival times into positions on
the real track or road, keeping hold of the same train from one answer to the next, and saying plainly what is a guess. Zoomed
in, a position measured by GPS looks different from one that is estimated.

## How it works

```
TfL arrivals (Countdown, Unified API) and bus GPS (Bus Open Data Service)
   -> read             one parser for each feed                              src/Core/Feeds, src/App/Polling
   -> follow           which rows are the same vehicle as last time          src/Core/Tracking
   -> estimate         where it is now and how it moves next                 src/Core/Estimating
   -> live picture     each browser is sent only what is in its view         src/App/Map (WebSocket)
   -> the page         MapLibre and a canvas, on its own base map            web
```

| Part | Where |
|---|---|
| The logic: no network and no clock, so a recorded day can be played through it | `src/Core` |
| Fetching, storage, the web server and the commands | `src/App` |
| Lines and roads, from TfL's routes and OpenStreetMap's tracks | `src/Core/Network` |
| Stop boards and direct trips: walking time, when to leave, minutes to spare | `src/Core/Board`, `src/Core/Trips` |
| The page | `web` |

## Measured

Changes are judged on recordings of the real feeds: `record` keeps every answer, and `replay` runs them through the same code and
prints how far out the map was. These figures are from 26 December 2026, a holiday timetable. A normal weekday is still to be measured.

- **Buses, by distance:** half were drawn within 78 m of where they next reported, 9 in 10 within 224 m (750,000 positions).
- **Buses, by time:** over 30 s late on the map in 1.3% of passes, and over 30 s early in 11.5% (55,000 passes). The road's own speed, learned
  from other buses, brought the two together down from 14.6% to 12.8%.
- **Tube:** half the trains within 105 m, 9 in 10 within 469 m, 9% over 500 m out. About 1,100 jumps an hour are left over the
  whole network, down from 3,500.
- **DLR:** trains carry no ID in the feed. 58% were followed all the way to their destination without doubt; the aim is 80%.

## Run it

Needs the .NET SDK named in `global.json`, Node 22, `jq` and the [`pmtiles`](https://github.com/protomaps/go-pmtiles) program. Keys are free: one from
[TfL](https://api-portal.tfl.gov.uk/) and, for bus GPS, one from the [Bus Open Data Service](https://data.bus-data.dft.gov.uk/).

```bash
cp .env.example .env                       # put the two keys in it
set -a; . ./.env; set +a
tools/fetch-osm.sh                         # rail tracks from OpenStreetMap
tools/fetch-tiles.sh                       # the base map, about 100 MB
dotnet run --project src/App -- import     # stops and routes, about 7 minutes
(cd web && npm ci && npm run build)
dotnet run -c Release --project src/App -- serve    # http://127.0.0.1:8128
```

`serve --pretend` shows made-up vehicles on the real routes, without asking the live feeds.

## Run the checks

```bash
(cd web && npm ci)
./check.sh                                 # .NET tests, web types and unit tests; no keys and no network needed
cd web && npx playwright install chromium && npm run e2e    # the page in a browser, on a phone and a desktop size
```

## Known limits

- London only. National Rail trains are being added: the tracks are done (`rail-routes`), the live times are not.
- Trips are direct ones only, with no changes.
- Between two GPS reports a bus may be held up or not, and nothing says so until the next one. The page shows how far it may be by now.
- Do not rely on it for a journey that matters.

## How AI was used

Built in December 2026 with Claude Code, which wrote nearly all of the code. I chose what to build and in what order, approved the designs,
and checked the map against real buses. Changes were tested against recordings and reviewed by separate agents.

This is a copy without its history. The live site runs from a private repository, which also has the working notes.

## Data and licences

- Powered by TfL Open Data. Contains OS data © Crown copyright and database rights 2016 and Geomni UK Map data © and database rights 2019.
  The files in `tests/fixtures` are answers from TfL's feeds.
- Bus positions: Bus Open Data Service. Contains public sector information licensed under the
  [Open Government Licence v3.0](https://www.nationalarchives.gov.uk/doc/open-government-licence/version/3/).
- Tracks and base map © [OpenStreetMap contributors](https://www.openstreetmap.org/copyright), ODbL; tiles by [Protomaps](https://protomaps.com).
- National Rail places, fetched by `tools/fetch-rail.sh` and not kept here: NaPTAN (Open Government Licence) and the
  [YA Tiploc List](https://github.com/Jnction/YA_Tiploc_List), where each row names its own source and licence.
- The Wix Madefor Text font is under the [SIL Open Font License](web/src/OFL-wix-madefor-text.txt).

No licence is given for reusing this code yet; ask if you would like to.
