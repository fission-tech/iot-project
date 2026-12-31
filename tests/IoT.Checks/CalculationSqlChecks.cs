using IoT.Data;
using Npgsql;
using System.Diagnostics;
using System.Text.Json;

// Queries as the model writes them, against readings with results worked out by hand, and everything such a query must not reach.
static class CalculationSqlChecks
{
    public static async Task Run()
    {
        void Check(bool ok,string reason) { if(!ok) throw new Exception(reason); }
        var schema="calculation_"+Guid.NewGuid().ToString("N");
        await using var admin=new NpgsqlConnection(Environment.GetEnvironmentVariable("TELEMETRY_TEST_ADMIN") ?? throw new Exception("Set TELEMETRY_TEST_ADMIN."));
        await admin.OpenAsync();
        async Task<object?> Execute(string sql) { await using var cmd=new NpgsqlCommand(sql,admin); return await cmd.ExecuteScalarAsync(); }
        // Local midnight, so that days and hours are checked in the user's timezone.
        var day=new DateTime(2020,1,1,0,0,0,DateTimeKind.Local).ToUniversalTime();
        string At(double minutes)=>day.AddMinutes(minutes).ToString("yyyy-MM-ddTHH:mm:ssZ");
        var rows=new List<string>();
        void Add(string table,double minutes,string device,string metric,string value,string quality="good",string node="lab/lab-gw",string origin="mqtt")=>
            rows.Add($"INSERT INTO {schema}.{table} VALUES('{At(minutes)}','{node}','{device}','{metric}',{value},'{quality}'{(table=="readings" ? $",'{origin}'" : "")});");
        // Two hours a day on two days. Temperatures 10 to 80, then 20 to 90. Load is 0 in the first and 100 in the second hour.
        for(int d=0;d<2;d++)
            for(int i=0;i<8;i++)
            {
                Add("simulated_history",d*1440+i*15,"Motor-01","t",(10*(i+1+d)).ToString());
                Add("simulated_history",d*1440+i*15,"Motor-01","l",i<4 ? "0" : "100");
                Add("simulated_history",d*1440+i*15,"Weather-01","o",d.ToString());
            }
        // None of these may count.
        Add("simulated_history",121,"Motor-01","t","888",node:"other/gateway");
        Add("simulated_history",122,"Motor-01","t","777","bad");
        Add("simulated_history",123,"Motor-01","t","'NaN'");
        for(int i=0;i<6;i++) Add("readings",i/6.0,"Motor-01","t",i<3 ? "40" : "50");
        Add("readings",0.99,"Motor-01","t","999",origin:"seed");
        // Live readings begin an hour before the generated ones.
        Add("readings",-60,"Motor-01","t","30");
        try
        {
            await Execute($"""
                CREATE SCHEMA {schema};
                CREATE TABLE {schema}.simulated_history(time timestamptz,node text,device text,metric text,value float8,quality text);
                CREATE TABLE {schema}.readings(time timestamptz,node text,device text,metric text,value float8,quality text,origin text);
                CREATE TABLE {schema}.metric_catalog(node text,device text,metric text,registry_id text,name text);
                CREATE TABLE {schema}.device_events(time timestamptz,device text,metric text);
                INSERT INTO {schema}.device_events VALUES(now(),'Motor-01','secret');
                INSERT INTO {schema}.metric_catalog VALUES('lab/lab-gw','Motor-01','t','t','Temperature'),('lab/lab-gw','Motor-01','l','l','Load'),
                    ('lab/lab-gw','Motor-01','r','r','Running'),('lab/lab-gw','Weather-01','o','o','OutdoorTemperature'),('other/gateway','Motor-01','t','t','Temperature');
                {string.Join('\n',rows)}
                GRANT USAGE ON SCHEMA {schema} TO grafana_reader;
                GRANT SELECT ON ALL TABLES IN SCHEMA {schema} TO grafana_reader;
                """);
            var database=new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TELEMETRY_TEST_READER")) {SearchPath=schema,Pooling=false}.ConnectionString;
            using var registry=new HttpClient(new AnalysisSqlChecks.Registry()) {BaseAddress=new Uri("http://fixture")};
            var telemetry=new TelemetryQueries(registry,database);
            var calculations=new CalculationQueries(telemetry,database);
            var two=TelemetryQueries.ParseWindow(At(0),At(2880),"history");
            var first=TelemetryQueries.ParseWindow(At(0),At(1440),"history");
            var live=TelemetryQueries.ParseWindow(At(0),At(1),"mqtt");
            string[] motor=["motor 1"],t=["temperature"],both=["temperature","Load"];
            async Task<JsonElement> Read(string sql,TelemetryQueries.Window? window=null,string[]? devices=null,string[]? metrics=null)=>JsonSerializer.SerializeToElement(await calculations.Run(sql,devices ?? motor,metrics ?? t,window ?? two,default));
            async Task Gives(string expected,string sql,TelemetryQueries.Window? window=null,string[]? devices=null,string[]? metrics=null)
            {
                var result=(await Read(sql,window,devices,metrics)).GetProperty("rows").GetRawText();
                Check(result==expected,$"{sql} gave {result} instead of {expected}");
            }
            await Gives("[[45]]","SELECT avg(temperature) AS average_temperature FROM readings",first);
            await Gives("[[2]]","SELECT sum(hours) AS hours_above_45 FROM readings WHERE temperature>45 AND temperature<90");
            await Gives("[[50]]","SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY temperature) AS median_temperature FROM readings;");
            await Gives("""[["2020-01-02",55],["2020-01-01",45]]""","SELECT date_trunc('day',time) AS day, avg(temperature) AS average_temperature FROM readings GROUP BY 1 ORDER BY 2 DESC");
            await Gives("[[0,30],[1,70]]","SELECT extract(hour FROM time) AS hour_of_day, avg(temperature) AS average_temperature FROM readings GROUP BY 1 ORDER BY 1");
            await Gives("[[70]]","SELECT avg(temperature) AS average_temperature FROM readings WHERE load>70",metrics:both);
            await Gives("[[10]]","WITH daily(day,v) AS (SELECT date_trunc('day',time), avg(temperature) FROM readings GROUP BY 1) SELECT max(v)-min(v) AS difference FROM daily");
            await Gives("""[["Motor-01",50,null],["Weather-01",null,0.5]]""","SELECT device, avg(temperature) AS average_temperature, avg(outdoor_temperature) AS average_outdoor FROM readings GROUP BY device ORDER BY 1",devices:["Motor-01","weather 1"],metrics:["Temperature","outdoor temperature"]);
            await Gives("[[55]]","SELECT avg(m.temperature) AS average_temperature FROM readings m JOIN readings w ON w.slot=m.slot WHERE m.device='motor-01' AND w.device='Weather-01' AND w.outdoor_temperature>=1",devices:["Motor-01","Weather-01"],metrics:["Temperature","OutdoorTemperature"]);
            await Gives("""[["Wednesday"]]""","SELECT to_char(min(time),'FMDay') AS weekday FROM readings");
            await Gives("[[45,55]]","SELECT avg(temperature) FILTER (WHERE time<'2020-01-02') AS first_average, avg(temperature) FILTER (WHERE time>='2020-01-02') AS second_average FROM readings");
            await Gives("""[["cool",3],["warm",13]]""","SELECT CASE WHEN temperature<30 THEN 'cool' ELSE 'warm' END AS level, count(*) AS readings_count FROM readings GROUP BY 1 ORDER BY 1");
            await Gives("[[2]]","SELECT count(DISTINCT date(time)) AS days_above_60 FROM readings WHERE temperature>60");
            var hottest=(await Read("SELECT time, temperature FROM readings ORDER BY temperature DESC LIMIT 1")).GetProperty("rows")[0][0].GetString()!;
            Check(hottest.StartsWith("2020-01-02T01:45:00") && DateTimeOffset.Parse(hottest).UtcDateTime==day.AddMinutes(1545),"Times are local: "+hottest);
            // Readings of several devices are matched by slot, also over a long period.
            string[] pair=["Motor-01","Weather-01"],mixed=["Temperature","OutdoorTemperature"];
            foreach(var join in new[] {
                "SELECT avg(m.temperature) AS average_temperature FROM readings m JOIN readings w USING (slot) WHERE m.device='Motor-01' AND w.outdoortemperature>=1",
                "SELECT avg(m.temperature) AS average_temperature FROM readings m WHERE EXISTS (SELECT 1 FROM readings w WHERE w.time=m.time AND w.outdoor_temperature>=1)",
                "SELECT avg(temperature) AS average_temperature FROM readings WHERE slot IN (SELECT slot FROM readings WHERE outdoor_temperature>=1)",
                "WITH m AS (SELECT date_trunc('day',time) AS day, avg(temperature) AS v FROM readings GROUP BY 1), w AS (SELECT date_trunc('day',time) AS day, avg(outdoor_temperature) AS o FROM readings GROUP BY 1) SELECT avg(m.v) AS average_temperature FROM m JOIN w ON m.day=w.day WHERE w.o>=1"}) await Gives("[[55]]",join,devices:pair,metrics:mixed);
            await Gives("[[70]]","SELECT avg(temperature) AS average_temperature FROM readings WHERE extract(hour FROM time)>=1");
            // Repeating the period changes nothing.
            foreach(var same in new[] {"time BETWEEN '2020-01-01' AND '2020-01-02'","time>='2020-01-01'::timestamptz AND time<='2020-01-01 23:59:59'","r.time>=TIMESTAMP '2020-01-01'"}) await Gives("[[45]]",$"SELECT avg(temperature) AS average_temperature FROM readings r WHERE {same}",first);
            await Gives("""[["Wednesday",45],["Thursday",55]]""","SELECT to_char(time,'FMDay') AS weekday, avg(temperature) AS average_temperature FROM readings GROUP BY 1 ORDER BY min(time)");
            await Gives("[[55]]","WITH warm AS (SELECT date_trunc('day',time) AS day FROM readings GROUP BY 1 HAVING avg(temperature)>50) SELECT avg(temperature) AS average_temperature FROM readings WHERE date_trunc('day',time) IN (SELECT day FROM warm)");
            await Gives("[[45]]","SELECT avg(temperature) AS average_temperature FROM readings WHERE time>='2020-01-01' AND time<'2020-01-02'",first);
            await Gives("[[70]]","SELECT avg(temperature) AS average_temperature FROM readings WHERE time::time>='01:00'");
            await Gives("[[1]]","SELECT count(*) AS warm_days FROM (SELECT date_trunc('day',time) AS day FROM readings GROUP BY 1 HAVING avg(temperature)>50 AND count(DISTINCT date_trunc('hour',time))>1) d");
            await Gives("""[[50,"Thursday"]]""","SELECT avg(temperature) AS average_temperature, (SELECT to_char(max(time),'FMDay') FROM readings) AS last_day FROM readings");
            // Live readings stand for ten seconds each and never mix with other sources.
            await Gives("[[30]]","SELECT sum(hours)*3600 AS seconds FROM readings WHERE temperature>45",live);
            var none=await Read("SELECT sum(hours) AS hours_above_500 FROM readings WHERE temperature>500");
            Check(none.GetProperty("note").GetString()!.Contains("duration is 0") && none.GetProperty("coveragePercent").GetDouble()==8.3,"Nothing matched, although there are readings: "+none);
            var unknown=await Read("SELECT sum(hours) FILTER (WHERE time>='2020-03-01') AS hours_in_march FROM readings");
            Check(unknown.GetProperty("note").GetString()!.Contains("unknown, not 0"),"A date without readings is not a zero: "+unknown);
            var described=await Read("SELECT device, sum(hours) AS hours_above_45, avg(temperature) AS average_temperature_above_45, 100*sum(hours)/4 AS percent_of_time_above_45, sum(temperature) AS total_temperature_above_45, count(*) AS n_above_45, sum(load*hours*60) AS litres_above_45 FROM readings WHERE temperature>45 GROUP BY device",metrics:both);
            Check(string.Join('|',described.GetProperty("columns").EnumerateArray().Select(c=>c.GetProperty("unit").GetString() ?? "?"))=="?|hours|°C|%|?|?|litres" &&
                described.GetProperty("devices").GetRawText()=="[\"Motor-01\"]" && described.GetProperty("metrics").GetRawText()=="[\"Temperature\",\"Load\"]","Units and what was read: "+described);
            string Limits(JsonElement r)=>r.GetProperty("conditions").ValueKind==JsonValueKind.Null ? "" : string.Join('|',r.GetProperty("conditions").EnumerateArray().Select(c=>$"{c.GetProperty("Column")}{c.GetProperty("Operator")}{c.GetProperty("Value")}{c.GetProperty("Unit")}"));
            Check(Limits(described)=="temperature>45°C","Limits are listed: "+Limits(described));
            Check(Limits(await Read("SELECT sum(hours) AS hours FROM readings WHERE 45<temperature AND load BETWEEN 10 AND 100 AND extract(hour FROM time)>=1",metrics:both))=="temperature>45°C|load>=10%|load<=100%","Reversed and double limits");

            Check(Limits(await Read("SELECT avg(temperature) AS average_temperature, sum(hours) FILTER (WHERE temperature>45) AS hours_above_45 FROM readings"))=="temperature>45°C","A limit in FILTER");
            foreach(var (having,limit) in new[] {("max(temperature)>85","temperature>85°C"),("85<max(temperature)","temperature>85°C"),("avg(temperature)>50","temperature>50°C")})
            {
                var days=await Read($"SELECT count(*) AS warm_days FROM (SELECT date_trunc('day',time) AS day FROM readings GROUP BY 1 HAVING {having}) d");
                Check(days.GetProperty("rows").GetRawText()=="[[1]]" && Limits(days)==limit && days.GetProperty("conditions")[0].GetProperty("Average").GetBoolean()==having.StartsWith("avg"),"HAVING: "+days);
            }
            var twoMonths=await Read("SELECT avg(temperature) FILTER (WHERE extract(month FROM time)=1)-avg(temperature) FILTER (WHERE time>='2020-02-01') AS difference FROM readings");
            Check(twoMonths.GetProperty("months").ValueKind==JsonValueKind.Null,"The end of February is not known here: "+twoMonths);
            var wide=TelemetryQueries.ParseWindow(At(0),At(366*1440),"history");
            foreach(var (filter,months) in new[] {("extract(month FROM time)=1","[1]"),("extract(month FROM time) IN (1,2)","[1,2]"),("extract(month FROM time) BETWEEN 1 AND 3","[1,2,3]"),("time>='2020-01-01' AND time<'2020-03-01'","[1,2]"),
                ("time<'2020-03-01'","[1,2]"),("date_trunc('month',time)='2020-01-01'","[1]"),("time>='2020-01-01' AND time<'2020-01-08'",""),("extract(month FROM time)<3",""),("extract(hour FROM time)=1","")})
            {
                var limited=(await Read($"SELECT avg(temperature) FILTER (WHERE {filter}) AS average_temperature FROM readings",wide)).GetProperty("months");
                Check((limited.ValueKind==JsonValueKind.Null ? "" : limited.GetRawText())==months,filter+" gave the months "+limited);
            }
            Check(Limits(await Read("SELECT count(*) AS stops FROM (SELECT load, lag(load) OVER (ORDER BY slot) AS previous FROM readings) s WHERE load=0 AND previous=100",metrics:both))=="load=0%","The reading before is no other limit");
            var parts=await Read("SELECT avg(temperature) AS average_temperature, sum(hours) FILTER (WHERE temperature>45) AS hours_above_45, avg(temperature) FILTER (WHERE extract(hour FROM time)>=1) AS late_average FROM readings");
            Check(parts.GetProperty("conditions")[0].GetProperty("For").GetString()=="hours_above_45" && parts.GetProperty("partly").GetRawText()=="[\"late_average\"]","Limits belong to their column: "+parts);
            Check((await Read("SELECT avg(temperature) AS average_temperature FROM readings WHERE extract(hour FROM time)>=1")).GetProperty("partly").GetRawText()=="[\"*\"]","Some hours only");
            var owners=await Read("SELECT avg(temperature) AS average_temperature, max(outdoor_temperature) AS highest_outdoor_temperature FROM readings",devices:pair,metrics:mixed);
            Check(owners.GetProperty("columns")[0].GetProperty("device").GetString()=="Motor-01" && owners.GetProperty("columns")[1].GetProperty("device").GetString()=="Weather-01" && owners.GetProperty("measured").GetArrayLength()==2,"Each column has its device: "+owners);
            // Limited for one column, for all of them by name, or without any claim in a name.
            await Gives("[[12000,2.25]]","SELECT sum(temperature*hours*60) AS litres, sum(hours) FILTER (WHERE temperature>45) AS hours_above_45 FROM readings");
            await Gives("[[60,2.25]]","SELECT min(temperature)+10 AS lowest_while_above_45, sum(hours) AS hours_above_45 FROM readings WHERE temperature>45");
            await Gives("[[90,20]]","SELECT max(temperature) AS highest_temperature, min(temperature)-30 AS lowest_temperature FROM readings WHERE temperature>45");
            await Gives("[[50]]","SELECT avg(load) AS average_load_percent FROM readings",metrics:["Load"]);
            // The period may be repeated in the query, also with midnight UTC.
            await Gives("[[50]]","SELECT avg(temperature) AS average_temperature FROM readings WHERE time>='2020-01-01T00:00:00Z' AND time<'2020-01-03T00:00:00Z'");
            await Gives("[[50]]","SELECT avg(r.temperature) AS average_temperature FROM readings r WHERE r.time BETWEEN '2020-01-01 00:00:00+00' AND '2020-01-03'");
            // Charts: which columns are the axis, the lines and the figures. A shape that cannot be drawn goes back with a hint.
            async Task<string> Drawn(string chart,string sql,TelemetryQueries.Window? window=null,string[]? devices=null,string[]? metrics=null)
            {
                try
                {
                    var c=JsonSerializer.SerializeToElement(await calculations.Run(sql,devices ?? motor,metrics ?? t,window ?? two,default,chart)).GetProperty("chart");
                    return $"{c.GetProperty("Type")}|{c.GetProperty("X")}|{c.GetProperty("Split")}|{c.GetProperty("Values").GetRawText()}";
                }
                catch(ArgumentException e) { return e.Message; }
            }
            const string hourly="extract(hour FROM time) AS hour_of_day",daily="date_trunc('day',time) AS day",mean="avg(temperature) AS average_temperature";
            foreach(var (chart,sql,expected) in new[] {
                ("line","SELECT slot, avg(temperature) AS average_temperature FROM readings GROUP BY 1","line|0||[1]"),("LINE","SELECT time, temperature, 100-temperature AS temperature_difference FROM readings","line|0||[1,2]"),
                ("bar",$"SELECT {daily}, {hourly}, {mean} FROM readings GROUP BY 1,2","bar|0|1|[2]"),("bar",$"SELECT {hourly}, device, {mean} FROM readings GROUP BY 1,2","bar|0|1|[2]"),("bar","SELECT min(temperature) AS lowest_temperature, max(temperature) AS highest_temperature FROM readings","bar|||[0,1]"),
                ("scatter","SELECT slot, avg(temperature) AS average_temperature, avg(load) AS average_load FROM readings GROUP BY 1","scatter|||[1,2]"),
                ("pie",$"SELECT {daily}, {mean} FROM readings GROUP BY 1","line, bar or scatter"),("line",$"SELECT {daily}, {mean} FROM readings GROUP BY 1","at least 3 points"),("bar",$"SELECT {mean} FROM readings","One figure needs no chart"),
                ("line",$"SELECT CASE WHEN temperature<30 THEN 'cool' WHEN temperature<60 THEN 'warm' ELSE 'hot' END AS level, {mean} FROM readings GROUP BY 1","Use bar to compare names"),("bar",$"SELECT {daily}, avg(temperature) AS average_temperature, avg(load) AS average_load FROM readings GROUP BY 1","average_temperature is in °C and average_load in %"),
                ("bar",$"SELECT {daily}, sum(temperature) AS sum_of_values FROM readings GROUP BY 1","Name sum_of_values after what it measures"),("bar",$"SELECT {daily}, temperature FROM readings","several rows for the same day"),("scatter",$"SELECT {daily}, {mean} FROM readings GROUP BY 1","two figures"),
                ("line","SELECT avg(temperature) AS average_temperature, min(temperature) AS lowest_temperature FROM readings GROUP BY slot","Start with the column for the axis")})
            {
                var got=await Drawn(chart,sql,metrics:both);
                Check(expected.Contains('|') ? got==expected : got.Contains(expected),$"{chart} {sql} gave {got}");
            }
            async Task<bool> Whole(string sql)=>JsonSerializer.SerializeToElement(await calculations.Run(sql,motor,t,two,default,"bar")).GetProperty("chart").GetProperty("Whole").GetBoolean();
            Check(await Whole($"SELECT {hourly}, {mean} FROM readings GROUP BY 1") && !await Whole($"SELECT {hourly}, {mean} FROM readings GROUP BY 1 ORDER BY 2 DESC LIMIT 2") && !await Whole($"SELECT slot, {mean} FROM readings GROUP BY 1 HAVING avg(temperature)>40"),"A query that leaves rows out says so");
            Check(await Whole($"SELECT {hourly}, {mean} FROM readings GROUP BY 1 LIMIT 400") && !await Whole($"SELECT hour_of_day, average_temperature FROM (SELECT {hourly}, {mean}, row_number() OVER (ORDER BY avg(temperature) DESC) AS rn FROM readings GROUP BY 1) s WHERE rn<=2"),"A ranking leaves rows out, a limit that is not reached does not");
            Check((await Read("SELECT slot, temperature FROM readings")).GetProperty("chart").ValueKind==JsonValueKind.Null,"No chart unless asked for");
            // An average of 0 is a reading, not "nothing found".
            var idle=await Read("SELECT avg(load) AS average_load FROM readings WHERE temperature<45",metrics:both);
            Check(idle.GetProperty("rows")[0][0].GetDouble()==0 && idle.GetProperty("note").ValueKind==JsonValueKind.Null,"A real zero: "+idle);

            // The dates choose the source. One that has no readings then is refused, not reported as "no readings".
            async Task<string> Source(double from,double to,string? origin=null) { try { return (await telemetry.Choose(At(from),At(to),origin,day.AddDays(9),default)).Origin; } catch(ArgumentException e) { return e.Message; } }
            foreach(var (chosen,expected) in new[] {(await Source(0,1440),"history"),(await Source(1440,2880),"history"),(await Source(-120,0),"mqtt"),(await Source(8000,8010),"mqtt"),(await Source(0,1,"mqtt"),"mqtt"),(await Source(0,1440,"history"),"history"),(await Source(0,1,"seed"),"seed"),
                (await Source(1440,2880,"mqtt"),"There are no live readings in this period. They cover 31 December 2019 to 1 January 2020. Leave out origin, then the generated readings are used."),
                (await Source(-120,0,"history"),"There are no generated readings in this period. They cover 1 January 2020 to 2 January 2020. Leave out origin, then the live readings are used."),(await Source(0,1,"all"),"Origin must be mqtt, history or seed.")})
                Check(chosen==expected,$"Source {chosen} instead of {expected}");

            // A date is the user's own midnight, also when it is written as UTC. Other times stay as they are, also when they happen to be midnight UTC.
            foreach(var text in new[] {"2020-01-01T00:00:00Z","2020-01-01","2020-01-01T00:00:00","2020-01-01T00:00:00+00:00"}) foreach(var until in new[] {null,"2020-01-02","2020-01-02T00:00:00Z"})
                Check(TelemetryQueries.Dates(text,until) is var (a,b) && TelemetryQueries.ParseTime(a!)==day && (b is null || TelemetryQueries.ParseTime(b)==day.AddDays(1)),$"Midnight for the user: {text} {until}");
            foreach(var (a,b) in new[] {("2020-01-01T10:00:00+05:00","2020-01-02T05:00:00+05:00"),("2020-01-01T05:00:00Z","2020-01-02T00:00:00Z"),("2020-01-01T00:00:00+05:00","2020-01-01T05:00:00+05:00"),("2020-01-01T02:00:00+05:00","2020-01-02T00:00:00Z")})
                Check(TelemetryQueries.Dates(a,b)==(a,b),$"Unchanged: {a} {b}");
            // 2026 has no 29 February.
            Check(TelemetryQueries.Dates("2026-02-24T00:00:00Z","2026-02-29T00:00:00Z")==TelemetryQueries.Dates("2026-02-24T00:00:00Z","2026-03-01T00:00:00Z") && TelemetryQueries.Dates("2028-02-29","2028-04-31")==TelemetryQueries.Dates("2028-02-29","2028-05-01"),"A day that does not exist");
            Check(TelemetryQueries.Dates("2020-01-01T00:00:00Z","2020-01-01T23:59:59Z") is var (_,end) && TelemetryQueries.ParseTime(end!)==day.AddDays(1).AddSeconds(-1),"The last second of the user's own day");
            Check(await Source(-9000,-8000)=="mqtt" && (await telemetry.Choose("2017-01-01T00:00:00Z","2017-12-01T00:00:00Z",null,day.AddDays(9),default)).Origin=="history","A long period without readings is not refused for its length");

            // All wrong results are reported together.
            var wrong=new List<string>();
            async Task Refused(string sql,string expected,TelemetryQueries.Window? window=null,string[]? devices=null,string[]? metrics=null)
            {
                try { await Read(sql,window,devices,metrics); } catch(Exception e) when(e is ArgumentException or KeyNotFoundException) { if(!e.Message.Contains(expected)) wrong.Add($"{sql} gave: {e.Message}"); return; }
                wrong.Add("Accepted: "+sql);
            }
            const string all="SELECT device, temperature";
            foreach(var (sql,expected) in new[] {
                ("DELETE FROM readings","one SELECT"),("","one SELECT"),($"DROP TABLE {schema}.readings","one SELECT"),("TABLE readings","one SELECT"),(all+" FROM readings; DELETE FROM readings","';' is not allowed"),
                ($"WITH x AS (DELETE FROM {schema}.readings RETURNING *) {all} FROM x","no column readings"),($"WITH x AS (DELETE FROM readings RETURNING *) {all} FROM x","does not exist"),($"WITH x AS (INSERT INTO readings VALUES(1) RETURNING *) {all} FROM x","VALUES is not allowed"),
                (all+" INTO copy FROM readings","INTO is not allowed"),(all+" FROM device_events","only table is readings"),($"{all} FROM {schema}.device_events","no column device_events"),($"{all} FROM \"{schema}\".simulated_history","no column simulated_history"),
                (all+" FROM simulated_history","only table"),(all+" FROM metric_catalog","only table"),(all+" FROM public.readings","no column readings"),(all+" FROM pg_catalog.pg_roles","not available"),(all+" FROM pg_stat_activity","not available"),
                (all+" FROM information_schema.tables","no column tables"),(all+",pg_sleep(1) FROM readings","not available"),(all+",\"pg_sleep\" (1) FROM readings","not available"),(all+",set_config('a.b','c',false) FROM readings","not available"),
                (all+",current_setting('data_directory') FROM readings","not available"),(all+",query_to_xml('select 1',true,true,'') FROM readings","not available"),(all+",lo_get(1) FROM readings","not available"),(all+",repeat('x',99999999) FROM readings","not available"),
                (all+",device||device FROM readings","'|' is not allowed"),(all+",(r).row_to_json FROM readings r","dot after a bracket"),(all+",r.hash_record FROM readings r","no column hash_record"),
                (all+",current_user FROM readings","not available"),(all+",device::regclass AS a FROM readings","not available"),(all+" FROM generate_series(1,9)","not available"),(all+",\"count\"(*),\"select\"(1) FROM readings","not available"),
                (all+" FROM readings -- x","comments"),(all+",U&'\\0041' FROM readings","not allowed"),(all+",E'\\x41' FROM readings","space before"),(all+",$1 FROM readings","'$' is not allowed"),
                ("WITH RECURSIVE a AS (SELECT 1 AS device UNION ALL SELECT * FROM a) SELECT * FROM a","RECURSIVE"),(all+" FROM readings) x, (SELECT 1","closing bracket"),
                // Shapes that would give a believable but wrong answer.
                ("SELECT sum(hours) AS h FROM readings WHERE lower(device)='motor-01'","lower is not available"),("SELECT sum(hours) AS h FROM readings WHERE device ILIKE 'mot%'","ILIKE"),("SELECT sum(hours) AS h FROM readings WHERE 'Pump-09'=device","not one of the selected devices"),
                ("SELECT sum(hours) AS h FROM (SELECT device AS d,hours FROM readings) s WHERE d='Weather-01'","not one of the selected devices"),("SELECT avg(temperature) AS a FROM readings WHERE device<>'Motor-01'","Select only the devices"),("SELECT avg(temperature) AS a FROM readings WHERE device NOT IN ('Motor-01')","Select only the devices"),
                ("SELECT avg(temperature) AS a FROM readings WHERE time>='2020-01-02'","Set the period"),("SELECT avg(temperature) AS a FROM readings WHERE extract(month FROM time)=1","Set the period"),("SELECT avg(temperature) AS a FROM readings WHERE to_char(time,'YYYY-MM')='2020-01'","Set the period"),
                ("SELECT avg(temperature) AS a FROM readings WHERE date_part('month',time)=1","Set the period"),("SELECT avg(v) AS a FROM (SELECT extract(month FROM time) AS m,temperature AS v FROM readings) s WHERE m=1","Set the period"),
                ("SELECT avg(temperature) AS a FROM readings WHERE time>='2020-01-01' AND time<'2020-01-02'","Set the period"),("SELECT avg(temperature) AS a FROM readings WHERE time>='2020-01-01'::timestamptz+make_interval(days=>1)","Set the period"),
                ("SELECT sum(hours) AS h FROM readings WHERE NOT time>='2020-01-01' AND temperature>45","Set the period"),("SELECT sum(hours) AS h FROM readings WHERE time>='2020-01-01' IS FALSE","Set the period"),("SELECT sum(hours) AS h FROM readings WHERE (time>='2020-01-01')=false","Set the period"),
                ("SELECT avg(v) AS a FROM (SELECT time+make_interval(days=>-1) AS time,temperature AS v FROM readings) s WHERE time>='2020-01-01'","Set the period"),
                ("SELECT avg(temperature) AS a FROM readings WHERE time>=make_date(2020,1,2)","Set the period"),("WITH x AS (SELECT to_char(time,'MM') AS m,temperature AS v FROM readings) SELECT avg(v) AS a FROM x WHERE m='01'","Set the period"),
                ("SELECT sum(hours) AS h FROM readings WHERE temperature>45 AND time>=(SELECT max(time) FROM readings)-make_interval(days=>1)","Set the period"),("WITH d(day,v) AS (SELECT date_trunc('day',time),avg(temperature) FROM readings GROUP BY 1) SELECT max(v) AS a FROM d WHERE day='2020-01-01'","Set the period"),
                ("SELECT avg(temperature) AS a FROM readings GROUP BY extract(month FROM time) HAVING extract(month FROM time)=1","Set the period"),("SELECT avg(v) AS a FROM (SELECT CASE WHEN extract(month FROM time)=1 THEN 'January' ELSE 'other' END AS part,temperature AS v FROM readings) s WHERE part='January'","Set the period"),
                ("SELECT avg(temperature) AS a FROM readings WHERE slot BETWEEN '2020-01-01' AND '2020-01-02'","Set the period"),("SELECT 72.5::numeric AS average_temperature FROM readings LIMIT 1","calculated from the readings"),("SELECT CAST(72.5 AS numeric) AS average_temperature FROM readings LIMIT 1","calculated from the readings"),
                ("SELECT r.row_to_json::varchar AS row_to_json FROM readings r","no column row_to_json"),("SELECT max(temperature) AS highest, max(time) AS moment FROM readings","ORDER BY and LIMIT 1"),("SELECT time AT TIME ZONE 'UTC' AS t FROM readings LIMIT 1","already in the user's timezone"),
                ("SELECT avg(running) AS share_running FROM readings","column \"running\""),("SELECT sum(hours) FILTER (WHERE temperature>45)/sum(hours) AS percent_of_time FROM readings","percent_of_time is a fraction. Multiply it by 100"),
                // One limit in WHERE for figures of which only some say so.
                ("SELECT device, sum(temperature*hours*60) AS litres, sum(hours) AS hours_above_55 FROM readings WHERE temperature>55 GROUP BY device","If only hours_above_55 needs it, leave it out of WHERE and use FILTER (WHERE temperature>55)"),
                ("SELECT sum(temperature*hours*60) AS litres, sum(hours) AS hours FROM readings WHERE temperature>55","If only hours needs it"),
                ("SELECT avg(temperature) AS average_temperature, count(*) AS readings_below_20_5 FROM readings WHERE 20.5>=temperature","such as average_temperature_while_below_20_5"),
                ("SELECT date_trunc('day',time) AS day, max(temperature) AS highest_temperature, sum(hours) AS hours_over_limit FROM readings WHERE temperature>=45 GROUP BY 1","also highest_temperature"),
                ("SELECT 72.5 AS average_temperature FROM readings LIMIT 1","calculated from the readings"),("SELECT 25 AS average_temperature, min(device) AS d FROM readings","calculated from the readings"),("SELECT 72+0*avg(temperature) AS a FROM readings","calculated from the readings"),
                ("SELECT avg(temperature) FROM readings","clear name"),("SELECT avg(temperature)*2 FROM readings","clear name"),
                ("SELECT avg(value) AS a FROM readings","Columns of readings: time, slot, device, hours, temperature"),("SELECT round(avg(temperature),1) AS a FROM readings","Leave out round"),("SELECT avg(temperature)/0 AS a FROM readings","division by zero"),
                ("SELECT hours AS a,hours AS b,hours AS c,hours AS d,hours AS e,hours AS f,hours AS g,hours AS h,hours AS i FROM readings","8 columns"),("SELECT a.time,a.device FROM readings a, readings b","more than 60 rows"),("SELECT max(time)-min(time) AS duration FROM readings","Return durations"),}) await Refused(sql,expected);
            const string average="SELECT avg(temperature) AS a FROM readings";
            await Refused(average,"'Pump-09' is not registered",devices:["Pump-09"]);
            await Refused(average,"'Speed' is not registered for Motor-01. Metrics: Temperature, Load, Running",metrics:["Speed"]);
            await Refused(average,"Weather-01 measures none of these",devices:["Motor-01","Weather-01"]);
            await Refused(average,"no readings of Motor-01 Running in this period",metrics:["Temperature","Running"]);
            await Refused(average,"covers 2020-01-01 to 2020-01-02",TelemetryQueries.ParseWindow(At(-2880),At(-1440),"history"));
            await Refused("SELECT avg(temperature) AS a "+new string(' ',1500)+"FROM readings","longer than 1500");
            var watch=Stopwatch.StartNew();
            await Refused("SELECT count(*) AS n FROM readings a,readings b,readings c,readings d,readings e,readings f,readings g,readings h,readings i","longer than 10 seconds");
            Check(wrong.Count==0,string.Join('\n',wrong));
            Check(watch.Elapsed<TimeSpan.FromSeconds(16),"A heavy query was stopped too late");
            Check((await Execute($"SELECT (SELECT count(*) FROM {schema}.readings)+(SELECT count(*) FROM {schema}.simulated_history)")) is 59L,"Nothing was changed");
            // The database refuses on its own as well.
            await using var reader=new NpgsqlConnection(database);
            await reader.OpenAsync();
            await using var write=new NpgsqlCommand($"DELETE FROM {schema}.readings",reader);
            try { await write.ExecuteNonQueryAsync(); throw new Exception("The reading login could delete"); } catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.InsufficientPrivilege) {}
            Console.WriteLine("PASS calculations: hours, medians, days, joins of metrics, sources, forgiving names, units, and no way to other tables, functions, writes or long queries.");
        }
        finally { await Execute($"DROP SCHEMA IF EXISTS {schema} CASCADE"); }
    }
}
