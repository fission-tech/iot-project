using Diagnostics.Lab;

// Offline checks. No Docker, database or real model.
if(args is ["--scorecard",..var starts]) { Scorecard.Run(starts); return; }
if(args is ["--documents"]) { await DocumentChecks.Database(); return; }
var directory=Directory.CreateTempSubdirectory("diagnostics-checks-").FullName;
try
{
    AnswerChecks.Run();
    await AnswerChecks.RateLimit();
    AnalysisChecks.Run(directory);
    YearChecks.Run();
    DocumentChecks.Run();
    await IncidentChecks.Run(directory);
    await SensingChecks.Run(directory);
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
