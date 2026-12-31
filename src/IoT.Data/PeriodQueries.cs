using Microsoft.Data.Sqlite;
using Npgsql;
using Device=IoT.Data.TelemetryQueries.Device;
using Sample=IoT.Data.TelemetryQueries.DeviceObservation;
using Window=IoT.Data.TelemetryQueries.Window;

namespace IoT.Data;

// Reads a period and the past year around it for PeriodReview, and puts the result in a compact form for the model.
public sealed class PeriodQueries(TelemetryQueries data,SensingQueries sensing,string database)
{
    const int Step=TelemetryQueries.HistoryIntervalSeconds,MostIncidents=3,MostStops=3,MostGaps=4,LongestText=220;
    // A slow fault is there for a while before anyone reports it.
    static readonly TimeSpan Lead=TimeSpan.FromDays(7);

    // Leaves the reviewed period and known incidents out of what counts as usual.
    public static PeriodReview.Input Prepare(Device device,Sample[] period,Sample[] all,(DateTime From,DateTime To)[] incidents,Func<DateTime,double?> outdoor,DateTime from,DateTime to)
    {
        var past=all.Where(s=>(s.Time<from || s.Time>=to) && !incidents.Any(i=>s.Time>=i.From && s.Time<=i.To)).ToArray();
        return new(device,period,past,new(device,past,outdoor));
    }

    public async Task<object> Review(string[] devices,Window asked,string? incidentStore,DateTime now,CancellationToken ct)
    {
        if(asked.Origin is not ("mqtt" or TelemetryQueries.HistoryOrigin)) throw new ArgumentException("Leave out origin.");
        var inventory=(await data.Inventory(ct)).Where(d=>d.Enabled).ToArray();
        var named=devices.Where(d=>!string.IsNullOrWhiteSpace(d) && !d.Equals("all",StringComparison.OrdinalIgnoreCase)).Select(d=>TelemetryQueries.FindDevice(inventory,d)).DistinctBy(d=>d.Id).ToArray();
        var notes=new List<string>();
        var (from,to)=await Covered(asked,notes,ct);
        if(to-from<TimeSpan.FromHours(1)) throw new ArgumentException("There is less than an hour of readings in this period. Use get_latest_readings or get_metric_summary for a short time.");
        if(to-from>TimeSpan.FromDays(92.5)) throw new ArgumentException("A review covers at most 92 days. Choose a shorter period, or use get_trend or calculate for a longer one.");
        // Slots start on a quarter of an hour, like the generated snapshots.
        from=new DateTime(from.Ticks-from.Ticks%PeriodReview.Slot.Ticks,DateTimeKind.Utc);

        DateTime past=now.AddDays(-400),recent=now.AddDays(-30);
        var read=await Task.WhenAll(inventory.Select(async d=>(Device:d,
            Period:await sensing.Averages(d,from,to,Step,ct,asked.Origin),
            History:await sensing.Averages(d,past,now,Step,ct,TelemetryQueries.HistoryOrigin),
            Live:await sensing.Averages(d,recent,now,Step,ct))));
        // Live readings replace generated ones of the same time. The reviewed period keeps its own source.
        var all=read.ToDictionary(r=>r.Device.Id,r=>{ var live=r.Live.Select(s=>s.Time).ToHashSet(); return r.History.Where(s=>!live.Contains(s.Time)).Concat(r.Live).OrderBy(s=>s.Time).ToArray(); });
        var weather=read.FirstOrDefault(r=>r.Device.Metrics.Any(m=>m.Name=="OutdoorTemperature"));
        Func<DateTime,double?> Outdoor(Sample[] samples)=>UsualRange.Outdoor(samples);
        var before=Outdoor(weather.Device is null ? [] : all[weather.Device.Id]);
        var during=Outdoor(weather.Period ?? []);
        IncidentSearch.Found[] incidents;
        try { incidents=incidentStore is null || !File.Exists(incidentStore) ? [] : IncidentSearch.Between(incidentStore,inventory.Select(d=>d.Id).ToArray(),past,now); }
        catch(SqliteException) { incidents=[]; }
        if(incidentStore is null || !File.Exists(incidentStore)) notes.Add("Incident reports could not be read.");
        var inputs=read.Select(r=>Prepare(r.Device,r.Period,all[r.Device.Id],
            incidents.Where(i=>i.Device==r.Device.Id && i.Decision!="rejected").Select(i=>(i.Started-Lead,i.Closed ?? now)).ToArray(),before,from,to)).ToArray();
        var results=PeriodReview.Run(inputs,from,to,during);
        var shown=named.Length==0 ? results : named.Select(d=>results.Single(r=>r.Device==d.Id)).ToArray();
        if(named.Length==2) shown=PeriodReview.AtSameWorkload(shown,named.Select(d=>inputs.Single(i=>i.Device.Id==d.Id)).ToArray());
        return Describe(shown,named.Length>0,weather.Device is null ? null : results.Single(r=>r.Device==weather.Device.Id),
            incidents.Where(i=>i.Started<to && (i.Closed is null || i.Closed>=from) && shown.Any(r=>r.Device==i.Device)).ToArray(),asked with { FromUtc=from,ToUtc=to },notes);
    }

