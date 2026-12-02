using System;
using System.Globalization;
using System.Linq;
using System.Text;
using SqlBulkSyncFunction.Models.Schema;
using SqlBulkSyncFunction.Models.Schema.Export;

namespace SqlBulkSyncFunction.Helpers;

public static class SqlStatementExtensions
{
    public static string GetTableVersionStatement(
        string tableName,
        bool globalChangeTracking,
        Column[] columns
        )
    {
        if (globalChangeTracking)
        {
            return  $"""
                    SELECT  '{tableName}'                                       AS TableName,
                            CHANGE_TRACKING_CURRENT_VERSION()                   AS CurrentVersion,
                            CHANGE_TRACKING_MIN_VALID_VERSION(
                                    ctt.object_id
                            )                                                   AS MinValidVersion,
                            SYSDATETIMEOFFSET()                                 AS Queried

                        FROM sys.change_tracking_tables AS ctt
                        WHERE ctt.object_id = OBJECT_ID('{tableName}')
                    """;
        }

        return string.Format(
            """
            SELECT  '{0}'                                               AS TableName,
                    SYS_CHANGE_VERSION                                  AS CurrentVersion,
                    CHANGE_TRACKING_MIN_VALID_VERSION(
                        OBJECT_ID('{0}')
                    )                                                   AS MinValidVersion,
                    SYSDATETIMEOFFSET()                                 AS Queried
                FROM  CHANGETABLE(VERSION  {0}, ({1}), ({1})) as t
            """,
            tableName,
            string.Join(
                ",",
                columns
                    .Where(column => column.IsPrimary)
                    .Select(column => column.QuoteName)
                )
            );
    }

    /// <summary>
    /// Builds a version row using Unix epoch milliseconds from the source database clock (no change tracking).
    /// </summary>
    public static string GetUnixEpochMillisecondsVersionStatement(string tableName)
        => $"""
            SELECT  '{tableName}' AS TableName,
                    DATEDIFF_BIG(
                        MILLISECOND,
                        '1970-01-01T00:00:00+00:00',
                        SWITCHOFFSET(SYSDATETIMEOFFSET(), '+00:00')
                    ) AS CurrentVersion,
                    CAST(0 AS bigint) AS MinValidVersion,
                    SYSDATETIMEOFFSET() AS Queried
            """;

    /// <summary>
    /// Builds a query that aggregates <c>CHANGETABLE</c> rows by <c>SYS_CHANGE_OPERATION</c>,
    /// producing <c>Updated</c>, <c>Inserted</c>, and <c>Deleted</c> counts (one row per table).
    /// Pass <c>@FromVersion</c> as <c>NULL</c> when no row exists in <c>sync.TableVersion</c> (never synced).
    /// </summary>
    /// <param name="sourceTableName">Fully qualified source table name (e.g. <c>[dbo].[MyTable]</c>).</param>
    public static string GetChangeTrackingOperationCountsSelectStatement(string sourceTableName)
        => $"""
            SELECT  ISNULL(SUM(CASE WHEN ct.SYS_CHANGE_OPERATION = N'U' THEN 1 ELSE 0 END), 0) AS Updated,
                    ISNULL(SUM(CASE WHEN ct.SYS_CHANGE_OPERATION = N'I' THEN 1 ELSE 0 END), 0) AS Inserted,
                    ISNULL(SUM(CASE WHEN ct.SYS_CHANGE_OPERATION = N'D' THEN 1 ELSE 0 END), 0) AS Deleted
                FROM CHANGETABLE(CHANGES {sourceTableName}, @FromVersion) AS ct
            """;

    /// <summary>
    /// Builds a query that returns only primary key values and operation code for each changed row from
    /// <c>CHANGETABLE(CHANGES ...)</c>. Result includes one row per change with operation in <c>Operation</c>.
    /// </summary>
    /// <param name="sourceTableName">Fully qualified source table name (e.g. <c>[dbo].[MyTable]</c>).</param>
    /// <param name="columns">Source table columns used to select primary key fields.</param>
    public static string GetChangeTrackingPrimaryKeyDetailsSelectStatement(string sourceTableName, Column[] columns)
    {
        var primaryColumns = columns
            .Where(column => column.IsPrimary)
            .Select(column => string.Concat("ct.", column.QuoteName, " AS ", column.QuoteName))
            .ToArray();

        if (primaryColumns.Length == 0)
        {
            throw new Exception($"Missing primary key columns for table {sourceTableName}.");
        }

        return $"""
            SELECT  ct.SYS_CHANGE_OPERATION AS Operation,
                    {string.Join(",\r\n        ", primaryColumns)}
                FROM CHANGETABLE(CHANGES {sourceTableName}, @FromVersion) AS ct
            """;
    }

    /// <summary>
    /// Builds a query that returns every change in the version range with <c>SYS_CHANGE_OPERATION</c> as <c>changeOperation</c> (<c>I</c>/<c>U</c>/<c>D</c>)
    /// and primary key columns aliased as <c>pk_c0</c>..<c>pk_cN</c> (same order as <paramref name="primaryKeyColumns"/>).
    /// </summary>
    /// <param name="sourceTableName">Fully qualified source table name.</param>
    /// <param name="primaryKeyColumns">Primary key columns in a stable order.</param>
    /// <returns>Parameterized SQL using <c>@FromVersion</c>.</returns>
    public static string GetChangeTrackingExportChangeOperationAndPrimaryKeysSelectStatement(
        string sourceTableName,
        Column[] primaryKeyColumns
        )
    {
        if (primaryKeyColumns.Length == 0)
        {
            throw new InvalidOperationException($"Missing primary key columns for table {sourceTableName}.");
        }

        var pkAliases = string.Join(
            ",\r\n        ",
            primaryKeyColumns.Select(
                (column, index) => string.Concat("ct.", column.QuoteName, " AS [pk_c", index.ToString(CultureInfo.InvariantCulture), "]")
            )
        );

        return $"""
            SELECT  CAST(ct.SYS_CHANGE_OPERATION AS NVARCHAR(1)) AS [changeOperation],
                    {pkAliases}
                FROM CHANGETABLE(CHANGES {sourceTableName}, @FromVersion) AS ct
            """;
    }

