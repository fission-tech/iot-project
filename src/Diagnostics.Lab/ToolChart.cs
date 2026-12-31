using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Diagnostics.Lab;

// Turns a calculated result into what the page draws. Every point is copied from the rows of the query, and the title and notes
// come from the same result, so the model cannot give a chart a wrong number, device or period.
static partial class ToolAnswer
{
    // Labels are the full names for the table and the pointer, and Axis the short ones. Times are only set for a line over time.
    public record Series(string Name,double?[]? Values,Spot[]? Points=null);
    public record Spot(double X,double Y,string? Label);
    public record Chart(string Type,string Title,string About,string[] Notes,string? XName,string? XUnit,string YName,string YUnit,string[]? Labels,string[]? Axis,DateTime[]? Times,Series[] Series,string Empty,bool Whole=true);

    public static bool Drawn(ToolEvidence e)=>Picture(e) is not null;
    public static Chart[] Charts(ToolEvidence[] evidence)=>Unique(evidence).Select(Picture).OfType<Chart>().ToArray();
    // Saved chats are drawn again each time they are opened, so a result that cannot be drawn must not stop them.
    static Chart? Picture(ToolEvidence e)
    {
        if(e.Error || e.Name!="calculate" || JsonNode.Parse(e.Result) is not JsonObject data || data["chart"] is not JsonObject) return null;
        try { return Draw(data); }
        catch(Exception x) when(x is ArgumentException or FormatException or InvalidOperationException or IndexOutOfRangeException or KeyNotFoundException or NullReferenceException) { return null; }
    }

    static Chart Draw(JsonNode data)
    {
        var spec=data["chart"]!;
        var type=$"{spec["type"]}";
        int? At(string name)=>(int?)Value(spec[name]);
        var columns=Columns(data);
        var rows=Items(data,"rows").OfType<JsonArray>().ToArray();
        var values=Items(spec,"values").Select(v=>(int)Value(v)!).ToArray();
        // "pump_01_average" becomes "Pump-01 average".
        string Label(string column)=>Items(data,"devices").Select(d=>$"{d}").Aggregate(column.Replace('_',' ').ToLowerInvariant(),(text,d)=>
            Regex.Replace(text,@"\b"+Regex.Replace(Regex.Escape(d.ToLowerInvariant()),@"\\?[^a-z\\]*?0*(\d+)$"," ?0*$1")+@"(?!\d)",d));
        // The average of an on/off value is a share of the time.
        double? Figure(JsonNode? cell,int column)=>Value(cell) is { } v ? columns[column].Unit=="boolean" ? v*100 : v : null;
        string UnitOf(int column)=>columns[column].Unit switch {"boolean"=>"%",var u=>u ?? ""};
        bool whole=spec["whole"]?.GetValue<bool>()!=false;
        var notes=new[] {Used(data).Trim(),whole ? "" : "It shows only the values that were asked for, not all.",Missing([(data,"")]).Trim(),Reach(data)}.Where(n=>n.Length>0).ToArray();
        // With a limit, a month without a value had readings but none that matched.
        var empty=data["conditions"] is JsonArray {Count:>0} || data["partly"] is JsonArray {Count:>0} ? "none" : "no reading";
        var about=$"{(data["measured"] is null ? List(Items(data,"devices").Select(d=>$"{d}")) : Capital(Covered(data)))}, {Regex.Replace(Period(data["window"]),"^(?:in|on) (?!the )","")}. {(Source(data["window"]?["origin"])=="live readings" ? "Live readings" : "Made-up practice data")}.";
        if(type=="scatter")
        {
            var (across,up)=(values[0],values[1]);
            var groups=rows.GroupBy(r=>At("split") is { } g ? $"{r[g]}" : "").Select(g=>new Series(g.Key,null,g.Where(r=>values.All(i=>Value(r[i]) is not null)).Select(r=>
                new Spot(Figure(r[across],across)!.Value,Figure(r[up],up)!.Value,string.Join(", ",r.Select((c,i)=>i!=At("split") && !values.Contains(i) ? Place(c,columns[i].Name).Full : "").Where(t=>t!="") ) is {Length:>0} text ? text : null)).ToArray())).ToArray();
            return new(type,$"{Capital(Label(columns[up].Name))} compared with {Label(columns[across].Name)}",about,notes,Capital(Label(columns[across].Name)),UnitOf(across),Capital(Label(columns[up].Name)),UnitOf(up),null,null,null,groups,empty);
        }
        var unit=UnitOf(values[0]);
        var names=values.Select(i=>Label(columns[i].Name)).ToArray();
        if(At("x") is not { } x)
            return new(type,Capital(names.Length==2 ? List(names) : List(Items(data,"metrics").Select(Words))),about,notes,null,null,Capital(List(Items(data,"metrics").Select(Words))),unit,names.Select(Capital).ToArray(),names.Select(Capital).ToArray(),null,[new("",values.Select(i=>Figure(rows[0][i],i)).ToArray())],empty);

        // Midnight among hours is written as a date only.
        bool clock=rows.Any(r=>Regex.IsMatch($"{r[x]}",@"^\d{4}-\d\d-\d\dT"));
        var places=rows.Select(r=>r[x]).DistinctBy(c=>$"{c}").Select(c=>(Key:$"{c}",Place:Place(c,columns[x].Name,clock))).ToArray();
        // Time runs from early to late, and names such as devices keep the order of the query.
        if(places.All(p=>p.Place.Order is not null)) places=whole ? Filled(places.OrderBy(p=>p.Place.Order).ToArray(),data) : places.OrderBy(p=>p.Place.Order).ToArray();
        double?[] Row(Func<JsonArray,bool> of,int column) { var found=rows.Where(of).ToDictionary(r=>$"{r[x]}",r=>Figure(r[column],column));return places.Select(p=>found.GetValueOrDefault(p.Key)).ToArray(); }
        var series=At("split") is { } split ? rows.Select(r=>$"{r[split]}").Distinct().Order(StringComparer.Ordinal).Select(name=>new Series(Capital(name),Row(r=>$"{r[split]}"==name,values[0]))).ToArray() :
            values.Select((v,i)=>new Series(values.Length==1 ? "" : Capital(names[i]),Row(_=>true,v))).ToArray();
        var times=places.All(p=>p.Place.Time is not null) ? places.Select(p=>p.Place.Time!.Value).ToArray() : null;
        var labels=places.Select(p=>p.Place.Full).ToArray();
        var axis=Axis(places.Select(p=>p.Place).ToArray());
        if(times is not null && whole && places[0].Place.Kind=="time") Gaps(ref times,ref labels,ref axis,series,empty=="none" ? "None" : "No readings");
        if(type=="bar") times=null;
        var by=places[0].Place.Kind switch {"device"=>"by device","quarter"=>"per quarter","month"=>"per month","week" or "week number"=>"per week","day"=>"per day","hour"=>"by hour of the day","weekday"=>"by day of the week","year"=>"per year","time"=>"over time",_=>""};
        var title=values.Length<=2 ? List(names) : List(Items(data,"metrics").Select(Words));
        return new(type,$"{Capital(title)} {by}".Trim(),about,notes,null,null,Capital(title),unit,labels,axis,times,series,empty,whole);
    }

