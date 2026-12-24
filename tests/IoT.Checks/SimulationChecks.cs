using FluentModbus;

static class SimulationChecks
{
    public static void Run()
    {
        void Check(bool value,string message) { if(!value) throw new Exception(message); }
        var pump=new LabFleet.Model(LabFleet.Devices[0]);
        double[] Advance(int count) { for(int i=0;i<count;i++) pump.Advance(); return pump.Values.ToArray(); }
        var normal=Advance(20);
        Check(normal[0] is >40 and <50 && normal[3] is >60 and <64,"Normal envelope");
        pump.Control=pump.Control with { Load=80 };
        var high=Advance(1);
        Check(high[0]>normal[0] && high[0]<57 && high[5]<80,"Gradual response");
        pump.Control=pump.Control with { Scenario="restriction",Severity=80 };
        var fault=Advance(12);
        Check(fault[2]>normal[2] && fault[3]<normal[3],"Restriction paired signals");
        pump.Control=pump.Control with { Scenario="normal" };
        var recovered=Advance(20);
        Check(recovered[3]>fault[3]+20 && recovered[0]<fault[0],"Recovery");
        pump.Control=pump.Control with { Scenario="frozen-sensor" };
        var frozen=Advance(1)[0];
        pump.Control=pump.Control with { Load=10 };
        Check(Advance(10)[0]==frozen,"Frozen sensor");
        pump.Control=pump.Control with { Scenario="normal" };
        Check(Advance(1)[0]!=frozen,"Sensor recovery");
        pump.Control=pump.Control with { Running=false };
        var stopped=Advance(1);
        Check(stopped[3]==0 && stopped[4]==0 && stopped[6]==0,"Stopped equipment");
        Advance(7);
        var other=new LabFleet.Model(LabFleet.Devices[0]) { Control=new(70,true,"restriction",40,3) };
        var sequence=Enumerable.Range(0,10).Select(_=>other.Advance().ToArray()).ToArray();
        other.Reset();
        Check(sequence.SelectMany(x=>x).SequenceEqual(Enumerable.Range(0,10).SelectMany(_=>other.Advance().ToArray())),"Deterministic reset");
        var independent=new LabFleet.Model(LabFleet.Devices[1]);
        var reference=new LabFleet.Model(LabFleet.Devices[1]);
        for(int i=0;i<10;i++) { pump.Advance(); independent.Advance(); reference.Advance(); }
        Check(independent.Values.SequenceEqual(reference.Values),"Independent devices");
        var tank=new LabFleet.Model(LabFleet.Devices[3]) { Control=new(100) };
        for(int i=0;i<100;i++) {
            var previous=i==0 ? 50 : tank.Values[0];
            var v=tank.Advance();
            Check(v[0] is >=0 and <=100 && v[1]>=0 && v[2]>=0,"Tank physical bounds");
            Check(Math.Abs((v[0]-previous)-(v[1]-v[2])*10/60)<0.2,"Tank mass balance");
        }
        Check(tank.Values[3]==1,"High-level alarm");
        tank.Control=new(0);
        for(int i=0;i<100;i++) tank.Advance();
        Check(tank.Values[4]==1,"Low-level alarm");
        var fleet=LabFleet.Devices.Select(d=>new LabFleet.Model(d)).ToArray();
        var station=fleet.Single(m=>m.Device.Id=="Weather-01");
        void Weather(int count,DateTime at) { for(int i=0;i<count;i++) LabFleet.Advance(fleet,at); }
        var winter=new DateTime(2026,1,9,3,0,0,DateTimeKind.Utc);
        var summer=new DateTime(2026,7,20,15,0,0,DateTimeKind.Utc);
        Weather(60,winter); var chilled=fleet[2].Values.ToArray();
        Weather(60,summer); var warmed=fleet[2].Values.ToArray();
        Check(Math.Abs(warmed[0]-chilled[0]-0.6*(LabFleet.Outdoor(summer)-LabFleet.Outdoor(winter)))<0.3 && warmed[3]==chilled[3],"Weather moves temperature but not current");
        station.Control=new(Scenario:"heatwave",Severity:100); Weather(400,summer);
        Check(Math.Abs(station.Values[0]-LabFleet.Outdoor(summer)-15)<0.2 && Math.Abs(fleet[2].Values[0]-warmed[0]-9)<0.3,"Heatwave warms every device");
        foreach(var invalid in new[] {new LabFleet.Settings(double.NaN),new(101),new(50,true,"unknown"),new(50,true,"normal",101),new(50,true,"load-change")})
        {
            bool rejected=false;
            try { invalid.Validate("Pump-01"); } catch(ArgumentException) { rejected=true; }
            Check(rejected,"Input validation");
        }
        using var server=new ModbusTcpServer();
        server.AddUnit(1); pump.Write(server);
        Check(server.GetHoldingRegisters(1).GetBigEndian<short>(3)==0 && (server.GetCoils(1)[0]&1)==0,"Register scaling and stopped flag");
        station.Reset(); station.Control=new(); Weather(1,winter); server.AddUnit(5); station.Write(server);
        Check(station.Values[0]<0 && server.GetHoldingRegisters(5).GetBigEndian<short>(0)==(short)Math.Round(station.Values[0]*10),"Below-zero register encoding");
        Console.WriteLine("PASS: simulation relationships, gradual changes, faults, recovery, determinism, independence, tank bounds, weather, validation and register encoding.");
    }
}
