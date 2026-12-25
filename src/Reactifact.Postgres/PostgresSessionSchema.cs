using Npgsql;

namespace Reactifact.Postgres;

/// <summary>Schema, table names and migrations for <see cref="PostgresSessionStore"/>.</summary>
internal static class PostgresSessionSchema
{
    public const string Table = "reactifact_sessions";
    public const string LogTable = "reactifact_session_log";
    public const string MigrationComponent = "sessions";

    public static string TableName(string? schema) => PostgresSchema.Qualified(schema, Table);

    public static string LogTableName(string? schema) => PostgresSchema.Qualified(schema, LogTable);

    public static async ValueTask EnsureAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string? schema,
        CancellationToken cancellationToken)
    {
        await PostgresSchema.EnsureAsync(connection, transaction, schema,
            [Table, LogTable], [Table, LogTable], cancellationToken).ConfigureAwait(false);
        await PostgresSchema.MigrateAsync(connection, transaction, schema, MigrationComponent,
            Migrations(schema), cancellationToken).ConfigureAwait(false);
    }

    public static PostgresMigration[] Migrations(string? schema)
    {
        var table = TableName(schema);
        var log = LogTableName(schema);
        return
        [
            new(1, "sessions and append-only log baseline", $"""
                CREATE TABLE IF NOT EXISTS {table} (
                    session_id TEXT PRIMARY KEY NOT NULL,
                    json JSONB NOT NULL,
                    updated_at TIMESTAMPTZ NOT NULL,
                    revision BIGINT NOT NULL DEFAULT 0,
                    owner_id TEXT NULL
                );
                ALTER TABLE {table}
                    ADD COLUMN IF NOT EXISTS revision BIGINT NOT NULL DEFAULT 0;
                ALTER TABLE {table}
                    ADD COLUMN IF NOT EXISTS owner_id TEXT NULL;
                CREATE TABLE IF NOT EXISTS {log} (
                    seq BIGSERIAL PRIMARY KEY,
                    session_id TEXT NOT NULL REFERENCES {table}(session_id) ON DELETE CASCADE,
                    entry JSONB NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_session_log_session
                    ON {log}(session_id, seq);
                """),
        ];
    }
}
