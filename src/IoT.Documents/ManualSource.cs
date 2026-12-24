namespace IoT.Documents;

// The Markdown subset used by docs/equipment/source: front matter, two heading levels, paragraphs, lists, notes and tables.
public enum BlockKind { Heading, Subheading, Text, Bullet, Step, Note, Table }
public record Block(BlockKind Kind,string Text,string[][]? Rows=null);
public record Manual(string Id,string Title,string Revision,string Date,string Applies,Block[] Blocks)
{
    public static Manual Read(string path)
    {
        var lines=File.ReadAllLines(path);
        var end=Array.IndexOf(lines,"---",1);
        var fields=lines[1..end].Select(l=>l.Split(": ",2)).ToDictionary(p=>p[0],p=>p[1].Trim());
        var blocks=new List<Block>();
        var body=lines[(end+1)..];
        for(int i=0;i<body.Length;i++)
        {
            var line=body[i].Trim();
            if(line=="") continue;
            if(line.StartsWith('|'))
            {
                var rows=new List<string[]>();
                for(;i<body.Length && body[i].StartsWith('|');i++)
                    if(!body[i].StartsWith("| ---")) rows.Add(body[i].Trim().Trim('|').Split('|').Select(c=>c.Trim()).ToArray());
                blocks.Add(new(BlockKind.Table,"",rows.ToArray()));
            }
            else if(line.StartsWith("### ")) blocks.Add(new(BlockKind.Subheading,line[4..]));
            else if(line.StartsWith("## ")) blocks.Add(new(BlockKind.Heading,line[3..]));
            else if(line.StartsWith("- ")) blocks.Add(new(BlockKind.Bullet,line[2..]));
            else if(line.StartsWith("> ")) blocks.Add(new(BlockKind.Note,line[2..]));
            else blocks.Add(new(char.IsDigit(line[0]) && line.Split(' ')[0].EndsWith('.') ? BlockKind.Step : BlockKind.Text,line));
        }
        return new(Path.GetFileNameWithoutExtension(path),fields["title"],fields["revision"],fields["date"],fields["applies"],blocks.ToArray());
    }
}
