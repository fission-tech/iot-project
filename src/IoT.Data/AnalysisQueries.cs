using Npgsql;
using Device=IoT.Data.TelemetryQueries.Device;
using Metric=IoT.Data.TelemetryQueries.Metric;
using Window=IoT.Data.TelemetryQueries.Window;

namespace IoT.Data;

// Period comparison, trends and correlation. All arithmetic happens here or in SQL, never in the model.
public sealed class AnalysisQueries(TelemetryQueries data,string database)
{
    const int MaxBuckets=62;
    const int LoadBin=2;
    // One time slot: averages of the metric, its load and an optional influence. Slots with stopped equipment are left out.
    internal record Row(double Value,double? Load,double? Influence,long Samples,long Time=0);
    // Weather and daily cycles need hours of data. Over minutes, any two slow signals seem related.
    static readonly TimeSpan ShortestFit=TimeSpan.FromHours(12);
    static TimeSpan Span(Row[] rows)=>rows.Length==0 ? TimeSpan.Zero : TimeSpan.FromSeconds(rows[^1].Time-rows[0].Time);
    // Weighted by samples, so a slot with one reading does not count as much as a full one.
    static double? Mean(Row[] rows,Func<Row,double?> value)=>rows.Length==0 ? null : rows.Sum(r=>value(r)*r.Samples)/rows.Sum(r=>r.Samples);
    static string Source(string origin)=>origin switch {
        "mqtt"=>"live (mqtt)",TelemetryQueries.HistoryOrigin=>"generated history",_=>"generated seed" };
    static double? Round(double? value)=>value is not { } v ? null : Math.Abs(v)>=1 || v==0 ? Math.Round(v,2) :
        Math.Round(v,Math.Min(15,2-(int)Math.Floor(Math.Log10(Math.Abs(v)))));

    // History has 15-minute snapshots. Live readings use one-minute slots because devices are polled milliseconds apart.
    static int SlotSeconds(Device d,string origin)=>origin==TelemetryQueries.HistoryOrigin ?
        TelemetryQueries.HistoryIntervalSeconds : Math.Max(60,d.PollIntervalSeconds);