    /// <summary>
    /// Builds a query for one export segment: insert/update rows join the live table for full column values;
    /// delete rows return primary key columns from <c>CHANGETABLE</c> only.
    /// <c>SYS_CHANGE_OPERATION</c> is not projected (segment already implies I/U/D) to reduce payload size.
    /// </summary>
    /// <param name="sourceTableName">Fully qualified source table name.</param>
    /// <param name="columns">Source columns (explicit list; no <c>*</c>).</param>
    /// <param name="segment">Which change operation to return.</param>
    /// <returns>Parameterized SQL using <c>@FromVersion</c>.</returns>
    public static string GetChangeTrackingExportSegmentSelectStatement(
        string sourceTableName,
        Column[] columns,
        SchemaTrackingExportSegment segment
        )
    {
        var primaryKeyColumns = columns.Where(column => column.IsPrimary).ToArray();
        if (primaryKeyColumns.Length == 0)
        {
            throw new InvalidOperationException($"Missing primary key columns for table {sourceTableName}.");
        }

        var operationFilter = segment switch
        {
            SchemaTrackingExportSegment.Updated => "N'U'",
            SchemaTrackingExportSegment.Inserted => "N'I'",
            SchemaTrackingExportSegment.Deleted => "N'D'",
            _ => throw new ArgumentOutOfRangeException(nameof(segment))
        };

        if (segment == SchemaTrackingExportSegment.Deleted)
        {
            var primarySelect = string.Join(
                ",\r\n        ",
                primaryKeyColumns.Select(column => string.Concat("ct.", column.QuoteName, " AS ", column.QuoteName))
            );

            return $"""
                SELECT  {primarySelect}
                    FROM CHANGETABLE(CHANGES {sourceTableName}, @FromVersion) AS ct
                    WHERE ct.SYS_CHANGE_OPERATION = {operationFilter}
                """;
        }

        var pkJoin = string.Join(
            " AND\r\n        ",
            primaryKeyColumns.Select(
                column => string.Concat("ct.", column.QuoteName, " = t.", column.QuoteName)
            )
        );

        var tableColumns = string.Join(
            ",\r\n        ",
            columns.Select(column => string.Concat("t.", column.QuoteName, " AS ", column.QuoteName))
        );

        return $"""
            SELECT  {tableColumns}
                FROM CHANGETABLE(CHANGES {sourceTableName}, @FromVersion) AS ct
                    INNER JOIN {sourceTableName} AS t ON {pkJoin}
                WHERE ct.SYS_CHANGE_OPERATION = {operationFilter}
            """;
    }

    public static string GetDropStatement(this string tableName)
        =>  $"""
            IF OBJECT_ID('{tableName}') IS NOT NULL
            BEGIN
                DROP TABLE {tableName}
            END
            """;

    public static string GetNewOrUpdatedMergeStatement(this TableSchema tableSchema, bool disableTargetIdentityInsert, bool disableConstraintCheck)
    {
        var identityInsert = !disableTargetIdentityInsert && tableSchema.Columns.Any(column => column.IsIdentity);
        var updatableColumns = tableSchema.Columns
            .Where(column => !column.IsPrimary && !column.IsIdentity)
            .ToArray();
        var whenMatchedBlock = updatableColumns.Length == 0
            ? string.Empty
            : string.Format(
                """
                WHEN MATCHED
                    THEN UPDATE
                        SET {0}
                """,
                string.Join(
                    ",\r\n            ",
                    updatableColumns
                        .Select(
                            column => string.Concat(
                                    column.QuoteName,
                                    " = source.",
                                    column.QuoteName
                                )
                        )
                    )
                );
        var statement = string.Format(
            """
            {0}
            {1}

            MERGE {2} AS target
            USING {3} AS source
            ON {4}
            WHEN NOT MATCHED BY TARGET
                THEN INSERT (
                    {5}
                ) VALUES (
                    {6}
                )
            {7}
            {8};

            SELECT @@ROWCOUNT AS [RowCount];

            {9}
            {10}
            """,
            (
                disableConstraintCheck
                    ? $"ALTER TABLE {tableSchema.TargetTableName} NOCHECK CONSTRAINT ALL;"
                    : string.Empty
                ),
            (
                identityInsert
                    ? $"SET IDENTITY_INSERT {tableSchema.TargetTableName} ON;"
                    : string.Empty
                ),
            tableSchema.TargetTableName,
            tableSchema.SyncNewOrUpdatedTableName,
            string.Join(
                " AND\r\n        ",
                tableSchema
                    .Columns
                        .Where(column => column.IsPrimary)
                        .Select(
                            column => string.Concat(
                                "target.",
                                column.QuoteName,
                                " = source.",
                                column.QuoteName
                                )
                            )
            ),
            string.Join(
                ",\r\n        ",
                tableSchema.Columns.Select(column => column.QuoteName)
            ),
            string.Join(
                ",\r\n        ",
                tableSchema.Columns.Select(column => string.Concat("source.", column.QuoteName))
            ),
            (
                (tableSchema.TargetVersion.CurrentVersion < 0)
                    ? string.Empty
                        //"""

                        //WHEN NOT MATCHED BY SOURCE
                        //    THEN DELETE
                        //"""
                    : string.Empty
            ),
            whenMatchedBlock,
            (
                identityInsert
                    ? $"SET IDENTITY_INSERT {tableSchema.TargetTableName} OFF;"
                    : string.Empty
                ),
            (
                disableConstraintCheck
                    ? $"ALTER TABLE {tableSchema.TargetTableName} CHECK CONSTRAINT ALL;"
                    : string.Empty
                )
            );
        return statement;
    }

