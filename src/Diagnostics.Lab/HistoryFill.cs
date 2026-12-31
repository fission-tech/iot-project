using System.Diagnostics;
using System.Text.Json;
using IoT.Data;
using Npgsql;
using NpgsqlTypes;

namespace Diagnostics.Lab;

// Fills every hole in the history before the assistant opens. Captured readings come first, the equipment model supplies the rest.
// It only adds rows, so repeating it changes nothing that was stored before.
static class HistoryFill
{
    const string Run="year-v1";
    static readonly TimeSpan Slot=TimeSpan.FromSeconds(TelemetryQueries.HistoryIntervalSeconds);
    public record Result(DateTime Start,int Missing,int Captured,int Generated,int Incidents);
    static readonly (string Id,string Name)[] Modelled=LabFleet.Devices.SelectMany(d=>d.Metrics.Select(m=>(d.Id,m.Name))).ToArray();
    record RegistryDevice(string Id,RegistryMetric[] Metrics);
    record RegistryMetric(string Id,string Name);

    public static async Task FromConfig(IConfiguration config,LabStore incidents)
    {
        using var http=new HttpClient { BaseAddress=new Uri("http://127.0.0.1:15300"),Timeout=TimeSpan.FromSeconds(5) };
        await using var db=new NpgsqlConnection(config["Lab:HistoryOwner"] ?? throw new InvalidOperationException("Lab:HistoryOwner is required."));
        await db.OpenAsync();
        Dictionary<(string,string),string> ids=[];
        // On the first start the simulator registers its devices and the Historian creates its table a few seconds later.
        for(int attempt=1;;attempt++)
        {
            try
            {
                var registry=await http.GetFromJsonAsync<RegistryDevice[]>("/devices") ?? [];
                ids=registry.SelectMany(d=>d.Metrics.Select(m=>(d.Id,Metric:m))).ToDictionary(x=>(x.Id,x.Metric.Name),x=>x.Metric.Id);
            }
            catch(Exception e) when(e is HttpRequestException or TaskCanceledException) { ids=[]; }
            await using var table=new NpgsqlCommand("SELECT count(*)=2 FROM information_schema.columns WHERE table_schema='public' AND table_name='readings' AND column_name IN ('origin','received_at')",db);
            if(Modelled.All(ids.ContainsKey) && await table.ExecuteScalarAsync() is true) break;
            if(attempt==30) throw new InvalidOperationException("The lab registry or the Historian did not become ready within a minute. Check that the lab containers are running.");
            await Task.Delay(2000);
        }
        var clock=Stopwatch.StartNew();
        var done=await Fill(db,ids,incidents,DateTime.UtcNow);
        Console.WriteLine($"History is complete from {done.Start:yyyy-MM-dd} until now. Added {done.Captured} captured and {done.Generated} generated quarters of an hour, and {done.Incidents} past incidents, in {clock.Elapsed.TotalSeconds:0.0} s.");
    }

    public static async Task<Result> Fill(NpgsqlConnection db,IReadOnlyDictionary<(string Device,string Metric),string> metricIds,LabStore incidents,DateTime now)
    {
        async Task<object?> Alone(string sql) { await using var cmd=new NpgsqlCommand(sql,db) {CommandTimeout=120}; return await cmd.ExecuteScalarAsync(); }
        // A second start waits here, and then finds nothing missing.
        await Alone("SELECT pg_advisory_lock(hashtext('device_history'))");
        try
        {
            // On its own and only when needed, so that a running assistant can keep reading while the readings are added.
            if(await Alone(DeviceHistory.Current) is not true) await Alone(DeviceHistory.Create);
            return await Add(db,metricIds,incidents,now);
        }
        // A lost connection has released the lock already.
        finally { if(db.State==System.Data.ConnectionState.Open) await Alone("SELECT pg_advisory_unlock(hashtext('device_history'))"); }
    }

