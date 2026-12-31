using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Diagnostics.Lab;

// Puts verified tool results into everyday words. It follows the tool schemas, not the wording of questions.
static partial class ToolAnswer
{
    public static readonly JsonSerializerOptions Json=new() {Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};

    // Two decimals, or three significant digits below one.
    public static string Number(double value)=>value==0 ? "0" : Math.Abs(value)<1 ? value.ToString("G3",CultureInfo.InvariantCulture) :
        Math.Round(value,2).ToString("0.##",CultureInfo.InvariantCulture);
    // Shorter, for sentences.
    static string Short(double value)=>Math.Abs(value)>=10 ? Math.Round(value,1).ToString("0.#",CultureInfo.InvariantCulture) : Number(Math.Round(value,2));
    static double? Value(JsonNode? node)=>node is JsonValue v && v.TryGetValue<double>(out var number) ? number : null;
    // The average of an on/off value is the share of the time it was on.
    static string With(double value,JsonNode? unit)=>unit?.ToString()=="boolean" ? $"on {Short(value*100)}% of the time" : Short(value)+(unit?.ToString() switch {null or ""=>"","%"=>"%",var u=>" "+u});
    static string With(JsonNode? value,JsonNode? unit)=>Value(value) is { } number ? With(number,unit) : "no value";
    static string Change(double value,JsonNode? unit)=>unit?.ToString()=="boolean" ? Short(Math.Abs(value)*100)+" points" : unit?.ToString()=="%" ? Short(Math.Abs(value))+" points" : With(Math.Abs(value),unit);

    // "OutdoorTemperature" becomes "outdoor temperature". "RPM" stays.
    static string Words(JsonNode? metric)=>metric?.ToString()=="Running" ? "running state" : Regex.Replace($"{metric}",@"(?<=\p{Ll})(?=\p{Lu})"," ") is var text && text.Any(char.IsLower) ? text.ToLowerInvariant() : text;
    static string Subject(JsonNode? device,JsonNode? metric)=>Words(metric).StartsWith("outdoor",StringComparison.Ordinal) ? "the "+Words(metric) : $"{device}'s {Words(metric)}";
    static string Capital(string text)=>text.Length==0 ? text : char.ToUpperInvariant(text[0])+text[1..];
    static string List(IEnumerable<string> items)=>items.ToArray() switch {[]=>"none",[var one]=>one,[..var most,var last]=>string.Join(", ",most)+" and "+last};
    static string Plural(int count,string noun)=>$"{count.ToString("N0",CultureInfo.InvariantCulture)} {noun}{(count==1 ? "" : "s")}";
    public static JsonNode[] Items(JsonNode data,string name)=>(data[name] as JsonArray ?? []).OfType<JsonNode>().ToArray();

    public static DateTime? Time(JsonNode? node)=>node is not null && DateTimeOffset.TryParse(node.ToString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var t) ? t.UtcDateTime : null;
    // A time that a query wrote as text has no offset and is the user's own time.
    public static DateTime? Local(JsonNode? node)=>node is null ? null : Regex.IsMatch($"{node}",@"(?:Z|[+-]\d\d:?\d\d)$") && $"{node}".Length>10 ? Time(node)?.ToLocalTime() :
        DateTime.TryParse($"{node}",CultureInfo.InvariantCulture,DateTimeStyles.None,out var t) ? t : null;
    static string Day(DateTime t)=>t.ToString("d MMMM yyyy",CultureInfo.InvariantCulture);
    static string Clock(DateTime utc)=>utc.ToLocalTime().ToString("h:mm tt",CultureInfo.InvariantCulture);
    static string Moment(JsonNode? node)=>Time(node) is { } t ? $"{Clock(t)} on {Day(t.ToLocalTime())}" : "an unknown time";

    // "in the last hour", "in January 2026", "from 1 to 22 December 2026" or a clock time. Pass now only while answering, because the text is read later too.
    public static string Period(JsonNode? window,DateTime? now=null)
    {
        if(Time(window?["fromUtc"]) is not { } from || Time(window?["toUtc"]) is not { } to) return "in that period";
        // Models also write 23:59:59 for the end of a day.
        if(to.Second==59) to=to.AddSeconds(1);
        var length=to-from;
        if(now is { } n && Math.Abs((n-to).TotalMinutes)<5 && length.TotalDays<=31)
        {
            var (count,unit)=length.TotalMinutes<59.5 ? (length.TotalMinutes,"minute") : length.TotalHours<47.5 ? (length.TotalHours,"hour") : (length.TotalDays,"day");
            if(Math.Abs(count-Math.Round(count))<0.02) return Math.Round(count)==1 ? $"in the last {unit}" : $"in the last {Math.Round(count):0} {unit}s";
        }
        if(now is { } today && Math.Abs((today-to).TotalDays)<1 && length.TotalDays is >=364 and <=367) return "over the last year";
        // Whole days may be counted in UTC or in the user's time.
        bool utc=from.TimeOfDay==TimeSpan.Zero;
        var (first,end)=utc ? (from,to) : (from.ToLocalTime(),to.ToLocalTime());
        if(length.TotalDays<2 && !(first.TimeOfDay==TimeSpan.Zero && end.TimeOfDay==TimeSpan.Zero))
        {
            var (start,stop)=(from.ToLocalTime(),to.ToLocalTime());
            return start.Date==stop.Date ? $"between {Clock(from)} and {Clock(to)} on {Day(start)}" : $"between {Clock(from)} on {Day(start)} and {Clock(to)} on {Day(stop)}";
        }
        var last=end.AddSeconds(-1);
        if(first.Date==last.Date) return "on "+Day(first);
        if(first.Day==1 && end.Day==1 && end.TimeOfDay==TimeSpan.Zero && first.AddMonths(1)==end) return "in "+first.ToString("MMMM yyyy",CultureInfo.InvariantCulture);
        return $"from {(first.Year!=last.Year ? Day(first) : first.Month!=last.Month ? first.ToString("d MMMM",CultureInfo.InvariantCulture) : first.Day)} to {Day(last)}";
    }
    static string Source(JsonNode? source)=>source?.ToString() is { } s && (s.Contains("history") || s.Contains("seed")) ? "generated practice data" : "live readings";
    static bool Gaps(JsonNode? result)=>Value(result?["coveragePercent"]) is <90;
    // One sentence about missing readings. "Some" must not hide that nearly all are missing.
    static string Missing(IEnumerable<(JsonNode? Row,string Where)> rows)
    {
        var parts=rows.Where(r=>Gaps(r.Row)).GroupBy(r=>Value(r.Row!["coveragePercent"])<50 ? "most" : "some").OrderBy(g=>g.Key)
            .Select(g=>$"{g.Key} readings are missing{(g.First().Where=="" ? "" : " "+List(g.Select(r=>r.Where).Distinct()))}").ToArray();
        return parts.Length==0 ? "" : $" {Capital(string.Join(" and ",parts))}, so this is less certain.";
    }

