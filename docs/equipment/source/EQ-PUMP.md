---
title: CP-90 Circulation Pump Operation and Maintenance Manual
revision: C
date: 3 November 2025
applies: Pump-01, Pump-02
---

## 1 About this manual

### 1.1 Scope

This manual covers the two CP-90 circulation pumps installed as Pump-01 and Pump-02. It describes identification, ratings, normal behaviour, monitoring, fault finding, routine care and spare parts. It is written for operators and for maintenance staff who already know the site safety rules.

The two pumps are identical but serve separate circuits. A change on one pump has no effect on the other, on Motor-01 or on Tank-01. Compare the pumps with each other only when they run at similar load.

### 1.2 Identification

| Item | Pump-01 | Pump-02 |
| --- | --- | --- |
| Model | CP-90 | CP-90 |
| Serial number | CP90-24-0117 | CP90-24-0118 |
| Modbus unit | 1 | 2 |
| Circuit | North process loop | South process loop |
| Installed | March 2024 | March 2024 |
| Drive | Built-in 1.5 kW variable speed drive | Built-in 1.5 kW variable speed drive |

### 1.3 Safety

The pump casing can be hot enough to burn at high load or in hot weather. The outlet side holds pressure after the pump stops until it is vented. Isolate, vent and verify zero pressure before opening any part of the circuit. Follow procedure MP-01 in the maintenance handbook (EQ-MAINT) before any work that needs tools.

> The monitoring system and the assistant are read-only. They cannot start, stop or adjust a pump. A person must carry out every action in this manual.

## 2 Description

### 2.1 Construction

The CP-90 is a single-stage centrifugal pump with a cast iron casing, a bronze closed impeller and a mechanical shaft seal lubricated by the pumped water. Water enters from a regulated supply header, passes the impeller and leaves through an outlet strainer and an outlet isolating valve.

The outlet strainer protects the process loop from scale and debris. It is the narrowest point of the outlet line and the usual place for material to collect. The outlet valve is a manual quarter-turn valve with a position pointer. It must be fully open in normal service.

### 2.2 Measurements

| Metric | Instrument | Location | Unit |
| --- | --- | --- | --- |
| Temperature | TT-1 resistance sensor | Bearing housing | °C |
| InletPressure | PT-1 transmitter | Supply header side | bar |
| OutletPressure | PT-2 transmitter | Between casing and outlet strainer | bar |
| Flow | FT-1 magnetic flow meter | After the outlet valve | L/min |
| Vibration | VT-1 velocity sensor | Drive end bearing | mm/s |
| Load | Drive output signal | Variable speed drive | % |
| Running | Drive run contact | Variable speed drive | on or off |

All pressures are gauge readings. Because PT-2 sits upstream of the outlet strainer, a blockage in the strainer or a partly closed outlet valve raises the OutletPressure reading.

## 3 Specifications

### 3.1 Rated data

| Item | Value |
| --- | --- |
| Rated flow at full load | 90 L/min |
| Rated outlet pressure at full load | 6.2 bar |
| Supply header pressure | 1.2 bar, regulated |
| Maximum allowable casing pressure | 10 bar |
| Drive power | 1.5 kW, 400 V, three phase |
| Pumped liquid | Treated water, 5 to 60 °C |
| Dry weight | 46 kg |
| Bearing grease | Lithium complex, NLGI grade 2 |
| Enclosure rating | IP55 |

### 3.2 Operating limits

Normal ranges apply to a running pump after it has settled, at 15 °C outdoors. Advisory limits call for a check during the same shift. Stop limits call for a person to stop the pump and investigate.

| Quantity | Normal | Advisory limit | Stop limit |
| --- | --- | --- | --- |
| Temperature | 25 to 65 °C | 80 °C | 90 °C |
| Inlet pressure | 1.2 bar | below 0.8 bar | below 0.5 bar |
| Outlet pressure | 1.2 to 6.2 bar | 7.5 bar | 8.5 bar |
| Flow | 34 to 90 L/min | 12 L/min below expected | 25 L/min below expected |
| Vibration | 1.3 to 2.5 mm/s | 3.5 mm/s | 4.5 mm/s |

These limits are guidance for people. They are not configured as trips in the drive or the gateway.

### 3.3 Expected performance by load

With a clear outlet and 15 °C outdoors, a settled pump gives the values below.

