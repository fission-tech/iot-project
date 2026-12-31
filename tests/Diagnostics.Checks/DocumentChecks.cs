using Microsoft.Extensions.Configuration;
using System.Globalization;
using System.Text.Json;
using Diagnostics.Lab;
using IoT.Data;
using IoT.Documents;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using Passage=IoT.Documents.Passage;
using static Expect;

static class DocumentChecks
{
    public static readonly string Repository=FindRepository();
    static string Folder=>Path.Combine(Repository,"docs/equipment");
    static string FindRepository()
    {
        var folder=new DirectoryInfo(AppContext.BaseDirectory);
        while(folder is not null && !File.Exists(Path.Combine(folder.FullName,"IoT.sln"))) folder=folder.Parent;
        return folder?.FullName ?? throw new Exception("Run from inside the repository.");
    }

    // Offline. Reads the committed PDFs, so it also catches a PDF that was not regenerated after its source changed.
    public static void Run()
    {
        var passages=ManualReader.ReadAll(Folder);
        foreach(var source in Directory.GetFiles(Path.Combine(Folder,"source"),"*.md"))
        {
            var manual=Manual.Read(source);
            var read=passages.Where(p=>p.Document==manual.Id).ToArray();
            That(read.Length>0 && read.All(p=>p.Title==manual.Title && p.Revision==manual.Revision && string.Join(", ",p.Devices)==manual.Applies),manual.Id+" title, revision and devices");
            var section="";
            var expectedLines=new HashSet<string>();
            foreach(var block in manual.Blocks)
            {
                if(block.Kind is BlockKind.Heading or BlockKind.Subheading) { section=block.Text; continue; }
                var text=string.Join("\n",read.Where(p=>p.Section==section).Select(p=>p.Text)).Split('\n');
                foreach(var line in block.Rows?.Select(r=>string.Join(" | ",r)) ?? [block.Kind==BlockKind.Bullet ? "• "+block.Text : block.Text])
                {
                    That(text.Contains(line),$"{manual.Id} {section}: PDF lacks \"{line}\". Regenerate the PDFs.");
                    expectedLines.Add(line);
                }
            }
            // Page headers, footers and page numbers must not end up in the passages.
            foreach(var line in read.SelectMany(p=>p.Text.Split('\n'))) That(expectedLines.Contains(line),$"{manual.Id}: unexpected text \"{line}\"");
        }
        That(passages.All(p=>p.Text.Length<=800 && p.Page>1),"Passages stay small and have a page");
        foreach(var question in Questions())
            foreach(var expected in question.Expected) That(passages.Any(p=>Citation(p.Document,p.Section,p.Page)==expected),"Expected source exists: "+expected);

        // No hidden evaluation answers in the documents.
        var all=string.Join("\n",passages.Select(p=>p.Text));
        That(!all.Contains("simulation_private") && !all.Contains(" 2026") && !YearHistory.Faults(new(2025,12,22,0,0,0,DateTimeKind.Utc)).Any(f=>all.Contains(f.Cause)),"No hidden faults");
        MatchesSimulator(passages);
        Console.WriteLine($"Equipment documents passed: {passages.Length} passages read from the PDFs match their sources and the simulator.");
    }

