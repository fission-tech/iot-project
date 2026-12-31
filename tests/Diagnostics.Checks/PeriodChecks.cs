using Diagnostics.Lab;
using IoT.Data;
using static Expect;
using Sample=IoT.Data.TelemetryQueries.DeviceObservation;

// Reviews every week of a generated year and compares what stands out with the hidden faults, which the application never sees.
static class PeriodChecks
{
    static readonly DateTime Start=new(2025,12,22,0,0,0,DateTimeKind.Utc);
    static readonly YearHistory.Fault[] Faults=YearHistory.Faults(Start);
    static readonly Dictionary<string,Sample[]> Year=YearHistory.Generate(Start,Start.AddYears(1)).Where(s=>s.Values is not null).GroupBy(s=>s.Device)
        .ToDictionary(g=>g.Key,g=>g.Select(s=>new Sample(s.Time,Scorecard.Fleet.Single(d=>d.Id==g.Key).Metrics.Zip(s.Values!).ToDictionary(x=>x.First.Name,x=>(double?)x.Second))).ToArray());

    // The same preparation as the query, with the reported incidents left out of what counts as usual.
    static PeriodReview.Input Input(TelemetryQueries.Device d,DateTime from,DateTime to)
    {
        var known=Faults.Where(f=>f.Device==d.Id && f.Report is not null).Select(f=>(f.Start.AddHours(f.Report!.DetectedAfterHours-168),f.End)).ToArray();
        return PeriodQueries.Prepare(d,Year[d.Id].Where(s=>s.Time>=from && s.Time<to).ToArray(),Year[d.Id],known,UsualRange.Outdoor(Year["Weather-01"]),from,to);
    }
    static PeriodReview.Result[] Review(DateTime from,DateTime to,params string[] devices)
    {
        var inputs=Scorecard.Fleet.Where(d=>devices.Length==0 || devices.Contains(d.Id)).Select(d=>Input(d,from,to)).ToArray();
        return PeriodReview.AtSameWorkload(PeriodReview.Run(inputs,from,to,UsualRange.Outdoor(Year["Weather-01"])),inputs);
    }

