using System.ComponentModel;
using IoT.Data;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class CalculationTools(CalculationQueries data,TelemetryQueries source)
{
    [McpServerTool(Name="calculate",ReadOnly=true),Description("""
        Any other calculation: totals, rankings, medians, counts, hours above a value, tables per month or hour of the day, or conditions on several metrics. The database runs one PostgreSQL SELECT on the table
        readings(time, slot, device, hours, …) with one more column per selected metric, such as temperature, load or outdoor_temperature. It holds only the selected devices and the period from fromUtc to toUtc, so do not filter by date. One row is one reading time of one device. hours is the time it stands for, so sum(hours) is a duration. slot is equal for rows of different devices taken together. Days and hours are in the user's timezone.
        With several devices, group by device. Name every result column with AS, such as hours_above_45, average_temperature or percent_of_time. Calculate differences and percentages in the query. Do not round. At most 60 rows.
        Hours above 45: SELECT sum(hours) AS hours_above_45 FROM readings WHERE temperature>45
        Hottest months: SELECT date_trunc('month',time) AS month, avg(temperature) AS average_temperature FROM readings GROUP BY 1 ORDER BY 2 DESC LIMIT 3
        Highest value and when: SELECT time, temperature FROM readings WHERE temperature IS NOT NULL ORDER BY temperature DESC LIMIT 1
        How often it stopped: SELECT count(*) AS stops FROM (SELECT running, lag(running) OVER (ORDER BY slot) AS previous FROM readings) s WHERE running=0 AND previous=1
        Total and hours above 55: SELECT sum(flow*hours*60) AS litres, sum(hours) FILTER (WHERE temperature>55) AS hours_above_55 FROM readings. WHERE limits every column, FILTER only one.
        Pump with weather: SELECT avg(p.temperature) AS average_temperature FROM readings p JOIN readings w USING (slot) WHERE p.device='Pump-01' AND w.outdoor_temperature>30
        chart draws the result for the user: line for a development over time, bar to compare months, hours of the day or devices, scatter for one figure against another, such as temperature against load with one dot per day. Put the axis column first, then one figure, or several with the same unit. Add the device column for one line or bar colour per device. A chart may have 1200 rows, such as a year per day for three devices.
        Two pumps per day, chart line: SELECT date_trunc('day',time) AS day, device, avg(temperature) AS average_temperature FROM readings GROUP BY 1,2 ORDER BY 1
        On/off metrics such as running are 1 or 0. Litres from a flow in L/min: sum(flow*hours*60) AS litres.
        """)]
    public Task<string> Calculate(string sql,string[] devices,string[] metrics,string fromUtc,CancellationToken ct,string? toUtc=null,string? origin=null,string? chart=null)=>
        TelemetryTools.Read(async()=>
        {
            var now=TelemetryTools.Now();
            var (from,to)=TelemetryQueries.Dates(fromUtc,string.IsNullOrWhiteSpace(toUtc) ? null : toUtc);
            var end=TelemetryTools.Until(to,now);
            return await data.Run(sql,devices,metrics,await source.Choose(from!,end.ToString("O"),string.IsNullOrWhiteSpace(origin) ? null : origin,now,ct),ct,chart);
        });
}
