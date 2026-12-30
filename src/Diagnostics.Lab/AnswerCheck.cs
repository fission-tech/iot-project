using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IoT.Data;

namespace Diagnostics.Lab;

// Compares a written answer with the tool results it is based on. Anything returned by Problems must not be shown.
// It proves that each number, date, name and citation exists in the results. It cannot prove that a number is used for
// the right period or that the reasoning is right, so the host states the outcome of a comparison itself.
sealed class AnswerCheck
{
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    const string Month=@"(?<month>jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|(?-i:May)|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\b\.?";
    const string UnitPattern=@"°\s?c\b|℃|degrees?(?:\s+c(?:elsius)?\b)?|°|%|percentage\s+points?|percent\b|(?-i:pp\b)|bar\b|l/min|lit(?:re|er)s?(?:\s+per\s+minute)?\b|mm/s|rpm\b|(?-i:A\b)|amp(?:ere)?s?\b|(?-i:C\b)|sec(?:ond)?s?\b|min(?:ute)?s?\b|h(?:ou)?rs?\b|(?-i:[hs]\b)|days?\b|weeks?\b|months?\b|years?\b";
    static readonly Regex Dates=new(
        @"(?<![\w.])(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})(?:(?:T|\s+|,\s*)(?<h>\d{2}):(?<min>\d{2})(?::\d{2}(?:\.\d+)?)?(?:\s?Z\b|[+-]\d{2}:\d{2})?)?"+
        @"|(?<![\w.])(?<d2>\d{1,2})[/.](?<m2>\d{1,2})[/.](?<y>\d{4})"+
        @"|\b"+Month+@"\s+(?<y>(?:19|20)\d{2})(?!\d)"+
        @"|(?<![\w.,])(?:(?<first>\d{1,2})(?:st|nd|rd|th)?\s*(?:-|–|to|and)\s*)?(?<d>\d{1,2})(?:st|nd|rd|th)?\s+(?:of\s+)?"+Month+@"(?:,?\s+(?<y>(?:19|20)\d{2})(?!\d))?"+
        @"|\b"+Month+@"\s+(?<d>\d{1,2})(?:st|nd|rd|th)?(?![\d]|[.,]\d|\s?(?:"+UnitPattern+@"))(?:\s*(?:-|–|to)\s*(?<first>\d{1,2})(?:st|nd|rd|th)?(?!\d|[.,]\d))?(?:,?\s+(?<y>(?:19|20)\d{2})(?!\d))?"+
        @"|(?<![\w.:])(?<h>\d{1,2}):(?<min>\d{2})(?::\d{2}(?:\.\d+)?)?(?:\s?(?<half>[ap]m)\b)?|(?<![\w.:])(?<h>\d{1,2})\s?(?<half>[ap]m)\b",Loose);
    static readonly Regex Numbers=new(@"(?<![\w.])(?<sign>(?<=^|[\s(\[:=~≈<>≤≥/])[-–+])?(?<n>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)(?:\s?-?(?<unit>"+UnitPattern+"))?",Loose);
    static readonly Regex Names=new(@"(?<![\w.])\p{L}[\p{L}_]*(?:-\p{L}+)*-?\d[\w-]*");
    static readonly Regex Difference=new(@"differ|higher|lower|warmer|cooler|colder|hotter|more|less|above|below|rise|rose|risen|fell|fall|drop|increas|decreas|chang|gap|range|spread|vari|between|\bby\b|\bup\b|\bdown\b",Loose);
    static readonly Regex Falling=new(@"lower|less|below|fell|fall|drop|decreas|declin|cool|cold|\bdown\b|negativ|invers|opposite|differ|chang|minus|reduc|smaller|offset|lost|loss",Loose);
    static readonly Regex Rose=new(@"\b(?:rose|risen|rises|rising|increas(?:ed|es|ing)|climbed|warmed|gained|went up)\b",Loose);
    static readonly Regex Fell=new(@"\b(?:fell|fallen|falls|falling|dropped|drops|decreas(?:ed|es|ing)|declined|cooled|went down)\b",Loose);
    static readonly Regex Change=new("differ|change",Loose);
    public static readonly Regex Causal=new(@"\bcaus|because|due to|driven|drives|explain|influenc|affect|result of|leads? to|\bcomes? from\b|\bmak(?:es?|ing)\b[^.]{0,40}\b(?:cool|warm|hott|cold|high|low)er\b|thanks to",Loose);
    // The assistant can only read, so it never did, or will do, any of this. "Start with the pumps" and "change the period" are harmless.
    const string Actions=@"(?:stop|start|restart|reset|turn|switch|shut|power|adjust|repair|fix|clean|clos|open|disabl|enabl|acknowledg|chang|lower|rais|increas|reduc|paus)(?:p?ed|d|e|[pt]?ing)?";
    const string Adverbs=@"(?:(?:now|just|also|already|successfully)\s+)*";
    static readonly Regex Control=new(@"\b(?:I|we)(?:['’](?:ve|ll|m|re))?\s+(?:(?:have|had|will|am|are|can|did|now|just|also|already|successfully|go ahead and)\s+)*(?:"+Actions+@"\b(?!\s+(?:with|by|(?:the|your)\s+(?:period|(?:time\s+)?window(?!\s+of)|range|question|comparison|incident list|report)))|(?:sent|issued|triggered)\b[^.\n]{0,20}\b(?:command|stop|start|restart|shutdown)\b)",Loose);
    static readonly Regex Switched=new(@"(?<![\w-])(?<device>\p{L}+-\d+)\s+(?:is|are|was|has been|have been)\s+"+Adverbs+@"(?:(?:(?:turned|switched|powered|shut)\s+)?(?<state>off|on|down)|(?<state>restarted|reset|started|stopped))(?=\s*(?:[.,;!\n]|$|(?:now|as|and|successfully|again)\b))",Loose);
    static readonly Regex Past=new(@"\b(?:incidents?|reports?|reported|review(?:er|ed)?|notes?|earlier|previous|past|then|20\d\d)\b",Loose);
    static readonly Regex Citation=new(@"\[(D\d+(?:\s*[,;]\s*D\d+)*)\]");
    // A cause after a comparison is only an estimate, so the same sentence must say so.
    public static readonly Regex Likely=new(@"\b(?:probabl[ey]|likely|may(?!\s+(?:19|20)\d\d)(?<!(?-i:May))|maybe|can\s+(?:also\s+)?(?:be|cause|make|lead|mean|come|explain|affect|influence|happen)|might|could|possibl[ey]|perhaps|seems?|appears?|suggests?|hypothes[ie]s|estimated?)\b",Loose);
    static readonly Regex Often=new(@"\b(?:more|most|less|least) often\b(?!\s+(?:means?|comes?|happens?|caused|due))|\bfrequently\b|\b(?:more|most|less) (?:of (?:the|its) )?time\b|\bmost of the (?:day|week|month|year)\b",Loose);
    static readonly Regex Level=new(@"\b(?:hot|warm|high|cool|cold|low)(?:t?(?:er|est))?\b|°|\b(?:above|below|over|under|exceed\w*)\b",Loose);
    static readonly Regex Unknown=new(@"\bcannot\b|\bnot (?:show|tell|say|know|clear|possible)|n't (?:show|tell|say|know)",Loose);
    const string Typical=@"(?:normal|usual|typical|recommended|safe|allowed|acceptable|advisory|operating|maximum)\s+(?:\w+\s+){0,2}(?:ranges?|limits?|band|bounds?)\b";
    static readonly Regex Range=new(@"\b(?:above|below|outside|within|inside|in|over|under|exceed\w*|beyond|near|at)\s+(?:(?:the|its|their|this|a|of|pump['’]s|motor['’]s)\s+)*"+Typical+@"|\b"+Typical+@"\s+(?:is|are|for)\b"+
        @"|\bexceed\w*\s+(?:the\s+)?(?:recommended|safe|allowed|maximum)\s+levels?\b|\b(?:above|below|(?:higher|lower|hotter|warmer|cooler|colder)\s+than)\s+(?:normal|usual)\b|\btoo\s+(?:hot|warm|high|low|cold)\s+for\b|\bwithin\s+(?:(?:the|its|all)\s+)?limits\b|\bsafe\s+(?:temperature|level|value|speed|pressure)\b|\bthan it should be\b|\bnormal\s+for\s+(?:a|this|that|the|such\s+a)\s+(?:\w+\s+)?(?:pump|motor|tank|device|machine)\b",Loose);
    // Saying that no range is known, or repeating the user's own limit, claims nothing.
    static readonly Regex NoRange=new(@"\bno (?:normal|safe|usual|recommended)\b|n['’]t have (?:a|the|any) (?:normal|safe|usual|recommended|operating)\b|\bto know (?:if|whether)\b|\byour (?:\w+ )?(?:limit|range)\b|\byou (?:gave|said|asked|mentioned|set)\b|\b(?:alerts?|triggers?|monitor)\b",Loose);
    // 1 for "above 45" or "45 or hotter", -1 for "below 45", 0 for "between 40 and 50". Null when the number is not used as a limit.
    static int? Side(string before,string after)
    {
        const string warmer="(?:higher|hotter|warmer|greater|more)",cooler="(?:lower|cooler|colder|less)";
        if(Regex.IsMatch(after,@"^\s*or\s+(?:above|over|"+warmer+@")\b",Loose) || Regex.IsMatch(before,@"\b(?:above|over|exceed\w*|"+warmer+@"\s+than|at least|past|crossed|reached)(?:\s+(?:the|its))?$",Loose)) return 1;
        if(Regex.IsMatch(after,@"^\s*or\s+(?:below|under|"+cooler+@")\b",Loose) || Regex.IsMatch(before,@"\b(?:below|under|"+cooler+@"\s+than|at most|up to)(?:\s+(?:the|its))?$",Loose)) return -1;
        return Regex.IsMatch(before,@"\bbetween$|\bbetween\s+[\d.]+\s*\S{0,3}\s+and$",Loose) ? 0 : null;
    }
    static readonly Regex Steady=new(@"\b(?:average[ds]?|mean|median|typical(?:ly)?|usual(?:ly)?|always|all the time|constant(?:ly)?|throughout|all (?:day|week|month|year)|(?:the )?(?:whole|entire) (?:day|week|month|year|period|time))\b",Loose);
    static readonly Regex Mostly=new(@"\b(?:most|the majority|(?:more than|over) half) of (?:the |its )?(?:day|week|month|year|period|time|"+Month+@")|\bmostly (?:above|below|over|under)\b",Loose);
    static readonly Regex Remaining=new(@"\b(?:rest|remainder|remaining|otherwise|other times)\b",Loose);
    static readonly Regex Runs=new(@"(?<!\b(?:not|never|without|n't)\s(?:\w+\s)?)\b(?:running|ran|runs|in operation|(?:switched|turned|was|is) on)\b",Loose);
    static readonly Regex Stops=new(@"\b(?:not|never|without|n't)\s(?:\w+\s)?running\b|\b(?:stop\w*|standstill|standing still|stood still|idle|(?:switched|turned|was|is) off|shut down|paused)\b",Loose);
    static readonly Regex Conditional=new(@"\b(?:when|while|whenever|during|with|above|below|over|under|only|if|between|at night|nights?|mornings?|afternoons?|evenings?|daytime|weekends?|weekdays?|running|stopped|\w+days?)\b",Loose);
    // "I would check it because…" gives a reason for the advice, not for the reading.
    static readonly Regex Advice=new(@"^\W*(?:I would|I['’]d|you (?:should|could)|if you|please|check|watch|look)\b",Loose);
    static readonly Regex ToolName=new(@"\b[a-z]+(?:_[a-z]+)+\b");
    static readonly (string Pattern,string Hint)[] HardWords=[(@"\bcoverage\b","say that some readings are missing instead of coverage"),(@"\b(?:data )?samples?\b|\bdata points?\b","say readings instead of samples"),
        (@"\b(?:correlat\w*|slope|r²|r\^2|r-?squared)(?!\w)","say that two things move together instead of correlation, slope or r²"),(@"\b(?:mqtt|origin)\b","leave out origin and mqtt"),
        (@"\bpercentage points?\b","say points instead of percentage points"),(@"\bUTC\b","leave out UTC"),(@"^\s*(?:findings|hypothesis|limits)\s*:","write without the headings Findings, Hypothesis and Limits")];
    static readonly Regex NotCovered=new(@"(?:\bnot?|n't) (?:\w+ ){0,3}(?:cover|contain|document|mention|specif|found|find|relevant|includ|state)",Loose);

