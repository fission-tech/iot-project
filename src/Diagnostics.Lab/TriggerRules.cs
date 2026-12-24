using IoT.Data;
using static Diagnostics.Lab.Triggers;
using DeviceSample=IoT.Data.TelemetryQueries.DeviceObservation;

namespace Diagnostics.Lab;

// Status is a plain sentence for the operator. It becomes the finding when the state is anomalous.
record Verdict(FaultState State,string Status,DeviceSample[]? Samples=null,Dictionary<string,double>? Limits=null);

// Pure checks shared by the live monitor and the scorecard. Unknown neither opens nor closes an incident.
static class TriggerRules
{
    // Seconds of readings that a trigger looks at.
    public static int Span(Trigger t)=>t.Kind switch {
        "rate"=>t.Settings.WindowMinutes!.Value*60+t.ForSeconds,"stuck"=>t.Settings.WindowMinutes!.Value*60,_=>t.ForSeconds
    };

    // The metrics a trigger reads, with units. Load and Running describe the conditions.
    public static Dictionary<string,string> Signals(Trigger t,TelemetryQueries.Device device)
    {
        string?[] compared=t.Settings.CompareMetric==NetVolume ? ["InletFlow","OutletFlow"] : [t.Settings.CompareMetric];
        string?[] names=[t.Metric,..compared,"Load","Running"];
        return names.OfType<string>().Distinct().Select(name=>device.Metrics.FirstOrDefault(m=>m.Name==name)).OfType<TelemetryQueries.Metric>()
            .ToDictionary(m=>m.Name,m=>Boolean(m) ? "boolean" : m.Unit);
    }

    // One fault usually disturbs several readings. These two types add to an incident that is already open on the device,
    // unless it is less severe. Every other type always raises its own incident.
    public static bool Joins(Trigger t,string openSeverity)=>t.Kind is "deviation" or "stuck" && Array.IndexOf(Severities,openSeverity)>=Array.IndexOf(Severities,t.Severity);

    // The newest sample may be two polls old.
    public static bool Fresh(DeviceSample[] samples,DateTime now,int interval)=>samples.Length>0 && now-samples[^1].Time<=TimeSpan.FromSeconds(2*interval+2);