    /// <summary>
    /// Full-sync reconcile batch: delete orphans, move new rows from staging into target, update changed matches.
    /// Staging is the full source snapshot in <see cref="TableSchema.SyncNewOrUpdatedTableName"/>.
    /// </summary>
    public static string GetFullSyncReconcileStatement(this TableSchema tableSchema, bool disableTargetIdentityInsert, bool disableConstraintCheck)
    {
        var identityInsert = !disableTargetIdentityInsert && tableSchema.Columns.Any(column => column.IsIdentity);
        var primaryColumns = tableSchema.Columns.Where(column => column.IsPrimary).ToArray();
        var updatableColumns = tableSchema.Columns
            .Where(column => !column.IsPrimary && !column.IsIdentity)
            .ToArray();

        var pkJoin = string.Join(
            " AND\r\n        ",
            primaryColumns.Select(
                column => string.Concat(
                    "target.",
                    column.QuoteName,
                    " = source.",
                    column.QuoteName
                )
            )
        );

        var stagingPkIsNull = string.Join(
            " AND\r\n        ",
            primaryColumns.Select(column => string.Concat("source.", column.QuoteName, " IS NULL"))
        );

        var targetPkIsNull = string.Join(
            " AND\r\n        ",
            primaryColumns.Select(column => string.Concat("target.", column.QuoteName, " IS NULL"))
        );

        var columnList = string.Join(
            ",\r\n        ",
            tableSchema.Columns.Select(column => column.QuoteName)
        );

        var deletedColumnList = string.Join(
            ",\r\n        ",
            tableSchema.Columns.Select(column => string.Concat("DELETED.", column.QuoteName))
        );

        var updateSet = updatableColumns.Length == 0
            ? null
            : string.Join(
                ",\r\n            ",
                updatableColumns.Select(
                    column => string.Concat(
                        "target.",
                        column.QuoteName,
                        " = source.",
                        column.QuoteName
                    )
                )
            );

        var changeFilter = updatableColumns.Length == 0
            ? null
            : string.Join(
                "\r\n            OR ",
                updatableColumns.Select(column => NullSafeInequality("target", "source", column.QuoteName))
            );

        var updateStatement = updateSet is null
            ? """
            DECLARE @UpdatedCount int = 0;
            """
            : $"""
            UPDATE target
                SET {updateSet}
                FROM {tableSchema.TargetTableName} AS target
                    INNER JOIN {tableSchema.SyncNewOrUpdatedTableName} AS source ON
                        {pkJoin}
                WHERE {changeFilter};

            DECLARE @UpdatedCount int = @@ROWCOUNT;
            """;

        return $"""
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;

            {(disableConstraintCheck ? $"ALTER TABLE {tableSchema.TargetTableName} NOCHECK CONSTRAINT ALL;" : string.Empty)}
            {(identityInsert ? $"SET IDENTITY_INSERT {tableSchema.TargetTableName} ON;" : string.Empty)}

            DELETE target
                FROM {tableSchema.TargetTableName} AS target
                    LEFT JOIN {tableSchema.SyncNewOrUpdatedTableName} AS source ON
                        {pkJoin}
                WHERE {stagingPkIsNull};

            DECLARE @DeletedCount int = @@ROWCOUNT;

            DELETE source
            OUTPUT
                {deletedColumnList}
            INTO {tableSchema.TargetTableName} (
                {columnList}
            )
                FROM {tableSchema.SyncNewOrUpdatedTableName} AS source
                    LEFT JOIN {tableSchema.TargetTableName} AS target ON
                        {pkJoin}
                WHERE {targetPkIsNull};

            DECLARE @InsertedCount int = @@ROWCOUNT;

            {updateStatement}

            {(identityInsert ? $"SET IDENTITY_INSERT {tableSchema.TargetTableName} OFF;" : string.Empty)}
            {(disableConstraintCheck ? $"ALTER TABLE {tableSchema.TargetTableName} CHECK CONSTRAINT ALL;" : string.Empty)}

            COMMIT TRANSACTION;

            SELECT @DeletedCount AS Deleted, @InsertedCount AS Inserted, @UpdatedCount AS Updated;
            """;
    }

    private static string NullSafeInequality(string leftAlias, string rightAlias, string quoteName)
        => $"({leftAlias}.{quoteName} <> {rightAlias}.{quoteName} OR ({leftAlias}.{quoteName} IS NULL AND {rightAlias}.{quoteName} IS NOT NULL) OR ({leftAlias}.{quoteName} IS NOT NULL AND {rightAlias}.{quoteName} IS NULL))";

    public static string GetDeleteStatement(this TableSchema tableSchema)
    {
        var statement = string.Format(
            """
            DELETE FROM target
            FROM {0} source
                INNER JOIN {1} target ON    {2}
            SELECT @@ROWCOUNT AS [RowCount]
            """,
            tableSchema.SyncDeletedTableName,
            tableSchema.TargetTableName,
            string.Join(
                " AND\r\n                                ",
                tableSchema.Columns.Where(column => column.IsPrimary).Select(
                    column => string.Concat(
                        "target.",
                        column.QuoteName,
                        " = source.",
                        column.QuoteName
                        )
                    )
                )
            );

        return statement;
    }

