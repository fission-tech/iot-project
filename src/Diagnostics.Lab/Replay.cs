using System.Net;
using FluentModbus;

namespace Diagnostics.Lab;

// Exposes the physical skid signals for one run. Transport incidents belong to the downstream broker.
sealed class Replay(Episode episode, int port, int seconds) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var server = new ModbusTcpServer();
        server.AddUnit(1);
        Set(server,episode.Samples[0]);
        server.Start(new IPEndPoint(IPAddress.Loopback,port));
        foreach (var sample in episode.Samples)
        {
            Set(server,sample);
            await Task.Delay(TimeSpan.FromSeconds(seconds),stoppingToken);
        }
        server.Stop();
    }

    static void Set(ModbusTcpServer server, Sample sample)
    {
        lock (server.Lock)
        {
            var r = server.GetHoldingRegisters(1);
            double[] fields = [sample.Load,sample.Differential,sample.Flow,sample.Vibration,sample.Temperature];
            for (int i=0;i<fields.Length;i++) r.SetBigEndian<short>(i,(short)Math.Round(fields[i]*100));
            r.SetBigEndian<short>(5,(short)(sample.Running ? 1 : 0));
        }
    }
}
