using IoT.Data;

static class DeviceSummaryChecks
{
    public static void Run()
    {
        void Check(bool ok,string reason) { if(!ok) throw new Exception(reason); }
        var now=DateTime.UtcNow;
        Check(DeviceSummary.States([],now).Length==0,"Empty inventory");
        LiveContext.Reading R(string d,string m,double? value=1,int age=0,string quality="good",bool enabled=true) =>
            new(d,m,"",now.AddSeconds(-age),value,quality,age>30,enabled);
        var rows=new[] {R("Pump-01","Running",0),R("Pump-02","Running"),R("Motor-01","Running"),R("Tank-01","Level",50)};
        var states=DeviceSummary.States(rows,now);
        Check(states.Length==4 && states.All(s=>s.Reporting),"All reporting devices counted");
        Check(states.Single(s=>s.Device=="Pump-01") is {Reporting:true,RunningState:"equipment stopped"},"Stopped equipment still reports");
        Check(states.Single(s=>s.Device=="Tank-01") is {Reporting:true,RunningState:"running state not measured"},"Tank has no Running measurement");
        states=DeviceSummary.States([R("Pump-01","Running",1,60),R("Pump-02","Running",null,0,"bad"),
            new("NeverSeen","Temperature","°C",null,null,"unavailable",true)],now);
        Check(states.Length==3 && states.Count(s=>s.Reporting)==1,"Missing and stale devices retained");
        Check(states.Single(s=>s.Device=="Pump-01") is {Reporting:false,RunningState:"running state unknown"},"Old Running=true not treated as current");
        Check(states.Single(s=>s.Device=="Pump-02") is {Reporting:true,RunningState:"running state unknown"},"Bad quality is not running");
        states=DeviceSummary.States([R("Disabled","Running",1,0,"good",false),R("Future","Running",1,-60),
            R("Partial","Running",1,60),R("Partial","Temperature",40)],now);
        Check(states.Length==3 && states.Count(s=>s.Reporting)==1,"Disabled, duplicate metrics and future times");
        Check(states.Single(s=>s.Device=="Partial").Partial,"Partial coverage");
        Console.WriteLine("PASS device counts, reporting vs stopped, stale/missing/bad/future data, disabled devices and status questions.");
    }
}
