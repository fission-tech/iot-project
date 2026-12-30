using System.Text.Json;
using IoT.Data;
using Microsoft.Data.Sqlite;
using Npgsql;
using static Diagnostics.Lab.Triggers;
using DeviceSample=IoT.Data.TelemetryQueries.DeviceObservation;

namespace Diagnostics.Lab;

record TriggerStatus(string State,string Status,DateTime CheckedUtc);
record DeviceHealth(string Device,DateTime? LastReadingUtc);
// State is starting, ok, registry (last known devices are used), partial (some triggers cannot read their data) or data (nothing can be judged).
record MonitorHealth(string State,string? Problem,DateTime? SinceUtc,DateTime? LastCheckUtc,DateTime? LastSuccessUtc,DeviceHealth[] Devices);

sealed class DeviceMonitor(TelemetryQueries data,SensingQueries sensing,UsualRanges usual,LabStore store,DeviceInvestigator investigator,Scout scout,
    int pollSeconds,ILogger<DeviceMonitor> log) : BackgroundService
{
    // Waits after each failed investigation. Together they outlast a 24-hour model quota.
    static readonly int[] RetryMinutes=[1,5,15,60,180,360,960];

    readonly OutageWatch outages=new(pollSeconds);
    readonly Dictionary<long,DateTime> due=[];
    readonly HashSet<long> unread=[];
    readonly System.Collections.Concurrent.ConcurrentDictionary<(long Trigger,string Device),TriggerStatus> statuses=new();
    TelemetryQueries.Device[] devices=[];
    volatile MonitorHealth health=new("starting",null,null,null,null,[]);
    public MonitorHealth Health=>health;
    public TriggerStatus? Status(long trigger)=>statuses.Where(s=>s.Key.Trigger==trigger)
        .OrderBy(s=>s.Value.State switch {"Anomalous"=>0,"Unknown"=>1,_=>2}).Select(s=>s.Value).FirstOrDefault();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        store.InterruptScouts();
        Task[] loops=[Watch(stop.Token),AskModel(stop.Token)];
        await Task.WhenAny(loops);
        stop.Cancel();
        await Task.WhenAll(loops);
    }

    // Investigations and scout reviews take turns, because they share one model quota.
    async Task AskModel(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(pollSeconds));
        do
        {
            try { await scout.CloseNormal(DateTime.UtcNow,stoppingToken); }
            catch(Exception e) when(!stoppingToken.IsCancellationRequested)
            { log.LogWarning("Open scout incidents could not be checked ({Kind}). They are checked again in a minute.",e.GetType().Name); }
            try
            {
                while(await InvestigateNext(DateTime.UtcNow,stoppingToken)) {}
                await scout.RunNext(DateTime.UtcNow,stoppingToken);
            }
            // An unhandled error here would stop the whole application, chat included.
            catch(Exception e) when(!stoppingToken.IsCancellationRequested)
            { log.LogWarning("Investigations and reviews are interrupted ({Kind}). They are tried again.",e.GetType().Name); }
        }
        while(await timer.WaitForNextTickAsync(stoppingToken));
    }

    // Runs the oldest due investigation. Returns false when nothing is due.
    internal async Task<bool> InvestigateNext(DateTime now,CancellationToken stoppingToken)
    {
        if(store.DueInvestigations(now).FirstOrDefault() is not { } next) return false;
        var saved=false;
        try { saved=await investigator.Investigate(next.Id,next.Device,next.Pattern,next.Evidence with { Tools=null },stoppingToken); }
        catch(Exception e) when(!stoppingToken.IsCancellationRequested)
        { log.LogWarning("Investigation of incident {Id} failed ({Kind}).",next.Id,e.GetType().Name); }
        if(!saved)
            store.InvestigationFailed(next.Id,next.Attempts<RetryMinutes.Length ? now.AddMinutes(RetryMinutes[next.Attempts]) : null);
        return true;
    }

    async Task Watch(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(pollSeconds));
        do
        {
            var now=DateTime.UtcNow;
            try { Report(now,await Poll(now,stoppingToken)); }
            catch(Exception e) when(!stoppingToken.IsCancellationRequested)
            {
                log.LogDebug("Monitoring check failed ({Kind}).",e.GetType().Name);
                Report(now,("data",e is SqliteException ? "The incident database is unavailable." : $"The last check failed unexpectedly ({e.GetType().Name}). It is repeated at the next check."));
            }
        }
        while(await timer.WaitForNextTickAsync(stoppingToken));
    }

    static bool Recoverable(Exception e,CancellationToken stoppingToken)=>e is HttpRequestException or NpgsqlException or SqliteException or JsonException or TimeoutException
        or ArgumentException or KeyNotFoundException || e is OperationCanceledException && !stoppingToken.IsCancellationRequested;

    static bool Unreadable(Exception e,CancellationToken stoppingToken)=>e is NpgsqlException or TimeoutException or HttpRequestException || e is OperationCanceledException && !stoppingToken.IsCancellationRequested;

    void Report(DateTime now,(string State,string? Problem) result)
    {
        var old=health;
        if(old.State!=result.State) log.LogInformation("Monitoring is {State}. {Problem}",result.State,result.Problem);
        health=old with { State=result.State,Problem=result.Problem,SinceUtc=old.State==result.State ? old.SinceUtc : now,
            LastCheckUtc=now,LastSuccessUtc=result.State=="data" ? old.LastSuccessUtc : now };
    }

    async Task<(string State,string? Problem)> Poll(DateTime now,CancellationToken ct)
    {
        (string,string?) result=("ok",null);
        try { devices=await data.Inventory(ct); }
        catch(Exception e) when(Recoverable(e,ct))
        {
            if(devices.Length==0) return ("data","The device registry is unavailable, so the devices to watch are unknown.");
            result=("registry","The device registry is unavailable. Monitoring continues with the last known devices.");
        }
        Dictionary<(string Device,string Metric),DateTime> last;
        try { last=await sensing.LastReadings(devices,ct); }
        catch(Exception e) when(Recoverable(e,ct))
        {
            outages.Blind(DateTime.UtcNow);
            return ("data","The telemetry database is unavailable. This is a problem with the monitoring data source, not evidence of an equipment outage. No device is judged until it returns.");
        }
        now=DateTime.UtcNow;
        health=health with { Devices=devices.Where(d=>d.Enabled).Select(d=>new DeviceHealth(d.Id,
            last.Where(x=>x.Key.Device==d.Id).Select(x=>(DateTime?)x.Value).Max())).ToArray() };
        var triggers=store.AllTriggers().Where(t=>t.Enabled).ToArray();
        foreach(var gone in statuses.Keys.Where(k=>triggers.All(t=>t.Id!=k.Trigger)).ToArray()) statuses.TryRemove(gone,out _);
        var hint="";
        if(last.Count>0 && now-last.Values.Max()>TimeSpan.FromSeconds(30))
            try
            {
                hint=await sensing.LastPoll(ct) is { } poll ? now-poll<TimeSpan.FromSeconds(60) ?
                    "The registry shows that the gateway is still polling, which points to the broker or Historian." :
                    $"The registry last saw the gateway poll at {poll:HH:mm:ss} UTC, which points to the gateway." : "";
            }
            catch(Exception e) when(Recoverable(e,ct)) {}
        foreach(var (trigger,device,verdict) in outages.Assess(triggers,devices,last,now,hint))
        {
            var target=devices.FirstOrDefault(d=>d.Id==device);
            // The last readings before the gap give the investigation some context.
            var known=target is null ? [] : last.Where(x=>x.Key.Device==device).Select(x=>x.Value).ToArray();
            await Apply(trigger,device,verdict,now,known.Length==0 ? null : async ()=>{
                var signals=TriggerRules.Signals(trigger with { Metric=trigger.Metric ?? target!.Metrics[0].Name },target!);
                return (await data.RecentDevice(target!,signals,3,known.Max(),ct),signals);
            });
        }
        var failed=await CheckTriggers(triggers,devices,now,ct);
        outages.Finished(DateTime.UtcNow);
        if(failed>0 && result.Item1=="ok")
            result=("partial",$"The readings for {failed} {(failed==1 ? "trigger" : "triggers")} could not be loaded, so they are not judged. Outage checks and the other triggers continue.");
        return result;
    }

    // Everything except outages. Returns how many triggers could not read their data.
    internal async Task<int> CheckTriggers(Trigger[] triggers,TelemetryQueries.Device[] devices,DateTime now,CancellationToken ct)
    {
        foreach(var device in devices.Where(d=>!d.Enabled)) store.CloseIncidents("Device disabled",device.Id);
        unread.RemoveWhere(id=>!triggers.Any(t=>t.Id==id && (t.Device is AllDevices or Gateway || devices.Any(d=>d.Enabled && d.Id==t.Device))));
        // One failing query must not stop the other triggers, and above all not the outage checks.
        void Failed(Trigger t,string device)
        {
            unread.Add(t.Id);
            due[t.Id]=now.AddSeconds(60);
            statuses[(t.Id,device)]=new("Unknown","The readings for this trigger could not be loaded. It is tried again every minute.",now);
        }
        var events=triggers.Where(t=>t.Kind=="event").ToArray();
        if(events.Length>0)
        {
            TelemetryQueries.LifecycleEvent[]? recorded=null;
            try { recorded=await sensing.Events(now.AddMinutes(-events.Max(t=>t.Settings.WindowMinutes!.Value)),ct); }
            catch(Exception e) when(Unreadable(e,ct)) {}
            foreach(var t in events)
                foreach(var device in t.Device==AllDevices ? devices.Where(d=>d.Enabled).Select(d=>d.Id) : [t.Device])
                    if(recorded is null) Failed(t,device); else { unread.Remove(t.Id); await Apply(t,device,TriggerRules.Event(t,recorded,device,now),now); }
        }
        foreach(var t in triggers)
        {
            if(t.Kind is "outage" or "event" or "schedule" || devices.FirstOrDefault(d=>d.Id==t.Device) is not { Enabled:true } device) continue;
            // Long windows change slowly, so they are read once a minute.
            if(due.TryGetValue(t.Id,out var next) && now<next) continue;
            if(TriggerRules.Span(t)>=600) due[t.Id]=now.AddSeconds(60);
            try { await Check(t,device,devices,now,ct); unread.Remove(t.Id); }
            catch(Exception e) when(Unreadable(e,ct)) { Failed(t,device.Id); }
            catch(Exception e) when(e is ArgumentException or KeyNotFoundException or InvalidOperationException)
            { statuses[(t.Id,device.Id)]=new("Unknown","This trigger does not match the device's current configuration. "+(e is KeyNotFoundException ? "Its metric is not registered." : ""),now); }
        }
        return unread.Count;
    }

    async Task Check(Trigger t,TelemetryQueries.Device device,TelemetryQueries.Device[] devices,DateTime now,CancellationToken ct)
    {
        var interval=Math.Max(1,device.PollIntervalSeconds);
        bool Fresh(DeviceSample[] samples)=>TriggerRules.Fresh(samples,now,interval);
        void Wait(string status)=>statuses[(t.Id,device.Id)]=new("Unknown",status,now);
        if(t.Kind=="signature")
        {
            var rule=DeviceRules.Build(t);
            var recent=await data.RecentDevice(device,rule.Signals,rule.Samples,now,ct);
            if(recent.Length!=rule.Samples || !Fresh(recent) ||
                recent.Zip(recent.Skip(1)).Any(pair=>pair.Second.Time-pair.First.Time>TimeSpan.FromSeconds(1.6*interval)) ||
                recent.Any(s=>rule.Signals.Keys.Any(name=>s.Values.GetValueOrDefault(name) is null)))
            { Wait("Waiting for complete recent readings."); return; }
            var state=Apply(rule,recent,t.Severity);
            statuses[(t.Id,device.Id)]=new(state.ToString(),state switch {
                FaultState.Anomalous=>rule.EvidenceReport,FaultState.Normal=>"Normal.",_=>"Operating conditions do not allow a check right now."},now);
            return;
        }
        var signals=TriggerRules.Signals(t,device);
        if(!signals.ContainsKey(t.Metric!)) throw new KeyNotFoundException();
        var span=TriggerRules.Span(t);
        var samples=await data.RecentDevice(device,signals,span/interval+3,now,ct);
        if(!Fresh(samples)) { Wait("Waiting for recent readings."); return; }
        var verdict=t.Kind=="deviation" ?
            TriggerRules.Evaluate(t,samples,interval,signals[t.Metric!],await usual.For(device,devices,now,ct),await usual.Outdoor(devices,now.AddSeconds(-span),now,60,ct)) :
            TriggerRules.Evaluate(t,samples,interval,signals[t.Metric!]);
        await Apply(t,device.Id,verdict,samples[^1].Time,()=>Task.FromResult((verdict.Samples!,signals)));
    }

    internal async Task Apply(Trigger t,string device,Verdict verdict,DateTime time,Func<Task<(DeviceSample[] Samples,Dictionary<string,string> Signals)>>? read=null)
    {
        statuses[(t.Id,device)]=new(verdict.State.ToString(),verdict.Status,DateTime.UtcNow);
        if(verdict.State==FaultState.Unknown) return;
        var open=store.OpenIncidents().Where(i=>i.Device==device).ToArray();
        var current=open.FirstOrDefault(i=>i.Pattern==t.Name);
        if(verdict.State==FaultState.Normal)
        {
            if(current is not null) store.RecoverIncident(device,t.Name,time);
            if(open.Any(i=>i.Has(t.Name))) store.EndRelated(device,t.Name,time);
            return;
        }
        if(current is not null || Disabled(device,t.Name)) return;
        // A human already handled an acknowledged or reviewed incident and would not look there again, so a new symptom gets its own.
        if(open.FirstOrDefault(i=>i.Has(t.Name) || i.Waiting && TriggerRules.Joins(t,i.Severity)) is { } parent)
        {
            store.AddRelated(parent.Id,new(t.Name,t.Severity,time.ToString("O"),verdict.Status));
            return;
        }
        DeviceSample[] samples=[];
        Dictionary<string,string> signals=[];
        // The incident matters more than its readings.
        if(read is not null)
            try { (samples,signals)=await read(); }
            catch(Exception e) when(e is NpgsqlException or TimeoutException) { log.LogWarning("{Device} incident opens without readings ({Kind}).",device,e.GetType().Name); }
        store.OpenIncident(device,t.Name,t.Severity,time,new(Thin(samples),store.IncidentReviews(device,t.Name),DateTime.UtcNow,
            Signals:signals,Thresholds:verdict.Limits,Finding:verdict.Status),verdict.Status);
        CloseIfDisabled(device,t.Name);
    }

    // An operator can turn a trigger off while a check is running. Its incident would then stay open for ever.
    bool Disabled(string device,string name)=>store.AllTriggers().Any(t=>t.Name==name && !t.Enabled && (t.Device==device || t.Device==AllDevices));
    void CloseIfDisabled(string device,string name) { if(Disabled(device,name)) store.CloseIncidents("Trigger disabled",device,name); }

    // At most 12 evenly spaced samples, keeping the first and last.
    static DeviceSample[] Thin(DeviceSample[] samples)=>samples.Length<=12 ? samples :
        Enumerable.Range(0,12).Select(i=>samples[i*(samples.Length-1)/11]).ToArray();

    internal FaultState Apply(DeviceRule rule,DeviceSample[] samples,string severity="warning")
    {
        var state=rule.Evaluate(samples);
        if(state==FaultState.Unknown && rule.Released is { } released && store.OpenSamples(rule.Device,rule.Pattern) is { Length:>0 } opened &&
            released(opened,samples)) state=FaultState.Normal;
        if(state==FaultState.Normal) store.RecoverIncident(rule.Device,rule.Pattern,samples[^1].Time);
        if(state!=FaultState.Anomalous || Disabled(rule.Device,rule.Pattern)) return state;

        var evidence=new IncidentEvidence(samples,store.IncidentReviews(rule.Device,rule.Pattern),DateTime.UtcNow,
            Signals:rule.Signals,Thresholds:rule.Thresholds,Finding:rule.EvidenceReport);
        store.OpenIncident(rule,evidence,severity);
        CloseIfDisabled(rule.Device,rule.Pattern);
        return state;
    }
}