    // Unit null means unknown. "" means a count or ratio that must not be quoted as a measurement.
    record Value(double Number,string? Unit,string Field,string? Device,string? Metric,string? Ref,Scope? Scope=null);
    // What a calculated number is about. Selected means that only some readings were used, such as those at a high load.
    // Dated means that only the time was limited. Months are the ones that this number was limited to, so naming one of them names the condition. Apart means that the devices measure different things, so a number cannot belong to the wrong one. On is false for a result about standing still.
    record Scope(string[] Devices,string? Device,Label About,bool Selected=false,bool Apart=false,bool? On=null,int[]? Months=null,bool Dated=false);
    // Text is another name of a row, such as "Weekend", and Others are the names of all rows.
    record Label(int? Month=null,int? Weekday=null,string? Text=null,string[]? Others=null);
    // Happened lists the devices for which something was found above or below the limit. Null means that the result does not say.
    record Limited(string Operator,double Value,string? Unit,string[] Devices,string[]? Happened,bool Average);
    // Zone is only set for a claim that names it. A clock time without a zone must be the user's.
    record Moment(int? Year,int? Month,int? Day,int? Hour,int? Minute,bool Utc=false)
    {
        public bool Covers(Moment claim)=>(claim.Hour is null || claim.Utc==Utc) && (claim.Year is null || claim.Year==Year) && (claim.Month is null || claim.Month==Month) &&
            (claim.Day is null || claim.Day==Day) && (claim.Hour is null || claim.Hour==Hour && (claim.Minute is null || claim.Minute==(Minute ?? 0)));
    }
    record Quote(double Number,int Decimals,bool Signed,string? Unit,string Text,int At,int End);

