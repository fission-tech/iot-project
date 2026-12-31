using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IoT.Data;

namespace Diagnostics.Lab;

// Compares an answer with a review of a period: which device stood out, in which direction, and whether nothing important is left out.
sealed partial class AnswerCheck
{
    // What a review knows about one measurement of one device. Average and Usual are for the whole period.
    record Judged(string Device,string Metric,double? Average,double? Usual,double? AtSameWorkload,int[] Found,double Margin=0);
    readonly List<Judged> judged=[];
    // Devices for which something stood out, readings are missing, or nothing was found.
    readonly HashSet<string> unusual=[],gaps=[],quiet=[],reported=[],halted=[];
    readonly List<string> notes=[];
    readonly HashSet<string> required=[];
    // Devices that only seem related.
    readonly List<(string One,string Other)> unrelated=[];
    // Null when the reports could not be read, so that nothing can be said about them.
    bool? recorded=false;
    bool alike;
    bool reviewed;
    string weather="";

    static readonly (string Metric,string Words)[] Measurements=[("OutdoorTemperature",@"\b(?:weather|outdoors?|outside|air)\b(?:\s+temperatures?\b)?"),("InletPressure",@"\binlet pressure\b"),("OutletPressure",@"\b(?:outlet )?pressure\b"),
        ("InletFlow",@"\b(?:inlet flow|inflow)\b"),("OutletFlow",@"\b(?:outlet flow|outflow)\b"),("Flow",@"\bflow\b|\bpumped\b|\bwater\b"),("Vibration",@"\bvibrat\w+"),("Load",@"\b(?:work)?load\b"),("RPM",@"\brpm\b|\bspeed\b"),("Current",@"\bcurrent\b"),("Level",@"\blevel\b"),
        ("Temperature",@"\btemperatures?\b|\b(?:hott|warm|cool|cold)er\b")];
    static readonly Regex Usual=new(@"\b(?:usual|usually|normal|normally|typical|expected)\b",Loose);
    // How a sentence can say that a value is only from the hours of a finding.
    static readonly Regex When=new(@"\b(?:hours?|minutes?|afternoon|morning|evening|night|noon|midnight|during|while|when|between|until|till|after|then|at that time|that time|at its|peak|stood out|on \d|did not (?:move|change)|stuck|stayed)\b|\d\s*[ap]m\b",Loose);
    static readonly Regex Calm=new(@"\bnothing\s+(?:\w+\s+)?(?:unusual|abnormal|special|strange|wrong|out of the ordinary|stood out)\b|\b(?:no|not|n't|without)\s+(?:\w+\s+){0,2}(?:unusual|abnormal|problems?|faults?)\b|\b(?:behaved|ran|worked|was|were|stayed|performed|is|are)\s+(?:\w+\s+)?(?:as usual|as normal|normal(?:ly)?|fine|as expected)\b",Loose);
    static readonly Regex Unreported=new(@"\b(?:no|not any|without)\s+(?:\w+\s+){0,3}(?:incidents?|reports?)\b",Loose);
    static readonly Regex Unlike=new(@"\b(?:not|n['’]t)\s+(?:\w+\s+)?(?:behave|react|respond|perform|act|do)\s+(?:exactly\s+)?(?:the same|alike|similarly)\b|\b(?:behaved|reacted|responded|performed|acted)\s+(?:\w+\s+)?differently\b",Loose);
    static readonly Regex Trouble=new(@"\b(?:stood out|unusual(?:ly)?|abnormal(?:ly)?|problems?|faults?|faulty|went wrong|malfunction\w*)\b",Loose);
    static readonly Regex Negative=new(@"\b(?:no|not|nothing|never|none|neither|nor|without|any|if|whether|would|could|may|might)\b|n['’]t\b",Loose);
    // "Pump-01 ran as usual until 3 PM" and "everything else was normal" fit a finding.
    static readonly Regex Partial=new(@"\b(?:until|till|before|after\w*|then|again|rest|remaining|else|others?|otherwise|apart|except|besides|outside|by|from|since)\b",Loose);

