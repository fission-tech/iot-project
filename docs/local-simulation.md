# Local simulation

The simulator has four independent fictional devices and a weather station, with 26 metrics and a 10-second update/poll interval. Controls use the same device model as [the history](#one-history). These simplified relationships are for this PoC and do not represent certified equipment specifications.

## Start and inspect

Start Docker Desktop. From the repository root, use the existing root `.env` (copy `.env.example` on a new checkout and set its passwords).

```powershell
docker compose -f compose.yaml -f compose.lab.yaml up -d --build --wait lab-simulator lab-gateway
```

Open [simulation controls](http://127.0.0.1:15320). The [registry](http://127.0.0.1:15300/register) configures connections and metrics. The controls page is a separate small web page served by the simulator, in the style of Demo Console. It needs no additional service or container. Simulation controls are separate from assistant tools.

For MQTTX, connect to localhost port 18884 over TLS with a unique client ID, blank username/password and subscribe to `spBv1.0/lab/#`. Keep certificate verification enabled. Export the public broker certificate for MQTTX's CA file field:

```powershell
docker cp dotnet-mqtt-demo-lab-certs-1:/public/broker.crt state/assistant/broker.crt
```

The payload is Sparkplug B Protobuf. Use `schemas/sparkplug_b.proto` and message type `org.eclipse.tahu.protobuf.Payload` in MQTTX's receive schema decoder.

To start the assistant with live readings too, use `./scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry`. At [the assistant](http://127.0.0.1:5400), open the **Devices and data** tab and use **Device controls** or the [Data Explorer](telemetry-queries.md) to view history, summaries and comparisons. History is bounded to 500 observations per selected metric. Current readings use MQTT observations only. Grafana and cloud connectivity are unnecessary.

## Controls

- **Load** sets the target operating load from 0–100%. For the tank, it controls inlet flow.
- **Running** stops or starts equipment. A stopped pump remains reachable, reports Running=false and zero flow/vibration. Temperature cools gradually.
- **Scenario** selects normal operation, a frozen primary sensor or an unavailable Modbus unit. Pumps also support outlet restriction. Change the Load field to increase or decrease demand.
- **Severity** controls outlet restriction, or a heatwave of up to 15 °C on the weather station. It has no effect on the other scenarios.
- **Repeat seed** controls small deterministic pump measurement variation. Reset the same device with the same settings to reproduce its sequence.
- **Apply** validates and saves changes. They take effect within the next 10-second update. Each device's settings are independent.
- **Reset** resets this device's physical model and step counter using its saved settings. Select Normal and Apply to remove an injected fault. Recovery is gradual where the equipment has stored thermal or restriction state.

Settings persist in `state/assistant/simulator/settings.json`. You can also edit that readable JSON file while the simulator is stopped, then restart it. Invalid settings stop startup with an error. Restart restores controls and starts the physical model from its initial state. It does not resume a previous transient.

Operator changes, startup and resets are recorded in `state/assistant/simulator/truth.jsonl`, outside the web root. These labels are for evaluation and are not provided to the assistant.

## Signals and scenarios

Changing pump load changes flow, outlet pressure and vibration. Temperature moves towards its new target gradually. Outlet restriction increases pressure while reducing flow and increasing temperature. A frozen sensor holds the pump/motor temperature or tank level reading while its internal process continues.

Offline removes the device's Modbus unit from the server. The gateway encounters actual failed requests and reports the device offline after its configured failure threshold. The other units continue polling. Restoring Normal makes the unit available again.

The 100 L tank maintains its own mass balance using inlet and outlet flow. It never receives water from either simulated pump. Flow is limited at the empty/full boundaries.

## Weather

Weather-01 reports the outdoor temperature of a fictional temperate site. It follows seasonal and daily cycles with slower weather fronts, all calculated from the UTC time. Every pump and the motor run about 0.6 °C warmer for each 1 °C outdoors, with a delay. Load, flow, pressure, vibration and current are unaffected. The **Heatwave** scenario warms the whole site gradually. Taking the weather station offline hides the reading but does not change the weather.

## Register map and operating envelopes

Addresses start at zero. Numeric holding registers are signed 16-bit values scaled by 0.1. Coils are boolean. Normal envelopes below apply after settling and while running, except the tank levels. They describe generated values and are not automatically incident thresholds. Pump and motor temperatures are for 15 °C outdoors.

| Device / unit | Metric | Register and address | Unit | Normal range |
| --- | --- | --- | --- | --- |
| Pump-01 / 1, Pump-02 / 2 | Temperature | holding 0 | °C | 25–65 |
| Same pumps | InletPressure | holding 1 | bar | 1.2 |
| Same pumps | OutletPressure | holding 2 | bar | 1.2–6.2 |
| Same pumps | Flow | holding 3 | L/min | 33.8–90.2 |
| Same pumps | Vibration | holding 4 | mm/s | 1.3–2.5 |
| Same pumps | Load | holding 5 | % | 0–100 |
| Same pumps | Running | coil 0 | boolean | true / false |
| Motor-01 / 3 | Temperature | holding 0 | °C | 25–65 |
| Motor-01 | Vibration | holding 1 | mm/s | 1–3 |
| Motor-01 | RPM | holding 2 | rpm | 1460–1500 |
| Motor-01 | Current | holding 3 | A | 2–12 |
| Motor-01 | Load | holding 4 | % | 0–100 |
| Motor-01 | Running | coil 0 | boolean | true / false |
| Tank-01 / 4 | Level | holding 0 | % | 0–100 physical, 20–80 between alarms |
| Tank-01 | InletFlow | holding 1 | L/min | 0–40 |
| Tank-01 | OutletFlow | holding 2 | L/min | 0–20 |
| Tank-01 | HighLevelAlarm | coil 0 | boolean | true at level >=80 |
| Tank-01 | LowLevelAlarm | coil 1 | boolean | true at level <=20 |
| Weather-01 / 5 | OutdoorTemperature | holding 0 | °C | about -6 to 34 |

## One history

Everything the assistant says about the past comes from one record, the view `device_history`, with a reading every 15 minutes and no holes. It has three parts:

| Part | Where it comes from |
| --- | --- |
| Captured | The last good reading of each quarter of an hour that the gateway sent |
| Filled | The equipment model, for the time that the lab was not running |
| Since the last start | The view reads the gateway's newest readings directly. The quarter of an hour that is still running has its newest reading |

The first two are stored in `device_history_15m`, about 900,000 readings and 240 MB for a year. They stay after the gateway's 10-second readings are deleted, which happens after 90 days. The column `captured` tells them apart for developers. The assistant and its pages do not show the difference.

### Filling what is missing

`Start-DiagnosticsLab.ps1 -LocalTelemetry` does this at every start, before the assistant opens. It takes about five seconds. The first start creates a whole year.

1. It lists every quarter of an hour without a reading from any device.
2. It copies captured readings where they exist.
3. It fills the rest from the equipment model. The model runs from the first day at its normal 10-second step, so the same time always gets the same readings.

Nothing that is stored is changed, so repeating it is safe. After the computer slept with the lab open, restart the assistant or run this:

```powershell
./scripts/Update-LabHistory.ps1
```

Limits:

- If one device was silent while others reported, that stays visible as an outage. If all were silent, for example because the gateway stopped, the next start fills the time. An incident about it stays.
- Filled readings follow the model's normal production pattern, not the settings that were last chosen under **Device controls**. A fault that was switched on there ends where the captured readings end.
- If the lab stays off for more than 90 days, the 10-second readings since its last start are gone and the model fills that time too.
- The newest part is calculated from the 10-second readings with every question, so it gets slower the longer the lab runs without a restart. Restart it every week or two, or run the command above.
- The command needs the owner login of the database, and the registry and simulator must be running. It rejects changed metric IDs instead of making a second copy.

### Faults in the first year

The first year includes weather, daily and weekly production patterns, sudden and gradual faults, frozen sensors, outages and a heatwave. Thirteen are planned, with fixed dates. No new ones are added later. Eight have a past incident with a report and a human review, including corrections and two false alarms. The other five were never noticed. They exist only in `simulation_private.faults`, so they can test whether the agent finds them. Outages appear as missing readings without connection events.

The assistant's SELECT-only login has no access to `simulation_private`. `readings` may still hold a small older dataset with `origin='seed'`. Nothing uses it any more.

## Verification and stop

```powershell
dotnet run --project tests/Diagnostics.Checks
dotnet run --project tests/IoT.Checks -- --simulation-only
node tests/deployment/lab.test.cjs
```

The first checks the year of history, detection rules and incident handling, and needs no running services. The second checks model relationships, recovery, repeatability, input bounds, independent devices, tank balance, weather and register encoding. The third requires the local services and Chrome. It exercises browser controls, real Modbus failure/recovery and settings persistence, then restores the original controls.

Stop data collection explicitly when finished:

```powershell
docker compose -f compose.yaml -f compose.lab.yaml stop lab-gateway lab-simulator lab-historian lab-registry lab-broker
```

Ctrl+C stops the assistant launcher and its owned model process. The shared TimescaleDB container can remain running. No data is deleted by these commands.
