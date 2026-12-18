using System.Text.Json;
using System.Net.Http.Json;
using Npgsql;

namespace Diagnostics.Lab;

static class ReplayContext
{
    public static async Task<object> Read(HttpClient demo, string? historian, CancellationToken ct)
    {
        // Only consume the console's observation surfaces.
        async Task<object> Recent(string route)
        {
            try
            {
                var rows = await demo.GetFromJsonAsync<JsonElement[]>(route,ct) ?? [];
                return rows.Take(6).Select(row=>row.GetRawText()).Select(s=>s[..Math.Min(s.Length,350)]).ToArray();
            }
            catch (Exception e) when (e is HttpRequestException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested)
            { return "Demo console unavailable"; }
        }
        object history = "Set Lab:Historian to a read-only TimescaleDB connection to include historian readings.";
        if (!string.IsNullOrWhiteSpace(historian))
        {
            try
            {
                await using var db = new NpgsqlConnection(historian);
                await db.OpenAsync(ct);
                await using var cmd = new NpgsqlCommand("""
                    SELECT time,node,device,metric,value,quality,historical FROM readings
                    WHERE time > now() - interval '1 day' ORDER BY time DESC,node,device,metric LIMIT 12
                    """,db) { CommandTimeout=3 };
                await using var r = await cmd.ExecuteReaderAsync(ct);
                var samples = new List<object>();
                while (await r.ReadAsync(ct)) samples.Add(new { time=r.GetDateTime(0),node=r.GetString(1),
                    device=r.GetString(2),metric=r.GetString(3),value=r.IsDBNull(4)?(double?)null:r.GetDouble(4),
                    quality=r.GetString(5),historical=r.GetBoolean(6) });
                history = samples;
            }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or ArgumentException) { history="Historian unavailable"; }
        }
        return new { observedUtc=DateTimeOffset.UtcNow,wire=await Recent("/api/wire/upstream"),
            devices=await Recent("/api/view/devices"),lastDayHistorianSample=history };
    }
}
