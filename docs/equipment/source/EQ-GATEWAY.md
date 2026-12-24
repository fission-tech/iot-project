---
title: Gateway and Communications Manual
revision: D
date: 10 November 2025
applies: lab-gw, All site equipment
---

## 1 About this manual

### 1.1 Scope

This manual describes how readings travel from the equipment to the operator, how the system reports missing or bad data, and how to find communication faults. It covers the edge gateway lab-gw, the Modbus network, the MQTT broker and the history database. Mechanical faults are covered in the equipment manuals.

### 1.2 The data path

Each step can fail separately. Knowing which step failed is the first aim of fault finding.

| Step | Component | What it does |
| --- | --- | --- |
| 1 | Equipment | Holds current values in Modbus registers |
| 2 | Gateway lab-gw | Polls each device and checks the answers |
| 3 | Gateway outbox | Saves every sample on local disk before sending |
| 4 | MQTT broker | Passes messages to subscribers over an encrypted connection |
| 5 | Historian | Writes live readings and events to the database |
| 6 | Assistant and dashboards | Read the database. They cannot write to equipment |

### 1.3 Device addresses

All devices share one Modbus TCP server on port 1502 and are told apart by unit number.

| Device | Modbus unit | Metrics |
| --- | --- | --- |
| Pump-01 | 1 | 7 |
| Pump-02 | 2 | 7 |
| Motor-01 | 3 | 6 |
| Tank-01 | 4 | 5 |
| Weather-01 | 5 | 1 |

Unit numbers must be unique. Two devices that answer to the same unit number cause mixed or missing readings.

## 2 Data collection

### 2.1 Polling

| Item | Value |
| --- | --- |
| Polling interval | 10 seconds for every device |
| Connect, read and write timeout | 2 seconds each |
| Failed polls before a device is declared offline | 3 in a row |
| Typical time to detect a lost device | About 30 seconds |
| Configuration refresh | Every 10 seconds |

Devices are polled independently. A device that does not answer does not stop the others.

### 2.2 Register format

Numeric values are signed 16-bit holding registers with one decimal place. A register value of 453 means 45.3. On and off values are coils. Addresses start at zero.

| Device | Holding registers in address order | Coils |
| --- | --- | --- |
| Pump-01, Pump-02 | 0 Temperature, 1 InletPressure, 2 OutletPressure, 3 Flow, 4 Vibration, 5 Load | 0 Running |
| Motor-01 | 0 Temperature, 1 Vibration, 2 RPM, 3 Current, 4 Load | 0 Running |
| Tank-01 | 0 Level, 1 InletFlow, 2 OutletFlow | 0 HighLevelAlarm, 1 LowLevelAlarm |
| Weather-01 | 0 OutdoorTemperature | None |

### 2.3 Data quality

Every reading carries a quality flag and the time it was measured. A failed request gives an empty value with bad quality. An empty value means unknown. It never means zero.

| Term | Meaning |
| --- | --- |
| Good | The device answered and the value was decoded |
| Bad | The request failed or the value could not be decoded |
| Stale | The newest reading is older than 30 seconds |
| Reporting | At least one reading arrived in the last 30 seconds |
| Running | The equipment itself says it is operating |

Reporting and Running are different facts. A stopped pump can report normally, and a running pump can lose communication.

## 3 Transport and storage

### 3.1 MQTT messages

The gateway publishes Sparkplug B messages under spBv1.0/lab. Connections use TLS on port 8883.

| Message | Meaning |
| --- | --- |
| NBIRTH | The gateway has connected |
| DBIRTH | A device is online, with its list of metrics |
| DDATA | New readings from a device |
| DDEATH | A device is offline after three failed polls, or was disabled |
| NDEATH | The gateway has lost its broker connection |

### 3.2 Broker outages

When the broker cannot be reached, polling continues and readings collect in the outbox. The gateway retries after 2 seconds and lengthens the wait to at most 30 seconds. After reconnection it sends the saved readings in order with their original measurement times. A broker outage therefore delays readings but does not normally lose them.

Readings that arrive late have a measurement time that is much earlier than their receipt time. They should not be mistaken for new events.

### 3.3 Retention

