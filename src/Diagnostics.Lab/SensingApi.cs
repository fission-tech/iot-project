using IoT.Data;

namespace Diagnostics.Lab;

static class SensingApi
{
    // Same rule as the simulator: a page from another site must not change anything here.
    public static void RefuseCrossSite(WebApplication app)=>app.Use(async (context,next)=>
    {
        if(context.Request.Method is not ("GET" or "HEAD") && context.Request.Headers.Origin is { Count:>0 } origin &&
            origin.ToString()!=$"{context.Request.Scheme}://{context.Request.Host}") { context.Response.StatusCode=403; return; }
        await next();
    });

    public static void Map(WebApplication app,TelemetryQueries data,LabStore store,DeviceMonitor monitor,int pollSeconds)
    {
        app.MapGet("/api/monitoring",()=>new {pollSeconds,health=monitor.Health,
            triggers=store.AllTriggers().Select(t=>new {trigger=t,status=monitor.Status(t.Id)})});
        app.MapGet("/api/alerts",()=>store.OpenIncidents());
        app.MapPost("/api/incidents/{id:long}/acknowledge",(long id)=>store.Acknowledge(id) ? Results.Ok(new {saved=true}) :
            Results.Conflict(new {error="This incident is already acknowledged or closed."}));
        app.MapGet("/api/scout",()=>store.ScoutRuns());
        app.MapPost("/api/scout/review",()=>store.QueueScout("Review now",Triggers.AllDevices,null,DateTime.UtcNow) is { } id ? Results.Accepted(null,new {id}) :
            Results.Conflict(new {error="A review is already waiting or running."}));
        app.MapPost("/api/triggers",(TriggerInput input,CancellationToken ct)=>Save(new(0,input.Name?.Trim() ?? "",input.Device ?? "",input.Kind ?? "",
            string.IsNullOrEmpty(input.Metric) ? null : input.Metric,input.Settings ?? new(),input.ForSeconds ?? 0,input.Severity ?? "",input.Enabled ?? true),ct));
        app.MapPut("/api/triggers/{id:long}",(long id,TriggerInput input,CancellationToken ct)=>
            store.AllTriggers().FirstOrDefault(t=>t.Id==id) is not { } old ? Task.FromResult(Results.NotFound()) :
            // Turning a trigger off must work even when the registry is down or its device is gone.
            input is { Enabled:false,Settings:null } ? Task.FromResult(Update(old with { Enabled=false })) :
            Save(old with { Settings=input.Settings ?? old.Settings,ForSeconds=input.ForSeconds ?? old.ForSeconds,Severity=input.Severity ?? old.Severity,Enabled=input.Enabled ?? old.Enabled },ct));

        IResult Update(Trigger trigger) { store.UpdateTrigger(trigger); return Results.Ok(new {trigger.Id}); }
        async Task<IResult> Save(Trigger trigger,CancellationToken ct)
        {
            try
            {
                trigger=Triggers.Validate(trigger,await data.Inventory(ct));
                if(trigger.Id!=0) return Update(trigger);
                return store.AddTrigger(trigger) is { } id ? Results.Ok(new {id}) :
                    Results.Conflict(new {error="Another trigger that covers this device already has this name."});
            }
            catch(ArgumentException e) { return Results.BadRequest(new {error=e.Message}); }
            catch(Exception e) when(e is HttpRequestException or System.Text.Json.JsonException || e is OperationCanceledException && !ct.IsCancellationRequested)
            { return Results.Json(new {error="The device registry is unavailable, so the trigger could not be checked. Nothing was saved."},statusCode:503); }
        }
    }
}