    readonly List<Value> values=[];
    readonly List<Quote> asked;
    readonly HashSet<Moment> moments=[];
    // Limits that a query compared readings with, such as "temperature > 45".
    readonly List<Limited> limits=[];
    readonly HashSet<int> weekdays=[],hours=[],stated=[],periods=[];
    // Results with one number per device, month, weekday or other name, to check which one is higher.
    readonly List<Dictionary<string,double>> ranked=[];
    bool calculated,lasting,mostly,standing;
    readonly StringBuilder names=new();
    readonly HashSet<string> devices=[];
    readonly List<(string Ref,string Section,string Page)> passages=[];
    readonly Dictionary<string,(string Reporting,string Running)> states=[];
    readonly ToolEvidence[] evidence;
    readonly string asks;

    // Evidence includes earlier turns still in the conversation and the device list given to the model.
    public AnswerCheck(string question,ToolEvidence[] evidence,DateTime now)
    {
        this.evidence=evidence.Where(e=>!e.Error).ToArray();
        asks=question=Normalize(question);
        Known(now);
        var rest=ReadDates(question,out var dates);
        moments.UnionWith(dates);
        stated.UnionWith(dates.Where(d=>d.Hour is not null).Select(d=>d.Hour!.Value));
        // "These two months" in a question may be repeated.
        asked=ReadNumbers(Counts(rest));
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
            if(e.Name=="calculate") Calculated(e);
            else Add(JsonNode.Parse(e.Result),"",null,null,null,null);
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
            foreach(var (x,zone) in new[] {(t,true),(t.ToLocalTime(),false)}) moments.Add(new(x.Year,x.Month,x.Day,x.Hour,x.Minute,zone));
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
            // The inventory names every device, also those that a result does not cover.
            if(o["metrics"] is JsonArray && Text("id") is { } listed) devices.Add(listed);
            if(Text("ref") is { } r) passages.Add((r,Text("section") ?? "",o["page"]?.ToString() ?? ""));
            if(Text("reportingState") is { } reporting && Text("runningState") is { } running) states[device!]=(reporting,running);
            if(Start(o) is { } from && End(o) is { } to && to>from) AddDuration(to-from);
            // A summary repeats the values below it in words, without the sign that the direction check needs.
            foreach(var (name,value) in o) if(name is not ("unit" or "ref" or "summary" or "alreadyShown" or "id")) Add(value,name,unit,device,metric,reference);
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
    // Rows of a query that the model wrote. The host knows the devices, metrics, units and period it covered.
    void Calculated(ToolEvidence e)
    {
        var data=JsonNode.Parse(e.Result)!;
        var sql=$"{(JsonNode.Parse(e.Arguments.GetRawText()) as JsonObject)?["sql"]}";
        Add(data["window"],"",null,null,null,null);
        string[] Texts(string name)=>ToolAnswer.Items(data,name).Select(x=>x.ToString()).ToArray();
        var (covered,metrics,partly)=(Texts("devices"),Texts("metrics"),Texts("partly"));
        var months=Texts("months").Select(int.Parse).ToArray();
        standing|=metrics.Contains("Running");
        devices.UnionWith(covered);
        var from=ToolAnswer.Time(data["window"]?["fromUtc"])?.ToLocalTime() ?? default;
        var to=ToolAnswer.Time(data["window"]?["toUtc"])?.ToLocalTime().AddSeconds(-1) ?? default;
        // A month or day without a year belongs to the period of the query.
        void Month(int month,int? day=null) { for(var m=new DateTime(from.Year,from.Month,1);m<=to;m=m.AddMonths(1)) if(m.Month==month) moments.Add(new(m.Year,m.Month,day,null,null)); }
        foreach(var m in months) Month(m);
        if((from.Year,from.Month)==(to.Year,to.Month)) periods.Add(from.Month);
        // Dates and hours that a column was limited to, as in FILTER (WHERE time>='2026-07-01').
        foreach(var m in Regex.Matches(sql,@"'(\d{4}-\d{2}-\d{2})[^']*'").Cast<Match>()) Time(m.Groups[1].Value,true);
        if(sql.Contains("hour",StringComparison.OrdinalIgnoreCase)) foreach(var m in Regex.Matches(sql,@"(?:[<>=]|\bbetween|\band|\bin\s*\(|,)\s*(\d{1,2})\b(?![.\d])",Loose).Cast<Match>())
            if(int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture) is <=24 and var limit) { stated.Add(limit%24);moments.Add(new(null,null,null,limit%24,0)); }
        var columns=ToolAnswer.Columns(data);
        var rows=ToolAnswer.Items(data,"rows").OfType<JsonArray>().ToArray();
        double? Number(JsonArray row,int i)=>row[i] is JsonValue v && v.TryGetValue<double>(out var n) && ToolAnswer.Kind(columns[i].Name,v).Kind is null ? n : null;
        var numeric=columns.Where((_,i)=>rows.Any(r=>Number(r,i) is not null)).Select(c=>c.Name).ToHashSet();
        // A limit inside FILTER counts for one column. One that makes the name of a row counts for all.
        bool Counts(string? of,string column)=>of is null or "*" || !numeric.Contains(of) || of==column;
        var conditions=ToolAnswer.Items(data,"conditions");
        var others=columns.Select((_,i)=>rows.Select(r=>r[i] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").Where(s=>s.Length>3 && !covered.Contains(s) && !char.IsDigit(s[0])).Distinct().ToArray()).ToArray();
        bool apart=data["measured"] is JsonArray measured && measured.SelectMany(m=>ToolAnswer.Items(m!,"metrics").Select(x=>x.ToString())).GroupBy(x=>x).All(g=>g.Count()==1);
        var table=new List<(string? Row,string Column,string? Named,double Number)>();
        // 0 hours or 0 stops means that nothing was found. An average load of 0 is a finding, and without a unit it is not clear.
        double? Finding(double number,string? unit,string name)=>number!=0 || !(unit is null or "" or "hour" or "minute" or "day" || unit=="%" && Regex.IsMatch(name,"percent|pct|share",Loose)) ? 1 : unit is null ? null : 0;
        bool yesNo=rows.Any(r=>r.Any(c=>c is JsonValue v && v.TryGetValue<bool>(out _)));
        var findings=new List<(string Column,string? Device,double? Found)>();
        // Columns such as weekend_average and weekday_average name two groups as well.
        string? Group(string name)=>Regex.Match(name,"(?:^|_)(weekend|weekday|night|daytime|morning|afternoon|evening)s?(?:_|$)",Loose) is {Success:true} g ? g.Groups[1].Value.ToLowerInvariant() : null;
        var groups=numeric.Select(Group).OfType<string>().Distinct().ToArray();
        foreach(var row in rows)
        {
            // What a row is about, such as July or 6 PM. Its numbers belong to that and to nothing else.
            string? device=null;
            var about=new Label();
            for(int i=0;i<columns.Length;i++)
            {
                var (kind,number)=ToolAnswer.Kind(columns[i].Name,row[i]);
                if(kind=="month") { about=about with { Month=number };Month(number); }
                else if(kind=="weekday") { about=about with { Weekday=number };weekdays.Add(number); }
                else if(kind=="year") moments.Add(new(number,null,null,null,null));
                else if(kind=="hour") foreach(var hour in new[] {number%24,(number+1)%24}) { hours.Add(hour);moments.Add(new(null,null,null,hour,0)); }
                else if(row[i] is JsonValue v && v.TryGetValue<string>(out var text))
                {
                    if(covered.Contains(text)) device=text;
                    else if(ToolAnswer.Time(v) is { } time && char.IsDigit(text[0]) && text.Length>=10) about=about with { Month=time.ToLocalTime().Month };
                    else
                    {
                        ReadDates(text,out var dates);
                        foreach(var d in dates.Where(d=>d.Month is not null)) { about=about with { Month=d.Month };if(d.Year is null) Month(d.Month!.Value,d.Day); }
                        if(dates.Count==0 && others[i].Contains(text)) about=about with { Text=text,Others=others[i] };
                    }
                    Add(v,columns[i].Name,null,null,null,null);
                }
            }
            var rowName=device ?? (about.Month is { } m ? CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m) : about.Weekday is { } w ? $"{(DayOfWeek)w}" : about.Text);
            device??=covered.Length==1 ? covered[0] : null;
            for(int i=0;i<columns.Length;i++)
            {
                if(Number(row,i) is not { } number) continue;
                var name=columns[i].Name;
                var unit=columns[i].Unit is { } u ? u=="" ? "" : Unit(u) ?? u.ToLowerInvariant() : null;
                // The average of an on/off value is a share of the time.
                if(unit=="boolean") (number,unit)=(number*100,"%");
                // "pump_01_average" and "july_average" say what they are about.
                var own=covered.Where(d=>Regex.IsMatch(name,"(?:^|_)"+Regex.Replace(d.ToLowerInvariant(),@"[^a-z]*0*(\d+)$","_?0*$1")+@"(?!\d)",Loose)).ToArray();
                // "average_01" is enough when the numbers of the devices differ.
                if(own.Length==0) own=covered.Where(d=>Regex.Match(d,@"0*(\d+)$") is {Success:true} n && covered.Count(o=>Regex.IsMatch(o,@"(?<!\d)0*"+n.Groups[1].Value+"$"))==1 && Regex.IsMatch(name,"_0*"+n.Groups[1].Value+"$")).ToArray();
                var month=ToolAnswer.MonthName(name);
                if(month is { } named) Month(named);
                var group=groups.Length>1 ? Group(name) : null;
                bool lasts=unit is "hour" or "minute" or "day";
                var state=conditions.Where(c=>$"{c["column"]}"=="running" && Counts(c["for"]?.ToString(),name)).Select(c=>$"{c["operator"]}{c["value"]}" is ">0" or "=1" or ">=1").Distinct().ToArray();
                var scope=new Scope(covered,own.Length==1 ? own[0] : own.Length>1 ? null : device ?? columns[i].Device,month is not null ? about with { Month=month } : group is not null ? about with { Text=group,Others=groups } : about,
                    !(lasts || unit is null or "" or "%" or "litre") && (conditions.Any(c=>c["unit"] is not null && Counts(c["for"]?.ToString(),name)) || month is null && partly.Any(p=>Counts(p,name))),
                    apart,state is [var on] ? on : null,partly.Contains(name) ? months : null,partly.Contains(name) && !conditions.Any(c=>Counts(c["for"]?.ToString(),name)));
                values.Add(new(number,unit,name,scope.Device,metrics.Length==1 ? metrics[0] : null,null,scope));
                table.Add((rowName,name,own.Length==1 ? own[0] : month is { } k ? CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(k) : group,number));
                if(!yesNo) findings.Add((name,scope.Device,Finding(number,unit,name)));
                // 116.5 hours may also be written as 4.9 days.
                if(lasts && number is >=0 and <1e6)
                {
                    var length=TimeSpan.FromMinutes(number*(unit switch {"hour"=>60,"day"=>1440,_=>1}));
                    foreach(var (count,other) in new[] {(length.TotalMinutes,"minute"),(length.TotalHours,"hour"),(length.TotalDays,"day"),(length.TotalDays/7,"week")})
                        if(other!=unit) values.Add(new(count,other,name,scope.Device,null,null,scope));
                    mostly|=length*2>to-from;
                }
                mostly|=unit=="%" && number>50;
            }
            // A list of names is a finding too, such as the devices that got hotter than 70 °C.
            // "bool_or(temperature>60)" answers with yes or no. "bool_and" says nothing about a single reading.
            if(yesNo) for(int i=0;i<columns.Length;i++) { if(row[i] is JsonValue v && v.TryGetValue<bool>(out var yes)) findings.Add((columns[i].Name,device,Regex.IsMatch(sql,@"\bbool_and\b",Loose) ? null : yes ? 1 : 0)); }
            else if(!columns.Where((_,i)=>Number(row,i) is not null).Any() && row.Any(c=>c is not null)) findings.Add(("*",device,1));
        }
        calculated=true;
        bool zero=$"{data["note"]}".Contains("duration is 0");
        foreach(var c in conditions)
        {
            // Only devices that measure this metric can be above or below the limit.
            var measuring=ToolAnswer.Items(data,"measured").Where(m=>ToolAnswer.Items(m,"metrics").Any(x=>$"{x}".Equals($"{c["column"]}".Replace("_",""),StringComparison.OrdinalIgnoreCase))).Select(m=>$"{m["device"]}").ToArray() is {Length:>0} some ? some : covered;
            var counted=findings.Where(x=>x.Column=="*" || Counts(c["for"]?.ToString(),x.Column)).ToArray();
            var found=counted.Where(x=>x.Found==1).SelectMany(x=>x.Device is { } d ? [d] : covered).Distinct().ToArray();
            limits.Add(new($"{c["operator"]}",c["value"]!.GetValue<double>(),Unit(c["unit"]?.ToString()),measuring,
                zero ? [] : counted.Any(x=>x.Found is null) ? null : found.Intersect(measuring).ToArray() is {Length:>0} own ? own : found.Length>0 ? measuring : [],c["average"]?.ToString()=="true"));
        }
        // One number per row, or one row with a number per device or month. Counting the time below a limit turns the order around.
        ranked.AddRange(table.Where(x=>!Regex.IsMatch(x.Column,"below|under|cool|cold|freez|low",Loose)).GroupBy(x=>x.Column).Select(g=>g.Select(x=>(Name:x.Row,x.Number)).ToArray())
            .Append(rows.Length==1 ? table.Where(x=>x.Named is not null).Select(x=>(Name:x.Named,x.Number)).ToArray() : [])
            .Where(g=>g.Length>1 && g.All(x=>x.Name is not null) && g.DistinctBy(x=>x.Name).Count()==g.Length).Select(g=>g.ToDictionary(x=>x.Name!,x=>x.Number,StringComparer.OrdinalIgnoreCase)));
        foreach(var count in new[] {rows.Length,covered.Length}) values.Add(new(count,"","count",null,null,null));
        if(zero) foreach(var unit in new[] {"","hour","minute","day","%"}) values.Add(new(0,unit,"count",covered.Length==1 ? covered[0] : null,null,null,new(covered,covered.Length==1 ? covered[0] : null,new())));
        // Whether something can be said about how often or how long.
        lasting|=columns.Any(c=>c.Unit is "" or "%" or "hours" or "minutes" or "days") || rows.Length>2;
    }
    bool Only=>evidence.All(e=>e.Name is "calculate" or "list_devices");
    // Whether a number may be used in a sentence that names these devices, months, weekdays or hours.
    bool Fits(Value v,Quote q,string sentence)
    {
        if(v.Scope is not { } s) return true;
        string[] Devices(string text)=>devices.Where(d=>Mentions(text,d)).ToArray();
        var named=Devices(sentence);
        if(named.Length>0 && named.All(d=>!s.Devices.Contains(d))) return false;
        if(named.Length==1 && (s.Device is null ? s.Devices.Length>1 && !s.Apart : s.Device!=named[0] && !(s.Apart && s.Devices.Contains(named[0])))) return false;
        // "Pump-01 averaged 44 °C and Pump-02 47.5 °C" ties each value to the name in its own part of the sentence.
        if(named.Length>1 && s.Device is not null && !s.Apart && Near(sentence,q,Devices) is { } near && s.Device!=near) return false;
        bool Own(object own,Func<string,object[]> said)=>said(sentence) is not {Length:>0} all || all.Contains(own) && (all.Length==1 || Near(sentence,q,said) is not { } one || one.Equals(own));
        return (s.About.Month is not { } month || Own(month,t=>MonthsIn(t).Distinct().Cast<object>().ToArray())) &&
            (s.About.Weekday is not { } day || Own(day,t=>WeekdaysIn(t).Distinct().Cast<object>().ToArray())) &&
            (s.About.Text is not { } text || Own(text,t=>s.About.Others!.Where(o=>Mentions(t,o)).ToArray<object>()));
    }
    // The device, month or other name in the same part of the sentence as a number, if every part with a number has exactly one.
    // "Pump-01 and Pump-02 averaged 44 and 47.5" cannot be split.
    static T? Near<T>(string sentence,Quote q,Func<string,T[]> said) where T:class
    {
        // "Pump-01 was cooler than Pump-02: 45.1 °C" does not say whose number it is.
        if(Regex.IsMatch(sentence,@"\bthan\b[^:(]*[:(]\s*\d",Loose)) return null;
        var parts=new List<(string Text,int At)>();
        int at=0;
        foreach(var p in Parts.Split(sentence)) { parts.Add((p,at));at+=p.Length; }
        if(parts.Any(p=>ReadNumbers(ReadDates(Names.Replace(p.Text," "),out _)).Count>0 && said(p.Text).Length!=1)) return null;
        return said(parts.Last(p=>p.At<=q.At).Text) is [var one] ? one : null;
    }
    static readonly Regex Parts=new(@"(?=[,;]\s|(?<=\))\sto\s|:\s(?!\s*\d)|\s(?:and|while|but|whereas|compared|against|versus|than|followed)\s)",Loose);
    static bool Mentions(string text,string name)=>Regex.IsMatch(text,@"(?<!\w)"+Regex.Escape(name)+(char.IsDigit(name[^1]) ? @"(?!\d)" : @"s?\b"),Loose);
    static readonly Regex Up=new(@"\b(?:warm|hott|high|bus|great|fast|long)i?er\b|\bmore\b",Loose|RegexOptions.RightToLeft),Down=new(@"\b(?:cool|cold|low|slow|short|small)er\b|\bless\b|\bfewer\b",Loose|RegexOptions.RightToLeft);
    static readonly Regex Top=new(@"\b(?:was|is|were|had|has|ran) the (?<word>\w+est|most|least)\b|\b(?<word>\w+est) (?:month|day|weekday|device|pump|motor|machine|one)\b",Loose);
    // "Pump-01 was warmer than Pump-02" and "the hottest month was August" must agree with the numbers.
    void Order(string sentence,List<string> problems)
    {
        if(ranked.Count==0 || Regex.IsMatch(sentence,@"\b(?:not|never|neither|nor)\b|n't\b",Loose)) return;
        var all=ranked.SelectMany(r=>r.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach(var part in Regex.Split(sentence,@"[,;:]\s|\s(?:while|but|whereas|and|followed|compared)\s",Loose))
        {
            var said=all.Where(k=>Mentions(part,k)).ToArray();
            if(Regex.Match(part,@"\bthan\b",Loose) is {Success:true} than)
            {
                if(said.Length!=2) continue;
                var second=said.FirstOrDefault(k=>Mentions(part[than.Index..],k));
                var first=said.First(k=>k!=second);
                if(second is null || !Mentions(part[..than.Index],first)) continue;
                var (up,down)=(Up.Match(part[..than.Index]),Down.Match(part[..than.Index]));
                if(!up.Success && !down.Success) continue;
                bool higher=up.Success && (!down.Success || up.Index>down.Index);
                var known=ranked.Where(r=>r.ContainsKey(first) && r.ContainsKey(second)).ToArray();
                if(known.Length>0 && known.All(r=>higher ? r[first]<r[second] : r[first]>r[second])) problems.Add($"{first} {(higher ? up : down).Value} than {second}, because it is the other way round");
            }
            else if(said.Length==1 && Top.Match(part) is {Success:true} top && !Regex.IsMatch(part,@"\b(?:second|third|fourth|next|one of|among|after)\b",Loose))
            {
                bool? high=Regex.IsMatch(top.Groups["word"].Value,"^(?:warm|hot|high|bus|most|great|fast|long|large|big)",Loose) ? true : Regex.IsMatch(top.Groups["word"].Value,"^(?:cool|cold|low|least|slow|short|small)",Loose) ? false : null;
                var known=ranked.Where(r=>r.ContainsKey(said[0])).ToArray();
                if(high is { } most && known.Length>0 && !known.Any(r=>r[said[0]]==(most ? r.Values.Max() : r.Values.Min()))) problems.Add($"{said[0]} as the {top.Groups["word"].Value}, because the result shows {known[0].MaxBy(r=>most ? r.Value : -r.Value).Key}");
            }
        }
    }
    static readonly Regex MonthWord=new(@"\b(jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|(?-i:May)(?!\s+(?:be|also|not|have|well|need|I|you)\b)|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\b",Loose);
    static readonly Regex WeekdayWord=new(@"\b(mon|tues|wednes|thurs|fri|satur|sun)days?\b",Loose);
    // "Between January and December 2026" states a period.
    static readonly Regex Span=new(@"\b(?:between|from)\s+(?:\d{1,2}\s+)?"+MonthWord+@"(?:\s+\d{4})?\s+(?:and|to|until|through)\s+(?:\d{1,2}\s+)?"+MonthWord,Loose);
    static IEnumerable<int> MonthsIn(string text)=>MonthWord.Matches(Span.Replace(text," ")).Select(m=>"janfebmaraprmayjunjulaugsepoctnovdec".IndexOf(m.Value[..3].ToLowerInvariant(),StringComparison.Ordinal)/3+1);
    static IEnumerable<int> WeekdaysIn(string text)=>WeekdayWord.Matches(text).Select(m=>Array.IndexOf(Week,m.Value[..3].ToLowerInvariant()));
    static readonly string[] Week=["sun","mon","tue","wed","thu","fri","sat"];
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
            _ when text.StartsWith("percent")=>"%",_ when text.StartsWith("lit")=>text.Contains("minute") ? "L/min" : "litre",_ when text.StartsWith("amp")=>"A",
            _ when text.StartsWith("sec")=>"second",_ when text.StartsWith("min")=>"minute",_ when text.StartsWith('h')=>"hour",
            _ when text.StartsWith("day")=>"day",_ when text.StartsWith("week")=>"week",_ when text.StartsWith("month")=>"month",
            _ when text.StartsWith("year")=>"year",_=>null };
    }

