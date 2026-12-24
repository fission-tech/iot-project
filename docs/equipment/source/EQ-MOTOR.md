---
title: IM-1500 Induction Motor Operation and Maintenance Manual
revision: B
date: 6 October 2025
applies: Motor-01
---

## 1 About this manual

### 1.1 Scope

This manual covers the IM-1500 three-phase induction motor installed as Motor-01. It describes ratings, expected readings, monitoring, fault finding, lubrication and spare parts. The motor drives a ventilation fan. It is independent of both circulation pumps and the tank.

### 1.2 Identification

| Item | Value |
| --- | --- |
| Model | IM-1500, four pole |
| Serial number | IM15-23-0452 |
| Modbus unit | 3 |
| Location | Plant room, east wall |
| Installed | September 2023 |
| Driven machine | Belt-driven extraction fan |

### 1.3 Safety

The motor can start without warning when the fan controller calls for air. Isolate and lock the supply before removing the belt guard or the terminal box cover, using procedure MP-01 in the maintenance handbook (EQ-MAINT). The frame can exceed 60 °C in normal service.

## 2 Description

### 2.1 Construction

The IM-1500 is a totally enclosed, fan-cooled squirrel cage motor in a cast iron frame. A shaft-mounted fan blows air over the frame fins. The motor therefore cools itself only while it turns, and blocked fins or a missing cowl raise its temperature. Bearings are sealed on the fan end and greasable on the drive end.

### 2.2 Measurements

| Metric | Instrument | Location | Unit |
| --- | --- | --- | --- |
| Temperature | TT-31 resistance sensor | Frame, drive end | °C |
| Vibration | VT-31 velocity sensor | Drive end bearing | mm/s |
| RPM | ST-31 pulse pick-up | Shaft | rpm |
| Current | CT-31 current transformer | Phase L1 in the starter panel | A |
| Load | Fan controller output signal | Starter panel | % |
| Running | Contactor auxiliary contact | Starter panel | on or off |

TT-31 measures frame temperature, not winding temperature. The windings are hotter than the frame, typically by 20 °C at full load.

## 3 Specifications

### 3.1 Rated data

| Item | Value |
| --- | --- |
| Rated power | 5.5 kW |
| Supply | 400 V, 50 Hz, three phase |
| Synchronous speed | 1500 rpm |
| Full load speed | 1460 rpm |
| Full load current | 12 A |
| No load current | 2 A |
| Insulation class | F |
| Enclosure rating | IP55 |
| Weight | 64 kg |

### 3.2 Operating limits

Normal ranges apply to a running motor after it has settled, at 15 °C outdoors.

| Quantity | Normal | Advisory limit | Stop limit |
| --- | --- | --- | --- |
| Frame temperature | 25 to 65 °C | 80 °C | 95 °C |
| Vibration | 1.0 to 3.0 mm/s | 4.0 mm/s | 5.5 mm/s |
| Speed | 1460 to 1500 rpm | below 1450 rpm | below 1425 rpm |
| Current | 2 to 12 A | 12.6 A | 13.8 A |

The starter has a thermal overload relay set to 13.8 A. It trips locally and is not reported as an alarm to the gateway. After a trip, Running changes to off.

### 3.3 Expected readings by load

| Load | Current | Speed | Vibration | Frame temperature |
| --- | --- | --- | --- | --- |
| 0 % | 2.0 A | 1500 rpm | 1.0 mm/s | 25 °C |
| 25 % | 4.5 A | 1490 rpm | 1.5 mm/s | 35 °C |
| 50 % | 7.0 A | 1480 rpm | 2.0 mm/s | 45 °C |
| 75 % | 9.5 A | 1470 rpm | 2.5 mm/s | 55 °C |
| 100 % | 12.0 A | 1460 rpm | 3.0 mm/s | 65 °C |

Current rises by 1 A for every 10 % of load. Speed falls by 4 rpm for every 10 % of load. This small loss of speed is normal slip and is not a fault.

### 3.4 Effect of outdoor temperature

Frame temperature changes by about 0.6 °C for every 1 °C change outdoors. At 30 °C outdoors expect about 9 °C more than the table in section 3.3. Current, speed and vibration do not depend on the weather, so they help to separate a warm day from a motor fault.

## 4 Normal behaviour

### 4.1 Starting and stopping

