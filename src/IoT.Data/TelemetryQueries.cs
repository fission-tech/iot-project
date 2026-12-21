using System.Globalization;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace IoT.Data;

// Read-only data functions. No model calls or simulation fault labels.
public sealed class TelemetryQueries(HttpClient registry,string database)
{
    public const string Node="lab/lab-gw";
    public record Metric(string Id,string Name,string Unit,string Register,string Type,ushort Address=0,double Scale=1,int Width=1,string Order="big");
    public record Device(string Id,string Description,bool Enabled,int PollIntervalSeconds,Metric[] Metrics,
        string? InterfaceId=null,byte UnitId=0)
    {
        // Only the approved local catalogue supplies an equipment type. Unknown devices remain unclassified.
        public string? EquipmentType=>Id switch {"Pump-01" or "Pump-02"=>"pump","Motor-01"=>"motor","Tank-01"=>"tank",_=>null};
    }
    public record Window(DateTime FromUtc,DateTime ToUtc,string Origin);
    public record Observation(DateTime Time,DateTime? ReceivedAt,double? Value,string Quality);
    public record DeviceObservation(DateTime Time,Dictionary<string,double?> Values);
    public record Series(string Node,string Device,string MetricId,string Metric,string Unit,Window Window,
        Observation[] Observations,bool Truncated);
    public record Summary(string Node,string Device,string MetricId,string Metric,string Unit,Window Window,
        long Samples,long ValidSamples,long InvalidSamples,long ExpectedSlots,long OccupiedSlots,long EstimatedMissingSlots,
        double CoveragePercent,double? Minimum,double? Maximum,double? Average,double? First,double? Last,double? Change,
        DateTime? FirstTime,DateTime? LastTime,string CoverageNote);

    public async Task<Device[]> Inventory(CancellationToken ct) =>
        (await registry.GetFromJsonAsync<Device[]>("/devices",ct) ?? []).OrderBy(d=>d.Id).ToArray();

    record Polling(string DeviceId,string State);
    record PollSnapshot(string? GatewayId,Polling[] Devices);
    public async Task<object> Status(CancellationToken ct)
    {
        var readings=await Latest(null,null,ct);
        var now=DateTime.UtcNow;
        Polling[] polling=[];
        try {
            var snapshot=await registry.GetFromJsonAsync<PollSnapshot>("/device-status",ct);
            if(snapshot?.GatewayId=="lab-gw") polling=snapshot.Devices;
        } catch(Exception e) when(e is HttpRequestException or System.Text.Json.JsonException ||
            e is TaskCanceledException && !ct.IsCancellationRequested) {}
        var states=DeviceSummary.States(readings,now);
        return new {node=Node,observedUtc=now,registeredCount=states.Length,reportingCount=states.Count(s=>s.Reporting),
            devices=states.Select(s=>new {s.Device,s.Enabled,s.Reporting,s.ReportingState,s.RunningState,s.Partial,s.LastObservedUtc,
                pollingState=polling.FirstOrDefault(p=>p.DeviceId==s.Device)?.State ?? "unavailable"})};
    }

