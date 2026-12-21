using Diagnostics.Lab;
using IoT.Data;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
if(args.Contains("--seed-local")) { await SeedHistory.Run(config); return; }
using var modelHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(4) };
var model = args.Contains("--evaluate") ? null : new ChatModel(modelHttp,config);
var cloud = model?.IsCloud == true;
builder.WebHost.UseUrls(config["Lab:Url"] ?? "http://127.0.0.1:5400");
var state = Path.GetFullPath(config["Lab:State"] ?? Path.Combine(builder.Environment.ContentRootPath,"state","diagnostics"));
Directory.CreateDirectory(state);
var seed = config.GetValue("Lab:Seed",7261);
var local = config.GetValue<bool>("Lab:LocalTelemetry");
var trials = local ? Array.Empty<Trial>() : Simulation.Generate(seed).ToArray();
var databaseName = local ? "local-chats" : "lab";
var store = new LabStore(Path.Combine(state,databaseName+(cloud ? "-groq.db" : ".db")));
store.Initialize(seed,trials);
var diagnostics = new Diagnostics.Lab.Diagnostics(trials.Take(Simulation.TrainingCount));
var manuals = new ManualIndex(Path.Combine(AppContext.BaseDirectory,"Manuals"));
if (args.Contains("--evaluate"))
{
    Console.WriteLine(JsonSerializer.Serialize(diagnostics.Evaluate(trials,store)));
    return;
}
if (config.GetValue<int?>("Lab:ReplayRun") is int replay)
{
    if (replay < 1 || replay > trials.Length) throw new ArgumentOutOfRangeException("Lab:ReplayRun");
    builder.Services.AddHostedService(_=>new Replay(trials[replay-1].Episode,config.GetValue("Lab:ModbusPort",15020),
        Math.Clamp(config.GetValue("Lab:SecondsPerMinute",3),1,60)));
}
using var demo = new HttpClient { BaseAddress=new Uri(config["Lab:DemoUrl"] ?? "http://127.0.0.1:5200"),Timeout=TimeSpan.FromSeconds(3) };
using var registry = new HttpClient { BaseAddress=new Uri("http://127.0.0.1:15300"), Timeout=TimeSpan.FromSeconds(3) };
var telemetry=local ? new TelemetryQueries(registry,config["Lab:Historian"]!) : null;
var monitorEnabled=local && config.GetValue("Lab:Monitoring:Enabled",config.GetValue("Lab:PumpMonitor",true));
var rules=monitorEnabled ? DeviceRules.Load(config.GetSection("Lab:Monitoring:Devices")) : [];
var pollSeconds=config.GetValue("Lab:Monitoring:PollSeconds",5);
LabStore? incidents=null;
var guideDirectory=Path.Combine(AppContext.BaseDirectory,"LiveGuides");
if(monitorEnabled)
{
    if(pollSeconds is <1 or >60) throw new InvalidOperationException("Monitoring PollSeconds must be 1–60.");
    incidents=new LabStore(Path.Combine(state,"pump-incidents.db"));
    incidents.InitializeIncidents();
    var guides=rules.Select(rule=>rule.GuideFile).Distinct().ToDictionary(file=>file,
        file=>File.ReadAllText(Path.Combine(guideDirectory,file)));
    if(rules.Length>0)
        builder.Services.AddHostedService(services=>new DeviceMonitor(telemetry!,incidents,
            new DeviceInvestigator(telemetry!,incidents,model!,guides,services.GetRequiredService<ILogger<DeviceInvestigator>>()),
            rules,pollSeconds,services.GetRequiredService<ILogger<DeviceMonitor>>()));
}
var assistant = new Assistant(store,diagnostics,manuals,model!,demo,config["Lab:Historian"]);
var app = builder.Build();
var serverPath=config["Lab:McpServerPath"] ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../IoT.McpServer/bin/Debug/net8.0/IoT.McpServer.dll"));
var agent=local ? new ToolAgent(model!,serverPath,config["Lab:Historian"]!,
    app.Services.GetRequiredService<ILogger<ToolAgent>>(),config.GetValue("Lab:TurnTimeoutSeconds",120)) : null;
