using Npgsql;

namespace Hcm.Infrastructure;

/// <summary>
/// Applies the SQL files in db/migrations, in name order, once each. The API may run as a role that can
/// only read schema_migrations: with nothing pending that is enough, and otherwise startup fails with a
/// message instead of running on an old schema.
/// </summary>
public static class Migrator
{
    // Any constant works. It stops two instances that start together from applying the same file.
    private const long LockKey = 0x48434D5F4D494752;

    /// <summary>Finds the folder from the setting, or by looking upwards for db/migrations.</summary>
    public static string FindDirectory(string? configured, params string[] startFrom)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (Directory.Exists(configured)) return Path.GetFullPath(configured);
            if (Path.IsPathRooted(configured)) throw new DirectoryNotFoundException($"MigrationsDir does not exist: {configured}");
        }
        var relative = string.IsNullOrWhiteSpace(configured) ? Path.Combine("db", "migrations") : configured;
        foreach (var start in startFrom)
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, relative))) return Path.Combine(dir.FullName, relative);
        throw new DirectoryNotFoundException($"Could not find {relative}. Set MigrationsDir to the folder that holds the SQL files.");
    }

    /// <param name="ownerConnectionString">The role that owns the tables, when the API itself uses a restricted one.</param>
    public static async Task<int> Run(string connectionString, string? ownerConnectionString, string directory)
    {
        var files = Directory.GetFiles(directory, "*.sql").OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
        if (files.Count == 0) throw new InvalidOperationException($"There are no .sql files in {directory}.");
        await using var connection = new NpgsqlConnection(string.IsNullOrWhiteSpace(ownerConnectionString) ? connectionString : ownerConnectionString);
        await connection.OpenAsync();

        if (Pending(files, await Applied(connection)).Count == 0) return 0;
        if (!(bool)(await Scalar(connection, "SELECT has_schema_privilege(current_schema(), 'CREATE')"))!)
            throw new InvalidOperationException($"{Pending(files, await Applied(connection)).Count} migrations are waiting, and this database role cannot apply them. Set ConnectionStrings:HcmMigrations to the role that owns the tables.");

        await Execute(connection, $"SELECT pg_advisory_lock({LockKey})");
        try
        {
            await Execute(connection, "CREATE TABLE IF NOT EXISTS schema_migrations(name text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())");
            var pending = Pending(files, await Applied(connection)); // another instance may have finished while we waited
            foreach (var file in pending)
            {
                await using var transaction = await connection.BeginTransactionAsync();
                await Execute(connection, await File.ReadAllTextAsync(file));
                await using var record = new NpgsqlCommand("INSERT INTO schema_migrations(name) VALUES(@n)", connection);
                record.Parameters.AddWithValue("n", Path.GetFileName(file));
                await record.ExecuteNonQueryAsync();
                await transaction.CommitAsync();
            }
            return pending.Count;
        }
        finally { await Execute(connection, $"SELECT pg_advisory_unlock({LockKey})"); }
    }

    private static List<string> Pending(IEnumerable<string> files, IReadOnlySet<string> applied) =>
        files.Where(f => !applied.Contains(Path.GetFileName(f))).ToList();

    private static async Task<HashSet<string>> Applied(NpgsqlConnection connection)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (await Scalar(connection, "SELECT to_regclass('schema_migrations')::text") is not string) return names;
        await using var command = new NpgsqlCommand("SELECT name FROM schema_migrations", connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<object?> Scalar(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
    private static async Task Execute(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 600 };
        await command.ExecuteNonQueryAsync();
    }
}