    static void MatchesSimulator(Passage[] passages)
    {
        double[][] Table(string document,string section)=>passages.Where(p=>p.Document==document && p.Section.StartsWith(section+" "))
            .SelectMany(p=>p.Text.Split('\n')).Where(l=>l.Contains(" | ")).Skip(1)
            .Select(l=>l.Split(" | ").Select(Number).ToArray()).ToArray();
        // The last number in a cell, so "Slight, 20 %" gives 20 and "-5 °C" gives -5.
        static double Number(string cell)=>cell.Split(' ').Select(w=>double.TryParse(w,CultureInfo.InvariantCulture,out var n) ? n : (double?)null).LastOrDefault(n=>n is not null) ?? 0;
        double[] Settled(string device,double load,double outdoor=15,string scenario="normal",double severity=0)
        {
            var model=new LabFleet.Model(LabFleet.Devices.Single(d=>d.Id==device)) {Ambient=outdoor,Control=new(load,true,scenario,severity)};
            for(int i=0;i<200;i++) model.Advance();
            return model.Values;
        }
        void Same(string what,double[] documented,params double[] simulated)=>
            That(documented.Zip(simulated).All(x=>Math.Abs(x.First-x.Second)<=(Math.Abs(x.Second)>=20 ? 0.8 : 0.11)),
                $"{what}: documented {string.Join(", ",documented)}, simulated {string.Join(", ",simulated)}");

        // Pump values: temperature, inlet pressure, outlet pressure, flow, vibration.
        var rows=Table("EQ-PUMP","3.3");
        That(rows.Length==5,"Pump performance rows");
        foreach(var r in rows) { var v=Settled("Pump-01",r[0]); Same("Pump load "+r[0],r[1..],v[3],v[2],v[0],v[4]); }
        rows=Table("EQ-PUMP","3.4");
        That(rows.Length==5,"Pump weather rows");
        foreach(var r in rows) Same("Pump outdoors "+r[0],r[1..],Settled("Pump-01",50,r[0])[0],Settled("Pump-01",100,r[0])[0]);
        rows=Table("EQ-PUMP","6.7");
        That(rows.Length==4,"Pump restriction rows");
        foreach(var r in rows) { var v=Settled("Pump-01",50,15,"restriction",r[0]); Same("Restriction "+r[0],r[1..],v[3],v[2],v[0]); }
        // Motor values: temperature, vibration, RPM, current.
        rows=Table("EQ-MOTOR","3.3");
        That(rows.Length==5,"Motor rows");
        foreach(var r in rows) { var v=Settled("Motor-01",r[0]); Same("Motor load "+r[0],r[1..],v[3],v[2],v[1],v[0]); }
        rows=Table("EQ-TANK","3.3");
        That(rows.Length==5,"Tank rows");
        foreach(var r in rows)
        {
            var tank=new LabFleet.Model(LabFleet.Devices.Single(d=>d.Id=="Tank-01")) {Control=new(r[0]/0.4)};
            for(int i=0;i<20;i++) tank.Advance();
            var level=tank.Values[0];
            tank.Advance();
            // Level is rounded to 0.1 %, so one 10-second step gives the rate per minute within 0.6 %.
            if(level is >5 and <95) That(Math.Abs(Math.Abs(tank.Values[0]-level)*6-r[2])<0.7,"Tank rate "+r[0]);
        }
        // Long-term monthly weather. Averaging many years removes the weather fronts.
        rows=Table("EQ-SITE","3.1");
        for(int month=1;month<=12;month++)
        {
            var mean=Enumerable.Range(2000,40).SelectMany(y=>Enumerable.Range(0,28*4).Select(h=>LabFleet.Outdoor(new DateTime(y,month,1,0,0,0,DateTimeKind.Utc).AddHours(h*6)))).Average();
            var documented=rows[(month-1)%6][month<=6 ? 1 : 3];
            That(Math.Abs(mean-documented)<1.1,$"Month {month}: documented {documented}, simulated {mean:0.0}");
        }
        // Default monitoring settings quoted in the manuals.
        var rules=DeviceRules.Load(new ConfigurationBuilder().Build()).ToDictionary(r=>r.Device);
        foreach(var (device,document,section) in new[]{("Pump-01","EQ-PUMP","5.2"),("Motor-01","EQ-MOTOR","5.2"),("Tank-01","EQ-TANK","5.2")})
        {
            var documented=Table(document,section).Select(r=>r[1]).ToArray();
            That(rules[device].Thresholds.Values.Append(rules[device].Samples).All(documented.Contains),device+" monitoring defaults");
        }
    }

    // Set A was seen while improving the search. Set B was written and measured afterwards, without further changes.
    record Question(string Set,string Kind,[property:System.Text.Json.Serialization.JsonPropertyName("question")] string Text,string[] Expected,string[] Phrasings,string? Device);
    static Question[] Questions()=>JsonSerializer.Deserialize<Question[]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"document-questions.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    static string Citation(string document,string section,int page)=>$"{document} {section.Split(' ')[0]} p{page}";