    // Everything here is simulated, but the made-up past must not pass for live readings. The host says so below every answer.
    public static string Practice(ToolEvidence[] evidence,DateTime now)
    {
        var used=evidence.Where(e=>!e.Error).Select(e=>(e.Name,Data:JsonNode.Parse(e.Result)!)).ToArray();
        // A lookup without readings shows nothing, so it is neither practice data nor live.
        var periods=used.SelectMany(e=>e.Name=="compare_periods" ? new[] {e.Data["first"]!,e.Data["second"]!}.Where(p=>Value(p["average"]) is not null).Select(p=>(Window:p,From:p["source"])) :
            e.Data["window"] is JsonObject w && e.Name!="search_incidents" && (e.Name=="calculate" || !Empty(e.Name,e.Data)) ? [(Window:(JsonNode)w,From:e.Data["source"] ?? w["origin"])] : []).ToArray();
        var made=periods.Where(p=>Source(p.From)!="live readings").ToArray();
        var generated=made.Select(p=>Period(p.Window,now)).Distinct().ToArray();
        var alive=periods.Except(made).Select(p=>(From:Time(p.Window["fromUtc"]),To:Time(p.Window["toUtc"]))).ToList();
        if(used.Any(e=>e.Name is "get_latest_readings" or "get_device_status")) alive.Add((now.AddMinutes(-10),now));
        bool live=alive.Count>0;
        // The same period can hold both, such as a generated month and the current reading.
        bool both=made.Any(p=>alive.Any(a=>a.From<Time(p.Window["toUtc"]) && a.To>Time(p.Window["fromUtc"])));
        var incidents=used.Where(e=>e.Name=="search_incidents").SelectMany(e=>Items(e.Data,"incidents")).DistinctBy(i=>$"{i["id"]} {i["startedUtc"]}").ToArray();
        // Reports of the same made-up year, found by a review.
        bool reports=used.Any(e=>e.Name=="review_period" && Items(e.Data,"incidents").Any(i=>$"{i["source"]}".Contains("fictional")));
        var fictional=incidents.Where(i=>$"{i["source"]}".Contains("fictional")).ToArray();
        var lines=new List<string>();
        if(generated.Length>0) lines.Add(both ? $"Some of the readings {List(generated)} are made-up practice data. The newest ones are live." :
            $"The readings {(reports ? "and incident reports " : "")}{(live ? List(generated)+" " : "used here ")}are made-up practice data, not live readings.");
        if(fictional.Length>0) lines.Add(fictional.Length==incidents.Length ? (fictional.Length==1 ? "This incident is a made-up example." : "These incidents are made-up examples.") :
            $"The {(fictional.Length==1 ? "incident" : "incidents")} of {List(fictional.Select(i=>Time(i["startedUtc"]) is { } t ? Day(t.ToLocalTime()) : "an unknown date"))} {(fictional.Length==1 ? "is a made-up example" : "are made-up examples")}.");
        return string.Join(' ',lines);
    }

    static string Document(JsonNode p)=>$"{p["title"] ?? p["document"]}, section {p["section"]}, page {p["page"]}";
    public static string Sources(IEnumerable<ToolEvidence> evidence,string[] refs)
    {
        var sources=evidence.Where(e=>e.Name=="search_documents" && !e.Error).SelectMany(e=>Items(JsonNode.Parse(e.Result)!,"results"))
            .Where(p=>refs.Contains(p["ref"]?.ToString())).Select(Document).Distinct().ToArray();
        return sources.Length==1 ? "Source: "+sources[0] : "Sources:\n"+string.Join('\n',sources.Select(s=>"- "+s));
    }

    static bool Empty(string name,JsonNode data)=>name switch
    {
        "get_metric_summary"=>Value(data["average"]) is null,
        "compare_devices"=>Items(data,"results").All(r=>Value(r["average"]) is null),
        "compare_periods"=>Value(data["first"]?["average"]) is null && Value(data["second"]?["average"]) is null,
        "get_metric_history"=>Items(data,"observations").Length==0,
        "calculate"=>data["note"] is not null,
        "get_trend"=>Items(data,"points").All(p=>Value(p["average"]) is null),
        "correlate_metrics"=>Value(data["alignedSamples"]) is null or 0,
        _=>false
    };
    // Results to show. A lookup that found nothing is left out when the same question had readings in the other source.
    static ToolEvidence[] Useful(ToolEvidence[] evidence,DateTime now)
    {
        var found=Unique(evidence).Select(e=>(Item:e,Data:JsonNode.Parse(e.Result)!)).Select(e=>(e.Item,Empty:Empty(e.Item.Name,e.Data),
            Key:string.Join('|',[e.Item.Name,$"{e.Data["device"]}",$"{e.Data["metric"]}",Period(e.Data["window"],now),$"{e.Data["influenceDevice"]} {e.Data["influenceMetric"]}",e.Item.Name=="calculate" ? $"{JsonNode.Parse(e.Item.Arguments.GetRawText())?["sql"]} {Covered(e.Data)}" : "",..e.Item.Name=="compare_periods" ? new[] {Period(e.Data["first"],now),Period(e.Data["second"],now)} : [],..Items(e.Data,"results").Select(r=>$"{r["device"]}"),..Items(e.Data,"reviewed").Select(r=>$"{r}")]))).ToArray();
        return found.Where(e=>!e.Empty || !found.Any(o=>!o.Empty && o.Key==e.Key)).Select(e=>e.Item).ToArray();
    }
    public static string[] Leads(ToolEvidence[] evidence,DateTime now)=>Useful(evidence,now).Select(e=>Lead(e,now)).OfType<string>().Distinct().ToArray();
    // Whether a text uses a figure from this result, for answers that build on an earlier one.
    public static bool Quoted(string text,ToolEvidence e)
    {
        static double Parse(Match m)=>double.Parse(m.Value,CultureInfo.InvariantCulture);
        var known=Regex.Matches(e.Result,@"(?<![\w.])\d+(?:\.\d+)?").Select(Parse).ToArray();
        return Regex.Matches(text,@"(?<![\w.])\d+(?:\.\d+|(?=\s?(?:°|%|bar|mm|L/|rpm|A\b)))").Any(m=>known.Any(k=>Math.Abs(k-Parse(m))<=(m.Value.Contains('.') ? 0.06 : 0.5)));
    }

