using System.Text.Json;
using Diagnostics.Lab;
using IoT.Data;
using Microsoft.Data.Sqlite;
using static Expect;

static class AnalysisChecks
{
    public static void Run(string directory)
    {
        bool Near(double? a,double b)=>a is { } v && Math.Abs(v-b)<1e-6;
        // y = 10 + 2x + 0.5 load exactly, while x and load rise together.
        var rows=new[] {(1d,10d),(2,30),(3,20),(4,50),(5,40)}.Select(p=>(10+2*p.Item1+0.5*p.Item2,p.Item1,(double?)p.Item2)).ToArray();
        var fit=Regression.Fit(rows)!;
        That(Near(fit.ControlledSlope,2) && Near(fit.ControlSlope,0.5) && Near(fit.ControlledCorrelation,1),"Load is held constant");
        // By hand: Sxy = 60 and Sxx = 10, so x alone would take credit for the load as well.
        That(Near(fit.Slope,6) && fit.Correlation<1,"The simple slope includes the load effect");
        That(Regression.Fit(rows.Select(r=>(r.Item1,3d,r.Item3)).ToArray()) is null,"A constant influence has no slope");
        That(Regression.Fit(rows.Select(r=>(r.Item1,r.Item2,(double?)(r.Item2*10))).ToArray()) is {ControlledSlope:null},"Influence and load that move together cannot be separated");
        // One start-up minute at 58% load, then 20 normal minutes at 60%. By hand the weights are 10/11 and 200/30, and the
        // differences are -10 and +2: (-10*10/11+2*200/30)/(10/11+200/30) = 0.56.
        AnalysisQueries.Row[] Slots(int count,double value,double load,long samples)=>Enumerable.Repeat(new AnalysisQueries.Row(value,load,null,samples),count).ToArray();
        var match=AnalysisQueries.MatchLoad([..Slots(10,42,58,1),..Slots(10,42,60,1)],[..Slots(1,32,58,6),..Slots(20,44,60,6)])!;
        That(Near(match.Difference,(-10*10/11d+2*200/30d)/(10/11d+200/30d)) && match.Difference>0,"A start-up minute does not decide the same-load comparison");
        That(TelemetryQueries.Key("outdoor_temperature")==TelemetryQueries.Key("OutdoorTemperature") && TelemetryQueries.Key("pump 1")==TelemetryQueries.Key("Pump-01") &&
            TelemetryQueries.Key("Pump-10")!=TelemetryQueries.Key("Pump-01"),"Forgiving names stay distinct");
        var motor=new TelemetryQueries.Device("Motor-01","",true,10,[new("t","Temperature","°C","",""),new("l","Load","%","","")]);
        That(TelemetryQueries.FindMetric(motor,"Temperature °C").Id=="t" && TelemetryQueries.FindMetric(motor,"Load (%)").Id=="l","A metric name may include its unit");

        var path=Path.Combine(directory,"search.db");
        var store=new LabStore(path);
        store.InitializeIncidents();
        var start=new DateTime(2026,1,9,7,0,0,DateTimeKind.Utc);
        var none=new IncidentEvidence([],[],start);
        foreach(var (device,day,text) in new[] {("Pump-01",0,"Flow dropped."),("Motor-01",30,new string('x',900)),("Pump-01",60,"Flow dropped again.")})
            store.AddPastIncident(device,new("Outlet restriction",1,text,"corrected","The valve was partly closed."),start.AddDays(day),start.AddDays(day).AddHours(9),none);
        JsonElement Search(string? device=null,DateTime? from=null,DateTime? to=null,int limit=4)=>JsonSerializer.SerializeToElement(IncidentSearch.Search(path,device,from,to,limit));
        var all=Search(limit:2);
        That(all.GetProperty("matchingIncidents").GetInt64()==3 && all.GetProperty("incidents").GetArrayLength()==2,"The count covers incidents beyond the limit");
        That(all.GetProperty("incidents")[1].GetProperty("report").GetString()!.Length<300,"Long reports are shortened");
        var pump=Search("pump 1").GetProperty("incidents");
        That(pump.GetArrayLength()==2 && pump[0].GetProperty("startedUtc").GetString()!.StartsWith("2026-03-10") && pump[0].GetProperty("source").GetString()=="fictional past incident" &&
            pump[0].GetProperty("reviewNote").GetString()=="The valve was partly closed.","Device filter, order, origin and review note");
        That(Search(from:start.AddHours(8),to:start.AddDays(1)).GetProperty("matchingIncidents").GetInt64()==1 && Search(from:start.AddHours(10),to:start.AddDays(1)).GetProperty("incidents").GetArrayLength()==0,"Period overlap");
        That(!JsonSerializer.Serialize(all).Contains("samples",StringComparison.OrdinalIgnoreCase),"Evidence stays out of the result");
        try { Search(limit:9); throw new Exception("Unbounded search accepted"); } catch(ArgumentException) {}
        try { IncidentSearch.Search(path+".missing",null,null,null,4); throw new Exception("Missing store accepted"); } catch(ArgumentException) { That(!File.Exists(path+".missing"),"Search never creates a store"); }
        using(var old=new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            old.Open();
            using var drop=old.CreateCommand();
            drop.CommandText="ALTER TABLE device_incidents DROP COLUMN closure";
            drop.ExecuteNonQuery();
        }
        That(Search().GetProperty("matchingIncidents").GetInt64()==3,"A store from the previous version can be searched");
        using var db=new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        db.Open();
        using var write=db.CreateCommand();
        write.CommandText="DELETE FROM device_incidents";
        try { write.ExecuteNonQuery(); throw new Exception("Read-only store accepted a write"); } catch(SqliteException) {}
        Console.WriteLine("PASS analysis checks: regression with load held constant, forgiving names and read-only incident search.");
    }
}
