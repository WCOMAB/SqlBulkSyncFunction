using System;
using System.Linq;
using Microsoft.Data.SqlClient;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Job;

namespace SqlBulkSyncFunction.Models.Schema;

/// <summary>
/// Schema and pre-built SQL statements for syncing a single source/target table pair.
/// </summary>
public record TableSchema
{
    /// <summary>Human-readable scope label for logging.</summary>
    public string Scope { get; }

    /// <summary>Source table name.</summary>
    public string SourceTableName { get; }

    /// <summary>Target table name.</summary>
    public string TargetTableName { get; }

    /// <summary>Columns included in sync operations.</summary>
    public Column[] Columns { get; }

    /// <summary>Staging table for new or updated rows.</summary>
    public string SyncNewOrUpdatedTableName { get; }

    /// <summary>Staging table for deleted row keys.</summary>
    public string SyncDeletedTableName { get; }

    /// <summary>SQL to drop the new/updated staging table.</summary>
    public string DropNewOrUpdatedTableStatement { get; }

    /// <summary>SQL to drop the deleted staging table.</summary>
    public string DropDeletedTableStatement { get; }

    /// <summary>SQL merge statement for incremental sync.</summary>
    public string MergeNewOrUpdateStatement { get; }

    /// <summary>SQL batch for interval full-sync reconcile (delete / insert / update changed).</summary>
    public string FullSyncReconcileStatement { get; }

    /// <summary>SQL delete statement for incremental sync.</summary>
    public string DeleteStatement { get; }

    /// <summary>SQL to select new/updated rows from source.</summary>
    public string SourceNewOrUpdatedSelectStatement { get; }

    /// <summary>SQL to select deleted row keys from source.</summary>
    public string SourceDeletedSelectStatement { get; }

    /// <summary>SQL to select all rows from source.</summary>
    public string SourceSelectAllStatement { get; }

    /// <summary>SQL to create the new/updated staging table.</summary>
    public string CreateNewOrUpdatedSyncTableStatement { get; }

    /// <summary>SQL to create the deleted staging table.</summary>
    public string CreateDeletedSyncTableStatement { get; }

    /// <summary>SQL batch to clear the target table during seed (TRUNCATE or DELETE, optional reseed).</summary>
    public string ClearTargetTableStatement { get; }

    /// <summary>SQL to detect whether sync staging tables already exist.</summary>
    public string SyncTableExistStatement { get; }

    /// <summary>Change tracking version from source.</summary>
    public TableVersion SourceVersion { get; }

    /// <summary>Persisted sync version on target.</summary>
    public TableVersion TargetVersion { get; }

    /// <summary>Bulk copy batch size.</summary>
    public int BatchSize { get; }

    /// <summary>Whether seed bulk copy uses Snapshot isolation on the source.</summary>
    public bool UseSnapshotIsolationSeed { get; }

    /// <summary>Whether identity insert is disabled during merge.</summary>
    public bool DisableTargetIdentityInsert { get; }

    /// <summary>Whether constraint checking is disabled during merge.</summary>
    public bool DisableConstraintCheck { get; }

    /// <summary>When true, seed uses DELETE instead of TRUNCATE.</summary>
    public bool UseDeleteInsteadOfTruncate { get; }

    /// <summary>When true, seed runs DBCC CHECKIDENT after clearing the target.</summary>
    public bool ReseedTargetIdentityAfterClear { get; }

    /// <summary>Tables with foreign keys referencing the target (used for seed clear).</summary>
    public string[] ReferencingTables { get; }

    /// <summary>When true, the table is synced through a configured custom source query (<see cref="SourceQuery"/>).</summary>
    public bool HasSourceQuery { get; }

    /// <summary>Configured custom source query reading from <c>#ChangeSet</c>; <c>null</c> for default table sync.</summary>
    public string SourceQuery { get; }

    /// <summary>Optional configured seed / full-load query (no <c>#ChangeSet</c>); only set when <see cref="HasSourceQuery"/>.</summary>
    public string SeedSourceQuery { get; }

    /// <summary>Source table primary key columns (used to build <c>#ChangeSet</c>).</summary>
    public Column[] SourcePrimaryKeyColumns { get; }

