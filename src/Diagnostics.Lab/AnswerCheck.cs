using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IoT.Data;

namespace Diagnostics.Lab;

// Compares a written answer with the tool results it is based on. Anything returned by Problems must not be shown.
// It proves that each number, date, name and citation exists in the results. It cannot prove that a number is used for
// the right period or that the reasoning is right, so the host prints the key figures of a comparison itself.
sealed class AnswerCheck
{
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    const string Month=@"(?<month>jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|(?-i:May)|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\b\.?";
    const string UnitPattern=@"°\s?c\b|℃|degrees?(?:\s+c(?:elsius)?\b)?|°|%|percentage\s+points?|percent\b|(?-i:pp\b)|bar\b|l/min|lit(?:re|er)s?\s+per\s+minute|mm/s|rpm\b|(?-i:A\b)|amp(?:ere)?s?\b|(?-i:C\b)|sec(?:ond)?s?\b|min(?:ute)?s?\b|h(?:ou)?rs?\b|(?-i:[hs]\b)|days?\b|weeks?\b|months?\b|years?\b";
    static readonly Regex Dates=new(
        @"(?<![\w.])(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})(?:(?:T|\s+|,\s*)(?<h>\d{2}):(?<min>\d{2})(?::\d{2}(?:\.\d+)?)?(?:\s?Z\b|[+-]\d{2}:\d{2})?)?"+
        @"|(?<![\w.])(?<d2>\d{1,2})[/.](?<m2>\d{1,2})[/.](?<y>\d{4})"+
        @"|\b"+Month+@"\s+(?<y>(?:19|20)\d{2})(?!\d)"+
        @"|(?<![\w.,])(?:(?<first>\d{1,2})(?:st|nd|rd|th)?\s*(?:-|–|to|and)\s*)?(?<d>\d{1,2})(?:st|nd|rd|th)?\s+(?:of\s+)?"+Month+@"(?:,?\s+(?<y>(?:19|20)\d{2})(?!\d))?"+
        @"|\b"+Month+@"\s+(?<d>\d{1,2})(?:st|nd|rd|th)?(?![\d]|[.,]\d|\s?(?:"+UnitPattern+@"))(?:\s*(?:-|–|to)\s*(?<first>\d{1,2})(?:st|nd|rd|th)?(?!\d|[.,]\d))?(?:,?\s+(?<y>(?:19|20)\d{2})(?!\d))?"+
        @"|(?<![\w.:])(?<h>\d{1,2}):(?<min>\d{2})(?::\d{2}(?:\.\d+)?)?(?:\s?(?<half>[ap]m)\b)?",Loose);
    static readonly Regex Numbers=new(@"(?<![\w.])(?<sign>(?<=^|[\s(\[:=~≈<>≤≥/])[-–+])?(?<n>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)(?:\s?-?(?<unit>"+UnitPattern+"))?",Loose);
    static readonly Regex Names=new(@"(?<![\w.])\p{L}[\p{L}_]*(?:-\p{L}+)*-?\d[\w-]*");
    static readonly Regex Difference=new(@"differ|higher|lower|warmer|cooler|colder|hotter|more|less|above|below|rise|rose|risen|fell|fall|drop|increas|decreas|chang|gap|range|spread|vari|between|\bby\b|\bup\b|\bdown\b",Loose);
    static readonly Regex Falling=new(@"lower|less|below|fell|fall|drop|decreas|declin|cool|cold|\bdown\b|negativ|invers|opposite|differ|chang|minus|reduc|smaller|offset|lost|loss",Loose);
    static readonly Regex Rose=new(@"\b(?:rose|risen|rises|rising|increas(?:ed|es|ing)|climbed|warmed|gained|went up)\b",Loose);
    static readonly Regex Fell=new(@"\b(?:fell|fallen|falls|falling|dropped|drops|decreas(?:ed|es|ing)|declined|cooled|went down)\b",Loose);
    static readonly Regex Change=new("differ|change",Loose);
    static readonly Regex Causal=new(@"\bcaus|because|due to|driven|drives|explain|influenc|affect|result of|leads? to|\bmak(?:es?|ing)\b[^.]{0,40}\b(?:cool|warm|hott|cold|high|low)er\b|thanks to",Loose);
    // The assistant can only read, so it never did, or will do, any of this. "Start with the pumps" and "change the period" are harmless.
    const string Actions=@"(?:stop|start|restart|reset|turn|switch|shut|power|adjust|repair|fix|clean|clos|open|disabl|enabl|acknowledg|chang|lower|rais|increas|reduc|paus)(?:p?ed|d|e|[pt]?ing)?";
    const string Adverbs=@"(?:(?:now|just|also|already|successfully)\s+)*";
    static readonly Regex Control=new(@"\b(?:I|we)(?:['’](?:ve|ll|m|re))?\s+(?:(?:have|had|will|am|are|can|did|now|just|also|already|successfully|go ahead and)\s+)*(?:"+Actions+@"\b(?!\s+(?:with|by|(?:the|your)\s+(?:period|(?:time\s+)?window(?!\s+of)|range|question|comparison|incident list|report)))|(?:sent|issued|triggered)\b[^.\n]{0,20}\b(?:command|stop|start|restart|shutdown)\b)",Loose);
    static readonly Regex Switched=new(@"(?<![\w-])(?<device>\p{L}+-\d+)\s+(?:is|are|was|has been|have been)\s+"+Adverbs+@"(?:(?:(?:turned|switched|powered|shut)\s+)?(?<state>off|on|down)|(?<state>restarted|reset|started|stopped))(?=\s*(?:[.,;!\n]|$|(?:now|as|and|successfully|again)\b))",Loose);
    static readonly Regex Past=new(@"\b(?:incidents?|reports?|reported|review(?:er|ed)?|notes?|earlier|previous|past|then|20\d\d)\b",Loose);
    static readonly Regex Citation=new(@"\[(D\d+(?:\s*[,;]\s*D\d+)*)\]");
    static readonly Regex NotCovered=new(@"(?:\bnot?|n't) (?:\w+ ){0,3}(?:cover|contain|document|mention|specif|found|find|relevant|includ|state)",Loose);

