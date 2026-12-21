using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace IotPlatform.Agent.Services;

public sealed record OutboxMessage(long Id, string Topic, string Payload);

/// <summary>
/// Yerel veri tamponu (SQLite). Her okuma önce buraya yazılır, MQTT bağlantısı varken gönderilip silinir.
/// İnternet kesilse veya cihaz yeniden başlasa da veri kaybolmaz.
/// </summary>
public sealed class Outbox : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly int _max;
    private readonly Lock _gate = new();

    public Outbox(IOptions<AgentOptions> options) : this(Path.Combine(options.Value.DataDirectory, "outbox.db"), options.Value.MaxBufferedMessages) { }

    public Outbox(string path, int maxMessages)
    {
        _max = maxMessages;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _db = new SqliteConnection($"Data Source={path}");
        _db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        Exec("CREATE TABLE IF NOT EXISTS outbox (id INTEGER PRIMARY KEY AUTOINCREMENT, topic TEXT NOT NULL, payload TEXT NOT NULL, created INTEGER NOT NULL);");
    }

    public void Enqueue(string topic, string payload)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "INSERT INTO outbox(topic, payload, created) VALUES ($t, $p, $c);";
            cmd.Parameters.AddWithValue("$t", topic);
            cmd.Parameters.AddWithValue("$p", payload);
            cmd.Parameters.AddWithValue("$c", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            cmd.ExecuteNonQuery();
            // Kapasite dolarsa en eski mesajlar silinir
            if (Count() > _max)
                Exec($"DELETE FROM outbox WHERE id IN (SELECT id FROM outbox ORDER BY id LIMIT {Math.Max(1, _max / 100)});");
        }
    }

    public IReadOnlyList<OutboxMessage> Peek(int max)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT id, topic, payload FROM outbox ORDER BY id LIMIT $n;";
            cmd.Parameters.AddWithValue("$n", max);
            using var r = cmd.ExecuteReader();
            var list = new List<OutboxMessage>();
            while (r.Read()) list.Add(new OutboxMessage(r.GetInt64(0), r.GetString(1), r.GetString(2)));
            return list;
        }
    }

    public void Remove(long id)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "DELETE FROM outbox WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public int Count()
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM outbox;";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    private void Exec(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _db.Dispose();
}
