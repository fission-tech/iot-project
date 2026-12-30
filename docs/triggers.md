# Triggers, alerts and the scout

The live assistant watches the simulated devices, opens an incident when a trigger fires, investigates it with the model and shows the report to a human. It never controls equipment. Alerts appear in the app only.

Open the assistant started with `-LocalTelemetry` and select the **Incidents** tab. Its label shows the number of open incidents and warns when monitoring has a problem. The **Alerts** box shows open incidents by severity, whether monitoring works, and an **Acknowledge** button. **Triggers** and **Scout reviews** are below the incident reports.

## Trigger types

| Type | Fires when | Recovers when |
| --- | --- | --- |
| Threshold | Every reading is at or beyond the limit for the set time | Every reading is at or past the recovery level for the same time |
| Rate of change | The change over the window is at or beyond the limit for the set time | The change is at or below the recovery change for the same time |
| Stuck reading | The metric hardly moved while another metric changed enough. For a tank, the other metric can be the net flow added up in litres | The metric moved by more than twice the stuck limit |
| Deviation from usual | Every reading is outside the usual range by the set distance for the set time | Every reading is back in the middle half of the usual range |
| No data | A device, or one of its metrics, sent no good reading for the set time | Three good readings in a row arrive |
| Connection event | A device or gateway connected or disconnected at least the set number of times in the window | At most half that number remains in the window |
| Scheduled scout review | The set number of hours has passed | Not applicable. It starts a review and opens no incident by itself |

The built-in pump, motor and tank signatures are a further type. You can change their settings but not create new ones.

Between firing and recovering, the state holds. This gap keeps a value near its limit from opening one incident after another. A trigger needs at least three readings and no large gap. In between, or without enough readings, its state is **Not judged**, which neither opens nor closes an incident. The trigger list shows the latest value or the reason.

## Set up a trigger

1. On the **Incidents** tab, open **Triggers** and select **Add trigger**.
2. Choose the type, then the device and metric. Give it a name.
3. Enter the settings and severity: info, warning or alarm.
4. Select **Create trigger**. The server checks every value against the device registry and explains what to correct.

**Edit** changes the settings, duration and severity. The name, device, type and metric are fixed, because incidents and reviews refer to them. **Disable** also closes the trigger's open incidents, labelled **Trigger disabled**. Disabling the scout schedule leaves its open incidents alone. They still close when their readings are normal again. Triggers cannot be deleted. Changes apply within one check, five seconds by default. Triggers with a window of ten minutes or more are checked once a minute.

## Default triggers

