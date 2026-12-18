using Diagnostics.Lab;
using IoT.Data;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
if(args.Contains("--seed-local")) { await SeedHistory.Run(config); return; }
builder.WebHost.UseUrls(config["Lab:Url"] ?? "http://127.0.0.1:5400");
var state = Path.GetFullPath(config["Lab:State"] ?? Path.Combine(builder.Environment.ContentRootPath,"state","diagnostics"));
Directory.CreateDirectory(state);
var seed = config.GetValue("Lab:Seed",7261);
var local = config.GetValue<bool>("Lab:LocalTelemetry");
var trials = local ? Array.Empty<Trial>() : Simulation.Generate(seed).ToArray();
var store = new LabStore(Path.Combine(state,local ? "local-chats.db" : "lab.db"));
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
using var model = new HttpClient { BaseAddress=new Uri(config["Lab:ModelUrl"] ?? "http://127.0.0.1:11439"),Timeout=TimeSpan.FromMinutes(4) };
using var demo = new HttpClient { BaseAddress=new Uri(config["Lab:DemoUrl"] ?? "http://127.0.0.1:5200"),Timeout=TimeSpan.FromSeconds(3) };
using var registry = new HttpClient { BaseAddress=new Uri("http://127.0.0.1:15300"), Timeout=TimeSpan.FromSeconds(3) };
async Task<LiveContext.Reading[]?> Latest(CancellationToken ct)
{
    try { return await LiveContext.Local(registry, config["Lab:Historian"]!, ct); }
    catch (Exception e) when (e is HttpRequestException or JsonException or Npgsql.NpgsqlException or TimeoutException
        || e is TaskCanceledException && !ct.IsCancellationRequested) { return null; }
}
var assistant = new Assistant(store,diagnostics,manuals,model,config["Lab:Model"] ?? "lab-model",demo,config["Lab:Historian"]);
var app = builder.Build();
var serverPath=config["Lab:McpServerPath"] ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../IoT.McpServer/bin/Debug/net8.0/IoT.McpServer.dll"));
var agent=local ? new ToolAgent(model,config["Lab:Model"]??"lab-model",serverPath,config["Lab:Historian"]!,
    app.Services.GetRequiredService<ILogger<ToolAgent>>(),config.GetValue("Lab:TurnTimeoutSeconds",120)) : null;
using var agentBusy=new SemaphoreSlim(1);
app.UseDefaultFiles();
app.UseStaticFiles();
if(local) DataApi.Map(app,new TelemetryQueries(registry,config["Lab:Historian"]!));
if (local) app.MapGet("/api/local-readings", async (CancellationToken ct) =>
    await Latest(ct) is { } rows ? Results.Ok(rows)
    : Results.Json(new { error="Local registry or Historian unavailable." },statusCode:503));
if(local) app.MapGet("/api/local-history",async (string device,string origin,CancellationToken ct)=>
{
    try { return Results.Ok(await LiveContext.History(config["Lab:Historian"]!,device,origin,ct)); }
    catch(ArgumentException e) { return Results.BadRequest(new {error=e.Message}); }
    catch(Exception e) when(e is Npgsql.NpgsqlException or TimeoutException) {
        return Results.Json(new {error="Historian unavailable."},statusCode:503);
    }
});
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
    catch (Exception e) when (e is HttpRequestException or InvalidDataException or JsonException or KeyNotFoundException or IOException or ModelContextProtocol.McpException
        || e is OperationCanceledException && !ct.IsCancellationRequested)
    {
        return Results.Json(new { error="Local model or MCP server unavailable, timed out or returned an invalid response. Retry after checking local services." },statusCode:503);
    }
    finally { if(local)agentBusy.Release(); }
});
app.Run();

bool Valid(int run,int minute)=>run >= 1 && run <= trials.Length && minute is >=0 && minute <80;
record NewChat(int Run,int Minute);
record Question(string Text,bool Live=false);
