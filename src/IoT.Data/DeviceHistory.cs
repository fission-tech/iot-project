namespace IoT.Data;

// The one record of past readings: a reading of every metric for every quarter of an hour. Each start of the lab stores the time
// since the last start (Diagnostics.Lab HistoryFill). The view adds what the gateway has captured after that, so it is always current.
// Raw 10-second readings stay in the Historian's own table for 90 days.
public static class DeviceHistory
{
    public const string View="device_history",Stored="device_history_15m";
    public const string Missing="There is no history yet. Start the lab with scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry to create it.";
    // A reading belongs to the quarter of an hour that ends at its slot.
    // The quarter that is still running has its newest reading, at the time it was taken.
    const string Running="date_bin('15 minutes',now(),'2000-01-01 00:00Z')";
    public const string Slot="date_bin('15 minutes',time-interval '1 microsecond','2000-01-01 00:00Z')+interval '15 minutes'";

    // Of several readings the last usable one counts. NaN sorts above Infinity.
    public const string Usable="coalesce(quality='good' AND value>'-Infinity' AND value<'Infinity',false)";
    // Structure changes lock out readers, so they are made only when Current is false. Raise the version with every change below.
    const string Version="1";
    public const string Current=$"SELECT coalesce(obj_description(to_regclass('{View}'),'pg_class')='{Version}',false)";
    // Safe to repeat. Needs the owner login. captured tells which readings came through the gateway.
    public const string Create=$"""
        DO $$ BEGIN
            IF to_regclass('simulated_history') IS NOT NULL AND to_regclass('{Stored}') IS NULL THEN
                ALTER TABLE simulated_history RENAME TO {Stored};
            END IF;
        END $$;
        CREATE TABLE IF NOT EXISTS {Stored}(
            time timestamptz NOT NULL, node text NOT NULL, device text NOT NULL, metric text NOT NULL,
            value double precision, quality text NOT NULL DEFAULT 'good', received_at timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY(node,device,metric,time));
        ALTER TABLE {Stored} ADD COLUMN IF NOT EXISTS captured boolean NOT NULL DEFAULT false;
        CREATE INDEX IF NOT EXISTS {Stored}_time ON {Stored}(time);
        CREATE OR REPLACE VIEW {View} AS
            SELECT time,node,device,metric,value,quality,received_at,captured FROM {Stored}
            UNION ALL
            (SELECT DISTINCT ON (node,device,metric,slot) slot,node,device,metric,value,quality,received_at,true
            FROM (SELECT {Slot} AS slot,time AS taken,node,device,metric,value,quality,received_at FROM readings
                WHERE origin='mqtt' AND time>(SELECT coalesce(max(time),'-infinity') FROM {Stored}) AND time<={Running}) recent
            ORDER BY node,device,metric,slot,{Usable} DESC,taken DESC)
            UNION ALL
            (SELECT DISTINCT ON (node,device,metric) time,node,device,metric,value,quality,received_at,true FROM readings
            WHERE origin='mqtt' AND time>(SELECT coalesce(max(time),'-infinity') FROM {Stored}) AND time>{Running}
            ORDER BY node,device,metric,{Usable} DESC,time DESC);
        COMMENT ON VIEW {View} IS '{Version}';
        DO $$ BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname='grafana_reader') THEN
                GRANT SELECT ON {Stored},{View} TO grafana_reader;
            END IF;
        END $$;
        """;
}