    static async Task<NpgsqlDataReader> Execute(NpgsqlCommand cmd,string origin,CancellationToken ct)
    {
        try { return await cmd.ExecuteReaderAsync(ct); }
        catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.UndefinedTable && origin==TelemetryQueries.HistoryOrigin)
        { throw new ArgumentException("No generated history. Run scripts/Seed-LabHistory.ps1 first."); }
    }
    static string Readings(string origin)=>origin==TelemetryQueries.HistoryOrigin ?
        "(SELECT *,'history' AS origin FROM simulated_history)" : "readings";
    const string Valid="r.quality='good' AND r.value IS NOT NULL AND r.value NOT IN ('NaN'::float8,'Infinity'::float8,'-Infinity'::float8)";

    async Task<Row[]> Aligned(Device d,Metric m,Device? other,Metric? influence,Window window,CancellationToken ct)
    {
        var series=new List<(Device Device,Metric Metric)> {(d,m)};
        int Add(Device? device,string name)
        {
            var metric=device?.Metrics.FirstOrDefault(x=>x.Name==name);
            if(metric is null || metric.Id==m.Id || metric.Id==influence?.Id) return -1;
            series.Add((device!,metric));
            return series.Count-1;
        }
        // Slots in time order with the average of every series.
        int x=-1;
        if(influence is not null) { series.Add((other!,influence)); x=1; }
        var loadDevice=LoadDevice(d,m,other,influence);
        int load=Add(loadDevice,"Load");
        var running=new[] {Add(d,"Running"),other?.Id==d.Id ? -1 : Add(other,"Running")}.Where(i=>i>=0).ToArray();
        var rows=new List<Row>();
        await foreach(var (slot,values,samples) in Slots(series.ToArray(),window,SlotSeconds(d,window.Origin),ct))
            if(values[0] is { } value && (x<0 || values[x].HasValue) && (load<0 || values[load].HasValue) && running.All(i=>values[i]>=1))
                rows.Add(new(value,load<0 ? null : values[load],x<0 ? null : values[x],samples,slot));
        return rows.ToArray();
    }
    // The average of every series per time slot, in time order, with the number of readings of the first one.
    async IAsyncEnumerable<(long Time,double?[] Values,long Samples)> Slots((Device Device,Metric Metric)[] series,Window window,int seconds,[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var cmd=new NpgsqlCommand($"""
            SELECT floor(extract(epoch FROM r.time)/$7)::bigint AS slot,s.n,avg(r.value),count(*)
            FROM unnest($2::text[],$3::text[]) WITH ORDINALITY AS s(device,registry_id,n)
            JOIN metric_catalog c ON c.node=$1 AND c.device=s.device AND c.registry_id=s.registry_id
            JOIN {Readings(window.Origin)} r ON r.node=c.node AND r.device=c.device AND r.metric=c.metric
            WHERE r.origin=$4 AND r.time>=$5 AND r.time<$6 AND {Valid}
            GROUP BY 1,2 ORDER BY 1
            """,db) {CommandTimeout=15};
        cmd.Parameters.AddWithValue(TelemetryQueries.Node);
        cmd.Parameters.AddWithValue(series.Select(s=>s.Device.Id).ToArray());
        cmd.Parameters.AddWithValue(series.Select(s=>s.Metric.Id).ToArray());
        cmd.Parameters.AddWithValue(window.Origin);
        cmd.Parameters.AddWithValue(window.FromUtc);
        cmd.Parameters.AddWithValue(window.ToUtc);
        cmd.Parameters.AddWithValue(seconds);
        await using var reader=await Execute(cmd,window.Origin,ct);
        long? slot=null;
        var values=new double?[series.Length];
        long samples=0;
        while(await reader.ReadAsync(ct))
        {
            if(reader.GetInt64(0) is var next && next!=slot)
            {
                if(slot is { } done) yield return (done*seconds,values,samples);
                (slot,values,samples)=(next,new double?[series.Length],0);
            }
            values[reader.GetInt64(1)-1]=reader.GetDouble(2);
            if(reader.GetInt64(1)==1) samples=reader.GetInt64(3);
        }
        if(slot is { } last) yield return (last*seconds,values,samples);
    }

    // Two devices that work at the same times and stand in the same weather seem related. This tells whether anything is left once each device's own workload and the weather are taken into account.
    // Workload counts with its square as well, because a flow does not rise in a straight line with it.
    async Task<(bool? Remains,string[] Own)> Shared(Device d,Metric m,Device other,Metric influence,Window window,CancellationToken ct)
    {
        const string outdoor="OutdoorTemperature";
        var weather=(await data.Inventory(ct)).FirstOrDefault(x=>x.Enabled && x.Metrics.Any(y=>y.Name==outdoor));
        var series=new List<(Device Device,Metric Metric)> {(d,m),(other,influence)};
        int Add(Device? device,string name)
        {
            if(device?.Metrics.FirstOrDefault(y=>y.Name==name) is not { } metric) return -1;
            if(series.FindIndex(s=>s.Metric.Id==metric.Id && s.Device.Id==device.Id) is >=0 and var known) return known;
            series.Add((device,metric));
            return series.Count-1;
        }
        var (own,theirs,air)=(Add(d,"Load"),Add(other,"Load"),Add(weather,outdoor));
        var running=new[] {Add(d,"Running"),Add(other,"Running")}.Where(i=>i>=0).ToArray();
        var needed=new[] {0,1,own,theirs,air}.Where(i=>i>=0).Distinct().ToArray();
        var rows=new List<double?[]>();
        await foreach(var (_,values,_) in Slots(series.ToArray(),window,SlotSeconds(d,window.Origin),ct))
            if(needed.All(i=>values[i].HasValue) && running.All(i=>values[i]>=1)) rows.Add(values);
        double[] Column(int i,int power=1)=>rows.Select(r=>Math.Pow(r[i]!.Value,power)).ToArray();
        // One of the two can be a workload itself.
        var controls=new[] {own,theirs}.Where(i=>i>1).SelectMany(i=>new[] {Column(i),Column(i,2)}).Concat(air>1 ? [Column(air)] : []).ToArray();
        var left=controls.Length==0 ? null : Regression.Partial(Column(0),Column(1),controls);
        // A flow follows its own workload so exactly that hardly anything is left, and that rest says nothing.
        return (left is { } rest ? Math.Abs(rest.Correlation)>=0.3 && rest.Share>=0.01 : null,
            new[] {(Device:d,Metric:m,Column:0,Load:own),(Device:other,Metric:influence,Column:1,Load:theirs)}.Where(s=>s.Load>1 && Regression.Partial(Column(s.Column),Column(s.Load),[]) is { } r && Math.Abs(r.Correlation)>=0.5)
                .Select(s=>$"{s.Device.Id} {s.Metric.Name} mainly follows the workload of {s.Device.Id} itself.").ToArray());
    }

    // The metric's own device supplies the load, otherwise the influencing device does.
    static Device? LoadDevice(Device d,Metric m,Device? other,Metric? influence)=>
        m.Name=="Load" || influence?.Name=="Load" ? null :
        new[] {d,other}.FirstOrDefault(x=>x?.Metrics.Any(y=>y.Name=="Load")==true);

    async Task<(Device Device,Metric Metric)> Find(string device,string metric,CancellationToken ct)
    {
        var d=TelemetryQueries.FindDevice(await data.Inventory(ct),device);
        return (d,TelemetryQueries.FindMetric(d,metric));
    }

    public async Task<object> ComparePeriods(string device,string metric,Window first,Window second,
        string? influenceDevice,string? influenceMetric,CancellationToken ct)
    {
        if(influenceDevice is null != influenceMetric is null) throw new ArgumentException("Give both influenceDevice and influenceMetric, or neither.");
        // A period against itself, for example live against generated, is no change over time.
        if(first.FromUtc<second.ToUtc && second.FromUtc<first.ToUtc && (first.FromUtc-second.FromUtc).Duration()<TimeSpan.FromHours(1) && (first.ToUtc-second.ToUtc).Duration()<TimeSpan.FromHours(1) && first.ToUtc-first.FromUtc>TimeSpan.FromHours(2))
            throw new ArgumentException("Both periods are the same. Use compare_devices to compare devices in one period.");
        var (d,m)=await Find(device,metric,ct);
        (Device Device,Metric Metric)? influence=influenceDevice is null ? null : await Find(influenceDevice,influenceMetric!,ct);
        if(influence?.Metric.Id==m.Id) throw new ArgumentException("Choose an influence other than the metric itself.");
        var one=await data.Summarize(d,m,first,ct);
        var two=await data.Summarize(d,m,second,ct);
        var a=await Aligned(d,m,influence?.Device,influence?.Metric,first,ct);
        var b=await Aligned(d,m,influence?.Device,influence?.Metric,second,ct);
        var difference=two.Average-one.Average;
        var hasLoad=LoadDevice(d,m,null,null) is not null && influence?.Metric.Name!="Load";
        var notes=new List<string>();
        if(first.Origin!=second.Origin) notes.Add($"The first period is {Source(first.Origin)} and the second is {Source(second.Origin)}.");
        foreach(var (name,w,s) in new[] {("first",first,one),("second",second,two)})
        {
            if(w.ToUtc-w.FromUtc<TimeSpan.FromDays(1)) notes.Add($"The {name} period is shorter than a day, so daily cycles do not average out.");
            if(s.CoveragePercent<90) notes.Add($"The {name} period has only {s.CoveragePercent}% coverage.");
        }
        var matched=hasLoad ? MatchLoad(a,b) : null;
        if(hasLoad && matched is null) notes.Add("The periods have no load level in common, so no load-matched comparison is possible.");
        double? loadDifference=hasLoad ? Mean(b,r=>r.Load)-Mean(a,r=>r.Load) : null;
        var cause=influence is { } i ? Explain(a,b,i.Device,i.Metric,m,notes) : null;
        // Directions in words, because a small model confuses signs.
        var summary=new List<string>();
        void Say(string subject,double? change,string unit,double? effect=null)
        {
            if(Round(change) is not { } c) return;
            summary.Add($"{subject} is {(c==0 ? "unchanged" : FormattableString.Invariant($"{Math.Abs(c)} {unit} {(c>0 ? "higher" : "lower")}"))} in the second period"+
                (Round(effect) is { } e && e!=0 ? FormattableString.Invariant($", with an estimated effect of {Math.Abs(e)} {m.Unit} {(e>0 ? "higher" : "lower")} {m.Name}.") : "."));
        }
        static string Points(string unit)=>unit=="%" ? "percentage points" : unit;
        Say(m.Name,difference,Points(m.Unit));
        Say($"At the same load, {m.Name}",matched?.Difference,Points(m.Unit));
        Say("Load",loadDifference,"percentage points",cause?.FromLoad);
        if(influence is { } o) Say($"{o.Device.Id} {o.Metric.Name}",cause?.Difference,Points(o.Metric.Unit),cause?.FromInfluence);
        object Period(TelemetryQueries.Summary s,Row[] rows)=>new {fromUtc=s.Window.FromUtc,toUtc=s.Window.ToUtc,source=Source(s.Window.Origin),
            average=Round(s.Average),minimum=s.Minimum,maximum=s.Maximum,validSamples=s.ValidSamples,coveragePercent=s.CoveragePercent,
            loadAverage=hasLoad ? Round(Mean(rows,r=>r.Load)) : null};
        return new {device=d.Id,metric=m.Name,unit=m.Unit,summary,first=Period(one,a),second=Period(two,b),
            difference=Round(difference),higher=Higher(difference),loadDifference=Round(loadDifference),
            sameLoad=matched is null ? null : new {loadFrom=matched.LoadFrom,loadTo=matched.LoadTo,firstAverage=Round(matched.First),secondAverage=Round(matched.Second),
                difference=Round(matched.Difference),higher=Higher(matched.Difference),firstPeriodPercent=Round(matched.FirstPercent),secondPeriodPercent=Round(matched.SecondPercent)},
            influence=cause?.Result,notes};
    }
    internal record LoadMatch(int LoadFrom,int LoadTo,double First,double Second,double Difference,double FirstPercent,double SecondPercent);
    static string? Higher(double? difference)=>difference switch {null=>null,>0=>"second",<0=>"first",_=>"equal"};

    // Compares only load levels seen in both periods. A level counts by the slots behind it in both periods (ab/(a+b)),
    // so one start-up minute cannot outweigh an hour of normal running.
    internal static LoadMatch? MatchLoad(Row[] a,Row[] b)
    {
        static Dictionary<int,(double Slots,double Average)> Bins(Row[] rows)=>rows.GroupBy(r=>(int)Math.Round(r.Load!.Value/LoadBin))
            .ToDictionary(g=>g.Key,g=>((double)g.Count(),Mean(g.ToArray(),r=>r.Value)!.Value));
        var one=Bins(a);
        var two=Bins(b);
        var common=one.Keys.Intersect(two.Keys).ToArray();
        if(common.Length==0) return null;
        double Weight(int bin)=>one[bin].Slots*two[bin].Slots/(one[bin].Slots+two[bin].Slots);
        double Average(Dictionary<int,(double Slots,double Average)> bins)=>common.Sum(k=>bins[k].Average*Weight(k))/common.Sum(Weight);
        double first=Average(one),second=Average(two);
        double Percent(Dictionary<int,(double Slots,double Average)> bins,Row[] rows)=>100*common.Sum(k=>bins[k].Slots)/rows.Length;
        return new(common.Min()*LoadBin-LoadBin/2,common.Max()*LoadBin+LoadBin/2,first,second,second-first,Percent(one,a),Percent(two,b));
    }

    // Fits the metric against the influence and load inside the longer period, then applies it to the change between periods.
    record Cause(double Difference,double? FromInfluence,double? FromLoad,object Result);
    static Cause? Explain(Row[] a,Row[] b,Device device,Metric influence,Metric metric,List<string> notes)
    {
        if(a.Length==0 || b.Length==0) { notes.Add("One period has no aligned readings for the influence."); return null; }
        // By length in time. Live slots are shorter than history slots, so their number says little.
        var fitted=Span(a)>=Span(b) ? a : b;
        var other=fitted==a ? b : a;
        double first=Mean(a,r=>r.Influence)!.Value,second=Mean(b,r=>r.Influence)!.Value;
        var fit=Regression.Fit(fitted.Select(r=>(r.Value,r.Influence!.Value,r.Load)).ToArray());
        bool brief=Span(fitted)<ShortestFit;
        double? slope=brief ? null : fit?.ControlledSlope ?? (fitted[0].Load is null ? fit?.Slope : null);
        double change=(Mean(b,r=>r.Value)-Mean(a,r=>r.Value))!.Value;
        double? fromInfluence=slope*(second-first);
        double? fromLoad=fitted[0].Load is null || slope is null ? null : (fit!.ControlSlope ?? 0)*(Mean(b,r=>r.Load)-Mean(a,r=>r.Load));
        if(brief) notes.Add($"Neither period has {ShortestFit.TotalHours} hours of readings, which is too short to estimate the effect of the influence.");
        else if(slope is null) notes.Add("The influence did not vary independently enough to estimate its effect.");
        var mean=other==a ? first : second;
        if(slope is not null && (mean<fitted.Min(r=>r.Influence!.Value) || mean>fitted.Max(r=>r.Influence!.Value)))
            notes.Add("The influence in one period is outside the range used for the estimate, so its effect is extrapolated.");
        notes.Add("Expected changes come from a straight-line fit. An association does not prove cause.");
        return new(second-first,fromInfluence,fromLoad,new {device=device.Id,metric=influence.Name,unit=influence.Unit,firstAverage=Round(first),secondAverage=Round(second),difference=Round(second-first),
            effect=new {unit=metric.Unit,fittedOn=fitted==a ? "first" : "second",slope=Round(slope),
                correlation=slope is null ? null : Round(fit?.ControlledCorrelation ?? (fitted[0].Load is null ? fit?.Correlation : null)),
                actualDifference=Round(change),expectedChangeFromInfluence=Round(fromInfluence),expectedChangeFromLoad=Round(fromLoad),
                remainingChange=Round(change-fromInfluence-(fromLoad ?? 0))}});
    }

    public async Task<object> Trend(string device,string metric,Window window,string? bucket,CancellationToken ct)
    {
        var (d,m)=await Find(device,metric,ct);
        var length=window.ToUtc-window.FromUtc;
        bucket ??= length<=TimeSpan.FromDays(2) ? "hour" : length<TimeSpan.FromDays(32) ? "day" : "week";
        var size=bucket switch {"hour"=>TimeSpan.FromHours(1),"day"=>TimeSpan.FromDays(1),"week"=>TimeSpan.FromDays(7),
            _=>throw new ArgumentException("Bucket must be hour, day or week.")};
        var buckets=(int)Math.Ceiling(length/size);
        if(buckets>MaxBuckets) throw new ArgumentException($"That is {buckets} buckets. Use a larger bucket or a shorter window, up to {MaxBuckets}.");
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        // Buckets start at the window's own start, so local-midnight windows give local days. The null bucket covers every sample.
        await using var cmd=new NpgsqlCommand($"""
            SELECT bucket,count(*),avg(value),regr_slope(value,day),regr_r2(value,day),min(time),max(time) FROM (
                SELECT r.time,r.value,(extract(epoch FROM r.time-$5)/86400)::float8 AS day,floor(extract(epoch FROM r.time-$5)/$7)::int AS bucket
                FROM {Readings(window.Origin)} r JOIN metric_catalog c USING(node,device,metric)
                WHERE r.node=$1 AND r.device=$2 AND c.registry_id=$3 AND r.origin=$4 AND r.time>=$5 AND r.time<$6 AND {Valid}
            ) samples GROUP BY GROUPING SETS((bucket),()) ORDER BY bucket NULLS LAST
            """,db) {CommandTimeout=15};
        foreach(var value in new object[] {TelemetryQueries.Node,d.Id,m.Id,window.Origin,window.FromUtc,window.ToUtc,size.TotalSeconds})
            cmd.Parameters.AddWithValue(value);
        await using var rows=await Execute(cmd,window.Origin,ct);
        var points=new List<object>();
        double? slope=null,fit=null;
        DateTime? firstTime=null,lastTime=null;
        long samples=0;
        while(await rows.ReadAsync(ct))
        {
            if(rows.IsDBNull(0))
            {
                samples=rows.GetInt64(1);
                slope=rows.IsDBNull(3) ? null : rows.GetDouble(3);
                fit=rows.IsDBNull(4) ? null : rows.GetDouble(4);
                if(samples>0) (firstTime,lastTime)=(rows.GetDateTime(5),rows.GetDateTime(6));
                continue;
            }
            var start=window.FromUtc+size*rows.GetInt32(0);
            points.Add(new {start=start.ToString(start.TimeOfDay==TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mmZ"),average=Round(rows.GetDouble(2))});
        }
        // A line through one day says nothing about a month.
        var observed=lastTime-firstTime ?? TimeSpan.Zero;
        bool partial=samples>0 && observed<length/2;
        if(partial) slope=fit=null;
        return new {device=d.Id,metric=m.Name,unit=m.Unit,window,source=Source(window.Origin),firstTime,lastTime,bucket,points,emptyBuckets=buckets-points.Count,validSamples=samples,
            slopePerDay=Round(slope),rSquared=Round(fit),fittedChange=Round(slope*observed.TotalDays),
            note=(partial ? $"Readings cover only {Round(100*observed/length)}% of this period, too little for a trend. " : "")+(length<TimeSpan.FromDays(3) ? "Short window: the daily cycle can dominate the slope. " : "")+
                "Straight-line slope over all samples. An rSquared near 0 means no steady trend. Load, weather and season can cause a trend."};
    }

    public async Task<object> Correlate(string device,string metric,string influenceDevice,string influenceMetric,Window window,CancellationToken ct)
    {
        var (d,m)=await Find(device,metric,ct);
        var (other,influence)=await Find(influenceDevice,influenceMetric,ct);
        if(m.Id==influence.Id) throw new ArgumentException("Choose two different metrics.");
        var rows=await Aligned(d,m,other,influence,window,ct);
        var fit=Regression.Fit(rows.Select(r=>(r.Value,r.Influence!.Value,r.Load)).ToArray());
        var load=LoadDevice(d,m,other,influence);
        var span=Span(rows);
        var covered=100*rows.Length*(double)SlotSeconds(d,window.Origin)/(window.ToUtc-window.FromUtc).TotalSeconds;
        bool apart=d.Id!=other.Id && m.Name!="OutdoorTemperature" && influence.Name!="OutdoorTemperature";
        (bool? remains,string[] own)=apart && Math.Abs(fit?.Correlation ?? 0)>=0.3 && span>=ShortestFit ? await Shared(d,m,other,influence,window,ct) : (null,[]);
        var shared=remains switch {true=>"a link remains",false=>"nothing remains",_=>null};
        return new {device=d.Id,metric=m.Name,unit=m.Unit,influenceDevice=other.Id,influenceMetric=influence.Name,influenceUnit=influence.Unit,
            window,source=Source(window.Origin),slotMinutes=SlotSeconds(d,window.Origin)/60d,alignedSamples=rows.Length,coveragePercent=Round(Math.Min(100,covered)),
            correlation=Round(fit?.Correlation),slope=Round(fit?.Slope),
            // In words, because the model has to explain it to someone who is not technical.
            betweenDevices=!apart ? null : shared switch {
                "nothing remains"=>"They only move together because both devices work hard at similar times and share the weather. Once each device's own workload and the weather are taken into account, no link remains. Nothing suggests that one affects the other.",
                "a link remains"=>"A link remains even after each device's own workload and the weather are taken into account. The reason is not known.",
                _=>Math.Abs(fit?.Correlation ?? 0)<0.3 ? "They do not clearly move together." : "It is not known whether this is more than similar working hours and the same weather." },
            shared,ownWorkload=own.Length==0 ? null : own,
            withLoadConstant=load is null || fit?.ControlledSlope is null ? null : new {correlation=Round(fit.ControlledCorrelation),slope=Round(fit.ControlledSlope)},
            note=(fit is null ? "Too few samples, or one metric did not vary. " : load is not null && fit.ControlledSlope is null ? "Load and the influence moved together, so they cannot be separated. " : "")+
                (rows.Length>0 && span<ShortestFit ? "Under 12 hours of readings, so this can be a coincidence. " : "")+(covered<90 ? $"Aligned readings cover only {Round(covered)}% of the period. " : "")+
                $"Slope is {m.Unit} per {influence.Unit}. Only slots with running equipment count. Nearby samples are not independent. Correlation does not prove cause."};
    }
}
