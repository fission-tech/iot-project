using System.Text.Json;
using IoT.Data;

namespace Diagnostics.Lab;

record IncidentReview(string? Decision,string? Note,bool? ExpectedModelDraft);
record ReviewedIncident(long Id,string Decision,string Note,string Report,string Origin="live");
record IncidentEvidence(TelemetryQueries.DeviceObservation[] Samples,ReviewedIncident[] PreviousReviews,
    DateTime? ObservedUtc=null,ToolEvidence[]? Tools=null,Dictionary<string,string>? Signals=null,
    Dictionary<string,double>? Thresholds=null,string? Finding=null);
// Another trigger that fired while the incident was open. ToUtc is null while it still does.
record RelatedTrigger(string Name,string Severity,string FromUtc,string Finding,string? ToUtc=null);
record DeviceIncident(long Id,string Device,string Pattern,string StartedUtc,string? RecoveredUtc,IncidentEvidence Evidence,
    string Report,bool ModelDraft,string? Decision,string? Note,string? ReviewedUtc,
    string? Investigation,int Attempts,string? NextAttemptUtc,string? Outcome,string Origin,
    string Severity,string? AcknowledgedUtc,string? Closure,RelatedTrigger[] Related);
record DueInvestigation(long Id,string Device,string Pattern,IncidentEvidence Evidence,int Attempts);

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
        if(Convert.ToInt32(version.ExecuteScalar())==1)
        {
            // Incidents from before saved investigations keep a null state and are not investigated again.
            using var add=Command(db,"""
                ALTER TABLE device_incidents ADD COLUMN investigation TEXT;
                ALTER TABLE device_incidents ADD COLUMN attempts INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE device_incidents ADD COLUMN next_attempt TEXT;
                ALTER TABLE device_incidents ADD COLUMN outcome TEXT;
                ALTER TABLE device_incidents ADD COLUMN origin TEXT NOT NULL DEFAULT 'live';
                PRAGMA user_version=2;
                """);
            add.ExecuteNonQuery();
        }
        if(Convert.ToInt32(version.ExecuteScalar())==2)
        {
            // closure is null after a normal recovery and otherwise says why the incident was closed.
            using var add=Command(db,"""
                ALTER TABLE device_incidents ADD COLUMN severity TEXT NOT NULL DEFAULT 'warning';
                ALTER TABLE device_incidents ADD COLUMN acknowledged TEXT;
                ALTER TABLE device_incidents ADD COLUMN closure TEXT;
                ALTER TABLE device_incidents ADD COLUMN related TEXT;
                CREATE TABLE triggers(
                    id INTEGER PRIMARY KEY, builtin TEXT UNIQUE, name TEXT NOT NULL, device TEXT NOT NULL, kind TEXT NOT NULL,
                    metric TEXT, settings TEXT NOT NULL, for_seconds INTEGER NOT NULL, severity TEXT NOT NULL,
                    enabled INTEGER NOT NULL, updated TEXT NOT NULL, UNIQUE(device,name));
                CREATE TABLE scout_runs(
                    id INTEGER PRIMARY KEY, reason TEXT NOT NULL, trigger_id INTEGER, device TEXT NOT NULL,
                    requested TEXT NOT NULL, finished TEXT, status TEXT NOT NULL, result TEXT, asked_model INTEGER NOT NULL DEFAULT 0,
                    tokens INTEGER, reasoning TEXT, checked TEXT, findings TEXT);
                PRAGMA user_version=3;
                """);
            add.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public ReviewedIncident[] IncidentReviews(string device,string pattern)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            SELECT id,decision,note,CASE decision WHEN 'approved' THEN report ELSE '' END,origin FROM device_incidents
            WHERE reviewed IS NOT NULL AND device=$p0 AND pattern=$p1 ORDER BY reviewed DESC,id DESC LIMIT 3
            """,device,pattern);
        using var rows=cmd.ExecuteReader();
        var result=new List<ReviewedIncident>();
        while(rows.Read()) result.Add(new(rows.GetInt64(0),rows.GetString(1),rows.GetString(2),rows.GetString(3),rows.GetString(4)));
        return result.ToArray();
    }

    public long? OpenIncident(DeviceRule rule,IncidentEvidence evidence,string severity="warning")=>
        OpenIncident(rule.Device,rule.Pattern,severity,evidence.Samples[^1].Time,evidence,rule.EvidenceReport);

    public long? OpenIncident(string device,string pattern,string severity,DateTime started,IncidentEvidence evidence,string report)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            INSERT OR IGNORE INTO device_incidents(device,pattern,started,evidence,report,investigation,next_attempt,severity)
            SELECT $p0,$p1,$p2,$p3,$p4,'pending',$p2,$p5 WHERE NOT EXISTS(
                SELECT 1 FROM device_incidents WHERE device=$p0 AND pattern=$p1 AND recovered >= $p2)
            RETURNING id
            """,device,pattern,started.ToString("O"),JsonSerializer.Serialize(evidence,IncidentJson),report,severity);
        return cmd.ExecuteScalar() as long?;
    }

    public void RecoverIncident(string device,string pattern,DateTime time)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            UPDATE device_incidents SET recovered=$p2 WHERE device=$p0 AND pattern=$p1 AND recovered IS NULL AND started<$p2
            """,device,pattern,time.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    // The samples that opened the current incident, or null when none is open.
    public TelemetryQueries.DeviceObservation[]? OpenSamples(string device,string pattern)
    {
        using var db=Open();
        using var cmd=Command(db,"SELECT evidence FROM device_incidents WHERE device=$p0 AND pattern=$p1 AND recovered IS NULL",device,pattern);
        return cmd.ExecuteScalar() is string json ? ReadEvidence(json).Samples : null;
    }

    // A fictional incident from generated history. Returns false when it was already added, even from a year with another start date.
    public bool AddPastIncident(string device,YearHistory.Report report,DateTime started,DateTime recovered,IncidentEvidence evidence)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            INSERT OR IGNORE INTO device_incidents(device,pattern,started,recovered,evidence,report,decision,note,reviewed,origin)
            SELECT $p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p3,'generated' WHERE NOT EXISTS(
                SELECT 1 FROM device_incidents WHERE origin='generated' AND device=$p0 AND pattern=$p1 AND report=$p5)
            """,device,report.Pattern,started.ToString("O"),recovered.ToString("O"),JsonSerializer.Serialize(evidence,IncidentJson),
            report.Text,report.Decision,report.Note);
        return cmd.ExecuteNonQuery()==1;
    }

    // Investigations are saved with their incident, so a failed or interrupted one resumes after a restart.
    public DueInvestigation[] DueInvestigations(DateTime now)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            SELECT id,device,pattern,evidence,attempts FROM device_incidents
            WHERE investigation='pending' AND reviewed IS NULL AND next_attempt<=$p0 ORDER BY next_attempt,id
            """,now.ToString("O"));
        using var rows=cmd.ExecuteReader();
        var due=new List<DueInvestigation>();
        while(rows.Read()) due.Add(new(rows.GetInt64(0),rows.GetString(1),rows.GetString(2),ReadEvidence(rows.GetString(3)),rows.GetInt32(4)));
        return due.ToArray();
    }

    // A null next attempt means no retries remain.
    public void InvestigationFailed(long id,DateTime? next)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            UPDATE device_incidents SET attempts=attempts+1,next_attempt=$p1,
                investigation=CASE WHEN $p1 IS NULL THEN 'failed' ELSE 'pending' END
            WHERE id=$p0 AND investigation='pending'
            """,id,next?.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public void SaveInvestigation(long id,IncidentEvidence evidence,Draft? draft=null)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            UPDATE device_incidents SET evidence=$p1,
                report=CASE WHEN reviewed IS NULL AND $p2 IS NOT NULL THEN $p2 ELSE report END,
                outcome=CASE WHEN reviewed IS NULL AND $p2 IS NOT NULL THEN $p3 ELSE outcome END,
                model_draft=CASE WHEN reviewed IS NULL AND $p2 IS NOT NULL THEN 1 ELSE model_draft END,
                attempts=CASE WHEN $p2 IS NOT NULL THEN attempts+1 ELSE attempts END,
                next_attempt=CASE WHEN $p2 IS NOT NULL THEN NULL ELSE next_attempt END,
                investigation=CASE WHEN reviewed IS NULL AND $p2 IS NOT NULL THEN 'done' ELSE investigation END
            WHERE id=$p0
            """,id,JsonSerializer.Serialize(evidence,IncidentJson),draft?.Report,draft?.Outcome);
        cmd.ExecuteNonQuery();
    }

    public DeviceIncident[] Incidents(string? device=null)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            SELECT id,device,pattern,started,recovered,evidence,report,model_draft,decision,note,reviewed,
                investigation,attempts,next_attempt,outcome,origin,severity,acknowledged,closure,related
            FROM device_incidents WHERE $p0 IS NULL OR device=$p0
            ORDER BY recovered IS NULL DESC,started DESC,id DESC LIMIT 30
            """,device);
        using var rows=cmd.ExecuteReader();
        var incidents=new List<DeviceIncident>();
        while(rows.Read())
        {
            string? Optional(int index)=>rows.IsDBNull(index) ? null : rows.GetString(index);
            incidents.Add(new(rows.GetInt64(0),rows.GetString(1),rows.GetString(2),rows.GetString(3),Optional(4),
                ReadEvidence(rows.GetString(5)),rows.GetString(6),rows.GetBoolean(7),Optional(8),Optional(9),Optional(10),
                Optional(11),rows.GetInt32(12),Optional(13),Optional(14),rows.GetString(15),
                rows.GetString(16),Optional(17),Optional(18),ReadRelated(Optional(19))));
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
            UPDATE device_incidents SET decision=$p1,note=$p2,reviewed=$p3,next_attempt=NULL,
                investigation=CASE WHEN investigation='pending' THEN 'cancelled' ELSE investigation END
            WHERE id=$p0 AND reviewed IS NULL AND model_draft=$p4 AND ($p5 IS NULL OR device=$p5)
            """,id,decision,note,DateTime.UtcNow.ToString("O"),expectedModelDraft,device);
        return cmd.ExecuteNonQuery()==1;
    }
}