| Load | Flow | Outlet pressure | Temperature | Vibration |
| --- | --- | --- | --- | --- |
| 0 % | 34 L/min | 1.2 bar | 25 °C | 1.3 mm/s |
| 25 % | 48 L/min | 2.5 bar | 35 °C | 1.6 mm/s |
| 50 % | 62 L/min | 3.7 bar | 45 °C | 1.9 mm/s |
| 75 % | 76 L/min | 5.0 bar | 55 °C | 2.2 mm/s |
| 100 % | 90 L/min | 6.2 bar | 65 °C | 2.5 mm/s |

For other loads, estimate flow as 34 plus 0.56 times the load in percent, and outlet pressure as 1.2 plus 0.05 times the load in percent. At 0 % load a running pump still turns at its minimum speed and still delivers flow.

### 3.4 Effect of outdoor temperature

The pumps stand in an unheated building. Housing temperature rises or falls by about 0.6 °C for every 1 °C change outdoors. Add 0.6 times the difference between the outdoor temperature and 15 °C to the temperature in section 3.3.

| Outdoor temperature | Expected housing temperature at 50 % load | At 100 % load |
| --- | --- | --- |
| -5 °C | 33 °C | 53 °C |
| 5 °C | 39 °C | 59 °C |
| 15 °C | 45 °C | 65 °C |
| 25 °C | 51 °C | 71 °C |
| 35 °C | 57 °C | 77 °C |

Outdoor temperature does not change flow, pressure, vibration or load.

## 4 Normal behaviour

### 4.1 Starting

After a start the Load reading reaches its set value in under one minute. Flow and outlet pressure follow the load directly. Housing temperature climbs slowly and settles after about four minutes. Do not judge temperature or compare it with section 3.3 until it has settled.

### 4.2 Changing load

When load changes at a clear outlet, flow, outlet pressure and vibration all move in the same direction as the load. Temperature follows more slowly. Flow and outlet pressure moving in opposite directions is not normal load response and points to a change in the outlet line.

### 4.3 Stopping

A stopped pump shows Running off, zero flow, zero vibration and an outlet pressure equal to the 1.2 bar supply header. The housing cools to its resting temperature in about four minutes. The resting temperature is 25 °C when it is 15 °C outdoors. A stopped pump continues to report readings, so zero flow with good quality data does not mean a communication fault.

### 4.4 Measurement variation

Flow varies by about 0.2 L/min from reading to reading at constant load. Vibration may move by 0.1 mm/s. All readings are rounded to one decimal place. Variation of this size has no maintenance meaning.

## 5 Alarms and monitoring

### 5.1 Built-in alarms

The CP-90 sends no alarm signals over the network. The drive has a local fault lamp only. Abnormal conditions are found by comparing the readings with the expected values in section 3.3.

### 5.2 Outlet restriction check

The site monitoring software compares each pump with its expected flow and pressure. The default settings are listed here. An administrator can change them, so confirm the active values on the assistant page.

| Setting | Default |
| --- | --- |
| Flow below expected | 12 L/min or more |
| Outlet pressure above expected | 0.4 bar or more |
| Load steady within | 5 % |
| Consecutive readings required | 3 |

Both the flow and the pressure condition must be true together. A slow build-up can stay below these settings for days, so review the trend at similar load as well.

## 6 Troubleshooting

### 6.1 Low flow with high outlet pressure

This combination at steady load means the pump is working against extra resistance after the casing.

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Sudden flow drop, pressure rises at once | Debris in the outlet strainer | Clean and inspect the strainer, procedure MP-02 |
| Same signs just after maintenance | Outlet valve not fully reopened | Read the valve position pointer first, procedure MP-03 |
| Flow falls slowly over days or weeks, pressure rises | Scale or fouling building up in the strainer or outlet line | Compare readings at similar load over several weeks, then open the strainer |
| Flow low, pressure high, strainer clean, valve open | Blockage further along the process loop | Check loop valves and heat exchanger |

A restriction also raises housing temperature. It does not normally change vibration, inlet pressure or the load signal, so normal vibration does not rule it out.

### 6.2 Low flow with normal or low outlet pressure

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Flow reading low, pressure as expected for the load | Flow meter drift or fouled electrodes | Verify the meter against a timed volume, procedure MP-06 |
| Flow and outlet pressure both low | Worn impeller or air in the casing | Vent the casing, then inspect the impeller |
| Inlet pressure below 0.8 bar as well | Supply header problem or closed inlet valve | Check the header regulator and inlet valve |