    // The outcome of a comparison in one or two sentences. The model can swap periods or devices, so the host writes this part itself.
    public static string? Lead(ToolEvidence e,DateTime now)
    {
        if(e.Error || e.Name is not ("compare_devices" or "compare_periods")) return null;
        var data=JsonNode.Parse(e.Result)!;
        return e.Name=="compare_devices" ? Devices(data,now) : Periods(data,now);
    }
    // Models start by repeating the outcome that is already above their text. Leaves out those first sentences, but only if they add no word or figure.
    public static string WithoutRepeats(string text,string[] leads)
    {
        if(leads.Length==0) return text;
        static double[] Figures(string s)=>Regex.Matches(s,@"(?<![\w.]|\p{L}-)(?!(?:19|20)\d\d\b(?!\.\d))\d[\d,]*(?:\.\d+)?").Select(m=>double.Parse(m.Value.Replace(",",""),CultureInfo.InvariantCulture)).ToArray();
        static IEnumerable<string> Terms(string s)=>Regex.Matches(s.Replace('’','\'').ToLowerInvariant(),@"\p{L}+(?:['-]\p{L}+)*(?:-\d+)?(?:'s)?").Select(m=>Regex.Replace(m.Value,"'s$",""));
        var known=Figures(string.Join(' ',leads));
        var said=Terms(string.Join(' ',leads)).Concat(Repeating).ToHashSet();
        bool Nothing(string sentence)=>Terms(sentence).All(said.Contains) && Figures(sentence).All(f=>known.Any(k=>Math.Abs(k-f)<0.06));
        while(Regex.Match(text,@"^\s*[^\n]*?[.!?](?=\s|$)") is {Success:true} first)
        {
            bool copied=leads.Any(l=>l.Contains(first.Value.Trim().Replace('’','\'')));
            bool compared=Figures(first.Value).Length>1 || Regex.Matches(first.Value,@"\p{L}+-\d+").Select(m=>m.Value).Distinct().Count()>1;
            if(!copied && !(compared && Nothing(first.Value))) break;
            text=text[first.Length..];
        }
        if(leads.Any(l=>l.Contains("readings are missing"))) text=Regex.Replace(text,@"(?<=^|[.!?]\s+|\n)Some readings are missing[^.\n]*\.(?=\s|$)\s*",m=>Nothing(m.Value) ? "" : m.Value);
        return text.Trim();
    }
    static readonly string[] Repeating=["a","about","an","and","approximately","around","at","average","averaged","be","by","c","careful","certain","compared","cooler","degrees","difference","for","had","higher","hotter","in","is","it","its","less","lower","of","on","only","overall","roughly","so","than","that","the","this","to","versus","vs","warmer","was","week","were","while","whereas","with"];
    static string Devices(JsonNode data,DateTime now)
    {
        var rows=Items(data,"results");
        var when=Period(data["window"],now);
        var missing=rows.Where(r=>Value(r["average"]) is null).Select(r=>$"{r["device"]}").ToArray();
        var ranked=rows.Where(r=>Value(r["average"]) is not null).OrderByDescending(r=>Value(r["average"])).ToArray();
        var metric=Words(rows.FirstOrDefault()?["metric"] ?? data["metric"]);
        var text="";
        if(ranked.Length>0 && ranked[0]["unit"]?.ToString()=="boolean")
            text=$"{Capital(when)}, {List(ranked.Select(r=>$"{r["device"]} {(metric=="running state" ? "was running" : $"had its {metric} on")} {Short(Value(r["average"])!.Value*100)}% of the time"))}.";
        else if(ranked.Length==1) text=$"{ranked[0]["device"]}'s average {metric} was {With(ranked[0]["average"],ranked[0]["unit"])} {when}.";
        else if(ranked.Length>1)
        {
            var shown=ranked.Select(r=>With(r["average"],r["unit"])).ToArray();
            text=shown.Distinct().Count()==1 ? $"{List(ranked.Select(r=>$"{r["device"]}"))} had about the same average {metric} {when}: {shown[0]}." :
                shown[0]==shown[1] ? $"The average {metric} {when} was {List(ranked.Select((r,i)=>$"{shown[i]} for {r["device"]}"))}." :
                $"{ranked[0]["device"]} had the {(ranked.Length==2 ? "higher" : "highest")} average {metric} {when}: {shown[0]}, compared with {List(ranked.Skip(1).Select((r,i)=>$"{shown[i+1]} for {r["device"]}"))}.";
        }
        if(missing.Length>0) text+=$" There are no {metric} readings for {List(missing)} {when}.";
        var partial=ranked.Where(Gaps).GroupBy(r=>Value(r["coveragePercent"])<50).Select(g=>(Row:(JsonNode?)g.First(),Where:"for "+List(g.Select(r=>$"{r["device"]}"))));
        return (text+Missing(partial)).Trim();
    }
    static string Periods(JsonNode data,DateTime now)
    {
        var (first,second)=(data["first"]!,data["second"]!);
        bool large=Math.Max(Math.Abs(Value(first["average"]) ?? 0),Math.Abs(Value(second["average"]) ?? 0))>=10;
        var (before,after)=(Period(first,now),Period(second,now));
        var subject=Subject(data["device"],data["metric"]);
        if(Value(first["average"]) is not { } a || Value(second["average"]) is not { } b)
        {
            var known=Value(first["average"]) is not null ? (Row:first,When:before,Other:after) : (Row:second,When:after,Other:before);
            if(Value(known.Row["average"]) is null) return $"There are no readings of {subject} {string.Join(" or ",new[] {before,after}.Distinct())}.";
            // One period can also be asked from two sources, of which only one has readings.
            return $"{Capital(subject)} averaged {With(known.Row["average"],data["unit"])} {known.When}."+Missing([(known.Row,"")])+(before==after ? "" : $" There are no readings {known.Other}, so I cannot compare the two periods.");
        }
        if(before==after) return $"{Capital(subject)} averaged {With(b,data["unit"])} in the {Source(second["source"])} and {With(a,data["unit"])} in the {Source(first["source"])} {after}.";
        if(data["unit"]?.ToString()=="boolean")
            return $"{($"{data["metric"]}"=="Running" ? $"{data["device"]} was running" : $"{Capital(subject)} was on")} {Short(b*100)}% of the time {after}, compared with {Short(a*100)}% {before}."+Missing([(first,before),(second,after)]);
        var difference=b-a;
        // Rounded like the averages. It can differ by one in the last place from the rounded averages, so the sentence says "about".
        double Rounded(double by)=>Math.Round(by,large ? 1 : 2);
        string Apart(double by)=>"about "+Change(Rounded(by),data["unit"]);
        // Two nearly equal averages must not be called higher or lower.
        bool same=With(a,data["unit"])==With(b,data["unit"]) || Rounded(difference)==0;
        var text=same ? $"{Capital(subject)} was about the same on average {after} as {before}: {With(b,data["unit"])}." :
            $"{Capital(subject)} was {Apart(difference)} {(difference>0 ? "higher" : "lower")} on average {after} than {before}: {With(b,data["unit"])} compared with {With(a,data["unit"])}.";
        // A different workload can hide or reverse a change.
        if(Value(data["sameLoad"]?["difference"]) is { } load && Rounded(load)!=0 && (same || Math.Sign(load)!=Math.Sign(difference)))
            text+=$" At the same workload it was {Apart(load)} {(load>0 ? "higher" : "lower")}.";
        return text+Missing([(first,before),(second,after)]);
    }

