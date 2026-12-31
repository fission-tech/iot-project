using IoT.Data;
using DeviceSample=IoT.Data.TelemetryQueries.DeviceObservation;

namespace Diagnostics.Lab;

// Loads each device's year of generated history and its last 30 days of live readings, and refreshes them every six hours.
sealed class UsualRanges(SensingQueries sensing,LabStore store)
{
    static readonly TimeSpan Keep=TimeSpan.FromHours(6),Retry=TimeSpan.FromMinutes(10);
    // A slow fault is there for a while before a limit, a deviation or the scout detects it. The other types fire at once.
    public static TimeSpan Lead(string? kind)=>kind is "outage" or "event" or "rate" ? TimeSpan.Zero : TimeSpan.FromDays(7);
    // Times with a known incident were not usual.
    public static bool Disturbed((DateTime From,DateTime To)[] incidents,DateTime time)=>incidents.Any(i=>time>=i.From && time<=i.To);

    // Live readings replace generated ones of the same time.
    public static UsualRange Combine(TelemetryQueries.Device device,DeviceSample[] history,DeviceSample[] live,Func<DateTime,double?> historyWeather,Func<DateTime,double?> liveWeather,(DateTime From,DateTime To)[] incidents)
    {
        var liveTimes=live.Select(s=>s.Time).ToHashSet();
        return new(device,history.Where(s=>!liveTimes.Contains(s.Time)).Concat(live).Where(s=>!Disturbed(incidents,s.Time)).ToArray(),
            time=>liveTimes.Contains(time) ? liveWeather(time) : historyWeather(time));
    }
    readonly SemaphoreSlim loading=new(1);
    readonly Dictionary<string,(DateTime Loaded,UsualRange Usual)> loaded=[];
    DateTime failedUntil=DateTime.MinValue;

    public static TelemetryQueries.Device? Weather(TelemetryQueries.Device[] devices)=>
        devices.FirstOrDefault(d=>d.Enabled && d.Metrics.Any(m=>m.Name=="OutdoorTemperature"));

    public async Task<Func<DateTime,double?>> Outdoor(TelemetryQueries.Device[] devices,DateTime from,DateTime to,int step,CancellationToken ct,string origin="mqtt")=>
        UsualRange.Outdoor(Weather(devices) is { } weather ? await sensing.Averages(weather,from.AddMinutes(-30),to,step,ct,origin) : []);

    public async Task<UsualRange> For(TelemetryQueries.Device device,TelemetryQueries.Device[] devices,DateTime now,CancellationToken ct)
    {
        await loading.WaitAsync(ct);
        try
        {
            var before=loaded.TryGetValue(device.Id,out var known) ? known.Usual : null;
            if(before is not null && now-known.Loaded<Keep) return before;
            // A year takes a while to read. A failing query must not hold up the outage checks again and again.
            if(now<failedUntil) return before ?? throw new TimeoutException();
            try { return await Load(); }
            catch(Exception e) when(e is Npgsql.NpgsqlException or TimeoutException)
            {
                failedUntil=now+Retry;
                if(before is null) throw;
                return before;
            }
        }
        finally { loading.Release(); }

        async Task<UsualRange> Load()
        {
            const int step=TelemetryQueries.HistoryIntervalSeconds;
            // Yesterday onwards is what is being judged.
            DateTime past=now.AddDays(-400),recent=now.AddDays(-30),yesterday=now.AddDays(-1);
            var incidents=store.IncidentTimes(device.Id);
            var history=await sensing.Averages(device,past,yesterday,step,ct,TelemetryQueries.HistoryOrigin);
            var live=await sensing.Averages(device,recent,yesterday,step,ct);
            var historyWeather=await Outdoor(devices,past,yesterday,step,ct,TelemetryQueries.HistoryOrigin);
            var liveWeather=await Outdoor(devices,recent,yesterday,step,ct);
            var usual=Combine(device,history,live,historyWeather,liveWeather,incidents);
            loaded[device.Id]=(now,usual);
            return usual;
        }
    }
}
