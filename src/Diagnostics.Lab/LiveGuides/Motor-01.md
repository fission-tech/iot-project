# Motor-01 simulated troubleshooting guide

Revision A. Applies to the motor in the live lab simulator.

## §1 Temperature response

While the motor reports running, current increases with load. Housing temperature responds more slowly than current. At steady load, a nearly flat temperature can be normal.

## §2 Possible stuck temperature reading

Check whether temperature stayed flat across a substantial change in load and current. A stuck reading is plausible. Thermal lag, measurement resolution and sensor placement are alternatives. Compare with an independent temperature measurement and verify that timestamps and quality are usable. A telemetry gap or a stopped motor leaves the diagnosis uncertain.
