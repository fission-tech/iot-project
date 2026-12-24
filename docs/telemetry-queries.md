# Milestone 2 — Data access and analytics

M2 provides reusable read-only functions and GET APIs for the local gateway. The calculations work without a model. [Milestone 3](ai-assistant.md) exposes the same functions through MCP for conversational questions. Query implementations now live in src/IoT.Data.

Start `./scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry` and open [the assistant](http://127.0.0.1:5400). Data Explorer, on the **Devices and data** tab, provides inventory, status, latest values, history, summaries and comparisons.

## Use the explorer

1. Select a device and metric. Inventory and Status show the full gateway.
2. Select Live MQTT history, Generated history or Seed history. Selecting generated or seed data fills its available time range. This only reads existing observations.
3. Set From and To using your laptop's local time. The browser converts them to UTC. API results display UTC.
4. Select History or Summary. For Compare, select two or more compatible devices in the Compare devices list.

Summary includes valid/invalid sample counts, minimum, maximum, sample-weighted average, first/last valid values, their observation times and observed change. Empty results return null statistics rather than zero. Good-quality, non-null, finite values contribute to these statistics.

Coverage counts occupied polling slots, including slots with bad readings. Missing slots are an estimate based on the current polling interval. Extra samples within the same slot do not mask gaps. Historical changes to polling interval or engineering units are not reconstructed. Units and register definitions come from the current registry.

Comparisons use one metric, source and time window with matching units and numeric/boolean kind. Highest-average devices are reported only when every requested device has valid samples. Review coverage before interpreting this result. Equal averages retain all ties.

## APIs

The base URL is `http://127.0.0.1:5400/api/data`. Data Explorer uses `GET /api/data/seed-window?device=Pump-01&metric=Temperature` to get the time bounds for a metric's seed data. Add `origin=history` for the generated year. Its `window` field is null when the metric has no such observations.

| GET route | Parameters | Result |
| --- | --- | --- |
| /devices | none | Inventory, equipment types for the known local catalogue, interfaces, units and metric definitions |
| /status | none | Registered/reporting counts, per-device running state, partial telemetry and independent polling status |
| /latest | optional device, metric | Latest retained MQTT observations, units, quality, enabled state and staleness |
| /history | device, metric, optional from, to, origin, limit | Chronological observations with measurement/receipt times and truncation flag |
| /summary | device, metric, optional from, to, origin | Full-window statistics and coverage |
| /compare | devices (comma-separated), metric, optional from, to, origin | Per-device summaries and highest-average devices |

Metric can be its permanent registry ID or an unambiguous name. Names ignore case, spaces, punctuation and leading zeros. `/latest` accepts a metric without a device when only one device has it. Unknown devices or metrics return 404. Device identity includes the gateway node. This local service is configured for `lab/lab-gw`. A different `node` query returns 404, so an identically named device from another gateway cannot be queried accidentally. Additional gateways require explicit registry mappings later.

Reporting means an enabled device has recent telemetry within 30 seconds. Running/stopped requires a fresh good-quality Running measurement. Tank running state is not measured. An empty or unavailable polling snapshot is reported as unavailable. Missing observations remain visible, and old retained observations are stale.

## Period analysis

The MCP tools use these functions in `AnalysisQueries.cs`. They have no GET route.

| Function | Calculation |
| --- | --- |
| Compare periods | Average, range, coverage and average load for each period, and second minus first. Each period names its own source |
| Same load | Readings are grouped into 2-point load bands. Only bands present in both periods count, weighted by the smaller share of time. This keeps a load change from looking like another influence |
| Influence | A straight-line fit of the metric against the influence and load, using the period with more data. It splits the change into influence, load and an unexplained remainder. It warns when the other period lies outside the fitted range |
| Correlation | Correlation and slope, alone and with load held constant. Needs at least three aligned slots |
| Trend | Averages per hour, day or week, and a least-squares slope over all samples. Buckets start at the window's start, so a window from local midnight gives local days |

Two devices are aligned in 15-minute slots for generated history and one-minute slots for live data. Same-load, influence and correlation results leave out slots where the equipment was stopped. Only good, finite values count. Load comes from the metric's own device, or from the influencing device when it has none.

A live period of an hour does not average out the daily cycle, and results say so. Nearby samples are not independent, so no significance is claimed. Correlation does not prove cause.

Incident search opens the assistant's SQLite store read-only. The host passes its path in `IOT_INCIDENT_DATABASE`. It returns the report, decision, review note and whether the incident is live or fictional. Reports and notes are cut to 280 characters.

## Bounds and errors

- Historical source is `mqtt`, `history` or `seed`, defaulting to `mqtt`. `history` is the [generated year](local-simulation.md#generated-history) with one snapshot every 15 minutes. Sources are never combined. Latest uses MQTT only.
- API timestamps require ISO 8601 with `Z` or an explicit timezone offset. Adjacent windows use `[from,to)`, including the start and excluding the end.
- The default window is the last ten minutes. Maximum duration is 31 days, or 366 days for `history`. Reversed, empty or future-ending windows return 400.
- History limit is 1–500, default 500. A separate truncation flag indicates more observations. Summary calculations cover the complete window regardless of this display limit.
- Comparison accepts 2–8 distinct devices with matching units and metric kind.
- Invalid requests return 400, unknown resources 404 and unavailable registry/database dependencies 503. A database outage does not prevent reading registry inventory.
- The APIs expose no SQL execution or writes. The existing SELECT-only database role cannot access simulation truth.

Example in PowerShell:

```powershell
Invoke-RestMethod 'http://127.0.0.1:5400/api/data/devices'
Invoke-RestMethod 'http://127.0.0.1:5400/api/data/status'
Invoke-RestMethod 'http://127.0.0.1:5400/api/data/latest?device=Pump-01&metric=Temperature'
```

For a historical query, use UTC timestamps or URL-encode offsets containing a plus sign. The explorer performs this encoding.

## Checks

```powershell
./scripts/Test-Telemetry.ps1
node tests/deployment/telemetry-api.test.cjs
```

The first creates and removes isolated PostgreSQL schemas. It checks SQL arithmetic, including the period analysis, against hand-computed values without a model. It also covers timezone offsets, boundaries, missing/bad/non-finite values, duplicate slots, limits, renames, source and gateway isolation, comparisons and SELECT-only permissions. The second checks live APIs, the explorer, error responses and a disposable app with an unavailable database. Neither changes existing readings or simulator controls.

Implementation references include PostgreSQL's [timezone-aware timestamps](https://www.postgresql.org/docs/17/datatype-datetime.html) and [aggregate functions](https://www.postgresql.org/docs/17/functions-aggregate.html).
