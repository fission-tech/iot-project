using System.Text.Json;
using IoT.Data;
using Npgsql;
using NpgsqlTypes;

namespace Diagnostics.Lab;

// A repeatable fictional year: the live equipment model run at its normal 10-second step and recorded every 15 minutes.
static class YearHistory
{
    const string Run="year-v1";
    static readonly TimeSpan Interval=TimeSpan.FromSeconds(TelemetryQueries.HistoryIntervalSeconds);

    public record Report(string Pattern,double DetectedAfterHours,string Text,string Decision,string Note);
    // Faults without a report were never noticed. They exist only as hidden truth for evaluation.
    public record Fault(string Device,string Scenario,DateTime Start,DateTime End,double Severity,string Cause,bool Gradual=false,Report? Report=null);
    public record Snapshot(DateTime Time,string Device,double[]? Values);

    public static Fault[] Faults(DateTime start)
    {
        Fault At(double day,double hours,string device,string scenario,double severity,string cause,bool gradual=false,Report? report=null)=>
            new(device,scenario,start.AddHours(Math.Round(day*24)),start.AddHours(Math.Round(day*24)+hours),severity,cause,gradual,report);
        string restriction=Pattern("Pump-01"),motor=Pattern("Motor-01"),tank=Pattern("Tank-01");
        const string outage="Communication outage";
        var july=new DateTime(start.Year,7,10,0,0,0,DateTimeKind.Utc);
        if(july<start) july=july.AddYears(1);
        return [
            At(18.3,9,"Pump-01","restriction",70,"Outlet strainer blocked by debris",report:new(restriction,1,
                "Flow dropped and outlet pressure rose together at similar load. The pump kept running. An outlet restriction is the likely cause.","approved",
                "Confirmed. Debris removed from the outlet strainer. Flow returned to its usual level.")),
            At(41.25,14,"Motor-01","frozen-sensor",50,"Loose temperature sensor connector",report:new(motor,3,
                "Motor temperature stopped moving while load and current changed. The motor may be overcooled.","corrected",
                "The motor was not overcooled. The temperature sensor connector was loose and the reading was stuck. Reseating it fixed the reading.")),
            At(63.4,6,"Tank-01","frozen-sensor",50,"Level float fouled",report:new(tank,1,
                "Tank level stayed flat while inlet and outlet flow differed. A stuck level reading is likely.","approved",
                "Confirmed. The level float was fouled and was cleaned.")),
            At(82.5,3,"Pump-02","offline",50,"Network switch power supply failed",report:new(outage,0.25,
                "Pump-02 stopped reporting. Other devices kept reporting, so the gateway was working. Pump condition was unknown during the gap.","approved",
                "Confirmed. A network switch power supply failed and was replaced. The pump had kept running.")),
            At(105,21*24,"Pump-02","restriction",60,"Scale build-up in the outlet line",true,new(restriction,20*24,
                "Flow has fallen slowly over about three weeks at similar load. Flow meter drift is the likely cause.","corrected",
                "It was not meter drift. Outlet pressure rose as flow fell, which points to a real restriction. Scale was found in the outlet line and removed.")),
            At(148.25,20,"Pump-01","frozen-sensor",50,"Temperature sensor stuck"),
            At((july-start).TotalDays,6*24,"Weather-01","heatwave",70,"Heatwave",report:new("High temperature",60,
                "Motor temperature is higher than usual at similar load. Reduced cooling is a possible cause.","rejected",
                "False alarm. A heatwave raised the outdoor temperature and every motor and pump ran warmer. Compare with the weather station first.")),
            At(201.6,5,"Pump-01","offline",50,"Modbus address conflict"),
            At(233.4,12,"Pump-01","restriction",45,"Outlet valve left partly closed",report:new(restriction,2,
                "Flow is low and outlet pressure is high at similar load. An outlet restriction is likely.","corrected",
                "There was a restriction, but no blockage. The outlet valve was left partly closed after maintenance. Check valve position first.")),
            At(262.25,9,"Motor-01","frozen-sensor",50,"Temperature sensor stuck"),
            At(287.5,2,"Tank-01","offline",50,"Planned cable work",report:new(outage,0.25,
                "Tank-01 stopped reporting. Other devices kept reporting.","rejected",
                "Not a fault. Cable work was planned for this time. Check the maintenance plan before raising an outage.")),
            At(310,21*24,"Pump-01","restriction",55,"Slow fouling of the outlet strainer",true),
            At(345.4,10,"Pump-02","restriction",30,"Small partial blockage")
        ];
        static string Pattern(string device)=>Rules.Single(r=>r.Device==device).Pattern;
    }