    static async Task<Result> Add(NpgsqlConnection db,IReadOnlyDictionary<(string Device,string Metric),string> metricIds,LabStore incidents,DateTime now)
    {
        await using var tx=await db.BeginTransactionAsync();
        async Task<object?> Sql(string sql,params object[] values)
        {
            await using var cmd=new NpgsqlCommand(sql,db,tx) {CommandTimeout=120};
            foreach(var value in values) cmd.Parameters.AddWithValue(value);
            return await cmd.ExecuteScalarAsync();
        }
        // The injected faults are deliberately outside public tables and reader permissions.
        await Sql("""
            CREATE SCHEMA IF NOT EXISTS simulation_private;
            REVOKE ALL ON SCHEMA simulation_private FROM PUBLIC;
            CREATE TABLE IF NOT EXISTS simulation_private.seed_runs(id text PRIMARY KEY, started timestamptz NOT NULL, registry text NOT NULL);
            CREATE TABLE IF NOT EXISTS simulation_private.faults(
                run text, device text, scenario text, started timestamptz, ended timestamptz, severity double precision,
                gradual boolean, cause text, reported boolean, PRIMARY KEY(run,device,started));
            """);
        var identity=JsonSerializer.Serialize(Modelled.OrderBy(k=>k.Id).ThenBy(k=>k.Name).Select(k=>new {device=k.Id,metric=k.Name,id=metricIds[k]}));
        await Sql("INSERT INTO simulation_private.seed_runs VALUES($1,date_trunc('day',$2,'UTC')-interval '1 year',$3) ON CONFLICT DO NOTHING",Run,now,identity);
        if((string)(await Sql("SELECT registry FROM simulation_private.seed_runs WHERE id=$1",Run))! != identity)
            throw new InvalidOperationException("Registry identities changed since the history was created. Keep the original lab registry to extend it.");
        var start=(DateTime)(await Sql("SELECT started FROM simulation_private.seed_runs WHERE id=$1",Run))!;
        var faults=YearHistory.Faults(start);
        foreach(var f in faults)
            await Sql("INSERT INTO simulation_private.faults VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9) ON CONFLICT DO NOTHING",
                Run,f.Device,f.Scenario,f.Start,f.End,f.Severity,f.Gradual,f.Cause,f.Report is not null);

        // A quarter of an hour is missing when no device at all has a reading. One silent device is an outage and stays visible.
        // The Historian stores a reading within seconds, so the last half minute waits for the next start.
        const string missing="SELECT count(*) FROM missing";
        await Sql($"""
            CREATE TEMP TABLE missing ON COMMIT DROP AS SELECT time FROM generate_series($1::timestamptz+interval '15 minutes',$2::timestamptz,interval '15 minutes') time
            WHERE NOT EXISTS (SELECT FROM {DeviceHistory.Stored} h WHERE h.time=time.time AND h.node=$3)
            """,start,now-TimeSpan.FromSeconds(30),TelemetryQueries.Node);
        int total=(int)(long)(await Sql(missing))!;
        await Sql($"""
            INSERT INTO {DeviceHistory.Stored}(time,node,device,metric,value,quality,received_at,captured)
            SELECT DISTINCT ON (device,metric,slot) slot,node,device,metric,value,quality,coalesce(received_at,taken),true
            FROM (SELECT {DeviceHistory.Slot} AS slot,time AS taken,node,device,metric,value,quality,received_at FROM readings
                WHERE node=$1 AND origin='mqtt' AND time>(SELECT min(time) FROM missing)-interval '15 minutes' AND time<=(SELECT max(time) FROM missing)) r
            WHERE slot IN (SELECT time FROM missing)
            ORDER BY device,metric,slot,{DeviceHistory.Usable} DESC,taken DESC
            """,TelemetryQueries.Node);
        await Sql($"DELETE FROM missing m WHERE EXISTS (SELECT FROM {DeviceHistory.Stored} h WHERE h.time=m.time AND h.node=$1)",TelemetryQueries.Node);
        var holes=((DateTime[])(await Sql("SELECT coalesce(array_agg(time),'{}') FROM missing"))!).ToHashSet();

        var evidence=faults.Where(f=>f.Report is not null).ToDictionary(f=>f,_=>new List<TelemetryQueries.DeviceObservation>());
        // The model has to run from the start to give the same readings every time.
        var last=holes.Append(faults.Max(f=>f.End)+Slot).Max();
        await using(var copy=await db.BeginBinaryImportAsync($"COPY {DeviceHistory.Stored}(time,node,device,metric,value) FROM STDIN (FORMAT BINARY)"))
        {
            foreach(var snapshot in YearHistory.Generate(start,last<now ? last : now))
            {
                if(snapshot.Values is null) continue;
                var metrics=LabFleet.Devices.Single(d=>d.Id==snapshot.Device).Metrics;
                foreach(var (fault,samples) in evidence)
                    if(YearHistory.IncidentDevice(fault)==snapshot.Device && samples.Count<3 && snapshot.Time>=YearHistory.Detected(fault))
                        samples.Add(new(snapshot.Time,metrics.Zip(snapshot.Values).Where(x=>YearHistory.Signals(fault).ContainsKey(x.First.Name))
                            .ToDictionary(x=>x.First.Name,x=>(double?)x.Second)));
                if(!holes.Contains(snapshot.Time)) continue;
                for(int i=0;i<metrics.Length;i++)
                {
                    await copy.StartRowAsync();
                    await copy.WriteAsync(snapshot.Time,NpgsqlDbType.TimestampTz);
                    await copy.WriteAsync(TelemetryQueries.Node,NpgsqlDbType.Text);
                    await copy.WriteAsync(snapshot.Device,NpgsqlDbType.Text);
                    await copy.WriteAsync(metricIds[(snapshot.Device,metrics[i].Name)],NpgsqlDbType.Text);
                    await copy.WriteAsync(snapshot.Values[i],NpgsqlDbType.Double);
                }
            }
            await copy.CompleteAsync();
        }
        if(total>0) await Sql($"ANALYZE {DeviceHistory.Stored}");
        await tx.CommitAsync();
        var added=evidence.Count(x=>x.Key.End<now && incidents.AddPastIncident(YearHistory.IncidentDevice(x.Key),x.Key.Report!,YearHistory.Detected(x.Key),x.Key.End,
            new(x.Key.Scenario=="offline" ? [] : x.Value.ToArray(),[],YearHistory.Detected(x.Key),Signals:YearHistory.Signals(x.Key))));
        return new(start,total,total-holes.Count,holes.Count,added);
    }
}
