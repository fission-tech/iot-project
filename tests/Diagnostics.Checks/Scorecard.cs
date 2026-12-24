using System.Text;
using Diagnostics.Lab;
using IoT.Data;
using Microsoft.Extensions.Configuration;
using Sample=IoT.Data.TelemetryQueries.DeviceObservation;

// Runs the default triggers over generated years at live 10-second resolution and compares them with the hidden faults.
// The application never sees the fault list. Only this file does.
static class Scorecard
{
    public static readonly TelemetryQueries.Device[] Fleet=LabFleet.Devices.Select(d=>new TelemetryQueries.Device(d.Id,d.Id,true,LabFleet.Interval,
        d.Metrics.Select(m=>new TelemetryQueries.Metric(m.Name,m.Name,m.Unit,m.Register,m.IsBit ? "bool" : "int16")).ToArray())).ToArray();

    // Give start dates, such as 2022-03-17, to measure years that were not used while building the triggers.
    public static void Run(string[] starts)
    {
        var first=new DateTime(2025,12,22,0,0,0,DateTimeKind.Utc);
        var runs=starts.Length>0 ? starts.Select(s=>DateTime.Parse(s,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AdjustToUniversal|System.Globalization.DateTimeStyles.AssumeUniversal))
            .Select(start=>Task.Run(()=>Year(start,true,true))).ToArray() : new Func<string>[] {
            ()=>Year(first,true,true),
            ()=>Year(new DateTime(2024,6,3,0,0,0,DateTimeKind.Utc),true,false),
            ()=>Year(new DateTime(2023,9,14,0,0,0,DateTimeKind.Utc),true,false),
            ()=>Year(first,false,false)
        }.Select(run=>Task.Run(run)).ToArray();
        foreach(var run in runs) Console.WriteLine(run.Result);
    }

    static Sample Observation(DateTime time,TelemetryQueries.Device device,double[] values)=>
        new(time,device.Metrics.Zip(values).ToDictionary(x=>x.First.Name,x=>(double?)x.Second));

    // What the application would have learned from a stored year.
    public static Dictionary<string,UsualRange> Learn(IEnumerable<YearHistory.Snapshot> snapshots)
    {
        var stored=snapshots.Where(s=>s.Values is not null).GroupBy(s=>s.Device).ToDictionary(g=>g.Key,g=>g.Select(s=>Observation(s.Time,Fleet.Single(d=>d.Id==g.Key),s.Values!)).ToArray());
        var outdoor=UsualRange.Outdoor(stored.GetValueOrDefault("Weather-01",[]));
        return Fleet.ToDictionary(d=>d.Id,d=>new UsualRange(d,stored.GetValueOrDefault(d.Id,[]),outdoor));
    }

    record Alarm(string Device,Trigger Trigger,DateTime Time,bool Joined,string Status);