    // The part of the period that this source has. "December 2026" is partly practice data and partly live, and the missing part is not an outage.
    async Task<(DateTime From,DateTime To)> Covered(Window asked,List<string> notes,CancellationToken ct)
    {
        bool history=asked.Origin==TelemetryQueries.HistoryOrigin;
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd=new NpgsqlCommand(history ? "SELECT min(time),max(time) FROM simulated_history WHERE node=$1" : "SELECT min(time),max(time) FROM readings WHERE node=$1 AND origin='mqtt'",db) {CommandTimeout=5};
        cmd.Parameters.AddWithValue(TelemetryQueries.Node);
        try
        {
            await using var row=await cmd.ExecuteReaderAsync(ct);
            if(!await row.ReadAsync(ct) || row.IsDBNull(0)) throw new ArgumentException("There are no readings in this period.");
            var (first,last)=(row.GetDateTime(0),history ? row.GetDateTime(1)+PeriodReview.Slot : DateTime.MaxValue);
            var (from,to)=(asked.FromUtc<first ? first : asked.FromUtc,asked.ToUtc>last ? last : asked.ToUtc);
            if(from>=to) throw new ArgumentException("There are no readings in this period.");
            if(from-asked.FromUtc>TimeSpan.FromHours(1)) notes.Add("Only the part from fromUtc on was reviewed. "+(history ? "There are no earlier readings." : "Earlier readings are practice data. Ask about them separately."));
            if(asked.ToUtc-to>TimeSpan.FromHours(1)) notes.Add("Only the part until toUtc was reviewed. Later readings are live. Ask about them separately.");
            return (from,to);
        }
        catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.UndefinedTable) { throw new ArgumentException("No generated history. Run scripts/Seed-LabHistory.ps1 first."); }
    }

    static double Short(double value)=>Math.Round(value,Math.Abs(value)>=10 ? 1 : 2);
    // Every character costs model tokens, so empty parts are left out.
    static Dictionary<string,object> Fields(params (string Name,object? Value)[] fields)=>fields.Where(f=>f.Value is not null and not Array { Length: 0 }).ToDictionary(f=>f.Name,f=>f.Value!);

    // A finding has its own averages, for its own hours. After a person looked into an incident, their note replaces the first report.
    public static Dictionary<string,object> Describe(PeriodReview.Result[] results,bool named,PeriodReview.Result? weather,IncidentSearch.Found[] incidents,Window window,List<string> notes)
    {
        static double Hours(DateTime from,DateTime to)=>Short((to-from).TotalHours);
        static double? Usual(double? value)=>value is { } v ? Short(v) : null;
        static string? Cut(string? text)=>text is { Length:>LongestText } ? text[..LongestText]+"…" : text;
        // Nothing at all was recorded, so this is not about one device.
        var silent=results.Length==0 ? [] : results[0].Missing.Where(g=>!g.OthersReported).ToArray();
        results=results.Select(r=>r with { Missing=r.Missing.Where(g=>g.OthersReported).ToArray() }).ToArray();
        bool Plain(PeriodReview.Result r)=>r.Unusual.Length==0 && r.Missing.Length==0 && r.NotComparable.Length==0 && r.Stops.All(s=>s.Routine);
        static Dictionary<string,object>[] Gaps(PeriodReview.Gap[] gaps)=>gaps.OrderByDescending(g=>g.To-g.From).Take(MostGaps).OrderBy(g=>g.From).Select(g=>Fields(("startedUtc",g.From),("endedUtc",g.To),("hours",Hours(g.From,g.To)))).ToArray();
        var devices=results.Where(r=>named || !Plain(r)).Select(r=>Fields(("device",r.Device),("coveragePercent",r.CoveragePercent<100 && r.Missing.Length>0 ? r.CoveragePercent : null),
            ("unusual",r.Unusual.Select(f=>Fields(("startedUtc",f.From),("endedUtc",f.To),("hours",Hours(f.From,f.To)),("slight",f.Whole ? true : null),
                ("readings",f.Readings.Select(x=>Fields(("metric",x.Metric),("unit",x.Unit),("direction",x.Direction=="stuck" ? "did not move" : x.Direction+" than usual"),("averageThen",Short(x.Average)),("usualThen",Usual(x.Usual)))).ToArray()))).ToArray()),
            ("moreUnusual",r.More>0 ? r.More : null),
            ("missing",Gaps(r.Missing)),("notJudged",r.NotComparable),
            ("stopped",r.Stops.OrderBy(s=>s.Routine).Take(MostStops).Select(s=>Fields(("startedUtc",s.From),("endedUtc",s.To),("hours",Hours(s.From,s.To)),("everyWeek",s.Routine))).ToArray()),
            ("metrics",named ? r.Rows.Select(x=>Fields(("metric",x.Metric),("unit",x.Unit),("average",Short(x.Average)),("usual",Usual(x.Usual)),("atSameWorkload",Usual(x.AtSameWorkload)),("weekBefore",Usual(x.WeekBefore)))).ToArray() : null))).ToArray();
        if(results.Any(r=>r.NotComparable.Length>0)) notes.Add("What is listed under notJudged has too few comparable times in the past year, for example because it was never this hot.");
        if(results.Any(r=>r.Missing.Length>0)) notes.Add("While readings of one device are missing, the others were recorded. Its condition in that time is unknown.");
        if(silent.Length>0) notes.Add("While nothing was recorded, the recording itself was off. This says nothing about the equipment.");
        notes.Add("Usual means at the same workload and weather in the rest of the past year.");
        if(results.Length>1 && named) notes.Add("No connection between these devices is known. They share the weather and similar working hours.");
        return Fields(("window",window),("source",window.Origin==TelemetryQueries.HistoryOrigin ? "generated history" : "live (mqtt)"),("reviewed",results.Select(r=>r.Device).ToArray()),
            ("nothingUnusual",results.Where(Plain).Select(r=>r.Device).ToArray()),("devices",devices),("nothingRecorded",Gaps(silent)),
            ("weather",weather?.Rows.FirstOrDefault(x=>x.Metric=="OutdoorTemperature") is { } o && results.All(r=>r.Device!=weather.Device || !named) ? Fields(("device",weather.Device),("metric",o.Metric),("unit",o.Unit),("average",Short(o.Average)),("usual",Usual(o.Usual))) : null),
            ("comparison",named ? PeriodReview.Compare(results) : null),
            ("incidents",incidents.TakeLast(MostIncidents).Select(i=>Fields(("device",i.Device),("pattern",i.Pattern),("startedUtc",i.Started),("recoveredUtc",i.Closed),("report",string.IsNullOrEmpty(i.Note) ? Cut(i.Report) : null),("decision",i.Decision),("reviewNote",string.IsNullOrEmpty(i.Note) ? null : Cut(i.Note)),("source",i.Fictional ? "fictional past incident" : "live"))).ToArray()),
            ("moreIncidents",incidents.Length>MostIncidents ? incidents.Length-MostIncidents : null),("notes",notes.ToArray()));
    }
}