    // Samples are in time order, end now and are checked for freshness by the caller.
    public static Verdict Evaluate(Trigger t,DeviceSample[] samples,int interval,string unit="",UsualRange? usual=null,Func<DateTime,double?>? outdoor=null)
    {
        var s=t.Settings;
        var metric=t.Metric!;
        samples=samples.Where(x=>x.Values.GetValueOrDefault(metric) is not null).ToArray();
        if(samples.Length==0) return new(FaultState.Unknown,"Waiting for good readings.");
        var end=samples[^1].Time;
        var window=Last(samples,end,t.Kind=="stuck" ? s.WindowMinutes!.Value*60 : t.ForSeconds,interval);
        if(window is null) return new(FaultState.Unknown,"Waiting for enough readings without gaps.");
        double V(DeviceSample x)=>x.Values[metric]!.Value;
        var shown=$"{metric} {Number(V(window[^1]))} {unit}".TrimEnd();
        var lasted=$"for {Duration(t.ForSeconds)}";
        FaultState State(Func<DeviceSample,double?> beyond)
        {
            // Positive is beyond the limit, negative is past the recovery level.
            var judged=window.Select(beyond).ToArray();
            return judged.Any(b=>b is null) ? FaultState.Unknown : judged.All(b=>b>=0) ? FaultState.Anomalous : judged.All(b=>b<=-1) ? FaultState.Normal : FaultState.Unknown;
        }
        // Scales a distance so that 0 is the limit and -1 is the recovery level.
        double Scale(double distance,double limit,double clear)=>(distance-limit)/(limit-clear);
        switch(t.Kind)
        {
            case "threshold":
            {
                var state=State(x=>Scale(V(x),s.Limit!.Value,s.Clear!.Value));
                return new(state,state==FaultState.Anomalous ? $"{shown}. It has been {s.Direction} {Number(s.Limit!.Value)} {unit}".TrimEnd()+$" {lasted}." : $"{shown}.",
                    window,new() {["Limit"]=s.Limit!.Value,["Recovers at"]=s.Clear!.Value});
            }
            case "rate":
            {
                var back=TimeSpan.FromMinutes(s.WindowMinutes!.Value);
                double? Change(DeviceSample x)
                {
                    var i=Array.FindLastIndex(samples,y=>y.Time<=x.Time-back+TimeSpan.FromSeconds(interval*0.5));
                    return i>=0 && x.Time-back-samples[i].Time<=TimeSpan.FromSeconds(1.6*interval) ? V(x)-V(samples[i]) : null;
                }
                double Signed(double change)=>s.Direction=="rising" ? change : s.Direction=="falling" ? -change : Math.Abs(change);
                var state=State(x=>Change(x) is { } c ? Scale(Signed(c),s.Limit!.Value,s.Clear!.Value) : null);
                var latest=Change(window[^1]);
                return new(state,latest is null ? "Waiting for enough readings without gaps." :
                    $"{shown}, a change of {Number(latest.Value)} {unit} in {s.WindowMinutes} minutes"+(state==FaultState.Anomalous ? $", past the limit of {Number(s.Limit!.Value)} {lasted}." : "."),
                    samples,new() {["Change limit"]=s.Limit!.Value,["Recovers at"]=s.Clear!.Value,["Window minutes"]=s.WindowMinutes.Value});
            }
            case "stuck":
            {
                var compare=Compare(window,s.CompareMetric!);
                if(compare is null) return new(FaultState.Unknown,"Waiting for good readings.");
                var moved=window.Max(V)-window.Min(V);
                var (name,compareUnit)=s.CompareMetric==NetVolume ? ("net flow","L") : (s.CompareMetric!,"");
                var change=compare.Max()-compare.Min();
                var state=moved<=s.Limit && change>=s.CompareChange ? FaultState.Anomalous : moved>2*s.Limit ? FaultState.Normal : FaultState.Unknown;
                return new(state,$"{shown}. It moved by {Number(moved)} in {s.WindowMinutes} minutes while {name} "+
                    (s.CompareMetric==NetVolume ? "added up to" : "changed by")+$" {Number(change)} {compareUnit}".TrimEnd()+
                    (state==FaultState.Anomalous ? ". The reading may be stuck." : "."),window,
                    new() {["Largest stuck change"]=s.Limit!.Value,[s.CompareMetric+" change"]=s.CompareChange!.Value,["Window minutes"]=s.WindowMinutes!.Value});
            }
            default:
            {
                // An open incident and its recovery both need every reading to have a comparable range.
                var ranges=window.Select(x=>usual!.For(metric,UsualRange.At(x,outdoor!(x.Time)))).ToArray();
                if(ranges.FirstOrDefault(r=>r.Range is null) is { } missing) return new(FaultState.Unknown,missing.Reason);
                // It recovers only near the middle of the range, so that a fault that varies with load does not open an incident every day.
                FaultState Side(int sign)
                {
                    var i=0;
                    return State(x=>{
                        var r=ranges[i++].Range!;
                        var half=r.High-r.Median;
                        return Scale(sign*(V(x)-r.Median),half+s.Limit!.Value,Math.Max(half,s.Limit.Value)/2);
                    });
                }
                var above=s.Direction=="below" ? FaultState.Normal : Side(1);
                var below=s.Direction=="above" ? FaultState.Normal : Side(-1);
                var state=above==FaultState.Anomalous || below==FaultState.Anomalous ? FaultState.Anomalous :
                    above==FaultState.Normal && below==FaultState.Normal ? FaultState.Normal : FaultState.Unknown;
                var range=ranges[^1].Range!;
                return new(state,$"{shown}. Usual is {Number(range.Low)}–{Number(range.High)} at {range.Conditions}, from {range.Snapshots} snapshots on {range.Days} days"+
                    (state==FaultState.Anomalous ? $". It has been outside by at least {Number(s.Limit!.Value)} {lasted}." : "."),window,
                    new() {["Usual low"]=range.Low,["Usual high"]=range.High,["Distance outside"]=s.Limit!.Value});
            }
        }
    }