    void Review(JsonNode data,bool current)
    {
        reviewed=true;
        alike|=ToolAnswer.Items(data,"comparison").Any(l=>$"{l}"==PeriodReview.BehavedAlike);
        values.Add(new(ToolAnswer.Items(data,"reviewed").Length,"","count",null,null,null));
        foreach(var name in ToolAnswer.Items(data,"nothingUnusual")) quiet.Add($"{name}");
        // A review of only the weather station has no separate line for the weather.
        weather=$"{data["weather"]?["device"]}" is {Length:>0} station ? station : weather;
        if(data["weather"] is { } w) judged.Add(new(weather,$"{w["metric"]}",Figure(w["average"]),Figure(w["usual"]),null,[]));
        foreach(var d in ToolAnswer.Items(data,"devices"))
        {
            var id=$"{d["device"]}";
            var found=ToolAnswer.Items(d,"unusual").SelectMany(f=>ToolAnswer.Items(f,"readings")).Select(r=>(Metric:$"{r["metric"]}",Side:$"{r["direction"]}" switch {"higher than usual"=>1,"lower than usual"=>-1,_=>0})).ToArray();
            if(found.Length>0) unusual.Add(id);
            if(ToolAnswer.Items(d,"missing").Length>0) gaps.Add(id);
            if(ToolAnswer.Items(d,"stopped").Length>0) halted.Add(id);
            var rows=ToolAnswer.Items(d,"metrics");
            foreach(var metric in rows.Select(r=>$"{r["metric"]}").Union(found.Select(f=>f.Metric)))
            {
                var row=rows.FirstOrDefault(r=>$"{r["metric"]}"==metric);
                judged.Add(new(id,metric,Figure(row?["average"]),Figure(row?["usual"]),Figure(row?["atSameWorkload"]),found.Where(f=>f.Metric==metric).Select(f=>f.Side).Distinct().ToArray(),UsualRange.Margin($"{row?["unit"]}")/2));
            }
            // The weather is only worth a mention when the user asked for it.
            if(current && (found.Length>0 || gaps.Contains(id)) && (id!=weather || Asked(id))) required.Add(id);
        }
        foreach(var i in ToolAnswer.Items(data,"incidents")) reported.Add($"{i["device"]}");
        recorded=ToolAnswer.Items(data,"notes").Any(n=>$"{n}".Contains("reports could not be read")) ? null : reported.Count>0;
        static double? Figure(JsonNode? n)=>n is JsonValue v && v.TryGetValue<double>(out var number) ? number : null;
    }

    // "Pump 1" is Pump-01.
    static bool Says(string text,string device)=>Mentions(text,device) || Regex.Match(device,@"^(\p{L}+)-0*(\d+)$") is {Success:true} m && Regex.IsMatch(text,$@"\b{m.Groups[1].Value}[\s-]?0*{m.Groups[2].Value}\b(?!\.\d)",Loose);
    bool Asked(string device)=>Says(asks,device);
    // The devices that a text is about, also as "both pumps" or "the motor".
    string[] About(string text)=>devices.Where(d=>Says(text,d) || Regex.IsMatch(text,$@"\b{Regex.Escape(Kind(d))}s\b",Loose) || devices.Count(o=>Kind(o)==Kind(d))==1 && Regex.IsMatch(text,$@"\b{Regex.Escape(Kind(d))}\b",Loose)).ToArray();

    public static readonly Regex SameWorkload=new(@"\b(?:same|equal|similar)\s+(?:work)?load\b|\bequally\s+(?:hard|busy)\b",Loose);
    // What a complete answer has to mention. It is checked for a whole answer only, not for a part of it.
    public string[] Unfinished(string answer)
    {
        var text=Normalize(answer);
        var said=About(text);
        // The host writes the outcome of compare_devices above the text, and a chart below it shows every device.
        var asked=drawn || evidence.Any(e=>e.Name=="compare_devices") ? [] : devices.Where(d=>Asked(d) && fresh.Any(e=>e.Result.Contains($"\"{d}\""))).ToArray();
        var left=required.Concat(asked.Length>1 ? asked : []).Distinct().Except(said).Select(d=>required.Contains(d) ? $"what stood out for {d}" : $"how {d} did");
        return (SameWorkload.IsMatch(asks) && fresh.Any(e=>e.Result.Contains("\"atSameWorkload\"")) && !Regex.IsMatch(text,@"\b(?:work)?load\b|\bequally\b|\bas hard\b",Loose) ? left.Append("the comparison at the same workload") : left).ToArray();
    }