    public static string GetCreateNewOrUpdatedSyncTableStatement(this TableSchema tableSchema)
    {
        var statement = string.Format(
            """

            CREATE TABLE {0}(
                {1},
                CONSTRAINT [PK_{3}] PRIMARY KEY CLUSTERED
                (
                    {2}
                )
            )
            """,
            tableSchema.SyncNewOrUpdatedTableName,
            string.Join(
                ",\r\n    ",
                tableSchema.Columns.Select(
                    column => string.Join(
                        ' ',
                        column.QuoteName,
                        column.Type,
                        !string.IsNullOrEmpty(column.Collation) ? "COLLATE " + column.Collation : "",
                        column.IsNullable ? "NULL" : "NOT NULL"
                        )
                    )
                ),
            string.Join(
                ",\r\n    ",
                tableSchema.Columns
                    .Where(column => column.IsPrimary)
                    .Select(
                        column => column.QuoteName
                    )
                ),
            Guid.CreateVersion7()
            );
        return statement;
    }

    public static string GetCreateDeletedSyncTableStatement(this TableSchema tableSchema)
    {
        var statement = string.Format(
            """

            CREATE TABLE {0}(
                {1},
                CONSTRAINT [PK_{2}] PRIMARY KEY CLUSTERED
                (
                    {3}
                )
            )
            """,
            tableSchema.SyncDeletedTableName,
            string.Join(
                ",\r\n    ",
                tableSchema.Columns
                    .Where(column => column.IsPrimary)
                    .Select(
                    column => string.Join(
                        ' ',
                        column.QuoteName,
                        column.Type,
                        !string.IsNullOrEmpty(column.Collation) ? "COLLATE " + column.Collation : "",
                        column.IsNullable ? "NULL" : "NOT NULL"
                        )
                    )
                ),
            Guid.CreateVersion7(),
            string.Join(
                ",\r\n    ",
                tableSchema.Columns
                    .Where(column => column.IsPrimary)
                    .Select(
                        column => column.QuoteName
                    )
                )
            );
        return statement;
    }

    public static string GetDeletedAtSourceSelectStatement(this TableSchema tableSchema)
    {
        if (tableSchema.Columns == null || tableSchema.Columns.Length == 0)
        {
            throw new Exception(
                $"Columns for table {tableSchema.SourceTableName} missing ({tableSchema.Columns?.Length ?? -1})."
                );
        }

        var primaryKeyColumns = tableSchema.Columns
            .Where(column => column.IsPrimary)
            .ToArray();

        if (tableSchema.TargetVersion.CurrentVersion < 0)
        {
            return string.Format(
                """
                SELECT  TOP 0 {0}
                    FROM {1} WITH(NOLOCK)
                """,
                string.Join(
                    ",\r\n        ",
                    primaryKeyColumns.Select(column => column.QuoteName)
                    )
                ,
                tableSchema.SourceTableName
                );
        }

        return string.Format(
            """
            SELECT  {0}
                FROM CHANGETABLE(CHANGES {1}, {2}) ct
                WHERE ct.SYS_CHANGE_OPERATION = 'D'
                {3}
            """,
            string.Join(
                ",\r\n        ",
                tableSchema.Columns
                .Where(column => column.IsPrimary)
                .Select(column => string.Concat("ct.", column.QuoteName))
                ),
            tableSchema.SourceTableName,
            tableSchema.TargetVersion.CurrentVersion,
            tableSchema.IdentityPrimaryKeyOrderBy("ct.")
            );
    }

    /// <summary>
    /// Orders identity primary-key columns ascending so bulk copy order hints match the clustered key.
    /// </summary>
    private static string IdentityPrimaryKeyOrderBy(this TableSchema tableSchema, string qualifier)
    {
        var orderColumns = tableSchema.Columns
            .Where(column => column.IsPrimary && column.IsIdentity)
            .Select(column => string.Concat(qualifier, column.QuoteName, " ASC"))
            .ToArray();

        return orderColumns.Length == 0
            ? string.Empty
            : string.Concat("ORDER BY ", string.Join(",\r\n        ", orderColumns));
    }

    public static string GetSourceSelectAllStatement(this TableSchema tableSchema)
        => string.Format(
            """
            SELECT  {0}
                FROM {1}{2}
                {3}
            """,
            string.Join(
                ",\r\n        ",
                tableSchema.Columns.Select(column => column.QuoteName)
            ),
            tableSchema.SourceTableName,
            tableSchema.UseSnapshotIsolationSeed ? string.Empty : " WITH(NOLOCK)",
            tableSchema.Columns.Any(column => column.IsPrimary && column.IsIdentity)
                ? string.Concat(
                    "ORDER BY ",
                    string.Join(
                        ",\r\n        ",
                        tableSchema.Columns
                            .Where(column => column.IsPrimary && column.IsIdentity)
                            .Select(column => string.Concat(column.QuoteName, " ASC"))
                    ),
                    "\r\nOPTION (MAXDOP 1)"
                )
                : string.Empty
        );

