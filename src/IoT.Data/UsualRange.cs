using System.Collections.Concurrent;
using DeviceSample=IoT.Data.TelemetryQueries.DeviceObservation;

namespace IoT.Data;

// What is usual for a device under similar conditions: the median of comparable past snapshots, plus or minus three robust deviations.
public sealed class UsualRange
{
    public record struct Conditions(DateTime Time,double? Load,bool Running,double? Outdoor);
    // Without a range, Conditions explains why.
    public record Range(double Low,double High,double Median,int Snapshots,int Days,string Conditions);
    public record Result(Range? Range,string Reason);
    const int MinimumSnapshots=40,MinimumDays=14;

    // How far outside the usual range is worth attention, for metrics without a configured limit.
    public static double Margin(string unit)=>unit switch {"°C"=>1.5,"L/min"=>1.5,"bar"=>0.2,"mm/s"=>0.2,"A"=>0.5,"rpm"=>5,_=>5};

    readonly Conditions[] conditions;
    readonly Dictionary<string,double[]> values;
    readonly HashSet<string> temperatures;
    readonly bool hasLoad;
    // What replaces or completes the load when looking for comparable readings.
    enum Match { LoadOnly,Weather,Season }
    readonly ConcurrentDictionary<(string,Match,int,bool,int,int,int),Result> cache=new();

    public UsualRange(TelemetryQueries.Device device,DeviceSample[] snapshots,Func<DateTime,double?> outdoor)
    {
        temperatures=device.Metrics.Where(m=>m.Unit=="°C").Select(m=>m.Name).ToHashSet();
        hasLoad=snapshots.Any(s=>s.Values.ContainsKey("Load"));
        // An averaged snapshot in which the equipment started or stopped fits neither state.
        snapshots=snapshots.Where(s=>s.Values.GetValueOrDefault("Running") is null or 0 or 1).ToArray();
        conditions=snapshots.Select(s=>At(s,outdoor(s.Time))).ToArray();
        values=snapshots.SelectMany(s=>s.Values.Keys).Distinct().ToDictionary(name=>name,
            name=>snapshots.Select(s=>s.Values.GetValueOrDefault(name) ?? double.NaN).ToArray());
    }

    public static Conditions At(DeviceSample s,double? outdoor)=>
        new(s.Time,s.Values.GetValueOrDefault("Load"),s.Values.GetValueOrDefault("Running") is null or >=0.5,outdoor);

    public Result For(string metric,Conditions at)
    {
        // Weather moves temperatures. For flow, pressure and the like it would only leave fewer days to compare with,
        // and then a few weeks with an unnoticed fault could pass as usual. Without a load or the weather, hour and season stand in.
        var match=!hasLoad ? Match.Season : !temperatures.Contains(metric) ? Match.LoadOnly : at.Outdoor is not null ? Match.Weather : Match.Season;
        if(hasLoad && at.Load is null) return new(null,"Load is not reported, so similar conditions cannot be found.");
        var season=match==Match.Season;
        var key=(metric,match,hasLoad ? (int)Math.Round(at.Load!.Value) : 0,at.Running,match==Match.Weather ? (int)Math.Round(at.Outdoor!.Value) : 0,
            season ? at.Time.Hour : 0,season ? at.Time.DayOfYear : 0);
        return cache.GetOrAdd(key,Find);
    }

    Result Find((string Metric,Match Match,int Load,bool Running,int Outdoor,int Hour,int Day) key)
    {
        var described=string.Join(", ",new[] {
            hasLoad ? $"load {key.Load} %" : null,hasLoad && !key.Running ? "stopped" : null,
            key.Match switch {Match.Weather=>$"{key.Outdoor} °C outdoors",Match.Season=>$"around {key.Hour:00}:00 UTC at this time of year",_=>null}}.OfType<string>());
        if(!values.TryGetValue(key.Metric,out var series)) return new(null,"No past readings of this metric.");
        static double Cyclic(double a,double b,double period) { var d=Math.Abs(a-b)%period; return Math.Min(d,period-d); }
        var found=new List<double>();
        var days=new HashSet<DateTime>();
        // Look close first, then a little further.
        foreach(var width in new[] {1,1.7})
        {
            found.Clear(); days.Clear();
            for(int i=0;i<conditions.Length;i++)
            {
                var c=conditions[i];
                if(double.IsNaN(series[i]) || hasLoad && (c.Running!=key.Running || !(Math.Abs((c.Load ?? double.NaN)-key.Load)<=3*width)) ||
                    key.Match==Match.Weather && !(Math.Abs((c.Outdoor ?? double.NaN)-key.Outdoor)<=2*width) ||
                    key.Match==Match.Season && (Cyclic(c.Time.Hour,key.Hour,24)>1.5*width || Cyclic(c.Time.DayOfYear,key.Day,365.25)>20*width)) continue;
                found.Add(series[i]); days.Add(c.Time.Date);
            }
            if(found.Count>=MinimumSnapshots && days.Count>=MinimumDays) break;
        }
        if(found.Count<MinimumSnapshots || days.Count<MinimumDays)
            return new(null,$"Too little comparable history to judge: {found.Count} snapshots on {days.Count} days at {described}. At least {MinimumSnapshots} on {MinimumDays} days are needed.");
        var median=Median(found);
        var spread=3*1.4826*Median(found.Select(v=>Math.Abs(v-median)).ToList());
        return new(new(Math.Round(median-spread,2),Math.Round(median+spread,2),Math.Round(median,2),found.Count,days.Count,described),"");
    }

    static double Median(List<double> list)
    {
        list.Sort();
        var middle=list.Count/2;
        return list.Count%2==1 ? list[middle] : (list[middle-1]+list[middle])/2;
    }

    // The latest value at or before a time, if it is recent enough to describe the weather then.
    public static Func<DateTime,double?> Outdoor(DeviceSample[] weather)
    {
        var known=weather.Where(s=>s.Values.GetValueOrDefault("OutdoorTemperature") is not null).ToArray();
        var times=known.Select(s=>s.Time).ToArray();
        return time=>{
            var i=Array.BinarySearch(times,time);
            if(i<0) i=~i-1;
            return i>=0 && time-times[i]<=TimeSpan.FromMinutes(30) ? known[i].Values["OutdoorTemperature"] : null;
        };
    }
}
