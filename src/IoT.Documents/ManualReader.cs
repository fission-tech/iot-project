using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace IoT.Documents;

public record Passage(string Document,string Title,string Revision,string[] Devices,string Chapter,string Section,int Page,string Text);

// Reads the PDFs themselves: headings by font size, tables by their ruled lines, everything with its page number.
public static class ManualReader
{
    // Keeps a default search result of three passages under about 3,000 characters.
    const int MaxText=800;
    const double HeadingSize=12,ChapterSize=15,TitleSize=20,HeaderTop=60,FooterBottom=60;
    record Block(double Top,string Text,string Kind,string[]? Row=null);

    public static Passage[] ReadAll(string folder)
    {
        var passages=Directory.GetFiles(folder,"*.pdf").Order().SelectMany(Read).ToArray();
        return passages.Length>0 ? passages : throw new InvalidDataException($"No PDF documents in {Path.GetFullPath(folder)}.");
    }

    public static Passage[] Read(string path)
    {
        using var pdf=PdfDocument.Open(path);
        var cover=Blocks(pdf.GetPage(1)).ToArray();
        var title=string.Join(" ",cover.Where(b=>b.Kind=="title").Select(b=>b.Text));
        string Control(string name)=>cover.FirstOrDefault(b=>b.Row?[0]==name)?.Row![1] ??
            throw new InvalidDataException($"{Path.GetFileName(path)} has no \"{name}\" on its first page.");
        var (id,revision,applies)=(Control("Document"),Control("Revision"),Control("Applies to"));
        var devices=applies.Split(", ");
        var passages=new List<Passage>();
        string chapter="",section="",text="",header="";
        int page=0;
        void Flush()
        {
            if(text!="" && text!=header) passages.Add(new(id,title,revision,devices,chapter,section,page,text));
            text="";
        }
        foreach(var next in pdf.GetPages().Skip(1))
        {
            Flush();
            page=next.Number;
            Block? previous=null;
            foreach(var block in Blocks(next))
            {
                if(block.Kind is "chapter" or "heading") { Flush(); section=block.Text; if(block.Kind=="chapter") chapter=section; }
                else
                {
                    var firstRow=block.Kind=="row" && previous?.Kind!="row";
                    if(firstRow) header=block.Text;
                    if(text.Length+block.Text.Length>=MaxText)
                    {
                        Flush();
                        if(block.Kind=="row" && !firstRow) text=header;
                    }
                    text+=(text=="" ? "" : "\n")+block.Text;
                }
                previous=block;
            }
        }
        Flush();
        return passages.ToArray();
    }

    static IEnumerable<Block> Blocks(Page page)
    {
        var words=page.GetWords(NearestNeighbourWordExtractor.Instance).Where(w=>w.BoundingBox.Bottom>FooterBottom && w.BoundingBox.Top<page.Height-HeaderTop).ToList();
        var blocks=new List<Block>();
        foreach(var row in Rows(page))
        {
            var cells=row.Cells.Select(cell=>
            {
                var inside=words.Where(w=>Center(w) is var (x,y) && x>cell.Left && x<cell.Right && y>row.Bottom && y<row.Top).ToArray();
                words.RemoveAll(inside.Contains);
                return Join(Lines(inside).Select(l=>l.Text));
            }).ToArray();
            blocks.Add(new(row.Top,string.Join(" | ",cells),"row",cells));
        }
        Line? last=null;
        foreach(var line in Lines(words))
        {
            var kind=line.Size>=TitleSize ? "title" : line.Size>=ChapterSize ? "chapter" : line.Size>=HeadingSize ? "heading" : "text";
            var item=Regex.IsMatch(line.Text,@"^(•|\d+\.) ");
            // Lines of one paragraph sit close together. A larger gap, a list marker or a table starts a new one.
            if(last is not null && kind=="text" && blocks[^1].Kind=="text" && !item && last.Base-line.Base<line.Size*1.35)
                blocks[^1]=blocks[^1] with {Text=Join([blocks[^1].Text,line.Text])};
            else blocks.Add(new(line.Base+line.Size,line.Text,kind));
            last=line;
        }
        return blocks.OrderByDescending(b=>b.Top);
    }

    record Line(double Base,double Size,string Text);
    static IEnumerable<Line> Lines(IEnumerable<Word> words)
    {
        var lines=new List<List<Word>>();
        foreach(var word in words.OrderByDescending(w=>w.Letters[0].StartBaseLine.Y))
        {
            if(lines.Count>0 && Math.Abs(lines[^1][0].Letters[0].StartBaseLine.Y-word.Letters[0].StartBaseLine.Y)<2) lines[^1].Add(word);
            else lines.Add([word]);
        }
        return lines.Select(l=>new Line(l[0].Letters[0].StartBaseLine.Y,l.Max(w=>w.Letters[0].PointSize),
            string.Join(" ",l.OrderBy(w=>w.BoundingBox.Left).Select(w=>w.Text))));
    }

    // The PDFs never hyphenate words, so a line ending in a hyphen is an identifier such as MP-01.
    static string Join(IEnumerable<string> lines)=>string.Join(" ",lines).Replace("- ","-");
    static (double X,double Y) Center(Word word)=>((word.BoundingBox.Left+word.BoundingBox.Right)/2,(word.BoundingBox.Bottom+word.BoundingBox.Top)/2);

    record Row(double Top,double Bottom,(double Left,double Right)[] Cells);
    static IEnumerable<Row> Rows(Page page)
    {
        var rules=page.Paths.Select(p=>p.GetBoundingRectangle()).OfType<UglyToad.PdfPig.Core.PdfRectangle>().ToArray();
        // Thin upright strokes are column rules. Each row has one per column edge between its top and bottom.
        return rules.Where(r=>r.Width<1.5 && r.Height>8).GroupBy(r=>(Math.Round(r.Top),Math.Round(r.Bottom)))
            .Select(g=>(g.Max(r=>r.Top),g.Min(r=>r.Bottom),X:g.Select(r=>r.Left).Order().Aggregate(new List<double>(),(x,next)=> {
                if(x.Count==0 || next-x[^1]>2) x.Add(next);
                return x;
            })))
            .Where(r=>r.X.Count>1)
            .Select(r=>new Row(r.Item1,r.Item2,r.X.Zip(r.X.Skip(1)).ToArray()));
    }
}
