using IoT.Data;

static class DeviceSummaryChecks
{
    public static void Run()
    {
        void Check(bool ok,string reason) { if(!ok) throw new Exception(reason); }
        var now=DateTime.UtcNow;
        Check(DeviceSummary.Describe([],now).StartsWith("0 registered devices; 0 reporting"),"Empty inventory");
        LiveContext.Reading R(string d,string m,double? value=1,int age=0,string quality="good",bool enabled=true) =>
            new(d,m,"",now.AddSeconds(-age),value,quality,age>30,enabled);
        var rows=new[] {R("Pump-01","Running",0),R("Pump-02","Running"),R("Motor-01","Running"),R("Tank-01","Level",50)};
        var text=DeviceSummary.Describe(rows,now);
        Check(text.Contains("4 registered devices; 4 reporting"),"All reporting devices counted");
        Check(text.Contains("Pump-01: reporting; equipment stopped"),"Stopped equipment still reports");
        Check(text.Contains("Tank-01: reporting; running state not measured"),"Tank has no Running measurement");
        text=DeviceSummary.Describe([R("Pump-01","Running",1,60),R("Pump-02","Running",null,0,"bad"),
            new("NeverSeen","Temperature","°C",null,null,"unavailable",true)],now);
        Check(text.Contains("3 registered devices; 1 reporting"),"Missing and stale devices retained");
        Check(text.Contains("Pump-01: no recent telemetry; running state unknown"),"Old Running=true not treated as current");
        Check(text.Contains("Pump-02: reporting; running state unknown"),"Bad quality is not running");
        text=DeviceSummary.Describe([R("Disabled","Running",1,0,"good",false),R("Future","Running",1,-60),
            R("Partial","Running",1,60),R("Partial","Temperature",40)],now);
        Check(text.Contains("3 registered devices; 1 reporting"),"Disabled, duplicate metrics and future times");
        Check(text.Contains("some metrics missing or stale"),"Partial coverage");
        Console.WriteLine("PASS device counts, reporting vs stopped, stale/missing/bad/future data, disabled devices and status questions.");
    }
}
