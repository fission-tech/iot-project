using Device=IoT.Data.TelemetryQueries.Device;
using Metric=IoT.Data.TelemetryQueries.Metric;
using Sample=IoT.Data.TelemetryQueries.DeviceObservation;

namespace IoT.Data;

// What stood out in a period, and how devices compare. Every device is judged against its own past under similar conditions.
// It works on 15-minute averages and knows nothing about injected faults.
public static class PeriodReview
{
    // Usual holds the past readings that count as usual, without the period itself and known incidents.
    public sealed record Input(Device Device,Sample[] Period,Sample[] Past,UsualRange Usual);
    // Direction is higher, lower or stuck.
    public sealed record Reading(string Metric,string Unit,string Direction,double Average,double? Usual);
    // Whole means that the readings were off during the whole period, by less than would stand out for a single hour.
    public sealed record Finding(DateTime From,DateTime To,Reading[] Readings,bool Whole=false);
    public sealed record Gap(DateTime From,DateTime To,bool OthersReported);
    public sealed record Stop(DateTime From,DateTime To,bool Routine);
    public sealed record Row(string Metric,string Unit,double Average,double? Usual,double? AtSameWorkload=null,double? WeekBefore=null);
    public sealed record Result(string Device,int CoveragePercent,Row[] Rows,Finding[] Unusual,int More,Gap[] Missing,Stop[] Stops,string[] NotComparable,bool Settling=false);

    public static readonly TimeSpan Slot=TimeSpan.FromSeconds(TelemetryQueries.HistoryIntervalSeconds);
    const int MostFindings=4;
    // With less than this recorded, a period cannot be called normal.
    public const int LeastCoverage=50;
    static int Slots(double hours)=>(int)Math.Round(hours*3600/TelemetryQueries.HistoryIntervalSeconds);
    static bool Switch(Metric m)=>m.Register is "coil" or "discrete";
    static double? Of(Sample? s,string metric)=>s?.Values.GetValueOrDefault(metric);

    public static Result[] Run(Input[] devices,DateTime from,DateTime to,Func<DateTime,double?> outdoor)
    {
        var count=Math.Max(1,(int)Math.Ceiling((to-from)/Slot));
        var known=devices.Select(d=>{
            var slots=new Sample?[count];
            foreach(var s in d.Period) if((int)Math.Floor((s.Time-from)/Slot) is >=0 and var i && i<count) slots[i]=s;
            return slots;
        }).ToArray();
        return devices.Select((d,n)=>(d,n)).AsParallel().AsOrdered().Select(x=>Review(x.d,known[x.n],i=>known.Where((_,o)=>o!=x.n).Any(o=>o[i] is not null),from,to,outdoor)).ToArray();
    }

    // Runs of slots that fulfil a condition, with short interruptions.
    static IEnumerable<(int First,int Last)> Runs(int count,Func<int,bool> hit,int bridge,int least)
    {
        int first=-1,last=-1,hits=0;
        for(int i=0;i<=count;i++)
        {
            if(i<count && hit(i)) { if(first<0) (first,hits)=(i,0); last=i; hits++; }
            else if(first>=0 && (i==count || i-last>bridge)) { if(hits>=least) yield return (first,last); first=-1; }
        }
    }