    void CheckReview(string text,List<string> problems)
    {
        if(!reviewed) return;
        string[] subject=[];
        foreach(var sentence in Regex.Split(text,@"(?<=[.!?;])\s+|\n+").Where(s=>s.Trim().Length>0))
        {
            var about=About(sentence);
            bool named=about.Length>0,specific=Measurements.Any(m=>Regex.IsMatch(sentence,m.Words,Loose));
            if(named) subject=about;
            if(recorded!=false && Unreported.Match(sentence) is {Success:true} none && !(recorded==true && named && !about.Any(reported.Contains)))
                problems.Add($"\"{none.Value}\", because {(recorded is null ? "the incident reports could not be read" : "there is an incident report from that time")}");
            if(alike && Unlike.Match(sentence) is {Success:true} unlike) problems.Add($"\"{unlike.Value}\", because both did the same against their own usual. Only their values differ, as for any two devices. Say that they behaved the same way");
            if(Calm.Match(sentence) is {Success:true} calm && !specific && !Partial.IsMatch(sentence))
            {
                // "Pump-01 stood out, while nothing unusual was found for Pump-02" is about two devices.
                var part=Regex.Split(sentence,@"[,;]\s|\s(?:while|but|whereas|and)\s",Loose).FirstOrDefault(p=>Calm.IsMatch(p)) ?? sentence;
                var wrong=(About(part) is {Length:>0} own ? own : named ? about.Length==1 ? about : [] : unusual.Where(d=>d!=weather || Asked(d))).Intersect(unusual).ToArray();
                if(wrong.Length>0) problems.Add($"\"{calm.Value}\", because something stood out for {string.Join(" and ",wrong)}");
            }
            else if(Trouble.Match(sentence) is {Success:true} trouble && !Negative.IsMatch(sentence) && !Regex.IsMatch(sentence,@"\b(?:reports?|reported|incidents?|alarms?)\b",Loose) &&
                (named ? about : subject) is {Length:>0} blamed && blamed.All(d=>quiet.Contains(d) && !reported.Contains(d)))
                problems.Add($"\"{trouble.Value}\", because nothing unusual was found for {string.Join(" and ",blamed)}");
            Directions(sentence,subject,problems);
        }
    }

