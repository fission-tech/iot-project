using Diagnostics.Lab;
using IoT.Data;
using Npgsql;
using static Expect;

// Fills a history in a database of its own, which is removed afterwards. Run by scripts/Test-Telemetry.ps1.
static class HistoryChecks
{
    public static async Task Run()
    {
        var admin=new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TELEMETRY_TEST_ADMIN") ?? throw new Exception("Set TELEMETRY_TEST_ADMIN.")) {Pooling=false};
        var reader=new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TELEMETRY_TEST_READER") ?? throw new Exception("Set TELEMETRY_TEST_READER.")) {Pooling=false};
        var name="history_check_"+Guid.NewGuid().ToString("N");
        var folder=Directory.CreateTempSubdirectory("history-check");
        await using var server=new NpgsqlConnection(admin.ConnectionString);
        await server.OpenAsync();
        await using(var create=new NpgsqlCommand($"CREATE DATABASE {name}",server)) await create.ExecuteNonQueryAsync();
        try
        {
            admin.Database=reader.Database=name;
            await using var db=new NpgsqlConnection(admin.ConnectionString);
            await db.OpenAsync();
            async Task<object?> Sql(string sql) { await using var cmd=new NpgsqlCommand(sql,db) {CommandTimeout=60}; return await cmd.ExecuteScalarAsync(); }
            await Sql("CREATE TABLE readings(time timestamptz,node text,device text,metric text,value float8,quality text,historical boolean,origin text,received_at timestamptz); GRANT USAGE ON SCHEMA public TO grafana_reader");
            var ids=LabFleet.Devices.SelectMany(d=>d.Metrics.Select(m=>(d.Id,m.Name))).ToDictionary(k=>k,k=>k.Id+"/"+k.Name);
            // A gateway that ran from one time to another, without the silent device.
            async Task Capture(string from,string to,double value,string? silent=null)
            {
                foreach(var (key,id) in ids.Where(x=>x.Key.Item1!=silent))
                    await Sql($"INSERT INTO readings SELECT t,'lab/lab-gw','{key.Item1}','{id}',{value}+extract(minute FROM t)/100,'good',false,'mqtt',t FROM generate_series('{from}'::timestamptz+interval '1 minute','{to}','1 minute') t");
            }
            var store=new LabStore(Path.Combine(folder.FullName,"incidents.db"));
            store.InitializeIncidents();
            Task<HistoryFill.Result> Fill(NpgsqlConnection connection,string now)=>HistoryFill.Fill(connection,ids,store,DateTime.Parse(now,null,System.Globalization.DateTimeStyles.AdjustToUniversal));
            async Task<string> Shape(string where="true")=>(string)(await Sql($"SELECT count(*)||' '||coalesce(md5(string_agg(time::text||device||metric||value::text||captured::text,',' ORDER BY time,device,metric)),'') FROM device_history_15m WHERE {where}"))!;

            await Capture("2026-03-05 06:00Z","2026-03-05 07:00Z",100000);
            await Capture("2026-03-05 07:00Z","2026-03-05 08:00Z",100000,"Pump-02");
            var first=await Fill(db,"2026-03-10T10:07:00Z");
            int quarters=365*96+40;
            That(first is {Captured:8,Incidents:8} && first.Start==new DateTime(2025,3,10) && first.Missing==quarters && first.Generated==quarters-8,"First start: "+first);
            const string holes="SELECT count(*) FROM generate_series('2025-03-10 00:15Z'::timestamptz,(SELECT max(time) FROM device_history_15m),'15 minutes') t WHERE NOT EXISTS (SELECT FROM device_history_15m h WHERE h.time=t)";
            That(await Sql(holes) is 0L && await Sql("SELECT max(time) FROM device_history_15m") is DateTime {Hour:10,Minute:0},"No quarter of an hour is missing");
            That(await Sql("SELECT count(*) FROM device_history_15m WHERE captured<>(value>=100000)") is 0L && await Sql("SELECT value FROM device_history_15m WHERE device='Motor-01' AND metric='Motor-01/RPM' AND time='2026-03-05 06:15Z'") is 100000.15,"Captured readings are used where they exist");
            That(await Sql("SELECT count(DISTINCT time) FROM device_history_15m WHERE device='Pump-02' AND time>'2026-03-05 07:00Z' AND time<='2026-03-05 08:00Z'") is 0L,"A device that was silent while others reported stays missing");
            var before=await Shape();
            // Two starts at once, two days later. The lab ran in between, and one reading arrived late for a time that is filled already.
            await Capture("2026-03-11 09:20Z","2026-03-11 12:00Z",100000);
            await Capture("2026-03-07 09:00Z","2026-03-07 09:15Z",100000);
            await using var other=new NpgsqlConnection(admin.ConnectionString);
            await other.OpenAsync();
            // A running assistant keeps reading meanwhile.
            using var filled=new CancellationTokenSource();
            int reads=0;
            async Task Read()
            {
                await using var connection=new NpgsqlConnection(reader.ConnectionString);
                await connection.OpenAsync();
                while(!filled.IsCancellationRequested)
                {
                    await using var cmd=new NpgsqlCommand("SELECT avg(value) FROM device_history WHERE device='Pump-01' AND time>'2026-02-01'",connection) {CommandTimeout=5};
                    await cmd.ExecuteScalarAsync();
                    Interlocked.Increment(ref reads);
                }
            }
            var readers=Enumerable.Range(0,4).Select(_=>Read()).ToArray();
            var both=await Task.WhenAll(Fill(db,"2026-03-12T10:07:00Z"),Fill(other,"2026-03-12T10:07:00Z"));
            filled.Cancel();
            await Task.WhenAll(readers);
            That(reads>20,"Readers were held up by the filling: "+reads);
            That(both.Sum(r=>r.Missing)==192 && both.Sum(r=>r.Captured)==11 && both.Sum(r=>r.Incidents)==0,"Two starts at once: "+string.Join(" ",(object[])both));
            That(await Shape("time<='2026-03-10 10:00Z'")==before && await Sql(holes) is 0L,"Stored readings never change");
            var generated=YearHistory.Generate(first.Start,new(2026,3,12,10,0,0,DateTimeKind.Utc)).Last(s=>s.Device=="Pump-01");
            That(await Sql("SELECT value FROM device_history_15m WHERE metric='Pump-01/Temperature' ORDER BY time DESC LIMIT 1") is double end && end==generated.Values![0],"A later start continues the same equipment");
            var after=await Shape();
            That(await Fill(db,"2026-03-12T10:07:00Z") is {Missing:0,Incidents:0} && await Shape()==after,"Nothing to do");

            // The assistant's login reads the history and nothing about injected faults. It cannot change anything.
            reader.SearchPath="public";
            await using var assistant=new NpgsqlConnection(reader.ConnectionString);
            await assistant.OpenAsync();
            async Task<string?> Try(string sql) { try { await using var cmd=new NpgsqlCommand(sql,assistant); return (await cmd.ExecuteScalarAsync())?.ToString(); } catch(PostgresException e) { return e.SqlState; } }
            That(await Try("SELECT count(*)>0 FROM device_history")=="True" && await Try("SELECT count(*) FROM simulation_private.faults")=="42501" && await Try("DELETE FROM device_history_15m")=="42501" && await Try("DELETE FROM device_history") is "42501" or "55000","Read-only access");
            Console.WriteLine($"PASS history: {first.Missing} quarters of an hour filled without a hole, captured readings first, repeated and simultaneous starts with {reads} reads meanwhile, unchanged stored readings and read-only access.");
        }
        finally
        {
            await using var drop=new NpgsqlCommand($"DROP DATABASE {name} WITH (FORCE)",server);
            await drop.ExecuteNonQueryAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
