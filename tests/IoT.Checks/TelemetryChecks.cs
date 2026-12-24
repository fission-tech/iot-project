using IoT.Data;
using System.Net;
using System.Text.Json;
using Npgsql;

static class TelemetryChecks
{
    public static async Task Run()
    {
        void Check(bool ok,string reason) { if(!ok)throw new Exception(reason); }
        void Invalid(Action action) { try { action(); } catch(ArgumentException) { return; } throw new Exception("Invalid input accepted"); }
        var start=new DateTime(2020,1,1,0,0,0,DateTimeKind.Utc);
        var end=start.AddSeconds(60);
        var w=TelemetryQueries.ParseWindow("2020-01-01T05:00:00+05:00","2020-01-01T05:01:00+05:00","seed");
        Check(w.FromUtc==start&&w.ToUtc==end,"Timezone offsets normalize to UTC");
        Invalid(()=>TelemetryQueries.ParseWindow("2020-01-01T00:00:00","2020-01-01T00:01:00Z","seed"));
        Invalid(()=>TelemetryQueries.ParseWindow("2020-01-01T00:01:00Z","2020-01-01T00:00:00Z","seed"));
        Invalid(()=>TelemetryQueries.ParseWindow("2020-01-01T00:00:00Z","2020-03-01T00:00:00Z","seed"));
        Invalid(()=>TelemetryQueries.ParseWindow(null,DateTime.UtcNow.AddDays(1).ToString("O"),"mqtt"));
        Invalid(()=>TelemetryQueries.ParseWindow(null,null,"all"));
        Invalid(()=>TelemetryQueries.ParseWindow("2020-01-01T00:00:00Z","2021-01-02T00:00:00Z","history"));
        var year=TelemetryQueries.ParseWindow("2020-01-01T00:00:00Z","2021-01-01T00:00:00Z","history");
        var connection=Environment.GetEnvironmentVariable("TELEMETRY_TEST_ADMIN") ?? throw new Exception("Set TELEMETRY_TEST_ADMIN for isolated SQL fixtures.");
        var reader=Environment.GetEnvironmentVariable("TELEMETRY_TEST_READER") ?? throw new Exception("Set TELEMETRY_TEST_READER.");
        var schema="m2_"+Guid.NewGuid().ToString("N");
        await using var admin=new NpgsqlConnection(connection);
        await admin.OpenAsync();
        async Task Execute(string sql) { await using var cmd=new NpgsqlCommand(sql,admin);await cmd.ExecuteNonQueryAsync(); }
        using var registry=new HttpClient(new Registry()) {BaseAddress=new Uri("http://fixture")};
        try
        {
            await Execute($"""
                CREATE SCHEMA {schema};
                CREATE TABLE {schema}.readings(time timestamptz,node text,device text,metric text,value float8,quality text,origin text,received_at timestamptz);
                CREATE TABLE {schema}.metric_catalog(node text,device text,metric text,registry_id text,name text);
                INSERT INTO {schema}.metric_catalog VALUES
                ('lab/lab-gw','Pump-01','old-key','p1','OldTemperature'),
                ('lab/lab-gw','Pump-02','p2-key','p2','Temperature'),
                ('lab/lab-gw','NoData','none-key','none','Temperature'),
                ('other/gateway','Pump-01','old-key','p1','Temperature');
                INSERT INTO {schema}.readings VALUES
                ('2020-01-01 00:00:00Z','lab/lab-gw','Pump-01','old-key',10,'good','seed',now()),
                ('2020-01-01 00:00:01Z','lab/lab-gw','Pump-01','old-key',30,'good','seed',now()),
                ('2020-01-01 00:00:10Z','lab/lab-gw','Pump-01','old-key',null,'bad','seed',now()),
                ('2020-01-01 00:00:30Z','lab/lab-gw','Pump-01','old-key',50,'good','seed',now()),
                ('2020-01-01 00:00:40Z','lab/lab-gw','Pump-01','old-key','Infinity','good','seed',now()),
                ('2020-01-01 00:00:50Z','lab/lab-gw','Pump-01','old-key',70,'good','seed',now()),
                ('2020-01-01 00:01:00Z','lab/lab-gw','Pump-01','old-key',999,'good','seed',now()),
                ('2020-01-01 00:00:00Z','lab/lab-gw','Pump-01','old-key',999,'good','mqtt',now()),
                ('2020-01-01 00:00:00Z','other/gateway','Pump-01','old-key',888,'good','seed',now()),
                ('2020-01-01 00:00:00Z','lab/lab-gw','NoData','none-key',77,'good','mqtt',now()),
                ('2020-01-01 00:00:00Z','lab/lab-gw','Pump-02','p2-key',20,'good','seed',now()),
                (now()-interval '1 second','lab/lab-gw','Pump-02','p2-key','NaN','good','mqtt',now()),
                (now()-interval '1 second','lab/lab-gw','Pump-01','old-key',42,'good','mqtt',now());
                GRANT USAGE ON SCHEMA {schema} TO grafana_reader;
                GRANT SELECT ON ALL TABLES IN SCHEMA {schema} TO grafana_reader;
                """);
            var builder=new NpgsqlConnectionStringBuilder(reader) {SearchPath=schema,Pooling=false};
            var data=new TelemetryQueries(registry,builder.ConnectionString);
            var inventory=await data.Inventory(default);
            Check(inventory.Length==4&&inventory.Single(d=>d.Id=="Pump-01").EquipmentType=="pump"&&
                inventory.Single(d=>d.Id=="NoData").EquipmentType is null,"Registry inventory and known equipment types");
            var latest=await data.Latest(null,null,default);
            Check(latest.Length==4 && latest.Single(r=>r.Device=="Mismatch").Time is null,"Missing devices retained");
            Check(latest.Single(r=>r.Device=="NoData") is {Value:77,Stale:true},"Old last-known readings retained and stale");
            Check(latest.Single(r=>r.Device=="Pump-02") is {Value:null,Quality:"invalid"},"Latest non-finite value handled");
            Check(latest.Single(r=>r.Device=="Pump-01").Value==42,"Latest origin and registry ID mapping");
            var status=JsonSerializer.Serialize(await data.Status(default));
            Check(status.Contains("\"pollingState\":\"unavailable\"")&&!status.Contains("\"pollingState\":\"polling\""),"Empty polling snapshot is unavailable");
            var history=await data.History("Pump-01","Temperature",w,2,default);
            Check(history.Truncated&&history.Observations.Length==2&&history.Observations[0].Time==start,"Bounded half-open history");
            var all=await data.History("Pump-01","p1",w,500,default);
            Check(all.Observations.Length==6&&all.Observations[4] is {Value:null,Quality:"invalid"},"Non-finite values marked invalid");
            var summary=await data.Summarize("Pump-01","temperature",w,default);
            Check(summary.Samples==6&&summary.ValidSamples==4&&summary.InvalidSamples==2,"Quality and source filtering");
            Check(summary.Average==40&&summary.Minimum==10&&summary.Maximum==70&&summary.Change==60,"Full-window arithmetic");
            Check(summary.FirstTime==start&&summary.LastTime==start.AddSeconds(50),"First/last valid times");
            Check(summary.ExpectedSlots==6&&summary.OccupiedSlots==5&&summary.EstimatedMissingSlots==1,"Duplicates do not hide gaps");
            var compare=JsonSerializer.Serialize(await data.Compare(["Pump-01","Pump-02"],"Temperature",w,default));
            Check(compare.Contains("\"highestAverageDevices\":[\"Pump-01\"]"),"Same-window comparison");
            var empty=await data.Summarize("NoData","Temperature",w,default);
            Check(empty.Samples==0&&empty.Average is null&&empty.Change is null&&empty.CoveragePercent==0,"No data is not zero");
            compare=JsonSerializer.Serialize(await data.Compare(["Pump-01","NoData"],"Temperature",w,default));
            Check(compare.Contains("\"highestAverageDevices\":[]"),"No ranking with missing data");
            async Task Rejected(Func<Task> action,Type exception)
            {
                try { await action(); } catch(Exception e) when(e.GetType()==exception) { return; }
                throw new Exception("Invalid query accepted");
            }
            await Rejected(async()=>await data.Compare(["Pump-01","Mismatch"],"Temperature",w,default),typeof(ArgumentException));
            await Rejected(async()=>await data.Compare(["Pump-01","Pump-01"],"Temperature",w,default),typeof(ArgumentException));
            await Rejected(async()=>await data.Summarize("Unknown","Temperature",w,default),typeof(KeyNotFoundException));
            await Rejected(async()=>await data.Summarize("Pump-01","Missing",w,default),typeof(KeyNotFoundException));
            await Rejected(async()=>await data.History("Pump-01","Temperature",w,501,default),typeof(ArgumentException));
            await Rejected(async()=>await data.Latest(null,"Temperature",default),typeof(ArgumentException));
            try { await data.Summarize("Pump-01","Temperature",year,default); throw new Exception("Missing generated history accepted"); }
            catch(ArgumentException e) { Check(e.Message.Contains("Seed-LabHistory"),"Missing generated history explains how to create it"); }
            await Execute($"""
                CREATE TABLE {schema}.simulated_history(time timestamptz,node text,device text,metric text,value float8,quality text,received_at timestamptz);
                INSERT INTO {schema}.simulated_history VALUES
                ('2020-01-01 00:15:00Z','lab/lab-gw','Pump-01','old-key',4,'good',now()),
                ('2020-01-01 00:30:00Z','lab/lab-gw','Pump-01','old-key',8,'good',now()),
                ('2020-01-01 01:00:00Z','lab/lab-gw','Pump-01','old-key',99,'good',now()),
                ('2020-01-01 00:15:00Z','other/gateway','Pump-01','old-key',888,'good',now());
                GRANT SELECT ON {schema}.simulated_history TO grafana_reader;
                """);
            var generated=await data.Summarize("Pump-01","Temperature",TelemetryQueries.ParseWindow("2020-01-01T00:00:00Z","2020-01-01T01:00:00Z","history"),default);
            Check(generated is {Samples:2,Average:6,ExpectedSlots:4,OccupiedSlots:2,CoveragePercent:50},"Generated history uses its own table and 15-minute slots");
            Check((await data.Summarize("Pump-01","Temperature",w,default)).Average==40,"Generated history stays out of other sources");
            Check(await data.SeedWindow("Pump-01","Temperature",default,"history") is {Origin:"history"} available &&
                available.FromUtc==new DateTime(2020,1,1,0,15,0,DateTimeKind.Utc),"Generated history range");
            await using var readDb=new NpgsqlConnection(builder.ConnectionString);
            await readDb.OpenAsync();
            try { await using var write=new NpgsqlCommand("DELETE FROM readings",readDb);await write.ExecuteNonQueryAsync();throw new Exception("Reader can write"); }
            catch(PostgresException e) when(e.SqlState=="42501") {}
            var unavailable=new TelemetryQueries(registry,"Host=127.0.0.1;Port=1;Database=absent;Timeout=1");
            Check((await unavailable.Inventory(default)).Length==4,"Inventory independent of database availability");
            Console.WriteLine("PASS UTC windows, full SQL aggregates, quality/null/non-finite data, gaps, truncation, renames, gateway/source isolation, comparisons, missing data, generated history, validation and SELECT-only access.");
        }
        finally { await Execute($"DROP SCHEMA IF EXISTS {schema} CASCADE"); }
    }
    sealed class Registry : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var devices=new[]{"Pump-01","Pump-02","NoData","Mismatch"}.Select((id,i)=>new {
                id,description=id,enabled=true,pollIntervalSeconds=10,
                metrics=new[]{new {id=new[]{"p1","p2","none","mismatch"}[i],name="Temperature",unit=i==3?"bar":"°C",register="holding",type="int16"}}
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(
                request.RequestUri!.AbsolutePath=="/devices"?JsonSerializer.Serialize(devices):"{\"gatewayId\":\"lab-gw\",\"devices\":[]}")});
        }
    }
}
