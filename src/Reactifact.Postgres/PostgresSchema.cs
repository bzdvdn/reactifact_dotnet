using System.Text.RegularExpressions;
using Npgsql;

namespace Reactifact.Postgres;

internal static partial class PostgresSchema
{
    public const string DefaultSchema = "reactifact";

    public static string? Validate(string? schema)
    {
        if (schema is null)
        {
            return null;
        }
        if (!IdentifierPattern().IsMatch(schema))
        {
            throw new ArgumentException(
                $"PostgreSQL schema must be a simple identifier ([A-Za-z_][A-Za-z0-9_]*), got '{schema}'",
                nameof(schema));
        }
        return schema;
    }

    public static string Qualified(string? schema, string table) =>
        schema is null ? $"\"{table}\"" : $"\"{schema}\".\"{table}\"";

    public static void Ensure(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string? schema,
        IReadOnlyList<string> tables,
        IReadOnlyList<string>? legacyTables = null)
    {
        if (schema is null)
        {
            return;
        }
        if (!SchemaExists(connection, transaction, schema))
        {
            try
            {
                using var create = connection.CreateCommand();
                create.Transaction = transaction;
                create.CommandText = $"CREATE SCHEMA IF NOT EXISTS \"{schema}\"";
                create.ExecuteNonQuery();
            }
            catch (PostgresException ex)
            {
                throw new InvalidOperationException(
                    $"PostgreSQL schema '{schema}' is missing and could not be created: {ex.Message}. " +
                    "Create it (CREATE SCHEMA) or grant CREATE on the database, or pass schema: \"public\" " +
                    "or schema: null for unqualified search_path tables.", ex);
            }
        }
        var existing = tables.Where(table => TableExists(connection, transaction, schema, table)).ToArray();
        if (existing.Length == 0 && legacyTables is { Count: > 0 })
        {
            var legacySchema = CurrentSchema(connection, transaction);
            if (!string.IsNullOrEmpty(legacySchema) &&
                !string.Equals(legacySchema, schema, StringComparison.Ordinal))
            {
                var legacy = legacyTables.Where(table => TableExists(connection, transaction, legacySchema, table)).ToArray();
                if (legacy.Length == legacyTables.Count)
                {
                    throw new InvalidOperationException(
                        $"Found existing Reactifact tables ({string.Join(", ", legacy)}) in PostgreSQL schema " +
                        $"'{legacySchema}', but none in schema '{schema}'. Refusing to create an empty schema " +
                        $"that would hide existing data. Pass schema: \"{legacySchema}\" to keep using them, " +
                        $"or move the tables (ALTER TABLE {legacySchema}.<table> SET SCHEMA {schema}) and retry.");
                }
            }
        }
    }

    private static bool SchemaExists(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM pg_namespace WHERE nspname = @schema LIMIT 1";
        command.Parameters.AddWithValue("schema", schema);
        return command.ExecuteScalar() is not null;
    }

    private static bool TableExists(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schema,
        string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @table
              AND c.relkind IN ('r', 'p')
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("table", table);
        return command.ExecuteScalar() is not null;
    }

    private static string? CurrentSchema(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT current_schema()";
        return command.ExecuteScalar() as string;
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierPattern();
}
