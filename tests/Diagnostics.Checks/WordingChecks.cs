using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using static Expect;

// The user decided that nothing they see calls the equipment or its readings simulated. Developer documentation still does.
static class WordingChecks
{
    static readonly Regex Label=new(@"simulat|fictional|made-up|practice data|synthetic|demonstration|generated (?:history|readings|data|year)|not live",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    // Names in code that no user sees.
    static readonly Regex Internal=new(@"simulation_private\S*|simulation\.(?:js|css)|/api/simulation|\bSimulation\.\w+|class Simulation\b|simulated_history|\]\([^)]*\)",RegexOptions.CultureInvariant);

    public static void Run(string repository)
    {
        var found=new List<string>();
        void Read(string folder,string pattern,bool code)
        {
            foreach(var file in Directory.GetFiles(Path.Combine(repository,folder),pattern).Where(f=>Path.GetFileName(f)!="Simulation.cs"))
                foreach(var (line,i) in File.ReadLines(file).Select((l,i)=>(l,i)))
                    if(!code && Regex.IsMatch(line,@"\$\d") || Label.IsMatch(Internal.Replace(code ? Regex.Replace(line,@"(?:^|\s)//.*$","") : line,""))) found.Add($"{Path.GetFileName(file)}:{i+1}: {line.Trim()}");
        }
        foreach(var folder in new[] {"src/Diagnostics.Lab","src/IoT.McpServer","src/IoT.Data","src/IoT.Documents"}) Read(folder,"*.cs",true);
        foreach(var (folder,pattern) in new[] {("src/Diagnostics.Lab/wwwroot","*.html"),("src/Diagnostics.Lab/wwwroot","*.js"),("src/Diagnostics.Lab/LiveGuides","*.md"),("src/Diagnostics.Lab/Manuals","*.md"),("docs/equipment/source","*.md"),(".","README.md"),("docs","broker-history.md"),("deploy/dotnet/simulator/wwwroot","*.html"),("deploy/dotnet/simulator/wwwroot","*.js")})
            Read(folder,pattern,pattern=="*.js");
        That(found.Count==0,"Users would read that this is not real:\n"+string.Join('\n',found));
        foreach(var pdf in Directory.GetFiles(Path.Combine(repository,"docs/equipment"),"*.pdf"))
        {
            using var document=PdfDocument.Open(pdf);
            That(!Label.IsMatch(document.Information.Subject+string.Concat(document.GetPages().Select(p=>p.Text))),Path.GetFileName(pdf)+" calls its equipment simulated. Regenerate the PDFs.");
        }
        Console.WriteLine("Wording passed: pages, answers, prompts, guides and manuals do not call the equipment or its readings simulated.");
    }
}