    static Result Review(Input d,Sample?[] slots,Func<int,bool> others,DateTime from,DateTime to,Func<DateTime,double?> outdoor)
    {
        DateTime Start(int i)=>from+i*Slot;
        DateTime End(int i) { var end=from+(i+1)*Slot; return end<to ? end : to; }
        bool hasLoad=d.Device.Metrics.Any(m=>m.Name=="Load");
        bool Stopped(int i)=>Of(slots[i],"Running") is <0.5;
        var stops=Runs(slots.Length,Stopped,1,2).ToArray();
        // A temperature needs some hours to settle after a start, a stop or an interruption.
        var settling=new bool[slots.Length];
        for(int i=1;i<slots.Length;i++)
            if(slots[i] is not null && (slots[i-1] is null || Stopped(i)!=Stopped(i-1))) for(int j=Math.Max(0,i-1);j<Math.Min(slots.Length,i+Slots(3));j++) settling[j]=true;

        var found=new List<(int First,int Last,Reading Reading,bool Whole)>();
        var rows=new List<Row>();
        var unknown=new List<string>();
        bool settled=true;
        foreach(var m in d.Device.Metrics.Where(m=>!Switch(m)))
        {
            var known=Enumerable.Range(0,slots.Length).Where(i=>Of(slots[i],m.Name) is not null).ToArray();
            if(known.Length==0) continue;
            double Value(int i)=>Of(slots[i],m.Name)!.Value;
            if(m.Name=="Load") { rows.Add(new(m.Name,m.Unit,known.Average(Value),UsualLoad(d.Past,known.Select(Start).ToArray()))); continue; }
            var ranges=known.ToDictionary(i=>i,i=>d.Usual.For(m.Name,UsualRange.At(slots[i]!,outdoor(slots[i]!.Time))).Range);
            var judged=known.Where(i=>ranges[i] is not null && !(settling[i] && m.Unit=="°C" && m.Name!="OutdoorTemperature")).ToArray();
            // The usual value belongs to the same moments as the average.
            double? usual=judged.Length>=0.8*known.Length ? judged.Average(i=>ranges[i]!.Median) : null;
            // Without anything usual to compare with, as in the only heatwave of the year, the week before is the next best.
            var before=usual is null ? d.Past.Where(s=>s.Time>=from.AddDays(-7) && s.Time<from).Select(s=>s.Values.GetValueOrDefault(m.Name)).OfType<double>().ToArray() : [];
            rows.Add(new(m.Name,m.Unit,known.Average(Value),usual,WeekBefore:before.Length>=Slots(84) ? before.Average() : null));
            if(judged.Length<0.5*known.Length) { unknown.Add(m.Name); settled&=ranges.Values.Count(r=>r is not null)<0.5*known.Length; }
            var margin=UsualRange.Margin(m.Unit);
            var side=new int[slots.Length];
            foreach(var i in judged) side[i]=Value(i)>ranges[i]!.High+margin ? 1 : Value(i)<ranges[i]!.Low-margin ? -1 : 0;
            // The weather varies by itself, so only clearly warmer or colder days count.
            bool weather=m.Name=="OutdoorTemperature";
            if(weather) foreach(var day in judged.GroupBy(i=>i/Slots(24)))
            {
                var apart=day.Average(i=>Value(i)-ranges[i]!.Median);
                foreach(var i in day) side[i]=day.Count()>=Math.Min(Slots(12),judged.Length) && Math.Abs(apart)>=5 ? Math.Sign(apart) : 0;
            }
            void Add(int first,int last,string direction,int[] of,bool whole=false)=>
                found.Add((first,last,new(m.Name,m.Unit,direction,of.Average(Value),of.All(i=>ranges[i] is not null) ? of.Average(i=>ranges[i]!.Median) : null),whole));
            int outside=0;
            foreach(var direction in new[] {1,-1})
                foreach(var (first,last) in Runs(slots.Length,i=>side[i]==direction,Slots(1),3))
                {
                    var hits=Enumerable.Range(first,last-first+1).Where(i=>side[i]==direction).ToArray();
                    outside+=hits.Length;
                    Add(first,last,direction>0 ? "higher" : "lower",hits);
                }
            // A slow fault keeps every reading a little off without a single one standing out.
            if(!weather && judged.Length>=Slots(12) && outside==0)
            {
                var differences=judged.Select(i=>Value(i)-ranges[i]!.Median).ToArray();
                var mean=differences.Average();
                if(Math.Abs(mean)>=margin && differences.Count(x=>Math.Sign(x)==Math.Sign(mean))>=0.85*differences.Length)
                    Add(judged[0],judged[^1],mean>0 ? "higher" : "lower",judged,true);
            }
            foreach(var (first,last) in Stuck(slots,m,d.Past,hasLoad,Stopped)) Add(first,last,"stuck",Enumerable.Range(first,last-first+1).Where(i=>Of(slots[i],m.Name) is not null).ToArray());
        }

        var findings=new List<Finding>();
        // Readings that were off at the same time belong to one finding.
        foreach(var whole in new[] {false,true})
        {
            int end=int.MinValue;
            var group=new List<(int First,int Last,Reading Reading,bool Whole)>();
            foreach(var f in found.Where(f=>f.Whole==whole).OrderBy(f=>f.First))
            {
                // The same reading that is off again some hours later is still the same matter.
                if(group.Count>0 && f.First>end+(group.Any(g=>g.Reading.Metric==f.Reading.Metric && g.Reading.Direction==f.Reading.Direction) ? Slots(8) : Slots(1))) { Close(); end=int.MinValue; }
                group.Add(f); end=Math.Max(end,f.Last);
            }
            Close();
            void Close()
            {
                if(group.Count==0) return;
                findings.Add(new(Start(group.Min(f=>f.First)),End(group.Max(f=>f.Last)),Joined(group.Select(f=>(f.Reading,f.Last-f.First+1))),whole));
                group.Clear();
            }
        }
        static double Size(Finding f)=>(f.To-f.From).TotalHours*f.Readings.Max(r=>r.Usual is { } u ? 1+Math.Abs(r.Average-u)/UsualRange.Margin(r.Unit) : 2);
        var kept=findings.OrderByDescending(Size).Take(MostFindings).OrderBy(f=>f.From).ToArray();
        // A device that is silent alone and a recording that is off are different matters, also when one follows the other.
        var gaps=new[] {true,false}.SelectMany(alone=>Runs(slots.Length,i=>slots[i] is null && others(i)==alone,0,2).Select(r=>new Gap(Start(r.First),End(r.Last),alone))).ToArray();
        return new(d.Device.Id,100*slots.Count(s=>s is not null)/slots.Length,rows.ToArray(),kept,findings.Count-kept.Length,gaps,
            stops.Select(s=>new Stop(Start(s.First),End(s.Last),Routine(d.Past,Start(s.First),Start(s.Last)))).ToArray(),unknown.ToArray(),!settled);
    }

