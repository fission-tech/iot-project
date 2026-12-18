namespace IoT.Data;

public static class DeviceSummary
{
    // Reporting is recent telemetry. Running is a separate equipment measurement.
    public static string Describe(LiveContext.Reading[] readings,DateTime now)
    {
        var states=States(readings,now);
        return $"{states.Length} registered devices; {states.Count(s=>s.Reporting)} reporting recent telemetry (within 30 seconds).\n"+
            string.Join("\n",states.Select(s=>$"- {s.Device}: {s.ReportingState}{(s.Partial ? " (some metrics missing or stale)" : "")}; {s.RunningState}."));
    }
    public record State(string Device,bool Enabled,bool Reporting,string ReportingState,string RunningState,bool Partial,DateTime? LastObservedUtc);
    public static State[] States(LiveContext.Reading[] readings,DateTime now)
    {
        bool Fresh(LiveContext.Reading r) => r.Time is { } t && t<=now && now-t<=TimeSpan.FromSeconds(30);
        var devices=readings.GroupBy(r=>r.Device).OrderBy(g=>g.Key).ToArray();
        return devices.Select(g=>
        {
            bool reporting=g.First().Enabled && g.Any(Fresh);
            var running=g.FirstOrDefault(r=>r.Metric.Equals("Running",StringComparison.OrdinalIgnoreCase));
            var state=running is null ? "running state not measured" :
                !Fresh(running) || running.Quality!="good" || running.Value is not (0 or 1) ? "running state unknown" :
                running.Value==1 ? "equipment running" : "equipment stopped";
            var report=!g.First().Enabled ? "disabled" : reporting ? "reporting" : "no recent telemetry";
            var partial=reporting && g.Any(r=>!Fresh(r));
            return new State(g.Key,g.First().Enabled,reporting,report,state,partial,g.Where(r=>r.Time<=now).Max(r=>r.Time));
        }).ToArray();
    }

}