    // The main result of each lookup in one plain sentence, for when the model gives no usable answer.
    public static string Plain(ToolEvidence[] evidence,DateTime now)=>string.Join("\n\n",Useful(evidence,now).OrderBy(e=>e.Name=="search_documents").Select(e=>Lead(e,now) ?? Result(e.Name,JsonNode.Parse(e.Result)!,now)).Append(Practice(evidence,now)).Where(t=>t.Length>0).Distinct());
    static IEnumerable<ToolEvidence> Unique(ToolEvidence[] evidence)=>evidence.Where(e=>!e.Error).GroupBy(e=>e.Name+e.Arguments.GetRawText()).Select(g=>g.Last());

    static string Result(string name,JsonNode data,DateTime? now)
    {
        var subject=Subject(data["device"],data["metric"]);
        string When()=>Period(data["window"],now);
        switch(name)
        {
            case "list_devices":
                var devices=Items(data,"devices");
                return $"There are {Plural(devices.Length,"device")}"+(data["truncated"]?.GetValue<bool>()==true ? $" in this list, out of {data["registeredCount"]}" : "")+":\n"+
                    string.Join('\n',devices.Select(d=>$"- {d["id"]} measures {List(Items(d,"metrics").Select(m=>Words(m["name"])))}"));
            case "get_device_status":
                var states=Items(data,"devices");
                string[] Named(string field,string state)=>states.Where(d=>d[field]?.ToString()==state).Select(d=>$"{d["device"]}").ToArray();
                var reporting=Named("reportingState","reporting");
                var silent=states.Select(d=>$"{d["device"]}").Except(reporting).ToArray();
                var (running,stopped,unknown)=(Named("runningState","equipment running"),Named("runningState","equipment stopped"),Named("runningState","running state unknown"));
                return (silent.Length==0 ? $"All {states.Length} devices are sending readings." : $"{reporting.Length} of {states.Length} devices are sending readings. {List(silent)} {(silent.Length==1 ? "is" : "are")} not.")+
                    (running.Length>0 ? $" Running: {List(running)}." : "")+(stopped.Length>0 ? $" Stopped: {List(stopped)}." : "")+
                    (unknown.Length>0 ? $" I cannot tell whether {List(unknown)} {(unknown.Length==1 ? "is" : "are")} running." : "");
            case "get_latest_readings":
                var readings=Items(data,"readings");
                static bool Switch(JsonNode? metric)=>$"{metric}"=="Running" || $"{metric}".EndsWith("Alarm",StringComparison.Ordinal);
                string Latest(JsonNode r)=>Value(r["value"]) is not { } value ? "no reading" : (Switch(r["metric"]) && value is 0 or 1 ? value==1 ? "on" : "off" : With(value,r["unit"]))+(r["stale"]?.GetValue<bool>()==true ? $" (old reading from {Moment(r["time"])})" : "")+
                    (r["quality"]?.ToString().Equals("good",StringComparison.OrdinalIgnoreCase)==false ? " (may be unreliable)" : "");
                if(readings.Length==0) return "There are no readings yet.";
                if(readings.Length==1) return $"{Capital(Subject(readings[0]["device"],readings[0]["metric"]))}: {Latest(readings[0])}"+
                    (Value(readings[0]["value"]) is null || readings[0]["stale"]?.GetValue<bool>()==true ? "." : $", measured at {Moment(readings[0]["time"])}.");
                return "The latest readings are:\n"+string.Join('\n',readings.GroupBy(r=>$"{r["device"]}").Select(g=>$"- {g.Key}: "+string.Join(", ",g.Select(r=>$"{Words(r["metric"])} {Latest(r)}"))));
            case "get_metric_summary":
                if(data["unit"]?.ToString()=="boolean" && Value(data["average"]) is { } share)
                    return ($"{data["metric"]}"=="Running" ? $"{data["device"]} was running about {Short(share*100)}% of the time {When()}." : $"{Capital(subject)} was on about {Short(share*100)}% of the time {When()}.")+Missing([(data,"")]);
                return Value(data["average"]) is null ? $"There are no readings of {subject} {When()}." :
                    $"{Capital(subject)} averaged {With(data["average"],data["unit"])} {When()}. It was between {With(data["minimum"],data["unit"])} and {With(data["maximum"],data["unit"])}."+
                    Missing([(data,"")]);
            case "get_metric_history":
                var observations=Items(data,"observations");
                return observations.Length==0 ? $"There are no readings of {subject} {When()}." :
                    $"Readings of {subject}:\n"+string.Join('\n',observations.Take(10).Select(o=>$"- {(data["unit"]?.ToString()=="boolean" && Value(o["value"]) is 0 or 1 ? Value(o["value"])==1 ? "on" : "off" : With(o["value"],data["unit"]))} at {Moment(o["time"])}"))+(observations.Length>10 ? $"\nI found {observations.Length} readings and show 10." : "");
            case "get_trend":
                var points=Items(data,"points").Where(p=>Value(p["average"]) is not null).ToArray();
                if(points.Length==0) return $"There are no readings of {subject} {When()}.";
                var (lowest,highest)=(With(points.Min(p=>Value(p["average"])!.Value),data["unit"]),With(points.Max(p=>Value(p["average"])!.Value),data["unit"]));
                var range=lowest==highest ? $"was {lowest}" : $"was between {lowest} and {highest}";
                // The tool gives no slope when the readings cover too little of the period. That is unknown, not steady.
                if(Value(data["slopePerDay"]) is not { } slope || points.Length<2) return $"There are too few readings to tell whether {subject} rose or fell {When()}. The average per {data["bucket"]} {range}.";
                if(lowest==highest) return $"{Capital(subject)} stayed about the same {When()}: {lowest}.";
                var (start,stop)=(With(points[0]["average"],data["unit"]),With(points[^1]["average"],data["unit"]));
                bool steady=Value(data["rSquared"]) is not >=0.1 || start==stop || Math.Sign(Value(points[^1]["average"])!.Value-Value(points[0]["average"])!.Value)!=Math.Sign(slope);
                return steady ? $"{Capital(subject)} shows no steady rise or fall {When()}. The average per {data["bucket"]} {range}." :
                    $"{Capital(subject)} {(slope>0 ? "rose" : "fell")} {When()}. The average per {data["bucket"]} went from {start} to {stop}.";
            case "correlate_metrics":
                var other=Subject(data["influenceDevice"],data["influenceMetric"]);
                if($"{data["shared"]}" is {Length:>0} && Value(data["correlation"]) is { } joint)
                    return $"{Capital(subject)} and {other} often {(joint>0 ? "go up and down together" : "move in opposite directions")}. {data["betweenDevices"]}"+Missing([(data,"")]);
                // With the load held constant the link is clearer, when that could be calculated.
                var link=Value(data["withLoadConstant"]?["correlation"]) ?? Value(data["correlation"]);
                return link is not { } r2 ? $"There is not enough data to tell whether {subject} and {other} move together." :
                    Math.Abs(r2)<0.3 ? $"{Capital(subject)} and {other} do not clearly move together." :
                    $"{Capital(subject)} {(Math.Abs(r2)>=0.7 ? "closely" : "partly")} follows {other}: when one goes up, the other usually goes {(r2>0 ? "up" : "down")} too. This does not prove that one causes the other."+($"{data["note"]}".Contains("coincidence") ? " There are only a few hours of readings, so it can be a coincidence." : "")+Missing([(data,"")]);
            case "review_period": return Reviewed(data,When());
            case "calculate":
                if($"{data["note"]}".Contains("unknown")) return $"I found no readings of {Covered(data)} for that, so I do not know.";
                if(data["note"] is not null) return $"That did not happen {When()}, going by {Covered(data)}.{Used(data)}"+Missing([(data,"")]);
                var rows=Rows(data);
                if(data["chart"] is JsonObject) return $"The chart below shows {Covered(data)} {When()}.{Extremes(data)}{Used(data)}"+Missing([(data,"")]);
                return $"This is what {Covered(data)} {(Several(data) ? "show" : "shows")} {When()}.{Used(data)}\n"+string.Join('\n',rows.Take(12).Select(r=>"- "+r))+(rows.Length>12 ? $"\nI found {rows.Length} rows and show 12." : "")+(Missing([(data,"")]) is {Length:>0} gaps ? "\n"+gaps.Trim() : "");
            case "search_incidents":
                var incidents=Items(data,"incidents");
                return incidents.Length==0 ? "I found no matching incidents." :
                    $"I found {Plural((int)(Value(data["matchingIncidents"]) ?? incidents.Length),"incident")}"+(incidents.Length<Value(data["matchingIncidents"]) ? $". The latest {incidents.Length} are" : "")+":\n"+
                    string.Join('\n',incidents.Select(x=>$"- {x["device"]}, {(Time(x["startedUtc"]) is { } t ? Day(t.ToLocalTime()) : "unknown date")}: {(x["pattern"] is { } pattern ? pattern.ToString().ToLowerInvariant() : "a problem")}, {(x["recoveredUtc"] is null ? "still open" : $"{x["state"]}".StartsWith("closed without") ? "closed without recovery" : "closed")}"+
                        ($"{x["decision"]}" switch {"rejected"=>". A person marked this report as wrong","corrected"=>". A person corrected this report",_=>""})));
            case "search_documents":
                var passages=Items(data,"results");
                return passages.Length==0 ? "The documents do not cover this." : $"The best place to look is the {Document(passages[0])}.";
            default: return "";
        }
    }