    static readonly DeviceRule[] Rules=DeviceRules.Load(new ConfigurationBuilder().Build());

    // Weekday production peaks around midday. Pump-02 stops for early Sunday maintenance.
    static LabFleet.Settings Operate(LabFleet.Model model,DateTime time)
    {
        var unit=model.Device.UnitId;
        var day=(time-DateTime.UnixEpoch).TotalDays;
        // The tank fills and drains between set points using its reported level, as a real controller would.
        if(unit==4)
        {
            var filling=model.Values[0]>=65 ? false : model.Values[0]<=35 || model.Control.Load>=50;
            var rate=1+0.5*Math.Sin(day*0.7);
            return new(50+(filling ? rate : -rate));
        }
        var shift=Math.Max(0,Math.Sin(Math.PI*(time.TimeOfDay.TotalHours-5)/14));
        var weekend=time.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var load=40+2*unit+(weekend ? 10 : 28)*shift+4*Math.Sin(day*0.9+unit);
        return new(load,!(unit==2 && time.DayOfWeek==DayOfWeek.Sunday && time.Hour<6));
    }

    public static IEnumerable<Snapshot> Generate(DateTime start,DateTime end,Action<DateTime,LabFleet.Model[]>? observe=null)
    {
        var faults=Faults(start);
        var models=LabFleet.Devices.Select(d=>new LabFleet.Model(d)).ToArray();
        models.Single(m=>m.Device.UnitId==4).Values[0]=50;
        for(var time=start;time+Interval<=end;time+=Interval)
        {
            foreach(var m in models)
            {
                m.Control=Operate(m,time);
                if(faults.FirstOrDefault(f=>f.Device==m.Device.Id && time>=f.Start && time<f.End) is { } fault)
                    m.Control=m.Control with {
                        Scenario=fault.Scenario,
                        Severity=fault.Gradual ? fault.Severity*((time-fault.Start)/(fault.End-fault.Start)) : fault.Severity
                    };
            }
            for(var step=time;step<time+Interval;step+=TimeSpan.FromSeconds(LabFleet.Interval))
            {
                LabFleet.Advance(models,step);
                observe?.Invoke(step,models);
            }
            foreach(var m in models) yield return new(time+Interval,m.Device.Id,m.Control.Scenario=="offline" ? null : m.Values);
        }
    }

