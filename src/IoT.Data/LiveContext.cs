using Npgsql;

namespace IoT.Data;

public static class LiveContext
{
    // The registry owns units. Match permanent IDs so renames keep the right series.
    internal static async Task<Reading[]> Latest(TelemetryQueries.Device[] devices, string database, CancellationToken ct)
    {
        var metrics = devices.SelectMany(d => d.Metrics.Select(m => (d.Id, Metric:m)))
            .ToDictionary(x => (x.Id, x.Metric.Id), x => x.Metric);
        await using var db = new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT DISTINCT ON (r.device,r.metric) r.device,c.registry_id,r.time,r.value,r.quality,
                   now() - r.time > interval '30 seconds'
            FROM readings r JOIN metric_catalog c USING (node,device,metric)
            WHERE r.node=$1 AND r.origin='mqtt' AND c.registry_id IS NOT NULL
              AND r.time <= now()
            ORDER BY r.device,r.metric,r.time DESC
            """,db) { CommandTimeout=3 };
        cmd.Parameters.AddWithValue(TelemetryQueries.Node);
        using var rows = await cmd.ExecuteReaderAsync(ct);
        var result = new Dictionary<(string Device, string MetricId), Reading>();
        while (await rows.ReadAsync(ct))
        {
            var device = rows.GetString(0);
            double? value=rows.IsDBNull(3)?null:rows.GetDouble(3);
            var quality=rows.GetString(4);
            if(value is { } number && !double.IsFinite(number)) { value=null; quality="invalid"; }
            var key = (device, rows.GetString(1));
            if (metrics.TryGetValue(key, out var metric))
                result[key] = new(device, metric.Name, metric.Unit, rows.GetDateTime(2),
                    value, quality, rows.GetBoolean(5));
        }
        return devices.SelectMany(d=>d.Metrics.Select(m=>
            (result.GetValueOrDefault((d.Id,m.Id)) ??
                new Reading(d.Id,m.Name,m.Unit,null,null,"unavailable",true)) with { Enabled=d.Enabled }))
            .OrderBy(x=>x.Device).ThenBy(x=>x.Metric).ToArray();
    }
    public record Reading(string Device, string Metric, string Unit, DateTime? Time, double? Value, string Quality, bool Stale, bool Enabled=true);
}
