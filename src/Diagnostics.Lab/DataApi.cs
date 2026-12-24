using System.Text.Json;
using Npgsql;
using IoT.Data;

namespace Diagnostics.Lab;

static class DataApi
{
    public static void Map(WebApplication app,TelemetryQueries data)
    {
        // All routes are GET-only. Dependency errors never expose connection strings.
        app.MapGet("/api/data/{operation}",async (string operation,HttpRequest request,CancellationToken ct)=>
        {
            string? Optional(string key)=>request.Query[key].Count>0 ? request.Query[key].ToString() : null;
            string Required(string key)=>Optional(key) is { Length: >0 } value ? value : throw new ArgumentException($"Missing {key}.");
            try
            {
                if(Optional("node") is { } node && node!=TelemetryQueries.Node)
                    return Results.NotFound(new {error="Gateway is not configured for this local data service."});
                object result;
                switch(operation)
                {
                    case "devices": result=new {node=TelemetryQueries.Node,devices=await data.Inventory(ct)}; break;
                    case "status": result=await data.Status(ct); break;
                    case "seed-window":
                        result=new {window=await data.SeedWindow(Required("device"),Required("metric"),ct,Optional("origin")??"seed")}; break;
                    case "latest":
                        if(Optional("origin") is { } origin && origin!="mqtt") throw new ArgumentException("Latest readings use mqtt origin.");
                        result=new {node=TelemetryQueries.Node,origin="mqtt",
                        readings=await data.Latest(Optional("device"),Optional("metric"),ct)}; break;
                    case "history":
                        int limit=Optional("limit") is { } raw ? int.TryParse(raw,out var parsed) ? parsed :
                            throw new ArgumentException("Limit must be an integer.") : 500;
                        result=await data.History(Required("device"),Required("metric"),
                            TelemetryQueries.ParseWindow(Optional("from"),Optional("to"),Optional("origin")??"mqtt"),limit,ct); break;
                    case "summary": result=await data.Summarize(Required("device"),Required("metric"),
                        TelemetryQueries.ParseWindow(Optional("from"),Optional("to"),Optional("origin")??"mqtt"),ct); break;
                    case "compare": result=await data.Compare(Required("devices").Split(',').Select(s=>s.Trim()).ToArray(),Required("metric"),
                        TelemetryQueries.ParseWindow(Optional("from"),Optional("to"),Optional("origin")??"mqtt"),ct); break;
                    default: return Results.NotFound();
                }
                return Results.Ok(result);
            }
            catch(KeyNotFoundException e) { return Results.NotFound(new {error=e.Message}); }
            catch(ArgumentException e) { return Results.BadRequest(new {error=e.Message}); }
            catch(Exception e) when(e is HttpRequestException or JsonException or NpgsqlException or TimeoutException ||
                e is TaskCanceledException && !ct.IsCancellationRequested) {
                return Results.Json(new {error="Registry or Historian unavailable. Data availability could not be verified."},statusCode:503);
            }
        });
    }
}
