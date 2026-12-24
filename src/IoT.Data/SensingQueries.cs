using System.Net.Http.Json;
using Npgsql;

namespace IoT.Data;

// Read-only queries for triggers, outage checks and the scout. No simulation fault labels.
public sealed class SensingQueries(HttpClient registry,string database)
{
    async Task<List<T>> Read<T>(string sql,int timeout,Func<NpgsqlDataReader,T> row,CancellationToken ct,params object[] values)
    {
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd=new NpgsqlCommand(sql,db) {CommandTimeout=timeout};
        foreach(var value in values) cmd.Parameters.AddWithValue(value);
        await using var rows=await cmd.ExecuteReaderAsync(ct);
        var result=new List<T>();
        while(await rows.ReadAsync(ct)) result.Add(row(rows));
        return result;
    }

    // Newest good live reading per device and metric name. Series that never reported are left out.
    public async Task<Dictionary<(string Device,string Metric),DateTime>> LastReadings(TelemetryQueries.Device[] devices,CancellationToken ct)
    {
        var names=devices.SelectMany(d=>d.Metrics.Select(m=>(d.Id,Metric:m))).ToDictionary(x=>(x.Id,x.Metric.Id),x=>x.Metric.Name);
        var rows=await Read("""
            SELECT c.device,c.registry_id,last.time FROM metric_catalog c CROSS JOIN LATERAL (
                SELECT r.time FROM readings r WHERE r.node=c.node AND r.device=c.device AND r.metric=c.metric AND r.origin='mqtt'
                  AND r.quality='good' AND NOT r.historical AND r.value IS NOT NULL AND r.time<=now()
                ORDER BY r.time DESC LIMIT 1) last
            WHERE c.node=$1 AND c.registry_id IS NOT NULL
            """,5,r=>(Key:(r.GetString(0),r.GetString(1)),Time:r.GetDateTime(2)),ct,TelemetryQueries.Node);
        return rows.Where(r=>names.ContainsKey(r.Key)).ToDictionary(r=>(r.Key.Item1,names[r.Key]),r=>r.Time);
    }

    // Averages of good readings in fixed steps. Booleans become the fraction of time they were true.
    public async Task<TelemetryQueries.DeviceObservation[]> Averages(TelemetryQueries.Device device,DateTime from,DateTime to,
        int stepSeconds,CancellationToken ct,string origin="mqtt")
    {
        var names=device.Metrics.ToDictionary(m=>m.Id,m=>m.Name);
        List<(DateTime Time,string Metric,double Value)> rows;
        try
        {
            rows=await Read($"""
                SELECT date_bin($6,r.time,$4),c.registry_id,avg(r.value)
                FROM {(origin==TelemetryQueries.HistoryOrigin ? "simulated_history" : "readings")} r JOIN metric_catalog c USING(node,device,metric)
                WHERE r.node=$1 AND r.device=$2 AND c.registry_id=ANY($3) AND r.time>=$4 AND r.time<$5 AND r.quality='good'
                  AND r.value NOT IN ('NaN'::float8,'Infinity'::float8,'-Infinity'::float8)
                  {(origin==TelemetryQueries.HistoryOrigin ? "" : "AND r.origin='mqtt'")}
                GROUP BY 1,2 ORDER BY 1
                """,30,r=>(r.GetDateTime(0),r.GetString(1),r.GetDouble(2)),ct,
                TelemetryQueries.Node,device.Id,names.Keys.ToArray(),from,to,TimeSpan.FromSeconds(stepSeconds));
        }
        catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.UndefinedTable && origin==TelemetryQueries.HistoryOrigin) { return []; }
        return rows.GroupBy(r=>r.Time).Select(g=>new TelemetryQueries.DeviceObservation(g.Key,g.ToDictionary(r=>names[r.Metric],r=>(double?)r.Value))).ToArray();
    }

    // Recorded connection events. An empty device means the gateway itself.
    public async Task<TelemetryQueries.LifecycleEvent[]> Events(DateTime from,CancellationToken ct)=>
        (await Read("SELECT time,device,kind FROM device_events WHERE node=$1 AND time>=$2 ORDER BY time DESC LIMIT 1000",5,
            r=>new TelemetryQueries.LifecycleEvent(r.GetDateTime(0),r.GetString(1),r.GetString(2)),ct,TelemetryQueries.Node,from)).ToArray();

    record PollTime(DateTimeOffset? LastPollAt);
    record PollSnapshot(PollTime[]? Devices);
    // When the gateway last told the registry it polled a device. This path does not use the broker or the Historian.
    public async Task<DateTime?> LastPoll(CancellationToken ct) =>
        (await registry.GetFromJsonAsync<PollSnapshot>("/device-status",ct))?.Devices?.Max(d=>d.LastPollAt)?.UtcDateTime;
}