| Trigger | Devices | Condition | Severity |
| --- | --- | --- | --- |
| Outlet restriction signature | Pumps | Low flow with high outlet pressure at steady load | Alarm |
| Possible frozen motor temperature, possible frozen tank level | Motor-01, Tank-01 | See [the assistant guide](ai-assistant.md#live-device-investigations) | Warning |
| Communication outage | All | 60 seconds without a good reading of any metric | Alarm |
| Gateway or data outage | Gateway | 60 seconds without any reading | Alarm |
| Repeated reconnects | All | 4 connections in 30 minutes | Warning |
| Temperature does not follow load | Pumps, motor | At most 0.2 °C while load changes by 5 points in 2 hours | Warning |
| Level does not follow net flow | Tank-01 | At most 0.3 points while net flow adds up to 5 L in 1 hour | Warning |
| Unusual temperature, unusual flow | Pumps. Temperature also on the motor | 1.5 °C or 1.5 L/min outside usual for 30 minutes | Warning |
| High and low tank level | Tank-01 | At 80 % or 20 %, the tank's own alarm levels | Warning |
| Scout review | All | Every 8 hours | – |

Defaults are added once. After that the database holds them, so your changes survive a restart. The older `Lab:Monitoring:Devices` settings are read only when a signature trigger is first created.

## Usual range

The usual range is the median of comparable past readings, plus or minus three robust standard deviations. No model is trained. Comparable means:

- the same running state,
- load within 3 percentage points,
- for temperatures, outdoor temperature within 2 °C.

If the weather is unknown, or the device has no load, hour of day and time of year stand in for what is missing. Flow, pressure, vibration and the like are compared by load over the whole year. If fewer than 40 snapshots on 14 days match, the search widens once by 70%. If that is still too few, the trigger says so and does not judge.

The past readings are the [generated year](local-simulation.md#generated-history) and the last 30 days of live readings. The last 24 hours are left out, and so are known incidents. For faults that build up slowly, the seven days before detection are left out too. A slow fault that nobody reported still counts as usual. Rejecting a report puts its period back, because the readings were normal after all. The range is recalculated every six hours.

The heatwave shows why weather matters. The motor is warmer, but not for that outdoor temperature. If it is hotter than ever before, there is nothing to compare with and no judgement is made.

## Outages

| What stopped | Result |
| --- | --- |
| One device or metric, while others report | One incident for that device |
| Every device at about the same time | One incident for the gateway. It also says whether the registry still sees the gateway polling, which points to the broker or Historian |
| The assistant's own connection to the database | No incident. The Alerts box reports a monitoring problem |
| One trigger's query | That trigger shows **Not judged** and the Alerts box says how many. Outage checks continue |
| The device registry | Monitoring continues with the last known devices, and the Alerts box says so |

After a gateway outage, a start of the application or a computer's sleep, each device gets a full waiting period to return. A device disabled in the registry is not an outage, and its open incidents are closed. If only one device is enabled, its silence is reported as a gateway outage, because nothing can tell them apart.

## One fault, one incident

A fault often disturbs several readings. When an incident is already open on the device, deviation and stuck-reading triggers are added to it under **Related triggers**. They open their own incident if they are more severe, or if a human already acknowledged or reviewed the open one. All other types always open their own.

## Scout

The scout looks for problems that no trigger describes.

1. Code summarizes each device for the last 24 hours and 7 days: current value, usual range, share of time outside it, daily drift, gaps and disconnects. It flags what stands out.
2. If nothing new stands out, the review ends with **Nothing unusual** and the model is not asked.
3. Otherwise the model receives the summaries and past reviews of the flagged devices, and decides whether a human should look. It can only choose among the flags: a fault that no flag catches is not found by the scout.
4. The host checks each finding. It refuses anything that code did not flag, because the model can misread a summary. It also refuses unknown devices or metrics, and anything already open or handled within three days, by the scout or by a trigger for the same metric. The exception is a reading that leaves its usual range again after its scout incident closed, for at least two five-minute averages. That is a new finding, unless a human rejected the earlier report in those three days. It does not apply to **connection**, because the outage trigger reports new gaps while the assistant runs. While a warning or alarm on a device waits for a human, all flags on that device are left to it. The result names what was left out. The scout can raise info or warning, never alarm.
5. A finding opens an incident named **Scout: metric**, which is then investigated like any other. It closes after five normal minutes in a row, checked about once a minute: every one-minute average within its usual range, or for **connection** at least one good reading of every metric in each minute and no disconnect. The check waits while an investigation or review runs. A slow drift or a reading that does not move can look usual for five minutes, so those stay open until a later review no longer flags them. A stuck sensor also looks normal if the load changes to one that fits the stuck value.

**Review now** starts a review at once. Every review is stored with what was checked, whether the model was asked, its reasoning and the result of each finding. A failed review is shown as failed and tried again after 15 minutes, up to three times.

One review uses about 1,700 estimated tokens with a full week of data. Each investigation it opens uses about 6,000 to 9,000 more. Reviews and investigations take turns, because they share the free quota with the chat. Estimates use three characters per token and leave out the model's own reasoning.

## Check it

```powershell
dotnet run --project tests/Diagnostics.Checks
dotnet run -c Release --project tests/Diagnostics.Checks -- --scorecard
node tests/deployment/sensing-live.test.cjs
```

The first needs no services. The second runs all default triggers over four generated years and takes a few minutes. The third needs the local lab and an assistant with fresh state at `IOT_ASSISTANT_URL`. It changes the simulator settings and restores them.
