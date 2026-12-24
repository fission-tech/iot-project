namespace Diagnostics.Lab;

// Serves the PDFs that search_documents cites, for example /documents/EQ-PUMP.pdf#page=5.
static class EquipmentDocuments
{
    public static void Map(WebApplication app)
    {
        var folder=Path.Combine(AppContext.BaseDirectory,"Documents");
        app.MapGet("/documents/{name}",(string name)=>
            Directory.Exists(folder) && Directory.GetFiles(folder,"*.pdf").FirstOrDefault(f=>Path.GetFileName(f)==name) is { } file
                ? Results.File(file,"application/pdf") : Results.NotFound());
    }
}
