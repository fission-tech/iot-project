using IoT.Data;
using Npgsql;
using System.Text.Json;

// Isolated fixture with 60 days in which Motor-01 temperature is 10 + outdoor + 0.5 x load. It was 15 °C warmer for four hours, and silent for two.
static class PeriodSqlChecks
{
    public static async Task Run()
    {
        void Check(bool ok,string reason) { if(!ok) throw new Exception(reason); }
        var schema="periods_"+Guid.NewGuid().ToString("N");
        await using var admin=new NpgsqlConnection(Environment.GetEnvironmentVariable("TELEMETRY_TEST_ADMIN") ?? throw new Exception("Set TELEMETRY_TEST_ADMIN."));
        await admin.OpenAsync();
        async Task Execute(string sql) { await using var cmd=new NpgsqlCommand(sql,admin); await cmd.ExecuteNonQueryAsync(); }
        try
        {
            await Execute($"""
                CREATE SCHEMA {schema};
                CREATE TABLE {schema}.readings(time timestamptz,node text,device text,metric text,value float8,quality text,origin text,received_at timestamptz);
                SET search_path={schema};
                {DeviceHistory.Create}
                RESET search_path;
                CREATE TABLE {schema}.metric_catalog(node text,device text,metric text,registry_id text,name text);
                INSERT INTO {schema}.metric_catalog VALUES('lab/lab-gw','Motor-01','t','t','Temperature'),('lab/lab-gw','Motor-01','l','l','Load'),
                    ('lab/lab-gw','Motor-01','r','r','Running'),('lab/lab-gw','Weather-01','o','o','OutdoorTemperature');
                CREATE TEMP TABLE slot AS SELECT t,20+5*sin(extract(epoch FROM t)/13751)+0.2*sin(i*1.7) AS outdoor,50+30*sin(extract(epoch FROM t)/11000)+0.3*cos(i*2.3) AS load,i
                    FROM generate_series('2020-01-01 00:00Z'::timestamptz,'2020-02-29 23:45Z','15 minutes') WITH ORDINALITY AS s(t,i);
                INSERT INTO {schema}.device_history_15m
                    SELECT t,'lab/lab-gw','Weather-01','o',outdoor,'good' FROM slot
                    UNION ALL SELECT t,'lab/lab-gw','Motor-01',m.id,CASE m.id WHEN 'r' THEN 1 WHEN 'l' THEN load ELSE 10+outdoor+0.5*load+0.3*sin(i)+CASE WHEN t>='2020-02-10 08:00Z' AND t<'2020-02-10 12:00Z' THEN 15 ELSE 0 END END,'good'
                        FROM slot CROSS JOIN (VALUES('t'),('l'),('r')) m(id) WHERE NOT (t>='2020-02-12 08:00Z' AND t<'2020-02-12 10:00Z');
                INSERT INTO {schema}.readings SELECT '2020-03-01 00:00Z'::timestamptz+n*interval '1 minute','lab/lab-gw','Weather-01','o',20+n%3,'good','mqtt' FROM generate_series(0,600) n;
                DROP TABLE slot;
                GRANT USAGE ON SCHEMA {schema} TO grafana_reader;
                GRANT SELECT ON ALL TABLES IN SCHEMA {schema} TO grafana_reader;
                """);
            var database=new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TELEMETRY_TEST_READER")) {SearchPath=schema,Pooling=false}.ConnectionString;
            using var registry=new HttpClient(new AnalysisSqlChecks.Registry()) {BaseAddress=new Uri("http://fixture")};
            var telemetry=new TelemetryQueries(registry,database);
            var periods=new PeriodQueries(telemetry,new SensingQueries(registry,database),database);
            var now=new DateTime(2020,3,1,10,0,0,DateTimeKind.Utc);
            async Task<JsonElement> Review(string from,string to,params string[] devices)=>JsonSerializer.SerializeToElement(await periods.Review(devices,TelemetryQueries.ParseWindow(from,to),null,now,default));
            static DateTime At(JsonElement e,string name)=>e.GetProperty(name).GetDateTime();

            var week=await Review("2020-02-09T00:00:00Z","2020-02-14T00:00:00Z","motor 1");
            var motor=week.GetProperty("devices")[0];
            Check(motor.TryGetProperty("unusual",out _) && motor.TryGetProperty("missing",out _),"Nothing found: "+week);
            var finding=motor.GetProperty("unusual").EnumerateArray().Single();
            var reading=finding.GetProperty("readings").EnumerateArray().Single();
            // The finding must match the four hours to the slot, although all other days are close to each other.
            Check(At(finding,"startedUtc")==new DateTime(2020,2,10,8,0,0) && At(finding,"endedUtc")==new DateTime(2020,2,10,12,0,0) && finding.GetProperty("hours").GetDouble()==4,"Time of the finding: "+finding);
            Check(reading.GetProperty("metric").GetString()=="Temperature" && reading.GetProperty("direction").GetString()=="higher than usual" && Math.Abs(reading.GetProperty("averageThen").GetDouble()-reading.GetProperty("usualThen").GetDouble()-15)<1,"Difference from usual: "+reading);
            var gap=motor.GetProperty("missing").EnumerateArray().Single();
            Check(At(gap,"startedUtc")==new DateTime(2020,2,12,8,0,0) && gap.GetProperty("hours").GetDouble()==2 && !week.TryGetProperty("nothingRecorded",out _),"One silent device: "+gap);
            Check(motor.GetProperty("metrics").EnumerateArray().Any(m=>m.GetProperty("metric").GetString()=="Load") && !week.TryGetProperty("incidents",out _) && week.GetProperty("notes").ToString().Contains("Incident reports could not be read"),"Values of a named device, and missing incident reports are admitted");

            var all=await Review("2020-01-20T00:00:00Z","2020-01-25T00:00:00Z");
            Check(all.GetProperty("nothingUnusual").EnumerateArray().Select(d=>d.GetString()).Contains("Motor-01") && (!all.TryGetProperty("devices",out var others) || !others.EnumerateArray().Any(d=>d.GetProperty("device").GetString()=="Motor-01")),"A quiet period: "+all);
            // A review runs over the stored history and what was captured after it. Motor-01 stayed silent there, which is an outage. The time before the first and after the last reading is not.
            var joined=await Review("2020-02-25T00:00:00Z","2020-03-01T08:00:00Z","Motor-01");
            Check(joined.GetProperty("devices")[0].GetProperty("missing")[0] is var silent && At(silent,"startedUtc")==new DateTime(2020,3,1) && joined.GetProperty("window").GetProperty("ToUtc").GetDateTime()==new DateTime(2020,3,1,8,0,0),"One history: "+joined);
            var early=await Review("2019-12-20T00:00:00Z","2020-01-10T00:00:00Z");
            Check(early.GetProperty("window").GetProperty("FromUtc").GetDateTime()==new DateTime(2020,1,1) && early.GetProperty("notes").ToString().Contains("There are no earlier readings"),"The start of the history: "+early);
            Check(!early.ToString().Contains("\"source\""),"One source needs no label");

            // A store that cannot be read is not the same as no incidents.
            var store=Path.GetTempFileName();
            try
            {
                await File.WriteAllTextAsync(store,"This is not a database, only some text that is long enough to look like one.");
                var unread=JsonSerializer.SerializeToElement(await periods.Review([],TelemetryQueries.ParseWindow("2020-01-20T00:00:00Z","2020-01-25T00:00:00Z"),store,now,default));
                Check(unread.GetProperty("notes").EnumerateArray().Any(n=>n.GetString()==PeriodQueries.Unread),"A broken incident store: "+unread);
            }
            finally { File.Delete(store); }

            async Task Refused(Func<Task> action,string expected)
            {
                try { await action(); } catch(Exception e) when(e is ArgumentException or KeyNotFoundException) { Check(e.Message.Contains(expected),e.Message); return; }
                throw new Exception("Accepted: "+expected);
            }
            await Refused(()=>Review("2020-01-01T00:00:00Z","2020-02-01T00:00:00Z","Pump-09"),"Motor-01, Weather-01");
            await Refused(()=>Review("2019-06-01T00:00:00Z","2019-06-08T00:00:00Z"),"no readings in this period");
            await Refused(()=>Review("2020-02-01T00:00:00Z","2020-02-01T00:30:00Z"),"less than an hour");
            Console.WriteLine("PASS period review SQL: time and size of a finding, a silent device, a quiet week, the border between generated and live readings, and refusals.");
        }
        finally { await Execute($"DROP SCHEMA IF EXISTS {schema} CASCADE"); }
    }
}
