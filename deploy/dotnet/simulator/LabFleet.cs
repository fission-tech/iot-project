using FluentModbus;
using IoT.Contracts;

// Local lab only. Numeric values use tenths in holding registers, flags use coils.
static class LabFleet
{
    public const int Interval = 10;
    static MetricDefinition Number(string name, ushort address, string unit) => new(name, "holding", address, 0.1, unit);
    static MetricDefinition Flag(string name, ushort address = 0) => new(name, "coil", address, 1, "", "bool");
    static DeviceRegistration Device(string id, byte unit, params MetricDefinition[] metrics) =>
        new(id, "lab", true, unit, Interval, null, id, metrics);
    static DeviceRegistration Pump(string id, byte unit) => Device(id, unit,
        Number("Temperature", 0, "°C"), Number("InletPressure", 1, "bar"), Number("OutletPressure", 2, "bar"),
        Number("Flow", 3, "L/min"), Number("Vibration", 4, "mm/s"), Number("Load", 5, "%"), Flag("Running"));

    public static readonly DeviceRegistration[] Devices = [
        Pump("Pump-01", 1), Pump("Pump-02", 2),
        Device("Motor-01", 3, Number("Temperature", 0, "°C"), Number("Vibration", 1, "mm/s"),
            Number("RPM", 2, "rpm"), Number("Current", 3, "A"), Number("Load", 4, "%"), Flag("Running")),
        Device("Tank-01", 4, Number("Level", 0, "%"), Number("InletFlow", 1, "L/min"),
            Number("OutletFlow", 2, "L/min"), Flag("HighLevelAlarm"), Flag("LowLevelAlarm", 1)),
        Device("Weather-01", 5, Number("OutdoorTemperature", 0, "°C"))
    ];

    // Fictional temperate site. Seasonal and daily cycles plus slower weather fronts, repeatable for any UTC time.
    public static double Outdoor(DateTime utc)
    {
        var day=(utc-new DateTime(2000,1,20,0,0,0,DateTimeKind.Utc)).TotalDays;
        double Cycle(double days,double shift=0) => Math.Sin(2*Math.PI*(day/days+shift));
        return 14-11*Cycle(365.25,0.25)-4.5*Cycle(1,0.125)+3*Cycle(6.3)+2*Cycle(17.1);
    }

    // The weather affects every device. Devices do not affect each other.
    public static void Advance(Model[] models,DateTime utc)
    {
        var weather=models.Single(m=>m.Device.Id=="Weather-01");
        weather.Ambient=Outdoor(utc);
        weather.Advance();
        foreach(var m in models.Where(m=>m!=weather)) { m.Ambient=weather.Ambient+weather.Heat; m.Advance(); }
    }

    public sealed record Settings(double Load = 50, bool Running = true, string Scenario = "normal", double Severity = 50, int Seed = 1)
    {
        public void Validate(string id)
        {
            if (!double.IsFinite(Load) || Load is < 0 or > 100 || !double.IsFinite(Severity) || Severity is < 0 or > 100 ||
                Seed is < 1 or > 10000 || !Scenarios(id).Contains(Scenario))
                throw new ArgumentException("Load and severity must be 0–100, seed 1–10000, and scenario supported by the device.");
        }
    }
    public static string[] Scenarios(string id) => id.StartsWith("Pump") ?
        ["normal", "restriction", "frozen-sensor", "offline"] :
        id=="Weather-01" ? ["normal", "heatwave", "offline"] : ["normal", "frozen-sensor", "offline"];

    public sealed class Model
    {
        public Model(DeviceRegistration device) { Device=device; Values=new double[device.Metrics.Length]; }
        public DeviceRegistration Device { get; }
        public Settings Control { get; set; } = new();
        public int Step { get; private set; }
        public double[] Values { get; private set; }
        // Outdoor temperature in °C. The default keeps the equipment's original 25 °C resting temperature.
        public double Ambient { get; set; } = 15;
        public double Heat { get; private set; }
        double temperature = 25, load, restriction, level = 50;
        double? frozen;
        public void Reset() { Step=0; Heat=0; temperature=25; load=0; restriction=0; level=50; frozen=null; }

        public double[] Advance()
        {
            var s = Control;
            double Approach(double current, double target, double amount) => current + (target-current)*amount;
            var noise = Math.Sin((Step + s.Seed * 13 + Device.UnitId * 7) * 1.7) * 0.2;
            var target = s.Running ? s.Load : 0;
            load = Approach(load,target,0.5);
            restriction = Approach(restriction,s.Scenario=="restriction" ? s.Severity/100 : 0,0.3);
            Heat = Approach(Heat,s.Scenario=="heatwave" ? 15*s.Severity/100 : 0,0.02);
            temperature = Approach(temperature,25+0.6*(Ambient-15)+0.4*load+15*restriction,0.15);
            if (Device.UnitId <= 2)
            {
                Values = [temperature,1.2,1.2+(s.Running ? 0.05*load+2*restriction : 0),
                    s.Running ? (34+0.56*load)*(1-0.7*restriction)+noise : 0,
                    s.Running ? 1.3+0.012*load+0.1*noise : 0,load,s.Running ? 1 : 0];
            }
            else if (Device.UnitId==3)
                Values = [temperature,s.Running ? 1+0.02*load : 0,s.Running ? 1500-0.4*load : 0,
                    s.Running ? 2+0.1*load : 0,load,s.Running ? 1 : 0];
            else if (Device.UnitId==5)
                Values = [Ambient+Heat];
            else
            {
                // Independent 100 L tank. Clamp flows at the capacity limits.
                var inlet = s.Running ? 0.4*load : 0;
                var outlet = s.Running ? 20d : 0;
                inlet=Math.Min(inlet,outlet+(100-level)*60/Interval);
                outlet=Math.Min(outlet,inlet+level*60/Interval);
                level=Math.Clamp(level+(inlet-outlet)*Interval/60,0,100);
                Values=[level,inlet,outlet,level>=80 ? 1 : 0,level<=20 ? 1 : 0];
            }
            if(s.Scenario=="frozen-sensor") { frozen ??= Values[0]; Values[0]=frozen.Value; }
            else frozen=null;
            Values=Values.Select(v=>Math.Round(v,1)).ToArray();
            Step++;
            return Values;
        }

        public void Write(ModbusTcpServer server)
        {
            var bits=server.GetCoils(Device.UnitId);
            for(int i=0;i<Device.Metrics.Length;i++)
            {
                var metric=Device.Metrics[i];
                if(metric.IsBit) {
                    int mask=1 << (metric.Address%8), index=metric.Address/8;
                    bits[index]=(byte)(Values[i]>0 ? bits[index]|mask : bits[index]&~mask);
                } else server.GetHoldingRegisters(Device.UnitId).SetBigEndian<short>(metric.Address,checked((short)Math.Round(Values[i]/metric.Scale)));
            }
        }
    }
}
