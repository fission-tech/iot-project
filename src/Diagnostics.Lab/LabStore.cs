using Microsoft.Data.Sqlite;

namespace Diagnostics.Lab;

record ThreadInfo(string Id, string Title, int Run, int Minute);
record Turn(string Role, string Content);
sealed partial class LabStore(string path)
{
    SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        db.Open();
        // The monitor, the model loop and the browser write to the same file. Wait for a lock instead of failing.
        using var wait = Command(db, "PRAGMA busy_timeout=5000");
        wait.ExecuteNonQuery();
        return db;
    }

    static SqliteCommand Command(SqliteConnection db, string sql, params object?[] values)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        for (int i = 0; i < values.Length; i++) cmd.Parameters.AddWithValue("$p" + i, values[i] ?? DBNull.Value);
        return cmd;
    }

    public void Initialize(int seed, IReadOnlyList<Trial> trials)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var schema = Command(db, """
            CREATE TABLE IF NOT EXISTS dataset(version INTEGER, seed INTEGER);
            CREATE TABLE IF NOT EXISTS runs(id INTEGER PRIMARY KEY, asset TEXT, start TEXT);
            CREATE TABLE IF NOT EXISTS readings(run INTEGER, minute INTEGER, received INTEGER, load REAL,
                dp REAL, flow REAL, vibration REAL, temperature REAL, running INTEGER, quality TEXT, PRIMARY KEY(run,minute));
            CREATE TABLE IF NOT EXISTS evaluation_truth(run INTEGER PRIMARY KEY, mechanism TEXT, reason TEXT, trip INTEGER);
            CREATE TABLE IF NOT EXISTS chats(id TEXT PRIMARY KEY, title TEXT, run INTEGER, minute INTEGER);
            CREATE TABLE IF NOT EXISTS turns(id INTEGER PRIMARY KEY, chat TEXT, role TEXT, content TEXT);
            CREATE INDEX IF NOT EXISTS turns_chat ON turns(chat,id);
            CREATE TABLE IF NOT EXISTS agent_turns(chat TEXT, turn_index INTEGER, reply_json TEXT, PRIMARY KEY(chat,turn_index));
            """);
        schema.ExecuteNonQuery();
        using var version = Command(db, "SELECT version || '/' || seed FROM dataset");
        if (version.ExecuteScalar() is string existing)
        {
            if (existing != $"1/{seed}") throw new InvalidOperationException("Use a fresh Lab:State directory for a different seed or dataset version.");
            tx.Commit();
            return;
        }
        using var row = Command(db, "INSERT INTO readings VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9)",
            new object?[10]);
        foreach (var trial in trials)
        {
            var e = trial.Episode;
            using var run = Command(db, "INSERT INTO runs VALUES($p0,$p1,$p2)", e.Id, e.Asset, e.Start.ToString("O"));
            run.ExecuteNonQuery();
            foreach (var s in e.Samples.Where(s => s.Received.HasValue))
            {
                object[] fields = [e.Id,s.Minute,s.Received!.Value,s.Load,s.Differential,s.Flow,s.Vibration,s.Temperature,s.Running,s.Quality];
                for (int i = 0; i < fields.Length; i++) row.Parameters[i].Value = fields[i];
                row.ExecuteNonQuery();
            }
            using var label = Command(db, "INSERT INTO evaluation_truth VALUES($p0,$p1,$p2,$p3)", e.Id,
                trial.Outcome.Mechanism, trial.Outcome.Reason, trial.Outcome.Trip);
            label.ExecuteNonQuery();
        }
        using var save = Command(db, "INSERT INTO dataset VALUES(1,$p0)", seed);
        save.ExecuteNonQuery();
        tx.Commit();
    }

    public Episode Read(int id, int asOf)
    {
        using var db = Open();
        using var run = Command(db, "SELECT asset,start FROM runs WHERE id=$p0", id);
        using var info = run.ExecuteReader();
        if (!info.Read()) throw new ArgumentOutOfRangeException(nameof(id));
        using var cmd = Command(db, """
            SELECT minute,received,load,dp,flow,vibration,temperature,running,quality
            FROM readings WHERE run=$p0 AND received <= $p1 ORDER BY minute
            """, id, asOf);
        using var r = cmd.ExecuteReader();
        var rows = new List<Sample>();
        while (r.Read()) rows.Add(new(r.GetInt32(0),r.GetInt32(1),r.GetDouble(2),r.GetDouble(3),r.GetDouble(4),
            r.GetDouble(5),r.GetDouble(6),r.GetBoolean(7),r.GetString(8)));
        return new(id,info.GetString(0),DateTimeOffset.Parse(info.GetString(1)),rows.ToArray());
    }

    public ThreadInfo Create(int run, int minute)
    {
        var chat = new ThreadInfo(Guid.NewGuid().ToString("N"), $"Run {run} · minute {minute}", run, minute);
        using var db = Open();
        using var cmd = Command(db, "INSERT INTO chats VALUES($p0,$p1,$p2,$p3)", chat.Id,chat.Title,run,minute);
        cmd.ExecuteNonQuery();
        return chat;
    }

    public List<ThreadInfo> Threads(string? id = null)
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT id,title,run,minute FROM chats WHERE $p0 IS NULL OR id=$p0 ORDER BY rowid DESC", id);
        using var r = cmd.ExecuteReader();
        var chats = new List<ThreadInfo>();
        while (r.Read()) chats.Add(new(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetInt32(3)));
        return chats;
    }

    public List<Turn> History(string id)
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT role,content FROM turns WHERE chat=$p0 ORDER BY id", id);
        using var r = cmd.ExecuteReader();
        var list = new List<Turn>();
        while (r.Read()) list.Add(new(r.GetString(0),r.GetString(1)));
        return list;
    }

    public AgentReply[] Evidence(string id)
    {
        using var db=Open();
        using var cmd=Command(db,"SELECT reply_json FROM agent_turns WHERE chat=$p0 ORDER BY turn_index DESC LIMIT 2",id);
        using var rows=cmd.ExecuteReader();
        var replies=new List<AgentReply>();
        while(rows.Read()) replies.Add(System.Text.Json.JsonSerializer.Deserialize<AgentReply>(rows.GetString(0))!);
        replies.Reverse();
        return replies.ToArray();
    }
    public object[] ToolDetails(string id)
    {
        using var db=Open();
        using var cmd=Command(db,"SELECT turn_index,reply_json FROM agent_turns WHERE chat=$p0 ORDER BY turn_index",id);
        using var rows=cmd.ExecuteReader();
        var result=new List<object>();
        while(rows.Read())
        {
            var tools=System.Text.Json.JsonSerializer.Deserialize<AgentReply>(rows.GetString(1))!.Tools;
            result.Add(new {turnIndex=rows.GetInt32(0),tools,how=ToolAnswer.How(tools),charts=ToolAnswer.Charts(tools)});
        }
        return result.ToArray();
    }

    public bool Append(string id, int expectedCount, string question, string answer,AgentReply? evidence=null)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var count = Command(db,"SELECT count(*) FROM turns WHERE chat=$p0",id);
        if (Convert.ToInt32(count.ExecuteScalar()) != expectedCount) return false;
        using var add = Command(db,"INSERT INTO turns(chat,role,content) VALUES($p0,'user',$p1),($p0,'assistant',$p2)", id,question,answer);
        add.ExecuteNonQuery();
        if(evidence is not null) {
            using var save=Command(db,"INSERT INTO agent_turns VALUES($p0,$p1,$p2)",id,expectedCount+1,System.Text.Json.JsonSerializer.Serialize(evidence));
            save.ExecuteNonQuery();
        }
        if (expectedCount == 0)
        {
            using var title = Command(db, "UPDATE chats SET title=$p1 WHERE id=$p0", id,question[..Math.Min(question.Length,64)]);
            title.ExecuteNonQuery();
        }
        tx.Commit();
        return true;
    }
}
