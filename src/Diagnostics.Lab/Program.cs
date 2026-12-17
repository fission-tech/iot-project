using Diagnostics.Lab;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
builder.WebHost.UseUrls(config["Lab:Url"] ?? "http://127.0.0.1:5400");
var state = Path.GetFullPath(config["Lab:State"] ?? Path.Combine(builder.Environment.ContentRootPath,"state","diagnostics"));
Directory.CreateDirectory(state);
var seed = config.GetValue("Lab:Seed",7261);
var trials = Simulation.Generate(seed).ToArray();
var store = new LabStore(Path.Combine(state,"lab.db"));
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
var assistant = new Assistant(store,diagnostics,manuals,model,config["Lab:Model"] ?? "lab-model",demo,config["Lab:Historian"]);
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/runs",()=>trials.Select(t=>new { t.Episode.Id,t.Episode.Asset,t.Episode.Start }));
app.MapGet("/api/report/{run:int}/{minute:int}",(int run,int minute)=>Valid(run,minute)
    ? Results.Ok(diagnostics.Report(store.Read(run,minute),minute)) : Results.BadRequest());
app.MapGet("/api/manuals",(string q)=>manuals.Search(q));
app.MapGet("/manuals/{id}",(string id)=> id is "PU-40" or "FL-20" or "FT-12" or "GW-10" or "SYS-ARCH" or "SYS-BROKER"
    ? Results.File(Path.Combine(AppContext.BaseDirectory,"Manuals",id+".md"),"text/plain; charset=utf-8") : Results.NotFound());
app.MapGet("/api/chats",()=>store.Threads());
app.MapPost("/api/chats",(NewChat request)=>Valid(request.Run,request.Minute)
    ? Results.Ok(store.Create(request.Run,request.Minute)) : Results.BadRequest());
app.MapGet("/api/chats/{id}",(string id)=>store.Threads(id).FirstOrDefault() is { } chat
    ? Results.Ok(new { chat,messages=store.History(id) }) : Results.NotFound());
app.MapPost("/api/chats/{id}/messages",async (string id,Question request,CancellationToken ct)=>
{
    if (store.Threads(id).FirstOrDefault() is not { } chat) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length>2000) return Results.BadRequest();
    var history = store.History(id);
    try
    {
        var answer = await assistant.Answer(chat,history,request.Text,request.Live,ct);
        return store.Append(id,history.Count,request.Text,answer) ? Results.Ok(new { answer })
            : Results.Conflict(new { error="Another turn completed. Reload the conversation and retry." });
    }
    catch (Exception e) when (e is HttpRequestException or InvalidDataException or JsonException or KeyNotFoundException
        || e is TaskCanceledException && !ct.IsCancellationRequested)
    {
        return Results.Json(new { error="Local model unavailable or returned an invalid response. Start the model server and retry." },statusCode:503);
    }
});
app.Run();

static bool Valid(int run,int minute)=>run is >=1 and <=Simulation.Count && minute is >=0 and <80;
record NewChat(int Run,int Minute);
record Question(string Text,bool Live=false);
