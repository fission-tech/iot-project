using System.Net;
using System.Text;
using System.Text.Json;
using Diagnostics.Lab;
using IoT.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Sample=IoT.Data.TelemetryQueries.DeviceObservation;
using static Expect;

// Trigger types, outages, alerts and the scout, with generated readings and a scripted model.
static class SensingChecks
{
    static readonly DateTime Start=new(2026,12,1,0,0,0,DateTimeKind.Utc);
    static readonly TelemetryQueries.Device[] Fleet=Scorecard.Fleet;
    static TelemetryQueries.Device Device(string id)=>Fleet.Single(d=>d.Id==id);
    static Sample[] Series(int count,Func<int,(string Name,double? Value)[]> at)=>
        Enumerable.Range(0,count).Select(i=>new Sample(Start.AddSeconds(10*i),at(i).ToDictionary(x=>x.Name,x=>x.Value))).ToArray();
    static Trigger Make(string kind,string device,string? metric,TriggerSettings settings,int seconds=60,string severity="warning",string name="Test")=>
        Triggers.Validate(new(0,name,device,kind,metric,settings,seconds,severity,true),Fleet);
    static void Refused(string what,Func<object> make) { try { make(); } catch(ArgumentException) { return; } throw new Exception("Must be refused: "+what); }

    public static async Task Run(string directory)
    {
        Validation();
        Conditions();
        Usual();
        Outages();
        await Incidents(directory);
        await Unavailable(directory);
        Upgrade(directory);
        await Scouting(directory);
    }

