using Npgsql;

namespace Reactifact.Postgres;

/// <summary>Schema, table names and migrations for <see cref="PostgresTraceStore"/>.</summary>
internal static class PostgresTraceSchema
{
    public const string Table = "reactifact_traces";
    public const string TagTable = "reactifact_tags";
    public const string RunTagTable = "reactifact_run_tags";
    public const string MigrationComponent = "traces";

    public static string TableName(string? schema) => PostgresSchema.Qualified(schema, Table);

    public static string TagTableName(string? schema) => PostgresSchema.Qualified(schema, TagTable);

    public static string RunTagTableName(string? schema) => PostgresSchema.Qualified(schema, RunTagTable);

    public static void Ensure(NpgsqlConnection connection, NpgsqlTransaction transaction, string? schema)
    {
        PostgresSchema.Ensure(connection, transaction, schema,
            [Table, TagTable, RunTagTable], [Table, TagTable, RunTagTable]);
        PostgresSchema.Migrate(connection, transaction, schema, MigrationComponent, Migrations(schema));
    }

    public static async ValueTask EnsureAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string? schema,
        CancellationToken cancellationToken)
    {
        await PostgresSchema.EnsureAsync(connection, transaction, schema,
            [Table, TagTable, RunTagTable], [Table, TagTable, RunTagTable], cancellationToken).ConfigureAwait(false);
        await PostgresSchema.MigrateAsync(connection, transaction, schema, MigrationComponent,
            Migrations(schema), cancellationToken).ConfigureAwait(false);
    }

    public static PostgresMigration[] Migrations(string? schema)
    {
        var table = TableName(schema);
        var tagTable = TagTableName(schema);
        var runTagTable = RunTagTableName(schema);
        return
        [
            new(1, "traces, tags and annotations baseline", $"""
                CREATE TABLE IF NOT EXISTS {table} (
                    seq BIGSERIAL PRIMARY KEY,
                    trace_id TEXT NOT NULL UNIQUE,
                    json JSONB NOT NULL
                );
                CREATE TABLE IF NOT EXISTS {tagTable} (
                    name TEXT PRIMARY KEY NOT NULL,
                    color TEXT NOT NULL DEFAULT '',
                    created_at TIMESTAMPTZ NOT NULL
                );
                CREATE TABLE IF NOT EXISTS {runTagTable} (
                    trace_id TEXT NOT NULL REFERENCES {table}(trace_id) ON DELETE CASCADE,
                    tag TEXT NOT NULL REFERENCES {tagTable}(name) ON UPDATE CASCADE ON DELETE CASCADE,
                    note TEXT NOT NULL DEFAULT '',
                    created_at TIMESTAMPTZ NOT NULL,
                    updated_at TIMESTAMPTZ NOT NULL,
                    PRIMARY KEY (trace_id, tag)
                );
                """),
        ];
    }
}
