using Microsoft.Data.Sqlite;

namespace IoT.Data;

// Read-only view of the assistant's incident store. Evidence samples and retry state stay out of the result.
public static class IncidentSearch
{
    const int MaxText=280;
    public sealed record Found(string Device,string Pattern,DateTime Started,DateTime? Closed,string? Report,string Decision,string? Note,bool Fictional);
    // Incidents of these devices that overlap a period, oldest first.
    public static Found[] Between(string path,string[] devices,DateTime from,DateTime to)
    {
        using var db=Open(path);
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT device,pattern,started,recovered,report,decision,note,origin FROM device_incidents WHERE started<$to AND (recovered IS NULL OR recovered>=$from) ORDER BY started,id";
        cmd.Parameters.AddWithValue("$from",from.ToString("O"));
        cmd.Parameters.AddWithValue("$to",to.ToString("O"));
        using var rows=cmd.ExecuteReader();
        var found=new List<Found>();
        string? Text(int i)=>rows.IsDBNull(i) ? null : rows.GetString(i);
        while(rows.Read())
            if(devices.Contains(rows.GetString(0))) found.Add(new(rows.GetString(0),rows.GetString(1),TelemetryQueries.ParseTime(rows.GetString(2)),
                Text(3) is { } end ? TelemetryQueries.ParseTime(end) : null,Text(4),Text(5) ?? "not reviewed",Text(6),Text(7)=="generated"));
        return found.ToArray();
    }
    static SqliteConnection Open(string path)
    {
        if(!File.Exists(path)) throw new ArgumentException("No incident store is available yet.");
        var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        db.Open();
        return db;
    }
    public static object Search(string path,string? device,DateTime? from,DateTime? to,int limit)
    {
        if(limit is <1 or >8) throw new ArgumentException("Limit must be 1–8.");
        using var db=Open(path);
        db.CreateFunction("device_key",(string name)=>TelemetryQueries.Key(name));
        // A store that the updated application has not opened yet lacks this column.
        using var column=db.CreateCommand();
        column.CommandText="SELECT count(*) FROM pragma_table_info('device_incidents') WHERE name='closure'";
        var closure=(long)column.ExecuteScalar()!>0 ? "closure" : "NULL";
        using var cmd=db.CreateCommand();
        // An incident belongs to a period when any part of it falls inside.
        cmd.CommandText=$"""
            SELECT id,device,pattern,started,recovered,report,outcome,decision,note,origin,{closure},count(*) OVER () FROM device_incidents
            WHERE ($device IS NULL OR device_key(device)=device_key($device))
              AND ($to IS NULL OR started<$to) AND ($from IS NULL OR recovered IS NULL OR recovered>=$from)
            ORDER BY started DESC,id DESC LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$device",device ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$from",from?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$to",to?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$limit",limit);
        using var rows=cmd.ExecuteReader();
        var incidents=new List<object>();
        long total=0;
        while(rows.Read())
        {
            string? Text(int i)=>rows.IsDBNull(i) ? null : rows.GetString(i) is var s && s.Length>MaxText ? s[..MaxText]+"…" : rows.GetString(i);
            string? Time(int i)=>Text(i) is { } t && DateTimeOffset.TryParse(t,out var time) ? time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ") : null;
            total=rows.GetInt64(11);
            incidents.Add(new {id=rows.GetInt64(0),device=Text(1),pattern=Text(2),startedUtc=Time(3),recoveredUtc=Time(4),
                // An incident can be closed because its trigger was turned off, which is not a recovery.
                state=rows.IsDBNull(4) ? "open" : Text(10) is { } reason ? "closed without recovery: "+reason : "closed",report=Text(5),outcome=Text(6),decision=Text(7) ?? "not reviewed",reviewNote=Text(8),
                source=Text(9)=="generated" ? "fictional past incident" : "live"});
        }
        return new {matchingIncidents=total,incidents,note="Newest first. A corrected or rejected report is wrong where the review note says so."};
    }
}
