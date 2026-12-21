using System.Text.Json;
using System.Threading.Channels;
using IoT.Data;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Diagnostics.Lab;

sealed class DeviceMonitor(TelemetryQueries data,LabStore store,DeviceInvestigator investigator,DeviceRule[] rules,
    int pollSeconds,ILogger<DeviceMonitor> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(pollSeconds));
        var queue=Channel.CreateBounded<(long Id,DeviceRule Rule,IncidentEvidence Evidence)>(4);
        var drafts=Work();
        try
        {
            do
            {
                try
                {
                    var devices=await data.Inventory(stoppingToken);
                    foreach(var rule in rules)
                    {
                        var device=devices.FirstOrDefault(d=>d.Id==rule.Device);
                        if(device is null || !device.Enabled)continue;
                        try
                        {
                            if(await Check(device,rule,stoppingToken) is { } incident &&
                                !queue.Writer.TryWrite((incident.Id,rule,incident.Evidence)))
                                log.LogWarning("Incident {Id} retained its evidence report because the investigation queue is full.",incident.Id);
                        }
                        catch(Exception e) when(Recoverable(e))
                        { log.LogDebug("Monitor for {Device} is waiting for usable telemetry ({Kind}).",rule.Device,e.GetType().Name); }
                    }
                }
                catch(Exception e) when(Recoverable(e))
                {
                    log.LogDebug("Monitor is waiting for the registry ({Kind}).",e.GetType().Name);
                }
            }
            while(await timer.WaitForNextTickAsync(stoppingToken));
        }
        finally { queue.Writer.TryComplete(); await drafts; }

        async Task Work()
        {
            await foreach(var job in queue.Reader.ReadAllAsync(stoppingToken))
                await investigator.Investigate(job.Id,job.Rule,job.Evidence,stoppingToken);
        }

        bool Recoverable(Exception e)=>e is HttpRequestException or NpgsqlException or SqliteException or JsonException or TimeoutException
            or ArgumentException or KeyNotFoundException || e is OperationCanceledException && !stoppingToken.IsCancellationRequested;
    }

    async Task<(long Id,IncidentEvidence Evidence)?> Check(TelemetryQueries.Device device,DeviceRule rule,CancellationToken ct)
    {
        var samples=await data.RecentDevice(device,rule.Signals,rule.Samples,DateTime.UtcNow,ct);
        var interval=Math.Max(1,device.PollIntervalSeconds);
        if(samples.Length!=rule.Samples || DateTime.UtcNow-samples[^1].Time>TimeSpan.FromSeconds(2*interval+2) ||
            samples.Zip(samples.Skip(1)).Any(pair=>pair.Second.Time-pair.First.Time>TimeSpan.FromSeconds(1.6*interval)) ||
            samples.Any(s=>rule.Signals.Keys.Any(name=>s.Values.GetValueOrDefault(name) is null)))
            return null;
        var state=rule.Evaluate(samples);
        if(state==FaultState.Normal)
        {
            store.RecoverDevice(device.Id,samples[^1].Time);
            return null;
        }
        if(state!=FaultState.Anomalous) return null;

        var evidence=new IncidentEvidence(samples,store.IncidentReviews(device.Id,rule.Pattern),DateTime.UtcNow,
            Signals:rule.Signals,Thresholds:rule.Thresholds);
        return store.OpenIncident(rule,evidence) is long id ? (id,evidence) : null;
    }
}
