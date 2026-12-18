using System.ComponentModel;
using System.Text.Json;
using IoT.Data;
using ModelContextProtocol.Server;
using Npgsql;

[McpServerToolType]
public sealed class TelemetryTools(TelemetryQueries data)
{
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static async Task<string> Read(Func<Task<object>> query)
    {
        try {return JsonSerializer.Serialize(await query(),Json);}
        catch(Exception e) when(e is ArgumentException or KeyNotFoundException) {
            return JsonSerializer.Serialize(new {error=e.Message},Json);
        }
        catch(Exception e) when(e is HttpRequestException or JsonException or NpgsqlException or TimeoutException) {
            return "{\"error\":\"Registry or Historian unavailable. No verified result.\"}";
        }
    }
    static TelemetryQueries.Window Window(int minutes,string origin,string? fromUtc,string? toUtc,bool refresh)
    {
        if(minutes is <1 or >44640)throw new ArgumentException("Minutes must be 1–44640.");
        var now=DateTime.UtcNow;
        if(!refresh && fromUtc is null && toUtc is null && Environment.GetEnvironmentVariable("IOT_PREVIOUS_WINDOW") is { } saved)
        {
            var previous=JsonSerializer.Deserialize<TelemetryQueries.Window>(saved,Json);
            if(previous is not null && previous.Origin==origin &&
                Math.Abs((previous.ToUtc-previous.FromUtc).TotalMinutes-minutes)<0.001)
                return TelemetryQueries.ParseWindow(previous.FromUtc.ToString("O"),previous.ToUtc.ToString("O"),origin,now);
        }
        var end=toUtc is null ? now : TelemetryQueries.ParseWindow(null,toUtc,origin,now).ToUtc;
        return TelemetryQueries.ParseWindow(fromUtc??end.AddMinutes(-minutes).ToString("O"),end.ToString("O"),origin,now);
    }

    [McpServerTool(Name="list_devices",ReadOnly=true),Description("List registered devices, equipment types and available metric names/units. Use this to resolve unknown device or metric names.")]
    public Task<string> Inventory(CancellationToken ct)=>Read(async()=> {
        var devices=await data.Inventory(ct);
        return new {node=TelemetryQueries.Node,registeredCount=devices.Length,truncated=devices.Length>20,
            devices=devices.Take(20).Select(d=>new {d.Id,d.EquipmentType,d.Enabled,d.PollIntervalSeconds,
                metrics=d.Metrics.Select(m=>new {m.Name,m.Unit,m.Type})})};
    });

    [McpServerTool(Name="get_device_status",ReadOnly=true),Description("Get all registered devices, reporting count, reporting versus running/stopped, stale/unknown state and polling status. A stopped device can still report. Tanks have no Running measurement.")]
    public Task<string> Status(CancellationToken ct)=>Read(()=>data.Status(ct));

    [McpServerTool(Name="get_latest_readings",ReadOnly=true),Description("Get latest live MQTT readings with units, times, quality and stale state. Not historical averages. Omit filters to get all devices.")]
    public Task<string> Latest(CancellationToken ct,string? device=null,string? metric=null)=>Read(async()=>
        new {node=TelemetryQueries.Node,origin="mqtt",readings=await data.Latest(device,metric,ct)});

    [McpServerTool(Name="get_metric_summary",ReadOnly=true),Description("Calculate historical average, min/max, first/last change and coverage for one device metric. For last 10 minutes use minutes=10. Source defaults to live mqtt; seed requires explicit user request. Use fromUtc/toUtc ISO offsets for calendar dates.")]
    public Task<string> Summary(string device,string metric,CancellationToken ct,int minutes=10,string origin="mqtt",string? fromUtc=null,string? toUtc=null,
        [Description("True starts a new relative window. False retains a previous same-duration/source window for follow-ups.")] bool refresh=false)=>
        Read(async()=>await data.Summarize(device,metric,Window(minutes,origin,fromUtc,toUtc,refresh),ct));

    [McpServerTool(Name="get_metric_history",ReadOnly=true),Description("Get bounded individual historical observations for one device metric, with units, quality and timestamps. Use summary for averages. Limit 1–40. Explicit UTC dates override relative minutes.")]
    public Task<string> History(string device,string metric,CancellationToken ct,int minutes=10,string origin="mqtt",int limit=20,string? fromUtc=null,string? toUtc=null,
        [Description("True starts a new relative window; false retains a previous matching window.")] bool refresh=false)=>
        Read(async()=> {
            if(limit is <1 or >40)throw new ArgumentException("MCP history limit must be 1–40.");
            return await data.History(device,metric,Window(minutes,origin,fromUtc,toUtc,refresh),limit,ct);
        });

    [McpServerTool(Name="compare_devices",ReadOnly=true),Description("Compare the same metric across 2–8 device IDs for one historical window/source. Returns each summary and highest average; consider coverage. Use device IDs discovered by list_devices.")]
    public Task<string> Compare(string[] devices,string metric,CancellationToken ct,int minutes=10,string origin="mqtt",string? fromUtc=null,string? toUtc=null,
        [Description("True starts a new relative window; false retains a previous matching window.")] bool refresh=false)=>
        Read(()=>data.Compare(devices,metric,Window(minutes,origin,fromUtc,toUtc,refresh),ct));
}