    // The samples in the last seconds, or null when too many are missing to judge.
    static DeviceSample[]? Last(DeviceSample[] samples,DateTime end,int seconds,int interval)
    {
        var expected=Math.Max(3,seconds/interval);
        var from=end.AddSeconds(-seconds);
        var first=Array.FindIndex(samples,x=>x.Time>from);
        var window=samples[first..];
        // Fewer than three readings cannot confirm a condition. Long windows tolerate a few lost polls.
        return window.Length>=Math.Max(3,0.9*expected-1) && window.Zip(window.Skip(1)).All(p=>p.Second.Time-p.First.Time<=TimeSpan.FromSeconds(Math.Max(3.5*interval,seconds/20.0))) ? window : null;
    }

    static double[]? Compare(DeviceSample[] window,string metric)
    {
        if(metric!=NetVolume) return window.All(x=>x.Values.GetValueOrDefault(metric) is not null) ? window.Select(x=>x.Values[metric]!.Value).ToArray() : null;
        if(window.Any(x=>x.Values.GetValueOrDefault("InletFlow") is null || x.Values.GetValueOrDefault("OutletFlow") is null)) return null;
        // Litres in minus litres out since the start of the window.
        var total=0d;
        return window.Select((x,i)=>i==0 ? 0 : total+=(x.Values["InletFlow"]!.Value-x.Values["OutletFlow"]!.Value)*(x.Time-window[i-1].Time).TotalMinutes).ToArray();
    }

    public static Verdict Event(Trigger t,TelemetryQueries.LifecycleEvent[] events,string device,DateTime now)
    {
        var s=t.Settings;
        var count=events.Count(e=>e.Device==(device==Gateway ? "" : device) && e.Kind==s.Event && e.Time>now.AddMinutes(-s.WindowMinutes!.Value));
        var state=count>=s.Count ? FaultState.Anomalous : count<=s.Count/2 ? FaultState.Normal : FaultState.Unknown;
        var name=s.Event!.EndsWith("BIRTH") ? "connected" : "disconnected";
        return new(state,$"{device} {name} {count} {(count==1 ? "time" : "times")} in {s.WindowMinutes} minutes.",
            Limits:new() {["Events"]=s.Count!.Value,["Window minutes"]=s.WindowMinutes!.Value});
    }

    public static string Duration(double seconds)=>seconds<120 ? $"{seconds:0} seconds" : seconds<7200 ? $"{seconds/60:0} minutes" : $"{seconds/3600:0.0} hours";
}

// Tells one silent device from a gateway or data source that stopped for every device.
sealed class OutageWatch(int pollSeconds=5)
{
    readonly Dictionary<(string,string),DateTime> watchedSince=[];
    readonly Dictionary<(string,string),DateTime> reportingSince=[];
    bool started;
    DateTime commonEnd=DateTime.MinValue,blindEnd=DateTime.MinValue,checkedAt=DateTime.MinValue;

    // A slow check is not a sleeping computer, so only the time after it counts as a gap.
    // Above five minutes a sleep is more likely. With the default triggers all timing out, a check took 80 seconds.
    public void Finished(DateTime now) { if(now-checkedAt<TimeSpan.FromMinutes(5)) checkedAt=now; }
    // Nothing could be observed, and the Historian may need a moment to write again. Everything gets a full waiting period.
    public void Blind(DateTime now) { commonEnd=blindEnd=now; reportingSince.Clear(); }

