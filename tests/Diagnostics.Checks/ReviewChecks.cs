using System.Text.Json;
using Diagnostics.Lab;
using static Expect;

// Which answers may be shown after a review of a period, and what the application writes itself.
static class ReviewChecks
{
    static readonly DateTime Now=new(2026,12,31,7,0,0,DateTimeKind.Utc);
    static ToolEvidence Tool(string name,string result)=>new(name,JsonSerializer.Deserialize<JsonElement>("{}"),result,1,false);
    // Both pumps on 13 August 2026. The outlet valve of Pump-01 was partly closed.
    static readonly ToolEvidence Pumps=Tool("review_period","""
        {"window":{"fromUtc":"2026-08-12T19:00:00Z","toUtc":"2026-08-13T19:00:00Z"},"reviewed":["Pump-01","Pump-02"],"nothingUnusual":["Pump-02"],"devices":[
         {"device":"Pump-01","unusual":[{"startedUtc":"2026-08-13T10:15:00Z","endedUtc":"2026-08-13T18:45:00Z","hours":8.5,"readings":[
           {"metric":"Temperature","unit":"°C","direction":"higher than usual","averageThen":67.4,"usualThen":60.3},{"metric":"OutletPressure","unit":"bar","direction":"higher than usual","averageThen":5.39,"usualThen":4.49},{"metric":"Flow","unit":"L/min","direction":"lower than usual","averageThen":48.6,"usualThen":70.7}]}],
          "metrics":[{"metric":"Temperature","unit":"°C","average":56.1,"usual":53.6,"atSameWorkload":61.6},{"metric":"OutletPressure","unit":"bar","average":4.27,"usual":3.94,"atSameWorkload":4.81},{"metric":"Flow","unit":"L/min","average":56.5,"usual":64.6,"atSameWorkload":55.3},{"metric":"Vibration","unit":"mm/s","average":1.95,"usual":1.95,"atSameWorkload":2.04},{"metric":"Load","unit":"%","average":54.7,"usual":52.1}]},
         {"device":"Pump-02","metrics":[{"metric":"Temperature","unit":"°C","average":55.1,"usual":54.8,"atSameWorkload":57.1},{"metric":"OutletPressure","unit":"bar","average":4.12,"usual":4.11,"atSameWorkload":4.27},{"metric":"Flow","unit":"L/min","average":66.6,"usual":66.4,"atSameWorkload":68.4},{"metric":"Vibration","unit":"mm/s","average":2.01,"usual":2.01,"atSameWorkload":2.04},{"metric":"Load","unit":"%","average":58.3,"usual":55.3}]}],
         "weather":{"device":"Weather-01","metric":"OutdoorTemperature","unit":"°C","average":26.3,"usual":24},
         "comparison":["Temperature: Pump-01 higher than Pump-02 on average, at the same workload Pump-01 higher than Pump-02."],
         "incidents":[{"device":"Pump-01","pattern":"Outlet restriction signature","startedUtc":"2026-08-13T12:00:00Z","recoveredUtc":"2026-08-13T22:00:00Z","decision":"corrected","reviewNote":"There was a restriction, but no blockage. The outlet valve was left partly closed after maintenance. Check valve position first."}],
         "notes":["Usual means at the same workload and weather in the rest of the past year."]}
        """);
    static readonly ToolEvidence August=Tool("review_period","""
        {"window":{"fromUtc":"2026-07-31T19:00:00Z","toUtc":"2026-08-31T19:00:00Z"},"reviewed":["Pump-01","Pump-02"],"nothingUnusual":["Pump-01","Pump-02"],"devices":[
         {"device":"Pump-01","metrics":[{"metric":"Flow","unit":"L/min","average":61.8,"usual":62,"atSameWorkload":62.4}]},{"device":"Pump-02","metrics":[{"metric":"Flow","unit":"L/min","average":60.8,"usual":60.7,"atSameWorkload":62.9}]}],"notes":[]}
        """);
    // Both ran warmer because of the heat, by about as much. Nothing usual to compare with, as it was the only heatwave.
    static readonly ToolEvidence Heat=Tool("review_period","""
        {"window":{"fromUtc":"2026-07-09T19:00:00Z","toUtc":"2026-07-15T19:00:00Z"},"reviewed":["Pump-02","Motor-01"],"nothingUnusual":[],"devices":[
         {"device":"Pump-02","notJudged":["Temperature"],"metrics":[{"metric":"Temperature","unit":"°C","average":56.7,"weekBefore":52.6},{"metric":"Vibration","unit":"mm/s","average":1.82,"usual":1.83}]},
         {"device":"Motor-01","notJudged":["Temperature"],"metrics":[{"metric":"Temperature","unit":"°C","average":58.3,"weekBefore":54.1},{"metric":"Vibration","unit":"mm/s","average":2.05,"usual":2.06}]}],
         "comparison":["Temperature against the week before: Pump-02 higher, Motor-01 higher, all by about the same amount.","All behaved the same way: nothing stood out for any of them."],"notes":[]}
        """);
    // The recording was off most of the week.
    static readonly ToolEvidence Off=Tool("review_period","""
        {"window":{"fromUtc":"2026-12-24T07:00:00Z","toUtc":"2026-12-31T07:00:00Z"},"reviewed":["Motor-01","Pump-01"],"nothingUnusual":[],"devices":[
         {"device":"Motor-01","coveragePercent":15,"tooLittleRecorded":true},{"device":"Pump-01","coveragePercent":15,"tooLittleRecorded":true}],
         "nothingRecorded":[{"startedUtc":"2026-12-24T09:00:00Z","endedUtc":"2026-12-30T07:00:00Z","hours":142}],"recordedPercent":15,"notes":[]}
        """);
    static readonly ToolEvidence Idle=Tool("review_period","""
        {"window":{"fromUtc":"2026-08-12T19:00:00Z","toUtc":"2026-08-13T19:00:00Z"},"reviewed":["Pump-01","Pump-02"],"nothingUnusual":["Pump-01"],"devices":[
         {"device":"Pump-01","metrics":[{"metric":"Flow","unit":"L/min","average":61.8,"usual":62}]},
         {"device":"Pump-02","stopped":[{"startedUtc":"2026-08-13T07:15:00Z","endedUtc":"2026-08-13T13:15:00Z","hours":6,"everyWeek":false}],"metrics":[{"metric":"Flow","unit":"L/min","average":60.8,"usual":60.7}]}],"notes":[]}
        """);
    static readonly ToolEvidence Quiet=Tool("review_period","""
        {"window":{"fromUtc":"2026-05-31T19:00:00Z","toUtc":"2026-06-07T19:00:00Z"},"reviewed":["Motor-01","Pump-01","Pump-02","Tank-01","Weather-01"],"nothingUnusual":["Motor-01","Pump-01","Pump-02","Tank-01","Weather-01"],
         "weather":{"device":"Weather-01","metric":"OutdoorTemperature","unit":"°C","average":23.2,"usual":21.2},"notes":["Usual means at the same workload and weather in the rest of the past year."]}
        """);
    // A silent device, a stuck level and warm weather.
    static readonly ToolEvidence Mixed=Tool("review_period","""
        {"window":{"fromUtc":"2026-02-22T19:00:00Z","toUtc":"2026-03-15T19:00:00Z"},"reviewed":["Motor-01","Pump-01","Pump-02","Tank-01","Weather-01"],"nothingUnusual":["Motor-01","Pump-01"],"devices":[
         {"device":"Pump-02","coveragePercent":99.4,"missing":[{"startedUtc":"2026-03-15T12:15:00Z","endedUtc":"2026-03-15T15:15:00Z","hours":3}],"stopped":[{"startedUtc":"2026-03-01T00:15:00Z","endedUtc":"2026-03-01T06:15:00Z","hours":6,"everyWeek":true}]},
         {"device":"Tank-01","unusual":[{"startedUtc":"2026-02-24T10:15:00Z","endedUtc":"2026-02-24T16:15:00Z","hours":6,"readings":[{"metric":"Level","unit":"%","direction":"did not move","averageThen":41,"usualThen":50.9}]}]},
         {"device":"Weather-01","unusual":[{"startedUtc":"2026-03-05T19:00:00Z","endedUtc":"2026-03-06T19:00:00Z","hours":24,"readings":[{"metric":"OutdoorTemperature","unit":"°C","direction":"higher than usual","averageThen":14.1,"usualThen":8}]}]}],
         "weather":{"device":"Weather-01","metric":"OutdoorTemperature","unit":"°C","average":7.5,"usual":7.2},"notes":[]}
        """);
    static readonly ToolEvidence Warm=Tool("review_period",Quiet.Result.ReplaceLineEndings("\n").Replace(",\"Weather-01\"],\n","],\"devices\":[{\"device\":\"Weather-01\",\"unusual\":[{\"startedUtc\":\"2026-06-02T19:00:00Z\",\"endedUtc\":\"2026-06-03T19:00:00Z\",\"hours\":24,\"readings\":[{\"metric\":\"OutdoorTemperature\",\"unit\":\"°C\",\"direction\":\"higher than usual\",\"averageThen\":27.1,\"usualThen\":21.4}]}]}],\n"));
    static readonly ToolEvidence Linked=Tool("correlate_metrics","""
        {"device":"Motor-01","metric":"Load","unit":"%","influenceDevice":"Pump-01","influenceMetric":"Temperature","influenceUnit":"°C","window":{"fromUtc":"2026-08-31T19:00:00Z","toUtc":"2026-09-30T19:00:00Z"},"alignedSamples":2880,"coveragePercent":100,"correlation":0.898,"slope":1.74,
         "betweenDevices":"They only move together because both devices work hard at similar times and share the weather. These readings do not show that one affects the other.","shared":"nothing remains","ownWorkload":["Pump-01 Temperature mainly follows the workload of Pump-01 itself."],"withLoadConstant":null,"note":"Correlation does not prove cause."}
        """);
    static readonly ToolEvidence Inventory=Tool("list_devices","""
        {"devices":[{"id":"Pump-01","metrics":[{"name":"Temperature"}]},{"id":"Pump-02","metrics":[{"name":"Temperature"}]},{"id":"Motor-01","metrics":[{"name":"Temperature"}]},{"id":"Tank-01","metrics":[{"name":"Level"}]},{"id":"Weather-01","metrics":[{"name":"OutdoorTemperature"}]}]}
        """);