    /// <summary>
    /// Creates a schema from already loaded metadata; use <see cref="LoadSchema"/> to load from source and target connections.
    /// </summary>
    public TableSchema(
        SyncJobTable table,
        Column[] columns,
        TableVersion sourceVersion,
        TableVersion targetVersion,
        int? batchSize,
        bool useSnapshotIsolationSeed,
        string[] referencingTables,
        bool useDeleteInsteadOfTruncate,
        Column[] sourcePrimaryKeyColumns
        )
    {
        var bufferName = table.Target.Replace("[", "").Replace("]", "");

        Scope = string.Concat(
            table.Source,
            " to ",
            table.Target
        );

        SourceTableName = table.Source;
        TargetTableName = table.Target;
        DisableTargetIdentityInsert = table.DisableTargetIdentityInsert;
        DisableConstraintCheck = table.DisableConstraintCheck;
        ReferencingTables = referencingTables;
        UseDeleteInsteadOfTruncate = useDeleteInsteadOfTruncate;
        ReseedTargetIdentityAfterClear = table.ReseedTargetIdentityAfterClear;
        SourceQuery = table.SourceQuery;
        SeedSourceQuery = table.SeedSourceQuery;
        HasSourceQuery = SourceQuery is not null;
        SourcePrimaryKeyColumns = sourcePrimaryKeyColumns;
        SyncNewOrUpdatedTableName = FormattableString.Invariant($"sync.[{bufferName}_{DateTime.UtcNow:yyyyMMdd}_{targetVersion.CurrentVersion:00000000}_NewOrUpdated]");
        SyncDeletedTableName = FormattableString.Invariant($"sync.[{bufferName}_{DateTime.UtcNow:yyyyMMdd}_{targetVersion.CurrentVersion:00000000}_DeletedTable]");
        Columns = columns;
        SourceVersion = sourceVersion;
        TargetVersion = targetVersion;

        CreateNewOrUpdatedSyncTableStatement = this.GetCreateNewOrUpdatedSyncTableStatement();
        CreateDeletedSyncTableStatement = this.GetCreateDeletedSyncTableStatement();

        if (HasSourceQuery)
        {
            SourceSelectAllStatement = this.GetSourceQuerySelectAllStatement(useSnapshotIsolationSeed);
            SourceNewOrUpdatedSelectStatement = TargetVersion.CurrentVersion < 0
                ? SourceSelectAllStatement
                : this.GetSourceQueryNewOrUpdatedStatement();
            SourceDeletedSelectStatement = this.GetSourceQueryDeletedSelectStatement();
            DeleteStatement = this.GetSourceQueryDeleteStatement();
        }
        else
        {
            SourceNewOrUpdatedSelectStatement = this.GetNewOrUpdatedAtSourceSelectStatement();
            SourceSelectAllStatement = this.GetSourceSelectAllStatement();
            SourceDeletedSelectStatement = this.GetDeletedAtSourceSelectStatement();
            DeleteStatement = this.GetDeleteStatement();
        }

        MergeNewOrUpdateStatement = this.GetNewOrUpdatedMergeStatement(DisableTargetIdentityInsert, DisableConstraintCheck);
        FullSyncReconcileStatement = this.GetFullSyncReconcileStatement(DisableTargetIdentityInsert, DisableConstraintCheck);
        DropNewOrUpdatedTableStatement = SyncNewOrUpdatedTableName.GetDropStatement();
        DropDeletedTableStatement = SyncDeletedTableName.GetDropStatement();
        ClearTargetTableStatement = this.GetClearTargetTableStatement(UseDeleteInsteadOfTruncate, ReferencingTables);
        SyncTableExistStatement = this.GetSyncTableExistStatement();
        BatchSize = batchSize ?? 1000;
        UseSnapshotIsolationSeed = useSnapshotIsolationSeed;
    }


    /// <summary>
    /// Loads schema metadata and pre-built SQL from source and target connections.
    /// </summary>
    public static TableSchema LoadSchema(
        SqlConnection sourceConn,
        SqlConnection targetConn,
        SyncJobTable syncTable,
        int? batchSize,
        bool globalChangeTracking,
        bool useSnapshotIsolationSeed = false,
        bool useUnixEpochVersion = false
        )
    {
        if (syncTable.SourceQuery is null && syncTable.SeedSourceQuery is not null)
        {
            throw new SourceQueryValidationException(
                string.Concat(syncTable.Source, " to ", syncTable.Target),
                "SeedSourceQuery is configured but SourceQuery is not; SeedSourceQuery requires SourceQuery."
                );
        }

        var sourceColumns = sourceConn.GetColumns(syncTable.Source);
        var columns = syncTable.SourceQuery is null
            ? sourceColumns
            : sourceConn.GetSourceQueryColumns(targetConn, syncTable, sourceColumns);
        var targetVersion = targetConn.GetTargetVersion(syncTable.Target);
        var referencingTables = targetConn.GetReferencingTables(syncTable.Target);
        var useDeleteInsteadOfTruncate = syncTable.DeleteInsteadOfTruncate || referencingTables.Length > 0;
        var sourceVersion = useUnixEpochVersion
            ? sourceConn.GetUnixEpochSourceVersion(syncTable.Source)
            : sourceConn.GetSourceVersion(syncTable.Source, globalChangeTracking, sourceColumns);
        return new TableSchema(
            syncTable,
            columns,
            sourceVersion,
            targetVersion,
            batchSize,
            useSnapshotIsolationSeed,
            referencingTables,
            useDeleteInsteadOfTruncate,
            [.. sourceColumns.Where(column => column.IsPrimary)]
            );
    }
}
