using Microsoft.Data.Sqlite;

namespace Reactifact.Internal;

internal sealed record SqliteMigration(int Version, string Description, Action<SqliteConnection, SqliteTransaction> Apply);

/// <summary>
/// Versioned SQLite schema migration ledger shared by Reactifact SQLite stores.
/// Each store owns a component name and applies only migrations above the
/// recorded version, all inside one transaction.
/// </summary>
internal static class SqliteSchemaMigrations
{
    public const string LedgerTable = "reactifact_schema_migrations";

    public static int Apply(
        SqliteConnection connection,
        string component,
        IReadOnlyList<SqliteMigration> migrations)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(component);
        ArgumentNullException.ThrowIfNull(migrations);
        ValidateMigrations(component, migrations);

        using (var busy = connection.CreateCommand())
        {
            busy.CommandText = "PRAGMA busy_timeout = 5000;";
            busy.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, $"""
            CREATE TABLE IF NOT EXISTS {LedgerTable} (
                component TEXT NOT NULL,
                version INTEGER NOT NULL,
                description TEXT NOT NULL,
                applied_at TEXT NOT NULL,
                PRIMARY KEY (component, version)
            );
            """);
        var current = CurrentVersion(connection, transaction, component);
        foreach (var migration in migrations)
        {
            if (migration.Version <= current)
            {
                continue;
            }
            migration.Apply(connection, transaction);
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = $"""
                INSERT INTO {LedgerTable} (component, version, description, applied_at)
                VALUES ($component, $version, $description, $appliedAt);
                """;
            insert.Parameters.AddWithValue("$component", component);
            insert.Parameters.AddWithValue("$version", migration.Version);
            insert.Parameters.AddWithValue("$description", migration.Description);
            insert.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));
            insert.ExecuteNonQuery();
            current = migration.Version;
        }
        transaction.Commit();
        return current;
    }

    public static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static int CurrentVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string component)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COALESCE(MAX(version), 0) FROM {LedgerTable} WHERE component = $component;";
        command.Parameters.AddWithValue("$component", component);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static void ValidateMigrations(string component, IReadOnlyList<SqliteMigration> migrations)
    {
        for (var i = 0; i < migrations.Count; i++)
        {
            if (migrations[i].Version != i + 1)
            {
                throw new InvalidOperationException(
                    $"SQLite migrations for '{component}' must be numbered consecutively from 1; " +
                    $"got {migrations[i].Version} at index {i}.");
            }
        }
    }
}
