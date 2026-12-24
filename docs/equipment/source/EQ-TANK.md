---
title: VT-100 Buffer Tank Operation and Maintenance Manual
revision: B
date: 20 October 2025
applies: Tank-01
---

## 1 About this manual

### 1.1 Scope

This manual covers the VT-100 buffer tank installed as Tank-01, its level float, its two flow meters and its level alarms. The tank has its own supply and discharge. It is not connected to Pump-01 or Pump-02, so pump changes cannot explain a tank level change.

### 1.2 Identification

| Item | Value |
| --- | --- |
| Model | VT-100 |
| Serial number | VT100-22-0031 |
| Modbus unit | 4 |
| Location | Plant room, mezzanine |
| Installed | June 2022 |
| Contents | Treated water |

### 1.3 Safety

The tank is vented to atmosphere and is not a pressure vessel. Never block the vent. The overflow pipe discharges to the floor drain and can wet the area below the mezzanine. Treat the tank as a confined space. Nobody may enter it.

## 2 Description

### 2.1 Construction

The VT-100 is an upright stainless steel tank with a working volume of 100 litres. One percent of level equals one litre. Water enters through a modulating inlet valve and leaves through a constant-rate discharge. A magnetic float in a still pipe drives the level transmitter.

### 2.2 Measurements

| Metric | Instrument | Meaning | Unit |
| --- | --- | --- | --- |
| Level | LT-41 magnetic float | Stored volume as a share of 100 litres | % |
| InletFlow | FT-41 flow meter | Water entering | L/min |
| OutletFlow | FT-42 flow meter | Water leaving | L/min |
| HighLevelAlarm | Calculated from the internal level | On at 80 % and above | on or off |
| LowLevelAlarm | Calculated from the internal level | On at 20 % and below | on or off |

Tank-01 has no Running measurement. Whether it is filling or draining must be judged from its flows and level. Its health cannot be described as running or stopped.

## 3 Specifications

### 3.1 Rated data

| Item | Value |
| --- | --- |
| Working volume | 100 litres |
| Inlet flow range | 0 to 40 L/min |
| Discharge flow | 20 L/min, constant while in service |
| Overflow height | 100 % level |
| Level float resolution | 0.1 % |
| Tank material | Stainless steel 1.4301 |
| Empty weight | 38 kg |

### 3.2 Operating limits

| Quantity | Normal | Limit | Action |
| --- | --- | --- | --- |
| Level, working band | 35 to 65 % | Outside 35 to 65 % | Watch the trend |
| High level | Below 80 % | 80 % | HighLevelAlarm turns on |
| Low level | Above 20 % | 20 % | LowLevelAlarm turns on |
| Net flow | Changes sign during a cycle | One direction for over 4 hours | Check level control |

### 3.3 Fill and drain rates

Net flow is inlet flow minus outlet flow. Each litre per minute of net flow changes the level by 1 % per minute.

| Inlet flow | Outlet flow | Level change | Time from 20 % to 80 % or back |
| --- | --- | --- | --- |
| 40 L/min | 20 L/min | Rises 20 % per minute | 3 minutes |
| 30 L/min | 20 L/min | Rises 10 % per minute | 6 minutes |
| 20 L/min | 20 L/min | Steady | Does not change |
| 10 L/min | 20 L/min | Falls 10 % per minute | 6 minutes |
| 0 L/min | 20 L/min | Falls 20 % per minute | 3 minutes |

## 4 Normal behaviour

### 4.1 Automatic level control

With automatic control the tank fills until the level reaches 65 %, then drains until it reaches 35 %, and repeats. Net flow in automatic control is usually below 1 L/min, so filling or draining takes about one to three hours. In manual operation the inlet setting stays where the operator leaves it.

### 4.2 Full and empty

When the tank is full, inlet flow is throttled until it matches the discharge. When the tank is empty, discharge falls to whatever is entering. Level can then stay at 100 % or 0 % with equal flows. This is a physical limit of the tank and not a stuck instrument.

