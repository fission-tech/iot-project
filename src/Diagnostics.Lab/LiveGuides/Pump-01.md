# Pump-01 and Pump-02 simulated troubleshooting guide

Revision A. Applies to the two independent pumps in the live lab simulator.

## §1 Normal load response

While running with a clear outlet, expected flow is approximately 34 + 0.56 × observed load (%) in L/min. Expected outlet pressure is approximately 1.2 + 0.05 × observed load (%) in bar. Flow and outlet pressure normally move in the same direction as load changes. Check that the compared readings are aligned and that the running indication is valid.

## §2 Low flow with elevated outlet pressure

Sustained low flow and high outlet pressure at steady load are consistent with an outlet restriction. Check whether both measurements respond over time and whether their timestamps and quality agree. A stuck or biased instrument, bad measurement quality, or a changed operating condition can mislead the investigation. Compare against a known good operating point at the observed load. Use operator-confirmed corrections from earlier cases to choose checks, with the current readings as evidence.

## §3 Loss of observations

A stopped pump may still communicate. A communication outage leaves missing or bad readings. Such a gap cannot establish a hydraulic fault or confirm recovery.
