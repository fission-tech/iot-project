# Local simulation

The simulator has four independent fictional devices and a weather station, with 26 metrics and a 10-second update/poll interval. Controls use the same device model as the small history generator. These simplified relationships are for this PoC and do not represent certified equipment specifications.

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

To start the assistant with live readings too, use `./scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry`. At [the assistant](http://127.0.0.1:5400), open the **Devices and data** tab and use **Simulation controls** or the [Data Explorer](telemetry-queries.md) to view history, summaries and comparisons. History is bounded to 500 observations per selected metric. Current readings use MQTT observations only. Grafana and cloud connectivity are unnecessary.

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

## Generated history

There are two datasets. The same command creates both. With the local services running, execute:

```powershell
./scripts/Seed-LabHistory.ps1
```

### A year of history

The live equipment model runs through the past twelve months at its normal 10-second step. One snapshot is kept every 15 minutes, about 900,000 readings and 240 MB in total. It includes weather, daily and weekly production patterns, sudden and gradual faults, frozen sensors, outages and a heatwave. Running the command again adds the time since the last run. The faults keep their original dates.

The readings are in their own table, `simulated_history`, because live readings are deleted after 90 days. Queries select them with `origin=history`. The Data Explorer lists them as **Generated history (past year)**.

Thirteen faults and events are planned. Eight have a fictional past incident with a report and a human review, including corrections and two false alarms. They appear in the incident list marked **Fictional past incident**, and later investigations can use their reviews. The other five were never noticed. They exist only in `simulation_private.faults`, so they can test whether the agent finds them. Outages appear as missing readings. The generated year has no connection events.

The command writes past incidents to the assistant's data folder and the seed connection needs table-creation rights. Start the simulator first so that the registry and Historian know every device.

### Small fleet-v1 dataset

This creates 60 snapshots per device across ten minutes, starting two hours before the first run's UTC hour. It covers normal operation, a load change, restriction or a frozen sensor, a Pump-01 communication gap and recovery. There are 1,465 measurement rows because five Pump-01 snapshots are unavailable. No waiting or model inference is needed.

The seed command writes directly to TimescaleDB using the same formulas and register precision as live simulation. Live readings travel through Modbus, the gateway, MQTT and Historian. `readings.origin` distinguishes `seed` from `mqtt`. Measurement and database receipt timestamps are separate. Older rows have an unknown receipt time.

Rerunning the command preserves the original time anchor and adds no duplicate observations. Keep the registry's metric IDs stable for repeat runs. The command rejects a changed identity map rather than generating a second copy under different IDs.

Injected labels are in `simulation_private.truth` and `simulation_private.faults`. The assistant's existing SELECT-only login has no access to this schema. Public measurement history exposes observations and source, without injected cause labels.

## Verification and stop

```powershell
dotnet run --project tests/Diagnostics.Checks
dotnet run --project tests/IoT.Checks -- --simulation-only
node tests/deployment/lab.test.cjs
```

The first checks the generated year, detection rules and incident handling, and needs no running services. The second checks model relationships, recovery, repeatability, input bounds, independent devices, tank balance, weather and register encoding. The third requires the local services and Chrome. It exercises browser controls, real Modbus failure/recovery and settings persistence, then restores the original controls.

Stop data collection explicitly when finished:

```powershell
docker compose -f compose.yaml -f compose.lab.yaml stop lab-gateway lab-simulator lab-historian lab-registry lab-broker
```

Ctrl+C stops the assistant launcher and its owned model process. The shared TimescaleDB container can remain running. No data is deleted by these commands.