    // One line per measurement and direction, weighted by how long it lasted.
    // A stuck reading is too high or too low as well, which says nothing more.
    static Reading[] Joined(IEnumerable<(Reading Reading,int Slots)> all)=>all.Where(x=>x.Reading.Direction=="stuck" || !all.Any(o=>o.Reading.Metric==x.Reading.Metric && o.Reading.Direction=="stuck")).GroupBy(x=>(x.Reading.Metric,x.Reading.Direction)).Select(g=>
    {
        double Mean(Func<Reading,double> of)=>g.Sum(x=>of(x.Reading)*x.Slots)/g.Sum(x=>x.Slots);
        return g.First().Reading with { Average=Mean(r=>r.Average),Usual=g.All(x=>x.Reading.Usual is not null) ? Mean(r=>r.Usual!.Value) : null };
    }).ToArray();

    // A reading that stayed exactly the same for longer than it nearly ever does, while the workload changed. Some readings, such as a steady pressure, never move much.
    static IEnumerable<(int First,int Last)> Stuck(Sample?[] slots,Metric m,Sample[] past,bool hasLoad,Func<int,bool> stopped)
    {
        var runs=Same(slots.Length,i=>stopped(i) ? null : Of(slots[i],m.Name)).Where(r=>r.Last-r.First+1>=Slots(3)).ToArray();
        // Without a workload only a tank level is known to have to move, namely while more flows in than out or the other way round.
        if(!hasLoad) runs=m.Name!="Level" ? [] : runs.Where(r=>Enumerable.Range(r.First,r.Last-r.First+1).Count(i=>Math.Abs((Of(slots[i],"InletFlow") ?? 0)-(Of(slots[i],"OutletFlow") ?? 0))>=0.05)*2>r.Last-r.First).ToArray();
        if(runs.Length==0) yield break;
        var usual=Same(past.Length,i=>Of(past[i],"Running") is <0.5 || i>0 && past[i].Time-past[i-1].Time>2*Slot ? null : Of(past[i],m.Name)).Select(r=>r.Last-r.First+1).ToArray();
        if(usual.Where(length=>length>=Slots(3)).Sum()>0.005*past.Length) yield break;
        foreach(var r in runs)
        {
            var loads=Enumerable.Range(r.First,r.Last-r.First+1).Select(i=>Of(slots[i],"Load")).OfType<double>().ToArray();
            if(usual.Count(length=>length>=r.Last-r.First+1)<=3 && (!hasLoad || loads.Length>0 && loads.Max()-loads.Min()>=5)) yield return r;
        }
    }
    static IEnumerable<(int First,int Last)> Same(int count,Func<int,double?> value)
    {
        int first=0;
        for(int i=1;i<=count;i++)
        {
            if(i<count && value(i) is { } v && value(i-1) is { } before && Math.Abs(v-before)<0.005) continue;
            if(value(first) is not null) yield return (first,i-1);
            first=i;
        }
    }

    // Workload has a daily and weekly pattern instead of a cause among the readings.
    static double? UsualLoad(Sample[] past,DateTime[] times)
    {
        static (bool,int) Key(DateTime t)=>(t.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,t.Hour);
        var usual=past.Where(s=>Of(s,"Load") is not null).GroupBy(s=>Key(s.Time)).Where(g=>g.Count()>=40).ToDictionary(g=>g.Key,g=>g.Average(s=>Of(s,"Load")!.Value));
        return times.All(t=>usual.ContainsKey(Key(t))) ? times.Average(t=>usual[Key(t)]) : null;
    }
    // The equipment usually stops at this time of the week as well.
    static bool Routine(Sample[] past,DateTime first,DateTime last)
    {
        var middle=first+(last-first)/2;
        var same=past.Where(s=>s.Time.DayOfWeek==middle.DayOfWeek && s.Time.Hour==middle.Hour && Of(s,"Running") is not null).ToArray();
        return same.Length>=20 && same.Count(s=>Of(s,"Running")<0.5)*2>same.Length && last-first<=TimeSpan.FromHours(12);
    }

