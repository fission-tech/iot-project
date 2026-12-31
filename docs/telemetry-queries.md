# Milestone 2 — Data access and analytics

M2 provides reusable read-only functions and GET APIs for the local gateway. The calculations work without a model. [Milestone 3](ai-assistant.md) exposes the same functions through MCP for conversational questions. Query implementations now live in src/IoT.Data.

Start `./scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry` and open [the assistant](http://127.0.0.1:5400). Data Explorer, on the **Devices and data** tab, provides inventory, status, latest values, history, summaries and comparisons.

## Use the explorer

1. Select a device and metric. Inventory and Status show the full gateway.
2. Set From and To using your laptop's local time. The browser converts them to UTC. API results display UTC.
3. Select History or Summary. For Compare, select two or more compatible devices in the Compare devices list.

Summary includes valid/invalid sample counts, minimum, maximum, sample-weighted average, first/last valid values, their observation times and observed change. Empty results return null statistics rather than zero. Good-quality, non-null, finite values contribute to these statistics.

Coverage counts occupied polling slots, including slots with bad readings. Missing slots are an estimate based on the current polling interval. Extra samples within the same slot do not mask gaps. Historical changes to polling interval or engineering units are not reconstructed. Units and register definitions come from the current registry.

Comparisons use one metric and time window with matching units and numeric/boolean kind. Highest-average devices are reported only when every requested device has valid samples. Review coverage before interpreting this result. Equal averages retain all ties.

## APIs

The base URL is `http://127.0.0.1:5400/api/data`.

| GET route | Parameters | Result |
| --- | --- | --- |
| /devices | none | Inventory, equipment types for the known local catalogue, interfaces, units and metric definitions |
| /status | none | Registered/reporting counts, per-device running state, partial telemetry and independent polling status |
| /latest | optional device, metric | Latest retained MQTT observations, units, quality, enabled state and staleness |
| /history | device, metric, optional from, to, limit | Chronological observations with measurement/receipt times and truncation flag |
| /summary | device, metric, optional from, to | Full-window statistics and coverage |
| /compare | devices (comma-separated), metric, optional from, to | Per-device summaries and highest-average devices |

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

Two devices are aligned in 15-minute slots, or in one-minute slots for a closer look. Same-load, influence and correlation results leave out slots where the equipment was stopped. Only good, finite values count. Load comes from the metric's own device, or from the influencing device when it has none.

A period of an hour does not average out the daily cycle, and results say so. Nearby samples are not independent, so no significance is claimed. Correlation does not prove cause.

## Period review

`PeriodQueries.cs` reads a period and the past year, and `PeriodReview.cs` compares them for the `review_period` tool. Neither needs a model.

| Part | Rule |
| --- | --- |
| Usual | The median of past snapshots at the same workload and weather, as for the [deviation trigger](triggers.md). The reviewed period, and known incidents with the seven days before them, are left out |
| Unusual | At least 45 minutes outside the usual range plus a margin. Interruptions of up to an hour are bridged. At most four findings per device |
| Slow change | If nothing else stood out, the average of the whole period is compared with usual |
| Not moving | The same value for three hours or more, if that is rare for this measurement and the workload changed meanwhile |
| Missing | Readings of one device are missing while others were recorded. If nothing was recorded at all, this is reported separately and blamed on no device |
| Not judged | Too few comparable times, for example because it was never this hot, or temperatures that were still settling in the three hours after a start or interruption |
| Too little recorded | A device with readings for less than half of the period is not called normal. From 10% without any recording, the result gives the share that was recorded |
| Incidents | A store that cannot be read is reported as such, not as "no incidents" |
| No comparable times | The average is compared with the week before instead, for example during the only heatwave of the year |
| Two devices | Averages of every shared measurement, and the same at equal workload if at least 20% of each device's readings can be matched. A difference below half of the margin counts as about equal |
| Behaved the same way | Nothing stood out for any of them, and any change against the week before was about the same. Different averages alone do not count, because every device has its own |

The period is cut at the first and the last reading of the history, and the result says so.

For two devices, `correlate_metrics` takes the workload of each device and the outdoor temperature out of both series. If less than a correlation of 0.3 or 1% of the movement remains, the result says that they only move together because both are busy at similar times and share the weather, and that these readings do not show an effect of one on the other. That is no proof that there is none. Two workloads have nothing else to be compared at, so for those it only says that both are busy at similar times.

## Queries written by the model

`CalculationQueries.cs` runs one SELECT that the model wrote, for the `calculate` tool. It has no GET route. The model names the devices, the metrics and the period. The host resolves them, and the query sees one prepared table with only those readings:

| Column | Content |
| --- | --- |
| time | When the reading was taken. Days, months and hours follow the user's timezone |
| slot | The same for readings of different devices in one polling interval |
| device | The device's name |
| hours | The time one row stands for: a quarter of an hour, or the polling interval for a closer look. `sum(hours)` is a duration |
| one per metric | For example `temperature`, `load` or `outdoor_temperature`. Only good, finite values |

Limits on what a query can reach:

- It must be one SELECT of at most 1,500 characters and may call only listed functions. Comments, schema names, `pg_` names and recursion are refused.
- It runs in a read-only transaction with an empty search path, so only the prepared table can be found.
- It stops after 10 seconds. At most 60 rows, 8 columns and 3,500 characters come back. A chart may have 1,200 rows and 70,000 characters.
- The database login can only read. It cannot reach the simulation truth.

Some queries look right but give a wrong answer. They are refused with a hint, and the model can correct them:

- A device name that was not selected, or a changed one such as `lower(device)`. It would match nothing and look like "never happened".
- A limit on time in WHERE, such as a date, a month or "the last 7 days". The stated period would then be wrong. Repeating the stated period, hours of the day and weekdays are allowed, and so is limiting one column to a month with FILTER, to compare two months.
- `max(time)` beside `max(temperature)`. That is the end of the data, not the time of the highest value.
- A limit in WHERE that only some column names mention, such as `litres, hours_above_55 … WHERE temperature>55`. The litres would be limited too.
- A share or percentage that was not multiplied by 100.
- A number written into the query as a result, and result columns without a name.

The result lists the devices, metrics, period, limits such as "temperature above 45" and the share of missing readings. When a limit, a month or a device belongs to one column only, the result says which. Months are listed only when they are whole and clear from the query. A selected device without readings is an error, not a zero. Units follow from the column names and are left open when that is not certain.

Known gaps: a subquery that sorts by time and has a LIMIT, or numbers its rows, can still shorten the period. A fixed number inside a longer calculation is not noticed.

In a closer look a reading stands for one polling interval, so durations assume the current interval. Missing readings make a duration too short.

## Incidents

Incident search opens the assistant's SQLite store read-only. The host passes its path in `IOT_INCIDENT_DATABASE`. It returns the report, decision, and review note. Reports and notes are cut to 280 characters.

## Bounds and errors

- All windows read [one history](local-simulation.md#one-history) with a reading every 15 minutes.
- A closer look reads the gateway's 10-second readings behind it. It applies up to 31 days when every finished quarter of an hour was captured, and only while these readings are still kept (90 days). The last minutes, up to 30, always use it, so right after a start they show what the devices do now and report the time before as missing.
- A window of a few minutes between two readings of the history is widened to the quarter of an hour around it. The result states the widened window. Period reviews never use it. Latest values always come from the gateway.
- API timestamps require ISO 8601 with `Z` or an explicit timezone offset. Adjacent windows use `[from,to)`, including the start and excluding the end.
- The default window is the last ten minutes. Maximum duration is 366 days. Reversed, empty or future-ending windows return 400.
- History limit is 1–500, default 500. A separate truncation flag indicates more observations. Summary calculations cover the complete window regardless of this display limit.
- Comparison accepts 2–8 distinct devices with matching units and metric kind.
- Invalid requests return 400, unknown resources 404 and unavailable registry/database dependencies 503. A database outage does not prevent reading registry inventory.
- The APIs expose no SQL execution or writes. Only the MCP tool `calculate` runs a query from the model. The existing SELECT-only database role cannot access simulation truth.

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

The first creates and removes isolated PostgreSQL schemas. It checks SQL arithmetic, including the period analysis and queries as a model writes them, against hand-computed values without a model. It tries to reach other tables, functions and writes through a query, and checks that a heavy query is stopped. It also covers timezone offsets, boundaries, missing/bad/non-finite values, duplicate slots, limits, renames, source and gateway isolation, comparisons and SELECT-only permissions. The second checks live APIs, the explorer, error responses and a disposable app with an unavailable database. Neither changes existing readings or simulator controls.

Implementation references include PostgreSQL's [timezone-aware timestamps](https://www.postgresql.org/docs/17/datatype-datetime.html) and [aggregate functions](https://www.postgresql.org/docs/17/functions-aggregate.html).
