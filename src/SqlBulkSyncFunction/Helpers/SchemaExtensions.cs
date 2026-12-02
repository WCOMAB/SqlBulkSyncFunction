using System;
using System.Data;
using System.Linq;
using Dapper;
using Microsoft.Data.SqlClient;
using SqlBulkSyncFunction.Models.Job;
using SqlBulkSyncFunction.Models.Schema;

namespace SqlBulkSyncFunction.Helpers;

public static class SchemaExtensions
{
    /// <summary>
    /// Query to retrieve database-level info including change tracking and server metadata.
    /// </summary>
    public const string DbInfoQuery =
        """
        SELECT @@SERVERNAME                                         AS ServerName,
               DB_NAME(db.DatabaseId)                               AS DatabaseName,
               CAST(ISNULL(ct.IsChangeTrackingDatabase, 0) as bit)  AS IsChangeTrackingDatabase,
               CAST(ISNULL(IsAautoCleanupOn, 0) as bit)             AS IsAautoCleanupOn,
               RetentionPeriod                                      AS RetentionPeriod,
               RetentionPeriodUnit                                  AS RetentionPeriodUnit,
               @@VERSION                                            AS ServerVersion
        FROM (
                SELECT  DB_ID()                         AS DatabaseId   -- current DB
            ) db
            OUTER APPLY (
                SELECT  CAST(1 as bit)                  AS IsChangeTrackingDatabase,
                        is_auto_cleanup_on              AS IsAautoCleanupOn,
                        retention_period                AS RetentionPeriod,
                        retention_period_units_desc     AS RetentionPeriodUnit
                FROM sys.change_tracking_databases
                WHERE database_id = db.DatabaseId
            ) ct
        """;

    /// <summary>
    /// Query to retrieve change tracking metadata for all tracked tables in the database.
    /// </summary>
    public const string SourceTableChangeTrackingInfoQuery =
        """
        SELECT
            t.object_id                                     AS TableObjectId,
            s.name                                          AS SchemaName,
            t.name                                          AS TableName,
            CAST(ctt.is_track_columns_updated_on as bit)    AS TrackColumnsUpdated,
            CHANGE_TRACKING_MIN_VALID_VERSION(t.object_id)  AS MinValidVersion,
            CHANGE_TRACKING_CURRENT_VERSION()               AS CurrentDatabaseVersion
        FROM sys.change_tracking_tables AS ctt
            JOIN sys.tables  AS t ON t.object_id = ctt.object_id
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
        ORDER BY s.name, t.name;
        """;

    public static void PersistsSourceTargetVersionState(
        this SqlConnection conn,
        TableSchema tableSchema
        )
    {
        if (tableSchema.SourceVersion is null)
        {
            throw new InvalidOperationException(
                $"Cannot persist version state for {tableSchema.TargetTableName}: source version is unknown (table not in change_tracking_tables)."
                );
        }

        var syncedTableVersion = tableSchema.SourceVersion with
        {
            TableName = tableSchema.TargetTableName
        };

        var persistedTableVersion = conn.Query<TableVersion>(
                commandTimeout: 180,
                param: syncedTableVersion,
                sql:
                """
                MERGE sync.TableVersion as target
                USING (
                    SELECT  @TableName           AS TableName,
                            @CurrentVersion      AS CurrentVersion,
                            @MinValidVersion     AS MinValidVersion,
                            @Queried             AS Queried,
                            SYSDATETIMEOFFSET()  AS Updated,
                            SYSDATETIMEOFFSET()  AS Created
                ) as source
                ON target.TableName = source.TableName
                WHEN NOT MATCHED BY target
                    THEN INSERT (
                        TableName,
                        CurrentVersion,
                        MinValidVersion,
                        Queried,
                        Updated,
                        Created
                    )
                    VALUES (
                        source.TableName,
                        source.CurrentVersion,
                        source.MinValidVersion,
                        source.Queried,
                        source.Updated,
                        source.Created
                    )
                WHEN MATCHED THEN UPDATE
                    SET CurrentVersion  = source.CurrentVersion,
                        MinValidVersion = source.MinValidVersion,
                        Queried         = source.Queried,
                        Updated         = source.Updated

                OUTPUT  inserted.TableName,
                        inserted.CurrentVersion,
                        inserted.MinValidVersion,
                        inserted.Updated,
                        inserted.Queried;
                """
            )
            .SingleOrDefault()
            ?? throw new Exception($"Failed to persist {syncedTableVersion} (MERGE returned no row)");

        if (persistedTableVersion != syncedTableVersion with { Updated = persistedTableVersion.Updated })
        {
            throw new Exception($"Failed to persist {syncedTableVersion} ({persistedTableVersion})");
        }
    }

