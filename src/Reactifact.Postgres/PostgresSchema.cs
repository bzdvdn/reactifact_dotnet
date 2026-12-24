using System.Text.RegularExpressions;
using Npgsql;

namespace Reactifact.Postgres;

internal sealed record PostgresMigration(int Version, string Description, string Sql);

internal static partial class PostgresSchema
{
    public const string DefaultSchema = "reactifact";
    public const string MigrationLedgerTable = "reactifact_schema_migrations";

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
        AcquireAdvisoryLock(connection, transaction, schema);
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

    public static async Task EnsureAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string? schema,
        IReadOnlyList<string> tables,
        IReadOnlyList<string>? legacyTables,
        CancellationToken cancellationToken = default)
    {
        await AcquireAdvisoryLockAsync(connection, transaction, schema, cancellationToken).ConfigureAwait(false);
        if (schema is null)
        {
            return;
        }
        if (!await SchemaExistsAsync(connection, transaction, schema, cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var create = new NpgsqlCommand(
                    $"CREATE SCHEMA IF NOT EXISTS \"{schema}\"", connection, transaction);
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException ex)
            {
                throw new InvalidOperationException(
                    $"PostgreSQL schema '{schema}' is missing and could not be created: {ex.Message}. " +
                    "Create it (CREATE SCHEMA) or grant CREATE on the database, or pass schema: \"public\" " +
                    "or schema: null for unqualified search_path tables.", ex);
            }
        }
        var existing = new List<string>();
        foreach (var table in tables)
        {
            if (await TableExistsAsync(connection, transaction, schema, table, cancellationToken).ConfigureAwait(false))
            {
                existing.Add(table);
            }
        }
        if (existing.Count == 0 && legacyTables is { Count: > 0 })
        {
            var legacySchema = await CurrentSchemaAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(legacySchema) &&
                !string.Equals(legacySchema, schema, StringComparison.Ordinal))
            {
                var legacy = new List<string>();
                foreach (var table in legacyTables)
                {
                    if (await TableExistsAsync(connection, transaction, legacySchema, table, cancellationToken)
                            .ConfigureAwait(false))
                    {
                        legacy.Add(table);
                    }
                }
                if (legacy.Count == legacyTables.Count)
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

    private static async Task<bool> SchemaExistsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT 1 FROM pg_namespace WHERE nspname = @schema LIMIT 1", connection, transaction);
        command.Parameters.AddWithValue("schema", schema);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private static async Task<bool> TableExistsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schema,
        string table,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT 1
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @table
              AND c.relkind IN ('r', 'p')
            LIMIT 1;
            """, connection, transaction);
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("table", table);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private static async Task<string?> CurrentSchemaAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT current_schema()", connection, transaction);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    public static int Migrate(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string? schema,
        string component,
        IReadOnlyList<PostgresMigration> migrations)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(component);
        ArgumentNullException.ThrowIfNull(migrations);
        ValidateMigrations(component, migrations);
        AcquireAdvisoryLock(connection, transaction, schema);
        var ledger = Qualified(schema, MigrationLedgerTable);
        using (var create = new NpgsqlCommand($"""
            CREATE TABLE IF NOT EXISTS {ledger} (
                component TEXT NOT NULL,
                version INTEGER NOT NULL,
                description TEXT NOT NULL,
                applied_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                PRIMARY KEY (component, version)
            );
            """, connection, transaction))
        {
            create.ExecuteNonQuery();
        }
        var current = CurrentVersion(connection, transaction, ledger, component);
        foreach (var migration in migrations)
        {
            if (migration.Version <= current)
            {
                continue;
            }
            using (var apply = new NpgsqlCommand(migration.Sql, connection, transaction))
            {
                apply.ExecuteNonQuery();
            }
            using var insert = new NpgsqlCommand($"""
                INSERT INTO {ledger} (component, version, description)
                VALUES (@component, @version, @description);
                """, connection, transaction);
            insert.Parameters.AddWithValue("component", component);
            insert.Parameters.AddWithValue("version", migration.Version);
            insert.Parameters.AddWithValue("description", migration.Description);
            insert.ExecuteNonQuery();
            current = migration.Version;
        }
        return current;
    }

    public static async Task<int> MigrateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string? schema,
        string component,
        IReadOnlyList<PostgresMigration> migrations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(component);
        ArgumentNullException.ThrowIfNull(migrations);
        ValidateMigrations(component, migrations);
        await AcquireAdvisoryLockAsync(connection, transaction, schema, cancellationToken).ConfigureAwait(false);
        var ledger = Qualified(schema, MigrationLedgerTable);
        await using (var create = new NpgsqlCommand($"""
            CREATE TABLE IF NOT EXISTS {ledger} (
                component TEXT NOT NULL,
                version INTEGER NOT NULL,
                description TEXT NOT NULL,
                applied_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                PRIMARY KEY (component, version)
            );
            """, connection, transaction))
        {
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        var current = await CurrentVersionAsync(connection, transaction, ledger, component, cancellationToken)
            .ConfigureAwait(false);
        foreach (var migration in migrations)
        {
            if (migration.Version <= current)
            {
                continue;
            }
            await using (var apply = new NpgsqlCommand(migration.Sql, connection, transaction))
            {
                await apply.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await using var insert = new NpgsqlCommand($"""
                INSERT INTO {ledger} (component, version, description)
                VALUES (@component, @version, @description);
                """, connection, transaction);
            insert.Parameters.AddWithValue("component", component);
            insert.Parameters.AddWithValue("version", migration.Version);
            insert.Parameters.AddWithValue("description", migration.Description);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            current = migration.Version;
        }
        return current;
    }

    private static int CurrentVersion(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ledger,
        string component)
    {
        using var command = new NpgsqlCommand(
            $"SELECT COALESCE(MAX(version), 0) FROM {ledger} WHERE component = @component;",
            connection,
            transaction);
        command.Parameters.AddWithValue("component", component);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static async Task<int> CurrentVersionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ledger,
        string component,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT COALESCE(MAX(version), 0) FROM {ledger} WHERE component = @component;",
            connection,
            transaction);
        command.Parameters.AddWithValue("component", component);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value);
    }

    private static void ValidateMigrations(string component, IReadOnlyList<PostgresMigration> migrations)
    {
        for (var i = 0; i < migrations.Count; i++)
        {
            if (migrations[i].Version != i + 1)
            {
                throw new InvalidOperationException(
                    $"PostgreSQL migrations for '{component}' must be numbered consecutively from 1; " +
                    $"got {migrations[i].Version} at index {i}.");
            }
        }
    }

    private static void AcquireAdvisoryLock(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string? schema)
    {
        using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtext(@key)::bigint);", connection, transaction);
        command.Parameters.AddWithValue("key", "reactifact:" + (schema ?? "<search_path>"));
        command.ExecuteNonQuery();
    }

    private static async Task AcquireAdvisoryLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string? schema,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtext(@key)::bigint);", connection, transaction);
        command.Parameters.AddWithValue("key", "reactifact:" + (schema ?? "<search_path>"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
