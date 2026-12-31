using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IoT.Data;

namespace Diagnostics.Lab;

// Compares an answer with a review of a period: which device stood out, in which direction, and whether nothing important is left out.
sealed partial class AnswerCheck
{
    // What a review knows about one measurement of one device. Average and Usual are for the whole period.
    record Judged(string Device,string Metric,double? Average,double? Usual,double? AtSameWorkload,int[] Found,double Margin=0,double? Before=null);
    readonly List<Judged> judged=[];
    // Devices for which something stood out, readings are missing, or nothing was found.
    readonly HashSet<string> unusual=[],gaps=[],quiet=[],reported=[],halted=[],odd=[],little=[],unjudged=[],covered=[];
    // How long a device was silent or stopped.
    readonly List<(string Device,double Hours,bool Stop)> spans=[];
    // What a person wrote about a device, or a result about two of them.
    readonly List<(string? Device,string Text)> notes=[];
    // Set when a good part of the period of the current question was not recorded.
    string? patchy;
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
    static readonly Regex Calm=new(@"\bnothing\s+(?:\w+\s+)?(?:unusual|abnormal|special|strange|wrong|out of the ordinary|stood out)\b|\b(?:no|not|n't|without)\s+(?:\w+\s+){0,2}(?:unusual|abnormal|problems?|faults?)\b|\b(?:behaved|ran|running|worked|working|was|were|stayed|performed|is|are)\s+(?:(?!more\b|less\b)\w+\s+)?(?:as usual|as normal|normal(?:ly)?|fine|as expected)\b",Loose);
    static readonly Regex Unreported=new(@"\b(?:no|not any|without)\s+(?:\w+\s+){0,3}(?:incidents?|reports?)\b",Loose);
    static readonly Regex Unlike=new(@"\b(?:not|n['’]t)\s+(?:\w+\s+)?(?:behave|react|respond|perform|act|do)\s+(?:exactly\s+)?(?:the same|alike|similarly)\b|\b(?:behaved|reacted|responded|performed|acted)\s+(?:\w+\s+)?differently\b",Loose);
    static readonly Regex Halted=new(@"\b(?:was|were|had)\s+(?:\w+\s+)?(?:stopped|off|down)\b|\bshut down\b|\bstopped\b(?!\s+(?:sending|reporting|transmitting|recording|giving))",Loose);
    static readonly Regex Slight=new(@"\b(?:slight(?:ly)?|a little|a bit|about|almost|nearly|barely|hardly|marginally|close|tiny|small)\b",Loose);
    static readonly Regex Recorded=new(@"\brecord\w*|\breadings?\b",Loose);
    static readonly Regex Better=new(@"\bmore normal(?:ly)?\b|\bbetter\b|\bcloser to (?:its|their|the)\s+(?:own\s+)?(?:usual|normal)",Loose),Worse=new(@"\bless normal(?:ly)?\b|\bworse\b|\bmore unusual(?:ly)?\b|\bfurther (?:away )?from (?:its|their|the)\s+(?:own\s+)?(?:usual|normal)",Loose);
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
        foreach(var name in ToolAnswer.Items(data,"reviewed")) covered.Add($"{name}");
        if(current && data["recordedPercent"] is { } share) patchy=$"{share}";
        // A review of only the weather station has no separate line for the weather.
        weather=$"{data["weather"]?["device"]}" is {Length:>0} station ? station : weather;
        if(data["weather"] is { } w) judged.Add(new(weather,$"{w["metric"]}",Figure(w["average"]),Figure(w["usual"]),null,[]));
        foreach(var d in ToolAnswer.Items(data,"devices"))
        {
            var id=$"{d["device"]}";
            var found=ToolAnswer.Items(d,"unusual").SelectMany(f=>ToolAnswer.Items(f,"readings")).Select(r=>(Metric:$"{r["metric"]}",Side:$"{r["direction"]}" switch {"higher than usual"=>1,"lower than usual"=>-1,_=>0})).ToArray();
            if(found.Length>0) unusual.Add(id);
            if(ToolAnswer.Items(d,"missing").Length>0) gaps.Add(id);
            var stops=ToolAnswer.Items(d,"stopped");
            if(stops.Length>0) halted.Add(id);
            spans.AddRange(stops.Select(s=>(id,Figure(s["hours"]) ?? 0,true)).Concat(ToolAnswer.Items(d,"missing").Select(g=>(id,Figure(g["hours"]) ?? 0,false))));
            if(stops.Any(s=>$"{s["everyWeek"]}"=="false")) odd.Add(id);
            if(d["tooLittleRecorded"] is not null) little.Add(id);
            if(current && ToolAnswer.Items(d,"notJudged").Any(m=>$"{m}"=="Temperature")) unjudged.Add(id);
            var rows=ToolAnswer.Items(d,"metrics");
            foreach(var metric in rows.Select(r=>$"{r["metric"]}").Union(found.Select(f=>f.Metric)))
            {
                var row=rows.FirstOrDefault(r=>$"{r["metric"]}"==metric);
                judged.Add(new(id,metric,Figure(row?["average"]),Figure(row?["usual"]),Figure(row?["atSameWorkload"]),found.Where(f=>f.Metric==metric).Select(f=>f.Side).Distinct().ToArray(),UsualRange.Margin($"{row?["unit"]}")/2,Figure(row?["weekBefore"])));
            }
            // The weather is only worth a mention when the user asked for it.
            if(current && (found.Length>0 || gaps.Contains(id) || odd.Contains(id)) && (id!=weather || Asked(id))) required.Add(id);
        }
        foreach(var i in ToolAnswer.Items(data,"incidents")) reported.Add($"{i["device"]}");
        recorded=ToolAnswer.Items(data,"notes").Any(n=>$"{n}"==PeriodQueries.Unread) ? null : reported.Count>0;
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
        // "Both got warmer" is about the two devices of the question, and "it" is the only one that was reviewed.
        bool pair=Regex.IsMatch(text,@"\b(?:both|neither|the two)\b",Loose);
        if(covered.Count==1 && Regex.IsMatch(text,@"\bits?\b",Loose)) said=covered.ToArray();
        // The host writes the outcome of compare_devices above the text, and a chart below it shows every device.
        var asked=drawn || evidence.Any(e=>e.Name=="compare_devices") ? [] : devices.Where(d=>Asked(d) && fresh.Any(e=>e.Result.Contains($"\"{d}\""))).ToArray();
        var left=required.Concat(asked.Length>1 && !(asked.Length==2 && pair) ? asked : []).Distinct().Except(said).Select(d=>required.Contains(d) ? $"what stood out for {d}" : $"how {d} did");
        if(patchy is not null && !Regex.IsMatch(text,@"\b(?:not|nothing|un|only|no|without|missing|part|few)\b[^.\n]{0,60}\b(?:record\w*|readings?)\b|\b(?:record\w*|readings?)\b[^.\n]{0,60}\b(?:only|missing|not|off|part|gaps?)\b",Loose)) left=left.Append($"that only {patchy}% of the period was recorded");
        // "Nothing unusual" is more than the review knows about a temperature that it could not compare.
        if(unjudged.Count>0 && Calm.IsMatch(text) && !Regex.IsMatch(text,@"\btemperatures?\b|\bheat|\b(?:hot|warm|cool|cold)(?:ter|er|test|est)?\b|\bcannot\b|\bcan't\b",Loose)) left=left.Append($"that the temperature of {string.Join(" and ",unjudged)} could not be compared with usual");
        return (SameWorkload.IsMatch(asks) && fresh.Any(e=>e.Result.Contains("\"atSameWorkload\"")) && !Regex.IsMatch(text,@"\b(?:work)?load\b|\bequally\b|\bas hard\b",Loose) ? left.Append("the comparison at the same workload") : left).ToArray();
    }

    void CheckReview(string text,List<string> problems)
    {
        if(!reviewed) return;
        string[] subject=[];
        var sentences=Regex.Split(text,@"(?<=[.!?;])\s+|\n+").Where(s=>s.Trim().Length>0).ToArray();
        for(int n=0;n<sentences.Length;n++)
        {
            var sentence=sentences[n];
            var about=About(sentence);
            var prior=subject;
            bool named=about.Length>0,specific=Measurements.Any(m=>Regex.IsMatch(sentence,m.Words,Loose));
            if(named) subject=about;
            if(recorded!=false && Unreported.Match(sentence) is {Success:true} none && !(recorded==true && named && !about.Any(reported.Contains)))
                problems.Add($"\"{none.Value}\", because {(recorded is null ? "the incident reports could not be read" : "there is an incident report from that time")}");
            if(alike && Unlike.Match(sentence) is {Success:true} unlike) problems.Add($"\"{unlike.Value}\", because both did the same against their own usual. Only their values differ, as for any two devices. Say that they behaved the same way");
            if(Calm.Match(sentence) is {Success:true} calm && !specific && !Partial.IsMatch(sentence))
            {
                // "Pump-01 stood out, while nothing unusual was found for Pump-02" is about two devices.
                var part=Clauses(sentence).FirstOrDefault(p=>Calm.IsMatch(p)) ?? sentence;
                var whose=Whose(part,about,prior);
                string[] Of(IEnumerable<string> set)=>(About(part).Length>0 || named || Pronoun.IsMatch(part) ? whose.Length==1 || About(part).Length>0 ? whose : [] : set.Where(d=>d!=weather || Asked(d))).Intersect(set).ToArray();
                if(Of(unusual) is {Length:>0} wrong) problems.Add($"\"{calm.Value}\", because something stood out for {string.Join(" and ",wrong)}");
                else if(Of(odd) is {Length:>0} idle) problems.Add($"\"{calm.Value}\", because {string.Join(" and ",idle)} stopped at an unusual time");
                else if(!Recorded.IsMatch(part) && Of(gaps) is {Length:>0} silent) problems.Add($"\"{calm.Value}\", because readings of {string.Join(" and ",silent)} are missing for a while. Its condition in that time is unknown");
                else if(!Recorded.IsMatch(sentence+" "+(n+1<sentences.Length ? sentences[n+1] : "")) && Of(little) is {Length:>0} thin) problems.Add($"\"{calm.Value}\", because too little was recorded of {string.Join(" and ",thin)}. Say that it is only about the part that was recorded");
            }
            else if(Trouble.Match(sentence) is {Success:true} trouble && !Negative.IsMatch(sentence) && !Regex.IsMatch(sentence,@"\b(?:reports?|reported|incidents?|alarms?)\b",Loose) &&
                Whose(Clauses(sentence).FirstOrDefault(p=>Trouble.IsMatch(p)) ?? sentence,about,prior) is {Length:>0} blamed && blamed.All(d=>quiet.Contains(d) && !reported.Contains(d)))
                problems.Add($"\"{trouble.Value}\", because nothing unusual was found for {string.Join(" and ",blamed)}");
            if(Halted.IsMatch(sentence) && !Negative.IsMatch(sentence) && about.Length>0 && about.All(d=>gaps.Contains(d) && (!halted.Contains(d) ||
                // It also stopped at another time, so the length tells which one is meant.
                ReadNumbers(ReadDates(Names.Replace(sentence," "),out _)).Where(q=>q.Unit=="hour").ToArray() is {Length:>0} lengths && lengths.All(q=>Lasted(d,q.Number,false) && !Lasted(d,q.Number,true)))))
                problems.Add($"that {string.Join(" and ",about)} was stopped, because only its readings are missing. Say that its condition in that time is unknown");
            // Which of two devices did better, when only one of them stood out.
            if(!Negative.IsMatch(sentence) && (Better.IsMatch(sentence),Worse.IsMatch(sentence)) is var (better,worse) && better!=worse &&
                About(Regex.Split(sentence,@"\bthan\b",Loose)[0]) is [var one] && covered.Count==2 && covered.Contains(one) && covered.First(d=>d!=one) is var rival && (better ? unusual.Contains(one) && quiet.Contains(rival) : quiet.Contains(one) && unusual.Contains(rival)))
                problems.Add($"that {one} did {(better ? "better" : "worse")}, because something stood out for {(better ? one : rival)} and not for {(better ? rival : one)}");
            foreach(var note in notes.Where(n=>n.Device is not null && about.Length>0 && !about.Contains(n.Device) && Shares(sentence,n.Text)>=3))
                problems.Add($"what a person found at {note.Device}, which is not about {string.Join(" and ",about)}");
            Directions(sentence,prior,problems);
        }
    }
    bool Lasted(string device,double hours,bool stop)=>spans.Any(s=>s.Device==device && s.Stop==stop && Math.Abs(s.Hours-hours)<0.6);
    // The parts of a sentence that can be about different devices. "Pump-01 and Pump-02 ran normally" stays one part.
    string[] Clauses(string sentence,string more="")
    {
        var name=$@"(?:{string.Join('|',devices.Select(d=>Regex.Escape(Kind(d))).DefaultIfEmpty("-").Distinct())})[\s-]?\d+";
        return Regex.Split(sentence,$@"[;:]\s|(?<!{name}),\s|,\s(?!{name})|\s(?:while|but|whereas{more}|(?<!{name}\s)and|and(?!\s{name}))\s",Loose);
    }
    static readonly Regex Pronoun=new(@"\b(?:it|its)\b",Loose);
    // "It" is the device of the sentence before, also when another one follows: "It pumped less, while Pump-02 ran normally".
    string[] Whose(string part,string[] about,string[] prior)=>About(part) is {Length:>0} own ? own : Pronoun.IsMatch(part) && prior.Length>0 ? prior : about.Length>0 ? about : prior;

    // "Higher than usual" and "warmer than Pump-02" must agree with the review.
    void Directions(string sentence,string[] subject,List<string> problems)
    {
        bool workload=SameWorkload.IsMatch(sentence);
        // "Higher than usual for that workload" is not about the workload.
        var text=Regex.Replace(sentence,@"\b(?:at|for|with|under|given)\s+(?:(?:the|that|this|its|their|a|an|same|similar|equal|such)\s+)+(?:work)?load(?:\s+and\s+(?:the\s+)?weather)?\b","",Loose);
        if(Regex.IsMatch(text,@"\b(?:not|never|neither|nor)\b|n['’]t\b",Loose)) return;
        bool usual=Usual.IsMatch(text);
        // Devices named so far, first those of the sentence before.
        string[]? named=null;
        var whole=About(text);
        foreach(var part in Clauses(text,"|because|although|though|so|since|as"))
        {
            var metrics=Measured(part);
            var direct=About(Regex.Split(part,@"\bthan\b",Loose)[0]);
            var so=named ?? (Pronoun.IsMatch(part) && subject.Length>0 || whole.Length!=1 ? subject : whole);
            if(direct.Length>0) named=direct;
            var (up,down)=(Up.Match(part),Down.Match(part));
            if(metrics.Length==0 || up.Success==down.Success) continue;
            int side=up.Success ? 1 : -1;
            var word=(up.Success ? up : down).Value;
            var than=Regex.Match(part,@"\bthan\b",Loose);
            var after=than.Success ? About(part[than.Index..]) : [];
            bool implied=false;
            var own=direct.Length>0 ? direct : so.Except(after).ToArray();
            if(metrics.All(m=>m=="OutdoorTemperature")) own=judged.Where(j=>j.Metric=="OutdoorTemperature").Select(j=>j.Device).Distinct().ToArray();
            Judged[] Of(string device)=>judged.Where(j=>j.Device==device && metrics.Contains(j.Metric)).ToArray();
            // "Warmer than the week before"
            if(than.Success && after.Length==0 && Regex.IsMatch(part[than.Index..],@"\b(?:before|earlier|previous)\b",Loose))
            {
                foreach(var each in own.Where(d=>Of(d) is {Length:>0} rows && rows.All(j=>j.Before is not null && (j.Average-j.Before)*side<=0))) problems.Add($"{each} {word} than before, which the review does not show");
                continue;
            }
            // "Both pumps were warmer than usual" is about each of them.
            if(usual && after.Length==0 && direct.Length>1) foreach(var each in direct) AgainstUsual(each);
            if(own.Length!=1) continue;
            // "At the same workload Pump-02 pumped more" compares with the other device.
            if(workload && !usual && after.Length==0 && judged.Where(j=>j.AtSameWorkload is not null).Select(j=>j.Device).Distinct().ToArray() is {Length:2} two && two.Contains(own[0])) (after,implied)=(two.Where(d=>d!=own[0]).ToArray(),true);
            if(after.Length==1 && after[0]!=own[0])
            {
                var pairs=Of(own[0]).Join(Of(after[0]),a=>a.Metric,b=>b.Metric,(a,b)=>(a,b)).ToArray();
                bool Agrees(double? a,double? b)=>a is { } x && b is { } y && Math.Sign(x-y)==side;
                if(pairs.Length>0 && pairs.All(p=>p.a.Average is not null && p.b.Average is not null) && !pairs.Any(p=>Agrees(p.a.Average,p.b.Average) || workload && Agrees(p.a.AtSameWorkload,p.b.AtSameWorkload)))
                    problems.Add($"{own[0]} {word} than {after[0]}, which the comparison does not show");
                // As in the review itself, a difference this small is no difference to someone who asks which one did better.
                else if(pairs.Length==1 && !Slight.IsMatch(sentence) &&
                    (workload && (implied || pairs[0].a.AtSameWorkload is not null) ? pairs[0].a.AtSameWorkload-pairs[0].b.AtSameWorkload : pairs[0].a.Average-pairs[0].b.Average) is { } apart && Math.Abs(apart)<pairs[0].a.Margin)
                    problems.Add($"{own[0]} {word} than {after[0]}, because they are about equal{(workload ? " at the same workload" : "")}. Say that they are about the same");
            }
            else if(usual && after.Length==0 && (than.Success ? Usual.IsMatch(part[than.Index..]) : true)) AgainstUsual(own[0]);
            void AgainstUsual(string device)
            {
                if(!judged.Any(j=>j.Device==device) && !quiet.Contains(device)) return;
                // Without a usual value, as in the only heatwave of the year, the week before is all there is.
                var apart=Of(device).Select(j=>(j.Margin,Found:j.Found.Contains(side),Difference:(j.Average-(j.Usual ?? j.Before) ?? 0)*side)).ToArray();
                if(!apart.Any(a=>a.Found || a.Difference>0 && (a.Difference>=a.Margin || Slight.IsMatch(sentence)))) problems.Add($"{device} {word} than usual, which the review does not show");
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
        // What was not recorded is a fact of the review.
        if(reviewed && Regex.IsMatch(sentence,@"\bbecause\b[^.]*\b(?:(?:not|no|nothing|only|missing)\b[^.]*\b(?:record\w*|readings?)|recording\s+was\s+(?:off|not))\b",Loose)) return true;
        // So is what the result says about two devices that only seem related.
        if(unrelated.Count>0 && Regex.IsMatch(sentence,@"\bboth\b[^.]*\b(?:busy|work\w*|hours|times|weather)\b",Loose)) return true;
        return notes.Any(n=>(n.Device is null || About(sentence) is var about && (about.Length==0 || about.Contains(n.Device))) && Shares(sentence,n.Text)>=3 &&
            // The reason itself has to come from the note, not only some words of the sentence.
            (Terms(Regex.Match(sentence,@"\b(?:because|due to)\b(?<why>.*)",Loose|RegexOptions.Singleline).Groups["why"].Value) is var why && (why.Count<3 || why.Intersect(Terms(n.Text)).Count()>0.6*why.Count)));
    }
    static int Shares(string sentence,string note)=>Terms(sentence).Intersect(Terms(note)).Count();
    static HashSet<string> Terms(string text)=>Regex.Matches(text.ToLowerInvariant(),@"\p{L}{5,}").Select(m=>m.Value).Where(w=>w is not ("because" or "there" or "their" or "which" or "first" or "after" or "check" or "caused")).ToHashSet();
}
