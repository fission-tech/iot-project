using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Diagnostics.Lab;

// Format verified tool schemas, not user-question patterns. The model chooses tools and arguments.
static class ToolAnswer
{
    public static readonly JsonSerializerOptions Json=new() {Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};

    // Two decimals, or three significant digits below one.
    public static string Number(double value)=>value==0 ? "0" : Math.Abs(value)<1 ? value.ToString("G3",CultureInfo.InvariantCulture) :
        Math.Round(value,2).ToString("0.##",CultureInfo.InvariantCulture);

    public static string Sources(IEnumerable<ToolEvidence> evidence,string[] refs)=>string.Join('\n',evidence.Where(e=>e.Name=="search_documents" && !e.Error)
        .SelectMany(e=>JsonNode.Parse(e.Result)!["results"]!.AsArray()).Where(p=>refs.Contains(p!["ref"]!.ToString())).Select(p=>"- "+Source(p!)));
    static string Source(JsonNode p)=>$"[{p["ref"]}] {p["title"]??p["document"]} ({p["document"]}{(p["revision"] is { } r ? ", revision "+r : "")}), section {p["section"]}, page {p["page"]}";

    // Key figures of a comparison, printed above the model's text so that a swapped period or direction is visible.
    public static string Facts(ToolEvidence[] evidence)
    {
        static string N(JsonNode? value)=>value is null ? "unavailable" : Number(value.GetValue<double>());
        static string Signed(JsonNode? value)=>value is null ? "unavailable" : (value.GetValue<double>()>0 ? "+" : "")+Number(value.GetValue<double>());
        static string Period(JsonNode p)
        {
            static DateTimeOffset T(JsonNode? t)=>DateTimeOffset.Parse(t!.ToString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal).ToUniversalTime();
            var (from,to)=(T(p["fromUtc"]),T(p["toUtc"]));
            var format=to-from<TimeSpan.FromDays(2) ? "d MMM yyyy HH:mm" : "d MMM yyyy";
            return $"{from.ToString(format,CultureInfo.InvariantCulture)} to {to.AddSeconds(-1).ToString(format,CultureInfo.InvariantCulture)} UTC, {p["source"] ?? p["origin"]}";
        }
        var blocks=new List<string>();
        foreach(var e in evidence.Where(e=>!e.Error))
        {
            var data=JsonNode.Parse(e.Result)!;
            if(e.Name=="compare_periods")
            {
                var unit=data["unit"];
                static string Points(JsonNode? u)=>u?.ToString() is "%" ? "percentage points" : $"{u}";
                blocks.Add($"{data["device"]} {data["metric"]}\n- First period ({Period(data["first"]!)}): average {N(data["first"]!["average"])} {unit}, {N(data["first"]!["coveragePercent"])}% coverage\n"+
                    $"- Second period ({Period(data["second"]!)}): average {N(data["second"]!["average"])} {unit}, {N(data["second"]!["coveragePercent"])}% coverage\n- Change: {Signed(data["difference"])} {Points(unit)}"+
                    (data["sameLoad"] is { } same ? $". At the same load: {Signed(same["difference"])} {Points(unit)}" : "")+
                    (data["influence"] is { } i ? $"\n- {i["device"]} {i["metric"]}: {Signed(i["difference"])} {Points(i["unit"])}. Estimated effect {Signed(i["effect"]!["expectedChangeFromInfluence"])} {Points(data["unit"])}"+
                        (data["loadDifference"] is null ? "" : $"\n- Load: {Signed(data["loadDifference"])} percentage points. Estimated effect {Signed(i["effect"]!["expectedChangeFromLoad"])} {Points(data["unit"])}") : ""));
            }
            else if(e.Name=="compare_devices")
                blocks.Add(Period(data["window"]!)+"\n"+string.Join('\n',data["results"]!.AsArray().Select(r=>$"- {r!["device"]} {r["metric"]}: average {N(r["average"])} {r["unit"]}"+
                    (r["coveragePercent"] is { } covered ? $", {N(covered)}% coverage" : ""))));
        }
        return blocks.Count==0 ? "" : "Measured:\n"+string.Join("\n\n",blocks.Distinct())+"\n\n";
    }