### 4.3 Out of service

With the tank out of service both flows are zero and the level holds. A flat level with zero flows is expected.

## 5 Alarms and monitoring

### 5.1 Level alarms

| Alarm | Turns on | Turns off | First response |
| --- | --- | --- | --- |
| HighLevelAlarm | 80 % and above | Below 80 % | Check that the inlet valve is closing |
| LowLevelAlarm | 20 % and below | Above 20 % | Check water supply and inlet valve |

There is no dead band. The alarms can switch on and off repeatedly when the level hovers around 80 % or 20 %. The alarms use the internal level calculation, so they can disagree with a level reading that is stuck.

### 5.2 Frozen level check

The site monitoring software looks for a level that stays flat while the flows say it should move. These are the default settings. An administrator can change them.

| Setting | Default |
| --- | --- |
| Net flow needed | 6 L/min or more in one direction |
| Level movement still treated as frozen | 0.3 % or less |
| Consecutive readings required | 3 |
| Level range checked | 5 to 95 % |

Normal automatic control has a much smaller net flow than 6 L/min, so this check can miss a float that sticks during routine operation. Comparing level with the accumulated flows over an hour is more sensitive.

## 6 Troubleshooting

### 6.1 Level does not move while flows differ

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Level flat, inlet and outlet differ by several L/min | Float fouled or jammed in the still pipe | Clean the float, procedure MP-07 |
| Level flat after cleaning | Failed LT-41 transmitter | Compare with the sight glass, replace part VT100-041 |
| Level flat, sight glass also steady | One flow meter reads wrongly | Verify both meters, procedure MP-06 |
| Level flat at 0 % or 100 % | Tank empty or full | No instrument fault, see section 4.2 |

An alarm that turns on while the reading sits in mid range is strong evidence that the level reading is stuck.

### 6.2 High level

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Level rising, inlet flow above 20 L/min | Inlet valve open too far or stuck open | Close the inlet by hand, inspect the valve actuator |
| Level rising, outlet flow below 20 L/min | Discharge line partly blocked | Check the discharge filter |
| Water at the overflow | Level control failed | Close the manual inlet isolating valve |

### 6.3 Low level

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Inlet flow near zero | Supply valve closed or supply lost | Check the supply |
| Inlet flow normal but level falls | Leak or drain valve open | Inspect the drain valve and the floor below |

### 6.4 Checking the water balance

To find a leak or a bad meter, choose a period of at least 30 minutes with good data. Multiply average net flow by the minutes to get the expected level change in percent, then compare it with the measured change. A difference of more than 5 % that repeats points to a leak, a flow meter error or a sticking float.

## 7 Maintenance

### 7.1 Service intervals

| Interval | Task | Procedure |
| --- | --- | --- |
| Monthly | Compare level with the sight glass | Agreement within 2 % |
| Every 3 months | Clean the level float and still pipe | MP-07 |
| Every 12 months | Verify FT-41 and FT-42 | MP-06 |
| Every 12 months | Drain, rinse and inspect the tank | Isolate first, MP-01 |

### 7.2 Water quality

Keep hardness below 8 degrees dH. Harder water forms scale on the float and in the still pipe, and it shortens the cleaning interval to monthly.

## 8 Spare parts

| Part number | Description | Recommended stock |
| --- | --- | --- |
| VT100-041 | LT-41 level transmitter | 1 |
| VT100-042 | Magnetic float | 1 |
| VT100-045 | Still pipe gasket | 2 |
| VT100-050 | Inlet valve actuator | 1 |
| VT100-061 | Flow meter for FT-41 or FT-42 | 1 |

## 9 Revision history

| Revision | Date | Change |
| --- | --- | --- |
| A | June 2022 | First issue |
| B | October 2025 | Added frozen level check, water balance and fill rate table |