Current, speed and vibration respond within one minute of a start. Frame temperature needs about four minutes to settle. When the motor stops, current, speed and vibration read zero and the frame cools towards its resting temperature. The motor continues to report readings while stopped.

### 4.2 Load changes

Current and load always move together. Frame temperature moves in the same direction after a delay. At steady load a nearly flat temperature is normal, because nothing is driving it to change.

### 4.3 Restart limits

Allow no more than six starts per hour. Wait ten minutes after three starts in a row so that the windings can cool.

## 5 Alarms and monitoring

### 5.1 Built-in protection

The overload relay in the starter panel is the only automatic protection. It does not send a reason over the network. An unexpected stop at high current should be treated as a possible overload trip until someone has checked the relay flag.

### 5.2 Frozen temperature check

The site monitoring software looks for a frame temperature that fails to respond when the motor load changes. These are the default settings. An administrator can change them.

| Setting | Default |
| --- | --- |
| Load change needed | 15 % or more |
| Current change needed | 1 A or more, same direction |
| Temperature movement still treated as frozen | 0.2 °C or less |
| Consecutive readings required | 4 |

Slow daily load changes do not satisfy this check. A sensor that sticks during steady running can stay unnoticed, so compare the daily temperature pattern with the weather and the load.

## 6 Troubleshooting

### 6.1 Temperature does not respond to load

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Temperature flat while current and load change | Loose TT-31 connector | Reseat the connector, procedure MP-04 |
| Still flat after reseating | Failed sensor or damaged cable | Measure sensor resistance, then replace part IM15-031 |
| Temperature flat, current also flat | Steady load | No fault. Wait for a load change |
| Reading below the outdoor temperature | Wiring fault or wrong scaling | Check terminals in the starter panel |

Do not conclude that the motor is well cooled or overcooled from a flat reading. The true frame temperature is unknown until the sensor is checked.

### 6.2 Motor runs hot

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Pumps are warmer as well | Hot weather | Compare with Weather-01 and section 3.4 |
| Hot at normal current | Blocked cooling fins or damaged cowl | Clean the fins, procedure MP-09 |
| Hot with current above 12.6 A | Overload, seized fan bearing or low supply voltage | Reduce load, measure all three phases |
| Hot with high vibration | Bearing failure | Procedure MP-08 |

### 6.3 Motor stops unexpectedly

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Current was above 13 A before the stop | Overload relay tripped | Read the relay flag, find the cause before resetting |
| Current was normal before the stop | Fan controller command or loss of supply | Check the controller and the supply breaker |
| Readings stop as well | Communication or panel power fault | See EQ-GATEWAY, fault finding |

### 6.4 High vibration or noise

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Above 4 mm/s at twice shaft speed | Misaligned pulleys | Align with a straight edge |
| Squeal at start | Slack drive belt | Tension the belt to 12 mm deflection |
| Rising slowly over weeks with rumble | Drive end bearing wear | Procedure MP-08, replace bearing if it persists |

### 6.5 Low speed

Speed below 1450 rpm with high current means the motor is overloaded or has lost a phase. Stop the motor and measure all three phase currents. Low speed at normal current is more likely to be a faulty pulse pick-up.

## 7 Maintenance

### 7.1 Service intervals

| Interval | Task | Procedure |
| --- | --- | --- |
| Monthly | Clean cooling fins and cowl | MP-09 |
| Every 6 months | Grease drive end bearing, 15 g | MP-08 |
| Every 6 months | Check belt tension and wear | Belt deflection 12 mm |
| Every 12 months | Check TT-31 against a reference | MP-04 |
| Every 12 months | Measure insulation resistance | Above 5 megohm at 500 V |

### 7.2 Drive belt

The fan uses two matched wedge belts, part IM15-060. Replace both together. Correct tension gives 12 mm deflection at mid span under a 40 N push. Recheck new belts after 24 hours of running.

## 8 Spare parts

| Part number | Description | Recommended stock |
| --- | --- | --- |
| IM15-031 | TT-31 temperature sensor with connector | 1 |
| IM15-040 | Drive end bearing, greasable | 1 |
| IM15-041 | Fan end bearing, sealed | 1 |
| IM15-050 | Cooling fan and cowl set | 1 |
| IM15-060 | Matched wedge belt pair | 2 |

## 9 Revision history

| Revision | Date | Change |
| --- | --- | --- |
| A | September 2023 | First issue |
| B | October 2025 | Added weather effect, frozen temperature check and low speed guidance |