    public static TableVersion GetTargetVersion(
        this SqlConnection conn,
        string tableName
        )
    {
        var tableVersion = conn.Query<TableVersion>(
                commandTimeout: 180,
                param: new
                {
                    TableName = tableName
                },
                sql:
                """
                SELECT  TableName,
                        CurrentVersion,
                        MinValidVersion,
                        Queried,
                        Updated
                    FROM sync.TableVersion
                    WHERE TableName = @TableName
                """
            )
            .SingleOrDefault()
                ?? new TableVersion
                {
                    TableName = tableName,
                    CurrentVersion = -1,
                    MinValidVersion = -1
                };

        return tableVersion;
    }

    public static TableVersion GetSourceVersion(
        this SqlConnection conn,
        string tableName,
        bool globalChangeTracking,
        Column[] columns
        )
    {
        var tableVersionStatement = SqlStatementExtensions.GetTableVersionStatement(
            tableName,
            globalChangeTracking,
            columns
            );

        var result = conn.Query<TableVersion>(
            commandTimeout: 5000,
            sql: tableVersionStatement
            )
            .FirstOrDefault();
        return result;
    }

    /// <summary>
    /// Source version from Unix epoch milliseconds on the source database clock (no change tracking).
    /// </summary>
    public static TableVersion GetUnixEpochSourceVersion(
        this SqlConnection conn,
        string tableName
        )
    {
        var result = conn.Query<TableVersion>(
            commandTimeout: 5000,
            sql: SqlStatementExtensions.GetUnixEpochMillisecondsVersionStatement(tableName)
            )
            .FirstOrDefault();
        return result;
    }

    public static Column[] GetColumns(this IDbConnection sourceConn, string tableName)
        => [.. sourceConn
            .Query<Column>(
                commandTimeout: 5000,
                param: new { TableName = tableName },
                sql: 
                """
                SELECT  c.Name              AS Name         ,
                        tn.Type             AS Type         ,
                        c.is_identity       AS IsIdentity   ,
                        tn.IsPrimary        AS IsPrimary    ,
                        c.is_nullable       AS IsNullable   ,
                        QUOTENAME(c.Name)   AS QuoteName    ,
                        c.collation_name    AS Collation
                    FROM sys.columns c
                        INNER JOIN sys.types tp ON c.user_type_id = tp.user_type_id
                        CROSS APPLY (
                            SELECT CASE
                                        WHEN tp.name IN('nvarchar')
                                            THEN    tp.name +
                                                    '(' +
                                                    CASE c.max_length
                                                        WHEN -1 THEN 'max'
                                                        ELSE CAST(c.max_length / 2 as nvarchar(max))
                                                    END
                                                    +')'
                                        WHEN tp.name IN('varchar')
                                            THEN    tp.name +
                                                    '(' +
                                                    CASE c.max_length
                                                        WHEN -1 THEN 'max'
                                                        ELSE CAST(c.max_length as varchar(max))
                                                    END
                                                    +')'
                                        WHEN tp.name IN('varbinary', 'binary')
                                            THEN    tp.name +
                                                    '(' +
                                                    CASE c.max_length
                                                        WHEN -1 THEN 'max'
                                                        ELSE CAST(c.max_length as varchar(max))
                                                    END
                                                    +')'
                                        WHEN tp.name IN('char')
                                            THEN    tp.name +
                                                    '(' +
                                                    CAST(c.max_length as varchar(max))
                                                    +')'
                                        WHEN tp.name IN('nchar')
                                            THEN    tp.name +
                                                    '(' +
                                                    CAST(c.max_length / 2 as nvarchar(max))
                                                    +')'
                                        WHEN tp.name = 'decimal'
                                            THEN    tp.name +
                                                    '(' +
                                                        CAST(c.precision as nvarchar(max))
                                                        + ', ' +
                                                        CAST(c.scale as nvarchar(max))
                                                    +')'
                                        WHEN tp.name IN('datetime2', 'datetimeoffset', 'time')
                                            THEN    tp.name +
                                                    '(' +
                                                    CAST(c.scale as nvarchar(max))
                                                    +')'
                                        ELSE tp.name
                                    END AS Type,
                                    CASE WHEN EXISTS(SELECT 1
                                                        FROM sys.indexes i
                                                            INNER JOIN sys.index_columns ic ON  i.object_id = ic.object_id  AND
                                                                                                i.index_id  = ic.index_id   AND
                                                                                                c.column_id = ic.column_id
                                                        WHERE   i.is_primary_key  = 1 AND
                                                                i.object_id = c.object_id)
                                        THEN CAST(1 AS bit)
                                        ELSE CAST(0 AS bit)
                                    END AS IsPrimary
                        ) tn
                WHERE   object_id       = object_id(@TableName) AND
                        c.is_computed   = 0 AND 
                        tp.name         <> 'timestamp'
                """
            )];