    public static string GetNewOrUpdatedAtSourceSelectStatement(this TableSchema tableSchema)
    {
        if (tableSchema.Columns == null || tableSchema.Columns.Length == 0)
        {
            throw new Exception(
                $"Columns for table {tableSchema.SourceTableName} missing ({tableSchema.Columns?.Length ?? -1})."
                );
        }

        var statement = (tableSchema.TargetVersion.CurrentVersion < 0)
            ? tableSchema.GetSourceSelectAllStatement()
            : string.Format(
                """
                SELECT  {0}
                    FROM CHANGETABLE(CHANGES {1}, {2}) ct
                        INNER JOIN {1} t WITH(NOLOCK) ON {3}
                    {4}
                """,
                string.Join(
                    ",\r\n        ",
                    tableSchema.Columns.Select(column => string.Concat("t.", column.QuoteName))
                    ),
                tableSchema.SourceTableName,
                tableSchema.TargetVersion.CurrentVersion,
                string.Join(
                    " AND\r\n        ",
                    tableSchema.Columns.Where(column => column.IsPrimary).Select(
                        column => string.Concat(
                            "t.",
                            column.QuoteName,
                            " = ct.",
                            column.QuoteName
                            )
                        )
                    ),
                tableSchema.IdentityPrimaryKeyOrderBy("t.")
                );
        return statement;
    }

    /// <summary>
    /// Builds the SQL batch used to clear the target table during seed operations.
    /// Uses TRUNCATE when safe; otherwise DELETE with NOCHECK on referencing tables and optional identity reseed.
    /// </summary>
    /// <param name="tableSchema">Target table schema.</param>
    /// <param name="useDeleteInsteadOfTruncate">When true, use DELETE instead of TRUNCATE.</param>
    /// <param name="referencingTables">Tables with foreign keys referencing the target.</param>
    /// <returns>SQL batch to clear the target table.</returns>
    public static string GetClearTargetTableStatement(
        this TableSchema tableSchema,
        bool useDeleteInsteadOfTruncate,
        string[] referencingTables
        )
    {
        if (!useDeleteInsteadOfTruncate)
        {
            return string.Concat("TRUNCATE TABLE ", tableSchema.TargetTableName);
        }

        var statement = new StringBuilder();

        foreach (var referencingTable in referencingTables)
        {
            _ = statement.AppendLine(FormattableString.Invariant($"ALTER TABLE {referencingTable} NOCHECK CONSTRAINT ALL;"));
        }

        _ = statement.AppendLine(FormattableString.Invariant($"DELETE FROM {tableSchema.TargetTableName};"));

        if (tableSchema.ReseedTargetIdentityAfterClear && tableSchema.Columns.Any(column => column.IsIdentity))
        {
            _ = statement.AppendLine(FormattableString.Invariant($"DBCC CHECKIDENT ('{tableSchema.TargetTableName}', RESEED, 0);"));
        }

        foreach (var referencingTable in referencingTables)
        {
            _ = statement.AppendLine(FormattableString.Invariant($"ALTER TABLE {referencingTable} CHECK CONSTRAINT ALL;"));
        }

        return statement.ToString();
    }

    /// <summary>
    /// Name of the session temp table holding changed source primary keys, available to configured source queries.
    /// </summary>
    public const string ChangeSetTableName = "#ChangeSet";

    /// <summary>
    /// Footer for source-query batches; drops <see cref="ChangeSetTableName"/>.
    /// </summary>
    public const string ChangeSetFooter = "DROP TABLE IF EXISTS #ChangeSet;";

