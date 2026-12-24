---
title: Weather Station and Site Conditions Guide
revision: B
date: 27 October 2025
applies: Weather-01, All site equipment
---

## 1 About this guide

### 1.1 Scope

This guide covers the outdoor weather station Weather-01 and the way outdoor conditions affect the site. Use it when equipment temperature looks unusual, or when readings from different months are compared.

### 1.2 Site

The site is a fictional plant room in a temperate climate. The building is ventilated but not heated or air-conditioned, so equipment temperature follows the weather. All times in the system are in UTC.

### 1.3 Weather station identification

| Item | Value |
| --- | --- |
| Model | WS-5 |
| Serial number | WS5-25-0009 |
| Modbus unit | 5 |
| Metric | OutdoorTemperature, °C |
| Location | North wall, 2.5 m above ground, shaded |
| Installed | February 2025 |

## 2 Specifications

### 2.1 Sensor data

| Item | Value |
| --- | --- |
| Measuring range | -30 to 60 °C |
| Accuracy | plus or minus 0.3 °C |
| Resolution | 0.1 °C |
| Reading interval | 10 seconds |
| Radiation shield | Ten-plate, white |

Weather-01 measures temperature only. Humidity, wind, rain and air pressure are not measured at this site.

### 2.2 Expected range

Outdoor temperature normally stays between about -6 and 34 °C over a year. A reading outside -10 to 45 °C should be treated as an instrument problem until it is confirmed.

## 3 Climate patterns

### 3.1 Average by month

These are long-term averages over day and night. Individual weeks can be up to 5 °C warmer or cooler because of passing weather fronts.

| Month | Average | Month | Average |
| --- | --- | --- | --- |
| January | 3 °C | July | 25 °C |
| February | 4 °C | August | 24 °C |
| March | 8 °C | September | 20 °C |
| April | 13 °C | October | 15 °C |
| May | 18 °C | November | 9 °C |
| June | 23 °C | December | 5 °C |

The coldest time of the year is around 20 January and the warmest is around 20 July.

### 3.2 Daily cycle

The day is coldest at about 03:00 UTC and warmest at about 15:00 UTC. The difference between them is about 9 °C. Compare readings from the same time of day, or use full-day averages, to avoid mistaking this cycle for a trend.

### 3.3 Heatwaves

A heatwave can add up to 15 °C to the usual temperature for several days. The increase builds up gradually. During a heatwave a pump or motor at full load can exceed its 80 °C advisory limit without any defect.

## 4 Effect on equipment

### 4.1 What the weather changes

| Reading | Effect of 1 °C warmer outdoors |
| --- | --- |
| Pump-01 and Pump-02 temperature | About 0.6 °C warmer |
| Motor-01 temperature | About 0.6 °C warmer |
| Flow, pressure, vibration, load, current, speed | No change |
| Tank-01 level and flows | No change |

The effect is delayed by a few minutes. Reference values in the equipment manuals apply at 15 °C outdoors.

### 4.2 Worked example: January and July

At the same 50 % load, a pump averages about 38 °C in January and about 51 °C in July. The outdoor averages are 3 °C and 25 °C. The 22 °C outdoor difference multiplied by 0.6 gives about 13 °C. A seasonal change of this size needs no maintenance action.

### 4.3 Separating weather from a fault

1. Compare the equipment temperature change with the outdoor temperature change over the same period.
2. Multiply the outdoor change by 0.6 to find the part that the weather can explain.
3. Compare the load in both periods. Each 10 % of load adds about 4 °C.
4. Look at the other pumps and the motor. Weather affects all of them together.
5. Treat only the part that remains as a possible equipment problem.

A strong match between two curves does not prove cause. Load also follows a daily pattern, so check load before blaming the weather.

## 5 Production pattern

### 5.1 Usual load through the week

| Period | Usual pattern |
| --- | --- |
| Weekdays, 05:00 to 19:00 UTC | Load climbs, peaks around midday at about 70 %, then falls |
| Weekday nights | About 40 to 50 % |
| Weekends | Smaller daytime peak, at about 50 % |

Compare weekdays with weekdays. A quieter weekend is expected. In the live demonstration, operators set the load by hand and this pattern does not apply.

## 6 Troubleshooting

### 6.1 Weather station faults

| Symptom | Likely cause | Check |
| --- | --- | --- |
| Reads high on sunny afternoons only | Dirty or missing radiation shield | Clean the shield, procedure MP-11 |
| Reading does not change over a full day | Failed sensor | Compare with a thermometer, replace part WS5-010 |
| No readings, other devices report | Cable or power fault | See EQ-GATEWAY, section 5 |
| Jumps of many degrees between readings | Water in the connector | Dry and reseal the connector |

### 6.2 Working without the weather station

A missing outdoor reading does not mean the weather has no effect. Without Weather-01, compare Pump-01, Pump-02 and Motor-01 with each other. If all three moved together at steady load, weather is a likely reason, but it stays unconfirmed.

## 7 Maintenance and spare parts

### 7.1 Service intervals

| Interval | Task | Procedure |
| --- | --- | --- |
| Every 6 months | Clean the radiation shield | MP-11 |
| Every 12 months | Compare with a reference thermometer | Agreement within 0.5 °C |

### 7.2 Spare parts

| Part number | Description | Recommended stock |
| --- | --- | --- |
| WS5-010 | Temperature probe | 1 |
| WS5-020 | Radiation shield | 1 |

## 8 Revision history

| Revision | Date | Change |
| --- | --- | --- |
| A | February 2025 | First issue |
| B | October 2025 | Added monthly averages, worked example and production pattern |