    static void Validation()
    {
        foreach(var (_,t) in Triggers.Defaults(new ConfigurationBuilder().Build())) Triggers.Validate(t,Fleet);
        var configured=Triggers.Defaults(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {["Pump-02:FlowDeficit"]="18",["Tank-01:Enabled"]="false"}).Build());
        That(configured.Single(d=>d.Key=="signature/Pump-02").Trigger.Settings.Signature!["FlowDeficit"]==18 && !configured.Single(d=>d.Key=="signature/Tank-01").Trigger.Enabled,
            "Existing monitoring configuration becomes the first trigger settings");
        Refused("unknown device",()=>Make("threshold","Pump-09","Flow",new("above",5,4)));
        Refused("unknown metric",()=>Make("threshold","Pump-01","Level",new("above",5,4)));
        Refused("no hysteresis",()=>Make("threshold","Pump-01","Flow",new("above",5,5)));
        Refused("recovery beyond the limit",()=>Make("threshold","Pump-01","Flow",new("below",5,4)));
        Refused("not a number",()=>Make("threshold","Pump-01","Flow",new("above",double.NaN,4)));
        Refused("too short for three readings",()=>Make("threshold","Pump-01","Flow",new("above",5,4),10));
        Refused("rate on a boolean",()=>Make("rate","Pump-01","Running",new("rising",1,0.5,10)));
        Refused("window too long",()=>Make("rate","Pump-01","Flow",new("rising",1,0.5,5000)));
        Refused("deviation of the condition itself",()=>Make("deviation","Pump-01","Load",new("either",1)));
        Refused("stuck against itself",()=>Make("stuck","Pump-01","Flow",new(Limit:1,WindowMinutes:10,CompareMetric:"Flow",CompareChange:5)));
        Refused("net flow on a pump",()=>Make("stuck","Pump-01","Flow",new(Limit:1,WindowMinutes:10,CompareMetric:Triggers.NetVolume,CompareChange:5)));
        Refused("gateway event on a device",()=>Make("event","Pump-01",null,new(Event:"NDEATH",Count:1,WindowMinutes:10)));
        Refused("threshold on every device",()=>Make("threshold","*","Flow",new("above",5,4)));
        Refused("review every minute",()=>Make("schedule","*",null,new(EveryHours:0)));
        Refused("severity",()=>Make("outage","Pump-01",null,new(),60,"critical"));
        Refused("signature made by hand",()=>Make("signature","Pump-01",null,new(Signature:new() {["Samples"]=3})));
        Refused("scout name",()=>Make("outage","Pump-01",null,new(),60,"info","Scout: Flow"));
        Console.WriteLine("PASS: trigger defaults, configuration import and host validation.");
    }

    static FaultState State(Trigger t,Sample[] samples)=>TriggerRules.Evaluate(t,samples,10).State;

    static void Conditions()
    {
        // Each type fires after the condition lasts, holds between the limit and the recovery level, and then recovers.
        var high=Make("threshold","Tank-01","Level",new("above",80,78),60);
        FaultState Level(params double[] values)=>State(high,Series(values.Length,i=>[("Level",values[i])]));
        That(Level(70,81,81,81,81,81,81)==FaultState.Anomalous,"Threshold fires after 60 seconds");
        That(Level(70,70,81,81,81,81,81)==FaultState.Unknown,"Threshold waits for the full time");
        That(Level(81,79,79,79,79,79,79)==FaultState.Unknown,"Threshold holds between limit and recovery");
        That(Level(81,77,77,77,77,77,79)==FaultState.Unknown && Level(81,77,77,77,77,77,77)==FaultState.Normal,"Threshold recovers below the recovery level");
        That(Level(81,81)==FaultState.Unknown,"Two readings are not enough");
        That(State(high,Series(30,i=>[("Level",i is >20 and <28 ? null : 90)]))==FaultState.Unknown,"A gap prevents a judgement");
        That(State(Make("threshold","Tank-01","Level",new("below",20,22),60),Series(8,_=>[("Level",19)]))==FaultState.Anomalous,"Low limit fires");

        var rate=Make("rate","Tank-01","Level",new("rising",10,5,10),60);
        Sample[] Ramp(double perMinute)=>Series(80,i=>[("Level",20+perMinute*i/6)]);
        That(State(rate,Ramp(1.5))==FaultState.Anomalous && State(rate,Ramp(0.7))==FaultState.Unknown && State(rate,Ramp(0.2))==FaultState.Normal,"Rate fires, holds and recovers");
        That(State(rate,Ramp(-1.5))==FaultState.Normal && State(rate with { Settings=rate.Settings with { Direction="either" } },Ramp(-1.5))==FaultState.Anomalous,"Rate direction");
        That(State(rate,Ramp(1.5)[..40])==FaultState.Unknown,"Rate needs its whole window");

        var stuck=Make("stuck","Motor-01","Temperature",new(Limit:0.2,WindowMinutes:30,CompareMetric:"Load",CompareChange:5));
        Sample[] Motor(double temperature,double load)=>Series(181,i=>[("Temperature",40+temperature*i/180),("Load",50+load*i/180)]);
        That(State(stuck,Motor(0,8))==FaultState.Anomalous && State(stuck,Motor(0,1))==FaultState.Unknown && State(stuck,Motor(3,8))==FaultState.Normal && State(stuck,Motor(0.3,8))==FaultState.Unknown,"Stuck reading fires, holds and recovers");
        var level=Make("stuck","Tank-01","Level",new(Limit:0.3,WindowMinutes:30,CompareMetric:Triggers.NetVolume,CompareChange:5));
        Sample[] Tank(double inlet,double rise)=>Series(181,i=>[("Level",50+rise*i/180),("InletFlow",inlet),("OutletFlow",20)]);
        That(State(level,Tank(20.5,0))==FaultState.Anomalous && State(level,Tank(20,0))==FaultState.Unknown && State(level,Tank(20.5,15))==FaultState.Normal,"Stuck level against accumulated net flow");

        var reconnects=Make("event","*",null,new(Event:"DBIRTH",Count:4,WindowMinutes:30));
        FaultState Events(int count,string device="Pump-01",int age=5)=>TriggerRules.Event(reconnects,
            Enumerable.Range(0,count).Select(i=>new TelemetryQueries.LifecycleEvent(Start.AddMinutes(-age).AddSeconds(i),device,"DBIRTH")).ToArray(),"Pump-01",Start).State;
        That(Events(4)==FaultState.Anomalous && Events(3)==FaultState.Unknown && Events(2)==FaultState.Normal,"Events fire, hold and recover");
        That(Events(9,"Pump-02")==FaultState.Normal && Events(9,age:31)==FaultState.Normal,"Events count one device and one window");
        That(TriggerRules.Event(Make("event",Triggers.Gateway,null,new(Event:"NDEATH",Count:1,WindowMinutes:10)),[new(Start.AddMinutes(-1),"","NDEATH")],Triggers.Gateway,Start).State==FaultState.Anomalous,"Gateway event");
        Console.WriteLine("PASS: threshold, rate, stuck and event triggers fire, hold and recover.");
    }

    static void Usual()
    {
        var first=new DateTime(2025,6,1,0,0,0,DateTimeKind.Utc);
        var heatwave=YearHistory.Faults(first).Single(f=>f.Scenario=="heatwave");
        // Leave out last year's heatwave, so that this one is hotter than anything known.
        var year=Scorecard.Learn(YearHistory.Generate(first,first.AddYears(1)).Where(s=>s.Time<heatwave.Start || s.Time>heatwave.End.AddHours(1)));
        var motor=year["Motor-01"];
        var trigger=Make("deviation","Motor-01","Temperature",new("either",1.5),600);
        Verdict Judge(double temperature,double load,double? outdoor,bool running=true)=>TriggerRules.Evaluate(trigger,
            Series(70,_=>[("Temperature",temperature),("Load",load),("Running",running ? 1 : 0)]),10,"°C",motor,_=>outdoor);
        double Expected(double load,double outdoor)=>25+0.6*(outdoor-15)+0.4*load;
        That(Judge(Expected(55,5),55,5).State==FaultState.Normal && Judge(Expected(55,24),55,24).State==FaultState.Normal,"The usual temperature is normal in winter and in summer");
        That(Judge(Expected(55,24),55,5).State==FaultState.Anomalous,"A summer temperature is unusual on a cold day");
        That(Judge(Expected(55,5)-9,55,5).State==FaultState.Anomalous,"An unusually low temperature fires too");
        That(Judge(Expected(70,5),55,5).State==FaultState.Anomalous && Judge(Expected(70,5),70,5).State==FaultState.Normal,"The same temperature is judged by load");
        That(Judge(Expected(55,5)+3.6,55,5).State==FaultState.Unknown,"Deviation holds just outside the usual range");
        var middle=motor.For("Temperature",new(Start,55,true,5)).Range!;
        That(Judge(middle.Median+0.75*Math.Max(middle.High-middle.Median,1.5),55,5).State==FaultState.Unknown,"Deviation recovers near the middle of the range, not at its edge");
        var few=new UsualRange(Device("Pump-01"),Enumerable.Range(0,60).Select(i=>new Sample(Start.AddDays(i%6).AddMinutes(15*i),new() {["Load"]=50,["Flow"]=40})).ToArray(),_=>15);
        That(few.For("Flow",new(Start,50,true,15)) is { Range:null } thin && thin.Reason.Contains("on 6 days"),"A few days can all belong to one undetected fault, so they are not enough");
        // Three weeks of an unnoticed fault are the only days with this weather. Flow does not depend on weather, so the rest of the year outvotes them.
        var fault=new UsualRange(Device("Pump-01"),Enumerable.Range(0,365*24).Select(h=>new Sample(Start.AddHours(h),new() {["Load"]=50,["Flow"]=h<21*24 ? 25+h%3 : 40+h%3,["Temperature"]=h<21*24 ? 30 : 45})).ToArray(),t=>t<Start.AddDays(21) ? 0 : 20);
        That(fault.For("Flow",new(Start,50,true,0)).Range is { Median:>39,Days:>300 },"Flow is compared by load alone");
        That(fault.For("Temperature",new(Start,50,true,0)).Range is { Median:30,Days:21 },"Temperature is compared by weather");
        (DateTime,DateTime)[] incident=[(Start,Start.AddDays(1))];
        Sample[] Days(double flow)=>Enumerable.Range(0,30*24).Select(h=>new Sample(Start.AddHours(h-15*24),new() {["Load"]=50,["Flow"]=h>=15*24 && h<=16*24 ? 10 : flow})).ToArray();
        var combined=UsualRanges.Combine(Device("Pump-01"),Days(40),Days(45)[..48],_=>15,_=>15,incident).For("Flow",new(Start,50,true,15)).Range!;
        That(combined.Snapshots==30*24-25 && combined.Median==40,"Incidents are left out, and live readings replace generated ones of the same time: "+combined);
        That(TriggerRules.Fresh(Series(3,_=>[("Flow",1)]),Start.AddSeconds(42),10) && !TriggerRules.Fresh(Series(3,_=>[("Flow",1)]),Start.AddSeconds(43),10) && !TriggerRules.Fresh([],Start,10),"Readings older than two polls are not judged");
        var hot=Judge(Expected(55,39),55,39);
        That(hot.State==FaultState.Unknown && hot.Status.StartsWith("Too little comparable history"),"Weather beyond all history is not judged: "+hot.Status);
        That(Judge(Expected(98,5),98,5) is { State:FaultState.Unknown } load && load.Status.StartsWith("Too little"),"An unknown load is not judged");
        That(new UsualRange(Device("Motor-01"),[],_=>null).For("Temperature",new(Start,null,true,null)).Range is null,"No history gives no range");

        // The July heatwave as the monitor would see it.
        var july=new DateTime(2026,7,13,0,0,0,DateTimeKind.Utc);
        var states=new List<FaultState>();
        foreach(var day in Enumerable.Range(0,3))
            foreach(var hour in new[] {3,9,15,21})
            {
                var time=july.AddDays(day).AddHours(hour);
                var outdoor=LabFleet.Outdoor(time)+10.5;
                states.Add(TriggerRules.Evaluate(trigger,Series(70,_=>[("Temperature",Expected(60,outdoor)),("Load",60),("Running",1)]),10,"°C",motor,_=>outdoor).State);
            }
        That(!states.Contains(FaultState.Anomalous),"A heatwave does not look like a motor fault");
        // Without the weather station the comparison uses hour and season.
        That(motor.For("Temperature",new(Start.AddHours(12),55,true,null)).Range is { } seasonal && seasonal.Conditions.Contains("12:00") && seasonal.High-seasonal.Low>2,"Hour and season replace missing weather");
        Console.WriteLine("PASS: deviation from usual by load and weather, heatwave, and too little history.");
    }

    static void Outages()
    {
        var triggers=new[] {Make("outage","*",null,new(),60,"alarm","Communication outage"),Make("outage",Triggers.Gateway,null,new(),60,"alarm","Gateway or data outage")};
        // Plays reading times through the watch and returns the devices with an open outage after each step.
        (List<string> Opened,HashSet<string> Open) Play(int minutes,Func<string,string,int,bool> reports,TelemetryQueries.Device[]? fleet=null,int seenFrom=-600,Func<int,bool>? blind=null)
        {
            var watch=new OutageWatch();
            var last=new Dictionary<(string Device,string Metric),DateTime>();
            var opened=new List<string>(); var open=new HashSet<string>();
            for(int second=seenFrom;second<=minutes*60;second+=5)
            {
                var now=Start.AddSeconds(second);
                foreach(var d in Fleet) foreach(var m in d.Metrics)
                    if((second+d.UnitIdOffset())%10==0 && reports(d.Id,m.Name,second)) last[(d.Id,m.Name)]=now;
                if(blind?.Invoke(second)==true) { watch.Blind(now); continue; }
                foreach(var (_,device,verdict) in watch.Assess(triggers,fleet ?? Fleet,last,now))
                    if(verdict.State==FaultState.Anomalous && open.Add(device)) opened.Add(device); else if(verdict.State==FaultState.Normal) open.Remove(device);
            }
            return (opened,open);
        }
        That(Play(10,(_,_,_)=>true).Opened.Count==0,"Steady readings open nothing");
        var one=Play(10,(d,_,s)=>d!="Pump-01" || s<0);
        That(one.Opened is ["Pump-01"] && one.Open.Count==1,"One silent device opens one incident");
        That(Play(10,(d,_,s)=>d!="Pump-01" || s is <0 or >200) is { Opened:["Pump-01"],Open.Count:0 },"It closes after steady readings");
        That(Play(10,(d,_,s)=>d!="Pump-01" || s<0 || s%100==0) is { Opened:["Pump-01"],Open.Count:1 },"Single readings now and then do not close it");
        That(Play(10,(d,_,s)=>d!="Pump-01" || s is <0 or >40).Opened.Count==0,"A short gap opens nothing");
        var all=Play(10,(_,_,s)=>s<0);
        That(all.Opened is [Triggers.Gateway],"A gateway failure opens one incident, not one per device");
        That(Play(12,(d,_,s)=>s<0 || s>300+(d=="Tank-01" ? 45 : 0)) is { Opened:[Triggers.Gateway],Open.Count:0 },"Devices that return at different times open nothing more");
        That(Play(12,(d,_,s)=>s<0 || s>300 && d!="Pump-02").Opened is [Triggers.Gateway,"Pump-02"],"A device that stays silent after the gateway returns gets its own incident");
        That(Play(12,(d,_,s)=>s<0 || s<200 && d!="Pump-02").Opened is ["Pump-02",Triggers.Gateway],"A device outage and a later gateway failure are both reported");
        That(Play(10,(_,_,s)=>s is <0 or >330,blind:s=>s is >0 and <300).Opened.Count==0,"Readings that return soon after a database failure open nothing");
        That(Play(10,(_,_,s)=>s<0,blind:s=>s is >0 and <300).Opened is [Triggers.Gateway],"Silence that outlasts a database failure is reported");
        That(Play(10,(d,m,s)=>s<0 || d!="Motor-01" || m!="Current").Opened is ["Motor-01"],"One missing metric is an outage of its device");
        That(Play(10,(d,_,_)=>d!="Motor-01").Opened is ["Motor-01"],"A device that never reported is noticed");
        That(Play(10,(d,_,s)=>d!="Pump-01" || s<0,Fleet.Select(d=>d with { Enabled=d.Id!="Pump-01" }).ToArray()).Opened.Count==0,"A disabled device is not an outage");
        // The application starts, or the computer wakes up, when all readings are hours old and one device is back first.
        foreach(var slept in new[] {false,true})
        {
            var watch=new OutageWatch();
            Dictionary<(string Device,string Metric),DateTime> Seen(DateTime time)=>Fleet.SelectMany(d=>d.Metrics.Select(m=>(d.Id,m.Name))).ToDictionary(k=>k,_=>time);
            if(slept) for(int i=0;i<20;i++) watch.Assess(triggers,Fleet,Seen(Start.AddSeconds(5*i)),Start.AddSeconds(5*i));
            var wake=Start.AddHours(8);
            var last=Seen(Start.AddSeconds(95));
            FaultState[] After(int seconds)
            {
                foreach(var m in Device("Tank-01").Metrics) last[("Tank-01",m.Name)]=wake.AddSeconds(seconds);
                return watch.Assess(triggers,Fleet,last,wake.AddSeconds(seconds)).Select(r=>r.Verdict.State).ToArray();
            }
            for(int s=0;s<55;s+=5) That(!After(s).Contains(FaultState.Anomalous),"Old readings are not an outage after a start or sleep");
            for(int s=55;s<65;s+=5) After(s);
            That(After(65).Count(x=>x==FaultState.Anomalous)==4,"Devices that stay silent are reported after the waiting period");
        }
        // Slow queries stretch each check to 70 seconds. Only the pause between checks counts as a gap.
        var slow=new OutageWatch();
        var found=false;
        for(int second=0;second<=300;second+=75)
        {
            var now=Start.AddSeconds(second);
            var last=Fleet.SelectMany(d=>d.Metrics.Select(m=>(d.Id,m.Name))).ToDictionary(k=>k,k=>k.Id=="Motor-01" ? Start : now);
            found|=slow.Assess(triggers,Fleet,last,now).Any(r=>r.Device=="Motor-01" && r.Verdict.State==FaultState.Anomalous);
            slow.Finished(now.AddSeconds(70));
        }
        That(found,"Slow checks do not postpone an outage");
        // The computer slept for three hours during a check. The readings of that time are missing for every device.
        var asleep=new OutageWatch();
        var before=Fleet.SelectMany(d=>d.Metrics.Select(m=>(d.Id,m.Name))).ToDictionary(k=>k,_=>Start.AddSeconds(100));
        for(int second=0;second<=100;second+=5) { asleep.Assess(triggers,Fleet,before,Start.AddSeconds(second)); asleep.Finished(Start.AddSeconds(second)); }
        asleep.Finished(Start.AddHours(3));
        That(asleep.Assess(triggers,Fleet,before,Start.AddHours(3).AddSeconds(5)).All(r=>r.Verdict.State!=FaultState.Anomalous),"Sleeping during a check is not an outage");
        Console.WriteLine("PASS: device outage, partial outage, gateway outage and staggered recovery.");
    }
    static int UnitIdOffset(this TelemetryQueries.Device device)=>device.Id is "Tank-01" or "Weather-01" ? 5 : 0;

    static async Task Incidents(string directory)
    {
        var path=Path.Combine(directory,"sensing.db");
        var store=IncidentChecks.Store(path);
        var defaults=Triggers.Defaults(new ConfigurationBuilder().Build());
        store.AddDefaultTriggers(defaults);
        var pump=store.AllTriggers().Single(t=>t.Device=="Pump-01" && t.Kind=="signature");
        That(DeviceRules.Build(pump).Thresholds["FlowDeficit"]==12,"Signatures are rebuilt from saved settings");
        store.UpdateTrigger(pump with { Settings=new(Signature:new(pump.Settings.Signature!) {["FlowDeficit"]=20}),Severity="warning" });
        SqliteConnection.ClearAllPools();
        store=IncidentChecks.Store(path);
        store.AddDefaultTriggers(defaults);
        That(store.AllTriggers().Length==defaults.Length && store.AllTriggers().Single(t=>t.Id==pump.Id) is { Severity:"warning" } kept && kept.Settings.Signature!["FlowDeficit"]==20,"Operator changes survive a restart");
        var custom=Make("threshold","Pump-01","Flow",new("below",30,35),60,"info","My flow limit");
        var id=store.AddTrigger(custom);
        That(id is not null && store.AddTrigger(custom with { Name="MY FLOW LIMIT" }) is null && store.AddTrigger(custom with { Name="Communication outage" }) is null,"Trigger names stay unique for a device");

        var monitor=IncidentChecks.Services(store,new IncidentChecks.Model()).Monitor;
        Verdict On(string status="Low")=>new(FaultState.Anomalous,status,[]);
        Verdict Off()=>new(FaultState.Normal,"Normal");
        custom=store.AllTriggers().Single(t=>t.Id==id);
        var deviation=store.AllTriggers().Single(t=>t.Device=="Pump-01" && t.Kind=="deviation" && t.Metric=="Flow");
        await monitor.Apply(custom,"Pump-01",On(),Start); await monitor.Apply(custom,"Pump-01",On(),Start.AddMinutes(1));
        That(store.OpenIncidents() is [{ Severity:"info",Pattern:"My flow limit",AcknowledgedUtc:null }],"One incident while the condition lasts");
        That(store.DueInvestigations(Start).Length==1,"A new trigger type is investigated too");
        await monitor.Apply(deviation,"Pump-01",On("Flow is unusual."),Start.AddMinutes(2));
        That(store.OpenIncidents().Length==2,"A more severe deviation is not hidden by a less severe incident");
        await monitor.Apply(store.AllTriggers().Single(t=>t.Device=="Pump-01" && t.Kind=="deviation" && t.Metric=="Temperature"),"Pump-01",On("Temperature is unusual."),Start.AddMinutes(3));
        That(store.OpenIncidents().Length==2 && store.Incidents().Single(i=>i.Pattern=="Unusual flow").Related is [{ Finding:"Temperature is unusual." }],"A related deviation joins the open incident");
        var open=store.OpenIncidents()[0].Id;
        That(store.Acknowledge(open) && !store.Acknowledge(open) && store.OpenIncidents().Count(i=>i.AcknowledgedUtc is not null)==1,"Acknowledged once");
        await monitor.Apply(custom,"Pump-01",new(FaultState.Unknown,"Holding"),Start.AddMinutes(4));
        That(store.OpenIncidents().Length==2,"An unknown state holds the incident");
        await monitor.Apply(custom,"Pump-01",Off(),Start.AddMinutes(5));
        That(store.OpenIncidents() is [{ Pattern:"Unusual flow" }] && store.Incidents().Single(i=>i.Pattern=="My flow limit") is { RecoveredUtc:not null,Closure:null },"Recovery closes it");
        // An incident that a human handled does not swallow new symptoms.
        var temperature=store.AllTriggers().Single(t=>t.Device=="Pump-01" && t.Kind=="deviation" && t.Metric=="Temperature");
        long flow=store.OpenIncidents()[0].Id;
        store.Acknowledge(flow);
        await monitor.Apply(temperature,"Pump-01",On("Still unusual."),Start.AddMinutes(6));
        That(store.OpenIncidents().Length==1,"A symptom that already belonged to it stays there");
        await monitor.Apply(temperature,"Pump-01",Off(),Start.AddMinutes(7));
        That(store.Incidents().Single(i=>i.Id==flow).Related is [{ ToUtc:not null }],"The end of a related symptom is recorded");
        await monitor.Apply(temperature,"Pump-01",On("Unusual again."),Start.AddDays(2));
        That(store.OpenIncidents().Length==2 && store.OpenIncidents().Any(i=>i.Pattern==temperature.Name && i.Waiting),"A new symptom gets its own incident after a human handled the first");
        store.UpdateTrigger(temperature with { Enabled=false });
        await monitor.Apply(temperature,"Pump-01",On(),Start.AddDays(3));
        That(store.OpenIncidents().Length==1,"A check that was running when its trigger was turned off opens nothing");
        var signature=DeviceRules.Build(pump);
        store.UpdateTrigger(pump with { Enabled=false });
        That(monitor.Apply(signature,Enumerable.Range(0,signature.Samples).Select(i=>new Sample(Start.AddDays(3).AddSeconds(10*i),new() {["Flow"]=20,["OutletPressure"]=6,["Load"]=65,["Running"]=1})).ToArray())==FaultState.Anomalous &&
            store.OpenIncidents().Length==1,"The same holds for a signature");
        store.UpdateTrigger(pump with { Enabled=true });
        That(store.ReviewIncident(flow,"rejected","Normal",false) && !store.OpenIncidents()[0].Waiting && store.IncidentTimes("Pump-01").Length==2,"A rejected period counts as usual again");
        store.OpenIncident("Motor-01","Communication outage","alarm",Start,new([],[],Start),"Report");
        store.OpenIncident("Motor-01","Unusual temperature","warning",Start,new([],[],Start),"Report");
        That(store.IncidentTimes("Motor-01").Select(i=>i.From).Order().SequenceEqual([Start.AddDays(-7),Start]),"Only a fault that builds up slowly also leaves out the week before");
        That(UsualRanges.Lead("threshold")==TimeSpan.FromDays(7) && UsualRanges.Lead(null)==TimeSpan.FromDays(7) && UsualRanges.Lead("rate")==TimeSpan.Zero,"A slow fault can also cross a limit");

        // The database of this monitor does not answer. Each trigger says so and none stops the others.
        var reading=store.AllTriggers().Where(t=>t.Device=="Motor-01" && t.Kind=="signature" || t.Kind=="event").ToArray();
        That(reading.Length>=2 && await monitor.CheckTriggers(reading,Fleet,DateTime.UtcNow,default)==reading.Length &&
            reading.All(t=>monitor.Status(t.Id) is { State:"Unknown" } status && status.Status.Contains("could not be loaded")),"One failing query does not stop the other triggers");
        await monitor.CheckTriggers([],Fleet.Select(d=>d with { Enabled=d.Id!="Motor-01" }).ToArray(),DateTime.UtcNow,default);
        That(store.Incidents().Where(i=>i.Device=="Motor-01").All(i=>i.Closure=="Device disabled") && store.OpenIncidents().Length>0,"Disabling a device closes only its incidents");
        store.UpdateTrigger(deviation with { Enabled=false });
        That(store.OpenIncidents().Length==0 && store.Incidents().Single(i=>i.Pattern=="Unusual flow") is { Closure:"Trigger disabled" },"Disabling a trigger closes its incident and says why");

        // The monitor, the model loop and the browser write at the same time.
        await Task.WhenAll(Enumerable.Range(0,8).Select(w=>Task.Run(()=>{
            for(int i=0;i<25;i++)
            {
                store.OpenIncident("Pump-02",$"Parallel {w}","info",Start.AddMinutes(2*i),new([],[],Start),"Report");
                store.RecoverIncident("Pump-02",$"Parallel {w}",Start.AddMinutes(2*i+1));
            }
        })));
        That(store.IncidentTimes("Pump-02").Length==200,"Concurrent writers wait for each other");
        Console.WriteLine("PASS: saved triggers, custom trigger incidents, related triggers, acknowledgement, recovery and disabling.");
    }

    // The registry answers and the database does not.
    static async Task Unavailable(string directory)
    {
        var store=IncidentChecks.Store(Path.Combine(directory,"down.db"));
        store.AddDefaultTriggers(Triggers.Defaults(new ConfigurationBuilder().Build()));
        var monitor=IncidentChecks.Services(store,new IncidentChecks.Model()).Monitor;
        await monitor.StartAsync(default);
        for(int i=0;i<100 && monitor.Health.State=="starting";i++) await Task.Delay(100);
        for(int i=0;i<100 && store.ScoutRuns() is not [{ FinishedUtc:not null }];i++) await Task.Delay(100);
        await monitor.StopAsync(default);
        That(monitor.Health is { State:"data",LastSuccessUtc:null } health && health.Problem!.Contains("not evidence of an equipment outage"),"A database failure is reported as monitoring health");
        That(store.Incidents().Length==0,"A database failure opens no incident");
        That(store.ScoutRuns() is [{ Status:"failed",AskedModel:false }],"A scout review without data fails visibly");

        // An error nobody expected must not stop the application either.
        store=IncidentChecks.Store(Path.Combine(directory,"unexpected.db"));
        store.AddDefaultTriggers(Triggers.Defaults(new ConfigurationBuilder().Build()));
        monitor=IncidentChecks.Services(store,new IncidentChecks.Model(),"Host=127.0.0.1;Port=invalid").Monitor;
        await monitor.StartAsync(default);
        for(int i=0;i<100 && store.ScoutRuns() is not [{ FinishedUtc:not null }];i++) await Task.Delay(100);
        That(store.ScoutRuns() is [{ Status:"failed" }] && monitor.ExecuteTask is { IsCompleted:false },"An unexpected error fails one review and monitoring continues");
        await monitor.StopAsync(default);

        // A failing year query is not repeated at every check.
        var ranges=new UsualRanges(new SensingQueries(new HttpClient(),"Host=127.0.0.1;Port=1;Timeout=1"),store);
        async Task<string> Load(DateTime at) { try { await ranges.For(Device("Pump-01"),Fleet,at,default); return "loaded"; } catch(Exception e) { return e.GetType().Name; } }
        That(await Load(Start)=="NpgsqlException" && await Load(Start.AddMinutes(9))=="TimeoutException" && await Load(Start.AddMinutes(11))=="NpgsqlException","A failed history query waits ten minutes");
        Console.WriteLine("PASS: an unavailable database is a monitoring problem, not an outage.");
    }

    static void Upgrade(string directory)
    {
        var path=Path.Combine(directory,"v2.db");
        using(var db=new SqliteConnection("Data Source="+path))
        {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="""
                CREATE TABLE device_incidents(
                    id INTEGER PRIMARY KEY, device TEXT NOT NULL, pattern TEXT NOT NULL, started TEXT NOT NULL,
                    recovered TEXT, evidence TEXT NOT NULL, report TEXT NOT NULL, model_draft INTEGER NOT NULL DEFAULT 0,
                    decision TEXT, note TEXT, reviewed TEXT, investigation TEXT, attempts INTEGER NOT NULL DEFAULT 0, next_attempt TEXT,
                    outcome TEXT, origin TEXT NOT NULL DEFAULT 'live', UNIQUE(device,pattern,started));
                INSERT INTO device_incidents(id,device,pattern,started,evidence,report,investigation,next_attempt,outcome,decision,note,reviewed)
                VALUES(7,'Pump-01','Outlet restriction signature','2026-12-01T00:00:00.0000000Z','{"samples":[],"previousReviews":[],"signals":{}}','Report','done',NULL,'likely_fault','approved','Note','2026-12-01T01:00:00.0000000Z');
                PRAGMA user_version=2;
                """;
            cmd.ExecuteNonQuery();
        }
        var store=IncidentChecks.Store(path);
        store.InitializeIncidents();
        That(store.Incidents() is [{ Id:7,Report:"Report",Outcome:"likely_fault",Decision:"approved",Note:"Note",Investigation:"done",Severity:"warning",RecoveredUtc:null,Related.Length:0 }],"Reviewed incidents survive the upgrade unchanged");
        store.RecoverIncident("Pump-01","Outlet restriction signature",Start.AddDays(1));
        That(store.OpenIncidents().Length==0,"The built-in trigger still recovers an incident from before the upgrade");
        Console.WriteLine("PASS: incident database upgrade from the previous version.");
    }

    sealed class ScoutModel : HttpMessageHandler
    {
        public string? Answer; public int Calls; public string Prompt="";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;
            Prompt=JsonDocument.Parse(request.Content!.ReadAsStringAsync(ct).Result).RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            return Task.FromResult(Answer is null ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : new HttpResponseMessage(HttpStatusCode.OK) {
                Content=new StringContent(JsonSerializer.Serialize(new {choices=new[] {new {message=new {content=Answer}}}}),Encoding.UTF8,"application/json") });
        }
    }

    static async Task Scouting(string directory)
    {
        // Pump-02's vibration sensor drifts. No trigger watches vibration.
        var from=new DateTime(2025,12,1,0,0,0,DateTimeKind.Utc);
        var history=YearHistory.Generate(from.AddYears(-1),from).ToArray();
        var usual=Scorecard.Learn(history);
        var week=YearHistory.Generate(from,from.AddDays(8)).ToArray();
        var now=from.AddDays(8);
        ScoutDevice[] Summaries(double drift,Func<YearHistory.Snapshot,bool>? missing=null)
        {
            Sample[] Of(string id)=>week.Where(s=>s.Device==id && s.Values is not null && missing?.Invoke(s)!=true).SelectMany(s=>Enumerable.Range(0,3).Select(i=>{
                var values=Device(id).Metrics.Zip(s.Values!).ToDictionary(x=>x.First.Name,x=>(double?)x.Second);
                if(id=="Pump-02" && values["Running"]==1) values["Vibration"]+=drift*(s.Time-from).TotalDays/8;
                return new Sample(s.Time.AddMinutes(5*i-15),values);
            })).ToArray();
            var outdoor=UsualRange.Outdoor(Of("Weather-01"));
            return Fleet.Select(d=>{
                var all=Of(d.Id);
                return Scout.Summarize(d,all.Where(s=>s.Time>=now.AddDays(-1)).ToArray(),all.Where(s=>s.Time.Minute==0 && s.Time>=now.AddDays(-7)).ToArray(),usual[d.Id],outdoor,[],now);
            }).ToArray();
        }
        var quiet=Summaries(0);
        That(quiet.All(d=>d.Flags.Count==0),"A normal week has no flags: "+string.Join("; ",quiet.SelectMany(d=>d.Flags.Select(f=>d.Device+" "+f.Key+" "+f.Value))));
        var drifting=Summaries(1);
        That(drifting.SelectMany(d=>d.Flags.Select(f=>d.Device+" "+f.Key)).ToArray() is ["Pump-02 Vibration"],"Only the drifting reading is flagged");
        That(Summaries(0,s=>s.Device=="Tank-01" && s.Time>now.AddHours(-3)).Single(d=>d.Device=="Tank-01").Flags.ContainsKey("connection"),"A gap is flagged");
        That(Summaries(0,s=>s.Device=="Tank-01" && s.Time>now.AddHours(-40) && s.Time<now.AddHours(-2)).Single(d=>d.Device=="Tank-01") is { CoveragePercent:<12 } back && back.Flags.ContainsKey("connection"),"A device that just returned is not complete");
        That(Summaries(0,s=>s.Device=="Tank-01" && s.Time<now.AddHours(-2)).Single(d=>d.Device=="Tank-01").Flags.Count==0,"A new device is not a gap");

        var store=IncidentChecks.Store(Path.Combine(directory,"scout.db"));
        store.AddDefaultTriggers(Triggers.Defaults(new ConfigurationBuilder().Build()));
        var model=new ScoutModel();
        var scout=IncidentChecks.Services(store,model).Scout;
        ScoutRun New(DateTime at) { store.QueueScout("Test","*",null,at); var run=store.ScoutRuns(waiting:true)[0]; store.StartScout(run.Id); return run; }
        async Task<ScoutRun> Review(ScoutDevice[] summaries,DateTime at)
        {
            var run=await scout.Decide(New(at),summaries,[],Fleet,at,default);
            store.FinishScout(run with { FinishedUtc=at.ToString("O") });
            return store.ScoutRuns()[0];
        }
        string Finding(string device,string metric,string severity="warning")=>JsonSerializer.Serialize(new {reasoning="Vibration rises while load is usual.",
            findings=new[] {new {device,metric,severity,why="A loose sensor or bearing wear is possible."}}});

        That(await Review(quiet,now) is { AskedModel:false,Status:"done",Findings:[] } silent && silent.Result!.StartsWith("Nothing unusual") && silent.Checked.Length==5 && model.Calls==0,"A normal review does not use the model and is stored");
        model.Answer="{\"reasoning\":\"All values are usual.\",\"findings\":[]}";
        That(await Review(drifting,now) is { AskedModel:true,Findings:[],Reasoning:"All values are usual." } && model.Calls==1 && store.OpenIncidents().Length==0,"The model may decide that a flag is nothing unusual");
        That(!model.Prompt.Contains("restriction") && !model.Prompt.Contains("strainer") && Scout.Tokens(model.Prompt.Length)<2500,"The prompt is small and holds no fault cause");
        model.Answer=null;
        That(await Review(drifting,now) is { Status:"failed",AskedModel:true,Checked.Length:5 } && store.OpenIncidents().Length==0,"A failed model leaves a visible failed review");
        model.Answer="{\"findings\":null}";
        That(await Review(drifting,now) is { Status:"failed" },"An invalid answer is refused");
        model.Answer="{\"reasoning\":\"x\",\"findings\":[null]}";
        That(await Review(drifting,now) is { Status:"failed" },"An empty finding is refused");
        model.Answer=Finding("Pump-07","Vibration");
        That(await Review(drifting,now) is { Findings:[{ Incident:null }] } refused && refused.Findings[0].Status.StartsWith("Refused") && store.OpenIncidents().Length==0,"An invented device is refused");
        model.Answer=Finding("Pump-02","Vibration","alarm");
        That((await Review(drifting,now)).Findings[0].Incident is null,"The scout cannot raise an alarm");
        model.Answer=Finding("Pump-02","Flow");
        That((await Review(drifting,now)).Findings is [{ Incident:null }] unflagged && unflagged[0].Status.Contains("do not stand out"),"A reading that code did not flag is not raised");
        That(model.Prompt.Contains("Vibration mm/s: now") && model.Prompt.Contains("above usual") && model.Prompt.Contains("within normal margin"),"The summary says on which side of usual a reading is");
        model.Answer=Finding("Pump-02","Vibration");
        var raised=await Review(drifting,now);
        That(raised is { Result:"Raised 1 incident.",Findings:[{ Incident:not null }] } && store.OpenIncidents() is [{ Pattern:"Scout: Vibration",Device:"Pump-02" }],"The scout opens an incident for a fault without a trigger");
        That(store.DueInvestigations(now).Length==1 && store.Incidents()[0].Report.Contains("Vibration") && store.Incidents()[0].Evidence.Finding!.Contains("Usual is"),"Its finding is measured by code and investigated");
        var calls=model.Calls;
        That(await Review(drifting,now.AddHours(8)) is { AskedModel:false } repeated && repeated.Result!.StartsWith("Nothing new") && model.Calls==calls,"An open finding is not raised or paid for again");
        var another=drifting.Select(d=>d.Device=="Motor-01" ? d with { Flags=new() {["connection"]="No readings for 20 minutes of the last 24 hours."} } : d).ToArray();
        That(await Review(another,now.AddHours(9)) is { AskedModel:true } known && known.Findings[0].Status.StartsWith("Not raised") && store.OpenIncidents().Length==1,"The host refuses a repeat even when the model insists");
        await Review(quiet,now.AddHours(16));
        That(store.OpenIncidents().Length==0,"A later normal review closes the finding");
        That(await Review(drifting,now.AddDays(2)) is { AskedModel:false },"A recently closed finding stays quiet");
        // The wording of a real answer from gpt-oss-20b, which was refused at first.
        model.Answer="{\"reasoning\":\"Vibration is above usual.\",\"findings\":[{\"device\":\"Pump\u201102\",\"metric\":\"Vibration mm/s\",\"severity\":\"info\",\"why\":\"\"}]}";
        That(await Review(drifting,now.AddDays(4)) is { Findings:[{ Incident:not null,Device:"Pump-02",Metric:"Vibration",Why:"Vibration is above usual." }] },"It can be raised again after three days, also with a unit in the name and the reason left out");
        That(store.Incidents()[0].Evidence.Finding!.Contains("Vibration"),"The finding still holds the measured values");

        // Another open incident hides a flag only while it waits for a human, and never without saying so.
        void Recover(DateTime at) { foreach(var i in store.OpenIncidents()) store.RecoverIncident(i.Device,i.Pattern,at); }
        Recover(now.AddDays(5));
        var later=now.AddDays(20);
        model.Answer=Finding("Pump-02","Vibration");
        var other=store.OpenIncident("Pump-02","Repeated reconnects","warning",later,new([],[],later),"Report")!.Value;
        That(await Review(drifting,later) is { AskedModel:false } left && left.Result!.Contains("Pump-02 Vibration"),"A flag left to an open warning is named");
        store.Acknowledge(other);
        That(await Review(drifting,later) is { AskedModel:true,Findings:[{ Incident:not null }] },"After a human handled the warning, a different problem is raised");
        Recover(later.AddDays(1));
        later=later.AddDays(20);
        store.OpenIncident("Pump-02","My limit","info",later,new([],[],later),"Report");
        That(await Review(drifting,later) is { Findings:[{ Incident:not null }] },"An info incident hides nothing");
        var finding=store.Incidents().First(i=>i.Pattern=="Scout: Vibration" && i.RecoveredUtc is null).Id;
        Recover(later.AddDays(1));
        That(store.ReviewIncident(finding,"approved","",false) && store.RecentlyRaised("Pump-02","Scout: Vibration",DateTime.UtcNow.AddDays(2)) && !store.RecentlyRaised("Pump-02","Scout: Vibration",DateTime.UtcNow.AddDays(4)),"A reviewed finding is not raised again for three days");
        // The outage trigger already reported this gap.
        var gap=Summaries(0,s=>s.Device=="Tank-01" && s.Time>now.AddHours(-3) && s.Time<now.AddHours(-1));
        later=later.AddDays(20);
        store.OpenIncident("Tank-01","Communication outage","alarm",later,new([],[],later),"Report");
        store.RecoverIncident("Tank-01","Communication outage",later.AddHours(1));
        That(await Review(gap,later.AddHours(2)) is { AskedModel:false } covered && covered.Result!.Contains("Tank-01 connection"),"A gap that an outage incident reported is not raised again");

        // A returning fault is new, unless a human called the first report wrong.
        later=later.AddDays(20);
        ScoutDevice[] Outside(DateTime? last)=>drifting.Select(d=>d with { Metrics=d.Metrics.Select(m=>d.Device=="Pump-02" && m.Metric=="Vibration" ? m with { LastOutside=last } : m).ToArray() }).ToArray();
        That((await Review(Outside(later),later)).Findings is [{ Incident:not null }],"A fault is raised");
        var first=store.Incidents().First(i=>i.Pattern=="Scout: Vibration" && i.RecoveredUtc is null).Id;
        var closed=later.AddHours(1);
        Recover(closed);
        That(await Review(Outside(closed.AddMinutes(-10)),closed.AddMinutes(10)) is { AskedModel:false },"Readings from before the closure do not raise it again");
        That(await Review(Outside(null),closed.AddMinutes(10)) is { AskedModel:false },"Without readings outside usual it is not raised again");
        That(await Review(Outside(closed.AddMinutes(20)),closed.AddMinutes(40)) is { Findings:[{ Incident:not null }] },"A fault that returns after the closure is raised again");
        That(await Review(Outside(closed.AddMinutes(20)),closed.AddMinutes(50)) is { AskedModel:false },"It is raised once while it is open");
        var second=store.Incidents().First(i=>i.Pattern=="Scout: Vibration" && i.RecoveredUtc is null).Id;
        That(second!=first && store.ReviewIncident(second,"rejected","False alarm.",false),"The second report is rejected");
        Recover(closed.AddHours(1));
        That(await Review(Outside(closed.AddHours(2)),closed.AddHours(3)) is { AskedModel:false },"A rejected finding stays quiet");

        // The same from readings. The incident closed an hour ago.
        async Task<bool> RaisedAgain(string name,Func<DateTime,bool> faulty)
        {
            var returning=IncidentChecks.Store(Path.Combine(directory,name+".db"));
            returning.AddDefaultTriggers(Triggers.Defaults(new ConfigurationBuilder().Build()));
            var ended=now.AddHours(-1);
            returning.OpenIncident("Pump-02","Scout: Vibration","warning",now.AddHours(-3),new([],[],now),"Report");
            returning.RecoverIncident("Pump-02","Scout: Vibration",ended);
            var pump2=Device("Pump-02");
            var day=Enumerable.Range(0,288).Select(i=>now.AddDays(-1).AddMinutes(5*i)).Select(t=>new Sample(t,pump2.Metrics.ToDictionary(m=>m.Name,m=>(double?)(m.Name switch {
                "Load"=>50,"Running"=>1,"Vibration"=>usual["Pump-02"].For("Vibration",new(t,50,true,5)).Range!.Median+(faulty(t) ? 2 : 0),_=>usual["Pump-02"].For(m.Name,new(t,50,true,5)).Range!.Median})))).ToArray();
            var summary=Scout.Summarize(pump2,day,[],usual["Pump-02"],_=>5,[],now);
            That(summary.Flags.Keys.SequenceEqual(["Vibration"]),"Only vibration is flagged");
            returning.QueueScout("Test","*",null,now); var run=returning.ScoutRuns(waiting:true)[0]; returning.StartScout(run.Id);
            return (await IncidentChecks.Services(returning,new ScoutModel { Answer=Finding("Pump-02","Vibration") }).Scout.Decide(run,[summary],[],Fleet,now,default)).Findings is [{ Incident:not null }];
        }
        That(!await RaisedAgain("fixed",t=>t<now.AddMinutes(-65)),"A fixed fault stays quiet although the last day still shows it");
        That(await RaisedAgain("brief-pause",_=>true),"A fault that paused too briefly for the averages is raised again");
        That(await RaisedAgain("intermittent",t=>t<now.AddMinutes(-65) || t>=now.AddMinutes(-40) && t<now.AddMinutes(-20)),"A fault that returned is raised again even when it is normal at the time of the review");

        // Five normal minutes close an incident.
        var pump=Device("Pump-02"); var weather=(DateTime _)=>(double?)5;
        const string finding2="Temperature 20 °C. Usual is 40–45. Below its usual range for 45 minutes of the last 24 hours.";
        var typical=usual["Pump-02"].For("Temperature",new(now,50,true,5)).Range!;
        Sample[] Minutes(double temperature,int count=5,double load=50)=>Enumerable.Range(0,count).Select(i=>new Sample(now.AddMinutes(i-count),
            pump.Metrics.ToDictionary(m=>m.Name,m=>(double?)(m.Name=="Temperature" ? temperature : m.Name=="Load" ? load : 1)))).ToArray();
        bool Normal(string metric,string? text,Sample[] minutes,params TelemetryQueries.LifecycleEvent[] events)=>Scout.IsNormal(pump,metric,text,minutes,usual["Pump-02"],weather,events);
        That(Normal("Temperature",finding2,Minutes(typical.Median)),"Five usual minutes are normal");
        That(!Normal("Temperature",finding2,Minutes(typical.Median,4)),"Four minutes, or a missing minute, are not enough");
        That(!Normal("Temperature",finding2,[..Minutes(typical.Median)[..4],Minutes(typical.Low-5)[4]]),"One minute outside usual keeps it open");
        That(!Normal("Temperature",finding2,Minutes(typical.Median,load:3)),"Conditions without comparable history are not judged");
        That(!Normal("Temperature","Temperature 42 °C. Usual is 40–45. Moved by 0 °C in 4 hours when about 6 was expected.",Minutes(typical.Median)) &&
            !Normal("Temperature","Temperature 42 °C. Usual is 40–45. Drifted by 3.1 °C against usual over 7 days.",Minutes(typical.Median)) && !Normal("Temperature",null,Minutes(typical.Median)),"A stuck or drifting reading waits for a review");
        That(Normal("connection","No readings for 675 minutes of the last 24 hours.",Minutes(0)) && !Normal("connection",null,Minutes(0,3)),"Five minutes with every reading end a gap");
        That(!Normal("connection",null,Minutes(0),new TelemetryQueries.LifecycleEvent(now.AddMinutes(-2),"Pump-02","DDEATH")) &&
            Normal("connection",null,Minutes(0),new TelemetryQueries.LifecycleEvent(now.AddMinutes(-2),"Motor-01","DDEATH")),"A disconnect of this device keeps it open");

        // Schedule and queue.
        var trigger=store.AllTriggers().Single(t=>t.Kind=="schedule");
        That(store.QueueScout("A","*",trigger.Id,now) is not null && store.QueueScout("B","*",null,now) is null,"One review waits at a time");
        store.StartScout(store.ScoutRuns(waiting:true)[0].Id);
        store.InterruptScouts();
        That(store.LastScout(trigger.Id) is (not null,1) && store.ScoutRuns()[0].Status=="failed","A review interrupted by a restart is marked failed");
        store.UpdateTrigger(trigger with { Enabled=false });
        await scout.RunNext(now.AddYears(1),default);
        That(store.ScoutRuns(waiting:true).Length==0 && store.ScoutRuns()[0].Status=="failed","A disabled schedule queues nothing");
        store.UpdateTrigger(trigger);
        await scout.RunNext(now.AddMinutes(10),default);
        var before=store.ScoutRuns()[0].Id;
        await scout.RunNext(now.AddMinutes(16),default);
        That(store.ScoutRuns()[0].Id==before+1 && store.LastScout(trigger.Id).Failures==2,"A failed review is retried after 15 minutes");
        await scout.RunNext(now.AddMinutes(32),default); await scout.RunNext(now.AddMinutes(48),default); await scout.RunNext(now.AddMinutes(64),default);
        That(store.LastScout(trigger.Id).Failures==4,"Three retries, then it waits for its next turn");
        store.QueueScout("Lost","*",null,now); store.StartScout(store.ScoutRuns(waiting:true)[0].Id);
        await scout.RunNext(now.AddMinutes(65),default);
        That(store.QueueScout("Next","*",null,now) is not null,"A review that could not save its result does not block the next one");
        Console.WriteLine($"PASS: scout summaries, no-finding result, refusals, repeats, returning faults, closing and schedule. A full summary is about {Scout.Tokens(Scout.Describe(drifting).Length)} tokens.");
    }
}
