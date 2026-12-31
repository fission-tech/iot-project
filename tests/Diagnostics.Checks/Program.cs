using Diagnostics.Lab;

// Offline checks. No Docker, database or real model.
if(args is ["--scorecard",..var starts]) { Scorecard.Run(starts); return; }
if(args is ["--documents"]) { await DocumentChecks.Database(); return; }
if(args is ["--history"]) { await HistoryChecks.Run(); return; }
if(args is ["--periods"]) { PeriodChecks.Print(); return; }
var directory=Directory.CreateTempSubdirectory("diagnostics-checks-").FullName;
try
{
    // "--part answers|year|live" runs a third of the checks, so that they can run at the same time.
    var part=args is ["--part",var name] ? name : null;
    if(part is null or "answers")
    {
        AnswerChecks.Run();
        ReviewChecks.Run();
        await AnswerChecks.RateLimit();
        AnalysisChecks.Run(directory);
        DocumentChecks.Run();
        WordingChecks.Run(DocumentChecks.Repository);
    }
    if(part is null or "year")
    {
        YearChecks.Run();
        PeriodChecks.Run();
    }
    if(part is null or "live")
    {
        await IncidentChecks.Run(directory);
        await SensingChecks.Run(directory);
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(directory,true);
}

static class Expect
{
    public static void That(bool value,string message) { if(!value) throw new Exception(message); }
}
