using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;
using Device=IoT.Data.TelemetryQueries.Device;
using Metric=IoT.Data.TelemetryQueries.Metric;
using Window=IoT.Data.TelemetryQueries.Window;

namespace IoT.Data;

// Runs one SELECT that the model wrote. The host selects the devices, metrics, period and source, so the query only sees a prepared
// "readings" view and the result can say reliably what it covers. Query shapes that easily give a wrong answer are refused with a hint.
// Protection in layers: a list of allowed functions and no schema names, an empty search path, a read-only transaction,
// time and size limits, and a database login that can only read.
public sealed class CalculationQueries(TelemetryQueries data,string database)
{
    const int MaxRows=60,MaxCharacters=3500,ChartRows=1200,ChartCharacters=70000,MaxLength=1500,Seconds=10;
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    static HashSet<string> Words(string text)=>new(text.Split(' '),StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Functions=Words("avg sum min max count round abs ceil ceiling floor trunc mod power sqrt ln exp sign greatest least coalesce nullif "+
        "stddev stddev_samp stddev_pop variance var_samp var_pop percentile_cont percentile_disc mode corr regr_slope regr_r2 regr_intercept regr_count bool_and bool_or width_bucket "+
        "row_number rank dense_rank percent_rank cume_dist ntile lag lead first_value last_value nth_value date date_trunc date_bin date_part extract to_char make_interval make_date");
    // Words that may stand before a bracket without being a function.
    static readonly HashSet<string> Keywords=Words("select from where and or not in on using as by over filter group within when then else case having join lateral exists any all some "+
        "union except intersect with materialized limit offset between is distinct partition order rows range cast numeric decimal varchar timestamp time interval");
    static readonly HashSet<string> Refused=Words("recursive values like ilike similar zone overlaps table");
    static readonly HashSet<string> Clauses=Words("select from where group order having limit offset on");
    static readonly HashSet<string> Calendar=Words("monday tuesday wednesday thursday friday saturday sunday mon tue wed thu fri sat sun "+
        "january february march april may june july august september october november december jan feb mar apr jun jul aug sep oct nov dec");
    static readonly Regex Tokens=new(@"\G(?:(?<space>\s+)|(?<text>'(?:[^']|'')*')|(?<name>[a-z_][a-z0-9_]*|""[^""]+"")|(?<number>\d+(?:\.\d+)?(?:e[+-]?\d+)?|\.\d+)|(?<symbol>::|<=|>=|<>|!=|[-+*/%(),.<>=]))",Loose);

    // Clause is the part of the SELECT a word belongs to, and Select says which one. Filter means inside FILTER or CASE, which selects rows for one column only.
    record Token(string Kind,string Text,int At,string Clause,bool Filter,string Opener,int Select)
    {
        public string Name=>Kind=="name" ? Text.Trim('"').ToLowerInvariant() : "";
        public string Literal=>Text[1..^1].Trim();
    }
    // Limits such as "load > 70", so that an answer can say which readings were used. Average is for HAVING avg(load)>70. For is the result column it is limited to, or null for all.
    public record Condition(string? Column,string Operator,double Value,string? Unit,string? For=null,bool Average=false);
    // One result column of a SELECT and the words it is calculated from.
    record Item(string Name,int From,int To);

    static Token[] Read(string sql)
    {
        if(sql.Length>MaxLength) throw new ArgumentException($"The query is longer than {MaxLength} characters.");
        if(sql.Contains("--") || sql.Contains("/*")) throw new ArgumentException("Leave out comments.");
        var tokens=new List<Token>();
        var open=new Stack<(string Clause,bool Filter,string Opener,int Select)>();
        var (clause,filter,opener,select)=("",false,"",0);
        int cases=0,selects=0;
        for(int at=0;at<sql.Length;)
        {
            if(Tokens.Match(sql,at) is not {Success:true} m) throw new ArgumentException($"'{sql[at]}' is not allowed. Send one SELECT without a semicolon.");
            var kind=new[] {"space","text","name","number","symbol"}.First(k=>m.Groups[k].Success);
            // E'..' and U&'..' can hide characters.
            if(kind=="text" && tokens.Count>0 && tokens[^1] is {Kind:"name"} prefix && prefix.At+prefix.Text.Length==at) throw new ArgumentException("Put a space before text in quotes.");
            if(kind!="space")
            {
                var word=kind=="name" ? m.Value.ToLowerInvariant() : "";
                // The row limit is added around the query, so it must not close that bracket itself.
                if(m.Value==")") (clause,filter,opener,select)=open.Count>0 ? open.Pop() : throw new ArgumentException("A closing bracket has no opening one.");
                // "extract(hour FROM time)" starts no new clause.
                if(Clauses.Contains(word) && opener is not ("extract" or "over" or "group") && !(word=="group" && tokens.LastOrDefault()?.Name=="within")) clause=word;
                if(word=="select") select=++selects;
                if(word=="case") cases++;
                tokens.Add(new(kind,m.Value,at,clause,filter || cases>0,opener,select));
                if(word=="end" && cases>0) cases--;
                if(m.Value=="(")
                {
                    open.Push((clause,filter,opener,select));
                    opener=tokens.Count>1 ? tokens[^2].Name : "";
                    filter=filter || opener=="filter";
                }
            }
            at+=m.Length;
        }
        if(tokens.Count==0 || tokens[0].Name is not ("select" or "with")) throw new ArgumentException("Send one SELECT query.");
        return tokens.ToArray();
    }

    // What the names in a query stand for, as far as time is concerned.
    sealed class Reading
    {
        readonly Token[] tokens;
        readonly int[] inside;
        readonly HashSet<string> times=["time","slot"],clocks=[];
        public readonly List<Item> Items=[];
        // Names in "WITH daily(day,v) AS (" and the tokens that open such a list.
        public readonly HashSet<string> Listed=[];
        readonly HashSet<int> lists=[];
        static readonly HashSet<string> Ends=Words("from where union except intersect limit"),Splits=Words("and or where on not having when join left right inner full cross group order limit union"),Hours=Words("hour minute dow isodow"),
            // Their result is a number, even when they are given times.
            Numbers=Words("over count sum avg corr regr_slope regr_r2 regr_intercept regr_count");

        public Reading(Token[] tokens)
        {
            this.tokens=tokens;
            inside=new int[tokens.Length];
            var open=new Stack<int>();
            for(int i=0;i<tokens.Length;i++)
            {
                if(tokens[i].Text==")") open.TryPop(out _);
                inside[i]=open.Count>0 ? open.Peek() : -1;
                if(tokens[i].Text=="(") open.Push(i);
            }
            for(int s=0;s<tokens.Length;s++)
            {
                if(tokens[s].Name!="select") continue;
                var named=ListBefore(s);
                int from=At(s+1)?.Name=="distinct" ? s+2 : s+1,count=0;
                for(int i=from;i<=tokens.Length;i++)
                {
                    bool level=i==tokens.Length || inside[i]==inside[s];
                    if(!(i==tokens.Length || level && (tokens[i].Text=="," || Ends.Contains(tokens[i].Name)) || i==Close(inside[s]))) continue;
                    if(i>from)
                    {
                        var (last,before)=(tokens[i-1],i-2>=from ? tokens[i-2] : null);
                        bool label=Own(last) && before is not null && before.Text!="." && before.Text!="::" && (before.Name=="as" || before.Kind!="symbol" || before.Text==")");
                        Items.Add(new(label || last.Kind=="name" && (before is null || before.Text==".") ? last.Name : "",from,label ? before!.Name=="as" ? i-2 : i-1 : i));
                        if(count<named.Length) Items.Add(Items[^1] with { Name=named[count] });
                    }
                    count++;
                    from=i+1;
                    if(i==tokens.Length || tokens[i].Text!=",") break;
                }
            }
            // A name made from another one, such as day from time, until nothing new is found.
            for(bool more=true;more;)
            {
                more=false;
                foreach(var item in Items.Where(o=>o.Name!=""))
                    for(int i=item.From;i<item.To;i++)
                    {
                        // CASE WHEN month=7 THEN 'July' is a time, but CASE WHEN month=7 THEN temperature is a reading.
                        if(tokens[i].Filter && !(Enclosing(i).All(n=>n!="filter") && Enumerable.Range(item.From,item.To-item.From-1).Any(n=>tokens[n].Name=="then" && tokens[n+1].Kind=="text"))) continue;
                        if(Enclosing(i,item.From).Any(Numbers.Contains)) continue;
                        if(Column(i,times)) more|=(Clock(i) ? clocks : times).Add(item.Name);
                        else if(Column(i,clocks)) more|=clocks.Add(item.Name);
                    }
            }
        }
        // A name of the query itself. "time" is a column and a type.
        static bool Own(Token t)=>t.Kind=="name" && (t.Name=="time" || !Keywords.Contains(t.Name));
        Token? At(int i)=>i>=0 && i<tokens.Length ? tokens[i] : null;
        int Close(int open)=>open<0 ? tokens.Length : Array.FindIndex(tokens,open+1,t=>t.Text==")" && inside[Array.IndexOf(tokens,t)]==inside[open]);
        string[] ListBefore(int select)
        {
            if(At(select-1)?.Text!="(" || At(select-2)?.Name!="as" || At(select-3)?.Text!=")") return [];
            int open=select-4;
            while(open>0 && tokens[open].Text!="(") open--;
            if(open<2 || !(At(open-2)?.Name=="with" || At(open-2)?.Text==",") || !tokens[(open+1)..(select-3)].All(t=>t.Kind=="name" || t.Text==",")) return [];
            lists.Add(open-1);
            var names=tokens[(open+1)..(select-3)].Where(t=>t.Kind=="name").Select(t=>t.Name).ToArray();
            Listed.UnionWith(names);
            return names;
        }
        public bool List(int i)=>lists.Contains(i);
        // The names in front of the brackets around a word, from the inside out.
        IEnumerable<string> Enclosing(int i,int from=0) { for(int open=inside[i];open>=from;open=inside[open]) yield return At(open-1)?.Name ?? ""; }
        bool Column(int i,HashSet<string> names)=>names.Contains(tokens[i].Name) && At(i+1)?.Text is not ("(" or ".") && At(i+1)?.Kind!="text" && At(i-1)?.Text!="::" && At(i-1)?.Name!="as";
        // The hour or the weekday, which selects no part of the period.
        bool Clock(int i)
        {
            int start=At(i-1)?.Text=="." ? i-2 : i;
            return At(start-1)?.Name=="from" && Hours.Contains(At(start-2)?.Name ?? "") && tokens[i].Opener=="extract" ||
                tokens[i].Opener=="date_part" && At(start-1)?.Text=="," && At(start-2) is {Kind:"text"} part && Hours.Contains(part.Literal) ||
                tokens[i].Opener=="to_char" && At(i+1)?.Text=="," && At(i+2) is {Kind:"text"} form && !Regex.IsMatch(form.Literal,"y,|yy|mm|mon|dd|ww|iw|rm|q|j",Loose) ||
                At(i+1)?.Text=="::" && At(i+2)?.Name=="time";
        }
        // "a.slot=b.slot" and "slot IN (SELECT slot …)" match readings with each other.
        bool Joins(int i)
        {
            if(tokens[i].Opener=="using" || At(i+1)?.Name=="is") return true;
            int end=i;
            for(int around=inside[i];around>0 && Functions.Contains(tokens[around-1].Name);around=inside[around]) end=Close(around);
            if(At(end+1)?.Name=="in" && At(end+2)?.Text=="(" && At(end+3)?.Name=="select")
                return Enumerable.Range(end+4,4).TakeWhile(n=>n<tokens.Length && tokens[n].Name!="from" && tokens[n].Text!=",").Any(n=>Column(n,times));
            int open=inside[i];
            while(open>0 && Functions.Contains(tokens[open-1].Name)) open=inside[open];
            int from=i,to=i;
            while(from-1>open && !(inside[from-1]==open && Splits.Contains(tokens[from-1].Name))) from--;
            while(to+1<tokens.Length && to+1!=Close(open) && !(inside[to+1]==open && Splits.Contains(tokens[to+1].Name))) to++;
            var equal=Enumerable.Range(from,to-from+1).Where(n=>inside[n]==open && tokens[n].Text=="=").ToArray();
            return equal.Length==1 && Enumerable.Range(from,equal[0]-from).Any(n=>Column(n,times)) && Enumerable.Range(equal[0],to-equal[0]+1).Any(n=>Column(n,times)) &&
                !tokens[from..(to+1)].Any(t=>t.Kind=="number" || t.Name is "select" or "interval" or "make_interval" || t.Kind=="text" && char.IsDigit(t.Literal.FirstOrDefault()));
        }
        // "time>='2026-01-01'" changes nothing when the period starts there. Models often repeat it.
        // Only as a plain condition of its own: with NOT, OR or a comparison behind it, the meaning is another one.
        bool Repeats(int i,Window window)
        {
            int before=At(i-1)?.Text=="." ? i-3 : i-1,n=i+2;
            if(tokens[i].Name!="time" || At(before)?.Name is not ("where" or "and") || Items.Any(o=>o.Name=="time" && !(tokens[o.To-1].Name=="time" && (o.To-o.From==1 || o.To-o.From==3 && tokens[o.From+1].Text==".")))) return false;
            DateTime? Date()
            {
                if(At(n)?.Name is "timestamp" or "timestamptz" or "date") n++;
                if(At(n) is not {Kind:"text"} text || !DateTimeOffset.TryParse(text.Literal,CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out var date)) return null;
                n++;
                if(At(n)?.Text=="::" && At(n+1)?.Name is "timestamp" or "timestamptz" or "date") n+=2;
                return date.UtcDateTime;
            }
            // 23:59:59 stands for the end of a day.
            bool Starts(DateTime? date)=>date<=window.FromUtc;
            bool Ends(DateTime? date)=>date>=window.ToUtc.AddSeconds(-1);
            bool same=At(i+1)?.Text==">=" ? Starts(Date()) : At(i+1)?.Text is "<" or "<=" ? Ends(Date()) : At(i+1)?.Name=="between" && Starts(Date()) && At(n++)?.Name=="and" && Ends(Date());
            return same && (At(n) is null or {Name:"and" or "group" or "order" or "limit" or "having" or "union"} || At(n)!.Text==")" && At(inside[i]+1)?.Name is "select" or "with");
        }
        // A limit on time in WHERE, so that the result covers less than the stated period.
        public bool Shortens(Window window)=>Enumerable.Range(0,tokens.Length).Any(i=>tokens[i].Clause is "where" or "on" or "having" && !tokens[i].Filter && Column(i,times) && !Clock(i) && !Enclosing(i).Any(n=>n is "over" or "count") && !Joins(i) && !Repeats(i,window));
        // Months that single columns were limited to, as in FILTER (WHERE extract(month FROM time)=7). Empty when they are not whole months or not clear.
        public int[] Months(Window window)
        {
            var found=new List<int>();
            bool Range(DateTime from,DateTime to)
            {
                if(from.Day!=1 || to.Day!=1 || from.TimeOfDay!=default || to.TimeOfDay!=default || to<=from) return false;
                for(var m=from;m<to && m<from.AddYears(1);m=m.AddMonths(1)) found.Add(m.Month);
                return true;
            }
            DateTime? Date(int i)=>At(i) is {Kind:"text"} text && Regex.IsMatch(text.Literal,@"^\d{4}-\d\d") && DateTimeOffset.TryParse(text.Literal.Length==7 ? text.Literal+"-01" : text.Literal,CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out var date) ? date.LocalDateTime : null;
            for(int i=0;i<tokens.Length;i++)
            {
                if(!tokens[i].Filter) continue;
                if(tokens[i].Name=="month" && tokens[i].Opener=="extract")
                {
                    int op=Close(inside[i])+1;
                    var numbers=tokens[Math.Min(op+1,tokens.Length)..].TakeWhile(t=>t.Kind=="number" || t.Text is "(" or "," || t.Name=="and").Where(t=>t.Kind=="number").Select(t=>int.TryParse(t.Text,out var n) && n is >=1 and <=12 ? n : 0).ToArray();
                    if(numbers.Length==0 || numbers.Contains(0)) return [];
                    if(At(op)?.Text=="=") found.Add(numbers[0]);
                    else if(At(op)?.Name=="in") found.AddRange(numbers);
                    else if(At(op)?.Name=="between" && numbers.Length==2 && numbers[0]<=numbers[1]) found.AddRange(Enumerable.Range(numbers[0],numbers[1]-numbers[0]+1));
                    else return [];
                }
                else if(Date(i) is { } date)
                {
                    var before=At(i-1);
                    // The other end stands behind "AND time<" or "AND" of BETWEEN. Without one the period of the query ends it.
                    int end=before?.Name=="between" ? i+2 : At(i+1)?.Name=="and" && At(i+2)?.Name=="time" && At(i+3)?.Text=="<" ? i+4 : At(i+1)?.Name=="and" && At(i+3)?.Text=="." && At(i+5)?.Text=="<" ? i+6 : -1;
                    if(before?.Text=="=") { if(!Range(date,date.AddMonths(1))) return []; }
                    else if(before?.Text==">=" || before?.Name=="between")
                    {
                        if(end>0 && Date(end) is null || !Range(date,end>0 ? Date(end)!.Value : window.ToUtc.ToLocalTime())) return [];
                        if(end>0) i=end;
                    }
                    else if(before?.Text!="<" || !Range(window.FromUtc.ToLocalTime(),date)) return [];
                }
            }
            return found.Distinct().ToArray();
        }
        // "lag(running) OVER … AS previous" is the reading before, not another limit.
        public bool Previous(string name)=>Items.Any(o=>o.Name==name && tokens[o.From..o.To].Any(t=>t.Name is "lag" or "lead"));
        // The result column that a word in FILTER or CASE belongs to.
        public string? For(int i)=>!tokens[i].Filter ? null : Items.Where(o=>o.Name!="" && i>=o.From && i<o.To).OrderBy(o=>o.To-o.From).FirstOrDefault()?.Name;
        // Result columns that cover only some hours, weekdays or dates. "*" means all.
        public string[] Partly()=>Enumerable.Range(0,tokens.Length).Where(i=>(tokens[i].Filter || tokens[i].Clause=="where") && !Enclosing(i).Contains("over") &&
            (Column(i,clocks) || Column(i,times) && (Clock(i) || tokens[i].Filter && !Joins(i)))).Select(i=>For(i) ?? "*").Distinct().ToArray();
        // "72.5::numeric AS average" would present the model's own number as a result.
        public bool Constant(Item item)=>tokens[item.From].Opener!="exists" && tokens[item.From..item.To].Any(t=>t.Kind is "number" or "text") && !tokens[item.From..item.To].Any(t=>t.Name is "count" or "row_number") &&
            !(tokens[item.From].Kind=="text" && tokens.Any(t=>t.Name=="union")) && !Enumerable.Range(item.From,item.To-item.From).Any(i=>Own(tokens[i]) && At(i+1)?.Text!="(" && At(i-1)?.Text!="::" && At(i-1)?.Name!="as");
    }

    // Everything that could reach something else, or that looks right but gives a wrong answer.
    static void Check(Token[] tokens,Reading reading,Device[] devices,string[] columns,Window window)
    {
        Token? Next(int i,int by=1)=>i+by>=0 && i+by<tokens.Length ? tokens[i+by] : null;
        var labels=tokens.Where((t,i)=>t.Kind=="text" && (Next(i,-1)?.Name is "then" or "else" || Next(i)?.Name=="as")).Select(t=>t.Literal).ToHashSet();
        for(int i=0;i<tokens.Length;i++)
        {
            var (t,before,after)=(tokens[i],Next(i,-1),Next(i));
            var name=t.Name;
            if(Refused.Contains(name)) throw new ArgumentException(name=="zone" ? "Times are already in the user's timezone. Leave out AT TIME ZONE." : $"{name.ToUpperInvariant()} is not allowed.");
            if(Regex.IsMatch(name,"^(?:pg_|reg[a-z]+$|(?:current|session|system)_(?:user|role|schema|catalog)$|user$)")) throw new ArgumentException($"'{name}' is not available. Read only from readings.");
            // "(r).f" and "r.f" would call a function without brackets, so a name after a dot must be a column or be defined in another SELECT.
            if(t.Text=="." && before?.Text==")") throw new ArgumentException("Leave out the dot after a bracket.");
            if(name!="" && before?.Text=="." && !columns.Contains(name) && !reading.Listed.Contains(name) && !reading.Items.Any(o=>o.Name==name && tokens[o.From].Select!=t.Select)) throw new ArgumentException($"There is no column {name}. Columns of readings: {string.Join(", ",columns)}.");
            if(name!="" && after?.Text=="(" && !Functions.Contains(name) && !(Keywords.Contains(name) && !t.Text.StartsWith('"')) && !reading.List(i))
                throw new ArgumentException($"The function {name} is not available. Use standard ones such as avg, sum, count, percentile_cont, date_trunc or extract.");
            if(t.Kind=="number" && t.Clause=="select" && (before?.Name=="select" || before?.Text==",") && after?.Text=="+" && !Functions.Contains(t.Opener)) throw new ArgumentException(constant);
            // max(time) beside max(value) is the end of the data, not the moment of the highest value.
            if(name is "max" or "min" && after?.Text=="(" && t.Clause!="order" && Next(i,2)?.Name is "time" or "slot" && t.Clause!="order" && tokens.Where((o,at)=>o.Select==t.Select && o.Clause=="select" && o.Name is "max" or "min" or "avg" && o.Select==t.Select && Next(at)?.Text=="(" && Next(at,2)?.Name is not ("time" or "slot")).Any())
                throw new ArgumentException($"{name}(time) is only the {(name=="max" ? "last" : "first")} time in the data, not the time of the highest or lowest value. Select time and the value with ORDER BY and LIMIT 1 instead.");
            // A misspelled or changed name matches nothing, which looks like "never happened".
            if(t.Kind=="text" && !(Functions.Contains(t.Opener) && before?.Text is "(" or "," || char.IsDigit(t.Literal.FirstOrDefault()) || Calendar.Contains(t.Literal) || labels.Contains(t.Literal) || devices.Any(d=>d.Id==t.Literal)))
                throw new ArgumentException($"{t.Text} is not one of the selected devices ({string.Join(", ",devices.Select(d=>d.Id))}). Select devices with the devices argument. Each measurement is a column, not a text.");
            if(name=="device" && (after?.Text is "<>" or "!=" || after?.Name=="not")) throw new ArgumentException("Select only the devices that count with the devices argument, instead of leaving some out.");
        }
        if(reading.Items.Any(reading.Constant)) throw new ArgumentException(constant);
        if(reading.Shortens(window)) throw new ArgumentException("Set the period with fromUtc and toUtc instead of WHERE, so that the result covers exactly that period. Only a column may be limited to a part of it, with FILTER.");
    }
    const string constant="A result column must be calculated from the readings, not written into the query.";

    static Condition[] Conditions(Token[] tokens,Reading reading,Dictionary<string,string> units)
    {
        var found=new List<Condition>();
        double Number(int i)=>double.Parse(tokens[i].Text,CultureInfo.InvariantCulture)*(tokens[i-1].Text=="-" ? -1 : 1);
        void Add(int column,string op,int number)
        {
            // "HAVING max(temperature)>60" and "60<max(temperature)" limit the temperature.
            var call=column>=0 && tokens[column].Text==")" ? column-3 : column>=0 && column+3<tokens.Length && tokens[column+1].Text=="(" ? column : -1;
            bool aggregate=call>=0 && tokens[call].Name is "avg" or "max" or "min" && call>=0 && tokens[call+3].Text==")";
            bool average=aggregate && tokens[call].Name=="avg";
            if(aggregate) column=call+2;
            var name=column>=0 && units.ContainsKey(tokens[column].Name) ? tokens[column].Name : null;
            if(name is null && column>=0 && reading.Previous(tokens[column].Name)) return;
            // "extract(hour FROM time)>=22" and "rank<=3" limit something else than a measurement.
            if(name is null && (column<0 || tokens[column].Kind!="name" || tokens[column].Name is "hours" or "rank" or "rn" or "row_number")) return;
            found.Add(new(name,op,Number(number),name is null ? null : units[name],reading.For(number),average));
        }
        for(int i=1;i<tokens.Length;i++)
        {
            if(tokens[i].Kind!="number") continue;
            int sign=tokens[i-1].Text=="-" ? 1 : 0,at=i-1-sign;
            if(at>0 && tokens[at].Text is ">" or "<" or ">=" or "<=" or "=") Add(at-1,tokens[at].Text,i);
            else if(i+1<tokens.Length && tokens[i+1].Text is ">" or "<" or ">=" or "<=" && i+2<tokens.Length) Add(i+2,tokens[i+1].Text.Replace('>','#').Replace('<','>').Replace('#','<'),i);
            else if(at>0 && tokens[at].Name=="between") Add(at-1,">=",i);
            else if(at>3 && tokens[at].Name=="and" && tokens[at-1].Kind=="number" && tokens[at-2].Name=="between") Add(at-3,"<=",i);
        }
        return found.Distinct().Take(8).ToArray();
    }

    // Columns that say what a row is about.
    static readonly Regex Labels=new("^(?:(?:hottest|coldest|warmest|coolest|busiest|peak)_)?(?:(?:hour|day)(?:_of_(?:the_)?(?:day|week|month|year))?|month(?:_of_(?:the_)?year)?|weekday|dow|isodow|week|year|quarter)(?:_(?:number|num|no))?$",Loose);
    // "litres, hours_above_55 … WHERE temperature>55" limits the litres too. Only the name of the hours says so, and the total would be too small.
    static string? Mixed(Token[] tokens,Condition[] conditions,string[] figures)
    {
        static bool Lasts(string name)=>Regex.IsMatch(name,"(?:^|_)(?:hours|hrs|minutes|days|count|times|readings|percent|percentage|pct|share)(?:_|$)",Loose);
        foreach(var c in conditions.Where(c=>c.For is null && !c.Average && c.Column is not null))
        {
            var value=Math.Abs(c.Value).ToString(CultureInfo.InvariantCulture);
            if(!tokens.Any(t=>t.Kind=="number" && t.Clause=="where" && !t.Filter && double.Parse(t.Text,CultureInfo.InvariantCulture)==Math.Abs(c.Value))) continue;
            bool Says(string name)=>Regex.IsMatch(name,"(?:^|_)(?:while|when|during|"+(c.Unit=="boolean" ? "running|runs?|ran|stop(?:s|ped)?|idle|standstill|on|off" :
                value.Replace('.','_')+"[a-z]*|above|over|exceed(?:s|ed|ing)?|below|under|between|within|outside|at_least|at_most|high|low|hot|cold|warm|cool|freezing")+")(?:_|$)",Loose);
            var (with,without)=(figures.Where(Says).ToArray(),figures.Where(f=>!Says(f)).ToArray());
            // "litres, hours" names the limit nowhere, although it changes both.
            if(with.Length==0 && c.Unit!="boolean" && figures.Any(Lasts) && !figures.All(Lasts)) (with,without)=(figures.Where(Lasts).ToArray(),figures.Where(f=>!Lasts(f)).ToArray());
            if(with.Length>0 && without.Length>0) return $"WHERE {c.Column}{c.Operator}{c.Value.ToString(CultureInfo.InvariantCulture)} limits every column, also {string.Join(", ",without)}. If only {string.Join(", ",with)} needs it, leave it out of WHERE and use FILTER (WHERE {c.Column}{c.Operator}{c.Value.ToString(CultureInfo.InvariantCulture)}) in that column. "+
                $"If the user wants all of them limited, say so in each name, such as {without[0]}_while_{(c.Unit=="boolean" ? c.Value==0 ? "stopped" : "running" : (c.Operator[0]=='<' ? "below_" : "above_")+value.Replace('.','_'))}.";
        }
        return null;
    }

    // The columns of a chart: X for the axis, or null for one bar per column. Split names the line or bar colour a row belongs to. A scatter chart has two Values, across and up.
    // Whole is false if the query leaves rows out, such as the three hottest months. The other months have readings all the same.
    public record Chart(string Type,int? X,int? Split,int[] Values,bool Whole=true);
    static readonly Regex Dated=new(@"^\d{4}-\d\d-\d\d");
    // Checked here, so that the model gets a hint and can correct its query.
    static Chart Draw(string type,string[] names,List<object?[]> rows,string?[] units)
    {
        bool Text(int i)=>rows.Any(r=>r[i] is string);
        bool Time(int i)=>rows.Any(r=>r[i] is string s && Dated.IsMatch(s));
        int Distinct(int i)=>rows.Select(r=>r[i]).Distinct().Count();
        static string Measured(string? unit)=>unit switch {""=>"a count","boolean"=>"on/off",_=>unit!};
        var labels=Enumerable.Range(0,names.Length).Where(i=>Text(i) || Labels.IsMatch(names[i])).ToArray();
        var values=Enumerable.Range(0,names.Length).Except(labels).Where(i=>rows.Any(r=>r[i] is double)).ToArray();
        if(values.Length==0) throw new ArgumentException("A chart needs a column with figures.");
        if(values.Any(i=>units[i] is null)) throw new ArgumentException($"Name {names[values.First(i=>units[i] is null)]} after what it measures, such as average_temperature or hours_above_45, so that the chart can show the unit.");
        if(type=="scatter")
        {
            if(values.Length!=2) throw new ArgumentException("A scatter chart needs two figures in each row, such as average_outdoor_temperature and average_temperature.");
            int? group=labels.Where(i=>Text(i) && !Time(i)).Select(i=>(int?)i).FirstOrDefault();
            if(group is { } g && Distinct(g)>3) throw new ArgumentException($"A scatter chart can show at most 3 different values of {names[g]}.");
            return rows.Count(r=>values.All(i=>r[i] is double))<3 ? throw new ArgumentException("A scatter chart needs at least 3 rows, such as one per day.") : new(type,null,group,values);
        }
        if(values.Select(i=>units[i]).Distinct().Count()>1) throw new ArgumentException($"One chart shows one unit, but {names[values[0]]} is in {Measured(units[values[0]])} and {names[values.First(i=>units[i]!=units[values[0]])]} in {Measured(units[values.First(i=>units[i]!=units[values[0]])])}. Make one chart for each, or use scatter to compare two.");
        int? x=null,split=null;
        if(labels.Length==0 && (rows.Count>1 || type=="line")) throw new ArgumentException("Start with the column for the axis, such as day, month or device.");
        if(labels.Length>2) throw new ArgumentException("Use at most two columns that name a row, such as month and device. For a month of a year use date_trunc('month',time).");
        if(labels.Length==1) x=labels[0];
        if(labels.Length==2)
        {
            if(values.Length>1) throw new ArgumentException("With one line or bar per device, return only one column with figures.");
            split=labels.Where(i=>!Time(i)).OrderBy(i=>names[i]=="device" ? 0 : 1).ThenBy(Distinct).Select(i=>(int?)i).FirstOrDefault() ?? throw new ArgumentException("Use only one column with a time.");
            x=labels.First(i=>i!=split);
        }
        int series=split is { } s ? Distinct(s) : values.Length,places=x is { } a ? Distinct(a) : values.Length;
        if(x is null) series=1;
        if(series>6) throw new ArgumentException("A chart can show at most 6 lines or bar colours.");
        if(x is { } axis)
        {
            if(rows.GroupBy(r=>(r[axis],split is { } by ? r[by] : null)).Any(g=>g.Count()>1)) throw new ArgumentException($"There are several rows for the same {names[axis]}. Group by {names[axis]}{(rows.Select(r=>r[axis]).Distinct().Count()<rows.Count && split is null ? " and add the device or other column that tells them apart" : "")}.");
            if(type=="line" && Text(axis) && !Time(axis) && !rows.All(r=>r[axis] is string text && Calendar.Contains(text.Split(' ')[0]))) throw new ArgumentException("A line chart needs a time on the axis. Use bar to compare names.");
        }
        if(places*series<2) throw new ArgumentException("One figure needs no chart. Leave out chart.");
        if(type=="line" && places<3) throw new ArgumentException("A line needs at least 3 points. Use bar.");
        if(type=="bar" && places*series>80) throw new ArgumentException("That is too many bars. Use line, or group by month.");
        return new(type,x,split,values);
    }

    static string Quote(string text)=>"'"+text.Replace("'","''")+"'";
    // "OutdoorTemperature" becomes outdoor_temperature.
    static string Column(string metric)=>Regex.Replace(Regex.Replace(metric,@"(?<=[a-z0-9])(?=[A-Z])","_"),@"[^A-Za-z0-9]+","_").Trim('_').ToLowerInvariant();

    public async Task<object> Run(string sql,string[] deviceNames,string[] metricNames,Window window,CancellationToken ct,string? chart=null)
    {
        chart=string.IsNullOrWhiteSpace(chart) ? null : chart.Trim().ToLowerInvariant();
        if(chart is not (null or "line" or "bar" or "scatter")) throw new ArgumentException("chart must be line, bar or scatter.");
        // The page draws a chart, so it may have more rows than a model can read.
        var (maxRows,maxCharacters)=chart is null ? (MaxRows,MaxCharacters) : (ChartRows,ChartCharacters);
        // As for the period, midnight UTC in the query means the user's own midnight.
        sql=Regex.Replace(sql.Trim().TrimEnd(';').Trim(),@"'(\d{4}-\d\d-\d\d)[T ]00:00(?::00(?:\.0+)?)?(?:Z|\+00(?::?00)?)'","'$1'");
        sql=Regex.Replace(sql,@"'(\d{4}-\d\d-\d\d[T ]23:59(?::59(?:\.\d+)?)?)(?:Z|\+00(?::?00)?)'","'$1'");
        var tokens=Read(sql);
        if(deviceNames.Length is <1 or >8 || metricNames.Length is <1 or >6) throw new ArgumentException("Select 1 to 8 devices and 1 to 6 metrics.");
        var inventory=await data.Inventory(ct);
        var devices=deviceNames.Select(d=>TelemetryQueries.FindDevice(inventory,d)).DistinctBy(d=>d.Id).ToArray();
        // A metric needs to exist on one of the devices only, for example load of a pump and the outdoor temperature.
        var metrics=metricNames.SelectMany(name=>
        {
            var found=devices.SelectMany(d=>d.Metrics.Select(m=>(Device:d,Metric:m))).Where(p=>TelemetryQueries.Key(name)==TelemetryQueries.Key(p.Metric.Name) || TelemetryQueries.Key(name)==TelemetryQueries.Key(p.Metric.Name+p.Metric.Unit)).ToArray();
            return found.Length>0 ? found : throw new KeyNotFoundException($"Metric '{name}' is not registered for {string.Join(", ",devices.Select(d=>d.Id))}. Metrics: {string.Join(", ",devices.SelectMany(d=>d.Metrics).Select(m=>m.Name).Distinct())}.");
        }).DistinctBy(p=>(p.Device.Id,p.Metric.Id)).ToArray();
        if(devices.FirstOrDefault(d=>metrics.All(m=>m.Device.Id!=d.Id)) is { } without) throw new ArgumentException($"{without.Id} measures none of these. Its metrics: {string.Join(", ",without.Metrics.Select(m=>m.Name))}.");
        var series=metrics.GroupBy(p=>Column(p.Metric.Name)).ToArray();
        if(series.FirstOrDefault(g=>g.Select(p=>p.Metric.Unit).Distinct().Count()>1) is { } mixed) throw new ArgumentException($"{mixed.First().Metric.Name} has different units on these devices. Use one device.");
        static bool OnOff(Metric m)=>m.Register is "coil" or "discrete" || m.Unit=="boolean";
        var units=series.ToDictionary(g=>g.Key,g=>OnOff(g.First().Metric) ? "boolean" : g.First().Metric.Unit);
        string[] columns=["time","slot","device","hours",..series.Select(g=>g.Key)];
        // Models write 'pump 1' and OutdoorTemperature. Text that clearly means a device or a column gets its exact spelling.
        foreach(var t in tokens.Reverse())
            if((t.Kind=="text" ? inventory.Where(d=>TelemetryQueries.Key(d.Id)==TelemetryQueries.Key(t.Literal)).Select(d=>Quote(d.Id)) :
                t.Kind=="name" ? columns.Where(c=>c.Replace("_","")==t.Name.Replace("_","")) : []).ToArray() is [var one]) sql=sql.Remove(t.At,t.Text.Length).Insert(t.At,one);
        tokens=Read(sql);
        var reading=new Reading(tokens);
        Check(tokens,reading,devices,columns,window);

        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        await using var transaction=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        async Task<object?> Execute(string text,params object[] values)
        {
            await using var cmd=new NpgsqlCommand(text,db,transaction) {CommandTimeout=Seconds+5};
            foreach(var value in values) cmd.Parameters.AddWithValue(value);
            return await cmd.ExecuteScalarAsync(ct);
        }
        var schema="\""+((string)(await Execute("SELECT current_schema()"))!).Replace("\"","\"\"")+"\"";
        // Without a schema name only the prepared view can be found, because the search path is empty.
        var schemas=(string[])(await Execute("SELECT array_agg(nspname::text) FROM pg_catalog.pg_namespace"))!;
        if(tokens.FirstOrDefault(t=>t.Kind=="name" && schemas.Contains(t.Text.Trim('"'),StringComparer.OrdinalIgnoreCase)) is { } outside) throw new ArgumentException($"'{outside.Text}' is not available. Read only from readings.");
        await Execute("SET TRANSACTION READ ONLY");
        // Days and hours in the query are the user's own.
        var zone=TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id,out var iana) ? iana : "UTC";
        // The planner cannot see that slot is nearly unique. Without nested loops a join of a year takes less than a second.
        await Execute("SELECT set_config('TimeZone',$1,true),set_config('statement_timeout',$2,true),set_config('search_path','',true),set_config('enable_nestloop','off',true)",zone,(Seconds*1000).ToString(CultureInfo.InvariantCulture));
        var step="(CASE r.device "+string.Concat(devices.Select(d=>$"WHEN {Quote(d.Id)} THEN {TelemetryQueries.Interval(d,window).ToString(CultureInfo.InvariantCulture)} "))+"END)";
        // The history holds the reading at the end of each quarter of an hour, and the newest one of the quarter that is still running.
        var slot=window.Close ? $"date_bin(make_interval(secs=>{step}),r.time,'2000-01-01 00:00Z')" : DeviceHistory.Slot.Replace("time-","r.time-");
        // Up to now, each reading stands only for the part of its quarter that lies in the period. Otherwise the last hour would have five quarters.
        var hours=window.Close ? $"{step}/3600.0::float8" : $"CASE WHEN {DeviceHistory.Slot.Replace("time-","$5::timestamptz-")}>now() THEN (extract(epoch FROM least({slot},$5)-greatest({slot}-interval '15 minutes',$4))/3600)::float8 ELSE 0.25::float8 END";
        // One row per device and polling interval, with a column for each metric. Two readings in one interval count once.
        var view=$"""
            WITH readings AS (
                SELECT min(r.time) AS time,{slot} AS slot,r.device,{hours} AS hours,
                  {string.Join(",\n      ",series.Select(g=>$"{(units[g.Key]=="boolean" ? "max" : "avg")}(r.value) FILTER (WHERE c.registry_id IN ({string.Join(',',g.Select(p=>Quote(p.Metric.Id)).Distinct())})) AS \"{g.Key}\""))}
                FROM {schema}.{(window.Close ? "readings" : DeviceHistory.View)} r JOIN {schema}.metric_catalog c USING(node,device,metric)
                WHERE r.node=$1 AND r.device=ANY($2) AND c.registry_id=ANY($3) AND r.time>=$4 AND r.time<$5{(window.Close ? " AND r.origin='mqtt'" : "")}
                  AND r.quality='good' AND r.value IS NOT NULL AND r.value NOT IN ('NaN'::float8,'Infinity'::float8,'-Infinity'::float8)
                GROUP BY 2,3)
            """;
        NpgsqlCommand Command(string text)
        {
            var cmd=new NpgsqlCommand(view+text,db,transaction) {CommandTimeout=Seconds+5};
            foreach(var value in new object[] {TelemetryQueries.Node,devices.Select(d=>d.Id).ToArray(),metrics.Select(m=>m.Metric.Id).Distinct().ToArray(),window.FromUtc,window.ToUtc}) cmd.Parameters.AddWithValue(value);
            return cmd;
        }
        try
        {
            // First what there is to read, so that missing data is never taken for "never happened".
            var there=new Dictionary<(string Device,string Column),double>();
            DateTime? first=null,last=null;
            await using(var cmd=Command($"\nSELECT device,min(time),max(time){string.Concat(series.Select(g=>$",coalesce(sum(hours) FILTER (WHERE \"{g.Key}\" IS NOT NULL),0)"))} FROM readings GROUP BY device"))
            await using(var reader=await cmd.ExecuteReaderAsync(ct))
                while(await reader.ReadAsync(ct))
                {
                    if(first is null || reader.GetDateTime(1)<first) first=reader.GetDateTime(1);
                    if(last is null || reader.GetDateTime(2)>last) last=reader.GetDateTime(2);
                    for(int i=0;i<series.Length;i++) there[(reader.GetString(0),series[i].Key)]=reader.GetDouble(3+i);
                }
            var empty=metrics.Where(m=>there.GetValueOrDefault((m.Device.Id,Column(m.Metric.Name)))==0).Select(m=>$"{m.Device.Id} {m.Metric.Name}").ToArray();
            if(empty.Length>0) throw new ArgumentException($"There are no readings of {string.Join(", ",empty)} in this period. Readings cover {await Extent()}.");
            var coverage=metrics.Min(m=>there[(m.Device.Id,Column(m.Metric.Name))])*100/(window.ToUtc-window.FromUtc).TotalHours;

            string[] names;
            var rows=new List<object?[]>();
            await using(var cmd=Command($"\nSELECT * FROM (\n{sql}\n) result LIMIT {maxRows+1}"))
            await using(var reader=await cmd.ExecuteReaderAsync(ct))
            {
                names=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
                if(names.Length>8) throw new ArgumentException("Return at most 8 columns.");
                if(names.FirstOrDefault(n=>n is "?column?" or "case" || Functions.Contains(n) && n is not ("rank" or "row_number")) is { } unnamed) throw new ArgumentException($"Give every result column a clear name with AS, such as average_temperature, instead of {unnamed}.");
                if(names.Distinct().Count()<names.Length) throw new ArgumentException("Give every result column its own name.");
                while(await reader.ReadAsync(ct)) rows.Add(Enumerable.Range(0,names.Length).Select(i=>Cell(reader,i)).ToArray());
            }
            if(rows.Count>maxRows) throw new ArgumentException($"The result has more than {maxRows} rows. Aggregate more, or sort and add LIMIT.");
            if(rows.Sum(r=>r.Sum(c=>(c?.ToString()?.Length ?? 4)+3))>maxCharacters) throw new ArgumentException("The result is too long. Return fewer rows or columns.");
            // A date in the query may lie where there are no readings.
            bool dated=tokens.Any(t=>t.Kind=="text" && Regex.IsMatch(t.Literal,@"^\d{4}-"));
            var conditions=Conditions(tokens,reading,units);
            if(Mixed(tokens,conditions,names.Where((n,i)=>!Labels.IsMatch(n) && rows.Any(r=>r[i] is double)).ToArray()) is { } unclear) throw new ArgumentException(unclear);
            var (partly,months)=(reading.Partly(),reading.Months(window));
            var kinds=names.Select(n=>Unit(n,units)).ToArray();
            // "avg(running) AS share_running" is 1 for always, which would be shown as 1%. A load is a percentage already.
            if(!tokens.Any(t=>t.Kind=="number" && double.Parse(t.Text,CultureInfo.InvariantCulture)==100) &&
                names.Where((n,i)=>kinds[i]=="%" && rows.Any(r=>r[i] is double) && Regex.IsMatch(n,"(?:^|_)(?:percent|percentage|pct|share)(?:_|$)",Loose) && (Measure(n,units) is not { } own || units[own]!="%")).FirstOrDefault() is { } fraction)
                throw new ArgumentException($"{fraction} is a fraction. Multiply it by 100 to get a percentage.");
            // No hours above a limit means that it never happened. An average flow of 0 is a real reading.
            bool none=rows.All(r=>r.Select((c,i)=>c is null || conditions.Length>0 && c is 0.0 && kinds[i] is "" or "hours" or "minutes" or "days" && c is 0.0).All(x=>x));
            // A LIMIT at the end that was not reached left nothing out.
            bool cut=tokens.Where((t,i)=>t.Name is "offset" or "having" or "row_number" or "rank" or "dense_rank" or "ntile" || t.Name is "limit" or "fetch" &&
                !(t.Name=="limit" && tokens[i..].All(o=>o.Text!=")") && tokens.ElementAtOrDefault(i+1) is { Kind:"number" } most && double.Parse(most.Text,CultureInfo.InvariantCulture)>rows.Count)).Any();
            var drawn=chart is null || none ? null : Draw(chart,names,rows,kinds) with { Whole=!cut && !reading.Partly().Contains("*") };
            return new {window,devices=devices.Select(d=>d.Id),metrics=series.Select(g=>g.First().Metric.Name),
                // Only when the devices measure different things, such as a pump and the weather.
                measured=metrics.GroupBy(m=>m.Device.Id).Select(g=>string.Join('|',g.Select(m=>m.Metric.Name).Order())).Distinct().Count()<2 ? null : metrics.GroupBy(m=>m.Device.Id).Select(g=>new {device=g.Key,metrics=g.Select(m=>m.Metric.Name)}),columns=names.Select((c,i)=>new {name=c,unit=kinds[i],device=devices.Length>1 && Measure(c,units) is { } of && series.First(g=>g.Key==of).Select(p=>p.Device.Id).Distinct().ToArray() is [var only] ? only : null}),rows,rowCount=rows.Count,
                conditions=conditions.Length>0 ? conditions : null,
                // Columns that cover only weekends, some hours or some dates.
                partly=partly.Length>0 ? partly : null,months=months.Length>0 ? months : null,
                chart=drawn,cut=cut ? true : (bool?)null,firstTime=first,lastTime=last,coveragePercent=Math.Round(Math.Min(100,coverage),1),
                note=!none ? null : dated ? "Nothing matched. There may be no readings on the dates in the query, so this is unknown, not 0." : "There are readings in this period, but none matches these conditions. A count or duration is 0."};
        }
        catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.QueryCanceled) { throw new ArgumentException($"The query took longer than {Seconds} seconds. Make it simpler or use a shorter period."); }
        catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.UndefinedTable && !e.MessageText.Contains("."+DeviceHistory.View)) { throw new ArgumentException($"{e.MessageText}. The only table is readings, with the columns {string.Join(", ",columns)}."); }
        catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.UndefinedTable) { throw new ArgumentException(DeviceHistory.Missing); }
        // Classes 21, 22 and 42 are mistakes in the query, such as a division by zero or an unknown column.
        catch(PostgresException e) when(e.SqlState[..2] is "21" or "22" or "42" or "0A" or "25") { throw new ArgumentException($"The query failed: {e.MessageText}.{(e.SqlState==PostgresErrorCodes.UndefinedColumn ? $" Columns of readings: {string.Join(", ",columns)}." : e.MessageText.Contains("round(") ? " Leave out round." : "")}"); }
        catch(Exception e) when(e is OverflowException or InvalidCastException) { throw new ArgumentException("The result has a value that cannot be shown. Return plain numbers, text or times."); }
        async Task<string> Extent()=>await Execute($"SELECT to_char(min(time),'YYYY-MM-DD')||' to '||to_char(max(time),'YYYY-MM-DD') FROM {schema}.{DeviceHistory.View} WHERE node=$1 AND time<=now()",TelemetryQueries.Node) as string ?? "nothing";
    }

    // The metric that a column name mentions. "outdoor_temperature" is more exact than "temperature".
    static string? Measure(string column,Dictionary<string,string> units)=>units.Keys.Where(u=>Regex.IsMatch(column,$"(?:^|_){Regex.Escape(u)}(?:_|$)",Loose)).MaxBy(u=>u.Length);

    // The unit of a column follows from its name. Null means that it is not certain.
    static string? Unit(string column,Dictionary<string,string> units)
    {
        bool Has(string words)=>Regex.IsMatch(column,$"(?:^|_)(?:{words})(?:_|$)",Loose);
        if(Has("percent|percentage|pct|share")) return "%";
        if(Has("hours|hrs") && !Has("of_day")) return "hours";
        if(Has("minutes")) return "minutes";
        if(Has("days") && !Has("of_week")) return "days";
        if(Has("lit(?:re|er)s?")) return "litres";
        if(Has("count|number|readings|times|rank|corr|correlation|ratio|events|starts|stops")) return "";
        var own=Measure(column,units);
        var plain=own is not null ? units[own] : units.Values.Distinct().Count()==1 ? units.Values.First() : null;
        bool statistic=Has("avg|average|mean|median|min|max|minimum|maximum|highest|lowest|peak|difference|diff|change|stddev|std|spread|range|warmer|cooler|higher|lower");
        return column.Equals(own,StringComparison.OrdinalIgnoreCase) || statistic && !Has("total|sum|variance") ? plain : null;
    }

    // Times are shown in the user's zone. A local midnight is a day.
    static object? Cell(NpgsqlDataReader row,int i)
    {
        if(row.IsDBNull(i)) return null;
        var type=row.GetDataTypeName(i);
        if(type.StartsWith("timestamp",StringComparison.Ordinal) || type=="date")
        {
            var time=row.GetDateTime(i);
            if(time.Kind==DateTimeKind.Utc) time=time.ToLocalTime();
            return time.TimeOfDay==TimeSpan.Zero ? time.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture) :
                new DateTimeOffset(DateTime.SpecifyKind(time,DateTimeKind.Local)).ToString("yyyy-MM-ddTHH:mm:sszzz",CultureInfo.InvariantCulture);
        }
        if(type=="interval") throw new ArgumentException("Return durations as a number, for example sum(hours).");
        return row.GetValue(i) switch
        {
            double d=>double.IsFinite(d) ? d : null,float f=>float.IsFinite(f) ? (double)f : null,
            decimal d=>(double)d,int n=>(double)n,long n=>(double)n,short n=>(double)n,bool b=>b,string s=>s.Trim() is {Length:>60} text ? text[..60] : s.Trim(),
            _=>throw new ArgumentException($"Column {row.GetName(i)} has a type that cannot be shown. Return numbers, text or times.")
        };
    }
}
