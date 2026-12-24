using Diagnostics.Lab;
using static Expect;

static class YearChecks
{
    public static void Run()
    {
        var start=new DateTime(2025,12,22,0,0,0,DateTimeKind.Utc);
        var end=start.AddYears(1);
        var year=YearHistory.Generate(start,end).ToArray();
        var data=year.Where(s=>s.Values is not null).GroupBy(s=>s.Device).ToDictionary(g=>g.Key,g=>g.ToDictionary(s=>s.Time,s=>s.Values!));
        var faults=YearHistory.Faults(start);
        That(year.Length==365*96*LabFleet.Devices.Length && year[0].Time==start.AddMinutes(15) && year[^1].Time==end,"One snapshot per device every 15 minutes");

        int Index(string device,string metric)=>Array.FindIndex(LabFleet.Devices.Single(d=>d.Id==device).Metrics,m=>m.Name==metric);
        double Average(string device,string metric,DateTime from,DateTime to,Func<double[],bool>? where=null)
        {
            var i=Index(device,metric);
            return data[device].Where(x=>x.Key>=from && x.Key<to && (where is null || where(x.Value))).Average(x=>x.Value[i]);
        }
        DateTime Month(int year,int month)=>new(year,month,1,0,0,0,DateTimeKind.Utc);
        bool SameLoad(double[] v)=>v[Index("Motor-01","Load")] is >55 and <65;

        // Weather is visible in the equipment at the same load, and at the size the model gives it.
        var cold=Average("Weather-01","OutdoorTemperature",Month(2026,1),Month(2026,2));
        var warm=Average("Weather-01","OutdoorTemperature",Month(2026,6),Month(2026,7));
        That(cold is >0 and <8 && warm is >18 and <28,$"Seasonal weather {cold:0.0} and {warm:0.0}");
        var rise=Average("Motor-01","Temperature",Month(2026,6),Month(2026,7),SameLoad)-Average("Motor-01","Temperature",Month(2026,1),Month(2026,2),SameLoad);
        That(rise is >8 and <18,$"Motor is warmer in summer at similar load ({rise:0.0})");
        That(Math.Abs(LabFleet.Outdoor(start.AddHours(15))-LabFleet.Outdoor(start.AddHours(3)))>5,"Daily weather cycle");

        // Every registered value must survive its signed 16-bit register.
        That(data.Values.SelectMany(d=>d.Values).SelectMany(v=>v).All(v=>double.IsFinite(v) && Math.Abs(v)<3276),"Register range");
        var level=data["Tank-01"].Values.Select(v=>v[0]).ToArray();
        That(level.Min()>=0 && level.Max()<=100 && level.Distinct().Count()>100,"Tank fills and drains");

        // Faults leave the evidence they should.
        foreach(var fault in faults.Where(f=>f.Scenario=="offline"))
            That(!data[fault.Device].Keys.Any(t=>t>fault.Start && t<=fault.End) && data[fault.Device].ContainsKey(fault.End.AddMinutes(15)),"Outage gap and return on "+fault.Device);
        foreach(var fault in faults.Where(f=>f.Scenario=="frozen-sensor"))
            That(data[fault.Device].Where(x=>x.Key>fault.Start && x.Key<=fault.End).Select(x=>x.Value[0]).Distinct().Count()==1,"Frozen reading on "+fault.Device);
        double Deficit(string device,DateTime from,DateTime to)=>
            Average(device,"Load",from,to,v=>v[6]==1)*0.56+34-Average(device,"Flow",from,to,v=>v[6]==1);
        var slow=faults.Single(f=>f.Gradual && f.Report is null);
        That(Math.Abs(Deficit(slow.Device,slow.Start.AddDays(-5),slow.Start))<0.5 &&
            Deficit(slow.Device,slow.Start.AddDays(1),slow.Start.AddDays(3))<Deficit(slow.Device,slow.End.AddDays(-3),slow.End)-10,"Gradual restriction");
        That(faults.All(f=>f.End<end) && faults.Count(f=>f.Report is null)>=4,"Some faults stay unreported");
        foreach(var device in faults.GroupBy(f=>f.Device))
            That(device.OrderBy(f=>f.Start).Zip(device.OrderBy(f=>f.Start).Skip(1)).All(p=>p.First.End<p.Second.Start),"Faults on one device do not overlap");

        // Extending later must reproduce what is already stored. Compare a shorter run with the full one.
        var part=YearHistory.Generate(start,start.AddDays(45)).ToArray();
        That(part.Zip(year).All(p=>p.First.Time==p.Second.Time && p.First.Device==p.Second.Device &&
            (p.First.Values is null ? p.Second.Values is null : p.First.Values.SequenceEqual(p.Second.Values!))),"Repeatable history");
        for(int day=0;day<366;day+=30)
        {
            var other=YearHistory.Faults(start.AddDays(day));
            That(other.All(f=>f.Start>=start.AddDays(day) && f.End<=start.AddDays(day+365)),"Every start date keeps its faults inside the year");
        }
        Console.WriteLine($"PASS: generated year. January {cold:0.0} °C and June {warm:0.0} °C outdoors; motor {rise:0.0} °C warmer in June at 55–65% load; outages, frozen sensors, gradual restriction and repeatability.");
    }
}
