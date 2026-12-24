using Microsoft.Data.Sqlite;

namespace IoT.Data;

// Read-only view of the assistant's incident store. Evidence samples and retry state stay out of the result.
public static class IncidentSearch
{
    const int MaxText=280;
    public static object Search(string path,string? device,DateTime? from,DateTime? to,int limit)
    {
        if(limit is <1 or >8) throw new ArgumentException("Limit must be 1–8.");
        if(!File.Exists(path)) throw new ArgumentException("No incident store is available yet.");
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        db.Open();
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
