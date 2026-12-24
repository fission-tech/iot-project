using System.Net;
using System.Text;
using System.Text.Json;
using Diagnostics.Lab;
using IoT.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Sample=IoT.Data.TelemetryQueries.DeviceObservation;
using static Expect;

static class IncidentChecks
{
    static readonly DeviceRule[] Rules=DeviceRules.Load(new ConfigurationBuilder().Build());
    static DeviceRule Rule(string device)=>Rules.Single(r=>r.Device==device);

    // The scripted model asks for the guide, then answers. A null answer fails with HTTP 500.
    internal sealed class Model : HttpMessageHandler
    {
        public string? Answer;
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;
            if(Answer is null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            var body=request.Content!.ReadAsStringAsync(ct).Result;
            object message=body.Contains("\"tool_choice\":\"required\"") ?
                new {content=(string?)null,tool_calls=new[] {new {id="call-"+Calls,type="function",function=new {name="read_device_guide",arguments="{}"}}}} :
                new {content=Answer};
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content=new StringContent(JsonSerializer.Serialize(new {choices=new[] {new {message}}}),Encoding.UTF8,"application/json") });
        }
    }
    // The registry is the generated fleet. The database is unreachable, so nothing here depends on it.
    sealed class Registry : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
            Content=new StringContent(JsonSerializer.Serialize(Scorecard.Fleet,new JsonSerializerOptions(JsonSerializerDefaults.Web)),Encoding.UTF8,"application/json") });
    }
    static string Answer(string? outcome)=>JsonSerializer.Serialize(new {outcome,hypothesis="H",alternative="A",uncertainty="U",check="C"});

    internal static (DeviceMonitor Monitor,Scout Scout) Services(LabStore store,HttpMessageHandler handler,string database="Host=127.0.0.1;Port=1;Timeout=1")
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {["Lab:ModelProvider"]="local"}).Build();
        var registry=new HttpClient(new Registry()) {BaseAddress=new Uri("http://registry.test")};
        var data=new TelemetryQueries(registry,database);
        var sensing=new SensingQueries(registry,database);
        var usual=new UsualRanges(sensing,store);
        var model=new ChatModel(new HttpClient(handler),config);
        var scout=new Scout(data,sensing,usual,store,model,NullLogger<Scout>.Instance);
        return (new(data,sensing,usual,store,new(data,sensing,usual,store,model,Rules.ToDictionary(r=>r.Device,_=>"Guide"),NullLogger<DeviceInvestigator>.Instance),
            scout,5,NullLogger<DeviceMonitor>.Instance),scout);
    }
    static DeviceMonitor Monitor(LabStore store,Model model)=>Services(store,model).Monitor;

    internal static LabStore Store(string path) { var store=new LabStore(path); store.InitializeIncidents(); return store; }

    // Live equipment behaviour through the real rules, one 10-second sample at a time.
    sealed class Plant(string device,DeviceMonitor monitor)
    {
        public readonly LabFleet.Model Model=new(LabFleet.Devices.Single(d=>d.Id==device));
        readonly List<Sample> samples=[];
        DateTime time=new(2026,12,1,0,0,0,DateTimeKind.Utc);
        // The equipment carries on while the monitor sees nothing, as during a restart.
        public void Unobserved(int steps,LabFleet.Settings settings)
        {
            Model.Control=settings;
            for(int i=0;i<steps;i++) Model.Advance();
            time=time.AddSeconds(10*steps);
            samples.Clear();
        }
        public void Run(int steps,LabFleet.Settings settings,double drift=0)
        {
            Model.Control=settings;
            for(int i=0;i<steps;i++)
            {
                Model.Ambient+=drift;
                var values=Model.Advance();
                samples.Add(new(time=time.AddSeconds(10),Model.Device.Metrics.Zip(values).ToDictionary(x=>x.First.Name,x=>(double?)x.Second)));
                if(samples.Count>=Rule(device).Samples) monitor.Apply(Rule(device),samples.TakeLast(Rule(device).Samples).ToArray());
            }
        }
    }

    public static async Task Run(string directory)
    {
        Rulesets(directory);
        await Retry(directory);
        Migration(directory);
        Reviews(directory);
    }

    static void Rulesets(string directory)
    {
        var store=Store(Path.Combine(directory,"rules.db"));
        var monitor=Monitor(store,new());
        DeviceIncident[] For(string device)=>store.Incidents(device);

        var pump=new Plant("Pump-01",monitor);
        pump.Run(60,new(50)); pump.Run(30,new(85)); pump.Run(30,new(20));
        That(For("Pump-01").Length==0,"Load changes are not pump faults");
        pump.Run(30,new(60,Scenario:"restriction",Severity:70));
        That(For("Pump-01") is [{ RecoveredUtc:null }],"Restriction opens one incident");
        pump.Run(30,new(60));
        That(For("Pump-01") is [{ RecoveredUtc:not null }],"Restriction recovers");

        // Fixed at steady load. The temperature drifts with the weather, far below the rule's normal-operation spread.
        var motor=new Plant("Motor-01",monitor);
        motor.Run(60,new(30)); motor.Run(2,new(30,Scenario:"frozen-sensor")); motor.Run(12,new(80,Scenario:"frozen-sensor"));
        That(For("Motor-01") is [{ RecoveredUtc:null }],"Frozen motor sensor opens one incident");
        motor.Run(120,new(80,Scenario:"frozen-sensor"),0.01);
        That(For("Motor-01") is [{ RecoveredUtc:null }],"Incident stays open while the sensor is frozen, even at steady load");
        motor.Run(3,new(80));
        motor.Run(3,new(80),0.001);
        That(For("Motor-01") is [{ RecoveredUtc:not null }],"Incident closes when the sensor is fixed at steady load");
        motor.Run(60,new(80)); motor.Run(2,new(80,Scenario:"frozen-sensor")); motor.Run(12,new(30,Scenario:"frozen-sensor"));
        That(For("Motor-01").Length==2,"A second frozen-sensor fault is reported separately");

        var tank=new Plant("Tank-01",monitor);
        tank.Run(20,new(50)); tank.Run(2,new(80,Scenario:"frozen-sensor")); tank.Run(8,new(80,Scenario:"frozen-sensor"));
        That(For("Tank-01") is [{ RecoveredUtc:null }],"Frozen level opens one incident");
        tank.Run(20,new(50));
        That(For("Tank-01") is [{ RecoveredUtc:not null }],"Frozen level closes with balanced flow");

        // Repaired between observations. The samples afterwards are steady, so only the move from the frozen value shows recovery.
        store=Store(Path.Combine(directory,"gap.db"));
        monitor=Monitor(store,new());
        motor=new Plant("Motor-01",monitor);
        motor.Run(60,new(30)); motor.Run(2,new(30,Scenario:"frozen-sensor")); motor.Run(12,new(80,Scenario:"frozen-sensor"));
        motor.Unobserved(60,new(80,Scenario:"frozen-sensor")); motor.Run(6,new(80,Scenario:"frozen-sensor"));
        That(For("Motor-01") is [{ RecoveredUtc:null }],"An unobserved period does not close a frozen motor incident");
        motor.Unobserved(60,new(80)); motor.Run(6,new(80));
        That(For("Motor-01") is [{ RecoveredUtc:not null }],"Motor repaired between observations closes at steady load");
        tank=new Plant("Tank-01",monitor);
        tank.Run(20,new(50)); tank.Run(8,new(80,Scenario:"frozen-sensor"));
        tank.Unobserved(5,new(50)); tank.Run(6,new(50));
        That(For("Tank-01") is [{ RecoveredUtc:not null }],"Tank repaired between observations closes with balanced flow");
        Sample[] At(double temperature)=>[new(DateTime.UnixEpoch,new() {["Temperature"]=temperature})];
        var released=Rule("Motor-01").Released!;
        That(!released(At(40),At(40.3)) && !released(At(40),At(39.7)) && released(At(40),At(40.6)),"Small sensor noise does not count as recovery");
        Console.WriteLine("PASS: detection, recovery at steady load and repeated faults for pump, motor and tank.");
    }

    static async Task Retry(string directory)
    {
        var path=Path.Combine(directory,"retry.db");
        var store=Store(path);
        var time=new DateTime(2026,12,1,0,0,0,DateTimeKind.Utc);
        var rule=Rule("Pump-01");
        IncidentEvidence Evidence(DateTime at)=>new([new(at,new() {["Flow"]=40,["OutletPressure"]=6,["Load"]=60,["Running"]=1})],[],at,
            Signals:rule.Signals,Thresholds:rule.Thresholds);
        var id=store.OpenIncident(rule,Evidence(time))!.Value;
        var model=new Model();
        That(await Monitor(store,model).InvestigateNext(time,default),"A new incident is due at once");
        That(store.Incidents() is [{ ModelDraft:false,Investigation:"pending",Attempts:1 }],"A failed investigation stays pending");
        That(!await Monitor(store,model).InvestigateNext(time.AddSeconds(59),default),"It waits before retrying");

        // A new store and monitor stand in for a restarted application.
        SqliteConnection.ClearAllPools();
        store=Store(path);
        model.Answer=Answer(null);
        That(await Monitor(store,model).InvestigateNext(time.AddMinutes(1),default) && store.Incidents()[0] is { ModelDraft:false,Attempts:2 },"A report without an outcome is refused");
        model.Answer=Answer("inconclusive");
        That(await Monitor(store,model).InvestigateNext(time.AddMinutes(6),default),"It resumes after a restart");
        var done=store.Incidents()[0];
        That(done is { ModelDraft:true,Investigation:"done",Outcome:"inconclusive",Attempts:3,NextAttemptUtc:null } &&
            done.Report.StartsWith("Outcome. Inconclusive.") && done.Evidence.Tools is [{ Name:"read_device_guide",Error:false }],"An inconclusive report is saved with its evidence");
        That(!await Monitor(store,model).InvestigateNext(time.AddDays(9),default),"A finished investigation does not run again");

        store.RecoverIncident(rule.Device,rule.Pattern,time.AddHours(1));
        time=time.AddDays(1);
        store.OpenIncident(rule,Evidence(time));
        model.Answer=null;
        var tries=0;
        for(var now=time;now<time.AddDays(3);now=now.AddMinutes(1)) if(await Monitor(store,model).InvestigateNext(now,default)) tries++;
        That(tries==8 && store.Incidents()[0] is { Investigation:"failed",Attempts:8,NextAttemptUtc:null },"Retries are bounded and end visibly");

        time=time.AddDays(5);
        store.RecoverIncident(rule.Device,rule.Pattern,time);
        id=store.OpenIncident(rule,Evidence(time.AddHours(1)))!.Value;
        That(store.ReviewIncident(id,"rejected","Planned test",false) && !await Monitor(store,model).InvestigateNext(time.AddDays(1),default) &&
            store.Incidents()[0] is { Investigation:"cancelled",NextAttemptUtc:null },"A review cancels the pending investigation");
        store.SaveInvestigation(id,Evidence(time.AddHours(1)),new("Late report","likely_fault"));
        That(store.Incidents()[0] is { Investigation:"cancelled",ModelDraft:false,Outcome:null } reviewed && reviewed.Report==rule.EvidenceReport,"A late answer does not replace a reviewed report");
        using var cancelled=new CancellationTokenSource();
        store.RecoverIncident(rule.Device,rule.Pattern,time.AddHours(2));
        store.OpenIncident(rule,Evidence(time.AddHours(3)));
        cancelled.Cancel();
        try { await Monitor(store,model).InvestigateNext(time.AddDays(1),cancelled.Token); That(false,"Shutdown must stop the investigation"); }
        catch(OperationCanceledException) {}
        That(store.Incidents()[0] is { Investigation:"pending",Attempts:0 },"Shutdown does not use up an attempt");
        Console.WriteLine("PASS: saved investigations, retry after restart, bounded attempts, required outcome and shutdown.");
    }

    static void Migration(string directory)
    {
        var path=Path.Combine(directory,"old.db");
        using(var db=new SqliteConnection("Data Source="+path))
        {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="""
                CREATE TABLE device_incidents(
                    id INTEGER PRIMARY KEY, device TEXT NOT NULL, pattern TEXT NOT NULL, started TEXT NOT NULL,
                    recovered TEXT, evidence TEXT NOT NULL, report TEXT NOT NULL, model_draft INTEGER NOT NULL DEFAULT 0,
                    decision TEXT, note TEXT, reviewed TEXT, UNIQUE(device,pattern,started));
                INSERT INTO device_incidents(device,pattern,started,evidence,report)
                VALUES('Motor-01','Possible frozen motor temperature','2026-12-01T00:00:00.0000000Z','{"samples":[],"previousReviews":[],"signals":{}}','Old report');
                PRAGMA user_version=1;
                """;
            cmd.ExecuteNonQuery();
        }
        var store=Store(path);
        store.InitializeIncidents();
        That(store.Incidents() is [{ Report:"Old report",Investigation:null,Origin:"live" }] && store.DueInvestigations(DateTime.UtcNow).Length==0,
            "Existing incidents survive the upgrade and are not investigated again");
        Console.WriteLine("PASS: existing incident database upgrade.");
    }

    static void Reviews(string directory)
    {
        var store=Store(Path.Combine(directory,"reviews.db"));
        var rule=Rule("Pump-01");
        var start=new DateTime(2025,12,22,0,0,0,DateTimeKind.Utc);
        foreach(var fault in YearHistory.Faults(start).Where(f=>f.Report is not null))
        {
            bool Add()=>store.AddPastIncident(fault.Device,fault.Report!,fault.Start,fault.End,new([],[],Signals:rule.Signals));
            That(Add() && !Add(),"Past incidents are added once");
        }
        That(YearHistory.Faults(start.AddDays(1)).Where(f=>f.Report is not null).All(f=>
            !store.AddPastIncident(f.Device,f.Report!,f.Start,f.End,new([],[],Signals:rule.Signals))),"A year with another start date does not repeat past incidents");
        var past=store.IncidentReviews("Pump-01",rule.Pattern);
        That(past is [{ Decision:"corrected",Report:"",Origin:"generated" },{ Decision:"approved" }],"Past reviews reach later investigations");
        That(store.Incidents().All(i=>i is { Origin:"generated",ModelDraft:false,RecoveredUtc:not null }),"Past incidents are labelled");

        var time=new DateTime(2026,12,1,0,0,0,DateTimeKind.Utc);
        var id=store.OpenIncident(rule,new([new(time,new())],[],time,Signals:rule.Signals))!.Value;
        That(store.Incidents()[0].Id==id,"An open live incident is listed first");
        That(store.ReviewIncident(id,"rejected","Valve test",false),"A report can be rejected");
        That(store.IncidentReviews("Pump-01",rule.Pattern)[0] is { Decision:"rejected",Note:"Valve test",Report:"" },
            "A rejection is evidence, without repeating the wrong report");
        Console.WriteLine("PASS: past incidents, rejection and review evidence.");
    }
}
