using Npgsql;

namespace IoT.Documents;

public static class DocumentStore
{
    // Replaces the whole set in one transaction, so repeating it is safe and removed documents disappear.
    public static async Task Import(string database,Passage[] passages)
    {
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync();
        await using var tx=await db.BeginTransactionAsync();
        await using(var schema=new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS document_sections(
                document text NOT NULL, ordinal int NOT NULL, title text NOT NULL, revision text NOT NULL,
                devices text[] NOT NULL, chapter text NOT NULL, section text NOT NULL, page int NOT NULL, text text NOT NULL,
                search tsvector GENERATED ALWAYS AS (to_tsvector('english',title||' '||chapter||' '||section||' '||text)) STORED,
                PRIMARY KEY(document,ordinal));
            DO $$ BEGIN
                IF EXISTS (SELECT FROM pg_roles WHERE rolname='grafana_reader') THEN
                    GRANT SELECT ON document_sections TO grafana_reader;
                END IF;
            END $$;
            DELETE FROM document_sections;
            """,db,tx)) await schema.ExecuteNonQueryAsync();
        for(int i=0;i<passages.Length;i++)
        {
            var p=passages[i];
            await using var insert=new NpgsqlCommand("INSERT INTO document_sections VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9)",db,tx);
            foreach(var value in new object[]{p.Document,i+1,p.Title,p.Revision,p.Devices,p.Chapter,p.Section,p.Page,p.Text}) insert.Parameters.AddWithValue(value);
            await insert.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }
}