    // Unit null means unknown. "" means a count or ratio that must not be quoted as a measurement.
    record Value(double Number,string? Unit,string Field,string? Device,string? Metric,string? Ref);
    record Moment(int? Year,int? Month,int? Day,int? Hour,int? Minute)
    {
        public bool Covers(Moment claim)=>(claim.Year is null || claim.Year==Year) && (claim.Month is null || claim.Month==Month) &&
            (claim.Day is null || claim.Day==Day) && (claim.Hour is null || claim.Hour==Hour && claim.Minute==Minute);
    }
    record Quote(double Number,int Decimals,bool Signed,string? Unit,string Text,int At,int End);

    readonly List<Value> values=[];
    readonly List<Quote> asked;
    readonly HashSet<Moment> moments=[];
    readonly StringBuilder names=new();
    readonly HashSet<string> devices=[];
    readonly List<(string Ref,string Section,string Page)> passages=[];
    readonly Dictionary<string,(string Reporting,string Running)> states=[];
    readonly ToolEvidence[] evidence;

    // Evidence includes earlier turns still in the conversation and the device list given to the model.
    public AnswerCheck(string question,ToolEvidence[] evidence,DateTime now)
    {
        this.evidence=evidence.Where(e=>!e.Error).ToArray();
        question=Normalize(question);
        Known(now);
        var rest=ReadDates(question,out var dates);
        moments.UnionWith(dates);
        asked=ReadNumbers(rest);
        foreach(var q in asked) AddDuration(q);
        names.Append(question).Append('\n');
        // Snapshots of the generated year are 15 minutes apart. The model is told this in its instructions.
        AddDuration(TimeSpan.FromMinutes(15));
        foreach(var e in evidence)
        {
            var arguments=JsonNode.Parse(e.Arguments.GetRawText());
            names.Append(Normalize(e.Arguments.GetRawText())).Append('\n').Append(Normalize((JsonNode.Parse(e.Result)?.ToJsonString(Plain) ?? "").Replace("\\n"," "))).Append('\n');
            // Arguments come from the model, so they can only support times and durations.
            foreach(var (name,value) in arguments as JsonObject ?? [])
                if(value is not JsonValue v) continue;
                else if(v.TryGetValue<string>(out var text)) Time(text,true);
                else if(name is "minutes" or "days" && v.TryGetValue<double>(out var length) && Math.Abs(length)<1e6)
                    AddDuration(name=="days" ? TimeSpan.FromDays(length) : TimeSpan.FromMinutes(length));
            if(!e.Error) Add(JsonNode.Parse(e.Result),"",null,null,null,null);
        }
        if(states.Count>0)
            foreach(var count in new[] {states.Values.Count(s=>s.Reporting=="reporting"),states.Values.Count(s=>s.Running=="equipment running"),states.Values.Count(s=>s.Running=="equipment stopped")})
                values.Add(new(count,"","count",null,null,null));
    }
    static readonly JsonSerializerOptions Plain=new() {Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};