    // "Higher than usual" and "warmer than Pump-02" must agree with the review.
    void Directions(string sentence,string[] subject,List<string> problems)
    {
        bool workload=SameWorkload.IsMatch(sentence);
        // "Higher than usual for that workload" is not about the workload.
        var text=Regex.Replace(sentence,@"\b(?:at|for|with|under|given)\s+(?:(?:the|that|this|its|their|a|an|same|similar|equal|such)\s+)+(?:work)?load(?:\s+and\s+(?:the\s+)?weather)?\b","",Loose);
        if(Regex.IsMatch(text,@"\b(?:not|never|neither|nor)\b|n['’]t\b",Loose)) return;
        bool usual=Usual.IsMatch(text);
        foreach(var part in Regex.Split(text,@"[,;:]\s|\s(?:and|while|but|whereas|because|although|though|so|since|as)\s",Loose))
        {
            var metrics=Measured(part);
            var (up,down)=(Up.Match(part),Down.Match(part));
            if(metrics.Length==0 || up.Success==down.Success) continue;
            int side=up.Success ? 1 : -1;
            var word=(up.Success ? up : down).Value;
            var than=Regex.Match(part,@"\bthan\b",Loose);
            var after=than.Success ? About(part[than.Index..]) : [];
            bool implied=false;
            var own=About(than.Success ? part[..than.Index] : part) is {Length:>0} direct ? direct : subject.Except(after).ToArray();
            if(metrics.All(m=>m=="OutdoorTemperature")) own=judged.Where(j=>j.Metric=="OutdoorTemperature").Select(j=>j.Device).Distinct().ToArray();
            if(own.Length!=1) continue;
            // "At the same workload Pump-02 pumped more" compares with the other device.
            if(workload && !usual && after.Length==0 && judged.Where(j=>j.AtSameWorkload is not null).Select(j=>j.Device).Distinct().ToArray() is {Length:2} two && two.Contains(own[0])) (after,implied)=(two.Where(d=>d!=own[0]).ToArray(),true);
            Judged[] Of(string device)=>judged.Where(j=>j.Device==device && metrics.Contains(j.Metric)).ToArray();
            if(after.Length==1 && after[0]!=own[0])
            {
                var pairs=Of(own[0]).Join(Of(after[0]),a=>a.Metric,b=>b.Metric,(a,b)=>(a,b)).ToArray();
                bool Agrees(double? a,double? b)=>a is { } x && b is { } y && Math.Sign(x-y)==side;
                if(pairs.Length>0 && pairs.All(p=>p.a.Average is not null && p.b.Average is not null) && !pairs.Any(p=>Agrees(p.a.Average,p.b.Average) || workload && Agrees(p.a.AtSameWorkload,p.b.AtSameWorkload)))
                    problems.Add($"{own[0]} {word} than {after[0]}, which the comparison does not show");
                // As in the review itself, a difference this small is no difference to someone who asks which one did better.
                else if(pairs.Length==1 && !Regex.IsMatch(sentence,@"\b(?:slightly|a little|a bit|about|almost|nearly|barely|marginally|close|tiny|small)\b",Loose) &&
                    (workload && (implied || pairs[0].a.AtSameWorkload is not null) ? pairs[0].a.AtSameWorkload-pairs[0].b.AtSameWorkload : pairs[0].a.Average-pairs[0].b.Average) is { } apart && Math.Abs(apart)<pairs[0].a.Margin)
                    problems.Add($"{own[0]} {word} than {after[0]}, because they are about equal{(workload ? " at the same workload" : "")}. Say that they are about the same");
            }
            else if(usual && after.Length==0 && (than.Success ? Usual.IsMatch(part[than.Index..]) : true))
            {
                if(!judged.Any(j=>j.Device==own[0]) && !quiet.Contains(own[0])) continue;
                var known=Of(own[0]);
                if(!known.Any(j=>j.Found.Contains(side) || j.Average is { } a && j.Usual is { } u && Math.Sign(a-u)==side))
                    problems.Add($"{own[0]} {word} than usual, which the review does not show");
            }
        }
    }
    // The measurements that a part of a sentence names, longest name first, so that "inlet flow" is not "flow".
    static string[] Measured(string part)
    {
        var found=new List<string>();
        foreach(var (metric,words) in Measurements)
        {
            if(!Regex.IsMatch(part,words,Loose)) continue;
            found.Add(metric);
            // "Pressure" alone can be either.
            if(metric=="OutletPressure" && !Regex.IsMatch(part,@"\boutlet pressure\b",Loose)) found.Add("InletPressure");
            part=Regex.Replace(part,words," ",Loose);
        }
        return found.ToArray();
    }

    // Someone who is not technical wants the few figures that matter, not all of a review.
    public bool Crowded(string answer)=>fresh.Any(e=>e.Name=="review_period") && ReadNumbers(ReadDates(Names.Replace(Normalize(answer)," "),out _)).Count(q=>q.Unit is not null and not ("hour" or "minute" or "day" or "week"))>6;

    // A person confirmed this cause in a review note, so it need not be called likely.
    bool Noted(string sentence)
    {
        static HashSet<string> Terms(string text)=>Regex.Matches(text.ToLowerInvariant(),@"\p{L}{5,}").Select(m=>m.Value).Where(w=>w is not ("because" or "there" or "their" or "which" or "first" or "after" or "check" or "caused")).ToHashSet();
        return notes.Any(n=>Terms(sentence).Intersect(Terms(n)).Count()>=3);
    }
}
