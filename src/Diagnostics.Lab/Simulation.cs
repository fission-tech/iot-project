namespace Diagnostics.Lab;

// One minute per sample. Arrival can lag acquisition. Null receipt means the gateway never acquired it.
record Sample(int Minute, int? Received, double Load, double Differential, double Flow,
    double Vibration, double Temperature, bool Running, string Quality);
record Episode(int Id, string Asset, DateTimeOffset Start, Sample[] Samples);
record Outcome(int Id, string Mechanism, string Reason, int? Trip);
record Trial(Episode Episode, Outcome Outcome);

static class Simulation
{
    public const int TrainingCount = 64;
    public const int Count = 96;
    public const int ForecastMinute = 44;
    public const int Horizon = 15;
    static readonly string[] Reasons = [
        "Steady demand and clean inlet", "A temporary production demand increase",
        "Inlet screen loading progressively restricts the simulated flow",
        "Increasing bearing friction raises vibration and housing temperature",
        "The flow transmitter offset drifts while the process is stable",
        "The link queues acquired samples and releases them together",
        "A gateway acquisition interruption prevents sampling",
        "A short-lived inlet restriction clears before a trip"
    ];

    public static IEnumerable<Trial> Generate(int seed)
    {
        var rng = new Random(seed);
        var kinds = new[] { "steady", "load step", "filter restriction", "bearing wear",
            "transmitter drift", "link delay", "acquisition gap", "transient restriction" };
        for (int batch = 0; batch < Count / kinds.Length; batch++)
        {
            var order = Enumerable.Range(0, kinds.Length).ToArray();
            rng.Shuffle(order);
            for (int index = 0; index < order.Length; index++)
            {
                int id = batch * kinds.Length + index + 1, kind = order[index];
                int onset = rng.Next(17, 29), peak = rng.Next(47, 58);
                double loadBase = rng.Next(43, 58), severity = 0.85 + rng.NextDouble() * 0.3;
                var samples = new List<Sample>();
                int? trip = null;
                double Noise(double amplitude) => (rng.NextDouble() * 2 - 1) * amplitude;
                for (int m = 0; m < 80; m++)
                {
                    double ramp = Math.Clamp((double)(m - onset) / (peak - onset), 0, 1);
                    double stress = ramp * severity;
                    if (kind == 7) stress *= Math.Clamp((peak - m) / 12.0, 0, 1);
                    double load = loadBase + 2 * Math.Sin(m / 7.0) + Noise(0.8);
                    if (kind == 1 && m >= onset && m < peak) load += 24;
                    double restriction = kind is 2 or 7 ? stress : 0;
                    double wear = kind == 3 ? stress : 0;
                    double dp = 8 + 0.09 * load + 28 * restriction + Noise(0.7);
                    double flow = 34 + 0.56 * load - 24 * restriction - 3 * wear + Noise(0.9);
                    double vibration = 1.3 + 0.012 * load + 5 * wear + Noise(0.15);
                    double temperature = 30 + 0.32 * load + 19 * wear + Noise(0.6);
                    if (kind == 4) flow -= 22 * stress;
                    if (trip == null && ((kind == 2 && dp > 38) || (kind == 3 && vibration > 6.4)))
                        trip = m;
                    bool running = trip == null || m >= trip + 8;
                    if (trip != null && m >= trip + 8)
                    {
                        // Model a simulated repair and restart.
                        dp = 8 + 0.09 * load + Noise(0.5);
                        flow = 34 + 0.56 * load + Noise(0.7);
                        vibration = 1.3 + 0.012 * load + Noise(0.1);
                        temperature = 30 + 0.32 * load + Noise(0.4);
                    }
                    if (!running) { flow = 0; vibration = 0; dp = 0; }
                    int? received = m;
                    if (m >= onset && m < peak && kind == 5) received = peak;
                    if (m >= onset && m < peak && kind == 6) received = null;
                    double R(double x) => Math.Round(x, 2);
                    samples.Add(new(m, received, R(load), R(dp), R(flow), R(vibration), R(temperature), running, "good"));
                }
                string asset = $"SK-{101 + id % 3}";
                var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours((id - 1) * 2);
                yield return new(new(id, asset, start, samples.ToArray()), new(id, kinds[kind], Reasons[kind], trip));
            }
        }
    }
}
