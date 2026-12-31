using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using IoT.Data;
using ModelContextProtocol.Server;
using Npgsql;

[McpServerToolType]
public sealed class TelemetryTools(TelemetryQueries data)
{
    // Every character costs model tokens. Units stay readable and long fractions are rounded.
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web) {Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping,Converters={new Rounded()}};
    sealed class Rounded : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>reader.GetDouble();
        public override void Write(Utf8JsonWriter writer,double value,JsonSerializerOptions options)=>
            writer.WriteNumberValue(Math.Abs(value)>=1 ? Math.Round(value,3) : value==0 ? 0 : Math.Round(value,Math.Min(15,3-(int)Math.Floor(Math.Log10(Math.Abs(value))))));
    }
    internal static async Task<string> Read(Func<Task<object>> query)
    {
        try {return JsonSerializer.Serialize(await query(),Json);}
        catch(Exception e) when(e is ArgumentException or KeyNotFoundException) {
            return JsonSerializer.Serialize(new {error=e.Message},Json);
        }
        catch(Exception e) when(e is HttpRequestException or JsonException or NpgsqlException or TimeoutException) {
            return "{\"error\":\"Registry or Historian unavailable. No verified result.\"}";
        }
    }
    internal static DateTime Now() { var now=DateTime.UtcNow; return now.AddTicks(-(now.Ticks%TimeSpan.TicksPerSecond)); }
    // "December" asked during December ends now. A period that has not started yet is still refused.
    internal static DateTime Until(string? to,DateTime now)=>to is null ? now : TelemetryQueries.ParseTime(to) is var end && end>now ? now : end;
    static string Series(string device,string metric)=>TelemetryQueries.Key(device)+"/"+TelemetryQueries.Key(metric);
    // A follow-up about another device or metric keeps the previous window. Asking about the same series again,
    // or after 15 minutes, reads a current one.
    async Task<TelemetryQueries.Window> Window(string[] devices,string metric,int minutes,string? origin,string? fromUtc,string? toUtc,bool refresh,CancellationToken ct)
    {
        static string? Given(string? text)=>string.IsNullOrWhiteSpace(text) ? null : text;
        origin=Given(origin);
        (fromUtc,toUtc)=TelemetryQueries.Dates(Given(fromUtc),Given(toUtc));
        // "The last 10 minutes" means live readings.
        if(fromUtc is null && toUtc is null) origin??="mqtt";
        if(minutes is <1 or >44640)throw new ArgumentException("Minutes must be 1–44640.");
        var now=Now();
        if(!refresh && fromUtc is null && toUtc is null && Environment.GetEnvironmentVariable("IOT_PREVIOUS_WINDOW") is { } saved)
        {
            var previous=JsonSerializer.Deserialize<TelemetryQueries.Window>(saved,Json);
            var asked=(Environment.GetEnvironmentVariable("IOT_PREVIOUS_SERIES") ?? "").Split('\n')
                .Select(s=>s.Split('/',2)).Where(s=>s.Length==2).Select(s=>Series(s[0],s[1])).ToArray();
            if(previous is not null && previous.Origin==origin && now-previous.ToUtc<TimeSpan.FromMinutes(15) &&
                !devices.All(d=>asked.Contains(Series(d,metric))) &&
                Math.Abs((previous.ToUtc-previous.FromUtc).TotalMinutes-minutes)<0.001)
                return TelemetryQueries.ParseWindow(previous.FromUtc.ToString("O"),previous.ToUtc.ToString("O"),origin,now);
        }
        var end=Until(toUtc,now);
        return await data.Choose(fromUtc??end.AddMinutes(-minutes).ToString("O"),end.ToString("O"),origin,now,ct);
    }

    [McpServerTool(Name="list_devices",ReadOnly=true),Description("Registered devices, equipment types, metric names and units.")]
    public Task<string> Inventory(CancellationToken ct)=>Read(async()=> {
        var devices=await data.Inventory(ct);
        return new {node=TelemetryQueries.Node,registeredCount=devices.Length,truncated=devices.Length>20,
            devices=devices.Take(20).Select(d=>new {d.Id,d.EquipmentType,d.Enabled,d.PollIntervalSeconds,
                metrics=d.Metrics.Select(m=>new {m.Name,m.Unit,m.Type})})};
    });

    [McpServerTool(Name="get_device_status",ReadOnly=true),Description("Every device's reporting, running/stopped and polling state, with counts. A stopped device can still report.")]
    public Task<string> Status(CancellationToken ct)=>Read(()=>data.Status(ct));

    [McpServerTool(Name="get_latest_readings",ReadOnly=true),Description("Latest live readings with time, quality and staleness. Omit device and metric for everything.")]
    public Task<string> Latest(CancellationToken ct,string? device=null,string? metric=null)=>Read(async()=>
        new {node=TelemetryQueries.Node,origin="mqtt",readings=await data.Latest(device,metric,ct)});

    [McpServerTool(Name="get_metric_summary",ReadOnly=true),Description("Average, minimum, maximum, first/last change and coverage for one metric in one window.")]
    public Task<string> Summary(string device,string metric,CancellationToken ct,int minutes=10,string? origin=null,string? fromUtc=null,string? toUtc=null,
        bool refresh=false)=>
        Read(async()=>await data.Summarize(device,metric,await Window([device],metric,minutes,origin,fromUtc,toUtc,refresh,ct),ct));

    [McpServerTool(Name="get_metric_history",ReadOnly=true),Description("Individual observations of one metric, limit 1–40. Not for averages.")]
    public Task<string> History(string device,string metric,CancellationToken ct,int minutes=10,string? origin=null,int limit=20,string? fromUtc=null,string? toUtc=null,
        bool refresh=false)=>
        Read(async()=> {
            if(limit is <1 or >40)throw new ArgumentException("MCP history limit must be 1–40.");
            return await data.History(device,metric,await Window([device],metric,minutes,origin,fromUtc,toUtc,refresh,ct),limit,ct);
        });

    [McpServerTool(Name="compare_devices",ReadOnly=true),Description("Compare one metric across 2–8 devices in the same window.")]
    public Task<string> Compare(string[] devices,string metric,CancellationToken ct,int minutes=10,string? origin=null,string? fromUtc=null,string? toUtc=null,
        bool refresh=false)=>
        Read(async()=>await data.Compare(devices,metric,await Window(devices,metric,minutes,origin,fromUtc,toUtc,refresh,ct),ct));
}