    /// <summary>
    /// Builds the header batch that (re)creates <see cref="ChangeSetTableName"/> with source primary key columns
    /// (clustered primary key, explicit collation) plus <c>SYS_CHANGE_OPERATION</c>, and populates it according to <paramref name="mode"/>.
    /// </summary>
    /// <param name="sourceTableName">Fully qualified source table name.</param>
    /// <param name="sourcePrimaryKeyColumns">Source primary key columns.</param>
    /// <param name="mode">How the change set is populated.</param>
    /// <param name="fromVersion">Change tracking version to read changes from (used by <see cref="ChangeSetMode.Changes"/>).</param>
    /// <param name="useSnapshotIsolation">When false, <see cref="ChangeSetMode.All"/> reads the source <c>WITH(NOLOCK)</c>.</param>
    /// <param name="triggers">
    /// Optional trigger tables (<see cref="ChangeSetMode.Changes"/> only): their changed keys are mapped to source keys and added with operation <c>T</c>.
    /// </param>
    /// <param name="includeTargetCandidates">
    /// When true (<see cref="ChangeSetMode.Changes"/> only), keys in <see cref="TargetCandidatesTableName"/> are added with operation <c>C</c>.
    /// </param>
    public static string GetChangeSetHeader(
        string sourceTableName,
        Column[] sourcePrimaryKeyColumns,
        ChangeSetMode mode,
        long fromVersion,
        bool useSnapshotIsolation,
        SourceQueryTrigger[] triggers = null,
        bool includeTargetCandidates = false
        )
    {
        if (sourcePrimaryKeyColumns == null || sourcePrimaryKeyColumns.Length == 0)
        {
            throw new InvalidOperationException($"Missing primary key columns for table {sourceTableName}.");
        }

        var columnDefinitions = GetKeyColumnDefinitions(sourcePrimaryKeyColumns);

        var primaryKeyList = GetQuotedColumnList(sourcePrimaryKeyColumns);

        var createStatement = $"""
            DROP TABLE IF EXISTS #ChangeSet;

            CREATE TABLE #ChangeSet(
                {columnDefinitions},
                [SYS_CHANGE_OPERATION] nchar(1) NOT NULL,
                PRIMARY KEY CLUSTERED ({primaryKeyList})
            );
            """;

        var insertStatement = mode switch
        {
            ChangeSetMode.Empty => string.Empty,
            ChangeSetMode.Changes => $"""
                INSERT INTO #ChangeSet ({primaryKeyList}, [SYS_CHANGE_OPERATION])
                    SELECT  {string.Join(", ", sourcePrimaryKeyColumns.Select(column => string.Concat("ct.", column.QuoteName)))},
                            ct.SYS_CHANGE_OPERATION
                        FROM CHANGETABLE(CHANGES {sourceTableName}, {fromVersion.ToString(CultureInfo.InvariantCulture)}) AS ct
                        WHERE ct.SYS_CHANGE_OPERATION <> N'D';
                """,
            ChangeSetMode.All => $"""
                INSERT INTO #ChangeSet ({primaryKeyList}, [SYS_CHANGE_OPERATION])
                    SELECT  {primaryKeyList},
                            N'I'
                        FROM {sourceTableName}{(useSnapshotIsolation ? string.Empty : " WITH(NOLOCK)")};
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        var header = string.Concat(createStatement, "\r\n", insertStatement);

        if (mode != ChangeSetMode.Changes || ((triggers == null || triggers.Length == 0) && !includeTargetCandidates))
        {
            return header;
        }

        var builder = new StringBuilder(header);

        // Each trigger runs in its own sp_executesql scope: a batch may only contain one CREATE TABLE per temp table name,
        // and #ChangeSet created by this (outer) batch is visible to the nested scope.
        foreach (var trigger in triggers ?? [])
        {
            _ = builder
                .Append("\r\n\r\n-- Trigger ")
                .Append(trigger.Id)
                .Append(": ")
                .Append(trigger.SourceTableName)
                .Append("\r\nEXEC sys.sp_executesql N'")
                .Append(
                    string.Concat(
                        GetTriggerChangeSetCreateStatement(trigger),
                        "\r\n\r\n",
                        GetTriggerChangeSetStatement(trigger, sourcePrimaryKeyColumns, fromVersion)
                        )
                        .Replace("'", "''", StringComparison.Ordinal)
                    )
                .Append("';");
        }

        if (includeTargetCandidates)
        {
            _ = builder
                .Append("\r\n\r\n")
                .Append(GetTargetCandidatesChangeSetStatement(sourcePrimaryKeyColumns));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Session temp table holding a trigger table's changed keys while its mapping query runs.
    /// </summary>
    public const string TriggerChangeSetTableName = "#TriggerChangeSet";

    /// <summary>
    /// Session temp table holding target candidate keys (loaded from the target before the source query runs).
    /// </summary>
    public const string TargetCandidatesTableName = "#TargetCandidates";

    /// <summary>
    /// Footer for source-query batches of tables with triggers / target candidates; drops <see cref="ChangeSetTableName"/> and <see cref="TargetCandidatesTableName"/>.
    /// </summary>
    public const string ExtendedChangeSetFooter = "DROP TABLE IF EXISTS #ChangeSet;\r\nDROP TABLE IF EXISTS #TargetCandidates;";

    /// <summary>
    /// Footer used after validating a trigger mapping query; drops <see cref="ChangeSetTableName"/> and <see cref="TriggerChangeSetTableName"/>.
    /// </summary>
    public const string TriggerValidationFooter = "DROP TABLE IF EXISTS #ChangeSet;\r\nDROP TABLE IF EXISTS #TriggerChangeSet;";

    private static string GetKeyColumnDefinitions(Column[] primaryKeyColumns)
        => string.Join(
            ",\r\n    ",
            primaryKeyColumns.Select(
                column => string.Join(
                    ' ',
                    column.QuoteName,
                    column.Type,
                    !string.IsNullOrEmpty(column.Collation) ? "COLLATE " + column.Collation : "",
                    "NOT NULL"
                    )
                )
            );

    private static string GetQuotedColumnList(Column[] columns, string qualifier = null)
        => string.Join(
            ", ",
            columns.Select(column => string.Concat(qualifier, column.QuoteName))
            );

    private static string GetKeyEquality(Column[] primaryKeyColumns, string leftAlias, string rightAlias)
        => string.Join(
            " AND ",
            primaryKeyColumns.Select(column => string.Concat(leftAlias, ".", column.QuoteName, " = ", rightAlias, ".", column.QuoteName))
            );

    /// <summary>
    /// Trims trailing whitespace and statement terminators so a query can be embedded as a derived table.
    /// </summary>
    private static string TrimQuery(string query)
        => query.TrimEnd().TrimEnd(';').TrimEnd();

    /// <summary>
    /// (Re)creates an empty <see cref="TriggerChangeSetTableName"/> with the trigger table's primary key columns plus <c>SYS_CHANGE_OPERATION</c>.
    /// </summary>
    public static string GetTriggerChangeSetCreateStatement(SourceQueryTrigger trigger)
    {
        if (trigger.PrimaryKeyColumns == null || trigger.PrimaryKeyColumns.Length == 0)
        {
            throw new InvalidOperationException($"Missing primary key columns for trigger table {trigger.SourceTableName}.");
        }

        return $"""
            DROP TABLE IF EXISTS #TriggerChangeSet;

            CREATE TABLE #TriggerChangeSet(
                {GetKeyColumnDefinitions(trigger.PrimaryKeyColumns)},
                [SYS_CHANGE_OPERATION] nchar(1) NOT NULL,
                PRIMARY KEY CLUSTERED ({GetQuotedColumnList(trigger.PrimaryKeyColumns)})
            );
            """;
    }

    /// <summary>
    /// Fills <see cref="TriggerChangeSetTableName"/> with every changed trigger key (all operations) and, only when there are changes,
    /// adds the keys returned by the trigger mapping query to <see cref="ChangeSetTableName"/> with operation <c>T</c>.
    /// </summary>
    public static string GetTriggerChangeSetStatement(SourceQueryTrigger trigger, Column[] sourcePrimaryKeyColumns, long fromVersion)
    {
        var triggerKeyList = GetQuotedColumnList(trigger.PrimaryKeyColumns);
        var notNull = string.Join(
            " AND ",
            sourcePrimaryKeyColumns.Select(column => string.Concat("m.", column.QuoteName, " IS NOT NULL"))
            );

        return $"""
            INSERT INTO #TriggerChangeSet ({triggerKeyList}, [SYS_CHANGE_OPERATION])
                SELECT  {GetQuotedColumnList(trigger.PrimaryKeyColumns, "ct.")},
                        ct.SYS_CHANGE_OPERATION
                    FROM CHANGETABLE(CHANGES {trigger.SourceTableName}, {fromVersion.ToString(CultureInfo.InvariantCulture)}) AS ct;

            IF @@ROWCOUNT > 0
            INSERT INTO #ChangeSet ({GetQuotedColumnList(sourcePrimaryKeyColumns)}, [SYS_CHANGE_OPERATION])
                SELECT  {GetQuotedColumnList(sourcePrimaryKeyColumns, "m.")},
                        N'T'
                    FROM (
            {GetTriggerMappingSelectStatement(trigger, sourcePrimaryKeyColumns)}
                    ) AS m
                    WHERE   {notNull} AND
                            NOT EXISTS (
                                SELECT 1
                                    FROM #ChangeSet AS cs
                                    WHERE {GetKeyEquality(sourcePrimaryKeyColumns, "cs", "m")}
                            );

            DROP TABLE #TriggerChangeSet;
            """;
    }

    /// <summary>
    /// The trigger mapping query exactly as embedded at runtime (a derived table projecting the synced table's source primary key);
    /// also compiled during validation so a mapping query that can't be embedded (CTE, <c>ORDER BY</c>, <c>OPTION</c>, missing key) fails up front.
    /// </summary>
    public static string GetTriggerMappingSelectStatement(SourceQueryTrigger trigger, Column[] sourcePrimaryKeyColumns)
        => $"""
            SELECT  DISTINCT {GetQuotedColumnList(sourcePrimaryKeyColumns, "q.")}
                FROM (
            {TrimQuery(trigger.Query)}
                ) AS q
            """;

    /// <summary>
    /// Adds keys from <see cref="TargetCandidatesTableName"/> to <see cref="ChangeSetTableName"/> with operation <c>C</c>.
    /// </summary>
    public static string GetTargetCandidatesChangeSetStatement(Column[] sourcePrimaryKeyColumns)
        => $"""
            INSERT INTO #ChangeSet ({GetQuotedColumnList(sourcePrimaryKeyColumns)}, [SYS_CHANGE_OPERATION])
                SELECT  {GetQuotedColumnList(sourcePrimaryKeyColumns, "tc.")},
                        N'C'
                    FROM #TargetCandidates AS tc
                    WHERE NOT EXISTS (
                        SELECT 1
                            FROM #ChangeSet AS cs
                            WHERE {GetKeyEquality(sourcePrimaryKeyColumns, "cs", "tc")}
                    );
            """;

    /// <summary>
    /// (Re)creates <see cref="TargetCandidatesTableName"/> on the source session with the source primary key columns
    /// (duplicate candidate keys are ignored).
    /// </summary>
    public static string GetCreateTargetCandidatesStatement(Column[] sourcePrimaryKeyColumns)
        => $"""
            DROP TABLE IF EXISTS #TargetCandidates;

            CREATE TABLE #TargetCandidates(
                {GetKeyColumnDefinitions(sourcePrimaryKeyColumns)},
                PRIMARY KEY CLUSTERED ({GetQuotedColumnList(sourcePrimaryKeyColumns)}) WITH (IGNORE_DUP_KEY = ON)
            );
            """;

    /// <summary>
    /// Incremental source query for tables with triggers and/or target candidates: change set of own inserted/updated keys,
    /// trigger keys and candidate keys, then the configured query. No footer: <see cref="ChangeSetTableName"/> is kept on the
    /// session for <see cref="GetExtendedSourceQueryDeletedSelectStatement"/>, which drops it.
    /// </summary>
    public static string GetExtendedSourceQueryNewOrUpdatedStatement(this TableSchema tableSchema)
        => string.Concat(
            GetChangeSetHeader(
                tableSchema.SourceTableName,
                tableSchema.SourcePrimaryKeyColumns,
                ChangeSetMode.Changes,
                tableSchema.TargetVersion.CurrentVersion,
                useSnapshotIsolation: false,
                tableSchema.SourceQueryTriggers,
                tableSchema.UseTargetCandidates
                ),
            "\r\n\r\n",
            tableSchema.SourceQuery,
            "\r\n;"
            );

    /// <summary>
    /// Deleted keys for tables with triggers and/or target candidates: every key in <see cref="ChangeSetTableName"/>
    /// (own changes, trigger and candidate keys) plus own deletes; keys not re-selected by the query are deleted from the target.
    /// Ends with <see cref="ExtendedChangeSetFooter"/>.
    /// </summary>
    public static string GetExtendedSourceQueryDeletedSelectStatement(this TableSchema tableSchema)
    {
        var targetPrimaryKeyColumns = tableSchema.Columns.Where(column => column.IsPrimary).ToArray();

        string Select(string alias)
            => string.Join(
                ",\r\n        ",
                targetPrimaryKeyColumns.Select(
                    targetColumn => string.Concat(
                        alias,
                        ".",
                        tableSchema.SourcePrimaryKeyColumns
                            .First(sourceColumn => StringComparer.OrdinalIgnoreCase.Equals(sourceColumn.Name, targetColumn.Name))
                            .QuoteName,
                        " AS ",
                        targetColumn.QuoteName
                        )
                    )
                );

        return $"""
            SELECT  {Select("cs")}
                FROM #ChangeSet AS cs
            UNION
            SELECT  {Select("ct")}
                FROM CHANGETABLE(CHANGES {tableSchema.SourceTableName}, {tableSchema.TargetVersion.CurrentVersion.ToString(CultureInfo.InvariantCulture)}) AS ct
                WHERE ct.SYS_CHANGE_OPERATION = N'D'
            ;

