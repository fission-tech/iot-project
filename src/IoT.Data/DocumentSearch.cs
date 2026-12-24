using Npgsql;

namespace IoT.Data;

// Read-only search over the imported equipment documents.
public sealed class DocumentSearch(string database)
{
    public record Result(string Document,string Title,string Revision,string Section,int Page,string Text);

    // The share of a phrasing's words, weighted by rarity, that a passage must contain. Below this there is no answer.
    const double MinimumMatch=0.6;

    const string NotLoaded="No equipment documents are loaded. Run scripts/Import-EquipmentDocuments.ps1 first.";

    public async Task<Result[]> Search(string[] queries,string? device,int limit,CancellationToken ct)
    {
        queries=queries.Select(q=>q.Replace('\0',' ').Trim()).Where(q=>q!="").ToArray();
        if(queries.Length is <1 or >4 || queries.Any(q=>q.Length>200)) throw new ArgumentException("Give 1–4 phrasings of up to 200 characters.");
        if(limit is <1 or >5) throw new ArgumentException("Limit must be 1–5.");
        await using var db=new NpgsqlConnection(database);
        await db.OpenAsync(ct);
        var filter=string.IsNullOrWhiteSpace(device) ? null : device.Trim();
        await using var cmd=new NpgsqlCommand("""
            WITH sections AS (SELECT *,tsvector_to_array(search) words,tsvector_to_array(to_tsvector('english',section)) heading FROM document_sections),
            terms AS (SELECT DISTINCT n,word FROM unnest($1) WITH ORDINALITY p(phrasing,n),unnest(tsvector_to_array(to_tsvector('english',
                regexp_replace(phrasing,'\mhow (much|many|often|long)\M','','gi')))) word),
            weights AS MATERIALIZED (SELECT n,word,ln((1+(SELECT count(*) FROM sections))::float8/greatest(1,(SELECT count(*) FROM sections WHERE word=ANY(words)))) weight FROM terms),
            matches AS (
                SELECT document,ordinal,n,sum(weight) FILTER (WHERE word=ANY(words))/sum(weight) matched,
                    coalesce(sum(weight) FILTER (WHERE word=ANY(heading)),0)/sum(weight) in_heading
                FROM sections CROSS JOIN weights
                WHERE $2::text IS NULL OR 'All site equipment'=ANY(devices) OR lower($2)=ANY(SELECT lower(d) FROM unnest(devices) d)
                GROUP BY document,ordinal,n)
            SELECT document,title,revision,section,page,text FROM document_sections
            JOIN (SELECT document,ordinal,max(matched) best,avg(matched+0.5*in_heading) support FROM matches GROUP BY document,ordinal) s USING(document,ordinal)
            WHERE best>=$3 ORDER BY best+support DESC,document,ordinal LIMIT $4
            """,db) {CommandTimeout=5};
        cmd.Parameters.AddWithValue(queries);
        cmd.Parameters.AddWithValue((object?)filter ?? DBNull.Value);
        cmd.Parameters.AddWithValue(MinimumMatch);
        cmd.Parameters.AddWithValue(limit);
        await using var covered=new NpgsqlCommand("SELECT DISTINCT unnest(devices) FROM document_sections",db) {CommandTimeout=5};
        try
        {
            var devices=new List<string>();
            await using(var names=await covered.ExecuteReaderAsync(ct)) while(await names.ReadAsync(ct)) devices.Add(names.GetString(0));
            if(devices.Count==0) throw new ArgumentException(NotLoaded);
            if(filter is not null && !devices.Contains(filter,StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("No document names this device. Omit device, or use one of: "+string.Join(", ",devices.Where(d=>d!="All site equipment").Order())+".");
            var results=new List<Result>();
            await using var reader=await cmd.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct))
                results.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetInt32(4),reader.GetString(5)));
            return results.ToArray();
        }
        catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.UndefinedTable)
        { throw new ArgumentException(NotLoaded); }
    }
}
