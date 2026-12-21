using System.Text.Json;
using IoT.Data;

namespace Diagnostics.Lab;

record IncidentReview(string? Decision,string? Note,bool? ExpectedModelDraft);
record ReviewedIncident(long Id,string Decision,string Note,string Report);
record IncidentEvidence(TelemetryQueries.DeviceObservation[] Samples,ReviewedIncident[] PreviousReviews,
    DateTime? ObservedUtc=null,ToolEvidence[]? Tools=null,Dictionary<string,string>? Signals=null,
    Dictionary<string,double>? Thresholds=null);
record DeviceIncident(long Id,string Device,string Pattern,string StartedUtc,string? RecoveredUtc,IncidentEvidence Evidence,
    string Report,bool ModelDraft,string? Decision,string? Note,string? ReviewedUtc);

sealed partial class LabStore
{
    static readonly JsonSerializerOptions IncidentJson=new(JsonSerializerDefaults.Web);

    public void InitializeIncidents()
    {
        using var db=Open();
        using var tx=db.BeginTransaction();
        using var schema=Command(db,"""
            CREATE TABLE IF NOT EXISTS device_incidents(
                id INTEGER PRIMARY KEY, device TEXT NOT NULL, pattern TEXT NOT NULL, started TEXT NOT NULL,
                recovered TEXT, evidence TEXT NOT NULL, report TEXT NOT NULL, model_draft INTEGER NOT NULL DEFAULT 0,
                decision TEXT, note TEXT, reviewed TEXT, UNIQUE(device,pattern,started));
            CREATE UNIQUE INDEX IF NOT EXISTS device_incidents_one_open
                ON device_incidents(device,pattern) WHERE recovered IS NULL;
            """);
        schema.ExecuteNonQuery();
        using var version=Command(db,"PRAGMA user_version");
        if(Convert.ToInt32(version.ExecuteScalar())==0)
        {
            using var legacy=Command(db,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='pump_incidents'");
            if(legacy.ExecuteScalar() is not null)
            {
                using var migrate=Command(db,"""
                    INSERT INTO device_incidents(id,device,pattern,started,recovered,evidence,report,model_draft,decision,note,reviewed)
                    SELECT id,'Pump-01','Outlet restriction signature',started,recovered,evidence,report,model_draft,decision,note,reviewed
                    FROM pump_incidents
                    """);
                migrate.ExecuteNonQuery();
            }
            using var mark=Command(db,"PRAGMA user_version=1");
            mark.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public ReviewedIncident[] IncidentReviews(string device,string pattern)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            SELECT id,decision,note,CASE decision WHEN 'approved' THEN report ELSE '' END FROM device_incidents
            WHERE reviewed IS NOT NULL AND device=$p0 AND pattern=$p1 ORDER BY reviewed DESC,id DESC LIMIT 3
            """,device,pattern);
        using var rows=cmd.ExecuteReader();
        var result=new List<ReviewedIncident>();
        while(rows.Read()) result.Add(new(rows.GetInt64(0),rows.GetString(1),rows.GetString(2),rows.GetString(3)));
        return result.ToArray();
    }

    public long? OpenIncident(DeviceRule rule,IncidentEvidence evidence)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            INSERT OR IGNORE INTO device_incidents(device,pattern,started,evidence,report)
            SELECT $p0,$p1,$p2,$p3,$p4 WHERE NOT EXISTS(
                SELECT 1 FROM device_incidents WHERE device=$p0 AND pattern=$p1 AND recovered >= $p2)
            RETURNING id
            """,rule.Device,rule.Pattern,evidence.Samples[^1].Time.ToString("O"),
            JsonSerializer.Serialize(evidence,IncidentJson),rule.EvidenceReport);
        return cmd.ExecuteScalar() as long?;
    }

    public void RecoverDevice(string device,DateTime time)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            UPDATE device_incidents SET recovered=$p1 WHERE device=$p0 AND recovered IS NULL AND started<$p1
            """,device,time.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public void SaveInvestigation(long id,IncidentEvidence evidence,string? report=null)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            UPDATE device_incidents SET evidence=$p1,
                report=CASE WHEN reviewed IS NULL AND $p2 IS NOT NULL THEN $p2 ELSE report END,
                model_draft=CASE WHEN reviewed IS NULL AND $p2 IS NOT NULL THEN 1 ELSE model_draft END
            WHERE id=$p0
            """,id,JsonSerializer.Serialize(evidence,IncidentJson),report);
        cmd.ExecuteNonQuery();
    }

    public DeviceIncident[] Incidents(string? device=null)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            SELECT id,device,pattern,started,recovered,evidence,report,model_draft,decision,note,reviewed
            FROM device_incidents WHERE $p0 IS NULL OR device=$p0
            ORDER BY recovered IS NULL DESC,id DESC LIMIT 20
            """,device);
        using var rows=cmd.ExecuteReader();
        var incidents=new List<DeviceIncident>();
        while(rows.Read())
        {
            string? Optional(int index)=>rows.IsDBNull(index) ? null : rows.GetString(index);
            incidents.Add(new(rows.GetInt64(0),rows.GetString(1),rows.GetString(2),rows.GetString(3),Optional(4),
                ReadEvidence(rows.GetString(5)),rows.GetString(6),rows.GetBoolean(7),Optional(8),Optional(9),Optional(10)));
        }
        return incidents.ToArray();
    }

    static IncidentEvidence ReadEvidence(string json)
    {
        var evidence=JsonSerializer.Deserialize<IncidentEvidence>(json,IncidentJson)!;
        if(evidence.Signals is not null) return evidence;
        // Older Pump-01 reports stored named fields directly on each sample.
        using var legacy=JsonDocument.Parse(json);
        Dictionary<string,string> signals=new() {["Flow"]="L/min",["OutletPressure"]="bar",["Load"]="%",["Running"]="boolean"};
        var samples=legacy.RootElement.GetProperty("samples").EnumerateArray().Select(sample=>
            new TelemetryQueries.DeviceObservation(sample.GetProperty("time").GetDateTime(),signals.Keys.ToDictionary(
                name=>name,name=>sample.GetProperty(JsonNamingPolicy.CamelCase.ConvertName(name)) is {ValueKind:JsonValueKind.Number} number &&
                    number.TryGetDouble(out var value) ? (double?)value : null)));
        return evidence with { Samples=samples.ToArray(),Signals=signals };
    }

    public bool ReviewIncident(long id,string decision,string note,bool expectedModelDraft,string? device=null)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            UPDATE device_incidents SET decision=$p1,note=$p2,reviewed=$p3
            WHERE id=$p0 AND reviewed IS NULL AND model_draft=$p4 AND ($p5 IS NULL OR device=$p5)
            """,id,decision,note,DateTime.UtcNow.ToString("O"),expectedModelDraft,device);
        return cmd.ExecuteNonQuery()==1;
    }
}