    public static Window ParseWindow(string? from,string? to,string origin,DateTime? clock=null)
    {
        var now=clock ?? DateTime.UtcNow;
        DateTime Parse(string text)
        {
            if(!Regex.IsMatch(text,@"(Z|[+-]\d{2}:\d{2})$",RegexOptions.IgnoreCase) ||
                !DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.None,out var value))
                throw new ArgumentException("Use an ISO timestamp with Z or a timezone offset.");
            return value.UtcDateTime;
        }
        var end=to is null ? now : Parse(to);
        var start=from is null ? end.AddMinutes(-10) : Parse(from);
        if(origin is not ("mqtt" or "seed")) throw new ArgumentException("Origin must be mqtt or seed.");
        if(start>=end || end>now || end-start>TimeSpan.FromDays(31))
            throw new ArgumentException("Use an ordered time range ending at or before now, no longer than 31 days.");
        return new(start,end,origin);
    }

    static Device FindDevice(Device[] devices,string id) => devices.FirstOrDefault(d=>d.Id==id)
        ?? throw new KeyNotFoundException("Device not registered in this gateway.");
    static Metric FindMetric(Device device,string key)
    {
        var matches=device.Metrics.Where(m=>m.Id==key || m.Name.Equals(key,StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length switch {
            1=>matches[0],0=>throw new KeyNotFoundException("Metric not registered for this device."),
            _=>throw new ArgumentException("Metric name is ambiguous. Use its permanent ID.")
        };
    }

    public async Task<LiveContext.Reading[]> Latest(string? device,string? metric,CancellationToken ct)
    {
        var inventory=await Inventory(ct);
        Device? selected=device is null ? null : FindDevice(inventory,device);
        Metric? definition=metric is null ? null : selected is null ?
            throw new ArgumentException("Select a device when selecting a metric.") : FindMetric(selected,metric);
        if(selected is null) return await LiveContext.Latest(inventory,database,ct);
        return await LiveContext.Latest([definition is null ? selected : selected with { Metrics=[definition] }],database,ct);
    }

    static NpgsqlCommand Command(NpgsqlConnection db,string sql,Device device,Metric metric,Window window)
    {
        var cmd=new NpgsqlCommand(sql,db) {CommandTimeout=5};
        cmd.Parameters.AddWithValue(Node);
        cmd.Parameters.AddWithValue(device.Id);
        cmd.Parameters.AddWithValue(metric.Id);
        cmd.Parameters.AddWithValue(window.Origin);
        cmd.Parameters.AddWithValue(window.FromUtc);
        cmd.Parameters.AddWithValue(window.ToUtc);
        return cmd;
    }
    const string MetricSource="""
        FROM readings r JOIN metric_catalog c USING(node,device,metric)
        WHERE r.node=$1 AND r.device=$2 AND c.registry_id=$3 AND r.origin=$4
        """;
    const string Source=MetricSource+" AND r.time >= $5 AND r.time < $6";

    public async Task<Window?> SeedWindow(string device,string metric,CancellationToken ct)
    {
        var d=FindDevice(await Inventory(ct),device);
        var m=FindMetric(d,metric);
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd=new NpgsqlCommand("SELECT min(r.time),max(r.time) "+MetricSource+" AND r.time < now()",db) {CommandTimeout=5};
        cmd.Parameters.AddWithValue(Node);
        cmd.Parameters.AddWithValue(d.Id);
        cmd.Parameters.AddWithValue(m.Id);
        cmd.Parameters.AddWithValue("seed");
        await using var row=await cmd.ExecuteReaderAsync(ct);
        if(!await row.ReadAsync(ct) || row.IsDBNull(0)) return null;
        var end=row.GetDateTime(1).AddSeconds(Math.Max(1,d.PollIntervalSeconds));
        var now=DateTime.UtcNow;
        return new Window(row.GetDateTime(0),end>now ? now : end,"seed");
    }

    public async Task<DeviceObservation[]> RecentDevice(Device device,IReadOnlyDictionary<string,string> signals,
        int count,DateTime now,CancellationToken ct)
    {
        var metrics=signals.Select(signal=>(Definition:FindMetric(device,signal.Key),Unit:signal.Value)).ToArray();
        if(!device.Enabled || metrics.Any(m=>m.Unit=="boolean" ? m.Definition.Register is not ("coil" or "discrete")
            : m.Definition.Unit!=m.Unit)) return [];
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd=new NpgsqlCommand("""
            SELECT time,registry_id,value FROM (
                SELECT r.time,c.registry_id,
                  CASE WHEN r.quality='good' AND NOT r.historical THEN r.value END AS value,
                  dense_rank() OVER (ORDER BY r.time DESC) AS recency
                FROM readings r JOIN metric_catalog c USING(node,device,metric)
                WHERE r.node=$1 AND r.device=$2 AND r.origin='mqtt'
                  AND r.time BETWEEN $3 AND $4 AND c.registry_id=ANY($5)
            ) observations WHERE recency<=$6 ORDER BY time
            """,db) {CommandTimeout=5};
        cmd.Parameters.AddWithValue(Node);
        cmd.Parameters.AddWithValue(device.Id);
        cmd.Parameters.AddWithValue(now.AddSeconds(-(count+2)*Math.Max(1,device.PollIntervalSeconds)));
        cmd.Parameters.AddWithValue(now);
        cmd.Parameters.AddWithValue(metrics.Select(m=>m.Definition.Id).ToArray());
        cmd.Parameters.AddWithValue(count);
        var names=metrics.ToDictionary(m=>m.Definition.Id,m=>m.Definition.Name);
        await using var rows=await cmd.ExecuteReaderAsync(ct);
        var observations=new List<DeviceObservation>(count);
        while(await rows.ReadAsync(ct))
        {
            var time=rows.GetDateTime(0);
            if(observations.Count==0 || observations[^1].Time!=time)
                observations.Add(new(time,new Dictionary<string,double?>()));
            observations[^1].Values.Add(names[rows.GetString(1)],
                !rows.IsDBNull(2) && double.IsFinite(rows.GetDouble(2)) ? rows.GetDouble(2) : null);
        }
        return observations.ToArray();
    }

    public async Task<Series> History(string device,string metric,Window window,int limit,CancellationToken ct,DateTime? receivedBy=null)
    {
        if(limit is <1 or >500) throw new ArgumentException("Limit must be 1–500.");
        var d=FindDevice(await Inventory(ct),device);
        var m=FindMetric(d,metric);
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        var availability=receivedBy.HasValue ? " AND r.received_at <= $8" : "";
        await using var cmd=Command(db,"SELECT r.time,r.received_at,r.value,r.quality "+Source+availability+" ORDER BY r.time LIMIT $7",d,m,window);
        cmd.Parameters.AddWithValue(limit+1);
        if(receivedBy is { } cutoff)cmd.Parameters.AddWithValue(cutoff);
        using var rows=await cmd.ExecuteReaderAsync(ct);
        var observations=new List<Observation>();
        while(await rows.ReadAsync(ct))
        {
            bool nonFinite=!rows.IsDBNull(2) && !double.IsFinite(rows.GetDouble(2));
            observations.Add(new(rows.GetDateTime(0),rows.IsDBNull(1)?null:rows.GetDateTime(1),
                rows.IsDBNull(2) || nonFinite ? null : rows.GetDouble(2),nonFinite?"invalid":rows.GetString(3)));
        }
        return new(Node,d.Id,m.Id,m.Name,m.Unit,window,observations.Take(limit).ToArray(),observations.Count>limit);
    }

    public record LifecycleEvent(DateTime Time,string Device,string Kind);

    public async Task<LifecycleEvent[]> DeviceLifecycle(string device,DateTime from,DateTime through,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd=new NpgsqlCommand("""
            SELECT time,device,kind FROM device_events
            WHERE node=$1 AND time BETWEEN $2 AND $3
              AND (device=$4 OR (device='' AND kind IN ('NBIRTH','NDEATH')))
            ORDER BY time DESC,event_order DESC LIMIT 12
            """,db) {CommandTimeout=5};
        cmd.Parameters.AddWithValue(Node);
        cmd.Parameters.AddWithValue(from);
        cmd.Parameters.AddWithValue(through);
        cmd.Parameters.AddWithValue(device);
        await using var rows=await cmd.ExecuteReaderAsync(ct);
        var events=new List<LifecycleEvent>();
        while(await rows.ReadAsync(ct)) events.Add(new(rows.GetDateTime(0),rows.GetString(1),rows.GetString(2)));
        return events.ToArray();
    }

    public async Task<Summary> Summarize(string device,string metric,Window window,CancellationToken ct)
    {
        var d=FindDevice(await Inventory(ct),device);
        return await Summarize(d,FindMetric(d,metric),window,ct);
    }
    async Task<Summary> Summarize(Device d,Metric m,Window window,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd=Command(db,"""
            WITH samples AS (
                SELECT r.time,r.value,
                  r.quality='good' AND r.value IS NOT NULL AND
                  r.value NOT IN ('NaN'::float8,'Infinity'::float8,'-Infinity'::float8) AS valid
            """+"\n"+Source+"\n"+"""
            )
            SELECT count(*),count(*) FILTER(WHERE valid),
              min(value) FILTER(WHERE valid),max(value) FILTER(WHERE valid),avg(value) FILTER(WHERE valid),
              (SELECT value FROM samples WHERE valid ORDER BY time LIMIT 1),
              (SELECT value FROM samples WHERE valid ORDER BY time DESC LIMIT 1),
              min(time) FILTER(WHERE valid),max(time) FILTER(WHERE valid),
              count(DISTINCT floor(extract(epoch FROM (time-$5))/$7))
            FROM samples
            """,d,m,window);
        cmd.Parameters.AddWithValue(Math.Max(1,d.PollIntervalSeconds));
        using var row=await cmd.ExecuteReaderAsync(ct);
        await row.ReadAsync(ct);
        double? Number(int i)=>row.IsDBNull(i)?null:row.GetDouble(i);
        var total=row.GetInt64(0);
        var valid=row.GetInt64(1);
        var first=Number(5);
        var last=Number(6);
        long expected=(long)Math.Ceiling((window.ToUtc-window.FromUtc).TotalSeconds/Math.Max(1,d.PollIntervalSeconds));
        var occupied=row.GetInt64(9);
        return new(Node,d.Id,m.Id,m.Name,m.Unit,window,total,valid,total-valid,expected,occupied,Math.Max(0,expected-occupied),
            Math.Round(100d*occupied/expected,2),Number(2),Number(3),Number(4),first,last,
            first.HasValue && last.HasValue ? last-first : null,row.IsDBNull(7)?null:row.GetDateTime(7),row.IsDBNull(8)?null:row.GetDateTime(8),
            "Coverage counts occupied polling slots, including bad readings. Missing slots are estimated using the current registry polling interval; historical interval changes are unknown. Average is sample-weighted over good finite readings.");
    }

    public async Task<object> Compare(string[] devices,string metric,Window window,CancellationToken ct)
    {
        if(devices.Length is <2 or >8 || devices.Distinct().Count()!=devices.Length)
            throw new ArgumentException("Select 2–8 distinct devices.");
        var inventory=await Inventory(ct);
        var definitions=devices.Select(id=>FindDevice(inventory,id)).Select(d=>(Device:d,Metric:FindMetric(d,metric))).ToArray();
        if(definitions.Select(x=>(x.Metric.Unit,x.Metric.Register is "coil" or "discrete")).Distinct().Count()!=1)
            throw new ArgumentException("Comparison requires the same units and metric kind.");
        var results=new List<Summary>();
        foreach(var (d,m) in definitions) results.Add(await Summarize(d,m,window,ct));
        // No ranking when any requested device lacks usable observations.
        return new {node=Node,metric,window,results,
            highestAverageDevices=results.All(r=>r.Average.HasValue) ?
                results.Where(r=>r.Average==results.Max(x=>x.Average)).Select(r=>r.Device).ToArray() : [],
            note="Compare averages over the same window and origin. Review each device's coverage and valid sample count; differing coverage may make the comparison misleading."};
    }
}
