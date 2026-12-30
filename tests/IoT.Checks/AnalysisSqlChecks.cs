using IoT.Data;
using Npgsql;
using System.Net;
using System.Text.Json;

// Isolated fixture where Motor-01 temperature is exactly 10 + 2 x outdoor + 0.5 x load, plus 3 in the second period.
static class AnalysisSqlChecks
{
    public static async Task Run()
    {
        void Check(bool ok,string reason) { if(!ok) throw new Exception(reason); }
        var schema="analysis_"+Guid.NewGuid().ToString("N");
        await using var admin=new NpgsqlConnection(Environment.GetEnvironmentVariable("TELEMETRY_TEST_ADMIN") ?? throw new Exception("Set TELEMETRY_TEST_ADMIN."));
        await admin.OpenAsync();
        async Task Execute(string sql) { await using var cmd=new NpgsqlCommand(sql,admin); await cmd.ExecuteNonQueryAsync(); }
        var rows=new List<string>();
        void Add(string table,string time,string offset,double y,double load,double x,int running)
        {
            foreach(var (device,metric,value) in new[] {("Motor-01","t",y),("Motor-01","l",load),("Motor-01","r",running),("Weather-01","o",x)})
                rows.Add($"INSERT INTO {schema}.{table} VALUES('{time}'::timestamptz+interval '{offset}'"+
                    $"+interval '{(device=="Weather-01" ? 7 : 0)} milliseconds','lab/lab-gw','{device}','{metric}',{value},'good'{(table=="readings" ? ",'seed'" : "")});");
        }
        (double X,double Load)[] january=[(1,10),(2,30),(3,20),(4,50),(5,40),(6,20),(7,30),(8,10)];
        // The same readings a day earlier make the first period long enough to estimate an influence.
        foreach(var day in new[] {"2019-12-31 00:00Z","2020-01-01 00:00Z"})
            for(int i=0;i<january.Length;i++) Add("simulated_history",day,$"{15*i} minutes",10+2*january[i].X+0.5*january[i].Load,january[i].Load,january[i].X,1);
        // Stopped equipment: outside the compared period, inside the correlated one.
        Add("simulated_history","2020-01-01 02:00Z","0",999,0,1,0);
        (double X,double Load)[] second=[(4,20),(6,30),(5,90)];
        for(int i=0;i<second.Length;i++)
            foreach(var seconds in new[] {10,20}) Add("readings","2020-01-02 00:00Z",$"{60*i+seconds} seconds",13+2*second[i].X+0.5*second[i].Load,second[i].Load,second[i].X,1);
        // A short, dense live period with more slots than the two days of history.
        for(int i=0;i<20;i++) Add("readings","2020-01-04 00:00Z",$"{60*i} seconds",40+i%2,20+i%3,4+i%2,1);
        try
        {
            await Execute($"""
                CREATE SCHEMA {schema};
                CREATE TABLE {schema}.simulated_history(time timestamptz,node text,device text,metric text,value float8,quality text);
                CREATE TABLE {schema}.readings(time timestamptz,node text,device text,metric text,value float8,quality text,origin text);
                CREATE TABLE {schema}.metric_catalog(node text,device text,metric text,registry_id text,name text);
                INSERT INTO {schema}.metric_catalog VALUES('lab/lab-gw','Motor-01','t','t','Temperature'),('lab/lab-gw','Motor-01','l','l','Load'),
                    ('lab/lab-gw','Motor-01','r','r','Running'),('lab/lab-gw','Weather-01','o','o','OutdoorTemperature'),('other/gateway','Motor-01','t','t','Temperature');
                {string.Join('\n',rows)}
                INSERT INTO {schema}.simulated_history VALUES('2020-01-01 00:05Z','other/gateway','Motor-01','t',888,'good'),
                    ('2020-01-01 00:06Z','lab/lab-gw','Motor-01','t',777,'bad'),('2020-01-01 00:07Z','lab/lab-gw','Motor-01','t','NaN','good');
                INSERT INTO {schema}.readings VALUES('2020-01-02 00:00:30Z','lab/lab-gw','Motor-01','t',666,'good','mqtt');
                GRANT USAGE ON SCHEMA {schema} TO grafana_reader;
                GRANT SELECT ON ALL TABLES IN SCHEMA {schema} TO grafana_reader;
                """);
            var database=new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TELEMETRY_TEST_READER")) {SearchPath=schema,Pooling=false}.ConnectionString;
            using var registry=new HttpClient(new Registry()) {BaseAddress=new Uri("http://fixture")};
            var telemetry=new TelemetryQueries(registry,database);
            var analysis=new AnalysisQueries(telemetry,database);
            TelemetryQueries.Window History(string from,string to)=>TelemetryQueries.ParseWindow(from,to,"history");
            var first=History("2020-01-01T00:00:00Z","2020-01-01T02:00:00Z");
            var later=TelemetryQueries.ParseWindow("2020-01-02T00:00:00Z","2020-01-02T00:03:00Z","seed");
            async Task<JsonElement> Read(Task<object> query)=>JsonSerializer.SerializeToElement(await query);
            static double Number(JsonElement e,params string[] path) { foreach(var p in path) e=e.GetProperty(p); return e.GetDouble(); }

            var twoDays=History("2019-12-31T00:00:00Z","2020-01-01T02:00:00Z");
            // Averages by hand: 257/8 = 32.125 (shown as 32.12) and (31+40+68)/3 = 46.33.
            var compared=await Read(analysis.ComparePeriods("motor 1","temperature",twoDays,later,"weather-01","outdoor_temperature",default));
            Check(Number(compared,"first","average")==32.12 && Number(compared,"second","average")==46.33 && Number(compared,"difference")==14.21,"Period averages and difference");
            Check(Number(compared,"first","loadAverage")==26.25 && Number(compared,"second","loadAverage")==46.67 && Number(compared,"second","validSamples")==6,"Average load and samples");
            // Shared loads are 20 and 30: (29+34)/2 against (31+40)/2.
            Check(Number(compared,"sameLoad","firstAverage")==31.5 && Number(compared,"sameLoad","secondAverage")==35.5 && Number(compared,"sameLoad","difference")==4 &&
                Number(compared,"sameLoad","firstPeriodPercent")==50 && Number(compared,"sameLoad","secondPeriodPercent")==66.67,"Load-matched comparison");
            Check(string.Join('|',compared.GetProperty("summary").EnumerateArray().Select(s=>s.GetString())).Contains("At the same load, Temperature is 4 °C higher in the second period.|Load is 20.42 percentage points higher in the second period, with an estimated effect of 10.21 °C higher Temperature."),"Directions in words");
            var effect=compared.GetProperty("influence").GetProperty("effect");
            Check(Number(effect,"slope")==2 && Number(effect,"correlation")==1 && Number(effect,"expectedChangeFromInfluence")==1 && Number(effect,"expectedChangeFromLoad")==10.21 && Number(effect,"remainingChange")==3,
                "The change splits into weather, load and an unexplained 3 degrees");
            Check(effect.GetProperty("fittedOn").GetString()=="first","The estimate uses the longer period");
            var notes=string.Join('|',compared.GetProperty("notes").EnumerateArray().Select(n=>n.GetString()));
            foreach(var expected in new[] {"The first period is generated history and the second is generated seed","second period is shorter than a day","first period has only 15.38% coverage","second period has only 33.33% coverage","does not prove cause"})
                Check(notes.Contains(expected),expected+" missing in: "+notes);
            var dense=await Read(analysis.ComparePeriods("Motor-01","Temperature",twoDays,TelemetryQueries.ParseWindow("2020-01-04T00:00:00Z","2020-01-04T00:20:00Z","seed"),"Weather-01","OutdoorTemperature",default));
            Check(Number(dense,"influence","effect","slope")==2 && dense.GetProperty("influence").GetProperty("effect").GetProperty("fittedOn").GetString()=="first","More but shorter slots do not replace the longer period");
            var brief=await Read(analysis.ComparePeriods("Motor-01","Temperature",first,later,"Weather-01","OutdoorTemperature",default));
            Check(brief.GetProperty("influence").GetProperty("effect").GetProperty("slope").ValueKind==JsonValueKind.Null && brief.GetProperty("notes").EnumerateArray().Any(n=>n.GetString()!.Contains("too short to estimate")),"Two hours cannot show a weather effect");
            Check(compared.GetProperty("first").GetProperty("source").GetString()=="generated history" && compared.GetProperty("second").GetProperty("source").GetString()=="generated seed","Sources are labelled");
            var empty=await Read(analysis.ComparePeriods("Motor-01","Temperature",first,TelemetryQueries.ParseWindow("2020-01-03T00:00:00Z","2020-01-03T01:00:00Z","seed"),"Weather-01","OutdoorTemperature",default));
            Check(empty.GetProperty("difference").ValueKind==JsonValueKind.Null && empty.GetProperty("sameLoad").ValueKind==JsonValueKind.Null && empty.GetProperty("influence").ValueKind==JsonValueKind.Null,"An empty period gives no comparison");

            // Sxy = 81.5, Sxx = 42, Syy = 504.875. The stopped slot at 02:00 is ignored.
            var related=await Read(analysis.Correlate("Motor-01","Temperature","Weather-01","OutdoorTemperature",History("2020-01-01T00:00:00Z","2020-01-01T02:15:00Z"),default));
            Check(Number(related,"alignedSamples")==8 && Number(related,"slope")==1.94 && Number(related,"correlation")==0.56 && Number(related,"withLoadConstant","slope")==2 && Number(related,"withLoadConstant","correlation")==1,"Correlation with and without load");
            var reversed=await Read(analysis.Correlate("Weather-01","OutdoorTemperature","Motor-01","Temperature",first,default));
            Check(Number(reversed,"correlation")==0.56 && Number(reversed,"withLoadConstant","slope")==0.5,"The influencing device can supply the load");

            // One slot is 1/96 day, so 81.5/42*96 = 186.29 per day.
            var trend=await Read(analysis.Trend("Motor-01","Temperature",History("2019-12-31T23:00:00Z","2020-01-01T02:00:00Z"),"hour",default));
            var points=trend.GetProperty("points");
            Check(points.GetArrayLength()==2 && Number(points[0],"average")==28.75 && Number(points[1],"average")==35.5 && points[1].GetProperty("start").GetString()=="2020-01-01T01:00Z" && Number(trend,"emptyBuckets")==1,"Hourly averages and gaps");
            Check(Number(trend,"slopePerDay")==186.29 && Number(trend,"rSquared")==0.313 && Number(trend,"fittedChange")==13.58,"Trend slope");
            // Two hours of readings in a month-long window. The line must not be extended over the month.
            var month=await Read(analysis.Trend("Motor-01","Temperature",History("2020-01-01T00:00:00Z","2020-01-31T00:00:00Z"),"day",default));
            Check(month.GetProperty("slopePerDay").ValueKind==JsonValueKind.Null && month.GetProperty("fittedChange").ValueKind==JsonValueKind.Null && month.GetProperty("note").GetString()!.Contains("too little for a trend"),"Short data gives no trend");
            Check(related.GetProperty("note").GetString()!.Contains("Under 12 hours") && Number(related,"coveragePercent")==88.89,"Correlation states its coverage");
            async Task Rejected(Func<Task> action) { try { await action(); } catch(ArgumentException) { return; } throw new Exception("Invalid analysis accepted"); }
            await Rejected(()=>analysis.Trend("Motor-01","Temperature",History("2019-06-01T00:00:00Z","2020-01-01T00:00:00Z"),"hour",default));
            await Rejected(()=>analysis.Trend("Motor-01","Temperature",first,"minute",default));
            await Rejected(()=>analysis.Correlate("Motor-01","Temperature","Motor-01","Temperature",first,default));
            await Rejected(()=>analysis.ComparePeriods("Motor-01","Temperature",first,later,"Weather-01",null,default));

            // Names from the real model that used to fail.
            Check((await telemetry.Latest(null,"outdoor_temperature",default)) is [{Device:"Weather-01",Metric:"OutdoorTemperature"}],"A metric on only one device needs no device");
            async Task Explained(Func<Task> action,string expected)
            {
                try { await action(); } catch(Exception e) when(e is ArgumentException or KeyNotFoundException) { Check(e.Message.Contains(expected),e.Message); return; }
                throw new Exception("Unknown name accepted");
            }
            await Explained(()=>telemetry.Latest("Pump-09",null,default),"Motor-01, Weather-01");
            await Explained(()=>telemetry.Latest("Motor-01","Flow",default),"Temperature, Load, Running");
            await Explained(()=>telemetry.Latest(null,"Flow",default),"OutdoorTemperature");
            Console.WriteLine("PASS analysis SQL: period averages, load matching, split of a change, correlation, trends, gaps, sources, bounds and forgiving names.");
        }
        finally { await Execute($"DROP SCHEMA IF EXISTS {schema} CASCADE"); }
    }

    internal sealed class Registry : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            object Metric(string id,string name,string unit)=>new {id,name,unit,register=unit=="" ? "coil" : "holding",type="int16"};
            object[] devices=[
                new {id="Motor-01",description="",enabled=true,pollIntervalSeconds=10,metrics=new[] {Metric("t","Temperature","°C"),Metric("l","Load","%"),Metric("r","Running","")}},
                new {id="Weather-01",description="",enabled=true,pollIntervalSeconds=10,metrics=new[] {Metric("o","OutdoorTemperature","°C")}}];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(JsonSerializer.Serialize(devices))});
        }
    }
}