    /// <summary>
    /// Validates a configured source query (and optional seed query) against the source database and resolves the
    /// effective sync columns: target columns (target metadata, target order) whose names are returned by the query.
    /// Runs before any data is touched so an invalid query fails fast (seed would otherwise clear the target first).
    /// </summary>
    /// <param name="sourceConn">Source connection.</param>
    /// <param name="targetConn">Target connection.</param>
    /// <param name="syncTable">Table config with <see cref="SyncJobTable.SourceQuery"/> set.</param>
    /// <param name="sourceColumns">Source table columns (used for primary key / <c>#ChangeSet</c>).</param>
    /// <returns>Effective columns for sync statements.</returns>
    public static Column[] GetSourceQueryColumns(
        this SqlConnection sourceConn,
        SqlConnection targetConn,
        SyncJobTable syncTable,
        Column[] sourceColumns
        )
    {
        var scope = string.Concat(syncTable.Source, " to ", syncTable.Target);

        var sourcePrimaryKeyColumns = sourceColumns.Where(column => column.IsPrimary).ToArray();
        if (sourcePrimaryKeyColumns.Length == 0)
        {
            throw new SourceQueryValidationException(scope, $"source table {syncTable.Source} has no primary key columns.");
        }

        var targetColumns = targetConn.GetColumns(syncTable.Target);
        var targetPrimaryKeyColumns = targetColumns.Where(column => column.IsPrimary).ToArray();

        if (
            targetPrimaryKeyColumns.Length != sourcePrimaryKeyColumns.Length ||
            !sourcePrimaryKeyColumns.All(
                sourceColumn => targetPrimaryKeyColumns.Any(
                    targetColumn => StringComparer.OrdinalIgnoreCase.Equals(sourceColumn.Name, targetColumn.Name)
                    )
                )
            )
        {
            throw new SourceQueryValidationException(
                scope,
                $"source primary key ({string.Join(", ", sourcePrimaryKeyColumns.Select(column => column.Name))}) must match target primary key ({string.Join(", ", targetPrimaryKeyColumns.Select(column => column.Name))}) by column name."
                );
        }

        var queryColumnNames = sourceConn.GetSourceQueryResultColumnNames(
            SqlStatementExtensions.GetChangeSetHeader(
                syncTable.Source,
                sourcePrimaryKeyColumns,
                ChangeSetMode.Empty,
                -1,
                useSnapshotIsolation: true
                ),
            syncTable.SourceQuery,
            scope,
            "SourceQuery"
            );

        if (syncTable.SeedSourceQuery is { } seedSourceQuery)
        {
            var seedQueryColumnNames = sourceConn.GetSourceQueryResultColumnNames(
                null,
                seedSourceQuery,
                scope,
                "SeedSourceQuery"
                );
            if (!seedQueryColumnNames.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(queryColumnNames))
            {
                throw new SourceQueryValidationException(
                    scope,
                    $"SeedSourceQuery columns ({string.Join(", ", seedQueryColumnNames)}) must match SourceQuery columns ({string.Join(", ", queryColumnNames)})."
                    );
            }
        }

        return ResolveSourceQueryColumns(
            scope,
            syncTable.Target,
            queryColumnNames,
            targetColumns,
            targetConn.GetRequiredTargetColumnNames(syncTable.Target)
            );
    }

