using IoT.Documents;

var folder=args.Length>1 ? args[1] : "docs/equipment";
switch(args.FirstOrDefault())
{
    case "generate":
        // The PDFs use Arial, so generate them on Windows. Reading them needs no fonts.
        PdfSharp.Fonts.GlobalFontSettings.UseWindowsFontsUnderWindows=true;
        foreach(var source in Directory.GetFiles(Path.Combine(folder,"source"),"*.md").Order())
        {
            var path=Path.Combine(folder,Path.GetFileNameWithoutExtension(source)+".pdf");
            ManualPdf.Write(Manual.Read(source),path);
            Console.WriteLine($"{path} ({new FileInfo(path).Length/1024} KB)");
        }
        return 0;
    case "read":
        foreach(var p in ManualReader.ReadAll(folder))
            Console.WriteLine($"[{p.Document} revision {p.Revision}, {p.Section}, page {p.Page}]\n{p.Text}\n");
        return 0;
    case "import":
        var passages=ManualReader.ReadAll(folder);
        await DocumentStore.Import(Environment.GetEnvironmentVariable("IOT_DOCUMENTS_DATABASE") ??
            throw new InvalidOperationException("Use scripts/Import-EquipmentDocuments.ps1, or set IOT_DOCUMENTS_DATABASE."),passages);
        Console.WriteLine($"Imported {passages.Length} passages from {passages.DistinctBy(p=>p.Document).Count()} documents. Repeating replaces them.");
        return 0;
    default:
        Console.Error.WriteLine("Usage: generate|read|import [docs/equipment]");
        return 1;
}