| Data | Kept for |
| --- | --- |
| Live readings, full detail | 90 days |
| One-minute averages | 730 days |
| Broker outage records on the gateway | Until removed by a person |
| Generated past-year history | Kept separately, 15-minute snapshots, not removed automatically |

Questions about a period more than 90 days ago cannot be answered from full-detail live readings.

## 4 Alarms and events

### 4.1 Device offline event

A DDEATH event is recorded when a device misses three polls in a row. A DBIRTH event is recorded when it answers again. The time between them is the outage. During that time the condition of the equipment is unknown, and no conclusion about a mechanical fault is possible.

### 4.2 Events that are not faults

| Event | Why it is harmless |
| --- | --- |
| Device offline during planned cable or panel work | Check the planned work list in EQ-MAINT |
| Offline event after a device is disabled in the registry | An administrator removed it from polling |
| Single bad reading followed by good readings | One missed poll, recovered by itself |
| Gateway reconnects after a broker change | New broker settings were applied |

## 5 Troubleshooting

### 5.1 First question: one device or all devices

| Pattern | Where to look |
| --- | --- |
| One device missing, others report | That device, its cable, its network switch port or its unit number |
| Several devices on one switch missing | The network switch or its power supply |
| All devices missing, gateway online | Modbus server or the gateway network port |
| All devices missing, gateway offline | Gateway power, broker or the network between them |
| Live view current but history has a gap | Historian or database |

### 5.2 One device stops reporting

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Goes silent suddenly | Cable unplugged, switch port or panel power lost | Look at the link light, procedure MP-10 |
| Goes silent just after new equipment was added | Duplicate Modbus unit number | Compare unit numbers with section 1.3 |
| Drops out and returns repeatedly | Loose connector or damaged cable | Replace the patch cable, watch for one hour |
| Silent during a planned job | Work in progress | Read the planned work list |

Send someone to look at the equipment if it matters whether it is still running. The data cannot show this.

### 5.3 Modbus error codes

| Code | Name | Usual reason |
| --- | --- | --- |
| 01 | Illegal function | The device does not support the request type |
| 02 | Illegal data address | A metric points to a register that does not exist |
| 03 | Illegal data value | Wrong quantity or parameter in the request |
| 04 | Server device failure | Internal fault in the device |
| 06 | Server device busy | The device is still working on something else |
| 0A | Gateway path unavailable | A Modbus gateway cannot route to the target |
| 0B | Target failed to respond | A Modbus gateway got no answer from the target |

An error code proves that something answered. A timeout proves nothing about the device.

### 5.4 Some metrics bad, others good

When a device rejects one register range, only the metrics in that range turn bad. The usual reason is a wrong register address after a configuration change. The device is not declared offline, because it still answers.

### 5.5 Readings look frozen

First compare the measurement times. If the times are old, the display shows the last known values and the fault is in communication. If the times are current and only one metric is constant, suspect the sensor and use the equipment manual. If the times are current and every metric is constant, the process may simply be steady.

## 6 Maintenance

### 6.1 Service intervals

| Interval | Task | Procedure |
| --- | --- | --- |
| Monthly | Check gateway disk space and outbox size | Outbox should be near empty when online |
| Every 6 months | Inspect cables, switch and power supplies | MP-10 |
| Every 12 months | Renew the broker certificate | Start 30 days before it expires |
| Every 5 years | Replace the switch power supply | Part GW-220 |

### 6.2 Restarting the gateway

A restart is a manual task for an administrator. Saved readings survive it. Expect a gap of up to one minute and one offline and online event per device. Do not delete the outbox file, because it can contain readings that have not been sent.

## 7 Spare parts

| Part number | Description | Recommended stock |
| --- | --- | --- |
| GW-100 | Edge gateway, preloaded | 1 |
| GW-210 | Eight-port industrial switch | 1 |
| GW-220 | 24 V DC switch power supply, 60 W | 2 |
| GW-301 | Shielded patch cable, 2 m | 5 |

## 8 Revision history

| Revision | Date | Change |
| --- | --- | --- |
| C | May 2025 | Added broker outage behaviour |
| D | November 2025 | Added Weather-01, retention table and fault patterns |