    public static void Run()
    {
        // Every week with a hidden fault or the heatwave, and five without.
        DateTime Week(DateTime t)=>Start.AddDays(7*Math.Floor((t-Start).TotalDays/7));
        var weeks=Faults.Select(f=>Week(f.Start)).Concat(new[] {4,10,22,35,39}.Select(w=>Start.AddDays(7*w))).Distinct().ToArray();
        var reviews=weeks.AsParallel().Select(w=>(Week:w,Results:Review(w,w.AddDays(7)))).ToDictionary(r=>r.Week,r=>r.Results);
        foreach(var f in Faults)
        {
            // A slow fault is too small to see in its first week.
            var week=f.End-f.Start>TimeSpan.FromDays(7) ? Week(f.Start+(f.End-f.Start)/2) : Week(f.Start);
            var results=reviews.TryGetValue(week,out var known) ? known : Review(week,week.AddDays(7));
            var spans=results.Where(r=>r.Device==f.Device).SelectMany(r=>r.Unusual.Select(u=>(u.From,u.To)).Concat(r.Missing.Select(g=>(g.From,g.To)))).ToArray();
            That(spans.Any(s=>s.From<f.End && s.To>f.Start),$"{f.Device} {f.Scenario} on {f.Start:d MMMM} was not found");
            // Nothing else may be blamed for it.
            foreach(var r in results.Where(r=>r.Device!="Weather-01" && !Faults.Any(o=>o.Device==r.Device && o.Start<week.AddDays(7) && o.End>week)))
                That(r.Unusual.Length==0 && r.Missing.Length==0,$"{r.Device} was called unusual in the week of {week:d MMMM}");
        }
        foreach(var (week,results) in reviews.Where(r=>!Faults.Any(f=>f.Start<r.Key.AddDays(7) && f.End>r.Key)))
            That(results.Where(r=>r.Device!="Weather-01").All(r=>r.Unusual.Length==0 && r.Missing.Length==0),$"A finding in the quiet week of {week:d MMMM}");

        // Two pumps on the day when an outlet valve was left partly closed.
        var valve=Faults.Single(f=>f.Device=="Pump-01" && f.Start.Month==8);
        var day=Review(valve.Start.Date,valve.Start.Date.AddDays(1),"Pump-01","Pump-02");
        var finding=day[0].Unusual.Single();
        That(Math.Abs((finding.From-valve.Start).TotalHours)<=1 && finding.Readings.Single(r=>r.Metric=="Flow").Direction=="lower" && finding.Readings.Single(r=>r.Metric=="OutletPressure").Direction=="higher" && day[1].Unusual.Length==0,"Only the pump with the closed valve stands out");
        var lines=PeriodReview.Compare(day);
        That(lines.Any(l=>l=="Flow: Pump-02 higher than Pump-01 on average, at the same workload Pump-02 higher than Pump-01.") && lines.Contains("Pump-01 against its own usual behaviour: stood out."),string.Join('|',lines));

        // It was never this hot before, so both can only be compared with the week before.
        var heat=Faults.Single(f=>f.Device=="Weather-01");
        var hot=Review(heat.Start,heat.End,"Pump-02","Motor-01");
        That(hot.All(r=>r.Unusual.Length==0 && r.NotComparable.Contains("Temperature") && r.Rows.Single(x=>x.Metric=="Temperature") is { Usual:null, WeekBefore:{} before } t && t.Average-before is >3 and <7),"The heatwave against the week before");
        That(PeriodReview.Compare(hot).Contains("Temperature against the week before: Pump-02 higher, Motor-01 higher, all by about the same amount."),string.Join('|',PeriodReview.Compare(hot)));

        // Pump-01 went silent first, then the recording was off for all, and later most of a week.
        DateTime calm=new DateTime(valve.Start.Year,8,3,0,0,0,DateTimeKind.Utc),noon=calm.AddHours(12);
        PeriodReview.Result[] Silent(DateTime to,DateTime off,DateTime on)
        {
            var inputs=new[] {"Pump-01","Pump-02"}.Select(id=>Input(Scorecard.Fleet.Single(d=>d.Id==id),calm,to)).ToArray();
            inputs=inputs.Select((x,i)=>x with { Period=x.Period.Where(s=>s.Time<(i==0 ? off.AddHours(-2.5) : off) || s.Time>=on).ToArray() }).ToArray();
            return PeriodReview.Run(inputs,calm,to,UsualRange.Outdoor(Year["Weather-01"]));
        }
        System.Text.Json.JsonElement Told(PeriodReview.Result[] r,DateTime to)=>System.Text.Json.JsonSerializer.SerializeToElement(PeriodQueries.Describe(r,false,null,[],new TelemetryQueries.Window(calm,to),[]));
        var broken=Silent(calm.AddDays(1),noon,noon.AddHours(2));
        That(broken[0].Missing.Single(g=>g.OthersReported) is var alone && alone.To-alone.From==TimeSpan.FromHours(2.5) && !broken[1].Missing.Any(g=>g.OthersReported),"Only Pump-01 was silent alone");
        That(Told(broken,calm.AddDays(1)).GetProperty("nothingRecorded")[0].GetProperty("hours").GetDouble()==2,"The recording was off");
        var mostly=Told(Silent(calm.AddDays(7),noon,calm.AddDays(6)),calm.AddDays(7));
        That(!mostly.TryGetProperty("nothingUnusual",out _) && mostly.GetProperty("recordedPercent").GetInt32() is >15 and <30 && mostly.GetProperty("devices")[1].GetProperty("tooLittleRecorded").GetBoolean(),"A week that was hardly recorded: "+mostly);

        // Two series that share only a driver have nothing left without it. A real link stays.
        var random=new Random(7);
        double Noise()=>random.NextDouble()-0.5;
        double[] load=Enumerable.Range(0,400).Select(i=>50+30*Math.Sin(i/20.0)+Noise()).ToArray(),one=load.Select(l=>0.6*l+Noise()).ToArray(),two=load.Select(l=>0.3*l+Noise()).ToArray(),tied=one.Select((o,i)=>o-0.6*load[i]+0.3*load[i]+Noise()/5).ToArray();
        That(Regression.Partial(one,two,[])!.Value.Correlation>0.9 && Math.Abs(Regression.Partial(one,two,[load])!.Value.Correlation)<0.2 && Regression.Partial(one,tied,[load])!.Value.Correlation>0.9,"Shared influence and a real link");
        That(Regression.Partial(load,one,[load]) is null && Regression.Partial([1,2,3],[1,2,3],[]) is null,"Nothing left, or too few readings");
        Console.WriteLine($"PASS period reviews: {Faults.Length} hidden faults found, quiet weeks stay quiet, two pumps side by side, and links with and without shared workload.");
    }

    public static void Print()
    {
        var weeks=Enumerable.Range(0,52).Select(w=>Start.AddDays(7*w)).ToArray();
        foreach(var text in weeks.AsParallel().AsOrdered().Select(w=>
        {
            var truth=Faults.Where(f=>f.Start<w.AddDays(7) && f.End>w).Select(f=>$"{f.Device} {f.Scenario} {f.Start:MM-dd HH}-{f.End:MM-dd HH} {f.Severity}");
            var lines=Review(w,w.AddDays(7)).SelectMany(r=>r.Unusual.Select(u=>$"   {r.Device} {u.From:MM-dd HH:mm}-{u.To:MM-dd HH:mm}{(u.Whole ? " whole" : "")} "+string.Join(", ",u.Readings.Select(x=>$"{x.Metric} {x.Direction} {x.Average:0.##}/{x.Usual:0.##}"))+(r.More>0 ? $" +{r.More}" : ""))
                .Concat(r.Missing.Select(g=>$"   {r.Device} missing {g.From:MM-dd HH:mm}-{g.To:MM-dd HH:mm} others {g.OthersReported}")).Concat(r.Stops.Where(s=>!s.Routine).Select(s=>$"   {r.Device} stop {s.From:MM-dd HH:mm}-{s.To:HH:mm}")).Concat(r.NotComparable.Length>0 ? [$"   {r.Device} not comparable {string.Join(",",r.NotComparable)}"] : []));
            return $"{w:yyyy-MM-dd} TRUTH {string.Join("; ",truth)}\n{string.Join('\n',lines)}";
        })) Console.WriteLine(text);
    }
}
