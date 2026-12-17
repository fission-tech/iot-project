namespace Diagnostics.Lab;

record Levels(double Load, double Differential, double Flow, double Vibration, double Temperature)
{
    public static Levels Average(Sample[] rows) => new(rows.Average(x=>x.Load),rows.Average(x=>x.Differential),
        rows.Average(x=>x.Flow),rows.Average(x=>x.Vibration),rows.Average(x=>x.Temperature));
    public Levels Minus(Levels x) => new(Math.Round(Load-x.Load,2),Math.Round(Differential-x.Differential,2),
        Math.Round(Flow-x.Flow,2),Math.Round(Vibration-x.Vibration,2),Math.Round(Temperature-x.Temperature,2));
    public double Distance(Levels x)
    {
        var d = Minus(x);
        return Math.Pow(d.Load/20,2) + Math.Pow(d.Differential/20,2) + Math.Pow(d.Flow/20,2)
            + Math.Pow(d.Vibration/4,2) + Math.Pow(d.Temperature/15,2);
    }
}
record Estimate(string Status, int? Trips = null, int? Neighbors = null, int[]? ReferenceRuns = null)
{
    public string Summary => Trips.HasValue
        ? $"{Trips} of {Neighbors} similar earlier runs had a pump stop in the next 15 minutes (minutes 45–59). Reference runs: {string.Join(", ",ReferenceRuns!)}."
        : Status;
}
sealed class Diagnostics
{
    record Example(int Run, Levels Movement, bool Trip);
    readonly List<Example> training = [];
    public Diagnostics(IEnumerable<Trial> trainingTrials)
    {
        foreach (var trial in trainingTrials)
        {
            var prefix = trial.Episode.Samples.Where(x=>x.Received <= Simulation.ForecastMinute).ToArray();
            var features = Predictors(prefix);
            if (features != null) training.Add(new(trial.Episode.Id, features, InHorizon(trial.Outcome)));
        }
    }

    static bool InHorizon(Outcome o) => o.Trip is > Simulation.ForecastMinute and <= Simulation.ForecastMinute + Simulation.Horizon;
    static Levels? Predictors(Sample[] rows)
    {
        if (rows.Any(x=>!x.Running)) return null;
        var recent = rows.Where(x=>x.Minute > Simulation.ForecastMinute-5 && x.Minute <= Simulation.ForecastMinute).ToArray();
        var baseline = rows.Where(x=>x.Minute < 12).ToArray();
        return recent.Length >= 4 && baseline.Length >= 8 ? Levels.Average(recent).Minus(Levels.Average(baseline)) : null;
    }

    public Estimate Forecast(Episode e, int minute)
    {
        if (minute != Simulation.ForecastMinute) return new("Forecast checkpoint is minute 44. Select that cutoff for a prospective estimate.");
        var x = Predictors(e.Samples);
        if (x == null) return new("Abstained. Recent observations are incomplete or a stop was already recorded.");
        var nearest = training.Where(n=>n.Run < e.Id).OrderBy(n=>n.Movement.Distance(x)).Take(7).ToArray();
        if (nearest.Length < 7) return new("Insufficient earlier training runs.");
        return new("Similar-run frequency of a pump stop in minutes 45–59",nearest.Count(n=>n.Trip),nearest.Length,
            nearest.Select(n=>n.Run).ToArray());
    }

