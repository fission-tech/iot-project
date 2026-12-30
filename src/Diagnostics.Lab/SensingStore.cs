using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace Diagnostics.Lab;

record OpenIncident(long Id,string Device,string Pattern,string Severity,string StartedUtc,string? AcknowledgedUtc,string? ReviewedUtc,RelatedTrigger[] Related)
{
    // Nobody has acknowledged or reviewed it yet.
    public bool Waiting=>AcknowledgedUtc is null && ReviewedUtc is null;
    public bool Has(string trigger)=>Related.Any(r=>r.Name==trigger && r.ToUtc is null);
}
record ScoutFinding(string Device,string Metric,string Severity,string Why,string Status,long? Incident=null);
record ScoutRun(long Id,string Reason,string Device,string RequestedUtc,string? FinishedUtc,string Status,string? Result,
    bool AskedModel,int? Tokens,string? Reasoning,ScoutDevice[] Checked,ScoutFinding[] Findings);

// Triggers, alerts and scout reviews live beside the incidents they create.
sealed partial class LabStore
{
    static readonly JsonSerializerOptions SettingsJson=new(JsonSerializerDefaults.Web) {DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull};
    static RelatedTrigger[] ReadRelated(string? json)=>json is null ? [] : JsonSerializer.Deserialize<RelatedTrigger[]>(json,IncidentJson)!;

    int Change(string sql,params object?[] values)
    {
        using var db=Open();
        using var cmd=Command(db,sql,values);
        return cmd.ExecuteNonQuery();
    }

    List<T> Query<T>(string sql,Func<SqliteDataReader,T> row,params object?[] values)
    {
        using var db=Open();
        using var cmd=Command(db,sql,values);
        using var rows=cmd.ExecuteReader();
        var result=new List<T>();
        while(rows.Read()) result.Add(row(rows));
        return result;
    }
    static string? Text(SqliteDataReader row,int i)=>row.IsDBNull(i) ? null : row.GetString(i);

    // Adds built-in triggers that are not there yet. Operator changes to existing ones stay.
    public void AddDefaultTriggers(IEnumerable<(string Key,Trigger Trigger)> defaults)
    {
        foreach(var (key,t) in defaults) SaveNew(t,key);
    }

    long? SaveNew(Trigger t,string? builtin=null)=>Query("""
        INSERT OR IGNORE INTO triggers(builtin,name,device,kind,metric,settings,for_seconds,severity,enabled,updated)
        SELECT $p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9 WHERE $p0 IS NOT NULL OR NOT EXISTS(
            SELECT 1 FROM triggers WHERE name=$p1 COLLATE NOCASE AND (device=$p2 OR device='*' OR $p2='*'))
        RETURNING id
        """,r=>r.GetInt64(0),builtin,t.Name,t.Device,t.Kind,t.Metric,JsonSerializer.Serialize(t.Settings,SettingsJson),t.ForSeconds,
        t.Severity,t.Enabled,DateTime.UtcNow.ToString("O")) is [var id] ? id : null;

    // Null when a trigger covering the same device already uses the name. Incidents are identified by device and name.
    public long? AddTrigger(Trigger trigger)=>SaveNew(trigger);