            {ExtendedChangeSetFooter}
            """;
    }

    /// <summary>
    /// Wraps a configured source query with the <see cref="ChangeSetTableName"/> header and footer.
    /// </summary>
    public static string WrapSourceQuery(string header, string sourceQuery)
        => string.Concat(
            header,
            "\r\n\r\n",
            sourceQuery,
            "\r\n;\r\n\r\n",
            ChangeSetFooter
            );

    /// <summary>
    /// Incremental (change tracking) source query: change set of inserted/updated keys since target version, then the configured query.
    /// </summary>
    public static string GetSourceQueryNewOrUpdatedStatement(this TableSchema tableSchema)
        => WrapSourceQuery(
            GetChangeSetHeader(
                tableSchema.SourceTableName,
                tableSchema.SourcePrimaryKeyColumns,
                ChangeSetMode.Changes,
                tableSchema.TargetVersion.CurrentVersion,
                useSnapshotIsolation: false
                ),
            tableSchema.SourceQuery
            );

    /// <summary>
    /// Seed / full-load source query: the configured seed query as-is, or the configured query over a change set of all source keys.
    /// </summary>
    public static string GetSourceQuerySelectAllStatement(this TableSchema tableSchema, bool useSnapshotIsolation)
        => tableSchema.SeedSourceQuery is { } seedSourceQuery
            ? seedSourceQuery
            : WrapSourceQuery(
                GetChangeSetHeader(
                    tableSchema.SourceTableName,
                    tableSchema.SourcePrimaryKeyColumns,
                    ChangeSetMode.All,
                    -1,
                    useSnapshotIsolation
                    ),
                tableSchema.SourceQuery
                );

    /// <summary>
    /// Source-query tables: selects <b>every</b> changed primary key (all operations) so the target delete can remove both
    /// deleted rows and rows no longer returned by the configured query.
    /// </summary>
    public static string GetSourceQueryDeletedSelectStatement(this TableSchema tableSchema)
    {
        if (tableSchema.TargetVersion.CurrentVersion < 0)
        {
            return tableSchema.GetDeletedAtSourceSelectStatement();
        }

        var targetPrimaryKeyColumns = tableSchema.Columns.Where(column => column.IsPrimary).ToArray();

        var primarySelect = string.Join(
            ",\r\n        ",
            targetPrimaryKeyColumns.Select(
                targetColumn => string.Concat(
                    "ct.",
                    tableSchema.SourcePrimaryKeyColumns
                        .First(sourceColumn => StringComparer.OrdinalIgnoreCase.Equals(sourceColumn.Name, targetColumn.Name))
                        .QuoteName,
                    " AS ",
                    targetColumn.QuoteName
                    )
                )
            );

        return $"""
            SELECT  {primarySelect}
                FROM CHANGETABLE(CHANGES {tableSchema.SourceTableName}, {tableSchema.TargetVersion.CurrentVersion.ToString(CultureInfo.InvariantCulture)}) AS ct
            """;
    }

    /// <summary>
    /// Source-query tables: deletes target rows whose key changed at source but is not part of the new/updated staging set
    /// (deleted at source, or no longer matched by the configured query).
    /// </summary>
    public static string GetSourceQueryDeleteStatement(this TableSchema tableSchema)
    {
        var primaryKeyColumns = tableSchema.Columns.Where(column => column.IsPrimary).ToArray();

        var targetJoin = string.Join(
            " AND\r\n                                ",
            primaryKeyColumns.Select(column => string.Concat("target.", column.QuoteName, " = source.", column.QuoteName))
            );

        var newOrUpdatedJoin = string.Join(
            " AND\r\n                        ",
            primaryKeyColumns.Select(column => string.Concat("newOrUpdated.", column.QuoteName, " = source.", column.QuoteName))
            );

        return $"""
            DELETE FROM target
            FROM {tableSchema.SyncDeletedTableName} source
                INNER JOIN {tableSchema.TargetTableName} target ON    {targetJoin}
            WHERE NOT EXISTS (
                SELECT 1
                    FROM {tableSchema.SyncNewOrUpdatedTableName} newOrUpdated
                    WHERE   {newOrUpdatedJoin}
                )
            SELECT @@ROWCOUNT AS [RowCount]
            """;
    }

    public static string GetSyncTableExistStatement(this TableSchema tableSchema)
        =>  $"""
            DECLARE @True bit = 1,
                    @False bit = 0

            SELECT  CASE
                        WHEN OBJECT_ID('{tableSchema.SyncDeletedTableName}', 'U') IS NOT NULL THEN @True
                        WHEN OBJECT_ID('{tableSchema.SyncNewOrUpdatedTableName}', 'U') IS NOT NULL THEN @True
                        ELSE @False
                    END AS SyncTableExists
            """;
}
