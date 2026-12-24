using IoT.Data;
using DeviceSample=IoT.Data.TelemetryQueries.DeviceObservation;

namespace Diagnostics.Lab;

enum FaultState { Unknown, Normal, Anomalous }

sealed record DeviceRule(string Device,string Pattern,string GuideFile,int Samples,
    Dictionary<string,string> Signals,Dictionary<string,double> Thresholds,
    string EvidenceReport,Func<DeviceSample[],FaultState> Evaluate,
    // Compares the opening samples with current ones when Evaluate cannot confirm normal operation.
    Func<DeviceSample[],DeviceSample[],bool>? Released=null);

static class DeviceRules
{
    static readonly (string Device,Func<string,IConfiguration,DeviceRule> Build)[] Catalogue=
        [("Pump-01",Pump),("Pump-02",Pump),("Motor-01",Motor),("Tank-01",Tank)];

    public static (DeviceRule Rule,bool Enabled)[] All(IConfiguration configuration)=>Catalogue.Select(entry=>{
        var section=configuration.GetSection(entry.Device);
        return (entry.Build(entry.Device,section),section.GetValue("Enabled",true));
    }).ToArray();
    public static DeviceRule[] Load(IConfiguration configuration)=>All(configuration).Where(r=>r.Enabled).Select(r=>r.Rule).ToArray();

    // The saved trigger owns the thresholds. Names must match the signature it was created from.
    public static DeviceRule Build(Trigger trigger)
    {
        var settings=trigger.Settings.Signature!;
        var rule=Catalogue.Single(e=>e.Device==trigger.Device).Build(trigger.Device,new ConfigurationBuilder().AddInMemoryCollection(
            settings.ToDictionary(s=>s.Key,s=>(string?)s.Value.ToString("R",System.Globalization.CultureInfo.InvariantCulture))).Build());
        return settings.Keys.ToHashSet().SetEquals(rule.Thresholds.Keys.Append("Samples")) ? rule :
            throw new InvalidOperationException("Set every threshold of this signature.");
    }

    static int Count(IConfiguration config,int fallback)
    {
        var count=config.GetValue("Samples",fallback);
        return count is >=3 and <=12 ? count : throw new InvalidOperationException("Monitoring Samples must be 3–12.");
    }

    static Dictionary<string,double> Thresholds(IConfiguration config,params (string Name,double Default)[] settings)
    {
        var values=settings.ToDictionary(s=>s.Name,s=>config.GetValue(s.Name,s.Default));
        if(values.Values.Any(value=>!double.IsFinite(value) || value<=0))
            throw new InvalidOperationException("Monitoring thresholds must be positive finite numbers.");
        return values;
    }

    static double Value(DeviceSample sample,string name)=>sample.Values[name]!.Value;
    static double Spread(DeviceSample[] samples,string name)=>samples.Max(s=>Value(s,name))-samples.Min(s=>Value(s,name));
    static bool Running(DeviceSample[] samples)=>samples.All(s=>Value(s,"Running")==1 && Value(s,"Load") is >=0 and <=100);

    // A frozen reading repeats one value, so a clear move away from it shows the sensor responds again, even at steady load.
    static Func<DeviceSample[],DeviceSample[],bool> MovedFrom(string metric,double frozenSpread)=>
        (opened,current)=>current.All(s=>Math.Abs(Value(s,metric)-Value(opened[^1],metric))>2*frozenSpread);