    // Creates the year once. Running it again only adds the time since the last run.
    public static async Task Seed(NpgsqlConnection db,IReadOnlyDictionary<(string Device,string Metric),string> metricIds,LabStore incidents)
    {
        await using var tx=await db.BeginTransactionAsync();
        async Task<object?> Sql(string sql,params object[] values)
        {
            await using var cmd=new NpgsqlCommand(sql,db,tx);
            foreach(var value in values) cmd.Parameters.AddWithValue(value);
            return await cmd.ExecuteScalarAsync();
        }
        await Sql("""
            CREATE TABLE IF NOT EXISTS simulated_history(
                time timestamptz NOT NULL, node text NOT NULL, device text NOT NULL, metric text NOT NULL,
                value double precision, quality text NOT NULL DEFAULT 'good', received_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY(node,device,metric,time));
            CREATE TABLE IF NOT EXISTS simulation_private.faults(
                run text, device text, scenario text, started timestamptz, ended timestamptz, severity double precision,
                gradual boolean, cause text, reported boolean, PRIMARY KEY(run,device,started));
            DO $$ BEGIN
                IF EXISTS (SELECT FROM pg_roles WHERE rolname='grafana_reader') THEN
                    GRANT SELECT ON simulated_history TO grafana_reader;
                END IF;
            END $$;
            """);
        var identity=JsonSerializer.Serialize(metricIds.OrderBy(x=>x.Key.Device).ThenBy(x=>x.Key.Metric).Select(x=>new {device=x.Key.Device,metric=x.Key.Metric,id=x.Value}));
        await Sql("INSERT INTO simulation_private.seed_runs VALUES($1,date_trunc('day',now(),'UTC')-interval '1 year',$2) ON CONFLICT DO NOTHING",Run,identity);
        if((string)(await Sql("SELECT registry FROM simulation_private.seed_runs WHERE id=$1",Run))! != identity)
            throw new InvalidOperationException("Registry identities changed since the year of history was created. Keep the original lab registry to extend it.");
        var start=(DateTime)(await Sql("SELECT started FROM simulation_private.seed_runs WHERE id=$1",Run))!;
        var saved=await Sql("SELECT max(time) FROM simulated_history") as DateTime? ?? start;
        var faults=Faults(start);
        foreach(var f in faults)
            await Sql("INSERT INTO simulation_private.faults VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9) ON CONFLICT DO NOTHING",
                Run,f.Device,f.Scenario,f.Start,f.End,f.Severity,f.Gradual,f.Cause,f.Report is not null);

        var evidence=faults.Where(f=>f.Report is not null).ToDictionary(f=>f,_=>new List<TelemetryQueries.DeviceObservation>());
        long rows=0;
        await using(var copy=await db.BeginBinaryImportAsync("COPY simulated_history(time,node,device,metric,value) FROM STDIN (FORMAT BINARY)"))
        {
            foreach(var snapshot in Generate(start,DateTime.UtcNow))
            {
                if(snapshot.Values is null) continue;
                var metrics=LabFleet.Devices.Single(d=>d.Id==snapshot.Device).Metrics;
                foreach(var (fault,samples) in evidence)
                    if(IncidentDevice(fault)==snapshot.Device && samples.Count<3 && snapshot.Time>=Detected(fault))
                        samples.Add(new(snapshot.Time,metrics.Zip(snapshot.Values).Where(x=>Signals(fault).ContainsKey(x.First.Name))
                            .ToDictionary(x=>x.First.Name,x=>(double?)x.Second)));
                if(snapshot.Time<=saved) continue;
                for(int i=0;i<metrics.Length;i++)
                {
                    await copy.StartRowAsync();
                    await copy.WriteAsync(snapshot.Time,NpgsqlDbType.TimestampTz);
                    await copy.WriteAsync(TelemetryQueries.Node,NpgsqlDbType.Text);
                    await copy.WriteAsync(snapshot.Device,NpgsqlDbType.Text);
                    await copy.WriteAsync(metricIds[(snapshot.Device,metrics[i].Name)],NpgsqlDbType.Text);
                    await copy.WriteAsync(snapshot.Values[i],NpgsqlDbType.Double);
                    rows++;
                }
            }
            await copy.CompleteAsync();
        }
        await Sql("ANALYZE simulated_history");
        await tx.CommitAsync();
        var added=evidence.Count(x=>incidents.AddPastIncident(IncidentDevice(x.Key),x.Key.Report!,Detected(x.Key),x.Key.End,
            new(x.Key.Scenario=="offline" ? [] : x.Value.ToArray(),[],Detected(x.Key),Signals:Signals(x.Key))));
        Console.WriteLine($"Year of history ready from {start:yyyy-MM-dd}. Added {rows} observations and {added} fictional past incidents.");
    }

    static DateTime Detected(Fault fault)=>fault.Start.AddHours(fault.Report!.DetectedAfterHours);
    // The heatwave was reported as a motor problem, which is what makes it a useful false alarm.
    static string IncidentDevice(Fault fault)=>fault.Device=="Weather-01" ? "Motor-01" : fault.Device;
    static Dictionary<string,string> Signals(Fault fault)=>Rules.Single(r=>r.Device==IncidentDevice(fault)).Signals;
}