    static string Year(DateTime start,bool history,bool scout)
    {
        var triggers=Triggers.Defaults(new ConfigurationBuilder().Build()).Select((d,i)=>d.Trigger with { Id=i+1 }).ToArray();
        var rules=triggers.Where(t=>t.Kind=="signature").Select(t=>(Trigger:t,Rule:DeviceRules.Build(t))).ToArray();
        var slow=triggers.Where(t=>t.Kind is "threshold" or "rate" or "stuck" or "deviation").Select(t=>(Trigger:t,Device:Fleet.Single(d=>d.Id==t.Device))).ToArray();
        // Like the application, leave out the past incidents that were reported.
        var reported=YearHistory.Faults(start.AddYears(-1)).Where(f=>f.Report is not null).ToLookup(f=>f.Device,f=>(f.Start.AddHours(f.Report!.DetectedAfterHours)-UsualRanges.Lead(f.Scenario=="offline" ? "outage" : null),f.End));
        var usual=history ? Learn(YearHistory.Generate(start.AddYears(-1),start).Where(s=>!UsualRanges.Disturbed(reported[s.Device].ToArray(),s.Time))) : [];
        var stored=new List<YearHistory.Snapshot>();
        // The heatwave is weather, not an equipment fault. Alerts during it count as false alarms.
        var faults=YearHistory.Faults(start).Where(f=>f.Scenario!="heatwave").ToArray();
        var recent=Fleet.ToDictionary(d=>d.Id,_=>new Queue<Sample>());
        var signature=rules.ToDictionary(r=>r.Rule.Device,_=>new Queue<Sample>());
        var latest=new Dictionary<string,Sample>();
        var opened=new Dictionary<string,Sample[]>();
        var last=new Dictionary<(string Device,string Metric),DateTime>();
        var watch=new OutageWatch(60);
        var open=new Dictionary<(string Device,string Name),Trigger>();
        var alarms=new List<Alarm>();
        var incidents=new List<(string Device,string Name,DateTime From,DateTime? To)>();
        var unjudged=0; var judged=0;
        var reviews=new List<(DateTime Time,(string Device,string Metric)[] New,int Tokens)>();
        var flags=new List<(DateTime Time,string Device,string Metric,string Text)>();
        var raised=new Dictionary<(string,string),DateTime>();
        var five=Fleet.ToDictionary(d=>d.Id,_=>new List<Sample>());
        var hours=Fleet.ToDictionary(d=>d.Id,_=>new List<Sample>());
        double? outside=null;
        double? Outdoor(DateTime _)=>outside;

        void Apply(Trigger t,string device,FaultState state,DateTime time,string status)
        {
            var key=(device,t.Name);
            if(state==FaultState.Normal && open.Remove(key))
            {
                var i=incidents.FindLastIndex(x=>x.Device==device && x.Name==t.Name);
                incidents[i]=incidents[i] with { To=time };
            }
            if(state!=FaultState.Anomalous || open.ContainsKey(key)) return;
            var joined=open.Any(o=>o.Key.Device==device && TriggerRules.Joins(t,o.Value.Severity));
            if(!alarms.Any(a=>joined && a.Joined && a.Device==device && a.Trigger==t && time-a.Time<TimeSpan.FromDays(1))) alarms.Add(new(device,t,time,joined,status));
            if(!joined) { open[key]=t; incidents.Add((device,t.Name,time,null)); }
        }

        void Observe(DateTime time,LabFleet.Model[] models)
        {
            foreach(var model in models)
            {
                if(model.Control.Scenario=="offline") { if(signature.TryGetValue(model.Device.Id,out var gone)) gone.Clear(); continue; }
                var device=Fleet[model.Device.UnitId-1];
                var sample=Observation(time,device,model.Values);
                if(device.Id=="Weather-01") outside=model.Values[0];
                var queue=recent[device.Id];
                queue.Enqueue(sample);
                latest[device.Id]=sample;
                while(queue.Peek().Time<time.AddMinutes(-125)) queue.Dequeue();
                foreach(var m in device.Metrics) last[(device.Id,m.Name)]=time;
            }
            foreach(var (t,rule) in rules)
            {
                if(models.Single(m=>m.Device.Id==rule.Device).Control.Scenario=="offline") continue;
                var samples=signature[rule.Device];
                samples.Enqueue(latest[rule.Device]);
                if(samples.Count>rule.Samples) samples.Dequeue();
                if(samples.Count<rule.Samples) continue;
                var now=samples.ToArray();
                var state=rule.Evaluate(now);
                var isOpen=open.ContainsKey((rule.Device,rule.Pattern));
                if(state==FaultState.Unknown && isOpen && rule.Released?.Invoke(opened[rule.Device],now)==true) state=FaultState.Normal;
                if(state==FaultState.Anomalous && !isOpen) opened[rule.Device]=now;
                Apply(t,rule.Device,state,time,"");
            }
            if(time.Second==0)
                foreach(var (t,device,verdict) in watch.Assess(triggers,Fleet,last,time)) Apply(t,device,verdict.State,time,verdict.Status);
            if(time is { Second:0 } && time.Minute%10==0)
                foreach(var (t,device) in slow)
                {
                    if(recent[device.Id] is not { Count:>0 } queue || time-latest[device.Id].Time>TimeSpan.FromSeconds(22) || t.Kind=="deviation" && !usual.ContainsKey(device.Id)) continue;
                    var from=time.AddSeconds(-TriggerRules.Span(t)-30);
                    var verdict=TriggerRules.Evaluate(t,queue.Where(s=>s.Time>=from).ToArray(),LabFleet.Interval,device.Metrics.Single(m=>m.Name==t.Metric).Unit,usual.GetValueOrDefault(device.Id),Outdoor);
                    if(t.Kind=="deviation") { judged++; if(verdict.Status.StartsWith("Too little")) unjudged++; }
                    Apply(t,device.Id,verdict.State,time,verdict.Status);
                }
        }

        Sample Average(Sample[] samples,DateTime time)=>new(time,samples[0].Values.Keys.ToDictionary(k=>k,k=>samples.Average(s=>s.Values[k])));
        var end=start.AddYears(1);
        void Step(DateTime time,LabFleet.Model[] models)
        {
            Observe(time,models);
            if(!scout || time.Second!=50 || time.Minute%5!=4) return;
            foreach(var d in Fleet)
            {
                var part=recent[d.Id].Reverse().TakeWhile(s=>s.Time>time.AddMinutes(-5)).ToArray();
                if(part.Length>0) five[d.Id].Add(Average(part,time.AddSeconds(-290)));
                if(time.Minute!=59) continue;
                part=five[d.Id].Where(s=>s.Time>=time.AddMinutes(-60)).ToArray();
                if(part.Length>0) hours[d.Id].Add(Average(part,time.AddSeconds(-3590)));
                five[d.Id].RemoveAll(s=>s.Time<time.AddHours(-24)); hours[d.Id].RemoveAll(s=>s.Time<time.AddDays(-7));
            }
            if(time.Minute!=59 || time.Hour%8!=7 || time<start.AddDays(1)) return;
            var outdoor=UsualRange.Outdoor(hours["Weather-01"].Concat(five["Weather-01"]).OrderBy(s=>s.Time).ToArray());
            double? Known(DateTime t)=>outdoor(t) ?? outdoor(t.AddMinutes(-30));
            var summaries=Fleet.Select(d=>Scout.Summarize(d,five[d.Id].ToArray(),hours[d.Id].ToArray(),usual[d.Id],Known,[],time)).ToArray();
            foreach(var s in summaries) foreach(var (m,flag) in s.Flags) flags.Add((time,s.Device,m,flag));
            // Assume that the model raises every new flag, which then stays quiet for three days.
            var fresh=summaries.SelectMany(s=>s.Flags.Keys.Select(m=>(s.Device,Metric:m))).Where(f=>!open.Keys.Any(o=>o.Device==f.Device) &&
                !(raised.TryGetValue(f,out var before) && time-before<TimeSpan.FromDays(3))).ToArray();
            foreach(var f in fresh) raised[f]=time;
            if(fresh.Length>0 || reviews.Count==0) reviews.Add((time,fresh,Scout.Tokens(2300+300+Scout.Describe(summaries).Length+500)));
        }
        var learned=start;
        foreach(var snapshot in YearHistory.Generate(start,end,Step))
        {
            if(history) continue;
            stored.Add(snapshot);
            // Without earlier history the usual range is rebuilt weekly from what has been seen so far. Like the application, it leaves out known incidents.
            if(snapshot.Time<learned.AddDays(7)) continue;
            learned=learned.AddDays(7);
            var disturbed=incidents.ToLookup(i=>i.Device,i=>(i.From-UsualRanges.Lead(triggers.First(t=>t.Name==i.Name).Kind),i.To ?? end));
            usual=Learn(stored.Where(s=>!UsualRanges.Disturbed(disturbed[s.Device].ToArray(),s.Time)));
        }

        var text=new StringBuilder($"\nYear from {start:yyyy-MM-dd}, "+(history ? "after one year of stored history" : "starting with no history")+"\n");
        // Readings need a few minutes to settle after a fault ends.
        YearHistory.Fault? Fault(Alarm a)=>faults.FirstOrDefault(f=>(f.Device==a.Device) && a.Time>=f.Start && a.Time<f.End.AddMinutes(5));
        foreach(var f in faults)
        {
            var mine=alarms.Where(a=>Fault(a)==f).ToArray();
            string When(Alarm? a)=>a is null ? "missed" : $"{(a.Time-f.Start).TotalHours:0.0} h";
            text.AppendLine($"{f.Start:yyyy-MM-dd} {f.Device,-9} {f.Scenario,-13} {(f.Gradual ? "gradual" : "sudden"),-8} built-in rules {When(mine.FirstOrDefault(a=>a.Trigger.Kind=="signature")),-8} all triggers {When(mine.FirstOrDefault()),-8} "+
                $"{mine.FirstOrDefault()?.Trigger.Name}, {mine.Count(a=>!a.Joined)} incidents");
        }
        int Found(Func<Alarm,bool> which)=>faults.Count(f=>alarms.Any(a=>which(a) && Fault(a)==f));
        var wrong=alarms.Where(a=>!a.Joined && Fault(a) is null).ToArray();
        text.AppendLine($"Built-in rules found {Found(a=>a.Trigger.Kind=="signature")} of {faults.Length}, false alarms {wrong.Count(a=>a.Trigger.Kind=="signature")}. "+
            $"All default triggers found {Found(_=>true)} of {faults.Length}, false alarms {wrong.Length}.");
        text.AppendLine($"The deviation triggers had too little comparable history for {100d*unjudged/Math.Max(1,judged):0.0}% of their checks.");
        foreach(var a in wrong.Take(12)) text.AppendLine($"  False alarm {a.Device} {a.Time:yyyy-MM-dd HH:mm} {a.Trigger.Name}. {a.Status}");
        if(scout)
        {
            bool During((string Device,string Metric) f,DateTime t)=>YearHistory.Faults(start).Any(x=>(x.Device==f.Device || x.Scenario=="heatwave") && t>=x.Start && t<x.End.AddDays(1));
            var asked=reviews.Where(r=>r.New.Length>0).ToArray();
            text.AppendLine($"Scout, three reviews a day: {asked.Length} of 1092 reviews had a new flag and would ask the model, about {(asked.Length==0 ? 0 : asked.Average(r=>r.Tokens)):0} tokens each. "+
                $"{asked.Count(r=>r.New.All(f=>!During(f,r.Time)))} of them had no fault or heatwave behind any flag.");
            text.AppendLine($"Without any trigger, the scout's own flags would point at {faults.Count(f=>flags.Any(x=>x.Device==f.Device && x.Time>=f.Start && x.Time<f.End.AddHours(8)))} of {faults.Length} faults.");
            foreach(var group in asked.SelectMany(r=>r.New.Select(f=>(r.Time,f))).Where(x=>!During(x.f,x.Time)).GroupBy(x=>x.f)) text.AppendLine($"  Flag without a cause: {group.Key.Device} {group.Key.Metric}, {group.Count()} times, first {group.First().Time:yyyy-MM-dd HH:mm}. {flags.First(x=>x.Time==group.First().Time && x.Device==group.Key.Device && x.Metric==group.Key.Metric).Text}");
        }
        return text.ToString();
    }
}