    static DeviceRule Pump(string device,IConfiguration config)
    {
        var limits=Thresholds(config,("FlowDeficit",12),("PressureExcess",0.4),("MaxLoadSpread",5));
        double Flow(DeviceSample s)=>34+0.56*Value(s,"Load")-Value(s,"Flow");
        double Pressure(DeviceSample s)=>Value(s,"OutletPressure")-(1.2+0.05*Value(s,"Load"));
        FaultState Evaluate(DeviceSample[] samples)
        {
            if(!Running(samples) || Spread(samples,"Load")>limits["MaxLoadSpread"])return FaultState.Unknown;
            if(samples.All(s=>Flow(s)>=limits["FlowDeficit"] && Pressure(s)>=limits["PressureExcess"]))return FaultState.Anomalous;
            return samples.All(s=>Math.Abs(Flow(s))<limits["FlowDeficit"]/2 && Math.Abs(Pressure(s))<limits["PressureExcess"]*(0.25/0.4))
                ? FaultState.Normal : FaultState.Unknown;
        }
        return new(device,"Outlet restriction signature","Pump-01.md",Count(config,3),
            new() {["Flow"]="L/min",["OutletPressure"]="bar",["Load"]="%",["Running"]="boolean"},
            limits,"Live flow is low and outlet pressure is elevated at similar load while the pump is running. An outlet restriction is plausible. Verify both instruments and compare a known operating point.",Evaluate);
    }

    static DeviceRule Motor(string device,IConfiguration config)
    {
        var limits=Thresholds(config,("MinimumLoadChange",15),("MinimumCurrentChange",1),("MaximumFrozenSpread",0.2));
        FaultState Evaluate(DeviceSample[] samples)
        {
            if(!Running(samples))return FaultState.Unknown;
            var loadChange=Value(samples[^1],"Load")-Value(samples[0],"Load");
            var currentChange=Value(samples[^1],"Current")-Value(samples[0],"Current");
            var temperatureSpread=Spread(samples,"Temperature");
            if(temperatureSpread<=limits["MaximumFrozenSpread"] &&
                Math.Abs(loadChange)>=limits["MinimumLoadChange"] && Math.Abs(currentChange)>=limits["MinimumCurrentChange"] &&
                Math.Sign(loadChange)==Math.Sign(currentChange))return FaultState.Anomalous;
            return temperatureSpread>limits["MaximumFrozenSpread"]*2 ? FaultState.Normal : FaultState.Unknown;
        }
        return new(device,"Possible frozen motor temperature","Motor-01.md",Count(config,4),
            new() {["Temperature"]="°C",["Load"]="%",["Current"]="A",["Running"]="boolean"},
            limits,"Motor temperature stayed nearly flat while load and current changed together and the motor reported running. A stuck temperature measurement is plausible. Verify against an independent temperature reference.",Evaluate,
            MovedFrom("Temperature",limits["MaximumFrozenSpread"]));
    }

    static DeviceRule Tank(string device,IConfiguration config)
    {
        var limits=Thresholds(config,("MinimumNetFlow",6),("MaximumFrozenSpread",0.3));
        double Net(DeviceSample s)=>Value(s,"InletFlow")-Value(s,"OutletFlow");
        FaultState Evaluate(DeviceSample[] samples)
        {
            if(samples.Any(s=>Value(s,"Level") is <5 or >95 || Value(s,"InletFlow")<0 || Value(s,"OutletFlow")<0))
                return FaultState.Unknown;
            var direction=Math.Sign(Net(samples[0]));
            if(direction==0 || !samples.All(s=>direction*Net(s)>=limits["MinimumNetFlow"]))return FaultState.Unknown;
            if(Spread(samples,"Level")<=limits["MaximumFrozenSpread"])return FaultState.Anomalous;
            var change=Value(samples[^1],"Level")-Value(samples[0],"Level");
            return direction*change>limits["MaximumFrozenSpread"]*2 ? FaultState.Normal : FaultState.Unknown;
        }
        return new(device,"Possible frozen tank level","Tank-01.md",Count(config,3),
            new() {["Level"]="%",["InletFlow"]="L/min",["OutletFlow"]="L/min"},
            limits,"Tank level stayed nearly flat while measured net flow pointed consistently in one direction away from empty or full. A stuck level reading or bad flow measurement is plausible.",Evaluate,
            MovedFrom("Level",limits["MaximumFrozenSpread"]));
    }
}