    public static string Render(ToolEvidence[] evidence)
    {
        var answers=new List<string>();
        foreach(var e in evidence.Where(e=>!e.Error).GroupBy(e=>e.Name+e.Arguments.GetRawText()).Select(g=>g.Last()))
        {
            var data=JsonNode.Parse(e.Result)!;
            string N(JsonNode? value)=>value is null ? "unavailable" :
                value is JsonValue v&&v.TryGetValue<double>(out var number) ? Number(number) : value.ToString();
            string Window(JsonNode d)=>$"{d["window"]!["fromUtc"]} to {d["window"]!["toUtc"]} (UTC); source {d["window"]!["origin"]}.";
            string Summary(JsonNode d)=>$"{d["device"]} · {d["metric"]}\nAverage: {N(d["average"])} {d["unit"]}; min {N(d["minimum"])}; max {N(d["maximum"])}.\n"+
                $"First {N(d["first"])}; last {N(d["last"])}; observed change {N(d["change"])} {d["unit"]}.\n"+
                $"Valid samples: {d["validSamples"]}/{d["samples"]}; invalid samples {d["invalidSamples"]}; coverage {d["coveragePercent"]}%; estimated missing slots {d["estimatedMissingSlots"]}.\n"+
                $"First/last valid observation (UTC): {d["firstTime"]?.ToString()??"unavailable"} / {d["lastTime"]?.ToString()??"unavailable"}.";
            switch(e.Name)
            {
                case "list_devices":
                    answers.Add($"{data["registeredCount"]} registered devices.\n"+string.Join("\n",data["devices"]!.AsArray().Select(d=>
                        $"- {d!["id"]} ({d["equipmentType"]??JsonValue.Create("unclassified")}); enabled {d["enabled"]}; poll interval {d["pollIntervalSeconds"]} seconds: "+
                        string.Join(", ",d["metrics"]!.AsArray().Select(m=>$"{m!["name"]} ({m["unit"]})"))))+
                        (data["truncated"]?.GetValue<bool>()==true?"\nInventory result truncated.":""));
                    break;
                case "get_device_status":
                    answers.Add($"{data["registeredCount"]} registered devices; {data["reportingCount"]} reporting recent telemetry. As of {data["observedUtc"]} (UTC).\n"+
                        string.Join("\n",data["devices"]!.AsArray().Select(d=>$"- {d!["device"]}: {d["reportingState"]}"+
                            (d["partial"]?.GetValue<bool>()==true?" (some metrics missing or stale)":"")+$"; {d["runningState"]}. Polling: {d["pollingState"]}; enabled: {d["enabled"]}.")));
                    break;
                case "get_latest_readings":
                    answers.Add("Latest observed MQTT readings:\n"+string.Join("\n",data["readings"]!.AsArray().Select(r=>
                        $"- {r!["device"]} · {r["metric"]}: {N(r["value"])} {r["unit"]}; time {r["time"]??JsonValue.Create("unavailable")}; quality {r["quality"]}"+
                        (r["stale"]?.GetValue<bool>()==true?"; stale":"; recent")+$"; enabled {r["enabled"]}")));
                    break;
                case "get_metric_summary":
                    answers.Add(Summary(data)+"\n"+Window(data)+"\n"+data["coverageNote"]);
                    break;
                case "compare_devices":
                    answers.Add(string.Join("\n\n",data["results"]!.AsArray().Select(r=>Summary(r!)))+"\n"+Window(data)+
                        "\nHighest average: "+(data["highestAverageDevices"]!.AsArray().Count==0?"unavailable":
                        string.Join(", ",data["highestAverageDevices"]!.AsArray().Select(d=>d!.ToString())))+"\n"+data["note"]);
                    break;
                case "compare_periods":
                    string Period(string name,JsonNode p)=>$"{name}: {p["fromUtc"]} to {p["toUtc"]} (UTC), {p["source"]}. Average {N(p["average"])} {data["unit"]}; min {N(p["minimum"])}; max {N(p["maximum"])}; "+
                        $"{p["validSamples"]} valid samples; coverage {N(p["coveragePercent"])}%"+(p["loadAverage"] is { } load ? $"; average load {N(load)}%" : "")+".";
                    answers.Add($"{data["device"]} · {data["metric"]}\n{Period("First period",data["first"]!)}\n{Period("Second period",data["second"]!)}\n"+
                        $"Change from first to second: {N(data["difference"])} {data["unit"]}."+
                        (data["sameLoad"] is { } same ? $"\nAt the same load ({same["loadFrom"]} to {same["loadTo"]}%): {N(same["firstAverage"])} and {N(same["secondAverage"])} {data["unit"]}; change {N(same["difference"])}." : "")+
                        (data["influence"] is { } i ? $"\n{i["device"]} · {i["metric"]}: {N(i["firstAverage"])} and {N(i["secondAverage"])} {i["unit"]}; change {N(i["difference"])}.\n"+
                            $"Expected change from this influence: {N(i["effect"]!["expectedChangeFromInfluence"])} {data["unit"]}; from load: {N(i["effect"]!["expectedChangeFromLoad"])}; not explained: {N(i["effect"]!["remainingChange"])}." : "")+
                        "\n"+string.Join(" ",data["notes"]!.AsArray().Select(n=>n!.ToString())));
                    break;
                case "get_trend":
                    answers.Add($"{data["device"]} · {data["metric"]} ({data["unit"]}), average per {data["bucket"]}\n{Window(data)}\n"+
                        string.Join("\n",data["points"]!.AsArray().Select(p=>$"{p!["start"]}: {N(p["average"])}"))+
                        $"\nSlope {N(data["slopePerDay"])} {data["unit"]} per day; rSquared {N(data["rSquared"])}; empty buckets {data["emptyBuckets"]}.\n{data["note"]}");
                    break;
                case "correlate_metrics":
                    answers.Add($"{data["device"]} · {data["metric"]} with {data["influenceDevice"]} · {data["influenceMetric"]}\n{Window(data)}\n"+
                        $"Correlation {N(data["correlation"])}; slope {N(data["slope"])}; aligned samples {data["alignedSamples"]}."+
                        (data["withLoadConstant"] is { } constant ? $"\nWith load held constant: correlation {N(constant["correlation"])}; slope {N(constant["slope"])}." : "")+"\n"+data["note"]);
                    break;
                case "search_incidents":
                    answers.Add($"{data["matchingIncidents"]} matching incidents.\n"+string.Join("\n",data["incidents"]!.AsArray().Select(x=>
                        $"- {x!["device"]} · {x["pattern"]} ({x["source"]}); {x["startedUtc"]} to {x["recoveredUtc"]?.ToString()??"now"} (UTC). {x["report"]} Review: {x["decision"]}. {x["reviewNote"]}")));
                    break;
                case "search_documents":
                    answers.Add(data["results"]!.AsArray().Count==0 ? "No matching document passages. "+data["note"] :
                        string.Join("\n\n",data["results"]!.AsArray().Select(p=>Source(p!)+"\n"+p!["text"])));
                    break;
                case "get_metric_history":
                    answers.Add($"{data["device"]} · {data["metric"]} ({data["unit"]})\n"+Window(data)+"\n"+
                        (data["observations"]!.AsArray().Count==0?"No observations in this window.":
                        string.Join("\n",data["observations"]!.AsArray().Select(r=>$"{r!["time"]}: {N(r["value"])}; quality {r["quality"]}; received {r["receivedAt"]?.ToString()??"unavailable"} (UTC)")))+
                        (data["truncated"]?.GetValue<bool>()==true?"\nHistory is truncated; narrow the window for more detail.":""));
                    break;
            }
        }
        foreach(var error in evidence.Where(e=>e.Error))answers.Add($"{error.Name}: {JsonNode.Parse(error.Result)?["error"]??JsonValue.Create("No verified result.")}");
        return string.Join("\n\n",answers);
    }
}