    // A day, week or month without a row keeps its place, so that nobody overlooks it.
    static (string Key,Position Place)[] Filled((string Key,Position Place)[] places,JsonNode data)
    {
        var kind=places[0].Place.Kind;
        if(kind is not ("hour" or "weekday" or "quarter" or "month" or "week" or "day")) return places;
        DateTime Next(DateTime t,int by)=>kind=="quarter" ? t.AddMonths(3*by) : kind=="month" ? t.AddMonths(by) : t.AddDays(kind=="week" ? 7*by : by);
        DateTime Limit(string edge,string reading,bool late)=>new[] {Time(data["window"]?[edge]),Time(data[reading])}.OfType<DateTime>().Select(t=>t.ToLocalTime()).DefaultIfEmpty(places[late ? ^1 : 0].Place.Time ?? default).OrderBy(t=>late ? t.Ticks : -t.Ticks).First();
        if(places.Any(p=>p.Place.Time is null))
        {
            // Hours, weekdays and months without a year: those that the period contains.
            var (start,end)=(Limit("fromUtc","firstTime",false),Limit("toUtc","lastTime",true));
            (string column,int from,int count)=kind switch {"hour"=>("hour",0,24),"weekday"=>("weekday",1,7),"month"=>("month",1,12),_=>("",0,0)};
            bool Contains(int n)
            {
                for(var t=new DateTime(start.Year,start.Month,start.Day,start.Hour,0,0);t<=end;t=kind=="hour" ? t.AddHours(1) : t.AddDays(1))
                    if((kind switch {"hour"=>t.Hour,"weekday"=>((int)t.DayOfWeek+6)%7+1,_=>t.Month})==n) return true;
                return false;
            }
            if(count==0 || start==default || places.Any(p=>p.Place.Order is null)) return places;
            var there=places.ToDictionary(p=>p.Place.Order!.Value);
            return Enumerable.Range(from,count).Select(n=>(n,Place:Place(JsonValue.Create((double)n),column))).Where(p=>there.ContainsKey(p.Place.Order!.Value) || Contains(p.n))
                .Select(p=>there.TryGetValue(p.Place.Order!.Value,out var place) ? place : ("",p.Place)).ToArray();
        }
        var (first,last,known)=(places[0].Place.Time!.Value,places[^1].Place.Time!.Value,places.ToDictionary(p=>p.Place.Time!.Value));
        for(var (from,left)=(Limit("fromUtc","firstTime",false),1200);left>0 && Next(first,-1)>=(kind=="quarter" ? new DateTime(from.Year,(from.Month-1)/3*3+1,1) : kind=="month" ? new DateTime(from.Year,from.Month,1) : from.Date);left--) first=Next(first,-1);
        for(var (to,left)=(Limit("toUtc","lastTime",true),1200);left>0 && Next(last,1)<to;left--) last=Next(last,1);
        var all=new List<(string,Position)>();
        for(var t=first;t<=last && all.Count<1200;t=Next(t,1)) all.Add(known.TryGetValue(t,out var place) ? place : ("",Place(JsonValue.Create(t.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)),kind)));
        return all.ToArray();
    }

    // A gap in the readings must show as a gap in the line.
    static void Gaps(ref DateTime[] times,ref string[] labels,ref string[] axis,Series[] series,string missing)
    {
        if(times.Length<2) return;
        var steps=times.Zip(times.Skip(1),(a,b)=>(b-a).TotalSeconds).Order().ToArray();
        var usual=steps[steps.Length/2];
        for(int i=times.Length-1;i>0;i--)
        {
            if((times[i]-times[i-1]).TotalSeconds<=usual*1.6) continue;
            times=[..times[..i],times[i-1]+(times[i]-times[i-1])/2,..times[i..]];
            labels=[..labels[..i],missing,..labels[i..]];
            axis=[..axis[..i],"",..axis[i..]];
            for(int s=0;s<series.Length;s++) series[s]=series[s] with { Values=[..series[s].Values![..i],null,..series[s].Values![i..]] };
        }
    }

    // One position on the axis. Order is null for names such as devices.
    record struct Position(string Full,string Kind,double? Order,DateTime? Time);
    static Position Place(JsonNode? cell,string column,bool clock=false)
    {
        var (kind,number)=Kind(column,cell);
        var text=$"{cell}";
        // Written by the query itself, such as "2026-27" for a week or "2026-07-01 14:00". Without an offset it is the user's time.
        if(Named(column,"week") && Regex.Match(text,@"^(\d{4})-?W?(\d\d)$",RegexOptions.IgnoreCase) is {Success:true} week) return new($"Week {int.Parse(week.Groups[2].Value,CultureInfo.InvariantCulture)} of {week.Groups[1].Value}","week number",int.Parse(week.Groups[1].Value+week.Groups[2].Value,CultureInfo.InvariantCulture),null);
        if(Named(column,"quarter") && Value(cell) is >=1 and <=4 and var part) return new($"Quarter {part:0}","quarter number",part,null);
        if(text=="") return new("Other","name",null,null);
        bool dated=Regex.IsMatch(text,@"^\d{4}-(?:0[1-9]|1[0-2])(?:-\d\d(?:$|[T ]\d\d:\d\d))?") && (text.Length==7 || Local(cell) is not null);
        if(kind=="hour") return new(DateTime.Today.AddHours(number).ToString("h tt",CultureInfo.InvariantCulture),"hour",number,null);
        // The week starts on Monday.
        if(kind=="weekday") return new(Capital(Days[number]),"weekday",(number+6)%7,null);
        if(kind=="year") return new(text,"year",number,null);
        if(kind=="month" && Regex.Match(text,@"\d{4}") is not {Success:true}) return new(Capital(Months[number-1]),"month",number,null);
        if(kind=="month" && !dated && DateTime.TryParse("1 "+text,CultureInfo.InvariantCulture,out var named)) return Month(named);
        if(!dated) return new(text,Regex.IsMatch(text,@"^\p{L}+-\d+$") ? "device" : "name",null,null);
        if(text.Length==7) return Month(DateTime.ParseExact(text,"yyyy-MM",CultureInfo.InvariantCulture));
        if(text.Length==10 && !clock)
        {
            var day=DateTime.ParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture);
            return Named(column,"quarter") && day is {Day:1,Month:1 or 4 or 7 or 10} ? new($"{day.ToString("MMMM",CultureInfo.InvariantCulture)} to {day.AddMonths(2).ToString("MMMM yyyy",CultureInfo.InvariantCulture)}","quarter",day.Ticks,day) : Named(column,"month") && day.Day==1 ? Month(day) : Named(column,"week") ? new("Week of "+Day(day),"week",day.Ticks,day) : new(Day(day),"day",day.Ticks,day);
        }
        var time=Local(cell)!.Value;
        return new($"{time.ToString("h:mm tt",CultureInfo.InvariantCulture)} on {Day(time)}","time",time.Ticks,time);
        static Position Month(DateTime t)=>new(t.ToString("MMMM yyyy",CultureInfo.InvariantCulture),"month",t.Ticks,t);
    }
    static string[] Axis(Position[] places)
    {
        var times=places.Select(p=>p.Time).OfType<DateTime>().ToArray();
        if(times.Length<places.Length) return places.Select(p=>p.Kind is "month" or "weekday" ? p.Full[..3] : p.Full).ToArray();
        var years=times.Select(t=>t.Year).Distinct().Count()>1;
        var short_=times.Max()-times.Min()<=TimeSpan.FromDays(2);
        return places.Select(p=>p.Time!.Value.ToString(p.Kind=="quarter" ? $"MMM'–{p.Time.Value.AddMonths(2).ToString("MMM",CultureInfo.InvariantCulture)}'"+(years ? " yyyy" : "") : p.Kind=="month" ? years ? "MMM yyyy" : "MMM" : p.Kind=="time" && short_ ? "h:mm tt" : years ? "d MMM yyyy" : "d MMM",CultureInfo.InvariantCulture)).ToArray();
    }
    // A chart to the end of the year must not look as if the readings stopped being high in December.
    static string Reach(JsonNode data)
    {
        if(Time(data["window"]?["fromUtc"]) is not { } from || Time(data["window"]?["toUtc"]) is not { } to || Time(data["firstTime"]) is not { } first || Time(data["lastTime"]) is not { } last) return "";
        var (late,early)=(first-from>TimeSpan.FromDays(1),to-last>TimeSpan.FromDays(1));
        return !late && !early ? "" : $"The readings {(late ? $"start on {Day(first.ToLocalTime())}" : "")}{(late && early ? " and " : "")}{(early ? $"end on {Day(last.ToLocalTime())}" : "")}.";
    }

    // One sentence for a chart when the model's own text could not be used.
    static string Extremes(JsonNode data)
    {
        var chart=Draw(data);
        if(!chart.Whole || chart.Series is not [{ Values: { } values }] || values.OfType<double>().Distinct().Count()<2 || values.Length<3) return "";
        var (most,least)=(values.OfType<double>().Max(),values.OfType<double>().Min());
        string At(double value)=>$"{Figure(value,chart.YUnit)}{(chart.YUnit is "hours" or "minutes" or "days" or "litres" ? " "+chart.YUnit : "")} ({chart.Labels![Array.IndexOf(values,value)]})";
        return $" The highest value is {At(most)} and the lowest is {At(least)}.";
    }

    // A model needs a few rows of a long chart, not hundreds. The highest and lowest are among them.
    public static string Shorter(string result)
    {
        if(JsonNode.Parse(result) is not JsonObject data || data["chart"] is not JsonObject spec) return result;
        var rows=Items(data,"rows").OfType<JsonArray>().ToArray();
        if(rows.Length<=36) return result;
        var split=(int?)Value(spec["split"]);
        var keep=new HashSet<int> {0,rows.Length-1};
        foreach(var group in Enumerable.Range(0,rows.Length).GroupBy(i=>split is { } s ? $"{rows[i][s]}" : ""))
            foreach(var column in Items(spec,"values").Select(v=>(int)Value(v)!))
                if(group.Where(i=>Value(rows[i][column]) is not null).ToArray() is {Length:>0} known) keep.UnionWith([known.MaxBy(i=>Value(rows[i][column])),known.MinBy(i=>Value(rows[i][column]))]);
        data["rows"]=new JsonArray(keep.Order().Select(i=>rows[i].DeepClone()).ToArray());
        data["onlySome"]=$"These are the first, last, highest and lowest of {rows.Length} rows. The user sees all of them in the chart. For another figure use calculate again.";
        return data.ToJsonString(Json);
    }
}
