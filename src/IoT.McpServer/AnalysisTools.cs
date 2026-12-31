using System.ComponentModel;
using IoT.Data;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class AnalysisTools(AnalysisQueries data,TelemetryQueries source,PeriodQueries periods)
{
    // Models often send "" for an optional argument they mean to leave out.
    static string? Given(string? text)=>string.IsNullOrWhiteSpace(text) ? null : text;
    Task<TelemetryQueries.Window> Window(string? from,string? to,string? origin,TimeSpan recent,CancellationToken ct)
    {
        var now=TelemetryTools.Now();
        (from,to)=TelemetryQueries.Dates(Given(from),Given(to));
        var end=TelemetryTools.Until(to,now);
        return source.Choose(from ?? (end-recent).ToString("O"),end.ToString("O"),Given(origin),now,ct);
    }
    // Longer relative windows start at midnight UTC, which gives whole days.
    async Task<TelemetryQueries.Window> Days(string? from,string? to,string? origin,int days,CancellationToken ct)
    {
        if(days is <1 or >366) throw new ArgumentException("Days must be 1–366.");
        var window=await Window(from,to,origin,TimeSpan.FromDays(days),ct);
        return Given(from) is null && days>2 && window.FromUtc.TimeOfDay>TimeSpan.Zero ? window with { FromUtc=window.FromUtc.Date.AddDays(1) } : window;
    }

    [McpServerTool(Name="review_period",ReadOnly=true),Description("What stood out in a period of up to 92 days: all devices, or the named ones, against what is usual for each at the same workload and weather, with missing readings, incidents and the weather. With two or more devices it also compares every measurement they share, for two devices also at the same workload.")]
    public Task<string> Review(string fromUtc,CancellationToken ct,string? toUtc=null,string[]? devices=null,string? origin=null)=>
        TelemetryTools.Read(async()=>await periods.Review(devices ?? [],await Window(fromUtc,toUtc,origin,TimeSpan.FromDays(1),ct),Environment.GetEnvironmentVariable("IOT_INCIDENT_DATABASE"),TelemetryTools.Now(),ct));

    [McpServerTool(Name="compare_periods",ReadOnly=true),Description("Compare one metric between two periods, such as January and now, including a comparison at the same load. Omit the second period for the last hour of live data. Set influenceDevice and influenceMetric to estimate how much of the change another metric, such as weather, explains.")]
    public Task<string> Compare(string device,string metric,string firstFromUtc,string firstToUtc,CancellationToken ct,string? firstOrigin=null,
        string? secondFromUtc=null,string? secondToUtc=null,string? secondOrigin=null,string? influenceDevice=null,string? influenceMetric=null)=>
        TelemetryTools.Read(async()=>await data.ComparePeriods(device,metric,await Window(firstFromUtc,firstToUtc,firstOrigin,TimeSpan.FromHours(1),ct),
            await Window(secondFromUtc,secondToUtc,secondOrigin,TimeSpan.FromHours(1),ct),Given(influenceDevice),Given(influenceMetric),ct));

    [McpServerTool(Name="get_trend",ReadOnly=true),Description("Averages per hour, day or week for one metric, with a slope. Bucket is hour, day or week.")]
    public Task<string> Trend(string device,string metric,CancellationToken ct,string? origin=null,int days=30,string? fromUtc=null,string? toUtc=null,string? bucket=null)=>
        TelemetryTools.Read(async()=>await data.Trend(device,metric,await Days(fromUtc,toUtc,origin,days,ct),Given(bucket),ct));

    [McpServerTool(Name="correlate_metrics",ReadOnly=true),Description("How one metric moves with another, on the same or another device: correlation and slope, also with load held constant.")]
    public Task<string> Correlate(string device,string metric,string influenceDevice,string influenceMetric,CancellationToken ct,
        string? origin=null,int days=30,string? fromUtc=null,string? toUtc=null)=>
        TelemetryTools.Read(async()=>await data.Correlate(device,metric,influenceDevice,influenceMetric,await Days(fromUtc,toUtc,origin,days,ct),ct));

    [McpServerTool(Name="search_incidents",ReadOnly=true),Description("Past and current incident reports with human review notes, newest first. Limit 1–8.")]
    public Task<string> Incidents(string? device=null,string? fromUtc=null,string? toUtc=null,int limit=4)=>TelemetryTools.Read(()=>
    {
        var path=Environment.GetEnvironmentVariable("IOT_INCIDENT_DATABASE") ?? throw new ArgumentException("No incident store is available yet.");
        static DateTime? Time(string? text)=>Given(text) is { } t ? TelemetryQueries.ParseTime(t) : null;
        try { return Task.FromResult(IncidentSearch.Search(path,Given(device),Time(fromUtc),Time(toUtc),limit)); }
        catch(SqliteException) { throw new ArgumentException("The incident store could not be read."); }
    });
}
