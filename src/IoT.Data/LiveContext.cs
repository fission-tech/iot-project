using System.Text.Json;
using System.Net.Http.Json;
using Npgsql;

namespace IoT.Data;

public static class LiveContext
{
    // The registry owns units. Match permanent IDs so renames keep the right series.
    public static async Task<Reading[]> Local(HttpClient registry, string database, CancellationToken ct)
    {
        var devices = await registry.GetFromJsonAsync<Device[]>("/devices", ct) ?? [];
        var metrics = devices.SelectMany(d => d.Metrics.Select(m => (d.Id, Metric:m)))
            .ToDictionary(x => (x.Id, x.Metric.Id), x => x.Metric);
        await using var db = new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT DISTINCT ON (r.device,r.metric) r.device,c.registry_id,r.time,r.value,r.quality,
                   now() - r.time > interval '30 seconds'
            FROM readings r JOIN metric_catalog c USING (node,device,metric)
            WHERE r.node='lab/lab-gw' AND r.origin='mqtt' AND c.registry_id IS NOT NULL
              AND r.time <= now()
            ORDER BY r.device,r.metric,r.time DESC
            """,db) { CommandTimeout=3 };
        using var rows = await cmd.ExecuteReaderAsync(ct);
        var result = new List<Reading>();
        while (await rows.ReadAsync(ct))
        {
            var device = rows.GetString(0);
            double? value=rows.IsDBNull(3)?null:rows.GetDouble(3);
            var quality=rows.GetString(4);
            if(value is { } number && !double.IsFinite(number)) { value=null; quality="invalid"; }
            if (metrics.TryGetValue((device, rows.GetString(1)), out var metric))
                result.Add(new(device, metric.Name, metric.Unit, rows.GetDateTime(2),
                    value, quality, rows.GetBoolean(5)));
        }
        return devices.SelectMany(d=>d.Metrics.Select(m=>
            (result.FirstOrDefault(r=>r.Device==d.Id && r.Metric==m.Name) ??
                new Reading(d.Id,m.Name,m.Unit,null,null,"unavailable",true)) with { Enabled=d.Enabled }))
            .OrderBy(x=>x.Device).ThenBy(x=>x.Metric).ToArray();
    }
    record Device(string Id, Metric[] Metrics, bool Enabled);
    record Metric(string Id, string Name, string Unit);
    public record Reading(string Device, string Metric, string Unit, DateTime? Time, double? Value, string Quality, bool Stale, bool Enabled=true);

    public static async Task<object[]> History(string database,string device,string origin,CancellationToken ct)
    {
        if(device is not ("Pump-01" or "Pump-02" or "Motor-01" or "Tank-01") || origin is not ("seed" or "mqtt"))
            throw new ArgumentException("Select a lab device and origin.");
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd=new NpgsqlCommand("""
            SELECT r.time,r.received_at,c.name,r.value,r.quality,r.origin
            FROM readings r JOIN metric_catalog c USING(node,device,metric)
            WHERE r.node='lab/lab-gw' AND r.device=$1 AND r.origin=$2
            ORDER BY time DESC,c.name LIMIT 500
            """,db) { CommandTimeout=3 };
        cmd.Parameters.AddWithValue(device);
        cmd.Parameters.AddWithValue(origin);
        using var rows=await cmd.ExecuteReaderAsync(ct);
        var result=new List<object>();
        while(await rows.ReadAsync(ct)) result.Add(new {
            time=rows.GetDateTime(0),receivedAt=rows.IsDBNull(1) ? (DateTime?)null : rows.GetDateTime(1),
            metric=rows.GetString(2),value=rows.IsDBNull(3) ? (double?)null : rows.GetDouble(3),quality=rows.GetString(4),origin=rows.GetString(5)
        });
        return result.ToArray();
    }

}
