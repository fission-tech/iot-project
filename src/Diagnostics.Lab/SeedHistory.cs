using System.Text.Json;
using Npgsql;

namespace Diagnostics.Lab;

static class SeedHistory
{
    public static async Task Run(IConfiguration config,LabStore incidents)
    {
        using var http=new HttpClient { BaseAddress=new Uri("http://127.0.0.1:15300"),Timeout=TimeSpan.FromSeconds(5) };
        var registry=await http.GetFromJsonAsync<RegistryDevice[]>("/devices") ?? [];
        var keys=registry.SelectMany(d=>d.Metrics.Select(m=>(d.Id,Metric:m))).ToDictionary(x=>(x.Id,x.Metric.Name),x=>x.Metric.Id);
        foreach(var d in LabFleet.Devices)
            foreach(var m in d.Metrics)
                if(!keys.ContainsKey((d.Id,m.Name))) throw new InvalidOperationException("Start the lab fleet and registry before seeding.");
        await using var db=new NpgsqlConnection(config["Lab:SeedDatabase"] ?? throw new InvalidOperationException("Lab:SeedDatabase is required."));
        await db.OpenAsync();
        await using var tx=await db.BeginTransactionAsync();
        async Task<object?> Sql(string sql,params object[] values)
        {
            await using var cmd=new NpgsqlCommand(sql,db,tx);
            for(int i=0;i<values.Length;i++) cmd.Parameters.AddWithValue(values[i]);
            return await cmd.ExecuteScalarAsync();
        }
        // Evaluation labels are deliberately outside public tables and reader permissions.
        await Sql("""
            CREATE SCHEMA IF NOT EXISTS simulation_private;
            REVOKE ALL ON SCHEMA simulation_private FROM PUBLIC;
            CREATE TABLE IF NOT EXISTS simulation_private.seed_runs
                (id text PRIMARY KEY, started timestamptz NOT NULL, registry text NOT NULL);
            CREATE TABLE IF NOT EXISTS simulation_private.truth
                (run text, device text, step int, settings jsonb, PRIMARY KEY(run,device,step));
            """);
        // This small dataset predates the weather station and keeps its original four devices.
        var devices=LabFleet.Devices.Where(d=>d.Id!="Weather-01").ToArray();
        var identity=JsonSerializer.Serialize(keys.Where(x=>devices.Any(d=>d.Id==x.Key.Id)).OrderBy(x=>x.Key.Id).ThenBy(x=>x.Key.Name).Select(x=>new {device=x.Key.Id,metric=x.Key.Name,id=x.Value}));
        await Sql("""
            INSERT INTO simulation_private.seed_runs VALUES('fleet-v1',date_trunc('hour',now())-interval '2 hours',$1) ON CONFLICT DO NOTHING
            """,identity);
        if((string)(await Sql("SELECT registry FROM simulation_private.seed_runs WHERE id='fleet-v1'"))! != identity)
            throw new InvalidOperationException("Seed registry identities changed. Keep the original lab registry to repeat this dataset.");
        var start=(DateTime)(await Sql("SELECT started FROM simulation_private.seed_runs WHERE id='fleet-v1'"))!;
        var models=devices.Select(d=>new LabFleet.Model(d)).ToArray();
        int count=0;
        for(int step=0;step<60;step++)
        {
            foreach(var m in models)
            {
                string scenario=step is >=25 and <35 ?
                    (m.Device.UnitId<=2 ? "restriction" : "frozen-sensor") :
                    step is >=35 and <40 && m.Device.UnitId==1 ? "offline" : "normal";
                m.Control=new(step is >=15 and <25 ? 71 : 50,true,scenario,70,42);
                var values=m.Advance();
                await Sql("""
                    INSERT INTO simulation_private.truth VALUES('fleet-v1',$1,$2,$3::jsonb) ON CONFLICT DO NOTHING
                    """,m.Device.Id,step,JsonSerializer.Serialize(m.Control));
                if(scenario=="offline") continue;
                for(int i=0;i<values.Length;i++)
                {
                    await Sql("""
                        INSERT INTO readings(time,node,device,metric,value,quality,historical,origin,received_at)
                        VALUES($1,'lab/lab-gw',$2,$3,$4,'good',true,'seed',now()) ON CONFLICT DO NOTHING
                        """, start.AddSeconds(step*LabFleet.Interval),m.Device.Id,keys[(m.Device.Id,m.Device.Metrics[i].Name)],values[i]);
                    count++;
                }
            }
        }
        await tx.CommitAsync();
        Console.WriteLine($"Seed fleet-v1 complete. {count} observations over 60 snapshots per device (missing Pump-01 during five offline snapshots). Repeating adds no duplicates.");
        await YearHistory.Seed(db,LabFleet.Devices.SelectMany(d=>d.Metrics.Select(m=>(d.Id,m.Name))).ToDictionary(k=>k,k=>keys[k]),incidents);
    }
    record RegistryDevice(string Id,Metric[] Metrics);
    record Metric(string Id,string Name);
}