    public Trigger[] AllTriggers()=>Query("""
        SELECT id,name,device,kind,metric,settings,for_seconds,severity,enabled,builtin IS NOT NULL FROM triggers ORDER BY builtin IS NULL DESC,device='*' DESC,device,id
        """,r=>new Trigger(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),Text(r,4),
            JsonSerializer.Deserialize<TriggerSettings>(r.GetString(5),SettingsJson)!,r.GetInt32(6),r.GetString(7),r.GetBoolean(8),r.GetBoolean(9))).ToArray();

    // The name, device, type and metric are fixed, because saved incidents and reviews refer to them.
    public void UpdateTrigger(Trigger t)
    {
        Change("UPDATE triggers SET settings=$p1,for_seconds=$p2,severity=$p3,enabled=$p4,updated=$p5 WHERE id=$p0",
            t.Id,JsonSerializer.Serialize(t.Settings,SettingsJson),t.ForSeconds,t.Severity,t.Enabled,DateTime.UtcNow.ToString("O"));
        if(t.Enabled) return;
        CloseIncidents("Trigger disabled",t.Device,t.Name);
        EndRelated(t.Device,t.Name,DateTime.UtcNow);
    }

    // Nothing watches these any more, so they would stay open for ever.
    public void CloseIncidents(string reason,string device,string? pattern=null)=>Change("""
        UPDATE device_incidents SET recovered=$p3,closure=$p2,next_attempt=NULL,
            investigation=CASE WHEN investigation='pending' THEN 'cancelled' ELSE investigation END
        WHERE recovered IS NULL AND ($p0='*' OR device=$p0) AND ($p1 IS NULL OR pattern=$p1)
        """,device,pattern,reason,DateTime.UtcNow.ToString("O"));

    public OpenIncident[] OpenIncidents()=>Query("""
        SELECT id,device,pattern,severity,started,acknowledged,reviewed,related FROM device_incidents WHERE recovered IS NULL AND origin='live'
        ORDER BY CASE severity WHEN 'alarm' THEN 0 WHEN 'warning' THEN 1 ELSE 2 END,started DESC
        """,r=>new OpenIncident(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),Text(r,5),Text(r,6),ReadRelated(Text(r,7)))).ToArray();

    public bool Acknowledge(long id)=>Change("UPDATE device_incidents SET acknowledged=$p1 WHERE id=$p0 AND acknowledged IS NULL AND recovered IS NULL",
        id,DateTime.UtcNow.ToString("O"))==1;

    public void AddRelated(long id,RelatedTrigger trigger)
    {
        using var db=Open();
        using var tx=db.BeginTransaction();
        using var read=Command(db,"SELECT related FROM device_incidents WHERE id=$p0",id);
        var known=ReadRelated(read.ExecuteScalar() as string);
        if(known.Any(r=>r.Name==trigger.Name && r.ToUtc is null)) return;
        using var write=Command(db,"UPDATE device_incidents SET related=$p1 WHERE id=$p0",id,JsonSerializer.Serialize(known.Where(r=>r.Name!=trigger.Name).Append(trigger),IncidentJson));
        write.ExecuteNonQuery();
        tx.Commit();
    }

    // The related trigger recovered or was turned off. If it fires again, it counts as new.
    public void EndRelated(string device,string name,DateTime time)
    {
        foreach(var i in OpenIncidents().Where(i=>(device==Triggers.AllDevices || i.Device==device) && i.Has(name)))
            Change("UPDATE device_incidents SET related=$p1 WHERE id=$p0",i.Id,
                JsonSerializer.Serialize(i.Related.Select(r=>r.Name==name ? r with { ToUtc=time.ToString("O") } : r),IncidentJson));
    }

    // Periods that do not count as usual. A rejected report means the readings were normal after all.
    public (DateTime From,DateTime To)[] IncidentTimes(string device)
    {
        var kinds=AllTriggers().Where(t=>t.Device==device || t.Device==Triggers.AllDevices).ToLookup(t=>t.Name,t=>t.Kind);
        return Query("""
            SELECT started,coalesce(recovered,$p1),pattern FROM device_incidents WHERE device=$p0 AND decision IS NOT 'rejected'
            """,r=>(Utc(r.GetString(0))-UsualRanges.Lead(kinds[r.GetString(2)].FirstOrDefault()),Utc(r.GetString(1))),device,DateTime.UtcNow.ToString("O")).ToArray();
    }
    static DateTime Utc(string text)=>DateTime.Parse(text,null,System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();

    // The scout does not raise a finding again within three days of its closure or review.
    public bool RecentlyRaised(string device,string pattern,DateTime now)=>Query("""
        SELECT 1 FROM device_incidents WHERE device=$p0 AND pattern=$p1 AND (recovered IS NULL OR recovered>$p2 OR reviewed>$p2) LIMIT 1
        """,_=>true,device,pattern,now.AddDays(-3).ToString("O")).Count>0;

    // When the latest incident of this pattern closed. Null while it is open and after a human rejected it.
    public DateTime? ClosedUtc(string device,string pattern)=>Query("""
        SELECT CASE WHEN decision IS NOT 'rejected' THEN recovered END FROM device_incidents WHERE device=$p0 AND pattern=$p1 ORDER BY started DESC,id DESC LIMIT 1
        """,r=>Text(r,0),device,pattern).FirstOrDefault() is { } closed ? Utc(closed) : null;

    public string? Finding(long id)=>Query("SELECT json_extract(evidence,'$.finding') FROM device_incidents WHERE id=$p0",r=>Text(r,0),id).FirstOrDefault();

    public object[] PastReviews(string device)=>Query("""
        SELECT pattern,started,decision,note FROM device_incidents WHERE device=$p0 AND reviewed IS NOT NULL ORDER BY started DESC LIMIT 3
        """,r=>(object)new {pattern=r.GetString(0),date=r.GetString(1)[..10],decision=r.GetString(2),note=Text(r,3)},device).ToArray();

    // One review waits or runs at a time. Returns null when there already is one.
    public long? QueueScout(string reason,string device,long? trigger,DateTime now)=>Query("""
        INSERT INTO scout_runs(reason,trigger_id,device,requested,status)
        SELECT $p0,$p1,$p2,$p3,'queued' WHERE NOT EXISTS(SELECT 1 FROM scout_runs WHERE status IN ('queued','running'))
        RETURNING id
        """,r=>r.GetInt64(0),reason,trigger,device,now.ToString("O")) is [var id] ? id : null;

    // The last run of a schedule and how many runs in a row have failed.
    public (DateTime? Last,int Failures) LastScout(long trigger)
    {
        var runs=Query("SELECT requested,status FROM scout_runs WHERE trigger_id=$p0 ORDER BY id DESC LIMIT 10",r=>(Time:Utc(r.GetString(0)),Status:r.GetString(1)),trigger);
        return (runs.Count==0 ? null : runs[0].Time,runs.TakeWhile(r=>r.Status=="failed").Count());
    }

    public void InterruptScouts()=>Change("UPDATE scout_runs SET status='failed',result='This review was interrupted before it finished.',finished=$p0 WHERE status='running'",DateTime.UtcNow.ToString("O"));
    public bool StartScout(long id)=>Change("UPDATE scout_runs SET status='running' WHERE id=$p0 AND status='queued'",id)==1;
    public void FinishScout(ScoutRun run)=>Change("""
        UPDATE scout_runs SET finished=$p1,status=$p2,result=$p3,asked_model=$p4,tokens=$p5,reasoning=$p6,checked=$p7,findings=$p8 WHERE id=$p0
        """,run.Id,run.FinishedUtc,run.Status,run.Result,run.AskedModel,run.Tokens,run.Reasoning,
        JsonSerializer.Serialize(run.Checked,SettingsJson),JsonSerializer.Serialize(run.Findings,SettingsJson));

    public ScoutRun[] ScoutRuns(bool waiting=false)=>Query($"""
        SELECT id,reason,device,requested,finished,status,result,asked_model,tokens,reasoning,checked,findings
        FROM scout_runs {(waiting ? "WHERE status='queued'" : "")} ORDER BY id DESC LIMIT 20
        """,r=>new ScoutRun(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),Text(r,4),r.GetString(5),Text(r,6),
            r.GetBoolean(7),r.IsDBNull(8) ? null : r.GetInt32(8),Text(r,9),
            JsonSerializer.Deserialize<ScoutDevice[]>(Text(r,10) ?? "[]",SettingsJson)!,JsonSerializer.Deserialize<ScoutFinding[]>(Text(r,11) ?? "[]",SettingsJson)!)).ToArray();
}
