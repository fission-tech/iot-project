using System.Globalization;
using System.Text.Json.Nodes;

namespace Diagnostics.Lab;

// Format verified tool schemas, not user-question patterns. The model chooses tools and arguments.
static class ToolAnswer
{
    public static string Render(ToolEvidence[] evidence)
    {
        var answers=new List<string>();
        foreach(var e in evidence.Where(e=>!e.Error).GroupBy(e=>e.Name+e.Arguments.GetRawText()).Select(g=>g.Last()))
        {
            var data=JsonNode.Parse(e.Result)!;
            string N(JsonNode? value)=>value is null ? "unavailable" :
                value is JsonValue v&&v.TryGetValue<double>(out var number) ? number.ToString("G",CultureInfo.InvariantCulture) : value.ToString();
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