    /// <summary>
    /// Maps query output column names onto target columns (target metadata, target order) and validates that
    /// every output column exists on the target, all primary key columns are returned, and every target column
    /// that requires a value (NOT NULL without default, not identity / computed / rowversion / generated) is returned.
    /// </summary>
    /// <param name="scope">Table scope label for errors.</param>
    /// <param name="targetTableName">Target table name for errors.</param>
    /// <param name="queryColumnNames">Query output column names.</param>
    /// <param name="targetColumns">Target table columns (see <see cref="GetColumns"/>).</param>
    /// <param name="requiredTargetColumnNames">Target columns that must be provided on insert.</param>
    /// <returns>Effective columns for sync statements.</returns>
    public static Column[] ResolveSourceQueryColumns(
        string scope,
        string targetTableName,
        string[] queryColumnNames,
        Column[] targetColumns,
        string[] requiredTargetColumnNames
        )
    {
        var unknownColumns = queryColumnNames
            .Where(name => !targetColumns.Any(column => StringComparer.OrdinalIgnoreCase.Equals(column.Name, name)))
            .ToArray();
        if (unknownColumns.Length != 0)
        {
            throw new SourceQueryValidationException(
                scope,
                $"query columns not found on target {targetTableName} (or computed / timestamp): {string.Join(", ", unknownColumns)}."
                );
        }

        var missingPrimaryKeyColumns = targetColumns
            .Where(column => column.IsPrimary && !queryColumnNames.Contains(column.Name, StringComparer.OrdinalIgnoreCase))
            .Select(column => column.Name)
            .ToArray();
        if (missingPrimaryKeyColumns.Length != 0)
        {
            throw new SourceQueryValidationException(
                scope,
                $"query must return all primary key columns, missing: {string.Join(", ", missingPrimaryKeyColumns)}."
                );
        }

        var missingRequiredColumns = requiredTargetColumnNames
            .Where(name => !queryColumnNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        if (missingRequiredColumns.Length != 0)
        {
            throw new SourceQueryValidationException(
                scope,
                $"query must return target columns that are NOT NULL without a default, missing: {string.Join(", ", missingRequiredColumns)}."
                );
        }

        return [.. targetColumns.Where(column => queryColumnNames.Contains(column.Name, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>
    /// Returns target column names that must be supplied on insert: NOT NULL, no default, and not identity, computed,
    /// rowversion or generated always.
    /// </summary>
    private static string[] GetRequiredTargetColumnNames(this SqlConnection targetConn, string tableName)
        => [.. targetConn.Query<string>(
            commandTimeout: 180,
            param: new { TableName = tableName },
            sql:
            """
            SELECT  c.name
                FROM sys.columns c
                    INNER JOIN sys.types tp ON c.user_type_id = tp.user_type_id
                WHERE   c.object_id             = OBJECT_ID(@TableName) AND
                        c.is_nullable           = 0 AND
                        c.default_object_id     = 0 AND
                        c.is_identity           = 0 AND
                        c.is_computed           = 0 AND
                        c.generated_always_type = 0 AND
                        tp.name                 <> 'timestamp'
            """
        )];

    /// <summary>
    /// Compiles (does not execute) a source query and returns its result column names, validating they are named and unique.
    /// When <paramref name="header"/> is set it is executed first in its own batch (creating an empty <c>#ChangeSet</c> on the session),
    /// so the query can be described with <see cref="CommandBehavior.SchemaOnly"/>; the temp table is dropped afterwards (best effort).
    /// </summary>
    private static string[] GetSourceQueryResultColumnNames(
        this SqlConnection conn,
        string header,
        string query,
        string scope,
        string queryLabel,
        string footer = SqlStatementExtensions.ChangeSetFooter
        )
    {
        string[] names;
        try
        {
            if (header is not null)
            {
                _ = conn.Execute(sql: header, commandTimeout: 180);
            }

            using var cmd = new SqlCommand
            {
                Connection = conn,
                CommandType = CommandType.Text,
                CommandText = query,
                CommandTimeout = 5000
            };

            using var reader = cmd.ExecuteReader(CommandBehavior.SchemaOnly);
            names = [.. reader
                .GetColumnSchema()
                .Where(column => column.IsHidden != true)
                .Select(column => column.ColumnName)];
        }
        catch (SqlException ex)
        {
            throw new SourceQueryValidationException(scope, $"{queryLabel} validation failed: {ex.Message}", ex);
        }
        finally
        {
            if (header is not null)
            {
                try
                {
                    _ = conn.Execute(sql: footer, commandTimeout: 180);
                }
                catch
                {
                    // Best effort: must not mask the original error; the next header and connection reset drop #ChangeSet anyway.
                }
            }
        }

        return ValidateResultColumnNames(names, scope, queryLabel);
    }

    /// <summary>
    /// Validates and resolves configured trigger tables for a source query table: table resolved, not the synced table,
    /// change tracked with a primary key, change tracking retention covers the target version (unless seeding),
    /// and the mapping query compiles and returns the synced table's source primary key columns.
    /// </summary>
    /// <param name="sourceConn">Source connection.</param>
    /// <param name="syncTable">Table config with <see cref="SyncJobTable.SourceQuery"/> set.</param>
    /// <param name="sourcePrimaryKeyColumns">Synced table source primary key columns.</param>
    /// <param name="targetVersion">Persisted target version (change tracking watermark).</param>
    /// <param name="validateMinValidVersion">When true, fails if trigger change tracking retention no longer covers <paramref name="targetVersion"/>.</param>
    /// <returns>Validated triggers (empty when none configured).</returns>
    public static SourceQueryTrigger[] GetSourceQueryTriggers(
        this SqlConnection sourceConn,
        SyncJobTable syncTable,
        Column[] sourcePrimaryKeyColumns,
        TableVersion targetVersion,
        bool validateMinValidVersion
        )
    {
        if (syncTable.SourceQueryTriggers is not { Length: > 0 } configuredTriggers)
        {
            return [];
        }

        var scope = string.Concat(syncTable.Source, " to ", syncTable.Target);

        return [.. configuredTriggers.Select(
            configuredTrigger =>
            {
                var label = string.Concat("SourceQueryTriggerTables ", configuredTrigger.Id);

                if (string.IsNullOrWhiteSpace(configuredTrigger.Source))
                {
                    throw new SourceQueryValidationException(
                        scope,
                        $"{label}: Table is not configured and '{configuredTrigger.Id}' is not a key in Tables."
                        );
                }

                if (string.IsNullOrWhiteSpace(configuredTrigger.Query))
                {
                    throw new SourceQueryValidationException(scope, $"{label}: Query is not configured.");
                }

                var info = sourceConn.QuerySingle<TriggerTableInfo>(
                    commandTimeout: 180,
                    param: new { TableName = configuredTrigger.Source, SyncTableName = syncTable.Source },
                    sql:
                    """
                    SELECT  CAST(CASE WHEN OBJECT_ID(@TableName) IS NULL THEN 0 ELSE 1 END AS bit)                  AS TableExists,
                            CAST(CASE WHEN OBJECT_ID(@TableName) = OBJECT_ID(@SyncTableName) THEN 1 ELSE 0 END AS bit)  AS IsSyncTable,
                            CAST(CASE WHEN EXISTS (
                                    SELECT 1
                                        FROM sys.change_tracking_tables AS ctt
                                        WHERE ctt.object_id = OBJECT_ID(@TableName)
                                ) THEN 1 ELSE 0 END AS bit)                                                             AS IsChangeTracked,
                            CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(@TableName))                                    AS MinValidVersion
                    """
                    );

                if (!info.TableExists)
                {
                    throw new SourceQueryValidationException(scope, $"{label}: table {configuredTrigger.Source} not found.");
                }

                if (info.IsSyncTable)
                {
                    throw new SourceQueryValidationException(scope, $"{label}: table {configuredTrigger.Source} is the synced table itself.");
                }

                if (!info.IsChangeTracked)
                {
                    throw new SourceQueryValidationException(scope, $"{label}: change tracking is not enabled on {configuredTrigger.Source}.");
                }

                if (
                    validateMinValidVersion &&
                    targetVersion.CurrentVersion >= 0 &&
                    info.MinValidVersion is { } minValidVersion &&
                    minValidVersion > targetVersion.CurrentVersion
                    )
                {
                    throw new SourceQueryValidationException(
                        scope,
                        $"{label}: change tracking retention on {configuredTrigger.Source} (min valid version {minValidVersion}) no longer covers target version {targetVersion.CurrentVersion}; re-seed the table."
                        );
                }

                var triggerPrimaryKeyColumns = sourceConn
                    .GetColumns(configuredTrigger.Source)
                    .Where(column => column.IsPrimary)
                    .ToArray();

                if (triggerPrimaryKeyColumns.Length == 0)
                {
                    throw new SourceQueryValidationException(scope, $"{label}: table {configuredTrigger.Source} has no primary key columns.");
                }

                var trigger = new SourceQueryTrigger(
                    configuredTrigger.Id,
                    configuredTrigger.Source,
                    configuredTrigger.Query,
                    triggerPrimaryKeyColumns
                    );

                var validationHeader = string.Concat(
                    SqlStatementExtensions.GetChangeSetHeader(
                        syncTable.Source,
                        sourcePrimaryKeyColumns,
                        ChangeSetMode.Empty,
                        -1,
                        useSnapshotIsolation: true
                        ),
                    "\r\n\r\n",
                    SqlStatementExtensions.GetTriggerChangeSetCreateStatement(trigger)
                    );

                // Raw query first for clear errors (unnamed / duplicate / missing key columns) ...
                var names = sourceConn.GetSourceQueryResultColumnNames(
                    validationHeader,
                    configuredTrigger.Query,
                    scope,
                    label,
                    SqlStatementExtensions.TriggerValidationFooter
                    );

                _ = EnsureContainsPrimaryKeyColumns(names, sourcePrimaryKeyColumns, scope, label);

                // ... then exactly as embedded at runtime (derived table: no CTE, ORDER BY or OPTION).
                _ = sourceConn.GetSourceQueryResultColumnNames(
                    validationHeader,
                    SqlStatementExtensions.GetTriggerMappingSelectStatement(trigger, sourcePrimaryKeyColumns),
                    scope,
                    string.Concat(label, " (embedded as derived table: no CTE, ORDER BY or OPTION)"),
                    SqlStatementExtensions.TriggerValidationFooter
                    );

                return trigger;
            }
            )];
    }

    /// <summary>
    /// Validates a target candidate query against the target database: compiles and returns the target primary key columns.
    /// </summary>
    public static void ValidateTargetCandidateQuery(
        this SqlConnection targetConn,
        string scope,
        string targetCandidateQuery,
        Column[] targetPrimaryKeyColumns
        )
    {
        const string label = "SourceQueryTargetCandidateTables";
        var names = targetConn.GetSourceQueryResultColumnNames(null, targetCandidateQuery, scope, label);
        _ = EnsureContainsPrimaryKeyColumns(names, targetPrimaryKeyColumns, scope, label);
    }

    /// <summary>
    /// Ensures query output column names include every primary key column (case-insensitive); extra columns are allowed.
    /// </summary>
    public static string[] EnsureContainsPrimaryKeyColumns(string[] names, Column[] primaryKeyColumns, string scope, string queryLabel)
    {
        var missing = primaryKeyColumns
            .Where(column => !names.Contains(column.Name, StringComparer.OrdinalIgnoreCase))
            .Select(column => column.Name)
            .ToArray();

        if (missing.Length != 0)
        {
            throw new SourceQueryValidationException(
                scope,
                $"{queryLabel}: query must return the primary key columns, missing: {string.Join(", ", missing)}."
                );
        }

        return names;
    }

    internal sealed record TriggerTableInfo
    {
        public bool TableExists { get; init; }
        public bool IsSyncTable { get; init; }
        public bool IsChangeTracked { get; init; }
        public long? MinValidVersion { get; init; }
    }

    /// <summary>
    /// Validates query output column names: at least one, all named, no duplicates (case-insensitive).
    /// </summary>
    public static string[] ValidateResultColumnNames(string[] names, string scope, string queryLabel)
    {
        if (names.Length == 0)
        {
            throw new SourceQueryValidationException(scope, $"{queryLabel} returns no columns.");
        }

        if (names.Any(string.IsNullOrWhiteSpace))
        {
            throw new SourceQueryValidationException(scope, $"{queryLabel}: all query columns must be named (use AS for expressions).");
        }

        var duplicates = names
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicates.Length != 0)
        {
            throw new SourceQueryValidationException(scope, $"{queryLabel}: duplicate query column names: {string.Join(", ", duplicates)}.");
        }

        return names;
    }

    /// <summary>
    /// Returns fully qualified table names that have foreign keys referencing the specified table.
    /// </summary>
    /// <param name="conn">Database connection (typically target).</param>
    /// <param name="tableName">Fully qualified table name to inspect.</param>
    /// <returns>Distinct referencing table names.</returns>
    public static string[] GetReferencingTables(this SqlConnection conn, string tableName)
        => [.. conn.Query<string>(
            commandTimeout: 180,
            param: new { TableName = tableName },
            sql:
            """
            SELECT DISTINCT
                QUOTENAME(OBJECT_SCHEMA_NAME(fk.parent_object_id)) + '.' + QUOTENAME(OBJECT_NAME(fk.parent_object_id))
                FROM sys.foreign_keys fk
                WHERE fk.referenced_object_id = OBJECT_ID(@TableName)
            """
        )];
}
