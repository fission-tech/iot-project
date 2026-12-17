using System.Text.RegularExpressions;

namespace Diagnostics.Lab;

record Passage(string Document, string Section, string Text);
sealed class ManualIndex
{
    readonly List<Passage> passages = [];
    readonly Dictionary<string,int> frequency = [];
    static readonly HashSet<string> Stop = new("the is a an for at in it of this to with what why how and on are was can you show about me did my that from".Split(' '));
    static HashSet<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]+")
        .Select(m=>m.Value).Where(w=>w.Length > 1 && !Stop.Contains(w)).ToHashSet();

    public ManualIndex(string dir)
    {
        foreach (var path in Directory.GetFiles(dir,"*.md").Order())
        {
            var id = Path.GetFileNameWithoutExtension(path);
            var sections = Regex.Split(File.ReadAllText(path).ReplaceLineEndings("\n"), @"(?m)^## ");
            foreach (var section in sections)
            {
                var parts = section.Trim().Split('\n',2);
                if (parts.Length < 2) continue;
                var body = parts[1].Trim();
                // Keep long architecture sections bounded alongside the shorter manual procedures.
                foreach (var paragraph in body.Split("\n\n",StringSplitOptions.RemoveEmptyEntries))
                {
                    var excerpt = paragraph[..Math.Min(1600,paragraph.Length)];
                    passages.Add(new(id,parts[0].TrimStart('#',' ').Trim(),excerpt));
                    foreach (var word in Words(excerpt)) frequency[word] = frequency.GetValueOrDefault(word)+1;
                }
            }
        }
    }

    public Passage[] Search(string query)
    {
        var words = Words(query);
        double Score(Passage p) => Words(p.Document+" "+p.Section+" "+p.Text).Intersect(words)
            .Sum(w=>Math.Log(1.0+passages.Count/(1.0+frequency.GetValueOrDefault(w))))
            + (query.Contains(p.Document,StringComparison.OrdinalIgnoreCase) ? 6 : 0);
        return passages.Select(p=>(Passage:p,Rank:Score(p))).Where(x=>x.Rank>0)
            .OrderByDescending(x=>x.Rank).Take(4).Select(x=>x.Passage).ToArray();
    }
}
