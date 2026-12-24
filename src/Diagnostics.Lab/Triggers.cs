using System.Globalization;
using IoT.Data;

namespace Diagnostics.Lab;

// Only the settings that the trigger kind uses are set.
record TriggerSettings(string? Direction=null,double? Limit=null,double? Clear=null,int? WindowMinutes=null,
    string? CompareMetric=null,double? CompareChange=null,string? Event=null,int? Count=null,
    int? EveryHours=null,Dictionary<string,double>? Signature=null);
record Trigger(long Id,string Name,string Device,string Kind,string? Metric,TriggerSettings Settings,int ForSeconds,
    string Severity,bool Enabled,bool BuiltIn=false);
record TriggerInput(string? Name,string? Device,string? Kind,string? Metric,TriggerSettings? Settings,int? ForSeconds,string? Severity,bool? Enabled);

static class Triggers
{
    public const string Gateway="lab-gw",AllDevices="*",NetVolume="NetVolume";
    public static readonly string[] Kinds=["threshold","rate","stuck","deviation","outage","event","schedule"];
    public static readonly string[] Severities=["info","warning","alarm"];
    static readonly string[] DeviceEvents=["DDEATH","DBIRTH"],GatewayEvents=["NDEATH","NBIRTH"];

    public static bool Boolean(TelemetryQueries.Metric metric)=>metric.Register is "coil" or "discrete";
    public static bool Covers(Trigger trigger,string device)=>trigger.Device==device || trigger.Device==AllDevices;
    // How far outside the usual range is worth attention, for metrics without a configured limit.
    public static double Margin(string unit)=>unit switch {"°C"=>1.5,"L/min"=>1.5,"bar"=>0.2,"mm/s"=>0.2,"A"=>0.5,"rpm"=>5,_=>5};

    // Created once. Later changes belong to the operator and are kept in the incidents database.
    public static (string Key,Trigger Trigger)[] Defaults(IConfiguration monitoring)
    {
        var defaults=new List<(string,Trigger)>();
        void Add(string key,string name,string device,string kind,string? metric,TriggerSettings settings,int seconds,string severity,bool enabled=true)=>
            defaults.Add((key,new(0,name,device,kind,metric,settings,seconds,severity,enabled,true)));
        foreach(var (rule,enabled) in DeviceRules.All(monitoring))
            Add("signature/"+rule.Device,rule.Pattern,rule.Device,"signature",null,new(Signature:new(rule.Thresholds) {["Samples"]=rule.Samples}),0,
                rule.Device.StartsWith("Pump") ? "alarm" : "warning",enabled);
        Add("outage/devices","Communication outage",AllDevices,"outage",null,new(),60,"alarm");
        Add("outage/gateway","Gateway or data outage",Gateway,"outage",null,new(),60,"alarm");
        Add("event/reconnects","Repeated reconnects",AllDevices,"event",null,new(Event:"DBIRTH",Count:4,WindowMinutes:30),0,"warning");
        foreach(var device in new[] {"Pump-01","Pump-02","Motor-01"})
        {
            Add("stuck/"+device,"Temperature does not follow load",device,"stuck","Temperature",
                new(Limit:0.2,WindowMinutes:120,CompareMetric:"Load",CompareChange:5),0,"warning");
            Add("deviation/"+device+"/Temperature","Unusual temperature",device,"deviation","Temperature",new("either",1.5),1800,"warning");
            if(device!="Motor-01") Add("deviation/"+device+"/Flow","Unusual flow",device,"deviation","Flow",new("either",1.5),1800,"warning");
        }
        Add("stuck/Tank-01","Level does not follow net flow","Tank-01","stuck","Level",
            new(Limit:0.3,WindowMinutes:60,CompareMetric:NetVolume,CompareChange:5),0,"warning");
        Add("threshold/Tank-01/high","High tank level","Tank-01","threshold","Level",new("above",80,78),60,"warning");
        Add("threshold/Tank-01/low","Low tank level","Tank-01","threshold","Level",new("below",20,22),60,"warning");
        Add("schedule/scout","Scout review",AllDevices,"schedule",null,new(EveryHours:8),0,"warning");
        return defaults.ToArray();
    }