    const string Both="How was Pump-01 doing compared to Pump-02 on 13 August 2026?",Week="Did anything unusual happen in the first week of June 2026?",Spring="What happened between 23 February and 15 March 2026?";
    static readonly List<string> Failures=[];
    static string[] Problems(string answer,ToolEvidence evidence,string question)
    {
        var check=new AnswerCheck(question,[evidence,Inventory],Now);
        return [..check.Problems(answer),..check.Unfinished(answer).Select(m=>"missing "+m)];
    }
    static void Shown(ToolEvidence evidence,string question,params string[] answers)
    {
        foreach(var a in answers) if(Problems(a,evidence,question) is {Length:>0} p) Failures.Add($"Correct answer rejected for {string.Join("; ",p)}: {a}");
    }
    static void Hidden(ToolEvidence evidence,string question,params string[] answers)
    {
        foreach(var a in answers) { var why=Problems(a,evidence,question);if(Environment.GetEnvironmentVariable("SHOW_REASONS") is not null) Console.WriteLine($"{a}\n   -> {string.Join("; ",why)}");if(why.Length==0) Failures.Add("Wrong answer accepted: "+a); }
    }

    public static void Run()
    {
        Shown(Pumps,Both,
            "Pump-01 had a problem that day, while Pump-02 ran as usual. Between 3:15 PM and midnight Pump-01 pumped less water than usual, 48.6 L/min instead of 70.7 L/min, and its temperature was about 7 °C higher than usual. A person later found that the outlet valve had been left partly closed after maintenance.",
            "Both pumps ran on 13 August 2026, but Pump-01 stood out. Its flow was lower and its outlet pressure was higher than usual for about 8.5 hours. Pump-02 behaved normally.",
            "Pump-01 was warmer than Pump-02, 56.1 °C compared with 55.1 °C on average. At the same workload the difference was larger: 61.6 °C against 57.1 °C. This happened because the outlet valve was left partly closed after maintenance. Nothing unusual was found for Pump-02.",
            "Pump 1 pumped less than pump 2: 56.5 L/min compared with 66.6 L/min. Pump 1 was further from its usual behaviour.",
            "Pump-01 ran as usual until 3:15 PM. After that its flow was lower than usual. Pump-02 had no problems.",
            "Pump-01's vibration was as usual, but its flow was lower than normal. Pump-02 was fine all day.",
            "Pump-02 worked a little harder than Pump-01, yet Pump-01 was warmer. Its pressure was also higher than usual at the same workload.");
        Hidden(Pumps,Both,
            "Pump-01 pumped less water than usual, 48.6 L/min instead of 70.7 L/min.",
            "Nothing unusual happened to Pump-01 or Pump-02 on 13 August 2026.",
            "Both pumps ran normally on 13 August 2026.",
            "Pump-01's flow was higher than usual. Pump-02 ran as usual.",
            "Pump-01 stood out. Pump-02 was warmer than Pump-01.",
            "Pump-02 had a problem that day. Pump-01's flow was lower than usual.",
            "Pump-01 stood out, with an average of 60.3 °C in the afternoon. Pump-02 ran as usual.",
            "Pump-01's temperature was 67.4 °C, while Pump-02 was at 55.1 °C.",
            "Pump-01 averaged 67.4 °C that day. Pump-02 ran as usual.",
            "Pump-01 averaged 61.6 °C that day and Pump-02 57.1 °C.",
            "Pump-01's flow was 30 L/min lower than usual. Pump-02 ran as usual.",
            "Pump-01 stood out because its bearings are worn. Pump-02 ran as usual.",
            "Pump-01 stood out from 9 AM on. Pump-02 ran as usual.",
            "Pump-01 stood out in the afternoon and Pump-02 ran as usual. No incidents were reported for either pump that day.",
            "Pump-01 stood out and went above its safe limit. Pump-02 ran as usual.");
        Shown(Pumps,Both,"Pump-01 stood out: its flow was lower than usual. For Pump-02 there were no incidents.");
        Hidden(Tool("review_period",Quiet.Result.Replace("\"notes\":[","\"notes\":[\"Incident reports could not be read.\",")),Week,"Nothing unusual happened, and there were no incidents.");
        const string equal="At the same workload, was Pump-01 or Pump-02 warmer on 13 August 2026?";
        Shown(Pumps,equal,"At the same workload Pump-01 was warmer than Pump-02: 61.6 °C compared with 57.1 °C.");
        Hidden(Pumps,equal,"Pump-01 was warmer than Pump-02: 56.1 °C compared with 55.1 °C.");
        Shown(August,"For the same workload, which pump delivered more water in August 2026, Pump-01 or Pump-02?","At the same workload both pumps delivered about the same. Pump-01 had 62.4 L/min and Pump-02 62.9 L/min.",
            "Pump-02 delivered slightly more water at the same workload. At the same load, its average flow was 62.9 L/min, compared with 62.4 L/min for Pump-01.");
        Hidden(August,"For the same workload, which pump delivered more water in August 2026, Pump-01 or Pump-02?","Pump-02 delivered more water at the same workload in August 2026. Pump-01 had 62.4 L/min.","At the same workload Pump-01's flow was higher than Pump-02's flow.");
        const string hot="Did Pump-02 and Motor-01 behave the same way during the heatwave from 10 to 15 July 2026?";
        Shown(Heat,hot,"Yes, Pump-02 and Motor-01 behaved the same way. Pump-02 was 4.1 °C warmer than in the week before, and Motor-01 4.2 °C warmer than in the week before.",
            "Yes. Both got warmer in the heat. Motor-01 averaged 58.3 °C and Pump-02 56.7 °C, so Motor-01 was 1.6 °C warmer than Pump-02.");
        Hidden(Heat,hot,"Pump-02 and Motor-01 did not behave the same.","Pump-02 and Motor-01 reacted differently to the heat.","Yes, both behaved alike. Motor-01 was about 4 °C warmer than Pump-02.");
        // Which days the model has to ask for.
        foreach(var (asked,given,wanted) in new[] {(hot,"2026-07-15T00:00:00Z","2026-07-16T00:00:00Z"),(hot,"2026-07-15","2026-07-16"),(hot,"2026-07-16T00:00:00Z","2026-07-16T00:00:00Z"),(hot,"2026-07-15T12:00:00Z","2026-07-15T12:00:00Z"),
            ("What happened between 23 February and 15 March 2026?","2026-03-15T00:00:00+05:00","2026-03-16T00:00:00+05:00"),("What happened on 31 January and 1 February 2026?","2026-02-01T00:00:00Z","2026-02-01T00:00:00Z"),("Compare Pump-01 on 13 and 14 August 2026.","2026-08-14T00:00:00Z","2026-08-14T00:00:00Z"),("How was it from July 10 to 15, 2026?","2026-07-15T00:00:00Z","2026-07-16T00:00:00Z"),("How was it on August 13 from 10 to 14?","2026-08-14T00:00:00Z","2026-08-14T00:00:00Z"),(Both,"2026-08-14T00:00:00Z","2026-08-14T00:00:00Z"),(Both,"2026-08-13T00:00:00Z","2026-08-13T00:00:00Z")})
            That(ToolAgent.WholeDays(asked,JsonSerializer.SerializeToElement(new {fromUtc="2026-01-01T00:00:00Z",toUtc=given})).GetProperty("toUtc").GetString()==wanted,$"The last day of the question: {asked} {given}");
        Shown(Quiet,Week,"Nothing unusual happened, and there were no incidents.");
        Shown(Quiet,Week,"Nothing unusual happened in the first week of June 2026. All devices behaved as usual for their workload.","No, everything ran normally. The weather was a little warmer than usual, 23.2 °C instead of 21.2 °C.","There were no problems with any device.");
        Hidden(Quiet,Week,"Pump-01 had a problem in that week.","Motor-01 stood out in that week.","Pump-02's temperature was higher than usual.","The weather was cooler than usual.");
        Shown(Mixed,Spring,
            "Two things stood out. The level of Tank-01 did not move for 6 hours on 24 February and stayed at 41%, so its sensor may have been stuck. Pump-02 sent no readings for 3 hours on 15 March. Nothing unusual was found for the motor and Pump-01.",
            "Tank-01's level did not change for 6 hours on 24 February. Pump-02 was stopped for 6 hours on 1 March, as every week, and its readings are missing for 3 hours on 15 March. Everything else was normal.");
        Shown(Warm,Week,"Nothing unusual happened to the equipment. The weather was warmer than usual on 3 June.");
        Hidden(Mixed,Spring,"Pump-02 sent no readings for 3 hours on 15 March. Everything else was normal.","Nothing unusual happened.","Tank-01's level did not change for 6 hours on 24 February.","Tank-01 behaved normally. Pump-02 sent no readings for 3 hours.");
        Hidden(Mixed,"How was the weather in early March 2026?","Tank-01's level did not move. Pump-02 sent no readings for 3 hours.".Replace("Tank-01's","The"));
        Shown(Linked,"Does Pump-01 get warmer when Motor-01 works harder?","Yes, they often go up together, but probably only because both are busy at the same times. Pump-01 mainly gets warm from its own work, and nothing suggests that Motor-01 heats it.",
            "Motor-01's load and Pump-01's temperature moved together in September 2026. Both devices were working hard at similar times and were affected by the same weather. In short, the two readings rise together, but one does not cause the other.");
        Hidden(Linked,"Does Pump-01 get warmer when Motor-01 works harder?","Yes, Pump-01 gets warmer.","Pump-01 gets warmer because Motor-01 works harder.","Motor-01 probably heats Pump-01 when it works harder.","When Motor-01 works harder, this may lead to a warmer Pump-01.");
        // What the independent review of 31 December got past these checks.
        Hidden(Pumps,Both,"Pump-01 stood out. Pump-01 was about 7 °C warmer than Pump-02.","Pump-01 stood out. Pump-01 pumped about 22 L/min less than Pump-02.","Pump-01 stood out. Pump-01 averaged 56.1 °C, about 2.5 °C warmer than Pump-02's 55.1 °C.",
            "Pump-01 stood out. Pump-02 ran hotter than usual that day.","Pump-01 stood out. Both pumps were warmer than usual, and both had less flow than usual.",
            "Pump-01 stood out. A person found that the outlet valve of Pump-02 was left partly closed after maintenance.","Pump-01 stood out and Pump-02 did not, because the pump bearing failed after maintenance and the valve was closed.",
            "Pump-02 was further from its usual behaviour than Pump-01.","Pump-01 did better than Pump-02.","Pump-01 behaved more normally than Pump-02.");
        Shown(Pumps,Both,"Pump-01 had a problem in the afternoon. It pumped less water than usual, while Pump-02 ran normally.","Pump-01 stood out in the afternoon. Its pressure was higher than usual, but Pump-02 was fine.",
            "Pump-02 behaved more normally than Pump-01.","Pump-01 stood out: it was 7.1 °C warmer than usual in the afternoon. Pump-02 ran as usual.","Pump-01 did worse than Pump-02. In the afternoon, less water than usual came out of Pump-01.",
            "Pump-02 ran as usual, only slightly warmer than usual. Pump-01 stood out.");
        Hidden(August,Both,"Pump-01's flow was lower than usual and Pump-02's flow was higher than usual.");
        Hidden(Off,Week,"All devices ran normally the whole week.","Everything was fine all week.","Nothing unusual happened to Motor-01 and Pump-01.","Pump-01 ran as usual.");
        Shown(Off,Week,"Only 15% of the week was recorded, so I cannot say much. In the readings that exist, nothing unusual happened.","I cannot tell, because most of the week was not recorded.");
        const string march="What happened to Pump-02 in the middle of March 2026?";
        Hidden(Mixed,march,"Nothing unusual happened to Pump-02 in the middle of March 2026. Tank-01 stood out.","Pump-02 ran normally the whole time. Tank-01 stood out.","Pump-02 sent no readings for 3 hours, but it kept running normally. Tank-01 stood out.");
        var silent=Tool("review_period",Mixed.Result.Replace("\"stopped\":[{\"startedUtc\":\"2026-03-01T00:15:00Z\",\"endedUtc\":\"2026-03-01T06:15:00Z\",\"hours\":6,\"everyWeek\":true}]","\"stopped\":[]"));
        That(silent.Result!=Mixed.Result,"A device without stops");
        Hidden(silent,march,"Pump-02 was stopped for 3 hours on 15 March. Tank-01 stood out.");
        Shown(silent,march,"Pump-02 stopped sending readings for 3 hours on 15 March, so its condition then is unknown. The level of Tank-01 did not move for 6 hours on 24 February.");
        Hidden(Idle,Both,"Both pumps ran as usual yesterday.","Nothing unusual happened to Pump-02 or Pump-01.","Pump-01 ran as usual.");
        Shown(Idle,Both,"Pump-02 was stopped for 6 hours, which is not a usual time for it. Pump-01 ran as usual.");
        Hidden(Heat,hot,"Nothing unusual happened to Pump-02 or Motor-01.");
        Shown(Heat,hot,"Yes, both got warmer by about the same amount. This was probably because of the heat.","Yes, both were warmer than usual because of the heat, probably. Nothing unusual happened to either of them.");
        Hidden(Linked,"Does Pump-01 get warmer when Motor-01 works harder?","Every time Motor-01 works harder, Pump-01 heats up as a result.","The heat of Motor-01 reaches Pump-01.","Motor-01 working harder warms Pump-01.");
        Shown(Linked,"Does Pump-01 get warmer when Motor-01 works harder?","Pump-01 gets warm from its own work, not because of Motor-01.","They go up together only because both devices work hard at similar times. Motor-01 does not warm Pump-01.");
        // Its second look.
        Hidden(Pumps,Both,"Pump-01 and Pump-02 ran normally on 13 August 2026.","Pump-01 and Pump-02 were fine.","Pump-01 and Pump-02 both ran as usual that day.","Pump-01 was not running well because its bearings are worn. Pump-02 was fine.","Pump-01 did not pump enough because the strainer was full of debris. Pump-02 was fine.",
            "Pump-02 ran as usual. Pump-01 was 7 °C warmer.","Pump-02 ran as usual. Compared with it, Pump-01 was 7.1 °C warmer.","Pump-01 stood out. The difference between the two pumps was 7 °C, and that is not usual.");
        Shown(Pumps,Both,"Pump-01 did not run as usual in the afternoon. It was 7.1 °C warmer than usual then. Pump-02 was fine.","Pump-01 stood out, and Pump-02 ran normally.","Pump-01 stood out and Pump-02 ran normally.");
        Shown(Off,Week,"Pump-01 was fine. But only 15% of the week was recorded.","The readings are missing for 142 hours, because the recording was off.");
        Hidden(Mixed,march,"Pump-02 stopped for 3 hours on 15 March. Tank-01 stood out.");
        Shown(Mixed,march,"Pump-02 stopped for 6 hours on 1 March, as every Sunday. Its readings are missing for 3 hours on 15 March. The level of Tank-01 did not move for 6 hours on 24 February.");
        Hidden(Heat,hot,"Yes, both Pump-02 and Motor-01 were cooler than the week before.","Yes, Pump-02 and Motor-01 did the same. Pump-02 was cooler than the week before.");
        Shown(Heat,hot,"Yes, Pump-02 and Motor-01 were both warmer than the week before.");
        Shown(Linked,"Does Pump-01 get warmer when Motor-01 works harder?","Pump-01 and Motor-01 often rise together, because both are busy during the same working hours.");
        That(Failures.Count==0,string.Join('\n',Failures));

        That(new AnswerCheck(Both,[Pumps,Inventory],Now) is var crowd && crowd.Crowded("56.1 °C, 53.6 °C, 4.27 bar, 3.94 bar, 56.5 L/min, 64.6 L/min and 54.7%") && !crowd.Crowded("On 13 August 2026 Pump-01 pumped 56.5 L/min for 8.5 hours, and Pump-02 66.6 L/min."),"Too many figures");
        // An earlier review does not force its findings into the answer to another question.
        That(new AnswerCheck("How warm is Motor-01?",[Pumps,Inventory],Now,1).Unfinished("Motor-01 is warm.").Length==0,"Only the current question needs a complete answer");
        // Without an answer from the model the application says the same in plain words.
        var plain=ToolAnswer.Plain([Pumps],Now);
        foreach(var part in new[] {"Pump-01 stood out between 3:15 PM and 11:45 PM on 13 August 2026: the temperature was higher than usual, 67.4 °C instead of 60.3 °C","I found nothing unusual for Pump-02 on 13 August 2026.","- Average flow: 56.5 L/min for Pump-01 and 66.6 L/min for Pump-02. At the same workload: 55.3 L/min and 68.4 L/min","A person wrote about Pump-01 at that time: There was a restriction"})
            That(TimeZoneInfo.Local.BaseUtcOffset!=TimeSpan.FromHours(5) || plain.Contains(part),$"Missing \"{part}\" in: {plain}");
        That(ToolAnswer.Plain([Mixed],Now) is var mixed && mixed.Contains("the level did not move and stayed at 41%. A value that does not move can mean a stuck sensor.") && mixed.Contains("There are no readings of Pump-02"),mixed);
        That(ToolAnswer.Plain([Idle],Now) is var idle && idle.Contains("Pump-02 was stopped ") && idle.Contains("not a usual time"),idle);
        That(ToolAnswer.Plain([Off],Now) is var off && off.Contains("Only 15% of it was recorded.") && off.Contains("exist for only 15% of that time") && !off.Contains("nothing unusual"),off);
        That(ToolAnswer.Plain([Quiet],Now).Contains("nothing unusual for Motor-01, Pump-01, Pump-02, Tank-01 and Weather-01"),"Quiet period");
        That(ToolAnswer.Plain([Linked],Now).Contains("often go up and down together. They only move together because both devices work hard at similar times"),ToolAnswer.Plain([Linked],Now));
        That(ToolAnswer.How([Pumps]).Contains("- Pump-01, flow: average 56.5 L/min, usual 64.6 L/min, 55.3 L/min when both worked equally hard"),ToolAnswer.How([Pumps]));
        // The model gets words instead of a correlation, unless the user asked for it, and local times.
        That(ToolAnswer.ForModel(Linked.Result,null) is var words && !words.Contains("0.898") && words.Contains("do not show that one affects") && ToolAnswer.ForModel(Linked.Result,null,true).Contains("0.898"),"Words for a link between devices");
        That(!ToolAnswer.ForModel(Pumps.Result,null).Contains("T10:15:00Z") || TimeZoneInfo.Local.BaseUtcOffset==TimeSpan.Zero,"Local times");
        Console.WriteLine("PASS reviews: what stood out, both devices named, directions, quiet periods, confirmed causes and links between devices.");
    }
}