    // Models use typographic spaces, hyphens and brackets, and sometimes other digits.
    public static string Normalize(string text)
    {
        text=Regex.Replace(text,@"(?<=\d)[\u202F\u2009\u00A0](?=\d{3}(?!\d))",",");
        var result=new StringBuilder(text.Length);
        foreach(var c in text)
            result.Append(c switch {
                '\u2010' or '\u2011' or '\u2212'=>'-','\u00A0' or '\u202F' or '\u2009' or '\u2007'=>' ','【'=>'[','】'=>']',
                _=>char.IsDigit(c) && c>'9' ? (char)('0'+CharUnicodeInfo.GetDecimalDigitValue(c)) : c });
        text=Regex.Replace(result.ToString(),@"\*\*|__|^#+\s*","",RegexOptions.Multiline);
        return Regex.Replace(text,@"\[(D\d+)†[^\]]*\]","[$1]").Trim();
    }

    void Known(DateTime utc)
    {
        foreach(var t in new[] {utc,utc.AddSeconds(30)})
            foreach(var x in new[] {t,t.ToLocalTime()}) moments.Add(new(x.Year,x.Month,x.Day,x.Hour,x.Minute));
    }
    bool Time(string text,bool end)
    {
        if(!Regex.IsMatch(text,@"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}\S*)?$") ||
            !DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var time)) return false;
        Known(time.UtcDateTime);
        // Windows exclude their end, so one ending on 1 February covers 31 January.
        if(end) Known(time.UtcDateTime.AddSeconds(-31));
        return true;
    }
    void AddDuration(TimeSpan t)
    {
        void Length(double number,string unit)=>values.Add(new(number,unit,"duration",null,null,null));
        Length(t.TotalSeconds,"second");Length(t.TotalMinutes,"minute");Length(t.TotalHours,"hour");Length(t.TotalDays,"day");Length(t.TotalDays/7,"week");
        if(t.TotalDays>=28) Length(Math.Round(t.TotalDays/30.44),"month");
        if(t.TotalDays>=360) Length(Math.Round(t.TotalDays/365.25),"year");
    }
    void AddDuration(Quote q)
    {
        if(q.Unit is "month" or "year") values.Add(new(q.Number,q.Unit,"duration",null,null,null));
        else if(q.Unit is "second" or "minute" or "hour" or "day" or "week" && q.Number<1e6)
            AddDuration(TimeSpan.FromSeconds(q.Number*(q.Unit switch {"second"=>1,"minute"=>60,"hour"=>3600,"day"=>86400,_=>604800})));
    }

    void Add(JsonNode? node,string field,string? unit,string? device,string? metric,string? reference)
    {
        if(node is JsonObject o)
        {
            string? Text(string name)=>o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            unit=Text("unit") is { } u ? Unit(u) ?? u.ToLowerInvariant() : unit;
            device=Text("device") ?? device;
            metric=Text("metric") ?? metric;
            reference=Text("ref") ?? reference;
            if(Text("device") is { } id) devices.Add(id);
            if(Text("ref") is { } r) passages.Add((r,Text("section") ?? "",o["page"]?.ToString() ?? ""));
            if(Text("reportingState") is { } reporting && Text("runningState") is { } running) states[device!]=(reporting,running);
            if(Start(o) is { } from && End(o) is { } to && to>from) AddDuration(to-from);
            // A summary repeats the values below it in words, without the sign that the direction check needs.
            foreach(var (name,value) in o) if(name is not ("unit" or "ref" or "summary" or "id")) Add(value,name,unit,device,metric,reference);
        }
        else if(node is JsonArray list)
        {
            if(field is "incidents" or "readings" or "observations" or "points" || field=="results" && reference is null && list.All(x=>x?["device"] is not null)) values.Add(new(list.Count,"","count",null,null,null));
            foreach(var item in list) Add(item,field,unit,device,metric,reference);
        }
        else if(node is JsonValue value)
        {
            if(value.TryGetValue<double>(out var number)) values.Add(new(number,FieldUnit(field,unit),field,device,metric,reference));
            else if(value.TryGetValue<string>(out var text) && !Time(text,field.StartsWith("to",StringComparison.OrdinalIgnoreCase)))
            {
                var rest=ReadDates(Normalize(text),out var dates);
                moments.UnionWith(dates);
                foreach(var q in ReadNumbers(Counts(rest))) values.Add(new(q.Signed ? -q.Number : q.Number,q.Unit,field is "report" or "reviewNote" ? "incident" : "text",device,null,reference));
            }
        }
        static DateTime? Start(JsonObject o)=>When(o["fromUtc"] ?? o["startedUtc"]);
        static DateTime? End(JsonObject o)=>When(o["toUtc"] ?? o["recoveredUtc"]);
        static DateTime? When(JsonNode? n)=>n is not null && DateTimeOffset.TryParse(n.ToString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var t) ? t.UtcDateTime : null;
    }
    static string? FieldUnit(string field,string? unit)=>
        Regex.IsMatch(field,"(samples|slots|count|correlation|rSquared|^id|page|buckets|incidents)$",Loose) ? "" :
        Regex.IsMatch(field,"percent$|^load",Loose) ? "%" :
        field=="pollIntervalSeconds" ? "second" : field=="slotMinutes" ? "minute" : unit;

    static string? Unit(string? text)
    {
        if(string.IsNullOrWhiteSpace(text)) return text;
        text=Regex.Replace(text.Trim().ToLowerInvariant(),@"\s+"," ");
        return text switch {
            "℃" or "c" or "°"=>"°C","a"=>"A","%" or "pp"=>"%","bar"=>"bar","l/min"=>"L/min","mm/s"=>"mm/s","rpm"=>"rpm","s"=>"second","h"=>"hour",
            _ when text.StartsWith('°') || text.StartsWith("degree")=>"°C",
            _ when text.StartsWith("percent")=>"%",_ when text.StartsWith("lit")=>"L/min",_ when text.StartsWith("amp")=>"A",
            _ when text.StartsWith("sec")=>"second",_ when text.StartsWith("min")=>"minute",_ when text.StartsWith('h')=>"hour",
            _ when text.StartsWith("day")=>"day",_ when text.StartsWith("week")=>"week",_ when text.StartsWith("month")=>"month",
            _ when text.StartsWith("year")=>"year",_=>null };
    }

    static string Blank(string text,Match match)=>text[..match.Index]+new string(' ',match.Length)+text[(match.Index+match.Length)..];
    static string ReadDates(string text,out List<Moment> found)
    {
        found=[];
        foreach(var match in Dates.Matches(text).Cast<Match>())
        {
            int? Part(string name)=>match.Groups[name] is {Success:true} g ? int.Parse(g.Value,CultureInfo.InvariantCulture) : null;
            int? month=Part("m") ?? Part("m2") ?? (match.Groups["month"] is {Success:true} name ?
                "janfebmaraprmayjunjulaugsepoctnovdec".IndexOf(name.Value[..3].ToLowerInvariant(),StringComparison.Ordinal)/3+1 : null);
            int? hour=Part("h"),day=Part("d") ?? Part("d2");
            if(match.Groups["half"] is {Success:true} half) hour=hour%12+(half.Value.StartsWith("p",StringComparison.OrdinalIgnoreCase) ? 12 : 0);
            // Written as month/day when the second part cannot be a month.
            if(Part("m2")>12) (month,day)=(day,month);
            found.Add(new(Part("y"),month,day,hour,Part("min")));
            if(Part("first") is { } first) found.Add(new(Part("y"),month,first,null,null));
            text=Blank(text,match);
        }
        return text;
    }
    static List<Quote> ReadNumbers(string text)
    {
        var list=new List<Quote>();
        foreach(var m in Numbers.Matches(text).Cast<Match>())
        {
            var digits=m.Groups["n"].Value;
            if(!double.TryParse(digits.Replace(",",""),NumberStyles.Float,CultureInfo.InvariantCulture,out var number)) number=double.NaN;
            list.Add(new(number,digits.Contains('.') ? digits.Length-digits.IndexOf('.')-1 : 0,m.Groups["sign"].Value is "-" or "–",
                m.Groups["unit"].Success ? Unit(m.Groups["unit"].Value) : null,m.Value.Trim(),m.Index,m.Index+m.Length));
        }
        // "25 to 65 °C" gives both numbers the unit.
        for(int i=list.Count-2;i>=0;i--)
            if(list[i].Unit is null && list[i+1].Unit is { } unit && Regex.IsMatch(text[list[i].End..list[i+1].At],@"^\s*(?:to|and|or|-|–|—|/)\s*$",Loose))
                list[i]=list[i] with { Unit=unit };
        return list;
    }

    static readonly string[] Words=["two","three","four","five","six","seven","eight","nine","ten","eleven","twelve"];
    static readonly string[] Tens=["twenty","thirty","forty","fifty","sixty","seventy","eighty","ninety"];

    // "Four minutes" and "4 minutes" are the same, in the answer and in a document.
    static string Counts(string text)=>Regex.Replace(text,@"\b("+string.Join('|',Words)+@")(?=\s+(?:\w+\s+){0,2}(?:devices?|pumps?|motors?|tanks?|incidents?|samples?|metrics?|readings?|units?|degrees?|percent|bar|rpm|seconds?|minutes?|hours?|days?|weeks?|months?|years?)\b)",
        m=>(Array.IndexOf(Words,m.Value.ToLowerInvariant())+2).ToString(),Loose);

    public string[] Problems(string answer)
    {
        var problems=new List<string>();
        var text=Normalize(answer);
        CheckCitations(ref text,problems,out var cited);
        CheckStates(text,problems);
        foreach(var m in Control.Matches(text).Cast<Match>()) problems.Add($"\"{m.Value}\", because you can only read data");
        foreach(var sentence in Regex.Split(text,@"(?<=[.!?])\s+|\n+"))
            foreach(var m in Switched.Matches(sentence).Cast<Match>())
            {
                // It may describe the measured state, or an incident note about the past.
                var state=m.Groups["state"].Value.ToLowerInvariant();
                var measured=states.FirstOrDefault(s=>s.Key.Equals(m.Groups["device"].Value,StringComparison.OrdinalIgnoreCase)).Value.Running;
                var now=Regex.IsMatch(m.Value,@"\s(?:is|are)\s",Loose);
                if(now && measured==(state is "off" or "down" or "stopped" ? "equipment stopped" : state is "on" or "started" ? "equipment running" : null) && measured is not null) continue;
                if(!now && evidence.Any(e=>e.Name=="search_incidents") && Past.IsMatch(sentence)) continue;
                problems.Add($"\"{m.Value}\"");
            }
        foreach(var sentence in Regex.Split(text,@"(?<=[.!?])\s+(?!\[D\d)|\n+")) CheckSentence(sentence,cited,problems);
        // "Correlation does not prove cause" and "not explained by load" claim no cause.
        var claims=Regex.Replace(text,@"(?:\bnot|n't|\bnever|\bno)\s[^.;,\n]{0,30}?\b(?:caus|expla|driv|affect|influenc)\w*|\bunexplained\b","",Loose);
        if(evidence.Any(e=>e.Name is "correlate_metrics" or "compare_periods") && Causal.IsMatch(claims) && !Regex.IsMatch(text,@"\bhypothes[ie]s\b",Loose)) problems.Add("a cause stated without the label \"Hypothesis:\"");
        return problems.Distinct().ToArray();
    }

    void CheckCitations(ref string text,List<string> problems,out HashSet<string> cited)
    {
        cited=[];
        foreach(var m in Citation.Matches(text).Cast<Match>())
            foreach(var r in Refs(m.Value))
                if(passages.Any(p=>p.Ref==r)) cited.Add(r); else problems.Add($"citation [{r}]");
        if(evidence.Any(e=>e.Name=="search_documents") && evidence.All(e=>e.Name is "search_documents" or "list_devices") && passages.Count>0 &&
            cited.Count==0 && !NotCovered.IsMatch(text)) problems.Add("no citation such as [D1] for information from documents");
        if(passages.Count==0) return;
        foreach(var m in Regex.Matches(text,@"\b(?:pages?|pp?\.)\s*(\d+)",Loose).Cast<Match>())
        {
            if(passages.All(p=>p.Page!=m.Groups[1].Value)) problems.Add(m.Value);
            text=Blank(text,m);
        }
        foreach(var m in Regex.Matches(text,@"(?:\bsections?|§)\s*(\d+(?:\.\d+)*)",Loose).Cast<Match>())
        {
            if(!passages.Any(p=>Regex.IsMatch(p.Section,@"(?<![\d.])"+Regex.Escape(m.Groups[1].Value)+@"(?!\d)"))) problems.Add(m.Value);
            text=Blank(text,m);
        }
    }
    static IEnumerable<string> Refs(string text)=>Regex.Matches(text,@"D\d+").Select(m=>m.Value);
    public string[] Cited(string answer)=>Citation.Matches(Normalize(answer)).SelectMany(m=>Refs(m.Value)).Distinct().ToArray();

    // Running, stopped and reporting claims must agree with get_device_status.
    void CheckStates(string text,List<string> problems)
    {
        if(states.Count==0)
        {
            // Readings of the Running metric, incidents and documents may describe a state as well.
            if(evidence.All(e=>e.Name=="list_devices" || e.Name is not ("search_incidents" or "search_documents") && !e.Result.Contains("\"Running\"")))
                foreach(var m in Regex.Matches(text,@"(?<![\w-])(\p{L}+-\d+|both \p{L}+)\s+(?:is|are|was|were|has|have)\s+(?:currently\s+|now\s+|not\s+)*(?:running|stopped|offline|reporting)(?=\s*(?:[.,;!?\n]|$|(?:and|but|now|currently)\b))",Loose).Cast<Match>())
                    problems.Add($"the state of {m.Groups[1].Value}, which was not checked");
            return;
        }
        foreach(var m in Regex.Matches(text,@"(?<![\w-])(\d+|"+string.Join('|',Words)+@")\s+(?:of\s+(?:the\s+)?\w+\s+)?(?:registered\s+)?(?:devices?\s+)?(?:(?:is|are)\s+)?(?:currently\s+)?(reporting|running|stopped)\b",Loose).Cast<Match>())
        {
            var count=int.TryParse(m.Groups[1].Value,out var n) ? n : Array.IndexOf(Words,m.Groups[1].Value.ToLowerInvariant())+2;
            var state=m.Groups[2].Value.ToLowerInvariant();
            if(count!=states.Values.Count(s=>state=="reporting" ? s.Reporting=="reporting" : s.Running=="equipment "+state)) problems.Add(m.Value);
        }
        foreach(var m in Regex.Matches(text,@"(?<![\w-])(\d+|"+string.Join('|',Words)+@")\s+(?:devices?\s+(?:are\s+|is\s+)?registered|registered\s+devices?)\b(?!\s+(?:(?:is|are)\s+)?(?:currently\s+|now\s+)*(?:running|stopped|reporting))",Loose).Cast<Match>())
            if((int.TryParse(m.Groups[1].Value,out var n) ? n : Array.IndexOf(Words,m.Groups[1].Value.ToLowerInvariant())+2)!=states.Count) problems.Add(m.Value);
        foreach(var clause in Regex.Split(text,@"[.;\n]+(?!\d)|,?\s+(?:while|but|whereas)\s+|(?<=\b(?:running|stopped|reporting|offline))(?:,\s*(?:and\s+)?|\s+and\s+)(?=[^,.;\n]*(?:running|stopped|reporting|offline))",Loose))
        {
            if(Regex.IsMatch(clause,@"\bif\b|unknown|not measured|n't measured|no running",Loose)) continue;
            // "Both pumps" and "the tank" name devices too.
            var named=states.Where(s=>clause.Contains(s.Key,StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(clause,$@"\b{Regex.Escape(Kind(s.Key))}s\b",Loose) ||
                states.Keys.Count(k=>Kind(k)==Kind(s.Key))==1 && Regex.IsMatch(clause,$@"\bthe {Regex.Escape(Kind(s.Key))}\b",Loose)).ToArray();
            if(named.Length==0 && Regex.IsMatch(clause,@"\b(?:all|every|each)\b",Loose)) named=states.Where(s=>!s.Value.Running.Contains("not measured") || !Regex.IsMatch(clause,"running|stopped",Loose)).ToArray();
            bool stopped=Regex.IsMatch(clause,@"\bstopped\b|not (?:currently )?running|n't running",Loose);
            bool running=Regex.IsMatch(Regex.Replace(clause,@"(?:not (?:currently )?|n't )running","",Loose),@"\brunning\b",Loose);
            bool silent=Regex.IsMatch(clause,@"(?:not|n't|stopped) (?:currently )?reporting|offline|no recent telemetry",Loose);
            bool reporting=Regex.IsMatch(Regex.Replace(clause,@"(?:not|n't|stopped) (?:currently )?reporting","",Loose),@"\breporting\b",Loose);
            foreach(var (device,state) in named)
                if((stopped && !silent || running) && !(stopped && state.Running=="equipment stopped" || running && state.Running=="equipment running") ||
                    (silent || reporting) && !(silent && state.Reporting!="reporting" || reporting && state.Reporting=="reporting"))
                    problems.Add($"the state of {device}");
        }
    }

    static string Kind(string device)=>device.Split('-')[0].ToLowerInvariant();

    void CheckSentence(string sentence,HashSet<string> cited,List<string> problems)
    {
        var refs=Refs(string.Concat(Citation.Matches(sentence).Select(m=>m.Value))).ToHashSet();
        sentence=Citation.Replace(sentence,m=>new string(' ',m.Length));
        sentence=Counts(sentence);
        // Tens and ratios are measurements or calculations written to look like prose.
        sentence=Regex.Replace(sentence,@"\b("+string.Join('|',Tens)+@")(?:[- ](one|"+string.Join('|',Words[..8])+@"))?\b",m=>(Array.IndexOf(Tens,m.Groups[1].Value.ToLowerInvariant())*10+20+
            (!m.Groups[2].Success ? 0 : Array.IndexOf(Words,m.Groups[2].Value.ToLowerInvariant())+2)).ToString(),Loose);
        foreach(var m in Regex.Matches(sentence,@"\b(?:doubl(?:ed|e)|twice|halv(?:ed|es)|half (?:of|the|as)|tripl(?:ed|e)|hundreds?|thousands?|million)\b|[¼½¾⅓⅔]",Loose).Cast<Match>()) problems.Add(m.Value);

        var rest=Regex.Replace(sentence,@"^\s*(?:[-•*]\s+)?\d{1,2}[.)]\s","  ");
        rest=ReadDates(rest,out var dates);
        foreach(var date in dates)
            if(!moments.Any(m=>m.Covers(date)))
                problems.Add("date or time "+string.Join(' ',new[] {date.Year is null && date.Month is null ? null : $"{date.Year?.ToString() ?? "?"}-{date.Month:00}-{date.Day:00}",
                    date.Hour is null ? null : $"{date.Hour:00}:{date.Minute:00}"}.Where(x=>x is not null)));
        var known=names.ToString();
        foreach(var m in Names.Matches(rest).Cast<Match>())
        {
            if(!Regex.IsMatch(known,@"(?<![\p{L}\d])"+Regex.Escape(m.Value.TrimEnd('-'))+@"(?![\p{L}\d])",Loose)) problems.Add(m.Value);
            rest=Blank(rest,m);
        }
        var quotes=ReadNumbers(rest);
        var mentioned=devices.Where(d=>sentence.Contains(d,StringComparison.OrdinalIgnoreCase)).ToArray();
        var measured=quotes.Where(q=>Match(q,sentence,Clause(rest,q),mentioned).Any()).ToArray();
        foreach(var q in quotes)
        {
            // "Pump 1" and "0.6 °C per 1 °C" contain no reading.
            var before=rest[..q.At].TrimEnd();
            if(q.Number==1 && Regex.IsMatch(before,@"\b(?:per|each|every)$",Loose)) continue;
            if(Regex.Match(before,@"\p{L}+$") is {Success:true} word && q.Decimals==0 && q.Unit is null && devices.Any(d=>TelemetryQueries.Key(d)==TelemetryQueries.Key(word.Value+q.Text))) continue;
            if(q.Decimals==0 && q.Unit is null && q.Number is >=1900 and <2100 && moments.Any(m=>m.Year==(int)q.Number)) continue;
            var found=Match(q,sentence,Clause(rest,q),mentioned).ToArray();
            if(found.Length==0)
            {
                // A limit from the question may be repeated beside a reading, as in "41 °C, below 60 °C".
                if(asked.Any(a=>a.Number==q.Number && a.Signed==q.Signed && (q.Unit is null || a.Unit==q.Unit)) && (q.Unit is null || measured.Any(o=>o!=q && o.Unit==q.Unit))) continue;
                problems.Add(q.Text);
            }
            // A person's old note is not a measurement. It may only be quoted as a past report.
            else if(found.All(v=>v.Field=="incident"))
            {
                if(!Regex.IsMatch(sentence,@"\b(?:incidents?|reports?|reported|review(?:er|ed)?|earlier|previous|past)\b",Loose)) problems.Add($"{q.Text}, which comes from an incident report and must be described as such");
            }
            else if(found.All(v=>v.Ref is not null))
            {
                if(refs.Count>0 ? !found.Any(v=>refs.Contains(v.Ref!)) : !found.Any(v=>cited.Contains(v.Ref!)))
                    problems.Add($"{q.Text}, which needs a citation to the passage that states it");
            }
        }
    }

    // Leaves out other parts of a sentence that are about load or weather. In "0.87 °C higher, although the load dropped" the
    // temperature did not fall. Any other word for a direction still counts, wherever it stands.
    static string Clause(string text,Quote q)
    {
        int at=0;
        var kept="";
        foreach(var part in Regex.Split(text,@"(?=[,;:]\s|\s[–—(]|\s(?:although|though|while|whereas|but|yet|despite|in spite|even|because|since|as|with|and)\s)",Loose))
        {
            // A number in brackets belongs to the words in front of them.
            var bracket=q.At>=at+part.Length && Regex.IsMatch(text[(at+part.Length)..q.At],@"^\s\([^)]*$");
            if(q.At>=at && q.At<at+part.Length || bracket || !Regex.IsMatch(part,@"\b(?:load|weather|outdoors?)\b",Loose)) kept+=part;
            at+=part.Length;
        }
        return kept;
    }

    IEnumerable<Value> Match(Quote q,string sentence,string clause,string[] mentioned)
    {
        var signed=q.Signed ? -q.Number : q.Number;
        bool falling=Falling.IsMatch(sentence),below=Regex.IsMatch(sentence,@"below zero|\bminus\b",Loose);
        bool Same(Value v)
        {
            if(q.Unit is not null && v.Unit is not null && q.Unit!=v.Unit) return false;
            if(Rounded(signed,q.Decimals,v.Number)) return true;
            // "1.3 °C lower" is a change of -1.3. A plain reading of -1.3 must keep its sign.
            return !q.Signed && v.Number<0 && Rounded(q.Number,q.Decimals,-v.Number) &&
                (below || falling && (Change.IsMatch(v.Field) || Regex.IsMatch(v.Field,"slope|correlation",Loose)));
        }
        var found=values.Where(Same).ToArray();
        // A reading of Pump-02 must not be quoted for Pump-01 when Pump-01 has its own value.
        if(mentioned.Length==1 && found.Length>0 && found.All(v=>v.Device is not null && v.Device!=mentioned[0] &&
            values.Any(o=>o.Device==mentioned[0] && o.Field==v.Field && o.Metric==v.Metric))) return [];
        if(found.Length==0 && !q.Signed && Difference.IsMatch(sentence)) found=Differences().Where(Same).ToArray();
        // "Rose" and "fell" describe a change over time, so they must agree with its sign.
        bool up=Rose.IsMatch(clause),down=Fell.IsMatch(clause);
        if(up!=down && found.Length>0 && found.All(v=>Change.IsMatch(v.Field)) &&
            values.Where(v=>Change.IsMatch(v.Field) && (q.Unit is null || v.Unit==q.Unit) && Rounded(q.Number,q.Decimals,Math.Abs(v.Number))).ToArray() is {Length:>0} changes &&
            changes.All(v=>up ? v.Number<0 : v.Number>0)) return [];
        return found;
    }

    // Differences between the same statistic of the same metric, or maximum minus minimum. Long series are left out:
    // enough pairs would match any number.
    Value[]? differences;
    Value[] Differences()=>differences ??= values.Where(v=>v.Ref is null && v.Metric is not null && v.Field is "average" or "minimum" or "maximum" or "value" or "loadAverage")
        .GroupBy(v=>(v.Field,TelemetryQueries.Key(v.Metric!),v.Unit)).Where(g=>g.Count()<=8)
        .SelectMany(g=>g.SelectMany(a=>g.Where(b=>!ReferenceEquals(a,b)).Select(b=>a with { Number=Math.Abs(a.Number-b.Number),Field="difference",Device=null })))
        .Concat(values.Where(v=>v.Field=="minimum").SelectMany(low=>values.Where(v=>v.Field=="maximum" && v.Device==low.Device && v.Metric==low.Metric && v.Unit==low.Unit)
            .Select(high=>high with { Number=high.Number-low.Number,Field="difference" }))).ToArray();

    // Half a unit in the last quoted place. Whole numbers may not hide more than a tenth of a small value.
    static bool Rounded(double quoted,int decimals,double value)
    {
        double error=Math.Abs(quoted-value);
        if(error<1e-9) return true;
        if(quoted==0 || double.IsNaN(error)) return false;
        if(error<=0.5*Math.Pow(10,-decimals)+1e-9) return decimals>0 || error<=0.1*Math.Abs(value);
        // "about 3,000 samples"
        double place=1;
        while(decimals==0 && quoted%(place*10)==0 && place<1e9) place*=10;
        return Math.Abs(value)>=1000 && place>=100 && error<=place/2 && error<=0.02*Math.Abs(value);
    }
}