    public object Evaluate(IReadOnlyList<Trial> trials, LabStore store)
    {
        int tp=0,fp=0,tn=0,fn=0,unavailable=0,alreadyStopped=0,missedDuringAbstention=0;
        foreach (var trial in trials.Skip(Simulation.TrainingCount))
        {
            bool actual = InHorizon(trial.Outcome);
            if (trial.Outcome.Trip <= Simulation.ForecastMinute) { alreadyStopped++; continue; }
            var prediction = Forecast(store.Read(trial.Episode.Id,Simulation.ForecastMinute),Simulation.ForecastMinute);
            if (prediction.Trips == null) { unavailable++; if(actual) missedDuringAbstention++; continue; }
            bool alert = prediction.Trips >= 4;
            if (alert && actual) tp++;
            else if (alert) fp++;
            else if (actual) fn++;
            else tn++;
        }
        return new { checkpointMinute=44,horizonMinutes=15,trainingRuns=Simulation.TrainingCount,
            heldOutRuns=trials.Count-Simulation.TrainingCount,trueAlerts=tp,falseAlerts=fp,correctQuiet=tn,
            missedAlerts=fn,abstained=unavailable,missedDuringAbstention,alreadyStopped,
            alwaysQuietMisses=tp+fn+missedDuringAbstention };
    }

    public object Report(Episode e, int minute)
    {
        var rows = e.Samples;
        var baseline = rows.Where(s=>s.Minute < 12).ToArray();
        var tail = rows.TakeLast(5).ToArray();
        var movement = Levels.Average(tail).Minus(Levels.Average(baseline));
        var peak = rows.Where(s=>s.Running).MaxBy(s=>s.Differential)!;
        var vib = rows.Where(s=>s.Running).MaxBy(s=>s.Vibration)!;
        int replayed = rows.Count(x=>x.Received>x.Minute);
        int missing = minute + 1 - rows.Length;
        var findings = new List<string>();
        if (missing > 0) findings.Add($"{missing} expected samples unavailable at cutoff. A gap alone cannot distinguish acquisition loss from delayed delivery.");
        if (replayed > 0) findings.Add($"{replayed} acquired samples arrived late. Compare acquisition and receipt minutes. [GW-10 §2]");
        if (peak.Differential-baseline.Average(x=>x.Differential)>7 && peak.Flow<baseline.Average(x=>x.Flow)-5)
            findings.Add($"Differential pressure rose to {peak.Differential} kPa while flow fell to {peak.Flow} L/min at minute {peak.Minute}. Consistent with an inlet restriction. [FL-20 §2]");
        if (vib.Vibration-baseline.Average(x=>x.Vibration)>1 && vib.Temperature>baseline.Average(x=>x.Temperature)+4)
            findings.Add($"Vibration reached {vib.Vibration} mm/s with housing temperature {vib.Temperature} °C at minute {vib.Minute}. Bearing friction is plausible. [PU-40 §3]");
        if (rows.Max(s=>s.Load)-baseline.Average(s=>s.Load)>15)
            findings.Add("A demand step can raise both flow and housing temperature. Compare demand before attributing heat to wear. [PU-40 §2]");
        var low = rows.Where(s=>s.Running).MinBy(s=>s.Flow)!;
        if (baseline.Average(s=>s.Flow)-low.Flow>7 && Math.Abs(low.Differential-baseline.Average(s=>s.Differential))<3)
            findings.Add($"Indicated flow fell to {low.Flow} L/min at minute {low.Minute} with little pressure change. Check transmitter drift against an independent flow reference. [FT-12 §2]");
        if (findings.Count == 0) findings.Add("Available observations show no documented fault signature.");
        var stops = rows.Where(s=>!s.Running).Select(s=>s.Minute).ToArray();
        return new { run=e.Id, e.Asset, startUtc=e.Start, asOfMinute=minute, availableSamples=rows.Length,
            expectedSamples=minute+1, lateSamples=replayed, stopMinutes=stops,
            units="load %, differential kPa, flow L/min, vibration mm/s RMS, housing temperature °C",
            baselineMinutes=$"0–{baseline[^1].Minute}", comparisonMinutes=tail.Select(s=>s.Minute), baseline=Levels.Average(baseline),
            changeFromBaseline=movement, latest=tail[^1],
            matchedDemandFlowResidualLitresPerMinute=tail[^1].Running
                ? Math.Round(tail[^1].Flow-(34+0.56*tail[^1].Load),2) : (double?)null,
            findings, forecast=Forecast(e,minute) };
    }
}