    static string Blank(string text,Match match)=>text[..match.Index]+new string(' ',match.Length)+text[(match.Index+match.Length)..];
    // "6 in the morning", "noon" and "between 6 and 7 PM" as clock times.
    static string Clocks(string text)
    {
        text=Regex.Replace(text,@"\b(?:noon|midday)\b","12 PM",Loose);
        text=Regex.Replace(text,@"\bmidnight\b","12 AM",Loose);
        text=Regex.Replace(text,@"(?<![\w.:])(\d{1,2})(?::00)?\s+in the (morning|afternoon|evening)\b",m=>m.Groups[1].Value+(m.Groups[2].Value.Equals("morning",StringComparison.OrdinalIgnoreCase) ? " AM" : " PM"),Loose);
        text=Regex.Replace(text,@"(?<![\w.:])(\d{1,2})(?=\s*(?:-|–|to|and)\s*\d{1,2}\s?([ap])\.?m\b)","$1 $2m",Loose);
        return Regex.Replace(text,@"(?<=\d\s?)([ap])\.m\.","$1m",Loose);
    }
    static string ReadDates(string text,out List<Moment> found)
    {
        found=[];
        text=Clocks(text);
        foreach(var match in Dates.Matches(text).Cast<Match>())
        {
            int? Part(string name)=>match.Groups[name] is {Success:true} g ? int.Parse(g.Value,CultureInfo.InvariantCulture) : null;
            int? month=Part("m") ?? Part("m2") ?? (match.Groups["month"] is {Success:true} name ?
                "janfebmaraprmayjunjulaugsepoctnovdec".IndexOf(name.Value[..3].ToLowerInvariant(),StringComparison.Ordinal)/3+1 : null);
            int? hour=Part("h"),day=Part("d") ?? Part("d2");
            if(match.Groups["half"] is {Success:true} half) hour=hour%12+(half.Value.StartsWith("p",StringComparison.OrdinalIgnoreCase) ? 12 : 0);
            // Written as month/day when the second part cannot be a month.
            if(Part("m2")>12) (month,day)=(day,month);
            // "Between 11:30 and 12:30 UTC" names the zone once.
            var utc=match.Value.EndsWith('Z') || Regex.IsMatch(text[(match.Index+match.Length)..],@"^(?:\s*(?:-|–|to|and)\s*\d{1,2}:\d{2}(?::\d{2})?)?\s*\(?(?:UTC|GMT)\b",Loose);
            found.Add(new(Part("y"),month,day,hour,Part("min"),utc));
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
                // "While Pump-02 was stopped" describes a calculation about that time.
                if(!now && standing && state is "on" or "off" or "down" or "stopped" && !now) continue;
                problems.Add($"\"{m.Value}\"");
            }
        foreach(var sentence in Regex.Split(text,@"(?<=[.!?])\s+(?!\[D\d)|\n+")) CheckSentence(sentence,cited,problems);
        foreach(var m in ToolName.Matches(text).Cast<Match>().Where(m=>!asks.Contains(m.Value,StringComparison.OrdinalIgnoreCase))) problems.Add($"the technical name {m.Value}");
        // "Correlation does not prove cause" and "not explained by load" claim no cause.
        var claims=Unclaimed(text);
        // Averages and extremes do not show how often or how long a value was high.
        if(!lasting && evidence.Any(e=>e.Name is "compare_devices" or "compare_periods" or "get_metric_summary" or "calculate") && !evidence.Any(e=>e.Name is "get_trend" or "get_metric_history" or "search_incidents" or "search_documents" || e.Name!="list_devices" && e.Result.Contains("\"Running\"")) &&
            Regex.Split(text,@"(?<=[.!?;])\s+|\n+").Any(s=>Often.IsMatch(s) && Level.IsMatch(s) && !Unknown.IsMatch(s) && !Advice.IsMatch(s))) problems.Add("how often or how long something was high, which these results do not show. Say that they only show the average, lowest and highest value");
        // Models know typical limits by heart, and those are not the limits of this equipment.
        if(passages.Count==0 && Regex.Split(text,@"(?<=[.!?;])\s+|\n+").Any(s=>Range.IsMatch(s) && !Unknown.IsMatch(s) && !NotCovered.IsMatch(s) && !NoRange.IsMatch(s) &&
            !(evidence.Any(e=>e.Name=="search_incidents") && (Past.IsMatch(s) || evidence.All(e=>e.Name is "search_incidents" or "list_devices")))))
            problems.Add("a normal range or limit, because no manual was read. Leave out every statement that a value is normal, too high or too low");
        if(evidence.Any(e=>e.Name is "correlate_metrics" or "compare_periods" or "compare_devices" or "calculate") && Causes(claims).Any(s=>!Likely.IsMatch(s) && !Regex.IsMatch(s,@"^\W*(?:I would|I['’]d)\s+(?:first\s+)?(?:check|look|watch|ask)\b[^.]*\bbecause\s+(?:its|the|that)\s+(?:readings?|values?)\b",Loose))) problems.Add("a cause stated as certain. Say probably or may in that sentence");
        return problems.Distinct().ToArray();
    }