    // "from 3:15 PM on 13 August 2026 to 3:15 AM on 14 August 2026"
    static string Between(JsonNode part)=>Time(part["startedUtc"]) is { } from && Time(part["endedUtc"]) is { } to ?
        from.ToLocalTime().Date==to.ToLocalTime().Date ? $"between {Clock(from)} and {Clock(to)} on {Day(from.ToLocalTime())}" : $"from {Moment(part["startedUtc"])} to {Moment(part["endedUtc"])}" : "at some time";
    static string Stood(JsonNode r)=>$"{r["direction"]}"=="did not move" ? $"the {Words(r["metric"])} did not move and stayed at {With(r["averageThen"],r["unit"])}" :
        $"the {Words(r["metric"])} was {r["direction"]}, {With(r["averageThen"],r["unit"])} instead of {With(r["usualThen"],r["unit"])}";
    // A review in plain sentences: what stood out, what did not, the values side by side, and what a person wrote about it.
    static string Reviewed(JsonNode data,string when)
    {
        var lines=new List<string>();
        foreach(var d in Items(data,"devices"))
        {
            lines.AddRange(Items(d,"unusual").Select(f=>$"{d["device"]} stood out {Between(f)}: {List(Items(f,"readings").Select(Stood))}."+(Items(f,"readings").Any(r=>$"{r["direction"]}"=="did not move") ? " A value that does not move can mean a stuck sensor." : "")));
            lines.AddRange(Items(d,"missing").Select(g=>$"There are no readings of {d["device"]} {Between(g)}."));
            if(Items(d,"notJudged").Length>0) lines.Add($"I cannot judge the {List(Items(d,"notJudged").Select(Words))} of {d["device"]}, because there are too few similar times to compare with."+string.Concat(Items(d,"metrics").Where(m=>Value(m["weekBefore"]) is not null).Select(m=>$" The average {Words(m["metric"])} was {With(m["average"],m["unit"])}, and {With(m["weekBefore"],m["unit"])} in the week before.")));
        }
        if(Items(data,"nothingUnusual") is {Length:>0} quiet) lines.Add($"I found nothing unusual for {List(quiet.Select(d=>$"{d}"))} {when}.");
        if(Items(data,"nothingRecorded").Length>0) lines.Add("For part of that time nothing was recorded at all, so I cannot say what happened then.");
        var devices=Items(data,"devices").Where(d=>Items(d,"metrics").Length>0).ToArray();
        if(devices.Length>1)
            foreach(var group in devices.SelectMany(d=>Items(d,"metrics").Select(m=>(Device:$"{d["device"]}",Row:m))).GroupBy(x=>$"{x.Row["metric"]}").Where(g=>g.Count()==devices.Length))
                lines.Add($"- Average {Words(group.Key)}: {List(group.Select(x=>$"{With(x.Row["average"],x.Row["unit"])} for {x.Device}"))}{(group.All(x=>Value(x.Row["atSameWorkload"]) is not null) ? $". At the same workload: {List(group.Select(x=>With(x.Row["atSameWorkload"],x.Row["unit"])))}" : "")}");
        lines.AddRange(Items(data,"incidents").Where(i=>$"{i["reviewNote"]}".Length>0).Select(i=>$"A person wrote about {i["device"]} at that time: {i["reviewNote"]}"));
        return string.Join('\n',lines);
    }