    public List<(Trigger Trigger,string Device,Verdict Verdict)> Assess(Trigger[] triggers,TelemetryQueries.Device[] devices,
        IReadOnlyDictionary<(string Device,string Metric),DateTime> last,DateTime now,string gatewayHint="")
    {
        // Old readings after a start or a computer's sleep do not show that a device is silent now.
        if(now-checkedAt>TimeSpan.FromSeconds(Math.Max(30,3*pollSeconds))) Blind(now);
        checkedAt=now;
        var enabled=devices.Where(d=>d.Enabled && d.Metrics.Length>0).ToArray();
        var series=enabled.SelectMany(d=>d.Metrics.Select(m=>(Key:(d.Id,m.Name),Interval:Math.Max(1,d.PollIntervalSeconds)))).ToArray();
        foreach(var gone in watchedSince.Keys.Except(series.Select(x=>x.Key)).ToArray()) { watchedSince.Remove(gone); reportingSince.Remove(gone); }
        foreach(var (key,_) in series)
            // A series that was just added or enabled gets a full waiting period before it counts as silent.
            watchedSince.TryAdd(key,!started && last.ContainsKey(key) ? DateTime.MinValue : now);
        started=true;
        var results=new List<(Trigger,string,Verdict)>();
        if(series.Length==0) return results;

        DateTime Last((string,string) key)=>last.TryGetValue(key,out var time) && time>watchedSince[key] ? time : watchedSince[key];
        foreach(var (key,interval) in series)
            if(!last.TryGetValue(key,out var time) || now-time>TimeSpan.FromSeconds(2.5*interval)) reportingSince.Remove(key);
            else reportingSince.TryAdd(key,time);
        // Three readings in a row, not one that happens to be recent.
        bool Steady((string,string) key,int interval)=>reportingSince.TryGetValue(key,out var since) && last[key]-since>=TimeSpan.FromSeconds(1.8*interval);

        var slowest=series.Max(x=>x.Interval);
        var newest=series.Max(x=>Last(x.Key));
        var allSilent=now-newest>TimeSpan.FromSeconds(3*slowest);
        if(allSilent) commonEnd=now;
        foreach(var t in triggers.Where(t=>t.Kind=="outage"))
        {
            if(t.Device==Gateway)
            {
                var limit=Math.Max(t.ForSeconds,3*slowest);
                var state=allSilent && now-newest>=TimeSpan.FromSeconds(limit) && now-blindEnd>=TimeSpan.FromSeconds(limit) ? FaultState.Anomalous :
                    series.Any(x=>Steady(x.Key,x.Interval)) ? FaultState.Normal : FaultState.Unknown;
                results.Add((t,Gateway,new(state,state==FaultState.Anomalous ?
                    $"No device has sent a reading since {newest:yyyy-MM-dd HH:mm:ss} UTC. All {enabled.Length} enabled devices stopped together, so the gateway, broker or Historian is the likely cause. The state of the equipment is unknown. {gatewayHint}".TrimEnd() :
                    state==FaultState.Normal ? "Readings are arriving." : "Waiting for steady readings.",Limits:new() {["Silent seconds"]=limit})));
                continue;
            }
            foreach(var d in enabled.Where(d=>t.Device==d.Id || t.Device==AllDevices && !triggers.Any(o=>o.Kind=="outage" && o.Device==d.Id && o.Metric is null)))
            {
                var interval=Math.Max(1,d.PollIntervalSeconds);
                var limit=TimeSpan.FromSeconds(Math.Max(t.ForSeconds,3*interval));
                var watched=d.Metrics.Where(m=>t.Metric is null || m.Name==t.Metric).Select(m=>(d.Id,m.Name)).ToArray();
                // After a common outage every device gets a full waiting period to come back.
                bool Silent((string,string) key)=>now-new DateTime(Math.Max(Last(key).Ticks,commonEnd.Ticks))>=limit &&
                    series.Any(o=>Last(o.Key)-Last(key)>=TimeSpan.FromSeconds(2.5*interval));
                var silent=watched.Where(Silent).ToArray();
                var state=silent.Length>0 ? FaultState.Anomalous : watched.All(key=>Steady(key,interval)) ? FaultState.Normal : FaultState.Unknown;
                string status;
                if(silent.Length==0) status=state==FaultState.Normal ? "Reporting." : allSilent ? "All devices are silent, so this device is not judged separately." : "Waiting for steady readings.";
                else
                {
                    var known=silent.Where(last.ContainsKey).Select(key=>last[key]).ToArray();
                    var since=known.Length==0 ? "No reading has ever arrived" : $"No good reading since {known.Min():yyyy-MM-dd HH:mm:ss} UTC";
                    status=silent.Length==d.Metrics.Length ? $"{since} from {d.Id}. Other devices kept reporting, so the gateway is working. The state of {d.Id} is unknown." :
                        $"{since} for {string.Join(", ",silent.Select(k=>k.Item2))} on {d.Id}. Its other readings still arrive.";
                }
                results.Add((t,d.Id,new(state,status,Limits:new() {["Silent seconds"]=limit.TotalSeconds})));
            }
        }
        return results;
    }
}