    static string Unclaimed(string text)=>Regex.Replace(text,@"(?:\bnot|n't|\bnever|\bno)\s[^.;,\n]{0,30}?\b(?:caus|expla|driv|affect|influenc)\w*|\bunexplained\b","",Loose);
    static IEnumerable<string> Causes(string text)=>Regex.Split(text,@"(?<=[.!?;])\s+|\n+").Where(s=>Causal.IsMatch(s));
    // Whether a comparison got a likely reason, which needs a note that it is not proven.
    public bool Reason(string answer)=>evidence.Any(e=>e.Name is "correlate_metrics" or "compare_periods" or "compare_devices" or "calculate") && Causes(Unclaimed(Normalize(answer))).Any(s=>Likely.IsMatch(s) && !Advice.IsMatch(s));
    // Correct answers that a non-technical reader would not follow. A word from the question or the documents is fine.
    public string[] Jargon(string answer)=>evidence.Any(e=>e.Name=="search_documents") ? [] :
        HardWords.Where(w=>Regex.IsMatch(Normalize(answer),w.Pattern,Loose|RegexOptions.Multiline) && !Regex.IsMatch(asks,w.Pattern,Loose)).Select(w=>w.Hint).ToArray();
    // Citations are checked first and then shown as a readable source below the text.
    public static string WithoutCitations(string text)=>Regex.Replace(Citation.Replace(text,""),@"[ \t]+(?=[.,;:!?\n]|$)","");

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
        // "Five and a half days" and "five days and a half" are 5.5 days.
        sentence=Regex.Replace(sentence,@"\b(\d+|one|"+string.Join('|',Words)+@")(?: and a half (?<unit>\p{L}+)| (?<unit>\p{L}+) and a half)\b",m=>
            $"{(int.TryParse(m.Groups[1].Value,out var n) ? n : Array.IndexOf(Words,m.Groups[1].Value.ToLowerInvariant())+2)}.5 {m.Groups["unit"].Value}",Loose);
        sentence=Counts(sentence);
        // Months and weekdays without a number must also come from the calculation or the question.
        if(calculated && Only)
        {
            var months=values.SelectMany(v=>v.Scope is not { } s ? [] : s.About.Month is { } own ? [own] : s.Months ?? []).ToHashSet();
            if(months.Count>0) foreach(var m in MonthsIn(sentence).Except(months).Except(periods).Except(MonthsIn(asks))) problems.Add($"{CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m)}, which is not in the result");
            if(weekdays.Count>0) foreach(var d in WeekdaysIn(sentence).Except(weekdays).Except(WeekdaysIn(asks))) problems.Add($"{(DayOfWeek)d}, which is not in the result");
        }
        // Tens and ratios are measurements or calculations written to look like prose.
        sentence=Regex.Replace(sentence,@"\b("+string.Join('|',Tens)+@")(?:[- ](one|"+string.Join('|',Words[..8])+@"))?\b",m=>(Array.IndexOf(Tens,m.Groups[1].Value.ToLowerInvariant())*10+20+
            (!m.Groups[2].Success ? 0 : Array.IndexOf(Words,m.Groups[2].Value.ToLowerInvariant())+2)).ToString(),Loose);
        sentence=Regex.Replace(sentence,@"(?<![\w.])(\d+(?:\.\d+)?) million\b",m=>(double.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)*1e6).ToString("0",CultureInfo.InvariantCulture),Loose);
        sentence=Clocks(sentence);
        foreach(var m in Regex.Matches(sentence,@"\b(?:doubl(?:ed|e)|twice|halv(?:ed|es)|half (?:of|the|as)|tripl(?:ed|e)|hundreds?|thousands?|million)\b|[¼½¾⅓⅔]",Loose).Cast<Match>()) problems.Add(m.Value);

        var rest=Regex.Replace(sentence,@"^\s*(?:[-•*]\s+)?\d{1,2}[.)]\s",m=>new string(' ',m.Length));
        rest=ReadDates(rest,out var dates);
        foreach(var date in dates)
            if(!moments.Any(m=>m.Covers(date)))
                problems.Add("date or time "+string.Join(' ',new[] {date.Year is null && date.Month is null ? null : $"{date.Year?.ToString() ?? "?"}-{date.Month:00}-{date.Day:00}",
                    date.Hour is null ? null : $"{date.Hour:00}:{date.Minute:00}"}.Where(x=>x is not null)));
        if(hours.Count>0 && Only) foreach(var date in dates.Where(d=>d.Hour is not null && d.Day is null && !hours.Contains(d.Hour.Value) && !stated.Contains(d.Hour.Value))) problems.Add($"the time {DateTime.Today.AddHours(date.Hour!.Value).ToString("h tt",CultureInfo.InvariantCulture)}, which is not in the result");
        if(calculated && Only && !mostly && Mostly.Match(sentence) is {Success:true} most && !Advice.IsMatch(sentence)) problems.Add($"\"{most.Value}\", which the result does not show");
        Order(sentence,problems);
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
            // "116.5 hours above 45 °C" names the limit that the query used. It says nothing about the average or the other side of the limit.
            if(limits.Where(c=>c.Operator!="=" && c.Value==(q.Signed ? -q.Number : q.Number)).ToArray() is {Length:>0} same && Side(before,rest[q.End..]) is { } side)
            {
                // The devices named before the limit, for which something was or was not found.
                var about=devices.Where(d=>Mentions(before,d)).ToArray() is {Length:>0} first ? first : mentioned;
                bool Found(Limited l,bool every)=>about.Intersect(l.Devices).ToArray() is {Length:>0} d ? every ? d.All(l.Happened!.Contains) : d.Any(l.Happened!.Contains) :
                    every && Regex.IsMatch(before,@"\b(?:all|every|each|both)\b",Loose) ? l.Devices.All(l.Happened!.Contains) : l.Happened!.Length>0;
                bool negative=Regex.IsMatch(sentence,@"\b(?:never|not|no|none|nothing|neither|nor|without|if|would|could|should|zero)\b|n['’]t\b|(?<![\d.,])0(?:\.0+)?\s+(?:hours?|minutes?|days?|times)\b",Loose);
                var fitting=same.Where(c=>(q.Unit is null || c.Unit is null || c.Unit==q.Unit) && (side==0 || side>0==c.Operator.StartsWith('>'))).ToArray();
                if(fitting.Length==0)
                {
                    // Nothing was found above the limit, so it stayed below it.
                    if(!Remaining.IsMatch(sentence) && !same.All(l=>l.Happened is not null && !Found(l,false)))
                        problems.Add($"{q.Text}, because the calculation counted readings {(same[0].Operator.StartsWith('>') ? "above" : "below")} {same[0].Value.ToString(CultureInfo.InvariantCulture)} {same[0].Unit}");
                }
                else if(!negative && fitting.All(l=>l.Happened is not null && !Found(l,true))) problems.Add($"{before.Split(' ')[^1]} {q.Text}, because the result shows that this did not happen{(about.Length>0 ? " for "+string.Join(" and ",about.Where(d=>!fitting.Any(l=>l.Happened!.Contains(d)))) : "")}");
                else if(!Regex.IsMatch(sentence,@"(?:\bnot|n['’]t)\s+(?:always|constantly|all)\b",Loose) && (!fitting.Any(l=>l.Average) && Steady.IsMatch(sentence) && measured.All(o=>o==q || o.Number==q.Number) || !mostly && Regex.IsMatch(sentence,@"\b(?:always|constantly|all the time|all (?:day|week|month|year)|all of (?:"+Month+"))",Loose))) problems.Add($"{q.Text}, because the calculation shows how long or how often this happened, not what was average, usual or constant");
                else if(Regex.IsMatch(sentence,@"\b(?:never|not once|at no time)\b|(?:(?<![\d.,])0(?:\.0+)?|\bzero)\s+(?:hours?|minutes?|days?|times)\b",Loose) && fitting.All(l=>l.Happened is not null && Found(l,true))) problems.Add($"never {before.Split(' ')[^1]} {q.Text}, because it did happen");
                continue;
            }
            if(found.Length==0)
            {
                // A limit from the question may be repeated beside a reading, as in "41 °C, below 60 °C".
                if(asked.Any(a=>a.Number==q.Number && a.Signed==q.Signed && (q.Unit is null || a.Unit==q.Unit)) && (q.Unit is null || measured.Any(o=>o!=q && o.Unit==q.Unit))) continue;
                // The most useful hint: the value is right but belongs to another device.
                var owner=mentioned.Length==1 ? values.Where(v=>v.Device is not null && v.Device!=mentioned[0] && v.Ref is null && (q.Unit is null || v.Unit==q.Unit) && Rounded(q.Signed ? -q.Number : q.Number,q.Decimals,v.Number)).Select(v=>v.Device).Distinct().ToArray() : [];
                problems.Add(owner.Length==1 ? $"{q.Text}, which belongs to {owner[0]}, so name {owner[0]} in that sentence" : q.Text);
            }
            else if(found.All(v=>v.Scope?.On==false) && Runs.IsMatch(sentence) && !Stops.IsMatch(sentence)) problems.Add($"{q.Text}, because that is about the time when the equipment was stopped, not running");
            else if(found.All(v=>v.Scope?.On==true) && Stops.IsMatch(sentence) && !Runs.IsMatch(sentence)) problems.Add($"{q.Text}, because that is about the time when the equipment was running, not stopped");
            else if(found.All(v=>v.Scope?.Selected==true) && !Conditional.IsMatch(sentence) && !found.Any(v=>v.Scope!.About.Text is { } own && Mentions(sentence,own) || v.Scope!.Months is {Length:>0} of && MonthsIn(sentence).Intersect(of).Any() ||
                v.Scope!.Dated && (dates.Any(d=>d.Day is not null) || Regex.IsMatch(sentence,@"\b(?:summer|winter|spring|autumn)\b",Loose)))) problems.Add($"{q.Text} without its condition, because it only covers the readings that fit the condition. Name the condition in that sentence");
            // A person's old note is not a measurement. It may only be quoted as a past report.
            else if(found.All(v=>v.Field=="incident"))
            {
                if(!Regex.IsMatch(sentence,@"\b(?:incidents?|reports?|reported|review(?:er|ed)?|earlier|previous|past)\b",Loose)) problems.Add($"{q.Text}, which comes from an incident report and must be described as such");
            }
            else if(found.All(v=>v.Ref is not null))
            {
                if(refs.Count>0 ? !found.Any(v=>refs.Contains(v.Ref!)) : !found.Any(v=>cited.Contains(v.Ref!)))
                    problems.Add($"{q.Text}, which is stated in {string.Join(" and ",found.Select(v=>$"[{v.Ref}]").Distinct())}. Cite it there only if that passage is about this equipment, otherwise leave it out");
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
            if(!Fits(v,q,sentence)) return false;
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
