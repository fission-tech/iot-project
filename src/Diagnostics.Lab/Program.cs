using Diagnostics.Lab;
using IoT.Data;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
using var modelHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(4) };
var model = args.Contains("--evaluate") || args.Contains("--fill-history") ? null : new ChatModel(modelHttp,config);
var cloud = model?.IsCloud == true;
var url = config["Lab:Url"] ?? "http://127.0.0.1:5400";
builder.WebHost.UseUrls(url);
// Otherwise a web page could reach a local server through its own host name (DNS rebinding).
if(string.IsNullOrEmpty(config["AllowedHosts"]) && Uri.TryCreate(url,UriKind.Absolute,out var address) && address.IsLoopback)
    config["AllowedHosts"]="localhost;127.0.0.1;[::1]";
var state = Path.GetFullPath(config["Lab:State"] ?? Path.Combine(builder.Environment.ContentRootPath,"state","diagnostics"));
Directory.CreateDirectory(state);
LabStore IncidentStore()
{
    var incidentStore=new LabStore(Path.Combine(state,"pump-incidents.db"));
    incidentStore.InitializeIncidents();
    return incidentStore;
}
if(args.Contains("--fill-history")) { await HistoryFill.FromConfig(config,IncidentStore()); return; }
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
var pollSeconds=config.GetValue("Lab:Monitoring:PollSeconds",5);
LabStore? incidents=null;
var guideDirectory=Path.Combine(AppContext.BaseDirectory,"LiveGuides");
if(monitorEnabled)
{
    if(pollSeconds is <1 or >60) throw new InvalidOperationException("Monitoring PollSeconds must be 1–60.");
    incidents=IncidentStore();
    incidents.AddDefaultTriggers(Triggers.Defaults(config.GetSection("Lab:Monitoring:Devices")));
    var guides=DeviceRules.Load(new ConfigurationBuilder().Build()).ToDictionary(rule=>rule.Device,
        rule=>File.ReadAllText(Path.Combine(guideDirectory,rule.GuideFile)));
    var sensing=new SensingQueries(registry,config["Lab:Historian"]!);
    var usual=new UsualRanges(sensing,incidents);
    builder.Services.AddSingleton(services=>new DeviceMonitor(telemetry!,sensing,usual,incidents,
        new DeviceInvestigator(telemetry!,sensing,usual,incidents,model!,guides,services.GetRequiredService<ILogger<DeviceInvestigator>>()),
        new Scout(telemetry!,sensing,usual,incidents,model!,services.GetRequiredService<ILogger<Scout>>()),
        pollSeconds,services.GetRequiredService<ILogger<DeviceMonitor>>()));
    builder.Services.AddHostedService(services=>services.GetRequiredService<DeviceMonitor>());
}
var assistant = new Assistant(store,diagnostics,manuals,model!,demo,config["Lab:Historian"]);
var app = builder.Build();
var serverPath=config["Lab:McpServerPath"] ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../IoT.McpServer/bin/Debug/net8.0/IoT.McpServer.dll"));
var agent=local ? new ToolAgent(model!,serverPath,config["Lab:Historian"]!,
    app.Services.GetRequiredService<ILogger<ToolAgent>>(),config.GetValue("Lab:TurnTimeoutSeconds",120),
    Path.Combine(state,"pump-incidents.db")) : null;
using var agentBusy=new SemaphoreSlim(1);
SensingApi.RefuseCrossSite(app);
app.UseDefaultFiles();
app.UseStaticFiles();
if(telemetry is not null) DataApi.Map(app,telemetry);
EquipmentDocuments.Map(app);
if(incidents is not null)
{
    SensingApi.Map(app,telemetry!,incidents,app.Services.GetRequiredService<DeviceMonitor>(),pollSeconds);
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
        if(review.Decision is not ("approved" or "corrected" or "rejected") || note.Length>1000 ||
            review.Decision!="approved" && note.Length==0)
            return Results.BadRequest(new {error="Approve the report, or correct or reject it with a reason of up to 1,000 characters."});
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
        app.Logger.LogWarning("No answer: the model or MCP server was unavailable, timed out or returned an invalid response ({Kind} {Status}).",e.GetType().Name,(int?)(e as HttpRequestException)?.StatusCode);
        return Results.Json(new { error="I could not get an answer this time. Please try again in a minute." },statusCode:503);
    }
    finally { if(local)agentBusy.Release(); }
});
app.Run();

bool Valid(int run,int minute)=>run >= 1 && run <= trials.Length && minute is >=0 && minute <80;
record NewChat(int Run,int Minute);
record Question(string Text,bool Live=false);