Meter drift changes only the flow reading. If outlet pressure rose while flow fell, the restriction is real and drift is not the explanation.

### 6.3 High housing temperature

| Symptom | Likely cause | Check |
| --- | --- | --- |
| All pumps and the motor run warmer together | Hot weather | Compare with Weather-01 and section 3.4 before raising a fault |
| Warm, with low flow and high outlet pressure | Outlet restriction | Section 6.1 |
| Warm at normal flow and pressure, vibration rising | Bearing wear or lack of grease | Procedure MP-08 |
| Warm shortly after a load increase | Normal response | Wait four minutes and compare again |

### 6.4 Temperature reading does not move

Housing temperature should follow load changes within minutes and should also follow the weather over a day. A value that stays exactly the same for several hours while load or outdoor temperature changes suggests a stuck sensor rather than a very stable pump.

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Temperature constant, all other readings change | Loose or corroded TT-1 connector | Procedure MP-04 |
| Temperature constant after reseating the connector | Failed sensor element | Replace TT-1, part CP90-311 |
| All readings constant | Load and weather are steady, or old data is being shown | Check the reading times first |

The true temperature is unknown while the reading is stuck. Use a hand-held thermometer on the bearing housing.

### 6.5 High vibration

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Above 3.5 mm/s at all loads | Loose foundation bolts or coupling misalignment | Tighten bolts, check alignment |
| Rises over weeks | Bearing wear | Procedure MP-08 |
| Rattling noise with low inlet pressure | Cavitation | Restore header pressure to 1.2 bar |

### 6.6 No readings from a pump

Missing readings do not show that the pump has stopped. The pump condition is unknown until readings return or someone looks at it. Check whether other devices still report, then follow the communication fault table in the gateway manual (EQ-GATEWAY).

### 6.7 Estimating how blocked the outlet is

At a steady 50 % load and 15 °C outdoors, use this table to judge the size of an outlet restriction. Expected flow without a restriction is 62 L/min.

| Restriction | Flow | Outlet pressure | Temperature |
| --- | --- | --- | --- |
| None | 62 L/min | 3.7 bar | 45 °C |
| Slight, 20 % | 53 L/min | 4.1 bar | 48 °C |
| Moderate, 50 % | 40 L/min | 4.7 bar | 53 °C |
| Severe, 80 % | 27 L/min | 5.3 bar | 57 °C |

A slight restriction stays inside the default monitoring settings in section 5.2 and is easy to miss.

## 7 Maintenance

### 7.1 Service intervals

| Interval | Task | Procedure |
| --- | --- | --- |
| Weekly | Look for leaks, listen for noise, read the valve pointer | Visual check |
| Every 3 months | Clean the outlet strainer | MP-02 |
| Every 6 months | Grease bearings, 12 g per bearing | MP-08 |
| Every 12 months | Check TT-1, PT-1, PT-2 and FT-1 | MP-04, MP-05, MP-06 |
| Every 24 months | Replace the shaft seal and inspect the impeller | Workshop task |

Clean the strainer sooner if flow at similar load has fallen by more than 5 L/min since the last cleaning.

### 7.2 Return to service

After any work on the outlet line, confirm that the outlet valve pointer shows fully open. Start the pump, hold a steady load for five minutes and compare flow and outlet pressure with section 3.3. Record the readings in the job sheet described in EQ-MAINT.

### 7.3 Tightening torques

| Fastener | Torque |
| --- | --- |
| Strainer cover bolts, M10 | 35 Nm |
| Casing bolts, M12 | 60 Nm |
| Foundation bolts, M16 | 140 Nm |

## 8 Spare parts

| Part number | Description | Recommended stock |
| --- | --- | --- |
| CP90-104 | Outlet strainer basket, 1.5 mm mesh | 2 |
| CP90-105 | Strainer cover gasket | 4 |
| CP90-210 | Mechanical shaft seal kit | 1 |
| CP90-220 | Drive end bearing set | 1 |
| CP90-311 | TT-1 temperature sensor with connector | 1 |
| CP90-320 | PT-1 or PT-2 pressure transmitter, 0 to 10 bar | 1 |
| CP90-330 | FT-1 flow meter electrode kit | 1 |

## 9 Revision history

| Revision | Date | Change |
| --- | --- | --- |
| A | March 2024 | First issue |
| B | January 2025 | Added restriction estimate and torque values |
| C | November 2025 | Added outdoor temperature effect and monitoring defaults |
