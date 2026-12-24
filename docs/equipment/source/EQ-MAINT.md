---
title: Maintenance Procedures Handbook
revision: E
date: 17 November 2025
applies: All site equipment
---

## 1 About this handbook

### 1.1 Scope

This handbook contains the step-by-step procedures that the equipment manuals refer to by number, MP-01 to MP-12. It also covers planned work, job records and responsibilities. Every step is carried out by a trained person. The monitoring system and the assistant can suggest a check but cannot perform it.

### 1.2 Responsibilities

| Role | Responsible for |
| --- | --- |
| Operator | Watching readings, reviewing incident reports, first checks without tools |
| Maintenance technician | Procedures MP-01 to MP-11 and job records |
| Shift supervisor | Approving isolation, planned work and return to service |
| System administrator | Gateway, registry, monitoring settings and MP-12 |

### 1.3 Procedure list

| Procedure | Title | Usual time |
| --- | --- | --- |
| MP-01 | Isolation and lock-off | 15 minutes |
| MP-02 | Pump outlet strainer cleaning | 45 minutes |
| MP-03 | Outlet valve position check | 5 minutes |
| MP-04 | Temperature sensor check | 30 minutes |
| MP-05 | Pressure transmitter check | 30 minutes |
| MP-06 | Flow meter verification | 40 minutes |
| MP-07 | Tank level float cleaning | 60 minutes |
| MP-08 | Bearing inspection and greasing | 45 minutes |
| MP-09 | Motor cooling fin cleaning | 20 minutes |
| MP-10 | Network and power check | 30 minutes |
| MP-11 | Weather station cleaning | 20 minutes |
| MP-12 | Monitoring settings review | 30 minutes |

## 2 General rules

### 2.1 Before starting work

- Tell the shift supervisor which device is affected and for how long.
- Add the job to the planned work list so that missing readings are not reported as a fault.
- Take a note of the current readings at a steady load. They are needed for comparison afterwards.
- Wear eye protection and gloves. Hot surfaces can exceed 60 °C.

### 2.2 Planned work list

The planned work list is kept by the shift supervisor. Check it before raising an incident about missing readings or a stopped device.

| Regular window | Device | Effect |
| --- | --- | --- |
| Sundays, 00:00 to 06:00 UTC | Pump-02 | Pump stopped for routine care. It still reports readings |

Other jobs, such as cable work, are added individually. The assistant cannot see this list, so a person must confirm it.

### 2.3 Job record

Record the device, date and time in UTC, procedure number, readings before and after, parts used, confirmed cause and the technician's initials. State clearly when the cause was not confirmed. Incident reviewers use this record to approve or correct a report.

## 3 Isolation

### 3.1 MP-01 Isolation and lock-off

1. Get approval from the shift supervisor.
2. Stop the equipment at its local control.
3. Switch off the supply isolator and fit a personal padlock and tag.
4. Try to start the equipment to prove that it is dead.
5. For pumps, close the inlet valve, then the outlet valve, and open the casing vent until the gauge reads zero.
6. For the tank, close the manual inlet valve and drain it to below the work area.
7. Keep the key until the work is finished.

Only the person who fitted a padlock may remove it.

## 4 Pump procedures

### 4.1 MP-02 Pump outlet strainer cleaning

Use this for low flow with high outlet pressure, or every 3 months. Tools needed are a 17 mm spanner, a soft brush, a torque wrench and a new cover gasket, part CP90-105.

1. Isolate the pump with MP-01. Confirm zero pressure.
2. Remove the four M10 cover bolts and lift out the basket.
3. Photograph the debris before cleaning. Its type shows where it came from.
4. Rinse and brush the basket. Replace it if the mesh is torn, part CP90-104.
5. Fit a new gasket, refit the cover and tighten the bolts to 35 Nm in a cross pattern.
6. Open the inlet valve, vent the casing, then open the outlet valve fully.
7. Run at a steady load for five minutes and compare with the expected flow and pressure.

White, hard flakes point to scale. Fibres and grit point to work done upstream.

### 4.2 MP-03 Outlet valve position check

1. Find the quarter-turn valve after the strainer.
2. Read the pointer. In line with the pipe means open. Across the pipe means closed. Anything between is partly closed.
3. Check the job records for recent work on the same pump.
4. If it is partly closed, ask the shift supervisor before moving it, then open it slowly.
5. Watch flow rise and outlet pressure fall within one minute.

Always do this check before opening the strainer. It takes five minutes and needs no isolation.

## 5 Instrument procedures

### 5.1 MP-04 Temperature sensor check