    // The averages of two devices over the workloads that both had.
    public static Result[] AtSameWorkload(Result[] results,Input[] inputs)
    {
        if(results.Length!=2) return results;
        AnalysisQueries.Row[] Rows(Input d,string metric)=>d.Period.Where(s=>Of(s,metric) is not null && Of(s,"Load") is not null && Of(s,"Running") is null or >=1)
            .Select(s=>new AnalysisQueries.Row(Of(s,metric)!.Value,Of(s,"Load"),null,1)).ToArray();
        var matched=new Dictionary<string,AnalysisQueries.LoadMatch>();
        foreach(var name in Shared(results).Where(n=>n!="Load"))
            // Too little in common would compare a rare moment of one with the daily routine of the other.
            if(Rows(inputs[0],name) is {Length:>0} a && Rows(inputs[1],name) is {Length:>0} b && AnalysisQueries.MatchLoad(a,b) is { FirstPercent:>=20,SecondPercent:>=20 } match) matched[name]=match;
        return results.Select((r,i)=>r with { Rows=r.Rows.Select(row=>matched.TryGetValue(row.Metric,out var m) ? row with { AtSameWorkload=i==0 ? m.First : m.Second } : row).ToArray() }).ToArray();
    }
    static string[] Shared(Result[] results)=>results.Select(r=>r.Rows.Select(x=>(x.Metric,x.Unit))).Aggregate((a,b)=>a.Intersect(b)).Select(x=>x.Metric).ToArray();

    // Different values are normal for different devices. What counts is how each did against its own usual.
    public const string BehavedAlike="All behaved the same way: nothing stood out for any of them.";
    // Directions in words, because a small model confuses numbers. "About equal" is less than half of what would stand out.
    public static string[] Compare(Result[] results)
    {
        if(results.Length<2) return [];
        var lines=new List<string>();
        foreach(var name in Shared(results))
        {
            var rows=results.Select(r=>(r.Device,Row:r.Rows.Single(x=>x.Metric==name))).ToArray();
            string Order(Func<Row,double> of)
            {
                var ranked=rows.OrderByDescending(r=>of(r.Row)).ToArray();
                return of(ranked[0].Row)-of(ranked[^1].Row)<UsualRange.Margin(ranked[0].Row.Unit)/2 ? "about equal" : ranked.Length==2 ? $"{ranked[0].Device} higher than {ranked[1].Device}" : "from highest to lowest "+string.Join(", ",ranked.Select(r=>r.Device));
            }
            lines.Add($"{name}: {Order(r=>r.Average)} on average"+(rows.All(r=>r.Row.AtSameWorkload is not null) ? $", at the same workload {Order(r=>r.AtSameWorkload!.Value)}" : "")+".");
        }
        bool alike=results.All(r=>r.Unusual.Length==0 && !r.Missing.Any(g=>g.OthersReported) && r.CoveragePercent>=LeastCoverage && r.Stops.All(s=>s.Routine));
        foreach(var group in results.SelectMany(r=>r.Rows.Where(x=>x.WeekBefore is not null).Select(x=>(r.Device,x.Metric,x.Unit,Change:x.Average-x.WeekBefore!.Value))).GroupBy(x=>x.Metric))
        {
            var margin=UsualRange.Margin(group.First().Unit)/2;
            bool same=group.Count()==results.Length && group.Max(x=>x.Change)-group.Min(x=>x.Change)<margin;
            alike&=same || results.Length!=group.Count();
            lines.Add($"{group.Key} against the week before: {string.Join(", ",group.Select(x=>$"{x.Device} {(Math.Abs(x.Change)<margin ? "about the same" : x.Change>0 ? "higher" : "lower")}"))}"+
                (same ? ", all by about the same amount" : "")+".");
        }
        foreach(var r in results) lines.Add($"{r.Device} against its own usual behaviour: {(r.Unusual.Length>0 ? "stood out" : r.Missing.Any(g=>g.OthersReported) ? "readings missing" : r.CoveragePercent<LeastCoverage ? "too little was recorded to judge" : r.Stops.Any(s=>!s.Routine) ? "stopped at an unusual time" : r.NotComparable.Length>0 ? "nothing unusual in what can be judged" : "nothing unusual")}.");
        if(alike) lines.Add(BehavedAlike);
        return lines.ToArray();
    }
}