    // What a model-written query covered, such as "the temperature of Pump-01".
    static string Covered(JsonNode data)
    {
        static string Of(IEnumerable<string> metrics,IEnumerable<string> devices)=>$"the {List(metrics)} of {List(devices)}";
        return data["measured"] is null ? Of(Items(data,"metrics").Select(Words),Items(data,"devices").Select(d=>$"{d}")) :
            List(Items(data,"measured").Select(m=>Items(m,"metrics").Select(Words).ToArray()).Select((words,i)=>words is ["outdoor temperature"] ? "the outdoor temperature" : Of(words,[$"{Items(data,"measured")[i]["device"]}"])));
    }
    static bool Several(JsonNode data)=>Items(data,"metrics").Length>1 || data["measured"] is not null;
    // Which of those readings it used. The host cannot put every condition in words, but it must not hide that there was one.
    static string Used(JsonNode data)
    {
        // A limit for one column stands in the name of that column.
        var limits=Items(data,"conditions").Where(c=>c["for"] is null).Select(c=>c["column"]?.ToString() is not { } column ? null :
            c["unit"]?.ToString()=="boolean" ? ($"{c["operator"]}{c["value"]}" is ">0" or "=1" or ">=1") is var on && column=="running" ? $"while the equipment was {(on ? "running" : "stopped")}" : $"while the {column.Replace('_',' ')} was {(on ? "on" : "off")}" :
            $"with {(c["average"]?.ToString()=="true" ? "an average " : "")}{column.Replace('_',' ')} {c["operator"]?.ToString() switch {">"=>"above",">="=>"at least","<"=>"below","<="=>"at most",_=>"equal to"}} {With(c["value"],c["unit"])}").ToArray();
        bool other=Items(data,"partly").Any(p=>$"{p}"=="*") || limits.Contains(null);
        var months=Items(data,"months").Select(m=>Capital(Months[(int)Value(m)!-1])).ToArray();
        // Columns that were limited to a month, for a difference between two of them.
        var cut=Items(data,"partly").Select(p=>Array.FindIndex(Columns(data),c=>c.Name==$"{p}")).Any(i=>i>=0 && Items(data,"rows").OfType<JsonArray>().Any(r=>Value(r[i]) is not null));
        var parts=months.Length>0 ? $" It uses the readings of {List(months)} for this." : cut ? " Some of these figures cover only part of that time." : "";
        return parts+(limits.OfType<string>().Any() ? $" It looks at readings {List(limits.OfType<string>().Distinct())}{(other ? ", and only at some times" : "")}." : other ? " It uses only some of the readings." : "");
    }
    public static (string Name,string? Unit,string? Device)[] Columns(JsonNode data)=>Items(data,"columns").Select(c=>($"{c["name"]}",c["unit"]?.ToString(),c["device"]?.ToString())).ToArray();
    static string Figure(double value,string? unit)=>unit is "hours" or "minutes" or "days" or "litres" or "" or null ? Math.Round(value,Math.Abs(value)>=10 ? 1 : 2).ToString("#,0.##",CultureInfo.InvariantCulture) : With(value,JsonValue.Create(unit));
    public static bool Named(string column,string words)=>Regex.IsMatch(column,$"(?:^|_)(?:{words})(?:_|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly string[] Months=["january","february","march","april","may","june","july","august","september","october","november","december"];
    static readonly string[] Days=["sunday","monday","tuesday","wednesday","thursday","friday","saturday"];
    static int Index(string[] names,string text)=>text.Trim().ToLowerInvariant() is {Length:>=3} t ? Array.FindIndex(names,n=>n==t || n[..3]==t) : -1;
    // The month in a column name such as july_average.
    public static int? MonthName(string column)=>column.Split('_').Select(p=>Index(Months,p)).Where(i=>i>=0).Select(i=>(int?)i+1).Distinct().ToArray() is [var one] ? one : null;
    // Months, weekdays and hours of the day come as names, dates or numbers, depending on the query.
    public static (string? Kind,int Number) Kind(string column,JsonNode? cell)
    {
        if(cell is not JsonValue value) return (null,0);
        const string first=@"^(?:(?:hottest|coldest|warmest|coolest|busiest|peak|calendar)_)?";
        bool Is(string words)=>Regex.IsMatch(column,first+$"(?:{words})(?:_(?:number|num|no))?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        var text=value.ToString();
        if(value.TryGetValue<double>(out var number) || Regex.IsMatch(text,@"^\d{1,2}$") && double.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out number))
            return number%1!=0 ? (null,0) : Is("hours?(?:_of_(?:the_)?day)?") && column!="hours" && number is >=0 and <=24 ? ("hour",(int)number%24) :
                Is("month(?:_of_(?:the_)?year)?") && number is >=1 and <=12 ? ("month",(int)number) :
                Is("weekday|dow|isodow|day_of_(?:the_)?week") && number is >=0 and <=7 ? ("weekday",(int)number%7) :
                Is("year") && number is >=1900 and <2100 ? ("year",(int)number) : (null,0);
        if(Regex.Match(text,@"^(?:\d{4}-(0[1-9]|1[0-2])|(\p{L}+)(?:\s+\d{4})?)$") is {Success:true} m && !Named(column,"week"))
            return m.Groups[1].Success ? ("month",int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)) : Index(Months,m.Groups[2].Value) is >=0 and var month ? ("month",month+1) :
                Index(Days,m.Groups[2].Value) is >=0 and var day ? ("weekday",day) : (null,0);
        return (null,0);
    }
    // One line per row, such as "January 2026: average temperature 45.2 °C".
    static string[] Rows(JsonNode data)
    {
        var columns=Columns(data);
        (bool About,string Text) Cell(JsonNode? cell,(string Name,string? Unit,string? Device) column)
        {
            var label=column.Name.Replace('_',' ').ToLowerInvariant();
            var (kind,number)=Kind(column.Name,cell);
            if(kind=="hour") return (true,DateTime.Today.AddHours(number).ToString("h tt",CultureInfo.InvariantCulture));
            if(kind=="year") return (true,$"{number}");
            if(kind=="weekday") return (true,Capital(Days[number]));
            if(kind=="month") return (true,Capital(Months[number-1])+(Regex.Match($"{cell}",@"\d{4}") is {Success:true} year ? " "+year.Value : ""));
            if(Value(cell) is { } value)
            {
                var unit=column.Unit is "hours" or "minutes" or "days" or "litres" && !Named(column.Name,column.Unit=="litres" ? "lit(?:re|er)s?" : column.Unit) ? " "+column.Unit : "";
                return (false,$"{label}: {Figure(value,column.Unit)}{unit}");
            }
            if(cell is null) return (false,$"{label}: unknown");
            var text=cell.ToString();
            if(text is "true" or "false") return (false,$"{label}: {(text=="true" ? "yes" : "no")}");
            if(!Regex.IsMatch(text,@"^\d{4}-\d\d-\d\d(?:T|$)")) return (true,text);
            if(text.Length>10) return (true,Moment(cell));
            var date=DateTime.ParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture);
            return (true,Named(column.Name,"month") && date.Day==1 ? date.ToString("MMMM yyyy",CultureInfo.InvariantCulture) : Named(column.Name,"week") ? "week of "+Day(date) : Day(date));
        }
        return Items(data,"rows").Select(r=>
        {
            var cells=((JsonArray)r).Select((c,i)=>Cell(c,columns[i])).ToArray();
            var (about,figures)=(string.Join(", ",cells.Where(c=>c.About).Select(c=>c.Text)),string.Join(", ",cells.Where(c=>!c.About).Select(c=>c.Text)));
            return about=="" ? Capital(figures) : figures=="" ? Capital(about) : $"{Capital(about)} – {figures}";
        }).ToArray();
    }

    // "How I worked this out" below an answer: what was read, from when, and the figures behind it.
    public static string How(ToolEvidence[] evidence)=>string.Join("\n\n",Unique(evidence).Select(e=>Step(e.Name,JsonNode.Parse(e.Result)!)).Where(t=>t.Length>0).Distinct());
    static string Step(string name,JsonNode data)
    {
        var unit=data["unit"];
        string Figures(JsonNode r,JsonNode? u)=>Value(r["average"]) is null ? "no readings" :
            (u?.ToString()=="boolean" ? With(r["average"],u) : $"average {With(r["average"],u)}, lowest {With(r["minimum"],u)}, highest {With(r["maximum"],u)}")+(Value(r["validSamples"]) is { } n ? $", from {Plural((int)n,"reading")}" : "")+
            (Gaps(r) ? $" ({Short(Math.Max(0,100-Value(r["coveragePercent"])!.Value))}% missing)" : "");
        switch(name)
        {
            case "list_devices": return "I read the list of registered devices.";
            case "get_device_status": return $"I checked every device at {Moment(data["observedUtc"])}.";
            case "get_latest_readings":
                var times=Items(data,"readings").Select(r=>r["time"]).Where(t=>Time(t) is not null).OrderBy(Time).ToArray();
                return "I read the latest live readings"+(times.Length>0 ? $". The newest is from {Moment(times[^1])}" : "")+".";
            case "get_metric_summary": return $"I read {Subject(data["device"],data["metric"])} {Period(data["window"])} ({Source(data["window"]?["origin"])}):\n- {Figures(data,unit)}";
            case "get_metric_history": return $"I read {Plural(Items(data,"observations").Length,"single reading")} of {Subject(data["device"],data["metric"])} {Period(data["window"])} ({Source(data["window"]?["origin"])}).";
            case "compare_devices":
                return $"I compared the devices {Period(data["window"])} ({Source(data["window"]?["origin"])}):\n"+string.Join('\n',Items(data,"results").Select(r=>$"- {r["device"]}, {Words(r["metric"])}: {Figures(r,r["unit"])}"));
            case "compare_periods":
                var text=$"I compared {Subject(data["device"],data["metric"])} in two periods:"+string.Concat(new[] {data["first"]!,data["second"]!}.Select(p=>$"\n- {Capital(Period(p))} ({Source(p["source"])}): {Figures(p,unit)}"));
                if(data["sameLoad"] is { } same && Value(same["firstAverage"]) is not null)
                    text+=$"\n- At the same workload: {With(same["firstAverage"],unit)}, then {With(same["secondAverage"],unit)}";
                if(data["influence"] is { } i)
                {
                    text+=$"\n- {Capital(Subject(i["device"],i["metric"]))}: {With(i["firstAverage"],i["unit"])}, then {With(i["secondAverage"],i["unit"])}";
                    static string Effect(double v,JsonNode? u)=>Math.Abs(v)<0.005 ? "about no change" : $"about {Change(v,u)} {(v>0 ? "higher" : "lower")}";
                    if(Value(i["effect"]?["expectedChangeFromInfluence"]) is { } expected) text+=$". By itself this would make the reading {Effect(expected,unit)}";
                    if(Value(i["effect"]?["expectedChangeFromLoad"]) is { } byLoad) text+=$"\n- The change in workload by itself would make it {Effect(byLoad,unit)}";
                    if(Value(i["effect"]?["remainingChange"]) is { } rest) text+=$"\n- Not explained by these two: {Effect(rest,unit)}";
                    text+="\nThese effects are estimates. They do not prove a cause.";
                }
                return text;
            case "get_trend":
                return $"I read the average of {Subject(data["device"],data["metric"])} per {data["bucket"]} {Period(data["window"])} ({Source(data["source"])}):\n"+
                    string.Join('\n',Items(data,"points").Select(p=>$"- {Bucket(p["start"])}: {With(p["average"],unit)}"));
            case "correlate_metrics":
                return $"I compared {Plural((int)(Value(data["alignedSamples"]) ?? 0),"pair")} of readings of {Subject(data["device"],data["metric"])} and {Subject(data["influenceDevice"],data["influenceMetric"])} {Period(data["window"])} ({Source(data["source"])})."+
                    (Value(data["correlation"]) is { } c ? $"\n- How closely they move together, from 0 (not at all) to 1 (exactly): {Number(Math.Abs(Math.Round(c,2)))}"+(c<0 ? ", in opposite directions" : "") : "")+
                    (Value(data["withLoadConstant"]?["correlation"]) is { } k ? $"\n- The same at a constant workload: {Number(Math.Abs(Math.Round(k,2)))}"+(k<0 ? ", in opposite directions" : "") : "");
            case "review_period":
                return $"I compared every measurement of {List(Items(data,"reviewed").Select(d=>$"{d}"))} {Period(data["window"])} with what is usual at the same workload and weather in the rest of the past year ({Source(data["window"]?["origin"])})."+
                    string.Concat(Items(data,"devices").SelectMany(d=>Items(d,"metrics").Select(m=>$"\n- {d["device"]}, {Words(m["metric"])}: average {With(m["average"],m["unit"])}"+(Value(m["usual"]) is null ? "" : $", usual {With(m["usual"],m["unit"])}")+(Value(m["atSameWorkload"]) is null ? "" : $", {With(m["atSameWorkload"],m["unit"])} when both worked equally hard"))))+
                    string.Concat(Items(data,"devices").SelectMany(d=>Items(d,"unusual").Select(f=>$"\n- {d["device"]}, {Between(f)}: {List(Items(f,"readings").Select(Stood))}")))+
                    (Items(data,"incidents").Length is >0 and var reports ? $"\n- I also read {Plural(reports,"incident report")} from that time." : "");
            case "calculate":
                return $"I let the database calculate this from {Covered(data)} {Period(data["window"])} ({Source(data["window"]?["origin"])}).{Used(data)}\n"+(data["note"] is not null ? "- No reading matched" : string.Join('\n',Rows(data).Take(12).Select(r=>"- "+r))+(Rows(data).Length>12 ? "\n- …" : ""))+
                    (Gaps(data) ? $"\n{Short(Math.Max(0,100-Value(data["coveragePercent"])!.Value))}% of the readings are missing." : "");
            case "search_incidents": return $"I searched the incident reports and found {Value(data["matchingIncidents"]) ?? Items(data,"incidents").Length:0}. Older ones are fictional examples.";
            case "search_documents":
                var passages=Items(data,"results");
                return passages.Length==0 ? "I searched the equipment documents and found nothing that matches." : "I searched the equipment documents and read:\n"+string.Join('\n',passages.Select(p=>"- "+Document(p)).Distinct());
            default: return "";
        }
        static string Bucket(JsonNode? start)=>start?.ToString() is {Length:10} day && DateTime.TryParse(day,CultureInfo.InvariantCulture,out var date) ? Day(date) : Time(start) is { } t && t.ToLocalTime().TimeOfDay==TimeSpan.Zero ? Day(t.ToLocalTime()) : Moment(start);
    }

    // What the model reads: single times in the user's time zone, so that it need not convert them, and the sentence that the host already shows.
    // Periods stay in UTC because they are compared with later questions.
    public static string ForModel(string result,string? lead,bool figures=false)
    {
        if(JsonNode.Parse(result) is not JsonObject data) return result;
        void Localize(JsonNode? node)
        {
            if(node is JsonArray list) foreach(var item in list) Localize(item);
            if(node is not JsonObject o) return;
            foreach(var (name,value) in o.ToArray())
                if(name is "time" or "observedUtc" or "lastObservedUtc" or "firstTime" or "lastTime" or "startedUtc" or "endedUtc" or "recoveredUtc" or "receivedAt" or "start" && value is JsonValue && value.ToString().Contains('T') && Time(value) is { } t)
                    o[name]=new DateTimeOffset(t).ToLocalTime().ToString("yyyy-MM-ddTHH:mm:sszzz",CultureInfo.InvariantCulture);
                else Localize(value);
        }
        Localize(data);
        // The first and last reading of a long period are two single moments. Models present them as a rise or fall.
        if(Time(data["window"]?["toUtc"])-Time(data["window"]?["fromUtc"])>TimeSpan.FromDays(2))
            foreach(var row in Items(data,"results").OfType<JsonObject>().Append(data).Where(r=>r["first"] is JsonValue))
                foreach(var name in new[] {"first","last","change","firstTime","lastTime"}) row.Remove(name);
        // For two devices the words say more than the figures, which a model would repeat to someone who does not know them.
        if(data["betweenDevices"] is not null && !figures) foreach(var name in new[] {"correlation","slope","withLoadConstant","shared","note"}) data.Remove(name);
        if(lead is not null) data["alreadyShown"]=lead;
        return data.ToJsonString(Json);
    }
}