Applies to TT-1 on the pumps and TT-31 on the motor.

1. Hold a calibrated contact thermometer on the housing next to the sensor for two minutes.
2. Compare it with the displayed value. A difference of up to 2 °C is acceptable.
3. If they differ, press the sensor connector fully home and look for corrosion.
4. Change the load by 20 % for ten minutes and check that the reading moves.
5. If it does not move, measure the sensor. A healthy sensor reads about 110 ohms at 25 °C.
6. Replace the sensor if the resistance is open, shorted or does not change when warmed by hand.

### 5.2 MP-05 Pressure transmitter check

1. Stop the pump. PT-1 and PT-2 should both read the header pressure of 1.2 bar.
2. Isolate and vent with MP-01. Both should read zero within 0.1 bar.
3. Recalibrate or replace a transmitter that is outside this tolerance, part CP90-320.

### 5.3 MP-06 Flow meter verification

1. Choose a steady load and note the displayed flow.
2. Divert the flow into a marked 50 litre container and time it.
3. Divide 50 by the time in minutes to get the true flow.
4. A difference of up to 3 % is acceptable. Clean the electrodes if it is larger, then repeat.
5. For pumps, also check the outlet pressure. A real restriction raises pressure. A bad meter does not.

### 5.4 MP-07 Tank level float cleaning

1. Isolate the tank inlet with MP-01 and drain to 10 %.
2. Remove the still pipe cap and lift out the magnetic float.
3. Wipe off deposits with warm citric acid solution, 5 %. Do not use a wire brush.
4. Flush the still pipe and check that the float slides freely over its full length.
5. Refit with a new gasket, part VT100-045.
6. Fill slowly to 50 % and compare the reading with the sight glass. They must agree within 2 %.

## 6 Mechanical procedures

### 6.1 MP-08 Bearing inspection and greasing

1. Record vibration at a steady load.
2. Listen at each bearing with a stethoscope while running. Rumble or clicking means wear.
3. Isolate with MP-01 and wipe the grease nipple clean.
4. Add 12 g of grease per bearing for pumps, or 15 g for the motor drive end. Too much grease causes heating.
5. Run for 30 minutes and record vibration again.
6. Plan a bearing replacement if vibration stays above the advisory limit.

### 6.2 MP-09 Motor cooling fin cleaning

1. Isolate the motor with MP-01.
2. Remove the cowl and check the cooling fan for cracks.
3. Brush the fins, then blow them out with dry air below 2 bar.
4. Refit the cowl and check that nothing blocks the 100 mm air gap behind it.

## 7 Communication and monitoring procedures

### 7.1 MP-10 Network and power check

1. Find out which devices are missing and whether they share a switch.
2. Check the switch power light and measure its supply. It must be 24 V within 1 V.
3. Check the link light at both ends of the device cable.
4. Swap the patch cable for a known good one, part GW-301.
5. Confirm that the unit number of the device is unique.
6. Watch for readings for ten minutes after the repair.

### 7.2 MP-11 Weather station cleaning

1. Unclip the radiation shield and wash the plates in soapy water.
2. Check the probe for corrosion and the cable gland for water.
3. Refit and compare with a shaded reference thermometer after 20 minutes.

### 7.3 MP-12 Monitoring settings review

1. List the incident reports since the last review and their decisions.
2. Count the false alarms and the faults that people found first.
3. Propose changes to limits with a reason and an example for each.
4. Ask the shift supervisor to approve the change before it is applied.

Review the settings every 6 months and after any confirmed fault that raised no alert.

## 8 Annual plan

### 8.1 Maintenance calendar

| Month | Main tasks |
| --- | --- |
| January | Pump strainers, tank float, motor belt check, monitoring review |
| February | Reference check of all temperature sensors |
| April | Pump strainers, tank float, bearings, network check |
| May | Weather station cleaning before summer |
| July | Pump strainers, tank float, motor belt check, monitoring review |
| September | Flow meter and pressure transmitter checks |
| October | Pump strainers, tank float, bearings, network check |
| November | Weather station cleaning, insulation test, certificate renewal |

## 9 Consumables

| Item | Use | Stock |
| --- | --- | --- |
| Lithium complex grease, NLGI 2 | Pump and motor bearings | 4 cartridges |
| Citric acid | Float cleaning | 2 kg |
| Contact cleaner | Sensor connectors | 3 cans |
| Padlock and tag set | Lock-off | 6 |

## 10 Revision history

| Revision | Date | Change |
| --- | --- | --- |
| D | February 2025 | Added weather station procedure |
| E | November 2025 | Added planned work list and monitoring review |
