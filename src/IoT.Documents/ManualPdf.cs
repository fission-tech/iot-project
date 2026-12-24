using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;

namespace IoT.Documents;

static class ManualPdf
{
    public static void Write(Manual manual,string path)
    {
        var document=new Document();
        document.Info.Title=manual.Title;
        document.Info.Subject=$"{manual.Id} revision {manual.Revision}. Fictional equipment for simulation.";
        var normal=document.Styles[StyleNames.Normal]!;
        normal.Font.Name="Arial";
        normal.Font.Size=10;
        normal.ParagraphFormat.SpaceAfter=6;
        normal.ParagraphFormat.KeepTogether=true;
        foreach(var (name,size,before) in new[]{(StyleNames.Heading1,16,18),(StyleNames.Heading2,12,10)})
        {
            var style=document.Styles[name]!;
            style.Font.Size=size;
            style.Font.Bold=true;
            style.Font.Color=Navy;
            style.ParagraphFormat.SpaceBefore=before;
            style.ParagraphFormat.SpaceAfter=5;
            style.ParagraphFormat.KeepWithNext=true;
        }
        var section=document.AddSection();
        section.PageSetup=document.DefaultPageSetup.Clone();
        section.PageSetup.PageFormat=PageFormat.A4;
        section.PageSetup.TopMargin=section.PageSetup.BottomMargin="2.5cm";
        section.PageSetup.LeftMargin=section.PageSetup.RightMargin="2.2cm";
        var header=section.Headers.Primary.AddParagraph(manual.Title);
        header.Format.Font.Size=8;
        var footer=section.Footers.Primary.AddParagraph($"{manual.Id} · Revision {manual.Revision} · Fictional equipment for simulation · Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();
        footer.Format.Font.Size=8;
        Cover(section,manual);
        for(int i=0;i<manual.Blocks.Length;i++)
        {
            Add(section,manual.Blocks[i]);
            // Keep an introduction with its table, and a list on one page.
            if(manual.Blocks[i].Kind is BlockKind.Text or BlockKind.Bullet or BlockKind.Step && i+1<manual.Blocks.Length &&
                manual.Blocks[i+1].Kind is BlockKind.Bullet or BlockKind.Step or BlockKind.Table)
                section.LastParagraph!.Format.KeepWithNext=true;
        }
        var renderer=new PdfDocumentRenderer { Document=document };
        renderer.RenderDocument();
        renderer.Save(path);
    }

    static readonly Color Navy=new(31,56,100),Shade=new(226,232,242);

    static void Cover(Section section,Manual manual)
    {
        var title=section.AddParagraph(manual.Title);
        title.Format.Font.Size=24;
        title.Format.Font.Bold=true;
        title.Format.Font.Color=Navy;
        title.Format.SpaceBefore=40;
        title.Format.SpaceAfter=20;
        Table(section,[["Document control",""],["Document",manual.Id],["Revision",manual.Revision],["Date",manual.Date],["Applies to",manual.Applies]]);
        Note(section,"Fictional document. The equipment, manufacturer data, limits and part numbers are invented for a software simulation. Do not use them for real equipment.");
        var heading=section.AddParagraph("Contents");
        heading.Format.Font.Size=14;
        heading.Format.Font.Bold=true;
        heading.Format.SpaceBefore=14;
        heading.Format.SpaceAfter=6;
        foreach(var block in manual.Blocks.Where(b=>b.Kind is BlockKind.Heading))
        {
            var line=section.AddParagraph();
            line.Format.SpaceAfter=3;
            line.Format.TabStops.AddTabStop("16.6cm",TabAlignment.Right,TabLeader.Dots);
            var link=line.AddHyperlink(block.Text);
            link.AddText(block.Text);
            link.AddTab();
            link.AddPageRefField(block.Text);
        }
        section.AddPageBreak();
    }

    static void Add(Section section,Block block)
    {
        switch(block.Kind)
        {
            case BlockKind.Heading: section.AddParagraph(block.Text,StyleNames.Heading1).AddBookmark(block.Text); break;
            case BlockKind.Subheading: section.AddParagraph(block.Text,StyleNames.Heading2); break;
            case BlockKind.Text: section.AddParagraph(block.Text); break;
            case BlockKind.Bullet: Item(section,"•",block.Text); break;
            case BlockKind.Step: var parts=block.Text.Split(' ',2); Item(section,parts[0],parts[1]); break;
            case BlockKind.Note: Note(section,block.Text); break;
            case BlockKind.Table: Table(section,block.Rows!); break;
        }
    }

    static void Item(Section section,string marker,string text)
    {
        var item=section.AddParagraph();
        item.Format.LeftIndent="0.8cm";
        item.Format.FirstLineIndent="-0.6cm";
        item.Format.SpaceAfter=4;
        item.Format.TabStops.AddTabStop("0.8cm");
        item.AddText(marker);
        item.AddTab();
        item.AddText(text);
    }

    static void Note(Section section,string text)
    {
        var note=section.AddParagraph(text);
        note.Format.Font.Italic=true;
        note.Format.LeftIndent="0.4cm";
        note.Format.Borders.Left.Width=3;
        note.Format.Borders.Left.Color=Navy;
        note.Format.Borders.DistanceFromLeft=6;
    }

    static void Table(Section section,string[][] rows)
    {
        var table=section.AddTable();
        table.Borders.Width=0.5;
        table.Borders.Color=Colors.Gray;
        table.Format.Font.Size=9;
        table.Format.SpaceAfter=0;
        table.TopPadding=table.BottomPadding=2.5;
        // Share 16.6 cm by the longest text in each column, so short columns stay narrow.
        var weights=Enumerable.Range(0,rows[0].Length).Select(c=>Math.Clamp(rows.Max(r=>r[c].Length),10,45)).ToArray();
        foreach(var weight in weights) table.AddColumn(Unit.FromCentimeter(16.6*weight/weights.Sum()));
        foreach(var cells in rows)
        {
            var row=table.AddRow();
            row.HeadingFormat=cells==rows[0];
            if(row.HeadingFormat) { row.Shading.Color=Shade; row.Format.Font.Bold=true; }
            for(int c=0;c<cells.Length;c++) row.Cells[c].AddParagraph(cells[c]);
        }
        // Keep a short table on one page.
        if(rows.Length<=10) table.Rows[0].KeepWith=rows.Length-1;
        section.AddParagraph().Format.Font.Size=4;
    }
}