using var agentBusy=new SemaphoreSlim(1);
app.UseDefaultFiles();
app.UseStaticFiles();
if(telemetry is not null) DataApi.Map(app,telemetry);
if(incidents is not null)
{
    app.MapGet("/api/monitoring",()=>new {pollSeconds,devices=rules.Select(r=>new {r.Device,r.Pattern,r.Samples,r.Thresholds})});
    app.MapGet("/api/incidents",()=>incidents.Incidents());
    app.MapGet("/api/pump-incidents",()=>incidents.Incidents("Pump-01"));
    app.MapGet("/guides/{device}",(string device)=>
    {
        var file=device.ToLowerInvariant() switch {
            "pump-01" or "pump-02"=>"Pump-01.md","motor-01"=>"Motor-01.md","tank-01"=>"Tank-01.md",_=>null
        };
        return file is null ? Results.NotFound() : Results.File(Path.Combine(guideDirectory,file),"text/plain; charset=utf-8");
    });
    app.MapPost("/api/incidents/{id:long}/review",(long id,IncidentReview review)=>Review(id,review));
    app.MapPost("/api/pump-incidents/{id:long}/review",(long id,IncidentReview review)=>Review(id,review,"Pump-01"));

    IResult Review(long id,IncidentReview review,string? device=null)
    {
        var note=review.Note?.Trim()??"";
        if(review.ExpectedModelDraft is not bool expectedModelDraft)
            return Results.BadRequest(new {error="Reload the report before reviewing it."});
        if(review.Decision is not ("approved" or "corrected") || note.Length>1000 ||
            review.Decision=="corrected" && note.Length==0)
            return Results.BadRequest(new {error="Approve the report or enter a correction of up to 1,000 characters."});
        return incidents.ReviewIncident(id,review.Decision,note,expectedModelDraft,device) ? Results.Ok(new {saved=true}) :
            Results.Conflict(new {error="This report changed, was already reviewed, or is unavailable. Check the latest report."});
    }
}
app.MapGet("/api/runs",()=>trials.Select(t=>new { t.Episode.Id,t.Episode.Asset,t.Episode.Start }));
app.MapGet("/api/report/{run:int}/{minute:int}",(int run,int minute)=>Valid(run,minute)
    ? Results.Ok(diagnostics.Report(store.Read(run,minute),minute)) : Results.BadRequest());
app.MapGet("/api/manuals",(string q)=>manuals.Search(q));
app.MapGet("/manuals/{id}",(string id)=> id is "PU-40" or "FL-20" or "FT-12" or "GW-10" or "SYS-ARCH" or "SYS-BROKER"
    ? Results.File(Path.Combine(AppContext.BaseDirectory,"Manuals",id+".md"),"text/plain; charset=utf-8") : Results.NotFound());
app.MapGet("/api/chats",()=>store.Threads());
app.MapPost("/api/chats",(NewChat request)=>local ? Results.Ok(store.Create(0,0)) : Valid(request.Run,request.Minute)
    ? Results.Ok(store.Create(request.Run,request.Minute)) : Results.BadRequest());
app.MapGet("/api/chats/{id}",(string id)=>store.Threads(id).FirstOrDefault() is { } chat
    ? Results.Ok(new { chat,messages=store.History(id),evidence=store.ToolDetails(id) }) : Results.NotFound());
app.MapPost("/api/chats/{id}/messages",async (string id,Question request,CancellationToken ct)=>
{
    if (store.Threads(id).FirstOrDefault() is not { } chat) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length>2000) return Results.BadRequest();
    if (!local && cloud && request.Live)
        return Results.BadRequest(new { error="Uncheck the optional live observation snapshot to use cloud replay." });
    var history = store.History(id);
    if(local && !await agentBusy.WaitAsync(0,ct))return Results.Conflict(new {error="Another local answer is being generated. Retry when it finishes."});
    try
    {
        AgentReply? evidence=null;
        if(agent is not null) evidence=await agent.Answer(request.Text,store.Evidence(id).TakeLast(2).Select(e=>e.Messages).ToArray(),ct);
        var answer=evidence?.Answer ?? await assistant.Answer(chat,history,request.Text,request.Live,ct);
        return store.Append(id,history.Count,request.Text,answer,evidence) ? Results.Ok(new { answer })
            : Results.Conflict(new { error="Another turn completed. Reload the conversation and retry." });
    }
    catch (GroqRequestException e)
    {
        return Results.Json(new { error=e.Message },statusCode:e.Status);
    }
    catch (Exception e) when (e is HttpRequestException or InvalidDataException or JsonException or KeyNotFoundException or IOException or ModelContextProtocol.McpException
        || e is OperationCanceledException && !ct.IsCancellationRequested)
    {
        return Results.Json(new { error="Model or MCP server unavailable, timed out or returned an invalid response. Retry after checking the configured services." },statusCode:503);
    }
    finally { if(local)agentBusy.Release(); }
});
app.Run();

bool Valid(int run,int minute)=>run >= 1 && run <= trials.Length && minute is >=0 && minute <80;
record NewChat(int Run,int Minute);
record Question(string Text,bool Live=false);