    // Needs PostgreSQL. Uses its own temporary database, never an existing one.
    public static async Task Database()
    {
        string Setting(string name)=>Environment.GetEnvironmentVariable(name) ?? throw new Exception("Set "+name+".");
        var name="documents_"+Guid.NewGuid().ToString("N");
        var admin=new NpgsqlConnectionStringBuilder(Setting("TELEMETRY_TEST_ADMIN")) {Pooling=false};
        var reader=new NpgsqlConnectionStringBuilder(Setting("TELEMETRY_TEST_READER")) {Pooling=false,Database=name};
        async Task<object?> Sql(string connection,string sql)
        {
            await using var db=new NpgsqlConnection(connection);
            await db.OpenAsync();
            await using var cmd=new NpgsqlCommand(sql,db);
            return await cmd.ExecuteScalarAsync();
        }
        await Sql(admin.ConnectionString,"CREATE DATABASE "+name);
        try
        {
            var own=new NpgsqlConnectionStringBuilder(admin.ConnectionString) {Database=name}.ConnectionString;
            await using(var tool=await Tool.Start(reader.ConnectionString))
                That((await tool.Call(new() {["queries"]=new[]{"pump"}})).GetProperty("error").GetString()!.Contains("Import-EquipmentDocuments.ps1"),"Missing table names the script");
            var passages=ManualReader.ReadAll(Folder);
            await DocumentStore.Import(own,passages);
            const string fingerprint="SELECT md5(string_agg(document||ordinal||section||page||text,'' ORDER BY document,ordinal)) FROM document_sections";
            var first=await Sql(own,fingerprint);
            await DocumentStore.Import(own,passages);
            That(Equals(first,await Sql(own,fingerprint)) && Convert.ToInt32(await Sql(own,"SELECT count(*) FROM document_sections"))==passages.Length,"Repeating the import changes nothing");
            try { await Sql(reader.ConnectionString,"DELETE FROM document_sections"); throw new Exception("Reader could delete documents"); }
            catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.InsufficientPrivilege) {}
            await Protocol(reader.ConnectionString);
            await Evaluate(new DocumentSearch(reader.ConnectionString));
        }
        finally { await Sql(admin.ConnectionString,"DROP DATABASE "+name+" WITH (FORCE)"); }
    }

    // The real MCP server process, as the assistant starts it.
    static async Task Protocol(string reader)
    {
        await using var tool=await Tool.Start(reader);
        // The assistant's argument check needs a type on every parameter.
        That((await tool.Schema()).GetProperty("properties").EnumerateObject().Select(p=>p.Name+p.Value.GetProperty("type")).Count()==3,"Tool schema");
        var found=await tool.Call(new() {["queries"]=new[]{"strainer cover bolt torque"},["device"]="Pump-01"});
        var result=found.GetProperty("results")[0];
        foreach(var field in new[]{"document","title","revision","section","page","text"}) That(result.TryGetProperty(field,out _),"Result field "+field);
        That(found.GetProperty("results").EnumerateArray().All(r=>r.GetProperty("document").GetString() is not ("EQ-MOTOR" or "EQ-TANK")),"Device filter leaves out other equipment");
        That((await tool.Call(new() {["queries"]=new[]{"warranty period"}})) is var none && none.GetProperty("results").GetArrayLength()==0 && none.GetProperty("note").GetString()!.Contains("Nothing relevant"),"No weak matches");
        That((await tool.Call(new() {["queries"]=new[]{"pump limits"},["device"]="Pump-9"})).GetProperty("error").GetString()!.Contains("Pump-02"),"Unknown device lists the known ones");
        foreach(var bad in new Dictionary<string,object?>[]{new() {["queries"]=Array.Empty<string>()},new() {["queries"]=new[]{"a","b","c","d","e"}},new() {["queries"]=new[]{new string('x',201)}},new() {["queries"]=new[]{"pump"},["limit"]=9}})
            That((await tool.Call(bad)).TryGetProperty("error",out _),"Invalid arguments are refused");
        // The longest accepted request, with words that are all different. It used to take over four seconds.
        var longest=Enumerable.Range(0,4).Select(i=>string.Join(' ',Enumerable.Range(0,50).Select(j=>$"{(char)('b'+i)}{j+100}"))[..200].Trim()).ToArray();
        var watch=System.Diagnostics.Stopwatch.StartNew();
        That((await tool.Call(new() {["queries"]=longest,["limit"]=5})).TryGetProperty("results",out _),"The longest request finishes in time");
        That(watch.ElapsedMilliseconds<2000,$"The longest request took {watch.ElapsedMilliseconds} ms");
        That((await tool.Call(new() {["queries"]=new[]{"pump\0 strainer"}})).TryGetProperty("results",out _),"A NUL character is ignored");
        That((await tool.Call(new() {["queries"]=new[]{"'; DROP TABLE document_sections; --","the of and"}})).TryGetProperty("results",out _),"Quotes and stop words are plain text");
    }

    static async Task Evaluate(DocumentSearch search)
    {
        foreach(var set in Questions().GroupBy(q=>q.Set))
        foreach(var single in new[]{true,false})
        {
            var questions=set.ToArray();
            int first=0,any=0,declined=0,largest=0;
            Console.WriteLine($"\nSet {set.Key}, "+(single ? "the question as asked:" : "the question plus a model's three phrasings:"));
            foreach(var q in questions)
            {
                var results=await search.Search(single ? [q.Text] : [q.Text,..q.Phrasings.Take(3)],single ? null : q.Device,3,default);
                largest=Math.Max(largest,results.Sum(r=>r.Text.Length+r.Title.Length+r.Section.Length));
                var cited=results.Select(r=>Citation(r.Document,r.Section,r.Page)).ToArray();
                if(q.Expected.Length==0) { if(cited.Length==0) declined++; else Console.WriteLine($"  WRONGLY ANSWERED {q.Text} -> {string.Join(", ",cited)}"); continue; }
                if(cited.Length>0 && q.Expected.Contains(cited[0])) first++;
                if(cited.Any(q.Expected.Contains)) any++; else Console.WriteLine($"  MISSED ({q.Kind}) {q.Text} -> {(cited.Length==0 ? "nothing" : string.Join(", ",cited))}");
            }
            var supported=questions.Count(q=>q.Expected.Length>0);
            Console.WriteLine($"  Correct document, section and page: first result {first}/{supported}, first three {any}/{supported}. Unsupported questions declined {declined}/{questions.Length-supported}. Largest text {largest} characters.");
            // Floors for later changes, set from the first measured results.
            var (foundFloor,declinedFloor)=(set.Key,single) switch {("A",true)=>(10,6),("A",false)=>(16,6),(_,true)=>(9,6),_=>(17,4)};
            That(largest<2700 && any>=foundFloor && declined>=declinedFloor,"Document search got worse");
        }
    }

    sealed class Tool(McpClient client) : IAsyncDisposable
    {
        public static async Task<Tool> Start(string database)
        {
            var configuration=new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
            return new(await McpClient.CreateAsync(new StdioClientTransport(new() {
                Command="dotnet",Arguments=[Path.Combine(Repository,"src/IoT.McpServer/bin",configuration,"net8.0/IoT.McpServer.dll")],
                EnvironmentVariables=new Dictionary<string,string?> {["IOT_DATA_CONNECTION"]=database},Name="iot-data"
            })));
        }
        public async Task<JsonElement> Schema()=>(await client.ListToolsAsync()).Single(t=>t.Name=="search_documents").JsonSchema;
        public async Task<JsonElement> Call(Dictionary<string,object?> arguments)
        {
            var result=await client.CallToolAsync("search_documents",arguments);
            return JsonSerializer.Deserialize<JsonElement>(result.Content.OfType<TextContentBlock>().Single().Text);
        }
        public ValueTask DisposeAsync()=>client.DisposeAsync();
    }
}