    // Throws ArgumentException with a message for the operator.
    public static Trigger Validate(Trigger t,TelemetryQueries.Device[] inventory)
    {
        static ArgumentException Bad(string message)=>new(message);
        if(string.IsNullOrWhiteSpace(t.Name) || t.Name.Length>60 || t.Name.StartsWith(Scout.Pattern)) throw Bad($"Give the trigger a name of up to 60 characters that does not start with “{Scout.Pattern.Trim()}”.");
        if(!Severities.Contains(t.Severity)) throw Bad("Severity must be info, warning or alarm.");
        var s=t.Settings;
        if(new[] {s.Limit,s.Clear,s.CompareChange}.Any(v=>v is { } n && (!double.IsFinite(n) || Math.Abs(n)>1e6))) throw Bad("Use ordinary numbers in the settings.");
        if(t.Kind=="signature")
        {
            if(!t.BuiltIn || s.Signature is null) throw Bad("Built-in signatures cannot be created.");
            try { DeviceRules.Build(t); }
            catch(InvalidOperationException e) { throw Bad(e.Message); }
            return t with { Settings=new(Signature:s.Signature),ForSeconds=0 };
        }
        if(!Kinds.Contains(t.Kind)) throw Bad("Unknown trigger type.");
        var all=t.Device==AllDevices && t.Kind is "outage" or "event" or "schedule";
        var gateway=t.Device==Gateway && t.Kind is "outage" or "event";
        var device=inventory.FirstOrDefault(d=>d.Id==t.Device);
        if(!all && !gateway && device is null) throw Bad("Choose a registered device.");
        TelemetryQueries.Metric Metric(string? name)=>device?.Metrics.FirstOrDefault(m=>m.Name==name) ?? throw Bad("Choose a metric of this device.");
        double Need(double? value,string name)=>value ?? throw Bad($"Enter {name}.");
        int Window(int maximum)=>s.WindowMinutes is { } w && w>=1 && w<=maximum ? w : throw Bad($"The time window must be 1–{maximum} minutes.");
        void Direction(params string[] allowed) { if(!allowed.Contains(s.Direction)) throw Bad("Direction must be "+string.Join(" or ",allowed)+"."); }
        var interval=Math.Max(1,device?.PollIntervalSeconds ?? 1);
        int Lasting()=>t.ForSeconds>=Math.Max(30,3*interval) && t.ForSeconds<=3600 ? t.ForSeconds :
            throw Bad($"The condition must last {Math.Max(30,3*interval)}–3600 seconds, so that at least three readings confirm it.");
        switch(t.Kind)
        {
            case "threshold":
            {
                Metric(t.Metric); Direction("above","below");
                double limit=Need(s.Limit,"a limit"),clear=Need(s.Clear,"a recovery level");
                if(s.Direction=="above" ? clear>=limit : clear<=limit) throw Bad("The recovery level must be on the normal side of the limit, so that incidents do not flap.");
                return t with { Settings=new(s.Direction,limit,clear),ForSeconds=Lasting() };
            }
            case "rate":
            {
                if(Boolean(Metric(t.Metric))) throw Bad("Choose a numeric metric.");
                Direction("rising","falling","either");
                double limit=Need(s.Limit,"a change"),clear=Need(s.Clear,"a recovery change");
                if(limit<=0 || clear<0 || clear>=limit) throw Bad("The change must be positive and the recovery change smaller.");
                return t with { Settings=new(s.Direction,limit,clear,Window(120)),ForSeconds=Lasting() };
            }
            case "stuck":
            {
                if(Boolean(Metric(t.Metric))) throw Bad("Choose a numeric metric.");
                if(s.CompareMetric==NetVolume) { Metric("InletFlow"); Metric("OutletFlow"); }
                else if(Boolean(Metric(s.CompareMetric)) || s.CompareMetric==t.Metric) throw Bad("Compare with another numeric metric.");
                if(Need(s.Limit,"the largest change that counts as stuck")<0 || Need(s.CompareChange,"the change in the other metric")<=0) throw Bad("Changes must be positive.");
                if(Window(240)*60<3*interval) throw Bad("The time window must hold at least three readings.");
                return t with { Settings=new(Limit:s.Limit,WindowMinutes:s.WindowMinutes,CompareMetric:s.CompareMetric,CompareChange:s.CompareChange),ForSeconds=0 };
            }
            case "deviation":
            {
                if(Boolean(Metric(t.Metric)) || t.Metric=="Load") throw Bad("Choose a numeric metric other than Load, which is used to find similar conditions.");
                Direction("above","below","either");
                if(Need(s.Limit,"a distance")<=0) throw Bad("The distance must be positive.");
                return t with { Settings=new(s.Direction,s.Limit),ForSeconds=Lasting() };
            }
            case "outage":
                if(t.Metric is not null) { if(all || gateway) throw Bad("Choose one device to watch a single metric."); Metric(t.Metric); }
                return t with { Settings=new(),ForSeconds=Lasting() };
            case "event":
                if(!(gateway ? GatewayEvents : DeviceEvents).Contains(s.Event)) throw Bad("Choose a connection event.");
                if(s.Count is not (>=1 and <=50)) throw Bad("The number of events must be 1–50.");
                return t with { Metric=null,Settings=new(Event:s.Event,Count:s.Count,WindowMinutes:Window(1440)),ForSeconds=0 };
            default:
                if(s.EveryHours is not (>=1 and <=168)) throw Bad("Repeat a review every 1–168 hours.");
                return t with { Metric=null,Settings=new(EveryHours:s.EveryHours),ForSeconds=0 };
        }
    }

    public static string Number(double value)=>Math.Round(value,2).ToString(CultureInfo.InvariantCulture);
}
